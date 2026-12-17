using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Rcle.Core.Glossary;
using Rcle.Core.Models;
using Rcle.Core.Storage;
using Rcle.Core.Util;
using Xunit;

namespace Rcle.Tests
{
    public class GlossaryAmbiguityTests
    {
        [Fact]
        public void Order_FourSenses_Coexist_AndOnlyExactSenseConflicts()
        {
            using (var ws = new TestWorkspace())
            {
                var engine = GlossaryTestKit.NewEngine(ws);
                const string pkg = "test.ambiguous.order";
                var v1 = GlossaryTestKit.NewInitialized(ws, pkg, out engine);
                var additions = new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Order", "骑士团", "religious_military_order", "A religious military order of knights.", "Medieval", "when referring to the brotherhood"),
                    GlossaryTestKit.Add("Order", "命令", "command", "An authoritative instruction.", "General", "when someone issues an instruction"),
                    GlossaryTestKit.Add("Order", "秩序", "social_order", "A stable social arrangement.", "General", "when referring to law and stability"),
                    GlossaryTestKit.Add("Order", "顺序", "sequence", "An ordered series or sequence.", "General", "when referring to sequence or ordering")
                };
                var res = engine.AppendAiAdditions(v1, additions, "batch_001");
                Assert.True(res.Changed);
                Assert.Equal(2, res.Version);
                Assert.Equal(4, res.AddedTerms);
                Assert.Equal(0, res.AddedConflicts);
                Assert.Equal(0, res.Unchanged);

                var doc2 = engine.LoadOrCreate(pkg);
                Assert.Equal(4, doc2.Terms.Count);
                Assert.Empty(doc2.Conflicts);
                var senses = new[] { "religious_military_order", "command", "social_order", "sequence" };
                var targets = new[] { "骑士团", "命令", "秩序", "顺序" };
                for (int i = 0; i < senses.Length; i++)
                {
                    var t = GlossaryTestKit.Find(doc2, "Order", senses[i]);
                    Assert.NotNull(t);
                    Assert.Equal("Order", t.SourceTerm);
                    Assert.Equal(targets[i], t.TargetTerm);
                    Assert.Equal(senses[i], t.SenseId);
                    Assert.Equal(RcleIds.TermId(pkg, "Order", senses[i]), t.TermId);
                    Assert.Equal(targets[i], t.TargetTerm);
                    Assert.Equal(GlossaryStatuses.Candidate, t.Status);
                    Assert.Equal(2, t.FirstSeenVersion);
                    Assert.Equal(2, t.LastConfirmedVersion);
                }
                Assert.Equal(4, doc2.Terms.Select(t => t.TermId).Distinct().Count());
                Assert.Equal(4, doc2.Terms.Select(t => t.TargetTerm).Distinct().Count());
                Assert.All(doc2.Terms, t => Assert.Equal("order", RcleIds.NormalizeTermKey(t.SourceTerm)));

                // 同 4 个 sense 再次提交（source/sense 大小写与空白不同）→ 全部 unchanged，不合并、不升版本。
                var repeat = new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add(" order ", "骑士团", " RELIGIOUS_MILITARY_ORDER "),
                    GlossaryTestKit.Add("ORDER", "命令", "Command"),
                    GlossaryTestKit.Add("Order", "秩序", "social_order"),
                    GlossaryTestKit.Add(" order", "顺序", " Sequence ")
                };
                var resRepeat = engine.AppendAiAdditions(doc2, repeat, "batch_002");
                Assert.False(resRepeat.Changed);
                Assert.Equal(2, resRepeat.Version);
                Assert.Equal(4, resRepeat.Unchanged);
                Assert.Equal(0, resRepeat.AddedTerms);
                Assert.Equal(0, resRepeat.AddedConflicts);
                Assert.Equal(new List<int> { 1, 2 }, engine.Store.ListVersions(pkg));

                // 同 sense 不同 target → 冲突；旧的「秩序」保持，其他三个 sense 完全不变。
                string otherThree = GlossaryTestKit.Json(doc2.Terms.Where(t => t.SenseId != "social_order").ToList());
                var resConflict = engine.AppendAiAdditions(doc2, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Order", "命令", "social_order", "AI wants 命令 for social_order", "General", confidence: 0.6)
                }, "batch_003");
                Assert.True(resConflict.Changed);
                Assert.Equal(3, resConflict.Version);
                Assert.Equal(0, resConflict.AddedTerms);
                Assert.Equal(1, resConflict.AddedConflicts);
                var doc3 = engine.LoadOrCreate(pkg);
                Assert.Equal(4, doc3.Terms.Count);
                Assert.Equal("秩序", GlossaryTestKit.Find(doc3, "Order", "social_order").TargetTerm);
                Assert.Equal("命令", GlossaryTestKit.Find(doc3, "Order", "command").TargetTerm);
                Assert.Equal(otherThree, GlossaryTestKit.Json(doc3.Terms.Where(t => t.SenseId != "social_order").ToList()));
                var conflict = Assert.Single(doc3.Conflicts);
                Assert.Equal("social_order", conflict.SenseId);
                Assert.Equal("秩序", conflict.ExistingTarget);
                Assert.Equal("命令", conflict.ProposedTarget);
                Assert.Equal(GlossaryTestKit.Find(doc3, "Order", "social_order").TermId, conflict.ExistingTermId);
                Assert.Equal("Open", conflict.Status);

