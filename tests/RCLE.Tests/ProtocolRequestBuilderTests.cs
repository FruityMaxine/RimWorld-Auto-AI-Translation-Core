// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Rcle.Core.Models;
using Rcle.Core.Protocol;
using Rcle.Core.Util;
using Xunit;

namespace Rcle.Tests
{
    public class ProtocolRequestBuilderTests
    {
        [Fact]
        public void Build_MapsProjectModGlossaryBatchAndItems()
        {
            ModProfile profile = ProtocolFixtures.MedievalProfile();
            List<GlossaryTerm> selected = ProtocolFixtures.SelectedTerms();
            GlossaryDocument glossary = ProtocolFixtures.MakeGlossary(ProtocolFixtures.MedievalPackageId, 4, selected);
            List<TranslationUnit> units = ProtocolFixtures.MakeRequestUnits();

            var builder = new RcleRequestBuilder("My Modpack", "zh-CN");
            RcleBatchRequest request = builder.Build(profile, glossary, selected, units, "batch_test_001", 2, 7, false);

            Assert.Equal("rcle.batch.v1", request.ProtocolVersion);
            Assert.Equal("My Modpack", request.Project.Name);
            Assert.Equal("zh-CN", request.Project.DefaultTargetLanguage);
            Assert.NotNull(request.TargetLanguage);
            Assert.Equal("zh-CN", request.TargetLanguage.Code);

            Assert.Equal(profile.PackageId, request.Mod.PackageId);
            Assert.Equal(profile.ModName, request.Mod.Name);
            Assert.Equal(profile.Author, request.Mod.Author);
            Assert.Equal(profile.ModVersion, request.Mod.ModVersion);
            Assert.Equal(profile.WorkshopId, request.Mod.WorkshopId);
            Assert.NotNull(request.Mod.Profile);
            Assert.Same(profile, request.Mod.Profile);

            Assert.Equal(4, request.Glossary.Version);
            Assert.Equal("mod:" + profile.PackageId, request.Glossary.Scope);
            // 选中 5 条，其中 OldTerm 为 Deprecated：仅它被过滤，其余保持原顺序。
            Assert.Equal(4, request.Glossary.Terms.Count);
            Assert.Equal(new[] { "order_command", "order_trade", "knight_rank", "zorblax_being" },
                request.Glossary.Terms.Select(t => t.SenseId).ToArray());

            Assert.Equal("batch_test_001", request.TranslationBatch.BatchId);
            Assert.Equal(2, request.TranslationBatch.BatchIndex);
            Assert.Equal(7, request.TranslationBatch.TotalBatches);
            Assert.False(request.TranslationBatch.IsFinal);

            Assert.Equal(4, request.Items.Count);
            Assert.Equal(new[] { "u_order_cmd", "u_order_trade", "u_knight", "u_plain" }, request.Items.Select(i => i.Id).ToArray());
            for (int i = 0; i < units.Count; i++)
            {
                Assert.Equal(units[i].Id, request.Items[i].Id);
                Assert.Equal(units[i].SourceText, request.Items[i].SourceText);
                Assert.Equal(units[i].SourceKind, request.Items[i].SourceKind);
                Assert.Equal(units[i].DefType, request.Items[i].DefType);
                Assert.Equal(units[i].DefName, request.Items[i].DefName);
                Assert.Equal(units[i].Field, request.Items[i].Field);
                Assert.Equal(units[i].FieldPath, request.Items[i].FieldPath);
                Assert.Equal(units[i].SourceFile, request.Items[i].SourceFile);
                Assert.Equal(units[i].SurroundingContext, request.Items[i].SurroundingContext);
                Assert.Equal(units[i].ParentDef, request.Items[i].ParentDef);
                Assert.Equal(units[i].NeighbourFields.Count, request.Items[i].NeighbourFields.Count);
            }
        }

