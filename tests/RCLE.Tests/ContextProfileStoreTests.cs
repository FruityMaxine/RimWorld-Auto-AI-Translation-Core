// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Rcle.Core.Context;
using Rcle.Core.Models;
using Rcle.Core.Storage;
using Rcle.Core.Util;
using Xunit;

namespace Rcle.Tests
{
    public class ContextProfileStoreTests
    {
        private const string Pkg = "test.profile.store";

        private static ModProfile MakeProfile(string packageId = Pkg)
        {
            return new ModProfile
            {
                PackageId = packageId,
                ModName = "Store Test Mod",
                Author = "Tester",
                Genre = new List<string> { "medieval" },
                TechnologyLevel = "低技术（中世纪／封建）",
                HistoricalEra = "中世纪",
                WorldSetting = "中世纪封建领地",
                SocialStructure = "封建等级制度（领主／封臣／农奴）",
                MajorConcepts = new List<string> { "Knight" },
                TranslationStyle = ModProfileBuilder.NeutralTranslationStyle,
                SourceMetadata = new List<string> { "About.xml", "rules.genre_lexicon" },
                Confidence = 0.85,
                Description = "A medieval test mod.",
                GeneratedBy = "rules.v1"
            };
        }

        private static ProfileStore NewStore(TestWorkspace ws)
        {
            return new ProfileStore(new RcleDataLayout(ws.DataRoot));
        }

        [Fact]
        public void Save_FirstTime_IsVersion1_AndWritesProfileAndHistory()
        {
            using (var ws = new TestWorkspace("ctx-store"))
            {
                var layout = new RcleDataLayout(ws.DataRoot);
                var store = new ProfileStore(layout);
                ModProfile p = MakeProfile();

                ModProfile saved = store.Save(p);

                Assert.Equal(1, saved.ProfileVersion);
                Assert.Equal(1, p.ProfileVersion);
                Assert.False(string.IsNullOrWhiteSpace(saved.CreatedAtUtc));
                Assert.False(string.IsNullOrWhiteSpace(saved.UpdatedAtUtc));
                Assert.EndsWith("Z", saved.UpdatedAtUtc);
                Assert.Equal(saved.CreatedAtUtc, saved.UpdatedAtUtc);
                Assert.NotNull(saved.ContentHash);
                Assert.Equal(64, saved.ContentHash.Length);
                Assert.Equal(ProfileStore.ComputeContentHash(saved), saved.ContentHash);

                string profilePath = layout.ProfilePath(Pkg);
                string historyPath = layout.ProfileHistoryPath(Pkg, 1);
                Assert.True(File.Exists(profilePath));
                Assert.True(File.Exists(historyPath));
                Assert.Equal(profilePath, Path.Combine(ws.DataRoot, "mods", "test.profile.store", "profile.json"));
                Assert.Equal(historyPath, Path.Combine(ws.DataRoot, "mods", "test.profile.store", "profile_history", "profile_v1.json"));

                string profileJson = File.ReadAllText(profilePath, Encoding.UTF8);
                string historyJson = File.ReadAllText(historyPath, Encoding.UTF8);
                Assert.Equal(profileJson, historyJson);
                Assert.Contains("\"profileVersion\": 1", profileJson);
                Assert.Contains("\"packageId\": \"test.profile.store\"", profileJson);
                Assert.Contains("\"worldSetting\": \"中世纪封建领地\"", profileJson);
                Assert.Contains("\"humanEditedFields\"", profileJson);
                byte[] bytes = File.ReadAllBytes(profilePath);
                Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);

                ModProfile loaded = store.Load(Pkg);
                Assert.NotNull(loaded);
                Assert.Equal(1, loaded.ProfileVersion);
                Assert.Equal("Store Test Mod", loaded.ModName);
                Assert.Equal(new[] { "medieval" }, loaded.Genre);
                Assert.Equal("中世纪封建领地", loaded.WorldSetting);
                Assert.Equal(saved.ContentHash, loaded.ContentHash);

                ModProfile v1 = store.LoadVersion(Pkg, 1);
                Assert.NotNull(v1);
                Assert.Equal(1, v1.ProfileVersion);
                Assert.Equal(saved.ContentHash, v1.ContentHash);
                Assert.Equal(new[] { 1 }, store.ListVersions(Pkg));

                Assert.Null(store.Load("missing.mod"));
                Assert.Null(store.LoadVersion(Pkg, 2));
                Assert.Null(store.LoadVersion(Pkg, 0));
                Assert.Empty(store.ListVersions("missing.mod"));
            }
        }

