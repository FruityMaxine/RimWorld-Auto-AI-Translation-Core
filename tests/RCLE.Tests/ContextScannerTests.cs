// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Rcle.Core.Context;
using Rcle.Core.Models;
using Rcle.Core.Util;
using Xunit;

namespace Rcle.Tests
{
    public class ContextScannerTests
    {
        private const string Pkg = "test.context.full";

        // ------------------------------------------------------------------ KeyedXmlReader

        [Fact]
        public void KeyedReader_ReadFile_ParsesLanguageData_SkipsEmpty_AndNormalizesPath()
        {
            using (var ws = new TestWorkspace("ctx-keyed"))
            {
                string path = ws.WriteModFile("test.keyed", "Languages/English/Keyed/Keys.xml",
                    "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                    "<LanguageData>" +
                    "<Greeting>  Hello world  </Greeting>" +
                    "<EmptyValue>   </EmptyValue>" +
                    "<NumericValue>12345</NumericValue>" +
                    "<CdataKey><![CDATA[CDATA text with <tags>]]></CdataKey>" +
                    "<MultiLine>Line one\nLine two</MultiLine>" +
                    "</LanguageData>");

                List<KeyedSourceItem> items = KeyedXmlReader.ReadFile(path, "Languages\\English\\Keyed\\Keys.xml", "English");

                Assert.Equal(4, items.Count);
                Assert.Equal(new[] { "Greeting", "NumericValue", "CdataKey", "MultiLine" }, items.Select(i => i.Key).ToArray());
                Assert.Equal("Hello world", items[0].Text);
                Assert.Equal("12345", items[1].Text); // 纯数字由扫描器过滤；读取器只跳过空值
                Assert.Equal("CDATA text with <tags>", items[2].Text);
                Assert.Equal("Line one\nLine two", items[3].Text);
                Assert.All(items, i =>
                {
                    Assert.Equal("Languages/English/Keyed/Keys.xml", i.SourceFile);
                    Assert.Equal("English", i.SourceLanguage);
                });
            }
        }

        [Fact]
        public void KeyedReader_ReadFile_BadInput_ReturnsEmpty_WithoutThrowing()
        {
            using (var ws = new TestWorkspace("ctx-keyed"))
            {
                string invalid = ws.WriteModFile("test.keyed", "Languages/English/Keyed/Bad.xml", "<LanguageData><Greeting>Hello");
                string wrongRoot = ws.WriteModFile("test.keyed", "Languages/English/Keyed/Wrong.xml",
                    "<NotLanguageData><Greeting>Hello world</Greeting></NotLanguageData>");
                string missing = Path.Combine(ws.Root, "missing.xml");

                Assert.Empty(KeyedXmlReader.ReadFile(invalid, "Bad.xml", "English"));
                Assert.Empty(KeyedXmlReader.ReadFile(wrongRoot, "Wrong.xml", "English"));
                Assert.Empty(KeyedXmlReader.ReadFile(missing, "missing.xml", "English"));
                Assert.Empty(KeyedXmlReader.ReadFile(null, null, "English"));
                Assert.Empty(KeyedXmlReader.ReadDirectory(null, "prefix", "English"));
                Assert.Empty(KeyedXmlReader.ReadDirectory(Path.Combine(ws.Root, "no-such-dir"), "prefix", "English"));
            }
        }

