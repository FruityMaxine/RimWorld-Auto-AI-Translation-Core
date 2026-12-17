// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Rcle.Core.Models;
using Rcle.Core.Protocol;
using Xunit;

namespace Rcle.Tests
{
    public class ProtocolResponseParserTests
    {
        // ------------------------------------------------------------------
        // 辅助构造
        // ------------------------------------------------------------------

        private static RcleBatchRequest Request()
        {
            return ProtocolFixtures.MakeParserRequest();
        }

        private static string Envelope(string batchId, JArray translations, JArray additions = null, JArray uncertain = null)
        {
            var root = new JObject();
            if (batchId != null) root["batchId"] = batchId;
            if (translations != null) root["translations"] = translations;
            if (additions != null) root["glossaryAdditions"] = additions;
            if (uncertain != null) root["uncertainItems"] = uncertain;
            return root.ToString(Formatting.None);
        }

        private static JObject Entry(string id, JToken translation, JToken confidence = null)
        {
            var obj = new JObject();
            if (id != null) obj["id"] = id;
            obj["translation"] = translation;
            if (confidence != null) obj["confidence"] = confidence;
            return obj;
        }

        private static JObject Tr(string id, string translation)
        {
            return Entry(id, translation);
        }

        private static JObject Tr(string id, string translation, double confidence)
        {
            return Entry(id, translation, confidence);
        }

        private static JArray ValidTranslations()
        {
            var arr = new JArray();
            arr.Add(Tr("u_attack", "攻击"));
            arr.Add(Tr("u_colonist", "殖民者 {0} 已死亡。"));
            arr.Add(Tr("u_colour", "殖民者 [PAWN_nameDef] 的生命值为 <color=red>生命</color>。"));
            arr.Add(Tr("u_rule", "r_deityType->[name1] 的 [name2]"));
            arr.Add(Tr("u_caravan", "商队已经抵达。"));
            return arr;
        }

        private static JArray Reversed(JArray source)
        {
            var arr = new JArray();
            for (int i = source.Count - 1; i >= 0; i--) arr.Add(source[i]);
            return arr;
        }

        private static RcleItemOutcome Outcome(RcleParsedResponse parsed, string id)
        {
            return parsed.Items.First(o => o.UnitId == id);
        }

        /// <summary>Builds a valid response but replaces exactly one item's translation with <paramref name="replacement"/>.</summary>
        private static RcleParsedResponse ParseWithOverride(string id, JToken replacement, RcleBatchRequest request = null)
        {
            request = request ?? Request();
            var translations = new JArray();
            bool replaced = false;
            foreach (JToken token in ValidTranslations())
            {
                var obj = (JObject)token;
                if ((string)obj["id"] == id)
                {
                    obj = (JObject)obj.DeepClone();
                    obj["translation"] = replacement;
                    replaced = true;
                }
                translations.Add(obj);
            }
            Assert.True(replaced, "fixture id not found: " + id);
            return RcleResponseParser.Parse(Envelope(ProtocolFixtures.ParserBatchId, translations), request);
        }

        // ------------------------------------------------------------------
        // 基础解析与按 ID 对齐
        // ------------------------------------------------------------------

        [Fact]
        public void StandardJson_MapsTranslationsById_EvenWhenOrderIsReversed()
        {
            RcleBatchRequest request = Request();
            string raw = Envelope(ProtocolFixtures.ParserBatchId, Reversed(ValidTranslations()));

            RcleParsedResponse parsed = RcleResponseParser.Parse(raw, request);

            Assert.True(parsed.Parsed, parsed.Error);
            Assert.Null(parsed.Error);
            Assert.Equal(ProtocolFixtures.ParserBatchId, parsed.BatchId);
            Assert.Equal(5, parsed.Items.Count);
            Assert.Equal(request.Items.Select(i => i.Id).ToArray(), parsed.Items.Select(o => o.UnitId).ToArray());

            RcleItemOutcome attack = Outcome(parsed, "u_attack");
            Assert.Equal("攻击", attack.Translation);
            Assert.True(attack.Accepted);
            Assert.Empty(attack.Issues);
            Assert.Null(attack.Confidence);
            Assert.False(attack.Uncertain);

            RcleItemOutcome colonist = Outcome(parsed, "u_colonist");
            Assert.Equal("殖民者 {0} 已死亡。", colonist.Translation);
            Assert.True(colonist.Accepted, string.Join(",", colonist.Issues));
            Assert.Empty(colonist.Issues);

            RcleItemOutcome colour = Outcome(parsed, "u_colour");
            Assert.Equal("殖民者 [PAWN_nameDef] 的生命值为 <color=red>生命</color>。", colour.Translation);
            Assert.True(colour.Accepted, string.Join(",", colour.Issues));
            Assert.Empty(colour.Issues);

            RcleItemOutcome rule = Outcome(parsed, "u_rule");
            Assert.Equal("r_deityType->[name1] 的 [name2]", rule.Translation);
            Assert.True(rule.Accepted, string.Join(",", rule.Issues));
            Assert.Empty(rule.Issues);

            RcleItemOutcome caravan = Outcome(parsed, "u_caravan");
            Assert.Equal("商队已经抵达。", caravan.Translation);
            Assert.True(caravan.Accepted, string.Join(",", caravan.Issues));

            Assert.All(parsed.Items, o => { Assert.True(o.Accepted, o.UnitId + ": " + string.Join(",", o.Issues)); Assert.False(o.Uncertain); Assert.Null(o.UncertainReason); });
            Assert.Empty(parsed.GlossaryAdditions);
            Assert.Empty(parsed.Warnings);
        }

