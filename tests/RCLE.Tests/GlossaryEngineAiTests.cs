using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Rcle.Core.Glossary;
using Rcle.Core.Models;
using Rcle.Core.Util;
using Xunit;

namespace Rcle.Tests
{
    public class GlossaryEngineAiTests
    {
        [Fact]
        public void EnsureInitialVersion_SavesEmptyV1_WithInitializeAudit_AndIsIdempotent()
        {
            using (var ws = new TestWorkspace())
            {
                var engine = GlossaryTestKit.NewEngine(ws);
                const string pkg = "test.init";
                var v0 = engine.LoadOrCreate(pkg);
                Assert.Equal(0, v0.Version);
                Assert.Equal(pkg, v0.ModPackageId);
                Assert.Empty(engine.Store.ListVersions(pkg));
                Assert.False(File.Exists(GlossaryTestKit.VersionPath(ws, pkg, 1)));

                var v1 = engine.EnsureInitialVersion(v0);
                Assert.Equal(1, v1.Version);
                Assert.Equal(pkg, v1.ModPackageId);
                Assert.Empty(v1.Terms);
                Assert.Empty(v1.Conflicts);
                var init = Assert.Single(v1.ChangeLog);
                Assert.Equal("initialize", init.Operation);
                Assert.Equal("system", init.Actor);
                Assert.Equal(1, init.Version);
                Assert.Equal("", v1.PreviousContentHash);
                Assert.False(string.IsNullOrEmpty(v1.CreatedAtUtc));
                Assert.False(string.IsNullOrEmpty(v1.UpdatedAtUtc));
                Assert.Equal(64, v1.ContentHash.Length);
                Assert.Equal(v1.ContentHash, GlossaryEngine.ComputeContentHash(v1));

                // 哈希函数稳定且不修改传入文档。
                string before = GlossaryTestKit.Json(v1);
                Assert.Equal(v1.ContentHash, GlossaryEngine.ComputeContentHash(v1));
                Assert.Equal(before, GlossaryTestKit.Json(v1));

                // 已有版本时原样返回同一实例，不重复保存。
                var same = engine.EnsureInitialVersion(v1);
                Assert.Same(v1, same);
                Assert.Equal(new List<int> { 1 }, engine.Store.ListVersions(pkg));
                Assert.True(File.Exists(GlossaryTestKit.VersionPath(ws, pkg, 1)));

                // 重开存储仍能读取 v1 与 initialize 审计；日志中恰好一条。
                var reopenedStore = GlossaryTestKit.NewStore(ws);
                var current = reopenedStore.LoadCurrent(pkg);
                Assert.Equal(1, current.Version);
                Assert.Equal("initialize", current.ChangeLog.Single().Operation);
                Assert.Equal(v1.ContentHash, current.ContentHash);
                var log = reopenedStore.LoadLog(pkg);
                Assert.Single(log);
                Assert.Equal("initialize", log[0].Operation);

                Assert.Throws<ArgumentNullException>(() => engine.EnsureInitialVersion(null));
                Assert.Throws<ArgumentException>(() => engine.EnsureInitialVersion(new GlossaryDocument { Version = 0, ModPackageId = "" }));
            }
        }

