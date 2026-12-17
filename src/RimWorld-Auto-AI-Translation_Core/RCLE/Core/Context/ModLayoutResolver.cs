// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;

namespace Rcle.Core.Context
{
    /// <summary>
    /// 解析后的 Mod 目录布局。所有路径均为绝对路径（已去重、确定性排序）；
    /// LoadFolders 字典保留 XML 中的版本标签到条目（相对路径，"/" 表示 Mod 根目录）的原始映射。
    /// </summary>
    public sealed class ModLayout
    {
        /// <summary>Mod 根目录的绝对路径（无末尾分隔符）。</summary>
        public string RootDir { get; set; }
        /// <summary>解析时请求的游戏版本（已去掉前缀 v）。</summary>
        public string GameVersion { get; set; }
        /// <summary>实际选中的 LoadFolders 版本节点（如 "v1.7" 或 "default"）；回退根目录时为空字符串。</summary>
        public string SelectedVersionKey { get; set; }
        /// <summary>本次解析实际读取的 LoadFolders.xml 绝对路径；不存在时为空字符串。</summary>
        public string LoadFoldersPath { get; set; }
        /// <summary>活动文件夹绝对路径列表（仅包含实际存在的目录，已排序去重）。</summary>
        public List<string> ActiveFolders { get; set; }
        /// <summary>活动文件夹下的 Defs 目录绝对路径列表。</summary>
        public List<string> DefsDirs { get; set; }
        /// <summary>活动文件夹下的 Languages 目录绝对路径列表。</summary>
        public List<string> LanguagesDirs { get; set; }
        /// <summary>活动文件夹下的 Patches 目录绝对路径列表。</summary>
        public List<string> PatchesDirs { get; set; }
        /// <summary>活动文件夹下的 Assemblies 目录绝对路径列表（追加字段，供 DLL 元数据读取使用）。</summary>
        public List<string> AssembliesDirs { get; set; }
        /// <summary>LoadFolders.xml 原始字典：版本标签 → 条目列表（"/" 表示根目录）。</summary>
        public Dictionary<string, List<string>> LoadFolders { get; set; }
        /// <summary>解析过程中的非致命警告（损坏 XML、缺失目录等）。</summary>
        public List<string> Warnings { get; set; }

        public ModLayout()
        {
            RootDir = "";
            GameVersion = "";
            SelectedVersionKey = "";
            LoadFoldersPath = "";
            ActiveFolders = new List<string>();
            DefsDirs = new List<string>();
            LanguagesDirs = new List<string>();
            PatchesDirs = new List<string>();
            AssembliesDirs = new List<string>();
            LoadFolders = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            Warnings = new List<string>();
        }
    }

    /// <summary>
    /// 解析 RimWorld 的 LoadFolders.xml 并给出当前游戏版本下的有效文件夹布局。
    /// 规则：精确匹配 v{version}；否则选择不超过当前版本的最近版本；否则 default；否则仅根目录。
    /// 所有异常都在内部消化并记录到 <see cref="ModLayout.Warnings"/>，不向调用方抛出。
    /// </summary>
    public static class ModLayoutResolver
    {
        public const string DefaultGameVersion = "1.7";
        public const string DefaultVersionKey = "default";
        public const string RootFolderMarker = "/";

        private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

