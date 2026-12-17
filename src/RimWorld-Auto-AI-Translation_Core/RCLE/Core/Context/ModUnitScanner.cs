// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Rcle.Core.Models;
using Rcle.Core.Util;

namespace Rcle.Core.Context
{
    /// <summary>Mod 扫描选项。</summary>
    public sealed class ModScanOptions
    {
        public string GameVersion { get; set; }
        public string SourceLanguage { get; set; }
        public string TargetLanguageFolder { get; set; }

        public ModScanOptions()
        {
            GameVersion = "1.7";
            SourceLanguage = "English";
            TargetLanguageFolder = "ChineseSimplified";
        }
    }

    /// <summary>扫描结果与统计。KeyedCount / DefCount 是最终进入 Units 的数量（已排除原生目标语言已有翻译的条目）。</summary>
    public sealed class ModScanResult
    {
        public List<TranslationUnit> Units { get; set; }
        public int KeyedCount { get; set; }
        public int DefCount { get; set; }
        /// <summary>因目标语言（如 ChineseSimplified）已有 Keyed / DefInjected 译文而跳过、优先保留人工翻译的 unit 数量。</summary>
        public int NativeTargetSkipped { get; set; }
        public List<string> Warnings { get; set; }

        public ModScanResult()
        {
            Units = new List<TranslationUnit>();
            Warnings = new List<string>();
        }
    }

    /// <summary>
    /// 组合 ModLayoutResolver / KeyedXmlReader / DefXmlContextExtractor 产出稳定的 TranslationUnit 列表。
    /// - 只扫描 LoadFolders 选中的活动文件夹；Keyed 源语言缺省为 English（缺失时回退到按名称排序的第一个非目标语言 Keyed，并记录 Warnings）；
    /// - 目标语言（如 ChineseSimplified）已有 Keyed 键或 DefInjected 键的 unit 会被跳过（NativeTargetSkipped++），优先保留原生/人工翻译；
    /// - 排序：Keyed 在前（按 SourceFile、文档顺序），Defs 在后（按 SourceFile、def 文档顺序；同一 def 内 label / labelShort /
    ///   description / descriptionShort 优先，其余保持 XML 文档顺序）；
    /// - Id 只取决于定位信息（packageId + kind + file + def + fieldPath + occurrence），与文本无关；源文本变化时 Id 不变、SourceHash 改变；
    /// - SourceFile 统一为相对 Mod 根目录的正斜杠路径（如 "Defs/Things.xml"、"Languages/English/Keyed/Keys.xml"）。
    /// 单个文件缺失/损坏不会中断扫描；所有异常最终都在内部处理或记录到 Warnings。
    /// </summary>
    public static class ModUnitScanner
    {
        public const string DefaultGameVersion = "1.7";
        public const string DefaultSourceLanguage = "English";
        public const string DefaultTargetLanguageFolder = "ChineseSimplified";

        private sealed class SourceFileEntry
        {
            public string RelativePath;
            public string FullPath;
            public string Language;
            public string Fingerprint;
        }

        private sealed class SourceKeyedDir
        {
            public string Language;
            public string FullPath;
            public string RelativePrefix;
        }