        [Fact]
        public void KeyedReader_ReadDirectory_Recurses_SortsAndBuildsRelativePaths()
        {
            using (var ws = new TestWorkspace("ctx-keyed"))
            {
                string keyedDir = ws.WriteModFile("test.keyed", "Keyed/B.xml", "<LanguageData><Second>Second value</Second></LanguageData>");
                keyedDir = Path.GetDirectoryName(keyedDir);
                ws.WriteModFile("test.keyed", "Keyed/A.xml", "<LanguageData><First>First value</First></LanguageData>");
                ws.WriteModFile("test.keyed", "Keyed/sub/C.xml", "<LanguageData><Third>Third value</Third></LanguageData>");
                ws.WriteModFile("test.keyed", "Keyed/sub/ignore.txt", "not xml");
                ws.WriteModFile("test.keyed", "Keyed/Broken.xml", "<LanguageData><Broken>");

                List<KeyedSourceItem> items = KeyedXmlReader.ReadDirectory(keyedDir, "Languages/English/Keyed/", "English");

                Assert.Equal(new[] { "First", "Second", "Third" }, items.Select(i => i.Key).ToArray());
                Assert.Equal("Languages/English/Keyed/A.xml", items[0].SourceFile);
                Assert.Equal("Languages/English/Keyed/B.xml", items[1].SourceFile);
                Assert.Equal("Languages/English/Keyed/sub/C.xml", items[2].SourceFile);
                Assert.All(items, i => Assert.Equal("English", i.SourceLanguage));
            }
        }

        // ------------------------------------------------------------------ 完整扫描器夹具

        private static string CreateFullScannerMod(TestWorkspace ws)
        {
            const string p = Pkg;
            ws.WriteModFile(p, "LoadFolders.xml",
                "<loadFolders>" +
                "<v1.6><li>/</li><li>1.6</li></v1.6>" +
                "<v1.7><li>/</li><li>1.7</li></v1.7>" +
                "</loadFolders>");

            ws.WriteModFile(p, "Languages/English/Keyed/Core.xml",
                "<LanguageData>" +
                "<Greeting>Hello there, colonist!</Greeting>" +
                "<NumericValue>12345</NumericValue>" +
                "<Short>x</Short>" +
                "<Symbols>+++---</Symbols>" +
                "<Placeholder>Some_placeholder</Placeholder>" +
                "<Welcome_Label>Welcome to the colony</Welcome_Label>" +
                "<DuplicateKey>Core copy of the duplicate text</DuplicateKey>" +
                "<EmptyValue>   </EmptyValue>" +
                "</LanguageData>");
            ws.WriteModFile(p, "1.7/Languages/English/Keyed/Extra.xml",
                "<LanguageData>" +
                "<Greeting>Hello from the 1.7 folder!</Greeting>" +
                "<DuplicateKey>Version copy of the duplicate text</DuplicateKey>" +
                "<NativeTranslated>This key already has a native translation.</NativeTranslated>" +
                "<TargetOnly>Only the target language has this key.</TargetOnly>" +
                "</LanguageData>");
            ws.WriteModFile(p, "Languages/ChineseSimplified/Keyed/Zh.xml",
                "<LanguageData>" +
                "<NativeTranslated>已有原生翻译</NativeTranslated>" +
                "<TargetOnly>目标语言独有</TargetOnly>" +
                "<NumericValue>12345</NumericValue>" +
                "</LanguageData>");
            ws.WriteModFile(p, "1.6/Languages/English/Keyed/Old.xml",
                "<LanguageData><Greeting>Old 1.6 greeting</Greeting><OldOnlyKey>Old only text</OldOnlyKey></LanguageData>");

            ws.WriteModFile(p, "Defs/Core.xml",
                "<Defs>" +
                "<ThingDef ParentName=\"BaseThing\">" +
                "<defName>NeuralStack</defName>" +
                "<label>Neural Stack</label>" +
                "<description>An advanced neural storage system.</description>" +
                "<descriptionShort>Short storage description</descriptionShort>" +
                "<texPath>Things/NeuralStack</texPath>" +
                "<thingDef>Steel</thingDef>" +
                "<soundAmbience>Amb</soundAmbience>" +
                "<verbs><li><label>Charge stack</label></li></verbs>" +
                "</ThingDef>" +
                "<ThingDef Name=\"BaseThing\" Abstract=\"True\">" +
                "<label>Base thing label</label>" +
                "<description>Base thing description.</description>" +
                "</ThingDef>" +
                "<ThingDef>" +
                "<defName>KnightManor</defName>" +
                "<label>Knight Manor</label>" +
                "<description>Home of a medieval lord.</description>" +
                "<altLabel>Alternate manor label</altLabel>" +
                "</ThingDef>" +
                "</Defs>");
            ws.WriteModFile(p, "1.7/Defs/Extra.xml",
                "<Defs>" +
                "<RecipeDef><defName>MakeNeuralStack</defName><label>Make neural stack</label>" +
                "<description>Makes a neural stack.</description></RecipeDef>" +
                "<ThingDef><defName>AutoCannon</defName><label>Auto Cannon</label>" +
                "<description>An automated defense cannon.</description></ThingDef>" +
                "</Defs>");
            ws.WriteModFile(p, "1.6/Defs/Old.xml",
                "<Defs><ThingDef><defName>OldDef</defName><label>Old Label</label></ThingDef></Defs>");
            ws.WriteModFile(p, "Languages/ChineseSimplified/DefInjected/ThingDef/ZhDefs.xml",
                "<LanguageData>" +
                "<KnightManor.description>骑士庄园的描述</KnightManor.description>" +
                "<NeuralStack.label>神经栈</NeuralStack.label>" +
                "</LanguageData>");
            return ws.ModDir(p);
        }