        [Fact]
        public void Save_UnchangedContent_DoesNotCreateNewVersion_AndReturnsExisting()
        {
            using (var ws = new TestWorkspace("ctx-store"))
            {
                var layout = new RcleDataLayout(ws.DataRoot);
                var store = new ProfileStore(layout);
                ModProfile p = MakeProfile();
                ModProfile first = store.Save(p);

                string profilePath = layout.ProfilePath(Pkg);
                string historyPath = layout.ProfileHistoryPath(Pkg, 1);
                byte[] profileBytes = File.ReadAllBytes(profilePath);
                byte[] historyBytes = File.ReadAllBytes(historyPath);

                // 只改瞬时字段（版本/时间/哈希），内容字段不变 → 不应产生新版本。
                p.ProfileVersion = 99;
                p.CreatedAtUtc = "1999-01-01T00:00:00.000Z";
                p.UpdatedAtUtc = "1999-01-01T00:00:00.000Z";
                p.ContentHash = "not-a-real-hash";

                ModProfile second = store.Save(p);

                Assert.NotNull(second);
                Assert.NotSame(p, second);
                Assert.Equal(1, second.ProfileVersion);
                Assert.Equal(first.ContentHash, second.ContentHash);
                Assert.Equal(first.CreatedAtUtc, second.CreatedAtUtc);
                Assert.Equal(new[] { 1 }, store.ListVersions(Pkg));
                Assert.Equal(profileBytes, File.ReadAllBytes(profilePath));
                Assert.Equal(historyBytes, File.ReadAllBytes(historyPath));
                Assert.False(File.Exists(layout.ProfileHistoryPath(Pkg, 2)));

                // 传入对象被回填为持久化元信息。
                Assert.Equal(1, p.ProfileVersion);
                Assert.Equal(first.ContentHash, p.ContentHash);
                Assert.Equal(first.CreatedAtUtc, p.CreatedAtUtc);
                Assert.Equal(first.UpdatedAtUtc, p.UpdatedAtUtc);
                Assert.Equal(first.ContentHash, store.Load(Pkg).ContentHash);
            }
        }

        [Fact]
        public void Save_ChangedContent_IncrementsVersion_AndNeverRewritesOldHistory()
        {
            using (var ws = new TestWorkspace("ctx-store"))
            {
                var layout = new RcleDataLayout(ws.DataRoot);
                var store = new ProfileStore(layout);
                ModProfile p = MakeProfile();
                ModProfile first = store.Save(p);
                string firstHash = first.ContentHash;
                string created = first.CreatedAtUtc;
                string history1 = layout.ProfileHistoryPath(Pkg, 1);
                string history1Text = File.ReadAllText(history1, Encoding.UTF8);

                Thread.Sleep(15);
                p.WorldSetting = "新的世界";
                p.MajorConcepts.Add("Manor");
                ModProfile second = store.Save(p);

                Assert.Equal(2, second.ProfileVersion);
                Assert.Equal(created, second.CreatedAtUtc);
                Assert.False(string.IsNullOrWhiteSpace(second.UpdatedAtUtc));
                Assert.NotEqual(second.ContentHash, firstHash);
                Assert.Equal(ProfileStore.ComputeContentHash(second), second.ContentHash);
                Assert.Equal(new[] { 1, 2 }, store.ListVersions(Pkg));
                Assert.Equal(history1Text, File.ReadAllText(history1, Encoding.UTF8));
                Assert.True(File.Exists(layout.ProfileHistoryPath(Pkg, 2)));
                Assert.Equal("新的世界", store.Load(Pkg).WorldSetting);
                Assert.Equal("中世纪封建领地", store.LoadVersion(Pkg, 1).WorldSetting);
                Assert.Equal("新的世界", store.LoadVersion(Pkg, 2).WorldSetting);
                Assert.Equal(new[] { "Knight", "Manor" }, store.LoadVersion(Pkg, 2).MajorConcepts);

                // 第三版：从磁盘加载后继续修改；v1/v2 历史文件必须保持原样。
                string history2Text = File.ReadAllText(layout.ProfileHistoryPath(Pkg, 2), Encoding.UTF8);
                ModProfile loaded = store.Load(Pkg);
                loaded.Description = "Third description.";
                Thread.Sleep(15);
                ModProfile third = store.Save(loaded);

                Assert.Equal(3, third.ProfileVersion);
                Assert.Equal(created, third.CreatedAtUtc);
                Assert.Equal(new[] { 1, 2, 3 }, store.ListVersions(Pkg));
                Assert.Equal(history1Text, File.ReadAllText(history1, Encoding.UTF8));
                Assert.Equal(history2Text, File.ReadAllText(layout.ProfileHistoryPath(Pkg, 2), Encoding.UTF8));
                Assert.Equal("A medieval test mod.", store.LoadVersion(Pkg, 2).Description);
                Assert.Equal("Third description.", store.LoadVersion(Pkg, 3).Description);
                Assert.Equal("Third description.", store.Load(Pkg).Description);
                Assert.Equal("A medieval test mod.", store.LoadVersion(Pkg, 1).Description);
                Assert.Equal(3, store.LoadVersion(Pkg, 3).ProfileVersion);
            }
        }

