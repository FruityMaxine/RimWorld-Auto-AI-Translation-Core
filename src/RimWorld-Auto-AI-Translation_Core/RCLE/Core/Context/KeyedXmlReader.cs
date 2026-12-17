// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;
using Rcle.Core.Models;
using Rcle.Core.Util;

namespace Rcle.Core.Context
{
    /// <summary>
    /// 读取 RimWorld Keyed 语言文件：根必须为 &lt;LanguageData&gt;，每个直接子元素的元素名是 key，InnerText 是文本。
    /// 空值跳过；损坏 XML / 缺失文件 / 根不是 LanguageData 时返回空列表，不抛异常。
    /// </summary>
    public static class KeyedXmlReader
    {
        public const string LanguageDataRoot = "LanguageData";

        /// <summary>
        /// 读取单个 Keyed XML。relativePath 缺省为文件名；SourceFile 统一为正斜杠相对路径，SourceLanguage 原样记录。
        /// </summary>
        public static List<KeyedSourceItem> ReadFile(string filePath, string relativePath = null, string sourceLanguage = "English")
        {
            var result = new List<KeyedSourceItem>();
            try
            {
                if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return result;
                string relative = string.IsNullOrWhiteSpace(relativePath) ? Path.GetFileName(filePath) : relativePath;
                relative = RcleHashing.NormalizePath(relative);
                if (relative.Length == 0) relative = Path.GetFileName(filePath);

                var doc = new XmlDocument();
                doc.XmlResolver = null;
                doc.Load(filePath);
                XmlElement root = doc.DocumentElement;
                if (root == null || !string.Equals(root.LocalName, LanguageDataRoot, StringComparison.OrdinalIgnoreCase)) return result;

                foreach (XmlNode node in root.ChildNodes)
                {
                    var element = node as XmlElement;
                    if (element == null) continue;
                    string key = element.LocalName ?? "";
                    if (key.Length == 0) continue;
                    string text = (element.InnerText ?? "").Trim();
                    if (text.Length == 0) continue;
                    result.Add(new KeyedSourceItem
                    {
                        Key = key,
                        Text = text,
                        SourceFile = relative,
                        SourceLanguage = sourceLanguage ?? ""
                    });
                }
            }
            catch
            {
                // 损坏或不可读的文件当作没有内容。
            }
            return result;
        }

        /// <summary>
        /// 递归读取目录下所有 *.xml（扩展名大小写不敏感），按相对路径确定性排序；
        /// SourceFile = relativePathPrefix + "/" + 相对该目录的路径（正斜杠）。
        /// </summary>
        public static List<KeyedSourceItem> ReadDirectory(string keyedDir, string relativePathPrefix, string sourceLanguage = "English")
        {
            var result = new List<KeyedSourceItem>();
            try
            {
                if (string.IsNullOrWhiteSpace(keyedDir) || !Directory.Exists(keyedDir)) return result;
                string root = Path.GetFullPath(keyedDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string prefix = RcleHashing.NormalizePath(relativePathPrefix ?? "").TrimEnd('/');
                string[] files = Directory.GetFiles(keyedDir, "*", SearchOption.AllDirectories);
                var entries = new List<KeyValuePair<string, string>>(); // 相对目录路径 → 绝对路径
                for (int i = 0; i < files.Length; i++)
                {
                    string file = files[i];
                    if (!string.Equals(Path.GetExtension(file), ".xml", StringComparison.OrdinalIgnoreCase)) continue;
                    string fullFile;
                    try { fullFile = Path.GetFullPath(file); }
                    catch { continue; }
                    string rel = fullFile.Length > root.Length && fullFile.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                        ? fullFile.Substring(root.Length + 1)
                        : Path.GetFileName(fullFile);
                    rel = RcleHashing.NormalizePath(rel);
                    entries.Add(new KeyValuePair<string, string>(rel, fullFile));
                }
                entries.Sort(delegate(KeyValuePair<string, string> a, KeyValuePair<string, string> b)
                {
                    int c = StringComparer.OrdinalIgnoreCase.Compare(a.Key, b.Key);
                    return c != 0 ? c : StringComparer.Ordinal.Compare(a.Key, b.Key);
                });

                for (int i = 0; i < entries.Count; i++)
                {
                    string rel = entries[i].Key;
                    string sourceFile = prefix.Length == 0 ? rel : prefix + "/" + rel;
                    List<KeyedSourceItem> items = ReadFile(entries[i].Value, sourceFile, sourceLanguage);
                    if (items.Count > 0) result.AddRange(items);
                }
            }
            catch
            {
                // 目录读取失败时返回已收集到的内容。
            }
            return result;
        }
    }
}
