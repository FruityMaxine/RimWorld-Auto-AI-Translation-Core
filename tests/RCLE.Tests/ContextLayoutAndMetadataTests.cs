// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Rcle.Core.Context;
using Rcle.Core.Models;
using Rcle.Core.Util;
using Xunit;

namespace Rcle.Tests
{
    public class ContextLayoutAndMetadataTests
    {
        // ------------------------------------------------------------------ LoadFolders / 布局

        [Fact]
        public void Layout_NoLoadFolders_UsesRootOnly()
        {
            using (var ws = new TestWorkspace("ctx-layout"))
            {
                const string pkg = "test.layout.none";
                ws.WriteModFile(pkg, "Defs/Things.xml", "<Defs><ThingDef><defName>A</defName><label>A label</label></ThingDef></Defs>");
                ws.WriteModFile(pkg, "Patches/P.xml", "<Patch/>");
                string root = ws.ModDir(pkg);

                ModLayout layout = ModLayoutResolver.Resolve(root, "1.7");

                Assert.Equal(Path.GetFullPath(root), layout.RootDir);
                Assert.Equal("", layout.SelectedVersionKey);
                Assert.Empty(layout.LoadFolders);
                Assert.Single(layout.ActiveFolders);
                Assert.Equal(root, layout.ActiveFolders[0]);
                Assert.Single(layout.DefsDirs);
                Assert.Equal(Path.Combine(root, "Defs"), layout.DefsDirs[0]);
                Assert.Single(layout.PatchesDirs);
                Assert.Empty(layout.LanguagesDirs);
                Assert.Empty(layout.Warnings);
            }
        }

        [Fact]
        public void Layout_NoLoadFolders_FallsBackToNearestVersionFolder_Common_AndRoot()
        {
            using (var ws = new TestWorkspace("ctx-layout-auto"))
            {
                const string pkg = "test.layout.autoversion";
                ws.WriteModFile(pkg, "1.6/Defs/Old16.xml", "<Defs/>");
                ws.WriteModFile(pkg, "1.6/Languages/English/Keyed/K.xml", "<LanguageData><A>Hello old</A></LanguageData>");
                ws.WriteModFile(pkg, "Common/Defs/Common.xml", "<Defs/>");
                ws.WriteModFile(pkg, "Defs/Root.xml", "<Defs/>");
                string root = ws.ModDir(pkg);

                ModLayout layout = ModLayoutResolver.Resolve(root, "1.7");

                Assert.Equal("", layout.SelectedVersionKey);
                Assert.Contains(Path.Combine(root, "1.6"), layout.ActiveFolders);
                Assert.Contains(Path.Combine(root, "Common"), layout.ActiveFolders);
                Assert.Contains(root, layout.ActiveFolders);
                Assert.Contains(Path.Combine(root, "1.6", "Defs"), layout.DefsDirs);
                Assert.Contains(Path.Combine(root, "Common", "Defs"), layout.DefsDirs);
                Assert.Contains(Path.Combine(root, "Defs"), layout.DefsDirs);
                Assert.Contains(Path.Combine(root, "1.6", "Languages"), layout.LanguagesDirs);
            }
        }

        [Fact]
        public void Layout_NoLoadFolders_Exact17FolderWinsOver16()
        {
            using (var ws = new TestWorkspace("ctx-layout-auto-exact"))
            {
                const string pkg = "test.layout.autoexact";
                ws.WriteModFile(pkg, "1.6/Defs/Old16.xml", "<Defs/>");
                ws.WriteModFile(pkg, "1.7/Defs/New17.xml", "<Defs/>");
                string root = ws.ModDir(pkg);

                ModLayout layout = ModLayoutResolver.Resolve(root, "1.7");

                Assert.Contains(Path.Combine(root, "1.7"), layout.ActiveFolders);
                Assert.DoesNotContain(Path.Combine(root, "1.6"), layout.ActiveFolders);
                Assert.DoesNotContain(Path.Combine(root, "1.6", "Defs"), layout.DefsDirs);
                Assert.Contains(Path.Combine(root, "1.7", "Defs"), layout.DefsDirs);
                Assert.Contains(root, layout.ActiveFolders);
            }
        }