        [Theory]
        [InlineData("@@JSON@@")]
        [InlineData("```json\n@@JSON@@\n```")]
        [InlineData("```\n@@JSON@@\n```")]
        [InlineData("Here is the RCLE JSON response:\n@@JSON@@\nLet me know if you need anything else.")]
        [InlineData("Sure, here it is: ```json\n@@JSON@@\n``` Done.")]
        [InlineData("```json\n@@JSON@@")] // 未闭合的代码围栏
        [InlineData("\uFEFF```json\n@@JSON@@\n```")]
        public void MarkdownFencesAndExplanatoryText_AreAccepted(string template)
        {
            string raw = template.Replace("@@JSON@@", Envelope(ProtocolFixtures.ParserBatchId, Reversed(ValidTranslations())));

            RcleParsedResponse parsed = RcleResponseParser.Parse(raw, Request());

            Assert.True(parsed.Parsed, parsed.Error);
            Assert.Equal(5, parsed.Items.Count);
            Assert.All(parsed.Items, o => Assert.True(o.Accepted, o.UnitId + ": " + string.Join(",", o.Issues)));
            Assert.Equal("攻击", Outcome(parsed, "u_attack").Translation);
            Assert.Equal("r_deityType->[name1] 的 [name2]", Outcome(parsed, "u_rule").Translation);
        }

        [Fact]
        public void Utf8Bom_PrefixedRawJson_IsAccepted()
        {
            string raw = "\uFEFF" + Envelope(ProtocolFixtures.ParserBatchId, ValidTranslations());
            RcleParsedResponse parsed = RcleResponseParser.Parse(raw, Request());
            Assert.True(parsed.Parsed, parsed.Error);
            Assert.Equal(5, parsed.Items.Count(o => o.Accepted));
        }

        [Fact]
        public void MissingId_RejectsOnlyThatItem_OthersRemainAccepted()
        {
            var translations = new JArray();
            foreach (JToken token in ValidTranslations())
            {
                if ((string)token["id"] == "u_colonist") continue;
                translations.Add(token);
            }

            RcleParsedResponse parsed = RcleResponseParser.Parse(Envelope(ProtocolFixtures.ParserBatchId, translations), Request());

            Assert.True(parsed.Parsed, parsed.Error);
            Assert.Equal(5, parsed.Items.Count);
            RcleItemOutcome missing = Outcome(parsed, "u_colonist");
            Assert.False(missing.Accepted);
            Assert.Contains("missingFromResponse", missing.Issues);
            Assert.Null(missing.Translation);
            Assert.Null(missing.Confidence);
            foreach (string id in new[] { "u_attack", "u_colour", "u_rule", "u_caravan" })
            {
                Assert.True(Outcome(parsed, id).Accepted, id + ": " + string.Join(",", Outcome(parsed, id).Issues));
            }
        }

        [Fact]
        public void EmptyTranslationsArray_IsNotFatal_EveryItemIsMissingFromResponse()
        {
            RcleParsedResponse parsed = RcleResponseParser.Parse(Envelope(ProtocolFixtures.ParserBatchId, new JArray()), Request());

            Assert.True(parsed.Parsed, parsed.Error);
            Assert.Equal(5, parsed.Items.Count);
            Assert.All(parsed.Items, o =>
            {
                Assert.False(o.Accepted);
                Assert.Contains("missingFromResponse", o.Issues);
                Assert.Null(o.Translation);
            });
            Assert.Empty(parsed.Warnings);
        }

        [Fact]
        public void DuplicateId_InvalidatesEveryOccurrenceOfThatId_AndNeverPicksOne()
        {
            RcleBatchRequest request = Request();

            // 两个相同 id、不同译文：都不能被接受，也不得任取其一。
            JArray translations = ValidTranslations();
            translations.Add(Tr("u_caravan", "商队到来了。"));

            RcleParsedResponse parsed = RcleResponseParser.Parse(Envelope(ProtocolFixtures.ParserBatchId, translations), request);

            Assert.True(parsed.Parsed, parsed.Error);
            Assert.Equal(5, parsed.Items.Count);
            RcleItemOutcome duplicated = Outcome(parsed, "u_caravan");
            Assert.False(duplicated.Accepted);
            Assert.Contains("duplicateId", duplicated.Issues);
            Assert.Null(duplicated.Translation);
            Assert.Null(duplicated.Confidence);
            Assert.Contains(parsed.Warnings, w => w == "duplicateId:u_caravan");
            foreach (string id in new[] { "u_attack", "u_colonist", "u_colour", "u_rule" })
            {
                Assert.True(Outcome(parsed, id).Accepted, id + ": " + string.Join(",", Outcome(parsed, id).Issues));
            }

            // 即使重复出现的内容完全一致，该 id 仍整体无效。
            JArray identical = ValidTranslations();
            identical.Add(Tr("u_attack", "攻击"));
            RcleParsedResponse parsed2 = RcleResponseParser.Parse(Envelope(ProtocolFixtures.ParserBatchId, identical), request);
            Assert.True(parsed2.Parsed, parsed2.Error);
            RcleItemOutcome attack = Outcome(parsed2, "u_attack");
            Assert.False(attack.Accepted);
            Assert.Contains("duplicateId", attack.Issues);
            Assert.Null(attack.Translation);
        }

        [Fact]
        public void UnknownExtraId_IsOnlyAWarning_ValidItemsUnaffected()
        {
            JArray translations = ValidTranslations();
            translations.Add(Tr("u_not_in_request", "多余的译文"));

            RcleParsedResponse parsed = RcleResponseParser.Parse(Envelope(ProtocolFixtures.ParserBatchId, translations), Request());

            Assert.True(parsed.Parsed, parsed.Error);
            Assert.Equal(5, parsed.Items.Count);
            Assert.All(parsed.Items, o => Assert.True(o.Accepted, o.UnitId + ": " + string.Join(",", o.Issues)));
            Assert.Contains(parsed.Warnings, w => w == "unknownId:u_not_in_request");
            Assert.Single(parsed.Warnings);
            Assert.DoesNotContain(parsed.Items, o => o.UnitId == "u_not_in_request");
        }

