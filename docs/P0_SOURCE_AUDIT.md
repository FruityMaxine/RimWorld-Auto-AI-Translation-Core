# P0 源码审计

- 日期：2026-12-17
- 基线：`as5611198/RimWorld-Auto-AI-Translation-Core` `main` `2f0ede5`（GPL-3.0-only）
- 环境：Windows · RimWorld `1.7.5041 rev1065`（Waylith `.NET 10`）· Harmony `3.0.5.0`

## 结论

- 原项目已实现 Keyed / DefInjected / Defs 扫描、全局翻译池、多供应商 AI、独立语言包、内存注入热加载、Harmony UI 拦截、工作台、云与导出；**必须保留**。
- 原项目没有 `ModProfile`、术语表 / 多义词、结构化 JSON 协议、稳定条目 ID、token 预算、一致性检查或数据库层。
- AI 请求只发字符串数组，`contextInfo` 仅用于日志；按数组下标与数量匹配响应，无 ID 校验。
- 全局提示词固定写死 `Sci-Fi, Survival, and Hardcore`（`AI/AutoTranslatorAPI.PromptRules.cs:61`），已改为中性规则。
- 全局翻译池按裸 key 跨 Mod 混用；批次并发、按固定 `BatchSize` 切块，非 token-aware。
- 人工修改没有硬锁；`ManualEdit` 只用于上传过滤，下一次扫描仍可能覆盖。
- 旧数据维护有风险：`Detox` 会自动删除整个 `Languages`；`LegacyRepairer` 直接覆写；失败时旧值可能被重写。RCLE 新管线不调用这些路径。
- 旧 1.5 / 1.6 工程硬编码 `E:\...\RimWorldWin64_Data\Managed` 且仓库无 `packages/`，无法直接构建；新增 1.7 工程后 0 error 构建。

## 原有能力

| 能力 | 位置（`src/RimWorld-Auto-AI-Translation_Core/`） | 现状 |
|---|---|---|
| Keyed 扫描 | `Scanning/AutoTranslatorScanner.TranslationProcessing.cs` | 读 `Languages/*/Keyed`，按 `LanguageData` 子节点取键值 |
| DefInjected / Defs | 同上 `:411-768`；`AutoTranslatorScanner.DefExtraction.cs:212-319` | `defName.field` 键；纯文本叶子可译，`li` 用索引 |
| XML 上下文 | `DefExtraction.cs`；`TranslationProcessing.cs:729,773` | 只有 defType / defName / 字段路径；无兄弟字段 / 继承 |
| 语言包 | `AutoTranslatorScanner.XmlIO.cs`；`LanguagePaths.cs:65-69` | `<RimWorld>/Mods/!Translation_AI_Pack/Languages/...`，不改原 Mod |
| 内存注入 | `AutoTranslatorScanner.MemoryInjection.cs`；`ScanOrchestration.cs` | 分帧写 `LoadedLanguage` / `DefInjectionPackage` |
| 全局翻译池 | `MemoryInjection.cs`；`TranslationProcessing.cs:265-332,614-723` | 进程内字典，跨 Mod 裸 key；无源文 hash |
| 占位符保护 | `AutoTranslatorScanner.cs:201-202`；`Sanitization.cs` | `{}` / `[]` 正则；不拒绝新增 token；不校验 XML 标签 |
| API 请求 | `AI/Translator.cs:165-211`；`PromptRules.cs`；`ResponseParsing.cs` | `TranslateBatchAsync(List<string>)`；系统提示固定科幻语境 |
| 供应商 | `Core/TranslatorProvider.cs`；`AI/...ProviderCatalog.cs` | Google / OpenAI / DeepSeek / Grok / GLM / Alibaba / OpenRouter / DeepL / Custom |
| 批次 | `TranslationProcessing.cs:773-853` | `Distinct` 后按 provider 固定 `BatchSize` 切块，`MaxThreads` 并发；与配置轮询可能错配 |
| UI 拦截 | `UI/Interception/UIInterceptor.*`；`UI/UIInterceptor.cs` | 补 `Widgets.Label` / `GUI.Label` / `TipRegion` / `Job.GetReport` 等；缓存 `UI_Hardcoded_Cache.json`；数字 / 路径 / JSON 过滤；默认关闭总开关 |
| 来源识别 | `UI/Interception/UIInterceptor.JobReports.cs:81-96` | 仅 Job 报告能取 `modContentPack`；通用 UI 无来源；缓存 key 无 Mod 作用域 |
| 工作台 | `UI/Workbench/TranslationWorkbenchTab.*` | 可看 / 改 / 重译 / 字面批量替换；保存重写整分类；无术语 / 锁 / 审计 |
| 人工保护 | `TranslationProcessing.cs:888-922`；`Provenance.cs` | `ManualEdit` 不阻止扫描复用覆盖；无 Lock 状态 |
| 备份 / 回滚 | `AutoTranslatorScanner.Backups.cs`；`XmlIO.cs` | 清旧前 zip，每包 3 份；`SaveXml` 原子写；`Detox` 等无备份 |
| 更新指纹 | `Maintenance/ModUpdateDetector.cs:517-584` | 整组路径+长度+mtime 哈希；无逐条内容哈希 |
| 云 / 导出 | `Cloud/`；`Export/` | 上传 / 下载 / 修正 / 导出到桌面；保留原行为 |

