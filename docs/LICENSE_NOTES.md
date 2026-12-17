# 许可证说明

## 主项目

- 根 `LICENSE` 为 **GPL-3.0** 标准文本（未写 "or later"），按 **GPL-3.0-only** 处理。
- 上游：`as5611198/RimWorld-Auto-AI-Translation-Core`（作者署名见 About / Git 历史）。Fork 保留全部提交历史、`LICENSE` 与原作者信息。
- GPLv3 §5(a)：修改文件已显著标注。新增源码文件头：

  ```csharp
  // SPDX-License-Identifier: GPL-3.0-only
  // Copyright (C) 2026 RCLE contributors
  // Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.
  ```

- 修改日期：2026-12-17。对照：`git diff 2f0ede5..rcle/dev`。

### 修改的原项目文件

| 文件 | 修改 |
|---|---|
| `Core/AutoTranslatorSettings.cs` | 新增 RCLE 设置字段 |
| `Core/AutoTranslatorMod.cs` | 新增 RCLE 设置页 |
| `Scanning/AutoTranslatorScanner.ScanOrchestration.cs` | 启用时分流到 RCLE |
| `AI/AutoTranslatorAPI.PromptRules.cs`、`AI/Translator.cs` | 去掉固定 Sci-Fi 语境；DeepSeek Base URL / 非思考模式 |
| `UI/Interception/UIInterceptor.Queue.cs` | 运行时优先走 RCLE 上下文，失败回退 |
| `UI/Workbench/TranslationWorkbenchTab.*` | 逐条重译走上下文；保存镜像人工修改 |
| `rimworld-mods/.../About.xml`、`LoadFolders.xml` | 增加 1.7 与 Harmony 依赖 |
| 两个旧 `.csproj` | 加 `System.Net.Http` 引用与 C# 7.3 |

新增源码：`src/.../RCLE/`、`src/.../UI/RCLE/`、`tests/RCLE.Tests/`；文档与脚本见仓库根。

对应源码：Fork <https://github.com/FruityMaxine/RimWorld-Auto-AI-Translation-Core> 分支 `rcle/dev`。上游 remote 仅保留为 `origin`，未提交到上游。

## 第三方

| 组件 | 版本 | 许可 | 分发 |
|---|---|---|---|
| Harmony (`0Harmony.dll`) | 1.7：3.0.5.0（程序集 3.0.0.0） | MIT（Andreas Pardeike） | 用户从创意工坊安装；1.7 包不复制。1.5 旧包原文件保留 |
| Newtonsoft.Json | 13.0.4（net6.0） | MIT | 1.7 包附带 DLL + `Newtonsoft.Json.LICENSE.md` |
| .NET / RimWorld DLL | 游戏自带 | 不再分发 | 编译时引用，`Private=false` |

## 参考项目（未复制代码）

| 项目 | 许可 |
|---|---|
| Remis | AGPL-3.0（代码）+ CC BY-NC-SA 4.0（数据/文档） |
| RimLoc | GPL-3.0 |
| RimBabel | MIT |
| Universal RimTranslator | 未找到公开源码 / 许可，按闭源处理 |

仅研究设计思路；本仓库 RCLE 代码全部新写。

## 被翻译 Mod

RCLE 的 GPL 许可不改变被翻译 Mod 的文本 / 素材 / 译文版权。生成译文供用户本地使用；再分发请遵守原作者许可。RCLE 不修改创意工坊原 Mod，只写 `!Translation_AI_Pack`。旧云端上传 / 导出 EULA 行为未改。
