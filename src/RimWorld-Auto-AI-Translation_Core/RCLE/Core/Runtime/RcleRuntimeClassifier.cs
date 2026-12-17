// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Rcle.Core.Text;

namespace Rcle.Core.Runtime
{
    /// <summary>Result of the runtime safety classification for one UI string.</summary>
    public sealed class RuntimeClassification
    {
        public bool IsTranslatable { get; set; }
        /// <summary>
        /// Machine readable reason: "ok" when translatable, otherwise e.g. "empty", "tooShort",
        /// "tooLong", "noLetters", "url", "filePath", "json", "tokensOnly", "markupOnly",
        /// "numericValue", "codeSnippet", "idStyle", "keyValueConfig".
        /// </summary>
        public string Reason { get; set; }
        /// <summary>Number-templated lookup key. Only set when <see cref="IsTranslatable"/> is true.</summary>
        public string TemplatedText { get; set; }
        /// <summary>Original numeric strings ("85", "30", "1,234.5", ...) in slot order for <see cref="RcleRuntimeClassifier.RestoreNumbers"/>.</summary>
        public List<string> NumberSlots { get; set; } = new List<string>();
    }

    /// <summary>
    /// Pure, synchronous safety filter + number templating for runtime UI strings.
    /// Nothing here touches the disk, the network or game state, so it can run on the main thread.
    /// The rules are intentionally conservative: they reject things that are certainly not natural
    /// language (numbers, paths, JSON, identifiers, code) and keep ordinary UI text, including
    /// mixed text with numbers ("Health: 85%"), placeholders ("Colonist {0} died.") and colour tags.
    /// </summary>
    public static class RcleRuntimeClassifier
    {
        public const int MinLength = 2;
        public const int MaxLength = 3000;

