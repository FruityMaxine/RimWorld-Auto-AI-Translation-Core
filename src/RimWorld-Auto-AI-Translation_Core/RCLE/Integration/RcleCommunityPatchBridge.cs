// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.
// Builds a target-language index from active community translation-patch mods.
using System;
using System.IO;
using Rcle.Core.Context;
using Rcle.Core.Import;
using RimWorld;
using Verse;

namespace AutoTranslator_Core.Rcle.Integration
{
    public static class RcleCommunityPatchBridge
    {
        private static readonly object Sync = new object();
        private static RcleExternalTranslationIndex _index;
        private static string _targetFolder;

        public static void Invalidate()
        {
            lock (Sync) { _index = null; _targetFolder = null; }
        }

        /// <summary>
        /// Cached per scan workflow (invalidated in RcleScannerBridge.StartWorkflow). Reads the
        /// target-language Keyed / DefInjected files of active mods that the original project's
        /// heuristic classifies as translation patches (name/packageId keywords like 汉化/翻译/
        /// translation/language/...). It never reads the target mod itself and never writes to
        /// patch mods.
        /// </summary>
        public static RcleExternalTranslationIndex GetIndex(string targetFolder)
        {
            lock (Sync)
            {
                if (_index != null && _targetFolder == targetFolder) return _index;
            }
            var built = Build(targetFolder);
            lock (Sync) { _index = built; _targetFolder = targetFolder; }
            return built;
        }

        private static RcleExternalTranslationIndex Build(string targetFolder)
        {
            var index = new RcleExternalTranslationIndex();
            int patches = 0;
            try
            {
                foreach (var mod in ModLister.AllInstalledMods)
                {
                    if (mod == null || !mod.Active || string.IsNullOrEmpty(mod.PackageId)) continue;
                    string pid = mod.PackageId.ToLowerInvariant();
                    if (pid == "auto.aitranslation.core" || pid == "aitranslation.pack") continue;
                    if (!AutoTranslatorScanner.IsTranslationPatchMod(mod)) continue;
                    if (mod.RootDir == null) continue;
                    try
                    {
                        var layout = ModLayoutResolver.Resolve(mod.RootDir.FullName, "1.7");
                        bool added = false;
                        foreach (var languagesRoot in layout.LanguagesDirs)
                        {
                            string targetDir = Path.Combine(languagesRoot, targetFolder);
                            if (!Directory.Exists(targetDir)) continue;
                            int n = index.AddLanguageDirectory(targetDir, (mod.Name ?? mod.PackageId) + " [" + mod.PackageId + "]", "zh-CN");
                            if (n > 0) added = true;
                        }
                        if (added) patches++;
                    }
                    catch (Exception ex)
                    {
                        RcleFeature.Log("community patch scan skipped " + mod.PackageId + ": " + ex.Message);
                    }
                }
                if (patches > 0)
                    RcleFeature.Log("community translation index: " + patches + " patch mod(s), keyed=" + index.KeyedKeys + ", defInjected=" + index.DefInjectedKeys + ", files=" + index.FilesRead);
            }
            catch (Exception ex)
            {
                RcleFeature.Log("community translation index failed: " + ex.Message);
            }
            return index;
        }
    }
}
