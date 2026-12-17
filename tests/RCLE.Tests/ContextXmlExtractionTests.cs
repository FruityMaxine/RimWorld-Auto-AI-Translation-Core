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
using Xunit;

namespace Rcle.Tests
{
    public class ContextXmlExtractionTests
    {
        private const string NeuralStackXml =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<Defs>\n" +
            "  <ThingDef Name=\"BaseNeuralStorage\" Abstract=\"True\">\n" +
            "    <label>neural storage base label</label>\n" +
            "    <description>Base neural storage description.</description>\n" +
            "  </ThingDef>\n" +
            "  <ThingDef ParentName=\"BaseNeuralStorage\">\n" +
            "    <defName>NeuralStack</defName>\n" +
            "    <label>Neural Stack</label>\n" +
            "    <description>An advanced neural storage system.</description>\n" +
            "    <descriptionShort>Stores neural data.</descriptionShort>\n" +
            "    <texPath>Things/Building/NeuralStack</texPath>\n" +
            "    <graphicData>\n" +
            "      <texPath>Things/Building/NeuralStack</texPath>\n" +
            "      <graphicClass>Graphic_Single</graphicClass>\n" +
            "    </graphicData>\n" +
            "    <thingClass>Building</thingClass>\n" +
            "    <class>Some.Worker</class>\n" +
            "    <worker>SomeWorker</worker>\n" +
            "    <thingDef>Steel</thingDef>\n" +
            "    <recipeDef>MakeNeuralStack</recipeDef>\n" +
            "    <researchProjectDef>NeuralResearch</researchProjectDef>\n" +
            "    <tags><li>Medieval</li><li>Neural</li></tags>\n" +
            "    <soundAmbience>Amb_Neural</soundAmbience>\n" +
            "    <soundInteract>Interact_Neural</soundInteract>\n" +
            "    <verbs>\n" +
            "      <li>\n" +
            "        <label>Charge stack</label>\n" +
            "        <description>Charges the stack.</description>\n" +
            "      </li>\n" +
            "      <li>\n" +
            "        <label>Discharge stack</label>\n" +
            "      </li>\n" +
            "    </verbs>\n" +
            "    <costList><Steel>50</Steel><Plasteel>25</Plasteel></costList>\n" +
            "    <fuel>100</fuel>\n" +
            "    <someId>internal_identifier</someId>\n" +
            "    <pathValue>UI/Icons/Neural</pathValue>\n" +
            "    <properNoun>NeuralStack</properNoun>\n" +
            "    <numericValue>12345</numericValue>\n" +
            "    <shortText>x</shortText>\n" +
            "    <symbols>++--</symbols>\n" +
            "    <ruleString>r_neuralStack-&gt;[name1]</ruleString>\n" +
            "    <CDATAField><![CDATA[CDATA text here]]></CDATAField>\n" +
            "    <commentField>Hello <!-- comment --> world</commentField>\n" +
            "    <mixed>Hello <em>world</em> mixed</mixed>\n" +
            "    <emptyField>   </emptyField>\n" +
            "    <inherit>Not a real parent</inherit>\n" +
            "  </ThingDef>\n" +
            "</Defs>";

