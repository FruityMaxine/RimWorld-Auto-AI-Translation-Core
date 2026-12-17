// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Collections.Generic;
using System.Linq;
using Rcle.Core.Models;
using Rcle.Core.Util;

namespace Rcle.Core.Glossary
{
    /// <summary>一致性问题的类型常量（与计划/用户契约一致）。</summary>
    public static class ConsistencyIssueTypes
    {
        /// <summary>锁定或已批准术语的译法未出现在有效译文中（Severity="high"）。</summary>
        public const string MissingTerm = "missingTerm";
        /// <summary>译文产生时术语尚未出现（record.GlossaryVersion &lt; FirstSeenVersion），需按新术语定向复核（Severity="review"）。</summary>
        public const string NewTermRetroactive = "newTermRetroactive";
        /// <summary>同一源词多个 sense 的术语译法在已接受译文中同时出现（≥2 个不同 target），需要人工按语境复核（Severity="review"）。</summary>
        public const string MixedTargets = "mixedTargets";
        /// <summary>Candidate 术语的建议译法未出现在译文中，且不是新术语回溯（Severity="low"）。</summary>
        public const string CandidateMismatch = "candidateMismatch";
    }

    /// <summary>一致性问题严重度常量。</summary>
    public static class ConsistencySeverities
    {
        public const string High = "high";
        public const string Review = "review";
        public const string Low = "low";
    }

    /// <summary>
    /// 一条只读的一致性问题。逐术语问题填 UnitId/SourceText/Translation/TermId/SourceTerm/SenseId/ExpectedTarget 等；
    /// mixedTargets 为每个 sourceTerm 一条，UnitId/SourceText/Translation/TermId/SenseId/ExpectedTarget 为 null，
    /// 已出现的译法与涉及 unit 分别放在 ObservedTargets / ObservedUnitIds 以及 Message。
    /// GlossaryVersionAtTranslation、FirstSeenVersion 对 mixedTargets 为 0（涉及多个记录/术语）。
    /// </summary>
    public sealed class ConsistencyIssue
    {
        public string IssueId { get; set; }
        public string Type { get; set; }
        public string Severity { get; set; }
        public string UnitId { get; set; }
        public string SourceText { get; set; }
        public string Translation { get; set; }
        public string TermId { get; set; }
        public string SourceTerm { get; set; }
        public string SenseId { get; set; }
        public string ExpectedTarget { get; set; }
        public string Message { get; set; }
        /// <summary>该有效译文记录生成时使用的术语表版本（record.GlossaryVersion）。</summary>
        public int GlossaryVersionAtTranslation { get; set; }
        /// <summary>术语首次出现的版本（term.FirstSeenVersion）。</summary>
        public int FirstSeenVersion { get; set; }
        /// <summary>该有效译文来自的批次 id（record.BatchId，可能为空字符串）。</summary>
        public string BatchId { get; set; }
        /// <summary>有效译文的状态（ai / aiReviewed / manual / manualLocked / imported）。</summary>
        public string RecordState { get; set; }
        public string TargetLanguage { get; set; }
        public string ModPackageId { get; set; }
        /// <summary>mixedTargets：在已接受译文中实际出现的 glossary target（去重，按字典序）。</summary>
        public List<string> ObservedTargets { get; set; } = new List<string>();
        /// <summary>mixedTargets：观察到这些译法的 unit id（去重、排序）。</summary>
        public List<string> ObservedUnitIds { get; set; } = new List<string>();
    }

    /// <summary>一致性检查报告（可直接被 RcleJson 序列化保存为 consistency.json）。只读检查不修改任何输入。</summary>
    public sealed class ConsistencyReport
    {
        public string ModPackageId { get; set; }
        public string TargetLanguageCode { get; set; }
        public int GlossaryVersion { get; set; }
        public string GeneratedAtUtc { get; set; }
        /// <summary>被实际检查的有效译文数（按 unit 去重；接受了多个记录时取 Revision 最高者，平手取枚举顺序靠后者）。</summary>
        public int CheckedUnits { get; set; }
        /// <summary>参与检查的非 Deprecated 且 SourceTerm 非空的术语数（属于该 Mod）。</summary>
        public int CheckedTerms { get; set; }
        public List<ConsistencyIssue> Issues { get; set; } = new List<ConsistencyIssue>();
        /// <summary>Issues.Count 的只读派生值（序列化时一并写出 issueCount，便于 UI 直接读取）。</summary>
        public int IssueCount { get { return Issues == null ? 0 : Issues.Count; } }
    }

