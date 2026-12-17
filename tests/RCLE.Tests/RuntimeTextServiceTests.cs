using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Rcle.Core.Runtime;
using Rcle.Core.Storage;
using Xunit;

namespace Rcle.Tests
{
    /// <summary>Tests for the runtime text service (RcleRuntimeTextService): cache, queue, scopes, numbers, persistence.</summary>
    public class RuntimeTextServiceTests
    {
        private static RcleRuntimeTextService NewService(TestWorkspace ws, out RcleDataLayout layout, string lang = "zh-CN", int maxQueue = 5000, int maxCacheEntries = 50000)
        {
            layout = new RcleDataLayout(ws.DataRoot);
            return new RcleRuntimeTextService(layout, lang, maxQueue, maxCacheEntries);
        }

        private static RcleRuntimeCompletion Completion(RcleRuntimePendingItem item, string translation, bool valid = true, bool human = false)
        {
            return new RcleRuntimeCompletion
            {
                LookupKey = item.LookupKey,
                Scope = item.Scope,
                TargetLanguage = item.TargetLanguage,
                ModPackageId = item.ModPackageId,
                Translation = translation,
                Valid = valid,
                IsHuman = human
            };
        }

        // ------------------------------------------------------------------ filter + queue

        [Fact]
        public void Lookup_FiltersUnsafeText_CountsIgnored_AndKeepsOrdinaryUiText()
        {
            using (var ws = new TestWorkspace())
            {
                RcleDataLayout layout;
                var svc = NewService(ws, out layout);
                string[] unsafeTexts =
                {
                    null, "", "   ", "a", "85%", "123.4", "12 / 30", "FPS: 60", "TPS: 240", "21°C", "18.5 kg", "100 km/h",
                    "C:\\Users\\foo\\bar.xml", "D:/Games/RimWorld", "Config.xml", "*.xml", "https://example.com/x",
                    "{\"key\":\"value\"}", "neural_stack_id", "NeuralStack", "author.mod.name",
                    "550e8400-e29b-41d4-a716-446655440000", "name=Bob\nage=30", "NullReferenceException: boom",
                    "   at Foo.Bar()", "return value;", "<color=red></color>", "[PAWN_nameDef]"
                };
                foreach (string text in unsafeTexts)
                {
                    RcleRuntimeLookupResult r = svc.Lookup(text);
                    Assert.Equal("ignored", r.Decision);
                    Assert.Null(r.Translation);
                    Assert.False(string.IsNullOrWhiteSpace(r.Reason), "ignored result needs a reason: " + (text ?? "<null>"));
                    Assert.NotEqual("ok", r.Reason);
                    Assert.NotNull(r.LookupKey);
                    Assert.Equal("", r.Scope);
                }

                RcleRuntimeServiceStats stats = svc.GetStats();
                Assert.Equal(unsafeTexts.Length, stats.IgnoredCount);
                Assert.Equal(0, stats.PendingCount);
                Assert.Equal(0, stats.EnqueuedCount);
                Assert.Equal(0, stats.CachedEntries);
                Assert.Equal(0, stats.CacheHits);

                // Normal UI text is enqueued and exposes the templated key.
                RcleRuntimeLookupResult ok = svc.Lookup("Neural Stack");
                Assert.Equal("enqueued", ok.Decision);
                Assert.Null(ok.Translation);
                Assert.Equal("Neural Stack", ok.LookupKey);
                Assert.Equal("", ok.Scope);
                Assert.Equal(1, svc.GetStats().PendingCount);
                Assert.Equal(1, svc.GetStats().EnqueuedCount);
            }
        }

        [Fact]
        public void Lookup_EnqueuesOnce_TakePendingBatch_MarksInFlight_AndDoesNotReturnAgain()
        {
            using (var ws = new TestWorkspace())
            {
                RcleDataLayout layout;
                var svc = NewService(ws, out layout);

                RcleRuntimeLookupResult r1 = svc.Lookup("Neural Stack");
                Assert.Equal("enqueued", r1.Decision);
                Assert.Null(r1.Translation);

                RcleRuntimeLookupResult r2 = svc.Lookup("  Neural   Stack ");
                Assert.Equal("enqueued", r2.Decision);
                Assert.Equal("alreadyPending", r2.Reason);
                Assert.Equal("Neural Stack", r2.LookupKey);

                RcleRuntimeServiceStats stats = svc.GetStats();
                Assert.Equal(1, stats.EnqueuedCount);
                Assert.Equal(1, stats.PendingCount);
                Assert.Equal(0, stats.InFlightCount);
                Assert.Equal(0, stats.CompletedCount);

                IList<RcleRuntimePendingItem> batch = svc.TakePendingBatch(10);
                Assert.Single(batch);
                RcleRuntimePendingItem item = batch[0];
                Assert.Equal("Neural Stack", item.LookupKey);
                Assert.Equal("Neural Stack", item.TemplatedText);
                Assert.Equal("Neural Stack", item.SourceText);
                Assert.Equal("", item.Scope);
                Assert.False(item.IsKnownSource);
                Assert.Equal("", item.ModPackageId);
                Assert.Equal("zh-CN", item.TargetLanguage);
                Assert.Equal(0, item.Attempts);
                Assert.NotNull(item.NumberSlots);
                Assert.Empty(item.NumberSlots);

                // While in flight the same text still answers "enqueued" but is not duplicated.
                RcleRuntimeLookupResult r3 = svc.Lookup("Neural Stack");
                Assert.Equal("enqueued", r3.Decision);
                Assert.Equal("alreadyPending", r3.Reason);
                Assert.Empty(svc.TakePendingBatch(10));

                stats = svc.GetStats();
                Assert.Equal(1, stats.PendingCount);
                Assert.Equal(1, stats.InFlightCount);
                Assert.Equal(1, stats.EnqueuedCount);
                Assert.Equal(0, stats.CompletedCount);
                Assert.Equal(0, stats.FailedCount);
            }
        }