        [Fact]
        public void Layout_SelectsExactV17_Not15Or16()
        {
            using (var ws = new TestWorkspace("ctx-layout"))
            {
                const string pkg = "test.layout.versions";
                ws.WriteModFile(pkg, "LoadFolders.xml",
                    "<loadFolders>" +
                    "<v1.5><li>/</li><li>1.5</li></v1.5>" +
                    "<v1.6><li>/</li><li>1.6</li></v1.6>" +
                    "<v1.7><li>/</li><li>1.7</li></v1.7>" +
                    "</loadFolders>");
                ws.WriteModFile(pkg, "Defs/Root.xml", "<Defs/>");
                ws.WriteModFile(pkg, "1.5/Defs/Old15.xml", "<Defs/>");
                ws.WriteModFile(pkg, "1.6/Defs/Old16.xml", "<Defs/>");
                ws.WriteModFile(pkg, "1.7/Defs/New17.xml", "<Defs/>");
                ws.WriteModFile(pkg, "1.7/Languages/English/Keyed/K.xml", "<LanguageData><K>Hello there</K></LanguageData>");
                string root = ws.ModDir(pkg);

                ModLayout layout = ModLayoutResolver.Resolve(root, "1.7");

                Assert.Equal("v1.7", layout.SelectedVersionKey);
                Assert.Equal(2, layout.ActiveFolders.Count);
                Assert.Contains(Path.Combine(root, "1.7"), layout.ActiveFolders);
                Assert.Contains(root, layout.ActiveFolders);
                Assert.DoesNotContain(Path.Combine(root, "1.5"), layout.ActiveFolders);
                Assert.DoesNotContain(Path.Combine(root, "1.6"), layout.ActiveFolders);

                Assert.Equal(2, layout.DefsDirs.Count);
                Assert.Contains(Path.Combine(root, "Defs"), layout.DefsDirs);
                Assert.Contains(Path.Combine(root, "1.7", "Defs"), layout.DefsDirs);
                Assert.DoesNotContain(Path.Combine(root, "1.6", "Defs"), layout.DefsDirs);
                // 绝对路径按 OrdinalIgnoreCase 确定性排序："...\\1.7\\Defs" 在 "...\\Defs" 之前（'1' < 'D'）。
                Assert.Equal(new[] { Path.Combine(root, "1.7", "Defs"), Path.Combine(root, "Defs") }, layout.DefsDirs);
                Assert.Single(layout.LanguagesDirs);
                Assert.Equal(Path.Combine(root, "1.7", "Languages"), layout.LanguagesDirs[0]);

                // 原始 LoadFolders 字典保留全部版本节点与条目。
                Assert.Equal(3, layout.LoadFolders.Count);
                Assert.Equal(new[] { "/", "1.7" }, layout.LoadFolders["v1.7"]);
                Assert.Equal(new[] { "/", "1.5" }, layout.LoadFolders["v1.5"]);
            }
        }

        [Fact]
        public void Layout_OldModWithOnlyRootAnd16_FallsBackToNearestLowerVersion()
        {
            using (var ws = new TestWorkspace("ctx-layout"))
            {
                const string pkg = "test.layout.old";
                ws.WriteModFile(pkg, "LoadFolders.xml",
                    "<loadFolders>" +
                    "<v1.5><li>/</li><li>1.5</li></v1.5>" +
                    "<v1.6><li>/</li><li>1.6</li></v1.6>" +
                    "</loadFolders>");
                ws.WriteModFile(pkg, "Defs/Root.xml", "<Defs/>");
                ws.WriteModFile(pkg, "1.6/Defs/Old.xml", "<Defs/>");
                string root = ws.ModDir(pkg);

                ModLayout layout = ModLayoutResolver.Resolve(root, "1.7");

                Assert.Equal("v1.6", layout.SelectedVersionKey);
                Assert.Equal(2, layout.ActiveFolders.Count);
                Assert.Contains(Path.Combine(root, "1.6"), layout.ActiveFolders);
                Assert.Contains(root, layout.ActiveFolders);
                Assert.DoesNotContain(Path.Combine(root, "1.5"), layout.ActiveFolders);
                Assert.Equal(2, layout.DefsDirs.Count);
                Assert.Contains(Path.Combine(root, "1.6", "Defs"), layout.DefsDirs);
            }
        }

