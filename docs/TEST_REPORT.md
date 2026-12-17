# RCLE 测试报告（真实运行记录）

- 日期：2026-12-17（UTC+8）
- 代码基线：Fork `FruityMaxine/RimWorld-Auto-AI-Translation-Core` 分支 `rcle/dev`（上游基线 `2f0ede5`）
- 测试命令（最终一次）：

```powershell
& 'F:\RimMods\.dotnet\dotnet.exe' test 'tests\RCLE.Tests\RCLE.Tests.csproj' `
  -c Release --logger 'trx;LogFileName=F:\RimMods\test_results\RCLE.Tests.trx' `
  --logger 'console;verbosity=normal'
```

- 最终结果（来自 TRX 计数器）：**总数 386，执行 386，通过 386，失败 0，错误 0，超时 0，未执行 0；总时间 42.12 秒**。
- 测试工程：`tests/RCLE.Tests/RCLE.Tests.csproj`（xUnit 2.9.3，Microsoft.NET.Test.Sdk 17.14.1，net10.0；共享编译真实 `RCLE/Core/**/*.cs` 源码，不通过 mock 替换核心逻辑；外部世界仅用假 HTTP handler、确定性假模型 transport、临时目录模拟 Mod）。
- 环境：Windows，.NET SDK 10.0.405（`F:\RimMods\.dotnet`），RimWorld 1.7（`1.7.5041 rev1065`，`Assembly-CSharp 1.7.9846.31964`，.NET 10 Waylith），Harmony Mod 3.0.5.0（0Harmony 3.0.0.0-rc.11）。
- TRX 原始文件：`F:\RimMods\test_results\RCLE.Tests.trx`（仓库外；本报告的计数直接从该文件读取）。
- 早前基线（同一套测试在完整实现收齐前）曾有失败，均已定位修复并保留修复代码：WAL 损坏末行后追加需另起一行；planner 动态预算测试的窗口值；orchestrator 全失败状态应为 Failed；测试 fixture 的 Keyed 闭合标签拼写。当前无跳过/被忽略的测试。

## 1. 测试类与数量（TRX 统计）