        [Fact]
        public void TakePendingBatch_IsFifo_HonoursMaxCount_AndLanguageFilter()
        {
            using (var ws = new TestWorkspace())
            {
                RcleDataLayout layout;
                var svc = NewService(ws, out layout);
                svc.Lookup("First text");
                svc.Lookup("Second text");
                svc.Lookup("Third text");

                IList<RcleRuntimePendingItem> firstTwo = svc.TakePendingBatch(2);
                Assert.Equal(new[] { "First text", "Second text" }, firstTwo.Select(i => i.LookupKey).ToArray());
                Assert.Equal(2, svc.GetStats().InFlightCount);
                Assert.Equal(3, svc.GetStats().PendingCount);

                IList<RcleRuntimePendingItem> rest = svc.TakePendingBatch(10);
                Assert.Single(rest);
                Assert.Equal("Third text", rest[0].LookupKey);
                Assert.Equal(3, svc.GetStats().InFlightCount);
                Assert.Empty(svc.TakePendingBatch(10));
                Assert.Empty(svc.TakePendingBatch(0));

                // Language filter: default language is zh-CN, a zh-TW filter sees nothing.
                Assert.Empty(svc.TakePendingBatch(10, "zh-TW"));
                svc.Release(firstTwo, true);
                Assert.Empty(svc.TakePendingBatch(10, "zh-TW"));
                IList<RcleRuntimePendingItem> cn = svc.TakePendingBatch(10, "zh-CN");
                Assert.Equal(new[] { "First text", "Second text" }, cn.Select(i => i.LookupKey).ToArray());
                Assert.All(cn, i => Assert.Equal(1, i.Attempts));
            }
        }

        // ------------------------------------------------------------------ complete / release

        [Fact]
        public void Complete_ValidResult_WritesCache_AndNextLookupHits()
        {
            using (var ws = new TestWorkspace())
            {
                RcleDataLayout layout;
                var svc = NewService(ws, out layout);
                svc.Lookup("Neural Stack");
                RcleRuntimePendingItem item = svc.TakePendingBatch(10).Single();

                svc.Complete(new[] { Completion(item, "神经栈") });

                RcleRuntimeServiceStats stats = svc.GetStats();
                Assert.Equal(1, stats.CompletedCount);
                Assert.Equal(0, stats.FailedCount);
                Assert.Equal(0, stats.PendingCount);
                Assert.Equal(0, stats.InFlightCount);
                Assert.Equal(1, stats.CachedEntries);
                Assert.Equal(1, stats.EnqueuedCount);
                Assert.Equal(0, stats.CacheHits);

                RcleRuntimeLookupResult hit = svc.Lookup("Neural Stack");
                Assert.Equal("cacheHit", hit.Decision);
                Assert.Equal("神经栈", hit.Translation);
                Assert.Equal("Neural Stack", hit.LookupKey);
                Assert.Equal("", hit.Scope);
                RcleRuntimeLookupResult hit2 = svc.Lookup("Neural Stack");
                Assert.Equal("cacheHit", hit2.Decision);
                Assert.Equal("神经栈", hit2.Translation);

                stats = svc.GetStats();
                Assert.Equal(2, stats.CacheHits);
                Assert.Equal(0, stats.PendingCount);
                Assert.Equal(1, stats.EnqueuedCount);
                Assert.Equal(1, stats.CachedEntries);
            }
        }

        [Fact]
        public void Complete_InvalidOrOrphan_FailAndKeepItemRetryable()
        {
            using (var ws = new TestWorkspace())
            {
                RcleDataLayout layout;
                var svc = NewService(ws, out layout);
                svc.Lookup("Broken source text");
                RcleRuntimePendingItem item = svc.TakePendingBatch(10).Single();

                svc.Complete(new[] { Completion(item, "坏译文", false) });
                RcleRuntimeServiceStats stats = svc.GetStats();
                Assert.Equal(1, stats.FailedCount);
                Assert.Equal(0, stats.CompletedCount);
                Assert.Equal(0, stats.CachedEntries);
                Assert.Equal(1, stats.PendingCount);
                Assert.Equal(0, stats.InFlightCount);

                RcleRuntimeLookupResult again = svc.Lookup("Broken source text");
                Assert.Equal("enqueued", again.Decision);
                Assert.Equal("alreadyPending", again.Reason);

                RcleRuntimePendingItem retry = svc.TakePendingBatch(10).Single();
                Assert.Equal(1, retry.Attempts);
                svc.Complete(new[] { Completion(retry, "修好的译文") });
                RcleRuntimeLookupResult fixedHit = svc.Lookup("Broken source text");
                Assert.Equal("cacheHit", fixedHit.Decision);
                Assert.Equal("修好的译文", fixedHit.Translation);
                Assert.Equal(1, svc.GetStats().CompletedCount);

                // A completion that matches no pending item is a failure, not a cache write.
                svc.Complete(new[]
                {
                    new RcleRuntimeCompletion { LookupKey = "nope {num0}", Scope = "", TargetLanguage = "zh-CN", Translation = "x", Valid = true },
                    null
                });
                Assert.Equal(2, svc.GetStats().FailedCount);
                Assert.Equal(1, svc.GetStats().CachedEntries);

                // Valid=true with a blank translation is also rejected.
                svc.Lookup("Empty result text");
                RcleRuntimePendingItem empty = svc.TakePendingBatch(10).Single();
                svc.Complete(new[] { Completion(empty, "   ", true) });
                stats = svc.GetStats();
                Assert.Equal(3, stats.FailedCount);
                Assert.Equal(1, stats.CachedEntries);
                Assert.Equal(1, stats.PendingCount);
                Assert.Equal(0, stats.InFlightCount);

                // A completion for the wrong language does not match the pending item.
                RcleRuntimeCompletion wrongLang = Completion(empty, "语言不符");
                wrongLang.TargetLanguage = "zh-TW";
                svc.Complete(new[] { wrongLang });
                Assert.Equal(4, svc.GetStats().FailedCount);
                Assert.Equal(1, svc.GetStats().PendingCount);

                // Completing with an empty TargetLanguage falls back to the service language.
                RcleRuntimeCompletion defaultLang = Completion(empty, "空语言回退");
                defaultLang.TargetLanguage = null;
                svc.Complete(new[] { defaultLang });
                Assert.Equal(2, svc.GetStats().CompletedCount); // first: "Broken source text" retry, second: this one
                Assert.Equal("空语言回退", svc.Lookup("Empty result text").Translation);
            }
        }

