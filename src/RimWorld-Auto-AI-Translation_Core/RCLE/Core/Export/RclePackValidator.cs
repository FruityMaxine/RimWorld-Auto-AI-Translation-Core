// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml.Linq;
using Rcle.Core.Text;

namespace Rcle.Core.Export
{
    /// <summary>Result of validating one exported language pack.</summary>
    public sealed class RclePackValidationReport
    {
        public bool IsValid { get; set; }
        public List<string> Errors { get; set; } = new List<string>();
        public List<string> Warnings { get; set; } = new List<string>();
        public int FileCount { get; set; }
        public int KeyCount { get; set; }
    }

    /// <summary>
    /// Read-only structural validator for a generated RimWorld language pack.
    /// It never modifies or repairs files: it only reports what a human (or the writer) should fix.
    /// Rules:
    ///   * About/About.xml must exist and parse;
    ///   * Languages/&lt;folder&gt; must exist and contain at least one Keyed/ or DefInjected/ XML file;
    ///   * every XML file must parse, have a LanguageData root, valid element-name keys and no
    ///     duplicate key inside the same file (same key in different files is a warning);
    ///   * an empty translation is a warning; a DefInjected file directly under DefInjected/ (no
    ///     defType directory) is an error.
    /// </summary>
    public static class RclePackValidator
    {
        public static RclePackValidationReport Validate(string packRoot, string targetLanguageFolder = "ChineseSimplified")
        {
            var report = new RclePackValidationReport();
            if (string.IsNullOrWhiteSpace(packRoot))
            {
                report.Errors.Add("invalidPackRoot:packRoot is empty");
                report.IsValid = false;
                return report;
            }
            string root = Path.GetFullPath(packRoot);
            string folder = string.IsNullOrWhiteSpace(targetLanguageFolder) ? "ChineseSimplified" : targetLanguageFolder.Trim();
            if (!IsSafeFolderName(folder))
            {
                report.Errors.Add("invalidTargetLanguageFolder:" + folder);
                report.IsValid = false;
                return report;
            }

            string aboutRel = "About/About.xml";
            string aboutPath = Path.Combine(root, "About", "About.xml");
            if (!File.Exists(aboutPath))
            {
                report.Errors.Add("missingAbout:" + aboutRel);
            }
            else
            {
                try
                {
                    var about = XDocument.Load(aboutPath);
                    if (about.Root == null || about.Root.Name != XName.Get("ModMetaData"))
                    {
                        report.Warnings.Add("aboutUnexpectedRoot:" + aboutRel + ":" + (about.Root == null ? "<none>" : about.Root.Name.ToString()));
                    }
                }
                catch (Exception ex)
                {
                    report.Errors.Add("aboutXmlUnreadable:" + aboutRel + ":" + CleanMessage(ex));
                }
            }

            string langRel = "Languages/" + folder;
            string langDir = Path.Combine(root, "Languages", folder);
            if (!Directory.Exists(langDir))
            {
                report.Errors.Add("missingLanguageDirectory:" + langRel);
                report.IsValid = false;
                return report;
            }

            ValidateLanguageDirCore(langDir, langRel, report);
            report.IsValid = report.Errors.Count == 0;
            return report;
        }

        /// <summary>
        /// Validate only a language directory (the folder that directly contains Keyed/ and DefInjected/),
        /// without requiring About/About.xml. Paths in messages are relative to that directory.
        /// </summary>
        public static RclePackValidationReport ValidateLanguageDirectory(string languageDir)
        {
            var report = new RclePackValidationReport();
            if (string.IsNullOrWhiteSpace(languageDir))
            {
                report.Errors.Add("invalidLanguageDirectory:path is empty");
                report.IsValid = false;
                return report;
            }
            string dir = languageDir;
            if (!Directory.Exists(dir))
            {
                report.Errors.Add("missingLanguageDirectory:" + NormalizeRel(dir));
                report.IsValid = false;
                return report;
            }
            ValidateLanguageDirCore(dir, "", report);
            report.IsValid = report.Errors.Count == 0;
            return report;
        }

        // ------------------------------------------------------------------ core

        private static void ValidateLanguageDirCore(string langDir, string prefix, RclePackValidationReport report)
        {
            var files = new List<KeyValuePair<string, string>>(); // full path -> relative to langDir
            CollectXmlFiles(Path.Combine(langDir, "Keyed"), "Keyed", langDir, files);
            CollectXmlFiles(Path.Combine(langDir, "DefInjected"), "DefInjected", langDir, files);

            if (files.Count == 0)
            {
                report.Errors.Add("noLanguageFiles:" + (prefix.Length == 0 ? NormalizeRel(langDir) : prefix));
                return;
            }

            files.Sort(delegate (KeyValuePair<string, string> a, KeyValuePair<string, string> b)
            {
                return StringComparer.OrdinalIgnoreCase.Compare(a.Value, b.Value);
            });

            var firstFileByKey = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in files)
            {
                report.FileCount++;
                ValidateFile(pair.Key, pair.Value, prefix, report, firstFileByKey);
            }
        }

