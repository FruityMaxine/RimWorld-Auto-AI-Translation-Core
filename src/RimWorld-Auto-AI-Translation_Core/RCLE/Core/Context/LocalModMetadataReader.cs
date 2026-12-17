// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Xml;
using Rcle.Core.Models;
using Rcle.Core.Util;

namespace Rcle.Core.Context
{
    /// <summary>
    /// 读取本地 Mod 的安全元数据：About.xml、PublishedFileId.txt、根目录说明文档、LoadFolders 有效目录统计、
    /// Defs 统计、DLL 程序集标识（仅 AssemblyName，不读取 DLL 内的字符串资源）以及稳定的源指纹。
    /// 所有步骤都容忍缺失/损坏文件，问题记录在 <see cref="LocalModMetadata.Warnings"/> 中，绝不抛出。
    /// </summary>
    public static class LocalModMetadataReader
    {
        /// <summary>单个说明文档最多读取的字节数（32 KB）。</summary>
        public const int MaxDocumentBytes = 32 * 1024;
        /// <summary>README + CHANGELOG + 其它说明文档合计的字符上限（96 K 字符）。</summary>
        public const int MaxAggregateDocumentChars = 96 * 1024;
        /// <summary>DefNameSamples 最多保留的 defName 个数（按首次出现顺序，超过后只累计已存在的键）。</summary>
        public const int MaxDefNameSamples = 200;

        private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

        private static readonly string[] ExcludedDocumentPrefixes =
        {
            "LICENSE", "LICENCE", "COPYING", "NOTICE", "THIRD_PARTY", "THIRD-PARTY", "THIRDPARTY",
            "COPYRIGHT", "DISCLAIMER", "CREDITS", "AUTHORS", "CONTRIBUTORS", "PATENTS", "TRADEMARK",
            "PRIVACY", "TERMS", "CODE_OF_CONDUCT", "PUBLISHEDFILEID"
        };

        /// <summary>
        /// 读取本地 Mod 元数据（按 gameVersion 解析 LoadFolders）。
        /// </summary>
        public static LocalModMetadata Read(string modRootDir, string gameVersion = "1.7")
        {
            ModLayout layout = ModLayoutResolver.Resolve(modRootDir, gameVersion);
            return Read(modRootDir, layout);
        }

        /// <summary>
        /// 使用已解析的 <see cref="ModLayout"/> 读取本地 Mod 元数据，避免重复解析 LoadFolders。
        /// resolvedLayout 为空时按 modRootDir 重新解析。
        /// </summary>
        public static LocalModMetadata Read(string modRootDir, ModLayout resolvedLayout)
        {
            var meta = new LocalModMetadata();
            string root = "";
            try
            {
                if (resolvedLayout == null || string.IsNullOrEmpty(resolvedLayout.RootDir))
                {
                    resolvedLayout = ModLayoutResolver.Resolve(modRootDir);
                }

                root = resolvedLayout.RootDir ?? "";
                if (root.Length == 0)
                {
                    meta.Warnings.Add("Mod 根目录为空或无效，无法读取元数据。");
                    return meta;
                }

                meta.RootDir = root;
                meta.PackageId = "";
                meta.Name = "";
                meta.Author = "";
                meta.Description = "";
                meta.ModVersion = "";
                meta.PublishedFileId = "";
                meta.ReadmeText = "";
                meta.ChangelogText = "";
                meta.SourceFingerprint = "";
                meta.LoadFolders = CloneLoadFolders(resolvedLayout.LoadFolders);
                if (resolvedLayout.Warnings != null) meta.Warnings.AddRange(resolvedLayout.Warnings);

                if (!SafeDirectoryExists(root))
                {
                    meta.Warnings.Add("Mod 根目录不存在: " + root);
                }

                ReadAbout(root, meta);
                ApplyAboutFallbacks(root, meta);
                ReadPublishedFileId(root, meta);
                ReadDocuments(root, meta);
                CollectLayoutStats(root, resolvedLayout, meta);
                CollectDllMetadata(root, resolvedLayout, meta);

                try
                {
                    meta.SourceFingerprint = ComputeFingerprint(root, resolvedLayout);
                }
                catch (Exception ex)
                {
                    meta.Warnings.Add("计算源指纹失败: " + ex.Message);
                    meta.SourceFingerprint = "";
                }
            }
            catch (Exception ex)
            {
                meta.Warnings.Add("读取本地 Mod 元数据失败: " + ex.Message);
            }

            if (meta.RootDir == null) meta.RootDir = root;
            return meta;
        }

