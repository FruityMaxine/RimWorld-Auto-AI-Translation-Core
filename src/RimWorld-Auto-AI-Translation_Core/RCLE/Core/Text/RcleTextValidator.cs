using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Rcle.Core.Text
{
    public sealed class TextValidationResult
    {
        public bool IsValid { get; set; }
        public List<string> Issues { get; set; } = new List<string>();
        public bool LooksUntranslated { get; set; }
        public bool HasWarnings { get; set; }
    }

    /// <summary>
    /// Strict post-translation validation of the protected RimWorld syntax. Any validator issue
    /// causes the item to be rejected instead of being written to a language file.
    /// </summary>
    public static class RcleTextValidator
    {
        public static readonly Regex BracketTokenRegex = new Regex(@"(\{[^{}\r\n]+\}|\[[^\[\]\r\n]+\])", RegexOptions.Compiled);
        public static readonly Regex FormatArgumentRegex = new Regex(@"\{(\d+)(?:,[^{}:]+)?(?::[^{}]+)?\}", RegexOptions.Compiled);
        public static readonly Regex XmlTagRegex = new Regex(@"</?[A-Za-z][^<>\r\n]*>", RegexOptions.Compiled);
        private static readonly Regex XmlTagNameRegex = new Regex(@"^<\s*(/?)\s*([A-Za-z][A-Za-z0-9_:.\-]*)", RegexOptions.Compiled);
        public static readonly Regex ValidKeyRegex = new Regex(@"^[A-Za-z_][A-Za-z0-9_\-\.]*$", RegexOptions.Compiled);

        public static List<string> ExtractBracketTokens(string text)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(text)) return list;
            foreach (Match m in BracketTokenRegex.Matches(text)) list.Add(m.Value);
            return list;
        }

        public static List<string> ExtractXmlTags(string text)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(text)) return list;
            foreach (Match m in XmlTagRegex.Matches(text)) list.Add(m.Value);
            return list;
        }

        /// <summary>
        /// Returns the literal "ruleName->" prefixes that must survive translation
        /// (RulePackDef grammar lines). Only the part before the first arrow is protected.
        /// </summary>
        public static List<string> ExtractRulePrefixes(string source)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(source)) return result;
            foreach (string rawLine in source.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                int idx = rawLine.IndexOf("->", StringComparison.Ordinal);
                if (idx <= 0) continue;
                string left = rawLine.Substring(0, idx + 2).TrimStart();
                if (left.Length <= 2) continue;
                // Only protect grammar-rule-looking left sides; arrows in ordinary prose are ignored.
                string name = left.Substring(0, left.Length - 2).Trim();
                if (!Regex.IsMatch(name, @"^[A-Za-z0-9_.\-]+$")) continue;
                result.Add(left);
            }
            return result;
        }

        public static TextValidationResult Validate(string source, string translation, string targetLanguageCode = "zh-CN")
        {
            var result = new TextValidationResult();
            source = source ?? "";
            if (string.IsNullOrWhiteSpace(translation))
            {
                result.Issues.Add("emptyTranslation");
                result.IsValid = false;
                return result;
            }

            foreach (char c in translation)
            {
                if (c < 0x20 && c != '\n' && c != '\r' && c != '\t')
                {
                    result.Issues.Add("controlCharacter");
                    break;
                }
            }

            CompareMultiset(ExtractBracketTokens(source), ExtractBracketTokens(translation), result.Issues, "bracketToken");
            CompareMultiset(ExtractXmlTags(source), ExtractXmlTags(translation), result.Issues, "xmlTag");

            // Tag nesting must stay well-formed after translation.
            if (!IsBalancedXml(translation)) result.Issues.Add("xmlTagNotBalanced");

            // Any leftover '<' after removing recognised tags is a malformed XML fragment.
            string withoutTags = XmlTagRegex.Replace(translation, "");
            if (withoutTags.IndexOf('<') >= 0) result.Issues.Add("malformedXmlTag");

            // RulePackDef grammar prefixes (left of "->") must be retained exactly.
            var prefixes = ExtractRulePrefixes(source);
            foreach (var prefix in prefixes.Distinct(StringComparer.Ordinal))
            {
                int required = prefixes.Count(p => p == prefix);
                int actual = CountOccurrences(translation, prefix);
                if (actual < required)
                {
                    result.Issues.Add("rulePrefixMissing:" + prefix);
                }
            }

            // Format argument tokens are already covered by bracket tokens; this adds a readable reason.
            CompareMultiset(
                FormatArgumentRegex.Matches(source).Cast<Match>().Select(m => m.Value).ToList(),
                FormatArgumentRegex.Matches(translation).Cast<Match>().Select(m => m.Value).ToList(),
                result.Issues, "formatArgument");

            result.LooksUntranslated = LooksUntranslated(source, translation, targetLanguageCode);
            if (result.LooksUntranslated) result.HasWarnings = true;
            result.IsValid = result.Issues.Count == 0;
            return result;
        }

        private static int CountOccurrences(string text, string needle)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(needle)) return 0;
            int count = 0, idx = 0;
            while ((idx = text.IndexOf(needle, idx, StringComparison.Ordinal)) >= 0)
            {
                count++;
                idx += needle.Length;
            }
            return count;
        }

        private static void CompareMultiset(List<string> expected, List<string> actual, List<string> issues, string label)
        {
            var exp = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var t in expected) exp[t] = exp.ContainsKey(t) ? exp[t] + 1 : 1;
            var act = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var t in actual) act[t] = act.ContainsKey(t) ? act[t] + 1 : 1;

            foreach (var kv in exp)
            {
                int have;
                act.TryGetValue(kv.Key, out have);
                if (have < kv.Value) issues.Add(label + "Missing:" + Abbrev(kv.Key));
            }
            foreach (var kv in act)
            {
                int need;
                exp.TryGetValue(kv.Key, out need);
                if (kv.Value > need) issues.Add(label + "Unexpected:" + Abbrev(kv.Key));
            }
        }

        private static bool IsBalancedXml(string text)
        {
            var stack = new Stack<string>();
            foreach (Match m in XmlTagRegex.Matches(text))
            {
                string tag = m.Value;
                var nm = XmlTagNameRegex.Match(tag);
                if (!nm.Success) continue;
                bool closing = nm.Groups[1].Value == "/";
                string name = nm.Groups[2].Value.ToLowerInvariant();
                if (closing)
                {
                    if (stack.Count == 0 || stack.Peek() != name) return false;
                    stack.Pop();
                }
                else
                {
                    if (tag.EndsWith("/>", StringComparison.Ordinal)) continue;
                    stack.Push(name);
                }
            }
            return stack.Count == 0;
        }

        private static bool LooksUntranslated(string source, string translation, string targetLanguageCode)
        {
            if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(translation)) return false;
            if (!string.Equals(source.Trim(), translation.Trim(), StringComparison.Ordinal)) return false;
            int asciiLetters = 0;
            foreach (char c in source)
            {
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')) asciiLetters++;
            }
            return asciiLetters >= 3;
        }

        public static bool IsValidTranslationKey(string key)
        {
            return !string.IsNullOrEmpty(key) && ValidKeyRegex.IsMatch(key);
        }

        private static string Abbrev(string s)
        {
            if (s == null) return "";
            return s.Length <= 40 ? s : s.Substring(0, 40) + "…";
        }
    }
}
