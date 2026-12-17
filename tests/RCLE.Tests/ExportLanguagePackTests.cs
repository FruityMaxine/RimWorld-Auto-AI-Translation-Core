using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Rcle.Core.Export;
using Rcle.Core.Models;
using Rcle.Core.Storage;
using Rcle.Core.Util;
using Xunit;

namespace Rcle.Tests
{
    /// <summary>Tests for the standard language pack exporter (RcleLanguagePackWriter).</summary>
    public class ExportLanguagePackTests
    {
        private const string KeyedSourceFile = "Languages/English/Keyed/Keys.xml";

        private static TranslationUnit KeyedUnit(TestWorkspace ws, string packageId, string key, string sourceText, string sourceFile = KeyedSourceFile)
        {
            TranslationUnit unit = ws.MakeUnit(packageId, key, sourceText);
            unit.SourceKind = TranslationKinds.Keyed;
            unit.SourceFile = sourceFile;
            return unit;
        }

        private static TranslationUnit DefUnit(TestWorkspace ws, string packageId, string sourceKind, string defType, string defName, string fieldPath, string sourceText)
        {
            string key = defName + "." + fieldPath;
            string sourceFile = "Defs/" + (defType ?? "none") + ".xml";
            TranslationUnit unit = ws.MakeUnit(packageId, key, sourceText, RcleIds.UnitId(packageId, sourceKind, sourceFile, defType, defName, fieldPath, 0));
            unit.SourceKind = sourceKind;
            unit.DefType = defType;
            unit.DefName = defName;
            unit.Field = fieldPath;
            unit.FieldPath = fieldPath;
            unit.SourceFile = sourceFile;
            return unit;
        }

        private static Dictionary<string, string> ReadLanguageData(string path)
        {
            var doc = XDocument.Load(path);
            Assert.Equal("LanguageData", doc.Root.Name.LocalName);
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (XElement e in doc.Root.Elements()) result[e.Name.LocalName] = e.Value;
            return result;
        }

        private static string KeyedPath(TestWorkspace ws, string packageId, string fileName, string folder = "ChineseSimplified")
        {
            return Path.Combine(ws.PackRoot, "Languages", folder, "Keyed", RcleLanguagePackWriter.CleanPackageId(packageId) + "_" + fileName);
        }

        private static string DefPath(TestWorkspace ws, string packageId, string defType, string folder = "ChineseSimplified")
        {
            return Path.Combine(ws.PackRoot, "Languages", folder, "DefInjected", defType, RcleLanguagePackWriter.CleanPackageId(packageId) + "_AutoTranslated.xml");
        }

