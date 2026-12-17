# DeepSeek 接入

依据 DeepSeek 官方文档（2026-12 访问）实现并实测。

## 官方文档

| 文档 | 要点 |
|---|---|
| [首次调用 API](https://api-docs.deepseek.com/zh-cn/) | Base URL `https://api.deepseek.com`；模型 `deepseek-flash`、`deepseek-v4-pro` |
| [模型 & 价格](https://api-docs.deepseek.com/zh-cn/quick_start/pricing/) | 两个模型均为 **1M 上下文**；`deepseek-flash` = V4.1-Flash-1214；最大输出 384K |
| [JSON Output](https://api-docs.deepseek.com/zh-cn/guides/json_mode/) | 设 `response_format: {"type":"json_object"}`；提示中必须要求 JSON 并给样例 |
| [思考模式](https://api-docs.deepseek.com/zh-cn/guides/thinking_mode/) | 默认开启思考；`thinking: {"type":"disabled"}` 关闭；思考模式不支持 temperature 等 |
| [Chat Completions](https://api-docs.deepseek.com/zh-cn/api/create-chat-completion) | `messages`、`max_tokens`、`response_format` 等参数 |

## 在 RCLE 中配置

- 设置页 → 旧设置页：API 配置 Provider 选择 **DeepSeek**，填入 Key；拉取模型后选择。
- 模型填 `deepseek-flash`（推荐：快、便宜）或 `deepseek-v4-pro`。
- Base URL 默认 `https://api.deepseek.com`；如需自定义地址，注意不要包含 `/chat/completions` 或 `/models` 后缀。
- 目标语言选简体中文；RCLE 分页保持「启用 RCLE 上下文感知翻译管线」。

## 代码适配

| 位置 | 内容 |
|---|---|
| `Core/Pipeline/TransportContracts.cs` | `RcleProviderKind.DeepSeek` |
| `Core/AI/RcleHttpTransport.cs` | DeepSeek 请求附加 `thinking: {"type":"disabled"}`；JSON Output；usage 读取 |
| `RCLE/Integration/RcleApiConfigBridge.cs` | DeepSeek → `DeepSeek` kind；`RequestJsonObject=true`；上下文窗口按 1,000,000 估算；`GetFirstReadyConfig` 仍保持原逻辑 |
| `AI/Translator.cs` | Provider BaseUrl 改为 `https://api.deepseek.com`；旧数组回退请求也关闭思考 |

与 JSON Output 的约定：RCLE 的 system prompt 明确要求「输出 JSON」并含 schema；user 内容也是 JSON。若 API 返回空 `content`（JSON 模式可能返回空白），传输层返回 `emptyAssistantText` 并可重试。

## 真实测试结果

日期：2026-12-17；模型：`deepseek-flash`；未使用假 transport。

### 1) Core 管线（合成中世纪 Mod「Ashen Abbey」，9 条文本）

- `GET /models` 返回 `deepseek-flash`、`deepseek-v4-pro`；Key 有效。
- Profile：genre `[medieval, horror]`，confidence 0.65；扫描 9 单元（Keyed 3 + Defs 6）。
- 4 个批次（按 Def 分组：3 / 2 / 2 / 2），1 次尝试全部成功：**9 / 9 accepted，0 failed**。
- Glossary：v1 → v2，共 4 条 Candidate（`Order → 教团`、`Abbot → 院长`、`Ashen Abbey → 灰烬修道院`、`reliquary → 圣物匣`）。
- 实际用量：prompt 14,418 + completion 771 = **15,189 tokens**（`estimated=false`）。
- 一致性检查：0 issue；导出 9 条到 2 个语言 XML，Validator 通过。
- 第二次运行：9 条复用，**0 次新请求**，17 ms。

### 2) 真实 RimWorld 1.7 进程（同一夹具）

通过隔离存档 + `AutoTranslateOnUpdate` 触发（未点击 UI）自动扫描：

- 日志：`Detected updates for 1 mods` → `RCLE multi scan started` → 9 units → `budget: context=1000000 maxOut=8192 provider=DeepSeek` → 1 batch 9 accepted → export 9 → 内存注入。
- 用量：prompt 4,417 + completion 648 = **5,065 tokens**（`estimated=false`）。
- Glossary v1（5 条）：`Ashen Abbey→灰烬修道院`、`Order→修会`、`Abbot→修道院长`、`reliquary→圣物匣`、`Knight→骑士`。
- 生成文件：`Keyed/rcle_real_gamefixture_AshenAbbey.xml` 与 `DefInjected/ThingDef/rcle_real_gamefixture_AutoTranslated.xml`；`run_summary` itemsTranslated=9、failed=0、consistencyIssues=0。
- 示例译文：`Only a knight of the Order may enter the crypt.` → `只有教团的骑士才能进入墓穴。`

### 3) 社区汉化补丁复用（同一夹具 + 独立补丁 Mod）

- 另加激活的社区补丁（名称含「汉化」，2 条 Keyed + 2 条 DefInjected 中文）。
- 实机日志：`community translation index: 1 patch mod(s), keyed=2, defInjected=2, files=2` → `community translation reuse: imported=4` → `pending=5`。
- 只对剩余 5 条调用 DeepSeek：prompt 3,947 + completion 511 = **4,458 tokens**；最终导出 9 条，其中 4 条保留【社区汉化】译文。
- 一致性检查 1 条 `newTermRetroactive` 复核提示（社区「修会」vs AI 术语「教团」），不覆盖社区译文。

> 独立运行的模型用词可能不同（如 `Order` 一次译「教团」、一次译「修会」）；同一 Mod 内由术语表保持一致。这是真实 LLM 输出，未后期替换。

测试报告与原始输出：`docs/TEST_REPORT.md`、`F:\RimMods\test_results\deepseek-*`（仓库外）。

## 安全

- API Key 只存在于用户设置（`ModSettings`）或本轮环境变量；不写入源码、日志、Git、翻译记忆或证据报告。
- 测试后已删除包含 Key 的临时 `smoke_save`；证据目录扫描确认无 Key。
- 如 Key 曾经贴到聊天/日志，建议在 [DeepSeek 平台](https://platform.deepseek.com/api_keys) 轮换。