        [Fact]
        public void Layout_DefaultNode_UsedWhenNoVersionAtOrBelow()
        {
            using (var ws = new TestWorkspace("ctx-layout"))
            {
                const string pkg = "test.layout.default";
                ws.WriteModFile(pkg, "LoadFolders.xml",
                    "<loadFolders>" +
                    "<v1.8><li>/</li><li>1.8</li></v1.8>" +
                    "<default><li>/</li><li>Common</li></default>" +
                    "</loadFolders>");
                ws.WriteModFile(pkg, "Defs/Root.xml", "<Defs/>");
                ws.WriteModFile(pkg, "Common/Defs/Common.xml", "<Defs/>");
                string root = ws.ModDir(pkg);

                ModLayout layout = ModLayoutResolver.Resolve(root, "1.7");

                Assert.Equal("default", layout.SelectedVersionKey);
                Assert.Contains(root, layout.ActiveFolders);
                Assert.Contains(Path.Combine(root, "Common"), layout.ActiveFolders);
                Assert.Contains(Path.Combine(root, "Common", "Defs"), layout.DefsDirs);
                Assert.DoesNotContain(Path.Combine(root, "1.8"), layout.ActiveFolders);
            }
        }

        [Fact]
        public void Layout_MissingFoldersAreSkipped_WithoutThrowing()
        {
            using (var ws = new TestWorkspace("ctx-layout"))
            {
                const string pkg = "test.layout.missing";
                ws.WriteModFile(pkg, "LoadFolders.xml",
                    "<loadFolders><v1.7><li>/</li><li>1.7/</li><li>DoesNotExist</li><li>/</li></v1.7></loadFolders>");
                ws.WriteModFile(pkg, "Defs/Root.xml", "<Defs/>");
                string root = ws.ModDir(pkg);

                ModLayout layout = ModLayoutResolver.Resolve(root, "1.7");

                Assert.Single(layout.ActiveFolders);
                Assert.Equal(root, layout.ActiveFolders[0]);
                Assert.Single(layout.DefsDirs);
                Assert.Contains(layout.Warnings, w => w.Contains("DoesNotExist"));
                Assert.DoesNotContain(Path.Combine(root, "1.7"), layout.ActiveFolders);
            }
        }

        [Fact]
        public void Layout_MalformedLoadFolders_FallsBackToRoot_WithWarning()
        {
            using (var ws = new TestWorkspace("ctx-layout"))
            {
                const string pkg = "test.layout.broken";
                ws.WriteModFile(pkg, "LoadFolders.xml", "<loadFolders><v1.7><li>/</li>");
                ws.WriteModFile(pkg, "Defs/Root.xml", "<Defs/>");
                string root = ws.ModDir(pkg);

                ModLayout layout = ModLayoutResolver.Resolve(root, "1.7");

                Assert.Single(layout.ActiveFolders);
                Assert.Equal(root, layout.ActiveFolders[0]);
                Assert.Single(layout.DefsDirs);
                Assert.Equal(Path.Combine(root, "Defs"), layout.DefsDirs[0]);
                Assert.NotEmpty(layout.Warnings);
                Assert.Empty(layout.LoadFolders);
            }
        }

        [Fact]
        public void Layout_MultipleOutputsAreDedupedAndDeterministicallySorted()
        {
            using (var ws = new TestWorkspace("ctx-layout"))
            {
                const string pkg = "test.layout.sort";
                ws.WriteModFile(pkg, "LoadFolders.xml",
                    "<loadFolders><v1.7><li>Extra</li><li>/</li><li>Extra</li></v1.7></loadFolders>");
                ws.WriteModFile(pkg, "Defs/R.xml", "<Defs/>");
                ws.WriteModFile(pkg, "Extra/Defs/E.xml", "<Defs/>");
                ws.WriteModFile(pkg, "Extra/Languages/English/Keyed/K.xml", "<LanguageData/>");
                ws.WriteModFile(pkg, "Extra/Assemblies/.keep", "");
                string root = ws.ModDir(pkg);

                ModLayout first = ModLayoutResolver.Resolve(root, "1.7");
                ModLayout second = ModLayoutResolver.Resolve(root, "1.7");

                Assert.Equal(first.ActiveFolders, second.ActiveFolders);
                Assert.Equal(first.DefsDirs, second.DefsDirs);
                Assert.Equal(2, first.ActiveFolders.Count);
                Assert.Equal(2, first.DefsDirs.Count);
                Assert.Contains(Path.Combine(root, "Extra", "Assemblies"), first.AssembliesDirs);
                // 原始字典保留 XML 中的条目顺序（去重，不重排）。
                Assert.Equal(new[] { "Extra", "/" }, first.LoadFolders["v1.7"]);
            }
        }

