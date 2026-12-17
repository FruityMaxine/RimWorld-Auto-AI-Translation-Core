using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Rcle.Core.Glossary;
using Rcle.Core.Models;
using Rcle.Core.Pipeline;
using Rcle.Core.Storage;
using Rcle.Core.Util;
using Xunit;
using Xunit.Abstractions;

namespace Rcle.Tests
{
    public class PipelineLargeTests
    {
        private readonly ITestOutputHelper _output;
        public PipelineLargeTests(ITestOutputHelper output) { _output = output; }

        private static ModProfile Profile(string pkg, string genre, string world)
        {
            return new ModProfile
            {
                PackageId = pkg,
                ModName = "Test " + pkg,
                Genre = new List<string> { genre },
                WorldSetting = world,
                TechnologyLevel = genre,
                TranslationStyle = "Follow the mod glossary"
            };
        }

        [Fact]
        public async Task TenThousandUnits_CrossBatchGlossaryInheritance_AndFinalConsistencyCheck()
        {
            using (var ws = new TestWorkspace())
            {
                var store = ws.NewStore();
                var gStore = new GlossaryStore(new RcleDataLayout(ws.DataRoot));
                var gEngine = new GlossaryEngine(gStore);
                string pkg = "rcle.large.mod";
                var profile = Profile(pkg, "medieval", "A feudal realm of lords and knights.");

                // Lock three core terms by a human before the run. AI must never overwrite them.
                var doc = gEngine.LoadOrCreate(pkg);
                doc = gEngine.AddHumanTerm(doc, RecordingTransport.Add("Lord", "领主", "feudal_lord", "封建领主", "Medieval"), "human", true);
                doc = gEngine.AddHumanTerm(doc, RecordingTransport.Add("Knight", "骑士", "knightly_noble", "受封骑士", "Medieval"), "human", true);
                doc = gEngine.AddHumanTerm(doc, RecordingTransport.Add("Order", "指令", "command_signal", "行为指令", "General"), "human", true);
                Assert.Equal(3, doc.Version);

                string[] words = { "Lord", "Knight", "Squire", "Manor", "Fief", "Vassal", "Dynasty", "Order", "Faith", "Power", "Core", "Item" };
                string[] targets = { "领主", "骑士", "骑士侍从", "庄园", "封地", "封臣", "王朝", "指令", "信仰", "力量", "内核", "物品" };
                var mapSourceToTarget = new Dictionary<string, string>(StringComparer.Ordinal);
                for (int i = 0; i < words.Length; i++) mapSourceToTarget[words[i]] = targets[i];

                const int total = 10000;
                var units = new List<TranslationUnit>(total);
                for (int i = 0; i < total - 1; i++)
                {
                    units.Add(ws.MakeUnit(pkg, "k" + i.ToString("00000"), words[i % words.Length]));
                }
                var special = ws.MakeUnit(pkg, "k09999", "Knight");
                units.Add(special);

                var transport = new RecordingTransport(req =>
                {
                    var map = new Dictionary<string, string>();
                    foreach (var item in req.Items)
                    {
                        if (item.Id == special.Id) { map[item.Id] = "爵士"; continue; } // deliberate historical inconsistency
                        map[item.Id] = mapSourceToTarget[item.SourceText];
                    }
                    List<GlossaryAddition> adds = new List<GlossaryAddition>();
                    int bi = req.TranslationBatch.BatchIndex;
                    if (bi == 1)
                    {
                        adds.Add(RecordingTransport.Add("Squire", "骑士侍从", "squire_attendant", "骑士侍从", "Medieval"));
                        adds.Add(RecordingTransport.Add("Manor", "庄园", "manor_estate", "领主庄园", "Medieval"));
                    }
                    else if (bi == 2)
                    {
                        adds.Add(RecordingTransport.Add("Fief", "封地", "fief_land", "封地", "Medieval"));
                        adds.Add(RecordingTransport.Add("Vassal", "封臣", "vassal_person", "封臣", "Medieval"));
                        adds.Add(RecordingTransport.Add("Dynasty", "王朝", "dynasty_house", "王朝", "Medieval"));
                        adds.Add(RecordingTransport.Add("Knight", "爵士", "knightly_noble", "受封骑士", "Medieval")); // conflicts with locked Knight
                    }
                    else if (bi == 3)
                    {
                        adds.Add(RecordingTransport.Add("Faith", "信仰", "religious_faith", "宗教信仰", "Medieval"));
                        adds.Add(RecordingTransport.Add("Power", "力量", "physical_power", "力量", "General"));
                        adds.Add(RecordingTransport.Add("Core", "内核", "core_kernel", "核心/内核", "General"));
                    }
                    return RecordingTransport.Reply(req, map, adds);
                });

                var options = new TranslationOrchestratorOptions
                {
                    RetryDelayMilliseconds = 0,
                    MaxItemRetries = 0,
                    MaxTransportAttempts = 2,
                    Budget = new ModelBudget { ContextWindow = 120000, MaxOutputTokens = 8192, SafetyMarginTokens = 1500, MaxItemsPerBatch = 40 }
                };
                var orch = new TranslationOrchestrator(store, gEngine, transport,
                    new RcleTransportConfig { ProviderKind = RcleProviderKind.OpenAiCompatible, Model = "fake-large" }, options);
                var sw = Stopwatch.StartNew();
                var summary = await orch.RunAsync(profile, units, TargetLanguages.SimplifiedChinese);
                sw.Stop();
                _output.WriteLine("10000 units pipeline: {0} ms, requests={1}, summary.itemsTranslated={2}, failed={3}", sw.ElapsedMilliseconds, transport.CallCount, summary.ItemsTranslated, summary.ItemsFailed);

                Assert.Equal(RunStatuses.Completed, summary.Status);
                Assert.Equal(total, summary.ItemsTranslated);
                Assert.Equal(0, summary.ItemsFailed);
                Assert.Equal(250, transport.CallCount);

                var reqs = transport.Snapshot();
                // Inheritance across batches: batch1 uses v3 (locked seed), then v4, v5, v6.
                Assert.Equal(3, reqs[0].Glossary.Version);
                Assert.Equal(4, reqs[1].Glossary.Version);
                Assert.Equal(5, reqs[2].Glossary.Version);
                Assert.Equal(6, reqs[3].Glossary.Version);
                Assert.Equal(6, reqs[4].Glossary.Version);
                Assert.Equal(6, reqs[249].Glossary.Version);
                Assert.Equal(new[] { 3, 4, 5, 6 }, new[] { reqs[0].Glossary.Version, reqs[1].Glossary.Version, reqs[2].Glossary.Version, reqs[3].Glossary.Version });

                Assert.Contains(reqs[0].Glossary.Terms, t => t.SourceTerm == "Knight" && t.TargetTerm == "骑士" && t.Status == GlossaryStatuses.Locked);
                Assert.Contains(reqs[1].Glossary.Terms, t => t.SourceTerm == "Squire" && t.TargetTerm == "骑士侍从");
                Assert.Contains(reqs[1].Glossary.Terms, t => t.SourceTerm == "Manor" && t.TargetTerm == "庄园");
                Assert.Contains(reqs[2].Glossary.Terms, t => t.SourceTerm == "Fief" && t.TargetTerm == "封地");
                Assert.Contains(reqs[2].Glossary.Terms, t => t.SourceTerm == "Knight" && t.TargetTerm == "骑士");
                Assert.Contains(reqs[2].Glossary.Terms, t => t.SourceTerm == "Dynasty" && t.TargetTerm == "王朝");
                Assert.Contains(reqs[3].Glossary.Terms, t => t.SourceTerm == "Faith" && t.TargetTerm == "信仰");
                Assert.Contains(reqs[3].Glossary.Terms, t => t.SourceTerm == "Core" && t.TargetTerm == "内核");

                // All batches exactly 40 items; batch ids / total estimate are stable.
                Assert.All(reqs, r => Assert.Equal(40, r.Items.Count));
                Assert.Equal("batch_001", reqs[0].TranslationBatch.BatchId);
                Assert.Equal("batch_250", reqs[249].TranslationBatch.BatchId);
                Assert.Equal(250, reqs[0].TranslationBatch.TotalBatches);
                Assert.Equal(250, reqs[249].TranslationBatch.BatchIndex);

                // 10000 distinct units were all persisted.
                var records = store.GetAllLatestRecords(pkg, "zh-CN");
                Assert.Equal(total, records.Count);
                Assert.Equal("领主", store.GetEffectiveRecord(pkg, units[0].Id, "zh-CN").Translation);
                Assert.Equal("指令", store.GetEffectiveRecord(pkg, units[7].Id, "zh-CN").Translation);
                Assert.Equal("爵士", store.GetEffectiveRecord(pkg, special.Id, "zh-CN").Translation);
                foreach (var r in records)
                {
                    Assert.Equal(TranslationStates.Ai, r.State);
                    Assert.False(string.IsNullOrWhiteSpace(r.Translation));
                    Assert.True(r.GlossaryVersion >= 3);
                }

                // Locked terms survived two rounds of AI proposals; conflict was recorded, not applied.
                var finalDoc = gEngine.LoadOrCreate(pkg);
                Assert.Equal(6, finalDoc.Version);
                Assert.Equal(1, summary.ConflictsCreated);
                var knightTerm = finalDoc.Terms.First(t => t.SourceTerm == "Knight");
                Assert.Equal("骑士", knightTerm.TargetTerm);
                Assert.Equal(GlossaryStatuses.Locked, knightTerm.Status);
                Assert.Equal("领主", finalDoc.Terms.First(t => t.SourceTerm == "Lord").TargetTerm);
                Assert.Equal("指令", finalDoc.Terms.First(t => t.SourceTerm == "Order").TargetTerm);
                Assert.Contains(finalDoc.Conflicts, c => c.Status == "Open" && c.SourceTerm == "Knight" && c.ProposedTarget == "爵士");
                Assert.Contains(finalDoc.ChangeLog, c => c.Operation != null && c.BatchId == "batch_001");
                Assert.True(finalDoc.Terms.Count >= 11);

                // Final consistency check finds the historical translation that violates the locked term.
                var report = store.LoadModDocument<ConsistencyReport>(pkg, "consistency.json");
                Assert.NotNull(report);
                Assert.NotNull(report.Issues);
                Assert.Contains(report.Issues, i => i.Type == ConsistencyIssueTypes.MissingTerm && i.UnitId == special.Id && i.SourceTerm == "Knight");
                Assert.DoesNotContain(report.Issues, i => i.Type == ConsistencyIssueTypes.MissingTerm && i.UnitId == units[0].Id);

                // Batch records carry real usage numbers.
                var batches = store.LoadBatches(pkg);
                Assert.Equal(250, batches.Count);
                Assert.All(batches, b => Assert.Equal(40, b.AcceptedCount));
                Assert.All(batches, b => Assert.Equal(RunStatuses.Completed, b.Status));
                Assert.All(batches, b => Assert.True(b.Usage.PromptTokens == 100 && b.Usage.CompletionTokens == 50));
                Assert.Equal(250 * 100, batches.Sum(b => b.Usage.PromptTokens));

                // A second run does not call the API at all: 10000 translations are reused.
                var sw2 = Stopwatch.StartNew();
                var s2 = await orch.RunAsync(profile, units, TargetLanguages.SimplifiedChinese);
                sw2.Stop();
                _output.WriteLine("10000 units rerun (incremental): {0} ms, requests still={1}, reused={2}", sw2.ElapsedMilliseconds, transport.CallCount, s2.ItemsReused);
                Assert.Equal(250, transport.CallCount);
                Assert.Equal(total, s2.ItemsReused);
                Assert.Equal(0, s2.ItemsTranslated);
                Assert.Equal(0, s2.ItemsFailed);
                Assert.True(sw.Elapsed.TotalSeconds < 180, "10000-unit pipeline took too long: " + sw.Elapsed.TotalSeconds + "s");
            }
        }