        /// <summary>
        /// 解析 Mod 的活动文件夹与有效 Defs / Languages / Patches / Assemblies 目录。
        /// 根目录优先读取 &lt;modRoot&gt;/LoadFolders.xml；缺失时兼容读取 &lt;modRoot&gt;/About/LoadFolders.xml（1.7 兼容兜底）。
        /// </summary>
        public static ModLayout Resolve(string modRootDir, string gameVersion = "1.7")
        {
            var layout = new ModLayout();
            string version = NormalizeGameVersion(gameVersion);
            layout.GameVersion = version;

            if (string.IsNullOrWhiteSpace(modRootDir))
            {
                layout.Warnings.Add("Mod 根目录为空，无法解析布局。");
                return layout;
            }

            string root;
            try
            {
                root = TrimTrailingSeparators(Path.GetFullPath(modRootDir));
            }
            catch (Exception ex)
            {
                layout.Warnings.Add("Mod 根目录路径无效: " + ex.Message);
                return layout;
            }

            layout.RootDir = root;
            bool rootExists = SafeDirectoryExists(root);
            if (!rootExists) layout.Warnings.Add("Mod 根目录不存在: " + root);

            string loadFoldersPath = FindLoadFoldersFile(root);
            var loadFolders = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (loadFoldersPath != null)
            {
                layout.LoadFoldersPath = loadFoldersPath;
                string xml = SafeReadAllText(loadFoldersPath);
                if (xml == null)
                {
                    layout.Warnings.Add("LoadFolders.xml 读取失败，已回退根目录: " + NormalizeRelative(loadFoldersPath, root));
                }
                else
                {
                    List<string> parseWarnings;
                    loadFolders = ParseLoadFolders(xml, out parseWarnings);
                    for (int i = 0; i < parseWarnings.Count; i++)
                    {
                        layout.Warnings.Add(NormalizeRelative(loadFoldersPath, root) + " " + parseWarnings[i]);
                    }
                }
            }

            layout.LoadFolders = loadFolders;
            layout.SelectedVersionKey = "";

            string selectedKey = SelectVersionKey(loadFolders, version);
            var active = new List<string>();
            if (selectedKey != null)
            {
                layout.SelectedVersionKey = selectedKey;
                List<string> entries;
                if (loadFolders.TryGetValue(selectedKey, out entries) && entries != null && entries.Count > 0)
                {
                    for (int i = 0; i < entries.Count; i++)
                    {
                        string entry = entries[i];
                        if (string.IsNullOrWhiteSpace(entry)) continue;
                        string fullPath;
                        if (entry == RootFolderMarker)
                        {
                            fullPath = root;
                        }
                        else
                        {
                            try
                            {
                                fullPath = TrimTrailingSeparators(Path.GetFullPath(Path.Combine(root, entry.Replace('/', Path.DirectorySeparatorChar))));
                            }
                            catch (Exception ex)
                            {
                                layout.Warnings.Add("LoadFolders 条目路径无效，已跳过: " + entry + " (" + ex.Message + ")");
                                continue;
                            }

                            if (!IsInsideRoot(root, fullPath))
                            {
                                layout.Warnings.Add("LoadFolders 条目越过 Mod 根目录，已跳过: " + entry);
                                continue;
                            }
                        }

                        if (!SafeDirectoryExists(fullPath))
                        {
                            layout.Warnings.Add("LoadFolders 条目目录不存在，已跳过: " + entry);
                            continue;
                        }

                        AddUnique(active, fullPath);
                    }
                }
                else
                {
                    layout.Warnings.Add("LoadFolders 版本节点 " + selectedKey + " 没有有效条目，已回退根目录。");
                }
            }

            // RimWorld's ModContentPack.InitLoadFolders fallback when a mod has no
            // LoadFolders.xml (or no matching entries): load <root>/<currentVersion> if it
            // exists, otherwise the highest version-named folder <= current; then Common and
            // root. Many older mods keep their only Defs / Languages under 1.6/ and rely on
            // this automatic detection. Without it their display text appears as "0 units".
            if (active.Count == 0 && rootExists && (loadFolders == null || loadFolders.Count == 0))
            {
                AddAutoVersionFolders(active, root, version);
            }

            if (active.Count == 0)
            {
                if (rootExists)
                {
                    active.Add(root);
                }
                else
                {
                    layout.Warnings.Add("没有任何可用的活动文件夹。");
                }
            }

            layout.ActiveFolders = SortPaths(active);

            // 派生目录：只保留实际存在的目录。
            for (int i = 0; i < layout.ActiveFolders.Count; i++)
            {
                string folder = layout.ActiveFolders[i];
                AddSubdirectoryIfExists(folder, "Defs", layout.DefsDirs);
                AddSubdirectoryIfExists(folder, "Languages", layout.LanguagesDirs);
                AddSubdirectoryIfExists(folder, "Patches", layout.PatchesDirs);
                AddSubdirectoryIfExists(folder, "Assemblies", layout.AssembliesDirs);
            }

            layout.DefsDirs = SortPaths(layout.DefsDirs);
            layout.LanguagesDirs = SortPaths(layout.LanguagesDirs);
            layout.PatchesDirs = SortPaths(layout.PatchesDirs);
            layout.AssembliesDirs = SortPaths(layout.AssembliesDirs);
            return layout;
        }

