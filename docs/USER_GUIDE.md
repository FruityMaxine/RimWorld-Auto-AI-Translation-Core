# 使用指南

## 安装

1. 安装 **Harmony**（Workshop `2009463077`，1.7 版）。
2. 复制 `rimworld-mods/AI_TranslationCore/` 到 `<RimWorld>/Mods/AI_TranslationCore/`，或解压 `dist/RCLE-AI_TranslationCore-4.9.1-rw17.zip` 到 `Mods/`。
3. Mod 列表中启用「AI 智能汉化网络 — RCLE」。
4. 选项 → 模组设置 → 本 Mod → 旧设置页：确认目标语言（**默认简体中文**，可手动改），填 API Key，拉取并选择模型（支持 DeepSeek）。
5. 在 **RCLE** 分页确认「启用 RCLE 上下文感知翻译管线」；可选 Modpack 名称、Steam 简介读取、上下文窗口 / 输出覆盖。
6. 回到主页面，点击翻译单个 / 多个 / 全部 Mod。
7. 首次运行后，在 Mod 列表启用生成的 `!Translation_AI_Pack`：放在原始内容 Mod 之后、人工 / 社区汉化补丁 Mod 之前（见下方「加载顺序」）。

### 加载顺序（重要）

RimWorld 对 Keyed / DefInjected **后加载的条目覆盖先加载的条目**（Mod 列表越靠下越晚加载）。推荐：

```text
官方本体 / DLC
→ 原始内容 Mod
→ !Translation_AI_Pack（列表中显示为 RCLE AI Translation Pack）
→ 人工汉化 / 社区汉化补丁 Mod
```

- AI 包在原始 Mod 后：原始 Mod 没有中文的 key，由 AI 中文覆盖原文。
- 人工 / 社区汉化补丁在 AI 包后：它们提供的 key 覆盖 AI；没有提供的 key 再使用 AI 译文。
- 原始 Mod 自带的中文 key 在 RCLE 扫描时已跳过，AI 包不写这些 key。
- AI 包没有自动 `loadAfter`；用 1.7 Mod 列表搜索 `AITranslation.Pack` / `RCLE AI Translation Pack` 后手动摆放。用 RimSort / RimPy 等排序器时也要固定这一顺序。
- 游戏内刚完成的热注入先按 AI 包内容更新内存；**最终加载顺序以重启游戏后的 Mod 顺序为准**。

> RCLE 仅在 1.7 构建启用。1.5/1.6 继续使用旧包内 DLL 与旧管线；关闭 RCLE 开关可回退旧管线。

## RCLE 分页

| 面板 | 可以做什么 |
|---|---|
| **Mod Context** | 查看 Mod 名称 / 作者 / 版本 / WorkshopId / 简介 / 来源、题材、科技、世界观、置信度、Profile 版本；可人工编辑 Genre / TechnologyLevel / WorldSetting / TranslationStyle（保留为 `HumanEditedFields`，重建不覆盖） |
| **Glossary** | 查看专属术语表版本、术语（状态 / 源词 / 译法 / sense / 释义 / 置信度）、Open 冲突；编辑、锁定 / 解锁、批准、废弃、新增人工术语、采纳 / 驳回冲突 |
| **Batch Translation** | 当前 Mod 翻译进度、待翻译、失败条目、覆盖率、术语版本、冲突数、真实 token 用量、API 就绪状态；分页批次记录与失败原因 |
| **Modpack** | Mod 数、已扫描 / 已翻译 / 失败数、条目总数 / 已译 / 待处理 / 覆盖率 / 失败条目 / 冲突；每 Mod 统计；可点击切换编辑 Mod；点击「刷新真实统计」重新计算 |

所有数字来自真实 Store / 批次记录；不是演示数据。

### 选择未翻译的 Mod

主页面 → 多选 Mod 打开的窗口：

- 按钮：`[一键全选 / 取消全选]`、`[选择未翻译]`；原来的「一键乱选」已移除。
- 点「选择未翻译」后，按钮显示「正在检测未翻译模组…」；检测在当前搜索过滤后的列表上后台进行，不卡住游戏界面。
- 完成后只勾选显示状态为 **「未翻译」** 的 Mod，并显示已选数量；再点底部「开始翻译已勾选的 N 个模组」。
- 不会选入：`已翻译`、`可能过时`、`已过滤`、官方本体 / DLC。`已翻译` 包含原生中文与社区汉化补丁（可能只覆盖部分 key）；`可能过时` 是已有旧译文但源文更新，暂不在本按钮内。
- 若需要重译旧汉化 / 过时 Mod，用「一键全选」或手动勾选。