        private static string FullKeyedXml =
            "<LanguageData>" +
            "<Greeting>Hello there, colonist!</Greeting>" +
            "<NumericValue>12345</NumericValue>" +
            "<Short>x</Short>" +
            "<Symbols>+++---</Symbols>" +
            "<Placeholder>Some_placeholder</Placeholder>" +
            "<Welcome_Label>Welcome to the colony</Welcome_Label>" +
            "<DuplicateKey>Core copy of the duplicate text</DuplicateKey>" +
            "<EmptyValue>   </EmptyValue>" +
            "</LanguageData>";

        [Fact]
        public void Scan_FullMod_CountsUnits_IdsKeysPaths_AndNativeSkip()
        {
            using (var ws = new TestWorkspace("ctx-scan"))
            {
                string root = CreateFullScannerMod(ws);

                ModScanResult result = ModUnitScanner.Scan(root, Pkg, new ModScanOptions { GameVersion = "1.7" });

                Assert.Equal(5, result.KeyedCount);
                Assert.Equal(9, result.DefCount);
                Assert.Equal(14, result.Units.Count);
                Assert.Equal(4, result.NativeTargetSkipped); // 2 个 Keyed + 2 个 DefInjected
                Assert.NotNull(result.Warnings);

                // 基本不变量
                Assert.Equal(14, result.Units.Select(u => u.Id).Distinct().Count());
                Assert.All(result.Units, u =>
                {
                    Assert.StartsWith("u_", u.Id);
                    Assert.Equal(Pkg, u.ModPackageId);
                    Assert.Equal("English", u.SourceLanguage);
                    Assert.False(string.IsNullOrWhiteSpace(u.Key));
                    Assert.False(string.IsNullOrWhiteSpace(u.SourceFile));
                    Assert.DoesNotContain("\\", u.SourceFile);
                    Assert.False(u.SourceFile.StartsWith("/"));
                    Assert.False(string.IsNullOrWhiteSpace(u.SourceText));
                    Assert.Equal(u.SourceText, u.SourceText.Trim());
                    Assert.Equal(RcleHashing.Sha256Hex(u.SourceText), u.SourceHash);
                    Assert.Equal(16, u.FileFingerprint.Length);
                    Assert.True(u.OccurrenceIndex >= 0);
                });

                // 顺序：Keyed 全部在前，Defs 在后。
                Assert.All(result.Units.Take(result.KeyedCount), u => Assert.Equal("Keyed", u.SourceKind));
                Assert.All(result.Units.Skip(result.KeyedCount), u => Assert.Equal("Defs", u.SourceKind));

                // ---- Keyed ----
                var keyed = result.Units.Where(u => u.SourceKind == "Keyed").ToList();
                Assert.Equal(new[] { "Greeting", "DuplicateKey", "Greeting", "Welcome_Label", "DuplicateKey" }, keyed.Select(u => u.Key).ToArray());
                // 文件按相对路径排序："1.7/..." 在 "Languages/..." 之前。
                Assert.Equal("1.7/Languages/English/Keyed/Extra.xml", keyed[0].SourceFile);
                Assert.Equal("Languages/English/Keyed/Core.xml", keyed[2].SourceFile);
                Assert.Equal("Hello from the 1.7 folder!", keyed[0].SourceText);
                Assert.Equal(0, keyed[0].OccurrenceIndex);
                Assert.Equal(0, keyed[1].OccurrenceIndex);
                Assert.Equal("Hello there, colonist!", keyed[2].SourceText);
                Assert.Equal(1, keyed[2].OccurrenceIndex);
                Assert.Equal(0, keyed[3].OccurrenceIndex);
                Assert.Equal("Welcome_Label", keyed[3].Key);
                Assert.Equal("Welcome to the colony", keyed[3].SourceText);
                Assert.Equal("Core copy of the duplicate text", keyed[4].SourceText);
                Assert.Equal(1, keyed[4].OccurrenceIndex);

                TranslationUnit greetingExtra = keyed[0];
                Assert.Equal("Greeting", greetingExtra.Field);
                Assert.Equal("Greeting", greetingExtra.FieldPath);
                Assert.Equal("", greetingExtra.DefType);
                Assert.Equal("", greetingExtra.DefName);
                Assert.Equal("", greetingExtra.ParentDef);
                Assert.True(string.IsNullOrEmpty(greetingExtra.SurroundingContext));
                Assert.Equal(RcleIds.UnitId(Pkg, "Keyed", "1.7/Languages/English/Keyed/Extra.xml", "", "", "Greeting", 0), greetingExtra.Id);

                TranslationUnit greetingCore = keyed[2];
                Assert.Equal(RcleIds.UnitId(Pkg, "Keyed", "Languages/English/Keyed/Core.xml", "", "", "Greeting", 1), greetingCore.Id);
                Assert.NotEqual(greetingExtra.Id, greetingCore.Id);
                Assert.Equal(RcleIds.UnitId(Pkg, "Keyed", "Languages/English/Keyed/Core.xml", "", "", "DuplicateKey", 1), keyed[4].Id);
                Assert.NotEqual(keyed[1].Id, keyed[4].Id); // 跨文件同 key 用 file + occurrence 区分

                // Keyed 过滤：纯数字/过短/纯符号/内部 ID 占位、空值都被排除。
                string[] excludedKeyedKeys = { "NumericValue", "Short", "Symbols", "Placeholder", "EmptyValue", "NativeTranslated", "TargetOnly", "OldOnlyKey" };
                foreach (string excluded in excludedKeyedKeys)
                {
                    string key = excluded;
                    Assert.DoesNotContain(keyed, u => u.Key == key);
                }

                // ---- Defs ----
                var defs = result.Units.Where(u => u.SourceKind == "Defs").ToList();
                Assert.Equal(new[]
                {
                    "MakeNeuralStack.label", "MakeNeuralStack.description",
                    "AutoCannon.label", "AutoCannon.description",
                    "NeuralStack.description", "NeuralStack.descriptionShort", "NeuralStack.verbs.0.label",
                    "KnightManor.label", "KnightManor.altLabel"
                }, defs.Select(u => u.Key).ToArray());
                Assert.All(defs, u =>
                {
                    Assert.NotNull(u.NeighbourFields);
                    Assert.True(u.SurroundingContext.Length <= 600);
                    Assert.False(string.IsNullOrEmpty(u.DefType));
                    Assert.False(string.IsNullOrEmpty(u.DefName));
                    Assert.Equal(u.Key, u.DefName + "." + u.FieldPath);
                });

                // 原生目标语言已有 DefInjected 的 key 被跳过（优先人工翻译）。
                Assert.DoesNotContain(defs, u => u.Key == "NeuralStack.label");
                Assert.DoesNotContain(defs, u => u.Key == "KnightManor.description");
                Assert.DoesNotContain(defs, u => u.Key == "OldDef.label");
                Assert.DoesNotContain(defs, u => u.DefName == "OldDef");
                Assert.DoesNotContain(result.Units, u => u.SourceFile.Contains("1.6"));
                Assert.DoesNotContain(result.Units, u => u.SourceFile.Contains("ChineseSimplified"));
                // 黑名单/受保护字段不产生 unit。
                Assert.DoesNotContain(defs, u => u.FieldPath == "texPath" || u.FieldPath == "thingDef" || u.FieldPath == "soundAmbience");
                Assert.DoesNotContain(defs, u => u.DefName == "BaseThing"); // 抽象基 Def 无 defName → 不产生 unit

                // 同一 def 的字段顺序：label → description，嵌套 verbs 在顶层字段之后。
                int idx = defs.FindIndex(u => u.Key == "AutoCannon.label");
                Assert.Equal("AutoCannon.description", defs[idx + 1].Key);
                int nDesc = defs.FindIndex(u => u.Key == "NeuralStack.description");
                Assert.Equal("NeuralStack.descriptionShort", defs[nDesc + 1].Key);
                Assert.Equal("NeuralStack.verbs.0.label", defs[nDesc + 2].Key);
                Assert.True(defs.FindIndex(u => u.Key == "KnightManor.label") < defs.FindIndex(u => u.Key == "KnightManor.altLabel"));
                Assert.True(defs.FindIndex(u => u.Key == "MakeNeuralStack.label") < defs.FindIndex(u => u.Key == "MakeNeuralStack.description"));

                TranslationUnit neuralDesc = defs.Single(u => u.Key == "NeuralStack.description");
                Assert.Equal("ThingDef", neuralDesc.DefType);
                Assert.Equal("NeuralStack", neuralDesc.DefName);
                Assert.Equal("description", neuralDesc.Field);
                Assert.Equal("description", neuralDesc.FieldPath);
                Assert.Equal("An advanced neural storage system.", neuralDesc.SourceText);
                Assert.Equal("Defs/Core.xml", neuralDesc.SourceFile);
                Assert.Equal("BaseThing", neuralDesc.ParentDef);
                Assert.Equal(0, neuralDesc.OccurrenceIndex);
                Assert.Equal("Neural Stack", neuralDesc.NeighbourFields["label"]);
                Assert.False(neuralDesc.NeighbourFields.ContainsKey("description"));
                Assert.Contains("ThingDef NeuralStack", neuralDesc.SurroundingContext);
                Assert.Contains("label=Neural Stack", neuralDesc.SurroundingContext);
                Assert.Contains("parent BaseThing: label=Base thing label, description=Base thing description.", neuralDesc.SurroundingContext);
                Assert.Equal(RcleIds.UnitId(Pkg, "Defs", "Defs/Core.xml", "ThingDef", "NeuralStack", "description", 0), neuralDesc.Id);

                TranslationUnit neuralVerb = defs.Single(u => u.Key == "NeuralStack.verbs.0.label");
                Assert.Equal("verbs.0.label", neuralVerb.FieldPath);
                Assert.Equal("label", neuralVerb.Field);
                Assert.Equal("Charge stack", neuralVerb.SourceText);
                Assert.Equal("An advanced neural storage system.", neuralVerb.NeighbourFields["description"]);
                Assert.Equal("Neural Stack", neuralVerb.NeighbourFields["label"]);
                Assert.Contains("parent BaseThing: label=Base thing label, description=Base thing description.", neuralVerb.SurroundingContext);

                TranslationUnit neuralShort = defs.Single(u => u.Key == "NeuralStack.descriptionShort");
                Assert.Equal("An advanced neural storage system.", neuralShort.NeighbourFields["description"]);
                Assert.Equal("Neural Stack", neuralShort.NeighbourFields["label"]);

                TranslationUnit manorLabel = defs.Single(u => u.Key == "KnightManor.label");
                Assert.Equal("ThingDef", manorLabel.DefType);
                Assert.Equal("", manorLabel.ParentDef); // 该 def 没有 ParentName
                Assert.Equal("Knight Manor", manorLabel.SourceText);
                Assert.Equal("Defs/Core.xml", manorLabel.SourceFile);
                Assert.Equal("Home of a medieval lord.", manorLabel.NeighbourFields["description"]);
                Assert.Equal("Alternate manor label", manorLabel.NeighbourFields["altLabel"]);
                Assert.Contains("description=Home of a medieval lord.", manorLabel.SurroundingContext);
                Assert.DoesNotContain("parent ", manorLabel.SurroundingContext);

                TranslationUnit recipeLabel = defs.Single(u => u.Key == "MakeNeuralStack.label");
                Assert.Equal("RecipeDef", recipeLabel.DefType);
                Assert.Equal("1.7/Defs/Extra.xml", recipeLabel.SourceFile);
                Assert.Equal("Make neural stack", recipeLabel.SourceText);
                Assert.Equal(RcleIds.UnitId(Pkg, "Defs", "1.7/Defs/Extra.xml", "RecipeDef", "MakeNeuralStack", "label", 0), recipeLabel.Id);

                // FileFingerprint 与公开算法一致。
                string keyedFull = Path.Combine(root, "Languages", "English", "Keyed", "Core.xml");
                Assert.Equal(ModUnitScanner.ComputeFileFingerprint("Languages/English/Keyed/Core.xml", keyedFull), greetingCore.FileFingerprint);

                // 再次扫描：结果与 Id 顺序完全稳定。
                ModScanResult again = ModUnitScanner.Scan(root, Pkg);
                Assert.Equal(result.Units.Select(u => u.Id).ToArray(), again.Units.Select(u => u.Id).ToArray());
                Assert.Equal(result.Units.Select(u => u.SourceHash).ToArray(), again.Units.Select(u => u.SourceHash).ToArray());
                Assert.Equal(result.Units.Select(u => u.FileFingerprint).ToArray(), again.Units.Select(u => u.FileFingerprint).ToArray());
                Assert.Equal(result.KeyedCount, again.KeyedCount);
                Assert.Equal(result.DefCount, again.DefCount);
                Assert.Equal(result.NativeTargetSkipped, again.NativeTargetSkipped);
            }
        }

