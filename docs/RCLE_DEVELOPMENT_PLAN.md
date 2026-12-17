# RCLE 开发计划与交付状态

> 基线审计：[P0_SOURCE_AUDIT.md](P0_SOURCE_AUDIT.md) · 测试：[TEST_REPORT.md](TEST_REPORT.md)

## 目录

```text
src/RimWorld-Auto-AI-Translation_Core/RCLE/
  Core/
    Models/     Profile / Glossary / Protocol / Batch / Translation / TargetLanguage
    Util/       RcleJson · RcleHashing · RcleIds · RcleAtomicFile
    Text/       RcleTextValidator · TokenEstimator
    Storage/    RcleDataLayout · RcleStore（WAL + snapshot + backups）
    Context/    ModLayoutResolver · LocalModMetadataReader · ModProfileBuilder
                ProfileStore · SteamWorkshopClient · DefXmlContextExtractor
                KeyedXmlReader · ModUnitScanner
    Glossary/   GlossaryStore · GlossaryEngine · GlossarySelector · ConsistencyChecker
    Batching/   BatchPlanner
    Protocol/   RclePromptBuilder · RcleRequestBuilder · RcleResponseParser
    AI/         RcleHttpTransport（OpenAI 兼容 / Gemini / DeepSeek）
    Pipeline/   TranslationOrchestrator · ModpackRunner · RcleStatsService
    Export/     RcleLanguagePackWriter · RclePackValidator
    Import/     RcleExternalTranslationIndex（社区汉化补丁 Keyed / DefInjected 复用）
    Runtime/    RcleRuntimeClassifier · RcleSourceResolver · RcleRuntimeTextService
  Integration/  RcleFeature · RcleModRunner · RcleScannerBridge · RcleLegacyImporter
                RcleCommunityPatchBridge · RcleRuntimeBridge · RcleWorkbenchBridge · RcleApiConfigBridge
src/RimWorld-Auto-AI-Translation_Core/UI/RCLE/RcleTab.cs
tests/RCLE.Tests/   27 个测试类（xUnit）
scripts/            build-rw17 / package-rw17 / run-tests
```

## 阶段

| 阶段 | 结果 | 关键产物 |
|---|---|---|
| P0 审计 | 完成 | `docs/P0_SOURCE_AUDIT.md`；Fork / 分支；1.7 构建工程；审计发现与缺口 |
| P1 Context | 完成 | 9 个 Context 文件；79 测试；Profile 版本 / 人工字段保护；Steam 回退 |
| P2 Glossary | 完成 | 5 个 Glossary 文件；47 测试；append-only、多义、冲突、锁定、人工操作、一致性 |
| P3 API | 完成 | Protocol 3 文件 + 传输层；严格 ID / 标记校验；DeepSeek JSON Output + 非思考；100 左右协议 / 传输测试 |
| P4 整合 | 完成 | Orchestrator / ModpackRunner；Exporter；Runtime 服务；扫描 / UI / 工作台接入；RCLE 面板 |
| P5 持久化 | 完成 | WAL + snapshot + 备份 / 恢复 / compact；旧包只读导入保护；增量复用；工作台人工锁 |
| P6 测试发布 | 完成 | 393 测试；100/500/1500 Mod 基准；真实 DeepSeek 测试；1.7 实机加载与真实翻译；社区汉化补丁复用实机；zip 安装包 |

## 关键设计

- **请求真的带上下文**：`RcleRequestBuilder` 构造 `rcle.batch.v1`，`RcleHttpTransport` 原样发送 user JSON；测试以假 `HttpMessageHandler` 捕获 body 验证。
- **同 Mod 顺序**：`TranslationOrchestrator` 逐批 await；每批接受译文后 `GlossaryEngine.AppendAiAdditions`，下一批重新读取最新版本。跨 Mod 由 `ModpackRunner` 受控并行。
- **人工优先**：`manual` / `manualLocked` 永不被 AI 覆盖；`imported` 在源文 hash 相同期间同样受保护。
- **已有汉化复用**：同 Mod 原生目标语言在扫描时按 key 跳过；激活的社区翻译补丁（名称启发式）由 `RcleExternalTranslationIndex` 按 key 导入为 `imported`，优先于 AI / 本地旧包，只补缺口。
- **失败不静默**：解析 / 校验失败不落盘；单条重试；批次记录 `failedItems` 与原因；重跑自动恢复。
- **持久化选择**：纯托管 `JSONL WAL + snapshot` 作为等效数据库，不引入 SQLite 原生 interop（1.5/1.6 Mono 与 1.7 .NET 10 双运行时）；接口集中在 `RcleStore`，未来可替换。
- **不触碰原 Mod**：写入仅 `!Translation_AI_Pack`；覆盖前备份到 `RCLE/ExportBackups/`。

## 偏差与边界

- RCLE 只集成于 1.7；旧 1.5 / 1.6 工程与 DLL 保留但不重建（共享 Core 已单独用 net48 编译检查）。
- RCLE 新扫描按纯文本叶子处理 Defs；混合内容 / 属性 / DLL 字符串不当可译文本。
- 运行时 UI 缓存沿用旧 `UI_Hardcoded_Cache.json`，结构化缓存写入 `RCLE/runtime/`；不伪造 XML。
- DeepL / 非注册目标语言回退旧数组管线。
- 真实 API 与实机结果见测试报告；游戏内 RCLE 面板点击未验证（CUA 审批超时）。