        [Fact]
        public void Write_KeyedAndDefInjected_ProducesStandardPack_Validates_AndPreservesSyntax()
        {
            using (var ws = new TestWorkspace())
            {
                string pkg = "test.mod";
                var greeting = KeyedUnit(ws, pkg, "Greeting", "Hello, colonist.");
                var death = KeyedUnit(ws, pkg, "DeathMessage", "Colonist {0} died.");
                var warning = KeyedUnit(ws, pkg, "RaidWarning", "Warning: <color=red>low food & medicine</color> on [PAWN_nameDef]!");
                var stale = KeyedUnit(ws, pkg, "OldKey", "Old source text");
                var staleRecord = ws.MakeRecord(stale, "旧译文");
                staleRecord.SourceHash = RcleHashing.Sha256Hex("An even older source");
                var locked = KeyedUnit(ws, pkg, "LockedKey", "Locked source text");
                var rejected = KeyedUnit(ws, pkg, "RejectedKey", "Rejected source text");
                var wrongLanguage = KeyedUnit(ws, pkg, "WrongLangKey", "Wrong language source text");

                var label = DefUnit(ws, pkg, TranslationKinds.Defs, "ThingDef", "NeuralStack", "label", "Neural Stack");
                var description = DefUnit(ws, pkg, TranslationKinds.Defs, "ThingDef", "NeuralStack", "description", "Processes neural data for {0}.");
                var otherDef = DefUnit(ws, pkg, TranslationKinds.Defs, "ThingDef", "NeuralCore", "label", "Neural Core");
                var hediff = DefUnit(ws, pkg, TranslationKinds.DefInjected, "HediffDef", "NeuralOverload", "description", "Neural overload at {0}% severity.");

                var units = new List<TranslationUnit> { greeting, death, warning, stale, locked, rejected, wrongLanguage, label, description, otherDef, hediff };
                var records = new List<TranslationRecord>
                {
                    ws.MakeRecord(greeting, "你好，殖民者。"),
                    ws.MakeRecord(death, "殖民者 {0} 已死亡。"),
                    ws.MakeRecord(warning, "警告：<color=red>食物 & 药品不足</color>，[PAWN_nameDef]！"),
                    staleRecord,
                    ws.MakeRecord(locked, "已锁定的译文", "zh-CN", TranslationStates.ManualLocked),
                    ws.MakeRecord(rejected, "被拒绝的译文", "zh-CN", "rejected"),
                    ws.MakeRecord(wrongLanguage, "繁體譯文", "zh-TW"),
                    ws.MakeRecord(label, "神经栈"),
                    ws.MakeRecord(description, "为 {0} 处理神经数据。"),
                    ws.MakeRecord(otherDef, "神经核心"),
                    ws.MakeRecord(hediff, "神经过载，严重度 {0}%。")
                };

                var writer = new RcleLanguagePackWriter(ws.PackRoot);
                RclePackWriteResult result = writer.Write(pkg, "Test Mod", units, records);

                Assert.True(result.Errors.Count == 0, string.Join("; ", result.Errors));
                Assert.True(result.Warnings.Count == 0, string.Join("; ", result.Warnings));

                string keyedPath = KeyedPath(ws, pkg, "Keys.xml");
                string thingDefPath = DefPath(ws, pkg, "ThingDef");
                string hediffPath = DefPath(ws, pkg, "HediffDef");
                Assert.True(File.Exists(keyedPath));
                Assert.True(File.Exists(thingDefPath));
                Assert.True(File.Exists(hediffPath));

                // 8 entries: 4 keyed (greeting, death, warning, locked) + 3 ThingDef + 1 HediffDef.
                Assert.Equal(8, result.EntriesWritten);
                Assert.Contains(keyedPath, result.FilesWritten);
                Assert.Contains(thingDefPath, result.FilesWritten);
                Assert.DoesNotContain(result.FilesWritten, f => f.Contains("OldKey") || f.Contains("RejectedKey"));

                // First write also creates the pack metadata (About/About.xml, LoadFolders.xml).
                string aboutPath = Path.Combine(ws.PackRoot, "About", "About.xml");
                string loadFoldersPath = Path.Combine(ws.PackRoot, "LoadFolders.xml");
                Assert.True(File.Exists(aboutPath));
                Assert.True(File.Exists(loadFoldersPath));
                Assert.Contains(aboutPath, result.FilesWritten);
                Assert.Contains(loadFoldersPath, result.FilesWritten);

                var keyed = ReadLanguageData(keyedPath);
                Assert.Equal(4, keyed.Count);
                Assert.Equal("你好，殖民者。", keyed["Greeting"]);
                Assert.Equal("殖民者 {0} 已死亡。", keyed["DeathMessage"]);
                Assert.Equal("警告：<color=red>食物 & 药品不足</color>，[PAWN_nameDef]！", keyed["RaidWarning"]);
                Assert.Equal("已锁定的译文", keyed["LockedKey"]);
                Assert.False(keyed.ContainsKey("OldKey"));      // stale source hash
                Assert.False(keyed.ContainsKey("RejectedKey")); // state not accepted
                Assert.False(keyed.ContainsKey("WrongLangKey"));// zh-TW record is not this target language

                var thingDefs = ReadLanguageData(thingDefPath);
                Assert.Equal(3, thingDefs.Count);
                Assert.Equal("神经栈", thingDefs["NeuralStack.label"]);
                Assert.Equal("为 {0} 处理神经数据。", thingDefs["NeuralStack.description"]);
                Assert.Equal("神经核心", thingDefs["NeuralCore.label"]);
                Assert.Equal("神经过载，严重度 {0}%。", ReadLanguageData(hediffPath)["NeuralOverload.description"]);

                // Keys are sorted with StringComparer.Ordinal, so the raw text order is deterministic.
                string thingDefRaw = File.ReadAllText(thingDefPath);
                int coreIndex = thingDefRaw.IndexOf("NeuralCore.label", StringComparison.Ordinal);
                int descIndex = thingDefRaw.IndexOf("NeuralStack.description", StringComparison.Ordinal);
                int labelIndex = thingDefRaw.IndexOf("NeuralStack.label", StringComparison.Ordinal);
                Assert.True(coreIndex >= 0 && coreIndex < descIndex && descIndex < labelIndex);

                // XML escaping: the raw file must contain escaped markup, and no BOM; declaration utf-8.
                string keyedRaw = File.ReadAllText(keyedPath);
                Assert.Contains("&lt;color=red&gt;", keyedRaw);
                Assert.Contains("&amp;", keyedRaw);
                Assert.Contains("[PAWN_nameDef]", keyedRaw);
                Assert.Contains("{0}", keyedRaw);
                Assert.Contains("encoding=\"utf-8\"", keyedRaw);
                Assert.Contains("<?xml version=\"1.0\"", keyedRaw);
                byte[] bytes = File.ReadAllBytes(keyedPath);
                Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "exported XML must be UTF-8 without BOM");

                var report = RclePackValidator.Validate(ws.PackRoot);
                Assert.True(report.IsValid, string.Join("; ", report.Errors));
                Assert.Empty(report.Errors);
                Assert.Empty(report.Warnings);
                Assert.Equal(3, report.FileCount);
                Assert.Equal(8, report.KeyCount);
            }
        }

