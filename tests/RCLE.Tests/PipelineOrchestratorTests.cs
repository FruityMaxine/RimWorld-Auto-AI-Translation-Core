using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Rcle.Core.Glossary;
using Rcle.Core.Models;
using Rcle.Core.Pipeline;
using Rcle.Core.Storage;
using Rcle.Core.Util;
using Xunit;

namespace Rcle.Tests
{
    public class PipelineOrchestratorTests
    {
        private static ModProfile Profile(string pkg, string genre, string world)
        {
            return new ModProfile
            {
                PackageId = pkg,
                ModName = "Test " + pkg,
                Genre = new List<string> { genre },
                WorldSetting = world,
                TechnologyLevel = genre,
                TranslationStyle = "Follow the mod glossary; neutral RimWorld tone",
                Confidence = 0.9
            };
        }

        [Fact]
        public async Task ThreeBatches_InheritGlossary_And_ConflictNeverOverwrites()
        {
            using (var ws = new TestWorkspace())
            {
                var store = ws.NewStore();
                var gStore = new GlossaryStore(new RcleDataLayout(ws.DataRoot));
                var gEngine = new GlossaryEngine(gStore);
                string pkg = "rcle.medieval.test";
                var profile = Profile(pkg, "medieval", "A feudal realm of lords, knights and manors.");
                // Batch 3 deliberately repeats Fief/Knight/Lord to prove that updated terms are inherited
                // and actually attached to the items that mention them.
                string[] texts = { "Lord", "Knight", "Squire", "Manor", "Fief", "Vassal", "Dynasty", "Knight", "Fief", "Order", "Knight", "Lord" };
                string[] targets = { "领主", "骑士", "骑士侍从", "庄园", "封地", "封臣", "王朝", "骑士", "封地", "秩序", "骑士", "领主" };
                var units = new List<TranslationUnit>();
                for (int i = 0; i < texts.Length; i++) units.Add(ws.MakeUnit(pkg, "k" + i.ToString("000"), texts[i]));

                var transport = new RecordingTransport(req =>
                {
                    var map = new Dictionary<string, string>();
                    foreach (var it in req.Items)
                    {
                        int idx = units.FindIndex(u => u.Id == it.Id);
                        map[it.Id] = targets[idx];
                    }
                    List<GlossaryAddition> adds = new List<GlossaryAddition>();
                    int bi = req.TranslationBatch.BatchIndex;
                    if (bi == 1)
                    {
                        adds.Add(RecordingTransport.Add("Lord", "领主", "feudal_lord", "封建领主", "Medieval"));
                        adds.Add(RecordingTransport.Add("Knight", "骑士", "knightly_noble", "受封骑士", "Medieval"));
                        adds.Add(RecordingTransport.Add("Squire", "骑士侍从", "squire_attendant", "骑士侍从", "Medieval"));
                        adds.Add(RecordingTransport.Add("Manor", "庄园", "manor_estate", "领主庄园", "Medieval"));
                    }
                    else if (bi == 2)
                    {
                        adds.Add(RecordingTransport.Add("Fief", "封地", "fief_land", "封地", "Medieval"));
                        adds.Add(RecordingTransport.Add("Vassal", "封臣", "vassal_person", "封臣", "Medieval"));
                        adds.Add(RecordingTransport.Add("Dynasty", "王朝", "dynasty_house", "王朝", "Medieval"));
                        // Conflicting proposal for the already known Knight sense: must become a conflict, not an overwrite.
                        adds.Add(RecordingTransport.Add("Knight", "爵士", "knightly_noble", "受封骑士", "Medieval"));
                    }
                    else if (bi == 3)
                    {
                        adds.Add(RecordingTransport.Add("Order", "秩序", "social_order", "社会秩序", "Medieval"));
                    }
                    return RecordingTransport.Reply(req, map, adds);
                });

                var options = new TranslationOrchestratorOptions
                {
                    RetryDelayMilliseconds = 0,
                    MaxItemRetries = 0,
                    Budget = new ModelBudget { ContextWindow = 16000, MaxOutputTokens = 4000, SafetyMarginTokens = 400, MaxItemsPerBatch = 4 }
                };
                var orch = new TranslationOrchestrator(store, gEngine, transport,
                    new RcleTransportConfig { ProviderKind = RcleProviderKind.OpenAiCompatible, Model = "fake-model", BaseUrl = "http://localhost", ApiKey = "test-only" }, options);
                var summary = await orch.RunAsync(profile, units, TargetLanguages.SimplifiedChinese);

                Assert.Equal(RunStatuses.Completed, summary.Status);
                Assert.Equal(12, summary.ItemsTranslated);
                Assert.Equal(0, summary.ItemsFailed);
                var reqs = transport.Snapshot();
                Assert.Equal(3, reqs.Count);

                // Batch 1 has no glossary yet; batch 2 inherits v1; batch 3 inherits v2.
                Assert.Equal(0, reqs[0].Glossary.Version);
                Assert.Equal(1, reqs[1].Glossary.Version);
                Assert.Equal(2, reqs[2].Glossary.Version);
                // Batch 2 owns Knight/Fief items, so it receives the inherited Knight term (not the
                // unrelated Squire/Manor terms, which are not relevant to its items).
                Assert.Contains(reqs[1].Glossary.Terms, t => t.SourceTerm == "Knight" && t.TargetTerm == "骑士");
                Assert.DoesNotContain(reqs[1].Glossary.Terms, t => t.SourceTerm == "Squire");
                Assert.DoesNotContain(reqs[1].Glossary.Terms, t => t.SourceTerm == "Fief");
                // Batch 3 mentions Fief/Knight/Lord: it must receive the terms appended after batch 2.
                Assert.Contains(reqs[2].Glossary.Terms, t => t.SourceTerm == "Fief" && t.TargetTerm == "封地");
                Assert.Contains(reqs[2].Glossary.Terms, t => t.SourceTerm == "Knight" && t.TargetTerm == "骑士");
                Assert.Contains(reqs[2].Glossary.Terms, t => t.SourceTerm == "Lord" && t.TargetTerm == "领主");

                // Every request carries the real mod profile, batch info, and item-level context.
                Assert.All(reqs, r =>
                {
                    Assert.Equal("rcle.medieval.test", r.Mod.PackageId);
                    Assert.NotNull(r.Mod.Profile);
                    Assert.Contains("medieval", r.Mod.Profile.Genre);
                    Assert.True(r.TranslationBatch.TotalBatches >= r.TranslationBatch.BatchIndex);
                });
                Assert.Equal("batch_001", reqs[0].TranslationBatch.BatchId);
                Assert.Equal("batch_002", reqs[1].TranslationBatch.BatchId);
                Assert.Equal("batch_003", reqs[2].TranslationBatch.BatchId);
                Assert.All(reqs[0].Items, i => Assert.Equal("Keyed", i.SourceKind));
                Assert.All(reqs[0].Items, i => Assert.False(string.IsNullOrEmpty(i.Id)));

                // Conflict created, old value unchanged; Order addition after batch 3 -> v3.
                var finalDoc = gEngine.LoadOrCreate(pkg);
                Assert.Equal(3, finalDoc.Version);
                Assert.Equal(1, summary.ConflictsCreated);
                var knight = finalDoc.Terms.First(t => t.SourceTerm == "Knight");
                Assert.Equal("骑士", knight.TargetTerm);
                Assert.Equal("knightly_noble", knight.SenseId);
                Assert.Contains(finalDoc.Conflicts, c => c.SourceTerm == "Knight" && c.ProposedTarget == "爵士" && c.Status == "Open");
                Assert.Contains(finalDoc.Terms, t => t.SourceTerm == "Order" && t.TargetTerm == "秩序" && t.Status == GlossaryStatuses.Candidate);

                // Both occurrences of Knight got the same translation (same candidate/context).
                Assert.Equal("骑士", store.GetEffectiveRecord(pkg, units[1].Id, "zh-CN").Translation);
                Assert.Equal("骑士", store.GetEffectiveRecord(pkg, units[7].Id, "zh-CN").Translation);
                Assert.Equal(12, store.GetAllLatestRecords(pkg, "zh-CN").Count(r => r.State == TranslationStates.Ai));

                var batches = store.LoadBatches(pkg);
                Assert.Equal(3, batches.Count);
                Assert.All(batches, b => Assert.Equal(RunStatuses.Completed, b.Status));
                Assert.All(batches, b => Assert.True(b.Usage.PromptTokens > 0 && b.Usage.CompletionTokens > 0));
                // Batch 1 starts from v0; each batch appends its additions so the next one inherits a higher version.
                Assert.Equal(0, batches[0].GlossaryVersionUsed);
                Assert.Equal(1, batches[1].GlossaryVersionUsed);
                Assert.Equal(2, batches[2].GlossaryVersionUsed);
                Assert.Equal(1, batches[0].GlossaryVersionAfter);
                Assert.Equal(2, batches[1].GlossaryVersionAfter);
                Assert.Equal(3, batches[2].GlossaryVersionAfter);

                var report = store.LoadModDocument<ConsistencyReport>(pkg, "consistency.json");
                Assert.NotNull(report);
            }
        }