        [Fact]
        public void ExtractFile_NeuralStack_ExtractsLeaves_WithNeighbours_AndParentContext()
        {
            using (var ws = new TestWorkspace("ctx-xml"))
            {
                string path = ws.WriteModFile("test.xml", "Defs/Things.xml", NeuralStackXml);

                List<DefTextCandidate> candidates = DefXmlContextExtractor.ExtractFile(path, "Defs/Things.xml");

                // 9 个可翻译纯文本叶子：label / description / descriptionShort / ruleString /
                // CDATAField / commentField + verbs 下 3 个。
                // properNoun（单 token 值 NeuralStack）与 mixed.em（单 token 值 world）属于未知字段的
                // 单个标识符，按 2026-12-17 的 Defs 防误译规则不再提取；见下面单独的过滤用例。
                Assert.Equal(9, candidates.Count);
                string[] expectedPaths =
                {
                    "label", "description", "descriptionShort", "ruleString", "CDATAField", "commentField",
                    "verbs.0.label", "verbs.0.description", "verbs.1.label"
                };
                Assert.Equal(expectedPaths.OrderBy(p => p, StringComparer.Ordinal).ToArray(),
                    candidates.Select(c => c.FieldPath).OrderBy(p => p, StringComparer.Ordinal).ToArray());

                Assert.All(candidates, c =>
                {
                    Assert.Equal("ThingDef", c.DefType);
                    Assert.Equal("NeuralStack", c.DefName);
                    Assert.Equal("BaseNeuralStorage", c.ParentDef);
                    Assert.Equal("Defs/Things.xml", c.SourceFile);
                    Assert.Equal(0, c.OccurrenceIndex);
                    Assert.False(string.IsNullOrEmpty(c.Field));
                    Assert.False(string.IsNullOrEmpty(c.Text));
                    Assert.NotNull(c.NeighbourFields);
                    Assert.True(c.NeighbourFields.Count <= DefXmlContextExtractor.MaxNeighbourFields);
                    Assert.All(c.NeighbourFields.Values, v => Assert.True(v.Length <= DefXmlContextExtractor.MaxNeighbourValueChars));
                    Assert.False(string.IsNullOrEmpty(c.SurroundingContext));
                    Assert.True(c.SurroundingContext.Length <= DefXmlContextExtractor.MaxSurroundingContextChars);
                    Assert.Contains("parent BaseNeuralStorage: label=neural storage base label, description=Base neural storage description.", c.SurroundingContext);
                    Assert.Contains("ThingDef NeuralStack", c.SurroundingContext);
                });

                DefTextCandidate label = candidates.Single(c => c.FieldPath == "label");
                Assert.Equal("label", label.Field);
                Assert.Equal("Neural Stack", label.Text);
                Assert.False(label.NeighbourFields.ContainsKey("label")); // 不包含候选自身
                Assert.Equal("An advanced neural storage system.", label.NeighbourFields["description"]);
                Assert.Equal("Stores neural data.", label.NeighbourFields["descriptionShort"]);
                Assert.Equal(6, label.NeighbourFields.Count);
                Assert.Contains("label=Neural Stack", label.SurroundingContext);
                Assert.Contains("description=An advanced neural storage system.", label.SurroundingContext);
                // 关键字段优先：description 在其它普通字段之前出现。
                Assert.True(label.SurroundingContext.IndexOf("description=", StringComparison.Ordinal)
                    < label.SurroundingContext.IndexOf("properNoun=", StringComparison.Ordinal));

                DefTextCandidate description = candidates.Single(c => c.FieldPath == "description");
                Assert.Equal("description", description.Field);
                Assert.Equal("An advanced neural storage system.", description.Text);
                Assert.False(description.NeighbourFields.ContainsKey("description"));
                Assert.Equal("Neural Stack", description.NeighbourFields["label"]);
                Assert.Contains("label=Neural Stack", description.SurroundingContext);

                DefTextCandidate verbLabel = candidates.Single(c => c.FieldPath == "verbs.0.label");
                Assert.Equal("label", verbLabel.Field);
                Assert.Equal("Charge stack", verbLabel.Text);
                Assert.Equal("Neural Stack", verbLabel.NeighbourFields["label"]);
                Assert.Equal("An advanced neural storage system.", verbLabel.NeighbourFields["description"]);
                Assert.Contains("verbs.0", string.Join("|", candidates.Select(c => c.FieldPath)));
                Assert.DoesNotContain(candidates, c => c.FieldPath == "verbs.0");
                Assert.DoesNotContain(candidates, c => c.FieldPath == "verbs");

                DefTextCandidate secondVerb = candidates.Single(c => c.FieldPath == "verbs.1.label");
                Assert.Equal("Discharge stack", secondVerb.Text);
                DefTextCandidate verbDescription = candidates.Single(c => c.FieldPath == "verbs.0.description");
                Assert.Equal("Charges the stack.", verbDescription.Text);

                // mixed content 不整体进入；其 em 子叶是单个 token（"world"），不再作为未知字段候选；
                // 注释与 CDATA 仍正常处理。
                Assert.DoesNotContain(candidates, c => c.FieldPath == "mixed");
                Assert.DoesNotContain(candidates, c => c.FieldPath == "mixed.em");
                Assert.DoesNotContain(candidates, c => c.FieldPath == "properNoun");
                Assert.Equal("CDATA text here", candidates.Single(c => c.FieldPath == "CDATAField").Text);
                Assert.Equal("Hello  world", candidates.Single(c => c.FieldPath == "commentField").Text);
                Assert.Equal("r_neuralStack->[name1]", candidates.Single(c => c.FieldPath == "ruleString").Text);

                // 黑名单/内部字段/值过滤：defName 自身绝不进入，黑名单字段、路径、内部 ID、数字、过短文本都被跳过。
                string[] forbiddenPaths =
                {
                    "defName", "texPath", "graphicData", "graphicData.texPath", "graphicData.graphicClass",
                    "thingClass", "class", "worker", "thingDef", "recipeDef", "researchProjectDef",
                    "tags.0", "tags.1", "soundAmbience", "soundInteract", "costList.Steel", "costList.Plasteel",
                    "fuel", "someId", "pathValue", "numericValue", "shortText", "symbols", "emptyField", "inherit"
                };
                foreach (string forbidden in forbiddenPaths)
                {
                    string f = forbidden;
                    Assert.DoesNotContain(candidates, c => c.FieldPath == f);
                }
                Assert.DoesNotContain("defName", candidates.Select(c => c.Field));
                Assert.DoesNotContain(candidates, c => c.Text == "Steel" || c.Text == "Some.Worker" || c.Text == "SomeWorker");
                Assert.DoesNotContain(candidates, c => c.Text == "Medieval" || c.Text == "Neural" || c.Text == "internal_identifier");
                Assert.DoesNotContain(candidates, c => c.Text == "50" || c.Text == "25" || c.Text == "100" || c.Text == "12345");
            }
        }

