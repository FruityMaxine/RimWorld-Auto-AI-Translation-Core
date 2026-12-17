// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Rcle.Core.Models;
using Rcle.Core.Text;
using Rcle.Core.Util;

namespace Rcle.Core.Glossary
{
    /// <summary>一次批次选词的结果（确定性输出，只读输入不会被修改）。</summary>
    public sealed class GlossarySelection
    {
        /// <summary>最终发送的术语：先是 Mandatory（按输入去重后的顺序），再是按相关度排序的 Optional。</summary>
        public List<GlossaryTerm> Terms { get; set; } = new List<GlossaryTerm>();

        /// <summary>直接命中的必选术语（不受 optionalTokenBudget 影响；多个 sense 同时命中时全部在内）。</summary>
        public List<GlossaryTerm> Mandatory { get; set; } = new List<GlossaryTerm>();

        /// <summary>对最终 Terms 逐条用 TokenEstimator 估计后求和（字段：SourceTerm/TargetTerm/SenseId/Definition/Domain/UsageCondition/Status）。</summary>
        public int EstimatedTokens { get; set; }

        /// <summary>提示信息，例如因可选预算省略的术语数："optionalTermsOmitted:{count} (optionalTokenBudget={n} tokens)"。</summary>
        public List<string> Warnings { get; set; } = new List<string>();
    }

    /// <summary>
    /// 轻量术语选择器：
    ///   * 排除 Deprecated，按 TermId 去重（TermId 为空时用 RcleIds.TermId 兜底作为去重键），不修改输入。
    ///   * Mandatory：SourceTerm 出现在任一批次 unit 的 SourceText / SurroundingContext / NeighbourFields 值中。
    ///     SourceTermAppears 对含中日韩文字的词直接大小写不敏感 Contains；其它词按“两侧非字母数字”的词边界匹配，
    ///     并容忍简单英文复数 -s（Order 命中 Orders，但不命中 Border / Ordered / Reorder）。
    ///     命中的多个 sense 全部进入 Mandatory；Mandatory 永远完整包含，不受 optionalTokenBudget 限制。
    ///   * Optional：未直接命中，但 Definition 的分词与批次 unit 文本（SourceText、SurroundingContext、
    ///     NeighbourFields）有词重叠（拉丁词按词、CJK 按二元字符组，去停用词）的术语，score=共享 token 数。
    ///     仅 score&gt;0 才作为候选。按 score 降序、状态优先（Locked/Approved/Candidate）、SourceTerm/SenseId/TermId/Target
    ///     确定性排序后，逐个在 optionalTokenBudget（以术语 token 估计计，不含 Mandatory）内追加；遇到放不下的即停止。
    ///   * 预算耗尽导致 Optional 被省略时在 Warnings 记一条汇总；Mandatory 永不省略。
    /// </summary>
    public static class GlossarySelector
    {
        private static readonly HashSet<string> StopWords = new HashSet<string>(StringComparer.Ordinal)
        {
            "the", "and", "for", "with", "that", "this", "these", "those", "from", "into", "onto", "over", "under",
            "are", "was", "were", "been", "being", "has", "have", "had", "does", "did", "not", "but", "its", "it's",
            "their", "there", "they", "them", "then", "than", "when", "where", "which", "who", "whom", "whose", "will",
            "would", "can", "could", "should", "may", "might", "must", "also", "such", "some", "any", "all", "each",
            "one", "two", "more", "most", "other", "another", "used", "using", "use", "upon", "off", "out",
            "of", "to", "in", "on", "at", "by", "or", "an", "as", "is", "it", "be", "if", "so", "no", "up", "do",
            "my", "me", "us", "am", "his", "her", "him", "she", "he", "we", "our", "your", "you"
        };

        private const string CjkStopChars = "的了和与及或在是为等而也就都把被将对从到以其之于这那此各个有不并着过又很更还即则若但且";