    /// <summary>
    /// 只读一致性检查（绝不修改 units/records/glossary，也不写任何文件）：
    ///   1. 只取 glossary.ModPackageId 这个 Mod 的 units；只认与 unit 的 Id、ModPackageId、目标语言（规范化后相等）、
    ///      SourceHash 完全一致，state 属于 TranslationStates.IsAccepted（ai/aiReviewed/manual/manualLocked/imported）
    ///      且 Translation 非空白的记录。每个 unit 取 Revision 最大的一条有效记录（Revision 相同取输入中靠后的）。
    ///   2. 对每个非 Deprecated、SourceTerm 非空的术语，找 SourceText 含该 SourceTerm 的已检查 unit（词边界规则同
    ///      GlossarySelector.SourceTermAppears）；若译文不包含 TargetTerm（trim、大小写不敏感 Contains）：
    ///        - Locked/Approved → missingTerm / high（即使同时满足 retroactive 也只报这一条）；
    ///        - 否则 record.GlossaryVersion &lt; term.FirstSeenVersion → newTermRetroactive / review；
    ///        - 否则 Candidate → candidateMismatch / low；
    ///        - 其它未知状态忽略。
    ///      同一 (unitId, termId, type) 只报一次。
    ///   3. mixedTargets：同一规范化 sourceTerm 下的非 Deprecated 术语有 ≥2 个不同 TargetTerm，并且已检查译文中
    ///      对 SourceText 含该 sourceTerm 的 unit 出现了 ≥2 个不同的 glossary target（简单子串、忽略大小写）时，
    ///      每个 sourceTerm 只生成一条 review 级 issue；只出现 0 或 1 个 target 不报。
    ///   4. Issues 排序确定：严重度 high→review→low，再按 UnitId、TermId、IssueId 的 Ordinal 排序；
    ///      IssueId 由类型 + 包名 + unit/term 或 source 的 SHA256 短哈希生成，可重复。
    /// 目标语言支持 TargetLanguages 的别名（如 "zh-cn"/"Simplified" → "zh-CN"）；空参数默认 "zh-CN"。
    /// glossary 为 null 抛 ArgumentNullException；units/records 为 null 视为空（报告 0 条）。
    /// </summary>
    public static class ConsistencyChecker
    {
        public static ConsistencyReport Run(GlossaryDocument glossary, IEnumerable<TranslationUnit> units, IEnumerable<TranslationRecord> records, string targetLanguageCode = "zh-CN")
        {
            if (glossary == null) throw new ArgumentNullException("glossary");

            string langCode = ResolveLanguageCode(targetLanguageCode);
            if (langCode.Length == 0) langCode = TargetLanguages.SimplifiedChinese.Code;
            string langKey = langCode.ToLowerInvariant();
            string packageRaw = (glossary.ModPackageId ?? "").Trim();
            string packageKey = packageRaw.ToLowerInvariant();

            var report = new ConsistencyReport
            {
                ModPackageId = packageRaw,
                TargetLanguageCode = langCode,
                GlossaryVersion = glossary.Version,
                GeneratedAtUtc = RcleTime.NowUtc()
            };

            // ---- 该 Mod 的 units（按 Id 去重，先出现者为准）
            var unitById = new Dictionary<string, TranslationUnit>(StringComparer.Ordinal);
            if (units != null)
            {
                foreach (TranslationUnit u in units)
                {
                    if (u == null || string.IsNullOrEmpty(u.Id)) continue;
                    if (!string.Equals(NormalizePackage(u.ModPackageId), packageKey, StringComparison.Ordinal)) continue;
                    if (unitById.ContainsKey(u.Id)) continue;
                    unitById.Add(u.Id, u);
                }
            }

            // ---- 每个 unit 的有效译文（state Accepted、语言/包/unitId/SourceHash 匹配、译文非空白）
            var best = new Dictionary<string, TranslationRecord>(StringComparer.Ordinal);
            if (records != null)
            {
                foreach (TranslationRecord r in records)
                {
                    if (r == null || string.IsNullOrEmpty(r.UnitId)) continue;
                    TranslationUnit unit;
                    if (!unitById.TryGetValue(r.UnitId, out unit)) continue;
                    if (!string.Equals(NormalizePackage(r.ModPackageId), packageKey, StringComparison.Ordinal)) continue;
                    if (!string.Equals(NormalizeLanguage(r.TargetLanguage), langKey, StringComparison.Ordinal)) continue;
                    if (!TranslationStates.IsAccepted(r.State)) continue;
                    if (string.IsNullOrWhiteSpace(r.Translation)) continue;
                    if (!string.Equals(r.SourceHash ?? "", unit.SourceHash ?? "", StringComparison.Ordinal)) continue;
                    TranslationRecord previous;
                    if (!best.TryGetValue(r.UnitId, out previous) || r.Revision >= previous.Revision)
                    {
                        best[r.UnitId] = r;
                    }
                }
            }

            // ---- 参与检查的术语（排除 Deprecated、空源词、属于其它 Mod 的条目）
            var terms = new List<GlossaryTerm>();
            if (glossary.Terms != null)
            {
                foreach (GlossaryTerm t in glossary.Terms)
                {
                    if (t == null) continue;
                    if (string.Equals(t.Status ?? "", GlossaryStatuses.Deprecated, StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.IsNullOrWhiteSpace(t.SourceTerm)) continue;
                    if (!string.IsNullOrWhiteSpace(t.ModPackageId)
                        && !string.Equals(NormalizePackage(t.ModPackageId), packageKey, StringComparison.Ordinal)) continue;
                    terms.Add(t);
                }
            }
            report.CheckedTerms = terms.Count;
            report.CheckedUnits = best.Count;

            // 确定性的已检查 unit 顺序
            var checkedUnits = new List<KeyValuePair<TranslationUnit, TranslationRecord>>();
            foreach (string unitId in best.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                checkedUnits.Add(new KeyValuePair<TranslationUnit, TranslationRecord>(unitById[unitId], best[unitId]));
            }

            var issues = new List<ConsistencyIssue>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            // ---- 逐术语检查
            foreach (KeyValuePair<TranslationUnit, TranslationRecord> pair in checkedUnits)
            {
                TranslationUnit unit = pair.Key;
                TranslationRecord rec = pair.Value;
                foreach (GlossaryTerm t in terms)
                {
                    if (!GlossarySelector.SourceTermAppears(t.SourceTerm, unit.SourceText)) continue;
                    if (TranslationContains(rec.Translation, t.TargetTerm)) continue;

                    string type;
                    string severity;
                    if (GlossaryStatuses.IsHumanProtected(t.Status))
                    {
                        type = ConsistencyIssueTypes.MissingTerm;
                        severity = ConsistencySeverities.High;
                    }
                    else if (rec.GlossaryVersion < t.FirstSeenVersion)
                    {
                        type = ConsistencyIssueTypes.NewTermRetroactive;
                        severity = ConsistencySeverities.Review;
                    }
                    else if (string.Equals(t.Status ?? "", GlossaryStatuses.Candidate, StringComparison.OrdinalIgnoreCase))
                    {
                        type = ConsistencyIssueTypes.CandidateMismatch;
                        severity = ConsistencySeverities.Low;
                    }
                    else
                    {
                        continue;
                    }

                    string termId = !string.IsNullOrWhiteSpace(t.TermId)
                        ? t.TermId
                        : RcleIds.TermId(packageRaw, t.SourceTerm, t.SenseId);
                    string dedupeKey = unit.Id + "\u001f" + termId + "\u001f" + type;
                    if (!seen.Add(dedupeKey)) continue;

                    var issue = new ConsistencyIssue
                    {
                        IssueId = "ci_" + RcleHashing.ShortHex("term\u001f" + packageKey + "\u001f" + type + "\u001f" + unit.Id + "\u001f" + termId, 16),
                        Type = type,
                        Severity = severity,
                        UnitId = unit.Id,
                        SourceText = unit.SourceText ?? "",
                        Translation = rec.Translation ?? "",
                        TermId = termId,
                        SourceTerm = t.SourceTerm ?? "",
                        SenseId = t.SenseId ?? "",
                        ExpectedTarget = t.TargetTerm ?? "",
                        Message = BuildTermMessage(type, t, rec),
                        GlossaryVersionAtTranslation = rec.GlossaryVersion,
                        FirstSeenVersion = t.FirstSeenVersion,
                        BatchId = rec.BatchId ?? "",
                        RecordState = rec.State ?? "",
                        TargetLanguage = rec.TargetLanguage ?? "",
                        ModPackageId = packageRaw
                    };
                    issues.Add(issue);
                }
            }

            // ---- mixedTargets：同 source 多 sense 的不同 target 在已接受译文中同时出现
            var groups = new Dictionary<string, List<GlossaryTerm>>(StringComparer.Ordinal);
            foreach (GlossaryTerm t in terms)
            {
                string key = RcleIds.NormalizeTermKey(t.SourceTerm);
                if (key.Length == 0) continue;
                List<GlossaryTerm> group;
                if (!groups.TryGetValue(key, out group))
                {
                    group = new List<GlossaryTerm>();
                    groups.Add(key, group);
                }
                group.Add(t);
            }

            foreach (KeyValuePair<string, List<GlossaryTerm>> groupPair in groups.OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                List<GlossaryTerm> group = groupPair.Value;
                // target key = trim 后忽略大小写；display 用首次出现的 trim 原样。
                var targetByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (GlossaryTerm t in group)
                {
                    string target = (t.TargetTerm ?? "").Trim();
                    if (target.Length == 0) continue;
                    if (!targetByKey.ContainsKey(target)) targetByKey.Add(target, target);
                }
                if (targetByKey.Count < 2) continue; // 同 source 没有多个不同 target，不可能 mixed

                string displaySource = (group[0].SourceTerm ?? "").Trim();
                List<string> targetKeys = targetByKey.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
                var unitsByTarget = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (string key in targetKeys) unitsByTarget[key] = new HashSet<string>(StringComparer.Ordinal);

                foreach (KeyValuePair<TranslationUnit, TranslationRecord> pair in checkedUnits)
                {
                    if (!GlossarySelector.SourceTermAppears(displaySource, pair.Key.SourceText)) continue;
                    foreach (string targetKey in targetKeys)
                    {
                        if (TranslationContains(pair.Value.Translation, targetKey))
                        {
                            unitsByTarget[targetKey].Add(pair.Key.Id);
                        }
                    }
                }

                var observedTargetKeys = targetKeys.Where(k => unitsByTarget[k].Count > 0).ToList();
                if (observedTargetKeys.Count < 2) continue;

                var parts = new List<string>();
                var allUnits = new HashSet<string>(StringComparer.Ordinal);
                var observedTargets = new List<string>();
                foreach (string key in observedTargetKeys)
                {
                    List<string> ids = unitsByTarget[key].OrderBy(x => x, StringComparer.Ordinal).ToList();
                    allUnits.UnionWith(ids);
                    observedTargets.Add(targetByKey[key]);
                    string shown = string.Join(", ", ids.Take(5).ToArray());
                    if (ids.Count > 5) shown += ", ...";
                    parts.Add(targetByKey[key] + "（" + ids.Count + " 条：" + shown + "）");
                }

                var issue = new ConsistencyIssue
                {
                    IssueId = "ci_" + RcleHashing.ShortHex("mixed\u001f" + packageKey + "\u001f" + groupPair.Key, 16),
                    Type = ConsistencyIssueTypes.MixedTargets,
                    Severity = ConsistencySeverities.Review,
                    UnitId = null,
                    SourceText = null,
                    Translation = null,
                    TermId = null,
                    SourceTerm = displaySource,
                    SenseId = null,
                    ExpectedTarget = null,
                    Message = "源词 \"" + displaySource + "\" 存在多个 sense/译法，已接受译文中同时出现 " + observedTargetKeys.Count + " 种术语译法：" + string.Join("；", parts.ToArray()) + "。请按 usageCondition/sense 复核；不自动修改任何译文。",
                    GlossaryVersionAtTranslation = 0,
                    FirstSeenVersion = 0,
                    BatchId = null,
                    RecordState = null,
                    TargetLanguage = langCode,
                    ModPackageId = packageRaw,
                    ObservedTargets = observedTargets,
                    ObservedUnitIds = allUnits.OrderBy(x => x, StringComparer.Ordinal).ToList()
                };
                issues.Add(issue);
            }

            issues.Sort(CompareIssues);
            report.Issues = issues;
            return report;
        }

        // ---------------------------------------------------------------- helpers

        private static string BuildTermMessage(string type, GlossaryTerm term, TranslationRecord record)
        {
            string source = term.SourceTerm ?? "";
            string sense = term.SenseId ?? "";
            string target = term.TargetTerm ?? "";
            if (type == ConsistencyIssueTypes.MissingTerm)
            {
                return "术语 \"" + source + "\"（sense=" + sense + "，状态=" + (term.Status ?? "") + "）要求译法 \"" + target + "\"，但该译文未包含它。";
            }
            if (type == ConsistencyIssueTypes.NewTermRetroactive)
            {
                return "术语 \"" + source + "\"（sense=" + sense + "）首次出现于 v" + term.FirstSeenVersion + "；该译文基于 v" + record.GlossaryVersion + " 生成且未包含建议译法 \"" + target + "\"，需要按新术语定向复核。";
            }
            return "候选术语 \"" + source + "\"（sense=" + sense + "）的建议译法 \"" + target + "\" 未出现在译文中，可考虑复核。";
        }

        private static bool TranslationContains(string translation, string target)
        {
            if (string.IsNullOrEmpty(translation)) return false;
            string t = (target ?? "").Trim();
            if (t.Length == 0) return false;
            return translation.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string NormalizePackage(string packageId)
        {
            return (packageId ?? "").Trim().ToLowerInvariant();
        }

        private static string ResolveLanguageCode(string code)
        {
            if (string.IsNullOrWhiteSpace(code)) return "";
            string trimmed = code.Trim();
            TargetLanguageSpec spec = TargetLanguages.Get(trimmed);
            return spec != null ? spec.Code : trimmed;
        }

        private static string NormalizeLanguage(string code)
        {
            return ResolveLanguageCode(code).ToLowerInvariant();
        }

        private static int SeverityRank(string severity)
        {
            if (string.Equals(severity ?? "", ConsistencySeverities.High, StringComparison.OrdinalIgnoreCase)) return 0;
            if (string.Equals(severity ?? "", ConsistencySeverities.Review, StringComparison.OrdinalIgnoreCase)) return 1;
            if (string.Equals(severity ?? "", ConsistencySeverities.Low, StringComparison.OrdinalIgnoreCase)) return 2;
            return 3;
        }

        private static int CompareIssues(ConsistencyIssue a, ConsistencyIssue b)
        {
            int c = SeverityRank(a.Severity).CompareTo(SeverityRank(b.Severity));
            if (c != 0) return c;
            c = string.CompareOrdinal(a.UnitId ?? "", b.UnitId ?? "");
            if (c != 0) return c;
            c = string.CompareOrdinal(a.TermId ?? "", b.TermId ?? "");
            if (c != 0) return c;
            return string.CompareOrdinal(a.IssueId ?? "", b.IssueId ?? "");
        }
    }
}
