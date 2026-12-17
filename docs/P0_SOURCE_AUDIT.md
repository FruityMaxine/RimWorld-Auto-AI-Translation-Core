# RCLE P0 源码审计报告

- 审计日期：2026-12-17（UTC+8）
- 主底座：`as5611198/RimWorld-Auto-AI-Translation-Core`，默认分支 `main`，审计基线 `2f0ede5`（Merge pull request #2）
- Fork：`https://github.com/FruityMaxine/RimWorld-Auto-AI-Translation-Core`（`origin` 保留上游只读，`fork` 为推送目标）
- 开发分支：`rcle/dev`
- 许可证：根 `LICENSE` 为 GPL-3.0（标准文本，未写 "or later"），按 GPL-3.0-only 处理。全部 RCLE 新增文件头标注 `SPDX-License-Identifier: GPL-3.0-only` 与修改日期；原文件版权声明原样保留。
- 代码规模：97 个 `.cs`，约 27,471 行；`AutoTranslatorScanner` 是 16 个 partial 文件的 `public static partial` 巨型类。

## 1. 审计目标与范围

本报告回答：原项目已经具备什么、实际请求链路是什么、哪些系统不能删除、RimWorld 1.7 构建底座实际是什么、以及要达成 RCLE 还缺什么。所有结论均来自仓库源码、Git 元数据、本机 RimWorld 1.7 程序集元数据与 `.NET 10` 实际构建验证；没有把设计文档或 README 的宣称当作实现证据。

审计覆盖：

- `Scanning/`（Keyed、DefInjected、Defs 深层 XML、路径解析、缓存、内存注入、备份、清理、来源记录、静态字段刷新）
- `AI/`（提示词、供应商、请求体、HTTP、响应解析、重试）
- `UI/Interception/`、`UI/Workbench*`、`UI/Windows/`（运行时拦截、人工编辑、批量替换、来源）
- `Maintenance/`、`Export/`、`Cloud/`、`Core/`、`rimworld-mods/`、`*.csproj`、`.gitignore`、`README.md`、`DESIGN_NOTES.md`、`PROJECT_STRUCTURE.md`

## 2. 结论摘要（先看这一节）