        // ------------------------------------------------------------------
        // 条目级结构校验
        // ------------------------------------------------------------------

        [Fact]
        public void InvalidTranslationShapes_ProduceSpecificIssues()
        {
            var translations = new JArray();
            translations.Add(Entry("u_attack", 123, 0.4));                          // 数字：translationNotString
            translations.Add(new JObject { ["id"] = "u_colonist" });                 // 缺字段：missingTranslation
            var nullTranslation = new JObject { ["id"] = "u_colour" };
            nullTranslation["translation"] = JValue.CreateNull();                    // 显式 null
            translations.Add(nullTranslation);
            translations.Add(Tr("u_rule", "   "));                                   // 空白字符串：交给 validator
            translations.Add(Tr("u_caravan", "商队已经抵达。"));
            // 无 id 的条目：只警告并忽略。
            var noId = new JObject { ["translation"] = "无主译文" };
            translations.Add(noId);

            RcleParsedResponse parsed = RcleResponseParser.Parse(Envelope(ProtocolFixtures.ParserBatchId, translations), Request());

            Assert.True(parsed.Parsed, parsed.Error);

            RcleItemOutcome attack = Outcome(parsed, "u_attack");
            Assert.False(attack.Accepted);
            Assert.Contains("translationNotString", attack.Issues);
            Assert.Null(attack.Translation);
            Assert.Equal(0.4, attack.Confidence.Value, 6);

            RcleItemOutcome colonist = Outcome(parsed, "u_colonist");
            Assert.False(colonist.Accepted);
            Assert.Contains("missingTranslation", colonist.Issues);
            Assert.Null(colonist.Translation);

            RcleItemOutcome colour = Outcome(parsed, "u_colour");
            Assert.False(colour.Accepted);
            Assert.Contains("missingTranslation", colour.Issues);
            Assert.Contains("translationNotString", colour.Issues);
            Assert.Null(colour.Translation);

            RcleItemOutcome rule = Outcome(parsed, "u_rule");
            Assert.False(rule.Accepted);
            Assert.Contains("emptyTranslation", rule.Issues);
            Assert.Equal("   ", rule.Translation);

            Assert.True(Outcome(parsed, "u_caravan").Accepted, string.Join(",", Outcome(parsed, "u_caravan").Issues));
            Assert.Contains(parsed.Warnings, w => w.StartsWith("translationIdMissing:", StringComparison.Ordinal));
        }

        [Fact]
        public void Confidence_IsClampedToZeroOne_AndNonNumericBecomesNull()
        {
            var translations = new JArray();
            translations.Add(Entry("u_attack", "攻击", 1.7));
            translations.Add(Entry("u_colonist", "殖民者 {0} 已死亡。", -0.25));
            translations.Add(Entry("u_colour", "殖民者 [PAWN_nameDef] 的生命值为 <color=red>生命</color>。", "0.5"));
            translations.Add(Tr("u_rule", "r_deityType->[name1] 的 [name2]"));
            translations.Add(Tr("u_caravan", "商队已经抵达。", 0.87));

            RcleParsedResponse parsed = RcleResponseParser.Parse(Envelope(ProtocolFixtures.ParserBatchId, translations), Request());

            Assert.True(parsed.Parsed, parsed.Error);
            Assert.Equal(1.0, Outcome(parsed, "u_attack").Confidence.Value, 6);
            Assert.Equal(0.0, Outcome(parsed, "u_colonist").Confidence.Value, 6);
            Assert.Null(Outcome(parsed, "u_colour").Confidence);
            Assert.Null(Outcome(parsed, "u_rule").Confidence);
            Assert.Equal(0.87, Outcome(parsed, "u_caravan").Confidence.Value, 6);
            Assert.All(parsed.Items, o => Assert.True(o.Accepted, o.UnitId + ": " + string.Join(",", o.Issues)));
        }

        [Fact]
        public void NonObjectEntriesAndInvalidIds_AreWarnedAndIgnored()
        {
            var translations = new JArray();
            translations.Add("not an object");
            translations.Add(Tr("u_attack", "攻击"));
            translations.Add(new JObject { ["translation"] = "缺少 id" });
            translations.Add(new JObject { ["id"] = 42, ["translation"] = "数字 id" });
            translations.Add(Tr("", "空 id"));
            translations.Add(Tr("u_colonist", "殖民者 {0} 已死亡。"));

            RcleParsedResponse parsed = RcleResponseParser.Parse(Envelope(ProtocolFixtures.ParserBatchId, translations), Request());

            Assert.True(parsed.Parsed, parsed.Error);
            Assert.Equal(5, parsed.Items.Count);
            Assert.True(Outcome(parsed, "u_attack").Accepted);
            Assert.True(Outcome(parsed, "u_colonist").Accepted);
            Assert.Contains("missingFromResponse", Outcome(parsed, "u_colour").Issues);
            Assert.Contains(parsed.Warnings, w => w.StartsWith("invalidTranslationEntry:", StringComparison.Ordinal));
            Assert.Contains(parsed.Warnings, w => w.StartsWith("translationIdMissing:", StringComparison.Ordinal));
            Assert.Contains(parsed.Warnings, w => w.StartsWith("translationIdNotString:", StringComparison.Ordinal));
            Assert.Contains(parsed.Warnings, w => w.StartsWith("translationIdEmpty:", StringComparison.Ordinal));
        }

