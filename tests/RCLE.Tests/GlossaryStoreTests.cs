using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Rcle.Core.Glossary;
using Rcle.Core.Models;
using Rcle.Core.Storage;
using Rcle.Core.Util;
using Xunit;

namespace Rcle.Tests
{
    public class GlossaryStoreTests
    {
        private static GlossaryDocument Doc(string packageId, int version, string contentHash, bool withChange = true)
        {
            var doc = new GlossaryDocument
            {
                SchemaVersion = 1,
                ModPackageId = packageId,
                Version = version,
                CreatedAtUtc = "2026-12-17T00:00:00.000Z",
                UpdatedAtUtc = "2026-12-17T00:00:00.000Z",
                PreviousContentHash = "",
                ContentHash = contentHash,
                Terms = new List<GlossaryTerm>(),
                Conflicts = new List<GlossaryConflict>(),
                ChangeLog = new List<GlossaryChange>()
            };
            if (withChange)
            {
                doc.ChangeLog.Add(new GlossaryChange
                {
                    Version = version,
                    AtUtc = "2026-12-17T00:00:00.000Z",
                    Actor = "test",
                    Operation = "edit",
                    SourceTerm = "Knight",
                    SenseId = "s",
                    NewTarget = "骑士",
                    NewStatus = GlossaryStatuses.Candidate,
                    Note = "v" + version
                });
            }
            return doc;
        }

        [Fact]
        public void LoadCurrent_NoFiles_ReturnsEmptyVersionZeroDocument()
        {
            using (var ws = new TestWorkspace())
            {
                var store = GlossaryTestKit.NewStore(ws);
                var doc = store.LoadCurrent("test.empty");

                Assert.Equal(0, doc.Version);
                Assert.Equal("test.empty", doc.ModPackageId);
                Assert.NotNull(doc.Terms);
                Assert.NotNull(doc.Conflicts);
                Assert.NotNull(doc.ChangeLog);
                Assert.Empty(doc.Terms);
                Assert.Empty(doc.Conflicts);
                Assert.Empty(doc.ChangeLog);
                Assert.Equal("", doc.ContentHash);
                Assert.Equal("", doc.PreviousContentHash);

                Assert.Empty(store.ListVersions("test.empty"));
                Assert.Null(store.LoadVersion("test.empty", 1));
                Assert.Null(store.LoadVersion("test.empty", 0));
                Assert.Empty(store.LoadLog("test.empty"));
                Assert.False(File.Exists(GlossaryTestKit.VersionPath(ws, "test.empty", 1)));
                Assert.Throws<ArgumentException>(() => store.LoadCurrent("  "));
                Assert.Throws<ArgumentException>(() => store.LoadVersion("", 1));
                Assert.Throws<ArgumentException>(() => store.ListVersions(null));
                Assert.Throws<ArgumentException>(() => store.LoadLog(""));
                Assert.Throws<ArgumentNullException>(() => new GlossaryStore((RcleDataLayout)null));
            }
        }

        [Fact]
        public void SaveNewVersion_WritesSnapshot_ListVersions_LoadVersion_Reopen()
        {
            using (var ws = new TestWorkspace())
            {
                var layout = new RcleDataLayout(ws.DataRoot);
                var store = new GlossaryStore(layout);
                var doc1 = Doc("test.store", 1, "content-hash-1");
                doc1.Terms.Add(new GlossaryTerm
                {
                    TermId = RcleIds.TermId("test.store", "Knight", "feudal_knight"),
                    ModPackageId = "test.store",
                    SourceTerm = "Knight",
                    TargetTerm = "骑士",
                    SenseId = "feudal_knight",
                    Status = GlossaryStatuses.Candidate
                });

                var returned = store.SaveNewVersion(doc1);
                Assert.Same(doc1, returned);
                string v1Path = layout.GlossaryVersionPath("test.store", 1);
                Assert.True(File.Exists(v1Path));
                // SaveNewVersion 不修改调用者文档内容（ContentHash 由引擎计算）。
                Assert.Equal("content-hash-1", doc1.ContentHash);

                var reopened = new GlossaryStore(new RcleDataLayout(ws.DataRoot));
                Assert.Equal(new List<int> { 1 }, reopened.ListVersions("test.store"));
                var current = reopened.LoadCurrent("test.store");
                Assert.Equal(1, current.Version);
                Assert.Equal("test.store", current.ModPackageId);
                Assert.Single(current.Terms);
                Assert.Equal("Knight", current.Terms[0].SourceTerm);
                Assert.Equal("骑士", current.Terms[0].TargetTerm);
                Assert.Equal("feudal_knight", current.Terms[0].SenseId);
                Assert.Single(current.ChangeLog);
                Assert.Equal("v1", current.ChangeLog[0].Note);

                var v1 = reopened.LoadVersion("test.store", 1);
                Assert.NotNull(v1);
                Assert.Equal(1, v1.Version);
                Assert.Equal("骑士", v1.Terms[0].TargetTerm);

                var doc2 = doc1.Clone();
                doc2.Version = 2;
                doc2.ContentHash = "content-hash-2";
                doc2.PreviousContentHash = "content-hash-1";
                doc2.ChangeLog.Add(new GlossaryChange { Version = 2, AtUtc = "2026-12-17T00:00:01.000Z", Actor = "test", Operation = "edit", Note = "v2" });
                reopened.SaveNewVersion(doc2);

                Assert.Equal(new List<int> { 1, 2 }, reopened.ListVersions("test.store"));
                var current2 = reopened.LoadCurrent("test.store");
                Assert.Equal(2, current2.Version);
                Assert.Equal("content-hash-2", current2.ContentHash);
                Assert.Equal("content-hash-1", current2.PreviousContentHash);
                Assert.Equal(2, current2.ChangeLog.Count);
                Assert.Equal("骑士", reopened.LoadVersion("test.store", 1).Terms[0].TargetTerm);
                Assert.Null(reopened.LoadVersion("test.store", 3));
                Assert.Null(reopened.LoadVersion("test.store", 0));
                Assert.Null(reopened.LoadVersion("test.store", -1));
            }
        }

