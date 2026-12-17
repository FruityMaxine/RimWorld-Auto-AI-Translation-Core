// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.
// Thin RimWorld-side runner: local metadata -> ModProfile -> scan units -> legacy import ->
// structured orchestrator -> standard language pack export -> memory refresh.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Rcle.Core.AI;
using Rcle.Core.Context;
using Rcle.Core.Export;
using Rcle.Core.Models;
using Rcle.Core.Pipeline;
using Rcle.Core.Storage;
using Rcle.Core.Util;
using RimWorld;
using Verse;

namespace AutoTranslator_Core.Rcle.Integration
{
    public static class RcleModRunner
    {
        private static CancellationTokenSource CreateCancellationBridge(CancellationToken external)
        {
            var cts = CancellationTokenSource.CreateLinkedTokenSource(external);
            Task.Run(async () =>
            {
                try
                {
                    while (!cts.IsCancellationRequested)
                    {
                        if (AutoTranslatorSettings.IsCancellationRequested)
                        {
                            try { cts.Cancel(); } catch { }
                            break;
                        }
                        await Task.Delay(350).ConfigureAwait(false);
                    }
                }
                catch { }
            });
            return cts;
        }

        public static async Task<ModRunSummary> RunAsync(ModMetaData mod, CancellationToken externalCancellation, Action<string> log = null)
        {
            if (mod == null) throw new ArgumentNullException("mod");
            var settings = AutoTranslatorMod.Settings;
            var spec = RcleFeature.GetTargetSpec();
            string targetFolder = spec.FolderName;
            string packageId = mod.PackageId;
            string rootDir = mod.RootDir != null ? mod.RootDir.FullName : "";
            if (log == null) log = RcleFeature.Log;

            var summary = new ModRunSummary { ModPackageId = packageId, Status = RunStatuses.Running, StartedAtUtc = RcleTime.NowUtc() };
            var state = RcleFeature.EnsureInitialized();

            try
            {
                state.Store.SaveModMeta(packageId, mod.Name, rootDir);

                // Keep the reader's own evidence markers intact for the profile-confidence heuristic
                // (e.g. a missing About.xml must not be counted as About evidence); the authoritative
                // RimWorld packageId/name are applied to the built profile below.
                var meta = LocalModMetadataReader.Read(rootDir, "1.7");

                var existingProfile = state.ProfileStore.Load(packageId);
                WorkshopMetadata workshop = state.Store.LoadModDocument<WorkshopMetadata>(packageId, "workshop.json");

                bool workshopStale = workshop == null || existingProfile == null
                                     || !string.Equals(existingProfile.LocalFingerprint, meta.SourceFingerprint, StringComparison.Ordinal)
                                     || !string.Equals(existingProfile.WorkshopId, meta.PublishedFileId, StringComparison.Ordinal);
                if (settings.RcleSteamMetadataEnabled && workshopStale && !string.IsNullOrWhiteSpace(meta.PublishedFileId) && !externalCancellation.IsCancellationRequested)
                {
                    try
                    {
                        using (var wc = new HttpClient { Timeout = TimeSpan.FromSeconds(12) })
                        {
                            var client = new SteamWorkshopClient(wc);
                            var fetched = await client.FetchAsync(meta.PublishedFileId, externalCancellation).ConfigureAwait(false);
                            if (fetched != null)
                            {
                                workshop = fetched;
                                state.Store.SaveModDocument(packageId, "workshop.json", workshop);
                            }
                            else
                            {
                                log("steam workshop fetch failed for " + packageId + " (using local metadata/cache)");
                            }
                        }
                    }
                    catch (Exception ex) { log("steam workshop fetch exception: " + ex.Message); }
                }

                var rebuilt = ModProfileBuilder.Build(meta, workshop, null, "1.7");
                rebuilt.PackageId = packageId;
                rebuilt.ModName = string.IsNullOrEmpty(mod.Name) ? rebuilt.ModName : mod.Name;
                ModProfile profile = existingProfile != null ? state.ProfileStore.MergeRebuild(existingProfile, rebuilt) : rebuilt;
                profile = state.ProfileStore.Save(profile, false);
                if (profile == null) profile = rebuilt;

                log("scanning units: " + packageId + " | profile v" + profile.ProfileVersion + " | genre=" + string.Join(",", profile.Genre == null ? new List<string>() : profile.Genre));
                var scan = ModUnitScanner.Scan(rootDir, packageId, new ModScanOptions { GameVersion = "1.7", SourceLanguage = "English", TargetLanguageFolder = targetFolder });
                if (scan.Warnings != null)
                {
                    foreach (var w in scan.Warnings) log("scan warning: " + w);
                }
                var units = scan.Units ?? new List<TranslationUnit>();
                log("units: " + units.Count + " (keyed=" + scan.KeyedCount + ", defs=" + scan.DefCount + ", nativeTargetSkipped=" + scan.NativeTargetSkipped + ")");

                // Priority: native target-language files (already skipped by ModUnitScanner) > active
                // community translation-patch mods > existing local pack (imported below) > AI.
                // Community values are only imported for units without a human-owned record; an old
                // AI record may be replaced. Invalid/untranslated values are skipped so AI fills them.
                try
                {
                    var communityIndex = RcleCommunityPatchBridge.GetIndex(targetFolder);
                    communityIndex.ImportIntoStore(units, state.Store, spec.Code, log);
                }
                catch (Exception ex) { log("community translation import failed: " + ex.Message); }

                int imported = RcleLegacyImporter.ImportFromPack(RcleFeature.GetPackRoot(), targetFolder, spec.Code, packageId, units, state.Store, log);
                if (imported > 0) log("imported legacy translations: " + imported);

                // Does any unit still need a request? If not, no API config is required.
                int pending = 0;
                foreach (var unit in units)
                {
                    var rec = state.Store.GetEffectiveRecord(packageId, unit.Id, spec.Code);
                    bool keep = false;
                    if (rec != null && TranslationStates.IsAccepted(rec.State) && !string.IsNullOrWhiteSpace(rec.Translation))
                    {
                        bool hashOk = string.Equals(rec.SourceHash, unit.SourceHash, StringComparison.Ordinal);
                        bool human = string.Equals(rec.State, TranslationStates.Manual, StringComparison.OrdinalIgnoreCase)
                                     || string.Equals(rec.State, TranslationStates.ManualLocked, StringComparison.OrdinalIgnoreCase);
                        keep = hashOk || human;
                    }
                    if (!keep) pending++;
                }

                ApiKeyConfig cfg = RcleApiConfigBridge.GetFirstReadyConfig();
                RcleTransportConfig transportCfg = null;
                string cfgError = null;
                bool cfgOk = RcleApiConfigBridge.TryBuildTransportConfig(cfg, out transportCfg, out cfgError);
                if (pending > 0 && !cfgOk)
                {
                    summary.Status = RunStatuses.Failed;
                    summary.Error = "apiConfig:" + cfgError;
                    summary.CompletedAtUtc = RcleTime.NowUtc();
                    log("RCLE aborted: " + cfgError + " (pending " + pending + " items)");
                    state.Store.SaveRunSummary(packageId, summary);
                    return summary;
                }
                if (!cfgOk)
                {
                    transportCfg = new RcleTransportConfig { ProviderKind = RcleProviderKind.OpenAiCompatible, Model = "(no-api-needed)", ApiKey = "", BaseUrl = "" };
                }

                var budget = RcleApiConfigBridge.ResolveBudget(cfg);
                log("budget: context=" + budget.ContextWindow + " maxOut=" + budget.MaxOutputTokens + " pending=" + pending + " provider=" + transportCfg.ProviderKind);

                using (var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan })
                using (var linked = CreateCancellationBridge(externalCancellation))
                {
                    var transport = new RcleHttpTransport(http);
                    var options = new TranslationOrchestratorOptions
                    {
                        ProjectName = string.IsNullOrWhiteSpace(settings.RcleProjectName) ? "RimWorld Modpack" : settings.RcleProjectName,
                        MaxTransportAttempts = 2,
                        MaxItemRetries = 1,
                        RetryDelayMilliseconds = 500,
                        Budget = budget
                    };
                    var orchestrator = new TranslationOrchestrator(state.Store, state.GlossaryEngine, transport, transportCfg, options, log);
                    summary = await orchestrator.RunAsync(profile, units, spec, linked.Token).ConfigureAwait(false);
                }

                // Export the accepted translations into the standard RimWorld language pack.
                try
                {
                    var records = state.Store.GetAllLatestRecords(packageId, spec.Code);
                    var writeOptions = new RclePackWriteOptions
                    {
                        TargetLanguageFolder = targetFolder,
                        OverwriteExistingValues = true,
                        ValidateTranslations = true,
                        BackupBeforeWrite = true,
                        CreatePackMetadataIfMissing = true
                    };
                    var writeResult = state.Writer.Write(packageId, mod.Name, units, records, writeOptions);
                    if (writeResult != null)
                    {
                        if (writeResult.Errors != null && writeResult.Errors.Count > 0)
                        {
                            foreach (var e in writeResult.Errors.Take(20)) log("export error: " + e);
                        }
                        log("export: files=" + (writeResult.FilesWritten != null ? writeResult.FilesWritten.Count : 0) + " entries=" + writeResult.EntriesWritten + (string.IsNullOrEmpty(writeResult.BackupDir) ? "" : " backup=" + writeResult.BackupDir));
                        if (writeResult.FilesWritten != null && writeResult.FilesWritten.Count > 0)
                        {
                            try { AutoTranslatorScanner.RequestMemoryDrop(); } catch { }
                            try { UIInterceptor.RefreshRuntimeUICache(); } catch { }
                        }
                    }
                }
                catch (Exception ex)
                {
                    log("export failed: " + ex.Message);
                    if (summary.Error == null) summary.Error = "export:" + ex.Message;
                }

                try
                {
                    if (summary.Status == RunStatuses.Completed || summary.Status == RunStatuses.CompletedWithFailures)
                        ModUpdateDetector.MarkModAsTranslated(packageId, rootDir, false);
                    ModUpdateDetector.ClearStatusCache();
                    TranslationWorkbenchTab.RequestRefresh();
                    RcleFeature.InvalidateCaches();
                }
                catch { }
                return summary;
            }
            catch (OperationCanceledException)
            {
                summary.Status = RunStatuses.Failed;
                summary.Error = "cancelled";
                summary.CompletedAtUtc = RcleTime.NowUtc();
                try { state.Store.SaveRunSummary(packageId, summary); } catch { }
                return summary;
            }
            catch (Exception ex)
            {
                summary.Status = RunStatuses.Failed;
                summary.Error = ex.Message;
                summary.CompletedAtUtc = RcleTime.NowUtc();
                log("RCLE mod run failed: " + packageId + ": " + ex);
                try { state.Store.SaveRunSummary(packageId, summary); } catch { }
                return summary;
            }
        }
    }
}