        // ------------------------------------------------------------------
        // 致命结构错误：Parsed=false 且 Error 非空，不产生部分接受
        // ------------------------------------------------------------------

        [Fact]
        public void BatchIdMismatchOrMissing_IsFatal()
        {
            RcleBatchRequest request = Request();

            RcleParsedResponse mismatch = RcleResponseParser.Parse(Envelope("batch_wrong", ValidTranslations()), request);
            Assert.False(mismatch.Parsed);
            Assert.Equal("batchIdMismatch", mismatch.Error);
            Assert.Empty(mismatch.Items);
            Assert.Empty(mismatch.GlossaryAdditions);
            Assert.Equal("batch_wrong", mismatch.BatchId);
            Assert.NotEmpty(mismatch.Warnings);

            RcleParsedResponse caseMismatch = RcleResponseParser.Parse(
                Envelope(ProtocolFixtures.ParserBatchId.ToUpperInvariant(), ValidTranslations()), request);
            Assert.False(caseMismatch.Parsed);
            Assert.Equal("batchIdMismatch", caseMismatch.Error);
            Assert.Empty(caseMismatch.Items);

            var missingRoot = new JObject();
            missingRoot["translations"] = ValidTranslations();
            RcleParsedResponse missing = RcleResponseParser.Parse(missingRoot.ToString(Formatting.None), request);
            Assert.False(missing.Parsed);
            Assert.Equal("batchIdMismatch", missing.Error);
            Assert.Contains("batchIdMissing", missing.Warnings);
            Assert.Empty(missing.Items);

            var numericRoot = new JObject();
            numericRoot["batchId"] = 42;
            numericRoot["translations"] = ValidTranslations();
            RcleParsedResponse numeric = RcleResponseParser.Parse(numericRoot.ToString(Formatting.None), request);
            Assert.False(numeric.Parsed);
            Assert.Equal("batchIdMismatch", numeric.Error);
            Assert.Contains("batchIdNotString", numeric.Warnings);
            Assert.Empty(numeric.Items);
        }

        [Fact]
        public void MissingOrNonArrayTranslations_IsFatal()
        {
            RcleBatchRequest request = Request();

            var missingRoot = new JObject();
            missingRoot["batchId"] = ProtocolFixtures.ParserBatchId;
            RcleParsedResponse missing = RcleResponseParser.Parse(missingRoot.ToString(Formatting.None), request);
            Assert.False(missing.Parsed);
            Assert.Equal("missingTranslations", missing.Error);
            Assert.Empty(missing.Items);

            var wrongTypeRoot = new JObject();
            wrongTypeRoot["batchId"] = ProtocolFixtures.ParserBatchId;
            wrongTypeRoot["translations"] = "not-an-array";
            RcleParsedResponse wrongType = RcleResponseParser.Parse(wrongTypeRoot.ToString(Formatting.None), request);
            Assert.False(wrongType.Parsed);
            Assert.Equal("missingTranslations", wrongType.Error);
            Assert.Empty(wrongType.Items);

            var nullRoot = new JObject();
            nullRoot["batchId"] = ProtocolFixtures.ParserBatchId;
            nullRoot["translations"] = JValue.CreateNull();
            RcleParsedResponse nullValue = RcleResponseParser.Parse(nullRoot.ToString(Formatting.None), request);
            Assert.False(nullValue.Parsed);
            Assert.Equal("missingTranslations", nullValue.Error);
            Assert.Empty(nullValue.Items);
        }

        [Fact]
        public void NullBlankAndGarbage_ReturnFailureWithNonEmptyError_WithoutThrowing()
        {
            RcleBatchRequest request = Request();

            foreach (string raw in new[] { null, "", "   \n\t ", "\uFEFF" })
            {
                RcleParsedResponse parsed = RcleResponseParser.Parse(raw, request);
                Assert.False(parsed.Parsed);
                Assert.False(string.IsNullOrEmpty(parsed.Error));
                Assert.Empty(parsed.Items);
            }

            foreach (string raw in new[] { "I am sorry, I cannot translate this.", "no braces at all", "```json\nnot json at all\n```", "{ this is not json }" })
            {
                RcleParsedResponse parsed = RcleResponseParser.Parse(raw, request);
                Assert.False(parsed.Parsed);
                Assert.StartsWith("invalidJson", parsed.Error);
                Assert.Empty(parsed.Items);
            }
        }

        [Fact]
        public void TopLevelArray_IsRejectedAsNotAnObject()
        {
            string arrayRaw = "[" + Envelope(ProtocolFixtures.ParserBatchId, ValidTranslations()) + "]";
            RcleParsedResponse parsed = RcleResponseParser.Parse(arrayRaw, Request());
            Assert.False(parsed.Parsed);
            Assert.StartsWith("invalidJson", parsed.Error);
            Assert.Contains("topLevelNotObject", parsed.Error);
            Assert.Empty(parsed.Items);
        }

        [Fact]
        public void NullRequestOrMissingBatchInfo_ReturnsFailureWithoutThrowing()
        {
            string valid = Envelope(ProtocolFixtures.ParserBatchId, ValidTranslations());

            RcleParsedResponse noRequest = RcleResponseParser.Parse(valid, null);
            Assert.False(noRequest.Parsed);
            Assert.False(string.IsNullOrEmpty(noRequest.Error));

            RcleBatchRequest broken = Request();
            broken.TranslationBatch = null;
            RcleParsedResponse noBatch = RcleResponseParser.Parse(valid, broken);
            Assert.False(noBatch.Parsed);
            Assert.False(string.IsNullOrEmpty(noBatch.Error));
        }

