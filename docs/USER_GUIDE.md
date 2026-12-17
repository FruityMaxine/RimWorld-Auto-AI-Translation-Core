# RCLE 使用指南

RCLE — RimWorld Context-aware AI Localization Engine（模组上下文感知 AI 本地化引擎）基于 GPL-3.0 的 **Auto Translation Core**（V4.4 系列的后续源码）新增。它保留原项目全部扫描、AI、语言包、热加载、UI 拦截与工作台能力，并在 RimWorld 1.7 上默认启用结构化上下文管线。

## 1. 它解决什么问题

- **先理解，再翻译**：每个 Mod 有独立 `ModProfile`（名称、作者、简介、题材、科技、世界观、关键概念、来源证据、置信度）。题材只来自该 Mod 的 About、README/CHANGELOG、可选 Steam Workshop 公开简介与 Defs 样本；不再把所有 Mod 当作 “Sci-Fi, Survival, and Hardcore”。
- **同一个 Mod 的上下文贯穿所有批次**：每批请求都携带 ModProfile、当前术语表版本、相关术语、批次序号与条目上下文（defType/defName/field/相邻字段/父级继承）。同 Mod 的批次顺序执行，下一批继承上一批追加的术语。
- **专属多义术语库**：`Glossary_v1.json → v2 → v3 …` 只追加不改写；AI 可新增术语或新义项，不能覆盖锁定/人工确认的术语，冲突进入冲突记录等待人工处理。不同 Mod 术语表互不共享。
- **严格结构化协议与校验**：模型必须用输入 ID 回传译文；丢失/重复/多余 ID、丢失或新增 `{0}`/`[PAWN_nameDef]`/XML 标签/格式参数/RulePack `rule->` 前缀的译文会被拒绝，不会写入语言文件。
- **安全落盘**：只写 `!Translation_AI_Pack`，不修改原 Mod；先备份再原子替换；人工修改与导入的旧汉化受保护；AI 失败不写原文充数，失败条目记录在案并可重试。
- **运行时 UI 补位**：现有 Harmony 拦截、缓存、数字安全过滤与后台队列保留；新文本请求若能从已扫描条目确定来源 Mod，就带该 Mod 的 profile/glossary，未知/歧义文本用中性上下文。主线程不等待 API。

## 2. 安装（RimWorld 1.7）

1. 安装并启用 **Harmony**（Steam Workshop `2009463077`，1.7 版本为 3.0.5.0；本包已声明 `brrainz.harmony` 依赖）。
2. 把本仓库的 `rimworld-mods/AI_TranslationCore/` 整个文件夹复制到 `<RimWorld>/Mods/AI_TranslationCore/`（**不要**直接放入创意工坊目录；也不要直接改创意工坊原始 Mod）。也可以使用发布生成的可安装压缩包（见 `docs/INSTALL_AND_PACKAGING.md`）。
3. 在 Mod 列表中启用 `AI 智能漢化網絡(AI Translation Network) — RCLE`；建议把 `!Translation_AI_Pack`（独立语言包，首次翻译后自动生成/维护）排在需要覆盖的 Mod 之后。
4. 进入游戏 → 选项 → 模组设置 → 本 Mod：
   - **旧设置页**：选择目标语言、填写 API Key、拉取/选择模型（Google、OpenAI、DeepSeek、Grok、GLM、Alibaba、OpenRouter、自定义 OpenAI 兼容/本地模型均可；DeepL 对 RCLE 结构化请求不可用，会自动回退旧数组管线）。
   - **RCLE 页**：确认“启用 RCLE 上下文感知翻译管线”勾选；可填 Modpack 名称、是否读取 Steam Workshop、上下文窗口/输出 token 覆盖（0=按模型名自动估算）。
5. 在 **主页面** 选择翻译单个 Mod / 多个 Mod / 全量扫描（与原项目相同入口）。启用 RCLE 时这些入口走新管线；关闭 RCLE 时原管线照常工作。
6. 若希望运行时补位：在设置页勾选 `Enable UI Interceptor`（默认关闭）。`Enable UI New Translation` 控制是否允许对未缓存 UI 文本发起 AI 请求（默认开启，但总开关关闭时不生效）。

## 3. RCLE 分页说明

设置窗口新增 **RCLE** 分页，顶部子页：

### Mod Context
选择 Mod 后显示：名称、作者、版本、WorkshopId、来源、本地简介、Steam 简介、依赖、`Profile 版本 / 置信度 / 生成器 / 更新时间`、题材识别、科技体系、世界观摘要、翻译风格、主要概念、人工编辑字段。可人工修改 Genre / TechnologyLevel / WorldSetting / TranslationStyle 并保存；保存后这些字段加入 `HumanEditedFields`，以后重建 Profile 会保留人工值。

