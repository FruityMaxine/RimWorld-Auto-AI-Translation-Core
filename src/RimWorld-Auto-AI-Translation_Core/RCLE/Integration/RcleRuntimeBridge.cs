// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.
// Runtime UI bridge: maps a batch of captured UI strings to per-mod (or neutral) structured
// requests. The existing UIInterceptor safety, queue, cache and throttling remain in charge.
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
using Rcle.Core.Runtime;
using Rcle.Core.Util;

namespace AutoTranslator_Core.Rcle.Integration
{
    public static class RcleRuntimeBridge
    {
        private static TranslationUnit MakeRuntimeUnit(string packageId, string text, string id)
        {
            return new TranslationUnit
            {
                Id = id,
                ModPackageId = packageId,
                SourceKind = TranslationKinds.Runtime,
                Key = "",
                DefType = "",
                DefName = "",
                Field = "runtime",
                FieldPath = "runtime",
                SourceFile = "runtime",
                SourceLanguage = "",
                SourceText = text,
                SourceHash = RcleHashing.Sha256Hex(text),
                SurroundingContext = "Short text captured from the running game interface. Translate as a concise in-game UI label/tooltip; keep names and formatting.",
                OccurrenceIndex = 0
            };
        }

        private static ModProfile NeutralProfile()
        {
            return new ModProfile
            {
                PackageId = "rcle.neutral",
                ModName = "Unknown UI text (neutral context)",
                TranslationStyle = "Neutral RimWorld interface text. No mod-specific genre, terms or lore are known; do not invent any.",
                GeneratedBy = "runtime-neutral"
            };
        }

        private static ModProfile ProfileOrNeutral(RcleFeatureState state, string packageId, out GlossaryDocument glossary)
        {
            if (!string.IsNullOrEmpty(packageId))
            {
                var p = state.ProfileStore.Load(packageId);
                if (p == null)
                {
                    p = new ModProfile
                    {
                        PackageId = packageId,
                        ModName = packageId,
                        TranslationStyle = "Neutral RimWorld interface text. No usable mod profile exists yet; do not invent genre or terminology.",
                        GeneratedBy = "runtime-neutral-mod"
                    };
                }
                glossary = state.GlossaryEngine.LoadOrCreate(packageId) ?? new GlossaryDocument { ModPackageId = packageId, Version = 0 };
                return p;
            }
            glossary = new GlossaryDocument { ModPackageId = "rcle.neutral", Version = 0 };
            return NeutralProfile();
        }

        /// <summary>
        /// Translates a batch of already-filtered UI strings. Returns a list aligned with the
        /// input (null entries on failure), or null when RCLE is unavailable so the caller can
        /// fall back to the legacy array request.
        /// </summary>
        public static async Task<List<string>> TryTranslateBatchAsync(IList<string> texts)
        {
            if (texts == null || texts.Count == 0) return null;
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
                var settings = AutoTranslatorMod.Settings;
                RcleSourceResolver resolver = null;
                try { resolver = RcleFeature.GetSourceResolver(); } catch { }

                var results = new string[texts.Count];
                var sourceHints = new string[texts.Count];
                var groups = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < texts.Count; i++)
                {
                    string text = texts[i];
                    if (string.IsNullOrWhiteSpace(text)) continue;
                    string pkg = "";
                    if (resolver != null)
                    {
                        var match = resolver.Resolve(text);
                        if (match != null && match.IsKnown && !match.IsAmbiguous && !string.IsNullOrEmpty(match.PackageId)) pkg = match.PackageId;
                    }
                    sourceHints[i] = string.IsNullOrEmpty(pkg) ? null : pkg;
                    List<int> list;
                    if (!groups.TryGetValue(pkg, out list)) { list = new List<int>(); groups[pkg] = list; }
                    list.Add(i);
                }

