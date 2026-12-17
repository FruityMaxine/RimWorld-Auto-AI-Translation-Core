# RCLE 文件级开发计划（P0 审计后制定）

> 本计划基于 `docs/P0_SOURCE_AUDIT.md` 的真实源码审计，按 P0→P6 列文件、职责、验收证据。实施过程中如有偏差在第 9 节“实施状态与偏差记录”追加，不改写历史计划。

## 0. 设计原则落地

- **纯核心可测试**：`src/RimWorld-Auto-AI-Translation_Core/RCLE/Core/` 下的代码不引用 `Verse`/`UnityEngine`/`HarmonyLib`，由 RimWorld 工程通配编译进主 DLL，同时被 `tests/RCLE.Tests` 通过共享源码方式编译在 .NET 10 测试宿主中。这样核心逻辑有真实自动化测试，游戏内代码只剩薄集成。
- **上下文真正进入请求**：`RcleBatchRequest`（project / mod + ModProfile / versioned glossary / batch / items + XML context）由 `RcleRequestBuilder` 构造，`RcleHttpTransport` 把它作为 user 消息（Google 为 contents）发送；不存在“只建数据不传请求”的旁路实现。
- **每 Mod 独立**：`RcleDataLayout` 为每个 packageId 建立独立目录；`RcleStore` 按 (packageId, unitId, targetLanguage) 存翻译；`GlossaryStore` 按 packageId 存版本文件；`ModpackRunner` 仅组织多个独立 Mod 任务；跨 Mod 基础游戏术语不自动共享。
- **Append-only 术语**：`Glossary_v1.json`、`Glossary_v2.json`…永不改写旧版本；每次变化产生新版本 + `GlossaryChange` 审计记录；AI 只能追加新术语或新 sense，冲突进 `GlossaryConflict` 而不覆盖旧值，人工状态/编辑才可改既有条目。
- **不修改原始 Mod、不破坏旧语言包**：写入只发生在 `!Translation_AI_Pack`（数据在 `RCLE/` 子目录，语言 XML 在既有 `Languages/<target>/`）；所有覆盖前先备份并原子替换；旧 1.5/1.6 包内容保留。
- **失败可追踪、不静默**：每批可有部分失败；失败条目记录 `FailedItem`（原因/尝试次数），不回写原文充数；源文本/标记校验失败不写文件。
- **旧功能保留**：原扫描、AI、UI、工作台、云与导出代码保留；RCLE 集成用开关 `RcleEnabled`，默认走新管线，关闭时回退旧路径。旧固定 Sci-Fi prompt 改为中性（规范明确要求）。

## 1. 目录规划

```text
src/RimWorld-Auto-AI-Translation_Core/RCLE/
  Core/
    Models/        TranslationModels, ProfileModels, GlossaryModels, TargetLanguageModels, BatchModels, ProtocolModels
    Util/          RcleJson, HashingAndFiles (Hashing/Ids/AtomicFile)
    Text/          RcleTextValidator (token/标签/语法前缀/格式参数), TokenEstimator
    Storage/       RcleDataLayout, RcleStore (units, TM WAL+快照, batches, backups)
    Context/       ModLayoutResolver, LocalModMetadataReader, ModProfileBuilder, ProfileStore,
                   SteamWorkshopClient, DefXmlContextExtractor, KeyedXmlReader, ModUnitScanner
    Glossary/      GlossaryStore, GlossaryEngine, GlossarySelector, ConsistencyChecker
    Batching/      BatchPlanner
    Protocol/      RclePromptBuilder, RcleRequestBuilder, RcleResponseParser
    AI/            RcleHttpTransport (OpenAI-compatible + Gemini), RcleProviderPresets
    Pipeline/      TransportContracts, TranslationOrchestrator, ModpackRunner, RcleStatsService
    Export/        RcleLanguagePackWriter, RclePackValidator
    Runtime/       RcleRuntimeTextService, RcleRuntimeClassifier, RcleSourceResolver
  Integration/     RcleFeature (入口/存储路径/设置), RcleModRunner (本地 Mod → Core → 写包 → 内存刷新),
                   RcleApiConfigBridge (ApiKeyConfig → RcleTransportConfig), RcleLegacyImporter,
                   RcleScannerBridge (StartSingle/Full/Multi 分流), RcleRuntimeBridge, RcleWorkbenchBridge
src/RimWorld-Auto-AI-Translation_Core/UI/RCLE/
                   RcleTab (Context/Glossary/Batch/Modpack 四个子面板)
tests/RCLE.Tests/  xUnit 测试工程（net10.0，链接 Core 源码）
docs/              P0_SOURCE_AUDIT.md, RCLE_DEVELOPMENT_PLAN.md, TEST_REPORT.md, USER_GUIDE.md,
                   INSTALL_AND_PACKAGING.md, DATA_MIGRATION_AND_BACKUP.md, API_PROTOCOL.md, LICENSE_NOTES.md
scripts/           build-rw17.ps1, package-rw17.ps1, run-tests.ps1
```