1. **原项目功能真实存在且较丰富**：Keyed、DefInjected、Defs 深层扫描、全局翻译池、多供应商 AI、独立 `!Translation_AI_Pack` 输出、内存注入热加载、Harmony UI 文本拦截与后台队列、工作台人工编辑、备份 zip、来源记录（provenance）、Mod 更新指纹、云端下载/上传、导出均已实现。保留这些系统是底线（`DESIGN_NOTES.md` 也明确要求）。
2. **原项目没有任何 RCLE 核心能力**：全仓检索未发现 `ModProfile`、术语表（glossary）、多义词 sense、批次上下文、逐条稳定 ID、结构化 JSON 协议、token 预算、术语一致性检查、SQLite 或等效的翻译记忆数据库。`GlobalTranslationDatabase` 只是进程内 `Dictionary` 缓存。
3. **实际请求只发送字符串数组**：`TranslateBatchAsync(List<string>)` 把 `JsonConvert.SerializeObject(texts)` 作为 user 内容；`contextInfo`（如 `Mod / Defs: ThingDef`）只用于日志和错误提示，不进请求。响应依赖数组下标与数量对应，不校验 ID。
4. **全局语境被硬编码**：`AI/AutoTranslatorAPI.PromptRules.cs:61` 对所有 Mod、所有目标语言固定写死 “The game setting is Sci-Fi, Survival, and Hardcore.”；日语规则还写死 “sci-fi terms”（`AI/Translator.cs:52`）。这必须改成中性 RimWorld 规则 + 由每 Mod `ModProfile` 决定题材。
5. **跨批次与跨 Mod 语义隔离不存在**：扫描把不同来源的译文放进全局裸 key 字典（`GlobalPrimaryKeyedDict` 等）；同一 key 可能取到别的 Mod 的译文；同 Mod 内批次并发执行（`MaxThreads` 默认 3），批大小按“首个就绪配置”的固定 `BatchSize`，不是 token-aware。
6. **人工修正没有硬锁**：工作台只靠 `OriginalTranslatedTextIsReadOnlyReference` 与 `ManualEdit` provenance 过滤上传；扫描复用逻辑不检查 provenance，下一次翻译仍可能覆盖人工结果。没有 Candidate/Approved/Locked/Conflict/Deprecated 状态机与审计流。
7. **数据安全存在明确风险**：`Detox.Cleanup` 会自动删除整个 `Languages` 目录；`LegacyRepairer` 直接 `doc.Save` 覆盖；旧译文校验失败后仍可能被 `SaveXml` 写回；AI 失败会用原文填充且短文本可能被当作译文接受；工作台保存会重写整个分类文件；备份只在“清旧前”做且只保留 3 份。RCLE 新管线必须 fail-closed、先备份、可回滚，不能沿用这些路径。
8. **RimWorld 1.7 是全新运行底座，不是旧 Unity Mono**（本机 `F:\SteamLibrary\steamapps\common\RimWorld`，`Version.txt` = `1.7.5041 rev1065`）：
   - 游戏进程是 `Waylith` 运行时，`RimWorld.runtimeconfig.json` 指定 `net10.0`（实际 `10.0.15-waylithclr.dev`），根目录 269 个 DLL；
   - `Assembly-CSharp.dll` = `1.7.9846.31964`、TFM `.NETCoreApp,Version=v10.0`，引用 `UnityStubs` 1.0.0.0 与 `Waylith`，**根目录没有 `UnityEngine.*Module.dll`**，也没有 `RimWorldWin64_Data\Managed`；
   - `UnityStubs.dll` 提供 `UnityEngine.Networking.UnityWebRequest`、`GUILayout`、`Texture2D`、`Application` 等兼容类型；
   - 根目录没有 Harmony；1.7 的 Harmony 在 Workshop `2009463077` 的 `1.7\Assemblies\0Harmony.dll`（assembly `0Harmony 3.0.0.0`，Harmony Mod 3.0.5.0，TFM net10.0；另有 `HarmonyMod.RuntimeIL.dll`）。旧源码针对 Harmony 2.4.2 编译，但在 1.7 目标实测可编译通过。
   - 1.7 继续支持 `Mods/` 中大量旧 Mod（本机 Workshop 294100 有 2073 个目录，589 个带 `1.7` 目录，475 个带 `1.7/Assemblies`）；同时出现 `About/Manifest.xml`（146 个 Mod 带）与 LoadFolders `<v1.7>` 约定。
9. **原工程不可直接构建，1.7 新工程已验证可编译**：
   - 旧 csproj 引用硬编码 `E:\SteamLibrary\...\RimWorldWin64_Data\Managed\*.dll`（RW15 工程硬编码 `C:\Users\g1061\...`），且仓库无 `packages/`（`Lib.Harmony 2.4.2`、`Newtonsoft.Json 13.0.4` 未提交）。
   - 新增 `RimWorld-Auto-AI-Translation_Core/RimWorld-Auto-AI-Translation_Core.RW17.csproj`（SDK 风格、`net10.0`、引用游戏根目录 `Assembly-CSharp.dll`、`RimWorld.dll`、`UnityStubs.dll`、`Waylith*.dll`、`0Harmony 1.7` 与 Newtonsoft.Json 13.0.4），用本机安装的 .NET 10 SDK（`F:\RimMods\.dotnet`，10.0.405）实际构建原 97 个源文件：**0 errors，2 个过时 API 警告（ServicePointManager）**，产物 `RimWorld-Auto-AI-Translation_Core/bin/Release-RW17/RimWorld_Auto_AI_Translation_Core.dll`。这证明旧代码在 1.7 编译面可行；运行面仍需实机验证。
   - 原 1.5/1.6 csproj 未删除；RCLE 新增源文件会同时被旧工程通配编译（保持 C# 7.3 / .NET Framework 4.8 兼容写法），但 RCLE 的 1.7 集成与发布以 RW17 工程为准。
