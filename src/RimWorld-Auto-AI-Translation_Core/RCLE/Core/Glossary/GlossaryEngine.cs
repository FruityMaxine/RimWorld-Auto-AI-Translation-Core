// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Collections.Generic;
using System.Linq;
using Rcle.Core.Models;
using Rcle.Core.Util;

namespace Rcle.Core.Glossary
{
    /// <summary>
    /// 术语表业务引擎：AI 追加（只能新增 Candidate 或登记冲突，绝不覆盖既有译文）、
    /// 人工操作（审核/锁定/解锁/弃用/编辑/解决冲突/按语义批量替换），每次实际变化都生成
    /// 新的不可变版本并写审计。所有身份键都是 (规范化 ModPackageId, 规范化 SourceTerm, 规范化 SenseId)，
    /// 每个文档只服务一个 Mod；TermId = RcleIds.TermId(ModPackageId, SourceTerm, SenseId)。
    ///
    /// 异常策略（统一）：
    ///   * 契约错误：current==null / addition==null 抛 ArgumentNullException；actor 为空、
    ///     ModPackageId 为空、必填的 source/target 为空、版本号为负等抛 ArgumentException。
    ///   * 业务查找失败（找不到 term/conflict、目标状态不允许该操作、sense 冲突、同义重复等）：
    ///     返回传入的原始 current（不克隆、不保存、不升版本），并把原因写入 <see cref="LastWarnings"/>。
    ///   * 存储 I/O 或版本号过期等 SaveNewVersion 异常在人工操作/EnsureInitialVersion 中照常抛出；
    ///     只有 <see cref="AppendAiAdditions"/> 承诺绝不抛异常（失败返回 Changed=false + 警告 + LastAppendError）。
    ///
    /// AppendAiAdditions 的“未变化”策略：同一 (source, sense) 已有相同 target（trim 后 Ordinal 相等）时
    /// 完全 unchanged —— 不更新 LastConfirmedVersion、SourceEvidence、Definition 等任何元数据，不升版本。
    /// 无效 addition（null / SourceTerm 或 TargetTerm 为空 / source 规范化后为空）计为 skipped，
    /// 不进 Conflicts、不进 Unchanged；skipped 数通过 <see cref="LastAppendSkipped"/> 暴露（基础模型未含该字段）。
    /// </summary>
    public sealed class GlossaryEngine
    {
        private readonly GlossaryStore _store;
        private readonly object _sync = new object();
        private readonly List<string> _lastWarnings = new List<string>();
        private readonly List<string> _lastAppendWarnings = new List<string>();
        private int _lastAppendSkipped;
        private string _lastAppendError;

        public GlossaryStore Store { get { return _store; } }

        /// <summary>最近一次公共操作产生的警告（只读快照）。</summary>
        public IReadOnlyList<string> LastWarnings { get { lock (_sync) { return _lastWarnings.ToList(); } } }

        /// <summary>最近一次 AppendAiAdditions 产生的警告（只读快照）；包含被跳过的坏 addition、冲突去重说明等。</summary>
        public IReadOnlyList<string> LastAppendWarnings { get { lock (_sync) { return _lastAppendWarnings.ToList(); } } }

        /// <summary>最近一次 AppendAiAdditions 跳过的无效 addition 数（null/缺 source 或 target 等）。</summary>
        public int LastAppendSkipped { get { lock (_sync) { return _lastAppendSkipped; } } }

        /// <summary>最近一次 AppendAiAdditions 的保存失败原因；成功或未变化时为 null。</summary>
        public string LastAppendError { get { lock (_sync) { return _lastAppendError; } } }

        public GlossaryEngine(GlossaryStore store)
        {
            if (store == null) throw new ArgumentNullException("store");
            _store = store;
        }

        // ================================================================ static helpers

        /// <summary>
        /// 稳定内容哈希：对文档深拷贝后把 ContentHash/PreviousContentHash/UpdatedAtUtc 置空再做
        /// camelCase JSON 序列化 + SHA256。因此同一内容（含 CreatedAtUtc、Terms、Conflicts、ChangeLog）
        /// 得到同一哈希，且每次内容/审计变化都会产生不同哈希。不修改传入对象。
        /// </summary>
        public static string ComputeContentHash(GlossaryDocument doc)
        {
            if (doc == null) return "";
            GlossaryDocument copy = doc.Clone();
            copy.ContentHash = "";
            copy.PreviousContentHash = "";
            copy.UpdatedAtUtc = "";
            return RcleHashing.Sha256Hex(RcleJson.Serialize(copy));
        }

        /// <summary>
        /// 解析/生成 sense key：显式 senseId 用 RcleIds.NormalizeSenseKey 规范化；
        /// 为空时生成确定性 <c>sense_&lt;hash&gt;</c>，输入为(规范化 sourceTerm + "|" + trim/lower 的 definition)。
        /// 同一 source + 同一 definition 的缺省 sense 稳定得到同一 key；definition 不同则是不同 sense。
        /// </summary>
        public static string ResolveSenseId(string sourceTerm, string senseId, string definition)
        {
            string normalized = RcleIds.NormalizeSenseKey(senseId);
            if (normalized.Length > 0) return normalized;
            string basis = RcleIds.NormalizeTermKey(sourceTerm) + "|" + (definition ?? "").Trim().ToLowerInvariant();
            return "sense_" + RcleHashing.ShortHex(basis, 12);
        }

        // ================================================================ load / initialize

        /// <summary>
        /// 读取该 Mod 当前术语表；没有版本时返回 Version=0 空文档。本方法只读，不落盘：
        /// 空文档的 v1 快照由 <see cref="EnsureInitialVersion"/> 或首次有实际变更的 Append 创建。
        /// packageId 为空抛 ArgumentException；数据文件损坏由 GlossaryStore 容错（见其 Warnings）。
        /// </summary>
        public GlossaryDocument LoadOrCreate(string packageId)
        {
            if (string.IsNullOrWhiteSpace(packageId)) throw new ArgumentException("packageId is required", "packageId");
            lock (_sync) { _lastWarnings.Clear(); }
            return _store.LoadCurrent(packageId);
        }

        /// <summary>
        /// current.Version==0 时创建并保存 v1 快照（即使没有任何术语；ChangeLog 记 Operation="initialize"，
        /// Actor="system"），返回新文档；current.Version&gt;0 时原样返回同一实例（不写盘、不升版本）。
        /// 负版本号抛 ArgumentException。保存失败按统一策略抛出。
        /// </summary>
        public GlossaryDocument EnsureInitialVersion(GlossaryDocument current)
        {
            lock (_sync)
            {
                _lastWarnings.Clear();
                if (current == null) throw new ArgumentNullException("current");
                if (current.Version > 0) return current;
                if (current.Version < 0) throw new ArgumentException("current.Version must be >= 0", "current");
                string packageKey = RequirePackage(current);
                string now = RcleTime.NowUtc();
                GlossaryDocument working;
                int newVersion;
                BeginNextVersion(current, packageKey, now, out working, out newVersion);
                working.ChangeLog.Add(new GlossaryChange
                {
                    Version = newVersion,
                    AtUtc = now,
                    Actor = GlossaryActors.System,
                    Operation = GlossaryOperations.Initialize,
                    TermId = null,
                    BatchId = null,
                    SourceTerm = null,
                    SenseId = null,
                    PreviousTarget = null,
                    NewTarget = null,
                    PreviousStatus = null,
                    NewStatus = null,
                    Note = "initial glossary snapshot; terms=" + working.Terms.Count + "; conflicts=" + working.Conflicts.Count
                });
                return Commit(working);
            }
        }

        // ================================================================ AI append