        /// <summary>
        /// 判断 sourceTerm 是否出现在 text 中（大小写不敏感）。
        /// 含 CJK 字母的术语（中文等无空格文字）用普通 Contains；其它术语要求左右边界均不是字母/数字，
        /// 且右侧允许一个英文复数后缀 s。空白 sourceTerm/text 返回 false。
        /// </summary>
        public static bool SourceTermAppears(string sourceTerm, string text)
        {
            if (string.IsNullOrWhiteSpace(sourceTerm) || string.IsNullOrEmpty(text)) return false;
            string term = sourceTerm.Trim();
            if (term.Length == 0) return false;

            if (ContainsCjkLetter(term))
            {
                return text.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0;
            }

            int from = 0;
            while (from <= text.Length - term.Length)
            {
                int index = text.IndexOf(term, from, StringComparison.OrdinalIgnoreCase);
                if (index < 0) return false;
                int end = index + term.Length;
                bool leftOk = index == 0 || !IsWordChar(text[index - 1]);
                if (leftOk)
                {
                    if (end >= text.Length || !IsWordChar(text[end])) return true;
                    // 简单英文复数容忍：Order → Orders（s 之后必须再次是边界）。
                    char next = text[end];
                    if (next == 's' || next == 'S')
                    {
                        int after = end + 1;
                        if (after >= text.Length || !IsWordChar(text[after])) return true;
                    }
                }
                from = index + 1;
            }
            return false;
        }

        /// <summary>
        /// 按批次 unit 选词。allTerms/units 为空或 null 都安全（返回空选择，不抛）。
        /// optionalTokenBudget 只约束 Optional；负数按 0 处理。不修改任何输入对象。
        /// </summary>
        public static GlossarySelection SelectForUnits(IEnumerable<GlossaryTerm> allTerms, IEnumerable<TranslationUnit> units, int optionalTokenBudget = int.MaxValue)
        {
            var selection = new GlossarySelection();
            var eligible = new List<GlossaryTerm>();
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            if (allTerms != null)
            {
                foreach (GlossaryTerm term in allTerms)
                {
                    if (term == null) continue;
                    if (string.Equals(term.Status ?? "", GlossaryStatuses.Deprecated, StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.IsNullOrWhiteSpace(term.SourceTerm)) continue;
                    string dedupeId = !string.IsNullOrWhiteSpace(term.TermId)
                        ? term.TermId
                        : RcleIds.TermId(term.ModPackageId, term.SourceTerm, term.SenseId);
                    if (!seenIds.Add(dedupeId)) continue;
                    eligible.Add(term);
                }
            }

            // 批次可搜索文本（每个 unit 合并成一块，块之间用换行分隔）与语义 token 集合。
            var blocks = new List<string>();
            var unitTokens = new HashSet<string>(StringComparer.Ordinal);
            if (units != null)
            {
                foreach (TranslationUnit unit in units)
                {
                    if (unit == null) continue;
                    var sb = new StringBuilder();
                    AppendBlock(sb, unit.SourceText, unitTokens);
                    AppendBlock(sb, unit.SurroundingContext, unitTokens);
                    if (unit.NeighbourFields != null)
                    {
                        foreach (KeyValuePair<string, string> kv in unit.NeighbourFields)
                        {
                            AppendBlock(sb, kv.Value, unitTokens);
                        }
                    }
                    if (sb.Length > 0) blocks.Add(sb.ToString());
                }
            }

            var mandatory = new List<GlossaryTerm>();
            var optional = new List<ScoredTerm>();
            foreach (GlossaryTerm term in eligible)
            {
                bool hit = false;
                for (int i = 0; i < blocks.Count; i++)
                {
                    if (SourceTermAppears(term.SourceTerm, blocks[i]))
                    {
                        hit = true;
                        break;
                    }
                }
                if (hit)
                {
                    mandatory.Add(term);
                    continue;
                }
                if (unitTokens.Count == 0) continue;
                var termTokens = new HashSet<string>(StringComparer.Ordinal);
                AddSemanticTokens(term.Definition ?? "", termTokens);
                if (termTokens.Count == 0) continue;
                int score = 0;
                foreach (string token in termTokens)
                {
                    if (unitTokens.Contains(token)) score++;
                }
                if (score > 0) optional.Add(new ScoredTerm { Term = term, Score = score });
            }

            // 完全确定性的排序：分数降序 → 状态优先 → SourceTerm/SenseId/TermId/Target。
            List<ScoredTerm> ordered = optional
                .OrderByDescending(x => x.Score)
                .ThenBy(x => StatusRank(x.Term.Status))
                .ThenBy(x => x.Term.SourceTerm ?? "", StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Term.SenseId ?? "", StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Term.TermId ?? "", StringComparer.Ordinal)
                .ThenBy(x => x.Term.TargetTerm ?? "", StringComparer.Ordinal)
                .ToList();

            int budget = optionalTokenBudget < 0 ? 0 : optionalTokenBudget;
            long usedOptional = 0;
            int omitted = 0;
            var optionalTerms = new List<GlossaryTerm>();
            for (int i = 0; i < ordered.Count; i++)
            {
                int cost = EstimateTermTokens(ordered[i].Term);
                if (usedOptional + cost > budget)
                {
                    omitted = ordered.Count - i;
                    break;
                }
                usedOptional += cost;
                optionalTerms.Add(ordered[i].Term);
            }

            selection.Mandatory = mandatory;
            selection.Terms.AddRange(mandatory);
            selection.Terms.AddRange(optionalTerms);
            int total = 0;
            foreach (GlossaryTerm term in selection.Terms) total += EstimateTermTokens(term);
            selection.EstimatedTokens = total;
            if (omitted > 0)
            {
                selection.Warnings.Add("optionalTermsOmitted:" + omitted + " (optionalTokenBudget=" + budget + " tokens)");
            }
            return selection;
        }

        // ---------------------------------------------------------------- helpers

        private sealed class ScoredTerm
        {
            public GlossaryTerm Term;
            public int Score;
        }

        private static int StatusRank(string status)
        {
            if (string.Equals(status ?? "", GlossaryStatuses.Locked, StringComparison.OrdinalIgnoreCase)) return 0;
            if (string.Equals(status ?? "", GlossaryStatuses.Approved, StringComparison.OrdinalIgnoreCase)) return 1;
            if (string.Equals(status ?? "", GlossaryStatuses.Candidate, StringComparison.OrdinalIgnoreCase)) return 2;
            return 3;
        }

        private static int EstimateTermTokens(GlossaryTerm term)
        {
            if (term == null) return 0;
            var sb = new StringBuilder();
            sb.Append(term.SourceTerm ?? "").Append('\n');
            sb.Append(term.TargetTerm ?? "").Append('\n');
            sb.Append(term.SenseId ?? "").Append('\n');
            sb.Append(term.Definition ?? "").Append('\n');
            sb.Append(term.Domain ?? "").Append('\n');
            sb.Append(term.UsageCondition ?? "").Append('\n');
            sb.Append(term.Status ?? "");
            return TokenEstimator.EstimateTokens(sb.ToString());
        }

        private static void AppendBlock(StringBuilder sb, string text, HashSet<string> unitTokens)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(text);
            AddSemanticTokens(text, unitTokens);
        }