        [Fact]
        public void ExtractFile_TechnicalDefFields_AreExcluded_DisplayFieldsStay()
        {
            using (var ws = new TestWorkspace("ctx-xml-guard"))
            {
                const string xml =
                    "<Defs>" +
                    "<ThingDef><defName>RelicCrate</defName>" +
                    "<label>Relic Crate</label>" +
                    "<description>A sealed relic crate.</description>" +
                    "<thingDefs><li>Skull</li><li>Heart</li></thingDefs>" +
                    "<disallowedThingDefs><li>Silver</li></disallowedThingDefs>" +
                    "<qualityGenerator>Excellent</qualityGenerator>" +
                    "<styleTags><li>BeardPunk</li><li>Long beard</li></styleTags>" +
                    "<styleGender>Male</styleGender>" +
                    "<height>Middle</height><depth>Inside</depth>" +
                    "<groups><li>Arms</li></groups><capacities><li>Blunt</li></capacities>" +
                    "<stackBehaviour>Circle</stackBehaviour><altitudeLayer>Item</altitudeLayer>" +
                    "<showBaseGraphic>true</showBaseGraphic>" +
                    "<debugLabel>Debug</debugLabel><context>Map</context>" +
                    "<itemGraphics><columns><c0><rows><r0><stackBehaviour>Circle</stackBehaviour></r0></rows></c0></columns></itemGraphics>" +
                    "<verbs><li><label>Strike</label><description>Hit it.</description></li></verbs>" +
                    "<flavorText>A custom phrase with spaces</flavorText>" +
                    "<customOneWord>Relic</customOneWord>" +
                    "</ThingDef>" +
                    "<ThingSetMakerDef><defName>Loot</defName><thingDefs><li>Skull</li></thingDefs><qualityGenerator>Excellent</qualityGenerator></ThingSetMakerDef>" +
                    "<AdaptiveStorage.GraphicsDef><defName>Graph</defName><graphics><graphicDatas><li><altitudeLayer>Item</altitudeLayer><stackBehaviour>Circle</stackBehaviour></li></graphicDatas></graphics></AdaptiveStorage.GraphicsDef>" +
                    "</Defs>";
                string path = ws.WriteModFile("test.xml", "Defs/Technical.xml", xml);

                List<DefTextCandidate> candidates = DefXmlContextExtractor.ExtractFile(path, "Defs/Technical.xml");

                Assert.Equal(new[]
                {
                    "description", "flavorText", "label", "verbs.0.description", "verbs.0.label"
                }, candidates.Select(c => c.FieldPath).OrderBy(p => p, StringComparer.Ordinal).ToArray());

                Assert.True(DefXmlContextExtractor.IsAllowedDefTextField("label", "Skull"));
                Assert.True(DefXmlContextExtractor.IsAllowedDefTextField("inspectString", "x"));
                Assert.True(DefXmlContextExtractor.IsAllowedDefTextField("altLabel", "Alternate"));
                Assert.True(DefXmlContextExtractor.IsAllowedDefTextField("customText", "Any custom text"));
                Assert.False(DefXmlContextExtractor.IsAllowedDefTextField("qualityGenerator", "Excellent"));
                Assert.False(DefXmlContextExtractor.IsAllowedDefTextField("thingDefs", "Skull"));
                Assert.False(DefXmlContextExtractor.IsAllowedDefTextField("styleTags", "BeardPunk"));
                Assert.False(DefXmlContextExtractor.IsAllowedDefTextField("styleTags", "Long beard"));
                Assert.False(DefXmlContextExtractor.IsAllowedDefTextField("height", "Middle"));
                Assert.False(DefXmlContextExtractor.IsAllowedDefTextField("depth", "A long technical description without display meaning"));
                Assert.False(DefXmlContextExtractor.IsAllowedDefTextField("showBaseGraphic", "true"));
                Assert.False(DefXmlContextExtractor.IsAllowedDefTextField("debugLabel", "Debug"));
                Assert.False(DefXmlContextExtractor.IsAllowedDefTextField("context", "Map"));
                Assert.False(DefXmlContextExtractor.IsAllowedDefTextField("stackBehaviour", "Circle"));
                Assert.False(DefXmlContextExtractor.IsAllowedDefTextField("label", "true")); // boolean literal guard
                Assert.False(DefXmlContextExtractor.IsAllowedDefTextField("commandLabelKey", "SomeKey"));
                Assert.False(DefXmlContextExtractor.IsAllowedDefTextField("customResourceString", "RawMushrooms"));
            }
        }