        [Fact]
        public void Release_KeepsItemRetryable_IncrementsAttempts_OrDropsIt()
        {
            using (var ws = new TestWorkspace())
            {
                RcleDataLayout layout;
                var svc = NewService(ws, out layout);
                svc.Lookup("Retry me");
                IList<RcleRuntimePendingItem> taken = svc.TakePendingBatch(10);
                Assert.Single(taken);
                Assert.Equal(1, svc.GetStats().InFlightCount);

                svc.Release(taken, true);
                RcleRuntimeServiceStats s1 = svc.GetStats();
                Assert.Equal(0, s1.InFlightCount);
                Assert.Equal(1, s1.PendingCount);
                Assert.Equal(0, s1.FailedCount);
                Assert.Equal(0, s1.CompletedCount);
                Assert.Equal(0, s1.CachedEntries);

                IList<RcleRuntimePendingItem> retried = svc.TakePendingBatch(10);
                Assert.Single(retried);
                Assert.Equal(1, retried[0].Attempts);
                Assert.Equal("enqueued", svc.Lookup("Retry me").Decision); // dedupe while in flight

                svc.Release(retried, false); // drop, do not retry
                Assert.Equal(0, svc.GetStats().PendingCount);
                Assert.Equal(0, svc.GetStats().InFlightCount);
                Assert.Empty(svc.TakePendingBatch(10));

                // A new lookup enqueues a fresh item (Attempts reset); releasing it twice only counts once.
                svc.Lookup("Retry me");
                Assert.Equal(2, svc.GetStats().EnqueuedCount);
                IList<RcleRuntimePendingItem> again = svc.TakePendingBatch(10);
                Assert.Single(again);
                Assert.Equal(0, again[0].Attempts);
                svc.Release(again, true);
                svc.Release(again, true);
                IList<RcleRuntimePendingItem> again2 = svc.TakePendingBatch(10);
                Assert.Single(again2);
                Assert.Equal(1, again2[0].Attempts);

                // Releasing an unknown item is a harmless no-op; the retaken item stays outstanding.
                svc.Release(new[] { new RcleRuntimePendingItem { LookupKey = "not pending", Scope = "", TargetLanguage = "zh-CN" } }, true);
                svc.Release(null, true);
                Assert.Equal(1, svc.GetStats().PendingCount);
                Assert.Equal(1, svc.GetStats().InFlightCount);
                Assert.Equal(0, svc.GetStats().FailedCount);
            }
        }

        // ------------------------------------------------------------------ numbers

        [Fact]
        public void NumericText_SharesOneTemplatedCacheEntry_AndRestoresEachCallsNumbers()
        {
            using (var ws = new TestWorkspace())
            {
                RcleDataLayout layout;
                var svc = NewService(ws, out layout);

                RcleRuntimeLookupResult first = svc.Lookup("Health: 85%");
                Assert.Equal("enqueued", first.Decision);
                Assert.Equal("Health: {num0}%", first.LookupKey);

                RcleRuntimeLookupResult second = svc.Lookup("Health: 40%");
                Assert.Equal("enqueued", second.Decision);
                Assert.Equal("Health: {num0}%", second.LookupKey);
                Assert.Equal("alreadyPending", second.Reason);
                Assert.Equal(1, svc.GetStats().PendingCount);
                Assert.Equal(1, svc.GetStats().EnqueuedCount);

                RcleRuntimePendingItem item = svc.TakePendingBatch(10).Single();
                Assert.Equal("Health: {num0}%", item.LookupKey);
                Assert.Equal("Health: {num0}%", item.TemplatedText);
                Assert.Equal("Health: 85%", item.SourceText);
                Assert.Equal(new[] { "85" }, item.NumberSlots);
                Assert.Equal("", item.Scope);

                svc.Complete(new[] { Completion(item, "健康：{num0}%") });

                var cases = new Dictionary<string, string>
                {
                    { "Health: 85%", "健康：85%" },
                    { "Health: 40%", "健康：40%" },
                    { "Health: 100%", "健康：100%" }
                };
                foreach (KeyValuePair<string, string> pair in cases)
                {
                    RcleRuntimeLookupResult hit = svc.Lookup(pair.Key);
                    Assert.Equal("cacheHit", hit.Decision);
                    Assert.Equal(pair.Value, hit.Translation);
                }
                RcleRuntimeServiceStats stats = svc.GetStats();
                Assert.Equal(3, stats.CacheHits);
                Assert.Equal(0, stats.PendingCount);
                Assert.Equal(1, stats.CachedEntries);

                // Original {0} placeholder is never templated; other numeric runs still are.
                svc.Lookup("Pawn {0} died at 21:30");
                RcleRuntimePendingItem pawnItem = svc.TakePendingBatch(10).Single();
                Assert.Equal("Pawn {0} died at {num0}:{num1}", pawnItem.LookupKey);
                Assert.Equal(new[] { "21", "30" }, pawnItem.NumberSlots);
                svc.Complete(new[] { Completion(pawnItem, "殖民者 {0} 于 {num0}:{num1} 死亡") });

                // Same protected token ({0}) + different numbers reuse the template; {0} itself is never replaced.
                RcleRuntimeLookupResult pawnHit = svc.Lookup("Pawn {0} died at 08:05");
                Assert.Equal("cacheHit", pawnHit.Decision);
                Assert.Equal("殖民者 {0} 于 08:05 死亡", pawnHit.Translation);
            }
        }