        [Fact]
        public void Save_WhenCurrentFileMissing_ContinuesAfterHistory_WithoutOverwriting()
        {
            using (var ws = new TestWorkspace("ctx-store"))
            {
                var layout = new RcleDataLayout(ws.DataRoot);
                var store = new ProfileStore(layout);
                ModProfile p = MakeProfile();
                store.Save(p);
                p.WorldSetting = "第二版世界";
                store.Save(p);
                string hist1Text = File.ReadAllText(layout.ProfileHistoryPath(Pkg, 1), Encoding.UTF8);
                string hist2Text = File.ReadAllText(layout.ProfileHistoryPath(Pkg, 2), Encoding.UTF8);

                File.Delete(layout.ProfilePath(Pkg));
                Assert.Null(store.Load(Pkg));

                p.WorldSetting = "第三版世界（缺当前文件）";
                ModProfile saved = store.Save(p);

                Assert.Equal(3, saved.ProfileVersion);
                Assert.Equal(new[] { 1, 2, 3 }, store.ListVersions(Pkg));
                Assert.Equal(hist1Text, File.ReadAllText(layout.ProfileHistoryPath(Pkg, 1), Encoding.UTF8));
                Assert.Equal(hist2Text, File.ReadAllText(layout.ProfileHistoryPath(Pkg, 2), Encoding.UTF8));
                Assert.Equal("第三版世界（缺当前文件）", store.LoadVersion(Pkg, 3).WorldSetting);
                Assert.Equal("第三版世界（缺当前文件）", store.Load(Pkg).WorldSetting);
            }
        }

        [Fact]
        public void Save_HumanEdited_KeepsAndMergesHumanFields_WithoutDeletingThem()
        {
            using (var ws = new TestWorkspace("ctx-store"))
            {
                var store = NewStore(ws);
                ModProfile p = MakeProfile();
                store.Save(p);

                // 人工编辑：把 WorldSetting 标为人工字段。
                ModProfile human1 = store.Load(Pkg);
                human1.WorldSetting = "人工世界";
                human1.HumanEditedFields = new List<string> { "WorldSetting" };
                ModProfile saved2 = store.Save(human1, true);
                Assert.Equal(2, saved2.ProfileVersion);
                Assert.Equal(new[] { "WorldSetting" }, saved2.HumanEditedFields);
                Assert.Equal("人工世界", saved2.WorldSetting);

                // 第二次人工编辑只传入新字段，旧人工字段仍保留。
                ModProfile human2 = store.Load(Pkg);
                human2.Description = "人工描述";
                human2.HumanEditedFields = new List<string> { "description" };
                ModProfile saved3 = store.Save(human2, true);
                Assert.Equal(3, saved3.ProfileVersion);
                Assert.Equal(new[] { "WorldSetting", "description" }, saved3.HumanEditedFields);
                Assert.Equal("人工世界", saved3.WorldSetting);
                Assert.Equal("人工描述", saved3.Description);

                // 之后以普通重建方式保存（不传人工字段列表）：已有保护字段不得被自动删除。
                ModProfile rebuilt = store.Load(Pkg);
                rebuilt.HistoricalEra = "规则重建时代";
                rebuilt.HumanEditedFields = null;
                ModProfile saved4 = store.Save(rebuilt, false);
                Assert.Equal(4, saved4.ProfileVersion);
                Assert.Equal(new[] { "WorldSetting", "description" }, saved4.HumanEditedFields);
                Assert.Equal("人工世界", saved4.WorldSetting);
                Assert.Equal("人工描述", saved4.Description);
                Assert.Equal("规则重建时代", saved4.HistoricalEra);

                // 大小写不同的同一字段不会重复；保存时保留最先出现的拼写。
                ModProfile dup = store.Load(Pkg);
                dup.HumanEditedFields = new List<string> { "worldsetting", "DESCRIPTION", "WorldSetting" };
                dup.Genre = new List<string> { "medieval" };
                dup.HistoricalEra = "人工测试时代";
                ModProfile saved5 = store.Save(dup, true);
                Assert.Equal(5, saved5.ProfileVersion);
                Assert.Equal(new[] { "WorldSetting", "description" }, saved5.HumanEditedFields);

                ModProfile reopened = new ProfileStore(new RcleDataLayout(ws.DataRoot)).Load(Pkg);
                Assert.Equal(5, reopened.ProfileVersion);
                Assert.Equal("人工世界", reopened.WorldSetting);
                Assert.Equal(new[] { "WorldSetting", "description" }, reopened.HumanEditedFields);
            }
        }

