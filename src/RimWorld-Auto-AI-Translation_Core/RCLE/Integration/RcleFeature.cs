// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.
// Integration layer: owns the on-demand RCLE state for the running RimWorld game.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Rcle.Core.Context;
using Rcle.Core.Export;
using Rcle.Core.Glossary;
using Rcle.Core.Models;
using Rcle.Core.Pipeline;
using Rcle.Core.Runtime;
using Rcle.Core.Storage;

namespace AutoTranslator_Core.Rcle.Integration
{
    public sealed class RcleFeatureState
    {
        public RcleDataLayout Layout;
        public RcleStore Store;
        public GlossaryStore GlossaryStore;
        public GlossaryEngine GlossaryEngine;
        public ProfileStore ProfileStore;
        public RcleLanguagePackWriter Writer;
        public RcleStatsService Stats;
        public RcleRuntimeTextService RuntimeService;
        public string TargetLanguageCode;
        public string TargetLanguageFolder;
        public string PackRoot;
    }

    public static class RcleFeature
    {
        private static readonly object Sync = new object();
        private static RcleFeatureState _state;
        private static readonly Dictionary<string, RcleSourceResolver> ResolverCache = new Dictionary<string, RcleSourceResolver>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, int> ResolverUnitCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public static bool IsSupportedTargetLanguage(TargetLanguage target)
        {
            return target == TargetLanguage.Simplified || target == TargetLanguage.Traditional || target == TargetLanguage.English;
        }

        /// <summary>
        /// True when the new context-aware pipeline should handle scan requests and runtime UI text.
        /// DeepL has no system-prompt/context channel, so a DeepL-only configuration keeps using the
        /// legacy list-based pipeline (as documented in docs/API_PROTOCOL.md).
        /// </summary>
        public static bool UseRclePipeline
        {
            get
            {
                var s = AutoTranslatorMod.Settings;
                if (s == null || !s.RcleEnabled || !IsSupportedTargetLanguage(s.TargetLang)) return false;
                var cfg = RcleApiConfigBridge.GetFirstReadyConfig();
                if (cfg != null && cfg.Provider == TranslatorProvider.DeepL) return false;
                return true;
            }
        }

        public static string GetPackRoot()
        {
            return AutoTranslatorScanner.GetLocalPackPath();
        }

        public static string GetDataRoot()
        {
            return Path.Combine(GetPackRoot(), "RCLE");
        }

        public static TargetLanguageSpec GetTargetSpec()
        {
            var s = AutoTranslatorMod.Settings;
            TargetLanguage lang = s != null ? s.TargetLang : TargetLanguage.Simplified;
            var spec = TargetLanguages.Get(lang.ToString());
            return spec ?? TargetLanguages.SimplifiedChinese;
        }

        public static string GetTargetFolder()
        {
            return GetTargetSpec().FolderName;
        }

        public static RcleFeatureState EnsureInitialized()
        {
            var spec = GetTargetSpec();
            string folder = spec.FolderName;
            lock (Sync)
            {
                if (_state != null && _state.TargetLanguageFolder == folder) return _state;
                string dataRoot = GetDataRoot();
                string packRoot = GetPackRoot();
                var layout = new RcleDataLayout(dataRoot);
                var store = new RcleStore(layout);
                var glossaryStore = new GlossaryStore(layout);
                var state = new RcleFeatureState
                {
                    Layout = layout,
                    Store = store,
                    GlossaryStore = glossaryStore,
                    GlossaryEngine = new GlossaryEngine(glossaryStore),
                    ProfileStore = new ProfileStore(layout),
                    Writer = new RcleLanguagePackWriter(packRoot, folder),
                    Stats = new RcleStatsService(store, glossaryStore),
                    RuntimeService = new RcleRuntimeTextService(layout, spec.Code),
                    TargetLanguageCode = spec.Code,
                    TargetLanguageFolder = folder,
                    PackRoot = packRoot
                };
                _state = state;
                ResolverCache.Clear();
                ResolverUnitCounts.Clear();
                return state;
            }
        }

        public static void InvalidateCaches()
        {
            lock (Sync)
            {
                ResolverCache.Clear();
                ResolverUnitCounts.Clear();
            }
            try { AutoTranslator_Core.RcleTab.InvalidatePackageCache(); } catch { }
        }

        public static void ResetForTests()
        {
            lock (Sync) { _state = null; ResolverCache.Clear(); ResolverUnitCounts.Clear(); }
        }

        public static void Log(string message)
        {
            try { AutoTranslatorSettings.AddLog("[RCLE] " + message); } catch { }
        }

        public static void LogError(string message)
        {
            try { AutoTranslatorSettings.AddErrorLog("[RCLE] " + message); } catch { }
        }

        /// <summary>
        /// Builds (and caches) a text -> packageId resolver from the persisted unit index of all
        /// scanned mods. Cache entries are refreshed when a mod's unit count changed.
        /// </summary>
        public static RcleSourceResolver GetSourceResolver()
        {
            var state = EnsureInitialized();
            lock (Sync)
            {
                RcleSourceResolver resolver;
                if (!ResolverCache.TryGetValue(state.TargetLanguageFolder, out resolver))
                {
                    resolver = new RcleSourceResolver();
                    foreach (string pkg in state.Layout.ListPackageIds())
                    {
                        var units = state.Store.LoadUnits(pkg);
                        if (units.Count > 0) resolver.AddUnits(units);
                        ResolverUnitCounts[pkg] = units.Count;
                    }
                    ResolverCache[state.TargetLanguageFolder] = resolver;
                }
                return resolver;
            }
        }

        public static void RefreshSourceResolverIfNeeded()
        {
            var state = EnsureInitialized();
            lock (Sync)
            {
                if (!ResolverCache.ContainsKey(state.TargetLanguageFolder)) return;
                foreach (string pkg in state.Layout.ListPackageIds())
                {
                    int oldCount;
                    int current = state.Store.LoadUnits(pkg).Count;
                    if (!ResolverUnitCounts.TryGetValue(pkg, out oldCount) || oldCount != current || current == 0)
                    {
                        ResolverCache.Clear();
                        ResolverUnitCounts.Clear();
                        return;
                    }
                }
            }
        }
    }
}
