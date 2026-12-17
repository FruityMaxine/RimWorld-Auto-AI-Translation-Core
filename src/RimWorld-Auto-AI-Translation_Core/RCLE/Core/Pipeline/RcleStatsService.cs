using System;
using System.Collections.Generic;
using System.Linq;
using Rcle.Core.Glossary;
using Rcle.Core.Models;
using Rcle.Core.Storage;

namespace Rcle.Core.Pipeline
{
    /// <summary>All numbers exposed to the UI are computed from the store, glossary versions and batch records.</summary>
    public sealed class RcleStatsService
    {
        private readonly RcleStore _store;
        private readonly GlossaryStore _glossaryStore;

        public RcleStatsService(RcleStore store, GlossaryStore glossaryStore = null)
        {
            if (store == null) throw new ArgumentNullException("store");
            _store = store;
            _glossaryStore = glossaryStore;
        }

        public ModStats GetModStats(string packageId, string targetLanguageCode = "zh-CN", string modName = null)
        {
            var stats = new ModStats { ModPackageId = packageId, ModName = modName };
            var units = _store.LoadUnits(packageId);
            var records = _store.GetAllLatestRecords(packageId, targetLanguageCode);
            var recordByUnit = new Dictionary<string, TranslationRecord>(StringComparer.Ordinal);
            foreach (var r in records) recordByUnit[r.UnitId] = r;

            int translated = 0, manual = 0, imported = 0;
            var pendingUnitIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var u in units)
            {
                TranslationRecord r;
                if (!recordByUnit.TryGetValue(u.Id, out r)) { pendingUnitIds.Add(u.Id); continue; }
                if (!TranslationStates.IsAccepted(r.State) || string.IsNullOrWhiteSpace(r.Translation)) { pendingUnitIds.Add(u.Id); continue; }
                bool isManual = string.Equals(r.State, TranslationStates.Manual, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(r.State, TranslationStates.ManualLocked, StringComparison.OrdinalIgnoreCase);
                bool hashOk = string.Equals(r.SourceHash, u.SourceHash, StringComparison.Ordinal);
                if (!hashOk && !isManual) { pendingUnitIds.Add(u.Id); continue; }
                translated++;
                if (isManual) manual++;
                else if (string.Equals(r.State, TranslationStates.Imported, StringComparison.OrdinalIgnoreCase)) imported++;
            }
            stats.UnitsTotal = units.Count;
            stats.UnitsTranslated = translated;
            stats.UnitsManual = manual;
            stats.UnitsImported = imported;
            stats.UnitsPending = units.Count - translated;
            stats.Coverage = units.Count > 0 ? (double)translated / units.Count : 0.0;

            var batches = _store.LoadBatches(packageId);
            foreach (var b in batches)
            {
                if (b.Status == RunStatuses.Completed || b.Status == RunStatuses.CompletedWithFailures) stats.BatchesCompleted++;
                if (b.Status == RunStatuses.Failed) stats.BatchesFailed++;
                if (b.Usage != null)
                {
                    stats.TotalPromptTokens += b.Usage.PromptTokens;
                    stats.TotalCompletionTokens += b.Usage.CompletionTokens;
                }
            }

            var summary = _store.LoadRunSummary(packageId);
            if (summary != null)
            {
                stats.LastRunAtUtc = summary.CompletedAtUtc ?? summary.StartedAtUtc;
                stats.LastRunStatus = summary.Status;
                if (summary.Failures != null)
                {
                    stats.FailedItems = summary.Failures.Count(f => pendingUnitIds.Contains(f.UnitId));
                }
            }

            if (_glossaryStore != null)
            {
                try
                {
                    var g = _glossaryStore.LoadCurrent(packageId);
                    if (g != null)
                    {
                        stats.GlossaryVersion = g.Version;
                        stats.GlossaryTerms = g.Terms != null ? g.Terms.Count(t => t.Status != GlossaryStatuses.Deprecated) : 0;
                        stats.OpenConflicts = g.Conflicts != null ? g.Conflicts.Count(c => c.Status == "Open") : 0;
                    }
                }
                catch { }
            }
            return stats;
        }

        public ModpackStats GetModpackStats(string targetLanguageCode = "zh-CN")
        {
            var result = new ModpackStats();
            foreach (string pkg in _store.Layout.ListPackageIds())
            {
                ModStats m = GetModStats(pkg, targetLanguageCode);
                var meta = _store.LoadModMeta(pkg);
                if (meta != null && !string.IsNullOrEmpty(meta.ModName)) m.ModName = meta.ModName;
                result.PerMod.Add(m);
            }
            result.Mods = result.PerMod.Count;
            foreach (var m in result.PerMod)
            {
                if (m.UnitsTotal > 0) result.ModsScanned++;
                if (m.UnitsTotal > 0 && m.UnitsPending == 0 && m.UnitsTranslated > 0) result.ModsTranslated++;
                if (m.FailedItems > 0 || m.LastRunStatus == RunStatuses.Failed) result.ModsFailed++;
                result.UnitsTotal += m.UnitsTotal;
                result.UnitsTranslated += m.UnitsTranslated;
                result.UnitsPending += m.UnitsPending;
                result.FailedItems += m.FailedItems;
                result.OpenConflicts += m.OpenConflicts;
            }
            result.Coverage = result.UnitsTotal > 0 ? (double)result.UnitsTranslated / result.UnitsTotal : 0.0;
            return result;
        }
    }
}