### Glossary
显示该 Mod **专属** 术语表版本、术语数、未解决冲突数。术语行包含：状态（Candidate/Approved/Locked/Deprecated）、source → target、senseId、释义、置信度、是否人工修改。可执行：编辑、锁定/解锁、批准、废弃、新增人工术语（默认锁定）、处理冲突（采纳提案 / 驳回）。每次真实修改生成新版本与审计变更；旧版本 JSON 永不改写。`ReplaceTargetsBySense` 按语义批量替换供 API/内部使用；UI 提供单条编辑与冲突处理。

### Batch Translation
显示所选 Mod：已完成/总数/待翻译/失败条目/覆盖率、术语表版本、未解决冲突、批次完成/失败数、真实 API usage token 消耗（prompt/completion；无 usage 时传输层估算并在数据中标 `estimated`）、最近运行状态与时间、API 配置是否就绪。分页显示批次记录：batchId、状态、条目数、接受/失败数、术语版本使用→之后、尝试次数、重试条目数、估算/实际 token、模型、开始/结束时间、错误；最近一次运行的失败条目列表（重试次数与原因）。不使用任何模拟数字。

### Modpack
显示从真实存储计算的 Mod 总数、已扫描、已翻译完成、失败 Mod、条目总数、已翻译、待处理、覆盖率、失败条目、未解决冲突；分页列出每个 Mod 的统计（可点击设为当前编辑 Mod）。`刷新真实统计` 按需重新计算；页面每 8 秒最多自动刷新一次。

## 4. 翻译流程与状态

1. 扫描时 RCLE 读取本地 `About/About.xml`、`PublishedFileId.txt`、README/CHANGELOG/说明文档、`LoadFolders.xml`、依赖、`Defs/**/*.xml`、`Languages/<源语言>/Keyed/**/*.xml`；DLL 只记录文件名与程序集标识/版本，**不**把 DLL 字符串当可译文本。
2. Steam 公开元数据（若有 PublishedFileId）：使用 `ISteamRemoteStorage/GetPublishedFileDetails` 公共接口；失败/超时/无网络 → 回退缓存与本地资料，不阻止翻译。可在 RCLE 页关闭。
3. 生成/更新 `ModProfile`（见上）。Defs 提取保留同 Def 相邻字段（label/description 等）、`ParentName` 继承摘要与源文件路径。
4. 扫描条目：Keyed 与 Defs 深层字段。原生已有目标语言译文的条目跳过（优先级：原生人工/社区汉化 > 已安装社区补丁 > 本地已审核/已导入 AI 汉化 > 本地缓存 > 运行时 AI 补位）。旧本地语言包中的该 Mod 译文读取后标为 `imported`（源文 hash 相同期间不被 AI 覆盖）。
5. 按模型上下文窗口/输出预留/估算输入与输出 token 动态分批：同源 XML 文件 → 同 Def → 相邻字段优先；`label` 与 `description` 尽量同批；单 Def 确实超出预算时才拆分并标 `IsSplitDef`；上下文窗口越大每批条目越多（非固定字符串数）。
6. 每批请求带当前 glossary 版本；响应按 ID 回传；validation 失败的条目单条重试；仍失败则记录到批次/运行失败列表，本批其余译文照常接受，Mod 继续后续批次。
7. 每批接受后，AI 提议术语交给 Glossary Engine：新 sense → Candidate；与已有同 sense 不同译法 → `GlossaryConflict`（旧值不变）；Locked/Approved/人工条目永不被 AI 改动。若有变化生成新术语表版本（首批即使无新增也会生成空 v1）。
8. 全部完成后运行一致性检查并写 `consistency.json`（只读报告，不覆盖历史译文）：
   - `missingTerm`：Locked/Approved 术语在含该源词的译文中缺失（高优先级）；
   - `newTermRetroactive`：后续批次才出现的术语可能影响历史译文，列为定向复核候选；
   - `mixedTargets`：同 sourceTerm 的多义项译法在现有译文中混用；
   - `candidateMismatch`：Candidate 术语未按提议译法出现。
9. 输出标准 RimWorld 语言文件到 `!Translation_AI_Pack/Languages/<目标语言>/Keyed|DefInjected/...`（先备份被覆盖文件；原子写），并触发原有内存热加载与 UI 缓存刷新。
10. 再次运行只处理新增/源文变化的条目（按 SourceHash），已完成译文不重复请求；人工编辑即使源文变化也保留。失败条目会在下次运行自动重试。

## 5. 人工校对与保护