## 翻译流程

1. 读取 About、PublishedFileId、README / CHANGELOG / 说明文档、依赖、LoadFolders、Defs、Languages、DLL 标识（只采标识，不读字符串当文本）。
2. 可选：Steam 公开 `GetPublishedFileDetails`；失败 / 超时回退本地与缓存。
3. 建立 / 更新 Profile（版本、证据、置信度、人工字段）。
4. 扫描 Keyed 与 Defs 的**显示类字段**（label / description / text / message / tooltip / inspectString 等）；技术字段（qualityGenerator、thingDefs、styleTags、showBaseGraphic 等）、布尔值与枚举 / 引用值跳过；该 Mod 自带的目标语言（中文）Keyed / DefInjected 已有键跳过。
5. **社区汉化补丁复用**：激活的其他 Mod 若被原项目启发式识别为翻译补丁（名称 / 包名含「汉化」「翻译」「translation」「language」「中文」等），读取其目标语言 Keyed / DefInjected，按 key 复用；有效译文优先于 AI，缺 `{0}` 等无效译文跳过。识别范围见下文限制。
6. 旧 `!Translation_AI_Pack` 该 Mod 译文只读导入为 `imported`（已有社区译文时保留社区；源文未变时不被 AI 覆盖）。
7. 按模型窗口动态分批：同文件 → 同 Def → 相邻字段；label / description 尽量同批；单 Def 过大才拆。
8. 每批请求携带 Profile / 术语表版本 / 批次 / 条目上下文；按 ID 回传；严格校验。
9. 无效条目单独重试；仍失败写入失败记录，不阻塞其余批次。
10. 每批接受后追加术语；下一批继承新版本。全部完成后做一致性检查（只读报告，不改历史译文）。
11. 导出标准 XML 到 `!Translation_AI_Pack`（先备份、原子写），并触发内存热加载。

优先级：**原生目标语言 > 已安装社区汉化补丁 > 旧本地包 > RCLE AI / 复用记忆**；人工 `manual` / `manualLocked` 永远优先。社区补丁只读不修改；RCLE 仍只写独立语言包。

再次运行只处理新增或源文 hash 变化的条目；人工编辑即使源文变化也保留。失败条目下次运行自动重试。

## 术语与人工保护

- 状态：`Candidate`（AI）、`Approved`（人工确认）、`Locked`（锁定）、`Conflict`、`Deprecated`。
- AI 不能改已锁定 / 批准 / 人工条目；同 sense 不同译法 → 生成 Open 冲突，旧值不变。
- **人工修改永远优先**：工作台保存的修改会写入 RCLE 记忆为 `manual`；`manualLocked` 永不被 AI 覆盖。
- 术语表修改不会自动改写历史译文；用一致性报告或工作台人工处理。
- 按语义批量替换由 Glossary Engine 的 `ReplaceTargetsBySense` 提供（API）；UI 提供单条编辑 / 冲突处理。

## 工作台与运行时

- 工作台（Editor 页）：查看、编辑、逐条 AI 重译、保存、字面批量替换。逐条重译优先使用该 Mod 的 Profile + 术语表；保存会把人工修改镜像到 RCLE 保护。
- UI 拦截：在旧设置页勾选 `Enable UI Interceptor`（默认关）。新文本优先在后台 worker 走结构化上下文：已扫描文本可确定唯一来源 → 对应 Mod；未知 / 歧义 → 中性上下文。
- 纯数字、路径、JSON、ID、堆栈、配置等仍被过滤；数字模板保护；缓存与限额沿用原机制；主线程不等 API。
- 运行时译文保存在 `UI_Hardcoded_Cache.json`（旧缓存）与 `RCLE/runtime/runtime_cache_<lang>.json`；不伪造 XML。

## DeepSeek

