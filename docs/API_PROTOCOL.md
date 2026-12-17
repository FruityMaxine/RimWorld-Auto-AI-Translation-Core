# RCLE 结构化协议 `rcle.batch.v1`

每次翻译请求都把 **ModProfile + 术语表版本 + 批次信息 + 条目上下文** 作为 JSON 发到模型；不是只在本地生成。

## 请求（user 消息内容）

```json
{
  "protocolVersion": "rcle.batch.v1",
  "project": { "name": "RimWorld Modpack", "defaultTargetLanguage": "zh-CN" },
  "mod": {
    "packageId": "author.modname",
    "name": "Example Mod",
    "profile": {
      "genre": ["medieval"],
      "worldSetting": "A feudal realm of lords and knights.",
      "translationStyle": "…",
      "confidence": 0.78,
      "profileVersion": 3,
      "humanEditedFields": ["worldSetting"]
    }
  },
  "targetLanguage": { "code": "zh-CN", "folderName": "ChineseSimplified", "nativeName": "简体中文", "promptRules": "…" },
  "glossary": {
    "version": 2,
    "scope": "mod:author.modname",
    "terms": [
      { "sourceTerm": "Knight", "targetTerm": "骑士", "senseId": "knightly_noble",
        "definition": "受封骑士", "usageCondition": "…", "status": "Locked", "confidence": 0.99 }
    ]
  },
  "translationBatch": { "batchId": "batch_002", "batchIndex": 2, "totalBatches": 10, "isFinal": false },
  "items": [
    {
      "id": "u_9f2c1b4a7d8e0f13a5c6",
      "sourceText": "Neural Stack",
      "sourceKind": "Defs",
      "defType": "ThingDef", "defName": "NeuralStack",
      "field": "label", "fieldPath": "label",
      "sourceFile": "Defs/Buildings/Neural.xml",
      "surroundingContext": "ThingDef NeuralStack | label=Neural Stack | description=…",
      "neighbourFields": { "description": "An advanced neural storage system." },
      "parentDef": "BuildingBase",
      "termHints": [ { "sourceTerm": "Neural Stack", "senseId": "neural_storage_system", "targetTerm": "神经堆栈", "status": "Approved" } ]
    }
  ]
}
```

| 字段 | 要点 |
|---|---|
| `mod.profile` | 完整 `ModProfile`（题材、世界观、置信度、人工编辑字段等） |
| `glossary.version` | 本请求实际使用的术语表版本；首批从 0 或现有版本开始，之后逐批递增 |
| `glossary.scope` | 恒为 `mod:<packageId>`，不跨 Mod |
| `glossary.terms` | 直接命中的术语必带；锁定 / 已批准命中不被预算截断；只按 Definition 相关性补充；Deprecated 不发 |
| `items[].id` | 稳定定位 ID（`u_` + 定位哈希，不含源文）；回传必须使用它 |
| `sourceKind` | `Keyed` / `Defs`；运行时 / 工作台为 `Runtime` |
| 上下文字段 | 相邻字段、`ParentName` 继承摘要、源文件路径；Keyed 只有 key |

系统提示（`RclePromptBuilder`）为中性 RimWorld 规则：题材只来自 `mod.profile` / `glossary`；不含固定 Sci-Fi 假设；包含输出 schema 与保护规则。

## 响应

```json
{
  "batchId": "batch_002",
  "translations": [ { "id": "u_9f2c1b4a7d8e0f13a5c6", "translation": "神经堆栈", "confidence": 0.98 } ],
  "glossaryAdditions": [
    { "sourceTerm": "Neural Stack", "targetTerm": "神经堆栈", "senseId": "neural_storage_system",
      "definition": "…", "domain": "Sci-Fi", "usageCondition": "…", "examples": [], "confidence": 0.95 }
  ],
  "uncertainItems": [ { "id": "u_…", "reason": "原文有歧义" } ]
}
```

`RcleResponseParser` 规则：