        [Fact]
        public void Write_DoesNotTouchTheOriginalModDirectory()
        {
            using (var ws = new TestWorkspace())
            {
                string modDir = ws.ModDir("orig.mod");
                string keyedSource = ws.WriteModFile("orig.mod", "Languages/English/Keyed/Keys.xml", "<LanguageData><Greeting>Hello</Greeting></LanguageData>");
                string defsSource = ws.WriteModFile("orig.mod", "Defs/Things.xml", "<Defs><ThingDef><defName>X</defName></ThingDef></Defs>");
                string aboutSource = ws.WriteModFile("orig.mod", "About/About.xml", "<ModMetaData><name>Orig</name><packageId>orig.mod</packageId></ModMetaData>");
                var oldTime = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
                File.SetLastWriteTimeUtc(keyedSource, oldTime);
                File.SetLastWriteTimeUtc(defsSource, oldTime);
                File.SetLastWriteTimeUtc(aboutSource, oldTime);

                Func<string, string[]> listFiles = dir => Directory.GetFiles(dir, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal).ToArray();
                string[] filesBefore = listFiles(modDir);
                var snapshotBefore = filesBefore.ToDictionary(f => f, f => new { Hash = RcleHashing.Sha256FileHex(f), MTime = File.GetLastWriteTimeUtc(f), Length = new FileInfo(f).Length });

                var unit = KeyedUnit(ws, "orig.mod", "Greeting", "Hello");
                var writer = new RcleLanguagePackWriter(ws.PackRoot);
                var result = writer.Write("orig.mod", "Orig", new[] { unit }, new[] { ws.MakeRecord(unit, "你好") });
                Assert.Empty(result.Errors);

                string[] filesAfter = listFiles(modDir);
                Assert.Equal(filesBefore, filesAfter);
                foreach (string file in filesAfter)
                {
                    Assert.Equal(snapshotBefore[file].Hash, RcleHashing.Sha256FileHex(file));
                    Assert.Equal(snapshotBefore[file].Length, new FileInfo(file).Length);
                    Assert.Equal(snapshotBefore[file].MTime, File.GetLastWriteTimeUtc(file));
                }
                foreach (string written in result.FilesWritten)
                {
                    Assert.True(Path.GetFullPath(written).StartsWith(Path.GetFullPath(ws.PackRoot), StringComparison.OrdinalIgnoreCase), "written outside pack root: " + written);
                    Assert.False(written.StartsWith(Path.GetFullPath(modDir), StringComparison.OrdinalIgnoreCase), "writer must never write into the original mod folder: " + written);
                }
                Assert.True(File.Exists(Path.Combine(ws.PackRoot, "Languages", "ChineseSimplified", "Keyed", "orig_mod_Keys.xml")));
                Assert.False(Directory.Exists(Path.Combine(modDir, "RCLE")));
            }
        }

        [Fact]
        public void Write_MergesExistingFile_PreservesExtraKeys_OverwriteSwitch_AndBacksUp()
        {
            using (var ws = new TestWorkspace())
            {
                var writer = new RcleLanguagePackWriter(ws.PackRoot);
                string pkg = "merge.mod";
                var greeting = KeyedUnit(ws, pkg, "Greeting", "Hello");
                var second = KeyedUnit(ws, pkg, "SecondKey", "Second");
                var third = KeyedUnit(ws, pkg, "ThirdKey", "Third");
                string keyedPath = KeyedPath(ws, pkg, "Keys.xml");

                // 1) fresh write: no existing target file => no backup directory at all.
                var r1 = writer.Write(pkg, "Merge", new[] { greeting }, new[] { ws.MakeRecord(greeting, "你好") });
                Assert.Empty(r1.Errors);
                Assert.Null(r1.BackupDir);
                Assert.False(Directory.Exists(Path.Combine(ws.PackRoot, "RCLE", "ExportBackups")));
                Assert.True(File.Exists(keyedPath));

                // Simulate a previously edited file with an extra key and an old value for Greeting.
                var doc = XDocument.Load(keyedPath);
                doc.Root.Add(new XElement("ExtraKey", "额外 & 保留"));
                doc.Root.Element("Greeting").Value = "旧值";
                doc.Save(keyedPath);

                // 2) overwrite=true: existing key overwritten, extra key preserved, old file backed up.
                var r2 = writer.Write(pkg, "Merge", new[] { greeting, second }, new[] { ws.MakeRecord(greeting, "新译"), ws.MakeRecord(second, "第二") });
                Assert.Empty(r2.Errors);
                Assert.False(string.IsNullOrEmpty(r2.BackupDir));
                Assert.True(Directory.Exists(r2.BackupDir));
                Assert.Equal(2, r2.EntriesWritten);
                string backupFile = Path.Combine(r2.BackupDir, "Languages", "ChineseSimplified", "Keyed", "merge_mod_Keys.xml");
                Assert.True(File.Exists(backupFile));
                string backupRaw = File.ReadAllText(backupFile);
                Assert.Contains("旧值", backupRaw);
                Assert.Contains("ExtraKey", backupRaw);
                Assert.True(Directory.Exists(Path.Combine(ws.PackRoot, "RCLE", "ExportBackups")));

                var map2 = ReadLanguageData(keyedPath);
                Assert.Equal("新译", map2["Greeting"]);
                Assert.Equal("第二", map2["SecondKey"]);
                Assert.Equal("额外 & 保留", map2["ExtraKey"]);

                // 3) overwrite=false: existing key keeps its value (warning), new key is still added.
                var r3 = writer.Write(pkg, "Merge", new[] { greeting, third },
                    new[] { ws.MakeRecord(greeting, "不应覆盖"), ws.MakeRecord(third, "第三") },
                    new RclePackWriteOptions { OverwriteExistingValues = false });
                Assert.Empty(r3.Errors);
                Assert.Equal(1, r3.EntriesWritten);
                Assert.Contains(r3.Warnings, w => w.Contains("existingValueKept") && w.Contains("Greeting"));
                Assert.False(string.IsNullOrEmpty(r3.BackupDir));
                var map3 = ReadLanguageData(keyedPath);
                Assert.Equal("新译", map3["Greeting"]);
                Assert.Equal("第三", map3["ThirdKey"]);
                Assert.Equal("额外 & 保留", map3["ExtraKey"]);

                // 4) overwrite=false with only existing keys: file skipped, unchanged, no new backup.
                var r4 = writer.Write(pkg, "Merge", new[] { greeting }, new[] { ws.MakeRecord(greeting, "还是不应覆盖") },
                    new RclePackWriteOptions { OverwriteExistingValues = false });
                Assert.Empty(r4.Errors);
                Assert.Equal(0, r4.EntriesWritten);
                Assert.Contains(keyedPath, r4.FilesSkipped);
                Assert.Null(r4.BackupDir);
                Assert.Contains(r4.Warnings, w => w.Contains("existingValueKept") && w.Contains("Greeting"));
                Assert.Equal("新译", ReadLanguageData(keyedPath)["Greeting"]);

                // 5) overwrite=true without backup option: file replaced, no backup created by this call.
                var r5 = writer.Write(pkg, "Merge", new[] { greeting }, new[] { ws.MakeRecord(greeting, "备份关闭") },
                    new RclePackWriteOptions { BackupBeforeWrite = false });
                Assert.Empty(r5.Errors);
                Assert.Null(r5.BackupDir);
                Assert.Equal("备份关闭", ReadLanguageData(keyedPath)["Greeting"]);
                Assert.Equal("额外 & 保留", ReadLanguageData(keyedPath)["ExtraKey"]);
            }
        }