        /// <summary>
        /// 扫描一个本地 Mod，生成翻译单元。modRootDir 为空/不存在时返回空结果 + Warnings，不抛异常。
        /// packageId 为空时会由目录名生成 "unknown.&lt;sha短&gt;" 回退值并记录 Warning。
        /// </summary>
        public static ModScanResult Scan(string modRootDir, string packageId, ModScanOptions options = null)
        {
            var result = new ModScanResult();
            try
            {
                if (options == null) options = new ModScanOptions();
                string gameVersion = string.IsNullOrWhiteSpace(options.GameVersion) ? DefaultGameVersion : options.GameVersion.Trim();
                string sourceLanguage = string.IsNullOrWhiteSpace(options.SourceLanguage) ? DefaultSourceLanguage : options.SourceLanguage.Trim();
                string targetFolder = string.IsNullOrWhiteSpace(options.TargetLanguageFolder) ? DefaultTargetLanguageFolder : options.TargetLanguageFolder.Trim();

                if (string.IsNullOrWhiteSpace(modRootDir))
                {
                    result.Warnings.Add("Mod 根目录为空，无法扫描。");
                    return result;
                }

                ModLayout layout = ModLayoutResolver.Resolve(modRootDir, gameVersion);
                if (layout.Warnings != null) result.Warnings.AddRange(layout.Warnings);
                string root = layout.RootDir ?? "";
                if (root.Length == 0 || !SafeDirectoryExists(root))
                {
                    result.Warnings.Add("Mod 根目录不存在，扫描结果为空: " + root);
                    return result;
                }

                string pkg = (packageId ?? "").Trim();
                if (pkg.Length == 0)
                {
                    pkg = "unknown." + RcleHashing.ShortHex(DirectoryName(root).ToLowerInvariant(), 8);
                    result.Warnings.Add("未提供 packageId，已由目录名生成回退值: " + pkg);
                }

                // ---------- 目标语言已有译文（优先原生/人工翻译，跳过对应 unit） ----------
                var targetKeyedKeys = new HashSet<string>(StringComparer.Ordinal);
                var targetDefInjectedByType = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                var targetDefInjectedWildcard = new HashSet<string>(StringComparer.Ordinal);
                CollectTargetTranslations(layout, root, targetFolder, targetKeyedKeys, targetDefInjectedByType, targetDefInjectedWildcard);

                // ---------- Keyed ----------
                var keyedUnits = new List<TranslationUnit>();
                var keyedOccurrences = new Dictionary<string, int>(StringComparer.Ordinal);
                List<SourceKeyedDir> sourceKeyedDirs = FindSourceKeyedDirs(layout, sourceLanguage, targetFolder, result.Warnings);
                if (sourceKeyedDirs.Count > 0)
                {
                    var keyedFiles = new List<SourceFileEntry>();
                    var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < sourceKeyedDirs.Count; i++)
                    {
                        SourceKeyedDir dir = sourceKeyedDirs[i];
                        List<string> files = EnumerateXmlFiles(dir.FullPath, true);
                        for (int j = 0; j < files.Count; j++)
                        {
                            string full = SafeFullPath(files[j]);
                            if (full.Length == 0 || !seenFiles.Add(full)) continue;
                            keyedFiles.Add(new SourceFileEntry
                            {
                                FullPath = full,
                                RelativePath = ToRelativePath(root, full),
                                Language = dir.Language
                            });
                        }
                    }
                    keyedFiles.Sort(CompareByRelativePath);

                    for (int i = 0; i < keyedFiles.Count; i++)
                    {
                        SourceFileEntry file = keyedFiles[i];
                        file.Fingerprint = ComputeFileFingerprint(file.RelativePath, file.FullPath);
                        List<KeyedSourceItem> items = KeyedXmlReader.ReadFile(file.FullPath, file.RelativePath, file.Language);
                        for (int j = 0; j < items.Count; j++)
                        {
                            KeyedSourceItem item = items[j];
                            string key = item.Key ?? "";
                            if (key.Length == 0) continue;
                            string text = (item.Text ?? "").Trim();

                            // 出现序号只由源文件内容顺序决定（不受过滤/目标语言跳过影响），保证 Id 稳定。
                            int occurrence;
                            keyedOccurrences.TryGetValue(key, out occurrence);
                            keyedOccurrences[key] = occurrence + 1;

                            if (!DefXmlContextExtractor.IsTranslatableText(text)) continue;
                            if (targetKeyedKeys.Contains(key))
                            {
                                result.NativeTargetSkipped++;
                                continue;
                            }

                            keyedUnits.Add(new TranslationUnit
                            {
                                Id = RcleIds.UnitId(pkg, TranslationKinds.Keyed, file.RelativePath, "", "", key, occurrence),
                                ModPackageId = pkg,
                                SourceKind = TranslationKinds.Keyed,
                                Key = key,
                                DefType = "",
                                DefName = "",
                                Field = key,
                                FieldPath = key,
                                SourceFile = file.RelativePath,
                                SourceLanguage = file.Language ?? "",
                                SourceText = text,
                                SurroundingContext = "",
                                NeighbourFields = null,
                                ParentDef = "",
                                OccurrenceIndex = occurrence,
                                SourceHash = RcleHashing.Sha256Hex(text),
                                FileFingerprint = file.Fingerprint
                            });
                        }
                    }
                }

                // ---------- Defs ----------
                var defEntries = CollectDefFiles(layout, root);
                var defUnits = new List<TranslationUnit>();
                var fingerprintByRelative = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var defFullPaths = new List<string>();
                for (int i = 0; i < defEntries.Count; i++)
                {
                    SourceFileEntry entry = defEntries[i];
                    entry.Fingerprint = ComputeFileFingerprint(entry.RelativePath, entry.FullPath);
                    fingerprintByRelative[entry.RelativePath] = entry.Fingerprint;
                    defFullPaths.Add(entry.FullPath);
                }

                List<DefTextCandidate> candidates = DefXmlContextExtractor.ExtractAll(defFullPaths, root, pkg);
                for (int i = 0; i < candidates.Count; i++)
                {
                    DefTextCandidate candidate = candidates[i];
                    if (candidate == null) continue;
                    string defType = candidate.DefType ?? "";
                    string defName = candidate.DefName ?? "";
                    string fieldPath = candidate.FieldPath ?? "";
                    string text = (candidate.Text ?? "").Trim();
                    if (defName.Length == 0 || fieldPath.Length == 0) continue;
                    if (!DefXmlContextExtractor.IsTranslatableText(text)) continue;

                    string key = defName + "." + fieldPath;
                    HashSet<string> typeKeys;
                    bool hasNative = targetDefInjectedWildcard.Contains(key)
                        || (targetDefInjectedByType.TryGetValue(defType, out typeKeys) && typeKeys.Contains(key));
                    if (hasNative)
                    {
                        result.NativeTargetSkipped++;
                        continue;
                    }

                    string sourceFile = RcleHashing.NormalizePath(candidate.SourceFile ?? "");
                    string fingerprint;
                    if (!fingerprintByRelative.TryGetValue(sourceFile, out fingerprint))
                    {
                        string full = CombineWithRoot(root, sourceFile);
                        fingerprint = ComputeFileFingerprint(sourceFile, full);
                        fingerprintByRelative[sourceFile] = fingerprint;
                    }

                    var neighbours = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (candidate.NeighbourFields != null)
                    {
                        foreach (KeyValuePair<string, string> pair in candidate.NeighbourFields) neighbours[pair.Key] = pair.Value;
                    }

                    int occurrenceIndex = candidate.OccurrenceIndex;
                    defUnits.Add(new TranslationUnit
                    {
                        Id = RcleIds.UnitId(pkg, TranslationKinds.Defs, sourceFile, defType, defName, fieldPath, occurrenceIndex),
                        ModPackageId = pkg,
                        SourceKind = TranslationKinds.Defs,
                        Key = key,
                        DefType = defType,
                        DefName = defName,
                        Field = candidate.Field ?? "",
                        FieldPath = fieldPath,
                        SourceFile = sourceFile,
                        SourceLanguage = sourceLanguage,
                        SourceText = text,
                        SurroundingContext = candidate.SurroundingContext ?? "",
                        NeighbourFields = neighbours,
                        ParentDef = candidate.ParentDef ?? "",
                        OccurrenceIndex = occurrenceIndex,
                        SourceHash = RcleHashing.Sha256Hex(text),
                        FileFingerprint = fingerprint
                    });
                }

                // ---------- 稳定排序：Keyed 在前；Defs 内保留文件/def 文档顺序，同 def 字段按文本优先级稳定排序 ----------
                var orderedDefs = new List<TranslationUnit>(defUnits.Count);
                int start = 0;
                while (start < defUnits.Count)
                {
                    int end = start + 1;
                    while (end < defUnits.Count && SameDefGroup(defUnits[start], defUnits[end])) end++;
                    for (int rank = 0; rank <= 3; rank++)
                    {
                        for (int k = start; k < end; k++)
                        {
                            if (TopLevelFieldRank(defUnits[k]) == rank) orderedDefs.Add(defUnits[k]);
                        }
                    }
                    for (int k = start; k < end; k++)
                    {
                        if (TopLevelFieldRank(defUnits[k]) == 4) orderedDefs.Add(defUnits[k]);
                    }
                    start = end;
                }

                result.Units = new List<TranslationUnit>(keyedUnits.Count + orderedDefs.Count);
                result.Units.AddRange(keyedUnits);
                result.Units.AddRange(orderedDefs);
                result.KeyedCount = keyedUnits.Count;
                result.DefCount = orderedDefs.Count;
            }
            catch (Exception ex)
            {
                result.Warnings.Add("扫描 Mod 失败: " + ex.Message);
            }
            return result;
        }

