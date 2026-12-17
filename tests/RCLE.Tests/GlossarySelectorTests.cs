using System;
using System.Collections.Generic;
using System.Linq;
using Rcle.Core.Glossary;
using Rcle.Core.Models;
using Rcle.Core.Util;
using Xunit;

namespace Rcle.Tests
{
    public class GlossarySelectorTests
    {
        private static GlossaryTerm Term(string source, string target, string senseId, string status = GlossaryStatuses.Candidate,
            string definition = "", string usageCondition = "", string termId = null)
        {
            return new GlossaryTerm
            {
                TermId = termId ?? RcleIds.TermId("test.sel.mod", source, senseId ?? source),
                ModPackageId = "test.sel.mod",
                SourceTerm = source,
                TargetTerm = target,
                SenseId = senseId ?? "",
                Definition = definition,
                Domain = "",
                UsageCondition = usageCondition,
                Status = status,
                FirstSeenVersion = 1,
                LastConfirmedVersion = 1,
                CreatedBy = "test",
                Examples = new List<string>(),
                SourceEvidence = new List<string>()
            };
        }

        [Fact]
        public void SourceTermAppears_WordBoundaries_Plurals_AndCjk()
        {
            Assert.True(GlossarySelector.SourceTermAppears("Order", "The Order marches."));
            Assert.True(GlossarySelector.SourceTermAppears("order", "ORDER"));
            Assert.True(GlossarySelector.SourceTermAppears("Order", "Orders"));
            Assert.True(GlossarySelector.SourceTermAppears("Order", "The Order's banner"));
            Assert.True(GlossarySelector.SourceTermAppears("Order", "Order"));
            Assert.True(GlossarySelector.SourceTermAppears("Order", "An Order-keeping knight"));
            Assert.True(GlossarySelector.SourceTermAppears("Feudal Order", "a Feudal Order of knights"));
            Assert.True(GlossarySelector.SourceTermAppears("Knight", "Knight-Errant"));
            Assert.True(GlossarySelector.SourceTermAppears("Knight", "knights"));
            Assert.True(GlossarySelector.SourceTermAppears("  Order  ", "The Order."));

            // 词内不命中：Border / Reorder / Ordered / Ordersmith / 数字后缀都不是该词的独立出现。
            Assert.False(GlossarySelector.SourceTermAppears("Order", "Border"));
            Assert.False(GlossarySelector.SourceTermAppears("Order", "Borders"));
            Assert.False(GlossarySelector.SourceTermAppears("Order", "The Border is calm."));
            Assert.False(GlossarySelector.SourceTermAppears("Order", "Reorder"));
            Assert.False(GlossarySelector.SourceTermAppears("Order", "Ordered"));
            Assert.False(GlossarySelector.SourceTermAppears("Order", "Ordering"));
            Assert.False(GlossarySelector.SourceTermAppears("Order", "Ordersmith"));
            Assert.False(GlossarySelector.SourceTermAppears("Order", "Order9"));
            Assert.False(GlossarySelector.SourceTermAppears("Command", "Commander"));
            Assert.False(GlossarySelector.SourceTermAppears("Order", null));
            Assert.False(GlossarySelector.SourceTermAppears("Order", ""));
            Assert.False(GlossarySelector.SourceTermAppears(null, "Order"));
            Assert.False(GlossarySelector.SourceTermAppears("   ", "Order"));

            // CJK：直接 Contains（不分词），大小写不敏感。
            Assert.True(GlossarySelector.SourceTermAppears("骑士团", "加入骑士团吧"));
            Assert.True(GlossarySelector.SourceTermAppears("骑士团", "骑士团的旗帜"));
            Assert.True(GlossarySelector.SourceTermAppears("骑士", "骑士团"));
            Assert.True(GlossarySelector.SourceTermAppears("秩序", "维持秩序。"));
            Assert.False(GlossarySelector.SourceTermAppears("骑士团", "骑士"));
            Assert.False(GlossarySelector.SourceTermAppears("骑士团", ""));
        }