        [Fact]
        public void MergeRebuild_PreservesHumanFields_WhileTakingRulesForTheRest()
        {
            using (var ws = new TestWorkspace("ctx-store"))
            {
                var store = NewStore(ws);
                ModProfile p = MakeProfile();
                store.Save(p);

                // 人工编辑 4 个字段（大小写混合 / PascalCase 交替）。
                ModProfile current = store.Load(Pkg);
                current.WorldSetting = "手工世界";
                current.Description = "人手描述";
                current.Genre = new List<string> { "custom", "medieval" };
                current.TechnologyLevel = "手工科技";
                current.HumanEditedFields = new List<string> { "WorldSetting", "description", "Genre", "technologyLevel" };
                ModProfile v2 = store.Save(current, true);
                Assert.Equal(2, v2.ProfileVersion);

                // 规则重建结果：值全部与人工值不同。
                ModProfile rebuilt = MakeProfile();
                rebuilt.WorldSetting = "规则世界";
                rebuilt.Description = "规则描述";
                rebuilt.Genre = new List<string> { "sci-fi" };
                rebuilt.TechnologyLevel = "高科技";
                rebuilt.HistoricalEra = "规则时代";
                rebuilt.MajorConcepts = new List<string> { "Knight", "Realm" };
                rebuilt.Confidence = 0.9;
                rebuilt.GeneratedBy = "rules.v1";
                rebuilt.HumanEditedFields = null;

                ModProfile saved = store.MergeRebuild(store.Load(Pkg), rebuilt);

                Assert.Equal(3, saved.ProfileVersion);
                Assert.Equal("手工世界", saved.WorldSetting);
                Assert.Equal("人手描述", saved.Description);
                Assert.Equal(new[] { "custom", "medieval" }, saved.Genre);
                Assert.Equal("手工科技", saved.TechnologyLevel);
                // 非人工字段采用 rebuilt 的值。
                Assert.Equal("规则时代", saved.HistoricalEra);
                Assert.Equal(new[] { "Knight", "Realm" }, saved.MajorConcepts);
                Assert.Equal(0.9, saved.Confidence);
                Assert.Equal(new[] { "WorldSetting", "description", "Genre", "technologyLevel" }, saved.HumanEditedFields);
                Assert.Equal(ProfileStore.ComputeContentHash(saved), saved.ContentHash);
                // 合并基于副本：rebuild 传入对象不得被人工值改写。
                Assert.Equal("规则世界", rebuilt.WorldSetting);
                Assert.Equal(new[] { "sci-fi" }, rebuilt.Genre);
                Assert.Equal("规则描述", rebuilt.Description);

                ModProfile loaded = store.Load(Pkg);
                Assert.Equal(3, loaded.ProfileVersion);
                Assert.Equal("手工世界", loaded.WorldSetting);
                Assert.Equal("规则时代", loaded.HistoricalEra);
                Assert.Equal(new[] { "custom", "medieval" }, loaded.Genre);
                // 历史快照保持旧值。
                Assert.Equal("中世纪封建领地", store.LoadVersion(Pkg, 1).WorldSetting);
                Assert.Equal("手工世界", store.LoadVersion(Pkg, 2).WorldSetting);
                Assert.Equal("规则时代", store.LoadVersion(Pkg, 3).HistoricalEra);
                Assert.Equal(new[] { 1, 2, 3 }, store.ListVersions(Pkg));

                // 同样的重建结果再次合并 → 内容不变，不产生 v4。
                ModProfile rebuiltAgain = MakeProfile();
                rebuiltAgain.WorldSetting = "规则世界";
                rebuiltAgain.Description = "规则描述";
                rebuiltAgain.Genre = new List<string> { "sci-fi" };
                rebuiltAgain.TechnologyLevel = "高科技";
                rebuiltAgain.HistoricalEra = "规则时代";
                rebuiltAgain.MajorConcepts = new List<string> { "Knight", "Realm" };
                rebuiltAgain.Confidence = 0.9;
                rebuiltAgain.GeneratedBy = "rules.v1";
                rebuiltAgain.HumanEditedFields = null;
                ModProfile unchanged = store.MergeRebuild(store.Load(Pkg), rebuiltAgain);
                Assert.Equal(3, unchanged.ProfileVersion);
                Assert.Equal(new[] { 1, 2, 3 }, store.ListVersions(Pkg));
            }
        }

