// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Rcle.Core.Storage;
using Rcle.Core.Util;

namespace Rcle.Core.Runtime
{
    /// <summary>One persisted runtime translation. The cache key is (TargetLanguage, Scope, LookupKey).</summary>
    public sealed class RcleRuntimeCacheEntry
    {
        public string TargetLanguage;
        /// <summary>"mod:&lt;packageId&gt;" for a known source mod, "" for the neutral scope.</summary>
        public string Scope;
        /// <summary>Number-templated lookup key (RcleRuntimeClassifier.TemplatedText).</summary>
        public string LookupKey;
        /// <summary>Translated template; may contain {numN} placeholders that are restored per lookup.</summary>
        public string Translation;
        public string SourceText;
        public string ModPackageId;
        public bool Human;
        public string UpdatedAtUtc;
    }

    /// <summary>Outcome of one runtime Lookup. Decision is "cacheHit", "enqueued" or "ignored" ("passthrough" is reserved).</summary>
    public sealed class RcleRuntimeLookupResult
    {
        public string Decision;
        public string Translation;
        public string LookupKey;
        public string Reason;
        public string Scope;
    }

    /// <summary>One queued runtime translation request (only kept in memory, never persisted).</summary>
    public sealed class RcleRuntimePendingItem
    {
        public string LookupKey;
        public string Scope;
        public string SourceText;
        public string TemplatedText;
        public List<string> NumberSlots;
        public string TargetLanguage;
        public string ModPackageId;
        public bool IsKnownSource;
        public int Attempts;
    }

    /// <summary>
    /// Worker result for one pending item. Translation must be the translation of the pending
    /// TemplatedText (keeping {numN} placeholders) so that Lookup can restore each call's numbers.
    /// Valid is the caller's own validation verdict; the service does not re-validate tokens.
    /// </summary>
    public sealed class RcleRuntimeCompletion
    {
        public string LookupKey;
        public string Translation;
        public string ModPackageId;
        public string Scope;
        public string TargetLanguage;
        public bool IsHuman;
        public bool Valid;
        public string Error;
    }

    /// <summary>
    /// Real (cumulative) counters plus current sizes. PendingCount counts every outstanding item
    /// (waiting + in flight); InFlightCount is the subset currently handed to a worker.
    /// </summary>
    public sealed class RcleRuntimeServiceStats
    {
        public int CachedEntries;
        public int PendingCount;
        public int CacheHits;
        public int EnqueuedCount;
        public int IgnoredCount;
        public int CompletedCount;
        public int FailedCount;
        public int InFlightCount;
    }

    internal sealed class RuntimeCacheDocument
    {
        public string TargetLanguage { get; set; }
        public List<RuntimeCacheEntryDto> Entries { get; set; } = new List<RuntimeCacheEntryDto>();
    }

    internal sealed class RuntimeCacheEntryDto
    {
        public string TargetLanguage { get; set; }
        public string Scope { get; set; }
        public string LookupKey { get; set; }
        public string Translation { get; set; }
        public string SourceText { get; set; }
        public string ModPackageId { get; set; }
        public bool Human { get; set; }
        public string UpdatedAtUtc { get; set; }
    }

    /// <summary>
    /// Pure-core runtime text service: synchronous, lock-protected lookups and queueing for UI
    /// strings, designed to be called from the Unity main thread without waiting for any API.
    ///   * Lookup: classify -&gt; scoped cache -&gt; neutral cache -&gt; enqueue (deduplicated) or ignored.
    ///   * TakePendingBatch: hands at most maxCount waiting items to a caller-driven worker and
    ///     marks them in flight (nothing is awaited or sent here).
    ///   * Complete: accepts or rejects worker results; valid results become cache entries.
    ///   * Release: returns in-flight items after a transport failure (attempts++), optionally dropping them.
    ///   * Save/Load: explicit persistence to layout.RuntimeCachePath(language) (nothing is written on Lookup/Complete).
    /// Cache scopes: known source =&gt; "mod:&lt;packageId&gt;", unknown =&gt; "" (neutral). A known scope may fall
    /// back to a neutral cached translation, but mod scopes never see each other's translations.
    /// </summary>
    public sealed class RcleRuntimeTextService
    {
        private sealed class CacheSlot
        {
            public RcleRuntimeCacheEntry Entry;
            public long Sequence;
        }

        private sealed class PendingSlot
        {
            public RcleRuntimePendingItem Item;
            public bool InFlight;
            public LinkedListNode<string> Node;
        }