        /// <summary>
        /// 追加一批 AI 术语提议。绝不抛异常（连 current==null、additions 内坏数据、保存失败都不抛；见 LastAppend*）。
        /// 规则摘要：
        ///   * 清洗：SourceTerm/TargetTerm（trim 后）为空 → skipped；Confidence clamp 到 [0,1]（NaN→0）；
        ///     Examples/SourceEvidence 归一为去空、去重、非 null 列表；Definition/Domain/UsageCondition 为 trim 后字符串。
        ///   * 新 (source, sense) → Candidate，FirstSeenVersion=LastConfirmedVersion=本次新版本号，CreatedBy="ai"；
        ///     SourceEvidence = addition.SourceEvidence + batchId（非空时）+ 当批命中的 "batchId:unitId" 证据。
        ///     有 batchUnits 时只做证据增强，不因此剔除任何 addition。
        ///   * 已有同 (source, sense) 同 target（trim、Ordinal）→ unchanged，完全不改元数据、不升版本。
        ///     已有同 (source, sense) 不同 target → 新建 Open 冲突（ExistingTermId 指向旧条目；旧条目完全不变），
        ///     不修改任何既有条目（无论其状态是 Candidate/Approved/Locked/HumanModified）。
        ///     已有条目为 Deprecated 时，即使 target 相同也登记 Open 冲突（AI 不可复活弃用条目）。
        ///     已有 Open 冲突 (source/sense/proposedTarget) 时再次提交同一提议 → unchanged，不重复登记。
        ///   * 只要有新增 term 或新 conflict：Version=current.Version+1，写 PreviousContentHash/UpdatedAtUtc/ContentHash，
        ///     ChangeLog 追加 ai.add / ai.conflict 记录，然后 SaveNewVersion。
        ///     全部 unchanged 或全部 skipped 或 additions 为空 → 不保存、不升版本，Changed=false，Version=current.Version。
        ///   * current.Version==0 且有有效新增时直接保存为 v1（不强制先 initialize）；空请求不会自动升 v1。
        /// 返回：Changed/Version/AddedTerms/AddedConflicts/Unchanged/Conflicts（仅本次新建的冲突）。
        /// </summary>
        public GlossaryAppendResult AppendAiAdditions(GlossaryDocument current, IList<GlossaryAddition> additions, string batchId, IEnumerable<TranslationUnit> batchUnits = null)
        {
            lock (_sync)
            {
                _lastWarnings.Clear();
                _lastAppendWarnings.Clear();
                _lastAppendSkipped = 0;
                _lastAppendError = null;
                var result = new GlossaryAppendResult();
                try
                {
                    return AppendAiAdditionsCore(current, additions, batchId, batchUnits, result);
                }
                catch (Exception ex)
                {
                    _lastAppendError = ex.GetType().Name + ": " + ex.Message;
                    AppendWarn("appendFailed:" + _lastAppendError);
                    result.Changed = false;
                    result.Version = current != null ? current.Version : 0;
                    result.AddedTerms = 0;
                    result.AddedConflicts = 0;
                    result.Unchanged = 0;
                    result.Conflicts = new List<GlossaryConflict>();
                    return result;
                }
            }
        }