        [Fact]
        public void SaveNewVersion_RejectsNonIncreasingVersions_AndNeverRewritesOldFiles()
        {
            using (var ws = new TestWorkspace())
            {
                var layout = new RcleDataLayout(ws.DataRoot);
                var store = new GlossaryStore(layout);
                const string pkg = "test.appendonly";
                store.SaveNewVersion(Doc(pkg, 1, "h1"));

                string v1Path = layout.GlossaryVersionPath(pkg, 1);
                byte[] v1Bytes = File.ReadAllBytes(v1Path);
                string v1Sha = RcleHashing.Sha256FileHex(v1Path);
                string dir = layout.GlossaryDir(pkg);

                // 同版本号（不同内容）必须被拒绝，且原文件字节不变。
                var dup = Doc(pkg, 1, "h1-changed");
                dup.Terms.Add(new GlossaryTerm { TermId = "t_x", SourceTerm = "X", TargetTerm = "叉", Status = GlossaryStatuses.Candidate });
                Assert.Throws<InvalidOperationException>(() => store.SaveNewVersion(dup));
                Assert.Equal(v1Sha, RcleHashing.Sha256FileHex(v1Path));
                Assert.Equal(v1Bytes, File.ReadAllBytes(v1Path));
                Assert.Equal("h1", store.LoadCurrent(pkg).ContentHash);
                Assert.Empty(store.LoadCurrent(pkg).Terms);

                // 不能跳过当前版本直接重写更小版本；也不能版本号 0 / 负数。
                Assert.Throws<ArgumentException>(() => store.SaveNewVersion(Doc(pkg, 0, "h0")));
                Assert.Throws<ArgumentException>(() => store.SaveNewVersion(Doc(pkg, -1, "h-1")));
                Assert.Throws<ArgumentNullException>(() => store.SaveNewVersion(null));
                Assert.Throws<ArgumentException>(() => store.SaveNewVersion(new GlossaryDocument { ModPackageId = "", Version = 2 }));
                Assert.Throws<ArgumentException>(() => store.SaveNewVersion(new GlossaryDocument { ModPackageId = pkg, Version = 0 }));

                store.SaveNewVersion(Doc(pkg, 2, "h2"));
                Assert.Equal(v1Bytes, File.ReadAllBytes(v1Path));
                Assert.Equal(v1Sha, RcleHashing.Sha256FileHex(v1Path));
                byte[] v2Bytes = File.ReadAllBytes(layout.GlossaryVersionPath(pkg, 2));
                string v2Sha = RcleHashing.Sha256FileHex(layout.GlossaryVersionPath(pkg, 2));

                var v3 = Doc(pkg, 3, "h3");
                store.SaveNewVersion(v3);
                Assert.Equal(v1Sha, RcleHashing.Sha256FileHex(v1Path));
                Assert.Equal(v2Sha, RcleHashing.Sha256FileHex(layout.GlossaryVersionPath(pkg, 2)));
                Assert.Equal(v2Bytes, File.ReadAllBytes(layout.GlossaryVersionPath(pkg, 2)));
                Assert.Equal(v1Bytes, File.ReadAllBytes(v1Path));
                Assert.Equal(new List<int> { 1, 2, 3 }, store.ListVersions(pkg));
                Assert.Equal(3, store.LoadCurrent(pkg).Version);

                // 回退尝试永远失败，旧字节保持原样。
                Assert.Throws<InvalidOperationException>(() => store.SaveNewVersion(Doc(pkg, 2, "h2-again")));
                Assert.Throws<InvalidOperationException>(() => store.SaveNewVersion(Doc(pkg, 3, "h3-again")));
                Assert.Equal(v1Sha, RcleHashing.Sha256FileHex(v1Path));
                Assert.Equal(v2Sha, RcleHashing.Sha256FileHex(layout.GlossaryVersionPath(pkg, 2)));

                // 新文件原子落盘后不留下临时/备份文件。
                Assert.Empty(Directory.GetFiles(dir, "*.bak"));
                Assert.Empty(Directory.GetFiles(dir, "*.tmp-*"));
            }
        }

