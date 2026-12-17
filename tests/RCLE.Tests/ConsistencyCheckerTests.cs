using System;
using System.Collections.Generic;
using System.Linq;
using Rcle.Core.Glossary;
using Rcle.Core.Models;
using Rcle.Core.Util;
using Xunit;

namespace Rcle.Tests
{
    public class ConsistencyCheckerTests
    {
        private const string Pkg = "test.consistency.mod";

        private static GlossaryTerm Term(string pkg, string source, string target, string senseId, string status, int firstSeen)
        {
            return new GlossaryTerm
            {
                TermId = RcleIds.TermId(pkg, source, senseId),
                ModPackageId = pkg,
                SourceTerm = source,
                TargetTerm = target,
                SenseId = senseId,
                Status = status,
                FirstSeenVersion = firstSeen,
                LastConfirmedVersion = firstSeen,
                CreatedBy = "test",
                Definition = "",
                Domain = "",
                UsageCondition = "",
                Examples = new List<string>(),
                SourceEvidence = new List<string>()
            };
        }

        private static GlossaryDocument Doc(string pkg, int version, params GlossaryTerm[] terms)
        {
            return new GlossaryDocument
            {
                SchemaVersion = 1,
                ModPackageId = pkg,
                Version = version,
                ContentHash = "hash-v" + version,
                Terms = terms != null ? terms.ToList() : new List<GlossaryTerm>(),
                Conflicts = new List<GlossaryConflict>(),
                ChangeLog = new List<GlossaryChange>()
            };
        }

        private static TranslationRecord Rec(TranslationUnit unit, string translation, int glossaryVersion,
            string state = TranslationStates.Ai, int revision = 1, string batchId = "batch_001",
            string targetLanguage = "zh-CN", string sourceHash = null, string packageId = null, string unitId = null)
        {
            return new TranslationRecord
            {
                ModPackageId = packageId ?? unit.ModPackageId,
                UnitId = unitId ?? unit.Id,
                TargetLanguage = targetLanguage,
                SourceHash = sourceHash ?? unit.SourceHash,
                SourceText = unit.SourceText,
                Translation = translation,
                State = state,
                Revision = revision,
                GlossaryVersion = glossaryVersion,
                BatchId = batchId
            };
        }

        private static int Rank(string severity)
        {
            if (severity == ConsistencySeverities.High) return 0;
            if (severity == ConsistencySeverities.Review) return 1;
            if (severity == ConsistencySeverities.Low) return 2;
            return 3;
        }

        [Fact]
        public void Consistency_AllCompliant_ReportsNoIssues_WithAcceptedStatesMixed()
        {
            using (var ws = new TestWorkspace())
            {
                var glossary = Doc(Pkg, 3,
                    Term(Pkg, "Knight", "骑士", "feudal_knight", GlossaryStatuses.Locked, 1),
                    Term(Pkg, "Lord", "领主", "feudal_lord", GlossaryStatuses.Approved, 2),
                    Term(Pkg, "Manor", "庄园", "manor_estate", GlossaryStatuses.Candidate, 2),
                    Term(Pkg, "Castle", "城堡", "castle", GlossaryStatuses.Candidate, 3),
                    Term(Pkg, "OldTerm", "旧词", "old", GlossaryStatuses.Deprecated, 1));
                var u1 = ws.MakeUnit(Pkg, "k1", "The Knight serves the Lord.", "u1");
                var u2 = ws.MakeUnit(Pkg, "k2", "A quiet Manor.", "u2");
                var u3 = ws.MakeUnit(Pkg, "k3", "The Knight rests.", "u3");
                var u4 = ws.MakeUnit(Pkg, "k4", "The Knight and the Manor.", "u4");
                var u5 = ws.MakeUnit(Pkg, "k5", "The Lord's Manor.", "u5");
                var units = new List<TranslationUnit> { u1, u2, u3, u4, u5 };
                var records = new List<TranslationRecord>
                {
                    Rec(u1, "骑士侍奉领主。", 3, TranslationStates.Ai),
                    Rec(u2, "一座安静的庄园。", 3, TranslationStates.Manual),
                    Rec(u3, "骑士休息。", 3, TranslationStates.Imported),
                    Rec(u4, "骑士与庄园。", 3, TranslationStates.ManualLocked),
                    Rec(u5, "领主的庄园。", 3, TranslationStates.AiReviewed)
                };

                var report = ConsistencyChecker.Run(glossary, units, records, "zh-CN");
                Assert.Equal(Pkg, report.ModPackageId);
                Assert.Equal("zh-CN", report.TargetLanguageCode);
                Assert.Equal(3, report.GlossaryVersion);
                Assert.False(string.IsNullOrEmpty(report.GeneratedAtUtc));
                Assert.Equal(5, report.CheckedUnits);
                Assert.Equal(4, report.CheckedTerms); // Deprecated OldTerm 不计
                Assert.NotNull(report.Issues);
                Assert.Empty(report.Issues);
                Assert.Equal(0, report.IssueCount);

                // 报告可直接序列化（供 orchestrator 写 consistency.json），issueCount 派生字段也被写出。
                string json = RcleJson.Serialize(report);
                Assert.Contains("\"issueCount\":0", json);
                Assert.Contains("\"checkedUnits\":5", json);
                var back = RcleJson.Deserialize<ConsistencyReport>(json);
                Assert.Equal(5, back.CheckedUnits);
                Assert.Equal(4, back.CheckedTerms);
                Assert.Empty(back.Issues);
                Assert.Equal(0, back.IssueCount);
            }
        }

