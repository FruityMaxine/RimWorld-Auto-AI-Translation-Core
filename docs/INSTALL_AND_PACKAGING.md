# 安装、构建与打包（RCLE for RimWorld 1.7）

## 1. 环境与版本

| 项 | 要求 |
|---|---|
| RimWorld | 1.7（本机实测 `1.7.5041 rev1065`，运行时 .NET 10 "Waylith"；`Assembly-CSharp.dll` = 1.7.9846.31964） |
| Harmony | 1.7 版（Workshop `2009463077`，Harmony Mod 3.0.5.0 / 0Harmony 3.0.0.0，net10.0 构建） |
| 构建 SDK | .NET 10 SDK（本机安装于 `F:\RimMods\.dotnet`，版本 10.0.405；系统另有 .NET 8/9 SDK 不足以编译 net10.0 目标） |
| 构建引用 | 游戏根目录 `Assembly-CSharp.dll`、`RimWorld.dll`、`UnityStubs.dll`、`Waylith.dll`、`Waylith.UnityCompat.dll`；Harmony 1.7 的 `0Harmony.dll` |
| 旧目标 | `RimWorld-Auto-AI-Translation_Core.csproj`（1.5/1.6 net48）原样保留；RCLE 集成只在 RW17 构建中启用。仓库中的 1.5/1.6 二进制未改动 |

> 说明：`RimWorldWin64_Data/Managed` 是 1.5/1.6 的 Unity Mono 布局。1.7 没有该目录，所有托管 DLL 在游戏根目录。1.7 目标程序集是 `RimWorld_Auto_AI_Translation_Core.dll`（net10.0）。

## 2. 从源码构建

```powershell
# 1) 拉取/进入开发分支
git clone https://github.com/FruityMaxine/RimWorld-Auto-AI-Translation-Core.git
cd RimWorld-Auto-AI-Translation-Core
git checkout rcle/dev

# 2) 构建（默认会找 F:\SteamLibrary\steamapps\common\RimWorld 与工作坊 Harmony 2009463077 的 1.7 Assemblies）
.\scripts\build-rw17.ps1
# 或显式指定：
.\scripts\build-rw17.ps1 -RimWorldDir "D:\SteamLibrary\steamapps\common\RimWorld" `
    -HarmonyDir "D:\SteamLibrary\steamapps\workshop\content\294100\2009463077\1.7\Assemblies" `
    -DotNet "C:\Program Files\dotnet\dotnet.exe"

# 3) 把产物打包进安装目录（1.7/Assemblies）
.\scripts\package-rw17.ps1 -SkipBuild
```

等价手工命令：

```powershell
& 'F:\RimMods\.dotnet\dotnet.exe' build `
  'RimWorld-Auto-AI-Translation_Core\RimWorld-Auto-AI-Translation_Core.RW17.csproj' `
  -c Release -p:RimWorld17Dir="F:\SteamLibrary\steamapps\common\RimWorld" `
  -pHarmony17Dir="F:\SteamLibrary\steamapps\workshop\content\294100\2009463077\1.7\Assemblies"
```

构建会从 NuGet 还原 `Newtonsoft.Json 13.0.4`（`PackageReference`，`Private` 默认复制到输出；不会打包进游戏程序集）。`RimWorld17Dir`/`Harmony17Dir` 可在 csproj 中用同名属性或环境变量覆盖；`-p:` 优先。

**不要**把 `Assembly-CSharp.dll`、`RimWorld.dll`、`UnityStubs.dll`、`Waylith*.dll` 或 `0Harmony.dll` 复制进安装包的 `1.7/Assemblies`（本工程引用均 `Private=false`）；它们由游戏和用户安装的 Harmony Mod 提供。仓库仅打包 Newtonsoft.Json 与自己的 DLL。

## 3. 安装包目录（`rimworld-mods/AI_TranslationCore/`）

```text
AI_TranslationCore/
  About/About.xml          # 名称含 RCLE；packageId = Auto.AITranslation.Core；supportedVersions 1.5/1.6/1.7；依赖 Harmony
  About/preview.png
  About/PublishedFileId.txt
  LoadFolders.xml          # v1.5→/ + 1.5；v1.6→/ + 1.6；v1.7→/ + 1.7
  Defs/MainButtonDefs/...  # 原主按钮 Def（指向旧主界面）
  Languages/...            # 原多语言 UI 字符串（8 种语言）
  1.5/Assemblies/...       # 旧 1.5 产物（保留未改）
  1.6/Assemblies/...       # 旧 1.6 产物（保留未改）
  1.7/Assemblies/
    RimWorld_Auto_AI_Translation_Core.dll   # 本次 RCLE 新构建（net10.0）
    Newtonsoft.Json.dll                     # 13.0.4（net6.0 构建，兼容 .NET 10）