        [Fact]
        public void Scan_SourceTextChanged_KeepsId_ChangesHashAndFingerprint()
        {
            using (var ws = new TestWorkspace("ctx-scan"))
            {
                string root = CreateFullScannerMod(ws);
                ModScanResult before = ModUnitScanner.Scan(root, Pkg);

                // 改源文本（结构/位置不变，长度变化使文件指纹变化）。
                ws.WriteModFile(Pkg, "Languages/English/Keyed/Core.xml",
                    FullKeyedXml.Replace("Hello there, colonist!", "Hello there, colonist!!!"));
                ws.WriteModFile(Pkg, "Defs/Core.xml",
                    "<Defs>" +
                    "<ThingDef ParentName=\"BaseThing\"><defName>NeuralStack</defName><label>Neural Stack</label>" +
                    "<description>An advanced neural storage system, revised and expanded.</description>" +
                    "<descriptionShort>Short storage description</descriptionShort>" +
                    "<verbs><li><label>Charge stack</label></li></verbs></ThingDef>" +
                    "<ThingDef Name=\"BaseThing\" Abstract=\"True\"><label>Base thing label</label>" +
                    "<description>Base thing description.</description></ThingDef>" +
                    "<ThingDef><defName>KnightManor</defName><label>Knight Manor</label>" +
                    "<description>Home of a medieval lord.</description><altLabel>Alternate manor label</altLabel></ThingDef>" +
                    "</Defs>");

                ModScanResult after = ModUnitScanner.Scan(root, Pkg);

                Assert.Equal(before.KeyedCount, after.KeyedCount);
                Assert.Equal(before.DefCount, after.DefCount);
                Assert.Equal(before.Units.Select(u => u.Id).ToArray(), after.Units.Select(u => u.Id).ToArray());

                TranslationUnit oldCoreGreeting = before.Units.Single(u => u.SourceKind == "Keyed" && u.Key == "Greeting" && u.SourceFile == "Languages/English/Keyed/Core.xml");
                TranslationUnit newCoreGreeting = after.Units.Single(u => u.SourceKind == "Keyed" && u.Key == "Greeting" && u.SourceFile == "Languages/English/Keyed/Core.xml");
                Assert.Equal(oldCoreGreeting.Id, newCoreGreeting.Id);
                Assert.Equal(oldCoreGreeting.OccurrenceIndex, newCoreGreeting.OccurrenceIndex);
                Assert.Equal(1, newCoreGreeting.OccurrenceIndex);
                Assert.NotEqual(oldCoreGreeting.SourceHash, newCoreGreeting.SourceHash);
                Assert.Equal(RcleHashing.Sha256Hex("Hello there, colonist!!!"), newCoreGreeting.SourceHash);
                Assert.Equal("Hello there, colonist!!!", newCoreGreeting.SourceText);
                Assert.NotEqual(oldCoreGreeting.FileFingerprint, newCoreGreeting.FileFingerprint);

                TranslationUnit oldNeuralDesc = before.Units.Single(u => u.SourceKind == "Defs" && u.Key == "NeuralStack.description");
                TranslationUnit newNeuralDesc = after.Units.Single(u => u.SourceKind == "Defs" && u.Key == "NeuralStack.description");
                Assert.Equal(oldNeuralDesc.Id, newNeuralDesc.Id);
                Assert.NotEqual(oldNeuralDesc.SourceHash, newNeuralDesc.SourceHash);
                Assert.Equal("An advanced neural storage system, revised and expanded.", newNeuralDesc.SourceText);
                Assert.Equal(RcleHashing.Sha256Hex(newNeuralDesc.SourceText), newNeuralDesc.SourceHash);
                Assert.NotEqual(oldNeuralDesc.FileFingerprint, newNeuralDesc.FileFingerprint);
                // 同文件内未改动的其它 unit：Id 稳定，FileFingerprint 随文件变化，SourceHash 不变。
                TranslationUnit oldManorLabel = before.Units.Single(u => u.SourceKind == "Defs" && u.Key == "KnightManor.label");
                TranslationUnit newManorLabel = after.Units.Single(u => u.SourceKind == "Defs" && u.Key == "KnightManor.label");
                Assert.Equal(oldManorLabel.Id, newManorLabel.Id);
                Assert.Equal(oldManorLabel.SourceHash, newManorLabel.SourceHash);
                Assert.NotEqual(oldManorLabel.FileFingerprint, newManorLabel.FileFingerprint);
            }
        }