        [Fact]
        public void Consistency_LockedOrApprovedMissing_ReportsMissingTermHigh_WithAllFields()
        {
            using (var ws = new TestWorkspace())
            {
                var glossary = Doc(Pkg, 5,
                    Term(Pkg, "Knight", "骑士", "feudal_knight", GlossaryStatuses.Locked, 2),
                    Term(Pkg, "Lord", "领主", "feudal_lord", GlossaryStatuses.Approved, 2),
                    Term(Pkg, "Manor", "庄园", "manor_estate", GlossaryStatuses.Candidate, 2));
                var unit = ws.MakeUnit(Pkg, "k1", "The Knight guards the Lord's Manor.", "u1");
                var rec = Rec(unit, "战士守卫着领主的庄园。", 5, TranslationStates.Ai, revision: 3, batchId: "batch_007");
                var report = ConsistencyChecker.Run(glossary, new[] { unit }, new[] { rec });

                Assert.Equal(1, report.CheckedUnits);
                Assert.Equal(3, report.CheckedTerms);
                Assert.Equal(1, report.IssueCount);
                var issue = Assert.Single(report.Issues);
                Assert.Equal(ConsistencyIssueTypes.MissingTerm, issue.Type);
                Assert.Equal("missingTerm", issue.Type);
                Assert.Equal(ConsistencySeverities.High, issue.Severity);
                Assert.Equal("high", issue.Severity);
                Assert.Equal(unit.Id, issue.UnitId);
                Assert.Equal(unit.SourceText, issue.SourceText);
                Assert.Equal(rec.Translation, issue.Translation);
                Assert.Equal(RcleIds.TermId(Pkg, "Knight", "feudal_knight"), issue.TermId);
                Assert.Equal("Knight", issue.SourceTerm);
                Assert.Equal("feudal_knight", issue.SenseId);
                Assert.Equal("骑士", issue.ExpectedTarget);
                Assert.Equal(5, issue.GlossaryVersionAtTranslation);
                Assert.Equal(2, issue.FirstSeenVersion);
                Assert.Equal("batch_007", issue.BatchId);
                Assert.Equal("ai", issue.RecordState);
                Assert.Equal(Pkg, issue.ModPackageId);
                Assert.False(string.IsNullOrEmpty(issue.Message));
                Assert.Contains("Knight", issue.Message);
                Assert.Contains("骑士", issue.Message);
                Assert.NotNull(issue.ObservedTargets);
                Assert.NotNull(issue.ObservedUnitIds);
                Assert.Empty(issue.ObservedTargets);
                Assert.StartsWith("ci_", issue.IssueId);

                // Lord / Manor 的译法已在译文中（领主的庄园）→ 不报；Approved 缺失同样是 missingTerm。
                var unit2 = ws.MakeUnit(Pkg, "k2", "The Lord commands.", "u2");
                var report2 = ConsistencyChecker.Run(glossary, new[] { unit2 }, new[] { Rec(unit2, "主人下令。", 5) });
                var lordIssue = Assert.Single(report2.Issues);
                Assert.Equal("missingTerm", lordIssue.Type);
                Assert.Equal("high", lordIssue.Severity);
                Assert.Equal("Lord", lordIssue.SourceTerm);
                Assert.Equal("领主", lordIssue.ExpectedTarget);
            }
        }