        /// <summary>
        /// 文件指纹：相对路径 + 文件长度 + 最后写入时间 UtcTicks 的短 SHA-256（16 个十六进制字符）。
        /// 文件不存在或读取元数据失败时返回空字符串。
        /// </summary>
        public static string ComputeFileFingerprint(string relativePath, string filePath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return "";
                var info = new FileInfo(filePath);
                string basis = RcleHashing.NormalizePath(relativePath ?? "") + "|"
                    + info.Length.ToString(CultureInfo.InvariantCulture) + "|"
                    + info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
                return RcleHashing.ShortHex(basis, 16);
            }
            catch
            {
                return "";
            }
        }

        // ------------------------------------------------------------------ 目标语言已有译文

        private static void CollectTargetTranslations(ModLayout layout, string root, string targetFolder,
            HashSet<string> keyedKeys, Dictionary<string, HashSet<string>> defInjectedByType, HashSet<string> defInjectedWildcard)
        {
            for (int i = 0; i < layout.LanguagesDirs.Count; i++)
            {
                string languagesDir = layout.LanguagesDirs[i];
                try
                {
                    string targetDir = Path.Combine(languagesDir, targetFolder);
                    if (!SafeDirectoryExists(targetDir)) continue;

                    string keyedDir = Path.Combine(targetDir, "Keyed");
                    if (SafeDirectoryExists(keyedDir))
                    {
                        List<KeyedSourceItem> items = KeyedXmlReader.ReadDirectory(keyedDir, ToRelativePath(root, keyedDir), targetFolder);
                        for (int j = 0; j < items.Count; j++)
                        {
                            if (!string.IsNullOrEmpty(items[j].Key)) keyedKeys.Add(items[j].Key);
                        }
                    }

                    string defInjectedDir = Path.Combine(targetDir, "DefInjected");
                    if (!SafeDirectoryExists(defInjectedDir)) continue;

                    // 直接放在 DefInjected/ 下的文件：键对任意 DefType 生效（兼容少数非标准写法）。
                    List<string> directFiles = EnumerateXmlFiles(defInjectedDir, false);
                    for (int j = 0; j < directFiles.Count; j++)
                    {
                        List<KeyedSourceItem> items = KeyedXmlReader.ReadFile(directFiles[j], ToRelativePath(root, directFiles[j]), targetFolder);
                        for (int k = 0; k < items.Count; k++)
                        {
                            if (!string.IsNullOrEmpty(items[k].Key)) defInjectedWildcard.Add(items[k].Key);
                        }
                    }

                    // 标准结构：DefInjected/<DefType>/*.xml，元素名即 <defName.fieldPath>。
                    string[] typeDirs;
                    try { typeDirs = Directory.GetDirectories(defInjectedDir); }
                    catch { continue; }
                    for (int t = 0; t < typeDirs.Length; t++)
                    {
                        string defType = Path.GetFileName(typeDirs[t]);
                        if (string.IsNullOrEmpty(defType)) continue;
                        HashSet<string> typeKeys;
                        if (!defInjectedByType.TryGetValue(defType, out typeKeys))
                        {
                            typeKeys = new HashSet<string>(StringComparer.Ordinal);
                            defInjectedByType[defType] = typeKeys;
                        }
                        List<string> files = EnumerateXmlFiles(typeDirs[t], true);
                        for (int f = 0; f < files.Count; f++)
                        {
                            List<KeyedSourceItem> items = KeyedXmlReader.ReadFile(files[f], ToRelativePath(root, files[f]), targetFolder);
                            for (int k = 0; k < items.Count; k++)
                            {
                                if (!string.IsNullOrEmpty(items[k].Key)) typeKeys.Add(items[k].Key);
                            }
                        }
                    }
                }
                catch
                {
                    // 目标语言读数失败不影响源扫描。
                }
            }
        }

        // ------------------------------------------------------------------ 源 Keyed 目录

        private static List<SourceKeyedDir> FindSourceKeyedDirs(ModLayout layout, string sourceLanguage, string targetFolder, List<string> warnings)
        {
            var byLanguage = new Dictionary<string, List<SourceKeyedDir>>(StringComparer.OrdinalIgnoreCase);
            var languageOrder = new List<string>();
            var seenKeyedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < layout.LanguagesDirs.Count; i++)
            {
                string languagesDir = layout.LanguagesDirs[i];
                string[] langDirs;
                try { langDirs = Directory.GetDirectories(languagesDir); }
                catch { continue; }
                Array.Sort(langDirs, StringComparer.OrdinalIgnoreCase);
                for (int j = 0; j < langDirs.Length; j++)
                {
                    string langDir = langDirs[j];
                    string languageName = Path.GetFileName(langDir);
                    if (string.IsNullOrEmpty(languageName)) continue;
                    string keyedDir = Path.Combine(langDir, "Keyed");
                    if (!SafeDirectoryExists(keyedDir)) continue;
                    string fullKeyed = SafeFullPath(keyedDir);
                    if (fullKeyed.Length == 0 || !seenKeyedDirs.Add(fullKeyed)) continue;

                    List<SourceKeyedDir> group;
                    if (!byLanguage.TryGetValue(languageName, out group))
                    {
                        group = new List<SourceKeyedDir>();
                        byLanguage[languageName] = group;
                        languageOrder.Add(languageName);
                    }
                    group.Add(new SourceKeyedDir
                    {
                        Language = languageName,
                        FullPath = fullKeyed,
                        RelativePrefix = ToRelativePath(layout.RootDir ?? "", fullKeyed)
                    });
                }
            }

            // 1) 请求的源语言（忽略大小写）：同一语言出现在 root 与版本目录时全部生效。
            for (int i = 0; i < languageOrder.Count; i++)
            {
                if (string.Equals(languageOrder[i], sourceLanguage, StringComparison.OrdinalIgnoreCase))
                {
                    List<SourceKeyedDir> preferred = byLanguage[languageOrder[i]];
                    preferred.Sort(delegate(SourceKeyedDir a, SourceKeyedDir b)
                    {
                        return StringComparer.OrdinalIgnoreCase.Compare(a.FullPath, b.FullPath);
                    });
                    return preferred;
                }
            }

            // 2) 回退：按语言名排序的第一个非目标语言 Keyed。
            var names = new List<string>(languageOrder);
            names.Sort(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < names.Count; i++)
            {
                string name = names[i];
                if (string.Equals(name, targetFolder, StringComparison.OrdinalIgnoreCase)) continue;
                List<SourceKeyedDir> fallback = byLanguage[name];
                fallback.Sort(delegate(SourceKeyedDir a, SourceKeyedDir b)
                {
                    return StringComparer.OrdinalIgnoreCase.Compare(a.FullPath, b.FullPath);
                });
                warnings.Add("未找到源语言 Keyed 目录 Languages/" + sourceLanguage + "/Keyed，已回退使用非目标语言: " + name + "。");
                return fallback;
            }

            if (languageOrder.Count > 0)
            {
                warnings.Add("只发现目标语言 " + targetFolder + " 的 Keyed 目录，没有可用的源语言 Keyed，已跳过 Keyed 扫描。");
            }
            return new List<SourceKeyedDir>();
        }

        // ------------------------------------------------------------------ Defs 文件

        private static List<SourceFileEntry> CollectDefFiles(ModLayout layout, string root)
        {
            var entries = new List<SourceFileEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < layout.DefsDirs.Count; i++)
            {
                List<string> files = EnumerateXmlFiles(layout.DefsDirs[i], true);
                for (int j = 0; j < files.Count; j++)
                {
                    string full = SafeFullPath(files[j]);
                    if (full.Length == 0 || !seen.Add(full)) continue;
                    entries.Add(new SourceFileEntry
                    {
                        FullPath = full,
                        RelativePath = ToRelativePath(root, full),
                        Language = ""
                    });
                }
            }
            entries.Sort(CompareByRelativePath);
            return entries;
        }

        private static int CompareByRelativePath(SourceFileEntry a, SourceFileEntry b)
        {
            int c = StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath);
            if (c != 0) return c;
            c = StringComparer.Ordinal.Compare(a.RelativePath, b.RelativePath);
            if (c != 0) return c;
            return StringComparer.Ordinal.Compare(a.FullPath, b.FullPath);
        }

        private static bool SameDefGroup(TranslationUnit a, TranslationUnit b)
        {
            return string.Equals(a.SourceFile, b.SourceFile, StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.DefType, b.DefType, StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.DefName, b.DefName, StringComparison.Ordinal);
        }

        /// <summary>顶层字段排序：label=0, labelShort=1, description=2, descriptionShort=3，其余=4（保持文档顺序）。</summary>
        private static int TopLevelFieldRank(TranslationUnit unit)
        {
            if (unit == null) return 4;
            if (!string.Equals(unit.FieldPath ?? "", unit.Field ?? "", StringComparison.OrdinalIgnoreCase)) return 4;
            string field = (unit.Field ?? "").Trim();
            if (string.Equals(field, "label", StringComparison.OrdinalIgnoreCase)) return 0;
            if (string.Equals(field, "labelShort", StringComparison.OrdinalIgnoreCase)) return 1;
            if (string.Equals(field, "description", StringComparison.OrdinalIgnoreCase)) return 2;
            if (string.Equals(field, "descriptionShort", StringComparison.OrdinalIgnoreCase)) return 3;
            return 4;
        }

        // ------------------------------------------------------------------ 路径/文件工具

        private static List<string> EnumerateXmlFiles(string directory, bool recursive)
        {
            var result = new List<string>();
            if (!SafeDirectoryExists(directory)) return result;
            string[] files;
            try
            {
                files = Directory.GetFiles(directory, "*", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly);
            }
            catch
            {
                return result;
            }
            for (int i = 0; i < files.Length; i++)
            {
                if (!string.Equals(Path.GetExtension(files[i]), ".xml", StringComparison.OrdinalIgnoreCase)) continue;
                result.Add(files[i]);
            }
            result.Sort(delegate(string a, string b)
            {
                int c = StringComparer.OrdinalIgnoreCase.Compare(a, b);
                return c != 0 ? c : StringComparer.Ordinal.Compare(a, b);
            });
            return result;
        }

        private static string ToRelativePath(string root, string fullPath)
        {
            try
            {
                if (string.IsNullOrEmpty(fullPath)) return "";
                string normalizedFull = fullPath.Replace('\\', '/');
                string normalizedRoot = (root ?? "").Replace('\\', '/').TrimEnd('/');
                if (normalizedRoot.Length > 0 && normalizedFull.Length > normalizedRoot.Length
                    && normalizedFull.StartsWith(normalizedRoot + "/", StringComparison.OrdinalIgnoreCase))
                {
                    return normalizedFull.Substring(normalizedRoot.Length + 1);
                }
                return Path.GetFileName(fullPath).Replace('\\', '/');
            }
            catch
            {
                return Path.GetFileName(fullPath ?? "").Replace('\\', '/');
            }
        }

        private static string CombineWithRoot(string root, string relative)
        {
            try
            {
                if (string.IsNullOrEmpty(relative)) return "";
                return Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            }
            catch
            {
                return "";
            }
        }

        private static string DirectoryName(string root)
        {
            try
            {
                string name = Path.GetFileName((root ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                return string.IsNullOrWhiteSpace(name) ? "mod" : name;
            }
            catch
            {
                return "mod";
            }
        }

        private static string SafeFullPath(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return "";
                return Path.GetFullPath(path);
            }
            catch
            {
                return "";
            }
        }

        private static bool SafeDirectoryExists(string path)
        {
            try { return !string.IsNullOrEmpty(path) && Directory.Exists(path); }
            catch { return false; }
        }
    }
}
