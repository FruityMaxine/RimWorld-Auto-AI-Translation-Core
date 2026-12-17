// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Rcle.Core.Models;
using Rcle.Core.Util;

namespace Rcle.Core.Context
{
    /// <summary>
    /// 题材关键词匹配器。英文（含数字/符号）关键词使用“词边界 + 大小写不敏感”的正则：
    /// "lord" 不会命中 "landlord" 或 "lordship"，但会命中 "lord's"；
    /// 关键词中的空格/连字符/下划线互通（"sci-fi" 可命中 "sci fi" / "sci_fi"）。
    /// 含非 ASCII（中文等）的关键词按大小写不敏感的子串匹配。
    /// </summary>
    public static class ProfileKeywordMatcher
    {
        private static readonly Dictionary<string, Regex> RegexCache = new Dictionary<string, Regex>(StringComparer.Ordinal);
        private static readonly object CacheLock = new object();

        public static bool Contains(string text, string keyword)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrWhiteSpace(keyword)) return false;
            string key = keyword.Trim();
            if (key.Length == 0) return false;
            if (!IsAscii(key)) return text.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0;

            Regex regex;
            lock (CacheLock)
            {
                if (!RegexCache.TryGetValue(key, out regex))
                {
                    regex = new Regex(BuildPattern(key), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                    RegexCache[key] = regex;
                }
            }
            return regex.IsMatch(text);
        }