        private sealed class ConcurrencyTransport : IRcleTranslationTransport
        {
            public readonly object Sync = new object();
            public readonly List<RcleBatchRequest> Requests = new List<RcleBatchRequest>();
            public int Active;
            public int MaxActive;
            public int ActiveA;
            public int ActiveB;
            public int MaxActiveA;
            public int MaxActiveB;
            public readonly TaskCompletionSource<bool> BothStarted = new TaskCompletionSource<bool>();
            public string PackageA = "rcle.isolation.medieval";
            public string PackageB = "rcle.isolation.scifi";

            public async Task<RcleTransportResult> SendAsync(RcleBatchRequest request, RcleTransportConfig config, CancellationToken cancellationToken)
            {
                bool isA = request.Mod.PackageId == PackageA;
                lock (Sync)
                {
                    Requests.Add(request);
                    Active++;
                    if (Active > MaxActive) MaxActive = Active;
                    if (isA) { ActiveA++; if (ActiveA > MaxActiveA) MaxActiveA = ActiveA; }
                    else if (request.Mod.PackageId == PackageB) { ActiveB++; if (ActiveB > MaxActiveB) MaxActiveB = ActiveB; }
                    if (ActiveA >= 1 && ActiveB >= 1) BothStarted.TrySetResult(true);
                }
                // Wait until both mods are in flight (proves mod-level parallelism), with a safety timeout.
                await Task.WhenAny(BothStarted.Task, Task.Delay(1500, cancellationToken)).ConfigureAwait(false);
                await Task.Delay(20, cancellationToken).ConfigureAwait(false);

                Dictionary<string, string> map;
                lock (Sync)
                {
                    Active--;
                    if (isA) ActiveA--; else ActiveB--;
                    map = new Dictionary<string, string>();
                    foreach (var item in request.Items)
                    {
                        if (isA)
                        {
                            switch (item.SourceText)
                            {
                                case "Order": map[item.Id] = "骑士团"; break;
                                case "Power": map[item.Id] = "权力"; break;
                                case "Core": map[item.Id] = "核心"; break;
                                case "Lord": map[item.Id] = "领主"; break;
                                case "Faith": map[item.Id] = "信仰"; break;
                                default: map[item.Id] = "物品"; break;
                            }
                        }
                        else
                        {
                            switch (item.SourceText)
                            {
                                case "Order": map[item.Id] = "指令"; break;
                                case "Power": map[item.Id] = "能量"; break;
                                case "Core": map[item.Id] = "内核"; break;
                                case "Lord": map[item.Id] = "指挥官"; break;
                                case "Faith": map[item.Id] = "信念"; break;
                                default: map[item.Id] = "物品"; break;
                            }
                        }
                    }
                }
                return RecordingTransport.Reply(request, map);
            }
        }