        [Fact]
        public void Scan_KeyedFallback_PicksFirstNonTargetLanguage_WhenEnglishMissing()
        {
            using (var ws = new TestWorkspace("ctx-scan"))
            {
                const string pkg = "test.scan.fallback";
                ws.WriteModFile(pkg, "Languages/French/Keyed/Fr.xml", "<LanguageData><Bonjour>Bonjour, colon!</Bonjour></LanguageData>");
                ws.WriteModFile(pkg, "Languages/German/Keyed/De.xml", "<LanguageData><Hallo>Hallo, Kolonist!</Hallo></LanguageData>");
                ws.WriteModFile(pkg, "Languages/ChineseSimplified/Keyed/Zh.xml", "<LanguageData><NativeOnly>已有翻译文本</NativeOnly></LanguageData>");
                string root = ws.ModDir(pkg);

                ModScanResult result = ModUnitScanner.Scan(root, pkg);

                Assert.Single(result.Units);
                Assert.Equal(1, result.KeyedCount);
                Assert.Equal(0, result.DefCount);
                Assert.Equal(0, result.NativeTargetSkipped);
                TranslationUnit unit = result.Units[0];
                Assert.Equal("Bonjour", unit.Key);
                Assert.Equal("Bonjour, colon!", unit.SourceText);
                Assert.Equal("Languages/French/Keyed/Fr.xml", unit.SourceFile);
                Assert.Equal("French", unit.SourceLanguage);
                Assert.Contains(result.Warnings, w => w.Contains("回退") && w.Contains("French"));
                Assert.DoesNotContain(result.Units, u => u.Key == "Hallo"); // 只取按语言名排序的第一个非目标语言
            }
        }

