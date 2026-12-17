# RCLE

**RimWorld Context-aware AI Localization Engine** — 先理解 Mod，再翻译 Mod。

[![License: GPL-3.0-only](https://img.shields.io/badge/license-GPL--3.0--only-blue.svg)](LICENSE)

- 目标游戏：**RimWorld 1.7**；首要目标语言：**简体中文**（可扩展）。
- 底座：[as5611198/RimWorld-Auto-AI-Translation-Core](https://github.com/as5611198/RimWorld-Auto-AI-Translation-Core)（GPL-3.0）
- Fork：<https://github.com/FruityMaxine/RimWorld-Auto-AI-Translation-Core> · 分支 `rcle/dev`
- 当前版本：`4.9.1-rcle`

## 能力

| 模块 | 说明 |
|---|---|
| ModProfile | 读取 About、README、依赖、Defs、可选 Steam 公开简介，生成每 Mod 独立的题材 / 科技 / 世界观档案与版本 |
| 专属术语库 | 多义词（`sourceTerm + senseId`）、Append-only `Glossary_v1…`、Candidate / Approved / Locked / Conflict / Deprecated、冲突不覆盖、人工可编辑 |
| 结构化请求 | `rcle.batch.v1`：Profile + 术语表版本 + 批次 + 条目 XML 上下文一起发送；按 ID 回传；严格校验占位符 / XML 标签 / `rule->` 语法 |
| 翻译管线 | 同 Mod 批次顺序并继承最新术语表；动态 token 分批；按源文 hash 增量复用；失败条目隔离记录；最终一致性检查 |
| 已有汉化复用 | 原生简体中文按 key 跳过；已安装的社区汉化补丁（名称 / 包名命中旧翻译补丁启发式）按 key 复用并优先于 AI；只补译缺失 / 无效项 |
| 未翻译筛选 | Mod 多选窗口新增「选择未翻译」：后台检测，只勾选状态为「未翻译」的 Mod；已翻译 / 可能过时 / 已过滤不选；旧「一键乱选」已移除 |
| 持久化 | `RCLE/` 下 JSONL WAL + snapshot 翻译记忆、units / batches / profile / glossary 版本、备份与回滚（等效 SQLite，无原生依赖） |
| 标准语言包 | Keyed + DefInjected XML，保留原文件命名与键规则，只写 `!Translation_AI_Pack`，先备份再原子写入 |
| 运行时与人工 | 保留 Harmony UI 拦截 / 安全过滤 / 缓存 / 后台队列；已知来源带 Mod 上下文，未知文本走中性上下文；工作台编辑写入人工保护 |
| UI | 设置页 **RCLE** 分页：Mod Context、Glossary、Batch Translation、Modpack |

## 快速开始

1. 安装 **Harmony**（Workshop `2009463077`）。
2. 将 [`rimworld-mods/AI_TranslationCore`](rimworld-mods/AI_TranslationCore) 复制到 `<RimWorld>/Mods/`，或解压[发布 zip](dist/RCLE-AI_TranslationCore-4.9.1-rw17.zip) 到 `Mods/`。
3. 在 Mod 设置中确认目标语言（**默认简体中文**，首次启动不会再被英文游戏界面自动改掉）、填写 API 配置。
4. 打开设置页 **RCLE** 分页确认「启用 RCLE 上下文感知翻译管线」，在主页面开始扫描 / 翻译。
5. 启用生成的 `!Translation_AI_Pack`：放在**原始内容 Mod 之后、人工 / 社区汉化补丁 Mod 之前**（见 [加载顺序](docs/USER_GUIDE.md#加载顺序重要)）。

说明：

- 旧 1.5 / 1.6 管线与 DLL 保留；**RCLE 仅用于 1.7 构建**。
- 目标语言非简体 / 繁體中文 / English，或供应商为 DeepL 时，自动回退旧管线。
- 关闭 RCLE 分页开关即可回退旧管线。

## DeepSeek

设置页选择 **DeepSeek**，模型填 `deepseek-flash` 或 `deepseek-v4-pro`（Base URL 默认 `https://api.deepseek.com`）。

RCLE 已按 DeepSeek 官方文档适配：

- `response_format: {"type":"json_object"}`（JSON Output）
- `thinking: {"type":"disabled"}`（翻译无需思维链，降低延迟与 token）
- `Authorization: Bearer <key>`；key 不进入 URL / 日志 / 翻译记忆
- 上下文窗口按 1M 计；`deepseek-flash` 与 `deepseek-v4-pro` 均支持

详见 [docs/DEEPSEEK.md](docs/DEEPSEEK.md)。

## 构建与测试

```powershell
.\scripts\build-rw17.ps1       # 需要 .NET 10 SDK
.\scripts\package-rw17.ps1 -SkipBuild
.\scripts\run-tests.ps1         # xUnit 395 项（当前全过）
```

默认 RimWorld 路径 `F:\SteamLibrary\steamapps\common\RimWorld`，可用 `-RimWorldDir`、`-HarmonyDir`、`-DotNet` 覆盖。

## 验证状态

| 验证 | 结果 |
|---|---|
| 自动化测试 | **395 / 395 通过**（含 10,000 条跨批次、隔离、性能与 DeepSeek 请求格式） |
| 真实 DeepSeek API | `deepseek-flash`：9 / 9 条接受，术语 v1 → v2，增量重跑 0 次请求 |
| RimWorld 1.7 实机 | 加载、Harmony 激活、UIInterceptor 启动、内存注入通过；自动更新触发真实翻译 9 / 9 条、导出并通过校验 |
| 社区汉化复用实机 | 发现 1 个汉化补丁 → 复用 4 条，仅对剩余 5 条调用 AI；导出 9 条全部有效 |
| Defs 过滤回归 | 用实机旧数据回归：8,936 个 Defs 单元中排除 5,796 个技术值（64.9%），保留 3,140 个显示类字段 + 300 个 Keyed |
| 版本目录回退 | 无 `LoadFolders.xml` 时按原版规则加载最近的 1.6 版本目录 + Common + 根目录；4 个原先 0 单位的 Mod 现在扫到 66 / 42 / 12 / 65 条文本（AutoSwap 确实没有可译文本） |
| 未验证 | 游戏内 RCLE 面板 / 新「选择未翻译」按钮点击、真实 API 的 UI 操作流程、旧 1.5 / 1.6 全量构建 |

> 社区汉化复用基于名称 / 包名关键词启发式（汉化、翻译、translation 等）；不命中关键词的补丁可能不被识别。只做 key 级复用，不修改补丁 Mod。

详见 [docs/TEST_REPORT.md](docs/TEST_REPORT.md)。

## 文档

| 文档 | 内容 |
|---|---|
| [P0 源码审计](docs/P0_SOURCE_AUDIT.md) | 原项目能力 / 缺口、1.7 运行环境、许可证 |
| [开发计划](docs/RCLE_DEVELOPMENT_PLAN.md) | P0–P6 进度与文件分布 |
| [API 协议](docs/API_PROTOCOL.md) | 请求 / 响应 schema、校验、批次与术语 |
| [DeepSeek 接入](docs/DEEPSEEK.md) | 官方文档依据、模型、真实测试结果 |
| [使用指南](docs/USER_GUIDE.md) | 安装设置、面板、术语、人工保护、FAQ |
| [安装与打包](docs/INSTALL_AND_PACKAGING.md) | 构建命令、目录、发布包 |
| [数据与备份](docs/DATA_MIGRATION_AND_BACKUP.md) | 数据布局、迁移、崩溃恢复 |
| [测试报告](docs/TEST_REPORT.md) | 真实测试数据、性能、实机证据、限制 |
| [许可证说明](docs/LICENSE_NOTES.md) | GPL 修改标注、第三方依赖 |
| [CHANGELOG](CHANGELOG.md) | 版本记录 |

## 许可

- 主项目：**GPL-3.0-only**，保留上游 `LICENSE`、作者与提交历史。
- 新增文件带 SPDX / 版权 / 修改日期标注；详见 [docs/LICENSE_NOTES.md](docs/LICENSE_NOTES.md)。
- 参考项目（Remis / RimLoc / RimBabel / Universal RimTranslator）仅作设计研究，未复制任何源码。
- 不修改创作者的 Mod 文件夹；生成译文位于独立的 `!Translation_AI_Pack`。
