using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Rcle.Core.Models;
using Rcle.Core.Storage;
using Rcle.Core.Util;
using Xunit;

namespace Rcle.Tests
{
    public class StoreRecoveryTests
    {
        [Fact]
        public void TruncatedWalTail_IsIgnored_AndNewWritesStillLoad()
        {
            using (var ws = new TestWorkspace())
            {
                var store = ws.NewStore();
                string pkg = "rcle.wal.test";
                var u1 = ws.MakeUnit(pkg, "k1", "One");
                var u2 = ws.MakeUnit(pkg, "k2", "Two");
                string reason;
                Assert.True(store.AcceptAiTranslation(ws.MakeRecord(u1, "一"), out reason));
                // Simulate a crash in the middle of writing the last WAL line.
                File.AppendAllText(store.Layout.TranslationWalPath, "{\"seq\":99,\"kind\":\"ai\",\"records\":[{\"unitId\":\"broken", new UTF8Encoding(false));

                var reopened = new RcleStore(ws.DataRoot);
                Assert.NotEmpty(reopened.LoadWarnings);
                Assert.Equal("一", reopened.GetEffectiveRecord(pkg, u1.Id, "zh-CN").Translation);
                Assert.Null(reopened.GetEffectiveRecord(pkg, u2.Id, "zh-CN"));

                Assert.True(reopened.AcceptAiTranslation(ws.MakeRecord(u2, "二"), out reason));
                var third = new RcleStore(ws.DataRoot);
                Assert.Equal("一", third.GetEffectiveRecord(pkg, u1.Id, "zh-CN").Translation);
                Assert.Equal("二", third.GetEffectiveRecord(pkg, u2.Id, "zh-CN").Translation);
            }
        }

        [Fact]
        public void Compact_PreservesEverything_AndBackupCanRollBack()
        {
            using (var ws = new TestWorkspace())
            {
                var store = ws.NewStore();
                string pkg = "rcle.compact.test";
                var units = new List<TranslationUnit>();
                for (int i = 0; i < 5; i++) units.Add(ws.MakeUnit(pkg, "k" + i, "Text " + i));
                var records = units.Select((u, i) => ws.MakeRecord(u, "文本" + i)).ToList();
                var rejected = new List<RejectedRecord>();
                Assert.Equal(5, store.AcceptAiTranslations(records, rejected));

                string backupBefore = store.CreateBackup("precompact_manual");
                store.Compact();
                Assert.Equal(0, new FileInfo(store.Layout.TranslationWalPath).Length);
                Assert.True(new FileInfo(store.Layout.TranslationSnapshotPath).Length > 0);

                var reopened = new RcleStore(ws.DataRoot);
                Assert.Empty(reopened.LoadWarnings.Where(w => w.StartsWith("walLineIgnored")));
                for (int i = 0; i < units.Count; i++)
                    Assert.Equal("文本" + i, reopened.GetEffectiveRecord(pkg, units[i].Id, "zh-CN").Translation);

                // New writes after compaction append to a fresh WAL and survive a reload.
                var extra = ws.MakeUnit(pkg, "extra", "Extra");
                string reason;
                Assert.True(reopened.AcceptAiTranslation(ws.MakeRecord(extra, "额外"), out reason));
                var after = new RcleStore(ws.DataRoot);
                Assert.Equal("额外", after.GetEffectiveRecord(pkg, extra.Id, "zh-CN").Translation);
                Assert.Equal("文本0", after.GetEffectiveRecord(pkg, units[0].Id, "zh-CN").Translation);

                // Roll back to the pre-compaction backup: every record is back, the extra one is gone.
                Assert.True(after.RestoreBackup(backupBefore));
                Assert.Equal(5, after.GetAllLatestRecords(pkg, "zh-CN").Count);
                Assert.Null(after.GetEffectiveRecord(pkg, extra.Id, "zh-CN"));
                Assert.Equal("文本4", after.GetEffectiveRecord(pkg, units[4].Id, "zh-CN").Translation);
            }
        }

        [Fact]
        public void ImportedTranslations_AreProtectedWhileHashMatches_AndReplacedAfterSourceChange()
        {
            using (var ws = new TestWorkspace())
            {
                var store = ws.NewStore();
                string pkg = "rcle.import.protect";
                var unit = ws.MakeUnit(pkg, "greeting", "Hello");
                var imported = ws.MakeRecord(unit, "您好(旧汉化)");
                imported.State = TranslationStates.Imported;
                Assert.True(store.ImportTranslation(imported, false));
                Assert.False(store.ImportTranslation(ws.MakeRecord(unit, "另一个旧汉化"), false));

                string reason;
                var sameSource = ws.MakeRecord(unit, "你好");
                Assert.False(store.AcceptAiTranslation(sameSource, out reason));
                Assert.Equal("protected:imported", reason);
                Assert.Equal("您好(旧汉化)", store.GetEffectiveRecord(pkg, unit.Id, "zh-CN").Translation);

                // Source changed: the imported value is stale and can be replaced by a new AI translation.
                var changed = ws.MakeRecord(unit, "Hello there");
                changed.SourceText = "Hello there";
                changed.SourceHash = RcleHashing.Sha256Hex("Hello there");
                Assert.True(store.AcceptAiTranslation(changed, out reason));
                Assert.Equal("Hello there", store.GetEffectiveRecord(pkg, unit.Id, "zh-CN").SourceText);
                Assert.Equal("Hello there", store.GetEffectiveRecord(pkg, unit.Id, "zh-CN").Translation);

                // Human edit always wins, even for a changed source.
                var manual = ws.MakeRecord(unit, "人工译文");
                manual.SourceHash = "changed-hash";
                store.SetManualTranslation(manual, true, "human test");
                var retry = ws.MakeRecord(unit, "AI again");
                retry.SourceHash = "changed-hash";
                Assert.False(store.AcceptAiTranslation(retry, out reason));
                Assert.StartsWith("protected:", reason);
                Assert.Equal("人工译文", store.GetEffectiveRecord(pkg, unit.Id, "zh-CN").Translation);
            }
        }

