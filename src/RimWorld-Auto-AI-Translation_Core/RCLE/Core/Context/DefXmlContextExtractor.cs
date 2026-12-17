// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Rcle.Core.Models;

namespace Rcle.Core.Context
{
    /// <summary>
    /// 从 Defs XML 中抽取可翻译的纯文本叶子并附带上下文。规则：
    /// - 根必须是 &lt;defs&gt;，每个直接子元素是一个 def；缺 defName 的 def 不产生候选（但若带 Name 属性仍可作为继承基类）；
    /// - 只有“无子元素、文本非空”的叶子才进入候选；&lt;li&gt; 路径段使用从 0 开始的数字索引（如 verbs.0.label）；
    /// - 路径任何命名段命中黑名单/受保护段（texPath、graphicData、sound*、thingDef、tags 等）即整枝跳过；
    /// - 纯数字/纯符号（不含任何 Unicode 字母）、去空白后长度 &lt; 2、疑似内部 ID/路径的值跳过，规则字符串正常保留；
    /// - 每个候选带同 Def 顶层纯文本字段（优先 label/labelShort/description/descriptionShort/...，最多 8 个，值截断到 300 字符）
    ///   以及 &lt;=600 字符的可读摘要；ParentName/parentName/inherit 引用的父 Def（同文件或同批文件）的 label/description
    ///   会按 "parent &lt;name&gt;: label=..., description=..." 合入摘要（环检测，最多 8 层）。
    /// 所有异常都在内部消化：损坏 XML/缺失文件返回空列表，不抛出。
    /// </summary>
    public static class DefXmlContextExtractor
    {
        public const int MaxNeighbourFields = 8;
        public const int MaxNeighbourValueChars = 300;
        public const int MaxSurroundingContextChars = 600;
        public const int MaxParentContextChars = 200;
        public const int MaxParentDepth = 8;

        private static readonly Regex FilePathRegex = new Regex(
            @"\.(png|jpg|jpeg|wav|mp3|ogg|xml|txt|lua|tex|dds|dll)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        // 复刻原项目 AutoTranslatorScanner.BlacklistedFields（全部 ASCII 字段名）。
        private static readonly HashSet<string> BlacklistedFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "alienRace", "texPath", "graphicPath", "soundDef", "effecter",
            "iconPath", "shader", "soundCast", "soundCastTail", "soundInteract",
            "soundHitPawn", "soundMiss", "soundMeleeHit", "soundMeleeMiss",
            "soundAmbience", "linkSound", "fleckDef",
            "thingDef", "itemDef", "pawnKindDef", "hediffDef", "recipeDef",
            "researchProjectDef", "terrainDef", "traitDef", "skillDef",
            "damageDef", "weaponDef", "apparelDef", "projectileDef",
            "defName", "dollName", "dollPartName", "methodName", "class", "worker",
            "eyeTexPath", "browTexPath", "lidTexPath", "lashTexPath",
            "mouthTexPath", "noseTexPath", "earTexPath", "hairTexPath",
            "headTexPath", "bodyTexPath", "skinTexPath",
            "eyeballTexPath", "irisTexPath", "pupilTexPath",
            "expressionPath", "animationPath", "facialDef",
            "texture", "texturePath", "path", "graphicPath", "maskPath",
            "headGraphicPath", "bodyGraphicPath", "crownGraphicPath",
            "frontTexPath", "sideTexPath", "backTexPath",
            "bodyGraphicData", "headGraphicData", "graphicData",
            "bodyAddon", "bodyAddons", "headAddons", "bodyPart",
            "skinColorChannel", "hairColorChannel", "channelName",
            "linkedBodyPartsGroup", "renderNodeProperties",
            "maskPath", "shaderType", "subPath",
            "targetJobs", "animationFrames", "faceAnimationDef",
            "browOffset", "lidOffset", "headOffset", "mouthOffset",
            "noseOffset", "earOffset", "eyeballOffset", "eyeballOffsetL", "eyeballOffsetR",
            "layerOffset", "angle", "scale", "drawSize", "offset", "offsets",
            "li_ref", "parent", "parentName", "abstract", "inherit",
            "compClass", "thingClass", "race", "category", "categories",
            "tradeTags", "weaponTags", "apparelTags", "tags", "debugLabel", "devLabel",
            "customResourceString",
            "linkFlags", "renderNodeTagDef", "tagDef"
        };

