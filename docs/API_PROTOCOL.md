# RCLE 结构化翻译协议（`rcle.batch.v1`）

本协议是 RCLE 每次调用 AI 的实际 wire format：请求对象由 `Rcle.Core.Protocol.RcleRequestBuilder` 构造、`RcleJson` 序列化为 user 消息内容（Google Gemini 为 `contents[0].parts[0].text`，同时 `systemInstruction` 为系统提示）。**不是只在本地生成的数据**：`RcleHttpTransport` 会把下面整份 JSON 原样放进 HTTP body；测试 `TransportTests` 用假 `HttpMessageHandler` 捕获真实请求体并断言。

## 1. 请求（模型收到的 JSON）

```json
{
  "protocolVersion": "rcle.batch.v1",
  "project": { "name": "RimWorld Modpack", "defaultTargetLanguage": "zh-CN" },
  "mod": {
    "packageId": "author.modname",
    "name": "Example Mod",
    "author": "Author",
    "modVersion": "1.0",
    "workshopId": "1234567890",
    "profile": {
      "packageId": "author.modname",
      "modName": "Example Mod",
      "genre": ["medieval"],
      "historicalEra": "feudal",
      "technologyLevel": "low / medieval",
      "worldSetting": "A feudal realm of lords and knights.",
      "socialStructure": "…",
      "majorConcepts": ["knightly order", "manor"],
      "translationStyle": "…",
      "specialTerminology": ["…"],
      "sourceMetadata": ["About.xml", "README.md", "steam_workshop", "Defs"],
      "confidence": 0.78,
      "profileVersion": 3,
      "humanEditedFields": ["worldSetting"]
    }
  },
  "targetLanguage": {
    "code": "zh-CN",
    "folderName": "ChineseSimplified",
    "englishName": "Simplified Chinese",
    "nativeName": "简体中文",
    "promptRules": "Use Mainland Simplified Chinese …",
    "isChineseVariant": true
  },
  "glossary": {
    "version": 2,
    "scope": "mod:author.modname",
    "terms": [
      {
        "sourceTerm": "Knight",
        "targetTerm": "骑士",
        "senseId": "knightly_noble",
        "definition": "受封骑士",
        "domain": "Medieval",
        "usageCondition": "指封建骑士阶层成员",
        "status": "Locked",
        "confidence": 0.99
      }
    ]
  },
  "translationBatch": {
    "batchId": "batch_002",
    "batchIndex": 2,
    "totalBatches": 10,
    "isFinal": false
  },
  "items": [
    {
      "id": "u_9f2c1b4a7d8e0f13a5c6",
      "sourceText": "Neural Stack",
      "sourceKind": "Defs",
      "defType": "ThingDef",
      "defName": "NeuralStack",
      "field": "label",
      "fieldPath": "label",
      "sourceFile": "Defs/Buildings/Neural.xml",
      "surroundingContext": "ThingDef NeuralStack | label=Neural Stack | description=An advanced neural storage system.",
      "neighbourFields": { "label": "Neural Stack", "description": "An advanced neural storage system." },
      "parentDef": "BuildingBase",
      "termHints": [
        { "sourceTerm": "Neural Stack", "senseId": "neural_storage_system", "targetTerm": "神经堆栈", "status": "Approved" }
      ]
    }
  ]
}
```

字段说明：

| 字段 | 说明 |
|---|---|
| `protocolVersion` | 固定 `rcle.batch.v1` |
| `project.name` | 设置中的 Modpack 名称（`RcleProjectName`） |
| `mod.profile` | 该 Mod 完整 `ModProfile`（含人工编辑字段、置信度、版本） |
| `targetLanguage` | 目标语言规格；新增语言只需 `TargetLanguages.Register`，不修改请求/解析器 |
| `glossary.version` | 本次请求实际使用的术语表版本号（首批为 0 或上次版本；逐批递增） |
| `glossary.scope` | `mod:<packageId>`，**永不跨 Mod 共享** |
| `glossary.terms` | 与当前批 items 相关的术语：直接命中的必带；Definition 词与上下文重叠的按预算补充；锁定/批准术语命中后绝不因预算被截断；Deprecated 不发送 |
| `items[].id` | 稳定定位 ID（`u_` + SHA-256 前 20 hex；由 packageId/sourceKind/相对文件/defType/defName/fieldPath/occurrence 决定，不含源文内容）。返回必须用 ID，不依赖数组顺序 |
| `sourceKind` | `Keyed` / `Defs`（运行时请求为 `Runtime`，工作台单条为 `Runtime`） |
| `defType/defName/field/fieldPath` | Defs 的语义上下文；Keyed 只有 key（`field=key`） |
| `sourceFile` | 相对 Mod 根目录的源文件路径 |
| `surroundingContext` / `neighbourFields` / `parentDef` | 同 Def 的 label/description 等相邻字段、`ParentName` 解析出的继承摘要、父节点名 |
| `termHints` | 本 item 文本直接命中的术语（含所有 sense 与状态），帮助模型选义 |