        [Fact]
        public void ExtractFile_BaseDefWithDefName_YieldsOwnCandidates_AndChildResolvesParent()
        {
            using (var ws = new TestWorkspace("ctx-xml"))
            {
                const string xml =
                    "<Defs>" +
                    "<ThingDef Name=\"BaseStorage\" Abstract=\"True\">" +
                    "<defName>BaseStorageDef</defName><label>Base Storage</label>" +
                    "<description>Base storage description.</description></ThingDef>" +
                    "<ThingDef ParentName=\"BaseStorageDef\"><defName>ChildStorage</defName>" +
                    "<label>Child Storage</label><description>Child storage description.</description></ThingDef>" +
                    "</Defs>";
                string path = ws.WriteModFile("test.xml", "Defs/Parent.xml", xml);

                List<DefTextCandidate> candidates = DefXmlContextExtractor.ExtractFile(path, "Defs\\Parent.xml");

                Assert.Equal(4, candidates.Count);
                Assert.All(candidates, c => Assert.Equal("Defs/Parent.xml", c.SourceFile));

                DefTextCandidate baseLabel = candidates.Single(c => c.DefName == "BaseStorageDef" && c.FieldPath == "label");
                Assert.Equal("Base Storage", baseLabel.Text);
                Assert.Equal("", baseLabel.ParentDef);
                Assert.DoesNotContain("parent ", baseLabel.SurroundingContext);
                Assert.Equal("Base storage description.", baseLabel.NeighbourFields["description"]);
                Assert.Contains(candidates, c => c.DefName == "BaseStorageDef" && c.FieldPath == "description");

                DefTextCandidate childLabel = candidates.Single(c => c.DefName == "ChildStorage" && c.FieldPath == "label");
                Assert.Equal("BaseStorageDef", childLabel.ParentDef);
                Assert.Contains("parent BaseStorageDef: label=Base Storage, description=Base storage description.", childLabel.SurroundingContext);
                Assert.Equal("Child storage description.", childLabel.NeighbourFields["description"]);
                Assert.True(childLabel.SurroundingContext.Length <= 600);
            }
        }