        [Fact]
        public async Task InvalidItem_IsRetried_Recorded_DoesNotBlock_AndResumeRetriesOnlyIt()
        {
            using (var ws = new TestWorkspace())
            {
                var store = ws.NewStore();
                var gStore = new GlossaryStore(new RcleDataLayout(ws.DataRoot));
                var gEngine = new GlossaryEngine(gStore);
                string pkg = "rcle.failure.test";
                var profile = Profile(pkg, "neutral", "Test failures");
                var units = new List<TranslationUnit>
                {
                    ws.MakeUnit(pkg, "k1", "Good {0}"),
                    ws.MakeUnit(pkg, "k2", "Bad {0}")
                };
                bool fixedBad = false;
                var transport = new RecordingTransport(req =>
                {
                    var map = new Dictionary<string, string>();
                    foreach (var it in req.Items)
                    {
                        if (it.SourceText.StartsWith("Good"))
                            map[it.Id] = "好 {0}";
                        else
                            map[it.Id] = fixedBad ? "坏的 {0}" : "坏"; // first phase: missing protected token
                    }
                    return RecordingTransport.Reply(req, map);
                });
                var options = new TranslationOrchestratorOptions { RetryDelayMilliseconds = 0, MaxItemRetries = 1, MaxTransportAttempts = 2 };
                var orch = new TranslationOrchestrator(store, gEngine, transport,
                    new RcleTransportConfig { ProviderKind = RcleProviderKind.OpenAiCompatible, Model = "fake" }, options);

                var s1 = await orch.RunAsync(profile, units, TargetLanguages.SimplifiedChinese);
                Assert.Equal(RunStatuses.CompletedWithFailures, s1.Status);
                Assert.Equal(1, s1.ItemsTranslated);
                Assert.Equal(1, s1.ItemsFailed);
                var reqs = transport.Snapshot();
                Assert.Equal(2, reqs.Count); // main batch + single item retry
                Assert.Equal(2, reqs[0].Items.Count);
                Assert.Single(reqs[1].Items);
                Assert.Equal(units[1].Id, reqs[1].Items[0].Id);
                Assert.EndsWith("_r1", reqs[1].TranslationBatch.BatchId);
                Assert.Equal("好 {0}", store.GetEffectiveRecord(pkg, units[0].Id, "zh-CN").Translation);
                Assert.Null(store.GetEffectiveRecord(pkg, units[1].Id, "zh-CN"));
                var b1 = store.LoadBatches(pkg).Single();
                Assert.Equal(1, b1.AcceptedCount);
                Assert.Equal(1, b1.FailedCount);
                Assert.Equal(1, b1.RetriedItems);
                Assert.Equal(RunStatuses.CompletedWithFailures, b1.Status);
                Assert.Contains("bracketTokenMissing", b1.Failures[0].Reason);
                Assert.Equal(units[1].Id, b1.Failures[0].UnitId);

                // Second run: only the failed unit is pending. The good one is reused without any request.
                fixedBad = true;
                var s2 = await orch.RunAsync(profile, units, TargetLanguages.SimplifiedChinese);
                Assert.Equal(RunStatuses.Completed, s2.Status);
                Assert.Equal(1, s2.ItemsTranslated);
                Assert.Equal(1, s2.ItemsReused);
                Assert.Equal(0, s2.ItemsFailed);
                var reqs2 = transport.Snapshot();
                Assert.Equal(3, reqs2.Count);
                Assert.Single(reqs2[2].Items);
                Assert.Equal(units[1].Id, reqs2[2].Items[0].Id);
                Assert.Equal("坏的 {0}", store.GetEffectiveRecord(pkg, units[1].Id, "zh-CN").Translation);
                Assert.Null(store.LoadRunSummary(pkg).Failures.FirstOrDefault(f => f.UnitId == units[1].Id));
            }
        }