        private readonly object _sync = new object();
        private readonly RcleDataLayout _layout;
        private readonly string _defaultLanguage;
        private readonly int _maxQueue;
        private readonly int _maxCacheEntries;
        private readonly Dictionary<string, CacheSlot> _cache = new Dictionary<string, CacheSlot>(StringComparer.Ordinal);
        private readonly Dictionary<string, PendingSlot> _pending = new Dictionary<string, PendingSlot>(StringComparer.Ordinal);
        private readonly LinkedList<string> _pendingOrder = new LinkedList<string>();
        private readonly List<string> _loadWarnings = new List<string>();
        private long _nextCacheSequence;
        private int _cacheHits;
        private int _enqueued;
        private int _ignored;
        private int _completed;
        private int _failed;

        public RcleRuntimeTextService(RcleDataLayout layout, string targetLanguageCode = "zh-CN", int maxQueue = 5000, int maxCacheEntries = 50000)
        {
            _layout = layout;
            _defaultLanguage = string.IsNullOrWhiteSpace(targetLanguageCode) ? "zh-CN" : targetLanguageCode.Trim();
            _maxQueue = maxQueue > 0 ? maxQueue : 5000;
            _maxCacheEntries = maxCacheEntries > 0 ? maxCacheEntries : 50000;
            if (_layout != null) Load();
        }

        /// <summary>Language code this instance is bound to (Lookup always uses it).</summary>
        public string DefaultTargetLanguage { get { return _defaultLanguage; } }

        /// <summary>Warnings from the last Load (bad/unreadable cache JSON never throws).</summary>
        public IReadOnlyList<string> LoadWarnings { get { lock (_sync) { return _loadWarnings.ToList(); } } }

        /// <summary>Message of the last failed Save, or null. Save never throws.</summary>
        public string LastSaveError { get; private set; }

        /// <summary>True when the service was created with a layout and Save/Load can persist the cache.</summary>
        public bool HasPersistence { get { return _layout != null; } }

        // ------------------------------------------------------------------ lookup / queue

        /// <summary>
        /// Main-thread safe lookup. Never performs IO and never waits for a worker. The result
        /// Decision is "cacheHit" (Translation set, numbers restored), "enqueued" (new or already
        /// pending; the caller keeps showing the source text until Complete) or "ignored" (safe
        /// filter / queue full; Reason explains why).
        /// </summary>
        public RcleRuntimeLookupResult Lookup(string text, string sourceModHint = null)
        {
            RuntimeClassification classification = RcleRuntimeClassifier.Classify(text);
            string scope = ScopeFromHint(sourceModHint);
            var result = new RcleRuntimeLookupResult
            {
                Decision = "ignored",
                Translation = null,
                LookupKey = classification.TemplatedText ?? "",
                Reason = classification.Reason,
                Scope = scope
            };
            if (!classification.IsTranslatable)
            {
                lock (_sync) { _ignored++; }
                return result;
            }

            string lookupKey = classification.TemplatedText;
            string normalizedSource = RcleRuntimeClassifier.NormalizeText(text);
            string lang = _defaultLanguage;
            lock (_sync)
            {
                result.LookupKey = lookupKey;

                // 1) scoped cache first, then the neutral cache as a safe fallback.
                CacheSlot hit = null;
                if (scope.Length > 0 && _cache.TryGetValue(CompositeKey(lang, scope, lookupKey), out hit))
                {
                    return CacheHitResult(result, hit.Entry, classification.NumberSlots);
                }
                if (_cache.TryGetValue(CompositeKey(lang, "", lookupKey), out hit))
                {
                    return CacheHitResult(result, hit.Entry, classification.NumberSlots);
                }

                // 2) already enqueued for this exact scope/key (waiting or in flight)? Do not duplicate.
                string pendingKey = CompositeKey(lang, scope, lookupKey);
                if (_pending.ContainsKey(pendingKey))
                {
                    result.Decision = "enqueued";
                    result.Reason = "alreadyPending";
                    return result;
                }

                // 3) bounded queue: fail closed (ignored) instead of growing without limit.
                if (_pending.Count >= _maxQueue)
                {
                    _ignored++;
                    result.Decision = "ignored";
                    result.Reason = "queueFull";
                    return result;
                }

                // 4) enqueue.
                string packageId = scope.Length > 0 ? scope.Substring(4) : "";
                var item = new RcleRuntimePendingItem
                {
                    LookupKey = lookupKey,
                    TemplatedText = lookupKey,
                    Scope = scope,
                    SourceText = normalizedSource,
                    NumberSlots = new List<string>(classification.NumberSlots ?? new List<string>()),
                    TargetLanguage = lang,
                    ModPackageId = packageId,
                    IsKnownSource = scope.Length > 0,
                    Attempts = 0
                };
                var slot = new PendingSlot { Item = item, InFlight = false };
                _pending[pendingKey] = slot;
                slot.Node = _pendingOrder.AddLast(pendingKey);
                _enqueued++;
                result.Decision = "enqueued";
                result.Reason = "queued";
                return result;
            }
        }