        [Fact]
        public void ExtractAll_ResolvesParentAcrossFiles_ExtractFileOnlyWithinSameFile()
        {
            using (var ws = new TestWorkspace("ctx-xml"))
            {
                const string pkg = "test.xml";
                string root = ws.ModDir(pkg);
                string basePath = ws.WriteModFile(pkg, "1.7/Defs/Base.xml",
                    "<Defs><ThingDef Name=\"BaseEnergy\" Abstract=\"True\"><label>Base Energy</label>" +
                    "<description>Base energy description.</description></ThingDef></Defs>");
                string childPath = ws.WriteModFile(pkg, "Defs/Child.xml",
                    "<Defs><ThingDef ParentName=\"BaseEnergy\"><defName>EnergyCell</defName>" +
                    "<label>Energy Cell</label><description>Stores energy.</description></ThingDef></Defs>");

                // ExtractFile 单文件内找不到父定义：不报错，ParentDef 仍保留引用，但没有 parent 摘要。
                List<DefTextCandidate> alone = DefXmlContextExtractor.ExtractFile(childPath, "Defs/Child.xml");
                Assert.Equal(2, alone.Count);
                Assert.All(alone, c =>
                {
                    Assert.Equal("BaseEnergy", c.ParentDef);
                    Assert.DoesNotContain("parent BaseEnergy", c.SurroundingContext);
                });

                // ExtractAll：父文件排在子文件之后也能解析；相对路径基于 modRootDir。
                List<DefTextCandidate> all = DefXmlContextExtractor.ExtractAll(new[] { childPath, basePath }, root, pkg);
                Assert.Equal(2, all.Count);
                Assert.All(all, c =>
                {
                    Assert.Equal("Defs/Child.xml", c.SourceFile);
                    Assert.Equal("BaseEnergy", c.ParentDef);
                    Assert.Contains("parent BaseEnergy: label=Base Energy, description=Base energy description.", c.SurroundingContext);
                    Assert.True(c.SurroundingContext.Length <= 600);
                });
                DefTextCandidate label = all.Single(c => c.FieldPath == "label");
                Assert.Equal("Energy Cell", label.Text);
                Assert.Equal("Stores energy.", label.NeighbourFields["description"]);
            }
        }

        [Fact]
        public void ExtractFile_ParentCycle_TerminatesAndKeepsSingleParentSnippet()
        {
            using (var ws = new TestWorkspace("ctx-xml"))
            {
                const string xml =
                    "<Defs>" +
                    "<ThingDef Name=\"BaseA\" ParentName=\"BaseB\"><defName>ThingA</defName>" +
                    "<label>Label A</label><description>Description A.</description></ThingDef>" +
                    "<ThingDef Name=\"BaseB\" ParentName=\"BaseA\"><defName>ThingB</defName>" +
                    "<label>Label B</label><description>Description B.</description></ThingDef>" +
                    "</Defs>";
                string path = ws.WriteModFile("test.xml", "Defs/Cycle.xml", xml);

                List<DefTextCandidate> candidates = DefXmlContextExtractor.ExtractFile(path, "Defs/Cycle.xml");

                Assert.Equal(4, candidates.Count);
                DefTextCandidate aLabel = candidates.Single(c => c.DefName == "ThingA" && c.FieldPath == "label");
                Assert.Contains("parent BaseB: label=Label B, description=Description B.", aLabel.SurroundingContext);
                Assert.DoesNotContain("parent BaseA: label=Label A", aLabel.SurroundingContext);
                Assert.Equal(1, CountOccurrences(aLabel.SurroundingContext, "parent "));
                Assert.True(aLabel.SurroundingContext.Length <= 600);

                DefTextCandidate bLabel = candidates.Single(c => c.DefName == "ThingB" && c.FieldPath == "label");
                Assert.Contains("parent BaseA: label=Label A, description=Description A.", bLabel.SurroundingContext);
                Assert.DoesNotContain("parent BaseB: label=Label B", bLabel.SurroundingContext);
                Assert.Equal(1, CountOccurrences(bLabel.SurroundingContext, "parent "));
            }
        }

