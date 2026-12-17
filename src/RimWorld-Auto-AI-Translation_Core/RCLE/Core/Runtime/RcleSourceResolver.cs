// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.
using System;
using System.Collections.Generic;
using System.Linq;
using Rcle.Core.Models;

namespace Rcle.Core.Runtime
{
    /// <summary>Result of resolving a runtime UI string (or an explicit hint) to a source mod.</summary>
    public sealed class RcleSourceMatch
    {
        public bool IsKnown { get; set; }
        public bool IsAmbiguous { get; set; }
        public string PackageId { get; set; }
        public List<string> Candidates { get; set; } = new List<string>();
        /// <summary>"exact", "ambiguous", "hint" or "unknown".</summary>
        public string Reason { get; set; }
    }

    /// <summary>
    /// Text -> source mod index used by the runtime UI path. A hit on exactly one mod's SourceText
    /// is "known"; a text shared by two or more mods is ambiguous and must stay neutral (never
    /// arbitrarily attributed to one of them); everything else is unknown (neutral context).
    /// Text comparison trims and collapses whitespace and ignores letter case.
    /// Thread safe: the index may be rebuilt on a worker while the UI thread resolves strings.
    /// </summary>
    public sealed class RcleSourceResolver
    {
        private readonly object _sync = new object();
        // normalized text -> ordered canonical package ids (case-insensitive unique)
        private readonly Dictionary<string, List<string>> _index = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        // lower-case package id -> first seen canonical spelling
        private readonly Dictionary<string, string> _canonicalPackages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Index every unit's source text (trim + whitespace collapse + case-insensitive).</summary>
        public void AddUnits(IEnumerable<TranslationUnit> units)
        {
            if (units == null) return;
            lock (_sync)
            {
                foreach (var unit in units)
                {
                    if (unit == null) continue;
                    string packageId = (unit.ModPackageId ?? "").Trim();
                    if (packageId.Length == 0) continue;
                    string key = NormalizeForIndex(unit.SourceText);
                    if (key.Length == 0) continue;

                    string canonical;
                    if (!_canonicalPackages.TryGetValue(packageId, out canonical))
                    {
                        canonical = packageId;
                        _canonicalPackages[packageId] = canonical;
                    }

                    List<string> list;
                    if (!_index.TryGetValue(key, out list))
                    {
                        list = new List<string>();
                        _index[key] = list;
                    }
                    bool found = false;
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (string.Equals(list[i], canonical, StringComparison.OrdinalIgnoreCase)) { found = true; break; }
                    }
                    if (!found) list.Add(canonical);
                }
            }
        }

        /// <summary>
        /// Resolve a UI string by exact (normalized) source text. Single mod =&gt; known; several mods
        /// =&gt; ambiguous with candidates and no PackageId; no match =&gt; unknown. Never guesses.
        /// </summary>
        public RcleSourceMatch Resolve(string text)
        {
            string key = NormalizeForIndex(text);
            if (key.Length == 0)
            {
                return new RcleSourceMatch { IsKnown = false, IsAmbiguous = false, PackageId = null, Reason = "unknown" };
            }
            lock (_sync)
            {
                List<string> list;
                if (!_index.TryGetValue(key, out list) || list.Count == 0)
                {
                    return new RcleSourceMatch { IsKnown = false, IsAmbiguous = false, PackageId = null, Reason = "unknown" };
                }
                var candidates = list.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
                if (candidates.Count == 1)
                {
                    return new RcleSourceMatch
                    {
                        IsKnown = true,
                        IsAmbiguous = false,
                        PackageId = candidates[0],
                        Candidates = new List<string> { candidates[0] },
                        Reason = "exact"
                    };
                }
                return new RcleSourceMatch
                {
                    IsKnown = false,
                    IsAmbiguous = true,
                    PackageId = null,
                    Candidates = candidates,
                    Reason = "ambiguous"
                };
            }
        }

        /// <summary>
        /// Resolve an explicit source hint (e.g. JobDef.modContentPack.PackageId). An explicit hint is
        /// authoritative (it needs no text match); only blank hints are unknown. The spelling is
        /// canonicalized against indexed package ids when possible so scope keys stay consistent.
        /// </summary>
        public RcleSourceMatch ResolveFromHint(string sourceModHint)
        {
            string hint = (sourceModHint ?? "").Trim();
            if (hint.Length == 0)
            {
                return new RcleSourceMatch { IsKnown = false, IsAmbiguous = false, PackageId = null, Reason = "unknown" };
            }
            string canonical = hint;
            lock (_sync)
            {
                string mapped;
                if (_canonicalPackages.TryGetValue(hint, out mapped)) canonical = mapped;
            }
            return new RcleSourceMatch
            {
                IsKnown = true,
                IsAmbiguous = false,
                PackageId = canonical,
                Candidates = new List<string> { canonical },
                Reason = "hint"
            };
        }

        /// <summary>Whitespace-normalized, case-insensitive comparison key.</summary>
        public static string NormalizeForIndex(string text)
        {
            return RcleRuntimeClassifier.NormalizeText(text).ToLowerInvariant();
        }
    }
}