        [Fact]
        public void SerializedPayload_ContainsAllProtocolSections_AndEveryItemContextField()
        {
            ModProfile profile = ProtocolFixtures.MedievalProfile();
            List<GlossaryTerm> selected = ProtocolFixtures.SelectedTerms();
            GlossaryDocument glossary = ProtocolFixtures.MakeGlossary(ProtocolFixtures.MedievalPackageId, 4, selected);
            RcleBatchRequest request = new RcleRequestBuilder("Serialization Pack", "zh-CN")
                .Build(profile, glossary, selected, ProtocolFixtures.MakeRequestUnits(), "batch_ser_001", 1, 3, false);

            string json = RcleJson.Serialize(request);

            Assert.Contains("\"protocolVersion\":\"rcle.batch.v1\"", json);
            Assert.Contains("\"profile\":", json);
            Assert.Contains("\"glossary\":", json);
            Assert.Contains("\"version\":4", json);
            Assert.Contains("\"scope\":\"mod:" + ProtocolFixtures.MedievalPackageId + "\"", json);
            Assert.Contains("\"translationBatch\":", json);
            Assert.Contains("\"items\":[", json);

            JObject root = JObject.Parse(json);
            Assert.Equal("rcle.batch.v1", (string)root["protocolVersion"]);
            Assert.Equal("Serialization Pack", (string)root["project"]["name"]);
            Assert.Equal("zh-CN", (string)root["project"]["defaultTargetLanguage"]);
            Assert.Equal("zh-CN", (string)root["targetLanguage"]["code"]);
            Assert.NotNull(root["mod"]["profile"]);
            Assert.Equal(profile.PackageId, (string)root["mod"]["packageId"]);
            Assert.Equal(profile.ModName, (string)root["mod"]["name"]);
            Assert.Equal(profile.Author, (string)root["mod"]["author"]);
            Assert.Equal(profile.ModVersion, (string)root["mod"]["modVersion"]);
            Assert.Equal(profile.WorkshopId, (string)root["mod"]["workshopId"]);
            Assert.True(JToken.DeepEquals(JObject.Parse(RcleJson.Serialize(profile)), (JObject)root["mod"]["profile"]),
                "mod.profile must be the complete profile, not a summary");

            Assert.Equal(4, (int)root["glossary"]["version"]);
            Assert.Equal("mod:" + profile.PackageId, (string)root["glossary"]["scope"]);
            Assert.Equal(4, ((JArray)root["glossary"]["terms"]).Count);
            Assert.Equal("Locked", (string)root["glossary"]["terms"][0]["status"]);
            Assert.Equal("Approved", (string)root["glossary"]["terms"][1]["status"]);
            Assert.Equal("命令", (string)root["glossary"]["terms"][0]["targetTerm"]);

            Assert.Equal("batch_ser_001", (string)root["translationBatch"]["batchId"]);
            Assert.Equal(1, (int)root["translationBatch"]["batchIndex"]);
            Assert.Equal(3, (int)root["translationBatch"]["totalBatches"]);
            Assert.False((bool)root["translationBatch"]["isFinal"]);

            JArray items = (JArray)root["items"];
            Assert.Equal(4, items.Count);
            string[] requiredKeys =
            {
                "id", "sourceText", "sourceKind", "defType", "defName", "field", "fieldPath",
                "sourceFile", "surroundingContext", "neighbourFields", "parentDef", "termHints"
            };
            for (int i = 0; i < items.Count; i++)
            {
                JObject item = (JObject)items[i];
                foreach (string key in requiredKeys) Assert.NotNull(item[key]);
            }

            JObject first = (JObject)items[0];
            Assert.Equal("u_order_cmd", (string)first["id"]);
            Assert.Equal("JobDef", (string)first["defType"]);
            Assert.Equal("HoldBridge", (string)first["defName"]);
            Assert.Equal("description", (string)first["field"]);
            Assert.Equal("JobDef HoldBridge: a military command to defend the bridge at dawn.", (string)first["surroundingContext"]);
            Assert.Equal("Hold the Bridge", (string)first["neighbourFields"]["label"]);
            Assert.Equal("BaseJob", (string)first["parentDef"]);
            Assert.Equal("Order: hold the bridge at dawn.", (string)first["sourceText"]);
        }