        // ------------------------------------------------------------------ About.xml

        private static void ReadAbout(string root, LocalModMetadata meta)
        {
            string aboutPath = Path.Combine(root, "About", "About.xml");
            if (!SafeFileExists(aboutPath))
            {
                meta.Warnings.Add("缺少 About/About.xml，将使用目录名与回退 packageId。");
                return;
            }

            try
            {
                var doc = new XmlDocument();
                doc.XmlResolver = null;
                doc.Load(aboutPath);
                XmlElement about = doc.DocumentElement;
                if (about == null)
                {
                    meta.Warnings.Add("About/About.xml 没有根元素。");
                    return;
                }

                meta.Name = GetChildText(about, "name");
                meta.Author = GetChildText(about, "author");
                meta.PackageId = GetChildText(about, "packageId");
                meta.Description = GetChildText(about, "description");

                string modVersion = GetChildText(about, "modVersion");
                if (modVersion.Length == 0) modVersion = GetChildText(about, "version");
                meta.ModVersion = modVersion;

                XmlElement supported = FindDirectChild(about, "supportedVersions");
                if (supported != null)
                {
                    foreach (XmlNode node in supported.ChildNodes)
                    {
                        var li = node as XmlElement;
                        if (li == null || !string.Equals(li.Name, "li", StringComparison.OrdinalIgnoreCase)) continue;
                        string value = (li.InnerText ?? "").Trim();
                        if (value.Length == 0) continue;
                        if (!ContainsIgnoreCase(meta.SupportedVersions, value)) meta.SupportedVersions.Add(value);
                    }
                }

                XmlElement dependencies = FindDirectChild(about, "modDependencies");
                if (dependencies != null)
                {
                    foreach (XmlNode node in dependencies.ChildNodes)
                    {
                        var li = node as XmlElement;
                        if (li == null) continue;
                        if (!string.Equals(li.Name, "li", StringComparison.OrdinalIgnoreCase)) continue;
                        var dependency = new ModDependency
                        {
                            PackageId = GetChildText(li, "packageId"),
                            DisplayName = GetChildText(li, "displayName"),
                            SteamWorkshopUrl = GetChildText(li, "steamWorkshopUrl")
                        };
                        if (dependency.PackageId.Length == 0 && dependency.DisplayName.Length == 0 && dependency.SteamWorkshopUrl.Length == 0)
                        {
                            continue;
                        }
                        meta.Dependencies.Add(dependency);
                    }
                }
                // loadAfter / loadBefore 等排序信息与翻译上下文无关，安全忽略。
            }
            catch (Exception ex)
            {
                meta.Warnings.Add("About/About.xml 解析失败，字段使用回退值: " + ex.Message);
            }
        }

        private static void ApplyAboutFallbacks(string root, LocalModMetadata meta)
        {
            string dirName = SafeDirectoryName(root);

            if (string.IsNullOrWhiteSpace(meta.PackageId))
            {
                // 缺失 packageId 时使用目录名的短哈希生成稳定、可读的回退 ID。
                string basis = dirName.ToLowerInvariant();
                meta.PackageId = "unknown." + RcleHashing.ShortHex(basis, 8);
                meta.Warnings.Add("About.xml 缺少 packageId，已由目录名生成回退值: " + meta.PackageId);
            }
            else
            {
                meta.PackageId = meta.PackageId.Trim();
            }

            if (string.IsNullOrWhiteSpace(meta.Name))
            {
                meta.Name = dirName;
                meta.Warnings.Add("About.xml 缺少 name，已使用目录名: " + dirName);
            }
        }

        // ------------------------------------------------------------------ PublishedFileId.txt