        [Fact]
        public void Consistency_RetroactiveAndCandidateRules_LockedPrioritized()
        {
            using (var ws = new TestWorkspace())
            {
                var glossary = Doc(Pkg, 5,
                    Term(Pkg, "Knight", "骑士", "feudal_knight", GlossaryStatuses.Locked, 3),
                    Term(Pkg, "Lord", "领主", "feudal_lord", GlossaryStatuses.Approved, 3),
                    Term(Pkg, "Order", "秩序", "social_order", GlossaryStatuses.Candidate, 3),
                    Term(Pkg, "Manor", "庄园", "manor_estate", GlossaryStatuses.Candidate, 1));
                var uA = ws.MakeUnit(Pkg, "kA", "The Knight obeys the Order.", "uA");
                var uB = ws.MakeUnit(Pkg, "kB", "The Lord and the Manor.", "uB");
                var uC = ws.MakeUnit(Pkg, "kC", "The Order is stable.", "uC");
                var records = new List<TranslationRecord>
                {
                    Rec(uA, "战士服从指令。", 1, batchId: "batch_old"),        // Knight 缺 + Order 新术语回溯
                    Rec(uB, "勋爵与房产。", 5, batchId: "batch_new"),          // Lord 缺 + Manor 普通候选不符
                    Rec(uC, "秩序是稳定的。", 1, batchId: "batch_old")          // 译法已含，虽是旧版也不报
                };
                var report = ConsistencyChecker.Run(glossary, new[] { uA, uB, uC }, records);

                Assert.Equal(3, report.CheckedUnits);
                Assert.Equal(4, report.CheckedTerms);
                Assert.Equal(4, report.IssueCount);
                var missing = report.Issues.Where(i => i.Type == ConsistencyIssueTypes.MissingTerm).ToList();
                Assert.Equal(2, missing.Count);
                Assert.All(missing, i => Assert.Equal("high", i.Severity));

                var knightIssue = Assert.Single(report.Issues, i => i.TermId == RcleIds.TermId(Pkg, "Knight", "feudal_knight"));
                Assert.Equal("missingTerm", knightIssue.Type); // Locked 同时满足 retro 条件时只报 missingTerm
                Assert.Equal("high", knightIssue.Severity);
                Assert.Equal("uA", knightIssue.UnitId);
                Assert.Equal(1, knightIssue.GlossaryVersionAtTranslation);
                Assert.Equal(3, knightIssue.FirstSeenVersion);
                Assert.DoesNotContain(report.Issues, i => i.TermId == knightIssue.TermId && i.Type == "newTermRetroactive");

                var lordIssue = Assert.Single(report.Issues, i => i.TermId == RcleIds.TermId(Pkg, "Lord", "feudal_lord"));
                Assert.Equal("missingTerm", lordIssue.Type);
                Assert.Equal("high", lordIssue.Severity);
                Assert.Equal("uB", lordIssue.UnitId);
                Assert.Equal(5, lordIssue.GlossaryVersionAtTranslation);

                var retroIssue = Assert.Single(report.Issues, i => i.Type == ConsistencyIssueTypes.NewTermRetroactive);
                Assert.Equal("newTermRetroactive", retroIssue.Type);
                Assert.Equal("review", retroIssue.Severity);
                Assert.Equal(RcleIds.TermId(Pkg, "Order", "social_order"), retroIssue.TermId);
                Assert.Equal("Order", retroIssue.SourceTerm);
                Assert.Equal("social_order", retroIssue.SenseId);
                Assert.Equal("秩序", retroIssue.ExpectedTarget);
                Assert.Equal("uA", retroIssue.UnitId);
                Assert.Equal(1, retroIssue.GlossaryVersionAtTranslation);
                Assert.Equal(3, retroIssue.FirstSeenVersion);
                Assert.Equal("batch_old", retroIssue.BatchId);
                Assert.Contains("v3", retroIssue.Message);
                Assert.Contains("v1", retroIssue.Message);
                Assert.Contains("秩序", retroIssue.Message);

                var candidateIssue = Assert.Single(report.Issues, i => i.Type == ConsistencyIssueTypes.CandidateMismatch);
                Assert.Equal("candidateMismatch", candidateIssue.Type);
                Assert.Equal("low", candidateIssue.Severity);
                Assert.Equal(RcleIds.TermId(Pkg, "Manor", "manor_estate"), candidateIssue.TermId);
                Assert.Equal("Manor", candidateIssue.SourceTerm);
                Assert.Equal("uB", candidateIssue.UnitId);
                Assert.Equal(5, candidateIssue.GlossaryVersionAtTranslation);
                Assert.Equal(1, candidateIssue.FirstSeenVersion);
                Assert.Equal("batch_new", candidateIssue.BatchId);

                // uC 的译文已含「秩序」→ 没有 Order 相关的任何 issue；无重复 (unitId, termId, type)。
                Assert.DoesNotContain(report.Issues, i => i.UnitId == "uC");
                Assert.Equal(report.Issues.Count, report.Issues.Select(i => i.UnitId + "\u001f" + i.TermId + "\u001f" + i.Type).Distinct().Count());
                Assert.Equal(new[] { "high", "high", "review", "low" }, report.Issues.Select(i => i.Severity).ToArray());
            }
        }