10. **参考项目许可证核查（仅查许可证，未复制任何代码）**：
    - Remis（`Drlinglong/Remis`）：代码 AGPL-3.0，数据/文档 CC BY-NC-SA 4.0。与 GPL-3.0-only 混用需谨慎，只借鉴思路。
    - RimLoc（`0-danielviktorovich-0/RimLoc`）：GPL-3.0，可参考；若复制代码须遵守 GPL 并保留声明。
    - RimBabel（`vbardales/Rimworld-RimBabel`）：MIT，可复用但须保留版权与许可声明。
    - Universal RimTranslator：未找到公开官方源码仓库与许可证，按闭源处理，不复制代码/资源。
    - 本仓库未引入上述项目的任何源码；RCLE 实现全部新写。

## 3. 既有能力证据表

| 能力 | 真实实现位置（相对 `src/RimWorld-Auto-AI-Translation_Core/`） | 关键事实 |
|---|---|---|
| Keyed 扫描 | `Scanning/AutoTranslatorScanner.TranslationProcessing.cs:55-76,95-139`；`...ScanOrchestration.cs:104-110` | 读取非目标语言 `Languages/*/Keyed`，按 `LanguageData` 直接子节点取 `node.Name -> InnerText`；同名源文件合并到 `<pkg>_<filename>` |
| DefInjected 扫描 | `...TranslationProcessing.cs:411-544,567-768` | 读 `Languages/<lang>/DefInjected/<DefType>/*.xml`，键为 `<defName>.<field>`；按 defType 输出 |
| Defs 深层扫描 | `...AutoTranslatorScanner.DefExtraction.cs:212-319` | 遍历 `<defs>` 下每个 def，要求直接 `defName`；纯文本叶子才可译，`li` 用数字索引；字段黑名单/白名单在 `AutoTranslatorScanner.cs:124-199`、`DefExtraction.cs:29-79` |
| 上下文现状 | `DefExtraction.cs:212-278`，`TranslationProcessing.cs:729,773` | 只有 defType、defName、字段路径、文本；不保留父节点、兄弟字段、继承、混合内容、属性；`contextInfo` 只用于日志 |
| 独立语言包输出 | `...AutoTranslatorScanner.XmlIO.cs:68-106`；`TranslationProcessing.cs:154-155,595-596,763`；`LanguagePaths.cs:65-69` | 写 `<RimWorld>/Mods/!Translation_AI_Pack/Languages/<TargetFolder>/Keyed|DefInjected/...`；原子 `SaveXml`；不改原 Mod 目录 |
| 内存注入/热加载 | `...MemoryInjection.cs:1055-1168,1246-1287`；`ScanOrchestration.cs:138,493,650` | 读写 `LoadedLanguage.keyedReplacements`、`DefInjectionPackage.injections`，调用 `InjectIntoData_*`；分帧有预算（3000/帧）；扫描结束 `RequestMemoryDrop` |
| 全局翻译记忆 | `...MemoryInjection.cs:1562-1773`；`TranslationProcessing.cs:265-332,614-723`；`Provenance.cs` | 进程内字典池；优先原生目标语言、旧 Pack、全局主/次语言池；`Distinct()` 后按文本去重；无逐条源哈希/版本 |
| 占位符保护 | `AutoTranslatorScanner.cs:201-202`；`Sanitization.cs:27-82,188-278`；`TranslationProcessing.cs:1087-1128` | `{...}`/`[...]` 正则；缺 token 时回退原文；只核对原文 token，不拒绝新增 token；`<color>` 等 XML 标签没有结构校验；`RestoreProtectedTokens` 会尝试括号互转 |
| API 请求 | `AI/Translator.cs:165-211`；`AI/AutoTranslatorAPI.PromptRules.cs:43-85`；`AI/AutoTranslatorAPI.ResponseParsing.cs:130-186` | `TranslateBatchAsync(List<string>)` → 仅数组；系统提示含固定 Sci-Fi 语境；响应按数组数量匹配；最多 1 次网络/格式重试；无 usage 解析 |
| 多供应商 | `Core/TranslatorProvider.cs`；`AI/Translator.cs:36-65`；`AI/AutoTranslatorAPI.ProviderCatalog.cs`；`AI/AutoTranslatorAPI.ModelFetch.cs` | Google、OpenAI、DeepSeek、Grok、GLM、Alibaba、OpenRouter、DeepL、Custom；按配置轮询 `GetNextConfig()` |
| 批次与并发 | `TranslationProcessing.cs:773-853` | `Distinct` 后按 `GetCurrentRuntimeProfile().BatchSize` 固定切块（DeepSeek 6/12、Google 40、DeepL 50、默认 16/32 等），`MaxThreads`（默认 3）并发；批大小配置与 `GetNextConfig()` 实际选中的配置可能不一致 |
| UI 拦截 | `UI/Interception/UIInterceptor.Patches.cs:20-282`；`UIInterceptor.Queue.cs:303-373`；`UIInterceptor.TextSafety.cs:106-201,279-297,420-545`；`UIInterceptor.Cache.cs:342-553` | 补 `Widgets.Label`、`GUI.Label`、`TooltipHandler.TipRegion`、`LabelFit`、`Job.GetReport`、日志窗；缓存 `UI_Hardcoded_Cache.json`；文本安全排除纯数字/路径/JSON/ID 等；查询→入队→后台翻译→清 render cache 后下帧替换；默认 `EnableUIInterceptor=false`、`EnableUINewTranslation=true` |
| 运行时来源识别 | `UI/Interception/UIInterceptor.JobReports.cs:81-96` 仅 Job 报告可用 `JobDef.modContentPack` | 通用 UI 文本没有来源识别；缓存 key 是 `TargetLang|lookupText`，不同 Mod 同文冲突；运行时缓存与标准 XML 不互通 |
| 人工工作台 | `UI/Workbench/TranslationWorkbenchTab.*.cs`；`WorkbenchTab.cs:23-43`；`Persistence.cs:93-183`；`BatchReplace.cs` | 可看可改、逐条重译、批量替换（纯字面，不区分语义）；保存把整分类旧文件删除后重写并镜像 `Upload_Workspace`；无锁定/状态/术语审计 |
| 人工保护现状 | `Provenance.cs:21-31,183-236,385-391`；`TranslationProcessing.cs:888-922` | `ManualEdit` 仅用于上传过滤；扫描不查 provenance；人工结果不是硬锁 |
| 备份/回滚 | `AutoTranslatorScanner.Backups.cs:126-175,503-564`；`XmlIO.cs:109-186` | 清旧前 zip 备份，每包留 3 份；`SaveXml` 用临时文件+Rename；正常保存不留上一版；`Detox`、`PackMaintenance` 多数删除无备份 |
| 维护/更新指纹 | `Maintenance/ModUpdateDetector.cs:517-584,759-814`；`Scanning/IndexCache.cs` | 整组源文件“相对路径+长度+mtime”SHA256 存在 ModSettings；进程内 XML 缓存按 `Length+mtime`；无内容哈希、无逐条索引 |
| 云/导出 | `Cloud/CloudClient.cs:22-28` 等；`Export/ExportManager.cs` | 云端注册/上传/下载/修正；导出到桌面；有 zip 路径穿越校验；无签名/哈希；`AdminToken` 与 API Key 明文存 ModSettings；README 标 V4.4，源码日志标 V4.9，1.6 包内 DLL 落后于源码 |
| 安装包 | `rimworld-mods/AI_TranslationCore/` | About 只支持 1.5/1.6，LoadFolders 只有 v1.5/v1.6；1.5 打包 0Harmony 2.4.2 + 多份 Mono System.*；1.6 仅 Newtonsoft + 主 DLL；需新增 1.7 目标与新 DLL |