## 2. P0 — 审计与底座（继续）

| 文件 | 动作 | 验收 |
|---|---|---|
| `docs/P0_SOURCE_AUDIT.md` | 新增 | 真实证据（file:line）、缺口、1.7 环境、许可证核查 |
| `docs/RCLE_DEVELOPMENT_PLAN.md` | 新增 | 文件级计划 + 验收映射 |
| `RimWorld-Auto-AI-Translation_Core/RimWorld-Auto-AI-Translation_Core.RW17.csproj` | 新增 | 原 97 文件 + RCLE 在 .NET 10 下 0 error 编译 |
| `scripts/build-rw17.ps1` | 新增 | 可重复构建 1.7 DLL（可用环境变量覆盖路径） |
| Fork + 分支 | 已完成 | `FruityMaxine/RimWorld-Auto-AI-Translation-Core`，`rcle/dev`，`fork` remote |

## 3. P1 — Mod Context Engine

| 文件 | 职责 | 验收/测试 |
|---|---|---|
| `Core/Context/ModLayoutResolver.cs` | 读 `LoadFolders.xml`（按 1.7 `<v1.7>`），解析有效 `Defs`/`Languages`/`Patches` 路径；无 LoadFolders 回退根目录/版本目录规则 | 中世纪/科幻测试 Mod 的真实文件夹布局解析（含 `1.7/` 与根目录混用、缺失文件不报错） |
| `Core/Context/LocalModMetadataReader.cs` | 读 `About/About.xml`、`PublishedFileId.txt`、README/CHANGELOG/其它 `.md/.txt`（限长）、LoadFolders、依赖；统计 Defs/Languages；DLL 只采安全元数据（文件名、程序集标识/版本，不把字符串当 UI 文本） | 缺失字段跳过、不抛异常；真实 Mod 目录；不读取 DLL 文本 |
| `Core/Context/SteamWorkshopClient.cs` | 调用 Steam 公开 `ISteamRemoteStorage/GetPublishedFileDetails/v1/`（HttpClient 可注入）；解析 title/description/tags/creator/time_updated；超时/失败返回 null（不阻止翻译）；缓存由调用层保存 | 假 HttpMessageHandler 校验表单请求与解析；失败降级测试 |
| `Core/Context/ModProfileBuilder.cs` | 规则推断（题材/科技/世界观/概念，透明词表，非科幻强假设）+ 可选 `ProfileSuggestion` 合并（只补空字段）；置信度由证据权重计算；无证据则留空低置信度 | 中世纪 Mod → medieval/封建；科幻 Mod → sci-fi/高科技；中性 Mod 不误判；AI 建议合并 |
| `Core/Context/ProfileStore.cs` | 保存 `profile.json` + `profile_history/profile_vN.json`；内容哈希决定版本号；人工编辑字段保护（`HumanEditedFields`） | 版本递增、历史文件、人工编辑不被重建覆盖 |
| `Core/Context/DefXmlContextExtractor.cs` | 深层 XML：defType/defName/field/path/文本；收集同 Def 兄弟字段（label/description/…）、父节点名、`ParentName`（属性或子元素）解析的继承上下文、文件相对路径；仅纯文本叶子可译；过滤黑名单 | 样例 XML 断言 label+description 同 Def；兄弟字段进入 SurroundingContext；`ParentName` 继承解析 |
| `Core/Context/KeyedXmlReader.cs` | 读 `Languages/<src>/Keyed/**/*.xml` 的 `<LanguageData>` 键值 + 相对路径 | 键值提取、源文件路径正确 |
| `Core/Context/ModUnitScanner.cs` | 组合上述：生成 `TranslationUnit`（稳定 ID、sourceHash、key、来源文件相对路径、Defs context）；跳过空/纯数字/过短；Keyed 与 Defs 分开；输出 stats | 稳定 ID 同输入相同；源文本变化 ID 不变 hash 变；DefInjected key 映射正确 |