| 测试类 | 用例数 | 对应验收 |
|---|---:|---|
| `BatchPlannerTests` | 4 | Token-aware 分批；同文件/同 Def/相邻字段；不同上下文窗口不同批大小；Def 过大才拆并标 `IsSplitDef` |
| `ConsistencyCheckerTests` | 8 | `missingTerm` / `newTermRetroactive` / `mixedTargets` / `candidateMismatch`；只读不改 |
| `ContextLayoutAndMetadataTests` | 19 | LoadFolders v1.7 解析、缺失容错、About/README/DLL 标识采集、指纹 |
| `ContextProfileBuilderTests` | 16 | 中世纪 vs 科幻题材识别、置信度/证据、建议合并、无证据中性 |
| `ContextProfileStoreTests` | 11 | Profile 版本/历史文件、未变化不增版、人工字段重建保护 |
| `ContextScannerTests` | 9 | ModUnitScanner：Keyed+Defs、稳定 ID、SourceHash、原生目标跳过、排序 |
| `ContextWorkshopTests` | 13 | Steam 公共接口（假 HTTP handler）：请求表单、解析、失败回退不抛 |
| `ContextXmlExtractionTests` | 11 | Defs 上下文：defType/defName/字段路径、neighbours、ParentName 继承、黑名单 |
| `ExportLanguagePackTests` | 11 | Keyed/DefInjected 标准 XML、键映射、特殊标记、原 Mod 不改、合并/备份、metadata 同包名 |
| `ExportPackValidatorTests` | 8 | 结构/XML/键/重复键/缺 About 等校验 |
| `FoundationSmokeTests` | 4 | JSON、基础校验器、Store 人工保护、备份恢复 |
| `GlossaryAmbiguityTests` | 3 | 用户指定的 8 词 16 义；Order 四义；多 Mod 隔离 |
| `GlossaryEngineAiTests` | 10 | AI 追加、同译 unchanged、冲突不覆盖、Deprecated、证据/版本/变更日志 |
| `GlossaryEngineHumanTests` | 12 | 人工新增/批准/锁定/解锁/废弃/编辑/冲突裁决/按语义替换、审计、旧版本不变 |
| `GlossarySelectorTests` | 8 | 命中必带、锁定必带不截断、预算、词边界、排除 Deprecated |
| `GlossaryStoreTests` | 6 | Glossary_vN 持久化、append-only、损坏文件容错、日志 |
| `PerformanceTests` | 1 | 100/500/1500 Mod 扫描/保存/统计/查询/内存（见 §3） |
| `PipelineLargeTests` | 2 | 10,000 条跨批次继承/冲突/一致性；两 Mod 隔离+受控并行（见 §2） |
| `PipelineOrchestratorTests` | 4 | 三批继承与冲突；失败条目重试/恢复；解析失败重试；增量/源变/人工保护 |
| `ProtocolPromptBuilderTests` | 7 | 中性系统提示（不含固定 Sci-Fi）、schema、目标语言可扩展 |
| `ProtocolRequestBuilderTests` | 9 | 结构化 payload 全字段、多义词 termHints、profile/glossary/batch/context 完整 |
| `ProtocolResponseParserTests` | 41 | ID 对齐（乱序/缺失/重复/多余）、markdown/截断/尾逗号修复、保护标记反例、batchId 严格 |
| `RuntimeClassifierTests` | 98 | 30 正例+约 60 反例：数字/路径/JSON/ID/堆栈/配置过滤；安全文本保留；模板化/还原 |
| `RuntimeSourceResolverTests` | 5 | 文本→Mod 精确/歧义/未知/显式 hint |
| `RuntimeTextServiceTests` | 18 | 缓存命中、入队去重、失败释放、scope 隔离、数字还原、保存加载、并发、主线程不阻塞模拟 |
| `StoreRecoveryTests` | 5 | WAL 截断恢复、compact/备份/回滚、imported 保护、revision、units/batches/meta 往返 |
| `TransportHttpTransportTests` | 43 | 假 handler 捕获真实 HTTP 请求体（OpenAI/Gemini）、URL/header/usage、错误/重试、key 脱敏、取消/超时 |

合计 386。`RuntimeClassifierTests` 的 98 中包含同一 `[Theory]` 的多组数据行；TRX 统计为实际执行的测试用例数。

## 2. 关键验收场景与实测结果

### 2.1 10,000 条跨批次 / 术语继承 / 锁定冲突 / 历史一致性（`PipelineLargeTests.TenThousandUnits_...`）

- 10,000 个 Keyed unit，真实 Orchestrator + 真实 Store/Glossary/Planner/Parser，确定性假模型（不访问网络）。
- 预先人工锁定 3 个术语（`Lord→领主`、`Knight→骑士`、`Order→指令`，初始 glossary v3）。
- 分批：`MaxItemsPerBatch=40`、上下文窗口 120,000、最大输出 8,192 → **250 个请求，每批 40 条**（Token-aware 预算通过）。
- 实际请求中的 glossary 版本断言：第 1 批 **v3**，第 1 批追加后第 2 批 **v4**，第 2 批后第 3 批 **v5**，第 3 批后第 4 批 **v6**，后续全部 v6。第 2/3/4 批的 terms 含前面批次新追加的术语（如 Squire/Manor → Fief/Vassal/Dynasty → Faith/Power/Core）。
- 假模型在第 2 批提议 `Knight→爵士`（与锁定 `Knight→骑士` 同 sense）：最终 glossary 中 Knight 仍为 `骑士`/`Locked`；生成 1 条 Open 冲突；`summary.ConflictsCreated == 1`；未覆盖旧值。
- 全部 10,000 条被接受并写入翻译记忆（`state=ai`，每条含 SourceHash 与 glossaryVersion），无失败；每个 BatchRecord 记录真实 usage（该假 transport 返回 prompt=100/completion=50）。
- 模型故意把最后一条 `Knight` 译为 `爵士`：最终 `consistency.json` 中确实出现 `missingTerm`（`UnitId == 特殊条目`、`SourceTerm == Knight`），而正常 `Lord` 条目不误报。没有自动覆盖历史译文。
- 实测耗时（本次 TRX）：**10,000 条管线 9,594 ms**；同一数据第二次运行 **77 ms**，API 调用数仍为 250（**0 次新请求**，10,000 条全部按 SourceHash 复用）。
- 断言含：batchId `batch_001`…`batch_250`、totalBatches 估算=250、每批 40 条、`summary.GlossaryVersion == 6`、最终术语数≥11、变更日志存在等。