        [Fact]
        public void Consistency_MixedTargets_RequiresTwoDistinctObservedGlossaryTargets()
        {
            using (var ws = new TestWorkspace())
            {
                var glossary = Doc(Pkg, 4,
                    Term(Pkg, "Order", "命令", "command", GlossaryStatuses.Locked, 1),
                    Term(Pkg, "Order", "秩序", "social_order", GlossaryStatuses.Candidate, 2),
                    Term(Pkg, "Order", "顺序", "sequence", GlossaryStatuses.Locked, 2));
                var u1 = ws.MakeUnit(Pkg, "k1", "The Order is clear.", "u1");
                var u3 = ws.MakeUnit(Pkg, "k3", "Follow the Order.", "u3");
                var uOther = ws.MakeUnit(Pkg, "kx", "The Knight stands.", "u_other_source");
                var u2 = ws.MakeUnit(Pkg, "k2", "The Order is stable.", "u2");
                var u4 = ws.MakeUnit(Pkg, "k4", "The Order awaits.", "u4");
                var rec1 = Rec(u1, "命令很清楚。", 2);
                var rec2 = Rec(u2, "秩序是稳定的。", 2);
                var rec3 = Rec(u3, "服从命令。", 2);
                var rec4 = Rec(u4, "命令、秩序与顺序都在。", 2);
                var recOther = Rec(uOther, "秩序井然。", 2);

                // 1) 只出现一个 glossary target（另一个「秩序」来自 SourceText 不含 Order 的 unit）→ 不报 mixedTargets。
                var baseReport = ConsistencyChecker.Run(glossary, new[] { u1, u3, uOther }, new[] { rec1, rec3, recOther });
                Assert.DoesNotContain(baseReport.Issues, i => i.Type == ConsistencyIssueTypes.MixedTargets);

                // 2) 两个 target：命令 + 秩序 → 每个 sourceTerm 一条 review 级 mixedTargets，不自动改任何译文。
                var report = ConsistencyChecker.Run(glossary, new[] { u1, u2, u3, uOther }, new[] { rec1, rec2, rec3, recOther });
                var mixedIssues = report.Issues.Where(i => i.Type == ConsistencyIssueTypes.MixedTargets).ToList();
                var mixed = Assert.Single(mixedIssues);
                Assert.Equal("mixedTargets", mixed.Type);
                Assert.Equal("review", mixed.Severity);
                Assert.Null(mixed.UnitId);
                Assert.Null(mixed.TermId);
                Assert.Null(mixed.SenseId);
                Assert.Null(mixed.ExpectedTarget);
                Assert.Null(mixed.SourceText);
                Assert.Null(mixed.Translation);
                Assert.Equal("Order", mixed.SourceTerm);
                Assert.Equal(0, mixed.GlossaryVersionAtTranslation);
                Assert.Equal(0, mixed.FirstSeenVersion);
                Assert.Equal(Pkg, mixed.ModPackageId);
                Assert.StartsWith("ci_", mixed.IssueId);
                Assert.Equal(new[] { "命令", "秩序" }, mixed.ObservedTargets.ToArray());
                Assert.Equal(new[] { "u1", "u2", "u3" }, mixed.ObservedUnitIds.ToArray());
                Assert.Contains("Order", mixed.Message);
                Assert.Contains("命令", mixed.Message);
                Assert.Contains("秩序", mixed.Message);
                Assert.DoesNotContain("u_other_source", mixed.ObservedUnitIds);

                // 3) 三个 target 都出现：仍只有一条（每个 sourceTerm 一条），ObservedTargets 记录全部。
                var report3 = ConsistencyChecker.Run(glossary, new[] { u1, u2, u3, u4, uOther }, new[] { rec1, rec2, rec3, rec4, recOther });
                var mixed3 = Assert.Single(report3.Issues, i => i.Type == ConsistencyIssueTypes.MixedTargets);
                Assert.Equal(new[] { "命令", "秩序", "顺序" }, mixed3.ObservedTargets.ToArray());
                Assert.Equal(new[] { "u1", "u2", "u3", "u4" }, mixed3.ObservedUnitIds.ToArray());
                Assert.Contains("顺序", mixed3.Message);

                // 只有单个 sense 的术语表：即使译文中出现其它词，也不可能 mixedTargets。
                var singleGlossary = Doc(Pkg, 4, Term(Pkg, "Order", "命令", "command", GlossaryStatuses.Locked, 1));
                var singleReport = ConsistencyChecker.Run(singleGlossary, new[] { u1, u2 }, new[] { rec1, rec2 });
                Assert.DoesNotContain(singleReport.Issues, i => i.Type == ConsistencyIssueTypes.MixedTargets);

                // 多个 sense 但 target 相同：不算 mixed。
                var sameTargetGlossary = Doc(Pkg, 4,
                    Term(Pkg, "Order", "命令", "command", GlossaryStatuses.Locked, 1),
                    Term(Pkg, "Order", "命令", "decree", GlossaryStatuses.Approved, 1));
                var sameTargetReport = ConsistencyChecker.Run(sameTargetGlossary, new[] { u1, u3 }, new[] { rec1, rec3 });
                Assert.DoesNotContain(sameTargetReport.Issues, i => i.Type == ConsistencyIssueTypes.MixedTargets);
            }
        }