        private static readonly Regex WhitespaceRegex = new Regex(@"\s+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        // Original {token} / [token] spans are skipped; only bare numeric runs are templated.
        private static readonly Regex TokenOrNumberRegex = new Regex(
            @"(?<token>\{[^{}\r\n]+\}|\[[^\[\]\r\n]+\])|(?<number>\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex NumberSlotRegex = new Regex(@"\{num(\d+)\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        // ---------------------------------------------------------------- untranslatable detectors

        private static readonly Regex UrlRegex = new Regex(
            @"\b(?:https?|ftp|file|steam)://[^\s]+|\bwww\.[^\s]+",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private static readonly Regex DrivePathRegex = new Regex(@"(?<![A-Za-z0-9_])[A-Za-z]:[\\/]", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex UncPathRegex = new Regex(@"^\\\\[^\\\s]+\\", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        // File names with a known game/data extension, including wildcards such as "*.xml".
        private static readonly Regex FileExtensionRegex = new Regex(
            @"(?:^|[\s""'(\[])(?:\*|[A-Za-z0-9_\-]+(?:\.[A-Za-z0-9_\-]+)*)\.(?:xml|dll|cs|json|txt|png|jpg|jpeg|gif|bmp|tga|psd|ogg|wav|mp3|exe|config|log|csproj|sln|bat|cmd|ps1|sh|md|yaml|yml|ini|zip|rar|7z|pak|asset|bundle|mat|shader|pdb|deps)\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private static readonly Regex RelativeSlashPathRegex = new Regex(
            @"(?:^|[\s""'(\[])(?:[A-Za-z0-9_.\-]+/){3,}[A-Za-z0-9_.\-]+",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex RelativeBackslashPathRegex = new Regex(
            @"(?:^|[\s""'(\[])[A-Za-z0-9_.\-]+(?:\\[A-Za-z0-9_.\-]+)+",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex UnixRootPathRegex = new Regex(
            @"(?:^|[\s""'(\[])/(?:Assets|Users|home|var|usr|etc|opt|tmp|mnt|sdcard|data|storage|Library|System|Applications|Volumes)(?:/|\b)|^/(?:[A-Za-z0-9_.\-]+/)+[A-Za-z0-9_.\-]+",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex JsonPairRegex = new Regex(@"""[^""\r\n]{1,200}""\s*:", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex NumericArrayRegex = new Regex(@"^[\[\]\d\s,.\-+eE]+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private const string NumPattern = @"[-+]?(?:\d{1,3}(?:,\d{3})+|\d+)(?:\.\d+)?";
        private const string UnitPattern = @"(?:%|‰|℃|℉|°C|°F|°|km/h|kmh|mph|m/s²|m/s2|m/s|kg|mg|µg|ug|lb|lbs|oz|km|cm|mm|µm|um|nm|m|mi|ft|in|mL|ml|µL|µl|ms|sec|min|hr|h|s|d|kHz|MHz|GHz|Hz|[kKmMgGtT]i?[bB]|[kKmM]?[gG]|[kKmM]?[wW]h|[kKmM]?[wW]|[kKmM]?[vV]|[kKmM]?[aA]|rpm|bpm|px|fps|FPS|tps|TPS|kcal|cal|mAh|Wh|x|X)";

        private static readonly Regex NumericValueRegex = new Regex(
            "^" + NumPattern + @"(?:\s*" + UnitPattern + @")?(?:\s*/\s*" + NumPattern + @"(?:\s*" + UnitPattern + @")?)?$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex LabeledNumericRegex = new Regex(
            @"^(?:FPS|TPS|UPS|HP|MP|XP|DPS|AP|Ping|ping|fps|tps|ups|hp|mp|xp|dps|ap)\s*[:=]\s*" + NumPattern + @"(?:\s*" + UnitPattern + @")?(?:\s*/\s*" + NumPattern + @"(?:\s*" + UnitPattern + @")?)?$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex DimensionRegex = new Regex(
            "^" + NumPattern + @"\s*[x×]\s*" + NumPattern + @"(?:\s*" + UnitPattern + @")?$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex MultiplierRegex = new Regex(
            @"^[x×]\s*" + NumPattern + "$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex ClockTimeRegex = new Regex(
            @"^\d{1,2}:\d{2}(?::\d{2})?(?:\s*(?:AM|PM|am|pm))?$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex CodeCallRegex = new Regex(@"[A-Za-z_][A-Za-z0-9_.]*\s*\(\s*\)\s*;", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex StackFrameRegex = new Regex(@"(?m)^\s*at\s+[A-Za-z_][A-Za-z0-9_.`+<>]*\s*\(", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        // Stack-frame-like line without parentheses: "at Namespace.Type.Method" (must contain a dot).
        private static readonly Regex StackFrameDottedRegex = new Regex(@"(?m)^\s*at\s+[A-Za-z_][A-Za-z0-9_.`+<>]*\.[A-Za-z_][A-Za-z0-9_`]*(?:\s|$)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex AtMethodRegex = new Regex(@"\bat\s+[A-Za-z_][A-Za-z0-9_.`+<>]*\.[A-Za-z_][A-Za-z0-9_`]*\s*\(", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex LineStartCodeRegex = new Regex(
            @"(?m)^\s*(?:var|int|long|float|double|string|bool|void|public|private|protected|internal|static|using\s+[A-Za-z_]|namespace\s+[A-Za-z_]|class\s+[A-Za-z_]|struct\s+[A-Za-z_]|const\s+[A-Za-z_]|let\s+[A-Za-z_]|function\s+[A-Za-z_]|import\s+|export\s+|async\s+|await\s+|if\s*\(|for\s*\(|foreach\s*\(|while\s*\(|switch\s*\(|throw\s+|#include\b)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex ReturnLineRegex = new Regex(
            @"(?m)^\s*return(?:\s+(?:[A-Za-z_][A-Za-z0-9_.\[\]]*|\d+(?:\.\d+)?))?\s*(?:[+\-*/%<>=!&|;]|$)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex AssignmentRegex = new Regex(
            @"\b[A-Za-z_][A-Za-z0-9_.\[\]]*\s*(?:=|\+=|-=|\*=|/=)\s*[^;\r\n]+;",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex ReturnWithSemicolonRegex = new Regex(
            @"\breturn\s+(?:[^\r\n;]*[=+\-*/%<>!&|\]\)\[]|[A-Za-z_][A-Za-z0-9_.\[\]]*\s*;|[""'\d]|true\b|false\b|null\b|new\b)[^\r\n;]*;",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex GuidRegex = new Regex(
            @"^\{?[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}?$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex HexRegex = new Regex(@"^[0-9a-fA-F]{8,64}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex SimpleIdentifierRegex = new Regex(@"^[A-Za-z0-9_]+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex DottedIdentifierRegex = new Regex(@"^[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z0-9_]+)+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        // key=value / key: value line of a multi-line configuration block (value is a single token or quoted).
        private static readonly Regex ConfigLineRegex = new Regex(
            @"^[""']?[A-Za-z_][A-Za-z0-9_.\-]*[""']?\s*[:=]\s*(?:""[^""\r\n]*""|'[^'\r\n]*'|\S+)\s*$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        // ---------------------------------------------------------------- public API

        /// <summary>Trim + collapse every whitespace run (including line breaks) to a single space. Chinese text is untouched.</summary>
        public static string NormalizeText(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return WhitespaceRegex.Replace(text, " ").Trim();
        }

        /// <summary>Classify one runtime string. Never throws for null/empty/huge input.</summary>
        public static RuntimeClassification Classify(string text)
        {
            var result = new RuntimeClassification();
            string normalized = NormalizeText(text);
            if (normalized.Length == 0) { result.Reason = "empty"; return result; }
            if (normalized.Length < MinLength) { result.Reason = "tooShort"; return result; }
            if (normalized.Length > MaxLength) { result.Reason = "tooLong"; return result; }

            string raw = (text ?? "").Trim();
            string reason = FindUntranslatableReason(normalized, raw);
            if (reason != null)
            {
                result.Reason = reason;
                return result;
            }

            List<string> slots;
            result.TemplatedText = BuildTemplate(normalized, out slots);
            result.NumberSlots = slots;
            result.IsTranslatable = true;
            result.Reason = "ok";
            return result;
        }

        /// <summary>
        /// Builds the cache key: whitespace-normalized text with every bare numeric run replaced by
        /// "{num0}", "{num1}", ... (e.g. "Health: 85%" =&gt; "Health: {num0}%"). Existing {token} and
        /// [token] spans are copied verbatim and never templated.
        /// </summary>
        public static string TemplatedKey(string text, out int slotCount)
        {
            List<string> slots;
            string template = BuildTemplate(NormalizeText(text), out slots);
            slotCount = slots.Count;
            return template;
        }

        /// <summary>Replaces {numN} placeholders in a translated template with the numeric strings of the current call.</summary>
        public static string RestoreNumbers(string translationTemplate, IList<string> slots)
        {
            if (string.IsNullOrEmpty(translationTemplate)) return translationTemplate ?? "";
            if (slots == null || slots.Count == 0) return translationTemplate;
            return NumberSlotRegex.Replace(translationTemplate, delegate (Match m)
            {
                int index;
                if (!int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out index)) return m.Value;
                if (index < 0 || index >= slots.Count) return m.Value;
                return slots[index] ?? "";
            });
        }

        // ---------------------------------------------------------------- templating

        private static string BuildTemplate(string normalized, out List<string> slots)
        {
            var list = new List<string>();
            string template = TokenOrNumberRegex.Replace(normalized, delegate (Match m)
            {
                if (m.Groups["token"].Success) return m.Value;
                int index = list.Count;
                list.Add(m.Value);
                return "{num" + index.ToString(CultureInfo.InvariantCulture) + "}";
            });
            slots = list;
            return template;
        }

        // ---------------------------------------------------------------- detectors

        private static bool ContainsLetter(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsLetter(text[i])) return true;
            }
            return false;
        }

        private static string FindUntranslatableReason(string s, string raw)
        {
            if (!ContainsLetter(s)) return "noLetters";
            if (UrlRegex.IsMatch(s)) return "url";
            if (LooksLikePath(s)) return "filePath";
            if (LooksLikeJson(s)) return "json";
            string markup = DetectMarkupOnly(s);
            if (markup != null) return markup;
            if (LooksLikeNumericReading(s)) return "numericValue";
            if (LooksLikeCode(s, raw)) return "codeSnippet";
            if (LooksLikeIdentifier(s)) return "idStyle";
            if (LooksLikeStructuredConfig(raw)) return "keyValueConfig";
            return null;
        }

        private static bool LooksLikePath(string s)
        {
            if (s.IndexOf("steamapps", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (s.IndexOf("/Assets/", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (s.IndexOf("\\Assets\\", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (DrivePathRegex.IsMatch(s)) return true;
            if (UncPathRegex.IsMatch(s)) return true;
            if (FileExtensionRegex.IsMatch(s)) return true;
            if (RelativeSlashPathRegex.IsMatch(s)) return true;
            if (RelativeBackslashPathRegex.IsMatch(s)) return true;
            if (UnixRootPathRegex.IsMatch(s)) return true;
            return false;
        }

        private static bool LooksLikeJson(string s)
        {
            if (s.Length < 2) return false;
            char first = s[0];
            if (first != '{' && first != '[') return false;
            if (JsonPairRegex.IsMatch(s)) return true;
            char last = s[s.Length - 1];
            if (first == '[' && last == ']')
            {
                if (s.IndexOf('"') >= 0 && s.IndexOf(',') >= 0) return true;
                if (NumericArrayRegex.IsMatch(s)) return true;
            }
            if (first == '{' && last == '}' && s.IndexOf('"') >= 0 && s.IndexOf(':') >= 0) return true;
            return false;
        }

        private static string DetectMarkupOnly(string s)
        {
            bool hadTag = RcleTextValidator.XmlTagRegex.IsMatch(s);
            bool hadToken = RcleTextValidator.BracketTokenRegex.IsMatch(s);
            if (!hadTag && !hadToken) return null;
            string stripped = RcleTextValidator.BracketTokenRegex.Replace(s, " ");
            stripped = RcleTextValidator.XmlTagRegex.Replace(stripped, " ");
            if (ContainsLetter(stripped)) return null;
            return hadTag ? "markupOnly" : "tokensOnly";
        }

        private static bool LooksLikeNumericReading(string s)
        {
            if (NumericValueRegex.IsMatch(s)) return true;
            if (LabeledNumericRegex.IsMatch(s)) return true;
            if (DimensionRegex.IsMatch(s)) return true;
            if (MultiplierRegex.IsMatch(s)) return true;
            if (ClockTimeRegex.IsMatch(s)) return true;
            return false;
        }

        private static bool LooksLikeCode(string s, string raw)
        {
            if (s.IndexOf("```", StringComparison.Ordinal) >= 0) return true;
            if (s.IndexOf("=>", StringComparison.Ordinal) >= 0) return true;
            if (s.IndexOf("StackTrace", StringComparison.Ordinal) >= 0) return true;
            if (s.IndexOf("Exception", StringComparison.Ordinal) >= 0) return true;
            if (s.IndexOf("();", StringComparison.Ordinal) >= 0) return true;
            if (s.IndexOf(");", StringComparison.Ordinal) >= 0) return true;
            if (CodeCallRegex.IsMatch(s)) return true;
            if (StackFrameRegex.IsMatch(raw)) return true;
            if (StackFrameDottedRegex.IsMatch(raw)) return true;
            if (AtMethodRegex.IsMatch(s)) return true;
            if (LineStartCodeRegex.IsMatch(raw)) return true;
            if (ReturnLineRegex.IsMatch(raw)) return true;
            if (s.IndexOf(';') >= 0)
            {
                if (AssignmentRegex.IsMatch(raw)) return true;
                if (ReturnWithSemicolonRegex.IsMatch(raw)) return true;
                if (s.IndexOf("++", StringComparison.Ordinal) >= 0 || s.IndexOf("--", StringComparison.Ordinal) >= 0) return true;
                if (s.IndexOf('{') >= 0 && s.IndexOf('}') >= 0 && (s.IndexOf('=') >= 0 || s.IndexOf('(') >= 0)) return true;
            }
            return false;
        }

        private static bool LooksLikeIdentifier(string s)
        {
            // normalized text: any whitespace is a single ' ', so identifiers contain none.
            if (s.IndexOf(' ') >= 0) return false;
            if (s.Length < 2) return false;
            if (GuidRegex.IsMatch(s)) return true;
            if (HexRegex.IsMatch(s)) return true;
            if (s.IndexOf('.') >= 0 && DottedIdentifierRegex.IsMatch(s)) return true;
            if (s.IndexOf('_') >= 0 && SimpleIdentifierRegex.IsMatch(s)) return true;
            if (SimpleIdentifierRegex.IsMatch(s))
            {
                bool hasDigit = false;
                bool hasLower = false;
                bool upperAfterFirst = false;
                for (int i = 0; i < s.Length; i++)
                {
                    char c = s[i];
                    if (c >= '0' && c <= '9') hasDigit = true;
                    else if (c >= 'a' && c <= 'z') hasLower = true;
                    else if (c >= 'A' && c <= 'Z' && i > 0) upperAfterFirst = true;
                }
                if (hasDigit) return true;                       // v1, MP3, Day3, 3D
                if (upperAfterFirst && hasLower) return true;    // NeuralStack, iPhone, APIKey, RimWorld
            }
            return false;
        }

        private static bool LooksLikeStructuredConfig(string raw)
        {
            if (raw.IndexOf('\n') < 0 && raw.IndexOf('\r') < 0) return false;
            string unified = raw.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] lines = unified.Split('\n');
            int nonEmpty = 0;
            int structured = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0) continue;
                nonEmpty++;
                if (ConfigLineRegex.IsMatch(line)) structured++;
            }
            if (nonEmpty < 2 || structured < 2) return false;
            return structured * 10 >= nonEmpty * 6;
        }
    }
}
