// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using Rcle.Core.Models;
using Rcle.Core.Protocol;
using Xunit;

namespace Rcle.Tests
{
    public class ProtocolPromptBuilderTests
    {
        private const string NeutralRule =
            "RimWorld is the base game. The specific genre, world setting and tone come ONLY from mod.profile and mod.glossary for this mod. If the profile is empty, use neutral RimWorld terminology and do not invent a genre.";

        [Fact]
        public void SimplifiedChinesePrompt_IsNeutral_AndInjectsTargetLanguageRules()
        {
            string prompt = RclePromptBuilder.BuildSystemPrompt(TargetLanguages.SimplifiedChinese);
            string lower = prompt.ToLowerInvariant();

            Assert.False(string.IsNullOrWhiteSpace(prompt));

            // 旧版固定题材假设必须彻底消失（大小写不敏感）。
            Assert.DoesNotContain("sci-fi, survival", lower);
            Assert.DoesNotContain("sci-fi", lower);
            Assert.DoesNotContain("the game setting is sci-fi", lower);
            Assert.DoesNotContain("hardcore", lower);
            Assert.DoesNotContain("survival", lower);

            // 指定的中性语境规则逐字出现，且只有 profile/glossary 决定题材与语气。
            Assert.Equal(NeutralRule, RclePromptBuilder.NeutralContextRule);
            Assert.Contains(NeutralRule, prompt);
            Assert.Contains("mod.profile", prompt);
            Assert.Contains("mod.glossary", prompt);
            Assert.Contains("do not invent a genre", prompt);
            Assert.Contains("When a profile field is empty or missing, stay neutral", prompt);

            // 角色与唯一任务：只翻译 items 的 sourceText。
            Assert.Contains("localization engine for RimWorld mods", prompt);
            Assert.Contains("ONLY task is to translate the sourceText of every item", prompt);
            Assert.Contains("Translate ONLY each item's sourceText", prompt);

            // 目标语言四要素全部注入（可扩展语言的基础）。
            Assert.Contains("简体中文", prompt);
            Assert.Contains("zh-CN", prompt);
            Assert.Contains("Simplified Chinese", prompt);
            Assert.Contains(TargetLanguages.SimplifiedChinese.PromptRules, prompt);
            Assert.Contains(TargetLanguages.SimplifiedChinese.ScriptHint, prompt);
            Assert.Contains("Use Mainland Simplified Chinese", prompt);

            // 中性短例（不绑定任何题材）。
            Assert.Contains("\"Attack\"", prompt);
            Assert.Contains("\"Colonist {0} died.\"", prompt);
            Assert.Contains("EXAMPLES - NEUTRAL", prompt);
        }

        [Fact]
        public void Prompt_ContainsStrictOutputSchemaAndAllProtocolRules()
        {
            string prompt = RclePromptBuilder.BuildSystemPrompt(TargetLanguages.SimplifiedChinese);

            // schema 的全部顶层键与条目字段。
            string[] schemaTokens =
            {
                "\"protocolVersion\":\"rcle.batch.v1\"",
                "\"batchId\"", "\"translations\"", "\"glossaryAdditions\"", "\"uncertainItems\"",
                "\"id\"", "\"translation\"", "\"confidence\"", "\"reason\"",
                "\"sourceTerm\"", "\"targetTerm\"", "\"senseId\"", "\"definition\"", "\"domain\"",
                "\"usageCondition\"", "\"examples\"", "\"snake_case_semantic_id\"",
                "sourceText", "\"translationBatch\"", "\"mod\"", "\"glossary\"", "\"items\""
            };
            foreach (string token in schemaTokens) Assert.Contains(token, prompt);

            // 输出格式：单个裸 JSON 对象，禁止 Markdown / 解释 / 代码围栏。
            Assert.Contains("Return EXACTLY ONE valid JSON object", prompt);
            Assert.Contains("must start with \"{\" and end with \"}\"", prompt);
            Assert.Contains("Do NOT use Markdown code fences", prompt);
            Assert.Contains("any text before or after the JSON", prompt);
            Assert.Contains("All four top-level keys are required", prompt);

            // batchId 与 ID 对齐规则。
            Assert.Contains("copy input.translationBatch.batchId exactly", prompt);
            Assert.Contains("a missing or different batchId rejects the whole response", prompt);
            Assert.Contains("EVERY item in input.items exactly once", prompt);
            Assert.Contains("Match by id, NEVER by array position or order", prompt);
            Assert.Contains("Do not add ids that are not in input.items", prompt);
            Assert.Contains("do not omit any item id", prompt);
            Assert.Contains("do not repeat any id", prompt);

            // glossaryAdditions / uncertainItems 为空时返回 []。
            Assert.Contains("Return [] when there is nothing to add", prompt);
            Assert.Contains("Return [] when nothing is uncertain", prompt);
            Assert.Contains("Still provide your best translation for that item", prompt);

            // 术语规则：锁定/已批准优先、多义词按语境选、只追加不覆盖、冲突仍按锁定值。
            Assert.Contains("Locked and Approved", prompt);
            Assert.Contains("Never modify, replace, re-case, synonymize", prompt);
            Assert.Contains("If the same sourceTerm has several senses", prompt);
            Assert.Contains("usageCondition, definition and domain best match", prompt);
            Assert.Contains("Only append new terms or new senses", prompt);
            Assert.Contains("Never use glossaryAdditions to replace an existing Locked or Approved targetTerm", prompt);
            Assert.Contains("still translate using the listed locked value", prompt);
            Assert.Contains("put your conflicting proposal in glossaryAdditions", prompt);
            Assert.Contains("Do not invent glossary entries for ordinary words", prompt);
            Assert.Contains("sourceTerm, targetTerm and senseId in glossaryAdditions must be non-empty strings", prompt);
            Assert.Contains("stable English snake_case semantic identifier", prompt);

            // 输入上下文说明：profile / glossary / batch / items 字段均向模型说明。
            Assert.Contains("COMPLETE mod.profile", prompt);
            Assert.Contains("surroundingContext", prompt);
            Assert.Contains("neighbourFields", prompt);
            Assert.Contains("termHints", prompt);
            Assert.Contains("isFinal", prompt);
            Assert.Contains("batchIndex", prompt);

            // 特殊标记保护规则。
            Assert.Contains("{0}", prompt);
            Assert.Contains("{1:0.0}", prompt);
            Assert.Contains("[PAWN_nameDef]", prompt);
            Assert.Contains("[TARGET_label]", prompt);
            Assert.Contains("<color=red>", prompt);
            Assert.Contains("<color=#FF0000>", prompt);
            Assert.Contains("<li>", prompt);
            Assert.Contains("ruleName->", prompt);
            Assert.Contains("keep the left side AND the \"->\" operator exactly as written", prompt);
            Assert.Contains("Escape sequences such as \\n, \\t and \\r", prompt);
            Assert.Contains("NEVER output an empty translation", prompt);
            Assert.Contains("return sourceText exactly as it is", prompt);
            Assert.Contains("Never translate a rule name", prompt);
        }