### 2.2 三批继承与冲突（`PipelineOrchestratorTests.ThreeBatches_...`）

- 12 条 unit，`MaxItemsPerBatch=4` → 恰好 3 批；第 1 批 glossary v0；第 2 批 v1（含 Lord/Knight/Squire/Manor 中与本批相关者，Knight→骑士）；第 3 批 v2（收到 Fief→封地、Knight→骑士、Lord→领主）；第 2 批对 Knight 的 `爵士` 提案只形成冲突；第 3 批追加 Order→秩序 后最终 v3。同词 Knight 在两个批次中均译 `骑士`。

### 2.3 失败条目隔离与断点续跑（`PipelineOrchestratorTests` 其余 3 个测试）

- 缺 `{0}` 的坏译文：主批（2 条）中 Good 接受、Bad 拒收 → 仅对 Bad 发 1 次 `_r1` 单条重试；仍失败则 `BatchRecord.Failures` 记录原因（含 `bracketTokenMissing`）与尝试次数；`summary.Status=completedWithFailures`、`ItemsFailed=1`、Bad 不落库、Good 保留；第二次运行仅重发 Bad（1 条），修复后通过，Good 被复用（0 新请求）。
- 返回非 JSON：整批 2 次 transport 尝试后全失败，`BatchRecord.Status=failed`、`AttemptCount=2`、无任何记录写入；再次运行用固定 transport 后成功。
- 增量：首跑 1 请求 3 译；重跑 0 请求复用 3；改其中 1 条源文（ID 不变、SourceHash 变化）→ 只重发该 1 条；对另 1 条设置人工译后改源文 → 仍复用人工结果（0 新请求）。

### 2.4 Mod 隔离与受控并行（`Modpack_IsolatesProfilesAndGlossaries_...`）

- 两 Mod：`rcle.isolation.medieval` 与 `rcle.isolation.scifi`，相同英文 `Order/Power/Core/Lord/Faith/Item`；各自 glossary 初始 `Order→骑士团` vs `Order→指令`。
- 并发传输层同时计数：跨 Mod 最大并行 **2**，单 Mod 最大并行 **1**（同 Mod 批次严格顺序）；两 Mod 各 3 批（MaxItemsPerBatch=2）共 6 请求。
- 每个请求的 `mod.profile.Genre` 分别为 medieval / sci-fi；请求的 glossary 中不含另一 Mod 的目标词；同一词在 Store 中分别为 `骑士团` vs `指令`、`权力` vs `能量`、`核心` vs `内核`。
- 最终 `RcleStatsService.GetModpackStats`：Mods=2、ModsScanned=2、ModsTranslated=2、ModsFailed=0、UnitsTotal=12、UnitsTranslated=12、UnitsPending=0、Coverage=1.0；Mod A GlossaryTerms=1、BatchesCompleted=3。

### 2.5 多义词（用户指定 8 词）

`GlossaryAmbiguityTests` 实测（摘要）：

- `Stack`：科技/神经/物品堆叠 三种 sense 共存；
- `Order`：`骑士团`(religious_military_order)、`命令`(command)、`秩序`(social_order)、`顺序`(sequence) 四义；
- `Court`：宫廷/法院/球场；`Charge`：冲锋/费用/充能；`Lord`：领主/主人；`Faith`：宗教信仰/个人信念；`Power`：能量/权力/力量；`Core`：核心/内核/核心组件。
- 同 sourceTerm 不同 sense 允许不同 target；同 sense 不同 target 被 glossary 拒绝覆盖并进入冲突；同 sense 同 target 去重；同 Mod 的一致性由 selector/consistency 检查。

### 2.6 结构化请求真正进入 HTTP（`TransportHttpTransportTests`，43 用例）