        [Fact]
        public void Write_ValidatesTranslations_RejectsMissingToken_AndAllowsLooksUntranslated()
        {
            using (var ws = new TestWorkspace())
            {
                var writer = new RcleLanguagePackWriter(ws.PackRoot);
                string pkg = "val.mod";
                var broken = KeyedUnit(ws, pkg, "Counter", "You have {0} items.");
                string keyedPath = KeyedPath(ws, pkg, "Keys.xml");

                // Validation on (default): missing {0} -> not written, error recorded.
                var r1 = writer.Write(pkg, "Val", new[] { broken }, new[] { ws.MakeRecord(broken, "你有东西。") });
                Assert.Equal(0, r1.EntriesWritten);
                Assert.Contains(r1.Errors, e => e.StartsWith("validationFailed:" + broken.Id + ":", StringComparison.Ordinal));
                Assert.Contains(r1.Errors, e => e.Contains("bracketTokenMissing"));
                Assert.False(File.Exists(keyedPath));

                // Validation off: the same record is written verbatim (caller explicitly opted out).
                var r2 = writer.Write(pkg, "Val", new[] { broken }, new[] { ws.MakeRecord(broken, "你有东西。") },
                    new RclePackWriteOptions { ValidateTranslations = false });
                Assert.Empty(r2.Errors);
                Assert.Equal(1, r2.EntriesWritten);
                Assert.Equal("你有东西。", ReadLanguageData(keyedPath)["Counter"]);

                // LooksUntranslated is only a validator warning: an identical translation is still exported.
                var same = KeyedUnit(ws, pkg, "NeuralStackLabel", "Neural Stack", "Languages/English/Keyed/Labels.xml");
                var r3 = writer.Write(pkg, "Val", new[] { same }, new[] { ws.MakeRecord(same, "Neural Stack") });
                Assert.Empty(r3.Errors);
                Assert.Equal(1, r3.EntriesWritten);
                string labelsPath = KeyedPath(ws, pkg, "Labels.xml");
                Assert.True(File.Exists(labelsPath));
                Assert.Equal("Neural Stack", ReadLanguageData(labelsPath)["NeuralStackLabel"]);
            }
        }