                // 新 sense 追加（第五义），与已有四义共存，不冲突。
                var resNew = engine.AppendAiAdditions(doc3, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Order", "教团", "monastic_order", "A monastic order.", "Medieval")
                }, "batch_004");
                Assert.True(resNew.Changed);
                Assert.Equal(4, resNew.Version);
                Assert.Equal(1, resNew.AddedTerms);
                Assert.Equal(0, resNew.AddedConflicts);
                var doc4 = engine.LoadOrCreate(pkg);
                Assert.Equal(5, doc4.Terms.Count);
                Assert.Equal("教团", GlossaryTestKit.Find(doc4, "Order", "monastic_order").TargetTerm);
                Assert.Equal(5, doc4.Terms.Count(t => t.SourceTerm == "Order"));
                Assert.Equal(4, doc4.Terms.Count(t => t.SenseId != "monastic_order"));
                Assert.Equal(new List<int> { 1, 2, 3, 4 }, engine.Store.ListVersions(pkg));
            }
        }

        [Fact]
        public void EightAmbiguousWords_HaveIndependentSenses()
        {
            using (var ws = new TestWorkspace())
            {
                var engine = GlossaryTestKit.NewEngine(ws);
                const string pkg = "test.ambiguous.eight";
                var v1 = GlossaryTestKit.NewInitialized(ws, pkg, out engine);
                var expected = new Dictionary<string, Dictionary<string, string>>
                {
                    { "Stack", new Dictionary<string, string> { { "pile", "堆叠" }, { "spell_stack", "法术栈" } } },
                    { "Order", new Dictionary<string, string> { { "command", "命令" }, { "social_order", "秩序" } } },
                    { "Court", new Dictionary<string, string> { { "royal_court", "宫廷" }, { "court_of_law", "法庭" } } },
                    { "Charge", new Dictionary<string, string> { { "attack_charge", "冲锋" }, { "electric_charge", "电荷" } } },
                    { "Lord", new Dictionary<string, string> { { "feudal_lord", "领主" }, { "noble_title", "勋爵" } } },
                    { "Faith", new Dictionary<string, string> { { "religious_faith", "信仰" }, { "trust", "信任" } } },
                    { "Power", new Dictionary<string, string> { { "electric_power", "电力" }, { "authority", "权力" } } },
                    { "Core", new Dictionary<string, string> { { "center", "核心" }, { "reactor_core", "反应堆堆芯" } } }
                };
                var additions = new List<GlossaryAddition>();
                foreach (var word in expected)
                {
                    foreach (var sense in word.Value)
                    {
                        additions.Add(GlossaryTestKit.Add(word.Key, sense.Value, sense.Key, "Definition of " + word.Key + " as " + sense.Key + ".", "Test"));
                    }
                }
                Assert.Equal(16, additions.Count);

                var res = engine.AppendAiAdditions(v1, additions, "batch_001");
                Assert.True(res.Changed);
                Assert.Equal(2, res.Version);
                Assert.Equal(16, res.AddedTerms);
                Assert.Equal(0, res.AddedConflicts);
                var doc2 = engine.LoadOrCreate(pkg);
                Assert.Equal(16, doc2.Terms.Count);
                Assert.Empty(doc2.Conflicts);
                Assert.Equal(16, doc2.Terms.Select(t => t.TermId).Distinct().Count());
                Assert.All(doc2.Terms, t =>
                {
                    Assert.True(expected.ContainsKey(t.SourceTerm));
                    Assert.Equal(expected[t.SourceTerm][t.SenseId], t.TargetTerm);
                    Assert.Equal(GlossaryStatuses.Candidate, t.Status);
                    Assert.Equal(2, t.FirstSeenVersion);
                });
                foreach (var word in expected)
                {
                    var group = doc2.Terms.Where(t => t.SourceTerm == word.Key).ToList();
                    Assert.Equal(2, group.Count);
                    Assert.Equal(2, group.Select(t => t.TermId).Distinct().Count());
                    Assert.Equal(word.Value.Count, group.Select(t => t.SenseId).Distinct().Count());
                }

                // 重复提交全部 16 条 → 全部 unchanged，说明不同 sense 不会互相冲突/合并。
                var repeat = engine.AppendAiAdditions(doc2, additions, "batch_002");
                Assert.False(repeat.Changed);
                Assert.Equal(2, repeat.Version);
                Assert.Equal(16, repeat.Unchanged);
                Assert.Equal(16, engine.LoadOrCreate(pkg).Terms.Count);
            }
        }

        [Fact]
        public void ModIsolation_SameSourceTerm_IsIndependentAcrossPackages()
        {
            using (var ws = new TestWorkspace())
            {
                var layout = new RcleDataLayout(ws.DataRoot);
                var engine = new GlossaryEngine(new GlossaryStore(layout));
                string pkgA = "medieval.lords";
                string pkgB = "scifi.core";
                var a1 = engine.EnsureInitialVersion(engine.LoadOrCreate(pkgA));
                var b1 = engine.EnsureInitialVersion(engine.LoadOrCreate(pkgB));
                Assert.Equal(1, a1.Version);
                Assert.Equal(1, b1.Version);

                var resA = engine.AppendAiAdditions(a1, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Order", "骑士团", "religious_military_order", "A religious military order."),
                    GlossaryTestKit.Add("Order", "秩序", "social_order", "A stable social arrangement.")
                }, "batch_001");
                Assert.True(resA.Changed);
                Assert.Equal(2, resA.Version);
                var resB = engine.AppendAiAdditions(b1, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Order", "指令", "command", "An instruction."),
                    GlossaryTestKit.Add("Order", "顺序", "sequence", "An ordered series.")
                }, "batch_001");
                Assert.True(resB.Changed);
                Assert.Equal(2, resB.Version);

                var docA = engine.LoadOrCreate(pkgA);
                var docB = engine.LoadOrCreate(pkgB);
                Assert.Equal(2, docA.Version);
                Assert.Equal(2, docB.Version);
                Assert.Equal(new[] { "秩序", "骑士团" }, docA.Terms.Select(t => t.TargetTerm).OrderBy(x => x, StringComparer.Ordinal).ToArray());
                Assert.Equal(new[] { "指令", "顺序" }, docB.Terms.Select(t => t.TargetTerm).OrderBy(x => x, StringComparer.Ordinal).ToArray());
                Assert.All(docA.Terms, t => Assert.Equal(pkgA, t.ModPackageId));
                Assert.All(docB.Terms, t => Assert.Equal(pkgB, t.ModPackageId));
                Assert.All(docA.Terms, t => Assert.Equal(RcleIds.TermId(pkgA, t.SourceTerm, t.SenseId), t.TermId));
                Assert.All(docB.Terms, t => Assert.Equal(RcleIds.TermId(pkgB, t.SourceTerm, t.SenseId), t.TermId));
                Assert.Empty(docA.Terms.Select(t => t.TermId).Intersect(docB.Terms.Select(t => t.TermId)));
                var bCommandId = GlossaryTestKit.Find(docB, "Order", "command").TermId;

                // 各自的磁盘目录与文件分开。
                Assert.NotEqual(layout.GlossaryDir(pkgA), layout.GlossaryDir(pkgB));
                Assert.True(File.Exists(layout.GlossaryVersionPath(pkgA, 2)));
                Assert.True(File.Exists(layout.GlossaryVersionPath(pkgB, 2)));
                Assert.Equal(new List<int> { 1, 2 }, engine.Store.ListVersions(pkgA));
                Assert.Equal(new List<int> { 1, 2 }, engine.Store.ListVersions(pkgB));

                // A 中新增一个只有 A 有的 sense：不进 B。
                var resA2 = engine.AppendAiAdditions(docA, new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Order", "命令", "command", "An authoritative instruction.")
                }, "batch_002");
                Assert.True(resA2.Changed);
                Assert.Equal(3, resA2.Version);
                Assert.Equal(1, resA2.AddedTerms);
                Assert.Equal(0, resA2.AddedConflicts);
                Assert.Equal(3, engine.LoadOrCreate(pkgA).Terms.Count);
                var docB2 = engine.LoadOrCreate(pkgB);
                Assert.Equal(2, docB2.Version);
                Assert.Equal(2, docB2.Terms.Count);
                Assert.NotNull(GlossaryTestKit.Find(docB2, "Order", "command"));
                Assert.Equal("指令", GlossaryTestKit.Find(docB2, "Order", "command").TargetTerm);
                Assert.NotEqual("命令", GlossaryTestKit.Find(docB2, "Order", "command").TargetTerm);
                Assert.Equal(RcleIds.TermId(pkgB, "Order", "command"), bCommandId);

                // A 中同 sense 不同 target → A 冲突；B 的术语表没有冲突、版本不变。
                var resA3 = engine.AppendAiAdditions(engine.LoadOrCreate(pkgA), new List<GlossaryAddition>
                {
                    GlossaryTestKit.Add("Order", "命令", "religious_military_order")
                }, "batch_003");
                Assert.True(resA3.Changed);
                Assert.Equal(4, resA3.Version);
                Assert.Equal(1, resA3.AddedConflicts);
                var docA3 = engine.LoadOrCreate(pkgA);
                Assert.Single(docA3.Conflicts);
                Assert.Empty(docB2.Conflicts);
                Assert.Equal(2, engine.LoadOrCreate(pkgB).Version);
                Assert.Equal(new List<int> { 1, 2 }, engine.Store.ListVersions(pkgB));

                // 用 B 的 TermId 在 A 上人工操作 → A 找不到、不生效、不升版本；B 不受影响。
                string beforeA = GlossaryTestKit.Json(docA3.Terms);
                var lockCross = engine.LockTerm(docA3, bCommandId, "alice");
                Assert.Same(docA3, lockCross);
                Assert.Contains(engine.LastWarnings, w => w.Contains("lockTermNotFound"));
                Assert.Equal(beforeA, GlossaryTestKit.Json(engine.LoadOrCreate(pkgA).Terms));
                Assert.Equal(4, engine.LoadOrCreate(pkgA).Version);
                Assert.Equal(2, engine.LoadOrCreate(pkgB).Version);
                // B 的对应条目（Order/command）仍为 Candidate 且未被人为锁定。
                Assert.Equal("指令", GlossaryTestKit.Find(engine.LoadOrCreate(pkgB), "Order", "command").TargetTerm);
                Assert.Equal(GlossaryStatuses.Candidate, GlossaryTestKit.Find(engine.LoadOrCreate(pkgB), "Order", "command").Status);

                // 把 A 的冲突 id 拿到 B 上解决 → B 找不到，不变。
                var beforeB = GlossaryTestKit.Json(engine.LoadOrCreate(pkgB).Terms);
                var docBNow = engine.LoadOrCreate(pkgB);
                var resolveCross = engine.ResolveConflict(docBNow, docA3.Conflicts[0].ConflictId, "alice", true);
                Assert.Same(docBNow, resolveCross);
                Assert.Contains(engine.LastWarnings, w => w.Contains("resolveConflictNotFound"));
                Assert.Equal(beforeB, GlossaryTestKit.Json(engine.LoadOrCreate(pkgB).Terms));
                Assert.Equal(2, engine.LoadOrCreate(pkgB).Version);
                Assert.Empty(engine.LoadOrCreate(pkgB).Conflicts);

                // 重开存储：两 Mod 各自当前版本/术语/冲突/日志独立。
                var reopened = new GlossaryStore(new RcleDataLayout(ws.DataRoot));
                var reA = reopened.LoadCurrent(pkgA);
                var reB = reopened.LoadCurrent(pkgB);
                Assert.Equal(4, reA.Version);
                Assert.Equal(3, reA.Terms.Count);
                Assert.Single(reA.Conflicts);
                Assert.Equal("Open", reA.Conflicts[0].Status);
                Assert.Equal(2, reB.Version);
                Assert.Equal(2, reB.Terms.Count);
                Assert.Empty(reB.Conflicts);
                Assert.Equal(new List<int> { 1, 2, 3, 4 }, reopened.ListVersions(pkgA));
                Assert.Equal(new List<int> { 1, 2 }, reopened.ListVersions(pkgB));
                var logA = reopened.LoadLog(pkgA);
                var logB = reopened.LoadLog(pkgB);
                Assert.Equal(1 + 2 + 1 + 1, logA.Count); // initialize + 2 add + 1 add + 1 conflict
                Assert.Equal(1 + 2, logB.Count);
                Assert.Equal(1, logA.Count(c => c.Operation == "ai.conflict"));
                Assert.Equal(0, logB.Count(c => c.Operation == "ai.conflict"));
                Assert.Contains(logA, c => c.Operation == "ai.add" && c.NewTarget == "命令" && c.BatchId == "batch_002");
                Assert.DoesNotContain(logB, c => c.NewTarget == "命令");
                Assert.Contains(logB, c => c.Operation == "ai.add" && c.NewTarget == "指令");
            }
        }
    }
}