        [Fact]
        public async Task Modpack_IsolatesProfilesAndGlossaries_AndRunsModsInParallelWithSequentialBatches()
        {
            using (var ws = new TestWorkspace())
            {
                var store = ws.NewStore();
                var gStore = new GlossaryStore(new RcleDataLayout(ws.DataRoot));
                var gEngine = new GlossaryEngine(gStore);
                string pkgA = "rcle.isolation.medieval";
                string pkgB = "rcle.isolation.scifi";
                var profileA = Profile(pkgA, "medieval", "Feudal kingdoms with knightly orders.");
                var profileB = Profile(pkgB, "sci-fi", "Starships, neural interfaces and synthetic consciousness.");

                var gA = gEngine.LoadOrCreate(pkgA);
                gA = gEngine.AddHumanTerm(gA, RecordingTransport.Add("Order", "骑士团", "religious_military_order", "宗教军事组织", "Medieval"), "human", true);
                var gB = gEngine.LoadOrCreate(pkgB);
                gB = gEngine.AddHumanTerm(gB, RecordingTransport.Add("Order", "指令", "command_signal", "行为指令", "SciFi"), "human", true);

                string[] words = { "Order", "Power", "Core", "Lord", "Faith", "Item" };
                var unitsA = new List<TranslationUnit>();
                var unitsB = new List<TranslationUnit>();
                for (int i = 0; i < words.Length; i++)
                {
                    unitsA.Add(ws.MakeUnit(pkgA, "k" + i, words[i]));
                    unitsB.Add(ws.MakeUnit(pkgB, "k" + i, words[i]));
                }

                var transport = new ConcurrencyTransport { PackageA = pkgA, PackageB = pkgB };
                var options = new TranslationOrchestratorOptions
                {
                    RetryDelayMilliseconds = 0,
                    MaxItemRetries = 0,
                    Budget = new ModelBudget { ContextWindow = 100000, MaxOutputTokens = 4000, MaxItemsPerBatch = 2 }
                };
                var orch = new TranslationOrchestrator(store, gEngine, transport,
                    new RcleTransportConfig { ProviderKind = RcleProviderKind.OpenAiCompatible, Model = "fake-isolation" }, options);
                var runner = new ModpackRunner(orch);
                var summaries = await runner.RunAsync(new[]
                {
                    new ModpackJob { Profile = profileA, Units = unitsA, TargetLanguage = TargetLanguages.SimplifiedChinese },
                    new ModpackJob { Profile = profileB, Units = unitsB, TargetLanguage = TargetLanguages.SimplifiedChinese }
                }, 2);

                Assert.Equal(2, summaries.Count);
                Assert.All(summaries, s => Assert.Equal(RunStatuses.Completed, s.Status));
                Assert.Equal(12, summaries.Sum(s => s.ItemsTranslated));

                // Cross-mod parallelism happened, but each mod never had two batches in flight.
                Assert.Equal(2, transport.MaxActive);
                Assert.Equal(1, transport.MaxActiveA);
                Assert.Equal(1, transport.MaxActiveB);

                // 3 batches per mod (2 items each).
                Assert.Equal(6, transport.Requests.Count);
                var reqA = transport.Requests.Where(r => r.Mod.PackageId == pkgA).ToList();
                var reqB = transport.Requests.Where(r => r.Mod.PackageId == pkgB).ToList();
                Assert.Equal(3, reqA.Count);
                Assert.Equal(3, reqB.Count);
                Assert.All(reqA, r => Assert.Contains("medieval", r.Mod.Profile.Genre));
                Assert.All(reqB, r => Assert.Contains("sci-fi", r.Mod.Profile.Genre));
                Assert.All(reqA, r => Assert.DoesNotContain(r.Glossary.Terms, t => t.TargetTerm == "指令"));
                Assert.All(reqB, r => Assert.DoesNotContain(r.Glossary.Terms, t => t.TargetTerm == "骑士团"));
                Assert.Contains(reqA[0].Glossary.Terms, t => t.SourceTerm == "Order" && t.TargetTerm == "骑士团");
                Assert.Contains(reqB[0].Glossary.Terms, t => t.SourceTerm == "Order" && t.TargetTerm == "指令");

                // Same English word, different translations, isolated per mod.
                var orderA = unitsA[0];
                var orderB = unitsB[0];
                Assert.Equal("骑士团", store.GetEffectiveRecord(pkgA, orderA.Id, "zh-CN").Translation);
                Assert.Equal("指令", store.GetEffectiveRecord(pkgB, orderB.Id, "zh-CN").Translation);
                Assert.Equal("权力", store.GetEffectiveRecord(pkgA, unitsA[1].Id, "zh-CN").Translation);
                Assert.Equal("能量", store.GetEffectiveRecord(pkgB, unitsB[1].Id, "zh-CN").Translation);
                Assert.Equal("核心", store.GetEffectiveRecord(pkgA, unitsA[2].Id, "zh-CN").Translation);
                Assert.Equal("内核", store.GetEffectiveRecord(pkgB, unitsB[2].Id, "zh-CN").Translation);

                // Glossaries stay separate.
                Assert.Equal("骑士团", gEngine.LoadOrCreate(pkgA).Terms.First(t => t.SourceTerm == "Order").TargetTerm);
                Assert.Equal("指令", gEngine.LoadOrCreate(pkgB).Terms.First(t => t.SourceTerm == "Order").TargetTerm);
                Assert.Single(gEngine.LoadOrCreate(pkgA).Terms);
                Assert.Single(gEngine.LoadOrCreate(pkgB).Terms);

                // Modpack stats are real store-derived numbers.
                var stats = new RcleStatsService(store, gStore).GetModpackStats("zh-CN");
                Assert.Equal(2, stats.Mods);
                Assert.Equal(2, stats.ModsScanned);
                Assert.Equal(2, stats.ModsTranslated);
                Assert.Equal(0, stats.ModsFailed);
                Assert.Equal(12, stats.UnitsTotal);
                Assert.Equal(12, stats.UnitsTranslated);
                Assert.Equal(0, stats.UnitsPending);
                Assert.Equal(1.0, stats.Coverage, 6);
                var statsA = new RcleStatsService(store, gStore).GetModStats(pkgA, "zh-CN");
                Assert.Equal(1, statsA.GlossaryVersion);
                Assert.Equal(1, statsA.GlossaryTerms);
                Assert.Equal(3, statsA.BatchesCompleted);
            }
        }
    }
}
