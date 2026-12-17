# 测试报告

- 日期：2026-12-17
- 代码：`rcle/dev`；RimWorld `1.7.5041 rev1065`（Waylith .NET 10）；Harmony 3.0.5.0
- 环境：Windows · .NET SDK 10.0.405
- 原始输出：`F:\RimMods\test_results\`（仓库外）

## 自动化测试

```powershell
dotnet test tests\RCLE.Tests\RCLE.Tests.csproj -c Release
```

| 项 | 结果 |
|---|---|
| 用例 | **395** |
| 通过 / 失败 / 跳过 | **395 / 0 / 0** |
| 总时间 | **约 46 秒**（含性能测试） |
| TRX | `RCLE.Tests.trx`（计数与耗时取自该文件） |

| 子系统 | 用例 | 重点 |
|---|---:|---|
| Context | 79 | LoadFolders / About / README / DLL 标识、Profile 版本与人工字段、Steam 容错、Defs 上下文与继承、ModUnitScanner |
| Glossary | 47 | 8 词 16 义、Order 四义、多 Mod 隔离、append-only、冲突不覆盖、人工操作、selector、一致性检查 |
| Protocol | 57 | Prompt 中性、请求全字段、41 项响应解析：乱序 ID、缺 / 重 / 多余、保护标记、Markdown / 截断修复 |
| Transport | 46 | 假 `HttpMessageHandler` 捕获真实 HTTP body（OpenAI / Gemini / **DeepSeek**）、usage、重试、key 脱敏 |
| Export | 19 | Keyed / DefInjected XML、键映射、合并 / 备份、原 Mod 不变、Validator |
| Runtime | 121 | 安全分类（98 组数据行）、来源解析、缓存 / 队列 / 数字模板 / 持久化 / 并发 |
| Pipeline | 6 | 三批继承、失败隔离与续跑、解析失败重试、增量 / 人工保护、10,000 条、Mod 隔离与受控并行 |
| 基础 / 规划 / 存储 | 14 | BatchPlanner（4）、StoreRecovery（5）、Foundation（4）、Performance（1） |
| DeepSeek | 3 | JSON Output + 非思考 body、DeepSeek usage 解析、官方 Base URL / 模型 |
| 社区汉化复用 | 3 | 外部 Keyed / DefInjected / 通配索引；覆盖 AI、保护人工、跳过无效译文 |

### 关键场景

- **10,000 条 Mod**：`MaxItemsPerBatch=40` → 250 个请求，更新 40 条 / 批；glossary 版本 `v3 → v4 → v5 → v6`；10,000 / 10,000 接受；`Knight→爵士` 冲突提案不覆盖锁定 `骑士`；最终一致性检查发现 1 条 `missingTerm`；二跑 0 新请求（复用 10,000 条，**61 ms**）。本次耗时 7.83 s；早前运行约 9.6 s。
- **社区汉化复用**：`CommunityTranslationTests` 验证 Keyed / DefInjected / 通配文件按 key 导入；已有 AI 译文被社区译文替换，人工译文保留，缺 `{0}` 或未译的英文值被跳过；实机见下文。
- **Mod 隔离**：两个 Mod 同词不同译；跨 Mod 最大并行 2、单 Mod 最大并行 1；请求内 glossary 不含另一 Mod 术语。
- **多义词**：`Stack` 三义、`Order` 四义；`Court` / `Charge` / `Lord` / `Faith` / `Power` / `Core` 各多义并存；同 sense 冲突不覆盖。
- **失败**：坏译文（缺 `{0}`）主批 2 条中 1 条接受、1 条进入 `_r1` 单条重试；仍失败 → 记 `bracketTokenMissing`，不落库；再次运行仅重发失败条目。
- **结构 / 安全**：Keyed + DefInjected 标准路径；`{0}` / `[PAWN_nameDef]` / `<color>` 保护；原 Mod 文件清单与 mtime 不变；覆盖前备份；坏旧文件 fail-closed；WAL 半行崩溃恢复；compact / restore 往返。

## Defs 过滤修复（基于实机数据的回归）

实机 486 Mod 运行中发现 Defs 过度提取：`qualityGenerator`、`thingDefs`、`styleTags`、`showBaseGraphic` 等技术字段被送 AI，写入 DefInjected。已取消该轮，修复如下：

- `DefXmlContextExtractor.IsAllowedDefTextField`：显示类 token（label / description / text / message / tooltip / string / letter / ...）直接接受；技术类 token（qualityGenerator / thingDefs / styleTags / height / depth / capacities / groups / context / sustainLoop / stackBehaviour / altitudeLayer / ...）直接跳过；布尔值、`*Key`、`customResourceString` 跳过；未知自定义字段只在值含空白（短语 / 句子）时接受。
- 用上一轮实机 `RCLE\mods\*\units.json` 的 **9,236 个单元**做静态回归：8,936 个 Defs 中排除 **5,796** 个（64.9%），保留 **3,140** 个；300 个 Keyed 不变；总计保留 **3,440** 个（37.2%）。
- 典型排除字段：`styleTags`(644)、`thingDefs`(642)、`depth`(408)、`capacities`(389)、`height`(244)、`styleGender`(175)、`groups`(163)、`qualityGenerator`(158)、`thingSetMakerTagsToAllow`(116)、`context`(104)、`sustainLoop`(90)、`stackBehaviour`(86)、`altitudeLayer`(81) 等。
- 新增 `ExtractFile_TechnicalDefFields_AreExcluded_DisplayFieldsStay`。清理旧轮后，6 选 Mod 实机验证：`mosi.stubblyfacialhair` 生成 18 条，全部是 `BeardDef.label`，未再出现 `styleTags` / `styleGender` 等技术字段。**393 / 393** 通过（当次）。

## 版本目录回退修复（六选 Mod 实机发现的第二处漏扫）

清理旧数据后，用户多选 6 个「未翻译」Mod 实机测试：`mosi.stubblyfacialhair` 正常翻译 18 条，其余 5 个都显示 `units: 0`。排查发现：

- 这些旧 Mod 没有 `LoadFolders.xml`，内容在 `1.6/Defs` 或 `1.6/Languages`；`ModLayoutResolver` 只加载根目录。
- 原版 `ModContentPack.InitLoadFolders` 在无 LoadFolders 时自动加载：`<当前版本>`（存在则用）否则最近的 `<= 当前版本` 目录 → `Common` → 根目录。
- 修复：`ModLayoutResolver.Resolve` 按原版规则回退（exact version 目录 → 最高 `<= target` 版本目录 → Common → root）；`ModLayoutResolver` 新增 2 项测试。
- 修复后静态检查：`AP.huntingmeme` 66、`anomalyremixgraypall.1trickpwnyta` 42、`gege.customxenotypeexportertoolreupload` 12、Halo 激活的 1.6 副本 65、`mosi.stubblyfacialhair` 18；`autoswap.reactor` 只有 HediffGiverSet 引用，确实 0 条可译文本。Halo 的 1.7 副本为 0（是否激活取决于游戏选中的重复包副本）。
- 全量 **395 / 395** 通过，1.7 构建 0 error。**该版本尚未在游戏内重跑**（当时游戏仍开着，安装需退出游戏后进行）。

## 性能（最终一次 TRX 输出）

合成 Mod：每个 6 个文件 → 8 单元（Keyed 4 + Defs 4）。生成 1500 个夹具耗时 8.9 s（不计入下表）。

| Mod 数 | 单元 | metadata+profile | 扫描 | 写 units+meta | 统计 | 10k 查询 | 托管堆增量 |
|---:|---:|---:|---:|---:|---:|---:|---:|
| 100 | 800 | 379 ms | 144 ms | 332 ms | 55 ms | 24 ms | 2.0 MB |
| 500 | 4,000 | 1,507 ms | 610 ms | 1,577 ms | 257 ms | 14 ms | 10.1 MB |
| 1500 | 12,000 | 5,162 ms | 1,814 ms | 6,122 ms | 777 ms | 15 ms | 19.0 MB |

- 这是合成最小 Mod 的规模基准，不代表真实大型 Mod 的全量开销；未对 2073 个真实 Workshop Mod 做全量扫描（实测数据随运行波动，表为最终一次）。
- 10,000 条管线：250 请求 / 7.83 s；增量二跑 61 ms / 0 请求。

## 真实 DeepSeek API

依据 [DeepSeek 官方文档](https://api-docs.deepseek.com/zh-cn/)（模型 `deepseek-flash`、`deepseek-v4-pro`）适配并实测；Key 未写入源码 / 日志 / 证据。

| 测试 | 结果 |
|---|---|
| `GET /models` | 返回 `deepseek-flash`、`deepseek-v4-pro`；Key 有效 |
| Core 管线（9 条，4 批） | 9 / 9 accepted；glossary v1 → v2（4 条 Candidate）；usage **15,189 tokens**（prompt 14,418 + completion 771，非估算）；一致性 0 issue；Validator 通过；二跑 0 请求 / 17 ms |
| 真实 RimWorld 1.7 进程（自动更新触发，1 批） | 9 / 9 accepted；glossary v1（5 条）；usage **5,065 tokens**（4,417 + 648）；导出 9 条 / 2 个 XML；内存注入成功；一致性 0 issue |
| 真实 1.7 + 社区汉化补丁 | 发现 1 个汉化补丁（keyed=2、defInjected=2）→ **复用 4 条**；仅对剩余 5 条调 DeepSeek（usage **4,458** = 3,947 + 511）；导出 9 条中 4 条保留【社区汉化】译文 |
| 翻译示例 | `Only a knight of the Order may enter the crypt.` → `只有教团的骑士才能进入墓穴。` |
| 请求特征 | `response_format: {"type":"json_object"}`；`thinking: {"type":"disabled"}`；Bearer；1M 上下文预算 |

真实输出可能跨运行用词不同（如 `Order` → 「教团 / 修会」）；同次运行内由术语表保持一致。

## RimWorld 1.7 实机

### 加载 smoke

隔离存档 + `-quicktest -savedatafolder=...` 启动；日志确认：

- Harmony `3.0.5.0` 加载。
- `[AutoTranslationCore] Dynamic UI interceptor activated!`（`UIInterceptor..cctor`，Harmony 3 下补丁 / 后台 worker 启动）。
- `PlayDataLoader.Loaded fallback detected; queuing startup memory drop.`
- `Keyed memory prewarm: Injected 3 Keyed & 0 Defs without restart.`

### 真实翻译（自动更新路径）

- 隔离 `ModsConfig.xml`：Core + Harmony + ATC + 测试夹具 `rcle.real.gamefixture`；通过 ModSettings 填 DeepSeek 配置（非 UI 点击）。
- UIInterceptor 的 `AutoTranslateOnUpdate` 在启动 10 秒后触发：`Detected updates for 1 mods` → `RCLE multi scan started` → `units: 9` → `budget: context=1000000 maxOut=8192 provider=DeepSeek` → batch accepted 9 → export → `Injected 6 system lines and 6 item definitions`。
- 生成 `Keyed/rcle_real_gamefixture_AshenAbbey.xml`、`DefInjected/ThingDef/rcle_real_gamefixture_AutoTranslated.xml`；`run_summary.json`：itemsTranslated=9、failed=0、consistencyIssues=0。
- 首轮夹具缺少 `<thingClass>` 触发原版 quicktest `ReadingPolicyDatabase` NRE；补 `thingClass=Thing` 后重跑干净通过（非 RCLE 缺陷）。
- **社区汉化复用（实机）**：另加一个激活的汉化补丁 Mod（名称含「汉化」，提供 2 条 Keyed + 2 条 DefInjected 中文）。日志：`community translation index: 1 patch mod(s), keyed=2, defInjected=2, files=2` → `community translation reuse: imported=4` → `pending=5` → 仅 5 条进入 DeepSeek → `export: files=3 entries=9`。生成 XML 中 4 条保留【社区汉化】译文，AI 仅补其余 5 条；`run_summary` itemsTranslated=5、itemsReused=4；一致性 1 条 `newTermRetroactive` 复核提示（AI 术语「the Order→教团」与社区用词「修会」不同，不覆盖）。
- 测试后已删除临时夹具、测试语言包、含 Key 的 `smoke_save`；用户原 `ModsConfig.xml` 未改动。`AI_TranslationCore` 保留在游戏 `Mods/`，未在原配置启用。

## 构建 / 兼容

| 验证 | 结果 |
|---|---|
| RW17 Release 构建 | 0 error / 2 警告（原代码 `ServicePointManager`） |
| 全源码 C# 7.3 编译 | 0 error |
| `RCLE.Core` net48 + C# 7.3 临时工程 | 0 error |
| .NET 10 程序集加载 | 626 类型；14 个关键类型 OK；`RcleFeature.GetTargetSpec / GetDataRoot` 可调用 |
| 安装包 | `1.7/Assemblies` 含 DLL + Newtonsoft 13.0.4 + LICENSE；`LoadFolders` v1.7；About 1.7 / Harmony 依赖 |
| 最终 DLL | `1,039,872` 字节；SHA-256 `0C7F73CAA0F37BF541443ADE28E9FA9573DB794523EC321F311CF5C4ED50F32A` |
| 最终 zip | `RCLE-AI_TranslationCore-4.9.1-rw17.zip`（`4,039,136` 字节）；SHA-256 `219B53D6D68AA100E8EFABC5683822F0FDAF68D1695A78E4AD5F7FA08D8DE201` |

## 未验证 / 限制

- 未通过游戏内 UI 点击 RCLE 面板；CUA 获取游戏窗口的审批请求超时（`APP_ACCESS_TIMED_OUT`）。真实翻译由自动更新路径触发（同样的 RCLE 管线与配置，但未验证设置页渲染与按钮）。
- 用户已在多选窗口中实际使用「选择未翻译」并启动翻译（说明按钮可用）；RCLE 面板的其余按钮/默认语言新档仍未验证。
- 旧一轮 41 个 Mod 的产物已备份到 `F:\RimMods\test_results\cleanup-backup-20261217-1236` 并从语言包/指纹中清理。清理后六选实机：1 个成功（18 条 `label`，Defs 过滤生效）、5 个 0 单位；其中 4 个由版本目录回退修复，修复版本等待重跑验证。
- 未用真实 Key 测试 OpenAI / Gemini / DeepL；DeepSeek 已真实测试；其他供应商由假 handler 测试。
- 未让游戏读取生成的 `!Translation_AI_Pack` 并渲染中文（已生成 XML、Validator 通过、内存注入日志成功；未截图验证）。
- 未重建旧 1.5 / 1.6 工程；未对真实 2073 个 Mod 做全量扫描。
- UI 帧耗时 / 实机队列性能未测量；分类器与队列为逻辑测试 + 模拟阻塞。
- 首次加载时旧后台模型列表自动拉取出现一次超时警告（`Fetch Models dispatch timed out ... [DeepSeek]`），不影响 RCLE；无真实 Key 暴露。