        [Fact]
        public void Consistency_MixedTargets_IgnoresDeprecatedTargets_AndNonAcceptedRecords()
        {
            using (var ws = new TestWorkspace())
            {
                // 1) Deprecated 术语的目标译法不参与“已出现的 glossary target”：只有 1 个有效 target → 不报。
                var glossaryDep = Doc(Pkg, 2,
                    Term(Pkg, "Order", "命令", "command", GlossaryStatuses.Locked, 1),
                    Term(Pkg, "Order", "指令", "legacy", GlossaryStatuses.Deprecated, 1));
                var u1 = ws.MakeUnit(Pkg, "k1", "The Order is clear.", "u1");
                var u2 = ws.MakeUnit(Pkg, "k2", "The old Order.", "u2");
                var rec1 = Rec(u1, "命令很清楚。", 2);
                var rec2 = Rec(u2, "旧的指令。", 2);
                var depReport = ConsistencyChecker.Run(glossaryDep, new[] { u1, u2 }, new[] { rec1, rec2 });
                Assert.DoesNotContain(depReport.Issues, i => i.Type == ConsistencyIssueTypes.MixedTargets);

                // 2) 只有 Accepted 的有效记录才计入：pending / 错误 hash / 错误语言 / 错误包 / 空译文都不算。
                var glossary = Doc(Pkg, 2,
                    Term(Pkg, "Order", "命令", "command", GlossaryStatuses.Locked, 1),
                    Term(Pkg, "Order", "秩序", "social_order", GlossaryStatuses.Approved, 1));
                var v1 = ws.MakeUnit(Pkg, "v1", "The Order is clear.", "v1");
                var vPending = ws.MakeUnit(Pkg, "v2", "The Order is pending.", "v2");
                var vWrongHash = ws.MakeUnit(Pkg, "v3", "The Order has a stale hash.", "v3");
                var vWrongLang = ws.MakeUnit(Pkg, "v4", "The Order is traditional.", "v4");
                var vWrongPkg = ws.MakeUnit(Pkg, "v5", "The Order from elsewhere.", "v5");
                var vEmpty = ws.MakeUnit(Pkg, "v6", "The Order is empty.", "v6");
                var records = new List<TranslationRecord>
                {
                    Rec(v1, "命令很清楚。", 2),
                    Rec(vPending, "秩序悬而未决。", 2, state: "pending"),
                    Rec(vWrongHash, "秩序已过时。", 2, sourceHash: "deadbeef"),
                    Rec(vWrongLang, "秩序是傳統的。", 2, targetLanguage: "zh-TW"),
                    Rec(vWrongPkg, "来自别处的秩序。", 2, packageId: "another.mod"),
                    Rec(vEmpty, "   ", 2)
                };
                var units = new[] { v1, vPending, vWrongHash, vWrongLang, vWrongPkg, vEmpty };
                var report = ConsistencyChecker.Run(glossary, units, records);
                Assert.Equal(1, report.CheckedUnits); // 只有 v1 的有效记录被检查
                Assert.DoesNotContain(report.Issues, i => i.Type == ConsistencyIssueTypes.MixedTargets);
                Assert.DoesNotContain(report.Issues, i => i.UnitId == "v2" || i.UnitId == "v3" || i.UnitId == "v4" || i.UnitId == "v5" || i.UnitId == "v6");

                // 3) 出现第二条有效记录（v7 译文含「秩序」）→ 才产生 mixedTargets。
                var v7 = ws.MakeUnit(Pkg, "v7", "The Order is stable.", "v7");
                var records2 = new List<TranslationRecord>(records);
                records2.Add(Rec(v7, "秩序是稳定的。", 2));
                var units2 = new List<TranslationUnit>(units) { v7 };
                var report2 = ConsistencyChecker.Run(glossary, units2, records2);
                var mixed = Assert.Single(report2.Issues, i => i.Type == ConsistencyIssueTypes.MixedTargets);
                Assert.Equal(new[] { "命令", "秩序" }, mixed.ObservedTargets.ToArray());
                Assert.Equal(new[] { "v1", "v7" }, mixed.ObservedUnitIds.ToArray());
            }
        }