        private static bool IsCjkLetter(char c)
        {
            if (c < 0x2E80) return false;
            bool inRange = (c >= 0x2E80 && c <= 0x9FFF)
                || (c >= 0xF900 && c <= 0xFAFF)
                || (c >= 0x3040 && c <= 0x30FF)
                || (c >= 0xAC00 && c <= 0xD7AF);
            return inRange && char.IsLetter(c);
        }

        private static bool ContainsCjkLetter(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < text.Length; i++)
            {
                if (IsCjkLetter(text[i])) return true;
            }
            return false;
        }

        private static bool IsWordChar(char c)
        {
            return char.IsLetterOrDigit(c);
        }

        /// <summary>语义检索用的轻量分词：拉丁词按连续字母数字（小写、去停用词、长度>=2）；CJK 连续串按二元字符组（去含高频虚词的组）。</summary>
        private static void AddSemanticTokens(string text, HashSet<string> into)
        {
            if (string.IsNullOrEmpty(text) || into == null) return;
            int i = 0;
            while (i < text.Length)
            {
                char c = text[i];
                if (IsCjkLetter(c))
                {
                    int start = i;
                    while (i < text.Length && IsCjkLetter(text[i])) i++;
                    int length = i - start;
                    if (length == 1)
                    {
                        into.Add(text.Substring(start, 1));
                    }
                    else
                    {
                        for (int j = start; j + 1 < i; j++)
                        {
                            if (CjkStopChars.IndexOf(text[j]) >= 0 || CjkStopChars.IndexOf(text[j + 1]) >= 0) continue;
                            into.Add(text.Substring(j, 2).ToLowerInvariant());
                        }
                    }
                }
                else if (char.IsLetterOrDigit(c))
                {
                    int start = i;
                    while (i < text.Length && !IsCjkLetter(text[i]) && char.IsLetterOrDigit(text[i])) i++;
                    if (i == start) { i++; continue; }
                    string word = text.Substring(start, i - start).ToLowerInvariant();
                    if (word.Length >= 2 && !StopWords.Contains(word)) into.Add(word);
                }
                else
                {
                    i++;
                }
            }
        }
    }
}
