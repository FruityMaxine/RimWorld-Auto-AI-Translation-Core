// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.
// Community translation-patch reuse: external target-language Keyed / DefInjected files.

using System.Collections.Generic;
using System.IO;
using System.Text;
using Rcle.Core.Import;
using Rcle.Core.Models;
using Rcle.Core.Storage;
using Rcle.Core.Util;
using Xunit;

namespace Rcle.Tests
{
    public class CommunityTranslationTests
    {
        private static TranslationUnit DefUnit(string packageId, string defName, string field, string text)
        {
            var u = new TranslationUnit
            {
                Id = RcleIds.UnitId(packageId, TranslationKinds.Defs, "Defs/Things.xml", "ThingDef", defName, field, 0),
                ModPackageId = packageId,
                SourceKind = TranslationKinds.Defs,
                DefType = "ThingDef",
                DefName = defName,
                Field = field,
                FieldPath = field,
                Key = defName + "." + field,
                SourceFile = "Defs/Things.xml",
                SourceText = text,
                SourceHash = RcleHashing.Sha256Hex(text)
            };
            return u;
        }

        [Fact]
        public void Index_ReadsTargetLanguageKeyedAndDefInjected_AndWildcardFiles()
        {
            using (var ws = new TestWorkspace())
            {
                string patchA = Path.Combine(ws.Root, "patchA", "Languages", "ChineseSimplified");
                ws.WriteFile("patchA/Languages/ChineseSimplified/Keyed/Patch.xml",
                    "<LanguageData><Hello>你好</Hello><Bye>再见</Bye></LanguageData>");
                ws.WriteFile("patchA/Languages/ChineseSimplified/DefInjected/ThingDef/Patch.xml",
                    "<LanguageData><NeuralStack.label>神经堆栈</NeuralStack.label><NeuralStack.description>神经存储系统。</NeuralStack.description></LanguageData>");
                ws.WriteFile("patchB/Languages/ChineseSimplified/DefInjected/Wild.xml",
                    "<LanguageData><Other.label>另一个标签</Other.label></LanguageData>");
                ws.WriteFile("patchB/Languages/ChineseSimplified/Keyed/IgnoredInEnglish.xml", "not used here"); // root invalid -> skipped safely

                var index = new RcleExternalTranslationIndex();
                Assert.True(index.AddLanguageDirectory(patchA, "Patch A") >= 4);
                Assert.Equal(2, index.KeyedKeys);
                Assert.Equal(2, index.DefInjectedKeys);
                Assert.False(index.AddLanguageDirectory(Path.Combine(ws.Root, "missing"), "none") > 0);
                index.AddLanguageDirectory(Path.Combine(ws.Root, "patchB", "Languages", "ChineseSimplified"), "Patch B");

                string pkg = "rcle.community.target";
                var hello = ws.MakeUnit(pkg, "Hello", "Hello");
                var neuralLabel = DefUnit(pkg, "NeuralStack", "label", "Neural Stack");
                var other = DefUnit(pkg, "Other", "label", "Other thing");
                ExternalTranslationMatch match;
                Assert.True(index.TryLookup(hello, out match));
                Assert.Equal("你好", match.Translation);
                Assert.Equal("Patch A", match.SourceLabel);
                Assert.True(index.TryLookup(neuralLabel, out match));
                Assert.Equal("神经堆栈", match.Translation);
                Assert.True(index.TryLookup(other, out match));
                Assert.Equal("另一个标签", match.Translation);
                Assert.Equal("Patch B", match.SourceLabel);
                Assert.False(index.TryLookup(ws.MakeUnit(pkg, "Unknown", "Unknown"), out match));
            }
        }

        [Fact]
        public void ImportIntoStore_ReplacesAi_ProtectsManual_SkipsInvalidOrUntranslated()
        {
            using (var ws = new TestWorkspace())
            {
                string pkg = "rcle.community.target";
                ws.WriteFile("patchA/Languages/ChineseSimplified/Keyed/Patch.xml",
                    "<LanguageData><Hello>你好</Hello><Warn>殖民者</Warn></LanguageData>");
                ws.WriteFile("patchA/Languages/ChineseSimplified/DefInjected/ThingDef/Patch.xml",
                    "<LanguageData><NeuralStack.label>神经堆栈</NeuralStack.label><NeuralStack.description>神经存储系统。</NeuralStack.description></LanguageData>");
                var index = new RcleExternalTranslationIndex();
                index.AddLanguageDirectory(Path.Combine(ws.Root, "patchA", "Languages", "ChineseSimplified"), "Patch A");

                var store = ws.NewStore();
                var hello = ws.MakeUnit(pkg, "Hello", "Hello");
                var bye = ws.MakeUnit(pkg, "Bye", "Bye");
                var warn = ws.MakeUnit(pkg, "Warn", "Pawn {0}");
                var label = DefUnit(pkg, "NeuralStack", "label", "Neural Stack");
                var desc = DefUnit(pkg, "NeuralStack", "description", "An advanced neural storage system.");
                var units = new List<TranslationUnit> { hello, bye, warn, label, desc };

                // Existing AI value for Hello must be replaced by the community translation (priority: community > AI).
                string reason;
                store.AcceptAiTranslation(ws.MakeRecord(hello, "机器你好"), out reason);
                // A human edit must stay untouched.
                store.SetManualTranslation(ws.MakeRecord(desc, "人工描述"), false, "human edit");

                int imported = index.ImportIntoStore(units, store, "zh-CN");
                Assert.Equal(2, imported); // Hello + NeuralStack.label

                var helloRec = store.GetEffectiveRecord(pkg, hello.Id, "zh-CN");
                Assert.Equal("你好", helloRec.Translation);
                Assert.Equal(TranslationStates.Imported, helloRec.State);
                Assert.Contains("community translation: Patch A", helloRec.Note);

                var labelRec = store.GetEffectiveRecord(pkg, label.Id, "zh-CN");
                Assert.Equal("神经堆栈", labelRec.Translation);
                Assert.Equal(TranslationStates.Imported, labelRec.State);

                var descRec = store.GetEffectiveRecord(pkg, desc.Id, "zh-CN");
                Assert.Equal("人工描述", descRec.Translation);
                Assert.Equal(TranslationStates.Manual, descRec.State);

                Assert.Null(store.GetEffectiveRecord(pkg, bye.Id, "zh-CN"));
                // Missing {0} in the community value -> rejected, so the AI pipeline may translate it instead.
                Assert.Null(store.GetEffectiveRecord(pkg, warn.Id, "zh-CN"));
            }
        }

        [Fact]
        public void ImportIntoStore_UnchangedEnglishValue_IsNotTreatedAsTranslation()
        {
            using (var ws = new TestWorkspace())
            {
                string pkg = "rcle.community.target";
                ws.WriteFile("patchA/Languages/ChineseSimplified/Keyed/Patch.xml",
                    "<LanguageData><Hello>Hello</Hello></LanguageData>");
                var index = new RcleExternalTranslationIndex();
                index.AddLanguageDirectory(Path.Combine(ws.Root, "patchA", "Languages", "ChineseSimplified"), "Patch A");
                var store = ws.NewStore();
                var hello = ws.MakeUnit(pkg, "Hello", "Hello");
                int imported = index.ImportIntoStore(new List<TranslationUnit> { hello }, store, "zh-CN");
                Assert.Equal(0, imported);
                Assert.Null(store.GetEffectiveRecord(pkg, hello.Id, "zh-CN"));
            }
        }
    }
}