        public static bool IsAscii(string value)
        {
            if (string.IsNullOrEmpty(value)) return true;
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] > 127) return false;
            }
            return true;
        }

        private static string BuildPattern(string keyword)
        {
            var tokens = new List<string>();
            var current = new StringBuilder();
            for (int i = 0; i < keyword.Length; i++)
            {
                char c = keyword[i];
                if (c == ' ' || c == '\t' || c == '-' || c == '_')
                {
                    if (current.Length > 0)
                    {
                        tokens.Add(current.ToString());
                        current.Length = 0;
                    }
                }
                else
                {
                    current.Append(c);
                }
            }
            if (current.Length > 0) tokens.Add(current.ToString());
            if (tokens.Count == 0) return "(?!)";

            var pattern = new StringBuilder("(?<![A-Za-z0-9_])");
            for (int i = 0; i < tokens.Count; i++)
            {
                if (i > 0) pattern.Append("[\\s\\-_]+");
                pattern.Append(Regex.Escape(tokens[i]));
            }
            pattern.Append("(?![A-Za-z0-9_])");
            return pattern.ToString();
        }

        /// <summary>
        /// 把 DefName / 类型名（如 "NeuralStack"、"FTLDrive"、"neural_stack"）拆成便于关键词匹配的文本
        /// （"Neural Stack"、"FTL Drive"、"neural stack"）。只用于规则匹配，不改变任何输出标识。
        /// </summary>
        public static string SplitIdentifierForMatching(string identifier)
        {
            if (string.IsNullOrEmpty(identifier)) return "";
            var sb = new StringBuilder(identifier.Length + 8);
            for (int i = 0; i < identifier.Length; i++)
            {
                char c = identifier[i];
                if (c == '_' || c == '-' || c == '.')
                {
                    sb.Append(' ');
                    continue;
                }

                if (i > 0 && sb.Length > 0 && sb[sb.Length - 1] != ' ')
                {
                    char prev = identifier[i - 1];
                    bool prevSeparator = prev == '_' || prev == '-' || prev == '.';
                    if (!prevSeparator)
                    {
                        bool split = false;
                        if (char.IsUpper(c) && (char.IsLower(prev) || char.IsDigit(prev))) split = true;
                        else if (char.IsUpper(c) && char.IsUpper(prev) && i + 1 < identifier.Length && char.IsLower(identifier[i + 1])) split = true;
                        else if (char.IsDigit(c) != char.IsDigit(prev) && (char.IsLetter(c) || char.IsLetter(prev))) split = true;
                        if (split) sb.Append(' ');
                    }
                }
                sb.Append(c);
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// 由本地元数据 + 可选的工坊元数据与 AI 建议构建 ModProfile。
    /// rules.v1 的推断完全基于 <see cref="ProfileRuleLexicon"/> 的显式词表（可审计、可测试）：
    /// - 只有命中规则才写字段，没有证据时字段保持空字符串/空数组（不使用 "neutral" 占位）；
    /// - Genre 允许同时有多个题材 slug；字段冲突时按命中关键词数量取胜，并列取词表中优先级高者；
    /// - SourceMetadata 只记录实际用到的证据来源（About.xml / README / CHANGELOG / steam_workshop / Defs / rules.*）；
    /// - Confidence 是证据可用性的加权和（见 Weight* 常量），不是“猜对概率”；
    /// - 传入 ProfileSuggestion 时只填规则留空的字段（Genre 仅在规则 Genre 为空时采用），
    ///   MajorConcepts / SpecialTerminology 追加并去重；规则已有证据的字段永不被覆盖。
    /// </summary>
    public static class ModProfileBuilder
    {
        public const string RulesVersion = "rules.v1";
        public const string RulesWithSuggestionVersion = "rules.v1+ai_suggestion";
        public const string NeutralTranslationStyle = "以本 Mod 原文语境为准，术语与专有名词以本 Mod 的 glossary 为准；不使用全局科幻或题材假设。";
        public const string AboutSourceName = "About.xml";
        public const string SteamSourceName = "steam_workshop";
        public const string DefsSourceName = "Defs";

        // Confidence 证据权重（合计 1.0）。规则命中与建议都只在其真正贡献了内容时计入。
        public const double WeightAbout = 0.20;
        public const double WeightReadme = 0.15;
        public const double WeightOtherDocuments = 0.05;
        public const double WeightSteam = 0.20;
        public const double WeightDefs = 0.15;
        public const double WeightRules = 0.15;
        public const double WeightSuggestion = 0.10;

        /// <summary>规则匹配时最多拼接的字符数（防止超长 README 拖慢扫描）。</summary>
        public const int MaxEvidenceTextChars = 64 * 1024;
        /// <summary>profile.Description / WorkshopDescription 的最大字符数。</summary>
        public const int MaxDescriptionChars = 4000;
        /// <summary>profile.ReadmeExcerpt 的最大字符数。</summary>
        public const int MaxReadmeExcerptChars = 2000;
        /// <summary>规则推断的 MajorConcepts 最多条数（Suggestion 追加不受此限）。</summary>
        public const int MaxRuleConcepts = 24;

        /// <summary>
        /// 构建 ModProfile。local 为空时返回最小可用对象（空字段、低置信度），不抛异常。
        /// gameVersion 目前仅作 API 兼容保留（规则词表不依赖版本）。
        /// </summary>
        public static ModProfile Build(LocalModMetadata local, WorkshopMetadata workshop = null, ProfileSuggestion suggestion = null, string gameVersion = "1.7")
        {
            if (local == null) local = new LocalModMetadata();

            var profile = new ModProfile();
            profile.SchemaVersion = 1;
            profile.PackageId = Text(local.PackageId).Trim();
            profile.ModName = Text(local.Name).Trim();
            if (profile.ModName.Length == 0) profile.ModName = DirectoryNameFromRoot(local.RootDir);
            profile.Author = Text(local.Author).Trim();
            profile.ModVersion = Text(local.ModVersion).Trim();

            string workshopId = workshop != null ? Text(workshop.WorkshopId).Trim() : "";
            if (workshopId.Length == 0) workshopId = Text(local.PublishedFileId).Trim();
            profile.WorkshopId = workshopId;
            profile.GeneratedBy = RulesVersion;

            var extraDocs = CollectExtraDocuments(local);
            bool aboutEvidence = HasAboutEvidence(local);
            bool readmeEvidence = !string.IsNullOrWhiteSpace(local.ReadmeText);
            bool changelogEvidence = !string.IsNullOrWhiteSpace(local.ChangelogText);
            bool steamEvidence = HasWorkshopEvidence(workshop);
            bool defsEvidence = HasDefsEvidence(local);

            string evidenceText = BuildEvidenceText(local, workshop, extraDocs);

            // ---- Genre（多标签）：按命中数量降序，再按词表优先级升序 ----
            var genreHits = new List<GenreHit>();
            for (int i = 0; i < ProfileRuleLexicon.GenreRules.Count; i++)
            {
                ProfileGenreRule rule = ProfileRuleLexicon.GenreRules[i];
                int hits = CountKeywordHits(evidenceText, rule.Keywords);
                if (hits > 0) genreHits.Add(new GenreHit { Rule = rule, Hits = hits });
            }
            genreHits.Sort(delegate(GenreHit a, GenreHit b)
            {
                int c = b.Hits.CompareTo(a.Hits);
                return c != 0 ? c : a.Rule.Priority.CompareTo(b.Rule.Priority);
            });
            var genres = new List<string>();
            for (int i = 0; i < genreHits.Count; i++) AddUniqueIgnoreCase(genres, genreHits[i].Rule.Genre.Trim().ToLowerInvariant());
            profile.Genre = genres;

            // ---- 字段规则：每个字段取命中数量最多的规则，并列取 Priority 小者 ----
            var winners = new Dictionary<string, ProfileFieldRule>(StringComparer.Ordinal);
            var winnerHits = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < ProfileRuleLexicon.FieldRules.Count; i++)
            {
                ProfileFieldRule rule = ProfileRuleLexicon.FieldRules[i];
                int hits = CountKeywordHits(evidenceText, rule.Keywords);
                if (hits <= 0) continue;
                ProfileFieldRule existing;
                int existingHits = 0;
                bool haveExisting = winners.TryGetValue(rule.Field, out existing) && winnerHits.TryGetValue(rule.Field, out existingHits);
                if (!haveExisting || hits > existingHits || (hits == existingHits && rule.Priority < existing.Priority))
                {
                    winners[rule.Field] = rule;
                    winnerHits[rule.Field] = hits;
                }
            }

            // ---- MajorConcepts（规则） ----
            var concepts = new List<string>();
            for (int i = 0; i < ProfileRuleLexicon.ConceptRules.Count && concepts.Count < MaxRuleConcepts; i++)
            {
                ProfileConceptRule rule = ProfileRuleLexicon.ConceptRules[i];
                if (!AnyKeywordHit(evidenceText, rule.Keywords)) continue;
                AddUniqueIgnoreCase(concepts, rule.Concept);
            }
            profile.MajorConcepts = concepts;

            // ---- SourceMetadata + 字段赋值 ----
            var sources = new List<string>();
            if (aboutEvidence) AddSource(sources, AboutSourceName);
            if (readmeEvidence) AddSource(sources, ResolvePrimarySourceName(local, "README", "README.md"));
            if (changelogEvidence) AddSource(sources, ResolvePrimarySourceName(local, "CHANGELOG", "CHANGELOG.md"));
            for (int i = 0; i < extraDocs.Count; i++) AddSource(sources, extraDocs[i].Key);
            if (steamEvidence) AddSource(sources, SteamSourceName);
            if (defsEvidence) AddSource(sources, DefsSourceName);

            bool rulesHit = false;
            if (genres.Count > 0)
            {
                rulesHit = true;
                AddSource(sources, ProfileRuleSources.Genre);
            }

            string[] fieldOrder =
            {
                ProfileRuleFields.Technology, ProfileRuleFields.Era, ProfileRuleFields.World,
                ProfileRuleFields.Social, ProfileRuleFields.Military, ProfileRuleFields.Religion
            };
            for (int i = 0; i < fieldOrder.Length; i++)
            {
                ProfileFieldRule winner;
                if (!winners.TryGetValue(fieldOrder[i], out winner)) continue;
                AssignField(profile, fieldOrder[i], winner.Value);
                AddSource(sources, ProfileRuleLexicon.GetFieldSource(fieldOrder[i]));
                rulesHit = true;
            }
            if (concepts.Count > 0)
            {
                rulesHit = true;
                AddSource(sources, ProfileRuleSources.Concept);
            }

            // ---- 其余字段 ----
            profile.SpecialTerminology = new List<string>();
            profile.TranslationStyle = NeutralTranslationStyle;
            profile.Description = Truncate(Text(local.Description).Trim(), MaxDescriptionChars);
            profile.WorkshopDescription = workshop != null ? Truncate(Text(workshop.Description).Trim(), MaxDescriptionChars) : "";
            profile.ReadmeExcerpt = Truncate(Text(local.ReadmeText).Trim(), MaxReadmeExcerptChars);
            profile.Dependencies = CloneDependencies(local.Dependencies);
            profile.LocalFingerprint = Text(local.SourceFingerprint);
            profile.WorkshopFingerprint = ComputeWorkshopFingerprint(workshop);
            profile.Factions = new List<string>();
            profile.Races = new List<string>();
            profile.Organizations = new List<string>();
            profile.ImportantCharacters = new List<string>();
            profile.HumanEditedFields = new List<string>();
            profile.SourceMetadata = sources;

            // ---- 合并 ProfileSuggestion：只补空；MajorConcepts/SpecialTerminology 追加去重 ----
            bool suggestionApplied = false;
            if (suggestion != null)
            {
                if (profile.Genre.Count == 0 && suggestion.Genre != null)
                {
                    List<string> suggestedGenres = NormalizeSuggestedGenres(suggestion.Genre);
                    if (suggestedGenres.Count > 0)
                    {
                        profile.Genre = suggestedGenres;
                        suggestionApplied = true;
                    }
                }
                if (string.IsNullOrWhiteSpace(profile.HistoricalEra) && !string.IsNullOrWhiteSpace(suggestion.HistoricalEra))
                {
                    profile.HistoricalEra = suggestion.HistoricalEra.Trim();
                    suggestionApplied = true;
                }
                if (string.IsNullOrWhiteSpace(profile.TechnologyLevel) && !string.IsNullOrWhiteSpace(suggestion.TechnologyLevel))
                {
                    profile.TechnologyLevel = suggestion.TechnologyLevel.Trim();
                    suggestionApplied = true;
                }
                if (string.IsNullOrWhiteSpace(profile.WorldSetting) && !string.IsNullOrWhiteSpace(suggestion.WorldSetting))
                {
                    profile.WorldSetting = suggestion.WorldSetting.Trim();
                    suggestionApplied = true;
                }
                if (string.IsNullOrWhiteSpace(profile.SocialStructure) && !string.IsNullOrWhiteSpace(suggestion.SocialStructure))
                {
                    profile.SocialStructure = suggestion.SocialStructure.Trim();
                    suggestionApplied = true;
                }
                if (string.IsNullOrWhiteSpace(profile.MilitarySystem) && !string.IsNullOrWhiteSpace(suggestion.MilitarySystem))
                {
                    profile.MilitarySystem = suggestion.MilitarySystem.Trim();
                    suggestionApplied = true;
                }
                if (string.IsNullOrWhiteSpace(profile.ReligiousSystem) && !string.IsNullOrWhiteSpace(suggestion.ReligiousSystem))
                {
                    profile.ReligiousSystem = suggestion.ReligiousSystem.Trim();
                    suggestionApplied = true;
                }
                if (string.IsNullOrWhiteSpace(profile.TranslationStyle) && !string.IsNullOrWhiteSpace(suggestion.TranslationStyle))
                {
                    profile.TranslationStyle = suggestion.TranslationStyle.Trim();
                    suggestionApplied = true;
                }
                if (AppendMissing(profile.MajorConcepts, suggestion.MajorConcepts)) suggestionApplied = true;
                if (AppendMissing(profile.SpecialTerminology, suggestion.SpecialTerminology)) suggestionApplied = true;
            }

            if (suggestionApplied)
            {
                profile.GeneratedBy = RulesWithSuggestionVersion;
                AddSource(profile.SourceMetadata, ProfileRuleSources.Suggestion);
            }

            // ---- Confidence：证据可用性加权（suggestion 只有在真正补入内容时计入） ----
            double confidence = 0.0;
            if (aboutEvidence) confidence += WeightAbout;
            if (readmeEvidence) confidence += WeightReadme;
            if (changelogEvidence || extraDocs.Count > 0) confidence += WeightOtherDocuments;
            if (steamEvidence) confidence += WeightSteam;
            if (defsEvidence) confidence += WeightDefs;
            if (rulesHit) confidence += WeightRules;
            if (suggestionApplied) confidence += WeightSuggestion;
            if (confidence < 0.0) confidence = 0.0;
            if (confidence > 1.0) confidence = 1.0;
            profile.Confidence = Math.Round(confidence, 3);

            return profile;
        }

        private sealed class GenreHit
        {
            public ProfileGenreRule Rule;
            public int Hits;
        }

        private static void AssignField(ModProfile profile, string field, string value)
        {
            if (string.Equals(field, ProfileRuleFields.Technology, StringComparison.Ordinal)) profile.TechnologyLevel = value;
            else if (string.Equals(field, ProfileRuleFields.Era, StringComparison.Ordinal)) profile.HistoricalEra = value;
            else if (string.Equals(field, ProfileRuleFields.World, StringComparison.Ordinal)) profile.WorldSetting = value;
            else if (string.Equals(field, ProfileRuleFields.Social, StringComparison.Ordinal)) profile.SocialStructure = value;
            else if (string.Equals(field, ProfileRuleFields.Military, StringComparison.Ordinal)) profile.MilitarySystem = value;
            else if (string.Equals(field, ProfileRuleFields.Religion, StringComparison.Ordinal)) profile.ReligiousSystem = value;
        }

        // ------------------------------------------------------------------ 证据收集

        private static bool HasAboutEvidence(LocalModMetadata local)
        {
            if (!string.IsNullOrWhiteSpace(local.Description)) return true;
            if (!string.IsNullOrWhiteSpace(local.Author)) return true;
            if (!string.IsNullOrWhiteSpace(local.ModVersion)) return true;
            if (local.SupportedVersions != null && local.SupportedVersions.Count > 0) return true;
            if (local.Dependencies != null && local.Dependencies.Count > 0) return true;
            string pkg = Text(local.PackageId).Trim();
            if (!string.IsNullOrWhiteSpace(local.Name) && pkg.Length > 0 && !pkg.StartsWith("unknown.", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static bool HasWorkshopEvidence(WorkshopMetadata workshop)
        {
            if (workshop == null) return false;
            if (!string.IsNullOrWhiteSpace(workshop.Title)) return true;
            if (!string.IsNullOrWhiteSpace(workshop.Description)) return true;
            if (workshop.Tags != null && workshop.Tags.Count > 0) return true;
            if (!string.IsNullOrWhiteSpace(workshop.CreatorSteamId)) return true;
            if (!string.IsNullOrWhiteSpace(workshop.AuthorName)) return true;
            if (workshop.TimeUpdatedUnix > 0) return true;
            return false;
        }

        private static bool HasDefsEvidence(LocalModMetadata local)
        {
            if (local.DefNameSamples != null && local.DefNameSamples.Count > 0) return true;
            if (local.DefTypeCounts != null && local.DefTypeCounts.Count > 0) return true;
            if (local.DefFilePaths != null && local.DefFilePaths.Count > 0) return true;
            return false;
        }

        private static List<KeyValuePair<string, string>> CollectExtraDocuments(LocalModMetadata local)
        {
            var result = new List<KeyValuePair<string, string>>();
            if (local.ExtraDocuments == null || local.ExtraDocuments.Count == 0) return result;
            var keys = new List<string>();
            foreach (KeyValuePair<string, string> pair in local.ExtraDocuments)
            {
                if (string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value)) continue;
                keys.Add(pair.Key);
            }
            keys.Sort(delegate(string a, string b)
            {
                int c = StringComparer.OrdinalIgnoreCase.Compare(a, b);
                return c != 0 ? c : StringComparer.Ordinal.Compare(a, b);
            });
            for (int i = 0; i < keys.Count; i++) result.Add(new KeyValuePair<string, string>(keys[i], local.ExtraDocuments[keys[i]]));
            return result;
        }

        private static string BuildEvidenceText(LocalModMetadata local, WorkshopMetadata workshop, List<KeyValuePair<string, string>> extraDocs)
        {
            var sb = new StringBuilder();
            AppendEvidence(sb, Text(local.Name));
            AppendEvidence(sb, Text(local.Description));
            if (workshop != null)
            {
                AppendEvidence(sb, Text(workshop.Title));
                AppendEvidence(sb, Text(workshop.Description));
                if (workshop.Tags != null)
                {
                    for (int i = 0; i < workshop.Tags.Count; i++) AppendEvidence(sb, workshop.Tags[i]);
                }
            }
            if (local.DefNameSamples != null)
            {
                foreach (string key in local.DefNameSamples.Keys)
                {
                    AppendEvidence(sb, ProfileKeywordMatcher.SplitIdentifierForMatching(key));
                }
            }
            if (local.DefTypeCounts != null)
            {
                foreach (string key in local.DefTypeCounts.Keys)
                {
                    AppendEvidence(sb, ProfileKeywordMatcher.SplitIdentifierForMatching(key));
                }
            }
            AppendEvidence(sb, Text(local.ReadmeText));
            AppendEvidence(sb, Text(local.ChangelogText));
            for (int i = 0; i < extraDocs.Count; i++) AppendEvidence(sb, extraDocs[i].Value);
            return sb.ToString();
        }

        private static void AppendEvidence(StringBuilder sb, string text)
        {
            if (sb.Length >= MaxEvidenceTextChars) return;
            if (string.IsNullOrWhiteSpace(text)) return;
            int remaining = MaxEvidenceTextChars - sb.Length;
            string value = text.Trim();
            if (value.Length == 0) return;
            if (value.Length > remaining) value = value.Substring(0, remaining);
            sb.Append(value);
            sb.Append('\n');
        }

        // ------------------------------------------------------------------ 关键词命中

        private static int CountKeywordHits(string text, string[] keywords)
        {
            if (string.IsNullOrEmpty(text) || keywords == null || keywords.Length == 0) return 0;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int hits = 0;
            for (int i = 0; i < keywords.Length; i++)
            {
                string keyword = keywords[i];
                if (string.IsNullOrWhiteSpace(keyword)) continue;
                if (!seen.Add(keyword.Trim())) continue;
                if (ProfileKeywordMatcher.Contains(text, keyword)) hits++;
            }
            return hits;
        }

        private static bool AnyKeywordHit(string text, string[] keywords)
        {
            if (string.IsNullOrEmpty(text) || keywords == null) return false;
            for (int i = 0; i < keywords.Length; i++)
            {
                if (ProfileKeywordMatcher.Contains(text, keywords[i])) return true;
            }
            return false;
        }

        // ------------------------------------------------------------------ Suggestion

        private static List<string> NormalizeSuggestedGenres(List<string> genres)
        {
            var result = new List<string>();
            if (genres == null) return result;
            for (int i = 0; i < genres.Count; i++)
            {
                string genre = (genres[i] ?? "").Trim().ToLowerInvariant();
                if (genre.Length == 0) continue;
                AddUniqueIgnoreCase(result, genre);
            }
            return result;
        }

        private static bool AppendMissing(List<string> target, List<string> additions)
        {
            if (target == null || additions == null) return false;
            bool changed = false;
            for (int i = 0; i < additions.Count; i++)
            {
                string value = (additions[i] ?? "").Trim();
                if (value.Length == 0) continue;
                if (ContainsIgnoreCase(target, value)) continue;
                target.Add(value);
                changed = true;
            }
            return changed;
        }

        // ------------------------------------------------------------------ 杂项

        private static string ResolvePrimarySourceName(LocalModMetadata local, string stem, string fallback)
        {
            try
            {
                string root = local != null ? Text(local.RootDir).Trim() : "";
                if (root.Length > 0 && Directory.Exists(root))
                {
                    string[] files = Directory.GetFiles(root);
                    string best = null;
                    int bestRank = int.MaxValue;
                    for (int i = 0; i < files.Length; i++)
                    {
                        string name = Path.GetFileName(files[i]);
                        if (name.Length == 0) continue;
                        string extension = Path.GetExtension(name);
                        if (!string.Equals(extension, ".md", StringComparison.OrdinalIgnoreCase)
                            && !string.Equals(extension, ".txt", StringComparison.OrdinalIgnoreCase)) continue;
                        string baseName = Path.GetFileNameWithoutExtension(name);
                        bool isExact = string.Equals(baseName, stem, StringComparison.OrdinalIgnoreCase);
                        bool isPrefixed = baseName.StartsWith(stem, StringComparison.OrdinalIgnoreCase);
                        if (!isExact && !isPrefixed) continue;
                        int extRank = string.Equals(extension, ".md", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
                        int rank = (isExact ? 0 : 2) + extRank;
                        if (rank < bestRank || (rank == bestRank && string.Compare(name, best, StringComparison.OrdinalIgnoreCase) < 0))
                        {
                            best = name;
                            bestRank = rank;
                        }
                    }
                    if (best != null) return best;
                }
            }
            catch
            {
                // 枚举说明文档失败时退回通用名称。
            }
            return fallback;
        }

        private static string ComputeWorkshopFingerprint(WorkshopMetadata workshop)
        {
            if (workshop == null) return "";
            try
            {
                var sb = new StringBuilder();
                sb.Append(Text(workshop.WorkshopId).Trim()).Append('\n');
                sb.Append(Text(workshop.Title).Trim()).Append('\n');
                sb.Append(Text(workshop.Description).Trim()).Append('\n');
                if (workshop.Tags != null)
                {
                    for (int i = 0; i < workshop.Tags.Count; i++) sb.Append(workshop.Tags[i]).Append('\u001f');
                }
                sb.Append('\n').Append(workshop.TimeUpdatedUnix.ToString(CultureInfo.InvariantCulture));
                return RcleHashing.Sha256Hex(sb.ToString());
            }
            catch
            {
                return "";
            }
        }

        private static List<ModDependency> CloneDependencies(List<ModDependency> dependencies)
        {
            var result = new List<ModDependency>();
            if (dependencies == null) return result;
            for (int i = 0; i < dependencies.Count; i++)
            {
                ModDependency source = dependencies[i];
                if (source == null) continue;
                result.Add(new ModDependency
                {
                    PackageId = Text(source.PackageId),
                    DisplayName = Text(source.DisplayName),
                    SteamWorkshopUrl = Text(source.SteamWorkshopUrl)
                });
            }
            return result;
        }

        private static string DirectoryNameFromRoot(string rootDir)
        {
            try
            {
                string value = Text(rootDir).Trim();
                if (value.Length == 0) return "";
                value = value.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string name = Path.GetFileName(value);
                return name ?? "";
            }
            catch
            {
                return "";
            }
        }

        private static string Truncate(string value, int maxChars)
        {
            if (string.IsNullOrEmpty(value)) return "";
            if (maxChars <= 0) return "";
            if (value.Length <= maxChars) return value;
            int length = maxChars;
            if (length > 0 && char.IsHighSurrogate(value[length - 1])) length -= 1;
            return length <= 0 ? "" : value.Substring(0, length);
        }

        private static void AddSource(List<string> sources, string value)
        {
            if (sources == null || string.IsNullOrWhiteSpace(value)) return;
            string trimmed = value.Trim();
            if (ContainsIgnoreCase(sources, trimmed)) return;
            sources.Add(trimmed);
        }

        private static void AddUniqueIgnoreCase(List<string> list, string value)
        {
            if (list == null || string.IsNullOrWhiteSpace(value)) return;
            if (ContainsIgnoreCase(list, value)) return;
            list.Add(value);
        }

        private static bool ContainsIgnoreCase(List<string> list, string value)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static string Text(string value)
        {
            return value ?? "";
        }
    }
}
