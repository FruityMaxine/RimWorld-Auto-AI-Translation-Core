# 设计说明

本文记录 Auto Translation Core 的主要设计取舍，以及 RCLE 新增系统的位置。修改消防系统前请先读本文件。

## 产品目标

- 尽量不漏译：支持缺失或不规范的语言文件，包括硬编码 UI 文本。
- 玩家可以在游戏内翻译、编辑、下载、删除、热重载。
- 输出写入独立的 `!Translation_AI_Pack`，不修改创意工坊原始 Mod。
- 复用已有译文（含 Mod 自带与外部补丁），减少 AI 调用。

## 保留的翻译管线

1. 解析目标语言与兼容语言文件夹。
2. 扫描选中的 Mod 与本地语言包。
3. 从已有语言文件建立全局翻译记忆池。
4. 为每个目标 Mod 收集 Keyed / DefInjected / Defs 文本。
5. 优先复用全局池，仅把缺失或无效条目送入 AI。
6. 校验 AI 输出（占位符、语法 token、XML 安全、动态数值）。
7. 写入 `!Translation_AI_Pack` 并刷新缓存 / 内存注入。

全局池是核心功能：它处理 Mod 自带翻译、社区汉化补丁、旧版本语言文件夹、繁简复用等场景。

## 不可删除的核心系统

- **XML / Def 扫描**：Keyed、DefInjected、Defs 深层扫描是确定性的主路径。
- **全局翻译记忆**：减少重复调用；不要用“单 Mod 专属库”把它整体替换。
- **本地语言包输出**：只写独立包，不改原始 Mod。
- **内存注入 / 热重载**：`LanguageDatabase`、`DefInjectionPackage` 的注入、工作台即时保存与清理都依赖它。
- **RCLE（1.7 新增）**：`RCLE/Core/` 为纯核心（Profile、Glossary、协议、管线、存储、导出、运行时服务）；
  `RCLE/Integration/` 为薄集成层；`UI/RCLE/RcleTab.cs` 为设置页分页。RCLE 不替换旧全局池，
  而是为默认启用的新管线提供按 Mod 隔离的上下文与可审计的翻译记忆。

## 需要谨慎的系统

- **UI 拦截**：读取实际显示的 UI 文本；可能消耗额外额度或误译结构化内容。
  新 AI 生成与缓存替换分开控制；默认 `EnableUIInterceptor=false`。文本安全过滤在
  `UI/Interceptor.TextSafety.cs`。
- **静态缓存翻译刷新**：只处理启动时缓存的静态字段，范围必须保守，不能扫描所有 DLL 字符串。
- **包维护 / Detox**：旧清理流程不应在用户点“开始”时执行重活；RCLE 新管线不调用它们。

## 性能规则

- 缓存目录与 XML 指纹；仅失效变化路径。
- 批量写内存，状态变化延迟合并。
- 重型文件解析在后台线程，Unity / RimWorld 对象修改回主线程。
- 翻译启动不被维护任务阻塞。

## 兼容性

- 1.5 / 1.6：旧 Unity Mono / net48 工程保留（`*.csproj`、`*.RW15.csproj`）。
- 1.7：Waylith `.NET 10` + `UnityStubs`；使用 `*.RW17.csproj` 与 `1.7/Assemblies`。
- 源码使用 C# 7.3 兼容语法；`RCLE/Core` 不含 Verse / Unity / Harmony 引用，可独立测试。

## 修改检查清单

1. 是否删除了正常 XML 无法覆盖的文本路径（硬编码 UI、Defs 等）？
2. 是否破坏全局池、本地语言包或热重载？
3. 功能是核心、需谨慎，还是实验性？
4. 能否用缩小范围 / 增加开关 / 批处理替代删除？
5. 是否保留 1.5/1.6 工程可编译的源码兼容性？
6. 是否写入 `!Translation_AI_Pack` 且不改原 Mod？
7. 是否避免对已有译文重复调用 AI？

不确定时，优先增加安全开关、限制或缓存失效，而不是删除功能。详细审计见
[`docs/P0_SOURCE_AUDIT.md`](docs/P0_SOURCE_AUDIT.md)。