        [Fact]
        public void Consistency_EffectiveRecord_IsHighestRevision_WithLaterTieBreak()
        {
            using (var ws = new TestWorkspace())
            {
                var glossary = Doc(Pkg, 2, Term(Pkg, "Knight", "骑士", "feudal_knight", GlossaryStatuses.Locked, 1));
                var unit = ws.MakeUnit(Pkg, "k1", "The Knight rides.", "u1");
                var missingRev1 = Rec(unit, "战士骑行。", 2, revision: 1, batchId: "batch_001");
                var goodRev2 = Rec(unit, "骑士骑行。", 2, revision: 2, batchId: "batch_002");

                Assert.Empty(ConsistencyChecker.Run(glossary, new[] { unit }, new[] { missingRev1, goodRev2 }).Issues);
                Assert.Empty(ConsistencyChecker.Run(glossary, new[] { unit }, new[] { goodRev2, missingRev1 }).Issues);

                // 同 Revision：取输入顺序靠后的记录（平手时后者胜出）。
                var tieMissing = Rec(unit, "战士骑行。", 2, revision: 2);
                var tieGood = Rec(unit, "骑士骑行。", 2, revision: 2);
                Assert.Empty(ConsistencyChecker.Run(glossary, new[] { unit }, new[] { tieMissing, tieGood }).Issues);
                var tieReport = ConsistencyChecker.Run(glossary, new[] { unit }, new[] { tieGood, tieMissing });
                var issue = Assert.Single(tieReport.Issues);
                Assert.Equal("missingTerm", issue.Type);
                Assert.Equal("战士骑行。", issue.Translation);
            }
        }

