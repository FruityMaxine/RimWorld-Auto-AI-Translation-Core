// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Collections.Generic;
using Rcle.Core.Models;

namespace Rcle.Core.Protocol
{
    /// <summary>
    /// 构造结构化 <see cref="RcleBatchRequest"/>（协议 rcle.batch.v1）；该对象会原样作为
    /// 一个翻译批次的 user 消息发送。请求携带 project、完整的每 Mod profile、带版本的术语表
    /// 选词、批次元数据，以及每个条目的 XML 上下文与术语提示。构建过程不丢失、不重排、不改写条目。
    /// </summary>
    public sealed class RcleRequestBuilder
    {
        /// <summary>写入每个请求的协议版本。</summary>
        public const string CurrentProtocolVersion = "rcle.batch.v1";

        /// <summary>未配置（或配置为空白）时使用的 project.name。</summary>
        public const string DefaultProjectName = "RimWorld Modpack";

        private TargetLanguageSpec _targetLanguage;

        /// <summary>
        /// 创建构造器。<paramref name="targetLanguageCode"/> 接受语言代码、文件夹名或旧版语言名
        /// （见 <see cref="TargetLanguages.Get"/>）；未知值回退到简体中文而不抛异常。
        /// </summary>
        public RcleRequestBuilder(string projectName = DefaultProjectName, string targetLanguageCode = "zh-CN")
        {
            ProjectName = string.IsNullOrWhiteSpace(projectName) ? DefaultProjectName : projectName;
            _targetLanguage = TargetLanguages.GetOrDefault(targetLanguageCode);
        }

        /// <summary>写入 project.name 的值。</summary>
        public string ProjectName { get; set; }

        /// <summary>当前用于 project.defaultTargetLanguage 与 targetLanguage 的目标语言。</summary>
        public TargetLanguageSpec TargetLanguage
        {
            get { return _targetLanguage; }
        }

        /// <summary>
        /// 设置显式语言规格（包括运行时注册的语言）。传 null 会重置为简体中文，避免调用方
        /// 因查找失败而崩溃。
        /// </summary>
        public void SetTargetLanguage(TargetLanguageSpec spec)
        {
            _targetLanguage = spec ?? TargetLanguages.SimplifiedChinese;
        }

        /// <summary>按语言代码、文件夹名或旧版语言名解析目标语言。</summary>
        public void SetTargetLanguage(string codeOrFolderOrLegacy)
        {
            _targetLanguage = TargetLanguages.GetOrDefault(codeOrFolderOrLegacy);
        }

        /// <summary>
        /// 构造一个批次请求。
        /// <para>
        /// <paramref name="profile"/> 可为 null：此时输出最小占位 mod（packageId/name 为 "unknown"），
        /// 构建仍然成功。<paramref name="glossary"/> 可为 null：版本为 0、无术语。
        /// <paramref name="selectedTerms"/> 按给定顺序转换；Deprecated 术语会被跳过（它们不应再作为
        /// 翻译约束）。<paramref name="units"/> 中的 null 条目被跳过；所有真实条目的顺序、数量、
        /// id 与 sourceText 均保持不变。
        /// </para>
        /// </summary>
        public RcleBatchRequest Build(
            ModProfile profile,
            GlossaryDocument glossary,
            IList<GlossaryTerm> selectedTerms,
            IList<TranslationUnit> units,
            string batchId,
            int batchIndex,
            int totalBatches,
            bool isFinal = false)
        {
            TargetLanguageSpec spec = CloneLanguage(_targetLanguage ?? TargetLanguages.SimplifiedChinese);
            string projectName = string.IsNullOrWhiteSpace(ProjectName) ? DefaultProjectName : ProjectName;

            bool hasProfile = profile != null;
            string packageId = hasProfile && !string.IsNullOrWhiteSpace(profile.PackageId) ? profile.PackageId : "unknown";
            string modName = hasProfile && !string.IsNullOrWhiteSpace(profile.ModName) ? profile.ModName : "unknown";

            var request = new RcleBatchRequest
            {
                ProtocolVersion = CurrentProtocolVersion,
                Project = new RcleProjectInfo
                {
                    Name = projectName,
                    DefaultTargetLanguage = spec.Code
                },
                Mod = new RcleModInfo
                {
                    PackageId = packageId,
                    Name = modName,
                    Author = hasProfile ? profile.Author : null,
                    ModVersion = hasProfile ? profile.ModVersion : null,
                    WorkshopId = hasProfile ? profile.WorkshopId : null,
                    Profile = profile
                },
                TargetLanguage = spec,
                Glossary = new RcleGlossaryPayload
                {
                    Version = glossary != null ? glossary.Version : 0,
                    Scope = "mod:" + packageId,
                    Terms = new List<RcleTermPayload>()
                },
                TranslationBatch = new RcleBatchInfo
                {
                    BatchId = batchId,
                    BatchIndex = batchIndex,
                    TotalBatches = totalBatches,
                    IsFinal = isFinal
                },
                Items = new List<RcleRequestItem>()
            };

            // 术语：保持调用者给出的顺序；Deprecated 不再参与翻译约束，也不进入 termHints。
            var activeTerms = new List<GlossaryTerm>();
            if (selectedTerms != null)
            {
                for (int i = 0; i < selectedTerms.Count; i++)
                {
                    GlossaryTerm term = selectedTerms[i];
                    if (term == null) continue;
                    if (string.Equals(term.Status, GlossaryStatuses.Deprecated, StringComparison.OrdinalIgnoreCase)) continue;
                    activeTerms.Add(term);
                    request.Glossary.Terms.Add(ToTermPayload(term));
                }
            }

            if (units != null)
            {
                for (int i = 0; i < units.Count; i++)
                {
                    TranslationUnit unit = units[i];
                    if (unit == null) continue;
                    request.Items.Add(ToRequestItem(unit, activeTerms));
                }
            }

            return request;
        }