        [Fact]
        public void ExtractFile_LongParentChain_IsBounded()
        {
            using (var ws = new TestWorkspace("ctx-xml"))
            {
                var sb = new StringBuilder();
                sb.Append("<Defs>");
                sb.Append("<ThingDef Name=\"Chain0\" Abstract=\"True\"><label>L0</label><description>D0.</description></ThingDef>");
                for (int i = 1; i <= 10; i++)
                {
                    sb.Append("<ThingDef Name=\"Chain").Append(i).Append("\" ParentName=\"Chain").Append(i - 1)
                        .Append("\" Abstract=\"True\"><label>L").Append(i).Append("</label><description>D").Append(i).Append(".</description></ThingDef>");
                }
                sb.Append("<ThingDef ParentName=\"Chain10\"><defName>ChainLeaf</defName><label>Chain Leaf</label>" +
                          "<description>Leaf description.</description></ThingDef>");
                sb.Append("</Defs>");
                string path = ws.WriteModFile("test.xml", "Defs/Chain.xml", sb.ToString());

                List<DefTextCandidate> candidates = DefXmlContextExtractor.ExtractFile(path, "Defs/Chain.xml");

                Assert.Equal(2, candidates.Count);
                DefTextCandidate leaf = candidates.Single(c => c.FieldPath == "label");
                Assert.Equal("Chain10", leaf.ParentDef);
                Assert.Contains("parent Chain10: label=L10, description=D10.", leaf.SurroundingContext);
                Assert.DoesNotContain("parent Chain0:", leaf.SurroundingContext);
                int parents = CountOccurrences(leaf.SurroundingContext, "parent ");
                Assert.True(parents >= 1 && parents <= DefXmlContextExtractor.MaxParentDepth);
                Assert.True(leaf.SurroundingContext.Length <= 600);
            }
        }

        [Fact]
        public void ExtractFile_LongNeighbourValues_AreTruncated_ContextAtMost600()
        {
            using (var ws = new TestWorkspace("ctx-xml"))
            {
                string longDesc = new string('D', 500) + " description";
                string longLabel = new string('L', 400) + " label";
                string xml =
                    "<Defs><ThingDef><defName>LongDef</defName>" +
                    "<label>" + longLabel + "</label>" +
                    "<description>" + longDesc + "</description>" +
                    "<descriptionShort>" + new string('S', 400) + "</descriptionShort>" +
                    "<extraOne>" + new string('E', 400) + " extra one</extraOne>" +
                    "<extraTwo>" + new string('F', 400) + " extra two</extraTwo>" +
                    "<extraThree>" + new string('G', 400) + " extra three</extraThree>" +
                    "<extraFour>" + new string('H', 400) + " extra four</extraFour>" +
                    "<extraFive>" + new string('I', 400) + " extra five</extraFive>" +
                    "<verbs><li><label>Short Verb</label></li></verbs>" +
                    "</ThingDef></Defs>";
                string path = ws.WriteModFile("test.xml", "Defs/Long.xml", xml);

                List<DefTextCandidate> candidates = DefXmlContextExtractor.ExtractFile(path, "Defs/Long.xml");

                Assert.Equal(9, candidates.Count); // label, description, descriptionShort, extraOne..Five（5 个）, verbs.0.label
                Assert.All(candidates, c =>
                {
                    Assert.True(c.NeighbourFields.Count <= DefXmlContextExtractor.MaxNeighbourFields);
                    Assert.All(c.NeighbourFields.Values, v => Assert.True(v.Length <= DefXmlContextExtractor.MaxNeighbourValueChars));
                    Assert.True(c.SurroundingContext.Length <= DefXmlContextExtractor.MaxSurroundingContextChars);
                });
                DefTextCandidate label = candidates.Single(c => c.FieldPath == "label");
                Assert.Equal(DefXmlContextExtractor.MaxNeighbourValueChars, label.NeighbourFields["description"].Length);
                Assert.StartsWith(new string('D', 100), label.NeighbourFields["description"]);
                Assert.Equal(7, label.NeighbourFields.Count); // 8 个顶层字段去掉候选自身 label
                Assert.DoesNotContain("label", label.NeighbourFields.Keys);
            }
        }

        [Fact]
        public void ExtractFile_DuplicateFieldPathIncrementsOccurrenceIndex()
        {
            using (var ws = new TestWorkspace("ctx-xml"))
            {
                const string xml =
                    "<Defs><ThingDef><defName>DupDef</defName>" +
                    "<label>Same label first</label><label>Same label second</label>" +
                    "<description>Desc.</description></ThingDef></Defs>";
                string path = ws.WriteModFile("test.xml", "Defs/Dup.xml", xml);

                List<DefTextCandidate> candidates = DefXmlContextExtractor.ExtractFile(path, "Defs/Dup.xml");

                Assert.Equal(3, candidates.Count);
                List<DefTextCandidate> labels = candidates.Where(c => c.FieldPath == "label").ToList();
                Assert.Equal(2, labels.Count);
                Assert.Equal(new[] { 0, 1 }, labels.Select(c => c.OccurrenceIndex).ToArray());
                Assert.Equal("Same label first", labels[0].Text);
                Assert.Equal("Same label second", labels[1].Text);
                Assert.Equal("DupDef", labels[0].DefName);
                Assert.Equal("DupDef", labels[1].DefName);
                DefTextCandidate description = candidates.Single(c => c.FieldPath == "description");
                Assert.Equal(0, description.OccurrenceIndex);
            }
        }

