// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

namespace Rcle.Core.Glossary
{
    /// <summary>
    /// <see cref="Rcle.Core.Models.GlossaryChange.Operation"/> 的固定取值，便于 orchestrator / UI
    /// 以常量匹配而不是散落字符串。每个操作都用 <see cref="Rcle.Core.Models.GlossaryChange.Actor"/>
    /// 区分 AI 与人工（AI 固定 "ai"，初始化固定 "system"，人工为调用方传入的 actor）。
    /// </summary>
    public static class GlossaryOperations
    {
        /// <summary>EnsureInitialVersion 创建空 v1 快照。</summary>
        public const string Initialize = "initialize";
        /// <summary>AppendAiAdditions 新增 Candidate 条目（Actor="ai"）。</summary>
        public const string AiAdd = "ai.add";
        /// <summary>AppendAiAdditions 因同 sense 不同 target / 试图复活 Deprecated 而新建冲突（Actor="ai"，术语未变）。</summary>
        public const string AiConflict = "ai.conflict";
        /// <summary>AddHumanTerm（人工新增、锁定/批准已有条目、或人工授权覆盖已有 target）。</summary>
        public const string HumanAdd = "human.add";
        public const string Approve = "approve";
        public const string Lock = "lock";
        public const string Unlock = "unlock";
        public const string Deprecate = "deprecate";
        public const string Edit = "edit";
        public const string ResolveConflict = "resolveConflict";
        public const string ReplaceBySense = "replaceBySense";
    }

    /// <summary><see cref="Rcle.Core.Models.GlossaryConflict.Status"/> 的固定取值。</summary>
    public static class GlossaryConflictStatuses
    {
        public const string Open = "Open";
        public const string Resolved = "Resolved";
        public const string Dismissed = "Dismissed";
    }

    /// <summary>AI / 系统审计 actor 的固定取值（人工 actor 由调用方传入）。</summary>
    public static class GlossaryActors
    {
        public const string Ai = "ai";
        public const string System = "system";
    }
}