        [Fact]
        public void UnitsBatchesAndModMeta_RoundTrip_AndPackageIdsAreListed()
        {
            using (var ws = new TestWorkspace())
            {
                var store = ws.NewStore();
                string pkgA = "Author.ModA";
                string pkgB = "author.modb";
                var unitsA = new List<TranslationUnit> { ws.MakeUnit(pkgA, "k1", "One"), ws.MakeUnit(pkgA, "k2", "Two") };
                store.SaveUnits(pkgA, unitsA);
                store.SaveModMeta(pkgA, "Mod A", @"C:\Games\RimWorld\Mods\ModA");
                store.SaveModMeta(pkgB, "Mod B", @"C:\Games\RimWorld\Mods\ModB");
                store.SaveUnits(pkgB, new List<TranslationUnit> { ws.MakeUnit(pkgB, "k1", "One") });

                var ids = store.Layout.ListPackageIds();
                Assert.Contains(pkgA, ids);
                Assert.Contains(pkgB, ids);
                Assert.Equal(pkgA, store.Layout.ReadPackageIdFromDir(store.Layout.ModDir(pkgA)));

                var back = store.LoadUnits(pkgA);
                Assert.Equal(2, back.Count);
                Assert.Equal(unitsA[0].Id, back[0].Id);
                Assert.Equal("One", back[0].SourceText);

                var b1 = new BatchRecord { BatchId = "batch_001", ModPackageId = pkgA, TargetLanguage = "zh-CN", BatchIndex = 1, Status = RunStatuses.Completed, ItemCount = 2, AcceptedCount = 2 };
                var b2 = new BatchRecord { BatchId = "batch_002", ModPackageId = pkgA, TargetLanguage = "zh-CN", BatchIndex = 2, Status = RunStatuses.CompletedWithFailures, ItemCount = 1, AcceptedCount = 0, FailedCount = 1 };
                store.SaveBatch(b2);
                store.SaveBatch(b1);
                var batches = store.LoadBatches(pkgA);
                Assert.Equal(new[] { 1, 2 }, batches.Select(b => b.BatchIndex).ToArray());
                Assert.Equal(3, store.NextBatchIndex(pkgA));

                store.SaveRunSummary(pkgA, new ModRunSummary { ModPackageId = pkgA, Status = RunStatuses.CompletedWithFailures, ItemsTranslated = 2, ItemsFailed = 1 });
                Assert.Equal(RunStatuses.CompletedWithFailures, store.LoadRunSummary(pkgA).Status);

                store.SaveModDocument(pkgA, "report-extra.json", new Dictionary<string, int> { { "count", 2 } });
                var loaded = store.LoadModDocument<Dictionary<string, int>>(pkgA, "report-extra.json");
                Assert.Equal(2, loaded["count"]);
            }
        }

        [Fact]
        public void AiAcceptanceIncrementsRevision_AndRejectsDangerousRestoreOutsideBackups()
        {
            using (var ws = new TestWorkspace())
            {
                var store = ws.NewStore();
                string pkg = "rcle.rev.test";
                var unit = ws.MakeUnit(pkg, "k", "Hello");
                string reason;
                Assert.True(store.AcceptAiTranslation(ws.MakeRecord(unit, "你好"), out reason));
                Assert.Equal(1, store.GetEffectiveRecord(pkg, unit.Id, "zh-CN").Revision);
                // Same translation again is not a new change.
                Assert.False(store.AcceptAiTranslation(ws.MakeRecord(unit, "你好"), out reason));
                Assert.Equal("unchanged", reason);
                // A different AI translation is a new revision (still AI state).
                Assert.True(store.AcceptAiTranslation(ws.MakeRecord(unit, "您好"), out reason));
                var r = store.GetEffectiveRecord(pkg, unit.Id, "zh-CN");
                Assert.Equal(2, r.Revision);
                Assert.Equal("您好", r.Translation);
                // Manual edit makes it human-owned; state transitions are audited through revisions.
                store.SetRecordState(pkg, unit.Id, "zh-CN", TranslationStates.ManualLocked, "test lock");
                r = store.GetEffectiveRecord(pkg, unit.Id, "zh-CN");
                Assert.Equal(TranslationStates.ManualLocked, r.State);
                Assert.Equal(3, r.Revision);

                Assert.Throws<InvalidOperationException>(() => store.RestoreBackup(ws.Root));
            }
        }
    }
}