        [Fact]
        public void AppendAiAdditions_ThreeBatches_InheritPersistedVersions_AndRecordConflict()
        {
            using (var ws = new TestWorkspace())
            {
                var engine = GlossaryTestKit.NewEngine(ws);
                const string pkg = "test.medieval";
                var v1 = GlossaryTestKit.NewInitialized(ws, pkg, out engine);
                Assert.Equal(1, v1.Version);

                string v1Path = GlossaryTestKit.VersionPath(ws, pkg, 1);
                byte[] v1Bytes = File.ReadAllBytes(v1Path);
                string v1Sha = RcleHashing.Sha256FileHex(v1Path);

                var units = new List<TranslationUnit>
                {
                    ws.MakeUnit(pkg, "kKnight", "The Knight serves the Lord.", "u_knight"),
                    ws.MakeUnit(pkg, "kManor", "A quiet manor.", "u_manor")
                };
                var batch1 = new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Lord", "领主", "feudal_lord", "封建领主", "Medieval", confidence: 0.8, evidence: new[] { "gloss:lord" }),
                    GlossaryTestKit.Add("Knight", "骑士", "feudal_knight", "受封骑士", "Medieval", confidence: 0.9, evidence: new[] { "gloss:knight" }),
                    GlossaryTestKit.Add("Squire", "侍从", "feudal_squire", "骑士侍从", "Medieval"),
                    GlossaryTestKit.Add("Manor", "庄园", "manor_estate", "领主庄园", "Medieval")
                };

                var res1 = engine.AppendAiAdditions(v1, batch1, "batch_001", units);
                Assert.True(res1.Changed);
                Assert.Equal(2, res1.Version);
                Assert.Equal(4, res1.AddedTerms);
                Assert.Equal(0, res1.AddedConflicts);
                Assert.Equal(0, res1.Unchanged);
                Assert.Empty(res1.Conflicts);
                Assert.Null(engine.LastAppendError);
                Assert.Equal(0, engine.LastAppendSkipped);

                var doc2 = engine.LoadOrCreate(pkg);
                Assert.Equal(2, doc2.Version);
                Assert.Equal(4, doc2.Terms.Count);
                Assert.Empty(doc2.Conflicts);
                Assert.Equal(v1.ContentHash, doc2.PreviousContentHash);
                Assert.NotEqual(v1.ContentHash, doc2.ContentHash);
                Assert.Equal(doc2.ContentHash, GlossaryEngine.ComputeContentHash(doc2));
                Assert.All(doc2.Terms, t =>
                {
                    Assert.Equal(GlossaryStatuses.Candidate, t.Status);
                    Assert.Equal("ai", t.CreatedBy);
                    Assert.Equal(2, t.FirstSeenVersion);
                    Assert.Equal(2, t.LastConfirmedVersion);
                    Assert.False(t.HumanModified);
                    Assert.Equal(pkg, t.ModPackageId);
                    Assert.Equal(RcleIds.TermId(pkg, t.SourceTerm, t.SenseId), t.TermId);
                    Assert.NotNull(t.Examples);
                    Assert.NotNull(t.SourceEvidence);
                });

                var knight = GlossaryTestKit.Find(doc2, "Knight", "feudal_knight");
                Assert.NotNull(knight);
                Assert.Equal("骑士", knight.TargetTerm);
                Assert.Equal("受封骑士", knight.Definition);
                Assert.Equal(0.9, knight.Confidence);
                Assert.Contains("gloss:knight", knight.SourceEvidence);
                Assert.Contains("batch_001", knight.SourceEvidence);
                Assert.Contains("batch_001:u_knight", knight.SourceEvidence);
                Assert.DoesNotContain("batch_001:u_manor", knight.SourceEvidence);

                var changes2 = GlossaryTestKit.ChangesFor(doc2, 2);
                Assert.Equal(4, changes2.Count);
                Assert.All(changes2, c =>
                {
                    Assert.Equal("ai", c.Actor);
                    Assert.Equal("ai.add", c.Operation);
                    Assert.Equal("batch_001", c.BatchId);
                    Assert.Equal(2, c.Version);
                    Assert.Null(c.PreviousTarget);
                    Assert.Null(c.PreviousStatus);
                    Assert.Equal(GlossaryStatuses.Candidate, c.NewStatus);
                    Assert.False(string.IsNullOrEmpty(c.NewTarget));
                });
                Assert.Equal(new[] { "Lord", "Knight", "Squire", "Manor" }, changes2.Select(c => c.SourceTerm).ToArray());

                // v2 保存后 v1 文件字节与哈希不变。
                Assert.Equal(v1Bytes, File.ReadAllBytes(v1Path));
                Assert.Equal(v1Sha, RcleHashing.Sha256FileHex(v1Path));
                string v2Path = GlossaryTestKit.VersionPath(ws, pkg, 2);
                byte[] v2Bytes = File.ReadAllBytes(v2Path);
                string v2Sha = RcleHashing.Sha256FileHex(v2Path);

                // ---- 第二批：新增 Fief/Vassal/Dynasty，并提议修改已存在的 Knight（同 sense 不同 target）
                var batch2 = new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Fief", "封地", "fief_land", "封地", "Medieval"),
                    GlossaryTestKit.Add("Vassal", "封臣", "vassal_person", "封臣", "Medieval"),
                    GlossaryTestKit.Add("Dynasty", "王朝", "dynasty_house", "王朝", "Medieval"),
                    GlossaryTestKit.Add("Knight", "骑士团", "feudal_knight", "受封骑士", "Medieval", confidence: 0.7)
                };
                var res2 = engine.AppendAiAdditions(doc2, batch2, "batch_002", null);
                Assert.True(res2.Changed);
                Assert.Equal(3, res2.Version);
                Assert.Equal(3, res2.AddedTerms);
                Assert.Equal(1, res2.AddedConflicts);
                Assert.Equal(0, res2.Unchanged);
                Assert.Single(res2.Conflicts);

                var doc3 = engine.LoadOrCreate(pkg);
                Assert.Equal(3, doc3.Version);
                Assert.Equal(7, doc3.Terms.Count);
                Assert.Single(doc3.Conflicts);
                Assert.Equal(doc2.ContentHash, doc3.PreviousContentHash);
                Assert.NotEqual(doc2.ContentHash, doc3.ContentHash);
                Assert.Equal(doc3.ContentHash, GlossaryEngine.ComputeContentHash(doc3));

                // 旧 Knight 完全不变：target / definition / confidence / status / updatedAt / evidence / version 字段。
                var knightBefore = GlossaryTestKit.Find(doc2, "Knight", "feudal_knight");
                var knightAfter = GlossaryTestKit.Find(doc3, "Knight", "feudal_knight");
                Assert.Equal("骑士", knightAfter.TargetTerm);
                Assert.Equal("受封骑士", knightAfter.Definition);
                Assert.Equal(0.9, knightAfter.Confidence);
                Assert.Equal(GlossaryStatuses.Candidate, knightAfter.Status);
                Assert.Equal(2, knightAfter.LastConfirmedVersion);
                Assert.Equal(knightBefore.UpdatedAtUtc, knightAfter.UpdatedAtUtc);
                Assert.Equal(GlossaryTestKit.Json(knightBefore), GlossaryTestKit.Json(knightAfter));

                var conflict = Assert.Single(doc3.Conflicts);
                Assert.Equal(conflict.ConflictId, res2.Conflicts[0].ConflictId);
                Assert.Equal(conflict.ProposedTarget, res2.Conflicts[0].ProposedTarget);
                Assert.Equal(RcleIds.ConflictId(pkg, "Knight", "feudal_knight", "骑士团", 3), conflict.ConflictId);
                Assert.Equal(pkg, conflict.ModPackageId);
                Assert.Equal("Knight", conflict.SourceTerm);
                Assert.Equal("feudal_knight", conflict.SenseId);
                Assert.Equal(knight.TermId, conflict.ExistingTermId);
                Assert.Equal("骑士", conflict.ExistingTarget);
                Assert.Equal("骑士团", conflict.ProposedTarget);
                Assert.Equal("受封骑士", conflict.ProposedDefinition);
                Assert.Equal("Medieval", conflict.ProposedDomain);
                Assert.Equal(0.7, conflict.ProposedConfidence);
                Assert.Equal("batch_002", conflict.BatchId);
                Assert.False(string.IsNullOrEmpty(conflict.CreatedAtUtc));
                Assert.Equal("Open", conflict.Status);
                Assert.Equal(3, conflict.Version);
                Assert.Null(conflict.Resolution);
                Assert.Null(conflict.ResolvedBy);
                Assert.Null(conflict.ResolvedAtUtc);