### 系统提示（`RclePromptBuilder.BuildSystemPrompt`）

- 角色：RimWorld Mod 本地化引擎；只翻译给定 items。
- 全局 RimWorld 规则是**中性**的：明确声明“RimWorld 是基础游戏；具体题材/世界观/语气只来自当前 Mod 的 `mod.profile` 与 `glossary`；若 profile 为空则使用中性 RimWorld 术语，不得自行假设科幻/中世纪/硬核题材”。**不包含**旧版固定的 “Sci-Fi, Survival, and Hardcore”。
- 目标语言由 `targetLanguage.promptRules` 注入（可扩展）。
- 输出严格为一个 JSON 对象（下节）；无 Markdown/解释文字。
- 保护规则：`{0}` 等格式化参数、`[PAWN_nameDef]` 等方括号变量、`<color=...>`/`<li>` 等 XML 标签、RulePackDef `ruleName->text` 左侧与 `->`、转义符/换行；术语必须优先遵循 `glossary` 的 Locked/Approved 值；不得为普通词编造术语；只可追加新术语或新 sense。

## 2. 响应（模型必须返回的 JSON）

```json
{
  "batchId": "batch_002",
  "translations": [
    { "id": "u_9f2c1b4a7d8e0f13a5c6", "translation": "神经堆栈", "confidence": 0.98 }
  ],
  "glossaryAdditions": [
    {
      "sourceTerm": "Neural Stack",
      "targetTerm": "神经堆栈",
      "senseId": "neural_storage_system",
      "definition": "用于储存神经信息的科技系统",
      "domain": "Sci-Fi",
      "usageCondition": "指本 Mod 的神经存储建筑",
      "examples": ["Neural Stack"],
      "confidence": 0.95
    }
  ],
  "uncertainItems": [ { "id": "u_...", "reason": "原文有歧义" } ]
}
```

### 解析与校验（`RcleResponseParser`，任何失败都不会落盘为译文）

- 接受模型外围的 code fence / 前后说明文字；提取首个花括号对象；尝试去尾逗号、补全被截断的闭合符；仍失败 → `Parsed=false` + Error，进入批级重试。
- 顶层必须是对象；`batchId` 必须存在且与请求 `translationBatch.batchId` 完全一致（包括单条重试的 `batch_NNN_r1`）；不一致/缺失 → 整批拒绝（`batchIdMismatch`）。
- `translations` 必须是数组。**按 `id` 对应输入项**，不按数组位置：
  - 缺失 ID → 该 item `Accepted=false`，issue `missingFromResponse`；
  - 重复 ID → 该 ID 的所有结果均无效；
  - 额外/未知 ID → warning，忽略；
  - `translation` 必须是字符串，空/空白 → `emptyTranslation`；非字符串 → 无效；
  - `confidence` 数值 0..1（越界 clamp，缺失/null → 取 null）。
- 每条有效翻译用 `RcleTextValidator.Validate(source, translation, targetLanguageCode)`：
  - `{...}` 与 `[...]` token 的**多重集合**必须与原文一致（缺 → `bracketTokenMissing:…`；新增 → `bracketTokenUnexpected:…`）；
  - XML 标签多重集合一致（`xmlTagMissing/…Unexpected`）且标签必须正确嵌套（`xmlTagNotBalanced`）；去掉合法标签后仍有 `<` → `malformedXmlTag`；
  - 格式参数一致（`formatArgumentMissing/Unexpected`）；
  - RulePackDef `ruleName->` 前缀按出现次数保留（`rulePrefixMissing:…`）；
  - 控制字符拒绝（`controlCharacter`）；
  - 与原文完全相同且有 ≥3 个 ASCII 字母 → 仅标记 `looksUntranslated`（保留 Accepted=true，不误杀正常专名）；
  - 无效 → `Accepted=false` 并带 issues。
- `uncertainItems`：只对对应 item 标 `Uncertain=true` 并记录原因；不自动丢弃有效译文。
- `glossaryAdditions`：逐项清洗（空 SourceTerm/TargetTerm 跳过并 warning；confidence clamp；Examples/SourceEvidence 数组化）；合法性/冲突由 Glossary Engine 决定。
- 解析成功但部分 item 无效 → 仅对这些 item 进行单条重试（`_r1`，`RcleBatchRequest` 同结构只含该 item）；仍失败则写入批记录 `failures`（原因、尝试次数），**不写原文冒充译文**，也不阻塞本 Mod 其余批次；下一次运行会因“无有效记录”自动重试这些条目。

## 3. 批次、继承与一致性