        // ------------------------------------------------------------------ scopes

        [Fact]
        public void Scopes_IsolateMods_AllowNeutralFallback_AndUnknownStaysNeutral()
        {
            using (var ws = new TestWorkspace())
            {
                RcleDataLayout layout;
                var svc = NewService(ws, out layout);

                Assert.True(svc.AddOrUpdateCache("Shared line", "甲模译文", "zh-CN", "modA"));
                RcleRuntimeLookupResult hitA = svc.Lookup("Shared line", "modA");
                Assert.Equal("cacheHit", hitA.Decision);
                Assert.Equal("甲模译文", hitA.Translation);
                Assert.Equal("mod:modA", hitA.Scope);

                // modB must not hit modA's cache.
                RcleRuntimeLookupResult missB = svc.Lookup("Shared line", "modB");
                Assert.Equal("enqueued", missB.Decision);
                Assert.Null(missB.Translation);
                Assert.Equal("mod:modB", missB.Scope);

                // Unknown source is neutral and must not hit modA's cache either.
                RcleRuntimeLookupResult missNeutral = svc.Lookup("Shared line");
                Assert.Equal("enqueued", missNeutral.Decision);
                Assert.Equal("", missNeutral.Scope);
                Assert.Equal(2, svc.GetStats().PendingCount);

                IList<RcleRuntimePendingItem> batch = svc.TakePendingBatch(10);
                Assert.Equal(2, batch.Count);
                Assert.Equal(new[] { "mod:modB", "" }, batch.Select(i => i.Scope).ToArray()); // FIFO order
                Assert.All(batch, i => Assert.Equal("Shared line", i.LookupKey));
                Assert.Equal("modB", batch[0].ModPackageId);
                Assert.True(batch[0].IsKnownSource);
                Assert.False(batch[1].IsKnownSource);
                Assert.Equal("", batch[1].ModPackageId);

                // Completion applies to the pending scope, never to another mod.
                svc.Complete(new[] { Completion(batch[0], "乙模译文") });
                RcleRuntimeLookupResult hitB = svc.Lookup("Shared line", "modB");
                Assert.Equal("cacheHit", hitB.Decision);
                Assert.Equal("乙模译文", hitB.Translation);
                RcleRuntimeLookupResult stillA = svc.Lookup("Shared line", "modA");
                Assert.Equal("cacheHit", stillA.Decision);
                Assert.Equal("甲模译文", stillA.Translation);

                // The neutral item is still in flight from the batch; duplicate lookup is still deduplicated.
                RcleRuntimeLookupResult neutralAgain = svc.Lookup("Shared line");
                Assert.Equal("enqueued", neutralAgain.Decision);
                Assert.Equal("alreadyPending", neutralAgain.Reason);
                Assert.Equal("", batch[1].Scope);
                svc.Complete(new[] { Completion(batch[1], "中性译文") });

                RcleRuntimeLookupResult neutralHit = svc.Lookup("Shared line");
                Assert.Equal("cacheHit", neutralHit.Decision);
                Assert.Equal("中性译文", neutralHit.Translation);
                // Scoped values still win over neutral for their own mod.
                Assert.Equal("甲模译文", svc.Lookup("Shared line", "modA").Translation);
                Assert.Equal("乙模译文", svc.Lookup("Shared line", "modB").Translation);

                // Known scope may fall back to a neutral cache entry; scope stays the requested one.
                Assert.True(svc.AddOrUpdateCache("Neutral line", "中性通用译文"));
                RcleRuntimeLookupResult fallback = svc.Lookup("Neutral line", "modA");
                Assert.Equal("cacheHit", fallback.Decision);
                Assert.Equal("中性通用译文", fallback.Translation);
                Assert.Equal("mod:modA", fallback.Scope);
                Assert.Equal("cacheHit", svc.Lookup("Neutral line", "modB").Decision);

                // Unknown source only checks neutral: a mod-scoped entry is invisible without a hint.
                Assert.True(svc.AddOrUpdateCache("ModA only line", "仅甲模", "zh-CN", "modA"));
                Assert.Equal("enqueued", svc.Lookup("ModA only line").Decision);
                Assert.Equal("enqueued", svc.Lookup("ModA only line", "modB").Decision);
                Assert.Equal("cacheHit", svc.Lookup("ModA only line", "modA").Decision);
                Assert.Equal("仅甲模", svc.Lookup("ModA only line", "modA").Translation);

                // A scoped pending item can be completed with a blank Scope + matching ModPackageId.
                svc.Lookup("Scoped completion line", "modA");
                RcleRuntimePendingItem scopedItem = svc.TakePendingBatch(10).Single(i => i.Scope == "mod:modA");
                var byPackageId = new RcleRuntimeCompletion
                {
                    LookupKey = scopedItem.LookupKey,
                    Scope = null,
                    ModPackageId = "modA",
                    TargetLanguage = scopedItem.TargetLanguage,
                    Translation = "范围完成译文",
                    Valid = true
                };
                svc.Complete(new[] { byPackageId });
                RcleRuntimeLookupResult scopedHit = svc.Lookup("Scoped completion line", "modA");
                Assert.Equal("cacheHit", scopedHit.Decision);
                Assert.Equal("范围完成译文", scopedHit.Translation);
                Assert.Equal("enqueued", svc.Lookup("Scoped completion line", "modB").Decision);
                Assert.Equal("enqueued", svc.Lookup("Scoped completion line").Decision);
            }
        }

