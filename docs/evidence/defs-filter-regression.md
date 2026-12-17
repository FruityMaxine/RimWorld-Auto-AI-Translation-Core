# Defs 过滤修复回归（2026-12-17）

来源：已取消的 486 Mod 实机运行生成的 `RCLE\mods\*\units.json`（游戏目录，仓库外）；用修复后的 `DefXmlContextExtractor.IsAllowedDefTextField` 逐条重算。

| 项 | 数量 |
|---|---:|
| 旧运行全部单元 | 9,236 |
| 其中 Defs | 8,936 |
| Keyed（保持不变） | 300 |
| Defs 保留 | 3,140 |
| Defs 排除 | **5,796（64.9%）** |
| 总保留 / 总排除 | 3,440（37.2%） / 5,796 |

保留字段（Top）：label 1,652、description 620、customLabel 557、rulesStrings 179、labelPlural 28、deathMessage 23、jobString 15、labelNoun 14、customString 12、tooltip 4、reportString 3 …
（另有少量自定义显示字段：tab、useLabel、stuffAdjective、baseInspectLine 等；单 token 的未知字段被保守排除，可能漏掉少量自定义单字显示字段。）

排除字段（Top）：styleTags 644、thingDefs 642、depth 408、capacities 389、height 244、styleGender 175、groups 163、qualityGenerator 158、thingSetMakerTagsToAllow 116、context 104、sustainLoop 90、stackBehaviour 86、altitudeLayer 81、allowNonStackableDuplicates 79、debugLabel 79、canArriveManhunter 72、showImageInInfoCard 67、disallowedThingDefs 62、ensureLinkedBodyPartsGroupAlwaysUsable 57、capacity 56、skinCovered 52 …

实例：

```xml
<!-- 旧输出（错误） -->
<...qualityGenerator>极佳</...qualityGenerator>
<...thingDefs.0>化合燃料</...thingDefs.0>
<...showBaseGraphic>true</...showBaseGraphic>
<...stackBehaviour>Circle</...stackBehaviour>

<!-- 修复后保留 -->
<RelicCrate.label>Relic Crate</RelicCrate.label>
<RelicCrate.description>A sealed relic crate.</RelicCrate.description>
<RelicCrate.verbs.0.label>Strike</RelicCrate.verbs.0.label>
```

单元测试：`ExtractFile_TechnicalDefFields_AreExcluded_DisplayFieldsStay`、`IsAllowedDefTextField` 断言；全量 393/393。

旧运行已被用户取消（当前运行了 41 个 Mod：40 完成 + Alpha Animals 中止）。清理后需用新 DLL 重跑。