                // 新条目全部来自第二批，FirstSeenVersion=3。
                foreach (string source in new[] { "Fief", "Vassal", "Dynasty" })
                {
                    var added = doc3.Terms.Single(t => t.SourceTerm == source);
                    Assert.Equal(3, added.FirstSeenVersion);
                    Assert.Equal(GlossaryStatuses.Candidate, added.Status);
                }

                var changes3 = GlossaryTestKit.ChangesFor(doc3, 3);
                Assert.Equal(4, changes3.Count);
                Assert.Equal(3, changes3.Count(c => c.Operation == "ai.add"));
                var conflictChange = Assert.Single(changes3, c => c.Operation == "ai.conflict");
                Assert.Equal("ai", conflictChange.Actor);
                Assert.Equal("batch_002", conflictChange.BatchId);
                Assert.Equal(knight.TermId, conflictChange.TermId);
                Assert.Equal("Knight", conflictChange.SourceTerm);
                Assert.Equal("feudal_knight", conflictChange.SenseId);
                Assert.Equal("骑士", conflictChange.PreviousTarget);
                Assert.Equal("骑士", conflictChange.NewTarget);
                Assert.Equal(GlossaryStatuses.Candidate, conflictChange.PreviousStatus);
                Assert.Equal(GlossaryStatuses.Candidate, conflictChange.NewStatus);
                Assert.Contains(conflict.ConflictId, conflictChange.Note);
                Assert.Contains("proposedTarget=骑士团", conflictChange.Note);

                // 更早版本文件逐字节不变。
                Assert.Equal(v1Bytes, File.ReadAllBytes(v1Path));
                Assert.Equal(v1Sha, RcleHashing.Sha256FileHex(v1Path));
                Assert.Equal(v2Bytes, File.ReadAllBytes(v2Path));
                Assert.Equal(v2Sha, RcleHashing.Sha256FileHex(v2Path));