- 接受 Markdown 围栏 / 前后说明文字；修复尾逗号与结构性截断；失败则 `Parsed=false` → 重试。
- `batchId` 必须与请求一致（含单条重试的 `batch_NNN_r1`）。
- **按 `id` 对齐**，不按位置：缺失 ID → `missingFromResponse`；重复 ID 全部无效；未知 ID 忽略并警告。
- `translations[].translation` 为非空字符串；confidence 0..1。
- 每条用 `RcleTextValidator` 校验：
  - `{...}` / `[...]` token 多重集合与原文一致（`bracketTokenMissing/Unexpected`）
  - XML 标签多重集合一致且嵌套正确；残留 `<` 拒绝
  - 格式参数一致；RulePack `ruleName->` 左前缀计数保留
  - 控制字符拒绝；与原文完全相同且 ≥3 ASCII 字母仅提示 `looksUntranslated`（不判失败）
- 无效条目 → `Accepted=false` + issues；`uncertainItems` 仅标记，不自动丢弃有效译文。
- `glossaryAdditions` 清洗后交给 Glossary Engine 决定追加 / 冲突。

## 批次与术语

- 同 Mod 批次顺序执行；每批：请求 → 解析 / 校验 → 单条重试 → `RcleStore.AcceptAiTranslations` → `GlossaryEngine.AppendAiAdditions` → 批次记录 → 下一批读取最新术语表。
- 首批后也确保生成 `Glossary_v1.json`；每次实际变化生成 v2、v3…
- 术语键 = `(packageId, normalized sourceTerm, senseId)`；新 sense 追加 Candidate；同 sense 不同 target → Open 冲突、旧值不变；Locked / Approved / Deprecated / 人工条目不被 AI 改。
- `ConsistencyChecker` 只读：`missingTerm`、`newTermRetroactive`、`mixedTargets`、`candidateMismatch`。

## HTTP 传输

`RcleHttpTransport` 对接三类端点（`RcleApiConfigBridge` 从现有 `ApiKeyConfig` 映射）：

| 类型 | 路径 | 关键请求字段 |
|---|---|---|
| OpenAI 兼容（OpenAI / Grok / OpenRouter / GLM / Alibaba / Custom） | `POST {BaseUrl}/chat/completions` | `messages[system,user]`、`max_tokens`、`stream=false`；可选 `response_format` |
| DeepSeek | `POST https://api.deepseek.com/chat/completions` | 同上 + `response_format: {"type":"json_object"}` + `thinking: {"type":"disabled"}` |
| Google Gemini | `POST {BaseUrl}/models/{model}:generateContent` | `systemInstruction`、`contents`、`generationConfig.responseMimeType`；key 走 `x-goog-api-key` |

- Bearer key 只放 Authorization（Gemini 用 header）；不写日志、不进请求 body。
- 非 2xx / 外层非 JSON / 空文本 / 超时按 Retryable 返回；`finish_reason=length` 文本仍尝试解析并标可重试。
- usage 读取实际值；缺失时本地估算并标 `estimated=true`。
- 重试：整批 `MaxTransportAttempts=2`，条目级 `MaxItemRetries=1`；失败写入 `BatchRecord.failures`。
- DeepL 无上下文通道；与未注册目标语言一样回退旧数组管线。

## DeepSeek 官方文档依据（2026-12 访问）

- <https://api-docs.deepseek.com/zh-cn/> — Base URL `https://api.deepseek.com`，模型 `deepseek-flash` / `deepseek-v4-pro`
- <https://api-docs.deepseek.com/zh-cn/quick_start/pricing/> — 1M 上下文；`deepseek-flash` 为 V4.1-Flash-1214
- <https://api-docs.deepseek.com/zh-cn/guides/json_mode/> — `response_format: {"type":"json_object"}`，提示中需含 JSON 说明
- <https://api-docs.deepseek.com/zh-cn/guides/thinking_mode/> — 默认开启思考；`thinking: {"type":"disabled"}` 关闭
- <https://api-docs.deepseek.com/zh-cn/api/create-chat-completion> — 参数范围（`max_tokens` 等）

实际测试见 [DEEPSEEK.md](DEEPSEEK.md) 与 [TEST_REPORT.md](TEST_REPORT.md)。