```

安装：

1. 退出游戏。
2. 把 `rimworld-mods/AI_TranslationCore` 复制到 `<RimWorld>/Mods/AI_TranslationCore`（或解压发布 zip 到 `Mods/`，zip 顶层即 `AI_TranslationCore/`）。
3. 启动游戏，Mod 列表中启用 `AI 智能漢化網絡(AI Translation Network) — RCLE`，并确认已启用 Harmony（Steam 创意工坊 2009463077）。按原项目建议把 `!Translation_AI_Pack` 放在靠后的位置。
4. 其余步骤见 `docs/USER_GUIDE.md`。旧版 `!Translation_AI_Pack` 无需手动迁移，首次 RCLE 运行会只读导入并保护旧译文。

> 不要把本工程直接放进创意工坊目录；不要修改原始 Mod 文件夹。RCLE 只写 `Mods/!Translation_AI_Pack`。

## 4. 生成发布 zip（可选）

```powershell
# 在仓库根目录执行；产物：
New-Item -ItemType Directory -Force dist | Out-Null
Compress-Archive -Path 'rimworld-mods\AI_TranslationCore' -DestinationPath 'dist\RCLE-AI_TranslationCore-4.9.1-rw17.zip' -Force
```

发布 zip 不包含测试、源码或构建缓存；源码请从开发分支获取（GPL-3.0 要求随分发提供对应源码，仓库即源码）。

## 5. 运行测试

```powershell
.\scripts\run-tests.ps1                                       # 全部（含性能测试，约 1 分钟）
.\scripts\run-tests.ps1 -Filter 'FullyQualifiedName~Glossary' # 过滤
```

测试工程：`tests/RCLE.Tests/RCLE.Tests.csproj`（xUnit 2.9.3，`net10.0`，共享编译 `src/.../RCLE/Core/**/*.cs`）。`tests/RCLE.LeadSmoke/` 仅作为开发过程中的临时快速工程，最终交付前已删除，不属于发布内容。

## 6. 验证清单（发布时实跑）

1. `scripts/build-rw17.ps1` → **0 error**（仅 2 个旧代码 `ServicePointManager` 过时警告）。
2. `scripts/run-tests.ps1` → 全部通过（数量、耗时与性能数据见 `docs/TEST_REPORT.md`）。
3. `RclePackValidator.Validate` 对 `Write` 产物通过（测试覆盖）。
4. 安装包检查：`1.7/Assemblies` 含 DLL 与 Newtonsoft；`LoadFolders.xml` 有 v1.7；About 的 `supportedVersions` 含 1.7；About 声明 `brrainz.harmony` 依赖。
5. 实机（如环境允许）：启动 RimWorld 1.7，确认 Mod 列表加载、设置页出现 RCLE 分页、日志无加载异常。实机结果如实记录在 `docs/TEST_REPORT.md` 的“实机验证”节（未完成则如实写未完成，不作为通过项）。

## 7. 没有网络 / 没有 API Key 时

- 可以打开 RCLE 页、查看既有数据/术语/批次；不会崩溃。
- 运行翻译任务时如存在待译条目且无可用 API 配置，会以真实错误 `apiConfig:NoReadyApiConfig` 记录并结束；不会伪造译文。
- Steam Workshop 简介失败自动回退本地资料/缓存（可在 RCLE 页关闭 Steam 读取）。