        // ------------------------------------------------------------------
        // 特殊标记保护：全部走 RcleTextValidator
        // ------------------------------------------------------------------

        [Fact]
        public void MissingFormatPlaceholder_IsRejectedWithBracketAndFormatIssues()
        {
            RcleParsedResponse parsed = ParseWithOverride("u_colonist", "殖民者已死亡。");
            Assert.True(parsed.Parsed, parsed.Error);
            RcleItemOutcome o = Outcome(parsed, "u_colonist");
            Assert.False(o.Accepted);
            Assert.Contains("bracketTokenMissing:{0}", o.Issues);
            Assert.Contains(o.Issues, i => i.StartsWith("formatArgumentMissing:", StringComparison.Ordinal));
            Assert.True(Outcome(parsed, "u_attack").Accepted);
        }

        [Fact]
        public void MissingBracketVariable_IsRejected()
        {
            RcleParsedResponse parsed = ParseWithOverride("u_colour", "殖民者 的生命值为 <color=red>生命</color>。");
            Assert.True(parsed.Parsed, parsed.Error);
            RcleItemOutcome o = Outcome(parsed, "u_colour");
            Assert.False(o.Accepted);
            Assert.Contains("bracketTokenMissing:[PAWN_nameDef]", o.Issues);
        }

        [Fact]
        public void MissingXmlTags_AreRejected()
        {
            RcleParsedResponse parsed = ParseWithOverride("u_colour", "殖民者 [PAWN_nameDef] 的生命值为 生命。");
            Assert.True(parsed.Parsed, parsed.Error);
            RcleItemOutcome o = Outcome(parsed, "u_colour");
            Assert.False(o.Accepted);
            Assert.Contains("xmlTagMissing:<color=red>", o.Issues);
            Assert.Contains("xmlTagMissing:</color>", o.Issues);
        }

        [Fact]
        public void UnbalancedXmlTag_IsRejected()
        {
            RcleParsedResponse parsed = ParseWithOverride("u_colour", "殖民者 [PAWN_nameDef] 的生命值为 <color=red>生命。");
            Assert.True(parsed.Parsed, parsed.Error);
            RcleItemOutcome o = Outcome(parsed, "u_colour");
            Assert.False(o.Accepted);
            Assert.Contains("xmlTagNotBalanced", o.Issues);
        }

        [Fact]
        public void UnexpectedExtraPlaceholder_IsRejected()
        {
            RcleParsedResponse parsed = ParseWithOverride("u_colonist", "殖民者 {0} 和 {1} 已死亡。");
            Assert.True(parsed.Parsed, parsed.Error);
            RcleItemOutcome o = Outcome(parsed, "u_colonist");
            Assert.False(o.Accepted);
            Assert.Contains("bracketTokenUnexpected:{1}", o.Issues);
            Assert.Contains(o.Issues, i => i.StartsWith("formatArgumentUnexpected:", StringComparison.Ordinal));
        }

        [Fact]
        public void LostRulePackPrefix_IsRejected()
        {
            RcleParsedResponse parsed = ParseWithOverride("u_rule", "[name1] 的 [name2]");
            Assert.True(parsed.Parsed, parsed.Error);
            RcleItemOutcome o = Outcome(parsed, "u_rule");
            Assert.False(o.Accepted);
            Assert.Contains("rulePrefixMissing:r_deityType->", o.Issues);
        }

        [Fact]
        public void ValidProtectedSyntax_IsAccepted_WithNoIssues()
        {
            RcleParsedResponse parsed = RcleResponseParser.Parse(Envelope(ProtocolFixtures.ParserBatchId, ValidTranslations()), Request());
            Assert.True(parsed.Parsed, parsed.Error);
            foreach (string id in new[] { "u_colonist", "u_colour", "u_rule" })
            {
                RcleItemOutcome o = Outcome(parsed, id);
                Assert.True(o.Accepted, id + ": " + string.Join(",", o.Issues));
                Assert.Empty(o.Issues);
            }
        }

        [Fact]
        public void LooksUntranslated_IsAcceptedButKeepsInformationalIssue()
        {
            RcleParsedResponse parsed = ParseWithOverride("u_attack", "Attack");
            Assert.True(parsed.Parsed, parsed.Error);
            RcleItemOutcome o = Outcome(parsed, "u_attack");
            Assert.True(o.Accepted);
            Assert.Equal("Attack", o.Translation);
            Assert.Contains("looksUntranslated", o.Issues);

            // 正常专名/短源文原样返回：接受并保留提示，不判失败。
            RcleParsedResponse parsed2 = ParseWithOverride("u_caravan", "The caravan has arrived.");
            RcleItemOutcome o2 = Outcome(parsed2, "u_caravan");
            Assert.True(o2.Accepted);
            Assert.Contains("looksUntranslated", o2.Issues);
        }

        [Fact]
        public void SourceWithNoTranslatableLanguage_ReturnedUnchanged_IsAcceptedWithoutHints()
        {
            var units = new List<TranslationUnit> { ProtocolFixtures.MakeUnit("u_number", "12345") };
            RcleBatchRequest request = ProtocolFixtures.MakeParserRequest(units);
            var translations = new JArray();
            translations.Add(Tr("u_number", "12345"));

            RcleParsedResponse parsed = RcleResponseParser.Parse(Envelope(ProtocolFixtures.ParserBatchId, translations), request);

            Assert.True(parsed.Parsed, parsed.Error);
            Assert.Single(parsed.Items);
            RcleItemOutcome o = parsed.Items[0];
            Assert.True(o.Accepted);
            Assert.Empty(o.Issues);
            Assert.Equal("12345", o.Translation);
        }