        [Fact]
        public void Write_CreatesPackMetadataOnce_AndNeverOverwritesExistingFiles()
        {
            using (var ws = new TestWorkspace())
            {
                var writer = new RcleLanguagePackWriter(ws.PackRoot);
                var unit = KeyedUnit(ws, "meta.mod", "Greeting", "Hello");
                var record = ws.MakeRecord(unit, "你好");

                var r1 = writer.Write("meta.mod", "Meta", new[] { unit }, new[] { record });
                Assert.Empty(r1.Errors);
                string aboutPath = Path.Combine(ws.PackRoot, "About", "About.xml");
                string loadFoldersPath = Path.Combine(ws.PackRoot, "LoadFolders.xml");
                Assert.True(File.Exists(aboutPath));
                Assert.True(File.Exists(loadFoldersPath));

                // About.xml: ModMetaData with the legacy-compatible packageId AITranslation.Pack.
                var about = XDocument.Load(aboutPath);
                Assert.Equal("ModMetaData", about.Root.Name.LocalName);
                Assert.Equal("RCLE AI Translation Pack", about.Root.Element("name").Value);
                Assert.Equal("RCLE", about.Root.Element("author").Value);
                Assert.Equal("AITranslation.Pack", about.Root.Element("packageId").Value);
                Assert.False(string.IsNullOrWhiteSpace(about.Root.Element("description").Value));
                Assert.Equal(new[] { "1.5", "1.6", "1.7" }, about.Root.Element("supportedVersions").Elements("li").Select(e => e.Value).ToArray());

                // LoadFolders.xml: v1.5/v1.6/v1.7 each map to the pack root ("/"), no 1.x subfolder.
                var loadFolders = XDocument.Load(loadFoldersPath);
                Assert.Equal("loadFolders", loadFolders.Root.Name.LocalName);
                foreach (string version in new[] { "v1.5", "v1.6", "v1.7" })
                {
                    XElement bucket = loadFolders.Root.Element(version);
                    Assert.NotNull(bucket);
                    Assert.Equal(new[] { "/" }, bucket.Elements("li").Select(e => e.Value).ToArray());
                }
                Assert.Equal(3, loadFolders.Root.Elements().Count());

                // Edit both metadata files, then call Write again: existing metadata must not be touched.
                string customAbout = File.ReadAllText(aboutPath).Replace("RCLE AI Translation Pack", "My Custom Pack");
                string customLoadFolders = File.ReadAllText(loadFoldersPath) + "\n<!-- custom -->";
                File.WriteAllText(aboutPath, customAbout);
                File.WriteAllText(loadFoldersPath, customLoadFolders);

                var r2 = writer.Write("meta.mod", "Meta", new[] { unit }, new[] { ws.MakeRecord(unit, "你好，世界") });
                Assert.Empty(r2.Errors);
                Assert.Equal(customAbout, File.ReadAllText(aboutPath));
                Assert.Equal(customLoadFolders, File.ReadAllText(loadFoldersPath));
                Assert.DoesNotContain(aboutPath, r2.FilesWritten);
                Assert.DoesNotContain(loadFoldersPath, r2.FilesWritten);
                Assert.Single(r2.FilesWritten);
                Assert.EndsWith("meta_mod_Keys.xml", r2.FilesWritten[0]);

                // CreatePackMetadataIfMissing=false on an empty pack root: no metadata, language file still written.
                using (var ws2 = new TestWorkspace())
                {
                    var writer2 = new RcleLanguagePackWriter(ws2.PackRoot);
                    var unit2 = KeyedUnit(ws2, "nometa.mod", "Greeting", "Hello");
                    var r3 = writer2.Write("nometa.mod", "NoMeta", new[] { unit2 }, new[] { ws2.MakeRecord(unit2, "你好") },
                        new RclePackWriteOptions { CreatePackMetadataIfMissing = false });
                    Assert.Empty(r3.Errors);
                    Assert.False(File.Exists(Path.Combine(ws2.PackRoot, "About", "About.xml")));
                    Assert.False(File.Exists(Path.Combine(ws2.PackRoot, "LoadFolders.xml")));
                    Assert.Single(r3.FilesWritten);
                    var report = RclePackValidator.Validate(ws2.PackRoot);
                    Assert.False(report.IsValid);
                    Assert.Contains(report.Errors, e => e.StartsWith("missingAbout:", StringComparison.Ordinal));
                }
            }
        }

        [Fact]
        public void Write_MultiplePackages_DoNotCollide_AndMissingSourceFileFallsBackToAutoTranslated()
        {
            using (var ws = new TestWorkspace())
            {
                var writer = new RcleLanguagePackWriter(ws.PackRoot);
                var a = KeyedUnit(ws, "alpha.mod", "Greeting", "Hello from alpha");
                var b = KeyedUnit(ws, "beta.mod", "Greeting", "Hello from beta");
                var ra = writer.Write("alpha.mod", "Alpha", new[] { a }, new[] { ws.MakeRecord(a, "来自 Alpha 的问候") });
                var rb = writer.Write("beta.mod", "Beta", new[] { b }, new[] { ws.MakeRecord(b, "来自 Beta 的问候") });
                Assert.Empty(ra.Errors);
                Assert.Empty(rb.Errors);

                string alphaPath = KeyedPath(ws, "alpha.mod", "Keys.xml");
                string betaPath = KeyedPath(ws, "beta.mod", "Keys.xml");
                Assert.True(File.Exists(alphaPath));
                Assert.True(File.Exists(betaPath));
                Assert.NotEqual(alphaPath, betaPath);
                Assert.Equal("来自 Alpha 的问候", ReadLanguageData(alphaPath)["Greeting"]);
                Assert.Equal("来自 Beta 的问候", ReadLanguageData(betaPath)["Greeting"]);

                // A Keyed unit without a usable SourceFile uses <cleanPkg>_AutoTranslated.xml.
                var noFile = KeyedUnit(ws, "alpha.mod", "NoFileKey", "No source file", null);
                var badName = KeyedUnit(ws, "alpha.mod", "BadNameKey", "Bad source file name", "Languages/English/Keyed/bad<>name.xml");
                var dotDot = KeyedUnit(ws, "alpha.mod", "TraversalKey", "Traversal attempt", "../../../Windows/System32/evil.xml");
                var r2 = writer.Write("alpha.mod", "Alpha", new[] { noFile, badName, dotDot },
                    new[] { ws.MakeRecord(noFile, "无源文件"), ws.MakeRecord(badName, "坏文件名"), ws.MakeRecord(dotDot, "穿越尝试") });
                Assert.Empty(r2.Errors);
                string fallbackPath = KeyedPath(ws, "alpha.mod", "AutoTranslated.xml");
                Assert.True(File.Exists(fallbackPath));
                var fallback = ReadLanguageData(fallbackPath);
                Assert.Equal("无源文件", fallback["NoFileKey"]);
                Assert.Equal("坏文件名", fallback["BadNameKey"]);
                // "../../../Windows/System32/evil.xml" is reduced to its file name (evil.xml) and stays inside the pack.
                string evilPath = Path.Combine(ws.PackRoot, "Languages", "ChineseSimplified", "Keyed", "alpha_mod_evil.xml");
                Assert.True(File.Exists(evilPath));
                Assert.Equal("穿越尝试", ReadLanguageData(evilPath)["TraversalKey"]);
                Assert.False(File.Exists(Path.Combine(ws.Root, "Windows", "System32", "evil.xml")));
                Assert.All(r2.FilesWritten, f => Assert.True(Path.GetFullPath(f).StartsWith(Path.GetFullPath(ws.PackRoot), StringComparison.OrdinalIgnoreCase), "written outside pack root: " + f));

                // Same Keyed file name in different source folders merges into one output file (legacy behaviour).
                var fromRoot = KeyedUnit(ws, "alpha.mod", "MergedRootKey", "Root file text", "Languages/English/Keyed/Keys.xml");
                var fromSub = KeyedUnit(ws, "alpha.mod", "MergedSubKey", "Sub file text", "Languages/English/Keyed/Sub/Keys.xml");
                var r3 = writer.Write("alpha.mod", "Alpha", new[] { fromRoot, fromSub },
                    new[] { ws.MakeRecord(fromRoot, "根目录键"), ws.MakeRecord(fromSub, "子目录键") });
                Assert.Empty(r3.Errors);
                Assert.Single(r3.FilesWritten);
                var merged = ReadLanguageData(alphaPath);
                Assert.Equal("根目录键", merged["MergedRootKey"]);
                Assert.Equal("子目录键", merged["MergedSubKey"]);
                Assert.Equal("来自 Alpha 的问候", merged["Greeting"]);

                var report = RclePackValidator.Validate(ws.PackRoot);
                Assert.True(report.IsValid, string.Join("; ", report.Errors));
            }
        }