## 4. 关键请求链路（改造前）

```text
StartSingleScan / StartMultiScan / StartFullScan / StartPureAiRebuildForUpload  (Task.Run)
  -> EnsurePackInitialized / (可选 AutoClearOldOnUpdate -> 清旧)
  -> BuildGlobalTranslationDatabase(activeMods)                         // 全局裸 key 字典
  -> ProcessModKeyedSources                                           // Keyed: keysToAI, valuesToAI
       -> ProcessMergedModKeyed -> SaveXml
  -> ProcessModDefInjected                                            // Defs/DefInjected: 按 defType
       -> keysToAI, valuesToAI (失去 def 上下文)
       -> SafeTranslateBatch(List<string>, contextInfo)
            -> texts.Distinct()
            -> 按固定 profile.BatchSize 切块 + MaxThreads 并发
            -> AutoTranslatorAPI.TranslateBatchAsync(List<string>)
                 -> GetSystemPrompt(TargetLang)  // 固定 Sci-Fi / Survival / Hardcore
                 -> user content = JSON 数组
                 -> UnityWebRequest 发送；按数量解析数组
            -> TryAcceptTranslatedValue(占位符/英文残留检查)
       -> finalData -> SaveXml / SaveProvenanceForFile
  -> RequestMemoryDrop() -> 主线程分帧写 LoadedLanguage / DefInjectionPackage
```