        [Fact]
        public void MedievalAndSciFiProfiles_AreFullyCarried_AndDistinguishable()
        {
            List<GlossaryTerm> selected = ProtocolFixtures.SelectedTerms();

            ModProfile medieval = ProtocolFixtures.MedievalProfile();
            GlossaryDocument medievalGlossary = ProtocolFixtures.MakeGlossary(medieval.PackageId, 4, selected);
            RcleBatchRequest medievalRequest = new RcleRequestBuilder("Pack A", "zh-CN")
                .Build(medieval, medievalGlossary, selected, ProtocolFixtures.MakeRequestUnits(), "batch_medieval", 0, 1, true);
            string medievalJson = RcleJson.Serialize(medievalRequest);

            ModProfile scifi = ProtocolFixtures.SciFiProfile();
            GlossaryDocument scifiGlossary = ProtocolFixtures.MakeGlossary(scifi.PackageId, 1, selected);
            RcleBatchRequest scifiRequest = new RcleRequestBuilder("Pack B", "zh-CN")
                .Build(scifi, scifiGlossary, selected, ProtocolFixtures.MakeRequestUnits(), "batch_scifi", 0, 1, true);
            string scifiJson = RcleJson.Serialize(scifiRequest);

            Assert.Contains("High Middle Ages", medievalJson);
            Assert.Contains("feudal river kingdom", medievalJson);
            Assert.Contains("Medieval", medievalJson);
            Assert.Contains("\"genre\":[\"Medieval\"]", medievalJson);
            Assert.Contains("\"scope\":\"mod:" + ProtocolFixtures.MedievalPackageId + "\"", medievalJson);
            Assert.DoesNotContain("Orbital stations", medievalJson);
            Assert.DoesNotContain("Space age", medievalJson);

            Assert.Contains("Space age", scifiJson);
            Assert.Contains("Orbital stations above a dead world", scifiJson);
            Assert.Contains("Far future colony era", scifiJson);
            Assert.Contains("\"genre\":[\"Science fiction\"]", scifiJson);
            Assert.Contains("\"scope\":\"mod:" + ProtocolFixtures.SciFiPackageId + "\"", scifiJson);
            Assert.DoesNotContain("High Middle Ages", scifiJson);
            Assert.DoesNotContain("feudal river kingdom", scifiJson);

            // 同一术语选择在不同 profile 下生成不同 scope/版本，且 profile 各自完整。
            JObject scifiRoot = JObject.Parse(scifiJson);
            Assert.Equal("Science fiction", (string)scifiRoot["mod"]["profile"]["genre"][0]);
            Assert.Equal("Space age", (string)scifiRoot["mod"]["profile"]["technologyLevel"]);
            Assert.Equal("Technical and terse", (string)scifiRoot["mod"]["profile"]["translationStyle"]);
            Assert.Equal(1, (int)scifiRoot["glossary"]["version"]);
        }

        [Fact]
        public void GlossaryTerms_CarryAllFields_KeepLockedStatus_AndSkipDeprecatedInOrder()
        {
            ModProfile profile = ProtocolFixtures.MedievalProfile();
            List<GlossaryTerm> selected = ProtocolFixtures.SelectedTerms();
            GlossaryDocument glossary = ProtocolFixtures.MakeGlossary(ProtocolFixtures.MedievalPackageId, 4, selected);
            RcleBatchRequest request = new RcleRequestBuilder("Pack", "zh-CN")
                .Build(profile, glossary, selected, new List<TranslationUnit>(), "batch_gloss", 0, 1, true);

            // 传入顺序：Order/order_command, Order/order_trade, Knight, OldTerm(Deprecated), Zorblax。
            Assert.Equal(4, request.Glossary.Terms.Count);
            RcleTermPayload first = request.Glossary.Terms[0];
            Assert.Equal("Order", first.SourceTerm);
            Assert.Equal("命令", first.TargetTerm);
            Assert.Equal("order_command", first.SenseId);
            Assert.Equal("A directive given to a colonist or soldier.", first.Definition);
            Assert.Equal("military", first.Domain);
            Assert.Equal("Use when the text refers to a command or instruction.", first.UsageCondition);
            Assert.Equal(GlossaryStatuses.Locked, first.Status);
            Assert.Equal(0.95, first.Confidence, 6);

            RcleTermPayload second = request.Glossary.Terms[1];
            Assert.Equal("Order", second.SourceTerm);
            Assert.Equal("订单", second.TargetTerm);
            Assert.Equal("order_trade", second.SenseId);
            Assert.Equal(GlossaryStatuses.Approved, second.Status);

            Assert.Equal("knight_rank", request.Glossary.Terms[2].SenseId);
            Assert.Equal("zorblax_being", request.Glossary.Terms[3].SenseId);
            Assert.DoesNotContain(request.Glossary.Terms, t => t.SourceTerm == "OldTerm");
            Assert.Contains("\"status\":\"Locked\"", RcleJson.Serialize(request));
            Assert.Contains("\"status\":\"Approved\"", RcleJson.Serialize(request));
            Assert.DoesNotContain("OldTerm", RcleJson.Serialize(request));
        }