- 假 `HttpMessageHandler` 捕获真实发往 `/chat/completions` 与 Gemini `:generateContent` 的 HTTP body；断言：`messages[0]` 为中性 system prompt；`messages[1].content` 反序列化后与完整 `RcleBatchRequest` 深比较（含 `mod.profile`、`glossary.version/terms/scope`、`translationBatch`、`items[].surroundingContext/defName/neighbourFields/termHints`）。
- 断言 Google key 只在 `x-goog-api-key` header（不在 URL）；错误 body 中 key 被脱敏；`429/5xx` 可重试；`finish_reason=length` 语义；usage 解析与缺失估算；取消/超时测试。
- `ProtocolResponseParserTests` 41 项覆盖 ID 乱序映射、缺失/重复/多余 ID、缺失 `{0}`/`[PAWN_nameDef]`/`<color>`/标签不配对、新增 token、规则前缀丢失、截断/尾逗号修复、Markdown/说明文字容忍等。

### 2.7 导出 / 原 Mod 不变 / 特殊变量

- `ExportLanguagePackTests`：产出路径 `Languages/ChineseSimplified/Keyed/<cleanPkg>_Keys.xml` 与 `Languages/ChineseSimplified/DefInjected/ThingDef/<cleanPkg>_AutoTranslated.xml`；XML 可解析、根 `LanguageData`、键 `NeuralStack.label`/`description`；`{0}`、`[PAWN_nameDef]`、`<color>`、`&` 回读一致；原 Mod 目录的内容/文件清单/mtime 前后不变；已有文件额外键保留、同键覆盖/不覆盖选项、覆盖前 `RCLE/ExportBackups/<ts>/` 备份、坏译文（缺 `{0}`）不写入且计入 `Errors`；首次 metadata（About packageId `AITranslation.Pack`、1.5/1.6/1.7）只创建一次不覆盖后续修改；无源文件 Keyed 用 `AutoTranslated.xml`；非法 DefType/路径穿越拒绝；已有文件损坏时 fail-closed。
- `ExportPackValidatorTests`：好包通过；缺 About、坏 XML、错 root、非法键、同文件重复键、DefInjected 根下文件、空目录等被检出（错误/警告区分）。

### 2.8 运行时文本安全与队列（核心层）

- `RuntimeClassifierTests` 实际执行 98 组数据：拒绝纯数字/百分比/温度/重量/`FPS: 60`/`TPS: 240`/`12 / 30`/路径（`C:\...`、`*.xml`、`steamapps`）/URL/JSON/纯 token/ID 风格（snake_case、camelCase 单词、PackageId、GUID）/`key: value` 多行配置/堆栈代码；保留正常 UI 文本与含数字的句子（如 `Colonist {0} died at 21:30`、`Health: 85%`、`Raid incoming: 12 pirates`、`Meet me at the gate`、`First do this; then that.`）。
- `RuntimeTextServiceTests`：缓存命中直接返回；相同文本同 scope 只入队一次；未知来源只用 neutral（不命中 Mod scope）；A Mod 缓存不被 B Mod 使用；已知 scope 未命中可回退 neutral；动态数字模板 `Health: 85%`/`Health: 40%` 共缓存并还原；`TakePendingBatch` 取出后不重复；`Complete` 后命中；`Release` 可重试；`Save`/`Load` 往返（含 human 标志、scope）；100 并发 Lookup 不重复入队；假 worker 阻塞时 Lookup 立即返回（不等待网络）；边界（队列满、最旧淘汰、无效译文）。
- `RuntimeSourceResolverTests`：精确匹配、大小写/空白归一、两 Mod 同文歧义、未知、显式来源 hint。
- 集成层 `RcleRuntimeBridge` 在后台 UI worker 内把已过滤文本按来源分组为结构化请求；失败回退旧 `TranslateBatchAsync`；当前环境未用真实 API 验证该网络路径（见 §5）。

### 2.9 备份 / 回滚 / 崩溃恢复

