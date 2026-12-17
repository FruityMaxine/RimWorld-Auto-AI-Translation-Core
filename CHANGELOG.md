# Changelog

## 4.9.1-rcle — 2026-12-17

### Added — RCLE (RimWorld Context-aware AI Localization Engine)

- **RimWorld 1.7 构建目标**：`RimWorld-Auto-AI-Translation_Core.RW17.csproj`（SDK 风格 net10.0；引用根目录 `Assembly-CSharp.dll` / `RimWorld.dll` / `UnityStubs.dll` / `Waylith*.dll` 与 Harmony 1.7）。1.7 安装目录、`LoadFolders.xml` 的 v1.7、About 的 1.7 支持与 Harmony 依赖声明。
- **Mod Context Engine**：本地 About/PublishedFileId/README/CHANGELOG/LoadFolders/依赖/Defs/Languages/DLL 标识采集 → `ModProfile`（题材、科技、世界观、关键概念、来源、置信度、版本、人工字段保护）；Steam Workshop 公开元数据（失败回退本地/缓存）；按版本解析 LoadFolders；Defs 深层 XML 上下文提取（defType/defName/fieldPath/相邻字段/`ParentName` 继承摘要/源文件）；Keyed 读取；`ModUnitScanner` 稳定 ID + SourceHash。
- **Glossary Engine**：每 Mod 独立、多义词（sourceTerm + senseId）、Candidate/Approved/Locked/Conflict/Deprecated 状态、追加式版本 `Glossary_vN.json` + 审计变更、冲突记录而非覆盖、AI 只增不改、人工操作（新增/编辑/批准/锁定/解锁/废弃/冲突裁决/按语义批量替换）每步新版本、术语选择（锁定命中必带、语义补充、无关不发）。
- **结构化协议 `rcle.batch.v1`**：每请求带 project / mod+profile / versioned glossary / batchId+index+total+isFinal / items（id、来源、def 上下文、相邻字段、termHints）；严格 JSON 输出（batchId、translations 按 id、glossaryAdditions、uncertainItems）；按 ID 对齐；Markdown/尾逗号/截断结构修复；缺失/重复/多余 ID 处理；严格保护 `{0}`/`[PAWN_nameDef]`/XML 标签/格式参数/RulePack `rule->` 前缀；单条重试与失败记录。
- **API 传输**：`RcleHttpTransport`（OpenAI-compatible `/chat/completions` 与 Gemini `generateContent`，key 放 header、不落日志）；usage 记录/估算。DeepL 与未注册目标语言自动回退旧数组管线。
- **翻译管线**：同 Mod 批次顺序执行并继承最新术语版本；token-aware 动态分批（同文件→同 Def→相邻字段；label/description 尽量同批）；按源文 hash 增量复用；人工/导入保护；失败不阻塞其它条目；断点续跑；最终一致性检查（`missingTerm`、`newTermRetroactive`、`mixedTargets`、`candidateMismatch`）；真实批次/用量/失败统计。
- **持久化**：`RCLE/` 下 JSONL WAL + snapshot 的翻译记忆（等效数据库，无 SQLite 原生依赖）、units 索引、批记录、run summary、profile/glossary 版本、备份/恢复/compact；崩溃截断容忍。
- **标准语言包生成器**：Keyed + DefInjected 标准 RimWorld XML；保持旧文件命名与键映射；未知键保留；覆盖前备份到 `RCLE/ExportBackups`；原子写入；`RclePackValidator`；原 Mod 永不修改；首次自动生成同 packageId 的 `!Translation_AI_Pack` 元数据。
- **运行时 UI 上下文桥**：保留原 Harmony 拦截/安全过滤/缓存/后台队列；新文本优先在后台走 RCLE 结构化请求（已知来源→该 Mod profile+glossary；未知/歧义→中性上下文）；失败回退旧请求；空结果可重试而不永久忽略。
- **工作台集成**：逐条 AI 重译优先用 Mod 上下文；人工保存修改镜像到 RCLE 记忆为 `manual`（人工优先）。
- **RCLE 设置页**：Mod Context / Glossary / Batch Translation / Modpack 四面板，真实数据、人工编辑 Context 字段、术语审批/锁定/冲突处理/新增、批次与失败明细、Modpack 真实统计；开关 `RcleEnabled`（默认开）、Project 名称、Steam 读取、上下文窗口/输出覆盖。
- **审计与文档**：`docs/P0_SOURCE_AUDIT.md`、`docs/RCLE_DEVELOPMENT_PLAN.md`、`docs/API_PROTOCOL.md`、`docs/USER_GUIDE.md`、`docs/INSTALL_AND_PACKAGING.md`、`docs/DATA_MIGRATION_AND_BACKUP.md`、`docs/TEST_REPORT.md`、`docs/LICENSE_NOTES.md`、本文件。
- **测试**：`tests/RCLE.Tests`（xUnit）覆盖多义词、10,000 条跨批次继承/锁定冲突/历史一致性、Mod 隔离、XML 输出与校验、运行时服务、协议解析、真实 HTTP 请求体、WAL 恢复/备份、100/500/1500 Mod 性能。真实结果见 `docs/TEST_REPORT.md`。
- **脚本**：`scripts/build-rw17.ps1`、`scripts/package-rw17.ps1`、`scripts/run-tests.ps1`。

### Changed

- 全局提示词不再写死 “Sci-Fi, Survival, and Hardcore”（`PromptRules.cs`），日语规则不再默认科幻片假名；改为中性 RimWorld 规则 + 由 ModProfile/glossary 决定题材（旧数组管线同样受益）。
- 旧 `AutoTranslatorScanner` 三个入口在 `RcleEnabled` 且目标语言受支持且非 DeepL 配置时走 RCLE 管线；其余情况旧管线保留不变。
- 工作台/UI 拦截后台请求在 RCLE 可用时优先走结构化上下文，失败自动回退旧请求。

### Preserved

- Keyed / DefInjected / Defs 扫描、全局翻译池、9 种供应商配置/模型拉取、独立 `!Translation_AI_Pack`、内存注入热加载、Harmony UI 拦截与安全过滤、工作台、人工 provenance、更新指纹、备份 zip、云端、导出、旧 1.5/1.6 工程与包内旧 DLL。
- 未删除任何旧功能；未修改原始 Mod；未向原作者仓库提交。

### Known Limits (recorded honestly)

- 只在 RimWorld 1.7 上集成 RCLE；1.5/1.6 使用仓库内旧二进制与旧管线（不重建旧 net48 目标）。
- DeepL / 未注册目标语言自动回退旧管线（无结构化上下文）。
- 运行时 UI 译文仍是全局扁平缓存（`UI_Hardcoded_Cache.json`），不写回普通翻译记忆/标准 XML；来源识别基于已扫描 units 的精确文本索引，未知/歧义使用中性上下文。
- Defs 混合内容/属性/DLL 字符串不作为可译文本；RCLE 新扫描按纯文本叶子原则实现（与原项目安全立场一致，覆盖面以测试为准）。
- 实机验证结果见 `docs/TEST_REPORT.md` 的独立小节（不以编译/单元测试冒充实机通过）。