        private static void ReadPublishedFileId(string root, LocalModMetadata meta)
        {
            string[] candidates =
            {
                Path.Combine(root, "About", "PublishedFileId.txt"),
                Path.Combine(root, "PublishedFileId.txt")
            };
            for (int i = 0; i < candidates.Length; i++)
            {
                string path = candidates[i];
                if (!SafeFileExists(path)) continue;
                try
                {
                    meta.PublishedFileId = (File.ReadAllText(path) ?? "").Trim();
                    return;
                }
                catch (Exception ex)
                {
                    meta.Warnings.Add("PublishedFileId.txt 读取失败: " + ex.Message);
                    return;
                }
            }
        }

        // ------------------------------------------------------------------ README / CHANGELOG / 其它说明文档

        private static void ReadDocuments(string root, LocalModMetadata meta)
        {
            var eligible = new List<string>(); // 仅文件名（根目录）
            string[] files;
            try
            {
                files = Directory.GetFiles(root);
            }
            catch (Exception ex)
            {
                meta.Warnings.Add("枚举 Mod 根目录说明文档失败: " + ex.Message);
                return;
            }

            for (int i = 0; i < files.Length; i++)
            {
                string name = Path.GetFileName(files[i]);
                if (name.Length == 0) continue;
                string extension = Path.GetExtension(name);
                if (!string.Equals(extension, ".md", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(extension, ".txt", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (IsExcludedDocumentName(name)) continue;
                eligible.Add(name);
            }

            eligible.Sort(delegate(string a, string b)
            {
                int c = StringComparer.OrdinalIgnoreCase.Compare(a, b);
                return c != 0 ? c : StringComparer.Ordinal.Compare(a, b);
            });

            string primaryReadme = PickPrimaryDocument(eligible, "README");
            string primaryChangelog = PickPrimaryDocument(eligible, "CHANGELOG");

            var ordered = new List<string>();
            if (primaryReadme != null) ordered.Add(primaryReadme);
            if (primaryChangelog != null) ordered.Add(primaryChangelog);
            for (int i = 0; i < eligible.Count; i++)
            {
                string name = eligible[i];
                if (string.Equals(name, primaryReadme, StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(name, primaryChangelog, StringComparison.OrdinalIgnoreCase)) continue;
                ordered.Add(name);
            }

            int remainingChars = MaxAggregateDocumentChars;
            bool skippedByBudget = false;
            for (int i = 0; i < ordered.Count; i++)
            {
                string name = ordered[i];
                if (remainingChars <= 0)
                {
                    skippedByBudget = true;
                    break;
                }

                string path = Path.Combine(root, name);
                string text = ReadTextFileLimited(path, MaxDocumentBytes);
                if (text == null)
                {
                    meta.Warnings.Add("说明文档读取失败，已跳过: " + name);
                    continue;
                }
                text = text.Trim();
                if (text.Length == 0) continue;
                if (text.Length > remainingChars) text = text.Substring(0, remainingChars);
                remainingChars -= text.Length;

                if (string.Equals(name, primaryReadme, StringComparison.OrdinalIgnoreCase))
                {
                    meta.ReadmeText = text;
                }
                else if (string.Equals(name, primaryChangelog, StringComparison.OrdinalIgnoreCase))
                {
                    meta.ChangelogText = text;
                }
                else
                {
                    meta.ExtraDocuments[name] = text;
                }
            }

            if (skippedByBudget)
            {
                meta.Warnings.Add("说明文档合计超过聚合上限 " + MaxAggregateDocumentChars + " 字符，其余文档未纳入上下文。");
            }
        }

        /// <summary>
        /// 按字节上限读取文本文件（默认 32 KB），自动识别 UTF-8 / UTF-16 BOM。失败返回 null。
        /// 这是本类读取说明文档的唯一入口，保证不会把超大文件整份读入内存。
        /// </summary>
        public static string ReadTextFileLimited(string path, int maxBytes)
        {
            if (maxBytes < 0) maxBytes = 0;
            try
            {
                if (!File.Exists(path)) return null;
                byte[] buffer;
                int length = 0;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    int wanted = (int)Math.Min(maxBytes, stream.Length);
                    buffer = new byte[wanted];
                    while (length < wanted)
                    {
                        int read = stream.Read(buffer, length, wanted - length);
                        if (read <= 0) break;
                        length += read;
                    }
                }
                if (length < buffer.Length) Array.Resize(ref buffer, length);
                if (buffer.Length == 0) return "";

                int offset = 0;
                Encoding encoding = new UTF8Encoding(false, false);
                if (buffer.Length >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF)
                {
                    offset = 3;
                }
                else if (buffer.Length >= 4 && buffer[0] == 0xFF && buffer[1] == 0xFE && buffer[2] == 0x00 && buffer[3] == 0x00)
                {
                    offset = 4;
                    encoding = Encoding.UTF32;
                }
                else if (buffer.Length >= 2 && buffer[0] == 0xFF && buffer[1] == 0xFE)
                {
                    offset = 2;
                    encoding = Encoding.Unicode;
                }
                else if (buffer.Length >= 2 && buffer[0] == 0xFE && buffer[1] == 0xFF)
                {
                    offset = 2;
                    encoding = Encoding.BigEndianUnicode;
                }

                string text = encoding.GetString(buffer, offset, buffer.Length - offset);
                if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
                return text;
            }
            catch
            {
                return null;
            }
        }

        private static bool IsExcludedDocumentName(string fileName)
        {
            string baseName = Path.GetFileNameWithoutExtension(fileName ?? "");
            if (baseName.Length == 0) return true;
            string upper = baseName.ToUpperInvariant();
            for (int i = 0; i < ExcludedDocumentPrefixes.Length; i++)
            {
                if (upper.StartsWith(ExcludedDocumentPrefixes[i], StringComparison.Ordinal)) return true;
            }
            if (upper.IndexOf("LICENSE", StringComparison.Ordinal) >= 0 || upper.IndexOf("LICENCE", StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        private static string PickPrimaryDocument(List<string> names, string stem)
        {
            string best = null;
            int bestRank = int.MaxValue;
            for (int i = 0; i < names.Count; i++)
            {
                string name = names[i];
                string baseName = Path.GetFileNameWithoutExtension(name);
                if (string.IsNullOrEmpty(baseName)) continue;
                bool isExact = string.Equals(baseName, stem, StringComparison.OrdinalIgnoreCase);
                bool isPrefixed = baseName.StartsWith(stem, StringComparison.OrdinalIgnoreCase);
                if (!isExact && !isPrefixed) continue;
                string extension = Path.GetExtension(name) ?? "";
                int extRank = string.Equals(extension, ".md", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
                int rank = (isExact ? 0 : 2) + extRank;
                if (rank < bestRank || (rank == bestRank && string.Compare(name, best, StringComparison.OrdinalIgnoreCase) < 0))
                {
                    best = name;
                    bestRank = rank;
                }
            }
            return best;
        }

        // ------------------------------------------------------------------ 目录统计（Defs / Languages）

        private static void CollectLayoutStats(string root, ModLayout layout, LocalModMetadata meta)
        {
            // 语言文件夹名（Languages 下的一级目录）
            var languages = new List<string>();
            for (int i = 0; i < layout.LanguagesDirs.Count; i++)
            {
                string languagesDir = layout.LanguagesDirs[i];
                string[] dirs;
                try { dirs = Directory.GetDirectories(languagesDir); }
                catch (Exception ex)
                {
                    meta.Warnings.Add("枚举 Languages 目录失败: " + ToRelativePath(root, languagesDir) + " (" + ex.Message + ")");
                    continue;
                }
                for (int j = 0; j < dirs.Length; j++)
                {
                    string name = Path.GetFileName(dirs[j]);
                    if (name.Length == 0) continue;
                    if (!ContainsIgnoreCase(languages, name)) languages.Add(name);
                }
            }
            languages.Sort(delegate(string a, string b)
            {
                int c = StringComparer.OrdinalIgnoreCase.Compare(a, b);
                return c != 0 ? c : StringComparer.Ordinal.Compare(a, b);
            });
            meta.Languages = languages;

            // 有效的 Defs XML 文件（绝对路径）
            var defFiles = new List<string>();
            var defSeen = new HashSet<string>(PathComparer);
            for (int i = 0; i < layout.DefsDirs.Count; i++)
            {
                List<string> xmlFiles = EnumerateFiles(layout.DefsDirs[i], ".xml", meta.Warnings, root);
                for (int j = 0; j < xmlFiles.Count; j++)
                {
                    if (defSeen.Add(xmlFiles[j])) defFiles.Add(xmlFiles[j]);
                }
            }
            defFiles.Sort(delegate(string a, string b)
            {
                int c = StringComparer.OrdinalIgnoreCase.Compare(a, b);
                return c != 0 ? c : StringComparer.Ordinal.Compare(a, b);
            });
            meta.DefFilePaths = defFiles;

            // DefTypeCounts / DefNameSamples
            var typeCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var nameCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            bool nameCapReached = false;
            for (int i = 0; i < defFiles.Count; i++)
            {
                ParseDefStatistics(defFiles[i], root, typeCounts, nameCounts, ref nameCapReached, meta.Warnings);
            }
            meta.DefTypeCounts = SortCounts(typeCounts);
            meta.DefNameSamples = SortCounts(nameCounts);
            if (nameCapReached)
            {
                meta.Warnings.Add("DefNameSamples 已达上限 " + MaxDefNameSamples + " 个，后续新的 defName 未计入统计。");
            }

            // Keyed 文件数：所有语言目录下 <lang>/Keyed 中的 XML 文件
            int keyedCount = 0;
            for (int i = 0; i < layout.LanguagesDirs.Count; i++)
            {
                string languagesDir = layout.LanguagesDirs[i];
                string[] langDirs;
                try { langDirs = Directory.GetDirectories(languagesDir); }
                catch { continue; }
                for (int j = 0; j < langDirs.Length; j++)
                {
                    string keyedDir = Path.Combine(langDirs[j], "Keyed");
                    if (!SafeDirectoryExists(keyedDir)) continue;
                    keyedCount += EnumerateFiles(keyedDir, ".xml", null, root).Count;
                }
            }
            meta.KeyedFileCount = keyedCount;
        }

        private static void ParseDefStatistics(string file, string root, Dictionary<string, int> typeCounts,
            Dictionary<string, int> nameCounts, ref bool nameCapReached, List<string> warnings)
        {
            string relative = ToRelativePath(root, file);
            try
            {
                var doc = new XmlDocument();
                doc.XmlResolver = null;
                doc.Load(file);
                XmlElement defsRoot = doc.DocumentElement;
                if (defsRoot == null || !string.Equals(defsRoot.Name, "defs", StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add("Defs 文件根元素不是 defs，已跳过统计: " + relative);
                    return;
                }

                foreach (XmlNode node in defsRoot.ChildNodes)
                {
                    var def = node as XmlElement;
                    if (def == null) continue;
                    string defType = def.Name;
                    if (string.IsNullOrEmpty(defType)) continue;
                    Increment(typeCounts, defType);

                    string defName = GetChildText(def, "defName");
                    if (defName.Length == 0) continue;
                    if (nameCounts.ContainsKey(defName))
                    {
                        nameCounts[defName] = nameCounts[defName] + 1;
                    }
                    else if (nameCounts.Count < MaxDefNameSamples)
                    {
                        nameCounts[defName] = 1;
                    }
                    else
                    {
                        nameCapReached = true;
                    }
                }
            }
            catch (Exception ex)
            {
                warnings.Add("Defs 文件解析失败，已跳过 " + relative + ": " + ex.Message);
            }
        }

        private static Dictionary<string, int> SortCounts(Dictionary<string, int> source)
        {
            var keys = new List<string>(source.Keys);
            keys.Sort(delegate(string a, string b)
            {
                int c = StringComparer.OrdinalIgnoreCase.Compare(a, b);
                return c != 0 ? c : StringComparer.Ordinal.Compare(a, b);
            });
            var sorted = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < keys.Count; i++) sorted[keys[i]] = source[keys[i]];
            return sorted;
        }

        // ------------------------------------------------------------------ DLL 元数据

        private static void CollectDllMetadata(string root, ModLayout layout, LocalModMetadata meta)
        {
            var fullPaths = new List<string>();
            var rels = new List<string>();
            for (int i = 0; i < layout.AssembliesDirs.Count; i++)
            {
                string assembliesDir = layout.AssembliesDirs[i];
                List<string> dllFiles = EnumerateFiles(assembliesDir, ".dll", meta.Warnings, root);
                for (int j = 0; j < dllFiles.Count; j++)
                {
                    string relative = ToRelativePath(root, dllFiles[j]);
                    if (string.IsNullOrEmpty(relative)) continue;
                    rels.Add(relative);
                    fullPaths.Add(dllFiles[j]);
                }
            }

            // 按相对路径排序（保持与 fullPaths 的对应关系）。
            var order = new List<int>();
            for (int i = 0; i < rels.Count; i++) order.Add(i);
            order.Sort(delegate(int a, int b)
            {
                int c = StringComparer.OrdinalIgnoreCase.Compare(rels[a], rels[b]);
                return c != 0 ? c : StringComparer.Ordinal.Compare(rels[a], rels[b]);
            });

            var sortedRels = new List<string>();
            var sortedFulls = new List<string>();
            for (int i = 0; i < order.Count; i++)
            {
                string rel = rels[order[i]];
                if (ContainsIgnoreCase(sortedRels, rel)) continue;
                sortedRels.Add(rel);
                sortedFulls.Add(fullPaths[order[i]]);
            }
            meta.DllFiles = sortedRels;

            for (int i = 0; i < sortedRels.Count; i++)
            {
                string relative = sortedRels[i];
                string fullPath = sortedFulls[i];
                try
                {
                    // 只读取程序集标识（名称/版本），绝不 Assembly.Load，也不读取 DLL 里的字符串资源。
                    AssemblyName assemblyName = AssemblyName.GetAssemblyName(fullPath);
                    string name = assemblyName.Name ?? "";
                    string version = assemblyName.Version != null ? assemblyName.Version.ToString() : "";
                    meta.DllIdentities.Add(relative + " | " + name + ", Version=" + version);
                }
                catch (Exception ex)
                {
                    meta.Warnings.Add("DLL 程序集标识读取失败，已忽略 " + relative + ": " + ex.Message);
                }
            }
        }

        // ------------------------------------------------------------------ 源指纹

        /// <summary>
        /// 稳定的源指纹：相对路径 + 文件长度 + 最后写入时间（meta/说明文档额外含内容 SHA-256），
        /// 覆盖 About.xml、LoadFolders.xml、PublishedFileId.txt、说明文档、Defs / Languages / Assemblies 文件列表。
        /// 不包含 Mod 的绝对路径，不包含临时/构建产物。目录缺失时对应部分为空，不抛异常。
        /// </summary>
        public static string ComputeFingerprint(string modRootDir, ModLayout layout)
        {
            try
            {
                if (layout == null) layout = ModLayoutResolver.Resolve(modRootDir);
                string root = layout.RootDir ?? "";
                if (root.Length == 0) return "";
                var lines = new List<string>();

                string[] metaFiles =
                {
                    "About/About.xml", "LoadFolders.xml", "About/LoadFolders.xml",
                    "About/PublishedFileId.txt", "PublishedFileId.txt"
                };
                for (int i = 0; i < metaFiles.Length; i++)
                {
                    AddFileLine(lines, root, Path.Combine(root, metaFiles[i].Replace('/', Path.DirectorySeparatorChar)), "meta|" + metaFiles[i] + "|", true);
                }

                // 根目录说明文档（与 ReadDocuments 的筛选规则一致，不受聚合截断影响）。
                try
                {
                    string[] rootFiles = Directory.GetFiles(root);
                    var docs = new List<string>();
                    for (int i = 0; i < rootFiles.Length; i++)
                    {
                        string name = Path.GetFileName(rootFiles[i]);
                        if (name.Length == 0) continue;
                        string extension = Path.GetExtension(name);
                        if (!string.Equals(extension, ".md", StringComparison.OrdinalIgnoreCase)
                            && !string.Equals(extension, ".txt", StringComparison.OrdinalIgnoreCase)) continue;
                        if (IsExcludedDocumentName(name)) continue;
                        docs.Add(name);
                    }
                    docs.Sort(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < docs.Count; i++)
                    {
                        AddFileLine(lines, root, Path.Combine(root, docs[i]), "doc|" + docs[i] + "|", true);
                    }
                }
                catch { }

                AddTreeLines(lines, root, layout.DefsDirs, "defs|", false);
                AddTreeLines(lines, root, layout.LanguagesDirs, "lang|", false);
                AddTreeLines(lines, root, layout.AssembliesDirs, "asm|", false);

                lines.Sort(StringComparer.Ordinal);
                string manifest = string.Join("\n", lines.ToArray());
                return RcleHashing.Sha256Hex(manifest);
            }
            catch
            {
                return "";
            }
        }

        private static void AddTreeLines(List<string> lines, string root, List<string> dirs, string prefix, bool includeContentHash)
        {
            if (dirs == null) return;
            var seen = new HashSet<string>(PathComparer);
            for (int i = 0; i < dirs.Count; i++)
            {
                List<string> files = EnumerateFiles(dirs[i], null, null, root);
                for (int j = 0; j < files.Count; j++)
                {
                    string full = files[j];
                    if (!seen.Add(full)) continue;
                    AddFileLine(lines, root, full, prefix, includeContentHash);
                }
            }
        }

        private static void AddFileLine(List<string> lines, string root, string fullPath, string prefix, bool includeContentHash)
        {
            try
            {
                if (!File.Exists(fullPath)) return;
                var info = new FileInfo(fullPath);
                string relative = ToRelativePath(root, fullPath);
                string line = prefix + relative + "|" + info.Length.ToString(CultureInfo.InvariantCulture)
                    + "|" + info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
                if (includeContentHash)
                {
                    string hash = RcleHashing.Sha256FileHex(fullPath);
                    if (hash.Length == 0) return;
                    line += "|" + hash;
                }
                lines.Add(line);
            }
            catch
            {
                // 单个文件无法读取时跳过，不影响整体指纹计算。
            }
        }

        // ------------------------------------------------------------------ 公共工具

        /// <summary>递归枚举目录下指定扩展名的文件（扩展名为 null 表示所有文件），返回排序后的绝对路径；失败返回空列表。</summary>
        private static List<string> EnumerateFiles(string directory, string extension, List<string> warnings, string root)
        {
            var result = new List<string>();
            if (!SafeDirectoryExists(directory)) return result;
            string[] files;
            try
            {
                files = Directory.GetFiles(directory, "*", SearchOption.AllDirectories);
            }
            catch (Exception ex)
            {
                if (warnings != null) warnings.Add("枚举目录失败: " + ToRelativePath(root, directory) + " (" + ex.Message + ")");
                return result;
            }

            for (int i = 0; i < files.Length; i++)
            {
                string file = files[i];
                if (extension != null && !string.Equals(Path.GetExtension(file), extension, StringComparison.OrdinalIgnoreCase)) continue;
                result.Add(file);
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

        private static string SafeDirectoryName(string root)
        {
            try
            {
                string name = Path.GetFileName((root ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrWhiteSpace(name))
                {
                    string full = Path.GetFullPath(root ?? "");
                    name = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                }
                return string.IsNullOrWhiteSpace(name) ? "mod" : name;
            }
            catch
            {
                return "mod";
            }
        }

        private static Dictionary<string, List<string>> CloneLoadFolders(Dictionary<string, List<string>> source)
        {
            var copy = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (source == null) return copy;
            foreach (KeyValuePair<string, List<string>> pair in source)
            {
                copy[pair.Key] = pair.Value != null ? new List<string>(pair.Value) : new List<string>();
            }
            return copy;
        }

        private static XmlElement FindDirectChild(XmlElement parent, string name)
        {
            if (parent == null) return null;
            foreach (XmlNode node in parent.ChildNodes)
            {
                var element = node as XmlElement;
                if (element == null) continue;
                if (string.Equals(element.Name, name, StringComparison.OrdinalIgnoreCase)) return element;
            }
            return null;
        }

        private static string GetChildText(XmlElement parent, string name)
        {
            XmlElement child = FindDirectChild(parent, name);
            if (child == null) return "";
            return (child.InnerText ?? "").Trim();
        }

        private static bool ContainsIgnoreCase(List<string> list, string value)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static void Increment(Dictionary<string, int> counts, string key)
        {
            int current;
            counts.TryGetValue(key, out current);
            counts[key] = current + 1;
        }

        private static bool SafeFileExists(string path)
        {
            try { return !string.IsNullOrEmpty(path) && File.Exists(path); }
            catch { return false; }
        }

        private static bool SafeDirectoryExists(string path)
        {
            try { return !string.IsNullOrEmpty(path) && Directory.Exists(path); }
            catch { return false; }
        }
    }
}