        [Fact]
        public void ParseLoadFolders_NormalizesEntries_AndKeepsDefaults()
        {
            const string xml =
                "<loadFolders>" +
                "<v1.7><li> / </li><li>1.7/</li><li>Legacy\\Old</li><li></li></v1.7>" +
                "<default><li>Common</li><li>Common/</li></default>" +
                "</loadFolders>";

            Dictionary<string, List<string>> parsed = ModLayoutResolver.ParseLoadFolders(xml);

            Assert.Equal(2, parsed.Count);
            Assert.Equal(new[] { "/", "1.7", "Legacy/Old" }, parsed["v1.7"]);
            Assert.Equal(new[] { "Common" }, parsed["default"]);
        }

        [Fact]
        public void ParseLoadFolders_InvalidInput_ReturnsEmpty()
        {
            List<string> warnings;
            Assert.Empty(ModLayoutResolver.ParseLoadFolders(null));
            Assert.Empty(ModLayoutResolver.ParseLoadFolders("<loadFolders><v1.7>"));
            Dictionary<string, List<string>> wrongRoot = ModLayoutResolver.ParseLoadFolders("<other><v1.7><li>/</li></v1.7></other>", out warnings);
            Assert.Empty(wrongRoot);
            Assert.NotEmpty(warnings);
        }

        [Fact]
        public void ParseLoadFolders_AcceptsDefaultAndCaseInsensitiveVersionKeys()
        {
            var parsed = ModLayoutResolver.ParseLoadFolders(
                "<loadFolders><v1.7><li>1.7</li></v1.7><default><li>Common</li></default></loadFolders>");
            Assert.True(ModLayoutResolver.IsVersionKey("V1.7"));
            Assert.True(ModLayoutResolver.IsVersionKey("default"));
            Assert.False(ModLayoutResolver.IsVersionKey("bogus"));
            Assert.Equal(new[] { "1.7" }, parsed["v1.7"]);
        }

        // ------------------------------------------------------------------ LocalModMetadataReader

        private const string FullAboutXml =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<ModMetaData>" +
            "<name>Medieval Lords</name>" +
            "<author>Test Author</author>" +
            "<packageId>test.context.medieval</packageId>" +
            "<description>A medieval mod about knights, lords, manors and fiefs.</description>" +
            "<modVersion>1.2.3</modVersion>" +
            "<supportedVersions><li>1.6</li><li>1.7</li></supportedVersions>" +
            "<modDependencies>" +
            "<li><packageId>brrainz.harmony</packageId><displayName>Harmony</displayName>" +
            "<steamWorkshopUrl>steam://url/CommunityFilePage/2009463077</steamWorkshopUrl></li>" +
            "<li><packageId>ludeon.rimworld</packageId></li>" +
            "</modDependencies>" +
            "<loadAfter><li>some.other.mod</li></loadAfter>" +
            "<loadBefore><li>another.mod</li></loadBefore>" +
            "</ModMetaData>";

        private const string FullLoadFoldersXml =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<loadFolders>" +
            "<v1.6><li>/</li><li>1.6</li></v1.6>" +
            "<v1.7><li>/</li><li>1.7</li></v1.7>" +
            "</loadFolders>";

        private const string RootDefsXml =
            "<Defs>" +
            "<ThingDef><defName>MedievalKnight</defName><label>Medieval Knight</label><description>A mounted warrior.</description></ThingDef>" +
            "<ThingDef><defName>MedievalManor</defName><label>Medieval Manor</label></ThingDef>" +
            "<PawnKindDef><defName>KnightPawn</defName><label>Knight</label></PawnKindDef>" +
            "</Defs>";