        [Fact]
        public void HumanCache_WinsOverManualOverwrite_AndOverAiCompletion()
        {
            using (var ws = new TestWorkspace())
            {
                RcleDataLayout layout;
                var svc = NewService(ws, out layout);
                Assert.True(svc.AddOrUpdateCache("Order", "订单", human: true));
                string t;
                Assert.True(svc.TryGetCached("Order", null, out t));
                Assert.Equal("订单", t);
                RcleRuntimeLookupResult hit = svc.Lookup("Order");
                Assert.Equal("cacheHit", hit.Decision);
                Assert.Equal("订单", hit.Translation);

                // A non-human write cannot replace a human value; a human write can.
                Assert.False(svc.AddOrUpdateCache("Order", "命令", human: false));
                Assert.True(svc.TryGetCached("Order", null, out t));
                Assert.Equal("订单", t);
                Assert.True(svc.AddOrUpdateCache("Order", "命令", human: true));
                Assert.True(svc.TryGetCached("Order", null, out t));
                Assert.Equal("命令", t);
                Assert.Equal("命令", svc.Lookup("Order").Translation);

                // AI completion never overwrites a human-owned cache entry that appeared while in flight.
                svc.Lookup("Manual override text");
                RcleRuntimePendingItem item = svc.TakePendingBatch(10).Single();
                Assert.True(svc.AddOrUpdateCache("Manual override text", "人工最终译文", human: true));
                svc.Complete(new[] { Completion(item, "AI 译文") });
                RcleRuntimeLookupResult humanHit = svc.Lookup("Manual override text");
                Assert.Equal("cacheHit", humanHit.Decision);
                Assert.Equal("人工最终译文", humanHit.Translation);
                RcleRuntimeServiceStats stats = svc.GetStats();
                Assert.Equal(1, stats.CompletedCount);
                Assert.Equal(0, stats.FailedCount);
                Assert.Equal(0, stats.PendingCount);

                // A non-human cached value (even from a manual write) can still be refreshed by AI.
                svc.Lookup("Ai override text");
                RcleRuntimePendingItem item2 = svc.TakePendingBatch(10).Single();
                Assert.True(svc.AddOrUpdateCache("Ai override text", "人工初稿", human: false));
                svc.Complete(new[] { Completion(item2, "AI 定稿") });
                Assert.Equal("AI 定稿", svc.Lookup("Ai override text").Translation);
            }
        }

        // ------------------------------------------------------------------ manual cache / persistence

        [Fact]
        public void AddOrUpdateCache_AndTryGetCached_AreSideEffectFree_ExceptWhenWriting()
        {
            using (var ws = new TestWorkspace())
            {
                RcleDataLayout layout;
                var svc = NewService(ws, out layout);
                string t;
                Assert.False(svc.AddOrUpdateCache(null, "x"));
                Assert.False(svc.AddOrUpdateCache("x", "   "));
                Assert.False(svc.AddOrUpdateCache("", "x"));
                Assert.False(svc.TryGetCached("Not cached text", null, out t));
                Assert.Null(t);

                RcleRuntimeServiceStats stats = svc.GetStats();
                Assert.Equal(0, stats.CacheHits);
                Assert.Equal(0, stats.PendingCount);
                Assert.Equal(0, stats.EnqueuedCount);
                Assert.Equal(0, stats.IgnoredCount);
                Assert.Equal(0, stats.CachedEntries);

                string manual = "Manual text";
                string manualTranslation = "手动译文";
                Assert.True(svc.AddOrUpdateCache(manual, manualTranslation));
                Assert.True(svc.TryGetCached("Manual text", null, out t));
                Assert.Equal("手动译文", t);
                Assert.True(svc.TryGetCached("  Manual   text ", null, out t));
                Assert.Equal("手动译文", t);
                Assert.Equal(1, svc.GetStats().CachedEntries);
                Assert.Equal(0, svc.GetStats().PendingCount);
                Assert.Equal(0, svc.GetStats().CacheHits); // TryGetCached never counts as a Lookup hit

                RcleRuntimeLookupResult hit = svc.Lookup("Manual text");
                Assert.Equal("cacheHit", hit.Decision);
                Assert.Equal("手动译文", hit.Translation);
                Assert.Equal(1, svc.GetStats().CacheHits);
                Assert.Equal(0, svc.GetStats().PendingCount);

                // Numeric manual entries use the same template key; pass {numN} for dynamic reuse.
                Assert.True(svc.AddOrUpdateCache("Health: 85%", "生命值：{num0}%", human: true));
                RcleRuntimeLookupResult h = svc.Lookup("Health: 65%");
                Assert.Equal("cacheHit", h.Decision);
                Assert.Equal("生命值：65%", h.Translation);

                // Filtered text is never served from the cache either.
                Assert.False(svc.TryGetCached("85%", null, out t));
                Assert.Equal("ignored", svc.Lookup("85%").Decision);
            }
        }