        // Real-mod guard (2026-12-17): Defs are full of logic / enum / def-reference / render
        // values. Translating those gives nonsense DefInjected entries and can break gameplay
        // (e.g. qualityGenerator, thingDefs, styleTags, showBaseGraphic...). A field is accepted
        // when its name contains a display token; unknown custom fields are only accepted when
        // their value contains whitespace (a phrase / sentence, not an identifier or enum).
        private static readonly HashSet<string> DisplayFieldTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "label", "labels", "description", "descriptions", "desc", "descs",
            "text", "texts", "message", "messages", "title", "titles", "subtitle", "subtitles",
            "tooltip", "tooltips", "summary", "summaries", "string", "strings",
            "letter", "letters", "gerund", "gerunds", "hint", "hints", "help", "prompt", "prompts",
            "reason", "reasons", "warning", "warnings", "caption", "captions",
            "header", "headers", "footer", "footers", "note", "notes", "notice", "notices",
            "feedback", "report", "quote", "quotes", "dialogue", "dialogues", "flavor", "lore"
        };

        private static readonly HashSet<string> TechnicalFieldTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "tag", "tags", "gender", "genders", "style", "styles", "def", "defs",
            "graphic", "graphics", "render", "renders", "layer", "layers",
            "height", "heights", "depth", "depths", "group", "groups", "capacity", "capacities",
            "filter", "filters", "generator", "generators", "quality", "qualities",
            "behaviour", "behaviours", "behavior", "behaviors", "loop", "loops",
            "ticker", "tickers", "altitude", "context", "contexts", "sustain", "sustains",
            "offset", "offsets", "scale", "scales", "size", "sizes", "angle", "angles",
            "rotation", "rotations", "pivot", "pivots", "texture", "textures", "shader", "shaders",
            "sound", "sounds", "color", "colors", "colour", "colours", "effecter", "effecters",
            "fleck", "flecks", "animation", "animations", "path", "paths", "class", "classes",
            "worker", "workers", "type", "types", "mode", "modes", "category", "categories",
            "flag", "flags", "stack", "stacks", "scenario", "scenarios", "manhunter", "spawn", "spawns"
        };

        // 原项目 IsProtectedDefPath 的路径保护（不参与翻译的内部表现/图形数据）。
        private static readonly HashSet<string> ProtectedPathSegments = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "targetjobs", "animationframes", "alienrace", "alienpartgenerator", "bodyaddons", "headaddons",
            "colorchannels", "bodytypes", "headtypes", "bodytype", "headtype", "bodydef", "bodypartlabel",
            "bodygraphicdata", "headgraphicdata", "lifestagegraphics", "graphicpaths", "graphicdata",
            "customdraw", "drawsize", "offsets", "texpath", "graphicpath", "facial", "expression", "animation"
        };

        // 邻居字段优先级：关键字段先出现，其余按文档顺序补足到 8 个。
        private static readonly string[] NeighbourPriority =
        {
            "label", "labelShort", "description", "descriptionShort", "deathMessage", "inspectString", "jobString",
            "reportString", "gerund", "letterLabel", "letterText", "message", "helpText", "customLabel",
            "labelNoun", "labelPlural", "labelAdj", "customSummary", "summary", "verb", "pawnLabel"
        };

        private sealed class DefNodeInfo
        {
            public XmlElement Element;
            public string DefType;
            public string DefName;
            public string NameAttribute;
            public string ParentRef;
            public List<DefTextCandidate> Candidates = new List<DefTextCandidate>();
        }

        private sealed class ParsedFile
        {
            public List<DefTextCandidate> Candidates = new List<DefTextCandidate>();
            public List<DefNodeInfo> Defs = new List<DefNodeInfo>();
            // 候选 → 用于生成 SurroundingContext 的完整顶层字段顺序（含候选自身；NeighbourFields 仍不含自身）。
            public Dictionary<DefTextCandidate, List<KeyValuePair<string, string>>> ContextFields =
                new Dictionary<DefTextCandidate, List<KeyValuePair<string, string>>>();
        }

        /// <summary>
        /// 提取单个 Defs XML 文件。relativePath 缺省为文件名；packageId 目前不参与候选生成（保留给调用方语义对齐）。
        /// 父定义只在同一文件内解析。文件缺失/损坏/根不是 defs 时返回空列表，不抛异常。
        /// </summary>
        public static List<DefTextCandidate> ExtractFile(string filePath, string relativePath = null, string packageId = null)
        {
            var result = new List<DefTextCandidate>();
            try
            {
                if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return result;
                string relative = string.IsNullOrWhiteSpace(relativePath) ? Path.GetFileName(filePath) : relativePath;
                relative = Rcle.Core.Util.RcleHashing.NormalizePath(relative);
                if (relative.Length == 0) relative = Path.GetFileName(filePath);

                ParsedFile parsed = ParseFile(filePath, relative);
                if (parsed == null) return result;
                Dictionary<string, DefNodeInfo> lookup = BuildLookup(parsed.Defs);
                ResolveContexts(parsed, lookup);
                result.AddRange(parsed.Candidates);
            }
            catch
            {
                // 保持异常安全：单文件失败不影响上层扫描。
            }
            return result;
        }

        /// <summary>
        /// 批量提取多个 Defs XML 文件（相对路径按 modRootDir 计算并统一为正斜杠）。
        /// 先收集所有文件的 defName/Name → 定义映射，再做父定义解析，因此可跨文件继承；候选顺序保持输入文件顺序与 XML 文档顺序。
        /// </summary>
        public static List<DefTextCandidate> ExtractAll(IEnumerable<string> files, string modRootDir, string packageId = null)
        {
            var result = new List<DefTextCandidate>();
            try
            {
                if (files == null) return result;
                string root = "";
                if (!string.IsNullOrWhiteSpace(modRootDir))
                {
                    try { root = Path.GetFullPath(modRootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
                    catch { root = ""; }
                }

                var parsedFiles = new List<ParsedFile>();
                foreach (string file in files)
                {
                    try
                    {
                        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) continue;
                        string relative = ToRelativePath(root, file);
                        ParsedFile parsed = ParseFile(file, relative);
                        if (parsed != null) parsedFiles.Add(parsed);
                    }
                    catch
                    {
                        // 单个文件失败继续处理其余文件。
                    }
                }

                var lookup = new Dictionary<string, DefNodeInfo>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < parsedFiles.Count; i++)
                {
                    List<DefNodeInfo> defs = parsedFiles[i].Defs;
                    for (int j = 0; j < defs.Count; j++) RegisterDef(lookup, defs[j]);
                }

                for (int i = 0; i < parsedFiles.Count; i++)
                {
                    ParsedFile parsed = parsedFiles[i];
                    ResolveContexts(parsed, lookup);
                    result.AddRange(parsed.Candidates);
                }
            }
            catch
            {
                // 保持异常安全。
            }
            return result;
        }

        /// <summary>字段名是否命中黑名单/内部字段后缀（大小写不敏感）。</summary>
        public static bool IsBlacklistedField(string fieldName)
        {
            if (string.IsNullOrWhiteSpace(fieldName)) return true;
            string name = fieldName.Trim();
            if (BlacklistedFields.Contains(name)) return true;

            string lower = name.ToLowerInvariant();
            if (lower.EndsWith("defname", StringComparison.Ordinal)
                || lower.EndsWith("dollname", StringComparison.Ordinal)
                || lower.EndsWith("dollpartname", StringComparison.Ordinal)
                || lower.EndsWith("methodname", StringComparison.Ordinal)) return true;
            if (lower.EndsWith("class", StringComparison.Ordinal)
                || lower.EndsWith("worker", StringComparison.Ordinal)
                || lower.EndsWith("def", StringComparison.Ordinal)) return true;
            if (lower.StartsWith("sound", StringComparison.Ordinal)) return true;
            if (lower.EndsWith("path", StringComparison.Ordinal)) return true;
            if (lower.EndsWith("texture", StringComparison.Ordinal) || lower.EndsWith("shader", StringComparison.Ordinal)) return true;
            if (lower.IndexOf("color", StringComparison.Ordinal) >= 0 || lower.IndexOf("colour", StringComparison.Ordinal) >= 0) return true;
            if (lower.EndsWith("key", StringComparison.Ordinal) || lower.EndsWith("keys", StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>
        /// 文本值过滤：非空白、trim 后长度 >= 2、至少含一个 Unicode 字母（排除纯数字/纯符号）、
        /// 排除路径与疑似内部 ID（无空白且像 "some_id" / "package.thing" / "ns:thing" / "file.xml" 的 token）。
        /// 规则字符串（如 "r_x-&gt;[name]"）因含标点不会被当作内部 ID，正常保留。
        /// </summary>
        public static bool IsTranslatableText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string value = text.Trim();
            if (value.Length < 2) return false;

            bool hasLetter = false;
            bool hasWhitespace = false;
            bool hasSlash = false;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (char.IsLetter(c)) hasLetter = true;
                if (char.IsWhiteSpace(c)) hasWhitespace = true;
                if (c == '/' || c == '\\') hasSlash = true;
            }
            if (!hasLetter) return false;
            if (!hasWhitespace && hasSlash) return false;
            if (FilePathRegex.IsMatch(value)) return false;

            if (!hasWhitespace)
            {
                bool identifierLike = true;
                bool hasIdPunctuation = false;
                for (int i = 0; i < value.Length; i++)
                {
                    char c = value[i];
                    if (char.IsLetterOrDigit(c) || c == '-') continue;
                    if (c == '_')
                    {
                        hasIdPunctuation = true;
                        continue;
                    }
                    if (c == '.' || c == ':')
                    {
                        // 句末标点（"Desc." / "Note:"）不算内部 ID；点/冒号后紧跟字母数字才像命名空间/版本号。
                        if (i + 1 < value.Length && char.IsLetterOrDigit(value[i + 1])) hasIdPunctuation = true;
                        continue;
                    }
                    identifierLike = false;
                    break;
                }
                if (identifierLike && hasIdPunctuation) return false;
            }
            return true;
        }

        // ------------------------------------------------------------------ 解析

        private static ParsedFile ParseFile(string filePath, string relativePath)
        {
            var parsed = new ParsedFile();
            try
            {
                var doc = new XmlDocument();
                doc.XmlResolver = null;
                doc.Load(filePath);
                XmlElement defsRoot = doc.DocumentElement;
                if (defsRoot == null || !string.Equals(defsRoot.LocalName, "defs", StringComparison.OrdinalIgnoreCase)) return parsed;

                foreach (XmlNode node in defsRoot.ChildNodes)
                {
                    var defElement = node as XmlElement;
                    if (defElement == null) continue;
                    string defType = defElement.LocalName;
                    string defName = GetDirectChildText(defElement, "defName");
                    string nameAttribute = GetAttribute(defElement, "Name");
                    if (defName.Length == 0 && nameAttribute.Length == 0) continue;
                    string parentRef = GetParentReference(defElement);

                    var info = new DefNodeInfo
                    {
                        Element = defElement,
                        DefType = defType,
                        DefName = defName,
                        NameAttribute = nameAttribute,
                        ParentRef = parentRef
                    };
                    parsed.Defs.Add(info);
                    if (defName.Length == 0) continue; // 仅作为继承基类；自身不产生候选。

                    List<KeyValuePair<string, string>> topFields = CollectTopLevelNeighbours(defElement);
                    var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
                    TraverseElement(defElement, "", info, relativePath, topFields, occurrences, parsed);
                }
            }
            catch
            {
                // 损坏 XML / IO 错误：返回已解析到的内容（通常为空）。
            }
            return parsed;
        }

        private static void TraverseElement(XmlElement container, string parentPath, DefNodeInfo info, string relativePath,
            List<KeyValuePair<string, string>> topFields, Dictionary<string, int> occurrences, ParsedFile parsed)
        {
            int liIndex = 0;
            foreach (XmlNode node in container.ChildNodes)
            {
                var child = node as XmlElement;
                if (child == null) continue;

                bool isLi = string.Equals(child.LocalName, "li", StringComparison.OrdinalIgnoreCase);
                string segment = isLi ? liIndex.ToString(CultureInfo.InvariantCulture) : child.LocalName;
                if (isLi) liIndex++;
                if (string.IsNullOrEmpty(segment)) continue;
                if (string.Equals(child.LocalName, "defName", StringComparison.OrdinalIgnoreCase)) continue;

                string path = parentPath.Length == 0 ? segment : parentPath + "." + segment;

                if (HasElementChildren(child))
                {
                    // 含子元素的节点不整体进入候选，只递归到其纯文本叶子；路径保持稳定。
                    TraverseElement(child, path, info, relativePath, topFields, occurrences, parsed);
                    continue;
                }

                string text = (child.InnerText ?? "").Trim();
                if (text.Length == 0) continue;

                TryAddCandidate(path, text, info, relativePath, topFields, occurrences, parsed);
            }
        }

        private static void TryAddCandidate(string path, string text, DefNodeInfo info, string relativePath,
            List<KeyValuePair<string, string>> topFields, Dictionary<string, int> occurrences, ParsedFile parsed)
        {
            if (!ArePathFieldsAllowed(path)) return;
            string field = LastNamedSegment(path);
            if (field.Length == 0) return;
            if (!IsAllowedDefTextField(field, text)) return;
            if (!IsTranslatableText(text)) return;

            string occurrenceKey = info.DefName + "\u0001" + path;
            int occurrence;
            occurrences.TryGetValue(occurrenceKey, out occurrence);
            occurrences[occurrenceKey] = occurrence + 1;

            // 选取同 def 顶层邻居：优先关键字段，最多 8 个；排除候选自身（仅当候选本身是顶层字段时）。
            bool isTopLevel = path.IndexOf('.') < 0;
            var picked = new List<KeyValuePair<string, string>>();
            for (int i = 0; i < topFields.Count && picked.Count < MaxNeighbourFields; i++)
            {
                KeyValuePair<string, string> pair = topFields[i];
                if (isTopLevel && string.Equals(pair.Key, path, StringComparison.OrdinalIgnoreCase)) continue;
                picked.Add(pair);
            }

            List<KeyValuePair<string, string>> ordered = OrderNeighboursForContext(picked);
            var neighbours = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < ordered.Count; i++)
            {
                string value = ordered[i].Value ?? "";
                if (value.Length > MaxNeighbourValueChars) value = Truncate(value, MaxNeighbourValueChars);
                neighbours[ordered[i].Key] = value;
            }

            // 摘要（SurroundingContext）包含候选自身的顶层字段（如 label 候选也带 label=...），
            // 但 NeighbourFields 按约定绝不包含候选自身。
            List<KeyValuePair<string, string>> contextOrdered = OrderNeighboursForContext(topFields);
            var candidate = new DefTextCandidate
            {
                DefType = info.DefType ?? "",
                DefName = info.DefName ?? "",
                Field = field,
                FieldPath = path,
                Text = text,
                ParentDef = info.ParentRef ?? "",
                NeighbourFields = neighbours,
                SurroundingContext = BuildSurroundingContext(info.DefType, info.DefName, contextOrdered, ""),
                SourceFile = relativePath ?? "",
                OccurrenceIndex = occurrence
            };
            info.Candidates.Add(candidate);
            parsed.Candidates.Add(candidate);
            parsed.ContextFields[candidate] = contextOrdered;
        }

        /// <summary>
        /// Decides whether a Defs leaf is display text rather than an enum / identifier / logic value.
        /// Display-named fields (label / description / text / message / tooltip / ...) are always
        /// eligible; technical-named fields are always skipped; other custom fields need a phrase
        /// value (whitespace) so single-token identifiers and enum values are not sent to the AI.
        /// </summary>
        public static bool IsAllowedDefTextField(string fieldName, string text)
        {
            if (string.IsNullOrWhiteSpace(fieldName)) return false;
            if (IsBlacklistedField(fieldName)) return false;
            string trimmed = (text ?? "").Trim();
            if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase)) return false;
            List<string> tokens = SplitFieldNameTokens(fieldName);
            for (int i = 0; i < tokens.Count; i++)
            {
                if (DisplayFieldTokens.Contains(tokens[i])) return true;
            }
            for (int i = 0; i < tokens.Count; i++)
            {
                if (TechnicalFieldTokens.Contains(tokens[i])) return false;
            }
            if (string.IsNullOrWhiteSpace(text)) return false;
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsWhiteSpace(text[i])) return true;
            }
            return false;
        }

        /// <summary>Splits PascalCase / snake_case / kebab-case field names into lowercase tokens.</summary>
        public static List<string> SplitFieldNameTokens(string fieldName)
        {
            var tokens = new List<string>();
            if (string.IsNullOrEmpty(fieldName)) return tokens;
            int start = 0;
            for (int i = 0; i < fieldName.Length; i++)
            {
                char c = fieldName[i];
                if (!char.IsLetterOrDigit(c))
                {
                    if (i > start) tokens.Add(fieldName.Substring(start, i - start));
                    start = i + 1;
                    continue;
                }
                if (i > start && char.IsUpper(c))
                {
                    char prev = fieldName[i - 1];
                    bool nextIsLower = i + 1 < fieldName.Length && char.IsLower(fieldName[i + 1]);
                    if (char.IsLower(prev) || char.IsDigit(prev) || (char.IsUpper(prev) && nextIsLower))
                    {
                        tokens.Add(fieldName.Substring(start, i - start));
                        start = i;
                    }
                }
            }
            if (start < fieldName.Length) tokens.Add(fieldName.Substring(start));
            return tokens;
        }

        /// <summary>收集同 def 的顶层简单纯文本字段（关键字段优先，其余按文档顺序）。</summary>
        private static List<KeyValuePair<string, string>> CollectTopLevelNeighbours(XmlElement defElement)
        {
            var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var others = new List<string>();
            foreach (XmlNode node in defElement.ChildNodes)
            {
                var child = node as XmlElement;
                if (child == null) continue;
                string name = child.LocalName;
                if (string.IsNullOrEmpty(name)) continue;
                if (string.Equals(name, "defName", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(name, "li", StringComparison.OrdinalIgnoreCase)) continue;
                if (HasElementChildren(child)) continue;
                if (IsBlacklistedField(name) || IsProtectedSegment(name)) continue;
                string text = (child.InnerText ?? "").Trim();
                if (!IsTranslatableText(text)) continue;
                if (found.ContainsKey(name)) continue;
                found[name] = text;
                others.Add(name);
            }

            var result = new List<KeyValuePair<string, string>>();
            var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < NeighbourPriority.Length; i++)
            {
                string name = NeighbourPriority[i];
                string value;
                if (!found.TryGetValue(name, out value)) continue;
                result.Add(new KeyValuePair<string, string>(name, value));
                added.Add(name);
            }
            for (int i = 0; i < others.Count; i++)
            {
                string name = others[i];
                if (added.Contains(name)) continue;
                result.Add(new KeyValuePair<string, string>(name, found[name]));
                added.Add(name);
            }
            return result;
        }

        /// <summary>邻居展示顺序：关键字段按固定优先级，其余按字段名排序（保证跨运行时确定性）。</summary>
        private static List<KeyValuePair<string, string>> OrderNeighboursForContext(List<KeyValuePair<string, string>> input)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            if (input != null)
            {
                for (int i = 0; i < input.Count; i++)
                {
                    KeyValuePair<string, string> pair = input[i];
                    if (string.IsNullOrEmpty(pair.Key) || map.ContainsKey(pair.Key)) continue;
                    map[pair.Key] = pair.Value ?? "";
                    order.Add(pair.Key);
                }
            }

            var result = new List<KeyValuePair<string, string>>();
            var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < NeighbourPriority.Length; i++)
            {
                string name = NeighbourPriority[i];
                if (!map.ContainsKey(name) || added.Contains(name)) continue;
                result.Add(new KeyValuePair<string, string>(name, map[name]));
                added.Add(name);
            }
            var rest = new List<string>();
            for (int i = 0; i < order.Count; i++)
            {
                if (!added.Contains(order[i])) rest.Add(order[i]);
            }
            rest.Sort(delegate(string a, string b)
            {
                int c = StringComparer.OrdinalIgnoreCase.Compare(a, b);
                return c != 0 ? c : StringComparer.Ordinal.Compare(a, b);
            });
            for (int i = 0; i < rest.Count; i++) result.Add(new KeyValuePair<string, string>(rest[i], map[rest[i]]));
            return result;
        }

        // ------------------------------------------------------------------ 上下文

        private static void ResolveContexts(ParsedFile parsed, Dictionary<string, DefNodeInfo> lookup)
        {
            if (parsed == null || parsed.Defs == null) return;
            for (int i = 0; i < parsed.Defs.Count; i++)
            {
                DefNodeInfo info = parsed.Defs[i];
                if (info.Candidates.Count == 0) continue;
                string parentText = BuildParentContextText(info, lookup);
                if (string.IsNullOrEmpty(parentText)) continue;
                for (int j = 0; j < info.Candidates.Count; j++)
                {
                    DefTextCandidate candidate = info.Candidates[j];
                    List<KeyValuePair<string, string>> ordered;
                    if (!parsed.ContextFields.TryGetValue(candidate, out ordered))
                    {
                        ordered = OrderNeighboursForContext(ToList(candidate.NeighbourFields));
                    }
                    candidate.SurroundingContext = BuildSurroundingContext(candidate.DefType, candidate.DefName, ordered, parentText);
                }
            }
        }

        private static List<KeyValuePair<string, string>> ToList(Dictionary<string, string> dictionary)
        {
            var list = new List<KeyValuePair<string, string>>();
            if (dictionary == null) return list;
            foreach (KeyValuePair<string, string> pair in dictionary) list.Add(pair);
            return list;
        }

        private static string BuildParentContextText(DefNodeInfo self, Dictionary<string, DefNodeInfo> lookup)
        {
            if (self == null || lookup == null || string.IsNullOrEmpty(self.ParentRef)) return "";
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AddVisitedKey(visited, self.DefName);
            AddVisitedKey(visited, self.NameAttribute);

            var sb = new StringBuilder();
            string reference = self.ParentRef;
            int depth = 0;
            while (!string.IsNullOrEmpty(reference) && depth < MaxParentDepth)
            {
                DefNodeInfo parent;
                if (!lookup.TryGetValue(reference, out parent) || parent == null) break;
                if (visited.Contains(reference) || IsVisited(visited, parent)) break;

                AddVisitedKey(visited, parent.DefName);
                AddVisitedKey(visited, parent.NameAttribute);

                string snippet = BuildParentSnippet(reference, parent.Element);
                if (snippet.Length > 0)
                {
                    if (sb.Length > 0) sb.Append(" | ");
                    sb.Append(snippet);
                }

                reference = parent.ParentRef;
                depth++;
            }

            string text = sb.ToString();
            if (text.Length > MaxParentContextChars) text = Truncate(text, MaxParentContextChars);
            return text;
        }

        private static string BuildParentSnippet(string reference, XmlElement parentElement)
        {
            if (parentElement == null) return "";
            string label = GetDirectChildText(parentElement, "label");
            string description = GetDirectChildText(parentElement, "description");
            if (label.Length == 0 && description.Length == 0) return "";

            var sb = new StringBuilder();
            sb.Append("parent ").Append(reference).Append(": ");
            if (label.Length > 0)
            {
                sb.Append("label=").Append(label);
                if (description.Length > 0) sb.Append(", ");
            }
            if (description.Length > 0) sb.Append("description=").Append(description);
            return sb.ToString();
        }

        /// <summary>
        /// 生成 &lt;=600 字符的可读摘要：先 "DefType DefName | field=value | ..."，再为父级上下文预留空间，
        /// 父级片段始终保留在末尾（" | parent &lt;name&gt;: label=..., description=..."）。
        /// </summary>
        private static string BuildSurroundingContext(string defType, string defName, List<KeyValuePair<string, string>> neighbours, string parentText)
        {
            string header = (defType ?? "") + " " + (defName ?? "");
            string reserve = parentText ?? "";
            if (reserve.Length > MaxParentContextChars) reserve = Truncate(reserve, MaxParentContextChars);
            int reserveLength = reserve.Length > 0 ? reserve.Length + 3 : 0;
            int budget = MaxSurroundingContextChars - reserveLength;
            if (budget < header.Length) budget = header.Length;

            var sb = new StringBuilder(header);
            if (neighbours != null)
            {
                for (int i = 0; i < neighbours.Count; i++)
                {
                    string value = neighbours[i].Value ?? "";
                    if (value.Length > MaxNeighbourValueChars) value = Truncate(value, MaxNeighbourValueChars);
                    string piece = " | " + neighbours[i].Key + "=" + value;
                    if (sb.Length + piece.Length > budget) break;
                    sb.Append(piece);
                }
            }
            if (reserveLength > 0) sb.Append(" | ").Append(reserve);

            string result = sb.ToString();
            if (result.Length > MaxSurroundingContextChars) result = Truncate(result, MaxSurroundingContextChars);
            return result;
        }

        // ------------------------------------------------------------------ 继承映射

        private static Dictionary<string, DefNodeInfo> BuildLookup(List<DefNodeInfo> defs)
        {
            var lookup = new Dictionary<string, DefNodeInfo>(StringComparer.OrdinalIgnoreCase);
            if (defs == null) return lookup;
            for (int i = 0; i < defs.Count; i++) RegisterDef(lookup, defs[i]);
            return lookup;
        }

        private static void RegisterDef(Dictionary<string, DefNodeInfo> lookup, DefNodeInfo info)
        {
            if (lookup == null || info == null) return;
            if (!string.IsNullOrEmpty(info.DefName) && !lookup.ContainsKey(info.DefName)) lookup[info.DefName] = info;
            if (!string.IsNullOrEmpty(info.NameAttribute) && !lookup.ContainsKey(info.NameAttribute)) lookup[info.NameAttribute] = info;
        }

        private static void AddVisitedKey(HashSet<string> visited, string key)
        {
            if (!string.IsNullOrEmpty(key)) visited.Add(key);
        }

        private static bool IsVisited(HashSet<string> visited, DefNodeInfo info)
        {
            if (info == null) return false;
            if (!string.IsNullOrEmpty(info.DefName) && visited.Contains(info.DefName)) return true;
            if (!string.IsNullOrEmpty(info.NameAttribute) && visited.Contains(info.NameAttribute)) return true;
            return false;
        }

        // ------------------------------------------------------------------ 路径与 XML 小工具

        private static bool ArePathFieldsAllowed(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string[] parts = path.Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return false;
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (IsAllDigits(part)) continue;
                if (IsBlacklistedField(part)) return false;
                if (IsProtectedSegment(part)) return false;
            }
            return true;
        }

        private static bool IsProtectedSegment(string segment)
        {
            if (string.IsNullOrEmpty(segment)) return false;
            string lower = segment.ToLowerInvariant();
            if (ProtectedPathSegments.Contains(lower)) return true;
            if (lower.StartsWith("facial", StringComparison.Ordinal)) return true;
            if (lower.StartsWith("expression", StringComparison.Ordinal)) return true;
            if (lower.StartsWith("animation", StringComparison.Ordinal)) return true;
            if (lower.StartsWith("customdraw", StringComparison.Ordinal)) return true;
            if (lower.StartsWith("lifestagegraphics", StringComparison.Ordinal)) return true;
            return false;
        }

        private static string LastNamedSegment(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            string[] parts = path.Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = parts.Length - 1; i >= 0; i--)
            {
                if (!IsAllDigits(parts[i])) return parts[i];
            }
            return "";
        }

        private static bool IsAllDigits(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] < '0' || value[i] > '9') return false;
            }
            return true;
        }

        private static bool HasElementChildren(XmlElement element)
        {
            if (element == null) return false;
            foreach (XmlNode node in element.ChildNodes)
            {
                if (node.NodeType == XmlNodeType.Element) return true;
            }
            return false;
        }

        private static XmlElement FindDirectChild(XmlElement parent, string name)
        {
            if (parent == null) return null;
            foreach (XmlNode node in parent.ChildNodes)
            {
                var element = node as XmlElement;
                if (element == null) continue;
                if (string.Equals(element.LocalName, name, StringComparison.OrdinalIgnoreCase)) return element;
            }
            return null;
        }

        private static string GetDirectChildText(XmlElement parent, string name)
        {
            if (parent == null) return "";
            foreach (XmlNode node in parent.ChildNodes)
            {
                var element = node as XmlElement;
                if (element == null) continue;
                if (!string.Equals(element.LocalName, name, StringComparison.OrdinalIgnoreCase)) continue;
                string text = (element.InnerText ?? "").Trim();
                if (text.Length > 0) return text;
            }
            return "";
        }

        private static string GetAttribute(XmlElement element, string name)
        {
            if (element == null || !element.HasAttributes) return "";
            foreach (XmlAttribute attribute in element.Attributes)
            {
                if (string.Equals(attribute.LocalName, name, StringComparison.OrdinalIgnoreCase))
                {
                    string value = (attribute.Value ?? "").Trim();
                    if (value.Length > 0) return value;
                }
            }
            return "";
        }

        private static string GetParentReference(XmlElement defElement)
        {
            string value = GetAttribute(defElement, "ParentName");
            if (value.Length > 0) return value;
            value = GetDirectChildText(defElement, "parentName");
            if (value.Length > 0) return value;
            return GetDirectChildText(defElement, "inherit");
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

        private static string ToRelativePath(string root, string file)
        {
            try
            {
                string name = Path.GetFileName(file ?? "");
                if (string.IsNullOrEmpty(root)) return name;
                string fullFile = Path.GetFullPath(file).Replace('\\', '/');
                string fullRoot = Path.GetFullPath(root).Replace('\\', '/').TrimEnd('/');
                if (fullRoot.Length > 0 && fullFile.Length > fullRoot.Length
                    && fullFile.StartsWith(fullRoot + "/", StringComparison.OrdinalIgnoreCase))
                {
                    return fullFile.Substring(fullRoot.Length + 1);
                }
                return name;
            }
            catch
            {
                return Path.GetFileName(file ?? "");
            }
        }
    }
}