- 每批携带当前 `glossary.version` 与相关 `terms`；同 Mod 批次**顺序**执行（`TranslationOrchestrator` await 每批完成）。
- 批完成顺序：发送 → 解析/校验/单条重试 → `RcleStore.AcceptAiTranslations`（人工/导入保护优先，返回 `protected:*` 拒绝）→ `GlossaryEngine.AppendAiAdditions`（新版本）→ 保存 `BatchRecord` → 下一批重新读取最新术语表规划。
- 首批结束（即使没有新术语）也调用 `GlossaryEngine.EnsureInitialVersion` 生成 `Glossary_v1.json`（空表），随后每有变化生成 v2、v3……
- 同 Mod 多批的顺序由 orchestrator 保证；不同 Mod 可由 `ModpackRunner` 以 `maxParallelMods` 并发，每 Mod 独立 profile、glossary 目录、units 与批次记录。

## 4. 多义词与冲突

- 术语唯一键 = `(ModPackageId, normalized sourceTerm, senseId)`；同一 sourceTerm 可有多 sense（如 `Order` 的 `religious_military_order`/`command_signal`/`social_order`/`sequence`）。
- `GlossaryEngine.AppendAiAdditions`：新 sense → 追加 `Candidate`；同 source+sense+同 target → `unchanged`；同 source+sense+不同 target → 生成 `GlossaryConflict`（`Status=Open`）并**保留旧值**；对 `Locked`/`Approved`/`Deprecated`/人工修改过的条目绝不改动。新增/冲突都会生成新版本与 `GlossaryChange` 审计。
- 人工操作（`AddHumanTerm/ApproveTerm/LockTerm/UnlockTerm/DeprecateTerm/EditTerm/ResolveConflict/ReplaceTargetsBySense`）均生成新版本、写审计；旧 `Glossary_vN.json` 永不改写。
- `ConsistencyChecker` 不修改任何译文，只输出 review 报告：`missingTerm`（锁定/已批准术语在译文中缺失）、`newTermRetroactive`（后出现术语影响历史译文，定向复核候选）、`mixedTargets`（同 source 的不同 sense 目标混用）、`candidateMismatch`（候选术语未采用）。

## 5. HTTP 传输（`RcleHttpTransport`）

- 支持两类端点（沿用现有供应商配置，键/模型/BaseUrl 不写入日志）：
  - **OpenAI-compatible**（OpenAI、DeepSeek、Grok、GLM、Alibaba、OpenRouter、Custom/LM Studio 等）：`POST {baseUrl}/chat/completions`，`Authorization: Bearer <key>`（key 非空时），body `{model, messages:[{role:"system",content:<中性系统提示>},{role:"user",content:<上述请求 JSON>}], max_tokens, stream:false}`；`RequestJsonObject=true` 时附加 `response_format:{"type":"json_object"}`（默认 false，避免不支持的端点报错）。
  - **Google Gemini**：`POST {baseUrl}/models/{model}:generateContent`，key 放 `x-goog-api-key` header（**不放入 URL**）；body `{systemInstruction:{parts:[{text:system}]}, contents:[{role:"user",parts:[{text:<请求 JSON>}]}], generationConfig:{maxOutputTokens, responseMimeType:"application/json"}}`。响应拼接 `candidates[0].content.parts` 中非 thought 的 text。
- 响应外层解析 `choices[0].message.content` 或 Gemini parts；解析 usage → `TokenUsage`（缺失则本地估算并标 `Estimated=true`）。
- HTTP 非 2xx：`Error="httpStatus <code>: <截断body>"`，408/429/5xx 标 Retryable；外层非 JSON/空文本标 Retryable；取消不抛给调用方；超时按 `TimeoutSeconds` CTS 处理。**Error/日志中会用 `Sanitize` 移除 API key。**
- 重试策略在 orchestrator：整批 transport 重试 `MaxTransportAttempts`（默认 2，仅 Retryable 或解析失败），再做条目级单条重试 `MaxItemRetries`（默认 1）。
- **DeepL** 不支持 system prompt/上下文协议：RCLE 结构化管线不使用它；当配置为 DeepL 或目标语言不是 RCLE 注册语言时自动回退旧数组管线（并在日志说明）。
- 旧 `AutoTranslatorAPI.TranslateBatchAsync` 仍保留给回退路径、连接测试、云上传重建等；其固定 Sci-Fi 语境已改为中性 RimWorld 规则（见 `docs/P0_SOURCE_AUDIT.md` §2.4）。

## 6. 请求示例与安全

- 不需要用户提供 Steam 账号密码；Workshop 元数据只用公开 `ISteamRemoteStorage/GetPublishedFileDetails/v1/`，任何失败自动回退本地 About/README/缓存。
- API Key 只来自现有 `ApiKeyConfig`（不写入源码/仓库/日志/请求体；`RcleTransportConfig.ApiKey` 只用于 Authorization / `x-goog-api-key` header）。
- 运行时 UI 请求：相同结构，`items` 来自捕获文本；已知来源（通过已扫描的 units 文本索引解析）→ 该 Mod profile + glossary；未知/歧义 → `rcle.neutral` 中性 profile + 空术语表；捕获文本不写回普通翻译记忆，只进入 `UI_Hardcoded_Cache.json`（原有缓存机制）。