        [Fact]
        public void SaveLoad_RoundTripsCache_HumanFlag_Scopes_AndStats()
        {
            using (var ws = new TestWorkspace())
            {
                RcleDataLayout layout;
                var svc = NewService(ws, out layout);
                svc.Lookup("Hello world");
                RcleRuntimePendingItem item = svc.TakePendingBatch(10).Single();
                svc.Complete(new[] { Completion(item, "你好世界") });
                Assert.True(svc.AddOrUpdateCache("Manual text", "手动译文", human: true));
                Assert.True(svc.AddOrUpdateCache("Scoped text", "范围译文", "zh-CN", "modA", false));

                string cachePath = layout.RuntimeCachePath("zh-CN");
                Assert.True(cachePath.EndsWith("runtime_cache_zh-cn.json", StringComparison.OrdinalIgnoreCase), cachePath);
                Assert.False(File.Exists(cachePath)); // Lookup/Complete/AddOrUpdateCache never do IO

                Assert.Equal(3, svc.GetStats().CachedEntries);
                svc.Save();
                Assert.True(File.Exists(cachePath));
                Assert.Null(svc.LastSaveError);

                JObject jo = JObject.Parse(File.ReadAllText(cachePath, Encoding.UTF8));
                Assert.Equal("zh-CN", (string)jo["targetLanguage"]);
                JArray entries = (JArray)jo["entries"];
                Assert.Equal(3, entries.Count);

                JObject first = entries.Children<JObject>().Single(e => (string)e["lookupKey"] == "Hello world");
                Assert.Equal("你好世界", (string)first["translation"]);
                Assert.Equal("", (string)first["scope"]);
                Assert.Equal("zh-CN", (string)first["targetLanguage"]);
                Assert.Equal("Hello world", (string)first["sourceText"]);
                Assert.False((bool)first["human"]);
                Assert.False(string.IsNullOrEmpty((string)first["updatedAtUtc"]));
                JObject manualEntry = entries.Children<JObject>().Single(e => (string)e["lookupKey"] == "Manual text");
                Assert.True((bool)manualEntry["human"]);
                JObject scopedEntry = entries.Children<JObject>().Single(e => (string)e["lookupKey"] == "Scoped text");
                Assert.Equal("mod:modA", (string)scopedEntry["scope"]);
                Assert.Equal("modA", (string)scopedEntry["modPackageId"]);

                // New instance: constructor auto-loads; counters start at zero, CachedEntries matches entries.
                var reloaded = new RcleRuntimeTextService(layout);
                Assert.Empty(reloaded.LoadWarnings);
                RcleRuntimeServiceStats loadedStats = reloaded.GetStats();
                Assert.Equal(3, loadedStats.CachedEntries);
                Assert.Equal(0, loadedStats.CacheHits);
                Assert.Equal(0, loadedStats.EnqueuedCount);
                Assert.Equal(0, loadedStats.PendingCount);
                Assert.Equal(0, loadedStats.CompletedCount);
                Assert.Equal(0, loadedStats.FailedCount);
                Assert.Equal(0, loadedStats.IgnoredCount);

                string t;
                Assert.True(reloaded.TryGetCached("Hello world", null, out t));
                Assert.Equal("你好世界", t);
                Assert.True(reloaded.TryGetCached("Scoped text", "modA", out t));
                Assert.Equal("范围译文", t);
                Assert.False(reloaded.TryGetCached("Scoped text", "modB", out t));
                Assert.False(reloaded.TryGetCached("Scoped text", null, out t));

                // Human flag survives the round trip: non-human update refused, non-human entries updatable.
                Assert.False(reloaded.AddOrUpdateCache("Manual text", "AI 覆盖", human: false));
                Assert.True(reloaded.AddOrUpdateCache("Hello world", "新的 AI 译文", human: false));
                RcleRuntimeLookupResult hit = reloaded.Lookup("Hello world");
                Assert.Equal("cacheHit", hit.Decision);
                Assert.Equal("新的 AI 译文", hit.Translation);
                RcleRuntimeServiceStats after = reloaded.GetStats();
                Assert.Equal(1, after.CacheHits);
                Assert.Equal(3, after.CachedEntries);
                Assert.Equal(0, after.PendingCount);

                // A second Load is idempotent: cache count stays equal to the persisted entry count.
                reloaded.Load();
                Assert.Equal(3, reloaded.GetStats().CachedEntries);
            }
        }

        [Fact]
        public void Load_BrokenOrTruncatedJson_DoesNotThrow_AndKeepsWorkingWithoutCache()
        {
            using (var ws = new TestWorkspace())
            {
                var layout = new RcleDataLayout(ws.DataRoot);
                Directory.CreateDirectory(layout.RuntimeDir);
                string cachePath = layout.RuntimeCachePath("zh-CN");
                File.WriteAllText(cachePath, "{ this is not json", Encoding.UTF8);

                var svc = new RcleRuntimeTextService(layout); // constructor Load must not throw
                Assert.NotEmpty(svc.LoadWarnings);
                Assert.Equal(0, svc.GetStats().CachedEntries);

                RcleRuntimeLookupResult r = svc.Lookup("Some safe text");
                Assert.Equal("enqueued", r.Decision);

                // A JSON array (wrong shape) also fails gracefully; the in-memory cache is left untouched.
                File.WriteAllText(cachePath, "[1,2,3]", Encoding.UTF8);
                svc.Load();
                Assert.NotEmpty(svc.LoadWarnings);
                Assert.Equal(0, svc.GetStats().CachedEntries);

                // Saving afterwards writes a valid document that loads cleanly.
                svc.Save();
                Assert.Null(svc.LastSaveError);
                var reloaded = new RcleRuntimeTextService(layout);
                Assert.Empty(reloaded.LoadWarnings);
                Assert.Equal(0, reloaded.GetStats().CachedEntries);
            }
        }