        [Fact]
        public void TermHints_ListEveryMatchingSense_OnlyFromSourceText_CaseInsensitive()
        {
            List<TranslationUnit> units = ProtocolFixtures.MakeRequestUnits();
            // 上下文里出现术语、sourceText 没有：不得产生 termHint（只按 SourceText 匹配）。
            units[3].SurroundingContext = "Context mentions Knight and Order but the sourceText does not.";
            ModProfile profile = ProtocolFixtures.MedievalProfile();
            List<GlossaryTerm> selected = ProtocolFixtures.SelectedTerms();
            GlossaryDocument glossary = ProtocolFixtures.MakeGlossary(ProtocolFixtures.MedievalPackageId, 4, selected);
            RcleBatchRequest request = new RcleRequestBuilder("Pack", "zh-CN")
                .Build(profile, glossary, selected, units, "batch_hints", 0, 1, true);

            RcleRequestItem orderCommandItem = request.Items[0];
            Assert.NotNull(orderCommandItem.TermHints);
            Assert.Equal(2, orderCommandItem.TermHints.Count);
            Assert.Equal("Order", orderCommandItem.TermHints[0].SourceTerm);
            Assert.Equal("order_command", orderCommandItem.TermHints[0].SenseId);
            Assert.Equal("命令", orderCommandItem.TermHints[0].TargetTerm);
            Assert.Equal("Locked", orderCommandItem.TermHints[0].Status);
            Assert.Equal("order_trade", orderCommandItem.TermHints[1].SenseId);
            Assert.Equal("订单", orderCommandItem.TermHints[1].TargetTerm);
            Assert.Equal("Approved", orderCommandItem.TermHints[1].Status);

            // 第二项同样含 "order"（大小写不同）。
            Assert.Equal(2, request.Items[1].TermHints.Count);
            Assert.Equal("order_command", request.Items[1].TermHints[0].SenseId);

            // sourceText 里是 "KNIGHT"：与术语 "Knight" 大小写不敏感匹配，得到一条 hint。
            RcleRequestItem knightItem = request.Items[2];
            Assert.Single(knightItem.TermHints);
            Assert.Equal("Knight", knightItem.TermHints[0].SourceTerm);
            Assert.Equal("knight_rank", knightItem.TermHints[0].SenseId);
            Assert.Equal("骑士", knightItem.TermHints[0].TargetTerm);
            Assert.Equal("Locked", knightItem.TermHints[0].Status);

            // 仅上下文出现术语：没有 hint；空列表序列化为 []。
            Assert.NotNull(request.Items[3].TermHints);
            Assert.Empty(request.Items[3].TermHints);
            JObject root = JObject.Parse(RcleJson.Serialize(request));
            Assert.Empty((JArray)root["items"][3]["termHints"]);
            Assert.Equal(2, ((JArray)root["items"][0]["termHints"]).Count);
            Assert.DoesNotContain((JArray)root["items"][0]["termHints"], h => (string)h["sourceTerm"] == "Zorblax");
        }