        private static void AddAutoVersionFolders(List<string> active, string root, string gameVersion)
        {
            try
            {
                string exact = Path.Combine(root, gameVersion ?? "");
                if (gameVersion != null && SafeDirectoryExists(exact))
                {
                    AddUnique(active, exact);
                }
                else
                {
                    Version target = ParseVersion(gameVersion);
                    Version best = null;
                    string bestDir = null;
                    string[] dirs;
                    try { dirs = Directory.GetDirectories(root); }
                    catch { dirs = new string[0]; }
                    for (int i = 0; i < dirs.Length; i++)
                    {
                        string name = Path.GetFileName(dirs[i]);
                        Version candidate = ParseVersion(name);
                        if (candidate == null) continue;
                        if (target != null && candidate.CompareTo(target) > 0) continue;
                        if (best == null || candidate.CompareTo(best) > 0)
                        {
                            best = candidate;
                            bestDir = dirs[i];
                        }
                    }
                    if (bestDir != null) AddUnique(active, bestDir);
                }

                string common = Path.Combine(root, "Common");
                if (SafeDirectoryExists(common)) AddUnique(active, common);
                AddUnique(active, root);
            }
            catch
            {
                AddUnique(active, root);
            }
        }

        /// <summary>无警告重载：解析 LoadFolders.xml 文本为 版本标签 → 条目列表（"/" 表示根目录）。损坏 XML 返回空字典，不抛异常。</summary>
        public static Dictionary<string, List<string>> ParseLoadFolders(string xml)
        {
            List<string> warnings;
            return ParseLoadFolders(xml, out warnings);
        }

        /// <summary>解析 LoadFolders.xml 文本。根元素必须为 loadFolders；损坏内容返回空字典并写入 warnings。</summary>
        public static Dictionary<string, List<string>> ParseLoadFolders(string xml, out List<string> warnings)
        {
            warnings = new List<string>();
            var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(xml))
            {
                warnings.Add("内容为空。");
                return result;
            }

            try
            {
                var doc = new XmlDocument();
                doc.XmlResolver = null;
                doc.LoadXml(xml);
                XmlElement root = doc.DocumentElement;
                if (root == null || !string.Equals(root.Name, "loadFolders", StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add("根元素不是 loadFolders，已忽略。");
                    return result;
                }

                foreach (XmlNode node in root.ChildNodes)
                {
                    var versionElement = node as XmlElement;
                    if (versionElement == null) continue;
                    string key = (versionElement.Name ?? "").Trim();
                    if (key.Length == 0) continue;

                    List<string> folders;
                    if (!result.TryGetValue(key, out folders))
                    {
                        folders = new List<string>();
                        result[key] = folders;
                    }

                    foreach (XmlNode liNode in versionElement.ChildNodes)
                    {
                        var li = liNode as XmlElement;
                        if (li == null) continue;
                        if (!string.Equals(li.Name, "li", StringComparison.OrdinalIgnoreCase)) continue;
                        string entry = NormalizeFolderEntry(li.InnerText);
                        if (entry.Length == 0) continue;
                        if (!ContainsIgnoreCase(folders, entry)) folders.Add(entry);
                    }
                }
            }
            catch (Exception ex)
            {
                warnings.Add("解析失败，已回退根目录: " + ex.Message);
                result.Clear();
            }

            return result;
        }

        /// <summary>判断给定字段名是否为已知 LoadFolders 标签（版本标签如 "v1.7"，或 "default"）。</summary>
        public static bool IsVersionKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return false;
            string value = key.Trim();
            if (string.Equals(value, DefaultVersionKey, StringComparison.OrdinalIgnoreCase)) return true;
            string normalized = NormalizeVersionKey(value);
            return normalized != null && ParseVersion(normalized) != null;
        }

        private static string SelectVersionKey(Dictionary<string, List<string>> loadFolders, string gameVersion)
        {
            if (loadFolders == null || loadFolders.Count == 0) return null;

            string targetNormalized = NormalizeVersionKey(gameVersion);
            Version targetVersion = ParseVersion(targetNormalized);

            // 1) 精确匹配 v{version}（也接受不带 v 的写法，大小写不敏感）。
            string bestKey = null;
            Version bestVersion = null;
            string defaultKey = null;
            foreach (KeyValuePair<string, List<string>> pair in loadFolders)
            {
                string key = pair.Key;
                if (string.Equals(key, DefaultVersionKey, StringComparison.OrdinalIgnoreCase))
                {
                    if (defaultKey == null) defaultKey = key;
                    continue;
                }

                string normalized = NormalizeVersionKey(key);
                if (normalized == null) continue;

                if (targetNormalized != null && string.Equals(normalized, targetNormalized, StringComparison.OrdinalIgnoreCase))
                {
                    return key;
                }

                // 2) 记录不超过目标版本的最近版本。
                Version candidate = ParseVersion(normalized);
                if (targetVersion == null || candidate == null) continue;
                if (candidate.CompareTo(targetVersion) > 0) continue;

                if (bestVersion == null || candidate.CompareTo(bestVersion) > 0
                    || (candidate.CompareTo(bestVersion) == 0 && PreferKey(key, bestKey)))
                {
                    bestVersion = candidate;
                    bestKey = key;
                }
            }

            if (bestKey != null) return bestKey;
            return defaultKey;
        }