        [Fact]
        public void Write_DefInjected_KeyFallback_InvalidKeys_InvalidDefTypes_RevisionAndLanguageMatching()
        {
            using (var ws = new TestWorkspace())
            {
                var writer = new RcleLanguagePackWriter(ws.PackRoot);
                string pkg = "def.mod";

                // unit.Key empty -> synthesized from DefName + FieldPath.
                var noKey = DefUnit(ws, pkg, TranslationKinds.Defs, "ThingDef", "NeuralStack", "label", "Neural Stack");
                noKey.Key = "";
                // DefInjected kind is accepted too.
                var injected = DefUnit(ws, pkg, TranslationKinds.DefInjected, "HediffDef", "NeuralOverload", "description", "Overload description");
                // Invalid key (contains a space) -> error, not written.
                var badKey = KeyedUnit(ws, pkg, "bad key!", "Bad key source");
                // Invalid DefType -> error, no directory is created.
                var noDefType = DefUnit(ws, pkg, TranslationKinds.Defs, "", "NoType", "label", "No type label");
                var traversal = DefUnit(ws, pkg, TranslationKinds.Defs, "../evil", "Traversal", "label", "Traversal label");

                // Two revisions for the same unit: the highest Revision wins.
                var revUnit = KeyedUnit(ws, pkg, "RevisedKey", "Original text");
                var rev1 = ws.MakeRecord(revUnit, "旧译文"); rev1.Revision = 1;
                var rev2 = ws.MakeRecord(revUnit, "新译文"); rev2.Revision = 3;
                var revOld = ws.MakeRecord(revUnit, "更低版本"); revOld.Revision = 2;

                var units = new[] { noKey, injected, badKey, noDefType, traversal, revUnit };
                var records = new List<TranslationRecord>
                {
                    ws.MakeRecord(noKey, "神经栈"),
                    ws.MakeRecord(injected, "过载描述"),
                    ws.MakeRecord(badKey, "坏键译文"),
                    ws.MakeRecord(noDefType, "无类型译文"),
                    ws.MakeRecord(traversal, "穿越译文"),
                    rev1, rev2, revOld
                };

                var result = writer.Write(pkg, "Def", units, records);
                Assert.DoesNotContain(result.Errors, e => e.StartsWith("validationFailed", StringComparison.Ordinal));
                Assert.Contains(result.Errors, e => e.StartsWith("invalidKey:" + badKey.Id + ":", StringComparison.Ordinal));
                Assert.Contains(result.Errors, e => e.StartsWith("invalidDefType:" + noDefType.Id + ":", StringComparison.Ordinal));
                Assert.Contains(result.Errors, e => e.StartsWith("invalidDefType:" + traversal.Id + ":", StringComparison.Ordinal));

                string thingDefPath = DefPath(ws, pkg, "ThingDef");
                Assert.True(File.Exists(thingDefPath));
                var thingDefs = ReadLanguageData(thingDefPath);
                Assert.Equal("神经栈", thingDefs["NeuralStack.label"]);
                Assert.False(thingDefs.ContainsKey("bad key!"));

                Assert.True(File.Exists(DefPath(ws, pkg, "HediffDef")));
                Assert.Equal("过载描述", ReadLanguageData(DefPath(ws, pkg, "HediffDef"))["NeuralOverload.description"]);

                string keyedPath = KeyedPath(ws, pkg, "Keys.xml");
                Assert.True(File.Exists(keyedPath));
                var keyed = ReadLanguageData(keyedPath);
                Assert.Equal("新译文", keyed["RevisedKey"]);
                Assert.False(keyed.ContainsKey("bad key!"));

                string defInjectedDir = Path.Combine(ws.PackRoot, "Languages", "ChineseSimplified", "DefInjected");
                Assert.False(Directory.Exists(Path.Combine(ws.PackRoot, "Languages", "ChineseSimplified", "evil")));
                Assert.False(Directory.Exists(Path.Combine(ws.PackRoot, "evil")));
                Assert.False(File.Exists(Path.Combine(ws.Root, "Languages", "ChineseSimplified", "DefInjected", "evil", "def_mod_AutoTranslated.xml")));
                Assert.DoesNotContain(result.FilesWritten, f => f.IndexOf("evil", StringComparison.OrdinalIgnoreCase) >= 0);

                // Language matching: records for the folder name or the legacy alias are accepted as zh-CN.
                using (var ws2 = new TestWorkspace())
                {
                    var writer2 = new RcleLanguagePackWriter(ws2.PackRoot);
                    var folderNamed = KeyedUnit(ws2, "lang.mod", "FolderKey", "Folder language source");
                    var legacyNamed = KeyedUnit(ws2, "lang.mod", "LegacyKey", "Legacy language source");
                    var other = KeyedUnit(ws2, "lang.mod", "OtherKey", "Other language source");
                    var lr = new List<TranslationRecord>
                    {
                        ws2.MakeRecord(folderNamed, "文件夹语言", "ChineseSimplified"),
                        ws2.MakeRecord(legacyNamed, "旧语言别名", "Simplified"),
                        ws2.MakeRecord(other, "繁體", "zh-TW")
                    };
                    var lres = writer2.Write("lang.mod", "Lang", new[] { folderNamed, legacyNamed, other }, lr);
                    Assert.Empty(lres.Errors);
                    var langMap = ReadLanguageData(KeyedPath(ws2, "lang.mod", "Keys.xml"));
                    Assert.Equal("文件夹语言", langMap["FolderKey"]);
                    Assert.Equal("旧语言别名", langMap["LegacyKey"]);
                    Assert.False(langMap.ContainsKey("OtherKey"));
                }
            }
        }