        [Fact]
        public void NullProfileAndNullGlossary_UseMinimalPlaceholder_WithoutThrowing()
        {
            var builder = new RcleRequestBuilder("Fallback Pack");
            List<TranslationUnit> units = ProtocolFixtures.MakeRequestUnits();
            RcleBatchRequest request = builder.Build(null, null, null, units, "batch_null", 0, 0, true);

            Assert.Equal("rcle.batch.v1", request.ProtocolVersion);
            Assert.Equal("Fallback Pack", request.Project.Name);
            Assert.Equal("zh-CN", request.Project.DefaultTargetLanguage);
            Assert.NotNull(request.Mod);
            Assert.Equal("unknown", request.Mod.PackageId);
            Assert.Equal("unknown", request.Mod.Name);
            Assert.Null(request.Mod.Profile);
            Assert.NotNull(request.Glossary);
            Assert.Equal("mod:unknown", request.Glossary.Scope);
            Assert.Equal(0, request.Glossary.Version);
            Assert.NotNull(request.Glossary.Terms);
            Assert.Empty(request.Glossary.Terms);
            Assert.NotNull(request.Items);
            Assert.Equal(units.Count, request.Items.Count);
            Assert.All(request.Items, i => Assert.Empty(i.TermHints));
            Assert.Equal("zh-CN", request.TargetLanguage.Code);

            string json = RcleJson.Serialize(request);
            Assert.Contains("\"protocolVersion\":\"rcle.batch.v1\"", json);
            Assert.Contains("\"packageId\":\"unknown\"", json);
            Assert.Contains("\"name\":\"unknown\"", json);
            Assert.Contains("\"scope\":\"mod:unknown\"", json);
            Assert.Contains("\"version\":0", json);
            Assert.Contains("\"terms\":[]", json);
            JObject root = JObject.Parse(json);
            Assert.Null(root["mod"]["profile"]);

            // glossary 存在但 selectedTerms 为 null：照常构建、无术语。
            RcleBatchRequest request2 = builder.Build(ProtocolFixtures.MedievalProfile(),
                ProtocolFixtures.MakeGlossary(ProtocolFixtures.MedievalPackageId, 9, ProtocolFixtures.SelectedTerms()),
                null, units, "batch_no_terms", 1, 2, false);
            Assert.Equal(9, request2.Glossary.Version);
            Assert.Equal("mod:" + ProtocolFixtures.MedievalPackageId, request2.Glossary.Scope);
            Assert.Empty(request2.Glossary.Terms);
            Assert.All(request2.Items, i => Assert.Empty(i.TermHints));
        }

        [Fact]
        public void EmptyOrNullUnits_AreAllowed_AndProduceEmptyItemsArray()
        {
            ModProfile profile = ProtocolFixtures.MedievalProfile();
            List<GlossaryTerm> selected = ProtocolFixtures.SelectedTerms();
            GlossaryDocument glossary = ProtocolFixtures.MakeGlossary(ProtocolFixtures.MedievalPackageId, 4, selected);
            var builder = new RcleRequestBuilder("Pack", "zh-CN");

            RcleBatchRequest withEmpty = builder.Build(profile, glossary, selected, new List<TranslationUnit>(), "batch_empty", 0, 0, true);
            Assert.NotNull(withEmpty.Items);
            Assert.Empty(withEmpty.Items);
            string json = RcleJson.Serialize(withEmpty);
            Assert.Contains("\"items\":[]", json);
            Assert.Contains("\"translationBatch\":", json);

            RcleBatchRequest withNull = builder.Build(profile, glossary, selected, null, "batch_null_units", 0, 0);
            Assert.NotNull(withNull.Items);
            Assert.Empty(withNull.Items);
        }