        [Fact]
        public async Task UnparseableResponse_RetriesBatchThenFailsAll_WithoutWritingAnything()
        {
            using (var ws = new TestWorkspace())
            {
                var store = ws.NewStore();
                var gEngine = new GlossaryEngine(new GlossaryStore(new RcleDataLayout(ws.DataRoot)));
                var units = new List<TranslationUnit>
                {
                    ws.MakeUnit("rcle.parsefail", "k1", "Alpha"),
                    ws.MakeUnit("rcle.parsefail", "k2", "Beta")
                };
                int mode = 0;
                var transport = new RecordingTransport(req =>
                {
                    if (mode == 0)
                        return new RcleTransportResult { Success = true, AssistantText = "this is not json at all", HttpStatus = 200, Retryable = false };
                    var map = req.Items.ToDictionary(i => i.Id, i => i.SourceText == "Alpha" ? "阿尔法" : "贝塔");
                    return RecordingTransport.Reply(req, map);
                });
                var options = new TranslationOrchestratorOptions { RetryDelayMilliseconds = 0, MaxItemRetries = 0, MaxTransportAttempts = 2 };
                var orch = new TranslationOrchestrator(store, gEngine, transport, new RcleTransportConfig { ProviderKind = RcleProviderKind.OpenAiCompatible, Model = "fake" }, options);
                var profile = Profile("rcle.parsefail", "neutral", "parse failure");
                var s1 = await orch.RunAsync(profile, units, TargetLanguages.SimplifiedChinese);
                Assert.Equal(RunStatuses.Failed, s1.Status);
                Assert.Equal(0, s1.ItemsTranslated);
                Assert.Equal(2, s1.ItemsFailed);
                Assert.Equal(2, transport.CallCount);
                Assert.Null(store.GetEffectiveRecord("rcle.parsefail", units[0].Id, "zh-CN"));
                var b = store.LoadBatches("rcle.parsefail").Single();
                Assert.Equal(2, b.AttemptCount);
                Assert.Equal(RunStatuses.Failed, b.Status);
                Assert.Equal(2, b.Failures.Count);

                mode = 1;
                var s2 = await orch.RunAsync(profile, units, TargetLanguages.SimplifiedChinese);
                Assert.Equal(RunStatuses.Completed, s2.Status);
                Assert.Equal(2, s2.ItemsTranslated);
                Assert.Equal("阿尔法", store.GetEffectiveRecord("rcle.parsefail", units[0].Id, "zh-CN").Translation);
            }
        }