        [Fact]
        public void Write_UnreadableExistingFile_IsReported_AndLeftUntouched()
        {
            using (var ws = new TestWorkspace())
            {
                var writer = new RcleLanguagePackWriter(ws.PackRoot);
                string pkg = "corrupt.mod";
                string keyedPath = KeyedPath(ws, pkg, "Keys.xml");
                ws.WriteFile("AI_Pack/Languages/ChineseSimplified/Keyed/corrupt_mod_Keys.xml", "<LanguageData><Broken>");
                string before = File.ReadAllText(keyedPath);

                var unit = KeyedUnit(ws, pkg, "Greeting", "Hello");
                var result = writer.Write(pkg, "Corrupt", new[] { unit }, new[] { ws.MakeRecord(unit, "你好") });
                Assert.Contains(result.Errors, e => e.StartsWith("existingFileUnreadable:", StringComparison.Ordinal));
                Assert.Contains(keyedPath, result.FilesSkipped);
                Assert.DoesNotContain(keyedPath, result.FilesWritten);
                Assert.Null(result.BackupDir);
                Assert.Equal(before, File.ReadAllText(keyedPath));

                // Wrong root is also treated as unreadable (fail closed, never overwrite unknown data).
                ws.WriteFile("AI_Pack/Languages/ChineseSimplified/Keyed/corrupt_mod_Keys.xml", "<NotLanguageData><Greeting>Hello</Greeting></NotLanguageData>");
                string beforeRoot = File.ReadAllText(keyedPath);
                var result2 = writer.Write(pkg, "Corrupt", new[] { unit }, new[] { ws.MakeRecord(unit, "你好") });
                Assert.Contains(result2.Errors, e => e.StartsWith("existingFileUnreadable:", StringComparison.Ordinal));
                Assert.Equal(beforeRoot, File.ReadAllText(keyedPath));
            }
        }

        [Fact]
        public void Write_UsesConstructorFolder_WhenOptionsAreNull_AndTargetLanguageIsDerived()
        {
            using (var ws = new TestWorkspace())
            {
                var unit = KeyedUnit(ws, "trad.mod", "Greeting", "Hello");
                var writer = new RcleLanguagePackWriter(ws.PackRoot, "ChineseTraditional");
                string traditionalPath = Path.Combine(ws.PackRoot, "Languages", "ChineseTraditional", "Keyed", "trad_mod_Keys.xml");

                // options == null -> the constructor folder (ChineseTraditional -> zh-TW record) is used.
                var r1 = writer.Write("trad.mod", "Trad", new[] { unit }, new[] { ws.MakeRecord(unit, "你好", "zh-TW") });
                Assert.Empty(r1.Errors);
                Assert.True(File.Exists(traditionalPath));
                Assert.Equal("你好", ReadLanguageData(traditionalPath)["Greeting"]);
                Assert.False(Directory.Exists(Path.Combine(ws.PackRoot, "Languages", "ChineseSimplified")));
                var report = RclePackValidator.Validate(ws.PackRoot, "ChineseTraditional");
                Assert.True(report.IsValid, string.Join("; ", report.Errors));

                // A zh-CN record is not accepted for the Traditional Chinese target.
                var r2 = writer.Write("trad.mod", "Trad", new[] { unit }, new[] { ws.MakeRecord(unit, "简体译文", "zh-CN") });
                Assert.Empty(r2.Errors);
                Assert.Equal(0, r2.EntriesWritten);
                Assert.Equal("你好", ReadLanguageData(traditionalPath)["Greeting"]);

                // Explicit options.TargetLanguageFolder overrides the constructor folder.
                var r3 = writer.Write("trad.mod", "Trad", new[] { unit }, new[] { ws.MakeRecord(unit, "简体译文", "zh-CN") },
                    new RclePackWriteOptions { TargetLanguageFolder = "ChineseSimplified" });
                Assert.Empty(r3.Errors);
                string simplifiedPath = Path.Combine(ws.PackRoot, "Languages", "ChineseSimplified", "Keyed", "trad_mod_Keys.xml");
                Assert.True(File.Exists(simplifiedPath));
                Assert.Equal("简体译文", ReadLanguageData(simplifiedPath)["Greeting"]);
            }
        }

