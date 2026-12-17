using System;
using System.Collections.Generic;

namespace Rcle.Core.Models
{
    /// <summary>
    /// Language definition used by the RCLE pipeline. New target languages can be added without
    /// changing engine code by supplying another spec (folder name, prompt rules, name).
    /// </summary>
    public sealed class TargetLanguageSpec
    {
        public string Code { get; set; }
        public string FolderName { get; set; }
        public string EnglishName { get; set; }
        public string NativeName { get; set; }
        public string PromptRules { get; set; }
        public bool IsChineseVariant { get; set; }
        public string LegacyTargetLanguage { get; set; }
        public string ScriptHint { get; set; }
    }

    public static class TargetLanguages
    {
        public static readonly TargetLanguageSpec SimplifiedChinese = new TargetLanguageSpec
        {
            Code = "zh-CN",
            FolderName = "ChineseSimplified",
            EnglishName = "Simplified Chinese",
            NativeName = "简体中文",
            IsChineseVariant = true,
            LegacyTargetLanguage = "Simplified",
            ScriptHint = "Use Simplified Chinese (zh-CN) characters.",
            PromptRules = "Use Mainland Simplified Chinese (zh-CN). When the source is in another Chinese variant, convert terminology to Mainland usage (e.g. 质量、信息、激活、菜单、程序). Keep proper names consistent with the mod glossary; do not apply Traditional Chinese conversions."
        };

        public static readonly TargetLanguageSpec TraditionalChinese = new TargetLanguageSpec
        {
            Code = "zh-TW",
            FolderName = "ChineseTraditional",
            EnglishName = "Traditional Chinese",
            NativeName = "繁體中文",
            IsChineseVariant = true,
            LegacyTargetLanguage = "Traditional",
            ScriptHint = "Use Traditional Chinese (zh-TW) characters.",
            PromptRules = "Use Traditional Chinese (zh-TW). When the source is in another Chinese variant, convert terminology to Taiwan usage (e.g. 品質、訊息、啟動、選單、程式). Keep proper names consistent with the mod glossary."
        };

        public static readonly TargetLanguageSpec English = new TargetLanguageSpec
        {
            Code = "en",
            FolderName = "English",
            EnglishName = "English",
            NativeName = "English",
            LegacyTargetLanguage = "English",
            ScriptHint = "Use natural English.",
            PromptRules = "Use natural English suitable for RimWorld."
        };

        private static readonly List<TargetLanguageSpec> All = new List<TargetLanguageSpec>
        {
            SimplifiedChinese, TraditionalChinese, English
        };

        public static TargetLanguageSpec Get(string codeOrFolderOrLegacy)
        {
            if (string.IsNullOrWhiteSpace(codeOrFolderOrLegacy)) return SimplifiedChinese;
            string v = codeOrFolderOrLegacy.Trim();
            foreach (var spec in All)
            {
                if (string.Equals(spec.Code, v, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(spec.FolderName, v, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(spec.EnglishName, v, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(spec.LegacyTargetLanguage, v, StringComparison.OrdinalIgnoreCase))
                {
                    return spec;
                }
            }
            return null;
        }

        public static TargetLanguageSpec GetOrDefault(string codeOrFolderOrLegacy)
        {
            return Get(codeOrFolderOrLegacy) ?? SimplifiedChinese;
        }

        public static IReadOnlyList<TargetLanguageSpec> GetAll()
        {
            return All;
        }

        /// <summary>Register or replace a language definition (for future languages / tests).</summary>
        public static void Register(TargetLanguageSpec spec)
        {
            if (spec == null || string.IsNullOrWhiteSpace(spec.Code)) return;
            for (int i = 0; i < All.Count; i++)
            {
                if (string.Equals(All[i].Code, spec.Code, StringComparison.OrdinalIgnoreCase))
                {
                    All[i] = spec;
                    return;
                }
            }
            All.Add(spec);
        }
    }
}
