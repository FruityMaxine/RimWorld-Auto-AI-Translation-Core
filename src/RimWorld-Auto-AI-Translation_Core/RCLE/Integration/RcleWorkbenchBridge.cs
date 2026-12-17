// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.
// Workbench integration: per-entry re-translation uses the mod's profile + glossary; saved
// human edits are mirrored into RCLE's translation memory as protected "manual" records.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Rcle.Core.AI;
using Rcle.Core.Glossary;
using Rcle.Core.Models;
using Rcle.Core.Pipeline;
using Rcle.Core.Protocol;
using Rcle.Core.Storage;
using Rcle.Core.Util;
using RimWorld;
using Verse;

namespace AutoTranslator_Core.Rcle.Integration
{
    public static class RcleWorkbenchBridge
    {
        /// <summary>
        /// Re-translates one workbench entry with the mod's context. Returns null when RCLE is
        /// unavailable or the call failed so the caller can fall back to the legacy request.
        /// </summary>
        public static async Task<string> TryTranslateSingleAsync(ModMetaData mod, string sourceText)
        {
            if (mod == null || string.IsNullOrWhiteSpace(sourceText)) return null;
            if (!RcleFeature.UseRclePipeline) return null;
            if (AutoTranslatorSettings.IsCancellationRequested) return null;
            var cfg = RcleApiConfigBridge.GetFirstReadyConfig();
            RcleTransportConfig tc;
            string cfgError;
            if (!RcleApiConfigBridge.TryBuildTransportConfig(cfg, out tc, out cfgError)) return null;

            try
            {
                var state = RcleFeature.EnsureInitialized();
                var spec = RcleFeature.GetTargetSpec();
                string packageId = mod.PackageId;
                ModProfile profile = state.ProfileStore.Load(packageId);
                if (profile == null)
                {
                    profile = new ModProfile
                    {
                        PackageId = packageId,
                        ModName = string.IsNullOrEmpty(mod.Name) ? packageId : mod.Name,
                        TranslationStyle = "Neutral RimWorld text. No mod profile exists yet; do not invent genre or terminology.",
                        GeneratedBy = "workbench-neutral"
                    };
                }
                GlossaryDocument glossary = state.GlossaryEngine.LoadOrCreate(packageId) ?? new GlossaryDocument { ModPackageId = packageId, Version = 0 };
                var unit = new TranslationUnit
                {
                    Id = "wb_" + RcleHashing.ShortHex(packageId + "|" + sourceText, 20),
                    ModPackageId = packageId,
                    SourceKind = TranslationKinds.Runtime,
                    Key = "",
                    DefType = "",
                    DefName = "",
                    Field = "workbench",
                    FieldPath = "workbench",
                    SourceFile = "workbench",
                    SourceText = sourceText,
                    SourceHash = RcleHashing.Sha256Hex(sourceText),
                    SurroundingContext = "Single entry re-translation from the translation workbench. Translate this text under the mod context and glossary above.",
                    OccurrenceIndex = 0
                };
                var units = new List<TranslationUnit> { unit };
                var terms = GlossarySelector.SelectForUnits(glossary.Terms, units).Terms;
                var settings = AutoTranslatorMod.Settings;
                var builder = new RcleRequestBuilder(string.IsNullOrWhiteSpace(settings.RcleProjectName) ? "RimWorld Modpack" : settings.RcleProjectName, spec.Code);
                string batchId = "workbench_" + DateTime.UtcNow.Ticks.ToString();
                RcleBatchRequest request = builder.Build(profile, glossary, terms, units, batchId, 1, 1, true);
                using (var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan })
                {
                    var transport = new RcleHttpTransport(http);
                    var tr = await transport.SendAsync(request, tc, CancellationToken.None).ConfigureAwait(false);
                    if (tr == null || !tr.Success || string.IsNullOrEmpty(tr.AssistantText)) return null;
                    var parsed = RcleResponseParser.Parse(tr.AssistantText, request);
                    if (parsed == null || !parsed.Parsed) return null;
                    foreach (var o in parsed.Items ?? new List<RcleItemOutcome>())
                    {
                        if (o != null && o.UnitId == unit.Id && o.Accepted && !string.IsNullOrWhiteSpace(o.Translation)) return o.Translation;
                    }
                }
            }
            catch (Exception ex)
            {
                RcleFeature.Log("workbench single translation failed: " + ex.Message);
            }
            return null;
        }

        /// <summary>
        /// Mirrors workbench modifications into the RCLE store as manual records with the current
        /// source hash. Only units known from a previous RCLE scan are mirrored; unknown legacy
        /// keys stay protected through the legacy provenance/import path.
        /// </summary>
        public static int RecordManualEdits(string packageId, string targetLanguageFolder, string category, IDictionary<string, string> modifiedItems, string targetFile = null)
        {
            if (string.IsNullOrEmpty(packageId) || string.IsNullOrEmpty(targetLanguageFolder) || modifiedItems == null || modifiedItems.Count == 0) return 0;
            try
            {
                if (!RcleFeature.UseRclePipeline) return 0;
                var spec = TargetLanguages.Get(targetLanguageFolder);
                if (spec == null) return 0;
                var state = RcleFeature.EnsureInitialized();
                var units = state.Store.LoadUnits(packageId);
                if (units == null || units.Count == 0) return 0;
                bool keyed = string.Equals(category, "Keyed", StringComparison.OrdinalIgnoreCase);
                int recorded = 0;
                foreach (var kv in modifiedItems)
                {
                    if (string.IsNullOrEmpty(kv.Key) || string.IsNullOrWhiteSpace(kv.Value)) continue;
                    TranslationUnit unit = null;
                    foreach (var u in units)
                    {
                        if (!string.Equals(u.Key, kv.Key, StringComparison.OrdinalIgnoreCase)) continue;
                        if (keyed)
                        {
                            if (string.Equals(u.SourceKind, TranslationKinds.Keyed, StringComparison.OrdinalIgnoreCase)) { unit = u; break; }
                        }
                        else
                        {
                            if (!string.Equals(u.SourceKind, TranslationKinds.Keyed, StringComparison.OrdinalIgnoreCase)
                                && string.Equals(u.DefType, category, StringComparison.OrdinalIgnoreCase)) { unit = u; break; }
                        }
                    }
                    if (unit == null) continue;
                    var existing = state.Store.GetEffectiveRecord(packageId, unit.Id, spec.Code);
                    bool keepLock = existing != null && string.Equals(existing.State, TranslationStates.ManualLocked, StringComparison.OrdinalIgnoreCase);
                    var rec = new TranslationRecord
                    {
                        ModPackageId = packageId,
                        UnitId = unit.Id,
                        TargetLanguage = spec.Code,
                        SourceHash = unit.SourceHash,
                        SourceText = unit.SourceText,
                        Translation = kv.Value,
                        State = keepLock ? TranslationStates.ManualLocked : TranslationStates.Manual,
                        Note = "workbench manual edit" + (string.IsNullOrEmpty(targetFile) ? "" : (": " + System.IO.Path.GetFileName(targetFile)))
                    };
                    state.Store.SetManualTranslation(rec, keepLock, rec.Note);
                    recorded++;
                }
                if (recorded > 0) RcleFeature.InvalidateCaches();
                return recorded;
            }
            catch (Exception ex)
            {
                RcleFeature.Log("recording workbench manual edits failed: " + ex.Message);
                return 0;
            }
        }
    }
}
