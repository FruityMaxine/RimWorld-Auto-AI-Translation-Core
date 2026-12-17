# 安装与打包

## 环境

| 组件 | 版本 |
|---|---|
| RimWorld | 1.7（实测 `1.7.5041 rev1065`，Waylith `.NET 10`） |
| Harmony | Workshop `2009463077` 的 1.7 版（3.0.5.0） |
| 构建 | .NET 10 SDK（本机 `F:\RimMods\.dotnet`，10.0.405） |
| 引用 | 游戏根目录 `Assembly-CSharp.dll`、`RimWorld.dll`、`UnityStubs.dll`、`Waylith*.dll`；Harmony 的 `0Harmony.dll`；NuGet `Newtonsoft.Json 13.0.4` |

> 1.7 没有 `RimWorldWin64_Data/Managed`；程序集在游戏根目录。旧 1.5/1.6 工程保留但不包含 RCLE。

## 构建

```powershell
.\scripts\build-rw17.ps1
.\scripts\package-rw17.ps1 -SkipBuild
.\scripts\run-tests.ps1
```

可覆盖参数：`-RimWorldDir`、`-HarmonyDir`、`-DotNet`（或环境变量 `RCLE_RIMWORLD_DIR`、`RCLE_HARMONY_DIR`、`RCLE_DOTNET`）。

等价命令：

```powershell
& 'F:\RimMods\.dotnet\dotnet.exe' build `
  'RimWorld-Auto-AI-Translation_Core\RimWorld-Auto-AI-Translation_Core.RW17.csproj' `
  -c Release -p:RimWorld17Dir="F:\SteamLibrary\steamapps\common\RimWorld" `
  -pHarmony17Dir="F:\SteamLibrary\steamapps\workshop\content\294100\2009463077\1.7\Assemblies"
```

结果：0 error，2 个原项目 `ServicePointManager` 过时警告。

## 安装包

```text
rimworld-mods/AI_TranslationCore/
├─ About/About.xml              # packageId Auto.AITranslation.Core；支持 1.5/1.6/1.7；依赖 brrainz.harmony
├─ LoadFolders.xml              # v1.5 / v1.6 / v1.7
├─ Defs/ Languages/             # 原主按钮与 UI 文本
├─ 1.5/Assemblies/  1.6/...     # 原旧产物（未改）
└─ 1.7/Assemblies/
   ├─ RimWorld_Auto_AI_Translation_Core.dll   # net10.0（RCLE）
   ├─ Newtonsoft.Json.dll                     # 13.0.4
   └─ Newtonsoft.Json.LICENSE.md
```

`Assembly-CSharp.dll` 等游戏程序集与 Harmony 不随包分发（`Private=false`）。

## 安装

1. 退出游戏。
2. 复制 `rimworld-mods/AI_TranslationCore` 到 `<RimWorld>/Mods/`，或解压发布 zip。
3. 启用 Harmony 与本 Mod；首次翻译后启用 `!Translation_AI_Pack`。
4. 按 [USER_GUIDE.md](USER_GUIDE.md) 配置 API 与目标语言。

不要安装到创意工坊目录；不要修改原始 Mod。

## 发布 zip

```powershell
New-Item -ItemType Directory -Force dist | Out-Null
Compress-Archive -Path 'rimworld-mods\AI_TranslationCore' -DestinationPath 'dist\RCLE-AI_TranslationCore-4.9.1-rw17.zip' -Force
```

- zip 顶层为 `AI_TranslationCore/`。
- 不包含测试、源码、构建缓存；源码即本仓库（GPL-3.0）。
- 最新 DLL / zip 的 SHA-256 见 [TEST_REPORT.md](TEST_REPORT.md)。

## 验证清单

- [x] `build-rw17.ps1` → 0 error。
- [x] 全量测试 392/392（`run-tests.ps1`）。
- [x] 真实 DeepSeek API 冒烟 + RimWorld 1.7 实机自动更新翻译（见 `DEEPSEEK.md` / `TEST_REPORT.md`）。
- [ ] 游戏内 RCLE 面板点击与真实 API 的 UI 操作（CUA 审批超时，未验证）。
- [x] 安装包含 `1.7/Assemblies`、`LoadFolders` v1.7、About 1.7 支持与 Harmony 依赖。