## 对照 RCLE 的缺口

| 阶段 | 缺口 |
|---|---|
| P1 Context | 无 Profile、无 README / Steam / 依赖采集、无版本与人工编辑保护；Defs 无兄弟字段 / `ParentName` |
| P2 Glossary | 无多义词、专属作用域、Append-only、状态、冲突、人工校对 |
| P3 API | 无 ModProfile / 术语 / 上下文 / 批次入请求；无稳定 ID；无 usage；无严格标签 / 新增 token 校验 |
| P4 管线 | 无按上下文整合、无运行时来源上下文、无 RCLE 面板 / 真实统计 |
| P5 持久化 | 无逐条 TM、批次记录、失败恢复、人工硬锁、事务 |
| P6 发布 | 无测试工程；无 1.7 构建；旧文档仍写 1.5 / 1.6 与 VS 18 路径 |

## RimWorld 1.7 实际环境

- 游戏进程：`Waylith`；`RimWorld.runtimeconfig.json` 为 `net10.0`（实际 `10.0.15-waylithclr.dev`）。
- `Assembly-CSharp.dll` = `1.7.9846.31964`，TFM `.NETCoreApp,Version=v10.0`；引用 `UnityStubs` / `Waylith`。
- 没有 `UnityEngine.*Module.dll` 或 `RimWorldWin64_Data/Managed`；`UnityStubs.dll` 提供 `UnityWebRequest` / `GUILayout` 等兼容类型。
- 根目录无 Harmony；1.7 的 Harmony 位于 Workshop `2009463077/1.7/Assemblies/0Harmony.dll`（3.0.5.0）。
- 本机 Workshop `294100`：2073 个目录，589 个带 `1.7`，475 个带 `1.7/Assemblies`。
- 1.7 继续支持（并实际加载）大量旧 Mod；`About/Manifest.xml` 为可选项（146 个 Mod 带）。

## 构建事实

| 项 | 结果 |
|---|---|
| 旧 csproj | 引用路径不存在 + 缺 `packages/`，不能直接构建；保留未删 |
| 新 `RW17.csproj` | SDK 风格 net10.0，引用游戏根目录 DLL + Harmony 1.7 + Newtonsoft 13.0.4 |
| 基线源码 + RCLE | `dotnet build -c Release`：**0 error / 2 warning**（原代码 `ServicePointManager`） |
| C# 7.3 | 全源码以 `-p:LangVersion=7.3` 编译通过；`RCLE.Core` 另用 net48 临时工程通过 |
| 构建依赖 | 游戏 DLL 不打包；Harmony 由 Mod 依赖提供；仅打包 Newtonsoft.Json 13.0.4 |

## 许可证

| 项目 | 许可证 | 用法 |
|---|---|---|
| 本仓库 | GPL-3.0-only | 保留上游 `LICENSE` 与历史；新文件加 SPDX 头 |
| Remis | AGPL-3.0 + CC BY-NC-SA 4.0 | 仅研究，不复制 |
| RimLoc | GPL-3.0 | 仅研究，不复制 |
| RimBabel | MIT | 仅研究，不复制 |
| Universal RimTranslator | 未找到公开源码 / 许可 | 不复制 |

## 改造守则

- 新系统大部分放 `RCLE/Core/`（纯 C#，可测），集成层薄；旧管线 / 旧开关保留为回退。
- RCLE 不调用 `Detox` / `LegacyRepairer` / 旧清旧流程；导出覆盖前备份。
- 运行时 UI 拦截仍由原 Harmony 系统负责；RCLE 只补上下文与队列调用。
- 详细交付状态见 [`TEST_REPORT.md`](TEST_REPORT.md)，实施记录见 [`RCLE_DEVELOPMENT_PLAN.md`](RCLE_DEVELOPMENT_PLAN.md)。