        [Fact]
        public void Consistency_DeterministicOrdering_IssueIds_AndReadOnly()
        {
            using (var ws = new TestWorkspace())
            {
                var glossary = Doc(Pkg, 7,
                    Term(Pkg, "Knight", "骑士", "feudal_knight", GlossaryStatuses.Locked, 3),
                    Term(Pkg, "Lord", "领主", "feudal_lord", GlossaryStatuses.Approved, 2),
                    Term(Pkg, "Order", "秩序", "social_order", GlossaryStatuses.Candidate, 4),
                    Term(Pkg, "Manor", "庄园", "manor_estate", GlossaryStatuses.Candidate, 1),
                    Term(Pkg, "OldTerm", "旧词", "old", GlossaryStatuses.Deprecated, 1));
                var u1 = ws.MakeUnit(Pkg, "k1", "The Knight and the Lord.", "u1");
                var u2 = ws.MakeUnit(Pkg, "k2", "The Knight stands.", "u2");
                var u3 = ws.MakeUnit(Pkg, "k3", "The Order is here.", "u3");
                var u4 = ws.MakeUnit(Pkg, "k4", "A Manor.", "u4");
                var u5 = ws.MakeUnit(Pkg, "k5", "The Order is stable.", "u5");
                var units = new List<TranslationUnit> { u1, u2, u3, u4, u5 };
                var records = new List<TranslationRecord>
                {
                    Rec(u1, "战士与勋爵。", 7),
                    Rec(u2, "战士站立。", 7),
                    Rec(u3, "指令在此。", 2, batchId: "batch_old"),
                    Rec(u4, "建筑。", 7),
                    Rec(u5, "秩序稳定。", 2, batchId: "batch_old")
                };
                string glossaryBefore = GlossaryTestKit.Json(glossary);
                string unitsBefore = GlossaryTestKit.Json(units);
                string recordsBefore = GlossaryTestKit.Json(records);

                var report1 = ConsistencyChecker.Run(glossary, units, records);
                var report2 = ConsistencyChecker.Run(glossary, units, records);

                Assert.Equal(5, report1.IssueCount);
                Assert.Equal(5, report1.Issues.Count);
                Assert.Equal(5, report1.CheckedUnits);
                Assert.Equal(4, report1.CheckedTerms);
                Assert.Equal(new[] { "high", "high", "high", "review", "low" }, report1.Issues.Select(i => i.Severity).ToArray());
                Assert.Equal(3, report1.Issues.Count(i => i.Type == ConsistencyIssueTypes.MissingTerm));
                Assert.Single(report1.Issues, i => i.Type == ConsistencyIssueTypes.NewTermRetroactive);
                Assert.Single(report1.Issues, i => i.Type == ConsistencyIssueTypes.CandidateMismatch);

                // 两次运行 Issues（含 IssueId/顺序）完全一致；IssueId 唯一。
                Assert.Equal(report1.Issues.Select(i => i.IssueId).ToArray(), report2.Issues.Select(i => i.IssueId).ToArray());
                Assert.Equal(report1.Issues.Count, report1.Issues.Select(i => i.IssueId).Distinct().Count());
                Assert.Equal(report1.Issues.Count, report1.Issues.Select(i => i.Type + "|" + i.UnitId + "|" + i.TermId).Distinct().Count());
                Assert.All(report1.Issues, i => Assert.StartsWith("ci_", i.IssueId));

                // 排序：high→review→low；同级按 UnitId、TermId、IssueId 的 Ordinal。
                for (int i = 1; i < report1.Issues.Count; i++)
                {
                    var a = report1.Issues[i - 1];
                    var b = report1.Issues[i];
                    int rankCompare = Rank(a.Severity).CompareTo(Rank(b.Severity));
                    Assert.True(rankCompare <= 0, "severity order violated at " + i);
                    if (rankCompare == 0)
                    {
                        int u = string.CompareOrdinal(a.UnitId ?? "", b.UnitId ?? "");
                        Assert.True(u <= 0, "unit order violated at " + i);
                        if (u == 0)
                        {
                            int t = string.CompareOrdinal(a.TermId ?? "", b.TermId ?? "");
                            Assert.True(t <= 0, "term order violated at " + i);
                            if (t == 0) Assert.True(string.CompareOrdinal(a.IssueId ?? "", b.IssueId ?? "") <= 0);
                        }
                    }
                }

                // 只读：glossary / units / records 的 JSON 与输入顺序完全未变。
                Assert.Equal(glossaryBefore, GlossaryTestKit.Json(glossary));
                Assert.Equal(unitsBefore, GlossaryTestKit.Json(units));
                Assert.Equal(recordsBefore, GlossaryTestKit.Json(records));
                Assert.Equal(new[] { "u1", "u2", "u3", "u4", "u5" }, units.Select(u => u.Id).ToArray());
                Assert.Equal(new[] { u1.Id, u2.Id, u3.Id, u4.Id, u5.Id }, records.Select(r => r.UnitId).ToArray());
            }
        }