        private static string CreateFullMod(TestWorkspace ws, string pkg)
        {
            ws.WriteModFile(pkg, "About/About.xml", FullAboutXml);
            ws.WriteModFile(pkg, "About/PublishedFileId.txt", " 123456789 \r\n");
            ws.WriteModFile(pkg, "LoadFolders.xml", FullLoadFoldersXml);
            ws.WriteModFile(pkg, "Defs/Core.xml", RootDefsXml);
            ws.WriteModFile(pkg, "1.7/Defs/Extra.xml",
                "<Defs><ThingDef><defName>NeuralStack</defName><label>Neural Stack</label></ThingDef></Defs>");
            ws.WriteModFile(pkg, "1.6/Defs/Old.xml",
                "<Defs><ThingDef><defName>OldDef</defName><label>Old Label</label></ThingDef></Defs>");
            ws.WriteModFile(pkg, "Languages/English/Keyed/Root.xml",
                "<LanguageData><Greeting>Hello from root</Greeting></LanguageData>");
            ws.WriteModFile(pkg, "1.7/Languages/English/Keyed/Keys.xml",
                "<LanguageData><Greeting>Hello from 1.7</Greeting></LanguageData>");
            ws.WriteModFile(pkg, "Languages/ChineseSimplified/Keyed/Zh.xml",
                "<LanguageData><Greeting>你好</Greeting></LanguageData>");
            ws.WriteModFile(pkg, "1.6/Languages/English/Keyed/Old.xml",
                "<LanguageData><OldKey>Old value</OldKey></LanguageData>");
            ws.WriteModFile(pkg, "README.md", "# Medieval Lords\nA medieval mod about knights and manors.");
            ws.WriteModFile(pkg, "CHANGELOG.md", "## 1.1\n- Added knights.");
            ws.WriteModFile(pkg, "GUIDE.md", "Guide: build a manor next to your keep.");
            ws.WriteModFile(pkg, "LICENSE", "MIT License text that must not be loaded as context.");
            ws.WriteModFile(pkg, "THIRD_PARTY_NOTICES.txt", "Third party notices that must be excluded.");
            ws.WriteModFile(pkg, "docs/IGNORED.md", "A nested doc that must not be picked up as a root document.");

            string dllSource = typeof(ContextLayoutAndMetadataTests).Assembly.Location;
            string dllDir = Path.Combine(ws.ModDir(pkg), "Assemblies");
            Directory.CreateDirectory(dllDir);
            File.Copy(dllSource, Path.Combine(dllDir, "RCLE.Tests.Copy.dll"), true);
            return ws.ModDir(pkg);
        }

        [Fact]
        public void Metadata_ReadsRealLocalMod_AllFields()
        {
            using (var ws = new TestWorkspace("ctx-meta"))
            {
                const string pkg = "test.context.medieval";
                string root = CreateFullMod(ws, pkg);

                LocalModMetadata meta = LocalModMetadataReader.Read(root, "1.7");

                Assert.Equal(root, meta.RootDir);
                Assert.Equal("test.context.medieval", meta.PackageId);
                Assert.Equal("Medieval Lords", meta.Name);
                Assert.Equal("Test Author", meta.Author);
                Assert.Equal("A medieval mod about knights, lords, manors and fiefs.", meta.Description);
                Assert.Equal("1.2.3", meta.ModVersion);
                Assert.Equal("123456789", meta.PublishedFileId);
                Assert.Equal(new[] { "1.6", "1.7" }, meta.SupportedVersions);
                Assert.Equal(2, meta.Dependencies.Count);
                Assert.Equal("brrainz.harmony", meta.Dependencies[0].PackageId);
                Assert.Equal("Harmony", meta.Dependencies[0].DisplayName);
                Assert.Equal("steam://url/CommunityFilePage/2009463077", meta.Dependencies[0].SteamWorkshopUrl);
                Assert.Equal("ludeon.rimworld", meta.Dependencies[1].PackageId);
                Assert.Equal("", meta.Dependencies[1].DisplayName);

                Assert.Equal(2, meta.LoadFolders.Count);
                Assert.Equal(new[] { "/", "1.7" }, meta.LoadFolders["v1.7"]);

                Assert.StartsWith("# Medieval Lords", meta.ReadmeText);
                Assert.StartsWith("## 1.1", meta.ChangelogText);
                Assert.Single(meta.ExtraDocuments);
                Assert.True(meta.ExtraDocuments.ContainsKey("GUIDE.md"));
                Assert.DoesNotContain("LICENSE", meta.ExtraDocuments.Keys);
                Assert.DoesNotContain("THIRD_PARTY_NOTICES.txt", meta.ExtraDocuments.Keys);
                Assert.DoesNotContain("README.md", meta.ExtraDocuments.Keys);
                Assert.DoesNotContain("CHANGELOG.md", meta.ExtraDocuments.Keys);
                Assert.DoesNotContain("docs/IGNORED.md", meta.ExtraDocuments.Keys);
                Assert.DoesNotContain("IGNORED.md", meta.ExtraDocuments.Keys);

                Assert.Equal(new[] { "ChineseSimplified", "English" }, meta.Languages);
                Assert.Equal(2, meta.DefFilePaths.Count);
                Assert.All(meta.DefFilePaths, p => Assert.True(Path.IsPathRooted(p)));
                Assert.Contains(Path.Combine(root, "Defs", "Core.xml"), meta.DefFilePaths);
                Assert.Contains(Path.Combine(root, "1.7", "Defs", "Extra.xml"), meta.DefFilePaths);
                Assert.DoesNotContain(Path.Combine(root, "1.6", "Defs", "Old.xml"), meta.DefFilePaths);
                Assert.False(meta.DefTypeCounts.ContainsKey("OldDef"));

                Assert.Equal(3, meta.DefTypeCounts["ThingDef"]);
                Assert.Equal(1, meta.DefTypeCounts["PawnKindDef"]);
                Assert.Equal(1, meta.DefNameSamples["MedievalKnight"]);
                Assert.Equal(1, meta.DefNameSamples["MedievalManor"]);
                Assert.Equal(1, meta.DefNameSamples["KnightPawn"]);
                Assert.Equal(1, meta.DefNameSamples["NeuralStack"]);
                Assert.False(meta.DefNameSamples.ContainsKey("OldDef"));
                Assert.Equal(4, meta.DefNameSamples.Count);

                // root English Keyed + 1.7 English Keyed + root ChineseSimplified Keyed；1.6 不活动。
                Assert.Equal(3, meta.KeyedFileCount);

                Assert.Single(meta.DllFiles);
                Assert.Equal("Assemblies/RCLE.Tests.Copy.dll", meta.DllFiles[0]);
                Assert.Single(meta.DllIdentities);
                Assert.Contains("Assemblies/RCLE.Tests.Copy.dll", meta.DllIdentities[0]);
                Assert.Contains("RCLE.Tests", meta.DllIdentities[0]);
                Assert.Contains("Version=", meta.DllIdentities[0]);

                Assert.Equal(64, meta.SourceFingerprint.Length);
                Assert.Empty(meta.Warnings);

                LocalModMetadataReader.Read(root, ModLayoutResolver.Resolve(root, "1.7"));
                LocalModMetadata again = LocalModMetadataReader.Read(root, "1.7");
                Assert.Equal(meta.SourceFingerprint, again.SourceFingerprint);
            }
        }

