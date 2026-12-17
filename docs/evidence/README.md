# 真实验证证据

| 文件 | 来源 |
|---|---|
| [`deepseek-real-api-report.json`](deepseek-real-api-report.json) | 真实 `deepseek-flash` 调用 RCLE Core 的完整报告：4 批、9 译、术语、用量、导出校验 |
| [`deepseek-ingame/batch_001.json`](deepseek-ingame/batch_001.json) | RimWorld 1.7 实机（自动更新触发）的批次记录与真实 usage |
| [`deepseek-ingame/run_summary.json`](deepseek-ingame/run_summary.json) | 实机运行摘要 |
| [`deepseek-ingame/Glossary_v1.json`](deepseek-ingame/Glossary_v1.json) | 实机生成的术语表 |
| [`deepseek-ingame/AshenAbbey.zh-CN.xml`](deepseek-ingame/AshenAbbey.zh-CN.xml) | 实机生成的 Keyed 语言文件 |
| [`deepseek-ingame/ThingDef.zh-CN.xml`](deepseek-ingame/ThingDef.zh-CN.xml) | 实机生成的 DefInjected 语言文件 |
| [`community-ingame/batch_001.json`](community-ingame/batch_001.json) | 加入社区汉化补丁后的实机批次：仅 5 条、usage 4,458 tokens |
| [`community-ingame/run_summary.json`](community-ingame/run_summary.json) | 实机复用 4 条 + AI 5 条，导出 9 条 |
| [`community-ingame/AshenAbbey.zh-CN.xml`](community-ingame/AshenAbbey.zh-CN.xml) · [`ThingDef.zh-CN.xml`](community-ingame/ThingDef.zh-CN.xml) | 4 条社区译文保留、5 条 AI 补齐 |
| [`community-ingame/consistency.json`](community-ingame/consistency.json) | 唯一复核提示：社区用词「修会」vs AI 术语「教团」（不覆盖） |
| [`defs-filter-regression.md`](defs-filter-regression.md) | 实机 Defs 过度提取回归：9,236 单元 → 排除 5,796 个技术字段（64.9%） |
| [`version-fallback-regression.md`](version-fallback-regression.md) | 无 `LoadFolders.xml` 的 1.6 目录回退回归：4 个原先 0 单位的 Mod 恢复 66 / 42 / 12 / 65 条 |

## 实机日志摘要

隔离存档：Core + `brrainz.harmony` + `auto.aitranslation.core` + 测试夹具 `rcle.real.gamefixture`；
启动参数 `-quicktest -savedatafolder=...`；触发方式为 `AutoTranslateOnUpdate`（启动 10 秒后自动扫描新 Mod）。

```text
[11:07:18] [System] Detected updates for 1 mods. Launching background translation line per preferences!
[11:07:18] [RCLE] RCLE multi scan started: 1 mods (structured context pipeline)
[11:07:18] [RCLE] units: 9 (keyed=3, defs=6, nativeTargetSkipped=0)
[11:07:18] [RCLE] budget: context=1000000 maxOut=8192 provider=DeepSeek
[11:07:19] [RCLE] batch batch_001 start: items=9 glossary=v0 estInput=5193 estOutput=461
[11:07:21] [RCLE] batch batch_001 done: accepted=9 failed=0 glossaryAfter=v1
[11:07:21] [RCLE] export: files=3 entries=9
[11:07:21] [RCLE] RCLE mod done: ... translated=9 reused=0 failed=0 glossary=v1 conflicts=0
[11:07:21] [RCLE] RCLE multi scan finished: mods=1 failedMods=0 failedItems=0
```

- 真实 usage（batch_001）：prompt 4,417 + completion 648 = 5,065，`estimated=false`。
- 首次 smoke 的加载日志（`Dynamic UI interceptor activated!`、`Keyed memory prewarm: Injected 3 Keyed & 0 Defs`）与实机运行日志在 `F:\RimMods\test_results\`（仓库外）。
- 记录中**不含 API Key**；Key 所在的临时 `smoke_save` 已删除。

## 社区汉化复用日志

另加激活的汉化补丁 Mod（名称含「汉化」，2 条 Keyed + 2 条 DefInjected 中文）：

```text
[11:18:31] [RCLE] community translation index: 1 patch mod(s), keyed=2, defInjected=2, files=2
[11:18:31] [RCLE] community translation reuse: imported=4
[11:18:31] [RCLE] budget: context=1000000 maxOut=8192 pending=5 provider=DeepSeek
[11:18:31] [RCLE] batch batch_001 start: items=5 glossary=v0 estInput=4775 estOutput=286
[11:18:33] [RCLE] batch batch_001 done: accepted=5 failed=0 glossaryAfter=v1
[11:18:33] [RCLE] export: files=3 entries=9
[11:18:33] [RCLE] RCLE mod done: ... translated=5 reused=4 failed=0 glossary=v1 conflicts=0
```

- 4 条社区译文保留（生成 XML 中可见「【社区汉化】」标记）；AI 只翻了剩余 5 条。
- 唯一次要复核：AI 术语提案 `the Order→教团` 与社区用词「修会」不一致，`consistency.json` 报 1 条 review，不自动覆盖。

