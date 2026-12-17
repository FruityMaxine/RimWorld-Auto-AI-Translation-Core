// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.
// In-game settings tab: Mod Context / Glossary / Batch Translation / Modpack panels.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AutoTranslator_Core.Rcle.Integration;
using Rcle.Core.Models;
using Rcle.Core.Storage;
using RimWorld;
using UnityEngine;
using Verse;

namespace AutoTranslator_Core
{
    public static class RcleTab
    {
        private const int PageSize = 12;
        private static int _subTab;
        private static string _selectedPackageId;
        private static int _modPage;
        private static int _termPage;
        private static int _conflictPage;
        private static int _batchPage;
        private static int _failPage;
        private static int _packPage;
        private static ModpackStats _packStats;
        private static string _packStatsLang;
        private static List<string> _cachedPackageIds;
        private static float _cachedPackageIdsRealtime = -999f;
        private static GlossaryDocument _cachedGlossaryDoc;
        private static string _cachedGlossaryKey;
        private static float _cachedGlossaryRealtime = -999f;
        private static ModStats _cachedBatchStats;
        private static List<BatchRecord> _cachedBatches;
        private static string _cachedBatchStatsKey;
        private static float _cachedBatchStatsRealtime = -999f;
        private static string _editingTermId;
        private static string _editTarget;
        private static string _editDefinition;
        private static string _editGenre;
        private static string _editTech;
        private static string _editWorld;
        private static string _editStyle;
        private static string _editProfileKey = "";
        private static string _newSource = "";
        private static string _newTarget = "";
        private static string _newSense = "";
        private static string _newDefinition = "";
        private static string _statusMessage = "";

        public static void Draw(Listing_Standard l)
        {
            try
            {
                DrawInner(l);
            }
            catch (Exception ex)
            {
                Verse.Widgets.Label(l.GetRect(24f), "RCLE UI error: " + ex.Message);
                Verse.Log.Warning("[RCLE] UI error: " + ex);
            }
        }

        private static void DrawInner(Listing_Standard l)
        {
            var settings = AutoTranslatorMod.Settings;
            if (settings == null) { l.Label("RCLE: settings not ready"); return; }

            Verse.Widgets.CheckboxLabeled(l.GetRect(28f), "启用 RCLE 上下文感知翻译管线（关闭则回退旧管线）", ref settings.RcleEnabled);
            Rect row = l.GetRect(28f);
            Verse.Widgets.Label(new Rect(row.x, row.y + 4f, 110f, 24f), "Modpack 名称");
            settings.RcleProjectName = Verse.Widgets.TextField(new Rect(row.x + 115f, row.y + 3f, 240f, 24f), settings.RcleProjectName ?? "RimWorld Modpack");
            Verse.Widgets.CheckboxLabeled(new Rect(row.x + 370f, row.y + 3f, 300f, 24f), "尝试读取 Steam Workshop 简介", ref settings.RcleSteamMetadataEnabled);

            Rect row2 = l.GetRect(28f);
            Verse.Widgets.Label(new Rect(row2.x, row2.y + 4f, 170f, 24f), "上下文窗口覆盖 (0=自动)");
            string ctxText = Verse.Widgets.TextField(new Rect(row2.x + 175f, row2.y + 3f, 90f, 24f), settings.RcleContextWindowOverride.ToString(CultureInfo.InvariantCulture));
            int ctx;
            if (int.TryParse(ctxText, NumberStyles.Integer, CultureInfo.InvariantCulture, out ctx)) settings.RcleContextWindowOverride = Math.Max(0, ctx);
            Verse.Widgets.Label(new Rect(row2.x + 280f, row2.y + 4f, 170f, 24f), "单请求输出上限 (0=自动)");
            string outText = Verse.Widgets.TextField(new Rect(row2.x + 460f, row2.y + 3f, 90f, 24f), settings.RcleMaxOutputTokensOverride.ToString(CultureInfo.InvariantCulture));
            int maxOut;
            if (int.TryParse(outText, NumberStyles.Integer, CultureInfo.InvariantCulture, out maxOut)) settings.RcleMaxOutputTokensOverride = Math.Max(0, maxOut);
            l.Label("当前目标语言：" + RcleFeature.GetTargetSpec().NativeName + " (" + RcleFeature.GetTargetFolder() + ")；RCLE 支持 简体中文 / 繁體中文 / English，其它语言自动回退旧管线。");

            _subTab = DrawSubTabs(l);
            if (!RcleFeature.IsSupportedTargetLanguage(settings.TargetLang))
            {
                l.Label("当前目标语言不受 RCLE 支持：请在设置页切换目标语言，或关闭 RCLE 以继续使用旧管线。");
                return;
            }
            if (!string.IsNullOrEmpty(_statusMessage)) l.Label(_statusMessage);

            var state = RcleFeature.EnsureInitialized();
            switch (_subTab)
            {
                case 0: DrawContext(l, state); break;
                case 1: DrawGlossary(l, state); break;
                case 2: DrawBatches(l, state); break;
                case 3: DrawModpack(l, state); break;
            }
        }