        [Fact]
        public void Metadata_MissingAbout_StillReturnsObject_WithFallbackAndWarnings()
        {
            using (var ws = new TestWorkspace("ctx-meta"))
            {
                const string pkg = "test.context.noabout";
                ws.WriteModFile(pkg, "Defs/A.xml", "<Defs><ThingDef><defName>A</defName><label>A label</label></ThingDef></Defs>");
                string root = ws.ModDir(pkg);

                LocalModMetadata meta = LocalModMetadataReader.Read(root);

                Assert.NotNull(meta);
                Assert.Equal(root, meta.RootDir);
                Assert.Equal("unknown." + RcleHashing.ShortHex(Path.GetFileName(root).ToLowerInvariant(), 8), meta.PackageId);
                Assert.Equal(Path.GetFileName(root), meta.Name);
                Assert.Equal("", meta.Author);
                Assert.Equal("", meta.Description);
                Assert.Equal("", meta.ModVersion);
                Assert.Equal("", meta.PublishedFileId);
                Assert.Equal("", meta.ReadmeText);
                Assert.Equal("", meta.ChangelogText);
                Assert.Equal(1, meta.DefNameSamples["A"]);
                Assert.NotEmpty(meta.Warnings);
                Assert.Contains(meta.Warnings, w => w.Contains("About"));
                Assert.Equal(64, meta.SourceFingerprint.Length);
            }
        }