        [Fact]
        public async Task IncrementalRerun_ReusesByHash_UpdatesChangedSource_RespectsHumanEdits()
        {
            using (var ws = new TestWorkspace())
            {
                var store = ws.NewStore();
                var gEngine = new GlossaryEngine(new GlossaryStore(new RcleDataLayout(ws.DataRoot)));
                string pkg = "rcle.incremental";
                var profile = Profile(pkg, "neutral", "incremental");
                var units = new List<TranslationUnit>
                {
                    ws.MakeUnit(pkg, "k1", "Alpha"),
                    ws.MakeUnit(pkg, "k2", "Beta"),
                    ws.MakeUnit(pkg, "k3", "Gamma")
                };
                var dict = new Dictionary<string, string> { { "Alpha", "阿尔法" }, { "Beta", "贝塔" }, { "Gamma", "伽马" }, { "Beta updated", "贝塔更新" }, { "Alpha updated", "阿尔法更新" } };
                var transport = new RecordingTransport(req =>
                {
                    var map = req.Items.ToDictionary(i => i.Id, i => dict[i.SourceText]);
                    return RecordingTransport.Reply(req, map);
                });
                var options = new TranslationOrchestratorOptions { RetryDelayMilliseconds = 0, MaxItemRetries = 0 };
                var orch = new TranslationOrchestrator(store, gEngine, transport, new RcleTransportConfig { ProviderKind = RcleProviderKind.OpenAiCompatible, Model = "fake" }, options);

                var s1 = await orch.RunAsync(profile, units, TargetLanguages.SimplifiedChinese);
                Assert.Equal(3, s1.ItemsTranslated);
                Assert.Equal(1, transport.CallCount);

                var s2 = await orch.RunAsync(profile, units, TargetLanguages.SimplifiedChinese);
                Assert.Equal(0, s2.ItemsTranslated);
                Assert.Equal(3, s2.ItemsReused);
                Assert.Equal(1, transport.CallCount); // no new calls

                // Edit source text of k2 (same stable id, new hash) -> only k2 is sent again.
                string oldId = units[1].Id;
                units[1].SourceText = "Beta updated";
                units[1].SourceHash = RcleHashing.Sha256Hex(units[1].SourceText);
                Assert.Equal(oldId, units[1].Id);
                var s3 = await orch.RunAsync(profile, units, TargetLanguages.SimplifiedChinese);
                Assert.Equal(1, s3.ItemsTranslated);
                Assert.Equal(2, s3.ItemsReused);
                Assert.Equal(2, transport.CallCount);
                var reqs = transport.Snapshot();
                Assert.Single(reqs[1].Items);
                Assert.Equal(units[1].Id, reqs[1].Items[0].Id);
                Assert.Equal("贝塔更新", store.GetEffectiveRecord(pkg, units[1].Id, "zh-CN").Translation);

                // Human edit on k1 is preserved even when its English source changes again.
                var manual = ws.MakeRecord(units[0], "人工阿尔法");
                store.SetManualTranslation(manual, false, "test manual edit");
                units[0].SourceText = "Alpha updated";
                units[0].SourceHash = RcleHashing.Sha256Hex(units[0].SourceText);
                var s4 = await orch.RunAsync(profile, units, TargetLanguages.SimplifiedChinese);
                Assert.Equal(0, s4.ItemsTranslated);
                Assert.Equal(3, s4.ItemsReused);
                Assert.Equal(2, transport.CallCount);
                Assert.Equal("人工阿尔法", store.GetEffectiveRecord(pkg, units[0].Id, "zh-CN").Translation);
                Assert.Equal(TranslationStates.Manual, store.GetEffectiveRecord(pkg, units[0].Id, "zh-CN").State);
            }
        }
    }
}