        private static int DrawSubTabs(Listing_Standard l)
        {
            string[] names = { "Mod Context", "Glossary", "Batch Translation", "Modpack" };
            Rect row = l.GetRect(30f);
            float w = row.width / names.Length;
            for (int i = 0; i < names.Length; i++)
            {
                string label = (_subTab == i ? "▶ " : "") + names[i];
                if (Verse.Widgets.ButtonText(new Rect(row.x + i * w, row.y, w - 4f, 28f), label)) { _subTab = i; _statusMessage = ""; }
            }
            return _subTab;
        }

        /// <summary>Called after runs / manual edits so the panels pick up new mods & versions.</summary>
        public static void InvalidatePackageCache()
        {
            _cachedPackageIds = null;
            _cachedGlossaryKey = null;
            _cachedBatchStatsKey = null;
            _packStats = null;
        }

        private static List<string> GetPackages(RcleFeatureState state)
        {
            float now = Time.realtimeSinceStartup;
            if (_cachedPackageIds != null && now - _cachedPackageIdsRealtime < 20f) return _cachedPackageIds;
            try
            {
                _cachedPackageIds = state.Layout.ListPackageIds().OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
                _cachedPackageIdsRealtime = now;
            }
            catch { _cachedPackageIds = new List<string>(); }
            return _cachedPackageIds;
        }

        private static string GetModName(RcleFeatureState state, string packageId)
        {
            try
            {
                var meta = state.Store.LoadModMeta(packageId);
                if (meta != null && !string.IsNullOrEmpty(meta.ModName)) return meta.ModName;
                var p = state.ProfileStore.Load(packageId);
                if (p != null && !string.IsNullOrEmpty(p.ModName)) return p.ModName;
            }
            catch { }
            return packageId;
        }

        private static void DrawPackagePicker(Listing_Standard l, RcleFeatureState state, List<string> packages)
        {
            if (packages.Count == 0)
            {
                l.Label("尚无 Mod 数据。请先在主页面运行一次翻译/扫描；RCLE 会为每个 Mod 建立独立 Profile 与术语库。");
                return;
            }
            if (string.IsNullOrEmpty(_selectedPackageId) || !packages.Contains(_selectedPackageId)) _selectedPackageId = packages[0];
            int pages = Math.Max(1, (packages.Count + PageSize - 1) / PageSize);
            if (_modPage >= pages) _modPage = pages - 1;
            if (_modPage < 0) _modPage = 0;
            Rect nav = l.GetRect(26f);
            if (Verse.Widgets.ButtonText(new Rect(nav.x, nav.y, 70f, 24f), "◀ 上页")) _modPage = Math.Max(0, _modPage - 1);
            if (Verse.Widgets.ButtonText(new Rect(nav.x + 76f, nav.y, 70f, 24f), "下页 ▶")) _modPage = Math.Min(pages - 1, _modPage + 1);
            Verse.Widgets.Label(new Rect(nav.x + 156f, nav.y + 3f, 500f, 24f), "选择 Mod：" + (_modPage + 1) + "/" + pages + "  当前: " + _selectedPackageId);
            int start = _modPage * PageSize;
            for (int i = start; i < Math.Min(packages.Count, start + PageSize); i++)
            {
                string pkg = packages[i];
                string label = (pkg == _selectedPackageId ? "● " : "○ ") + GetModName(state, pkg) + "  [" + pkg + "]";
                if (Verse.Widgets.ButtonText(l.GetRect(24f), label)) { _selectedPackageId = pkg; _editingTermId = null; _editProfileKey = ""; _statusMessage = ""; }
            }
        }