- `StoreRecoveryTests`：向 WAL 末尾写入半行后重开 → 警告记录、旧记录完好、新追加仍可读（修复了“半行后新写入粘在同一行”的真实 bug）；`Compact` 清空 WAL 且新写入可重开读取；`CreateBackup` → 修改 → `RestoreBackup` 往返；拒绝恢复 `backups/` 之外的目录；imported 同 hash 受保护，源文变化后允许新 AI 译文替换；人工修改即使源变也保留；Revision 递增；units/batches/mod meta 持久化与 `ListPackageIds` 正确。
- `FoundationSmokeTests`：Store 人工锁拒绝 AI 覆盖并跨重开保留；备份恢复基础路径；validator 正反例。

## 3. 性能测试真实数据（`PerformanceTests`，本次 TRX 输出）

测试方法：在一个临时目录生成 N 个合成 Mod（每个 6 个文件：About.xml、README.md、LoadFolders.xml、Defs/Things.xml（2 个 ThingDef × label/description = 4 单元）、Languages/English/Keyed/Keys.xml（4 键）→ 每个 Mod 8 单元）。在相同进程内依次对 N=100/500/1500 测量（GC 后 `GC.GetTotalMemory(false)` 差值，近似值，不是进程 RSS）。每 N 使用独立数据根 `data-N`。

| N（Mod 数） | metadata+profile | 扫描 units（Keyed+Defs） | 单元数 | 写 units+meta 到 Store | Modpack 统计 | 10,000 次 GetEffectiveRecord | 托管堆增量 |
|---:|---:|---:|---:|---:|---:|---:|---:|
| 100 | 505 ms | 206 ms | 800 | 358 ms | 70 ms | 23 ms | 2.2 MB |
| 500 | 2,076 ms | 738 ms | 4,000 | 3,139 ms | 340 ms | 13 ms | 10.2 MB |
| 1500 | 5,833 ms | 3,747 ms | 12,000 | 5,449 ms | 1,149 ms | 14 ms | 19.0 MB |

- 生成 1500 个 Mod 的合成文件耗时（fixture 准备，不计入上表）：10,346 ms。
- 上表最终 TRX 值为准（不同运行有波动；先前一次为 metadata+profile 8,265 ms / scan 3,486 ms / save 10,520 ms，此表采用最终一次）。测试断言了每 Mod 8 单元的完整性、Mod 数、统计值，并设置了宽松时限（metadata<60s、scan<90s、save<90s），实际远低于阈值。
- 需要说明：上述 1500 Mod 是**合成最小 Mod**（6 文件/8 单元），用于可重复的规模基准，不代表真实 1500 个大型 Mod 的完整开销。真实大型 Mod 的扫描时间随文件数/单元数线性增长；本次未拿真实 2073 个创意工坊 Mod 全量跑 RCLE 扫描（避免长时间占用用户环境）。路径/语言文件夹都会缓存于每次 `Scan` 调用的局部结构；ModLayout/Def 提取有按文件缓存（见代码）。
- API 请求数：10,000 条、单批 40 → 250 次请求（§2.1）；再次运行 0 次新请求。另有 `RuntimeTextServiceTests` 覆盖缓存命中/同 scope 去重（无专门的大型 UI 负载基准）。
- 未做 UI 帧时间/MS 级卡顿的实机基准（见 §5 未验证项）。

## 4. 构建 / 兼容性验证（实测）