- Provider 选 `DeepSeek`；模型 `deepseek-flash` 或 `deepseek-v4-pro`；Base URL 默认 `https://api.deepseek.com`。
- RCLE 自动使用 JSON Output 并关闭思考（`thinking: {"type":"disabled"}`），上下文按 1M 预算。
- 旧数组回退管线同样关闭思考。
- 详见 [DEEPSEEK.md](DEEPSEEK.md)。

## FAQ

| 现象 | 处理 |
|---|---|
| `apiConfig:NoReadyApiConfig` | 检查 API Key、Enabled、模型已填 |
| 选了 DeepL | DeepL 不支持上下文协议，自动回退旧管线 |
| 目标语言是日 / 韩 / 俄等 | 未注册语言自动回退旧管线；可在 `TargetLanguages.Register` 扩展 |
| 已订阅独立汉化 Mod | 补丁名称 / 包名命中「汉化 / 翻译 / translation / language / 中文」等启发式 → 按 key 复用，不再送 AI；不命中的补丁无法自动识别 |
| 一个 Mod 只翻了一部分 | 已覆盖的 key 复用社区译文，其余由 AI 补；Batch 页看失败 / 待译统计 |
| Steam 简介缺失 | 检查网络 / PublishedFileId；失败仍可用本地资料（置信度较低） |
| 某条目失败 | 看 Batch 页失败原因（多为保护标记校验）；工作台处理或改原文后重跑 |
| 术语冲突 | Glossary 底部冲突列表 → 采纳提案或驳回 |
| 想回退 | RCLE 页取消启用；旧数据保留 |
| 中断后能接着翻译吗？ | 已接受的批次已写盘。再次运行同一 Mod 时，源文未变的已译条目直接复用、不调用 AI；只处理待译 / 失败 / 取消的条目 |
| 更新 Mod 后只翻新增字段吗？ | 是。未变条目按 hash 复用；新增字段是新 unit，改动原文 hash 变化会重翻；已删除字段不再导出。更新后的 Mod 通常显示「可能过时」，不在「选择未翻译」按钮内：手动勾选它，或使用 `AutoTranslateOnUpdate` |
| 取消 / 部分失败的 Mod 下次会自动被「选择未翻译」选中吗？ | 目前**不会保证**：状态显示仍可能为「已翻译 / 可能过时」；请搜索该 Mod 手动勾选，再开始翻译。已完成条目会复用，只重试缺口。要自动继续可用「一键全选」或 `AutoTranslateOnUpdate` |
| 日志 | `!Translation_AI_Pack/AutoTranslation_Log.txt`（带 `[RCLE]`）、`Player.log` |

## 边界

- 1.7 为 RCLE 集成目标；旧 1.5 / 1.6 不重建。
- **不会保证 100% 可显示字段**：静态扫描覆盖标准 Keyed 与 Defs 的显示类字段；未知自定义字段只有在值含空格时才当作文本；非标准语言目录、只有英文 DefInjected 而无 Defs 的文本、DLL 硬编码字符串、运行时动态拼接文本可能漏。旧 Harmony UI 拦截可补部分渲染文本，但默认关闭，且不是全覆盖。
- Defs 防误译：优先保证不翻译技术字段；单 token 的未知字段（如 `properNoun`、`mixed.em`）不再提取，可能漏掉少数单字自定义显示字段。
- 社区补丁识别基于旧名称 / 包名启发式，不是精确依赖解析；不命中关键词的汉化补丁可能不被复用。
- 没有 `LoadFolders.xml` 的旧 Mod：按原版规则回退到最近的版本目录（如 `1.6/`）+ `Common` + 根目录；`IfModActive` 等 LoadFolders 条件暂未解析（可能多扫条件目录）。
- 「选择未翻译」依据列表显示的 ModTranslationStatus：只要该 Mod 有目标语言文件 / 被识别为有社区汉化补丁，即显示「已翻译」并跳过，即使只覆盖了部分 key。按钮未经过游戏内真实点击验证（见测试报告）。
- 来源识别基于已扫描单元的精确文本索引；歧义 / 未知使用中性上下文。
- 真实 API / 实机结果见 [TEST_REPORT.md](TEST_REPORT.md)；游戏内 RCLE 分页点击未通过 CUA 验证。
- 数据迁移 / 备份见 [DATA_MIGRATION_AND_BACKUP.md](DATA_MIGRATION_AND_BACKUP.md)。