        private static RcleRequestItem ToRequestItem(TranslationUnit unit, List<GlossaryTerm> activeTerms)
        {
            var item = new RcleRequestItem
            {
                Id = unit.Id,
                SourceText = unit.SourceText,
                SourceKind = unit.SourceKind,
                DefType = unit.DefType,
                DefName = unit.DefName,
                Field = unit.Field,
                FieldPath = unit.FieldPath,
                SourceFile = unit.SourceFile,
                SurroundingContext = unit.SurroundingContext,
                // 始终输出 neighbourFields：没有相邻字段时为空对象，便于模型识别"确实没有上下文"。
                NeighbourFields = unit.NeighbourFields != null
                    ? new Dictionary<string, string>(unit.NeighbourFields, StringComparer.Ordinal)
                    : new Dictionary<string, string>(StringComparer.Ordinal),
                ParentDef = unit.ParentDef,
                TermHints = new List<RcleTermHint>()
            };

            string sourceText = unit.SourceText;
            if (!string.IsNullOrEmpty(sourceText) && activeTerms.Count > 0)
            {
                for (int i = 0; i < activeTerms.Count; i++)
                {
                    GlossaryTerm term = activeTerms[i];
                    string sourceTerm = (term.SourceTerm ?? "").Trim();
                    if (sourceTerm.Length == 0) continue;
                    // 简单的大小写不敏感子串匹配：不依赖其他代理的选词实现，且不改变选词顺序。
                    if (sourceText.IndexOf(sourceTerm, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    item.TermHints.Add(new RcleTermHint
                    {
                        SourceTerm = term.SourceTerm,
                        SenseId = term.SenseId,
                        TargetTerm = term.TargetTerm,
                        Status = term.Status
                    });
                }
            }

            return item;
        }

        private static RcleTermPayload ToTermPayload(GlossaryTerm term)
        {
            return new RcleTermPayload
            {
                SourceTerm = term.SourceTerm,
                TargetTerm = term.TargetTerm,
                SenseId = term.SenseId,
                Definition = term.Definition,
                Domain = term.Domain,
                UsageCondition = term.UsageCondition,
                Status = term.Status,
                Confidence = term.Confidence
            };
        }

        private static TargetLanguageSpec CloneLanguage(TargetLanguageSpec source)
        {
            return new TargetLanguageSpec
            {
                Code = source.Code,
                FolderName = source.FolderName,
                EnglishName = source.EnglishName,
                NativeName = source.NativeName,
                PromptRules = source.PromptRules,
                IsChineseVariant = source.IsChineseVariant,
                LegacyTargetLanguage = source.LegacyTargetLanguage,
                ScriptHint = source.ScriptHint
            };
        }
    }
}