        [Fact]
        public void Service_WithoutLayout_IsMemoryOnly_AndSaveLoadAreNoOps()
        {
            var svc = new RcleRuntimeTextService(null);
            Assert.False(svc.HasPersistence);
            Assert.Equal("zh-CN", svc.DefaultTargetLanguage);
            Assert.True(svc.AddOrUpdateCache("Memory text", "内存译文", human: true));
            RcleRuntimeLookupResult hit = svc.Lookup("Memory text");
            Assert.Equal("cacheHit", hit.Decision);
            Assert.Equal("内存译文", hit.Translation);
            svc.Save();
            svc.Load();
            Assert.Null(svc.LastSaveError);
            Assert.Empty(svc.LoadWarnings);
            Assert.Equal("内存译文", svc.Lookup("Memory text").Translation);
            Assert.Equal(1, svc.GetStats().CachedEntries);
        }

        // ------------------------------------------------------------------ bounds / concurrency

        [Fact]
        public void MaxQueue_BoundsPending_DedupesStillAnswerEnqueued_AndQueueFullIsIgnored()
        {
            using (var ws = new TestWorkspace())
            {
                RcleDataLayout layout;
                var svc = NewService(ws, out layout, "zh-CN", 2);
                Assert.Equal("enqueued", svc.Lookup("Alpha text").Decision);
                Assert.Equal("enqueued", svc.Lookup("Beta text").Decision);

                RcleRuntimeLookupResult full = svc.Lookup("Gamma text");
                Assert.Equal("ignored", full.Decision);
                Assert.Equal("queueFull", full.Reason);
                Assert.Null(full.Translation);
                Assert.Equal(2, svc.GetStats().PendingCount);
                Assert.Equal(1, svc.GetStats().IgnoredCount);
                Assert.Equal(2, svc.GetStats().EnqueuedCount);

                // Already-pending dedupe still answers enqueued even when the queue is full.
                RcleRuntimeLookupResult dedupe = svc.Lookup("Alpha text");
                Assert.Equal("enqueued", dedupe.Decision);
                Assert.Equal("alreadyPending", dedupe.Reason);
                Assert.Equal(2, svc.GetStats().PendingCount);

                // Freeing a slot lets a new item in.
                IList<RcleRuntimePendingItem> batch = svc.TakePendingBatch(1);
                svc.Complete(new[] { Completion(batch[0], "甲文本译文") });
                Assert.Equal("enqueued", svc.Lookup("Gamma text").Decision);
                Assert.Equal(2, svc.GetStats().PendingCount);
            }
        }

        [Fact]
        public void MaxCacheEntries_EvictsOldestUpdated_NotOldestInserted()
        {
            var svc = new RcleRuntimeTextService(null, "zh-CN", 100, 2);
            string t;
            Assert.True(svc.AddOrUpdateCache("First text", "一"));
            Assert.True(svc.AddOrUpdateCache("Second text", "二"));
            Assert.Equal(2, svc.GetStats().CachedEntries);
            Assert.True(svc.AddOrUpdateCache("Third text", "三"));
            Assert.Equal(2, svc.GetStats().CachedEntries);
            Assert.False(svc.TryGetCached("First text", null, out t));
            Assert.True(svc.TryGetCached("Second text", null, out t));
            Assert.Equal("二", t);
            Assert.True(svc.TryGetCached("Third text", null, out t));
            Assert.Equal("三", t);

            // Updating "Second text" refreshes its recency, so adding Fourth evicts Third (the oldest update).
            Assert.True(svc.AddOrUpdateCache("Second text", "二改"));
            Assert.True(svc.AddOrUpdateCache("Fourth text", "四"));
            Assert.Equal(2, svc.GetStats().CachedEntries);
            Assert.False(svc.TryGetCached("Third text", null, out t));
            Assert.True(svc.TryGetCached("Second text", null, out t));
            Assert.Equal("二改", t);
            Assert.True(svc.TryGetCached("Fourth text", null, out t));
            Assert.Equal("四", t);
        }

        [Fact]
        public void ConcurrentLookups_EnqueueEachKeyOnlyOnce()
        {
            var svc = new RcleRuntimeTextService(null);
            var decisions = new ConcurrentBag<string>();
            Parallel.For(0, 300, i =>
            {
                RcleRuntimeLookupResult r = svc.Lookup(i % 2 == 0 ? "Concurrent alpha text" : "Concurrent beta text");
                decisions.Add(r.Decision);
            });
            Assert.Equal(300, decisions.Count);
            Assert.All(decisions, d => Assert.Equal("enqueued", d));
            RcleRuntimeServiceStats stats = svc.GetStats();
            Assert.Equal(2, stats.EnqueuedCount);
            Assert.Equal(2, stats.PendingCount);
            Assert.Equal(0, stats.IgnoredCount);

            IList<RcleRuntimePendingItem> batch = svc.TakePendingBatch(10);
            Assert.Equal(2, batch.Count);
            Assert.Equal(new[] { "Concurrent alpha text", "Concurrent beta text" }, batch.Select(i => i.LookupKey).OrderBy(s => s, StringComparer.Ordinal).ToArray());

            // Concurrent lookups while items are in flight still answer enqueued without duplicates.
            Parallel.For(0, 100, i =>
            {
                RcleRuntimeLookupResult r = svc.Lookup(i % 2 == 0 ? "Concurrent alpha text" : "Concurrent beta text");
                Assert.Equal("enqueued", r.Decision);
            });
            Assert.Equal(2, svc.GetStats().PendingCount);

            var completions = batch.Select(i => Completion(i, i.LookupKey + " 译文")).ToList();
            Parallel.ForEach(completions, c => svc.Complete(new[] { c }));
            stats = svc.GetStats();
            Assert.Equal(2, stats.CompletedCount);
            Assert.Equal(0, stats.FailedCount);
            Assert.Equal(0, stats.PendingCount);
            Assert.Equal(2, stats.CachedEntries);
            Assert.Equal("Concurrent alpha text 译文", svc.Lookup("Concurrent alpha text").Translation);
            Assert.Equal("Concurrent beta text 译文", svc.Lookup("Concurrent beta text").Translation);
        }

