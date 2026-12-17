# 版本目录回退回归（2026-12-17）

六选实机：`mosi.stubblyfacialhair` 18 条成功；其余 5 个 `units: 0`。用修复后的 `ModLayoutResolver` 直接扫描这些 Workshop 目录（未调用 API）：

| Mod | 目录 | 修复后 active / 结果 |
|---|---|---:|
| AP.huntingmeme | `...\3535691822` | root + 1.6；**66**（rulesStrings 32、label 19、description 15） |
| anomalyremixgraypall.1trickpwnyta | `...\3657090812` | root + 1.6；**42**（19 Keyed + 23 Defs） |
| Gege.CustomXenotypeExporterToolReupload | `...\3254345251` | root + 1.6；**12**（Keyed） |
| mlie.halorimworldpsychicpulsearmory | `...\3507626861`（1.6 版） | root + 1.6；**65**（label 50、description 10 …） |
| mlie.halorimworldpsychicpulsearmory | `...\3526957922`（1.7 版） | v1.7 条件目录；**0**（是否激活取决于重复包中游戏选中的副本） |
| AutoSwap.Reactor | `...\3363722315` | root + 1.6；**0**（只有 HediffGiverSet 引用，无可译显示字段） |
| mosi.stubblyfacialhair | `...\3821528132` | root；**18**（与实机一致） |

规则（对照反编译的 `Verse.ModContentPack.InitLoadFolders`）：

1. 有 `LoadFolders.xml` 且匹配到版本/默认项 → 用其条目。
2. 否则：存在 `<root>/<currentVersion>` → 用它；否则取最高的 `<= current` 版本目录。
3. 再追加 `Common`、根目录。

新增测试：`Layout_NoLoadFolders_FallsBackToNearestVersionFolder_Common_AndRoot`、`Layout_NoLoadFolders_Exact17FolderWinsOver16`；全量 395/395。

注：LoadFolders 的 `IfModActive` / `IfModNotActive` 条件仍未在 RCLE 解析（已知边界）。
