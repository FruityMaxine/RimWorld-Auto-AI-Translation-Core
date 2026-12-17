# Changelog

## [4.9.1-rcle] - 2026-12-17

### 新增

- **RimWorld 1.7 构建目标**：`RimWorld-Auto-AI-Translation_Core.RW17.csproj`（net10.0）；1.7 安装目录、`LoadFolders.xml` 与 About 声明。
- **Mod Context Engine**：本地元数据 → `ModProfile`；Steam 公开简介（失败回退）；Defs 深层 XML 上下文（相邻字段 / `ParentName` 继承）。
- **Glossary Engine**：每 Mod 独立、多义词、Append-only 版本、冲突记录、人工锁定 / 审批 / 编辑 / 按语义替换、一致性检查。
- **结构化协议 `rcle.batch.v1`**：请求带 Profile、术语表版本、批次与条目上下文；按 ID 回传；严格保护标记校验；重试与失败记录。
- **DeepSeek 官方适配**：`deepseek-flash` / `deepseek-v4-pro`、JSON Output、非思考模式、1M 上下文；旧数组管线同样禁用思考。
- **社区汉化复用**：激活的翻译补丁 Mod（名称 / 包名启发式）的 Keyed / DefInjected 目标语言译文按 key 复用，优先于 AI；无效 / 未译值跳过，人工记录不覆盖。
- **选择未翻译**：Mod 多选窗口新增按钮，后台检测并只勾选状态为「未翻译」的 Mod；移除「一键乱选」。已翻译 / 可能过时 / 已过滤不选。
- **修复 Defs 过度提取**：只提取显示类字段（label / description / text / message / tooltip / ...）；技术字段（qualityGenerator、thingDefs、styleTags、showBaseGraphic、sustainLoop、debugLabel 等）、布尔值、`*Key` 与 `customResourceString` 不再送 AI。未知自定义字段仅接受含空格的短语。
- **修复无 LoadFolders.xml 的版本目录漏扫**：按原版 `InitLoadFolders` 回退规则加载 `<当前版本>` 或最近的 `<= 当前版本` 目录、`Common` 与根目录；旧 Mod 的 1.6/Defs、1.6/Languages 不再显示 0 单位。
- **管线与持久化**：顺序批次继承术语表、token-aware 分批、增量复用、JSONL WAL + snapshot、备份 / 回滚 / 压缩。
- **标准语言包导出**：Keyed + DefInjected，合并旧值、覆盖前备份、原子写入、包校验器。
- **运行时 / 工作台 / UI**：UI 拦截与工作台接入 Mod 上下文；人工编辑写入保护；RCLE 设置页四个面板。

### 变更

- **默认目标语言改为简体中文**（`TargetLang` / `CloudTargetLang`），且首次启动不再被英文游戏界面语言自动改掉（`HasManualTargetLanguage` 默认 true）。
- 全局提示词移除固定 “Sci-Fi, Survival, and Hardcore”，改为中性 RimWorld 规则，由 `ModProfile` / 术语表决定题材。
- 扫描、UI 拦截与工作台在 RCLE 可用时优先使用结构化上下文；失败回退旧请求。

### 保留

- Keyed / DefInjected / Defs 扫描、全局翻译池、多供应商、独立 `!Translation_AI_Pack`、内存注入、UI 拦截、工作台、云与导出、旧 1.5 / 1.6 工程与 DLL。

### 验证

- 自动化测试：**395 / 395 通过**。
- 真实 DeepSeek API：`deepseek-flash`，9 / 9 条接受，术语版本递增，增量重跑 0 请求。
- RimWorld 1.7 实机：加载、Harmony、UIInterceptor、内存注入；自动更新路径真实翻译 9 / 9 条；社区汉化补丁实机复用 4 条、仅 5 条调用 AI。

详见 [docs/TEST_REPORT.md](docs/TEST_REPORT.md)。

### 已知限制

- RCLE 只集成在 1.7；旧 1.5 / 1.6 不重建。
- DeepL / 未注册目标语言自动回退旧管线。
- 运行时 UI 译文保存在独立缓存；来源识别基于已扫描单元的精确文本匹配。
- 游戏内 RCLE 面板、新「选择未翻译」按钮点击与真实 API 的 UI 操作流程未通过 CUA 验证（见测试报告）。
- 「选择未翻译」按显示状态筛选：已有原生中文 / 社区补丁但只覆盖部分 key 的 Mod 仍显示「已翻译」；「可能过时」不在按钮内。
- Defs 过滤修复后尚未重新跑实机全流程；用上一轮实机 RCLE 数据做静态回归（9,236 单元 → 3,440 保留）。
- 增量续跑：同 Mod 再次运行时按 unit 的源文 hash 复用已译条目、只处理新增 / 改动 / 失败项；但「选择未翻译」按 Mod 状态筛选，取消或部分失败的 Mod 不保证被该按钮选中，需要手动勾选或全选。