        [Fact]
        public void SaveNewVersion_AppendsOnlyUnloggedChangeLogEntries()
        {
            using (var ws = new TestWorkspace())
            {
                var store = GlossaryTestKit.NewStore(ws);
                const string pkg = "test.log";
                string logPath = GlossaryTestKit.LogPath(ws, pkg);

                var d1 = Doc(pkg, 1, "h1");
                d1.ChangeLog.Add(new GlossaryChange { Version = 1, AtUtc = "2026-12-17T00:00:00.000Z", Actor = "test", Operation = "edit", SourceTerm = "A", NewTarget = "甲", Note = "second" });
                store.SaveNewVersion(d1);
                Assert.Equal(2, File.ReadAllLines(logPath, Encoding.UTF8).Length);
                var log1 = store.LoadLog(pkg);
                Assert.Equal(2, log1.Count);
                Assert.Equal("Knight", log1[0].SourceTerm);
                Assert.Equal("A", log1[1].SourceTerm);

                // 文档的 ChangeLog 累积：旧条目已入日志，只有 Version=2 的 2 条新条目会被追加。
                var d2 = d1.Clone();
                d2.Version = 2;
                d2.ContentHash = "h2";
                d2.ChangeLog.Add(new GlossaryChange { Version = 2, AtUtc = "2026-12-17T00:00:01.000Z", Actor = "test", Operation = "edit", SourceTerm = "B", NewTarget = "乙", Note = "b" });
                d2.ChangeLog.Add(new GlossaryChange { Version = 2, AtUtc = "2026-12-17T00:00:01.000Z", Actor = "test", Operation = "edit", SourceTerm = "C", NewTarget = "丙", Note = "c" });
                store.SaveNewVersion(d2);
                Assert.Equal(4, File.ReadAllLines(logPath, Encoding.UTF8).Length);
                var log2 = store.LoadLog(pkg);
                Assert.Equal(4, log2.Count);
                Assert.Equal(new[] { "Knight", "A", "B", "C" }, log2.Select(c => c.SourceTerm).ToArray());

                // 没有新增 ChangeLog 的版本：只写快照，不重复写日志。
                var d3 = d2.Clone();
                d3.Version = 3;
                d3.ContentHash = "h3";
                store.SaveNewVersion(d3);
                Assert.Equal(4, File.ReadAllLines(logPath, Encoding.UTF8).Length);
                Assert.Equal(3, store.LoadCurrent(pkg).Version);
                Assert.Equal(4, store.LoadLog(pkg).Count);

                // 手工在版本文件的 ChangeLog 里塞入旧条目（模拟历史文档）：已入日志的不会重复，
                // 尚未入日志的（这里是一条伪造的 v1 条目）会被补齐。
                var d4 = d3.Clone();
                d4.Version = 4;
                d4.ContentHash = "h4";
                d4.ChangeLog.Insert(0, new GlossaryChange { Version = 1, AtUtc = "2026-12-17T00:00:00.000Z", Actor = "test", Operation = "edit", SourceTerm = "backfilled", NewTarget = "补", Note = "backfill" });
                store.SaveNewVersion(d4);
                Assert.Equal(5, File.ReadAllLines(logPath, Encoding.UTF8).Length);
                var log4 = store.LoadLog(pkg);
                Assert.Equal(5, log4.Count);
                Assert.Equal(1, log4.Count(c => c.SourceTerm == "backfilled"));
                Assert.Equal(1, log4.Count(c => c.SourceTerm == "A"));
                Assert.Equal(1, log4.Count(c => c.SourceTerm == "Knight"));
                Assert.Equal(1, log4.Count(c => c.SourceTerm == "B"));
                Assert.Equal(1, log4.Count(c => c.SourceTerm == "C"));
            }
        }