## 4. P2 — Glossary Engine

| 文件 | 职责 | 验收/测试 |
|---|---|---|
| `Core/Glossary/GlossaryStore.cs` | 版本快照 `Glossary_vN.json` 只增不改；`glossary_log.jsonl` 追加；读取当前版本；禁止版本号回退/覆盖 | 旧版本文件哈希在 v2 保存后不变；重开可加载当前版本 |
| `Core/Glossary/GlossaryEngine.cs` | 多义词（sourceTerm + senseId）；AI additions：新 sense 追加 Candidate；同 source+sense 同译 = unchanged；不同译 = 建 `GlossaryConflict`，不改旧；对 Locked/Approved/Deprecated/人工条目绝不改；人工操作：Approve/Lock/Unlock/Deprecate/Edit/AddHuman/ResolveConflict/按语义批量替换；每次变化新版本 + ChangeLog | 三批递增 v1→v2→v3；锁定旧术语不可被 AI 改；冲突记录生成；人工修改有版本记录；多义词 Order 四义并存；同 Mod 一致；Mod 隔离 |
| `Core/Glossary/GlossarySelector.cs` | 按当前批 items 文本/上下文选相关术语；锁定/已批准术语命中必包含（永不被预算截断）；无关术语不发送 | 批次内命中术语必含；未命中术语可省略；锁定必含即使预算很小 |
| `Core/Glossary/ConsistencyChecker.cs` | 全量检查：锁定/已批准术语缺失；同 sourceTerm 多译法复核；后出现术语对历史翻译的定向复核候选（不改原文） | 人为构造历史缺术语 → 报告 `newTermRetroactive`/`termMissing`；不覆盖历史记录 |

## 5. P3 — 结构化 API 协议与传输

| 文件 | 职责 | 验收/测试 |
|---|---|---|
| `Core/Protocol/RclePromptBuilder.cs` | 中性 RimWorld 系统规则（无 Sci-Fi 固定语境）+ 目标语言规则 + 严格 JSON 输出 schema + 术语/保护/质量要求 | 断言无 “Sci-Fi, Survival, and Hardcore”；含 schema 字段；目标语言可扩展 |
| `Core/Protocol/RcleRequestBuilder.cs` | 构造 `RcleBatchRequest`：project、mod+profile、glossary（version/scope/terms + 选词）、batchId/index/total、items（id/sourceText/def/field/context/termHints） | payload 断言字段完整；每批 glossary version 正确；锁定术语不丢；items 不丢不多 |
| `Core/Protocol/RcleResponseParser.cs` | 去 markdown、提取 JSON、截断/尾逗号修复；严格校验 batchId、ID 完整/重复/多余；逐条用 `RcleTextValidator`；missing/invalid item 记录 issue；uncertain；glossaryAdditions 清洗；不按位置对应 | 乱序 ID 正确映射；缺/重/多余/非法 token 均标记；markdown/截断修复；重试反馈 |
| `Core/AI/RcleHttpTransport.cs` | `IRcleTranslationTransport` 实现：OpenAI-compatible `/chat/completions` 与 Gemini `generateContent`（含 systemInstruction/contents）；解析 choices/candidates、usage、HTTP 错误、可重试标志；不记录 key；超时/取消 | 假 Handler 捕获真实 HTTP body：profile/glossary/items 均在；Gemini 请求格式；usage 解析；HTTP 429 可重试 |
| `Core/Text/RcleTextValidator.cs` | `{...}`/`[...]` 计数（缺/新增）、XML 标签保留与配对、格式参数、RulePack `rule->` 前缀、控制字符、未译提示 | 多组正/反例测试（见 `docs/TEST_REPORT.md`） |
| `Core/Batching/BatchPlanner.cs` | token-aware：`ModelBudget` 动态算批；同文件→同 Def→相邻字段优先；同一 Def label/description 不随意分；单 Def 过大才拆；返回估算 token；可被上下文预算收缩 | 不同 ContextWindow 批大小不同；同 Def label+desc 同批；顺序稳定；预算不超 |