        [Fact]
        public void AllBuiltInLanguages_GetTheirOwnRules_AndNoForeignLanguageRules()
        {
            TargetLanguageSpec[] specs = { TargetLanguages.SimplifiedChinese, TargetLanguages.TraditionalChinese, TargetLanguages.English };
            foreach (TargetLanguageSpec spec in specs)
            {
                string prompt = RclePromptBuilder.BuildSystemPrompt(spec);
                Assert.Contains(spec.NativeName, prompt);
                Assert.Contains(spec.Code, prompt);
                Assert.Contains(spec.EnglishName, prompt);
                Assert.Contains(spec.PromptRules, prompt);
                Assert.Contains(NeutralRule, prompt);
                Assert.DoesNotContain("sci-fi", prompt.ToLowerInvariant());

                foreach (TargetLanguageSpec other in specs)
                {
                    if (ReferenceEquals(spec, other)) continue;
                    Assert.DoesNotContain(other.PromptRules, prompt);
                }
            }
        }

        [Fact]
        public void CustomTargetLanguageSpec_IsSupportedWithoutEngineChanges()
        {
            // 调用者直接提供的 spec 不需要注册即可生成 prompt（引擎不写死任何语言）。
            var custom = new TargetLanguageSpec
            {
                Code = "xx-rcle",
                FolderName = "Testish",
                EnglishName = "Testish",
                NativeName = "Testishian",
                PromptRules = "Use Testishian words only; never output Latin words.",
                ScriptHint = "Use the Testishian alphabet."
            };
            string prompt = RclePromptBuilder.BuildSystemPrompt(custom);

            Assert.Contains("Testishian", prompt);
            Assert.Contains("xx-rcle", prompt);
            Assert.Contains(custom.PromptRules, prompt);
            Assert.Contains(custom.ScriptHint, prompt);
            Assert.Contains(NeutralRule, prompt);
            Assert.DoesNotContain("简体中文", prompt);
            Assert.DoesNotContain("Mainland Simplified Chinese", prompt);
            Assert.DoesNotContain("sci-fi", prompt.ToLowerInvariant());
            Assert.DoesNotContain("hardcore", prompt.ToLowerInvariant());
        }

        [Fact]
        public void NewlyRegisteredLanguage_CanBeResolvedAndUsed()
        {
            var custom = new TargetLanguageSpec
            {
                Code = "zz-rcle-test",
                FolderName = "RegisteredTestish",
                EnglishName = "Registered Testish",
                NativeName = "Registered Testishian",
                PromptRules = "Registered language rule: write in Registered Testishian.",
                ScriptHint = "Registered script hint."
            };
            TargetLanguages.Register(custom);

            TargetLanguageSpec resolved = TargetLanguages.Get("zz-rcle-test");
            Assert.NotNull(resolved);
            Assert.Equal("Registered Testishian", resolved.NativeName);

            string prompt = RclePromptBuilder.BuildSystemPrompt(resolved);
            Assert.Contains("Registered Testishian", prompt);
            Assert.Contains("zz-rcle-test", prompt);
            Assert.Contains(custom.PromptRules, prompt);
            Assert.Contains(NeutralRule, prompt);
            Assert.DoesNotContain("Mainland Simplified Chinese", prompt);
            Assert.DoesNotContain("sci-fi", prompt.ToLowerInvariant());
        }

        [Fact]
        public void NullTargetLanguage_FallsBackToSimplifiedChinese_WithoutThrowing()
        {
            string prompt = RclePromptBuilder.BuildSystemPrompt(null);
            Assert.Contains("简体中文", prompt);
            Assert.Contains("zh-CN", prompt);
            Assert.Contains(NeutralRule, prompt);
        }

        [Fact]
        public void EmptyPromptRules_GetNeutralFallbackText_InsteadOfEmptySection()
        {
            var bare = new TargetLanguageSpec { Code = "yy-bare", NativeName = "Bareish", EnglishName = "Bareish", PromptRules = "", ScriptHint = "" };
            string prompt = RclePromptBuilder.BuildSystemPrompt(bare);
            Assert.Contains("Bareish", prompt);
            Assert.Contains("yy-bare", prompt);
            Assert.Contains("No additional language-specific rules were supplied", prompt);
            Assert.Contains("Use the standard script and orthography of Bareish", prompt);
            Assert.Contains(NeutralRule, prompt);
        }
    }
}