        [Fact]
        public void Scan_OnlyTargetLanguageKeyed_ProducesNoKeyedUnits_WithWarning()
        {
            using (var ws = new TestWorkspace("ctx-scan"))
            {
                const string pkg = "test.scan.targetonly";
                ws.WriteModFile(pkg, "Languages/ChineseSimplified/Keyed/Zh.xml", "<LanguageData><NativeOnly>已有翻译文本</NativeOnly></LanguageData>");
                string root = ws.ModDir(pkg);

                ModScanResult result = ModUnitScanner.Scan(root, pkg);

                Assert.Empty(result.Units);
                Assert.Equal(0, result.KeyedCount);
                Assert.Equal(0, result.DefCount);
                Assert.Equal(0, result.NativeTargetSkipped);
                Assert.Contains(result.Warnings, w => w.Contains("目标语言"));
            }
        }

        [Fact]
        public void Scan_DefsOnlyMod_WorksAndDefInjectedNativeSkipUsesDefType()
        {
            using (var ws = new TestWorkspace("ctx-scan"))
            {
                const string pkg = "test.scan.defsonly";
                ws.WriteModFile(pkg, "Defs/A.xml",
                    "<Defs><ThingDef><defName>Alpha</defName><label>Alpha Label</label><description>Alpha description.</description></ThingDef>" +
                    "<RecipeDef><defName>Beta</defName><label>Beta Label</label><description>Beta description.</description></RecipeDef></Defs>");
                // 仅 RecipeDef 的 DefInjected 存在：只跳过 RecipeDef 的 Beta，不影响 ThingDef/Alpha。
                ws.WriteModFile(pkg, "Languages/ChineseSimplified/DefInjected/RecipeDef/Zh.xml",
                    "<LanguageData><Beta.label>测试译名</Beta.label><Alpha.label>不应匹配 ThingDef</Alpha.label></LanguageData>");
                string root = ws.ModDir(pkg);

                ModScanResult result = ModUnitScanner.Scan(root, pkg);

                Assert.Equal(0, result.KeyedCount);
                Assert.Equal(3, result.DefCount); // Alpha.label, Alpha.description, Beta.description（Beta.label 被目标语言覆盖）
                Assert.Equal(1, result.NativeTargetSkipped);
                Assert.DoesNotContain(result.Units, u => u.Key == "Beta.label");
                Assert.Contains(result.Units, u => u.Key == "Alpha.label");
                Assert.Contains(result.Units, u => u.Key == "Alpha.description");
                Assert.Contains(result.Units, u => u.Key == "Beta.description");
                Assert.All(result.Units, u => Assert.Equal("Defs/A.xml", u.SourceFile));

                // Defs 内顺序：label 先于 description。
                Assert.Equal(new[] { "Alpha.label", "Alpha.description", "Beta.description" }, result.Units.Select(u => u.Key).ToArray());
            }
        }