结论：把 ModProfile/术语表/XML 上下文/批次信息送进“最终送达模型的请求体”不是改一个 prompt 就能完成；必须新增结构化请求构造、按 ID 解析、术语与批次状态层，并替换扫描入口在 AI 这一段的调用，而不是在旁路产生无人消费的数据。

## 5. 对照 RCLE 的缺口清单

### 5.1 P1 Mod Context Engine
- 无 `ModProfile` 数据模型、无 `About/About.xml` 结构化读取（现有仅用 RimWorld `ModMetaData`）、无 README/CHANGELOG 读取、无 Steam Workshop 公开元数据客户端、无 profile 持久化/版本/人工编辑锁、无题材/世界观/科技体系识别（现有 prompt 反而写死 Sci-Fi）。
- Defs 提取不保存上下文；无继承解析（`parentName/inherit` 被黑名单排除，`AutoTranslatorScanner.cs:195-198`）；无相邻字段、父节点、Patch 关联；混合内容与属性不提取。
- 无 DLL 元数据安全采集；`StaticTranslationRefresh` 仅用于已译字段的有限刷新，不能当作 DLL 字符串翻译通道。

### 5.2 P2 Glossary Engine
- 完全没有术语表、多义词 sense、版本、追加记录、状态、冲突、锁定、人工校对、语义替换、一致性检查。
- 全局池按裸 key 混用，必须先按 `packageId` 隔离到每 Mod 命名空间。

### 5.3 P3 API 结构化
- 无结构化输入/输出协议、无 ID 对齐、无 Item 级失败对象、无 token/usage 记录、无 JSON 修复/重试闭环、无按 context window 动态批大小、无严格 XML 标签/新增 token 校验。
- 已确认 `PromptRules.cs:61` 与 `Translator.cs:52` 的固定 Sci-Fi 语境必须修改为中性。

### 5.4 P4 管线整合
- 无新系统接入扫描入口、无 RCLE 运行时上下文队列、无来源识别（未知来源应为中性上下文）、无 batch/term 状态面板、无 Modpack 真实状态统计。
- 工作台 AI 重译/批量替换不携带 Mod 上下文、不区分术语语义；现有翻译不会导出到新术语模型。