        private static bool PreferKey(string candidate, string current)
        {
            if (current == null) return true;
            bool candidateHasV = candidate.Length > 0 && (candidate[0] == 'v' || candidate[0] == 'V');
            bool currentHasV = current.Length > 0 && (current[0] == 'v' || current[0] == 'V');
            if (candidateHasV != currentHasV) return candidateHasV;
            return StringComparer.Ordinal.Compare(candidate, current) < 0;
        }

        private static string NormalizeGameVersion(string gameVersion)
        {
            string value = (gameVersion ?? "").Trim();
            if (value.Length > 0 && (value[0] == 'v' || value[0] == 'V')) value = value.Substring(1).Trim();
            if (value.Length == 0) value = DefaultGameVersion;
            return value;
        }

        /// <summary>把版本标签规范化为不带 v 的版本字符串；default 或空值返回 null。</summary>
        private static string NormalizeVersionKey(string key)
        {
            string value = (key ?? "").Trim();
            if (value.Length == 0) return null;
            if (string.Equals(value, DefaultVersionKey, StringComparison.OrdinalIgnoreCase)) return null;
            if (value[0] == 'v' || value[0] == 'V') value = value.Substring(1).Trim();
            if (value.Length == 0) return null;
            return value;
        }

        private static Version ParseVersion(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            Version parsed;
            if (Version.TryParse(value, out parsed)) return parsed;
            return null;
        }

        private static string NormalizeFolderEntry(string raw)
        {
            string value = (raw ?? "").Trim();
            if (value.Length == 0) return "";
            value = value.Replace('\\', '/');
            if (value == RootFolderMarker || value == ".") return RootFolderMarker;
            while (value.Length > 1 && value[0] == '/') value = value.Substring(1);
            value = value.TrimEnd('/');
            if (value.Length == 0 || value == ".") return RootFolderMarker;
            return value;
        }

        private static string FindLoadFoldersFile(string root)
        {
            try
            {
                string primary = Path.Combine(root, "LoadFolders.xml");
                if (File.Exists(primary)) return primary;
                string fallback = Path.Combine(root, "About", "LoadFolders.xml");
                if (File.Exists(fallback)) return fallback;
            }
            catch { }
            return null;
        }

        private static string SafeReadAllText(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                return File.ReadAllText(path);
            }
            catch
            {
                return null;
            }
        }

        private static bool SafeDirectoryExists(string path)
        {
            try { return !string.IsNullOrEmpty(path) && Directory.Exists(path); }
            catch { return false; }
        }

        private static void AddSubdirectoryIfExists(string parent, string name, List<string> target)
        {
            string path;
            try { path = Path.Combine(parent, name); }
            catch { return; }
            if (!SafeDirectoryExists(path)) return;
            AddUnique(target, TrimTrailingSeparators(path));
        }

        private static void AddUnique(List<string> list, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            for (int i = 0; i < list.Count; i++)
            {
                if (PathComparer.Equals(list[i], value)) return;
            }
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

        private static List<string> SortPaths(List<string> paths)
        {
            var unique = new List<string>();
            for (int i = 0; i < paths.Count; i++)
            {
                string value = paths[i];
                if (string.IsNullOrEmpty(value)) continue;
                AddUnique(unique, value);
            }
            unique.Sort(delegate(string a, string b)
            {
                int c = StringComparer.OrdinalIgnoreCase.Compare(a, b);
                return c != 0 ? c : StringComparer.Ordinal.Compare(a, b);
            });
            return unique;
        }

        private static string TrimTrailingSeparators(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            string value = path;
            while (value.Length > 1 && (value[value.Length - 1] == Path.DirectorySeparatorChar || value[value.Length - 1] == Path.AltDirectorySeparatorChar))
            {
                value = value.Substring(0, value.Length - 1);
            }
            return value;
        }

        private static bool IsInsideRoot(string root, string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath)) return false;
            if (string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase)) return true;
            string prefix = root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? root
                : root + Path.DirectorySeparatorChar;
            return fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeRelative(string fullPath, string root)
        {
            try
            {
                if (string.IsNullOrEmpty(fullPath)) return "";
                if (string.IsNullOrEmpty(root)) return Path.GetFileName(fullPath);
                if (IsInsideRoot(root, fullPath))
                {
                    string rel = fullPath.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    return rel.Replace('\\', '/');
                }
                return Path.GetFileName(fullPath);
            }
            catch
            {
                return Path.GetFileName(fullPath ?? "");
            }
        }
    }
}