        /// <summary>
        /// Removes up to maxCount waiting (not in-flight) items in enqueue order and marks them in
        /// flight. targetLanguageCode null/blank returns items of every language; otherwise only
        /// that language. No IO, no network, no blocking wait.
        /// </summary>
        public IList<RcleRuntimePendingItem> TakePendingBatch(int maxCount, string targetLanguageCode = null)
        {
            var taken = new List<RcleRuntimePendingItem>();
            if (maxCount <= 0) return taken;
            string langFilter = string.IsNullOrWhiteSpace(targetLanguageCode) ? null : targetLanguageCode.Trim();
            lock (_sync)
            {
                for (LinkedListNode<string> node = _pendingOrder.First; node != null && taken.Count < maxCount; node = node.Next)
                {
                    PendingSlot slot;
                    if (!_pending.TryGetValue(node.Value, out slot)) continue;
                    if (slot.InFlight) continue;
                    if (langFilter != null && !string.Equals(slot.Item.TargetLanguage, langFilter, StringComparison.OrdinalIgnoreCase)) continue;
                    slot.InFlight = true;
                    taken.Add(ClonePending(slot.Item));
                }
            }
            return taken;
        }

        /// <summary>
        /// Applies worker completions. A completion is matched to a pending item by
        /// (TargetLanguage, Scope, LookupKey); TargetLanguage blank means the service default, and
        /// when Scope is blank a non-empty ModPackageId is tried as "mod:&lt;pkg&gt;" before neutral.
        ///   * valid + non-empty translation: cached under the PENDING scope/language, pending removed,
        ///     CompletedCount++. A human-owned cached value is never overwritten by a non-human result.
        ///   * invalid (Valid=false / empty translation): FailedCount++; the item leaves in-flight and
        ///     stays queued for retry (Attempts++).
        ///   * no matching pending item: FailedCount++.
        /// Never saves to disk (call Save explicitly).
        /// </summary>
        public void Complete(IList<RcleRuntimeCompletion> completions)
        {
            if (completions == null) return;
            lock (_sync)
            {
                foreach (RcleRuntimeCompletion c in completions)
                {
                    if (c == null) continue;
                    string lang = NormalizeLanguage(c.TargetLanguage);
                    PendingSlot slot = FindPendingForCompletion(c, lang);
                    if (slot == null)
                    {
                        _failed++;
                        continue;
                    }

                    if (!c.Valid || string.IsNullOrWhiteSpace(c.Translation))
                    {
                        _failed++;
                        slot.InFlight = false;
                        slot.Item.Attempts = slot.Item.Attempts + 1;
                        continue;
                    }

                    var entry = new RcleRuntimeCacheEntry
                    {
                        TargetLanguage = slot.Item.TargetLanguage,
                        Scope = slot.Item.Scope,
                        LookupKey = slot.Item.LookupKey,
                        Translation = c.Translation,
                        SourceText = slot.Item.SourceText,
                        ModPackageId = slot.Item.ModPackageId ?? "",
                        Human = c.IsHuman,
                        UpdatedAtUtc = RcleTime.NowUtc()
                    };

                    CacheSlot existing;
                    bool apply = true;
                    if (_cache.TryGetValue(CompositeKey(entry.TargetLanguage, entry.Scope, entry.LookupKey), out existing)
                        && existing.Entry.Human && !entry.Human)
                    {
                        // Human translations are a hard override: an AI completion never replaces them.
                        apply = false;
                    }
                    if (apply) PutCacheUnlocked(entry);

                    string pendingKey = CompositeKey(slot.Item.TargetLanguage, slot.Item.Scope, slot.Item.LookupKey);
                    RemovePendingUnlocked(pendingKey);
                    _completed++;
                }
            }
        }