| 验证 | 结果 |
|---|---|
| `dotnet build ...RW17.csproj -c Release`（net10.0，引用本机 RimWorld 1.7 + Harmony 1.7） | **0 errors，2 warnings**（均为原项目 `ServicePointManager` SYSLIB0014 过时警告）；成功生成 1,027,584 字节 DLL（最终含 RCLE 页缓存/解锁按钮修正的构建） |
| 同一 RW17 构建加 `-p:LangVersion=7.3` | **0 errors**（全部 RCLE 新代码与集成代码在 C# 7.3 语法下可编译） |
| RCLE Core 用临时 `net48` + `LangVersion=7.3` 工程（`Microsoft.NETFramework.ReferenceAssemblies 1.0.3` + Newtonsoft 13.0.4，仅 Core） | **0 errors**（证明 Core 不依赖 .NET 10 专属 API；完整旧主工程因旧 Unity/含硬编码依赖未重建） |
| .NET 10 程序集加载冒烟（自定义 AssemblyLoadContext，引用游戏根目录与 Harmony 1.7 目录） | 加载 626 个类型；关键类型（AutoTranslatorMod、RcleTab、RcleFeature、RcleModRunner、RcleStore、TranslationOrchestrator、RcleHttpTransport 等 14 个）全部 `OK`；调用 `RcleFeature.GetTargetSpec`/`GetDataRoot` 成功 |
| `scripts/build-rw17.ps1` / `package-rw17.ps1` | 运行成功；`rimworld-mods/AI_TranslationCore/1.7/Assemblies/` 含 DLL（1,027,584 B）+ Newtonsoft.Json 13.0.4（723,368 B）；DLL SHA-256 `E6FDC474E5609EDAD923F6A10D53E03B5D66607B48CF0D313D4C7A9BEF81DDE4`（最终构建）；`dist/RCLE-AI_TranslationCore-4.9.1-rw17.zip` SHA-256 `85727FDB9FF2DAAFA9DA1FE680024935F41F301694D4A7EE642F3154097CC3D9` |
| 新测试工程编译 | 0 error（完整 `RCLE.Tests` 可编译运行） |

## 5. 实机 smoke（RimWorld 1.7）— 已完成的部分与未完成的部分

**已做（真实游戏进程，隔离环境）**：

- 将包复制到 `F:\SteamLibrary\steamapps\common\RimWorld\Mods\AI_TranslationCore`（安装位置），**未加入用户当前启用的 Mod 列表**。
- 新建隔离存档目录 `F:\RimMods\smoke_save`，仅写入最小 `Config/ModsConfig.xml`（Core + `brrainz.harmony` + `auto.aitranslation.core`）；命令行 `RimWorld.exe -quicktest -savedatafolder=F:\RimMods\smoke_save` 启动**第二实例**（PID 12188；未关闭/修改原有 PID 31668）。
- 游戏日志（Waylith `Player.log`）确认真实加载了 1.7 + Harmony 3.0.5 + 本 Mod，并执行了我们的程序集：
  - `2026-12-17 10:53:51.955 INFO [Verse] Harmony Mod v3.0.5.0; Harmony library v3.0.0.0-rc.11`
  - `2026-12-17 10:53:56.956 INFO [Verse] [AutoTranslationCore] Dynamic UI interceptor activated! Background cache system starting...`（`AutoTranslator_Core.UIInterceptor..cctor()`；Harmony 3.0.5 下补丁/静态构造成功进入）
  - `2026-12-17 10:54:06.193 INFO [Verse] [AutoTranslationCore] PlayDataLoader.Loaded fallback detected; queuing startup memory drop.`（`AutoTranslator_PumpBehaviour.Update` → `AutoTranslator_StartupHook.PollForLoadedPlayData`，Waylith 主线程泵工作）
  - `2026-12-17 10:54:06.198 INFO [Verse] [AutoTranslationCore] Keyed memory prewarm: Injected 3 Keyed & 0 Defs without restart. Cleared 0 Keyed & 0 Defs. Package=<full>`（旧内存注入路径在 1.7 上实际执行）