        [Fact]
        public void MergeHumanEditedFields_HandlesFieldNameVariants_AndIgnoresMetadataOrUnknown()
        {
            var current = MakeProfile();
            current.ProfileVersion = 5;
            current.CreatedAtUtc = "2000-01-01T00:00:00.000Z";
            current.ContentHash = "manual-hash";
            current.WorldSetting = "手工世界";
            current.Genre = new List<string> { "custom" };
            current.Description = "人手描述";
            current.HumanEditedFields = new List<string>
            {
                "world_setting", "genre", "Genre", "ProfileVersion", "ContentHash", "HumanEditedFields", "notAField", "description"
            };

            ModProfile rebuilt = MakeProfile();
            rebuilt.ProfileVersion = 0;
            rebuilt.CreatedAtUtc = "";
            rebuilt.UpdatedAtUtc = "";
            rebuilt.ContentHash = "";
            rebuilt.WorldSetting = "规则世界";
            rebuilt.Genre = new List<string> { "sci-fi" };
            rebuilt.Description = "规则描述";
            rebuilt.HumanEditedFields = null;

            ModProfile merged = ProfileStore.MergeHumanEditedFields(current, rebuilt);

            Assert.Equal("手工世界", merged.WorldSetting);
            Assert.Equal(new[] { "custom" }, merged.Genre);
            Assert.Equal("人手描述", merged.Description);
            Assert.Equal("中世纪", merged.HistoricalEra); // 非人工字段取 rebuilt
            // 受保护的元信息不从 current 复制。
            Assert.Equal(0, merged.ProfileVersion);
            Assert.Equal("", merged.CreatedAtUtc);
            Assert.Equal("", merged.UpdatedAtUtc);
            Assert.NotEqual("manual-hash", merged.ContentHash);
            Assert.Contains("world_setting", merged.HumanEditedFields);
            Assert.Contains("description", merged.HumanEditedFields);
            // 人工字段列表只增不减：未知字段名保留在列表中（不参与复制），不会被自动清理。
            Assert.Contains("notAField", merged.HumanEditedFields);
            // 列表为深拷贝，不与 current 共享可变集合。
            Assert.NotSame(current.Genre, merged.Genre);
            Assert.NotSame(current.MajorConcepts, merged.MajorConcepts);

            Assert.True(ProfileStore.IsHumanEditableField("worldSetting"));
            Assert.True(ProfileStore.IsHumanEditableField("WorldSetting"));
            Assert.True(ProfileStore.IsHumanEditableField("world_setting"));
            Assert.True(ProfileStore.IsHumanEditableField("genre"));
            Assert.False(ProfileStore.IsHumanEditableField("ProfileVersion"));
            Assert.False(ProfileStore.IsHumanEditableField("ContentHash"));
            Assert.False(ProfileStore.IsHumanEditableField("notAField"));
            Assert.False(ProfileStore.IsHumanEditableField(""));
            Assert.Same(rebuilt, ProfileStore.MergeHumanEditedFields(null, rebuilt));
            Assert.Throws<ArgumentNullException>(() => ProfileStore.MergeHumanEditedFields(null, null));
        }

        [Fact]
        public void Save_NullCurrent_SimplySavesRebuilt()
        {
            using (var ws = new TestWorkspace("ctx-store"))
            {
                var store = NewStore(ws);
                ModProfile rebuilt = MakeProfile("test.profile.firstsave");
                ModProfile saved = store.MergeRebuild(null, rebuilt);
                Assert.Equal(1, saved.ProfileVersion);
                Assert.Equal("test.profile.firstsave", store.Load("test.profile.firstsave").PackageId);
            }
        }