        /// <summary>
        /// Releases in-flight items (e.g. transport failure). Attempts++ and, when retryLater is
        /// true, the items stay queued and can be taken again; retryLater=false drops them.
        /// </summary>
        public void Release(IList<RcleRuntimePendingItem> pending, bool retryLater = true)
        {
            if (pending == null) return;
            lock (_sync)
            {
                foreach (RcleRuntimePendingItem item in pending)
                {
                    if (item == null) continue;
                    string lang = NormalizeLanguage(item.TargetLanguage);
                    string key = CompositeKey(lang, item.Scope, item.LookupKey);
                    PendingSlot slot;
                    if (!_pending.TryGetValue(key, out slot)) continue;
                    if (!slot.InFlight) continue;
                    slot.InFlight = false;
                    slot.Item.Attempts = slot.Item.Attempts + 1;
                    if (!retryLater) RemovePendingUnlocked(key);
                }
            }
        }

        // ------------------------------------------------------------------ manual cache / persistence

        /// <summary>
        /// Manual cache write. Scope comes from sourceModHint ("mod:&lt;hint&gt;") or neutral when blank.
        /// targetLanguageCode null/blank uses the service default. Returns true when the cache was
        /// added/updated; false for empty input or when a non-human write would overwrite a human value.
        /// For text containing numbers, pass a placeholder-preserving translation ("{numN}") to get
        /// dynamic reuse; a literal translation is cached verbatim for that template.
        /// </summary>
        public bool AddOrUpdateCache(string text, string translation, string targetLanguageCode = null, string sourceModHint = null, bool human = false)
        {
            if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(translation)) return false;
            string normalizedSource = RcleRuntimeClassifier.NormalizeText(text);
            if (normalizedSource.Length == 0) return false;
            int slotCount;
            string lookupKey = RcleRuntimeClassifier.TemplatedKey(text, out slotCount);
            if (lookupKey.Length == 0) return false;
            string lang = NormalizeLanguage(targetLanguageCode);
            string scope = ScopeFromHint(sourceModHint);
            string packageId = scope.Length > 0 ? scope.Substring(4) : "";

            lock (_sync)
            {
                var entry = new RcleRuntimeCacheEntry
                {
                    TargetLanguage = lang,
                    Scope = scope,
                    LookupKey = lookupKey,
                    Translation = translation,
                    SourceText = normalizedSource,
                    ModPackageId = packageId,
                    Human = human,
                    UpdatedAtUtc = RcleTime.NowUtc()
                };
                CacheSlot existing;
                if (_cache.TryGetValue(CompositeKey(lang, scope, lookupKey), out existing) && existing.Entry.Human && !human)
                {
                    return false;
                }
                PutCacheUnlocked(entry);
                return true;
            }
        }