        [Fact]
        public void SelectForUnits_DirectHitsAreMandatory_AllSensesIncluded_EvenWithTinyBudget()
        {
            using (var ws = new TestWorkspace())
            {
                string pkg = "test.sel.mod";
                var unit = ws.MakeUnit(pkg, "k", "The Order was given to the knights.");
                var command = Term("Order", "命令", "command", GlossaryStatuses.Candidate, "An authoritative instruction.");
                var social = Term("Order", "秩序", "social_order", GlossaryStatuses.Approved, "A stable social arrangement.");
                var sequence = Term("Order", "顺序", "sequence", GlossaryStatuses.Locked, "An ordered series.");
                var lord = Term("Lord", "领主", "feudal_lord", GlossaryStatuses.Locked, "A feudal ruler who grants land.");
                var terms = new List<GlossaryTerm> { command, social, sequence, lord };

                var selection = GlossarySelector.SelectForUnits(terms, new[] { unit }, optionalTokenBudget: 1);
                Assert.Equal(3, selection.Mandatory.Count);
                Assert.Equal(3, selection.Terms.Count);
                Assert.Equal(new[] { command.TermId, social.TermId, sequence.TermId }, selection.Mandatory.Select(t => t.TermId).ToArray());
                Assert.Equal(new[] { command.TermId, social.TermId, sequence.TermId }, selection.Terms.Select(t => t.TermId).ToArray());
                Assert.All(selection.Mandatory, t => Assert.Equal("Order", t.SourceTerm));
                Assert.DoesNotContain(selection.Terms, t => t.TermId == lord.TermId);

                // Mandatory 不受 budget 截断：即使 EstimatedTokens 远超 1 也全部保留。
                Assert.True(selection.EstimatedTokens > 1);
                Assert.Empty(selection.Warnings);
                Assert.NotNull(selection.Terms);
                Assert.NotNull(selection.Mandatory);
            }
        }

        [Fact]
        public void SelectForUnits_HitsInContextAndNeighbourFields_CountAsMandatory_BorderDoesNotMatchOrder()
        {
            using (var ws = new TestWorkspace())
            {
                string pkg = "test.sel.mod";
                var order = Term("Order", "命令", "command", GlossaryStatuses.Locked);
                var knight = Term("Knight", "骑士", "knight_sense", GlossaryStatuses.Candidate);
                var terms = new List<GlossaryTerm> { order, knight };
                var unitBorder = ws.MakeUnit(pkg, "u1", "Border security is tight.");
                var unitContext = ws.MakeUnit(pkg, "u2", "Guard duty.", "u_context");
                unitContext.SurroundingContext = "The Order of the Silver Hand watches the road.";
                var unitNeighbour = ws.MakeUnit(pkg, "u3", "A quiet day.", "u_neighbour");
                unitNeighbour.NeighbourFields = new Dictionary<string, string>
                {
                    { "label", "Knight Captain" },
                    { "description", "No term here." }
                };
                var unitNothing = ws.MakeUnit(pkg, "u4", "Border security.");
                unitNothing.NeighbourFields = new Dictionary<string, string> { { "note", "Nothing relevant." } };
                var unitKnight2 = ws.MakeUnit(pkg, "u5", "Knight duty.");

                var selection = GlossarySelector.SelectForUnits(terms, new[] { unitBorder, unitContext, unitNeighbour, unitNothing, unitKnight2 }, optionalTokenBudget: 1);
                Assert.Equal(2, selection.Mandatory.Count);
                Assert.Contains(selection.Mandatory, t => t.TermId == order.TermId);
                Assert.Contains(selection.Mandatory, t => t.TermId == knight.TermId);
                Assert.Equal(2, selection.Terms.Count);
                // 同一术语即使命中多个 unit 也只出现一次。
                Assert.Single(selection.Terms, t => t.TermId == knight.TermId);
                Assert.Single(selection.Terms, t => t.TermId == order.TermId);
                Assert.Empty(selection.Warnings);

                // 仅 Border/Borders 的批次：Order 不命中（无定义时也不作为 Optional 发送）。
                var borderOnly = GlossarySelector.SelectForUnits(terms, new[] { unitBorder, unitNothing }, int.MaxValue);
                Assert.Empty(borderOnly.Mandatory);
                Assert.Empty(borderOnly.Terms);
                Assert.Equal(0, borderOnly.EstimatedTokens);
            }
        }