                // 重新打开 store：当前版本=最新 v3，版本与审计完整。
                var reopenedStore = GlossaryTestKit.NewStore(ws);
                Assert.Equal(new List<int> { 1, 2, 3 }, reopenedStore.ListVersions(pkg));
                var reopened = reopenedStore.LoadCurrent(pkg);
                Assert.Equal(3, reopened.Version);
                Assert.Equal(7, reopened.Terms.Count);
                Assert.Single(reopened.Conflicts);
                Assert.Equal("骑士", GlossaryTestKit.Find(reopened, "Knight", "feudal_knight").TargetTerm);
                Assert.Equal(9, reopened.ChangeLog.Count);
                var log = reopenedStore.LoadLog(pkg);
                Assert.Equal(9, log.Count);
                Assert.Equal(1, log.Count(c => c.Operation == "initialize"));
                Assert.Equal(7, log.Count(c => c.Operation == "ai.add"));
                Assert.Equal(1, log.Count(c => c.Operation == "ai.conflict"));
                Assert.Equal(new List<int> { 1, 2, 3 }, reopenedStore.ListVersions(pkg));
            }
        }

        [Fact]
        public void AppendAiAdditions_SameTargetIsUnchanged_AndOpenConflictDeduplicates()
        {
            using (var ws = new TestWorkspace())
            {
                var engine = GlossaryTestKit.NewEngine(ws);
                const string pkg = "test.unchanged";
                var v1 = GlossaryTestKit.NewInitialized(ws, pkg, out engine);
                var res1 = engine.AppendAiAdditions(v1, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Knight", "骑士", "feudal_knight", "受封骑士", confidence: 0.9, evidence: new[] { "ev1" })
                }, "batch_001");
                Assert.True(res1.Changed);
                var doc2 = engine.LoadOrCreate(pkg);
                var knightBefore = GlossaryTestKit.Copy(GlossaryTestKit.Find(doc2, "Knight", "feudal_knight"));

                // 同 (source, sense) 同 target：完全 unchanged —— 不更新定义/置信度/证据/LastConfirmedVersion，不升版本。
                var same = engine.AppendAiAdditions(doc2, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Knight", "骑士", "feudal_knight", "完全不同的定义", confidence: 0.1, evidence: new[] { "brand-new-evidence" })
                }, "batch_002");
                Assert.False(same.Changed);
                Assert.Equal(2, same.Version);
                Assert.Equal(1, same.Unchanged);
                Assert.Equal(0, same.AddedTerms);
                Assert.Equal(0, same.AddedConflicts);
                Assert.Empty(same.Conflicts);
                Assert.Equal(new List<int> { 1, 2 }, engine.Store.ListVersions(pkg));
                var still = GlossaryTestKit.Find(engine.LoadOrCreate(pkg), "Knight", "feudal_knight");
                Assert.Equal(GlossaryTestKit.Json(knightBefore), GlossaryTestKit.Json(still));
                Assert.Equal("受封骑士", still.Definition);
                Assert.DoesNotContain("brand-new-evidence", still.SourceEvidence);
                Assert.Equal(2, still.LastConfirmedVersion);

                // 第一次不同 target → 建 Open 冲突并升版本。
                var c1 = engine.AppendAiAdditions(doc2, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Knight", "骑士团", "feudal_knight")
                }, "batch_002");
                Assert.True(c1.Changed);
                Assert.Equal(3, c1.Version);
                Assert.Equal(1, c1.AddedConflicts);
                Assert.Equal(0, c1.AddedTerms);
                Assert.Equal(0, c1.Unchanged);
                var doc3 = engine.LoadOrCreate(pkg);
                Assert.Single(doc3.Conflicts);
                string conflictId = c1.Conflicts[0].ConflictId;

                // 重复同一冲突（同 source/sense/proposedTarget 且该冲突仍 Open）→ 不重复加、不升版本。
                var c2 = engine.AppendAiAdditions(doc3, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Knight", "骑士团", "feudal_knight", "另一段说明", confidence: 0.2)
                }, "batch_003");
                Assert.False(c2.Changed);
                Assert.Equal(3, c2.Version);
                Assert.Equal(1, c2.Unchanged);
                Assert.Equal(0, c2.AddedConflicts);
                Assert.Empty(c2.Conflicts);
                Assert.Single(engine.LoadOrCreate(pkg).Conflicts);
                Assert.Equal(new List<int> { 1, 2, 3 }, engine.Store.ListVersions(pkg));
                Assert.Contains(engine.LastAppendWarnings, w => w.Contains("DuplicateOpenConflict"));

                // 同 sense 但另一个 target → 另一条独立冲突。
                var c3 = engine.AppendAiAdditions(doc3, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Knight", "骑士队长", "feudal_knight")
                }, "batch_003");
                Assert.True(c3.Changed);
                Assert.Equal(4, c3.Version);
                Assert.Equal(1, c3.AddedConflicts);
                var doc4 = engine.LoadOrCreate(pkg);
                Assert.Equal(2, doc4.Conflicts.Count);
                Assert.Contains(doc4.Conflicts, c => c.ConflictId == conflictId && c.ProposedTarget == "骑士团" && c.Status == "Open");
                Assert.Contains(doc4.Conflicts, c => c.ProposedTarget == "骑士队长" && c.Status == "Open");
                Assert.Equal("骑士", GlossaryTestKit.Find(doc4, "Knight", "feudal_knight").TargetTerm);
                Assert.Equal(new[] { 3, 4 }, doc4.Conflicts.Select(c => c.Version).OrderBy(v => v).ToArray());
            }
        }

        [Fact]
        public void AppendAiAdditions_CleansData_ClampsConfidence_AndNeverThrows()
        {
            using (var ws = new TestWorkspace())
            {
                var engine = GlossaryTestKit.NewEngine(ws);
                const string pkg = "test.clean";
                var v1 = GlossaryTestKit.NewInitialized(ws, pkg, out engine);
                var additions = new List<GlossaryAddition>
                {
                    null,
                    GlossaryTestKit.Add("", "空源", "s1"),
                    GlossaryTestKit.Add("A", ""),
                    GlossaryTestKit.Add("   ", "空白源", "s2"),
                    GlossaryTestKit.Add("B", "   "),
                    GlossaryTestKit.Add("ValidOne", "有效一", "sense_one", "def", confidence: 5.0, evidence: new[] { " e1 ", "e1", "" }, examples: new[] { " ex ", "ex" }),
                    GlossaryTestKit.Add("ValidTwo", "有效二", "sense_two", null, null, null, confidence: double.NaN),
                    GlossaryTestKit.Add("ValidThree", "有效三", "sense_three", definition: null, confidence: -2.0),
                    GlossaryTestKit.Add("ValidFour", "有效四", "sense_four", confidence: double.PositiveInfinity)
                };
                var res = engine.AppendAiAdditions(v1, additions, "batch_clean");
                Assert.True(res.Changed);
                Assert.Equal(2, res.Version);
                Assert.Equal(4, res.AddedTerms);
                Assert.Equal(0, res.AddedConflicts);
                Assert.Equal(0, res.Unchanged);
                Assert.Equal(5, engine.LastAppendSkipped);
                Assert.True(engine.LastAppendWarnings.Count >= 5);
                Assert.Null(engine.LastAppendError);

                var doc2 = engine.LoadOrCreate(pkg);
                Assert.Equal(4, doc2.Terms.Count);
                var one = GlossaryTestKit.Find(doc2, "ValidOne", "sense_one");
                Assert.Equal(1.0, one.Confidence);
                Assert.Equal("def", one.Definition);
                Assert.Equal("有效一", one.TargetTerm);
                Assert.Single(one.Examples);
                Assert.Equal("ex", one.Examples[0]);
                Assert.Equal(new[] { "e1", "batch_clean" }, one.SourceEvidence.ToArray());
                Assert.Equal(0.0, GlossaryTestKit.Find(doc2, "ValidTwo", "sense_two").Confidence);
                Assert.Equal(0.0, GlossaryTestKit.Find(doc2, "ValidThree", "sense_three").Confidence);
                Assert.Equal(1.0, GlossaryTestKit.Find(doc2, "ValidFour", "sense_four").Confidence);
                Assert.All(doc2.Terms, t =>
                {
                    Assert.NotNull(t.Definition);
                    Assert.NotNull(t.Domain);
                    Assert.NotNull(t.UsageCondition);
                    Assert.NotNull(t.Examples);
                    Assert.NotNull(t.SourceEvidence);
                });

                // 只有坏数据：不保存、不升版本，计数与警告可见。
                var onlyBad = engine.AppendAiAdditions(doc2, new List<GlossaryAddition> { null, GlossaryTestKit.Add("", "x") }, "batch_bad");
                Assert.False(onlyBad.Changed);
                Assert.Equal(2, onlyBad.Version);
                Assert.Equal(2, engine.LastAppendSkipped);
                Assert.True(engine.LastAppendWarnings.Count >= 2);
                Assert.Equal(new List<int> { 1, 2 }, engine.Store.ListVersions(pkg));

                // current==null → 不抛，返回安全的 Changed=false / Version=0，并记录警告。
                var nullDoc = engine.AppendAiAdditions(null, additions, "batch_null");
                Assert.False(nullDoc.Changed);
                Assert.Equal(0, nullDoc.Version);
                Assert.Equal(0, nullDoc.AddedTerms);
                Assert.Equal(0, nullDoc.AddedConflicts);
                Assert.Empty(nullDoc.Conflicts);
                Assert.NotEmpty(engine.LastAppendWarnings);

                // additions==null → 不抛、不升版本。
                var nullAdds = engine.AppendAiAdditions(doc2, null, "batch_null");
                Assert.False(nullAdds.Changed);
                Assert.Equal(2, nullAdds.Version);
                Assert.Equal(0, nullAdds.Unchanged);
                Assert.Empty(nullAdds.Conflicts);

                // 缺失 ModPackageId / 负版本号 / 坏 batchUnits → 不抛、不保存。
                var noPkg = engine.AppendAiAdditions(new GlossaryDocument { Version = 1, ModPackageId = "" }, new List<GlossaryAddition> { GlossaryTestKit.Add("X", "叉", "x") }, "b");
                Assert.False(noPkg.Changed);
                Assert.Equal(1, noPkg.Version);
                Assert.NotEmpty(engine.LastAppendWarnings);
                var negative = engine.AppendAiAdditions(new GlossaryDocument { Version = -3, ModPackageId = pkg }, new List<GlossaryAddition> { GlossaryTestKit.Add("X", "叉", "x") }, "b");
                Assert.False(negative.Changed);
                Assert.Equal(-3, negative.Version);
                var withBadUnits = engine.AppendAiAdditions(doc2, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Ward", "守卫", "ward_sense")
                }, "batch_units", new TranslationUnit[] { null, new TranslationUnit { Id = null, SourceText = null } });
                Assert.True(withBadUnits.Changed);
                Assert.Equal(3, withBadUnits.Version);
                Assert.Equal(1, withBadUnits.AddedTerms);
                Assert.Equal(new List<int> { 1, 2, 3 }, engine.Store.ListVersions(pkg));
            }
        }

        [Fact]
        public void AppendAiAdditions_MissingSenseId_UsesStableGeneratedSense()
        {
            using (var ws = new TestWorkspace())
            {
                var engine = GlossaryTestKit.NewEngine(ws);
                const string pkg = "test.sense";
                var v1 = GlossaryTestKit.NewInitialized(ws, pkg, out engine);
                string definition = "An instruction to be obeyed.";
                var a1 = GlossaryTestKit.Add("Order", "命令", null, definition);
                var res1 = engine.AppendAiAdditions(v1, new List<GlossaryAddition> { a1 }, "batch_001");
                Assert.True(res1.Changed);
                Assert.Equal(2, res1.Version);
                Assert.Equal(1, res1.AddedTerms);
                var doc2 = engine.LoadOrCreate(pkg);
                var term = Assert.Single(doc2.Terms);
                Assert.StartsWith("sense_", term.SenseId);
                Assert.Equal(GlossaryEngine.ResolveSenseId("Order", "", definition), term.SenseId);
                Assert.Equal(GlossaryEngine.ResolveSenseId(" Order ", null, "  an instruction to be obeyed. "), term.SenseId);
                Assert.Equal(RcleIds.TermId(pkg, "Order", term.SenseId), term.TermId);

                // 同 source + 同 definition 但 sense 被省略 → 同一 sense、同 target → unchanged。
                var res2 = engine.AppendAiAdditions(doc2, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("ORDER", "命令", "  ", "  An instruction to be obeyed.  ")
                }, "batch_002");
                Assert.False(res2.Changed);
                Assert.Equal(2, res2.Version);
                Assert.Equal(1, res2.Unchanged);
                Assert.Equal(new List<int> { 1, 2 }, engine.Store.ListVersions(pkg));

                // 同 source + 同 definition（空 sense）但不同 target → 冲突，不新增 sense。
                var res3 = engine.AppendAiAdditions(doc2, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Order", "秩序", null, definition)
                }, "batch_003");
                Assert.True(res3.Changed);
                Assert.Equal(3, res3.Version);
                Assert.Equal(0, res3.AddedTerms);
                Assert.Equal(1, res3.AddedConflicts);
                var doc3 = engine.LoadOrCreate(pkg);
                Assert.Single(doc3.Terms);
                Assert.Single(doc3.Conflicts);
                Assert.Equal(term.SenseId, doc3.Conflicts[0].SenseId);
                Assert.Equal("命令", doc3.Conflicts[0].ExistingTarget);

                // 同 source 但 definition 不同（空 sense）→ 生成另一个 sense，追加新 Candidate，不冲突。
                var res4 = engine.AppendAiAdditions(doc3, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Order", "秩序", null, "A stable social arrangement.")
                }, "batch_004");
                Assert.True(res4.Changed);
                Assert.Equal(4, res4.Version);
                Assert.Equal(1, res4.AddedTerms);
                Assert.Equal(0, res4.AddedConflicts);
                var doc4 = engine.LoadOrCreate(pkg);
                Assert.Equal(2, doc4.Terms.Count);
                Assert.Equal(2, doc4.Terms.Select(t => t.SenseId).Distinct().Count());
                Assert.All(doc4.Terms, t => Assert.StartsWith("sense_", t.SenseId));
                Assert.All(doc4.Terms, t => Assert.Equal(RcleIds.TermId(pkg, "Order", t.SenseId), t.TermId));
            }
        }

        [Fact]
        public void AppendAiAdditions_LockedApprovedAndHumanModifiedTerms_AreNeverChanged()
        {
            using (var ws = new TestWorkspace())
            {
                var engine = GlossaryTestKit.NewEngine(ws);
                const string pkg = "test.protected";
                var v1 = GlossaryTestKit.NewInitialized(ws, pkg, out engine);
                var add = engine.AppendAiAdditions(v1, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Knight", "骑士", "feudal_knight", "受封骑士"),
                    GlossaryTestKit.Add("Lord", "领主", "feudal_lord", "封建领主"),
                    GlossaryTestKit.Add("Steward", "管家", "steward_sense", "庄园管家"),
                    GlossaryTestKit.Add("Castle", "城堡", "castle_sense", "石制城堡")
                }, "batch_001");
                Assert.True(add.Changed);
                var doc2 = engine.LoadOrCreate(pkg);
                string knightId = GlossaryTestKit.Find(doc2, "Knight", "feudal_knight").TermId;
                string lordId = GlossaryTestKit.Find(doc2, "Lord", "feudal_lord").TermId;
                string stewardId = GlossaryTestKit.Find(doc2, "Steward", "steward_sense").TermId;
                string castleId = GlossaryTestKit.Find(doc2, "Castle", "castle_sense").TermId;

                var doc3 = engine.LockTerm(doc2, knightId, "alice");
                Assert.Equal(3, doc3.Version);
                Assert.Equal(GlossaryStatuses.Locked, GlossaryTestKit.Find(doc3, "Knight", "feudal_knight").Status);
                var doc4 = engine.ApproveTerm(doc3, lordId, "alice");
                Assert.Equal(4, doc4.Version);
                Assert.Equal(GlossaryStatuses.Approved, GlossaryTestKit.Find(doc4, "Lord", "feudal_lord").Status);
                // HumanModified + Locked：人工修改已有条目。
                var doc5 = engine.EditTerm(doc4, stewardId, "alice", newTargetTerm: "总管", lockAfterEdit: true);
                Assert.Equal(5, doc5.Version);
                var steward = GlossaryTestKit.Find(doc5, "Steward", "steward_sense");
                Assert.Equal("总管", steward.TargetTerm);
                Assert.Equal(GlossaryStatuses.Locked, steward.Status);
                Assert.True(steward.HumanModified);
                // HumanModified 但仍是 Candidate（未 lockAfterEdit）：AI 同样不得改。
                var doc6 = engine.EditTerm(doc5, castleId, "alice", newDefinition: "人工补充的城堡定义");
                Assert.Equal(6, doc6.Version);
                var castle = GlossaryTestKit.Find(doc6, "Castle", "castle_sense");
                Assert.Equal(GlossaryStatuses.Candidate, castle.Status);
                Assert.True(castle.HumanModified);
                Assert.Equal("城堡", castle.TargetTerm);
                Assert.Equal("人工补充的城堡定义", castle.Definition);

                string termsBefore = GlossaryTestKit.Json(doc6.Terms);
                var res = engine.AppendAiAdditions(doc6, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Knight", "骑士团", "feudal_knight", "改定义", confidence: 0.1),
                    GlossaryTestKit.Add("Lord", "领主大人", "feudal_lord", "改定义"),
                    GlossaryTestKit.Add("Steward", "大管家", "steward_sense", "改定义"),
                    GlossaryTestKit.Add("Castle", "堡垒", "castle_sense", "改定义")
                }, "batch_002");
                Assert.True(res.Changed);
                Assert.Equal(7, res.Version);
                Assert.Equal(0, res.AddedTerms);
                Assert.Equal(4, res.AddedConflicts);
                Assert.Equal(0, res.Unchanged);
                Assert.Equal(4, res.Conflicts.Count);

                var doc7 = engine.LoadOrCreate(pkg);
                // 所有旧条目逐字段完全不变（状态/译文/定义/证据/时间戳/版本）。
                Assert.Equal(termsBefore, GlossaryTestKit.Json(doc7.Terms));
                Assert.Equal(GlossaryStatuses.Locked, GlossaryTestKit.Find(doc7, "Knight", "feudal_knight").Status);
                Assert.Equal("骑士", GlossaryTestKit.Find(doc7, "Knight", "feudal_knight").TargetTerm);
                Assert.Equal(GlossaryStatuses.Approved, GlossaryTestKit.Find(doc7, "Lord", "feudal_lord").Status);
                Assert.Equal("领主", GlossaryTestKit.Find(doc7, "Lord", "feudal_lord").TargetTerm);
                Assert.Equal("总管", GlossaryTestKit.Find(doc7, "Steward", "steward_sense").TargetTerm);
                Assert.Equal("城堡", GlossaryTestKit.Find(doc7, "Castle", "castle_sense").TargetTerm);
                Assert.Equal(4, doc7.Conflicts.Count);
                Assert.All(doc7.Conflicts, c => Assert.Equal("Open", c.Status));

                var knightConflict = doc7.Conflicts.Single(c => c.SourceTerm == "Knight");
                Assert.Equal(knightId, knightConflict.ExistingTermId);
                Assert.Equal("骑士", knightConflict.ExistingTarget);
                Assert.Equal("骑士团", knightConflict.ProposedTarget);
                Assert.Equal(7, knightConflict.Version);
                var castleConflict = doc7.Conflicts.Single(c => c.SourceTerm == "Castle");
                Assert.Equal(castleId, castleConflict.ExistingTermId);
                Assert.Equal("城堡", castleConflict.ExistingTarget);
                Assert.Equal("堡垒", castleConflict.ProposedTarget);

                // 同一 target 对受保护条目 → unchanged，不升版本。
                var same = engine.AppendAiAdditions(doc7, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Knight", "骑士", "feudal_knight"),
                    GlossaryTestKit.Add("Lord", "领主", "feudal_lord"),
                    GlossaryTestKit.Add("Steward", "总管", "steward_sense"),
                    GlossaryTestKit.Add("Castle", "城堡", "castle_sense")
                }, "batch_003");
                Assert.False(same.Changed);
                Assert.Equal(7, same.Version);
                Assert.Equal(4, same.Unchanged);
                Assert.Equal(termsBefore, GlossaryTestKit.Json(engine.LoadOrCreate(pkg).Terms));
                Assert.Equal(new List<int> { 1, 2, 3, 4, 5, 6, 7 }, engine.Store.ListVersions(pkg));
            }
        }

        [Fact]
        public void AppendAiAdditions_DeprecatedTerm_IsNotRevived_ProducesAuditConflict()
        {
            using (var ws = new TestWorkspace())
            {
                var engine = GlossaryTestKit.NewEngine(ws);
                const string pkg = "test.deprecated";
                var v1 = GlossaryTestKit.NewInitialized(ws, pkg, out engine);
                var res1 = engine.AppendAiAdditions(v1, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Knight", "骑士", "feudal_knight", "受封骑士")
                }, "batch_001");
                Assert.True(res1.Changed);
                var doc2 = engine.LoadOrCreate(pkg);
                string termId = GlossaryTestKit.Find(doc2, "Knight", "feudal_knight").TermId;
                var doc3 = engine.DeprecateTerm(doc2, termId, "alice", "obsolete in this mod");
                Assert.Equal(3, doc3.Version);
                Assert.Equal(GlossaryStatuses.Deprecated, GlossaryTestKit.Find(doc3, "Knight", "feudal_knight").Status);
                string termsBefore = GlossaryTestKit.Json(doc3.Terms);

                // Deprecated 条目：即使 AI 提议相同 target 也不复活 → 建 Open 冲突，旧条目完全不变。
                var res2 = engine.AppendAiAdditions(doc3, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Knight", "骑士", "feudal_knight", "受封骑士")
                }, "batch_002");
                Assert.True(res2.Changed);
                Assert.Equal(4, res2.Version);
                Assert.Equal(0, res2.AddedTerms);
                Assert.Equal(1, res2.AddedConflicts);
                Assert.Equal(0, res2.Unchanged);
                var doc4 = engine.LoadOrCreate(pkg);
                Assert.Equal(termsBefore, GlossaryTestKit.Json(doc4.Terms));
                var conflict = Assert.Single(doc4.Conflicts);
                Assert.Equal(termId, conflict.ExistingTermId);
                Assert.Equal("骑士", conflict.ExistingTarget);
                Assert.Equal("骑士", conflict.ProposedTarget);
                Assert.Equal("Open", conflict.Status);
                Assert.Equal(4, conflict.Version);
                Assert.Equal("batch_002", conflict.BatchId);
                var depChange = Assert.Single(GlossaryTestKit.ChangesFor(doc4, 4));
                Assert.Equal("ai.conflict", depChange.Operation);
                Assert.Equal("ai", depChange.Actor);
                Assert.Equal("Deprecated", depChange.PreviousStatus);
                Assert.Equal("Deprecated", depChange.NewStatus);
                Assert.Equal("骑士", depChange.PreviousTarget);
                Assert.Equal("骑士", depChange.NewTarget);
                Assert.Equal(termId, depChange.TermId);
                Assert.Contains(conflict.ConflictId, depChange.Note);
                Assert.Contains("Deprecated", depChange.Note);

                // 重复提议同一冲突 → unchanged、不重复登记。
                var res3 = engine.AppendAiAdditions(doc4, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Knight", "骑士", "feudal_knight")
                }, "batch_003");
                Assert.False(res3.Changed);
                Assert.Equal(4, res3.Version);
                Assert.Equal(1, res3.Unchanged);
                Assert.Single(engine.LoadOrCreate(pkg).Conflicts);

                // 不同 target 的提议 → 第二条冲突；Deprecated 条目仍未改变。
                var res4 = engine.AppendAiAdditions(doc4, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Knight", "骑士团", "feudal_knight")
                }, "batch_003");
                Assert.True(res4.Changed);
                Assert.Equal(5, res4.Version);
                Assert.Equal(1, res4.AddedConflicts);
                var doc5 = engine.LoadOrCreate(pkg);
                Assert.Equal(2, doc5.Conflicts.Count);
                Assert.Equal(termsBefore, GlossaryTestKit.Json(doc5.Terms));
                Assert.Equal(GlossaryStatuses.Deprecated, GlossaryTestKit.Find(doc5, "Knight", "feudal_knight").Status);
            }
        }

        [Fact]
        public void AppendAiAdditions_VersionZero_WithValidAdditions_CreatesV1()
        {
            using (var ws = new TestWorkspace())
            {
                var engine = GlossaryTestKit.NewEngine(ws);
                const string pkg = "test.direct.v1";
                var v0 = engine.LoadOrCreate(pkg);
                Assert.Equal(0, v0.Version);

                var res = engine.AppendAiAdditions(v0, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Knight", "骑士", "feudal_knight", "受封骑士")
                }, "batch_001", new[] { ws.MakeUnit(pkg, "k", "The Knight rides.", "u_k") });
                Assert.True(res.Changed);
                Assert.Equal(1, res.Version);
                Assert.Equal(1, res.AddedTerms);
                var doc = engine.LoadOrCreate(pkg);
                Assert.Equal(1, doc.Version);
                Assert.Equal("", doc.PreviousContentHash);
                Assert.False(string.IsNullOrEmpty(doc.CreatedAtUtc));
                var term = Assert.Single(doc.Terms);
                Assert.Equal(1, term.FirstSeenVersion);
                Assert.Equal(1, term.LastConfirmedVersion);
                var onlyChange = Assert.Single(doc.ChangeLog);
                Assert.Equal("ai.add", onlyChange.Operation);
                Assert.Equal(1, onlyChange.Version);
                Assert.Equal("batch_001:u_k", term.SourceEvidence.Single(e => e.StartsWith("batch_001:")));
                Assert.Equal(new List<int> { 1 }, engine.Store.ListVersions(pkg));
                Assert.Single(engine.Store.LoadLog(pkg));

                // 已有 v1 后 EnsureInitialVersion 不重复建版本。
                Assert.Same(doc, engine.EnsureInitialVersion(doc));
                Assert.Equal(new List<int> { 1 }, engine.Store.ListVersions(pkg));

                // 空请求不会自动建 v1。
                var other = engine.LoadOrCreate("test.direct.empty");
                var noop = engine.AppendAiAdditions(other, new List<GlossaryAddition>(), "batch_001");
                Assert.False(noop.Changed);
                Assert.Equal(0, noop.Version);
                Assert.Empty(engine.Store.ListVersions("test.direct.empty"));
            }
        }

        [Fact]
        public void AppendAiAdditions_BatchUnits_AddEvidence_WithoutDroppingUnrelatedAdditions()
        {
            using (var ws = new TestWorkspace())
            {
                var engine = GlossaryTestKit.NewEngine(ws);
                const string pkg = "test.evidence";
                var v1 = GlossaryTestKit.NewInitialized(ws, pkg, out engine);
                var unitA = ws.MakeUnit(pkg, "a", "The Knight guards the keep.", "u_a");
                var unitB = ws.MakeUnit(pkg, "b", "A lonely tree.", "u_b");
                var otherModUnit = ws.MakeUnit("other.mod", "c", "The Knight from another mod.", "u_other");
                var noId = new TranslationUnit { Id = "", ModPackageId = pkg, SourceText = "Knight" };

                var res = engine.AppendAiAdditions(v1, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Knight", "骑士", "knight_sense", "def", evidence: new[] { "ai-evidence" }),
                    GlossaryTestKit.Add("Dragon", "龙", "dragon_sense", "A great winged lizard.")
                }, "batch_ev", new TranslationUnit[] { unitA, unitB, null, otherModUnit, noId });
                Assert.True(res.Changed);
                Assert.Equal(2, res.AddedTerms);
                var doc2 = engine.LoadOrCreate(pkg);
                var knight = GlossaryTestKit.Find(doc2, "Knight", "knight_sense");
                Assert.Contains("ai-evidence", knight.SourceEvidence);
                Assert.Contains("batch_ev", knight.SourceEvidence);
                Assert.Contains("batch_ev:u_a", knight.SourceEvidence);
                Assert.DoesNotContain("batch_ev:u_b", knight.SourceEvidence);
                Assert.DoesNotContain("batch_ev:u_other", knight.SourceEvidence);

                // 完全不相关的 addition 不被剔除，只缺 unit 证据。
                var dragon = GlossaryTestKit.Find(doc2, "Dragon", "dragon_sense");
                Assert.NotNull(dragon);
                Assert.Contains("batch_ev", dragon.SourceEvidence);
                Assert.DoesNotContain("batch_ev:u_a", dragon.SourceEvidence);
                Assert.DoesNotContain("batch_ev:u_b", dragon.SourceEvidence);
            }
        }

        [Fact]
        public void AppendAiAdditions_NormalizesSourceTargetSenseAndPackageKeys()
        {
            using (var ws = new TestWorkspace())
            {
                var engine = GlossaryTestKit.NewEngine(ws);
                var v0 = new GlossaryDocument { Version = 0, ModPackageId = " Test.Normalize " };
                var res = engine.AppendAiAdditions(v0, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("  Order ", " 命令 ", " Command ", definition: " def ", domain: " medieval ")
                }, "batch_001");
                Assert.True(res.Changed);
                Assert.Equal(1, res.Version);
                var doc = engine.LoadOrCreate("test.normalize");
                Assert.Equal(1, doc.Version);
                Assert.Equal("test.normalize", doc.ModPackageId);
                var term = Assert.Single(doc.Terms);
                Assert.Equal("Order", term.SourceTerm);
                Assert.Equal("命令", term.TargetTerm);
                Assert.Equal("command", term.SenseId);
                Assert.Equal("def", term.Definition);
                Assert.Equal("medieval", term.Domain);
                Assert.Equal("test.normalize", term.ModPackageId);
                Assert.Equal(RcleIds.TermId("TEST.NORMALIZE", "ORDER", "COMMAND"), term.TermId);

                // 大小写/空白不同的同 key 同 target → unchanged；不同 target → 冲突。
                var same = engine.AppendAiAdditions(doc, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("ORDER", "命令", "COMMAND")
                }, "batch_002");
                Assert.False(same.Changed);
                Assert.Equal(1, same.Unchanged);
                var diff = engine.AppendAiAdditions(doc, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("oRdEr", "订单", "command")
                }, "batch_002");
                Assert.True(diff.Changed);
                Assert.Equal(2, diff.Version);
                Assert.Equal(1, diff.AddedConflicts);
                var doc2 = engine.LoadOrCreate("test.normalize");
                Assert.Single(doc2.Terms);
                Assert.Equal("命令", doc2.Terms[0].TargetTerm);
                Assert.Single(doc2.Conflicts);
                Assert.Equal(term.TermId, doc2.Conflicts[0].ExistingTermId);
            }
        }
    }
}