        [Fact]
        public void Write_TranslationWithCrLfNewlines_RoundTripsAsLf_WithoutSelfCheckFailure()
        {
            using (var ws = new TestWorkspace())
            {
                var writer = new RcleLanguagePackWriter(ws.PackRoot);
                var multi = KeyedUnit(ws, "line.mod", "MultiLine", "Line one\r\nLine two");
                var result = writer.Write("line.mod", "Lines", new[] { multi }, new[] { ws.MakeRecord(multi, "第一行\r\n第二行") });
                Assert.True(result.Errors.Count == 0, string.Join("; ", result.Errors));
                Assert.Equal(1, result.EntriesWritten);
                string path = KeyedPath(ws, "line.mod", "Keys.xml");
                Assert.True(File.Exists(path));
                string value = ReadLanguageData(path)["MultiLine"];
                Assert.Equal("第一行\n第二行", value); // XML normalizes CRLF to LF; the file is written with LF
                Assert.DoesNotContain("\r", File.ReadAllText(path));

                // A second run over the existing file keeps the value and still passes verification.
                var again = writer.Write("line.mod", "Lines", new[] { multi }, new[] { ws.MakeRecord(multi, "第一行\r\n第二行") });
                Assert.True(again.Errors.Count == 0, string.Join("; ", again.Errors));
                Assert.Equal("第一行\n第二行", ReadLanguageData(path)["MultiLine"]);
                Assert.True(RclePackValidator.Validate(ws.PackRoot).IsValid);
            }
        }

        [Fact]
        public void WriterHelpers_CleanPackageId_FileName_DefType()
        {
            Assert.Equal("author_mod_name", RcleLanguagePackWriter.CleanPackageId("author.mod.name"));
            Assert.Equal("author_mod", RcleLanguagePackWriter.CleanPackageId("author.mod"));
            Assert.Equal("", RcleLanguagePackWriter.CleanPackageId(""));
            Assert.Equal("", RcleLanguagePackWriter.CleanPackageId("   "));
            string cleaned = RcleLanguagePackWriter.CleanPackageId("a:b/c*d?e\"f<g>h|i");
            Assert.DoesNotContain(":", cleaned);
            Assert.DoesNotContain("/", cleaned);
            Assert.DoesNotContain("*", cleaned);
            Assert.DoesNotContain("?", cleaned);
            Assert.DoesNotContain("\"", cleaned);
            Assert.DoesNotContain("<", cleaned);
            Assert.DoesNotContain(">", cleaned);
            Assert.DoesNotContain("|", cleaned);
            Assert.DoesNotContain(".", cleaned);

            Assert.Equal("AutoTranslated.xml", RcleLanguagePackWriter.ResolveKeyedFileName(null));
            Assert.Equal("AutoTranslated.xml", RcleLanguagePackWriter.ResolveKeyedFileName(""));
            Assert.Equal("Keys.xml", RcleLanguagePackWriter.ResolveKeyedFileName("Languages/English/Keyed/Keys.xml"));
            Assert.Equal("Keys.xml", RcleLanguagePackWriter.ResolveKeyedFileName("Languages\\English\\Keyed\\Keys.xml"));
            Assert.Equal("Keys.xml", RcleLanguagePackWriter.ResolveKeyedFileName("C:\\Mods\\X\\Languages\\English\\Keyed\\Keys.xml"));
            Assert.Equal("AutoTranslated.xml", RcleLanguagePackWriter.ResolveKeyedFileName("notxml.txt"));
            Assert.Equal("AutoTranslated.xml", RcleLanguagePackWriter.ResolveKeyedFileName("bad<>name.xml"));
            Assert.Equal("AutoTranslated.xml", RcleLanguagePackWriter.ResolveKeyedFileName(".."));
            Assert.Equal("AutoTranslated.xml", RcleLanguagePackWriter.ResolveKeyedFileName("CON.xml"));

            Assert.Equal("ThingDef", RcleLanguagePackWriter.SanitizeDefType("ThingDef"));
            Assert.Equal("ThingDef", RcleLanguagePackWriter.SanitizeDefType("Thing Def"));
            Assert.Equal("ThingDef", RcleLanguagePackWriter.SanitizeDefType("Thing/Def"));
            Assert.Equal("", RcleLanguagePackWriter.SanitizeDefType(""));
            Assert.Equal("", RcleLanguagePackWriter.SanitizeDefType("   "));
            Assert.Equal("", RcleLanguagePackWriter.SanitizeDefType("../.."));
            Assert.Equal("", RcleLanguagePackWriter.SanitizeDefType("..\\evil"));
            Assert.Equal("", RcleLanguagePackWriter.SanitizeDefType("///"));
        }
    }
}