        [Fact]
        public void SelectForUnits_ExcludesDeprecated_AndDeduplicatesByTermId()
        {
            using (var ws = new TestWorkspace())
            {
                string pkg = "test.sel.mod";
                var unit = ws.MakeUnit(pkg, "k", "The Lord and the lord's Order are here.");
                var lordLocked = Term("Lord", "领主", "feudal_lord", GlossaryStatuses.Locked, "A feudal ruler.");
                var lordDeprecated = Term("Lord", "勋爵", "noble_title", GlossaryStatuses.Deprecated, "A noble title.");
                var lordDuplicate = Term("Lord", "错误译文", "feudal_lord", GlossaryStatuses.Locked, "different def", termId: lordLocked.TermId);
                var orderDeprecated = Term("Order", "秩序", "social_order", GlossaryStatuses.Deprecated, "A stable arrangement.");
                var orderLive = Term("Order", "顺序", "sequence", GlossaryStatuses.Candidate, "An ordered series.");
                var unrelated = Term("Dragon", "龙", "dragon_sense", GlossaryStatuses.Candidate, "A great winged lizard.");
                var terms = new List<GlossaryTerm> { lordLocked, lordDeprecated, lordDuplicate, orderDeprecated, orderLive, unrelated };

                var selection = GlossarySelector.SelectForUnits(terms, new[] { unit }, int.MaxValue);
                Assert.Equal(2, selection.Mandatory.Count);
                Assert.Equal(2, selection.Terms.Count);
                Assert.Contains(selection.Terms, t => t.TermId == lordLocked.TermId && t.TargetTerm == "领主");
                Assert.Contains(selection.Terms, t => t.TermId == orderLive.TermId && t.TargetTerm == "顺序");
                Assert.Equal(1, selection.Terms.Count(t => t.TermId == lordLocked.TermId));
                Assert.DoesNotContain(selection.Terms, t => t.Status == GlossaryStatuses.Deprecated);
                Assert.DoesNotContain(selection.Terms, t => t.TargetTerm == "勋爵");
                Assert.DoesNotContain(selection.Terms, t => t.TargetTerm == "秩序");
                Assert.DoesNotContain(selection.Terms, t => t.TargetTerm == "错误译文");
                Assert.DoesNotContain(selection.Terms, t => t.TermId == unrelated.TermId);
                Assert.Empty(selection.Warnings);
            }
        }

        [Fact]
        public void SelectForUnits_OptionalSemanticOverlap_RespectsBudget_AndWarns()
        {
            using (var ws = new TestWorkspace())
            {
                string pkg = "test.sel.mod";
                var unit = ws.MakeUnit(pkg, "k", "The vassal swears fealty and gives military service to his lord.");
                var retainer = Term("Retainer", "家臣", "retainer_sense", GlossaryStatuses.Candidate,
                    "A sworn follower who gives military service to a lord in exchange for land and service.");
                var homage = Term("Homage", "效忠礼", "homage_sense", GlossaryStatuses.Approved,
                    "A public act of homage in which a man swears loyalty and fealty to a lord.");
                var heraldry = Term("Heraldry", "纹章", "heraldry_sense", GlossaryStatuses.Candidate,
                    "The system of coats of arms and noble family symbols.");
                var terms = new List<GlossaryTerm> { heraldry, homage, retainer };

                var all = GlossarySelector.SelectForUnits(terms, new[] { unit });
                Assert.Empty(all.Mandatory);
                Assert.Equal(new[] { retainer.TermId, homage.TermId }, all.Terms.Select(t => t.TermId).ToArray()); // 按分数降序
                Assert.DoesNotContain(all.Terms, t => t.TermId == heraldry.TermId); // 无词重叠 → 不发送（无关项省略）
                Assert.Empty(all.Warnings);
                Assert.True(all.EstimatedTokens > 0);

                int costRetainer = GlossarySelector.SelectForUnits(new[] { retainer }, new[] { unit }).EstimatedTokens;
                int costHomage = GlossarySelector.SelectForUnits(new[] { homage }, new[] { unit }).EstimatedTokens;
                Assert.True(costRetainer > 0);
                Assert.True(costHomage > 0);
                Assert.Equal(costRetainer + costHomage, all.EstimatedTokens);

                // 预算恰为 Retainer：只发送 Retainer，Homage 被省略并给出警告；Mandatory 不受影响（这里为空）。
                var onlyRetainer = GlossarySelector.SelectForUnits(terms, new[] { unit }, costRetainer);
                Assert.Empty(onlyRetainer.Mandatory);
                Assert.Equal(new[] { retainer.TermId }, onlyRetainer.Terms.Select(t => t.TermId).ToArray());
                Assert.Equal(costRetainer, onlyRetainer.EstimatedTokens);
                var warning = Assert.Single(onlyRetainer.Warnings);
                Assert.Contains("optionalTermsOmitted:1", warning);
                Assert.Contains("optionalTokenBudget=" + costRetainer, warning);

                // 预算少 1 个 token：第一个可选术语也放不下 → 全部省略并警告 2 条。
                var tooSmall = GlossarySelector.SelectForUnits(terms, new[] { unit }, costRetainer - 1);
                Assert.Empty(tooSmall.Mandatory);
                Assert.Empty(tooSmall.Terms);
                Assert.Equal(0, tooSmall.EstimatedTokens);
                Assert.Contains("optionalTermsOmitted:2", Assert.Single(tooSmall.Warnings));

                // 预算 0 / 负数 → 可选全部省略，仍不抛异常。
                var zero = GlossarySelector.SelectForUnits(terms, new[] { unit }, 0);
                Assert.Empty(zero.Terms);
                Assert.Contains("optionalTermsOmitted:2", Assert.Single(zero.Warnings));
                var negative = GlossarySelector.SelectForUnits(terms, new[] { unit }, -5);
                Assert.Empty(negative.Terms);
                Assert.Contains("optionalTokenBudget=0", Assert.Single(negative.Warnings));
            }
        }