## 6. P4 — 管线整合

| 文件 | 职责 | 验收/测试 |
|---|---|---|
| `Core/Pipeline/TranslationOrchestrator.cs` | 每 Mod 顺序执行批次：复用已完成同 hash 译文 → 规划下一批（读最新 glossary）→ 请求 → 解析/校验 → 条目重试 → 接受 AI 结果（人工/导入受保护）→ append glossary 新版本 → 保存批次记录/失败/统计 → 终止一致性检查；支持断点恢复（已有译文不重译） | 假 transport 三批：请求 1 无术语、请求 2 含 v1 术语、请求 3 含 v2；锁定冲突不覆盖；失败条目单独记录不阻塞；源文变 hash 重译；恢复不重复请求；失败回滚不写脏译 |
| `Core/Pipeline/ModpackRunner.cs` | 多 Mod 受控并行（不同 Mod 并发、同 Mod 顺序）；每 Mod 独立 profile/glossary/store | 两个 Mod 独立运行/交错；术语不互用；并发上限 |
| `Core/Pipeline/RcleStatsService.cs` | 真实统计：units/profile/batches/glossary/coverage/failures/conflicts | 断言来自真实 store 数据；无 mock 数字 |
| `Core/Export/RcleLanguagePackWriter.cs` | 从译文 + units 生成标准 `Languages/<Folder>/Keyed/<pkg>_<file>.xml` 与 `DefInjected/<DefType>/<pkg>_AutoTranslated.xml`；保留现有值/人工优先级；原子写入；覆盖前备份；原 Mod 目录绝不写 | Keyed/DefInjected 键映射；XML 可解析；特殊变量完整；原 Mod 未改；备份可恢复；`<LanguageData>` 根与合法 key |
| `Core/Export/RclePackValidator.cs` | 校验输出包（文件结构、XML、重复 key、变量完整性、禁止原 Mod 路径） | 好包通过、坏 XML/缺变量报告 |
| `Core/Runtime/RcleRuntimeTextService.cs` + `RcleRuntimeClassifier.cs` + `RcleSourceResolver.cs` | 运行时缓存（先查缓存再入队）、线程安全入队/去重、数字/路径/JSON/ID 安全过滤、数字模板保护、来源已知→该 Mod 上下文 / 未知→中性上下文、异步 worker 不阻塞 UI；缓存持久化 | 缓存命中直接替换；重复文本不重复请求；未译入队后台完成；纯数字/路径不翻译；未知来源请求无 Mod profile；已知来源带 profile/glossary；fake worker 验证主线程不 await |
| `Integration/RcleFeature.cs` | 单例初始化：数据根 `!Translation_AI_Pack/RCLE/`、store、glossaryStore、profileStore、engine、transport；设置开关/数据路径 | 游戏内启动不崩；路径指向包内 `RCLE/` |
| `Integration/RcleModRunner.cs` | 本地 `ModMetaData` → 本地 metadata → Steam 获取/失败回退 → profile → 扫描 units → 导入旧包译文 → orchestrator → exporter → 备份 → 内存刷新入口 → 状态更新 | 单 Mod 端到端（假 transport）单元测试走 Core 等价的 `RcleModRunnerCore`；真实集成编译 + 实机 smoke |
| `Integration/RcleScannerBridge.cs` | `StartSingleScan`/`StartFullScan`/`StartMultiScan` 入口在 `RcleEnabled` 时走 RCLE，返回后更新进度/日志；关闭时原路径 | 编译通过；开关分支审查；实机测试 |
| `Integration/RcleRuntimeBridge.cs` + 修改 `UI/Interception/UIInterceptor.Queue.cs` | UI 新文本请求走 RCLE（已知 Job 来源带上下文；未知中性）；保留原安全过滤与缓存 | Core 模拟测试（runtime service）；编译；实机日志 |
| `Integration/RcleWorkbenchBridge.cs` + 修改 `TranslationWorkbenchTab.EditingRenderer.cs` | 工作台逐条 AI 重译调用 RCLE 上下文请求（若 profile 可用）；人工保存记录写入 RCLE 人工锁/审计（不改变原有保存路径的优先级保护） | 编译；人工硬锁测试（Core store） |
| `UI/RCLE/RcleTab.cs` + 修改 `Core/AutoTranslatorMod.cs`、`Core/AutoTranslatorSettings.cs` | 新增 RCLE 分页：Context/Glossary/Batch/Modpack 四面板真实数据、人工编辑/锁定/审核动作；设置 `RcleEnabled` 默认 true | 编译；Core 状态 API 单测；实机界面截图（如环境允许） |
| 修改 `AI/AutoTranslatorAPI.PromptRules.cs`、`AI/Translator.cs` | 去掉固定 Sci-Fi/Survival/Hardcore（全语言中性 RimWorld）；其余旧 API 保留 | Prompt 断言测试（文本扫描）；旧代码仍编译 |