        // ------------------------------------------------------------------
        // 截断 / 尾逗号 / 原始控制符修复
        // ------------------------------------------------------------------

        [Fact]
        public void TruncatedJson_MissingClosingBrackets_IsRepairedAndParsed()
        {
            var translations = new JArray();
            translations.Add(Tr("u_attack", "攻击"));
            translations.Add(Tr("u_colonist", "殖民者 {0} 已死亡。"));
            string full = Envelope(ProtocolFixtures.ParserBatchId, translations);
            Assert.EndsWith("}]}", full);
            string truncated = full.Substring(0, full.Length - 3);

            RcleParsedResponse parsed = RcleResponseParser.Parse(truncated, Request());

            Assert.True(parsed.Parsed, parsed.Error);
            Assert.Equal(ProtocolFixtures.ParserBatchId, parsed.BatchId);
            Assert.Equal(5, parsed.Items.Count);
            Assert.True(Outcome(parsed, "u_attack").Accepted, string.Join(",", Outcome(parsed, "u_attack").Issues));
            Assert.Equal("攻击", Outcome(parsed, "u_attack").Translation);
            Assert.True(Outcome(parsed, "u_colonist").Accepted, string.Join(",", Outcome(parsed, "u_colonist").Issues));
            Assert.Equal("殖民者 {0} 已死亡。", Outcome(parsed, "u_colonist").Translation);
            // 被截掉的后三个 item 没有被伪造：标记 missingFromResponse。
            foreach (string id in new[] { "u_colour", "u_rule", "u_caravan" })
            {
                RcleItemOutcome missing = Outcome(parsed, id);
                Assert.False(missing.Accepted);
                Assert.Contains("missingFromResponse", missing.Issues);
            }
        }

        [Fact]
        public void TrailingCommas_AreRemovedBeforeParsing()
        {
            string raw = "{\"batchId\":\"" + ProtocolFixtures.ParserBatchId + "\",\"translations\":["
                + Tr("u_attack", "攻击").ToString(Formatting.None) + ","
                + Tr("u_colonist", "殖民者 {0} 已死亡。").ToString(Formatting.None) + ",],}";

            RcleParsedResponse parsed = RcleResponseParser.Parse(raw, Request());

            Assert.True(parsed.Parsed, parsed.Error);
            Assert.True(Outcome(parsed, "u_attack").Accepted, string.Join(",", Outcome(parsed, "u_attack").Issues));
            Assert.True(Outcome(parsed, "u_colonist").Accepted, string.Join(",", Outcome(parsed, "u_colonist").Issues));
            Assert.Equal(5, parsed.Items.Count);
        }

        [Fact]
        public void TruncatedJson_UnrepairableOrCutInsideString_ReturnsInvalidJson()
        {
            RcleBatchRequest request = Request();

            string cutAfterColon = "{\"batchId\":\"" + ProtocolFixtures.ParserBatchId + "\",\"translations\":[{\"id\":\"u_attack\",\"translation\":";
            RcleParsedResponse parsed = RcleResponseParser.Parse(cutAfterColon, request);
            Assert.False(parsed.Parsed);
            Assert.StartsWith("invalidJson", parsed.Error);
            Assert.Empty(parsed.Items);

            // 在字符串内部截断：不补引号，避免把半截译文当合法结果。
            string full = Envelope(ProtocolFixtures.ParserBatchId, ValidTranslations());
            int cutAt = full.IndexOf("商队", StringComparison.Ordinal);
            Assert.True(cutAt > 0);
            string cutInsideString = full.Substring(0, cutAt + 2);
            RcleParsedResponse parsed2 = RcleResponseParser.Parse(cutInsideString, request);
            Assert.False(parsed2.Parsed);
            Assert.StartsWith("invalidJson", parsed2.Error);
            Assert.Empty(parsed2.Items);
        }

        [Fact]
        public void RawNewlineInsideJsonString_IsEscapedAndParsed()
        {
            // 字符串字面量里的真实换行在 JSON 中非法：修复器把它转为 \n 转义。
            string raw = "{\"batchId\":\"" + ProtocolFixtures.ParserBatchId + "\",\"translations\":[{\"id\":\"u_colonist\",\"translation\":\"殖民者\n{0} 已死亡。\"}]}";

            RcleParsedResponse parsed = RcleResponseParser.Parse(raw, Request());

            Assert.True(parsed.Parsed, parsed.Error);
            RcleItemOutcome o = Outcome(parsed, "u_colonist");
            Assert.True(o.Accepted, string.Join(",", o.Issues));
            Assert.Equal("殖民者\n{0} 已死亡。", o.Translation);
            Assert.Contains("\n", o.Translation);
            Assert.Contains("missingFromResponse", Outcome(parsed, "u_attack").Issues);
        }

        // ------------------------------------------------------------------
        // TryExtractJsonObject 直接测试
        // ------------------------------------------------------------------

        [Fact]
        public void TryExtractJsonObject_SlicesBracesStringsEscapesAndNestedObjects()
        {
            var obj = new JObject();
            obj["text"] = "say \"}\" then \\ { } done";
            var nested = new JObject();
            nested["a"] = 1;
            nested["b"] = new JArray { "x", "}" };
            obj["nested"] = nested;
            string json = obj.ToString(Formatting.None);

            string extracted;
            string error;

            Assert.True(RcleResponseParser.TryExtractJsonObject("prefix " + json + " suffix", out extracted, out error));
            Assert.Equal(json, extracted);
            Assert.Null(error);

            Assert.True(RcleResponseParser.TryExtractJsonObject("```json\n" + json + "\n```", out extracted, out error));
            Assert.Equal(json, extracted);

            Assert.True(RcleResponseParser.TryExtractJsonObject("Here you go:\n" + json + "\nThanks {not a json object}", out extracted, out error));
            Assert.Equal(json, extracted);

            // 说明文字里先出现一个伪对象：跳过它，继续找到真正的 JSON。
            Assert.True(RcleResponseParser.TryExtractJsonObject("My notes: {not json}.\n" + json + "\nEnd.", out extracted, out error));
            Assert.Equal(json, extracted);
        }

