using System;
using System.Collections.Generic;
using System.Linq;
using Rcle.Core.Models;
using Rcle.Core.Text;
using Rcle.Core.Util;

namespace Rcle.Core.Batching
{
    /// <summary>
    /// Token-aware batch planner. Batch sizes are derived from the actual model budget, the fixed
    /// prompt size and the estimated glossary overhead of the planning slice (never a fixed string
    /// count). Ordering prioritises: same source XML file -> same Def -> adjacent fields
    /// (label before description). A Def is only split when it cannot fit a single request.
    /// </summary>
    public sealed class BatchPlanner
    {
        public ModelBudget Budget { get; private set; }

        private sealed class Entry
        {
            public TranslationUnit Unit;
            public int InTokens;
            public int OutTokens;
        }

        public BatchPlanner(ModelBudget budget = null)
        {
            Budget = budget ?? new ModelBudget();
        }

        /// <summary>
        /// Plans batches for the given units. extraGlossaryTokens is the reservation for glossary
        /// payload (the orchestrator estimates the selected terms for this planning slice up front).
        /// </summary>
        public List<BatchPlan> Plan(IList<TranslationUnit> units, int promptBaseTokens, int extraGlossaryTokens = 0, int firstBatchIndex = 1)
        {
            var result = new List<BatchPlan>();
            if (units == null || units.Count == 0) return result;
            if (extraGlossaryTokens < 0) extraGlossaryTokens = 0;

            int usable = Budget.UsableInputTokens;
            int outputCap = Budget.MaxOutputTokens > 0 ? Math.Max(256, Budget.MaxOutputTokens - 64) : int.MaxValue;

            var groups = BuildOrderedGroups(units);
            var totalsByGroupKey = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var g in groups)
            {
                string k = GroupKey(g[0].Unit);
                int c;
                totalsByGroupKey.TryGetValue(k, out c);
                totalsByGroupKey[k] = c + g.Count;
            }

            var current = new List<Entry>();
            int curIn = 0, curOut = 0;

            Action flush = () =>
            {
                if (current.Count == 0) return;
                result.Add(new BatchPlan
                {
                    BatchId = RcleIds.BatchId(firstBatchIndex + result.Count),
                    Items = current.Select(e => e.Unit).ToList(),
                    EstimatedBaseTokens = promptBaseTokens + extraGlossaryTokens,
                    EstimatedItemsTokens = curIn,
                    EstimatedInputTokens = promptBaseTokens + extraGlossaryTokens + curIn,
                    EstimatedOutputTokens = curOut
                });
                current = new List<Entry>();
                curIn = 0;
                curOut = 0;
            };

            Func<int, int, int, bool> fits = (count, inTok, outTok) =>
            {
                if (Budget.MaxItemsPerBatch > 0 && count > Budget.MaxItemsPerBatch) return false;
                if (outTok > outputCap) return false;
                return promptBaseTokens + extraGlossaryTokens + inTok <= usable;
            };

            foreach (var group in groups)
            {
                int gIn = 0, gOut = 0;
                for (int i = 0; i < group.Count; i++) { gIn += group[i].InTokens; gOut += group[i].OutTokens; }

                if (current.Count > 0 && !fits(current.Count + group.Count, curIn + gIn, curOut + gOut)) flush();

                if (fits(group.Count, gIn, gOut))
                {
                    for (int i = 0; i < group.Count; i++)
                    {
                        current.Add(group[i]);
                        curIn += group[i].InTokens;
                        curOut += group[i].OutTokens;
                    }
                    continue;
                }

                // The group alone does not fit: split it, preserving field adjacency order.
                for (int i = 0; i < group.Count; i++)
                {
                    Entry e = group[i];
                    if (current.Count > 0 && !fits(current.Count + 1, curIn + e.InTokens, curOut + e.OutTokens)) flush();
                    current.Add(e);
                    curIn += e.InTokens;
                    curOut += e.OutTokens;
                    bool singleFits = fits(1, e.InTokens, e.OutTokens);
                    bool capReached = Budget.MaxItemsPerBatch > 0 && current.Count >= Budget.MaxItemsPerBatch;
                    if (!singleFits || capReached) flush();
                }
            }
            flush();

