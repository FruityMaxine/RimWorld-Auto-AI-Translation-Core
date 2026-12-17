// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.
// Entry points used by AutoTranslatorScanner.StartSingleScan / StartFullScan / StartMultiScan
// when the RCLE pipeline is enabled (AutoTranslatorSettings.RcleEnabled).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Rcle.Core.Models;
using RimWorld;
using Verse;

namespace AutoTranslator_Core.Rcle.Integration
{
    public static class RcleScannerBridge
    {
        private static bool IsSelfPackage(string packageId)
        {
            if (string.IsNullOrEmpty(packageId)) return true;
            string p = packageId.ToLowerInvariant();
            return p == "auto.aitranslation.core" || p == "aitranslation.pack" || p == "rcle.ai.translation.pack";
        }

        public static void StartSingle(ModMetaData mod)
        {
            if (mod == null) return;
            var list = new List<ModMetaData> { mod };
            StartWorkflow(list, "single");
        }

        public static void StartFull()
        {
            var settings = AutoTranslatorMod.Settings;
            List<ModMetaData> mods = new List<ModMetaData>();
            try
            {
                mods = ModLister.AllInstalledMods.Where(m =>
                    m != null &&
                    !IsSelfPackage(m.PackageId) &&
                    !AutoTranslatorScanner.IsOfficialBaseGameOrDlcPackage(m.PackageId) &&
                    !settings.IsTranslationBlacklisted(m.PackageId) &&
                    (!settings.OnlyScanActiveMods || m.Active) &&
                    !AutoTranslatorScanner.IsTranslationPatchMod(m)).ToList();
            }
            catch (Exception ex)
            {
                RcleFeature.LogError("RCLE full scan mod enumeration failed: " + ex.Message);
                return;
            }
            StartWorkflow(mods, "full");
        }

        public static void StartMulti(List<ModMetaData> targetMods, bool includeOfficialGamePackages = false)
        {
            var settings = AutoTranslatorMod.Settings;
            var mods = (targetMods ?? new List<ModMetaData>())
                .Where(m => m != null
                            && !IsSelfPackage(m.PackageId)
                            && !settings.IsTranslationBlacklisted(m.PackageId)
                            && (includeOfficialGamePackages || !AutoTranslatorScanner.IsOfficialBaseGameOrDlcPackage(m.PackageId))
                            && !AutoTranslatorScanner.IsTranslationPatchMod(m))
                .ToList();
            if (mods.Count == 0) return;
            StartWorkflow(mods, "multi");
        }

        private static void StartWorkflow(List<ModMetaData> mods, string mode)
        {
            if (mods == null || mods.Count == 0) return;
            var settings = AutoTranslatorMod.Settings;
            AutoTranslatorSettings.ResetPipelineCancellation();
            AutoTranslatorSettings.IsRunning = true;
            AutoTranslatorMod.Settings.SessionCharCount = 0;
            // A new scan may follow a mod-list change: rebuild the community translation index lazily.
            RcleCommunityPatchBridge.Invalidate();
            settings.CurrentProgress = 0f;
            settings.SubProgress = 0f;
            settings.SubTaskName = "";
            int total = mods.Count;
            settings.CurrentTaskName = "RCLE [" + mode + "] 0/" + total;
            RcleFeature.Log("RCLE " + mode + " scan started: " + total + " mods (structured context pipeline)");

            Task.Run(async () =>
            {
                int completed = 0;
                int failedMods = 0;
                int totalFailedItems = 0;
                string lastError = null;
                try
                {
                    for (int i = 0; i < mods.Count; i++)
                    {
                        if (AutoTranslatorSettings.IsCancellationRequested) break;
                        if (AutoTranslatorSettings.IsSkipCurrentRequested)
                        {
                            AutoTranslatorSettings.IsSkipCurrentRequested = false;
                            RcleFeature.Log("skip current mod requested");
                        }
                        var mod = mods[i];
                        settings.CurrentTaskName = "RCLE " + mod.Name + " (" + (i + 1) + "/" + total + ")";
                        settings.CurrentProgress = (float)i / Math.Max(1, total);
                        RcleFeature.Log("RCLE scanning " + (i + 1) + "/" + total + ": " + mod.Name + " [" + mod.PackageId + "]");

                        ModRunSummary summary = await RcleModRunner.RunAsync(mod, CancellationToken.None, RcleFeature.Log).ConfigureAwait(false);
                        completed++;
                        if (summary != null)
                        {
                            totalFailedItems += summary.ItemsFailed;
                            if (summary.Status == RunStatuses.Failed)
                            {
                                failedMods++;
                                lastError = summary.Error;
                                RcleFeature.LogError("RCLE mod failed: " + mod.Name + " -> " + summary.Error);
                            }
                            else
                            {
                                RcleFeature.Log("RCLE mod done: " + mod.Name + " translated=" + summary.ItemsTranslated + " reused=" + summary.ItemsReused + " failed=" + summary.ItemsFailed + " glossary=v" + summary.GlossaryVersion + " conflicts=" + summary.ConflictsCreated);
                            }
                        }
                        settings.CurrentProgress = (float)(i + 1) / Math.Max(1, total);
                        settings.SubTaskName = "RCLE " + completed + "/" + total;
                    }

                    if (!AutoTranslatorSettings.IsCancellationRequested)
                    {
                        try { AutoTranslatorScanner.RequestMemoryDrop(); } catch { }
                        settings.CurrentTaskName = failedMods == 0 ? "RCLE: done" : ("RCLE: done with " + failedMods + " failed mods");
                        settings.CurrentProgress = 1f;
                        settings.SubProgress = 1f;
                        AutoTranslatorSettings.ShowFinishPopup = true;
                        RcleFeature.Log("RCLE " + mode + " scan finished: mods=" + total + " failedMods=" + failedMods + " failedItems=" + totalFailedItems + (lastError != null ? " lastError=" + lastError : ""));
                    }
                    else
                    {
                        settings.CurrentTaskName = "";
                        settings.CurrentProgress = 0f;
                        settings.SubTaskName = "";
                        settings.SubProgress = 0f;
                    }
                }
                catch (Exception ex)
                {
                    RcleFeature.LogError("RCLE " + mode + " scan fatal: " + ex.Message);
                    try { Verse.Log.Error("[RCLE] " + mode + " scan fatal: " + ex); } catch { }
                }
                finally
                {
                    AutoTranslatorSettings.IsRunning = false;
                    try { ModUpdateDetector.ClearStatusCache(); TranslationWorkbenchTab.RequestRefresh(); } catch { }
                }
            });
        }
    }
}