        /// <summary>Read-only cache peek (same scope rules and number restoration as Lookup). Does not enqueue and does not change stats.</summary>
        public bool TryGetCached(string text, string sourceModHint, out string translation)
        {
            translation = null;
            RuntimeClassification classification = RcleRuntimeClassifier.Classify(text);
            if (!classification.IsTranslatable) return false;
            string lookupKey = classification.TemplatedText;
            string scope = ScopeFromHint(sourceModHint);
            string lang = _defaultLanguage;
            lock (_sync)
            {
                CacheSlot hit;
                if (scope.Length > 0 && _cache.TryGetValue(CompositeKey(lang, scope, lookupKey), out hit))
                {
                    translation = RcleRuntimeClassifier.RestoreNumbers(hit.Entry.Translation ?? "", classification.NumberSlots);
                    return true;
                }
                if (_cache.TryGetValue(CompositeKey(lang, "", lookupKey), out hit))
                {
                    translation = RcleRuntimeClassifier.RestoreNumbers(hit.Entry.Translation ?? "", classification.NumberSlots);
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Explicit persistence write to layout.RuntimeCachePath(default language) as
        /// { targetLanguage, entries:[...] }. Atomic; no-op without a layout; never throws (see LastSaveError).
        /// Not called by Lookup/Complete: the caller decides when to persist.
        /// </summary>
        public void Save()
        {
            if (_layout == null) return;
            RuntimeCacheDocument doc;
            lock (_sync)
            {
                doc = new RuntimeCacheDocument { TargetLanguage = _defaultLanguage };
                foreach (CacheSlot slot in _cache.Values
                    .OrderBy(s => s.Entry.TargetLanguage ?? "", StringComparer.OrdinalIgnoreCase)
                    .ThenBy(s => s.Entry.Scope ?? "", StringComparer.OrdinalIgnoreCase)
                    .ThenBy(s => s.Entry.LookupKey ?? "", StringComparer.Ordinal))
                {
                    RcleRuntimeCacheEntry e = slot.Entry;
                    doc.Entries.Add(new RuntimeCacheEntryDto
                    {
                        TargetLanguage = e.TargetLanguage,
                        Scope = e.Scope,
                        LookupKey = e.LookupKey,
                        Translation = e.Translation,
                        SourceText = e.SourceText,
                        ModPackageId = e.ModPackageId,
                        Human = e.Human,
                        UpdatedAtUtc = e.UpdatedAtUtc
                    });
                }
            }
            try
            {
                string json = RcleJson.SerializeForStorage(doc);
                RcleAtomicFile.WriteAllText(_layout.RuntimeCachePath(_defaultLanguage), json);
                LastSaveError = null;
            }
            catch (Exception ex)
            {
                LastSaveError = ex.Message;
            }
        }

        /// <summary>
        /// Explicit persistence read. Replaces the in-memory cache with the persisted entries (all
        /// languages present in the document). Missing file =&gt; empty cache. A malformed document
        /// leaves the current in-memory cache untouched and records a LoadWarning (never throws).
        /// </summary>
        public void Load()
        {
            if (_layout == null) return;
            lock (_sync) { _loadWarnings.Clear(); }
            string path = _layout.RuntimeCachePath(_defaultLanguage);
            string json;
            try
            {
                if (!File.Exists(path))
                {
                    lock (_sync) { _cache.Clear(); }
                    return;
                }
                json = File.ReadAllText(path, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                lock (_sync) { _loadWarnings.Add("runtimeCacheUnreadable:" + ex.Message); }
                return;
            }

            RuntimeCacheDocument doc;
            try
            {
                doc = RcleJson.Deserialize<RuntimeCacheDocument>(json);
            }
            catch (Exception ex)
            {
                lock (_sync) { _loadWarnings.Add("runtimeCacheUnreadable:" + ex.Message); }
                return;
            }
            if (doc == null)
            {
                lock (_sync) { _loadWarnings.Add("runtimeCacheUnreadable:nullDocument"); }
                return;
            }

            var loaded = new Dictionary<string, CacheSlot>(StringComparer.Ordinal);
            long sequence = 0;
            List<RuntimeCacheEntryDto> dtos = doc.Entries ?? new List<RuntimeCacheEntryDto>();
            foreach (RuntimeCacheEntryDto dto in dtos
                .Where(d => d != null)
                .OrderBy(d => d.UpdatedAtUtc ?? "", StringComparer.Ordinal))
            {
                if (string.IsNullOrEmpty(dto.LookupKey) || string.IsNullOrWhiteSpace(dto.Translation)) continue;
                string lang = string.IsNullOrWhiteSpace(dto.TargetLanguage) ? _defaultLanguage : dto.TargetLanguage.Trim();
                string scope = (dto.Scope ?? "").Trim();
                string pkg = (dto.ModPackageId ?? "").Trim();
                if (scope.Length == 0 && pkg.Length > 0) scope = "mod:" + pkg;
                if (scope.Length == 0) pkg = "";
                else if (scope.StartsWith("mod:", StringComparison.OrdinalIgnoreCase)) pkg = scope.Substring(4).Trim();
                var entry = new RcleRuntimeCacheEntry
                {
                    TargetLanguage = lang,
                    Scope = scope,
                    LookupKey = dto.LookupKey,
                    Translation = dto.Translation,
                    SourceText = dto.SourceText,
                    ModPackageId = pkg,
                    Human = dto.Human,
                    UpdatedAtUtc = dto.UpdatedAtUtc
                };
                entry.ModPackageId = pkg;
                var slot = new CacheSlot { Entry = entry, Sequence = ++sequence };
                loaded[CompositeKey(lang, scope, dto.LookupKey)] = slot;
            }

            lock (_sync)
            {
                _cache.Clear();
                foreach (KeyValuePair<string, CacheSlot> kv in loaded) _cache[kv.Key] = kv.Value;
                if (sequence > _nextCacheSequence) _nextCacheSequence = sequence;
                // A malformed/duplicate document can exceed the configured cap; trim by oldest update.
                EvictIfNeededUnlocked();
            }
        }

        /// <summary>Snapshot of cumulative counters and current cache/queue sizes (all values are real).</summary>
        public RcleRuntimeServiceStats GetStats()
        {
            lock (_sync)
            {
                int inFlight = 0;
                foreach (PendingSlot slot in _pending.Values)
                {
                    if (slot.InFlight) inFlight++;
                }
                return new RcleRuntimeServiceStats
                {
                    CachedEntries = _cache.Count,
                    PendingCount = _pending.Count,
                    CacheHits = _cacheHits,
                    EnqueuedCount = _enqueued,
                    IgnoredCount = _ignored,
                    CompletedCount = _completed,
                    FailedCount = _failed,
                    InFlightCount = inFlight
                };
            }
        }

        // ------------------------------------------------------------------ internals

        private static string CompositeKey(string lang, string scope, string lookupKey)
        {
            return (lang ?? "").Trim().ToLowerInvariant() + "\u0001"
                   + (scope ?? "").Trim().ToLowerInvariant() + "\u0001"
                   + (lookupKey ?? "");
        }

        private static string ScopeFromHint(string sourceModHint)
        {
            if (string.IsNullOrWhiteSpace(sourceModHint)) return "";
            return "mod:" + sourceModHint.Trim();
        }

        private string NormalizeLanguage(string languageCode)
        {
            return string.IsNullOrWhiteSpace(languageCode) ? _defaultLanguage : languageCode.Trim();
        }

        private RcleRuntimeLookupResult CacheHitResult(RcleRuntimeLookupResult result, RcleRuntimeCacheEntry entry, List<string> slots)
        {
            _cacheHits++;
            result.Decision = "cacheHit";
            result.Reason = "cacheHit";
            result.Translation = RcleRuntimeClassifier.RestoreNumbers(entry.Translation ?? "", slots);
            return result;
        }

        private PendingSlot FindPendingForCompletion(RcleRuntimeCompletion c, string lang)
        {
            string lookupKey = c.LookupKey ?? "";
            if (lookupKey.Length == 0) return null;
            PendingSlot slot;
            string scope = (c.Scope ?? "").Trim();
            if (scope.Length > 0)
            {
                if (_pending.TryGetValue(CompositeKey(lang, scope, lookupKey), out slot)) return slot;
                return null;
            }
            string pkg = (c.ModPackageId ?? "").Trim();
            if (pkg.Length > 0)
            {
                if (_pending.TryGetValue(CompositeKey(lang, "mod:" + pkg, lookupKey), out slot)) return slot;
            }
            if (_pending.TryGetValue(CompositeKey(lang, "", lookupKey), out slot)) return slot;
            return null;
        }

        private void PutCacheUnlocked(RcleRuntimeCacheEntry entry)
        {
            string key = CompositeKey(entry.TargetLanguage, entry.Scope, entry.LookupKey);
            CacheSlot slot;
            if (!_cache.TryGetValue(key, out slot))
            {
                slot = new CacheSlot();
                _cache[key] = slot;
            }
            slot.Entry = entry;
            slot.Sequence = ++_nextCacheSequence;
            EvictIfNeededUnlocked();
        }

        private void EvictIfNeededUnlocked()
        {
            while (_cache.Count > _maxCacheEntries)
            {
                string oldestKey = null;
                long oldestSequence = long.MaxValue;
                foreach (KeyValuePair<string, CacheSlot> kv in _cache)
                {
                    if (kv.Value.Sequence < oldestSequence)
                    {
                        oldestSequence = kv.Value.Sequence;
                        oldestKey = kv.Key;
                    }
                }
                if (oldestKey == null) break;
                _cache.Remove(oldestKey);
            }
        }

        private void RemovePendingUnlocked(string key)
        {
            PendingSlot slot;
            if (!_pending.TryGetValue(key, out slot)) return;
            _pending.Remove(key);
            if (slot.Node != null)
            {
                _pendingOrder.Remove(slot.Node);
                slot.Node = null;
            }
        }

        private static RcleRuntimePendingItem ClonePending(RcleRuntimePendingItem item)
        {
            return new RcleRuntimePendingItem
            {
                LookupKey = item.LookupKey,
                Scope = item.Scope,
                SourceText = item.SourceText,
                TemplatedText = item.TemplatedText,
                NumberSlots = item.NumberSlots != null ? new List<string>(item.NumberSlots) : new List<string>(),
                TargetLanguage = item.TargetLanguage,
                ModPackageId = item.ModPackageId,
                IsKnownSource = item.IsKnownSource,
                Attempts = item.Attempts
            };
        }
    }
}