                foreach (var group in groups)
                {
                    string pkg = group.Key;
                    List<int> indexes = group.Value;
                    // Deduplicate identical strings inside the group.
                    var distinct = new List<string>();
                    var textToIndexes = new Dictionary<string, List<int>>(StringComparer.Ordinal);
                    foreach (int idx in indexes)
                    {
                        string t = texts[idx];
                        List<int> l;
                        if (!textToIndexes.TryGetValue(t, out l)) { l = new List<int>(); textToIndexes[t] = l; distinct.Add(t); }
                        l.Add(idx);
                    }

                    List<TranslationUnit> units = new List<TranslationUnit>();
                    var unitByText = new Dictionary<string, TranslationUnit>(StringComparer.Ordinal);
                    foreach (string t in distinct)
                    {
                        string id = "rt_" + RcleHashing.ShortHex((pkg ?? "") + "|" + t, 20);
                        var u = MakeRuntimeUnit(string.IsNullOrEmpty(pkg) ? "rcle.neutral" : pkg, t, id);
                        units.Add(u);
                        unitByText[t] = u;
                    }

                    GlossaryDocument glossary;
                    ModProfile profile = ProfileOrNeutral(state, pkg, out glossary);
                    List<GlossaryTerm> terms = new List<GlossaryTerm>();
                    try { terms = GlossarySelector.SelectForUnits(glossary.Terms, units).Terms; } catch { }
                    var builder = new RcleRequestBuilder(string.IsNullOrWhiteSpace(settings.RcleProjectName) ? "RimWorld Modpack" : settings.RcleProjectName, spec.Code);
                    string batchId = "runtime_" + DateTime.UtcNow.Ticks.ToString();
                    RcleBatchRequest request = builder.Build(profile, glossary, terms, units, batchId, 1, 1, true);
                    string systemPrompt = RclePromptBuilder.BuildSystemPrompt(spec);

                    RcleParsedResponse parsed = null;
                    using (var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan })
                    {
                        var transport = new RcleHttpTransport(http);
                        var tr = await transport.SendAsync(request, tc, CancellationToken.None).ConfigureAwait(false);
                        if (tr != null && tr.Success)
                        {
                            parsed = RcleResponseParser.Parse(tr.AssistantText, request);
                        }
                    }
                    if (parsed == null || !parsed.Parsed)
                    {
                        RcleFeature.Log("runtime structured request failed: " + (parsed != null ? parsed.Error : "transportError"));
                        continue;
                    }
                    foreach (var o in parsed.Items ?? new List<RcleItemOutcome>())
                    {
                        if (o == null || !o.Accepted || string.IsNullOrWhiteSpace(o.Translation)) continue;
                        TranslationUnit u;
                        if (!units.Any(x => x.Id == o.UnitId)) continue;
                        u = units.First(x => x.Id == o.UnitId);
                        List<int> idxs;
                        if (textToIndexes.TryGetValue(u.SourceText, out idxs))
                        {
                            foreach (int idx in idxs) results[idx] = o.Translation;
                        }
                    }
                }

                // Also persist accepted runtime strings into RCLE's independent runtime cache
                // (runtime/runtime_cache_<lang>.json) with the same scope rules. The existing
                // UIInterceptor cache remains the display cache; this one is the structured cache.
                bool anyCached = false;
                for (int i = 0; i < results.Length; i++)
                {
                    if (string.IsNullOrEmpty(results[i])) continue;
                    try
                    {
                        if (state.RuntimeService.AddOrUpdateCache(texts[i], results[i], spec.Code, sourceHints[i], false)) anyCached = true;
                    }
                    catch { }
                }
                if (anyCached)
                {
                    try { state.RuntimeService.Save(); } catch { }
                }

                bool any = results.Any(r => !string.IsNullOrEmpty(r));
                return any ? results.ToList() : null;
            }
            catch (Exception ex)
            {
                RcleFeature.Log("runtime translation bridge exception: " + ex.Message);
                return null;
            }
        }
    }
}