        [Fact]
        public void Items_KeepOrderCountAndExactSourceText_AndNullNeighboursBecomeEmptyObject()
        {
            List<TranslationUnit> units = ProtocolFixtures.MakeRequestUnits();
            units[1].NeighbourFields = null;
            units[3].SourceText = "  A quiet morning...\n\twith   exact whitespace  ";
            ModProfile profile = ProtocolFixtures.MedievalProfile();
            List<GlossaryTerm> selected = ProtocolFixtures.SelectedTerms();
            GlossaryDocument glossary = ProtocolFixtures.MakeGlossary(ProtocolFixtures.MedievalPackageId, 4, selected);
            RcleBatchRequest request = new RcleRequestBuilder("Pack", "zh-CN")
                .Build(profile, glossary, selected, units, "batch_order", 0, 1, true);

            Assert.Equal(units.Count, request.Items.Count);
            for (int i = 0; i < units.Count; i++)
            {
                Assert.Equal(units[i].Id, request.Items[i].Id);
                Assert.Equal(units[i].SourceText, request.Items[i].SourceText);
            }
            Assert.Equal("  A quiet morning...\n\twith   exact whitespace  ", request.Items[3].SourceText);

            Assert.NotNull(request.Items[1].NeighbourFields);
            Assert.Empty(request.Items[1].NeighbourFields);
            JObject root = JObject.Parse(RcleJson.Serialize(request));
            Assert.NotNull(root["items"][1]["neighbourFields"]);
            Assert.IsType<JObject>(root["items"][1]["neighbourFields"]);
            Assert.Empty(root["items"][1]["neighbourFields"].Children().ToList());
            Assert.Equal("Hold the Bridge", (string)root["items"][0]["neighbourFields"]["label"]);
        }

        [Fact]
        public void TargetLanguage_CanBeSelectedBySpecOrName_AndIsClonedIntoRequest()
        {
            var builder = new RcleRequestBuilder();
            Assert.Equal("RimWorld Modpack", builder.ProjectName);
            Assert.Equal("zh-CN", builder.TargetLanguage.Code);

            ModProfile profile = ProtocolFixtures.MedievalProfile();
            GlossaryDocument glossary = ProtocolFixtures.MakeGlossary(ProtocolFixtures.MedievalPackageId, 1);
            RcleBatchRequest defaultRequest = builder.Build(profile, glossary, null, null, "b0", 0, 1);
            Assert.Equal("RimWorld Modpack", defaultRequest.Project.Name);
            Assert.Equal("zh-CN", defaultRequest.Project.DefaultTargetLanguage);
            Assert.Equal("zh-CN", defaultRequest.TargetLanguage.Code);

            builder.ProjectName = "Renamed Pack";
            builder.SetTargetLanguage(TargetLanguages.TraditionalChinese);
            RcleBatchRequest traditional = builder.Build(profile, glossary, null, null, "b1", 0, 1);
            Assert.Equal("Renamed Pack", traditional.Project.Name);
            Assert.Equal("zh-TW", traditional.Project.DefaultTargetLanguage);
            Assert.Equal("zh-TW", traditional.TargetLanguage.Code);
            Assert.Equal("繁體中文", traditional.TargetLanguage.NativeName);

            builder.SetTargetLanguage("en");
            RcleBatchRequest english = builder.Build(profile, glossary, null, null, "b2", 0, 1);
            Assert.Equal("en", english.Project.DefaultTargetLanguage);
            Assert.Equal("en", english.TargetLanguage.Code);

            builder.SetTargetLanguage("zh-TW");
            Assert.Equal("zh-TW", builder.TargetLanguage.Code);

            // 未知代码回退到默认语言而不是抛异常。
            var fallbackBuilder = new RcleRequestBuilder("P", "not-a-language");
            Assert.Equal("zh-CN", fallbackBuilder.TargetLanguage.Code);

            // 直接传入自定义 spec（未注册也可用）；Build 时独立克隆，之后修改 spec 不影响请求。
            var custom = new TargetLanguageSpec
            {
                Code = "yy-custom",
                NativeName = "Customish",
                EnglishName = "Customish",
                PromptRules = "Custom rule set.",
                ScriptHint = "Custom script."
            };
            builder.SetTargetLanguage(custom);
            RcleBatchRequest customRequest = builder.Build(profile, glossary, null, null, "b3", 0, 1);
            Assert.Equal("yy-custom", customRequest.Project.DefaultTargetLanguage);
            Assert.Equal("yy-custom", customRequest.TargetLanguage.Code);
            Assert.Equal("Customish", customRequest.TargetLanguage.NativeName);
            Assert.Equal("Custom rule set.", customRequest.TargetLanguage.PromptRules);
            Assert.NotSame(custom, customRequest.TargetLanguage);
            custom.Code = "mutated";
            Assert.Equal("yy-custom", customRequest.TargetLanguage.Code);
        }
    }
}