        [Fact]
        public void SelectForUnits_OptionalTies_PreferLocked_ThenApproved_ThenCandidate()
        {
            using (var ws = new TestWorkspace())
            {
                string pkg = "test.sel.mod";
                var unit = ws.MakeUnit(pkg, "k", "alpha beta gamma");
                var candidate = Term("Zeta", "泽塔", "zeta_sense", GlossaryStatuses.Candidate, "alpha beta");
                var locked = Term("Ypsilon", "宇普西龙", "ypsilon_sense", GlossaryStatuses.Locked, "alpha beta");
                var approved = Term("Xi", "克西", "xi_sense", GlossaryStatuses.Approved, "alpha beta");
                var terms = new List<GlossaryTerm> { candidate, locked, approved };
                var selection = GlossarySelector.SelectForUnits(terms, new[] { unit });
                Assert.Empty(selection.Mandatory);
                Assert.Equal(new[] { locked.TermId, approved.TermId, candidate.TermId }, selection.Terms.Select(t => t.TermId).ToArray());
            }
        }

        [Fact]
        public void SelectForUnits_OptionalChineseBigramOverlap()
        {
            using (var ws = new TestWorkspace())
            {
                string pkg = "test.sel.mod";
                var unit = ws.MakeUnit(pkg, "k", "他向领主宣誓效忠，并获得了封地。");
                var term = Term("封臣", "封臣", "vassal_sense", GlossaryStatuses.Candidate, "向领主宣誓效忠的人。");
                Assert.False(GlossarySelector.SourceTermAppears("封臣", unit.SourceText));

                var selection = GlossarySelector.SelectForUnits(new[] { term }, new[] { unit });
                Assert.Empty(selection.Mandatory);
                Assert.Single(selection.Terms);
                Assert.Equal(term.TermId, selection.Terms[0].TermId);
                Assert.True(selection.EstimatedTokens > 0);
                Assert.Empty(selection.Warnings);

                // 完全无关的中文术语（无 bigram 重叠）不发送。
                var unrelated = Term("龙族", "龙族", "dragonkin_sense", GlossaryStatuses.Locked, "天空中的巨型飞行生物。");
                var none = GlossarySelector.SelectForUnits(new[] { unrelated }, new[] { unit });
                Assert.Empty(none.Terms);
                Assert.Empty(none.Mandatory);
            }
        }

        [Fact]
        public void SelectForUnits_NullAndEmptyInputs_AreSafe()
        {
            using (var ws = new TestWorkspace())
            {
                var empty = GlossarySelector.SelectForUnits(null, null);
                Assert.NotNull(empty);
                Assert.NotNull(empty.Terms);
                Assert.NotNull(empty.Mandatory);
                Assert.NotNull(empty.Warnings);
                Assert.Empty(empty.Terms);
                Assert.Empty(empty.Mandatory);
                Assert.Empty(empty.Warnings);
                Assert.Equal(0, empty.EstimatedTokens);

                var unit = ws.MakeUnit("test.sel.mod", "k", "The Knight rides.");
                var knight = Term("Knight", "骑士", "knight_sense", GlossaryStatuses.Locked, "A mounted warrior.");
                var noTerms = GlossarySelector.SelectForUnits(null, new[] { unit });
                Assert.Empty(noTerms.Terms);
                var noUnits = GlossarySelector.SelectForUnits(new[] { knight }, null);
                Assert.Empty(noUnits.Terms);
                var emptyUnits = GlossarySelector.SelectForUnits(new[] { knight }, new TranslationUnit[0]);
                Assert.Empty(emptyUnits.Terms);

                var withNulls = GlossarySelector.SelectForUnits(new GlossaryTerm[] { null, knight, null }, new TranslationUnit[] { null, unit }, int.MaxValue);
                Assert.Single(withNulls.Terms);
                Assert.Single(withNulls.Mandatory);
                Assert.Equal(knight.TermId, withNulls.Terms[0].TermId);

                // 空 SourceTerm 术语不参与（既非 Mandatory 也不因 Definition 误入 Optional）。
                var blank = Term("", "空", "blank_sense", GlossaryStatuses.Locked, "The Knight rides.");
                var blankSelection = GlossarySelector.SelectForUnits(new[] { blank }, new[] { unit });
                Assert.Empty(blankSelection.Terms);
            }
        }
    }
}
