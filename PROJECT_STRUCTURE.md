# 项目结构

## 工程文件

| 文件 | 用途 |
|---|---|
| `RimWorld-Auto-AI-Translation_Core/RimWorld-Auto-AI-Translation_Core.csproj` | 1.5/1.6 旧目标（.NET Framework 4.8，保留） |
| `RimWorld-Auto-AI-Translation_Core/RimWorld-Auto-AI-Translation_Core.RW15.csproj` | 1.5 旧目标（保留） |
| `RimWorld-Auto-AI-Translation_Core/RimWorld-Auto-AI-Translation_Core.RW17.csproj` | **RimWorld 1.7 目标（net10.0，RCLE）** |

## 源码布局

| 路径 | 内容 |
|---|---|
| `src/RimWorld-Auto-AI-Translation_Core/` | 原项目 C# 源码与 RCLE 集成 |
| `src/RimWorld-Auto-AI-Translation_Core/RCLE/Core/` | RCLE 纯核心：Models / Context / Glossary / Batching / Protocol / AI / Pipeline / Storage / Export / Runtime |
| `src/RimWorld-Auto-AI-Translation_Core/RCLE/Integration/` | RimWorld 侧桥接：Feature、ModRunner、Scanner / Runtime / Workbench 桥、旧包导入 |
| `src/RimWorld-Auto-AI-Translation_Core/UI/RCLE/RcleTab.cs` | 设置页 RCLE 分页（四个面板） |
| `tests/RCLE.Tests/` | xUnit 测试（共享编译 `RCLE/Core/*.cs`） |
| `rimworld-mods/AI_TranslationCore/` | 可安装 Mod 包（About / LoadFolders / 语言 / 1.5·1.6·1.7 Assemblies） |
| `docs/` | 审计、计划、协议、使用、测试、备份、许可文档 |
| `scripts/` | 构建、打包、测试脚本 |

## 输出目录

| 路径 | 说明 |
|---|---|
| `RimWorld-Auto-AI-Translation_Core/bin/Release-RW17/` | 1.7 构建输出（不提交） |
| `tests/RCLE.Tests/bin/`、`obj/` | 测试输出（不提交） |
| `dist/` | 发布 zip |

## 运行期数据（游戏目录）

- 生成语言包：`<RimWorld>/Mods/!Translation_AI_Pack/Languages/<目标语言>/...`
- RCLE 数据：`<RimWorld>/Mods/!Translation_AI_Pack/RCLE/`（详见 `docs/DATA_MIGRATION_AND_BACKUP.md`）

## 构建

```powershell
# 1.7（需要 .NET 10 SDK；默认 RimWorld 路径 F:\SteamLibrary\steamapps\common\RimWorld）
.\scripts\build-rw17.ps1
.\scripts\package-rw17.ps1 -SkipBuild
.\scripts\run-tests.ps1
```

旧 1.5 / 1.6 工程保留原项目 `PROJECT_STRUCTURE` 的 MSBuild 方式；其 csproj 中的引用路径为原作者机器路径，
在旧环境以外构建需自行调整。RCLE 的目标与发布只针对 1.7。