        [Fact]
        public void Scan_MissingRootOrEmptyPackageId_IsSafe()
        {
            using (var ws = new TestWorkspace("ctx-scan"))
            {
                ModScanResult nullRoot = ModUnitScanner.Scan(null, "pkg");
                Assert.Empty(nullRoot.Units);
                Assert.NotEmpty(nullRoot.Warnings);

                ModScanResult missingRoot = ModUnitScanner.Scan(Path.Combine(ws.Root, "nope"), "pkg");
                Assert.Empty(missingRoot.Units);
                Assert.NotEmpty(missingRoot.Warnings);

                const string pkg = "test.scan.nopkg";
                ws.WriteModFile(pkg, "Languages/English/Keyed/K.xml", "<LanguageData><Greeting>Hello world</Greeting></LanguageData>");
                string root = ws.ModDir(pkg);
                ModScanResult noPkg = ModUnitScanner.Scan(root, null);
                Assert.Single(noPkg.Units);
                Assert.StartsWith("unknown.", noPkg.Units[0].ModPackageId);
                Assert.Contains(noPkg.Warnings, w => w.Contains("packageId"));
                Assert.Equal(RcleIds.UnitId(noPkg.Units[0].ModPackageId, "Keyed", "Languages/English/Keyed/K.xml", "", "", "Greeting", 0), noPkg.Units[0].Id);
            }
        }
    }
}