            // Mark plans that contain only part of a Def group (overflow split).
            foreach (var plan in result)
            {
                var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var u in plan.Items)
                {
                    string k = GroupKey(u);
                    int c;
                    counts.TryGetValue(k, out c);
                    counts[k] = c + 1;
                }
                foreach (var kv in counts)
                {
                    int total;
                    if (totalsByGroupKey.TryGetValue(kv.Key, out total) && kv.Value < total) { plan.IsSplitDef = true; break; }
                }
            }
            return result;
        }

        public static int EstimateItemInputTokens(TranslationUnit unit)
        {
            if (unit == null) return 0;
            int t = 42;
            t += TokenEstimator.EstimateTokens(unit.SourceText);
            t += TokenEstimator.EstimateTokens(unit.SurroundingContext ?? "");
            t += TokenEstimator.EstimateTokens(unit.DefType ?? "") + TokenEstimator.EstimateTokens(unit.DefName ?? "");
            t += TokenEstimator.EstimateTokens(unit.FieldPath ?? "") + TokenEstimator.EstimateTokens(unit.SourceFile ?? "");
            if (unit.NeighbourFields != null)
            {
                foreach (var kv in unit.NeighbourFields)
                {
                    t += TokenEstimator.EstimateTokens(kv.Key ?? "") + TokenEstimator.EstimateTokens(kv.Value ?? "") + 8;
                }
            }
            return t;
        }

        public static int EstimateItemOutputTokens(TranslationUnit unit)
        {
            if (unit == null) return 0;
            return 28 + (int)Math.Ceiling(TokenEstimator.EstimateTokens(unit.SourceText) * 1.5);
        }

        private static string GroupKey(TranslationUnit u)
        {
            if (u == null) return "";
            if (string.Equals(u.SourceKind, TranslationKinds.Keyed, StringComparison.OrdinalIgnoreCase))
                return "K|" + (u.SourceFile ?? "");
            return "D|" + (u.SourceFile ?? "") + "|" + (u.DefType ?? "") + "|" + (u.DefName ?? "");
        }

        private static List<List<Entry>> BuildOrderedGroups(IList<TranslationUnit> units)
        {
            var order = new List<string>();
            var dict = new Dictionary<string, List<Entry>>(StringComparer.Ordinal);
            foreach (var u in units)
            {
                if (u == null) continue;
                string key = GroupKey(u);
                List<Entry> list;
                if (!dict.TryGetValue(key, out list))
                {
                    list = new List<Entry>();
                    dict[key] = list;
                    order.Add(key);
                }
                list.Add(new Entry { Unit = u, InTokens = EstimateItemInputTokens(u), OutTokens = EstimateItemOutputTokens(u) });
            }

            var result = new List<List<Entry>>(order.Count);
            foreach (var key in order)
            {
                var list = dict[key];
                if (key.StartsWith("D|", StringComparison.Ordinal))
                {
                    var indexed = list.Select((e, i) => new { e, i }).ToList();
                    indexed.Sort((a, b) =>
                    {
                        int pa = FieldPriority(a.e.Unit.Field), pb = FieldPriority(b.e.Unit.Field);
                        if (pa != pb) return pa.CompareTo(pb);
                        return a.i.CompareTo(b.i);
                    });
                    list = indexed.Select(x => x.e).ToList();
                }
                result.Add(list);
            }
            return result;
        }

        private static int FieldPriority(string field)
        {
            switch ((field ?? "").ToLowerInvariant())
            {
                case "label": return 0;
                case "labelshort": return 1;
                case "description": return 2;
                case "descriptionshort": return 3;
                case "labelnoun": return 4;
                case "jobstring": return 5;
                default: return 10;
            }
        }
    }
}