## 7. P5 — 持久化、迁移与备份

| 文件 | 职责 | 验收/测试 |
|---|---|---|
| `Core/Storage/RcleDataLayout.cs`、`RcleStore.cs` | 每 Mod 目录、units 索引、翻译记忆 JSONL WAL+快照、批次记录、run summary、备份/恢复、compact；人工/导入/AI 保护 | 重新加载一致；WAL 截断容忍；人工锁不可覆盖；备份/恢复往返；compact 后数据一致；增量复用（同 hash 不重译） |
| `Core/Import/RcleLegacyPackImporter.cs`（或 Integration） | 首次运行导入现有 `!Translation_AI_Pack` 译文并标记 imported（不自动被 AI 覆盖）；记录导入清单/备份 | 旧包 XML 导入 → 无 AI 请求复用；原文件未改；manifest 可审计 |
| `Integration/RcleMigration.cs` | RCLE 设置/数据版本升级：写前备份、失败回滚、版本记录 | 首次创建/迁移 dry-run 测试（Core 层或集成层手工） |
| `docs/DATA_MIGRATION_AND_BACKUP.md` | 数据目录、备份、恢复步骤、回滚 | 文档与实际一致 |

## 8. P6 — 测试、打包与发布

| 文件 | 职责 | 验收/测试 |
|---|---|---|
| `tests/RCLE.Tests/RCLE.Tests.csproj` + 测试文件 | xUnit：多义词（Stack/Order/Court/Charge/Lord/Faith/Power/Core）、10000 条跨批次/术语继承/冲突、Mod 隔离、XML 输出、运行时服务、性能（100/500/1500 Mod）、存储/回滚、协议解析、HTTP payload | `dotnet test` 全绿；测试报告附真实数量/耗时 |
| `scripts/run-tests.ps1`、`scripts/build-rw17.ps1`、`scripts/package-rw17.ps1` | 一键执行 | 可重复运行 |
| `rimworld-mods/AI_TranslationCore/1.7/Assemblies/` | 打包新 DLL + Newtonsoft.Json；更新 LoadFolders v1.7、About supportedVersions/Manifest、modDependencies（Harmony）、中文/英文 UI 文本 | 包结构校验；游戏启动 smoke |
| `docs/TEST_REPORT.md` | 真实命令、结果、耗时、通过/失败、未覆盖/实机限制 | 不伪造，失败如实记录 |
| `docs/USER_GUIDE.md`、`docs/INSTALL_AND_PACKAGING.md`、`docs/API_PROTOCOL.md`、`docs/LICENSE_NOTES.md`、`CHANGELOG.md` | 使用、安装、协议、许可见 `THIRD_PARTY` | 与实现一致 |
| 推送 | `git push -u fork rcle/dev`，不推 `origin` | Fork 可见分支与提交 |

## 9. 验收追踪矩阵