        private GlossaryAppendResult AppendAiAdditionsCore(GlossaryDocument current, IList<GlossaryAddition> additions, string batchId, IEnumerable<TranslationUnit> batchUnits, GlossaryAppendResult result)
        {
            if (current == null)
            {
                AppendWarn("appendIgnored:current==null");
                result.Version = 0;
                return result;
            }
            result.Version = current.Version;
            if (current.Version < 0)
            {
                AppendWarn("appendIgnored:negativeCurrentVersion:" + current.Version);
                return result;
            }
            if (string.IsNullOrWhiteSpace(current.ModPackageId))
            {
                AppendWarn("appendIgnored:missingModPackageId");
                return result;
            }
            if (additions == null || additions.Count == 0) return result;

            string packageKey = NormalizePackageId(current.ModPackageId);
            string batch = string.IsNullOrWhiteSpace(batchId) ? null : batchId.Trim();

            List<TranslationUnit> units = new List<TranslationUnit>();
            if (batchUnits != null)
            {
                try
                {
                    foreach (TranslationUnit u in batchUnits)
                    {
                        if (u != null) units.Add(u);
                    }
                }
                catch (Exception ex)
                {
                    AppendWarn("batchUnitsIgnored:" + ex.Message);
                    units.Clear();
                }
            }

            // ---- 清洗
            var cleaned = new List<CleanedAddition>();
            for (int i = 0; i < additions.Count; i++)
            {
                GlossaryAddition a = additions[i];
                if (a == null)
                {
                    _lastAppendSkipped++;
                    AppendWarn("addition[" + i + "]Skipped:null");
                    continue;
                }
                string source = (a.SourceTerm ?? "").Trim();
                string target = (a.TargetTerm ?? "").Trim();
                if (source.Length == 0 || target.Length == 0)
                {
                    _lastAppendSkipped++;
                    AppendWarn("addition[" + i + "]Skipped:missingSourceOrTarget");
                    continue;
                }
                string sourceKey = RcleIds.NormalizeTermKey(source);
                if (sourceKey.Length == 0)
                {
                    _lastAppendSkipped++;
                    AppendWarn("addition[" + i + "]Skipped:emptySourceKey");
                    continue;
                }
                var c = new CleanedAddition
                {
                    Index = i,
                    Source = source,
                    SourceKey = sourceKey,
                    Target = target,
                    Definition = (a.Definition ?? "").Trim(),
                    Domain = (a.Domain ?? "").Trim(),
                    UsageCondition = (a.UsageCondition ?? "").Trim(),
                    Examples = CleanList(a.Examples),
                    Evidence = CleanList(a.SourceEvidence),
                    Confidence = Clamp01(a.Confidence)
                };
                c.SenseId = ResolveSenseId(source, a.SenseId, c.Definition);
                if (batch != null) AddUnique(c.Evidence, batch);
                if (units.Count > 0)
                {
                    foreach (TranslationUnit u in units)
                    {
                        if (string.IsNullOrEmpty(u.Id)) continue;
                        if (!string.IsNullOrWhiteSpace(u.ModPackageId)
                            && !string.Equals(u.ModPackageId.Trim(), packageKey, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!GlossarySelector.SourceTermAppears(source, u.SourceText)) continue;
                        AddUnique(c.Evidence, (batch != null ? batch + ":" : "") + u.Id.Trim());
                    }
                }
                cleaned.Add(c);
            }
            if (cleaned.Count == 0)
            {
                result.Version = current.Version;
                return result;
            }

            // ---- 在克隆副本上应用；只有真正变化才提交
            GlossaryDocument working = current.Clone();
            GlossaryStore.NormalizeLists(working);
            int newVersion = current.Version + 1;
            string now = RcleTime.NowUtc();
            var newTerms = new List<GlossaryTerm>();
            var newConflicts = new List<GlossaryConflict>();
            var newChanges = new List<GlossaryChange>();
            int unchanged = 0;

            foreach (CleanedAddition c in cleaned)
            {
                int existingIndex = FindTermIndexByKey(working, c.Source, c.SenseId);
                if (existingIndex < 0)
                {
                    var term = new GlossaryTerm
                    {
                        TermId = RcleIds.TermId(packageKey, c.Source, c.SenseId),
                        ModPackageId = packageKey,
                        SourceTerm = c.Source,
                        TargetTerm = c.Target,
                        SenseId = c.SenseId,
                        Definition = c.Definition,
                        Domain = c.Domain,
                        UsageCondition = c.UsageCondition,
                        Examples = c.Examples,
                        SourceEvidence = c.Evidence,
                        Confidence = c.Confidence,
                        Status = GlossaryStatuses.Candidate,
                        FirstSeenVersion = newVersion,
                        LastConfirmedVersion = newVersion,
                        CreatedBy = GlossaryActors.Ai,
                        UpdatedAtUtc = now,
                        HumanModified = false,
                        UsageCount = 0
                    };
                    working.Terms.Add(term);
                    newTerms.Add(term);
                    newChanges.Add(new GlossaryChange
                    {
                        Version = newVersion,
                        AtUtc = now,
                        Actor = GlossaryActors.Ai,
                        Operation = GlossaryOperations.AiAdd,
                        TermId = term.TermId,
                        BatchId = batch,
                        SourceTerm = c.Source,
                        SenseId = c.SenseId,
                        PreviousTarget = null,
                        NewTarget = c.Target,
                        PreviousStatus = null,
                        NewStatus = GlossaryStatuses.Candidate,
                        Note = "added AI candidate; evidence=" + c.Evidence.Count
                    });
                    continue;
                }

                GlossaryTerm existing = working.Terms[existingIndex];
                if (existing == null) continue; // 克隆后不会出现 null（JSON 往返会丢弃 null 元素），仅防御
                string existingTarget = (existing.TargetTerm ?? "").Trim();
                string existingStatus = existing.Status ?? "";
                string existingTermId = EffectiveTermId(working, existing);
                bool deprecated = string.Equals(existingStatus, GlossaryStatuses.Deprecated, StringComparison.OrdinalIgnoreCase);

                if (deprecated)
                {
                    // AI 不得复活/改动 Deprecated 条目：即使 target 相同也登记冲突，由人工决定。
                    if (HasOpenConflict(working, packageKey, c.SourceKey, c.SenseId, c.Target))
                    {
                        unchanged++;
                        AppendWarn("addition[" + c.Index + "]DuplicateOpenConflict:deprecated");
                        continue;
                    }
                    GlossaryConflict conflict = BuildConflict(working, existing, existingTermId, c, newVersion, now, batch, packageKey, true);
                    working.Conflicts.Add(conflict);
                    newConflicts.Add(conflict);
                    newChanges.Add(BuildConflictChange(conflict, existing, newVersion, now, batch, c, true));
                    continue;
                }

                if (!string.Equals(existingTarget, c.Target, StringComparison.Ordinal))
                {
                    if (HasOpenConflict(working, packageKey, c.SourceKey, c.SenseId, c.Target))
                    {
                        unchanged++;
                        AppendWarn("addition[" + c.Index + "]DuplicateOpenConflict");
                        continue;
                    }
                    GlossaryConflict conflict = BuildConflict(working, existing, existingTermId, c, newVersion, now, batch, packageKey, false);
                    working.Conflicts.Add(conflict);
                    newConflicts.Add(conflict);
                    newChanges.Add(BuildConflictChange(conflict, existing, newVersion, now, batch, c, false));
                    continue;
                }

                // 同 target：完全 unchanged（不更新任何元数据）
                unchanged++;
            }

            if (newTerms.Count == 0 && newConflicts.Count == 0)
            {
                result.Version = current.Version;
                result.Unchanged = unchanged;
                return result;
            }

            if (working.SchemaVersion <= 0) working.SchemaVersion = 1;
            working.ModPackageId = packageKey;
            working.Version = newVersion;
            working.PreviousContentHash = current.ContentHash ?? "";
            if (string.IsNullOrEmpty(working.CreatedAtUtc)) working.CreatedAtUtc = now;
            working.UpdatedAtUtc = now;
            working.ChangeLog.AddRange(newChanges);
            working.ContentHash = ComputeContentHash(working);

            try
            {
                _store.SaveNewVersion(working);
            }
            catch (Exception ex)
            {
                _lastAppendError = ex.GetType().Name + ": " + ex.Message;
                AppendWarn("appendSaveFailed:" + _lastAppendError);
                result.Changed = false;
                result.Version = current.Version;
                result.AddedTerms = 0;
                result.AddedConflicts = 0;
                result.Unchanged = 0;
                result.Conflicts = new List<GlossaryConflict>();
                return result;
            }

            result.Changed = true;
            result.Version = newVersion;
            result.AddedTerms = newTerms.Count;
            result.AddedConflicts = newConflicts.Count;
            result.Unchanged = unchanged;
            result.Conflicts = new List<GlossaryConflict>(newConflicts);
            return result;
        }

        private sealed class CleanedAddition
        {
            public int Index;
            public string Source;
            public string SourceKey;
            public string Target;
            public string SenseId;
            public string Definition;
            public string Domain;
            public string UsageCondition;
            public List<string> Examples;
            public List<string> Evidence;
            public double Confidence;
        }

        private static GlossaryConflict BuildConflict(GlossaryDocument working, GlossaryTerm existing, string existingTermId, CleanedAddition c, int newVersion, string now, string batch, string packageKey, bool deprecated)
        {
            string conflictSource = existing.SourceTerm ?? c.Source;
            return new GlossaryConflict
            {
                ConflictId = RcleIds.ConflictId(packageKey, conflictSource, c.SenseId, c.Target, newVersion),
                ModPackageId = packageKey,
                SourceTerm = conflictSource,
                SenseId = c.SenseId,
                ExistingTermId = existingTermId,
                ExistingTarget = (existing.TargetTerm ?? "").Trim(),
                ProposedTarget = c.Target,
                ProposedDefinition = c.Definition,
                ProposedDomain = c.Domain,
                ProposedConfidence = c.Confidence,
                BatchId = batch,
                CreatedAtUtc = now,
                Status = GlossaryConflictStatuses.Open,
                Version = newVersion
            };
        }

        private static GlossaryChange BuildConflictChange(GlossaryConflict conflict, GlossaryTerm existing, int newVersion, string now, string batch, CleanedAddition c, bool deprecated)
        {
            string existingTarget = (existing.TargetTerm ?? "").Trim();
            string existingStatus = existing.Status ?? "";
            return new GlossaryChange
            {
                Version = newVersion,
                AtUtc = now,
                Actor = GlossaryActors.Ai,
                Operation = GlossaryOperations.AiConflict,
                TermId = EffectiveTermIdForConflict(existing, conflict),
                BatchId = batch,
                SourceTerm = existing.SourceTerm ?? c.Source,
                SenseId = c.SenseId,
                PreviousTarget = existingTarget,
                NewTarget = existingTarget,
                PreviousStatus = existingStatus,
                NewStatus = existingStatus,
                Note = "conflictId=" + conflict.ConflictId + "; proposedTarget=" + c.Target
                    + (deprecated ? "; existing term is Deprecated; AI cannot revive it" : "; existing target differs; existing term left unchanged")
            };
        }

        private static string EffectiveTermIdForConflict(GlossaryTerm existing, GlossaryConflict conflict)
        {
            if (!string.IsNullOrWhiteSpace(existing.TermId)) return existing.TermId;
            return conflict.ExistingTermId;
        }

        // ================================================================ human operations

        /// <summary>
        /// 人工新增术语。默认 lockTerm=true → Status="Locked"；lockTerm=false → 新条目为 "Approved"。
        /// <list type="bullet">
        ///   <item><description>新 (source, sense)：CreatedBy="human"、HumanModified=true、FirstSeenVersion=LastConfirmedVersion=新版本；
        ///   Operation="human.add"。</description></item>
        ///   <item><description>已有 (source, sense) 且 target 相同：人工授权把条目升级为 Locked（lockTerm=true）或 Approved
        ///   （lockTerm=false，原为 Locked 则保持 Locked），标 HumanModified=true，不建冲突；非空 Definition/Domain/
        ///   UsageCondition 会覆盖旧值，Examples/SourceEvidence 取并集，Confidence&gt;0 时更新；仍记录 "human.add"。</description></item>
        ///   <item><description>已有 (source, sense) 但 target 不同：人工授权直接覆盖 TargetTerm 并锁定（lockTerm=false 时为 Approved，
        ///   原 Locked 保持 Locked），不建冲突，ChangeLog 记录 PreviousTarget/NewTarget；不改动已有 Conflicts。</description></item>
        ///   <item><description>完全无实际变化 → 返回原 current、不升版本。无效 source/target 抛 ArgumentException。</description></item>
        /// </list>
        /// </summary>
        public GlossaryDocument AddHumanTerm(GlossaryDocument current, GlossaryAddition addition, string actor, bool lockTerm = true)
        {
            lock (_sync)
            {
                _lastWarnings.Clear();
                if (current == null) throw new ArgumentNullException("current");
                if (addition == null) throw new ArgumentNullException("addition");
                actor = RequireActor(actor);
                string packageKey = RequirePackage(current);

                string source = (addition.SourceTerm ?? "").Trim();
                string target = (addition.TargetTerm ?? "").Trim();
                if (source.Length == 0 || target.Length == 0) throw new ArgumentException("addition.SourceTerm and addition.TargetTerm are required", "addition");
                string sourceKey = RcleIds.NormalizeTermKey(source);
                if (sourceKey.Length == 0) throw new ArgumentException("addition.SourceTerm is invalid", "addition");

                string definition = (addition.Definition ?? "").Trim();
                string domain = (addition.Domain ?? "").Trim();
                string usage = (addition.UsageCondition ?? "").Trim();
                List<string> examples = CleanList(addition.Examples);
                List<string> evidence = CleanList(addition.SourceEvidence);
                double confidence = Clamp01(addition.Confidence);
                string senseId = ResolveSenseId(source, addition.SenseId, definition);
                string now = RcleTime.NowUtc();

                int existingIndex = FindTermIndexByKey(current, source, senseId);
                if (existingIndex < 0)
                {
                    GlossaryDocument newDoc;
                    int newVersion;
                    BeginNextVersion(current, packageKey, now, out newDoc, out newVersion);
                    var term = new GlossaryTerm
                    {
                        TermId = RcleIds.TermId(packageKey, source, senseId),
                        ModPackageId = packageKey,
                        SourceTerm = source,
                        TargetTerm = target,
                        SenseId = senseId,
                        Definition = definition,
                        Domain = domain,
                        UsageCondition = usage,
                        Examples = examples,
                        SourceEvidence = evidence,
                        Confidence = confidence,
                        Status = lockTerm ? GlossaryStatuses.Locked : GlossaryStatuses.Approved,
                        FirstSeenVersion = newVersion,
                        LastConfirmedVersion = newVersion,
                        CreatedBy = "human",
                        UpdatedAtUtc = now,
                        HumanModified = true,
                        UsageCount = 0
                    };
                    newDoc.Terms.Add(term);
                    newDoc.ChangeLog.Add(new GlossaryChange
                    {
                        Version = newVersion,
                        AtUtc = now,
                        Actor = actor,
                        Operation = GlossaryOperations.HumanAdd,
                        TermId = term.TermId,
                        BatchId = null,
                        SourceTerm = source,
                        SenseId = senseId,
                        PreviousTarget = null,
                        NewTarget = target,
                        PreviousStatus = null,
                        NewStatus = term.Status,
                        Note = "human added term; lockTerm=" + (lockTerm ? "true" : "false")
                    });
                    return Commit(newDoc);
                }

                GlossaryTerm oldTerm = current.Terms[existingIndex];
                string oldTarget = (oldTerm.TargetTerm ?? "").Trim();
                string oldStatus = oldTerm.Status ?? "";
                string oldTermId = EffectiveTermId(current, oldTerm);
                bool oldLocked = string.Equals(oldStatus, GlossaryStatuses.Locked, StringComparison.OrdinalIgnoreCase);
                string newStatus = lockTerm ? GlossaryStatuses.Locked : (oldLocked ? GlossaryStatuses.Locked : GlossaryStatuses.Approved);

                GlossaryDocument working;
                int targetVersion;
                BeginNextVersion(current, packageKey, now, out working, out targetVersion);
                int wi = FindTermIndex(working, oldTermId);
                if (wi < 0) wi = FindTermIndexByKey(working, source, senseId);
                if (wi < 0)
                {
                    Warn("addHumanTermTargetDisappeared:" + (oldTerm.TermId ?? ""));
                    return current;
                }
                GlossaryTerm term2 = working.Terms[wi];
                bool changed = false;
                var notes = new List<string>();

                string computedId = RcleIds.TermId(packageKey, source, senseId);
                if (!string.Equals(term2.TermId, computedId, StringComparison.Ordinal))
                {
                    if (!string.IsNullOrEmpty(term2.TermId)) notes.Add("termId:" + term2.TermId + "->" + computedId);
                    term2.TermId = computedId;
                    changed = true;
                }
                if (!string.Equals(term2.SenseId ?? "", senseId, StringComparison.Ordinal))
                {
                    term2.SenseId = senseId;
                    changed = true;
                }
                if (!string.Equals(term2.ModPackageId ?? "", packageKey, StringComparison.Ordinal))
                {
                    term2.ModPackageId = packageKey;
                    changed = true;
                }
                if (!string.Equals(term2.TargetTerm ?? "", target, StringComparison.Ordinal))
                {
                    term2.TargetTerm = target;
                    changed = true;
                    notes.Add("target:" + oldTarget + "->" + target);
                }
                if (!string.Equals(term2.Status ?? "", newStatus, StringComparison.Ordinal))
                {
                    term2.Status = newStatus;
                    changed = true;
                    notes.Add("status:" + oldStatus + "->" + newStatus);
                }
                if (!term2.HumanModified)
                {
                    term2.HumanModified = true;
                    changed = true;
                    notes.Add("humanModified=true");
                }
                if (definition.Length > 0 && !string.Equals(term2.Definition ?? "", definition, StringComparison.Ordinal))
                {
                    term2.Definition = definition;
                    changed = true;
                    notes.Add("definitionUpdated");
                }
                if (domain.Length > 0 && !string.Equals(term2.Domain ?? "", domain, StringComparison.Ordinal))
                {
                    term2.Domain = domain;
                    changed = true;
                    notes.Add("domainUpdated");
                }
                if (usage.Length > 0 && !string.Equals(term2.UsageCondition ?? "", usage, StringComparison.Ordinal))
                {
                    term2.UsageCondition = usage;
                    changed = true;
                    notes.Add("usageConditionUpdated");
                }
                if (examples.Count > 0)
                {
                    if (term2.Examples == null) term2.Examples = new List<string>();
                    int before = term2.Examples.Count;
                    MergeUnique(term2.Examples, examples);
                    if (term2.Examples.Count != before)
                    {
                        changed = true;
                        notes.Add("examplesAdded=" + (term2.Examples.Count - before));
                    }
                }
                if (evidence.Count > 0)
                {
                    if (term2.SourceEvidence == null) term2.SourceEvidence = new List<string>();
                    int before = term2.SourceEvidence.Count;
                    MergeUnique(term2.SourceEvidence, evidence);
                    if (term2.SourceEvidence.Count != before)
                    {
                        changed = true;
                        notes.Add("evidenceAdded=" + (term2.SourceEvidence.Count - before));
                    }
                }
                if (confidence > 0 && Math.Abs(term2.Confidence - confidence) > 1e-12)
                {
                    term2.Confidence = confidence;
                    changed = true;
                    notes.Add("confidenceUpdated");
                }

                if (!changed) return current;

                term2.UpdatedAtUtc = now;
                term2.LastConfirmedVersion = targetVersion;
                string finalTarget = (term2.TargetTerm ?? "").Trim();
                working.ChangeLog.Add(new GlossaryChange
                {
                    Version = targetVersion,
                    AtUtc = now,
                    Actor = actor,
                    Operation = GlossaryOperations.HumanAdd,
                    TermId = term2.TermId,
                    BatchId = null,
                    SourceTerm = term2.SourceTerm ?? source,
                    SenseId = term2.SenseId ?? senseId,
                    PreviousTarget = oldTarget,
                    NewTarget = finalTarget,
                    PreviousStatus = oldStatus,
                    NewStatus = term2.Status ?? newStatus,
                    Note = "human add on existing term" + (notes.Count > 0 ? "; " + string.Join("; ", notes.ToArray()) : "")
                });
                return Commit(working);
            }
        }

        /// <summary>Candidate → Approved。只接受 Candidate；已 Approved/Locked/Deprecated/其他状态返回原文档（部分记警告）、不升版本。找不到返回原文档+警告。</summary>
        public GlossaryDocument ApproveTerm(GlossaryDocument current, string termId, string actor)
        {
            lock (_sync)
            {
                _lastWarnings.Clear();
                if (current == null) throw new ArgumentNullException("current");
                actor = RequireActor(actor);
                string packageKey = RequirePackage(current);
                int index = FindTermIndex(current, termId);
                if (index < 0)
                {
                    Warn("approveTermNotFound:" + (termId ?? ""));
                    return current;
                }
                GlossaryTerm oldTerm = current.Terms[index];
                string oldStatus = oldTerm.Status ?? "";
                if (!string.Equals(oldStatus, GlossaryStatuses.Candidate, StringComparison.OrdinalIgnoreCase))
                {
                    Warn("approveIgnored:term=" + (termId ?? "") + ":status=" + oldStatus);
                    return current;
                }
                string now = RcleTime.NowUtc();
                GlossaryDocument working;
                int newVersion;
                BeginNextVersion(current, packageKey, now, out working, out newVersion);
                GlossaryTerm term = LocateTermForMutation(working, current, oldTerm);
                if (term == null)
                {
                    Warn("approveTermDisappeared:" + (termId ?? ""));
                    return current;
                }
                term.Status = GlossaryStatuses.Approved;
                term.UpdatedAtUtc = now;
                term.LastConfirmedVersion = newVersion;
                working.ChangeLog.Add(new GlossaryChange
                {
                    Version = newVersion,
                    AtUtc = now,
                    Actor = actor,
                    Operation = GlossaryOperations.Approve,
                    TermId = term.TermId,
                    SourceTerm = term.SourceTerm,
                    SenseId = term.SenseId,
                    PreviousTarget = term.TargetTerm,
                    NewTarget = term.TargetTerm,
                    PreviousStatus = oldStatus,
                    NewStatus = term.Status,
                    Note = "approved by human"
                });
                return Commit(working);
            }
        }

        /// <summary>任意非 Deprecated 状态 → Locked。已 Locked 返回原文档不升版本；Deprecated 拒绝（返回原文档+警告）；找不到返回原文档+警告。</summary>
        public GlossaryDocument LockTerm(GlossaryDocument current, string termId, string actor)
        {
            lock (_sync)
            {
                _lastWarnings.Clear();
                if (current == null) throw new ArgumentNullException("current");
                actor = RequireActor(actor);
                string packageKey = RequirePackage(current);
                int index = FindTermIndex(current, termId);
                if (index < 0)
                {
                    Warn("lockTermNotFound:" + (termId ?? ""));
                    return current;
                }
                GlossaryTerm oldTerm = current.Terms[index];
                string oldStatus = oldTerm.Status ?? "";
                if (string.Equals(oldStatus, GlossaryStatuses.Locked, StringComparison.OrdinalIgnoreCase)) return current;
                if (string.Equals(oldStatus, GlossaryStatuses.Deprecated, StringComparison.OrdinalIgnoreCase))
                {
                    Warn("lockRejected:deprecated:" + (termId ?? ""));
                    return current;
                }
                string now = RcleTime.NowUtc();
                GlossaryDocument working;
                int newVersion;
                BeginNextVersion(current, packageKey, now, out working, out newVersion);
                GlossaryTerm term = LocateTermForMutation(working, current, oldTerm);
                if (term == null)
                {
                    Warn("lockTermDisappeared:" + (termId ?? ""));
                    return current;
                }
                term.Status = GlossaryStatuses.Locked;
                term.UpdatedAtUtc = now;
                term.LastConfirmedVersion = newVersion;
                working.ChangeLog.Add(new GlossaryChange
                {
                    Version = newVersion,
                    AtUtc = now,
                    Actor = actor,
                    Operation = GlossaryOperations.Lock,
                    TermId = term.TermId,
                    SourceTerm = term.SourceTerm,
                    SenseId = term.SenseId,
                    PreviousTarget = term.TargetTerm,
                    NewTarget = term.TargetTerm,
                    PreviousStatus = oldStatus,
                    NewStatus = term.Status,
                    Note = "locked by human"
                });
                return Commit(working);
            }
        }

        /// <summary>Locked → Approved（解除锁定但仍受 AI 保护）。非 Locked 返回原文档不升版本（Candidate/Deprecated 等记警告）；找不到返回原文档+警告。</summary>
        public GlossaryDocument UnlockTerm(GlossaryDocument current, string termId, string actor)
        {
            lock (_sync)
            {
                _lastWarnings.Clear();
                if (current == null) throw new ArgumentNullException("current");
                actor = RequireActor(actor);
                string packageKey = RequirePackage(current);
                int index = FindTermIndex(current, termId);
                if (index < 0)
                {
                    Warn("unlockTermNotFound:" + (termId ?? ""));
                    return current;
                }
                GlossaryTerm oldTerm = current.Terms[index];
                string oldStatus = oldTerm.Status ?? "";
                if (!string.Equals(oldStatus, GlossaryStatuses.Locked, StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.Equals(oldStatus, GlossaryStatuses.Approved, StringComparison.OrdinalIgnoreCase))
                    {
                        Warn("unlockIgnored:term=" + (termId ?? "") + ":status=" + oldStatus);
                    }
                    return current;
                }
                string now = RcleTime.NowUtc();
                GlossaryDocument working;
                int newVersion;
                BeginNextVersion(current, packageKey, now, out working, out newVersion);
                GlossaryTerm term = LocateTermForMutation(working, current, oldTerm);
                if (term == null)
                {
                    Warn("unlockTermDisappeared:" + (termId ?? ""));
                    return current;
                }
                term.Status = GlossaryStatuses.Approved;
                term.UpdatedAtUtc = now;
                term.LastConfirmedVersion = newVersion;
                working.ChangeLog.Add(new GlossaryChange
                {
                    Version = newVersion,
                    AtUtc = now,
                    Actor = actor,
                    Operation = GlossaryOperations.Unlock,
                    TermId = term.TermId,
                    SourceTerm = term.SourceTerm,
                    SenseId = term.SenseId,
                    PreviousTarget = term.TargetTerm,
                    NewTarget = term.TargetTerm,
                    PreviousStatus = oldStatus,
                    NewStatus = term.Status,
                    Note = "unlocked by human; status=Approved"
                });
                return Commit(working);
            }
        }

        /// <summary>任意非 Deprecated 状态 → Deprecated（保留历史；人工可弃用 Locked/Approved/Candidate）。已 Deprecated 返回原文档不升版本；找不到返回原文档+警告。reason 记入 ChangeLog.Note。</summary>
        public GlossaryDocument DeprecateTerm(GlossaryDocument current, string termId, string actor, string reason = null)
        {
            lock (_sync)
            {
                _lastWarnings.Clear();
                if (current == null) throw new ArgumentNullException("current");
                actor = RequireActor(actor);
                string packageKey = RequirePackage(current);
                int index = FindTermIndex(current, termId);
                if (index < 0)
                {
                    Warn("deprecateTermNotFound:" + (termId ?? ""));
                    return current;
                }
                GlossaryTerm oldTerm = current.Terms[index];
                string oldStatus = oldTerm.Status ?? "";
                if (string.Equals(oldStatus, GlossaryStatuses.Deprecated, StringComparison.OrdinalIgnoreCase)) return current;
                string now = RcleTime.NowUtc();
                GlossaryDocument working;
                int newVersion;
                BeginNextVersion(current, packageKey, now, out working, out newVersion);
                GlossaryTerm term = LocateTermForMutation(working, current, oldTerm);
                if (term == null)
                {
                    Warn("deprecateTermDisappeared:" + (termId ?? ""));
                    return current;
                }
                term.Status = GlossaryStatuses.Deprecated;
                term.UpdatedAtUtc = now;
                term.LastConfirmedVersion = newVersion;
                working.ChangeLog.Add(new GlossaryChange
                {
                    Version = newVersion,
                    AtUtc = now,
                    Actor = actor,
                    Operation = GlossaryOperations.Deprecate,
                    TermId = term.TermId,
                    SourceTerm = term.SourceTerm,
                    SenseId = term.SenseId,
                    PreviousTarget = term.TargetTerm,
                    NewTarget = term.TargetTerm,
                    PreviousStatus = oldStatus,
                    NewStatus = term.Status,
                    Note = string.IsNullOrWhiteSpace(reason) ? "deprecated by human" : reason.Trim()
                });
                return Commit(working);
            }
        }

        /// <summary>
        /// 人工编辑术语（可改 target/definition/sense/usageCondition，即使 Locked；锁不受影响）。
        /// 规则：
        ///   * 参数为 null 表示该字段不变；newUsageCondition/newDefinition 传空字符串表示清空；newTargetTerm 传空/空白 → 拒绝；
        ///   * newSenseId 仅在非空白时生效（先规范化）；若与同一 source 下另一个条目（不同条目）的 sense 冲突 →
        ///     返回原 current、不保存、不破坏数据，并记警告；
        ///   * 改了 sense 会重算 TermId（旧 TermId 写进 ChangeLog.Note 的 previousTermId），旧的开区间冲突不会被自动改写；
        ///   * 任一字段/状态实际变化 → HumanModified=true、新版本、Operation="edit"，Before/After 记入 ChangeLog；
        ///     lockAfterEdit=true 时把状态设为 Locked（适用任何状态，包括 Deprecated，即人工复活）；
        ///     无实际变化（含 lockAfterEdit 已 Locked、全参数相同）→ 返回原 current 不升版本；
        ///   * 找不到 term → 返回原 current + 警告。
        /// </summary>
        public GlossaryDocument EditTerm(GlossaryDocument current, string termId, string actor, string newTargetTerm = null, string newDefinition = null, string newSenseId = null, string newUsageCondition = null, bool lockAfterEdit = false)
        {
            lock (_sync)
            {
                _lastWarnings.Clear();
                if (current == null) throw new ArgumentNullException("current");
                actor = RequireActor(actor);
                string packageKey = RequirePackage(current);
                int index = FindTermIndex(current, termId);
                if (index < 0)
                {
                    Warn("editTermNotFound:" + (termId ?? ""));
                    return current;
                }
                GlossaryTerm old = current.Terms[index];
                string oldSource = old.SourceTerm ?? "";
                string sourceKey = RcleIds.NormalizeTermKey(oldSource);
                if (sourceKey.Length == 0)
                {
                    Warn("editRejected:emptySourceTerm:" + (termId ?? ""));
                    return current;
                }
                string oldTargetRaw = old.TargetTerm ?? "";
                string oldTarget = oldTargetRaw.Trim();
                string oldStatus = old.Status ?? "";
                string oldDefinition = old.Definition ?? "";
                string oldUsage = old.UsageCondition ?? "";
                string oldSenseRaw = old.SenseId ?? "";
                string oldSenseKey = RcleIds.NormalizeSenseKey(oldSenseRaw);
                string oldTermId = EffectiveTermId(current, old);

                string finalTarget = oldTarget;
                if (newTargetTerm != null)
                {
                    finalTarget = newTargetTerm.Trim();
                    if (finalTarget.Length == 0)
                    {
                        Warn("editRejected:emptyTarget:" + (termId ?? ""));
                        return current;
                    }
                }
                string finalDefinition = newDefinition != null ? newDefinition.Trim() : oldDefinition;
                string finalUsage = newUsageCondition != null ? newUsageCondition.Trim() : oldUsage;
                string finalSense = oldSenseKey;
                if (!string.IsNullOrWhiteSpace(newSenseId))
                {
                    string normalizedSense = RcleIds.NormalizeSenseKey(newSenseId);
                    if (normalizedSense.Length == 0)
                    {
                        Warn("editRejected:invalidSenseId:" + (termId ?? ""));
                        return current;
                    }
                    finalSense = normalizedSense;
                }
                bool senseKeyChanged = !string.Equals(oldSenseKey, finalSense, StringComparison.Ordinal);
                if (senseKeyChanged)
                {
                    for (int i = 0; i < current.Terms.Count; i++)
                    {
                        if (i == index) continue;
                        GlossaryTerm other = current.Terms[i];
                        if (other == null || !TermOwnedBy(other, current)) continue;
                        if (string.Equals(RcleIds.NormalizeTermKey(other.SourceTerm), sourceKey, StringComparison.Ordinal)
                            && string.Equals(RcleIds.NormalizeSenseKey(other.SenseId), finalSense, StringComparison.Ordinal))
                        {
                            Warn("editRejected:senseCollision:" + oldSource + "/" + finalSense + " already used by " + EffectiveTermId(current, other));
                            return current;
                        }
                    }
                }

                string finalTermId = RcleIds.TermId(packageKey, oldSource, finalSense);
                bool targetChanged = !string.Equals(oldTargetRaw, finalTarget, StringComparison.Ordinal);
                bool definitionChanged = !string.Equals(oldDefinition, finalDefinition, StringComparison.Ordinal);
                bool usageChanged = !string.Equals(oldUsage, finalUsage, StringComparison.Ordinal);
                bool senseRawChanged = !string.Equals(oldSenseRaw, finalSense, StringComparison.Ordinal);
                bool termIdChanged = !string.Equals(oldTermId, finalTermId, StringComparison.Ordinal);
                bool statusChanged = lockAfterEdit && !string.Equals(oldStatus, GlossaryStatuses.Locked, StringComparison.Ordinal);
                if (!targetChanged && !definitionChanged && !usageChanged && !senseRawChanged && !termIdChanged && !statusChanged)
                {
                    return current;
                }

                string now = RcleTime.NowUtc();
                GlossaryDocument working;
                int newVersion;
                BeginNextVersion(current, packageKey, now, out working, out newVersion);
                int wi = FindTermIndex(working, oldTermId);
                if (wi < 0) wi = FindTermIndexByKey(working, oldSource, oldSenseKey);
                if (wi < 0)
                {
                    Warn("editTermDisappeared:" + (termId ?? ""));
                    return current;
                }
                GlossaryTerm term = working.Terms[wi];
                term.TargetTerm = finalTarget;
                term.Definition = finalDefinition;
                term.UsageCondition = finalUsage;
                term.SenseId = finalSense;
                term.TermId = finalTermId;
                if (!string.Equals(term.ModPackageId ?? "", packageKey, StringComparison.Ordinal)) term.ModPackageId = packageKey;
                if (lockAfterEdit) term.Status = GlossaryStatuses.Locked;
                term.HumanModified = true;
                term.UpdatedAtUtc = now;
                term.LastConfirmedVersion = newVersion;

                var notes = new List<string>();
                if (senseRawChanged || senseKeyChanged) notes.Add("senseId:" + oldSenseRaw + "->" + finalSense);
                if (termIdChanged) notes.Add("previousTermId=" + (oldTermId ?? "") + "; termId=" + finalTermId);
                if (targetChanged) notes.Add("target:" + oldTarget + "->" + finalTarget);
                if (definitionChanged) notes.Add("definition:" + oldDefinition + "->" + finalDefinition);
                if (usageChanged) notes.Add("usageCondition:" + oldUsage + "->" + finalUsage);
                if (lockAfterEdit) notes.Add("lockAfterEdit=true");
                if (notes.Count == 0) notes.Add("edited");

                working.ChangeLog.Add(new GlossaryChange
                {
                    Version = newVersion,
                    AtUtc = now,
                    Actor = actor,
                    Operation = GlossaryOperations.Edit,
                    TermId = finalTermId,
                    BatchId = null,
                    SourceTerm = oldSource,
                    SenseId = finalSense,
                    PreviousTarget = oldTarget,
                    NewTarget = finalTarget,
                    PreviousStatus = oldStatus,
                    NewStatus = term.Status ?? (lockAfterEdit ? GlossaryStatuses.Locked : oldStatus),
                    Note = string.Join("; ", notes.ToArray())
                });
                return Commit(working);
            }
        }

        /// <summary>
        /// 人工解决冲突（必须属于该 Mod；已 Resolved/Dismissed 的冲突再次处理返回原文档+警告）。
        /// acceptProposed=true：把冲突指向的 existing term 的 TargetTerm 改为 ProposedTarget，
        ///   HumanModified=true，状态保持 Locked 若原本 Locked，否则提升为 Approved；不修改 Definition/Domain。
        ///   若按 ExistingTermId、再按 (source, sense) 都找不到 existing term（例如该条目被改过 sense），
        ///   则用冲突里的 Proposed* 字段新建一个 Approved 条目（CreatedBy="human"，FirstSeenVersion=新版本）。
        ///   冲突 Status="Resolved"，Resolution="accepted[: note]"，ResolvedBy=actor，ResolvedAtUtc=now。
        /// acceptProposed=false：只把冲突 Status="Dismissed"，Resolution="dismissed[: note]"，术语完全不变。
        /// 两种情况都升版本并写 Operation="resolveConflict" 的 ChangeLog；note 同时写入 Resolution 与 ChangeLog.Note。
        /// </summary>
        public GlossaryDocument ResolveConflict(GlossaryDocument current, string conflictId, string actor, bool acceptProposed, string note = null)
        {
            lock (_sync)
            {
                _lastWarnings.Clear();
                if (current == null) throw new ArgumentNullException("current");
                actor = RequireActor(actor);
                string packageKey = RequirePackage(current);
                int conflictIndex = FindConflictIndex(current, conflictId);
                if (conflictIndex < 0)
                {
                    Warn("resolveConflictNotFound:" + (conflictId ?? ""));
                    return current;
                }
                GlossaryConflict oldConflict = current.Conflicts[conflictIndex];
                string oldConflictStatus = oldConflict.Status ?? "";
                if (!string.Equals(oldConflictStatus, GlossaryConflictStatuses.Open, StringComparison.OrdinalIgnoreCase))
                {
                    Warn("resolveConflictNotOpen:" + (conflictId ?? "") + ":status=" + oldConflictStatus);
                    return current;
                }
                string conflictSource = (oldConflict.SourceTerm ?? "").Trim();
                string conflictSenseKey = RcleIds.NormalizeSenseKey(oldConflict.SenseId);
                string proposedTarget = (oldConflict.ProposedTarget ?? "").Trim();
                string proposedDefinition = (oldConflict.ProposedDefinition ?? "").Trim();
                if (acceptProposed && (conflictSource.Length == 0 || proposedTarget.Length == 0))
                {
                    Warn("resolveConflictInvalid:" + (conflictId ?? "") + ":missingSourceOrProposedTarget");
                    return current;
                }

                int existingIndex = FindTermIndex(current, oldConflict.ExistingTermId);
                if (existingIndex < 0) existingIndex = FindTermIndexByKey(current, conflictSource, conflictSenseKey);
                if (existingIndex < 0 && acceptProposed)
                {
                    string generatedSense = ResolveSenseId(conflictSource, oldConflict.SenseId, proposedDefinition);
                    if (!string.Equals(generatedSense, conflictSenseKey, StringComparison.Ordinal))
                    {
                        existingIndex = FindTermIndexByKey(current, conflictSource, generatedSense);
                    }
                }
                GlossaryTerm oldExisting = existingIndex >= 0 ? current.Terms[existingIndex] : null;
                string oldExistingTarget = oldExisting != null ? (oldExisting.TargetTerm ?? "").Trim() : null;
                string oldExistingStatus = oldExisting != null ? (oldExisting.Status ?? "") : null;
                string oldExistingId = oldExisting != null ? EffectiveTermId(current, oldExisting) : null;

                string now = RcleTime.NowUtc();
                GlossaryDocument working;
                int newVersion;
                BeginNextVersion(current, packageKey, now, out working, out newVersion);
                int wci = FindConflictIndex(working, oldConflict.ConflictId);
                if (wci < 0)
                {
                    Warn("resolveConflictDisappeared:" + (conflictId ?? ""));
                    return current;
                }
                GlossaryConflict conflict = working.Conflicts[wci];
                string resolution = BuildResolution(acceptProposed, note);
                conflict.Status = acceptProposed ? GlossaryConflictStatuses.Resolved : GlossaryConflictStatuses.Dismissed;
                conflict.Resolution = resolution;
                conflict.ResolvedBy = actor;
                conflict.ResolvedAtUtc = now;

                string changeTermId;
                string changeSource = oldExisting != null && !string.IsNullOrWhiteSpace(oldExisting.SourceTerm) ? oldExisting.SourceTerm : conflictSource;
                string changeSense;
                string prevTarget;
                string newTarget;
                string prevStatus;
                string newStatus;
                string changeNote = "conflictId=" + oldConflict.ConflictId + "; conflictStatus=" + conflict.Status + "; resolution=" + resolution;

                if (acceptProposed)
                {
                    if (oldExisting != null)
                    {
                        int wi = FindTermIndex(working, oldExistingId);
                        if (wi < 0) wi = FindTermIndexByKey(working, conflictSource, conflictSenseKey);
                        if (wi < 0)
                        {
                            Warn("resolveConflictExistingDisappeared:" + (conflictId ?? ""));
                            return current;
                        }
                        GlossaryTerm term = working.Terms[wi];
                        string finalStatus = string.Equals(oldExistingStatus, GlossaryStatuses.Locked, StringComparison.OrdinalIgnoreCase)
                            ? GlossaryStatuses.Locked
                            : GlossaryStatuses.Approved;
                        term.TargetTerm = proposedTarget;
                        term.Status = finalStatus;
                        term.HumanModified = true;
                        term.UpdatedAtUtc = now;
                        term.LastConfirmedVersion = newVersion;
                        if (string.IsNullOrWhiteSpace(term.ModPackageId)) term.ModPackageId = packageKey;
                        changeTermId = term.TermId;
                        changeSense = term.SenseId ?? conflictSenseKey;
                        prevTarget = oldExistingTarget;
                        newTarget = proposedTarget;
                        prevStatus = oldExistingStatus;
                        newStatus = finalStatus;
                        changeNote += "; applied proposed target to existing term";
                    }
                    else
                    {
                        string finalSense = ResolveSenseId(conflictSource, oldConflict.SenseId, proposedDefinition);
                        GlossaryTerm collision = null;
                        int collisionIndex = FindTermIndexByKey(working, conflictSource, finalSense);
                        if (collisionIndex >= 0) collision = working.Terms[collisionIndex];
                        if (collision != null)
                        {
                            Warn("resolveConflictKeyCollision:" + (conflictId ?? ""));
                            return current;
                        }
                        var term = new GlossaryTerm
                        {
                            TermId = RcleIds.TermId(packageKey, conflictSource, finalSense),
                            ModPackageId = packageKey,
                            SourceTerm = conflictSource,
                            TargetTerm = proposedTarget,
                            SenseId = finalSense,
                            Definition = proposedDefinition,
                            Domain = (oldConflict.ProposedDomain ?? "").Trim(),
                            UsageCondition = "",
                            Examples = new List<string>(),
                            SourceEvidence = new List<string>(),
                            Confidence = Clamp01(oldConflict.ProposedConfidence),
                            Status = GlossaryStatuses.Approved,
                            FirstSeenVersion = newVersion,
                            LastConfirmedVersion = newVersion,
                            CreatedBy = "human",
                            UpdatedAtUtc = now,
                            HumanModified = true,
                            UsageCount = 0
                        };
                        if (!string.IsNullOrWhiteSpace(oldConflict.BatchId)) term.SourceEvidence.Add("batch:" + oldConflict.BatchId.Trim());
                        term.SourceEvidence.Add("conflict:" + oldConflict.ConflictId);
                        working.Terms.Add(term);
                        changeTermId = term.TermId;
                        changeSense = finalSense;
                        prevTarget = null;
                        newTarget = proposedTarget;
                        prevStatus = null;
                        newStatus = GlossaryStatuses.Approved;
                        changeNote += "; created new approved term from accepted proposal";
                    }
                }
                else
                {
                    changeTermId = oldExisting != null ? oldExistingId : (oldConflict.ExistingTermId ?? "");
                    changeSense = oldExisting != null ? (oldExisting.SenseId ?? conflictSenseKey) : (oldConflict.SenseId ?? "");
                    prevTarget = oldExistingTarget;
                    newTarget = oldExistingTarget;
                    prevStatus = oldExistingStatus;
                    newStatus = oldExistingStatus;
                    changeNote += "; conflict dismissed; term unchanged";
                }
                if (!string.IsNullOrWhiteSpace(note)) changeNote += "; note=" + note.Trim();

                working.ChangeLog.Add(new GlossaryChange
                {
                    Version = newVersion,
                    AtUtc = now,
                    Actor = actor,
                    Operation = GlossaryOperations.ResolveConflict,
                    TermId = changeTermId,
                    BatchId = oldConflict.BatchId,
                    SourceTerm = changeSource,
                    SenseId = changeSense,
                    PreviousTarget = prevTarget,
                    NewTarget = newTarget,
                    PreviousStatus = prevStatus,
                    NewStatus = newStatus,
                    Note = changeNote
                });
                return Commit(working);
            }
        }

        /// <summary>
        /// 人工按语义（sourceTerm + senseId，规范化后精确匹配）批量替换该 Mod 内的所有匹配条目（含 Locked/Approved），
        /// 不做字面替换：TargetTerm 恰好等于旧值的其它 source/sense 不受影响。Deprecated 条目被跳过（不复活）。
        /// 只改 TargetTerm、HumanModified=true、UpdatedAtUtc、LastConfirmedVersion；不改变状态、不改 Conflicts。
        /// 无匹配、匹配都已相同、或 source/sense 为空 → 返回原 current 不升版本（后两者/无匹配记警告）。
        /// 有实际变化 → 单个新版本、每个被改条目一条 Operation="replaceBySense" 的 ChangeLog。
        /// newTargetTerm 为空抛 ArgumentException；actor 为空抛 ArgumentException。
        /// </summary>
        public GlossaryDocument ReplaceTargetsBySense(GlossaryDocument current, string sourceTerm, string senseId, string newTargetTerm, string actor)
        {
            lock (_sync)
            {
                _lastWarnings.Clear();
                if (current == null) throw new ArgumentNullException("current");
                actor = RequireActor(actor);
                string packageKey = RequirePackage(current);
                string target = (newTargetTerm ?? "").Trim();
                if (target.Length == 0) throw new ArgumentException("newTargetTerm is required", "newTargetTerm");
                string sourceKey = RcleIds.NormalizeTermKey(sourceTerm ?? "");
                string senseKey = RcleIds.NormalizeSenseKey(senseId ?? "");
                if (sourceKey.Length == 0 || senseKey.Length == 0)
                {
                    Warn("replaceBySenseNoMatch:source=" + (sourceTerm ?? "") + ":sense=" + (senseId ?? ""));
                    return current;
                }

                bool anyMatch = false;
                bool anyChange = false;
                if (current.Terms != null)
                {
                    foreach (GlossaryTerm t in current.Terms)
                    {
                        if (t == null || !TermOwnedBy(t, current)) continue;
                        if (!string.Equals(RcleIds.NormalizeTermKey(t.SourceTerm), sourceKey, StringComparison.Ordinal)) continue;
                        if (!string.Equals(RcleIds.NormalizeSenseKey(t.SenseId), senseKey, StringComparison.Ordinal)) continue;
                        anyMatch = true;
                        if (string.Equals(t.Status ?? "", GlossaryStatuses.Deprecated, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!string.Equals((t.TargetTerm ?? "").Trim(), target, StringComparison.Ordinal)) anyChange = true;
                    }
                }
                if (!anyMatch)
                {
                    Warn("replaceBySenseNoMatch:source=" + sourceTerm + ":sense=" + senseId);
                    return current;
                }
                if (!anyChange) return current;

                string now = RcleTime.NowUtc();
                GlossaryDocument working;
                int newVersion;
                BeginNextVersion(current, packageKey, now, out working, out newVersion);
                int changedCount = 0;
                foreach (GlossaryTerm t in working.Terms)
                {
                    if (t == null || !TermOwnedBy(t, working)) continue;
                    if (!string.Equals(RcleIds.NormalizeTermKey(t.SourceTerm), sourceKey, StringComparison.Ordinal)) continue;
                    if (!string.Equals(RcleIds.NormalizeSenseKey(t.SenseId), senseKey, StringComparison.Ordinal)) continue;
                    if (string.Equals(t.Status ?? "", GlossaryStatuses.Deprecated, StringComparison.OrdinalIgnoreCase))
                    {
                        Warn("replaceBySenseSkippedDeprecated:" + EffectiveTermId(working, t));
                        continue;
                    }
                    string oldTarget = (t.TargetTerm ?? "").Trim();
                    if (string.Equals(oldTarget, target, StringComparison.Ordinal)) continue;
                    if (string.IsNullOrWhiteSpace(t.TermId)) t.TermId = RcleIds.TermId(packageKey, t.SourceTerm, t.SenseId);
                    t.TargetTerm = target;
                    t.HumanModified = true;
                    t.UpdatedAtUtc = now;
                    t.LastConfirmedVersion = newVersion;
                    working.ChangeLog.Add(new GlossaryChange
                    {
                        Version = newVersion,
                        AtUtc = now,
                        Actor = actor,
                        Operation = GlossaryOperations.ReplaceBySense,
                        TermId = t.TermId,
                        BatchId = null,
                        SourceTerm = t.SourceTerm,
                        SenseId = t.SenseId,
                        PreviousTarget = oldTarget,
                        NewTarget = target,
                        PreviousStatus = t.Status,
                        NewStatus = t.Status,
                        Note = "semantic batch replacement by normalized source+sense; source=" + sourceKey + "; sense=" + senseKey
                    });
                    changedCount++;
                }
                if (changedCount == 0) return current;
                return Commit(working);
            }
        }

        // ================================================================ private helpers

        private static string NormalizePackageId(string packageId)
        {
            return (packageId ?? "").Trim().ToLowerInvariant();
        }

        private static string RequireActor(string actor)
        {
            if (string.IsNullOrWhiteSpace(actor)) throw new ArgumentException("actor is required", "actor");
            return actor.Trim();
        }

        private static string RequirePackage(GlossaryDocument current)
        {
            if (current == null) throw new ArgumentNullException("current");
            if (current.Version < 0) throw new ArgumentException("current.Version must be >= 0", "current");
            if (string.IsNullOrWhiteSpace(current.ModPackageId)) throw new ArgumentException("current.ModPackageId is required", "current");
            return NormalizePackageId(current.ModPackageId);
        }

        private void Warn(string message)
        {
            _lastWarnings.Add(message);
        }

        private void AppendWarn(string message)
        {
            _lastWarnings.Add(message);
            _lastAppendWarnings.Add(message);
        }

        private static void BeginNextVersion(GlossaryDocument current, string packageKey, string now, out GlossaryDocument working, out int newVersion)
        {
            newVersion = current.Version + 1;
            working = current.Clone();
            GlossaryStore.NormalizeLists(working);
            if (working.SchemaVersion <= 0) working.SchemaVersion = 1;
            working.ModPackageId = packageKey;
            working.Version = newVersion;
            working.PreviousContentHash = current.ContentHash ?? "";
            if (string.IsNullOrEmpty(working.CreatedAtUtc)) working.CreatedAtUtc = now;
            working.UpdatedAtUtc = now;
            working.ContentHash = "";
        }

        private GlossaryDocument Commit(GlossaryDocument working)
        {
            working.ContentHash = ComputeContentHash(working);
            return _store.SaveNewVersion(working);
        }

        private static bool TermOwnedBy(GlossaryTerm term, GlossaryDocument doc)
        {
            if (term == null) return false;
            if (string.IsNullOrWhiteSpace(term.ModPackageId)) return true;
            if (doc == null) return false;
            return string.Equals(term.ModPackageId.Trim(), (doc.ModPackageId ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        }

        private static int FindTermIndex(GlossaryDocument doc, string termId)
        {
            if (doc == null || doc.Terms == null || string.IsNullOrWhiteSpace(termId)) return -1;
            string wanted = termId.Trim();
            for (int i = 0; i < doc.Terms.Count; i++)
            {
                GlossaryTerm t = doc.Terms[i];
                if (t == null || !TermOwnedBy(t, doc)) continue;
                if (string.Equals(t.TermId, wanted, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        private static int FindTermIndexByKey(GlossaryDocument doc, string sourceTerm, string senseId)
        {
            if (doc == null || doc.Terms == null) return -1;
            string sourceKey = RcleIds.NormalizeTermKey(sourceTerm);
            if (sourceKey.Length == 0) return -1;
            string senseKey = RcleIds.NormalizeSenseKey(senseId);
            for (int i = 0; i < doc.Terms.Count; i++)
            {
                GlossaryTerm t = doc.Terms[i];
                if (t == null || !TermOwnedBy(t, doc)) continue;
                if (!string.Equals(RcleIds.NormalizeTermKey(t.SourceTerm), sourceKey, StringComparison.Ordinal)) continue;
                if (!string.Equals(RcleIds.NormalizeSenseKey(t.SenseId), senseKey, StringComparison.Ordinal)) continue;
                return i;
            }
            return -1;
        }

        private static int FindConflictIndex(GlossaryDocument doc, string conflictId)
        {
            if (doc == null || doc.Conflicts == null || string.IsNullOrWhiteSpace(conflictId)) return -1;
            string wanted = conflictId.Trim();
            for (int i = 0; i < doc.Conflicts.Count; i++)
            {
                GlossaryConflict c = doc.Conflicts[i];
                if (c == null) continue;
                if (!string.IsNullOrWhiteSpace(c.ModPackageId)
                    && !string.Equals(c.ModPackageId.Trim(), (doc.ModPackageId ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(c.ConflictId, wanted, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        private static string EffectiveTermId(GlossaryDocument doc, GlossaryTerm term)
        {
            if (term == null) return null;
            if (!string.IsNullOrWhiteSpace(term.TermId)) return term.TermId;
            return RcleIds.TermId(doc != null ? doc.ModPackageId : term.ModPackageId, term.SourceTerm, term.SenseId);
        }

        /// <summary>在克隆后的 working 中按旧 TermId/旧 key 重新定位即将被人工修改的条目（克隆可能丢弃 null 元素，不能复用索引）。</summary>
        private static GlossaryTerm LocateTermForMutation(GlossaryDocument working, GlossaryDocument current, GlossaryTerm oldTerm)
        {
            if (oldTerm == null) return null;
            string oldId = EffectiveTermId(current, oldTerm);
            int wi = FindTermIndex(working, oldId);
            if (wi < 0) wi = FindTermIndexByKey(working, oldTerm.SourceTerm, oldTerm.SenseId);
            if (wi < 0) return null;
            return working.Terms[wi];
        }

        private static bool HasOpenConflict(GlossaryDocument doc, string packageKey, string sourceKey, string senseKey, string proposedTarget)
        {
            if (doc == null || doc.Conflicts == null) return false;
            foreach (GlossaryConflict c in doc.Conflicts)
            {
                if (c == null) continue;
                if (!string.IsNullOrWhiteSpace(c.ModPackageId)
                    && !string.Equals(c.ModPackageId.Trim(), packageKey, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.Equals(c.Status ?? "", GlossaryConflictStatuses.Open, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.Equals(RcleIds.NormalizeTermKey(c.SourceTerm), sourceKey, StringComparison.Ordinal)) continue;
                if (!string.Equals(RcleIds.NormalizeSenseKey(c.SenseId), senseKey, StringComparison.Ordinal)) continue;
                if (!string.Equals((c.ProposedTarget ?? "").Trim(), proposedTarget ?? "", StringComparison.Ordinal)) continue;
                return true;
            }
            return false;
        }

        private static string BuildResolution(bool accepted, string note)
        {
            string value = accepted ? "accepted" : "dismissed";
            if (!string.IsNullOrWhiteSpace(note)) value += ": " + note.Trim();
            return value;
        }

        private static double Clamp01(double value)
        {
            if (double.IsNaN(value)) return 0.0;
            if (value < 0.0) return 0.0;
            if (value > 1.0) return 1.0; // 包括 +Infinity
            return value;
        }

        private static List<string> CleanList(IEnumerable<string> items)
        {
            var result = new List<string>();
            if (items == null) return result;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string raw in items)
            {
                if (raw == null) continue;
                string s = raw.Trim();
                if (s.Length == 0) continue;
                if (seen.Add(s)) result.Add(s);
            }
            return result;
        }

        private static void AddUnique(List<string> list, string value)
        {
            if (list == null || value == null) return;
            if (list.IndexOf(value) < 0) list.Add(value);
        }

        private static void MergeUnique(List<string> target, List<string> extra)
        {
            if (target == null || extra == null) return;
            foreach (string s in extra)
            {
                if (s == null) continue;
                if (target.IndexOf(s) < 0) target.Add(s);
            }
        }
    }
}