        [Fact]
        public void ExtractFile_ParentFromChildElement_AndInheritElement_AndUnresolvedParent()
        {
            using (var ws = new TestWorkspace("ctx-xml"))
            {
                const string xml =
                    "<Defs>" +
                    "<ThingDef Name=\"ViaChild\"><label>Via Child Base</label>" +
                    "<description>Child element parent description.</description></ThingDef>" +
                    "<ThingDef><defName>ChildOne</defName><parentName>ViaChild</parentName><label>Child One</label></ThingDef>" +
                    "<ThingDef Name=\"ViaInherit\"><label>Via Inherit Base</label></ThingDef>" +
                    "<ThingDef><defName>ChildTwo</defName><inherit>ViaInherit</inherit><label>Child Two</label></ThingDef>" +
                    "<ThingDef ParentName=\"MissingBase\"><defName>Orphan</defName><label>Orphan Label</label></ThingDef>" +
                    "<ThingDef><defName>NoParent</defName><label>No Parent Label</label></ThingDef>" +
                    "</Defs>";
                string path = ws.WriteModFile("test.xml", "Defs/ParentRefs.xml", xml);

                List<DefTextCandidate> candidates = DefXmlContextExtractor.ExtractFile(path, "Defs/ParentRefs.xml");

                DefTextCandidate childOne = candidates.Single(c => c.DefName == "ChildOne");
                Assert.Equal("ViaChild", childOne.ParentDef);
                Assert.Contains("parent ViaChild: label=Via Child Base, description=Child element parent description.", childOne.SurroundingContext);

                DefTextCandidate childTwo = candidates.Single(c => c.DefName == "ChildTwo");
                Assert.Equal("ViaInherit", childTwo.ParentDef);
                Assert.Contains("parent ViaInherit: label=Via Inherit Base", childTwo.SurroundingContext);
                Assert.DoesNotContain("description=", childTwo.SurroundingContext);

                DefTextCandidate orphan = candidates.Single(c => c.DefName == "Orphan");
                Assert.Equal("MissingBase", orphan.ParentDef);
                Assert.DoesNotContain("parent ", orphan.SurroundingContext);
                Assert.Equal("ThingDef Orphan | label=Orphan Label", orphan.SurroundingContext);
                Assert.False(orphan.NeighbourFields.ContainsKey("label")); // NeighbourFields 不包含候选自身

                DefTextCandidate noParent = candidates.Single(c => c.DefName == "NoParent");
                Assert.Equal("", noParent.ParentDef);
                Assert.Equal("ThingDef NoParent | label=No Parent Label", noParent.SurroundingContext);
            }
        }

        [Fact]
        public void ExtractFile_SkipsDefWithoutDefName_AndAcceptsLowercaseRoot()
        {
            using (var ws = new TestWorkspace("ctx-xml"))
            {
                const string xml =
                    "<defs><ThingDef><label>Orphan label without defName</label></ThingDef>" +
                    "<ThingDef><defName>OkDef</defName><label>Ok label</label></ThingDef></defs>";
                string path = ws.WriteModFile("test.xml", "Defs/Lower.xml", xml);

                List<DefTextCandidate> candidates = DefXmlContextExtractor.ExtractFile(path);

                Assert.Single(candidates);
                Assert.Equal("OkDef", candidates[0].DefName);
                Assert.Equal("Ok label", candidates[0].Text);
                Assert.Equal("Lower.xml", candidates[0].SourceFile); // relativePath 缺省为文件名
            }
        }