| 用户验收项 | 主要测试 |
|---|---|
| 多义词 8 词、不同语境不同译法、同 Mod 一致 | `GlossaryAmbiguityTests` + orchestrator 假响应端到端 |
| ≥10000 条 Mod 多批、v1→v2→v3、不覆盖锁定、历史术语冲突被发现 | `LargeModPipelineTests`（10000 单元、真实分批、确定性假模型） |
| 中世纪 Mod vs 科幻 Mod 隔离 | `ModIsolationTests` |
| Keyed/DefInjected/Defs 输出、变量、原 Mod 不改、RimWorld 可识别结构 | `LanguagePackTests`、`XmlContextTests` |
| UI 运行时：缓存替换/入队/不阻塞/去重/数字安全/未知来源中性 | `RuntimeTextServiceTests` + 实机 smoke |
| 性能 100/500/1500 Mod | `PerformanceTests`（扫描/查询/批调度；报告真实数值） |
| 备份/回滚/人工保护/增量 | `StoreTests`、`IncrementalTests`、`ManualProtectionTests` |
| 真实请求携带 profile/glossary/context/batch | `HttpTransportTests`（假 Handler 抓真实 body）+ `RequestBuilderTests` |

## 10. 实施状态与偏差记录

### 2026-12-17 — 实施完成快照

- **P0** 完成：`docs/P0_SOURCE_AUDIT.md`、本计划；Fork/分支；RW17 工程；`scripts/`；实测 1.7 构建（0 error）与 `.NET 10` 程序集加载；`Core` 用 net48 临时工程编译通过。
- **P1** 完成：Context 8+1 文件与 79 个测试；ModProfile/Steam/Defs 上下文/LoadFolders/Profile 版本与人工字段保护/ModUnitScanner。
- **P2** 完成：Glossary 5 文件与 47 个测试；Append-only 版本、冲突、锁定、人工操作、一致性检查、selector。
- **P3** 完成：Protocol 3 文件 + RcleHttpTransport/helpers 与 100 个左右测试；严格 ID 校验、保护标记、真实 HTTP body 验证、token-aware 分批（BatchPlanner 4 测试）。
- **P4** 完成（除实机 UI/API 之外）：Orchestrator/ModpackRunner/Stats（6 个端到端测试）、Export/PackValidator（19 测试）、Runtime 分类/服务/来源解析（121 测试含 Theory 数据行）、Integration 桥（RcleFeature/RcleModRunner/RcleScannerBridge/RcleLegacyImporter/RcleRuntimeBridge/RcleWorkbenchBridge）、UI RCLE 分页（四个面板）、工作台/UI 拦截/扫描入口挂钩、中性 prompt。编译通过；核心行为有测试；**游戏内点击流程与真实 API 未实机验证**（见 TEST_REPORT §5）。
- **P5** 完成：`RcleStore` JSONL WAL + snapshot + per-mod units/batches/backups；Import legacy pack 保护；增量复用；Workbench 人工编辑镜像；WAL 截断修复；备份/恢复/compact 测试。**偏差：用纯托管 JSONL WAL 等效持久化代替 SQLite**（理由见 `docs/DATA_MIGRATION_AND_BACKUP.md` §2：跨 Mono/.NET Framework 与 .NET 10，不引入原生 interop；接口集中在 RcleStore，可未来替换）。
- **P6** 完成：`tests/RCLE.Tests` **386/386 通过**（TRX，42.12 s）、性能表（100/500/1500 Mod）、实机 smoke 部分通过、1.7 安装目录（DLL + Newtonsoft 13.0.4）、文档与 CHANGELOG；未做事项如实列在 TEST_REPORT §5/§6（真实 API、游戏内 UI/生成包加载、旧 1.5/1.6 全量构建、真实 2073 Mod 全量扫描）。
- **其他偏差**：安装包 1.5/1.6 旧 DLL 保留不重建；新增 `About/About.xml` 对 Harmony 增加依赖声明；`RcleLanguagePackWriter` 首次创建包 About 用旧 packageId `AITranslation.Pack`；DeepL/未注册目标语言自动回退旧数组管线；`RcleEnabled` 默认 true，UI 可关闭；RcleLeader 本地冒烟工程 `tests/RCLE.LeadSmoke` 已在交付前移除。