- **翻译工作台（原 Editor 页）**：仍可查看、编辑、逐条 AI 重译、保存、批量替换。逐条重译现在优先用该 Mod 的 profile + glossary 发起结构化请求（失败时回退旧请求）。保存修改时，RCLE 会尽力把改动写入翻译记忆并标为 `manual`（不覆盖人工）、后续 RCLE 运行/导出不会用 AI 重写它们。
- **术语操作** 在 RCLE → Glossary 页；`Locked`/`Approved`/人工新增的术语均受保护；`Unlock` 会把锁定解除为 `Approved`（仍然不允许 AI 直接改，只是人工可改；若希望 AI 可以重新提议请用 `Deprecate` 后人工新增新义/新译）。
- **批量替换**：现有工作台批量替换是字面替换；术语级“按语义替换”由 Glossary Engine 的 `ReplaceTargetsBySense(sourceTerm, senseId, newTarget, actor)` 提供（人工授权、生成新版本与审计）。注意：修改术语表**不会**自动改写历史译文（避免误覆盖），需再次翻译/人工编辑受影响条目；一致性检查会指出缺失情况。
- **导入旧汉化**：旧本地包中未被原扫描器删除的译文会自动作为 imported 保护；社区汉化补丁 Mod 仍按原项目逻辑作为外部来源使用（RCLE 新管线不修改它们）。

## 6. 运行时 UI 文本补位

- 原有 Harmony 拦截点不变：`Widgets.Label`、`GUI.Label`、`TooltipHandler.TipRegion`、`LabelFit`、`Job.GetReport`、日志窗等；文本来源仍来自 UI 绘制。
- 新文本请求：若文本能与已扫描 unit 的原文精确匹配，确定唯一来源 Mod → 该 Mod profile + glossary；否则使用中性 `rcle.neutral` 上下文 + 空术语表（不套用任何 Mod 专属词库）。歧义来源也按中性处理。
- 原有安全过滤保留并继续生效：纯数字、路径、JSON、内部 ID、堆栈、日志、代码片段等不翻译；数字模板化允许 “Health: 85%” 类文本缓存复用并还原动态数值；译文清洗规则仍在。
- 现有缓存 `!Translation_AI_Pack/UI_Hardcoded_Cache.json` 继续是运行时译文的落点；无法确定稳定 XML key/Def 字段的文本不伪造 XML，只留在运行时缓存。已扫描为 Def 标签的文本仍走正常标准语言文件路径。
- 缓存、队列上限、每帧/每窗口预算、后台 worker 均由原 UIInterceptor 控制；RCLE 的调用只在后台 worker 中进行，不在 UI 主线程等待网络。

## 7. 常见问题

| 现象 | 处理 |
|---|---|
| 点击开始后立即报 “NoReadyApiConfig / apiConfig…” | 设置页填 API Key、拉取模型并选择模型，确认该配置 Enabled 且 Provider 非 DeepL（RCLE 结构化请求不支持 DeepL；可关闭 RCLE 用旧管线） |
| 目标语言是日/韩/俄等 | RCLE 只注册了 zh-CN、zh-TW、en；其它目标语言自动回退旧管线。可通过 `TargetLanguages.Register` 扩展新语言后使用结构化管线 |
| 没有生成 `!Translation_AI_Pack` | 首次 RCLE 写入时会自动创建 About/LoadFolders；若没有任何可译文条目也不会创建多余文件。确认 Mod 支持 1.7 且扫描到了 Defs/Languages/English/Keyed |
| Steam 简介缺失 | 检查网络/PublishedFileId；失败不影响翻译，本地 About/README 仍会生成 profile（置信度较低） |
| 某条目一直失败 | 查看 RCLE → Batch Translation 的失败条目与原因（保护标记校验等），在工作台人工处理或检查源文 |
| 术语冲突 | RCLE → Glossary 底部冲突列表，人工选择采纳或驳回；采纳会修改旧术语并升版本，旧译文不自动覆盖 |
| 日志 | `!Translation_AI_Pack/AutoTranslation_Log.txt`（旧日志机制）；RCLE 关键日志带 `[RCLE]` 前缀；游戏日志 `Player.log` |
| 想回退旧管线 | RCLE 页取消“启用 RCLE 上下文感知翻译管线”；旧扫描/AI/工作台/UI 路径保留。旧数据不删 |
| 卸载 | 删除 Mod 文件夹即可；`!Translation_AI_Pack` 与游戏设置中的 ModSettings 由用户自行保留/删除 |

## 8. 当前边界（如实告知）

- 自动化测试覆盖纯核心（见 `docs/TEST_REPORT.md`）；RimWorld 实机 smoke test 的结果单独记录在测试报告，未做过的项目不会写成已通过。
- 原项目能翻译的范围（Defs 纯文本叶子、Keyed、DefInjected 等）在 RCLE 新扫描器中按 `ModUnitScanner` 重新实现；混合内容节点、XML 属性、DLL 内字符串**不会**被当作可译文本（与原设计的安全立场一致）。
- RCLE 不自动翻译官方 DLC；旧 Mod 自带的非英语、非中文源语言回退逻辑为有限支持（优先 English；无 English 时选一个非目标语言）。DeepL 不支持结构化上下文，自动回退旧管线。
- 本引擎不会自动向 GitHub/上游提交任何内容；Fork 位于 `FruityMaxine/RimWorld-Auto-AI-Translation-Core` 的 `rcle/dev` 分支。