        [Fact]
        public void Consistency_DeprecatedForeignTermsOtherModUnits_Ignored_AndNullEmptyAreSafe()
        {
            using (var ws = new TestWorkspace())
            {
                // 只含 Deprecated 术语与其他 Mod 术语：都不检查。
                var glossaryA = Doc(Pkg, 2,
                    Term(Pkg, "Knight", "骑士", "knight", GlossaryStatuses.Deprecated, 1),
                    Term("other.mod", "Lord", "领主", "lord", GlossaryStatuses.Locked, 1));
                var unit1 = ws.MakeUnit(Pkg, "k1", "The Knight and the Lord.", "u1");
                var reportA = ConsistencyChecker.Run(glossaryA, new[] { unit1 }, new[] { Rec(unit1, "什么也没译。", 2) });
                Assert.Empty(reportA.Issues);
                Assert.Equal(0, reportA.CheckedTerms);
                Assert.Equal(1, reportA.CheckedUnits);

                // 不属于该 Mod 的 unit/record 不检查。
                var glossaryB = Doc(Pkg, 2, Term(Pkg, "Knight", "骑士", "feudal_knight", GlossaryStatuses.Locked, 1));
                var foreignUnit = ws.MakeUnit("other.mod", "kx", "The Knight rides.", "u_foreign");
                var reportB = ConsistencyChecker.Run(glossaryB, new[] { foreignUnit }, new[] { Rec(foreignUnit, "什么都没译。", 2) });
                Assert.Empty(reportB.Issues);
                Assert.Equal(0, reportB.CheckedUnits);
                Assert.Equal(1, reportB.CheckedTerms);

                // null units / records 视为空；空/默认目标语言回退 zh-CN；units 中的 null 安全。
                var reportNull = ConsistencyChecker.Run(glossaryB, null, null);
                Assert.Empty(reportNull.Issues);
                Assert.Equal(0, reportNull.CheckedUnits);
                Assert.Equal(1, reportNull.CheckedTerms);
                Assert.Equal("zh-CN", reportNull.TargetLanguageCode);
                var reportEmptyLang = ConsistencyChecker.Run(glossaryB, new TranslationUnit[] { null }, new TranslationRecord[] { null }, "  ");
                Assert.Empty(reportEmptyLang.Issues);
                Assert.Equal("zh-CN", reportEmptyLang.TargetLanguageCode);

                // 空术语表（Terms=null）不崩，0 术语；有效记录仍计入 CheckedUnits。
                var emptyGlossary = new GlossaryDocument { ModPackageId = Pkg, Version = 0, Terms = null, Conflicts = null, ChangeLog = null };
                var unit2 = ws.MakeUnit(Pkg, "k2", "The Knight rides.", "u2");
                var reportEmpty = ConsistencyChecker.Run(emptyGlossary, new[] { unit2 }, new[] { Rec(unit2, "骑士骑行。", 0) });
                Assert.Empty(reportEmpty.Issues);
                Assert.Equal(0, reportEmpty.CheckedTerms);
                Assert.Equal(1, reportEmpty.CheckedUnits);
                Assert.Equal(0, reportEmpty.GlossaryVersion);

                // 语言别名等价：zh-cn / Simplified / ChineseSimplified 与记录里的 zh-CN 匹配。
                var reportAlias1 = ConsistencyChecker.Run(glossaryB, new[] { unit2 }, new[] { Rec(unit2, "骑士骑行。", 2) }, "zh-cn");
                Assert.Equal(1, reportAlias1.CheckedUnits);
                Assert.Empty(reportAlias1.Issues);
                Assert.Equal("zh-CN", reportAlias1.TargetLanguageCode);
                var reportAlias2 = ConsistencyChecker.Run(glossaryB, new[] { unit2 }, new[] { Rec(unit2, "骑士骑行。", 2, targetLanguage: "Simplified") }, "ChineseSimplified");
                Assert.Equal(1, reportAlias2.CheckedUnits);
                Assert.Empty(reportAlias2.Issues);

                // glossary == null → ArgumentNullException。
                Assert.Throws<ArgumentNullException>(() => ConsistencyChecker.Run(null, null, null));
            }
        }
    }
}