        [Fact]
        public void Metadata_InvalidXml_DoesNotThrow_AndKeepsReadableParts()
        {
            using (var ws = new TestWorkspace("ctx-meta"))
            {
                const string pkg = "test.context.broken";
                ws.WriteModFile(pkg, "About/About.xml", "<ModMetaData><name>Broken");
                ws.WriteModFile(pkg, "LoadFolders.xml", "<loadFolders><v1.7>");
                ws.WriteModFile(pkg, "Defs/Bad.xml", "<Defs><ThingDef><defName>X</defName>");
                ws.WriteModFile(pkg, "Defs/Good.xml", "<Defs><ThingDef><defName>GoodDef</defName><label>Good label</label></ThingDef></Defs>");
                ws.WriteModFile(pkg, "README.md", "A readable readme for a broken mod.");
                ws.WriteModFile(pkg, "Assemblies/Broken.dll", "this is not a PE assembly");
                string root = ws.ModDir(pkg);

                LocalModMetadata meta = null;
                Exception error = Record.Exception(() => meta = LocalModMetadataReader.Read(root, "1.7"));

                Assert.Null(error);
                Assert.NotNull(meta);
                Assert.Equal(root, meta.RootDir);
                Assert.Equal(Path.GetFileName(root), meta.Name);
                Assert.StartsWith("unknown.", meta.PackageId);
                Assert.Equal("A readable readme for a broken mod.", meta.ReadmeText);
                Assert.Equal(1, meta.DefNameSamples["GoodDef"]);
                Assert.Equal(2, meta.DefFilePaths.Count);
                Assert.Equal(new[] { "Assemblies/Broken.dll" }, meta.DllFiles);
                Assert.Empty(meta.DllIdentities);
                Assert.NotEmpty(meta.Warnings);
                Assert.Contains(meta.Warnings, w => w.Contains("About"));
                Assert.Contains(meta.Warnings, w => w.Contains("DLL"));
                Assert.Contains(meta.Warnings, w => w.Contains("LoadFolders"));
                Assert.Contains(meta.Warnings, w => w.Contains("Bad.xml"));
                Assert.Equal(64, meta.SourceFingerprint.Length);
            }
        }

        [Fact]
        public void Metadata_TruncatesLargeDocuments_At32KB()
        {
            using (var ws = new TestWorkspace("ctx-meta"))
            {
                const string pkg = "test.context.large";
                string bigReadme = new string('A', 40000) + "END_MARKER";
                ws.WriteModFile(pkg, "README.md", bigReadme);
                ws.WriteModFile(pkg, "About/About.xml", FullAboutXml);
                string root = ws.ModDir(pkg);

                LocalModMetadata meta = LocalModMetadataReader.Read(root);

                Assert.Equal(LocalModMetadataReader.MaxDocumentBytes, meta.ReadmeText.Length);
                Assert.Equal(new string('A', 32768), meta.ReadmeText);
                Assert.DoesNotContain("END_MARKER", meta.ReadmeText);
            }
        }

        [Fact]
        public void Metadata_AggregateDocumentLimit_SkipsRemainingDocuments()
        {
            using (var ws = new TestWorkspace("ctx-meta"))
            {
                const string pkg = "test.context.aggregate";
                ws.WriteModFile(pkg, "About/About.xml", FullAboutXml);
                ws.WriteModFile(pkg, "README.md", new string('R', 32768));
                ws.WriteModFile(pkg, "CHANGELOG.md", new string('C', 32768));
                ws.WriteModFile(pkg, "GUIDE.md", new string('G', 32768));
                ws.WriteModFile(pkg, "ZEXTRA.md", new string('Z', 32768));
                string root = ws.ModDir(pkg);

                LocalModMetadata meta = LocalModMetadataReader.Read(root);

                Assert.Equal(32768, meta.ReadmeText.Length);
                Assert.Equal(32768, meta.ChangelogText.Length);
                Assert.Equal(32768, meta.ExtraDocuments["GUIDE.md"].Length);
                Assert.False(meta.ExtraDocuments.ContainsKey("ZEXTRA.md"));
                Assert.Contains(meta.Warnings, w => w.Contains("聚合上限"));
                int aggregateChars = meta.ReadmeText.Length + meta.ChangelogText.Length;
                foreach (string value in meta.ExtraDocuments.Values) aggregateChars += value.Length;
                Assert.True(aggregateChars <= LocalModMetadataReader.MaxAggregateDocumentChars);
            }
        }

        [Fact]
        public void Metadata_ReadsUtf16Readme_AndPicksPrimaryDocumentsByPriority()
        {
            using (var ws = new TestWorkspace("ctx-meta"))
            {
                const string pkg = "test.context.encoding";
                string root = ws.ModDir(pkg);
                ws.WriteModFile(pkg, "About/About.xml", FullAboutXml);
                ws.WriteModFile(pkg, "README.txt", "TXT README SHOULD NOT WIN");
                // UTF-16 LE with BOM：主 README.md 优先级高于 README.txt。
                File.WriteAllText(Path.Combine(root, "README.md"), "UTF16 README 中文内容", Encoding.Unicode);
                ws.WriteModFile(pkg, "CHANGELOG.txt", "TXT changelog");
                ws.WriteModFile(pkg, "CHANGELOG.md", "MD changelog");

                LocalModMetadata meta = LocalModMetadataReader.Read(root);

                Assert.StartsWith("UTF16 README", meta.ReadmeText);
                Assert.Contains("中文内容", meta.ReadmeText);
                Assert.Equal("MD changelog", meta.ChangelogText);
                Assert.True(meta.ExtraDocuments.ContainsKey("README.txt"));
                Assert.True(meta.ExtraDocuments.ContainsKey("CHANGELOG.txt"));
            }
        }

