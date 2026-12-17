// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.
// Reuse translations from separately installed community translation-patch mods.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Rcle.Core.Models;
using Rcle.Core.Storage;
using Rcle.Core.Text;

namespace Rcle.Core.Import
{
    public sealed class ExternalTranslationMatch
    {
        public string Translation { get; set; }
        public string SourceLabel { get; set; }
    }

    /// <summary>
    /// Target-language lookup built from OTHER active mods (community translation patches).
    /// Keyed keys map by name; DefInjected keys map by DefType + "DefName.fieldPath"
    /// (files directly under DefInjected/ are treated as wildcard). Later Add calls win.
    /// Pure core: no Verse / Unity dependency, unit-testable.
    /// </summary>
    public sealed class RcleExternalTranslationIndex
    {
        private readonly Dictionary<string, ExternalTranslationMatch> _keyed = new Dictionary<string, ExternalTranslationMatch>(StringComparer.Ordinal);
        private readonly Dictionary<string, Dictionary<string, ExternalTranslationMatch>> _defInjected = new Dictionary<string, Dictionary<string, ExternalTranslationMatch>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ExternalTranslationMatch> _wildcard = new Dictionary<string, ExternalTranslationMatch>(StringComparer.Ordinal);

        public int FilesRead { get; private set; }
        public int KeyedKeys { get { return _keyed.Count; } }
        public int DefInjectedKeys
        {
            get
            {
                int n = _wildcard.Count;
                foreach (var kv in _defInjected) n += kv.Value.Count;
                return n;
            }
        }

        /// <summary>Adds the target-language folder of one external mod (contains Keyed/ and DefInjected/).</summary>
        public int AddLanguageDirectory(string languageDir, string sourceLabel, string targetLanguageCode = "zh-CN")
        {
            if (string.IsNullOrEmpty(languageDir) || !Directory.Exists(languageDir)) return 0;
            int before = KeyedKeys + DefInjectedKeys;

            string keyedDir = Path.Combine(languageDir, "Keyed");
            if (Directory.Exists(keyedDir))
            {
                foreach (string file in SafeFiles(keyedDir, "*.xml", SearchOption.AllDirectories))
                {
                    FilesRead++;
                    foreach (var kv in ReadLanguageData(file))
                    {
                        _keyed[kv.Key] = new ExternalTranslationMatch { Translation = kv.Value, SourceLabel = sourceLabel };
                    }
                }
            }

            string defDir = Path.Combine(languageDir, "DefInjected");
            if (Directory.Exists(defDir))
            {
                // Files directly under DefInjected/ apply to any DefType (RimWorld allows this).
                foreach (string file in SafeFiles(defDir, "*.xml", SearchOption.TopDirectoryOnly))
                {
                    FilesRead++;
                    foreach (var kv in ReadLanguageData(file))
                        _wildcard[kv.Key] = new ExternalTranslationMatch { Translation = kv.Value, SourceLabel = sourceLabel };
                }
                foreach (string typeDir in SafeDirs(defDir))
                {
                    string defType = Path.GetFileName(typeDir);
                    Dictionary<string, ExternalTranslationMatch> map;
                    if (!_defInjected.TryGetValue(defType, out map))
                    {
                        map = new Dictionary<string, ExternalTranslationMatch>(StringComparer.Ordinal);
                        _defInjected[defType] = map;
                    }
                    foreach (string file in SafeFiles(typeDir, "*.xml", SearchOption.AllDirectories))
                    {
                        FilesRead++;
                        foreach (var kv in ReadLanguageData(file))
                            map[kv.Key] = new ExternalTranslationMatch { Translation = kv.Value, SourceLabel = sourceLabel };
                    }
                }
            }
            return KeyedKeys + DefInjectedKeys - before;
        }

        public bool TryLookup(TranslationUnit unit, out ExternalTranslationMatch match)
        {
            match = null;
            if (unit == null || string.IsNullOrEmpty(unit.Key)) return false;
            if (string.Equals(unit.SourceKind, TranslationKinds.Keyed, StringComparison.OrdinalIgnoreCase))
                return _keyed.TryGetValue(unit.Key, out match);

            if (!string.IsNullOrEmpty(unit.DefType))
            {
                Dictionary<string, ExternalTranslationMatch> map;
                if (_defInjected.TryGetValue(unit.DefType, out map) && map.TryGetValue(unit.Key, out match)) return true;
            }
            return _wildcard.TryGetValue(unit.Key, out match);
        }

        /// <summary>
        /// Imports matching external translations into the mod's store as "imported".
        /// Human-owned records (manual / manualLocked / imported) are never changed; an existing
        /// AI record may be replaced by a community translation. Invalid or untranslated values
        /// (protected-token mismatch via RcleTextValidator) are skipped so the AI pipeline fills them.
        /// </summary>
        public int ImportIntoStore(IList<TranslationUnit> units, RcleStore store, string targetLanguageCode, Action<string> log = null)
        {
            if (units == null || store == null) return 0;
            int imported = 0, skipped = 0;
            foreach (var unit in units)
            {
                if (unit == null) continue;
                ExternalTranslationMatch match;
                if (!TryLookup(unit, out match) || match == null || string.IsNullOrWhiteSpace(match.Translation)) continue;
                var existing = store.GetEffectiveRecord(unit.ModPackageId, unit.Id, targetLanguageCode);
                if (existing != null && TranslationStates.IsHumanOwned(existing.State)) continue;
                var validation = RcleTextValidator.Validate(unit.SourceText, match.Translation, targetLanguageCode);
                if (!validation.IsValid || validation.LooksUntranslated)
                {
                    skipped++;
                    continue;
                }
                var rec = new TranslationRecord
                {
                    ModPackageId = unit.ModPackageId,
                    UnitId = unit.Id,
                    TargetLanguage = targetLanguageCode,
                    SourceHash = unit.SourceHash,
                    SourceText = unit.SourceText,
                    Translation = match.Translation.Trim(),
                    State = TranslationStates.Imported,
                    Note = "community translation: " + (match.SourceLabel ?? "")
                };
                if (store.ImportTranslation(rec, true)) imported++;
            }
            if (log != null && imported + skipped > 0)
            {
                try { log("community translation reuse: imported=" + imported + (skipped > 0 ? " skippedInvalid=" + skipped : "")); } catch { }
            }
            return imported;
        }

        private static IEnumerable<string> SafeFiles(string dir, string pattern, SearchOption option)
        {
            try { return Directory.GetFiles(dir, pattern, option); }
            catch { return new string[0]; }
        }

        private static IEnumerable<string> SafeDirs(string dir)
        {
            try { return Directory.GetDirectories(dir); }
            catch { return new string[0]; }
        }

        private static IEnumerable<KeyValuePair<string, string>> ReadLanguageData(string file)
        {
            var list = new List<KeyValuePair<string, string>>();
            try
            {
                var doc = XDocument.Load(file, LoadOptions.None);
                if (doc.Root == null || !string.Equals(doc.Root.Name.LocalName, "LanguageData", StringComparison.OrdinalIgnoreCase)) return list;
                foreach (var el in doc.Root.Elements())
                {
                    string key = el.Name.LocalName;
                    string value = el.Value;
                    if (string.IsNullOrEmpty(key) || string.IsNullOrWhiteSpace(value)) continue;
                    list.Add(new KeyValuePair<string, string>(key, value));
                }
            }
            catch { }
            return list;
        }
    }
}