        [Fact]
        public void LoadCurrent_SkipsCorruptOrForeignVersionFiles_AndWarns()
        {
            using (var ws = new TestWorkspace())
            {
                var layout = new RcleDataLayout(ws.DataRoot);
                var store = new GlossaryStore(layout);
                const string pkg = "test.corrupt";
                store.SaveNewVersion(Doc(pkg, 1, "h1"));

                // 最高版本文件损坏：退回到 v1，且警告说明版本 2 损坏。
                string badV2 = layout.GlossaryVersionPath(pkg, 2);
                File.WriteAllText(badV2, "{ this is not valid json", new UTF8Encoding(false));
                store.ClearWarnings();
                var current = store.LoadCurrent(pkg);
                Assert.Equal(1, current.Version);
                Assert.Equal("h1", current.ContentHash);
                Assert.Contains(store.Warnings, w => w.Contains("glossaryVersionCorrupt") && w.Contains("2"));
                Assert.Equal(new List<int> { 1 }, store.ListVersions(pkg));
                Assert.Null(store.LoadVersion(pkg, 2));

                // 损坏文件占用的版本号不可被覆盖，但更高版本仍可写入并成为当前版本。
                Assert.Throws<InvalidOperationException>(() => store.SaveNewVersion(Doc(pkg, 2, "h2")));
                Assert.Equal("{ this is not valid json", File.ReadAllText(badV2, Encoding.UTF8));
                store.SaveNewVersion(Doc(pkg, 4, "h4"));
                store.ClearWarnings();
                Assert.Equal(4, store.LoadCurrent(pkg).Version);
                Assert.Equal("h4", store.LoadCurrent(pkg).ContentHash);
                Assert.Equal(new List<int> { 1, 4 }, store.ListVersions(pkg));

                // 版本字段与文件名不符 → 跳过。
                var wrong = Doc(pkg, 3, "h3");
                RcleAtomicFile.WriteAllText(layout.GlossaryVersionPath(pkg, 5), RcleJson.SerializeForStorage(wrong), false);
                store.ClearWarnings();
                Assert.Equal(4, store.LoadCurrent(pkg).Version);
                Assert.Null(store.LoadVersion(pkg, 5));
                Assert.Contains(store.Warnings, w => w.Contains("glossaryVersionMismatch"));

                // 其它 Mod 的文档被错放到本 Mod 目录 → 不能作为本 Mod 的当前术语表。
                var foreign = Doc(pkg, 1, "foreign");
                RcleAtomicFile.WriteAllText(layout.GlossaryVersionPath("test.foreign", 1), RcleJson.SerializeForStorage(foreign), false);
                store.ClearWarnings();
                var foreignCurrent = store.LoadCurrent("test.foreign");
                Assert.Equal(0, foreignCurrent.Version);
                Assert.Equal("test.foreign", foreignCurrent.ModPackageId);
                Assert.Empty(foreignCurrent.Terms);
                Assert.Contains(store.Warnings, w => w.Contains("glossaryPackageMismatch"));
                Assert.Null(store.LoadVersion("test.foreign", 1));

                // 空文件与 "null" 也是损坏数据，不崩。
                Directory.CreateDirectory(layout.GlossaryDir("test.junk"));
                File.WriteAllText(layout.GlossaryVersionPath("test.junk", 7), "", new UTF8Encoding(false));
                File.WriteAllText(layout.GlossaryVersionPath("test.junk", 8), "null", new UTF8Encoding(false));
                var junk = store.LoadCurrent("test.junk");
                Assert.Equal(0, junk.Version);
            }
        }

        [Fact]
        public void LoadLog_SkipsBadLines_AndSurvivesTruncatedTail()
        {
            using (var ws = new TestWorkspace())
            {
                var store = GlossaryTestKit.NewStore(ws);
                const string pkg = "test.badlog";
                var doc = Doc(pkg, 1, "h1");
                store.SaveNewVersion(doc);
                string logPath = GlossaryTestKit.LogPath(ws, pkg);
                File.AppendAllText(logPath, "\n{ broken json line\n{\"version\":1,\"actor\":\"truncated\"", new UTF8Encoding(false));

                store.ClearWarnings();
                var log = store.LoadLog(pkg);
                Assert.Single(log);
                Assert.Equal("Knight", log[0].SourceTerm);
                Assert.Contains(store.Warnings, w => w.Contains("glossaryLogLineIgnored"));

                // 日志坏行不影响后续版本保存与日志追加；新条目仍然追加到末尾。
                store.ClearWarnings();
                var d2 = doc.Clone();
                d2.Version = 2;
                d2.ContentHash = "h2";
                d2.ChangeLog.Add(new GlossaryChange { Version = 2, AtUtc = "2026-12-17T00:00:02.000Z", Actor = "test", Operation = "edit", SourceTerm = "second", NewTarget = "二", Note = "two" });
                store.SaveNewVersion(d2);
                Assert.Equal(2, store.LoadCurrent(pkg).Version);
                var logAfter = store.LoadLog(pkg);
                Assert.Equal(2, logAfter.Count);
                Assert.Contains(logAfter, c => c.SourceTerm == "second" && c.Version == 2);
            }
        }
    }
}
