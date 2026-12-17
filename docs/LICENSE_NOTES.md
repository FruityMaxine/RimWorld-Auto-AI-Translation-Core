# 许可证与版权说明（RCLE 修改）

## 1. 主项目许可

- 依据仓库根 `LICENSE`（标准 **GNU GPL v3** 文本，未含 "or later" 字样）以 **GPL-3.0-only** 处理。
- 原始项目：`as5611198/RimWorld-Auto-AI-Translation-Core`（历史上游作者/贡献者见 Git 历史与 About：`anln9487` 等）。Fork 保留全部上游提交历史、`LICENSE`、原作者署名（`About/About.xml` 作者写为 `anln9487; RCLE contributors`），未移除任何版权声明。
- GPLv3 §5(a)：修改的文件已显著标明修改；新增文件统一带文件头：

```csharp
// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.
```

- 修改日期：2026-12-17。修改文件清单（与原项目对照）见 `git diff --stat 2f0ede5..rcle/dev`，主要是：
  - `Core/AutoTranslatorSettings.cs`：新增 RCLE 设置字段（不破坏旧字段）；
  - `Core/AutoTranslatorMod.cs`：新增 RCLE 设置分页；
  - `Scanning/AutoTranslatorScanner.ScanOrchestration.cs`：`RcleEnabled` 时三个扫描入口分流到 RCLE 管线；
  - `AI/AutoTranslatorAPI.PromptRules.cs`、`AI/Translator.cs`：删除固定 Sci-Fi/Survival/Hardcore 全局语境，改中性 RimWorld 规则（原项目要求的中性化修改）；
  - `UI/Interception/UIInterceptor.Queue.cs`：运行时新文本优先走 RCLE 上下文桥，失败回退旧请求；
  - `UI/Workbench/TranslationWorkbenchTab.EditingRenderer.cs`：逐条 AI 重译优先 RCLE 上下文，失败回退旧请求；
  - `UI/Workbench/TranslationWorkbenchTab.Persistence.cs`：工作台保存后镜像人工修改到 RCLE 记忆；
  - `rimworld-mods/AI_TranslationCore/About/About.xml`、`LoadFolders.xml`：新增 1.7 支持与 Harmony 依赖声明，保留 1.5/1.6。
  全部 RCLE 新增源码位于 `src/RimWorld-Auto-AI-Translation_Core/RCLE/`、`src/RimWorld-Auto-AI-Translation_Core/UI/RCLE/`；测试位于 `tests/RCLE.Tests/`。

- 对应源码（GPL 合规）：GitHub Fork `https://github.com/FruityMaxine/RimWorld-Auto-AI-Translation-Core`，开发分支 `rcle/dev`；发布 zip 不含源码，源码随仓库提供。上游 remote `origin` 保留指向 `as5611198/RimWorld-Auto-AI-Translation-Core`，未向原作者仓库提交任何内容。

## 2. 第三方依赖

| 组件 | 版本 | 许可 | 使用方式 |
|---|---|---|---|
| Harmony（`0Harmony.dll`） | 1.7：Harmony Mod 3.0.5.0（程序集 3.0.0.0）；1.5 旧包内 2.4.2 保留 | MIT（Andreas Pardeike；仓库内 `Harmony` mod 自带 LICENSE 未复制到本仓库） | 用户从创意工坊安装 Harmony Mod；本仓库不把 1.7 的 `0Harmony.dll` 复制进包。1.5 旧包内原有 `0Harmony.dll` 保持原样不动 |
| Newtonsoft.Json | 13.0.4（NuGet；安装包内使用 net6.0 构建） | MIT（James Newton-King） | 随 1.5/1.6/1.7 包分发（1.7 新复制）。许可证文本见 NuGet 包内；分发时保留其 MIT 许可声明（NuGet 包内 LICENSE.md） |
| .NET / RimWorld 程序集 | 游戏自带 | 不随本仓库再分发 | 仅编译时引用，`Private=false` |

`Newtonsoft.Json.dll` 的版权/许可请随发布 zip 保留（可从 NuGet 包复制 `LICENSE.md` 到 `1.7/Assemblies/Newtonsoft.Json.LICENSE.md`，如发布流程需要）。本仓库不打包游戏本体 DLL。

## 3. 参考项目（只做许可证与设计研究，未复制任何代码）

| 项目 | 许可证核查结论 | 使用方式 |
|---|---|---|
| Remis（`Drlinglong/Remis`） | 代码 AGPL-3.0；数据/文档 CC BY-NC-SA 4.0 | 仅借鉴“上下文工程/术语管理/翻译记忆”的功能思路；未复制代码或数据。AGPL 网络条款与 GPLv3-only 混用有额外义务，因此不引入其代码 |
| RimLoc（`0-danielviktorovich-0/RimLoc`） | GPL-3.0 | 仅参考 Mod 解析/文本管理思路；未复制代码 |
| RimBabel（`vbardales/Rimworld-RimBabel`） | MIT | 仅参考增量翻译/汉化包/人工修正保护思路；未复制代码 |
| Universal RimTranslator | 未找到官方源码仓库与许可证 | 按闭源处理；未复制代码或资源；仅从公开能力描述理解“运行时文本捕获”方向 |

结论：本仓库 RCLE 代码全部新写；未复制上述参考项目的源码、资源或数据，因此没有引入额外许可证文件义务。

## 4. 被翻译 Mod 的文本

- RCLE 的 GPL 许可覆盖的是 RCLE 引擎源码，不改变被翻译 Mod 原文/素材/译文的版权归属。生成的译文属于用户本地产物，是否再分发由用户与原作者许可决定。
- RCLE 不修改创意工坊 Mod 目录；只写入本地 `!Translation_AI_Pack`。原项目的云端上传/导出 EULA 模块保留原有行为与声明，不因 RCLE 而取消。
- 自动化测试使用仓库内合成的假数据（虚构 Mod 文本），不包含任何真实 Mod 内容。