        [Fact]
        public async Task Lookup_ReturnsImmediately_WhileBackgroundWorkerIsStillBlocked()
        {
            using (var ws = new TestWorkspace())
            {
                var layout = new RcleDataLayout(ws.DataRoot);
                var svc = new RcleRuntimeTextService(layout);
                var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                Task worker = Task.Run(async () =>
                {
                    IList<RcleRuntimePendingItem> batch = new List<RcleRuntimePendingItem>();
                    for (int i = 0; i < 500; i++)
                    {
                        batch = svc.TakePendingBatch(10);
                        if (batch.Count > 0) break;
                        await Task.Delay(5).ConfigureAwait(false);
                    }
                    await gate.Task.ConfigureAwait(false); // simulate a slow API that the UI thread must not wait for
                    var completions = new List<RcleRuntimeCompletion>();
                    foreach (RcleRuntimePendingItem item in batch) completions.Add(Completion(item, "后台译文"));
                    svc.Complete(completions);
                    svc.Save();
                });

                var watch = System.Diagnostics.Stopwatch.StartNew();
                RcleRuntimeLookupResult first = svc.Lookup("Background work text");
                watch.Stop();
                Assert.Equal("enqueued", first.Decision);
                Assert.Null(first.Translation);
                Assert.True(watch.ElapsedMilliseconds < 2000, "Lookup took " + watch.ElapsedMilliseconds + "ms; it must never wait for the worker");

                RcleRuntimeLookupResult second = svc.Lookup("Background work text");
                Assert.Equal("enqueued", second.Decision);
                Assert.Equal("alreadyPending", second.Reason);
                Assert.False(worker.IsCompleted); // worker is still waiting on the gate
                Assert.Equal("enqueued", svc.Lookup("Background work text").Decision);

                gate.SetResult(true);
                Task finished = await Task.WhenAny(worker, Task.Delay(5000));
                Assert.Same(worker, finished);
                await worker; // propagate any worker exception

                RcleRuntimeLookupResult hit = svc.Lookup("Background work text");
                Assert.Equal("cacheHit", hit.Decision);
                Assert.Equal("后台译文", hit.Translation);
                Assert.True(File.Exists(layout.RuntimeCachePath("zh-CN")));
                Assert.Equal(1, svc.GetStats().CompletedCount);
                Assert.Equal(0, svc.GetStats().PendingCount);
            }
        }

        [Fact]
        public void MultiLanguage_DefaultLanguageBinding_AndLanguageOverrideForCache()
        {
            using (var ws = new TestWorkspace())
            {
                RcleDataLayout layout;
                var svc = NewService(ws, out layout, "zh-CN");
                Assert.Equal("zh-CN", svc.DefaultTargetLanguage);
                Assert.True(svc.AddOrUpdateCache("Hello", "你好", "zh-CN"));
                Assert.True(svc.AddOrUpdateCache("Hello", "妳好", "zh-TW"));
                RcleRuntimeLookupResult cn = svc.Lookup("Hello");
                Assert.Equal("cacheHit", cn.Decision);
                Assert.Equal("你好", cn.Translation);
                string t;
                Assert.True(svc.TryGetCached("Hello", null, out t));
                Assert.Equal("你好", t);

                // Pending items are bound to the instance language; the TakePendingBatch filter is case-insensitive.
                Assert.Equal("enqueued", svc.Lookup("Language bound text").Decision);
                Assert.Empty(svc.TakePendingBatch(10, "zh-TW"));
                IList<RcleRuntimePendingItem> batch = svc.TakePendingBatch(10, "zh-cn");
                Assert.Single(batch);
                Assert.Equal("zh-CN", batch[0].TargetLanguage);
                svc.Complete(new[] { Completion(batch[0], "语言绑定译文") });

                // Each instance persists to its own language file: runtime_cache_<lang>.json.
                svc.Save();
                Assert.True(File.Exists(layout.RuntimeCachePath("zh-CN")));
                Assert.False(File.Exists(layout.RuntimeCachePath("zh-TW")));
                var cnReloaded = new RcleRuntimeTextService(layout, "zh-CN");
                Assert.Equal("cacheHit", cnReloaded.Lookup("Hello").Decision);
                Assert.Equal("你好", cnReloaded.Lookup("Hello").Translation);
                Assert.Equal("语言绑定译文", cnReloaded.Lookup("Language bound text").Translation);
                Assert.Equal(3, cnReloaded.GetStats().CachedEntries);

                // A zh-TW-bound instance starts from its own (missing) cache file and translates independently.
                var tw = new RcleRuntimeTextService(layout, "zh-TW");
                Assert.Equal("zh-TW", tw.DefaultTargetLanguage);
                RcleRuntimeLookupResult twMiss = tw.Lookup("Hello");
                Assert.Equal("enqueued", twMiss.Decision);
                IList<RcleRuntimePendingItem> twBatch = tw.TakePendingBatch(10);
                Assert.Single(twBatch);
                Assert.Equal("zh-TW", twBatch[0].TargetLanguage);
                tw.Complete(new[] { Completion(twBatch[0], "妳好") });
                tw.Save();
                Assert.True(File.Exists(layout.RuntimeCachePath("zh-TW")));

                var twReloaded = new RcleRuntimeTextService(layout, "zh-TW");
                RcleRuntimeLookupResult twHit = twReloaded.Lookup("Hello");
                Assert.Equal("cacheHit", twHit.Decision);
                Assert.Equal("妳好", twHit.Translation);
                Assert.Equal(1, twReloaded.GetStats().CachedEntries);
                // The zh-CN file still resolves zh-CN values.
                Assert.Equal("你好", new RcleRuntimeTextService(layout, "zh-CN").Lookup("Hello").Translation);
            }
        }
    }
}