        [Fact]
        public void ContentHash_IgnoresTransientFields_ButCoversHumanFieldsAndOtherContent()
        {
            ModProfile p = MakeProfile();
            string baseline = ProfileStore.ComputeContentHash(p);
            Assert.Equal(64, baseline.Length);

            p.ProfileVersion = 42;
            p.CreatedAtUtc = "2001-01-01T00:00:00.000Z";
            p.UpdatedAtUtc = "2002-01-01T00:00:00.000Z";
            p.ContentHash = "garbage";
            Assert.Equal(baseline, ProfileStore.ComputeContentHash(p));

            p.HumanEditedFields.Add("WorldSetting");
            string withHuman = ProfileStore.ComputeContentHash(p);
            Assert.NotEqual(baseline, withHuman);
            p.HumanEditedFields.Clear();
            Assert.Equal(baseline, ProfileStore.ComputeContentHash(p));

            p.Description = p.Description + " changed";
            Assert.NotEqual(baseline, ProfileStore.ComputeContentHash(p));
            p.Description = "A medieval test mod.";
            p.Confidence = 0.5;
            Assert.NotEqual(baseline, ProfileStore.ComputeContentHash(p));
            p.Confidence = 0.85;
            p.MajorConcepts.Add("Manor");
            Assert.NotEqual(baseline, ProfileStore.ComputeContentHash(p));
            p.MajorConcepts.Remove("Manor");
            Assert.Equal(baseline, ProfileStore.ComputeContentHash(p));
            Assert.Equal("", ProfileStore.ComputeContentHash(null));
        }

        [Fact]
        public void ListVersions_IgnoresForeignAndBackupFiles_AndLoadHandlesCorruption()
        {
            using (var ws = new TestWorkspace("ctx-store"))
            {
                var layout = new RcleDataLayout(ws.DataRoot);
                var store = new ProfileStore(layout);
                store.Save(MakeProfile());
                string historyDir = layout.ProfileHistoryDir(Pkg);
                Directory.CreateDirectory(historyDir);
                string v1Json = File.ReadAllText(layout.ProfileHistoryPath(Pkg, 1), Encoding.UTF8);
                File.WriteAllText(layout.ProfileHistoryPath(Pkg, 3), v1Json, Encoding.UTF8);
                File.WriteAllText(Path.Combine(historyDir, "profile_vx.json"), v1Json, Encoding.UTF8);
                File.WriteAllText(Path.Combine(historyDir, "profile_v2.json.bak"), v1Json, Encoding.UTF8);
                File.WriteAllText(Path.Combine(historyDir, "profile_v1.json.tmp-abc"), v1Json, Encoding.UTF8);
                File.WriteAllText(Path.Combine(historyDir, "notes.txt"), "junk", Encoding.UTF8);

                Assert.Equal(new[] { 1, 3 }, store.ListVersions(Pkg));
                Assert.NotNull(store.LoadVersion(Pkg, 3));
                Assert.Null(store.LoadVersion(Pkg, 2));
                Assert.Null(store.LoadVersion(Pkg, 99));

                File.WriteAllText(layout.ProfilePath(Pkg), "{ this is not valid json", Encoding.UTF8);
                Assert.Null(store.Load(Pkg));
                Assert.Equal(new[] { 1, 3 }, store.ListVersions(Pkg));

                File.WriteAllText(layout.ProfileHistoryPath(Pkg, 4), "not json", Encoding.UTF8);
                Assert.Null(store.LoadVersion(Pkg, 4));
            }
        }

        [Fact]
        public void Save_InvalidArguments_ThrowClearExceptions()
        {
            using (var ws = new TestWorkspace("ctx-store"))
            {
                Assert.Throws<ArgumentNullException>(() => new ProfileStore(null));
                var store = NewStore(ws);
                Assert.Throws<ArgumentNullException>(() => store.Save(null));
                var noId = new ModProfile { ModName = "No id" };
                Assert.Throws<ArgumentException>(() => store.Save(noId));
                Assert.Throws<ArgumentNullException>(() => store.MergeRebuild(null, null));
                Assert.Null(store.Load(""));
                Assert.Null(store.Load(null));
                Assert.Null(store.LoadVersion(null, 1));
                Assert.Empty(store.ListVersions(null));
            }
        }
    }
}