        [Fact]
        public void ExtractFile_BadInputs_ReturnEmpty_WithoutThrowing()
        {
            using (var ws = new TestWorkspace("ctx-xml"))
            {
                string missing = Path.Combine(ws.Root, "nope.xml");
                string invalid = ws.WriteModFile("test.xml", "Defs/Invalid.xml", "<Defs><ThingDef><defName>X</defName>");
                string wrongRoot = ws.WriteModFile("test.xml", "Defs/WrongRoot.xml",
                    "<NotDefs><ThingDef><defName>X</defName><label>X label</label></ThingDef></NotDefs>");

                Assert.Empty(DefXmlContextExtractor.ExtractFile(missing, "missing.xml"));
                Assert.Empty(DefXmlContextExtractor.ExtractFile(invalid, "Defs/Invalid.xml"));
                Assert.Empty(DefXmlContextExtractor.ExtractFile(wrongRoot, "Defs/WrongRoot.xml"));
                Assert.Empty(DefXmlContextExtractor.ExtractFile((string)null));
                Assert.Empty(DefXmlContextExtractor.ExtractAll(null, ws.Root, "pkg"));
                Assert.Empty(DefXmlContextExtractor.ExtractAll(new[] { missing, invalid }, ws.Root, "pkg"));
            }
        }

        [Fact]
        public void TextAndFieldFilters_AreDeterministic()
        {
            Assert.True(DefXmlContextExtractor.IsTranslatableText("Neural Stack"));
            Assert.True(DefXmlContextExtractor.IsTranslatableText("  Knight  "));
            Assert.True(DefXmlContextExtractor.IsTranslatableText("r_neuralStack->[name1]"));
            Assert.True(DefXmlContextExtractor.IsTranslatableText("500% damage bonus"));
            Assert.True(DefXmlContextExtractor.IsTranslatableText("NeuralStack"));

            Assert.False(DefXmlContextExtractor.IsTranslatableText(null));
            Assert.False(DefXmlContextExtractor.IsTranslatableText("   "));
            Assert.False(DefXmlContextExtractor.IsTranslatableText("x"));
            Assert.False(DefXmlContextExtractor.IsTranslatableText("12345"));
            Assert.False(DefXmlContextExtractor.IsTranslatableText("++--"));
            Assert.False(DefXmlContextExtractor.IsTranslatableText("1.7"));
            Assert.False(DefXmlContextExtractor.IsTranslatableText("UI/Icons/Neural"));
            Assert.False(DefXmlContextExtractor.IsTranslatableText("Things\\Steel"));
            Assert.False(DefXmlContextExtractor.IsTranslatableText("some_internal_id"));
            Assert.False(DefXmlContextExtractor.IsTranslatableText("Neural.Stack"));
            Assert.False(DefXmlContextExtractor.IsTranslatableText("file.png"));
            Assert.False(DefXmlContextExtractor.IsTranslatableText("ns:thing"));

            Assert.True(DefXmlContextExtractor.IsBlacklistedField("texPath"));
            Assert.True(DefXmlContextExtractor.IsBlacklistedField("graphicPath"));
            Assert.True(DefXmlContextExtractor.IsBlacklistedField("thingDef"));
            Assert.True(DefXmlContextExtractor.IsBlacklistedField("recipeDef"));
            Assert.True(DefXmlContextExtractor.IsBlacklistedField("researchProjectDef"));
            Assert.True(DefXmlContextExtractor.IsBlacklistedField("defName"));
            Assert.True(DefXmlContextExtractor.IsBlacklistedField("graphicData"));
            Assert.True(DefXmlContextExtractor.IsBlacklistedField("soundAmbience"));
            Assert.True(DefXmlContextExtractor.IsBlacklistedField("soundSomethingCustom"));
            Assert.True(DefXmlContextExtractor.IsBlacklistedField("someDef"));
            Assert.True(DefXmlContextExtractor.IsBlacklistedField("workerClass"));
            Assert.False(DefXmlContextExtractor.IsBlacklistedField("label"));
            Assert.False(DefXmlContextExtractor.IsBlacklistedField("labelShort"));
            Assert.False(DefXmlContextExtractor.IsBlacklistedField("description"));
            Assert.False(DefXmlContextExtractor.IsBlacklistedField("descriptionShort"));
            Assert.False(DefXmlContextExtractor.IsBlacklistedField("jobString"));
            Assert.False(DefXmlContextExtractor.IsBlacklistedField("rulesStrings"));
            Assert.False(DefXmlContextExtractor.IsBlacklistedField("inspectString"));
        }

        private static int CountOccurrences(string text, string needle)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(needle)) return 0;
            int count = 0;
            int index = 0;
            while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += needle.Length;
            }
            return count;
        }
    }
}