### 5.5 P5 持久化/增量
- 无持久化翻译记忆、无逐条源哈希、无 Profile/Glossary 缓存、无批次记录/失败恢复、无人工硬锁、无来源指纹到条目级的映射、无事务/回滚清单。
- 更新检测是整组 mtime+length 指纹，源文变化而 key 不变时不会重译（token 检查碰巧通过就复用旧译）。

### 5.6 P6 测试/发布
- 仓库没有任何测试工程或测试数据；无 1.7 构建目标与包；README/PROJECT_STRUCTURE 仍描述 VS 18 Insiders 与 1.5/1.6 构建路径。

## 6. 改造风险与守则

1. **不动既有核心能力**：保留 Keyed/DefInjected/Defs 扫描、全局池、语言包、内存注入、UI 拦截、工作台、云/导出；RCLE 采用“新增核心 + 1.7 新入口 + feature flag（默认走 RCLE）”的增量改造，旧路径保留回退。
2. **不直接复用危险维护路径**：RCLE 新管线不调用 `Detox`、`LegacyRepairer`、旧 `ClearOldTranslationFiles`；所有覆盖写入先创建 RCLE 备份（带清单），导出采用原子替换。
3. **静态耦合**：`AutoTranslatorScanner` 巨型静态类与全局 Settings 不适合直接承载新模型；RCLE 核心全部做成可独立测试的纯 C#（不引用 Verse/Unity），集成层放在 `RCLE/Integration/`。
4. **1.7 兼容性风险**：旧代码编译通过不等于运行正常。Harmony 3 与 2.4.2 的补丁行为、`UnityStubs` 的 `UnityWebRequest`、`GUILayout` 与 `Verse` API 需实机 smoke test 验证；`UnityStubs` 只有兼容表面，不可假定行为完全一致。
5. **API Key 安全**：现有设置明文保存 Key、Google 模型拉取日志带 `?key=`、错误日志可能输出响应体；RCLE 新代码不记录 Key，日志脱敏，测试只用假 Key/假 HTTP Handler。
6. **不破坏旧版**：新代码使用 C# 7.3 可编译语法与 `.NET Framework 4.8` 可用的 API（`HttpClient`、Newtonsoft.Json）；RCLE 的完整集成与交付包仅针对 1.7，旧 `1.5/1.6` 目录与工程保留、不发布未验证的旧版 DLL。
7. **许可证**：GPL-3.0-only；每个新文件加 SPDX 与原项目修改说明；参考项目只借鉴设计，不复制代码；不把被翻译 Mod 的内容当作可再分发资产。

## 7. 构建环境（已实测）

- 本机 .NET SDK：`C:\Program Files\dotnet` 有 8.0.408 / 9.0.308；另将 .NET SDK **10.0.405** 安装到 `F:\RimMods\.dotnet`（不属于仓库），命令：

```powershell
& 'F:\RimMods\.dotnet\dotnet.exe' build `
  'RimWorld-Auto-AI-Translation_Core\RimWorld-Auto-AI-Translation_Core.RW17.csproj' `
  -c Release -v:minimal
```

- 可用参数覆盖路径：`-p:RimWorld17Dir="<游戏根目录>" -pHarmony17Dir="<0Harmony.dll 所在目录>"`。
- 构建依赖：1.7 `Assembly-CSharp.dll`/`RimWorld.dll`/`UnityStubs.dll`/`Waylith*.dll`（游戏自带，`Private=false`，不随包分发）、Harmony 1.7 `0Harmony.dll`（Workshop `2009463077/1.7/Assemblies`，运行时由用户安装的 Harmony Mod 提供，声明为 Mod 依赖）、`Newtonsoft.Json 13.0.4`（NuGet 还原，需随包分发）。
- 未验证：真实 1.7 游戏内加载 RCLE 功能（将在 P6 做启动 smoke test 并如实记录结果）。