        [Fact]
        public void Metadata_DefNameSamples_CappedAt200_WhileTypeCountsKeepCounting()
        {
            using (var ws = new TestWorkspace("ctx-meta"))
            {
                const string pkg = "test.context.cap";
                ws.WriteModFile(pkg, "About/About.xml", FullAboutXml);
                var sb = new StringBuilder();
                sb.Append("<Defs>");
                for (int i = 0; i < 205; i++)
                {
                    sb.Append("<ThingDef><defName>Dn").Append(i.ToString("000")).Append("</defName><label>Label ").Append(i).Append("</label></ThingDef>");
                }
                sb.Append("<ThingDef><defName>Dn000</defName><label>Dup label</label></ThingDef>");
                sb.Append("</Defs>");
                ws.WriteModFile(pkg, "Defs/Many.xml", sb.ToString());
                string root = ws.ModDir(pkg);

                LocalModMetadata meta = LocalModMetadataReader.Read(root);

                Assert.Equal(LocalModMetadataReader.MaxDefNameSamples, meta.DefNameSamples.Count);
                Assert.Equal(2, meta.DefNameSamples["Dn000"]);
                Assert.False(meta.DefNameSamples.ContainsKey("Dn204"));
                Assert.Equal(206, meta.DefTypeCounts["ThingDef"]);
                Assert.Contains(meta.Warnings, w => w.Contains("DefNameSamples"));
            }
        }

        [Fact]
        public void Metadata_Fingerprint_IsStable_AndChangesWhenDefsOrReadmeChange()
        {
            using (var ws = new TestWorkspace("ctx-meta"))
            {
                const string pkg = "test.context.fingerprint";
                string root = CreateFullMod(ws, pkg);

                LocalModMetadata first = LocalModMetadataReader.Read(root);
                LocalModMetadata second = LocalModMetadataReader.Read(root);
                Assert.Equal(64, first.SourceFingerprint.Length);
                Assert.Equal(first.SourceFingerprint, second.SourceFingerprint);

                // 修改一个活动 Defs 文件（内容长度与 mtime 都变化）→ 指纹变化。
                ws.WriteModFile(pkg, "1.7/Defs/Extra.xml",
                    "<Defs><ThingDef><defName>NeuralStack</defName><label>Neural Stack Mk II</label><description>Changed content.</description></ThingDef></Defs>");
                LocalModMetadata afterDefs = LocalModMetadataReader.Read(root);
                Assert.NotEqual(first.SourceFingerprint, afterDefs.SourceFingerprint);

                // 新增说明文档 → 指纹变化。
                ws.WriteModFile(pkg, "EXTRA.md", "Extra documentation.");
                LocalModMetadata afterDoc = LocalModMetadataReader.Read(root);
                Assert.NotEqual(afterDefs.SourceFingerprint, afterDoc.SourceFingerprint);

                // 非活动版本目录（1.6）的变化不应影响 1.7 的指纹。
                string stableBefore = afterDoc.SourceFingerprint;
                ws.WriteModFile(pkg, "1.6/Defs/Old.xml",
                    "<Defs><ThingDef><defName>OldDef</defName><label>Old Label Changed</label></ThingDef></Defs>");
                LocalModMetadata afterInactive = LocalModMetadataReader.Read(root);
                Assert.Equal(stableBefore, afterInactive.SourceFingerprint);
            }
        }

        [Fact]
        public void Metadata_NullOrMissingRoot_DoesNotThrow()
        {
            LocalModMetadata empty = LocalModMetadataReader.Read((string)null);
            Assert.NotNull(empty);
            Assert.NotEmpty(empty.Warnings);

            using (var ws = new TestWorkspace("ctx-meta"))
            {
                string missing = Path.Combine(ws.Root, "does-not-exist");
                LocalModMetadata meta = LocalModMetadataReader.Read(missing);
                Assert.NotNull(meta);
                Assert.StartsWith("unknown.", meta.PackageId);
                Assert.NotEmpty(meta.Warnings);
                Assert.Empty(meta.DefFilePaths);
                Assert.Equal(0, meta.KeyedFileCount);
            }
        }
    }
}