        [Fact]
        public void TryExtractJsonObject_ReturnsPartialCandidateForTruncatedObject()
        {
            string full = Envelope(ProtocolFixtures.ParserBatchId, ValidTranslations());
            string truncated = full.Substring(0, full.Length - 3);

            string extracted;
            string error;
            Assert.True(RcleResponseParser.TryExtractJsonObject(truncated, out extracted, out error));
            Assert.Equal(truncated, extracted);
            Assert.Null(error);
        }

        [Fact]
        public void TryExtractJsonObject_ReturnsFalseForNullNoBraceAndTopLevelArray()
        {
            string extracted;
            string error;

            Assert.False(RcleResponseParser.TryExtractJsonObject(null, out extracted, out error));
            Assert.Null(extracted);
            Assert.False(string.IsNullOrEmpty(error));

            Assert.False(RcleResponseParser.TryExtractJsonObject("no json here", out extracted, out error));
            Assert.Null(extracted);
            Assert.False(string.IsNullOrEmpty(error));

            string arrayRaw = "[" + Envelope(ProtocolFixtures.ParserBatchId, ValidTranslations()) + "]";
            Assert.False(RcleResponseParser.TryExtractJsonObject(arrayRaw, out extracted, out error));
            Assert.Null(extracted);
            Assert.Contains("topLevelNotObject", error);
        }

        // ------------------------------------------------------------------
        // glossaryAdditions 清洗
        // ------------------------------------------------------------------

        [Fact]
        public void GlossaryAdditions_AreCleaned_TruncatedFieldsNormalized_InvalidEntriesSkipped()
        {
            var additions = new JArray();

            var full = new JObject();
            full["sourceTerm"] = "  Knight ";
            full["targetTerm"] = " 骑士 ";
            full["senseId"] = " knight_rank ";
            full["definition"] = " A mounted warrior. ";
            full["domain"] = " military ";
            full["usageCondition"] = " For a noble warrior. ";
            full["examples"] = new JArray(" a knight ", 7, "", "b");
            full["confidence"] = 1.4;
            full["sourceEvidence"] = new JArray(" Defs/Knight.xml ", 5, " ");
            additions.Add(full);

            additions.Add(new JObject { ["sourceTerm"] = "   ", ["targetTerm"] = "空源", ["senseId"] = "empty_source" });
            additions.Add(new JObject { ["sourceTerm"] = "NoTarget", ["senseId"] = "no_target" });
            additions.Add(new JObject { ["sourceTerm"] = "Minimal", ["targetTerm"] = "最小" });
            additions.Add("not an object");

            var conflicting = new JObject();
            conflicting["sourceTerm"] = "Knight";
            conflicting["targetTerm"] = "武士";
            conflicting["senseId"] = "knight_rank";
            conflicting["confidence"] = 0.75;
            additions.Add(conflicting);

            RcleParsedResponse parsed = RcleResponseParser.Parse(
                Envelope(ProtocolFixtures.ParserBatchId, ValidTranslations(), additions), Request());

            Assert.True(parsed.Parsed, parsed.Error);
            Assert.All(parsed.Items, o => Assert.True(o.Accepted, o.UnitId + ": " + string.Join(",", o.Issues)));
            Assert.Equal(3, parsed.GlossaryAdditions.Count);

            GlossaryAddition first = parsed.GlossaryAdditions[0];
            Assert.Equal("Knight", first.SourceTerm);
            Assert.Equal("骑士", first.TargetTerm);
            Assert.Equal("knight_rank", first.SenseId);
            Assert.Equal("A mounted warrior.", first.Definition);
            Assert.Equal("military", first.Domain);
            Assert.Equal("For a noble warrior.", first.UsageCondition);
            Assert.Equal(new[] { "a knight", "b" }, first.Examples.ToArray());
            Assert.Equal(new[] { "Defs/Knight.xml" }, first.SourceEvidence.ToArray());
            Assert.Equal(1.0, first.Confidence, 6);

            GlossaryAddition minimal = parsed.GlossaryAdditions[1];
            Assert.Equal("Minimal", minimal.SourceTerm);
            Assert.Equal("最小", minimal.TargetTerm);
            Assert.Equal("", minimal.SenseId);
            Assert.Equal("", minimal.Definition);
            Assert.Equal("", minimal.Domain);
            Assert.Equal("", minimal.UsageCondition);
            Assert.NotNull(minimal.Examples);
            Assert.Empty(minimal.Examples);
            Assert.NotNull(minimal.SourceEvidence);
            Assert.Empty(minimal.SourceEvidence);
            Assert.Equal(0.0, minimal.Confidence, 6);

            // 解析器不做冲突判定：与锁定术语冲突的提案原样返回，由 glossary engine 记录冲突。
            GlossaryAddition conflict = parsed.GlossaryAdditions[2];
            Assert.Equal("Knight", conflict.SourceTerm);
            Assert.Equal("武士", conflict.TargetTerm);
            Assert.Equal("knight_rank", conflict.SenseId);
            Assert.Equal(0.75, conflict.Confidence, 6);
            // 请求本身未被解析器改动：锁定术语仍是 骑士。
            Assert.Equal("骑士", Request().Glossary.Terms.First(t => t.SenseId == "knight_rank").TargetTerm);

            Assert.Equal(3, parsed.Warnings.Count(w => w.StartsWith("invalidGlossaryAddition:", StringComparison.Ordinal)));
            Assert.Contains("invalidGlossaryAddition:1:missingSourceTerm", parsed.Warnings);
            Assert.Contains("invalidGlossaryAddition:2:missingTargetTerm", parsed.Warnings);
            Assert.Contains("invalidGlossaryAddition:4:notObject", parsed.Warnings);
        }

