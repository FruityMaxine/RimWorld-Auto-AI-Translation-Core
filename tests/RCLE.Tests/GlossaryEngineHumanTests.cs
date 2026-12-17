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
    public class GlossaryEngineHumanTests
    {
        [Fact]
        public void AddHumanTerm_NewTerms_AreLockedOrApproved_WithHumanAudit()
        {
            using (var ws = new TestWorkspace())
            {
                var engine = GlossaryTestKit.NewEngine(ws);
                const string pkg = "test.human.add";
                var v1 = GlossaryTestKit.NewInitialized(ws, pkg, out engine);

                var v2 = engine.AddHumanTerm(v1, GlossaryTestKit.Add("Knight", "骑士", "feudal_knight", "受封骑士", "Medieval",
                    usageCondition: "feudal context", confidence: 1.0, evidence: new[] { "manual" }, examples: new[] { "The Knight rides." }), "alice");
                Assert.Equal(2, v2.Version);
                Assert.Equal(v1.ContentHash, v2.PreviousContentHash);
                Assert.NotEqual(v1.ContentHash, v2.ContentHash);
                Assert.Equal(v2.ContentHash, GlossaryEngine.ComputeContentHash(v2));
                var term = Assert.Single(v2.Terms);
                Assert.Equal(RcleIds.TermId(pkg, "Knight", "feudal_knight"), term.TermId);
                Assert.Equal("Knight", term.SourceTerm);
                Assert.Equal("骑士", term.TargetTerm);
                Assert.Equal("feudal_knight", term.SenseId);
                Assert.Equal("受封骑士", term.Definition);
                Assert.Equal("Medieval", term.Domain);
                Assert.Equal("feudal context", term.UsageCondition);
                Assert.Equal(1.0, term.Confidence);
                Assert.Equal("human", term.CreatedBy);
                Assert.Equal(GlossaryStatuses.Locked, term.Status);
                Assert.True(term.HumanModified);
                Assert.Equal(2, term.FirstSeenVersion);
                Assert.Equal(2, term.LastConfirmedVersion);
                Assert.Equal("manual", Assert.Single(term.SourceEvidence));
                Assert.Equal("The Knight rides.", Assert.Single(term.Examples));
                Assert.False(string.IsNullOrEmpty(term.UpdatedAtUtc));

                var change = Assert.Single(GlossaryTestKit.ChangesFor(v2, 2));
                Assert.Equal("human.add", change.Operation);
                Assert.Equal("alice", change.Actor);
                Assert.Equal(term.TermId, change.TermId);
                Assert.Equal("Knight", change.SourceTerm);
                Assert.Equal("feudal_knight", change.SenseId);
                Assert.Null(change.PreviousTarget);
                Assert.Null(change.PreviousStatus);
                Assert.Equal("骑士", change.NewTarget);
                Assert.Equal(GlossaryStatuses.Locked, change.NewStatus);
                Assert.Null(change.BatchId);
                Assert.Contains("lockTerm=true", change.Note);

                // 重开 store 加载一致。
                var reopened = GlossaryTestKit.NewEngine(ws).LoadOrCreate(pkg);
                Assert.Equal(2, reopened.Version);
                Assert.Equal("骑士", GlossaryTestKit.Find(reopened, "Knight", "feudal_knight").TargetTerm);
                Assert.Equal(GlossaryStatuses.Locked, GlossaryTestKit.Find(reopened, "Knight", "feudal_knight").Status);

                // lockTerm=false → 人工新增但未锁定：Approved。
                var v3 = engine.AddHumanTerm(v2, GlossaryTestKit.Add("Steward", "管家", "steward_sense", "庄园管家"), "bob", lockTerm: false);
                Assert.Equal(3, v3.Version);
                var steward = GlossaryTestKit.Find(v3, "Steward", "steward_sense");
                Assert.Equal(GlossaryStatuses.Approved, steward.Status);
                Assert.True(steward.HumanModified);
                Assert.Equal("human", steward.CreatedBy);
                Assert.Equal(3, steward.FirstSeenVersion);
                Assert.Equal(3, steward.LastConfirmedVersion);
                var change3 = Assert.Single(GlossaryTestKit.ChangesFor(v3, 3));
                Assert.Equal("human.add", change3.Operation);
                Assert.Equal("bob", change3.Actor);
                Assert.Equal(GlossaryStatuses.Approved, change3.NewStatus);
                Assert.Contains("lockTerm=false", change3.Note);

                var log = engine.Store.LoadLog(pkg);
                Assert.Equal(3, log.Count); // initialize + 2 human.add
                Assert.Equal(2, log.Count(c => c.Operation == "human.add"));
                Assert.Contains(log, c => c.Actor == "alice" && c.Operation == "human.add");
                Assert.Contains(log, c => c.Actor == "bob" && c.Operation == "human.add");

                // 无效参数：异常策略为 ArgumentException / ArgumentNullException；不写任何版本。
                Assert.Throws<ArgumentException>(() => engine.AddHumanTerm(v3, GlossaryTestKit.Add("X", ""), "alice"));
                Assert.Throws<ArgumentException>(() => engine.AddHumanTerm(v3, GlossaryTestKit.Add("", "叉"), "alice"));
                Assert.Throws<ArgumentException>(() => engine.AddHumanTerm(v3, GlossaryTestKit.Add("X", "叉"), "  "));
                Assert.Throws<ArgumentNullException>(() => engine.AddHumanTerm(v3, null, "alice"));
                Assert.Throws<ArgumentNullException>(() => engine.AddHumanTerm(null, GlossaryTestKit.Add("X", "叉"), "alice"));
                Assert.Equal(new List<int> { 1, 2, 3 }, engine.Store.ListVersions(pkg));
            }
        }

        [Fact]
        public void AddHumanTerm_ExistingTerm_UpgradesToLocked_OrOverridesTarget_WithoutConflict()
        {
            using (var ws = new TestWorkspace())
            {
                var engine = GlossaryTestKit.NewEngine(ws);
                const string pkg = "test.human.existing";
                var v1 = GlossaryTestKit.NewInitialized(ws, pkg, out engine);
                var ai = engine.AppendAiAdditions(v1, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Knight", "骑士", "feudal_knight", "AI definition", confidence: 0.8)
                }, "batch_001");
                Assert.True(ai.Changed);
                var doc2 = engine.LoadOrCreate(pkg);
                var before = GlossaryTestKit.Find(doc2, "Knight", "feudal_knight");
                string knightId = before.TermId;

                // 同 target 的人工新增：升级 Locked + HumanModified，补齐非空字段；不建冲突；同 TermId。
                var v3 = engine.AddHumanTerm(doc2, GlossaryTestKit.Add("knight", "骑士", "feudal_knight", "人工定义", confidence: 1.0), "alice");
                Assert.Equal(3, v3.Version);
                Assert.Single(v3.Terms);
                Assert.Empty(v3.Conflicts);
                var knight = GlossaryTestKit.Find(v3, "Knight", "feudal_knight");
                Assert.Equal(knightId, knight.TermId);
                Assert.Equal("骑士", knight.TargetTerm);
                Assert.Equal("人工定义", knight.Definition);
                Assert.Equal(1.0, knight.Confidence);
                Assert.Equal(GlossaryStatuses.Locked, knight.Status);
                Assert.True(knight.HumanModified);
                Assert.Equal(2, knight.FirstSeenVersion);
                Assert.Equal(3, knight.LastConfirmedVersion);
                var change = Assert.Single(GlossaryTestKit.ChangesFor(v3, 3));
                Assert.Equal("human.add", change.Operation);
                Assert.Equal("alice", change.Actor);
                Assert.Equal("骑士", change.PreviousTarget);
                Assert.Equal("骑士", change.NewTarget);
                Assert.Equal(GlossaryStatuses.Candidate, change.PreviousStatus);
                Assert.Equal(GlossaryStatuses.Locked, change.NewStatus);
                Assert.Contains("status:Candidate->Locked", change.Note);
                Assert.Contains("definitionUpdated", change.Note);
                Assert.DoesNotContain("target:", change.Note);
                Assert.DoesNotContain("targetOverride", change.Note);

                // 再次完全相同的人工新增：无实际变化，返回同一实例，不升版本。
                var same = engine.AddHumanTerm(v3, GlossaryTestKit.Add("Knight", "骑士", "feudal_knight", "人工定义", confidence: 1.0), "alice2");
                Assert.Same(v3, same);
                Assert.Equal(new List<int> { 1, 2, 3 }, engine.Store.ListVersions(pkg));

                // 新 Candidate：Lord。
                var r4 = engine.AppendAiAdditions(v3, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Lord", "领主", "feudal_lord", "领主定义")
                }, "batch_002");
                Assert.True(r4.Changed);
                Assert.Equal(4, r4.Version);
                var v4 = engine.LoadOrCreate(pkg);
                Assert.Equal(4, v4.Version);
                var lordBefore = GlossaryTestKit.Find(v4, "Lord", "feudal_lord");
                Assert.Equal(GlossaryStatuses.Candidate, lordBefore.Status);

                // 不同 target 的人工新增：人工授权直接覆盖并锁定，不创建冲突，记录 before/after。
                var v5 = engine.AddHumanTerm(v4, GlossaryTestKit.Add("Lord", "领主大人", "feudal_lord", "领地贵族", examples: new[] { "The Lord rules." }), "alice");
                Assert.Equal(5, v5.Version);
                Assert.Empty(v5.Conflicts);
                var lordAfter = GlossaryTestKit.Find(v5, "Lord", "feudal_lord");
                Assert.Equal("领主大人", lordAfter.TargetTerm);
                Assert.Equal("领地贵族", lordAfter.Definition);
                Assert.Equal(GlossaryStatuses.Locked, lordAfter.Status);
                Assert.True(lordAfter.HumanModified);
                Assert.Equal("The Lord rules.", Assert.Single(lordAfter.Examples));
                Assert.Equal(4, lordAfter.FirstSeenVersion);
                Assert.Equal(5, lordAfter.LastConfirmedVersion);
                Assert.Equal(lordBefore.TermId, lordAfter.TermId);
                var change5 = Assert.Single(GlossaryTestKit.ChangesFor(v5, 5));
                Assert.Equal("human.add", change5.Operation);
                Assert.Equal("领主", change5.PreviousTarget);
                Assert.Equal("领主大人", change5.NewTarget);
                Assert.Equal(GlossaryStatuses.Candidate, change5.PreviousStatus);
                Assert.Equal(GlossaryStatuses.Locked, change5.NewStatus);
                Assert.Contains("target:领主->领主大人", change5.Note);

                // AI 之后提议旧 target：成为冲突，绝不回退人工 target。
                var res = engine.AppendAiAdditions(v5, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Lord", "领主", "feudal_lord")
                }, "batch_003");
                Assert.True(res.Changed);
                Assert.Equal(6, res.Version);
                Assert.Equal(1, res.AddedConflicts);
                var doc6 = engine.LoadOrCreate(pkg);
                Assert.Equal("领主大人", GlossaryTestKit.Find(doc6, "Lord", "feudal_lord").TargetTerm);
                var conflict = Assert.Single(doc6.Conflicts);
                Assert.Equal("领主大人", conflict.ExistingTarget);
                Assert.Equal("领主", conflict.ProposedTarget);

                // lockTerm=false 对已有 Candidate（同 target）→ 升级为 Approved 并标 HumanModified（不锁定）。
                var r7 = engine.AppendAiAdditions(doc6, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Baron", "男爵", "baron_sense", "男爵定义")
                }, "batch_004");
                Assert.True(r7.Changed);
                Assert.Equal(7, r7.Version);
                var v7 = engine.LoadOrCreate(pkg);
                var v8 = engine.AddHumanTerm(v7, GlossaryTestKit.Add("Baron", "男爵", "baron_sense"), "alice", lockTerm: false);
                Assert.Equal(8, v8.Version);
                var baron = GlossaryTestKit.Find(v8, "Baron", "baron_sense");
                Assert.Equal(GlossaryStatuses.Approved, baron.Status);
                Assert.True(baron.HumanModified);
                var change8 = Assert.Single(GlossaryTestKit.ChangesFor(v8, 8));
                Assert.Equal(GlossaryStatuses.Candidate, change8.PreviousStatus);
                Assert.Equal(GlossaryStatuses.Approved, change8.NewStatus);
                Assert.Equal("男爵", change8.PreviousTarget);
                Assert.Equal("男爵", change8.NewTarget);
            }
        }

        [Fact]
        public void ApproveLockUnlockDeprecate_TransitionsAndAudit_AndNoOps()
        {
            using (var ws = new TestWorkspace())
            {
                var engine = GlossaryTestKit.NewEngine(ws);
                const string pkg = "test.human.state";
                var v1 = GlossaryTestKit.NewInitialized(ws, pkg, out engine);
                var ai = engine.AppendAiAdditions(v1, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Lord", "领主", "feudal_lord", "封建领主")
                }, "batch_001");
                Assert.True(ai.Changed);
                var doc2 = engine.LoadOrCreate(pkg);
                string id = GlossaryTestKit.Find(doc2, "Lord", "feudal_lord").TermId;

                var v3 = engine.ApproveTerm(doc2, id, "bob");
                Assert.Equal(3, v3.Version);
                Assert.Equal(doc2.ContentHash, v3.PreviousContentHash);
                var approved = GlossaryTestKit.Find(v3, "Lord", "feudal_lord");
                Assert.Equal(GlossaryStatuses.Approved, approved.Status);
                Assert.False(approved.HumanModified);
                Assert.Equal(2, approved.FirstSeenVersion);
                Assert.Equal(3, approved.LastConfirmedVersion);
                var c3 = Assert.Single(GlossaryTestKit.ChangesFor(v3, 3));
                Assert.Equal("approve", c3.Operation);
                Assert.Equal("bob", c3.Actor);
                Assert.Equal("领主", c3.PreviousTarget);
                Assert.Equal("领主", c3.NewTarget);
                Assert.Equal("Candidate", c3.PreviousStatus);
                Assert.Equal("Approved", c3.NewStatus);
                Assert.Equal(id, c3.TermId);
                Assert.Null(c3.BatchId);

                Assert.Same(v3, engine.ApproveTerm(v3, id, "bob2"));
                Assert.Equal(new List<int> { 1, 2, 3 }, engine.Store.ListVersions(pkg));

                var v4 = engine.LockTerm(v3, id, "bob");
                Assert.Equal(4, v4.Version);
                var locked = GlossaryTestKit.Find(v4, "Lord", "feudal_lord");
                Assert.Equal(GlossaryStatuses.Locked, locked.Status);
                Assert.False(locked.HumanModified);
                var c4 = Assert.Single(GlossaryTestKit.ChangesFor(v4, 4));
                Assert.Equal("lock", c4.Operation);
                Assert.Equal("Approved", c4.PreviousStatus);
                Assert.Equal("Locked", c4.NewStatus);
                Assert.Same(v4, engine.LockTerm(v4, id, "bob"));
                Assert.Same(v4, engine.ApproveTerm(v4, id, "bob")); // 已 Locked 不会降级为 Approved
                Assert.Equal(new List<int> { 1, 2, 3, 4 }, engine.Store.ListVersions(pkg));

                var v5 = engine.UnlockTerm(v4, id, "carol");
                Assert.Equal(5, v5.Version);
                Assert.Equal(GlossaryStatuses.Approved, GlossaryTestKit.Find(v5, "Lord", "feudal_lord").Status);
                Assert.Equal(5, GlossaryTestKit.Find(v5, "Lord", "feudal_lord").LastConfirmedVersion);
                var c5 = Assert.Single(GlossaryTestKit.ChangesFor(v5, 5));
                Assert.Equal("unlock", c5.Operation);
                Assert.Equal("carol", c5.Actor);
                Assert.Equal("Locked", c5.PreviousStatus);
                Assert.Equal("Approved", c5.NewStatus);
                Assert.Same(v5, engine.UnlockTerm(v5, id, "carol"));
                Assert.Equal(5, GlossaryTestKit.Find(v5, "Lord", "feudal_lord").LastConfirmedVersion);

                var v6 = engine.DeprecateTerm(v5, id, "dave", "obsolete in 1.7");
                Assert.Equal(6, v6.Version);
                var deprecated = GlossaryTestKit.Find(v6, "Lord", "feudal_lord");
                Assert.Equal(GlossaryStatuses.Deprecated, deprecated.Status);
                Assert.False(deprecated.HumanModified);
                Assert.Equal("领主", deprecated.TargetTerm);
                Assert.Equal(6, deprecated.LastConfirmedVersion);
                var c6 = Assert.Single(GlossaryTestKit.ChangesFor(v6, 6));
                Assert.Equal("deprecate", c6.Operation);
                Assert.Equal("dave", c6.Actor);
                Assert.Equal("Approved", c6.PreviousStatus);
                Assert.Equal("Deprecated", c6.NewStatus);
                Assert.Equal("领主", c6.PreviousTarget);
                Assert.Equal("领主", c6.NewTarget);
                Assert.Equal("obsolete in 1.7", c6.Note);
                Assert.Same(v6, engine.DeprecateTerm(v6, id, "dave", "again"));
                Assert.Equal(new List<int> { 1, 2, 3, 4, 5, 6 }, engine.Store.ListVersions(pkg));

                // Deprecated 条目：Lock 被拒绝；Approve / Unlock 也返回原文档不升版本并记警告。
                Assert.Same(v6, engine.LockTerm(v6, id, "dave"));
                Assert.Contains(engine.LastWarnings, w => w.Contains("lockRejected:deprecated"));
                Assert.Same(v6, engine.ApproveTerm(v6, id, "dave"));
                Assert.Same(v6, engine.UnlockTerm(v6, id, "dave"));
                Assert.Equal(GlossaryStatuses.Deprecated, GlossaryTestKit.Find(engine.LoadOrCreate(pkg), "Lord", "feudal_lord").Status);
                Assert.Equal(new List<int> { 1, 2, 3, 4, 5, 6 }, engine.Store.ListVersions(pkg));

                // Candidate 可直接 Lock（任意非 Deprecated → Locked）。
                var r7 = engine.AppendAiAdditions(engine.LoadOrCreate(pkg), new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Order", "命令", "command_sense", "命令")
                }, "batch_002");
                Assert.True(r7.Changed);
                Assert.Equal(7, r7.Version);
                var v7 = engine.LoadOrCreate(pkg);
                string orderId = GlossaryTestKit.Find(v7, "Order", "command_sense").TermId;
                var v8 = engine.LockTerm(v7, orderId, "alice");
                Assert.Equal(8, v8.Version);
                Assert.Equal(GlossaryStatuses.Locked, GlossaryTestKit.Find(v8, "Order", "command_sense").Status);
                var c8 = Assert.Single(GlossaryTestKit.ChangesFor(v8, 8));
                Assert.Equal("lock", c8.Operation);
                Assert.Equal("Candidate", c8.PreviousStatus);
                Assert.Equal("Locked", c8.NewStatus);
            }
        }

        [Fact]
        public void EditTerm_UpdatesFieldsAndSense_AndAudit()
        {
            using (var ws = new TestWorkspace())
            {
                var engine = GlossaryTestKit.NewEngine(ws);
                const string pkg = "test.human.edit";
                var v1 = GlossaryTestKit.NewInitialized(ws, pkg, out engine);
                var ai = engine.AppendAiAdditions(v1, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Lord", "领主", "feudal_lord", "old definition", "Medieval", "old usage", confidence: 0.7)
                }, "batch_001");
                Assert.True(ai.Changed);
                var doc2 = engine.LoadOrCreate(pkg);
                var before = GlossaryTestKit.Find(doc2, "Lord", "feudal_lord");
                string oldId = before.TermId;

                var v3 = engine.EditTerm(doc2, oldId, "alice", newTargetTerm: "勋爵", newDefinition: "A noble title",
                    newSenseId: "noble_title", newUsageCondition: "only for address", lockAfterEdit: true);
                Assert.Equal(3, v3.Version);
                Assert.Equal(doc2.ContentHash, v3.PreviousContentHash);
                var edited = GlossaryTestKit.Find(v3, "Lord", "noble_title");
                Assert.NotNull(edited);
                Assert.Null(GlossaryTestKit.FindById(v3, oldId));
                string newId = RcleIds.TermId(pkg, "Lord", "noble_title");
                Assert.Equal(newId, edited.TermId);
                Assert.Equal("Lord", edited.SourceTerm);
                Assert.Equal("勋爵", edited.TargetTerm);
                Assert.Equal("noble_title", edited.SenseId);
                Assert.Equal("A noble title", edited.Definition);
                Assert.Equal("only for address", edited.UsageCondition);
                Assert.Equal("Medieval", edited.Domain);
                Assert.Equal(0.7, edited.Confidence);
                Assert.Equal(GlossaryStatuses.Locked, edited.Status);
                Assert.True(edited.HumanModified);
                Assert.Equal(2, edited.FirstSeenVersion);
                Assert.Equal(3, edited.LastConfirmedVersion);

                var c3 = Assert.Single(GlossaryTestKit.ChangesFor(v3, 3));
                Assert.Equal("edit", c3.Operation);
                Assert.Equal("alice", c3.Actor);
                Assert.Equal(newId, c3.TermId);
                Assert.Equal("Lord", c3.SourceTerm);
                Assert.Equal("noble_title", c3.SenseId);
                Assert.Equal("领主", c3.PreviousTarget);
                Assert.Equal("勋爵", c3.NewTarget);
                Assert.Equal("Candidate", c3.PreviousStatus);
                Assert.Equal("Locked", c3.NewStatus);
                Assert.Null(c3.BatchId);
                Assert.Contains("senseId:feudal_lord->noble_title", c3.Note);
                Assert.Contains("previousTermId=" + oldId, c3.Note);
                Assert.Contains("definition:old definition->A noble title", c3.Note);
                Assert.Contains("usageCondition:old usage->only for address", c3.Note);
                Assert.Contains("target:领主->勋爵", c3.Note);
                Assert.Contains("lockAfterEdit=true", c3.Note);

                // 重开 store：新 TermId 可载入，旧 TermId 不再存在。
                var reopened = GlossaryTestKit.NewEngine(ws).LoadOrCreate(pkg);
                Assert.Equal(3, reopened.Version);
                Assert.Equal("勋爵", GlossaryTestKit.Find(reopened, "Lord", "noble_title").TargetTerm);
                Assert.Null(GlossaryTestKit.FindById(reopened, oldId));

                // 即使 Locked，人工仍可编辑 target；lockAfterEdit=false 时状态保持 Locked。
                var v4 = engine.EditTerm(v3, newId, "bob", newTargetTerm: "爵爷");
                Assert.Equal(4, v4.Version);
                var edited2 = GlossaryTestKit.Find(v4, "Lord", "noble_title");
                Assert.Equal("爵爷", edited2.TargetTerm);
                Assert.Equal("A noble title", edited2.Definition);
                Assert.Equal("only for address", edited2.UsageCondition);
                Assert.Equal(GlossaryStatuses.Locked, edited2.Status);
                Assert.Equal(4, edited2.LastConfirmedVersion);
                var c4 = Assert.Single(GlossaryTestKit.ChangesFor(v4, 4));
                Assert.Equal("edit", c4.Operation);
                Assert.Equal("勋爵", c4.PreviousTarget);
                Assert.Equal("爵爷", c4.NewTarget);
                Assert.Equal("Locked", c4.PreviousStatus);
                Assert.Equal("Locked", c4.NewStatus);
                Assert.Equal("target:勋爵->爵爷", c4.Note);

                // 无实际变化：同一实例，不升版本、无警告。
                var noop = engine.EditTerm(v4, newId, "bob", newTargetTerm: "爵爷");
                Assert.Same(v4, noop);
                Assert.Empty(engine.LastWarnings);
                Assert.Equal(new List<int> { 1, 2, 3, 4 }, engine.Store.ListVersions(pkg));

                // 只改 definition / usageCondition（null 字段保持）；空字符串可清空；target/状态不变。
                var v5 = engine.EditTerm(v4, newId, "bob", newDefinition: "", newUsageCondition: "");
                Assert.Equal(5, v5.Version);
                var edited3 = GlossaryTestKit.Find(v5, "Lord", "noble_title");
                Assert.Equal("爵爷", edited3.TargetTerm);
                Assert.Equal("", edited3.Definition);
                Assert.Equal("", edited3.UsageCondition);
                Assert.Equal(GlossaryStatuses.Locked, edited3.Status);
                var c5 = Assert.Single(GlossaryTestKit.ChangesFor(v5, 5));
                Assert.Equal("爵爷", c5.PreviousTarget);
                Assert.Equal("爵爷", c5.NewTarget);
                Assert.Equal("Locked", c5.PreviousStatus);
                Assert.Equal("Locked", c5.NewStatus);
                Assert.Contains("definition:A noble title->", c5.Note);
                Assert.Contains("usageCondition:only for address->", c5.Note);
                Assert.DoesNotContain("senseId:", c5.Note);

                // 找不到 term → 原文档、不保存、警告。
                var missing = engine.EditTerm(v5, "t_not_there", "bob", newTargetTerm: "X");
                Assert.Same(v5, missing);
                Assert.Contains(engine.LastWarnings, w => w.Contains("editTermNotFound"));
                Assert.Equal(new List<int> { 1, 2, 3, 4, 5 }, engine.Store.ListVersions(pkg));
            }
        }

        [Fact]
        public void EditTerm_SenseCollisionOrInvalidInput_IsRejected_WithoutDataLoss()
        {
            using (var ws = new TestWorkspace())
            {
                var engine = GlossaryTestKit.NewEngine(ws);
                const string pkg = "test.human.edit.collision";
                var v1 = GlossaryTestKit.NewInitialized(ws, pkg, out engine);
                var ai = engine.AppendAiAdditions(v1, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Order", "命令", "command", "An instruction."),
                    GlossaryTestKit.Add("Order", "秩序", "social_order", "A stable arrangement.")
                }, "batch_001");
                Assert.True(ai.Changed);
                var doc2 = engine.LoadOrCreate(pkg);
                var command = GlossaryTestKit.Find(doc2, "Order", "command");
                var social = GlossaryTestKit.Find(doc2, "Order", "social_order");
                string before = GlossaryTestKit.Json(doc2);

                // 改 senseId 与另一条 (Order, command) 冲突 → 返回原文档、不保存、不破坏数据。
                var rejected = engine.EditTerm(doc2, social.TermId, "alice", newSenseId: " Command ");
                Assert.Same(doc2, rejected);
                Assert.Contains(engine.LastWarnings, w => w.Contains("editRejected:senseCollision"));
                Assert.Equal(before, GlossaryTestKit.Json(engine.LoadOrCreate(pkg)));
                Assert.Equal(new List<int> { 1, 2 }, engine.Store.ListVersions(pkg));
                Assert.Null(engine.Store.LoadVersion(pkg, 3));
                Assert.Equal("命令", GlossaryTestKit.Find(engine.LoadOrCreate(pkg), "Order", "command").TargetTerm);
                Assert.Equal("秩序", GlossaryTestKit.Find(engine.LoadOrCreate(pkg), "Order", "social_order").TargetTerm);

                // 仅大小写不同的本条目自身 sense 不算冲突，且没有其他变化 → 原样返回。
                Assert.Same(doc2, engine.EditTerm(doc2, social.TermId, "alice", newSenseId: "SOCIAL_ORDER"));
                Assert.Same(doc2, engine.EditTerm(doc2, command.TermId, "alice", newSenseId: "social_order")); // 反向冲突同样拒绝
                Assert.Same(doc2, engine.EditTerm(doc2, social.TermId, "alice", newTargetTerm: "   "));
                Assert.Contains(engine.LastWarnings, w => w.Contains("editRejected:emptyTarget"));
                Assert.Same(doc2, engine.EditTerm(doc2, social.TermId, "alice", newSenseId: "!!!"));
                Assert.Contains(engine.LastWarnings, w => w.Contains("editRejected:invalidSenseId"));
                Assert.Equal(new List<int> { 1, 2 }, engine.Store.ListVersions(pkg));
                Assert.Equal(before, GlossaryTestKit.Json(engine.LoadOrCreate(pkg)));

                // 拒绝后数据仍可正常编辑：给 social 换到未被使用的 sense。
                var v3 = engine.EditTerm(doc2, social.TermId, "alice", newSenseId: "social_order_v2");
                Assert.Equal(3, v3.Version);
                Assert.Null(GlossaryTestKit.Find(v3, "Order", "social_order"));
                var moved = GlossaryTestKit.Find(v3, "Order", "social_order_v2");
                Assert.NotNull(moved);
                Assert.Equal("秩序", moved.TargetTerm);
                Assert.Equal("A stable arrangement.", moved.Definition);
                Assert.Equal(GlossaryStatuses.Candidate, moved.Status);
                Assert.True(moved.HumanModified);
                Assert.Equal(command.TermId, GlossaryTestKit.Find(v3, "Order", "command").TermId);
                Assert.Equal("命令", GlossaryTestKit.Find(v3, "Order", "command").TargetTerm);
                Assert.Equal(2, v3.Terms.Count);
            }
        }

        [Fact]
        public void ResolveConflict_Accept_UpdatesExisting_AndMarksResolved()
        {
            using (var ws = new TestWorkspace())
            {
                var engine = GlossaryTestKit.NewEngine(ws);
                const string pkg = "test.human.resolve";
                var v1 = GlossaryTestKit.NewInitialized(ws, pkg, out engine);
                var ai = engine.AppendAiAdditions(v1, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Knight", "骑士", "feudal_knight", "受封骑士", "Medieval", confidence: 0.9)
                }, "batch_001");
                Assert.True(ai.Changed);
                var doc2 = engine.LoadOrCreate(pkg);
                string knightId = GlossaryTestKit.Find(doc2, "Knight", "feudal_knight").TermId;
                var conflictResult = engine.AppendAiAdditions(doc2, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Knight", "骑士团", "feudal_knight", "骑士团定义", "Military", confidence: 0.75)
                }, "batch_002");
                Assert.True(conflictResult.Changed);
                Assert.Equal(3, conflictResult.Version);
                var doc3 = engine.LoadOrCreate(pkg);
                var conflict = Assert.Single(doc3.Conflicts);
                string conflictId = conflict.ConflictId;

                var v4 = engine.ResolveConflict(doc3, conflictId, "carol", true, "reviewer approved");
                Assert.Equal(4, v4.Version);
                Assert.Equal(doc3.ContentHash, v4.PreviousContentHash);
                var knight = GlossaryTestKit.Find(v4, "Knight", "feudal_knight");
                Assert.Equal("骑士团", knight.TargetTerm);
                Assert.Equal(GlossaryStatuses.Approved, knight.Status);
                Assert.True(knight.HumanModified);
                Assert.Equal(2, knight.FirstSeenVersion);
                Assert.Equal(4, knight.LastConfirmedVersion);
                Assert.Equal("受封骑士", knight.Definition); // ResolveConflict 只改 target/status，不动 definition/domain/confidence
                Assert.Equal("Medieval", knight.Domain);
                Assert.Equal(0.9, knight.Confidence);
                Assert.Equal(knightId, knight.TermId);

                var resolved = Assert.Single(v4.Conflicts);
                Assert.Equal("Resolved", resolved.Status);
                Assert.Equal("accepted: reviewer approved", resolved.Resolution);
                Assert.Equal("carol", resolved.ResolvedBy);
                Assert.False(string.IsNullOrEmpty(resolved.ResolvedAtUtc));
                Assert.Equal("Open", doc3.Conflicts[0].Status); // 输入文档未被修改
                Assert.Equal("骑士", resolved.ExistingTarget);
                Assert.Equal("骑士团", resolved.ProposedTarget);
                Assert.Equal(3, resolved.Version);
                Assert.Equal("batch_002", resolved.BatchId);

                var c4 = Assert.Single(GlossaryTestKit.ChangesFor(v4, 4));
                Assert.Equal("resolveConflict", c4.Operation);
                Assert.Equal("carol", c4.Actor);
                Assert.Equal(knightId, c4.TermId);
                Assert.Equal("Knight", c4.SourceTerm);
                Assert.Equal("feudal_knight", c4.SenseId);
                Assert.Equal("骑士", c4.PreviousTarget);
                Assert.Equal("骑士团", c4.NewTarget);
                Assert.Equal("Candidate", c4.PreviousStatus);
                Assert.Equal("Approved", c4.NewStatus);
                Assert.Equal("batch_002", c4.BatchId);
                Assert.Contains("conflictId=" + conflictId, c4.Note);
                Assert.Contains("conflictStatus=Resolved", c4.Note);
                Assert.Contains("resolution=accepted: reviewer approved", c4.Note);
                Assert.Contains("note=reviewer approved", c4.Note);

                // 再次处理已解决冲突 → 原文档，不升版本，警告。
                var again = engine.ResolveConflict(v4, conflictId, "carol", false);
                Assert.Same(v4, again);
                Assert.Contains(engine.LastWarnings, w => w.Contains("resolveConflictNotOpen"));
                Assert.Equal(new List<int> { 1, 2, 3, 4 }, engine.Store.ListVersions(pkg));
                Assert.Same(v4, engine.ResolveConflict(v4, "c_does_not_exist", "carol", true));
                Assert.Contains(engine.LastWarnings, w => w.Contains("resolveConflictNotFound"));

                var reopened = GlossaryTestKit.NewEngine(ws).LoadOrCreate(pkg);
                Assert.Equal(4, reopened.Version);
                Assert.Equal("骑士团", GlossaryTestKit.Find(reopened, "Knight", "feudal_knight").TargetTerm);
                Assert.Equal("Resolved", reopened.Conflicts.Single().Status);
                Assert.Equal("accepted: reviewer approved", reopened.Conflicts.Single().Resolution);
            }
        }

        [Fact]
        public void ResolveConflict_LockedStaysLocked_AndDismissLeavesTermUnchanged()
        {
            using (var ws = new TestWorkspace())
            {
                var engine = GlossaryTestKit.NewEngine(ws);
                const string pkg = "test.human.resolve2";
                var v1 = GlossaryTestKit.NewInitialized(ws, pkg, out engine);
                var ai = engine.AppendAiAdditions(v1, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Knight", "骑士", "feudal_knight", "受封骑士"),
                    GlossaryTestKit.Add("Lord", "领主", "feudal_lord", "封建领主")
                }, "batch_001");
                Assert.True(ai.Changed);
                var doc2 = engine.LoadOrCreate(pkg);
                string knightId = GlossaryTestKit.Find(doc2, "Knight", "feudal_knight").TermId;
                var doc3 = engine.LockTerm(doc2, knightId, "alice");
                Assert.Equal(3, doc3.Version);

                var ai2 = engine.AppendAiAdditions(doc3, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Knight", "骑士团", "feudal_knight"),
                    GlossaryTestKit.Add("Lord", "领主大人", "feudal_lord")
                }, "batch_002");
                Assert.True(ai2.Changed);
                Assert.Equal(4, ai2.Version);
                var doc4 = engine.LoadOrCreate(pkg);
                var knightConflict = doc4.Conflicts.Single(c => c.SourceTerm == "Knight");
                var lordConflict = doc4.Conflicts.Single(c => c.SourceTerm == "Lord");
                var lordBefore = GlossaryTestKit.Json(GlossaryTestKit.Find(doc4, "Lord", "feudal_lord"));

                // 接受 Locked 条目的冲突：target 更新，状态仍为 Locked。
                var v5 = engine.ResolveConflict(doc4, knightConflict.ConflictId, "carol", true);
                Assert.Equal(5, v5.Version);
                var knight = GlossaryTestKit.Find(v5, "Knight", "feudal_knight");
                Assert.Equal("骑士团", knight.TargetTerm);
                Assert.Equal(GlossaryStatuses.Locked, knight.Status);
                Assert.True(knight.HumanModified);
                Assert.Equal(5, knight.LastConfirmedVersion);
                var knightResolved = v5.Conflicts.Single(c => c.ConflictId == knightConflict.ConflictId);
                Assert.Equal("Resolved", knightResolved.Status);
                Assert.Equal("accepted", knightResolved.Resolution);
                Assert.Equal("carol", knightResolved.ResolvedBy);
                var c5 = Assert.Single(GlossaryTestKit.ChangesFor(v5, 5));
                Assert.Equal("resolveConflict", c5.Operation);
                Assert.Equal("骑士", c5.PreviousTarget);
                Assert.Equal("骑士团", c5.NewTarget);
                Assert.Equal("Locked", c5.PreviousStatus);
                Assert.Equal("Locked", c5.NewStatus);

                // 驳回 Lord 的冲突：只改冲突状态，术语逐字段不变（人工未改过的 Candidate 保持原样）。
                var v6 = engine.ResolveConflict(v5, lordConflict.ConflictId, "dave", false, "keep original");
                Assert.Equal(6, v6.Version);
                Assert.Equal(lordBefore, GlossaryTestKit.Json(GlossaryTestKit.Find(v6, "Lord", "feudal_lord")));
                var lord = GlossaryTestKit.Find(v6, "Lord", "feudal_lord");
                Assert.Equal("领主", lord.TargetTerm);
                Assert.Equal(GlossaryStatuses.Candidate, lord.Status);
                Assert.False(lord.HumanModified);
                Assert.Equal(2, lord.LastConfirmedVersion);
                var lordDismissed = v6.Conflicts.Single(c => c.ConflictId == lordConflict.ConflictId);
                Assert.Equal("Dismissed", lordDismissed.Status);
                Assert.Equal("dismissed: keep original", lordDismissed.Resolution);
                Assert.Equal("dave", lordDismissed.ResolvedBy);
                Assert.False(string.IsNullOrEmpty(lordDismissed.ResolvedAtUtc));
                var c6 = Assert.Single(GlossaryTestKit.ChangesFor(v6, 6));
                Assert.Equal("resolveConflict", c6.Operation);
                Assert.Equal("dave", c6.Actor);
                Assert.Equal("领主", c6.PreviousTarget);
                Assert.Equal("领主", c6.NewTarget);
                Assert.Equal("Candidate", c6.PreviousStatus);
                Assert.Equal("Candidate", c6.NewStatus);
                Assert.Contains("conflictStatus=Dismissed", c6.Note);
                Assert.Contains("resolution=dismissed: keep original", c6.Note);
                Assert.Equal(2, v6.Conflicts.Count);
                Assert.Equal("Resolved", v6.Conflicts.Single(c => c.ConflictId == knightConflict.ConflictId).Status);
            }
        }

        [Fact]
        public void ResolveConflict_Accept_WhenExistingTermMissing_CreatesApprovedTerm()
        {
            using (var ws = new TestWorkspace())
            {
                var engine = GlossaryTestKit.NewEngine(ws);
                const string pkg = "test.human.resolve3";
                var v1 = GlossaryTestKit.NewInitialized(ws, pkg, out engine);
                var ai = engine.AppendAiAdditions(v1, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Knight", "骑士", "feudal_knight", "受封骑士", "Medieval", confidence: 0.9)
                }, "batch_001");
                Assert.True(ai.Changed);
                var doc2 = engine.LoadOrCreate(pkg);
                string oldId = GlossaryTestKit.Find(doc2, "Knight", "feudal_knight").TermId;
                var conflictResult = engine.AppendAiAdditions(doc2, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Knight", "骑士团", "feudal_knight", "骑士团定义", "Military", confidence: 0.75)
                }, "batch_002");
                Assert.True(conflictResult.Changed);
                var doc3 = engine.LoadOrCreate(pkg);
                var conflict = Assert.Single(doc3.Conflicts);

                // 先把原条目改到别的 sense：旧 ExistingTermId 不再指向任何条目，旧 key 也不存在。
                var doc4 = engine.EditTerm(doc3, oldId, "alice", newSenseId: "feudal_knight_v2", lockAfterEdit: false);
                Assert.Equal(4, doc4.Version);
                Assert.Null(GlossaryTestKit.FindById(doc4, oldId));
                var moved = GlossaryTestKit.Find(doc4, "Knight", "feudal_knight_v2");
                Assert.NotNull(moved);
                Assert.Equal("骑士", moved.TargetTerm);
                Assert.Equal(GlossaryStatuses.Candidate, moved.Status);

                var v5 = engine.ResolveConflict(doc4, conflict.ConflictId, "carol", true, "accept old sense proposal");
                Assert.Equal(5, v5.Version);
                var resolved = v5.Conflicts.Single();
                Assert.Equal("Resolved", resolved.Status);
                Assert.Equal("accepted: accept old sense proposal", resolved.Resolution);
                Assert.Equal("carol", resolved.ResolvedBy);

                // 新条目使用冲突里的 proposed 字段，CreatedBy=human，Approved；旧条目（已迁移 sense）不受影响。
                var created = GlossaryTestKit.Find(v5, "Knight", "feudal_knight");
                Assert.NotNull(created);
                Assert.Equal("骑士团", created.TargetTerm);
                Assert.Equal("feudal_knight", created.SenseId);
                Assert.Equal("骑士团定义", created.Definition);
                Assert.Equal("Military", created.Domain);
                Assert.Equal(0.75, created.Confidence);
                Assert.Equal(GlossaryStatuses.Approved, created.Status);
                Assert.Equal("human", created.CreatedBy);
                Assert.True(created.HumanModified);
                Assert.Equal(5, created.FirstSeenVersion);
                Assert.Equal(5, created.LastConfirmedVersion);
                Assert.Equal(oldId, created.TermId);
                Assert.Equal(RcleIds.TermId(pkg, "Knight", "feudal_knight"), created.TermId);
                Assert.Contains("conflict:" + conflict.ConflictId, created.SourceEvidence);
                Assert.Contains("batch:batch_002", created.SourceEvidence);
                Assert.Equal(2, v5.Terms.Count);
                var movedAfter = GlossaryTestKit.Find(v5, "Knight", "feudal_knight_v2");
                Assert.Equal(GlossaryTestKit.Json(moved), GlossaryTestKit.Json(movedAfter));

                var c5 = Assert.Single(GlossaryTestKit.ChangesFor(v5, 5));
                Assert.Equal("resolveConflict", c5.Operation);
                Assert.Equal(oldId, c5.TermId);
                Assert.Equal("Knight", c5.SourceTerm);
                Assert.Equal("feudal_knight", c5.SenseId);
                Assert.Null(c5.PreviousTarget);
                Assert.Equal("骑士团", c5.NewTarget);
                Assert.Null(c5.PreviousStatus);
                Assert.Equal("Approved", c5.NewStatus);
                Assert.Contains("created new approved term from accepted proposal", c5.Note);
            }
        }

        [Fact]
        public void ReplaceTargetsBySense_ReplacesOnlyMatchingSense_WithAudit()
        {
            using (var ws = new TestWorkspace())
            {
                var engine = GlossaryTestKit.NewEngine(ws);
                const string pkg = "test.human.replace";
                var v1 = GlossaryTestKit.NewInitialized(ws, pkg, out engine);
                var ai = engine.AppendAiAdditions(v1, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Order", "命令", "command", "An instruction."),
                    GlossaryTestKit.Add("Order", "秩序", "social_order", "A stable arrangement."),
                    GlossaryTestKit.Add("Order", "顺序", "sequence", "An ordered series."),
                    GlossaryTestKit.Add("Command", "命令", "command_word", "A word meaning order."),
                    GlossaryTestKit.Add("Command Post", "指挥所", "command_post", "A military headquarters.")
                }, "batch_001");
                Assert.True(ai.Changed);
                var doc2 = engine.LoadOrCreate(pkg);
                byte[] v2Bytes = File.ReadAllBytes(GlossaryTestKit.VersionPath(ws, pkg, 2));
                string v1Sha = RcleHashing.Sha256FileHex(GlossaryTestKit.VersionPath(ws, pkg, 1));
                var cmdBefore = GlossaryTestKit.Find(doc2, "Order", "command");
                string cmdId = cmdBefore.TermId;
                string commandWordBefore = GlossaryTestKit.Json(GlossaryTestKit.Find(doc2, "Command", "command_word"));
                string postBefore = GlossaryTestKit.Json(GlossaryTestKit.Find(doc2, "Command Post", "command_post"));
                string socialBefore = GlossaryTestKit.Json(GlossaryTestKit.Find(doc2, "Order", "social_order"));
                string sequenceBefore = GlossaryTestKit.Json(GlossaryTestKit.Find(doc2, "Order", "sequence"));

                // 按语义 (Order, command) 替换：只影响该 source+sense，不做字面替换其他"命令"。
                var v3 = engine.ReplaceTargetsBySense(doc2, " Order ", " COMMAND ", "指令", "alice");
                Assert.Equal(3, v3.Version);
                Assert.Equal(doc2.ContentHash, v3.PreviousContentHash);
                var cmd = GlossaryTestKit.Find(v3, "Order", "command");
                Assert.Equal("指令", cmd.TargetTerm);
                Assert.True(cmd.HumanModified);
                Assert.Equal(GlossaryStatuses.Candidate, cmd.Status); // 不自动改变状态
                Assert.Equal(2, cmd.FirstSeenVersion);
                Assert.Equal(3, cmd.LastConfirmedVersion);
                Assert.Equal(cmdId, cmd.TermId);
                Assert.Equal("Order", cmd.SourceTerm);
                Assert.Equal("command", cmd.SenseId);
                Assert.Equal(socialBefore, GlossaryTestKit.Json(GlossaryTestKit.Find(v3, "Order", "social_order")));
                Assert.Equal(sequenceBefore, GlossaryTestKit.Json(GlossaryTestKit.Find(v3, "Order", "sequence")));
                Assert.Equal(commandWordBefore, GlossaryTestKit.Json(GlossaryTestKit.Find(v3, "Command", "command_word")));
                Assert.Equal(postBefore, GlossaryTestKit.Json(GlossaryTestKit.Find(v3, "Command Post", "command_post")));
                Assert.Equal("命令", GlossaryTestKit.Find(v3, "Command", "command_word").TargetTerm);

                var c3 = Assert.Single(GlossaryTestKit.ChangesFor(v3, 3));
                Assert.Equal("replaceBySense", c3.Operation);
                Assert.Equal("alice", c3.Actor);
                Assert.Equal(cmdId, c3.TermId);
                Assert.Equal("Order", c3.SourceTerm);
                Assert.Equal("command", c3.SenseId);
                Assert.Equal("命令", c3.PreviousTarget);
                Assert.Equal("指令", c3.NewTarget);
                Assert.Equal("Candidate", c3.PreviousStatus);
                Assert.Equal("Candidate", c3.NewStatus);
                Assert.Null(c3.BatchId);
                Assert.Contains("source=order", c3.Note);
                Assert.Contains("sense=command", c3.Note);

                // 持久化 + 旧版本文件不变。
                var reopened = GlossaryTestKit.NewEngine(ws).LoadOrCreate(pkg);
                Assert.Equal(3, reopened.Version);
                Assert.Equal("指令", GlossaryTestKit.Find(reopened, "Order", "command").TargetTerm);
                Assert.Equal(v2Bytes, File.ReadAllBytes(GlossaryTestKit.VersionPath(ws, pkg, 2)));
                Assert.Equal(v1Sha, RcleHashing.Sha256FileHex(GlossaryTestKit.VersionPath(ws, pkg, 1)));

                // 无匹配 → 原文档不升版本 + 警告。
                Assert.Same(v3, engine.ReplaceTargetsBySense(v3, "Order", "no_such_sense", "X", "alice"));
                Assert.Contains(engine.LastWarnings, w => w.Contains("replaceBySenseNoMatch"));
                Assert.Same(v3, engine.ReplaceTargetsBySense(v3, "No Such Source", "command", "X", "alice"));
                Assert.Same(v3, engine.ReplaceTargetsBySense(v3, "  ", "command", "X", "alice"));
                Assert.Same(v3, engine.ReplaceTargetsBySense(v3, "Order", "  ", "X", "alice"));
                // 匹配项 target 已相同 → 原文档不升版本。
                Assert.Same(v3, engine.ReplaceTargetsBySense(v3, "Order", "command", "指令", "alice"));
                Assert.Equal(new List<int> { 1, 2, 3 }, engine.Store.ListVersions(pkg));

                // Deprecated 条目被跳过（不复活、不改 target、不升版本）。
                var deprecated = engine.DeprecateTerm(v3, GlossaryTestKit.Find(v3, "Order", "sequence").TermId, "alice", "obsolete");
                Assert.Equal(4, deprecated.Version);
                string seqBefore = GlossaryTestKit.Json(GlossaryTestKit.Find(deprecated, "Order", "sequence"));
                var skipped = engine.ReplaceTargetsBySense(deprecated, "Order", "sequence", "次序", "alice");
                Assert.Same(deprecated, skipped);
                Assert.Equal(seqBefore, GlossaryTestKit.Json(GlossaryTestKit.Find(deprecated, "Order", "sequence")));
                Assert.Equal(GlossaryStatuses.Deprecated, GlossaryTestKit.Find(deprecated, "Order", "sequence").Status);
                Assert.Equal(new List<int> { 1, 2, 3, 4 }, engine.Store.ListVersions(pkg));

                // 非法参数 → 异常；不写版本。
                Assert.Throws<ArgumentException>(() => engine.ReplaceTargetsBySense(deprecated, "Order", "command", "   ", "alice"));
                Assert.Throws<ArgumentException>(() => engine.ReplaceTargetsBySense(deprecated, "Order", "command", "X", "  "));
                Assert.Throws<ArgumentException>(() => engine.ReplaceTargetsBySense(deprecated, "Order", "command", null, "alice"));
                Assert.Throws<ArgumentNullException>(() => engine.ReplaceTargetsBySense(null, "Order", "command", "X", "alice"));
                Assert.Equal(new List<int> { 1, 2, 3, 4 }, engine.Store.ListVersions(pkg));
            }
        }

        [Fact]
        public void HumanAddedTerm_IsNeverChangedByAI()
        {
            using (var ws = new TestWorkspace())
            {
                var engine = GlossaryTestKit.NewEngine(ws);
                const string pkg = "test.human.ai";
                var v1 = GlossaryTestKit.NewInitialized(ws, pkg, out engine);
                var v2 = engine.AddHumanTerm(v1, GlossaryTestKit.Add("Knight", "骑士", "feudal_knight", "受封骑士"), "alice");
                Assert.Equal(2, v2.Version);
                var human = GlossaryTestKit.Find(v2, "Knight", "feudal_knight");
                Assert.Equal(GlossaryStatuses.Locked, human.Status);
                string termsBefore = GlossaryTestKit.Json(v2.Terms);

                var res = engine.AppendAiAdditions(v2, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Knight", "骑士团", "feudal_knight", "AI 改译"),
                    GlossaryTestKit.Add("Knight", "骑士", "feudal_knight", "AI 同译")
                }, "batch_001");
                Assert.True(res.Changed);
                Assert.Equal(3, res.Version);
                Assert.Equal(1, res.AddedConflicts);
                Assert.Equal(1, res.Unchanged);
                Assert.Equal(0, res.AddedTerms);
                var doc3 = engine.LoadOrCreate(pkg);
                Assert.Equal(termsBefore, GlossaryTestKit.Json(doc3.Terms));
                var conflict = Assert.Single(doc3.Conflicts);
                Assert.Equal(human.TermId, conflict.ExistingTermId);
                Assert.Equal("骑士团", conflict.ProposedTarget);
                Assert.Equal("骑士", conflict.ExistingTarget);
                Assert.Equal("Open", conflict.Status);

                // 无新增版本（全部同 target）时不保存。
                var same = engine.AppendAiAdditions(doc3, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Knight", "骑士", "feudal_knight")
                }, "batch_002");
                Assert.False(same.Changed);
                Assert.Equal(3, same.Version);
                Assert.Equal(1, same.Unchanged);
                Assert.Equal(new List<int> { 1, 2, 3 }, engine.Store.ListVersions(pkg));
            }
        }

        [Fact]
        public void HumanOperations_MissingEntities_ReturnCurrent_AndInvalidArgumentsThrow()
        {
            using (var ws = new TestWorkspace())
            {
                var engine = GlossaryTestKit.NewEngine(ws);
                const string pkg = "test.human.missing";
                var v1 = GlossaryTestKit.NewInitialized(ws, pkg, out engine);
                var ai = engine.AppendAiAdditions(v1, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Knight", "骑士", "feudal_knight", "受封骑士")
                }, "batch_001");
                Assert.True(ai.Changed);
                var doc2 = engine.LoadOrCreate(pkg);
                string before = GlossaryTestKit.Json(doc2);
                string ghost = "t_00000000000000000000";

                Assert.Same(doc2, engine.ApproveTerm(doc2, ghost, "alice"));
                Assert.Contains(engine.LastWarnings, w => w.Contains("approveTermNotFound"));
                Assert.Same(doc2, engine.LockTerm(doc2, ghost, "alice"));
                Assert.Contains(engine.LastWarnings, w => w.Contains("lockTermNotFound"));
                Assert.Same(doc2, engine.UnlockTerm(doc2, ghost, "alice"));
                Assert.Contains(engine.LastWarnings, w => w.Contains("unlockTermNotFound"));
                Assert.Same(doc2, engine.DeprecateTerm(doc2, ghost, "alice"));
                Assert.Contains(engine.LastWarnings, w => w.Contains("deprecateTermNotFound"));
                Assert.Same(doc2, engine.EditTerm(doc2, ghost, "alice", newTargetTerm: "X"));
                Assert.Contains(engine.LastWarnings, w => w.Contains("editTermNotFound"));
                Assert.Same(doc2, engine.ResolveConflict(doc2, "c_missing", "alice", true));
                Assert.Contains(engine.LastWarnings, w => w.Contains("resolveConflictNotFound"));
                Assert.Same(doc2, engine.LockTerm(doc2, null, "alice"));
                Assert.Same(doc2, engine.ApproveTerm(doc2, "  ", "alice"));
                Assert.Same(doc2, engine.DeprecateTerm(doc2, ghost, "alice", "because"));
                Assert.Same(doc2, engine.ReplaceTargetsBySense(doc2, "Order", "no_sense", "X", "alice"));
                Assert.Equal(before, GlossaryTestKit.Json(engine.LoadOrCreate(pkg)));
                Assert.Equal(new List<int> { 1, 2 }, engine.Store.ListVersions(pkg));

                // 参数契约错误 → 明确异常，不写版本。
                Assert.Throws<ArgumentException>(() => engine.ApproveTerm(doc2, ghost, "  "));
                Assert.Throws<ArgumentException>(() => engine.LockTerm(doc2, ghost, null));
                Assert.Throws<ArgumentException>(() => engine.UnlockTerm(doc2, ghost, " "));
                Assert.Throws<ArgumentException>(() => engine.DeprecateTerm(doc2, ghost, ""));
                Assert.Throws<ArgumentException>(() => engine.EditTerm(doc2, ghost, ""));
                Assert.Throws<ArgumentException>(() => engine.ResolveConflict(doc2, "c_missing", "", true));
                Assert.Throws<ArgumentNullException>(() => engine.ApproveTerm(null, ghost, "alice"));
                Assert.Throws<ArgumentNullException>(() => engine.LockTerm(null, ghost, "alice"));
                Assert.Throws<ArgumentNullException>(() => engine.UnlockTerm(null, ghost, "alice"));
                Assert.Throws<ArgumentNullException>(() => engine.DeprecateTerm(null, ghost, "alice"));
                Assert.Throws<ArgumentNullException>(() => engine.EditTerm(null, ghost, "alice"));
                Assert.Throws<ArgumentNullException>(() => engine.ResolveConflict(null, "c_missing", "alice", true));
                Assert.Throws<ArgumentException>(() => engine.LockTerm(new GlossaryDocument { Version = 1, ModPackageId = "" }, ghost, "alice"));
                Assert.Equal(new List<int> { 1, 2 }, engine.Store.ListVersions(pkg));
            }
        }

        [Fact]
        public void HumanSequence_NeverRewritesOldVersionFiles_AndLogsEveryChange()
        {
            using (var ws = new TestWorkspace())
            {
                var engine = GlossaryTestKit.NewEngine(ws);
                const string pkg = "test.human.appendonly";
                var v1 = GlossaryTestKit.NewInitialized(ws, pkg, out engine);
                var recorded = new Dictionary<int, string>();
                recorded[1] = RcleHashing.Sha256FileHex(GlossaryTestKit.VersionPath(ws, pkg, 1));

                var v2 = engine.AddHumanTerm(v1, GlossaryTestKit.Add("Knight", "骑士", "feudal_knight", "受封骑士"), "alice");
                Assert.Equal(2, v2.Version);
                recorded[2] = RcleHashing.Sha256FileHex(GlossaryTestKit.VersionPath(ws, pkg, 2));
                string knightId = GlossaryTestKit.Find(v2, "Knight", "feudal_knight").TermId;

                var v3 = engine.EditTerm(v2, knightId, "alice", newTargetTerm: "骑士长");
                Assert.Equal(3, v3.Version);
                recorded[3] = RcleHashing.Sha256FileHex(GlossaryTestKit.VersionPath(ws, pkg, 3));

                var v4 = engine.UnlockTerm(v3, knightId, "alice");
                Assert.Equal(4, v4.Version);
                recorded[4] = RcleHashing.Sha256FileHex(GlossaryTestKit.VersionPath(ws, pkg, 4));

                var v5 = engine.LockTerm(v4, knightId, "alice");
                Assert.Equal(5, v5.Version);
                recorded[5] = RcleHashing.Sha256FileHex(GlossaryTestKit.VersionPath(ws, pkg, 5));

                var v6 = engine.DeprecateTerm(v5, knightId, "alice", "end of life");
                Assert.Equal(6, v6.Version);
                recorded[6] = RcleHashing.Sha256FileHex(GlossaryTestKit.VersionPath(ws, pkg, 6));

                Assert.Equal(new List<int> { 1, 2, 3, 4, 5, 6 }, engine.Store.ListVersions(pkg));
                foreach (var kv in recorded)
                {
                    string path = GlossaryTestKit.VersionPath(ws, pkg, kv.Key);
                    Assert.True(File.Exists(path));
                    Assert.Equal(kv.Value, RcleHashing.Sha256FileHex(path));
                }
                Assert.Equal("initialize", v1.ChangeLog.Single().Operation);
                Assert.Equal(6, v6.ChangeLog.Count);

                var log = engine.Store.LoadLog(pkg);
                Assert.Equal(new[] { "initialize", "human.add", "edit", "unlock", "lock", "deprecate" }, log.Select(c => c.Operation).ToArray());
                Assert.All(log, c => Assert.False(string.IsNullOrEmpty(c.AtUtc)));
                Assert.All(log, c => Assert.False(string.IsNullOrEmpty(c.Actor)));
                Assert.Equal(log.Count, engine.LoadOrCreate(pkg).ChangeLog.Count);
                Assert.Equal("Deprecated", GlossaryTestKit.Find(engine.LoadOrCreate(pkg), "Knight", "feudal_knight").Status);
            }
        }
    }
}