- 日志还确认 `Config/Mod_AI_TranslationCore_AutoTranslatorMod.xml` 被正常写出（旧设置项成功序列化；新 RCLE 字段带默认值加载）。
- 启动约 22 秒后完成 mod 装配并执行启动内存注入；当时进程 `Responding=True`，之后日志不再新增（未截图确认具体界面；不据此断言已进入可操作地图）。测试结束后只终止了本次启动的 PID 12188；日志副本保存为 `F:\RimMods\test_results\Player.smoke-12188.log`。
- **最终构建重跑**：在 RCLE 页缓存/解锁按钮修正并重新打包后，用同样的隔离配置再次启动（PID 26036）。日志确认同样成功：`10:57:59.769 Harmony Mod v3.0.5.0`、`10:58:05.107 [AutoTranslationCore] Dynamic UI interceptor activated!`、`10:58:09.969 PlayDataLoader.Loaded fallback detected; queuing startup memory drop.`、`10:58:09.974 Keyed memory prewarm: Injected 3 Keyed & 0 Defs without restart.`。仅终止本次启动的 PID 26036；最终构建日志副本 `F:\RimMods\test_results\Player.smoke-final.log`。
- **未能完成**（如实记录，不作为通过项）：通过 CUA 尝试获取 RimWorld 窗口时，Computer-Use 的访问审批请求超时（`APP_ACCESS_TIMED_OUT`，本会话审批提示被禁用），未能截屏或点击设置页验证 RCLE 分页渲染；因此未完成“游戏内打开 RCLE 分页/点击扫描/调用真实 API/生成包并热加载/运行时 UI 译文替换”的实机全链路测试。没有使用真实 API Key（避免消耗用户额度/泄露）。
- 测试前存在的旧游戏进程 PID 31668（约 7.8 GB 工作集，`Responding=False`，CPU 持续累积）在第一次 smoke 后仍存在；在第二次 smoke 结束前后再次检查时它已不在进程列表中。我的命令只对本次启动的 PID 12188 / 26036 执行了 Stop-Process，未对 31668 执行停止；其退出原因未能确认（可能与长时间未响应/资源压力有关，也可能有其他外部原因）。如用户在该进程中有未保存进度，请检查游戏自动存档；这属于本次实机测试的环境影响，特此如实说明。两次测试后当前无 RimWorld 进程；`AI_TranslationCore` 已复制到游戏的 `Mods/` 目录但**未**写入用户的 `ModsConfig.xml`，用户原 Mod 配置未被本次测试改动（测试使用独立的 `smoke_save\Config\ModsConfig.xml`）。

## 6. 未覆盖 / 已知限制（不得当作已通过）

1. **真实外部 API**：未用真实 OpenAI/DeepSeek/Gemini 等 Key 发起请求；请求/响应/重试/usage 由假 HTTP handler 与假 transport 完整验证（真实 HTTP 报文的捕获由 `HttpMessageHandler` 断言）。实际供应商的限流、模型 JSON 遵从率、上下文长度实际值取决于用户模型；预算按模型名启发式 + 用户可在 RCLE 页覆盖。
2. **游戏内 RCLE UI 面板与工作台/UI 桥真实运行**：仅编译 + Core 服务测试；未逐项点击验证（CUA 不可用）。RCLE 页调用的是同一批被单元测试覆盖的 Core API。
3. **真实 1.7 游戏内加载生成的 `!Translation_AI_Pack` 语言 XML**：导出器结构/键/XML/特殊标记由测试验证，但未在实机里让游戏读入生成的包并渲染中文。
4. **Steam 实网请求**：用假 handler 验证了请求格式与容错；未实际请求 Steam（本机网络允许但测试不应依赖外部服务）。
5. **旧 1.5/1.6 全量构建与实机**：旧工程硬编码路径/缺失 packages 未重建；仅验证了 RCLE Core 的 net48 编译。旧 1.5/1.6 包内 DLL 未更新（不包含 RCLE），旧行为保持。
6. **UI 帧耗时/大规模运行时队列实机性能**：只做了分类器/service 逻辑测试与 1500 Mod 磁盘扫描基准；未在真实游戏渲染循环里测量帧时间。
7. **真实大型 Mod（非英文源、巨量 Defs/混合 XML、海量术语表）**：Context/Glossary 单元测试与合成 10,000 条覆盖了逻辑与预算；未用 2073 个真实 Workshop Mod 全量跑（避免占用用户环境与 API 额度）。
8. 原有未改的云端上传/导出/Detox 等旧功能未做回归实机；RCLE 新管线不调用它们。

## 7. 结论

- 自动化测试 **386/386 通过**，覆盖了用户验收中的多义词、三批继承、10,000 条跨批次与锁定冲突、Mod 隔离、XML 输出结构、保护标记、运行时安全/队列核心逻辑、严格协议与真实请求体、备份回滚、100/500/1500 合成 Mod 规模基准。
- 构建：RW17 目标 0 error；C# 7.3 与 net48 Core 兼容性验证通过；.NET 10 程序集加载冒烟通过。
- 实机：1.7 真实游戏加载 + Harmony 激活 + UIInterceptor 启动 + 内存注入已实测；**游戏内 RCLE UI / 真实 API 翻译 / 生成语言包实机加载未实测**，如上明确列出。