        [Fact]
        public void GlossaryAdditions_MissingNullOrWrongType_AreNonFatal()
        {
            RcleBatchRequest request = Request();

            RcleParsedResponse absent = RcleResponseParser.Parse(Envelope(ProtocolFixtures.ParserBatchId, ValidTranslations()), request);
            Assert.True(absent.Parsed, absent.Error);
            Assert.NotNull(absent.GlossaryAdditions);
            Assert.Empty(absent.GlossaryAdditions);

            var nullRoot = JObject.Parse(Envelope(ProtocolFixtures.ParserBatchId, ValidTranslations()));
            nullRoot["glossaryAdditions"] = JValue.CreateNull();
            RcleParsedResponse nullValue = RcleResponseParser.Parse(nullRoot.ToString(Formatting.None), request);
            Assert.True(nullValue.Parsed, nullValue.Error);
            Assert.Empty(nullValue.GlossaryAdditions);

            var wrongRoot = JObject.Parse(Envelope(ProtocolFixtures.ParserBatchId, ValidTranslations()));
            wrongRoot["glossaryAdditions"] = "oops";
            RcleParsedResponse wrongType = RcleResponseParser.Parse(wrongRoot.ToString(Formatting.None), request);
            Assert.True(wrongType.Parsed, wrongType.Error);
            Assert.Empty(wrongType.GlossaryAdditions);
            Assert.Contains("invalidGlossaryAdditions", wrongType.Warnings);
            Assert.Equal(5, wrongType.Items.Count(o => o.Accepted));
        }

        // ------------------------------------------------------------------
        // uncertainItems
        // ------------------------------------------------------------------

        [Fact]
        public void UncertainItems_MarkOutcomes_ButDoNotOverrideValidationOrAcceptance()
        {
            var translations = new JArray();
            translations.Add(Tr("u_attack", "攻击"));
            translations.Add(Tr("u_colonist", "殖民者已死亡。")); // 缺 {0}：校验失败
            translations.Add(Tr("u_colour", "殖民者 [PAWN_nameDef] 的生命值为 <color=red>生命</color>。"));
            translations.Add(Tr("u_rule", "r_deityType->[name1] 的 [name2]"));
            translations.Add(Tr("u_caravan", "商队已经抵达。"));

            var uncertain = new JArray();
            uncertain.Add(new JObject { ["id"] = "u_caravan", ["reason"] = "Ambiguous tone in the source." });
            uncertain.Add(new JObject { ["id"] = "u_colonist", ["reason"] = "Unsure where the placeholder belongs." });
            uncertain.Add(new JObject { ["id"] = "u_ghost", ["reason"] = "Unknown id." });
            uncertain.Add(new JObject { ["id"] = "u_attack" }); // 无 reason -> 空串

            RcleParsedResponse parsed = RcleResponseParser.Parse(
                Envelope(ProtocolFixtures.ParserBatchId, translations, null, uncertain), Request());

            Assert.True(parsed.Parsed, parsed.Error);

            RcleItemOutcome caravan = Outcome(parsed, "u_caravan");
            Assert.True(caravan.Accepted);
            Assert.True(caravan.Uncertain);
            Assert.Equal("Ambiguous tone in the source.", caravan.UncertainReason);

            RcleItemOutcome colonist = Outcome(parsed, "u_colonist");
            Assert.False(colonist.Accepted);
            Assert.Contains("bracketTokenMissing:{0}", colonist.Issues);
            Assert.True(colonist.Uncertain);
            Assert.Equal("Unsure where the placeholder belongs.", colonist.UncertainReason);

            RcleItemOutcome attack = Outcome(parsed, "u_attack");
            Assert.True(attack.Accepted);
            Assert.True(attack.Uncertain);
            Assert.Equal("", attack.UncertainReason);

            RcleItemOutcome colour = Outcome(parsed, "u_colour");
            Assert.True(colour.Accepted);
            Assert.False(colour.Uncertain);
            Assert.Null(colour.UncertainReason);

            Assert.Contains("unknownUncertainId:u_ghost", parsed.Warnings);
            Assert.Equal(5, parsed.Items.Count);
        }

        [Fact]
        public void UncertainItems_MissingNullOrWrongType_AreNonFatal()
        {
            RcleBatchRequest request = Request();

            RcleParsedResponse absent = RcleResponseParser.Parse(Envelope(ProtocolFixtures.ParserBatchId, ValidTranslations()), request);
            Assert.True(absent.Parsed, absent.Error);
            Assert.All(absent.Items, o => Assert.False(o.Uncertain));

            var wrongRoot = JObject.Parse(Envelope(ProtocolFixtures.ParserBatchId, ValidTranslations()));
            wrongRoot["uncertainItems"] = new JObject { ["id"] = "u_attack", ["reason"] = "shape is wrong" };
            RcleParsedResponse wrongType = RcleResponseParser.Parse(wrongRoot.ToString(Formatting.None), request);
            Assert.True(wrongType.Parsed, wrongType.Error);
            Assert.Contains("invalidUncertainItems", wrongType.Warnings);
            Assert.All(wrongType.Items, o => Assert.False(o.Uncertain));
            Assert.Equal(5, wrongType.Items.Count(o => o.Accepted));
        }
    }
}
