using System.IO;
using Rcle.Core.Models;
using Rcle.Core.Storage;
using Rcle.Core.Text;
using Rcle.Core.Util;
using Xunit;

namespace Rcle.Tests
{
    public class FoundationSmokeTests
    {
        [Fact]
        public void Json_RoundTrips_ChineseAndCamelCase()
        {
            var u = new TranslationUnit { Id = "u_1", SourceText = "Neural Stack", ModPackageId = "a.b" };
            string json = RcleJson.Serialize(u);
            Assert.Contains("\"sourceText\":\"Neural Stack\"", json);
            var back = RcleJson.Deserialize<TranslationUnit>(json);
            Assert.Equal("u_1", back.Id);
            Assert.Equal("Neural Stack", back.SourceText);
        }

        [Fact]
        public void Validator_PreservesTokens_AndRejectsLostTokens()
        {
            var ok = RcleTextValidator.Validate("Pawn [PAWN_nameDef] has {0} <color=red>health</color>.", "殖民者 [PAWN_nameDef] 有 {0} <color=red>生命</color>。");
            Assert.True(ok.IsValid, string.Join(",", ok.Issues));

            var bad = RcleTextValidator.Validate("Pawn [PAWN_nameDef] has {0}.", "殖民者有 {0}。");
            Assert.False(bad.IsValid);
            Assert.Contains(bad.Issues, i => i.StartsWith("bracketTokenMissing"));

            var extra = RcleTextValidator.Validate("Hello.", "你好 {0}。");
            Assert.False(extra.IsValid);

            var rule = RcleTextValidator.Validate("r_deityType->[name1] of [name2]", "r_deityType->[name1] 的 [name2]");
            Assert.True(rule.IsValid, string.Join(",", rule.Issues));
            var ruleLost = RcleTextValidator.Validate("r_deityType->[name1] of [name2]", "[name1] 的 [name2]");
            Assert.False(ruleLost.IsValid);
        }

        [Fact]
        public void Store_PersistsAndProtectsManualTranslation()
        {
            using (var ws = new TestWorkspace())
            {
                var store = ws.NewStore();
                var unit = ws.MakeUnit("test.mod", "Greeting", "Hello");
                var rec = ws.MakeRecord(unit, "你好");
                string reason;
                Assert.True(store.AcceptAiTranslation(rec, out reason));
                Assert.Equal("你好", store.GetEffectiveRecord("test.mod", unit.Id, "zh-CN").Translation);

                var manual = ws.MakeRecord(unit, "您好");
                store.SetManualTranslation(manual, true);
                var retry = ws.MakeRecord(unit, "哈喽");
                Assert.False(store.AcceptAiTranslation(retry, out reason));
                Assert.StartsWith("protected", reason);
                Assert.Equal("您好", store.GetEffectiveRecord("test.mod", unit.Id, "zh-CN").Translation);

                var reopened = new RcleStore(ws.DataRoot);
                Assert.Equal("您好", reopened.GetEffectiveRecord("test.mod", unit.Id, "zh-CN").Translation);
                Assert.Equal(TranslationStates.ManualLocked, reopened.GetEffectiveRecord("test.mod", unit.Id, "zh-CN").State);
            }
        }

        [Fact]
        public void Store_BackupAndRestore_RoundTrips()
        {
            using (var ws = new TestWorkspace())
            {
                var store = ws.NewStore();
                var unit = ws.MakeUnit("test.mod", "K", "Hello");
                string reason;
                store.AcceptAiTranslation(ws.MakeRecord(unit, "你好"), out reason);
                string backup = store.CreateBackup("unit");
                var rec2 = ws.MakeRecord(unit, "改坏");
                store.SetManualTranslation(rec2, false);
                Assert.True(store.RestoreBackup(backup));
                Assert.Equal("你好", store.GetEffectiveRecord("test.mod", unit.Id, "zh-CN").Translation);
            }
        }
    }
}
