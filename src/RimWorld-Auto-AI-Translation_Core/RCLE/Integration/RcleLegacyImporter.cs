// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.
// Imports translations of the existing !Translation_AI_Pack into the RCLE translation memory
// as "imported" (user-owned while the source hash is unchanged). Read-only for the pack.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Rcle.Core.Models;
using Rcle.Core.Storage;

namespace AutoTranslator_Core.Rcle.Integration
{
    public static class RcleLegacyImporter
    {
        private static string SanitizeFileName(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            char[] invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            }
            return sb.ToString();
        }

        private static IEnumerable<KeyValuePair<string, string>> ReadLanguageData(string file)
        {
            var list = new List<KeyValuePair<string, string>>();
            try
            {
                if (!File.Exists(file)) return list;
                var doc = XDocument.Load(file, LoadOptions.None);
                if (doc.Root == null || !string.Equals(doc.Root.Name.LocalName, "LanguageData", StringComparison.OrdinalIgnoreCase)) return list;
                foreach (var el in doc.Root.Elements())
                {
                    string key = el.Name.LocalName;
                    string value = el.Value;
                    if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(value)) continue;
                    list.Add(new KeyValuePair<string, string>(key, value));
                }
            }
            catch { }
            return list;
        }

        /// <summary>
        /// Scans the existing pack's Keyed and DefInjected files that belong to this package
        /// (file name prefix &lt;cleanPackageId&gt;_) and imports values for units we scanned.
        /// Returns the number of newly imported records.
        /// </summary>
        public static int ImportFromPack(string packRoot, string targetFolder, string targetLanguageCode, string packageId,
            IList<TranslationUnit> units, RcleStore store, Action<string> log = null)
        {
            if (string.IsNullOrEmpty(packRoot) || string.IsNullOrEmpty(packageId) || units == null || store == null) return 0;
            int imported = 0;
            try
            {
                string cleanPkg = SanitizeFileName(packageId.Replace(".", "_"));
                string cleanPkgRaw = packageId.Replace(".", "_");
                Func<string, bool> belongsToPackage = fileName =>
                    fileName.StartsWith(cleanPkg + "_", StringComparison.OrdinalIgnoreCase)
                    || fileName.StartsWith(cleanPkgRaw + "_", StringComparison.OrdinalIgnoreCase);

                var keyedMap = new Dictionary<string, List<TranslationUnit>>(StringComparer.Ordinal);
                var defMap = new Dictionary<string, Dictionary<string, List<TranslationUnit>>>(StringComparer.OrdinalIgnoreCase);
                foreach (var u in units)
                {
                    if (u == null || string.IsNullOrEmpty(u.Key)) continue;
                    if (string.Equals(u.SourceKind, TranslationKinds.Keyed, StringComparison.OrdinalIgnoreCase))
                    {
                        List<TranslationUnit> l;
                        if (!keyedMap.TryGetValue(u.Key, out l)) { l = new List<TranslationUnit>(); keyedMap[u.Key] = l; }
                        l.Add(u);
                    }
                    else if (!string.IsNullOrEmpty(u.DefType))
                    {
                        Dictionary<string, List<TranslationUnit>> byKey;
                        if (!defMap.TryGetValue(u.DefType, out byKey)) { byKey = new Dictionary<string, List<TranslationUnit>>(StringComparer.Ordinal); defMap[u.DefType] = byKey; }
                        List<TranslationUnit> l;
                        if (!byKey.TryGetValue(u.Key, out l)) { l = new List<TranslationUnit>(); byKey[u.Key] = l; }
                        l.Add(u);
                    }
                }

                string langDir = Path.Combine(packRoot, "Languages", targetFolder);
                string keyedDir = Path.Combine(langDir, "Keyed");
                if (Directory.Exists(keyedDir) && keyedMap.Count > 0)
                {
                    // Newest file first: the first imported value for a key wins, so newer manual
                    // edits / cloud correction files take precedence over older generated files.
                    foreach (string file in Directory.GetFiles(keyedDir, "*.xml", SearchOption.AllDirectories)
                        .OrderByDescending(f => SafeLastWriteTicks(f)))
                    {
                        if (!belongsToPackage(Path.GetFileName(file))) continue;
                        foreach (var kv in ReadLanguageData(file))
                        {
                            List<TranslationUnit> us;
                            if (!keyedMap.TryGetValue(kv.Key, out us)) continue;
                            foreach (var unit in us) imported += TryImport(store, targetLanguageCode, unit, kv.Value, file);
                        }
                    }
                }

                string defDir = Path.Combine(langDir, "DefInjected");
                if (Directory.Exists(defDir) && defMap.Count > 0)
                {
                    foreach (string typeDir in Directory.GetDirectories(defDir))
                    {
                        string defType = Path.GetFileName(typeDir);
                        Dictionary<string, List<TranslationUnit>> byKey;
                        if (!defMap.TryGetValue(defType, out byKey)) continue;
                        foreach (string file in Directory.GetFiles(typeDir, "*.xml", SearchOption.TopDirectoryOnly)
                            .OrderByDescending(f => SafeLastWriteTicks(f)))
                        {
                            if (!belongsToPackage(Path.GetFileName(file))) continue;
                            foreach (var kv in ReadLanguageData(file))
                            {
                                List<TranslationUnit> us;
                                if (!byKey.TryGetValue(kv.Key, out us)) continue;
                                foreach (var unit in us) imported += TryImport(store, targetLanguageCode, unit, kv.Value, file);
                            }
                        }
                    }
                }
                if (log != null && imported > 0) { try { log("legacy pack import: " + imported + " entries for " + packageId); } catch { } }
            }
            catch (Exception ex)
            {
                if (log != null) { try { log("legacy pack import failed: " + ex.Message); } catch { } }
            }
            return imported;
        }

        private static long SafeLastWriteTicks(string file)
        {
            try { return File.GetLastWriteTimeUtc(file).Ticks; }
            catch { return 0L; }
        }

        private static int TryImport(RcleStore store, string targetLanguageCode, TranslationUnit unit, string translation, string file)
        {
            if (string.IsNullOrWhiteSpace(translation)) return 0;
            var existing = store.GetEffectiveRecord(unit.ModPackageId, unit.Id, targetLanguageCode);
            if (existing != null) return 0;
            var rec = new TranslationRecord
            {
                ModPackageId = unit.ModPackageId,
                UnitId = unit.Id,
                TargetLanguage = targetLanguageCode,
                SourceHash = unit.SourceHash,
                SourceText = unit.SourceText,
                Translation = translation.Trim(),
                State = TranslationStates.Imported,
                Note = "legacy import: " + Path.GetFileName(file)
            };
            return store.ImportTranslation(rec, false) ? 1 : 0;
        }
    }
}