        // ------------------------------------------------------------------ Context panel

        private static void DrawContext(Listing_Standard l, RcleFeatureState state)
        {
            var packages = GetPackages(state);
            DrawPackagePicker(l, state, packages);
            if (packages.Count == 0) return;
            string pkg = _selectedPackageId;
            ModProfile profile;
            try { profile = state.ProfileStore.Load(pkg); } catch { profile = null; }
            if (profile == null)
            {
                l.Label("该 Mod 尚无 ModProfile。运行一次 RCLE 扫描后会自动生成。");
                return;
            }
            l.Label("名称: " + profile.ModName + " | 作者: " + profile.Author + " | 版本: " + profile.ModVersion + " | PackageId: " + profile.PackageId + " | Workshop: " + profile.WorkshopId);
            l.Label("Profile 版本: v" + profile.ProfileVersion + " | 置信度: " + profile.Confidence.ToString("0.00", CultureInfo.InvariantCulture) + " | 生成器: " + profile.GeneratedBy + " | 更新: " + profile.UpdatedAtUtc);
            l.Label("来源: " + string.Join(", ", profile.SourceMetadata ?? new List<string>()));
            l.Label("本地简介: " + Truncate(profile.Description, 400));
            l.Label("Steam 简介: " + Truncate(profile.WorkshopDescription, 400));
            l.Label("依赖: " + string.Join(", ", profile.Dependencies == null ? new List<string>() : profile.Dependencies.Select(d => d.PackageId).ToList()));

            string key = pkg + "|" + profile.ProfileVersion + "|" + (profile.ContentHash ?? "");
            if (_editProfileKey != key)
            {
                _editProfileKey = key;
                _editGenre = profile.Genre != null ? string.Join(", ", profile.Genre) : "";
                _editTech = profile.TechnologyLevel ?? "";
                _editWorld = profile.WorldSetting ?? "";
                _editStyle = profile.TranslationStyle ?? "";
            }

            l.Label("题材识别 (Genre) — 人工可编辑：");
            _editGenre = Verse.Widgets.TextField(l.GetRect(24f), _editGenre ?? "");
            l.Label("科技体系 / TechnologyLevel：");
            _editTech = Verse.Widgets.TextField(l.GetRect(24f), _editTech ?? "");
            l.Label("世界观摘要 / WorldSetting：");
            _editWorld = Verse.Widgets.TextArea(l.GetRect(70f), _editWorld ?? "");
            l.Label("翻译风格 / TranslationStyle：");
            _editStyle = Verse.Widgets.TextArea(l.GetRect(70f), _editStyle ?? "");
            l.Label("主要概念: " + string.Join("; ", profile.MajorConcepts ?? new List<string>()));
            l.Label("已有人工编辑字段: " + string.Join(", ", profile.HumanEditedFields ?? new List<string>()));

            if (Verse.Widgets.ButtonText(l.GetRect(28f), "保存人工 Context 修改（标记为人工字段，重建时保留）"))
            {
                try
                {
                    ModProfile p = state.ProfileStore.Load(pkg);
                    if (p != null)
                    {
                        p.Genre = (_editGenre ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                        p.TechnologyLevel = _editTech ?? "";
                        p.WorldSetting = _editWorld ?? "";
                        p.TranslationStyle = _editStyle ?? "";
                        var fields = new List<string>(p.HumanEditedFields ?? new List<string>());
                        foreach (string f in new[] { "genre", "technologyLevel", "worldSetting", "translationStyle" })
                            if (!fields.Contains(f)) fields.Add(f);
                        p.HumanEditedFields = fields;
                        state.ProfileStore.Save(p, true);
                        _editProfileKey = "";
                        _statusMessage = "Context 已保存为人工编辑版本。";
                    }
                }
                catch (Exception ex) { _statusMessage = "保存失败: " + ex.Message; }
            }
        }

        // ------------------------------------------------------------------ Glossary panel

        private static void DrawGlossary(Listing_Standard l, RcleFeatureState state)
        {
            var packages = GetPackages(state);
            DrawPackagePicker(l, state, packages);
            if (packages.Count == 0) return;
            string pkg = _selectedPackageId;
            GlossaryDocument g = null;
            try
            {
                float now = Time.realtimeSinceStartup;
                if (_cachedGlossaryDoc == null || _cachedGlossaryKey != pkg || now - _cachedGlossaryRealtime > 3f)
                {
                    _cachedGlossaryDoc = state.GlossaryEngine.LoadOrCreate(pkg);
                    _cachedGlossaryKey = pkg;
                    _cachedGlossaryRealtime = now;
                }
                g = _cachedGlossaryDoc;
            }
            catch (Exception ex) { l.Label("术语表读取失败: " + ex.Message); return; }
            if (g == null) { l.Label("术语表为空"); return; }
            int openConflicts = g.Conflicts != null ? g.Conflicts.Count(c => c.Status == "Open") : 0;
            l.Label("专属术语表 v" + g.Version + " | 术语 " + (g.Terms != null ? g.Terms.Count : 0) + " | 未解决冲突 " + openConflicts + " | 作用域: mod:" + pkg + "（各 Mod 独立，不跨 Mod 共享）");
            l.Label("说明: Candidate=AI 候选；Approved=人工确认；Locked=锁定；Deprecated=废弃。人工修改与锁定拥有最高优先级。");

            var terms = g.Terms ?? new List<GlossaryTerm>();
            int termPages = Math.Max(1, (terms.Count + PageSize - 1) / PageSize);
            if (_termPage >= termPages) _termPage = termPages - 1;
            if (_termPage < 0) _termPage = 0;
            Rect nav = l.GetRect(26f);
            if (Verse.Widgets.ButtonText(new Rect(nav.x, nav.y, 70f, 24f), "◀ 上页")) _termPage = Math.Max(0, _termPage - 1);
            if (Verse.Widgets.ButtonText(new Rect(nav.x + 76f, nav.y, 70f, 24f), "下页 ▶")) _termPage = Math.Min(termPages - 1, _termPage + 1);
            Verse.Widgets.Label(new Rect(nav.x + 156f, nav.y + 3f, 500f, 24f), "术语 " + (_termPage + 1) + "/" + termPages);

            bool reload = false;
            for (int i = _termPage * PageSize; i < Math.Min(terms.Count, _termPage * PageSize + PageSize); i++)
            {
                GlossaryTerm t = terms[i];
                l.Label("[" + t.Status + "] " + t.SourceTerm + " → " + t.TargetTerm + "  | sense=" + t.SenseId + " | " + Truncate(t.Definition, 120) + " | conf=" + t.Confidence.ToString("0.00", CultureInfo.InvariantCulture) + (t.HumanModified ? " | 人工" : ""));
                Rect row = l.GetRect(25f);
                if (Verse.Widgets.ButtonText(new Rect(row.x, row.y, 74f, 23f), "编辑")) { _editingTermId = t.TermId; _editTarget = t.TargetTerm; _editDefinition = t.Definition; }
                if (Verse.Widgets.ButtonText(new Rect(row.x + 78f, row.y, 74f, 23f), t.Status == GlossaryStatuses.Locked ? "解锁" : "锁定"))
                {
                    try
                    {
                        if (t.Status == GlossaryStatuses.Locked) state.GlossaryEngine.UnlockTerm(g, t.TermId, "human");
                        else state.GlossaryEngine.LockTerm(g, t.TermId, "human");
                    }
                    catch { }
                    reload = true; break;
                }
                if (Verse.Widgets.ButtonText(new Rect(row.x + 156f, row.y, 74f, 23f), "批准")) { try { state.GlossaryEngine.ApproveTerm(g, t.TermId, "human"); } catch { } reload = true; break; }
                if (Verse.Widgets.ButtonText(new Rect(row.x + 234f, row.y, 74f, 23f), "废弃")) { try { state.GlossaryEngine.DeprecateTerm(g, t.TermId, "human", "manual deprecate"); } catch { } reload = true; break; }
            }
            if (reload) { _cachedGlossaryKey = null; _statusMessage = "术语表已更新（生成新版本）。"; return; }

            if (!string.IsNullOrEmpty(_editingTermId))
            {
                l.Label("编辑术语: " + _editingTermId);
                l.Label("译文：");
                _editTarget = Verse.Widgets.TextField(l.GetRect(24f), _editTarget ?? "");
                l.Label("释义：");
                _editDefinition = Verse.Widgets.TextArea(l.GetRect(60f), _editDefinition ?? "");
                Rect erow = l.GetRect(28f);
                if (Verse.Widgets.ButtonText(new Rect(erow.x, erow.y, 110f, 25f), "保存人工修改"))
                {
                    try { state.GlossaryEngine.EditTerm(g, _editingTermId, "human", _editTarget, _editDefinition, null, null, false); _editingTermId = null; _cachedGlossaryKey = null; _statusMessage = "术语人工修改已保存。"; }
                    catch (Exception ex) { _statusMessage = "修改失败: " + ex.Message; }
                }
                if (Verse.Widgets.ButtonText(new Rect(erow.x + 116f, erow.y, 80f, 25f), "取消")) _editingTermId = null;
            }

            l.Label("新增人工术语（人工新增默认 Locked）：");
            Rect nr = l.GetRect(26f);
            Verse.Widgets.Label(new Rect(nr.x, nr.y + 3f, 58f, 22f), "Source");
            _newSource = Verse.Widgets.TextField(new Rect(nr.x + 62f, nr.y, 150f, 24f), _newSource ?? "");
            Verse.Widgets.Label(new Rect(nr.x + 220f, nr.y + 3f, 54f, 22f), "Target");
            _newTarget = Verse.Widgets.TextField(new Rect(nr.x + 278f, nr.y, 150f, 24f), _newTarget ?? "");
            Verse.Widgets.Label(new Rect(nr.x + 436f, nr.y + 3f, 48f, 22f), "Sense");
            _newSense = Verse.Widgets.TextField(new Rect(nr.x + 488f, nr.y, 150f, 24f), _newSense ?? "");
            l.Label("释义：");
            _newDefinition = Verse.Widgets.TextField(l.GetRect(24f), _newDefinition ?? "");
            if (Verse.Widgets.ButtonText(l.GetRect(27f), "新增人工术语"))
            {
                if (string.IsNullOrWhiteSpace(_newSource) || string.IsNullOrWhiteSpace(_newTarget))
                    _statusMessage = "Source 与 Target 不能为空。";
                else
                {
                    try
                    {
                        state.GlossaryEngine.AddHumanTerm(g, new GlossaryAddition
                        {
                            SourceTerm = _newSource.Trim(),
                            TargetTerm = _newTarget.Trim(),
                            SenseId = string.IsNullOrWhiteSpace(_newSense) ? null : _newSense.Trim(),
                            Definition = _newDefinition ?? "",
                            Confidence = 1.0
                        }, "human", true);
                        _newSource = _newTarget = _newSense = _newDefinition = "";
                        _cachedGlossaryKey = null;
                        _statusMessage = "已新增人工锁定术语。";
                    }
                    catch (Exception ex) { _statusMessage = "新增失败: " + ex.Message; }
                }
            }

            var conflicts = (g.Conflicts ?? new List<GlossaryConflict>()).Where(c => c.Status == "Open").ToList();
            l.Label("冲突记录（Open: " + conflicts.Count + "）：");
            int cP = Math.Max(0, _conflictPage);
            if (cP * 6 >= Math.Max(1, conflicts.Count)) cP = 0;
            for (int i = cP * 6; i < Math.Min(conflicts.Count, cP * 6 + 6); i++)
            {
                var c = conflicts[i];
                l.Label("[" + c.SourceTerm + " / " + c.SenseId + "] 已有: " + c.ExistingTarget + " ≠ 提案: " + c.ProposedTarget + " | batch=" + c.BatchId);
                Rect cr = l.GetRect(25f);
                if (Verse.Widgets.ButtonText(new Rect(cr.x, cr.y, 110f, 23f), "采纳提案(人工)"))
                { try { state.GlossaryEngine.ResolveConflict(g, c.ConflictId, "human", true, "human accepted proposal"); } catch { } _cachedGlossaryKey = null; _statusMessage = "冲突已处理（生成新版本）。"; return; }
                if (Verse.Widgets.ButtonText(new Rect(cr.x + 116f, cr.y, 80f, 23f), "驳回"))
                { try { state.GlossaryEngine.ResolveConflict(g, c.ConflictId, "human", false, "human dismissed"); } catch { } _cachedGlossaryKey = null; _statusMessage = "冲突已驳回。"; return; }
            }
            if (conflicts.Count > 6)
            {
                Rect cp = l.GetRect(25f);
                if (Verse.Widgets.ButtonText(new Rect(cp.x, cp.y, 80f, 23f), "◀ 冲突上页")) _conflictPage = Math.Max(0, cP - 1);
                if (Verse.Widgets.ButtonText(new Rect(cp.x + 86f, cp.y, 80f, 23f), "冲突下页 ▶")) _conflictPage = cP + 1;
            }
        }

        // ------------------------------------------------------------------ Batch panel

        private static void DrawBatches(Listing_Standard l, RcleFeatureState state)
        {
            var packages = GetPackages(state);
            DrawPackagePicker(l, state, packages);
            if (packages.Count == 0) return;
            string pkg = _selectedPackageId;
            var spec = RcleFeature.GetTargetSpec();
            // Stats and batch records touch many files; cache them briefly so IMGUI redraws stay cheap.
            ModStats stats;
            List<BatchRecord> batches;
            float statsNow = Time.realtimeSinceStartup;
            string statsKey = pkg + "|" + spec.Code;
            if (_cachedBatchStats == null || _cachedBatchStatsKey != statsKey || statsNow - _cachedBatchStatsRealtime > 3f)
            {
                stats = state.Stats.GetModStats(pkg, spec.Code, GetModName(state, pkg));
                batches = state.Store.LoadBatches(pkg);
                _cachedBatchStats = stats;
                _cachedBatches = batches;
                _cachedBatchStatsKey = statsKey;
                _cachedBatchStatsRealtime = statsNow;
            }
            else
            {
                stats = _cachedBatchStats;
                batches = _cachedBatches ?? new List<BatchRecord>();
            }
            l.Label("当前 Mod: " + stats.ModName + " [" + pkg + "]");
            l.Label("已完成译文 " + stats.UnitsTranslated + " / " + stats.UnitsTotal + " | 待翻译 " + stats.UnitsPending + " | 失败条目 " + stats.FailedItems + " | 覆盖率 " + (stats.Coverage * 100.0).ToString("0.0", CultureInfo.InvariantCulture) + "%");
            l.Label("术语表 v" + stats.GlossaryVersion + " | 术语 " + stats.GlossaryTerms + " | 未解决冲突 " + stats.OpenConflicts + " | 批次完成 " + stats.BatchesCompleted + " | 批次失败 " + stats.BatchesFailed);
            l.Label("Token 消耗（API usage 实际值）: prompt=" + stats.TotalPromptTokens + " completion=" + stats.TotalCompletionTokens + " | 最近运行: " + (stats.LastRunStatus ?? "-") + " @ " + (stats.LastRunAtUtc ?? "-"));
            l.Label("API 配置: " + (AutoTranslatorAPI.HasAnyReadyConfig() ? "已配置就绪" : "未配置") + "（提示词与批次上下文会随每次请求发送；成本估算需按你的模型单价自行折算，UI 不伪造价格）");
            if (!string.IsNullOrEmpty(stats.LastRunStatus) && stats.FailedItems > 0) l.Label("失败条目记录（重新运行会自动重试未成功条目）：");

            int pages = Math.Max(1, (batches.Count + 7) / 8);
            if (_batchPage >= pages) _batchPage = pages - 1;
            if (_batchPage < 0) _batchPage = 0;
            Rect nav = l.GetRect(25f);
            if (Verse.Widgets.ButtonText(new Rect(nav.x, nav.y, 70f, 23f), "◀ 上页")) _batchPage = Math.Max(0, _batchPage - 1);
            if (Verse.Widgets.ButtonText(new Rect(nav.x + 76f, nav.y, 70f, 23f), "下页 ▶")) _batchPage = Math.Min(pages - 1, _batchPage + 1);
            Verse.Widgets.Label(new Rect(nav.x + 156f, nav.y + 3f, 500f, 23f), "批次记录 " + (_batchPage + 1) + "/" + pages + "（共 " + batches.Count + "）");

            int start = _batchPage * 8;
            for (int i = start; i < Math.Min(batches.Count, start + 8); i++)
            {
                var b = batches[i];
                l.Label("#" + b.BatchIndex + " " + b.BatchId + " [" + b.Status + "] items=" + b.ItemCount + " accepted=" + b.AcceptedCount + " failed=" + b.FailedCount + " | glossary v" + b.GlossaryVersionUsed + "→v" + b.GlossaryVersionAfter + " | attempts=" + b.AttemptCount + " retried=" + b.RetriedItems);
                l.Label("    estTokens in=" + b.EstimatedInputTokens + " out=" + b.EstimatedOutputTokens + " | usage prompt=" + (b.Usage != null ? b.Usage.PromptTokens : 0) + " completion=" + (b.Usage != null ? b.Usage.CompletionTokens : 0) + " | model=" + (b.Model ?? "") + " | " + (b.StartedAtUtc ?? "") + " → " + (b.CompletedAtUtc ?? "") + (string.IsNullOrEmpty(b.Error) ? "" : " | error=" + b.Error));
            }

            List<FailedItem> failures = null;
            try { var summary = state.Store.LoadRunSummary(pkg); if (summary != null) failures = summary.Failures; } catch { }
            if (failures != null && failures.Count > 0)
            {
                l.Label("最近一次运行失败条目: " + failures.Count);
                int fs = Math.Min(failures.Count, _failPage * 10);
                for (int i = fs; i < Math.Min(failures.Count, fs + 10); i++)
                {
                    l.Label("  " + failures[i].UnitId + " | attempts=" + failures[i].Attempts + " | " + Truncate(failures[i].Reason, 180));
                }
                if (failures.Count > 10)
                {
                    Rect fr = l.GetRect(25f);
                    if (Verse.Widgets.ButtonText(new Rect(fr.x, fr.y, 70f, 23f), "失败上页")) _failPage = Math.Max(0, _failPage - 1);
                    if (Verse.Widgets.ButtonText(new Rect(fr.x + 76f, fr.y, 70f, 23f), "失败下页")) _failPage++;
                }
            }
        }

        // ------------------------------------------------------------------ Modpack panel

        private static void RefreshPackStats(RcleFeatureState state, TargetLanguageSpec spec)
        {
            _packStats = state.Stats.GetModpackStats(spec.Code);
            _packStatsLang = spec.Code;
        }

        private static void DrawModpack(Listing_Standard l, RcleFeatureState state)
        {
            var spec = RcleFeature.GetTargetSpec();
            if (_packStats == null || _packStatsLang != spec.Code)
                RefreshPackStats(state, spec);
            var s = _packStats;
            if (s == null) { l.Label("统计暂不可用"); return; }
            l.Label("Modpack: " + (AutoTranslatorMod.Settings.RcleProjectName ?? "RimWorld Modpack") + " | 目标语言 " + spec.NativeName);
            l.Label("Mod 总数 " + s.Mods + " | 已扫描 " + s.ModsScanned + " | 已翻译完成 " + s.ModsTranslated + " | 失败 Mod " + s.ModsFailed);
            l.Label("条目总数 " + s.UnitsTotal + " | 已翻译 " + s.UnitsTranslated + " | 待处理 " + s.UnitsPending + " | 覆盖率 " + (s.Coverage * 100.0).ToString("0.0", CultureInfo.InvariantCulture) + "% | 失败条目 " + s.FailedItems + " | 未解决术语冲突 " + s.OpenConflicts);
            Rect br = l.GetRect(26f);
            if (Verse.Widgets.ButtonText(new Rect(br.x, br.y, 120f, 24f), "刷新真实统计")) { RefreshPackStats(state, spec); s = _packStats; }

            int total = s.PerMod.Count;
            int pages = Math.Max(1, (total + PageSize - 1) / PageSize);
            if (_packPage >= pages) _packPage = pages - 1;
            if (_packPage < 0) _packPage = 0;
            Rect nav = l.GetRect(25f);
            if (Verse.Widgets.ButtonText(new Rect(nav.x, nav.y, 70f, 23f), "◀ 上页")) _packPage = Math.Max(0, _packPage - 1);
            if (Verse.Widgets.ButtonText(new Rect(nav.x + 76f, nav.y, 70f, 23f), "下页 ▶")) _packPage = Math.Min(pages - 1, _packPage + 1);
            Verse.Widgets.Label(new Rect(nav.x + 156f, nav.y + 3f, 600f, 23f), "Mod 列表 " + (_packPage + 1) + "/" + pages + "（点击可设为当前编辑 Mod）");

            int start = _packPage * PageSize;
            for (int i = start; i < Math.Min(total, start + PageSize); i++)
            {
                ModStats m = s.PerMod[i];
                string label = (m.ModPackageId == _selectedPackageId ? "● " : "○ ") + (m.ModName ?? m.ModPackageId) + " — " + m.UnitsTranslated + "/" + m.UnitsTotal + " (" + (m.Coverage * 100.0).ToString("0", CultureInfo.InvariantCulture) + "%) | 失败 " + m.FailedItems + " | 冲突 " + m.OpenConflicts + " | 术语 v" + m.GlossaryVersion + (string.IsNullOrEmpty(m.LastRunStatus) ? "" : (" | " + m.LastRunStatus));
                if (Verse.Widgets.ButtonText(l.GetRect(24f), label)) { _selectedPackageId = m.ModPackageId; _subTab = 0; _editProfileKey = ""; _statusMessage = ""; }
            }
        }

        private static string Truncate(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace("\n", " ");
            return s.Length <= max ? s : s.Substring(0, max) + "…";
        }
    }
}