        private static void CollectXmlFiles(string bucketDir, string bucketName, string langDir, List<KeyValuePair<string, string>> files)
        {
            if (!Directory.Exists(bucketDir)) return;
            string[] found;
            try
            {
                found = Directory.GetFiles(bucketDir, "*", SearchOption.AllDirectories);
            }
            catch
            {
                return;
            }
            foreach (string file in found)
            {
                if (!file.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) continue;
                string rel = NormalizeRel(file.Substring(langDir.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                files.Add(new KeyValuePair<string, string>(file, rel));
            }
        }

        private static void ValidateFile(string fullPath, string relUnderLang, string prefix, RclePackValidationReport report, Dictionary<string, string> firstFileByKey)
        {
            string display = Join(prefix, relUnderLang);

            if (relUnderLang.StartsWith("DefInjected/", StringComparison.OrdinalIgnoreCase) || relUnderLang.StartsWith("DefInjected\\", StringComparison.OrdinalIgnoreCase))
            {
                string after = relUnderLang.Substring("DefInjected".Length).TrimStart('/', '\\');
                string[] parts = after.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                {
                    report.Errors.Add("defInjectedMissingDefTypeDir:" + display);
                }
                else if (parts.Length > 2)
                {
                    report.Warnings.Add("defInjectedDeepPath:" + display);
                }
                else if (!IsSafeDefType(parts[0]))
                {
                    report.Errors.Add("invalidDefTypeDirectory:" + display + ":" + parts[0]);
                }
            }

            XDocument doc;
            try
            {
                doc = XDocument.Load(fullPath, LoadOptions.PreserveWhitespace);
            }
            catch (Exception ex)
            {
                report.Errors.Add("xmlParseFailed:" + display + ":" + CleanMessage(ex));
                return;
            }

            XElement root = doc.Root;
            if (root == null || root.Name != XName.Get("LanguageData"))
            {
                report.Errors.Add("invalidRoot:" + display + ":" + (root == null ? "<none>" : root.Name.ToString()));
                return;
            }

            var seenInFile = new HashSet<string>(StringComparer.Ordinal);
            foreach (XElement element in root.Elements())
            {
                report.KeyCount++;
                bool plainName = element.Name.Namespace == XNamespace.None;
                string key = element.Name.LocalName;
                string keyLabel = string.IsNullOrEmpty(key) ? "<empty>" : key;

                if (!plainName || !RcleTextValidator.IsValidTranslationKey(key))
                {
                    report.Errors.Add("invalidKey:" + display + ":" + keyLabel);
                }
                if (element.HasElements)
                {
                    report.Warnings.Add("nestedElements:" + display + ":" + keyLabel);
                }

                string value = element.Value;
                if (string.IsNullOrWhiteSpace(value))
                {
                    report.Warnings.Add("emptyTranslation:" + display + ":" + keyLabel);
                }

                if (!seenInFile.Add(key))
                {
                    report.Errors.Add("duplicateKey:" + display + ":" + keyLabel);
                    continue;
                }
                string firstFile;
                if (firstFileByKey.TryGetValue(key, out firstFile))
                {
                    if (!string.Equals(firstFile, display, StringComparison.Ordinal))
                    {
                        report.Warnings.Add("duplicateKeyAcrossFiles:" + key + ":" + firstFile + "," + display);
                    }
                }
                else
                {
                    firstFileByKey[key] = display;
                }
            }
        }

        // ------------------------------------------------------------------ helpers

        private static bool IsSafeFolderName(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return false;
            if (folder == "." || folder == "..") return false;
            foreach (char c in folder)
            {
                if (c < 0x20) return false;
                if (c == '<' || c == '>' || c == ':' || c == '"' || c == '/' || c == '\\' || c == '|' || c == '?' || c == '*') return false;
            }
            return folder.Trim().Length > 0;
        }

        private static bool IsSafeDefType(string defType)
        {
            if (string.IsNullOrEmpty(defType)) return false;
            if (defType == "." || defType == ".." || defType.IndexOf("..", StringComparison.Ordinal) >= 0) return false;
            foreach (char c in defType)
            {
                bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-' || c == '.';
                if (!ok) return false;
            }
            return true;
        }

        private static string Join(string prefix, string rel)
        {
            if (string.IsNullOrEmpty(prefix)) return rel;
            return prefix.TrimEnd('/') + "/" + rel.TrimStart('/');
        }

        private static string NormalizeRel(string path)
        {
            return (path ?? "").Replace('\\', '/');
        }

        private static string CleanMessage(Exception ex)
        {
            if (ex == null) return "";
            string message = ex.Message ?? ex.GetType().Name;
            message = message.Replace("\r", " ").Replace("\n", " ").Trim();
            if (message.Length > 300) message = message.Substring(0, 300) + "...";
            return message;
        }
    }
}
