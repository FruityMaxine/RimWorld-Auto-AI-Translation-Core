# RCLE 数据布局、迁移与备份/回滚

## 1. 数据位置

所有 RCLE 数据都在现有本地语言包目录内，**不在任何创意工坊原始 Mod 中**：

```text
<游戏根目录>/Mods/!Translation_AI_Pack/
  About/About.xml                 # 现有独立语言包的元数据（packageId: AITranslation.Pack）
  LoadFolders.xml
  Languages/ChineseSimplified/    # 标准 RimWorld 语言文件（Keyed / DefInjected）
  RCLE/                           # RCLE 自有数据（以下均为本引擎创建）
    manifest.json                 # 数据格式版本（缺失时会创建）
    translation_wal.jsonl         # 追加式翻译记忆 write-ahead log
    translation_snapshot.json     # 最近一次 Compact 生成的快照
    backups/<UTC时间戳>_<label>/    # CreateBackup() 生成的完整数据备份
    ExportBackups/<UTC时间戳>/...  # 覆盖语言 XML 前的自动备份（保留相对目录）
    runtime/runtime_cache_<lang>.json  # 运行时 UI 文本缓存（独立于 XML）
    mods/<小写 packageId>/
      mod.json                    # packageId / Mod 名称 / 根目录 / 首次与最近出现时间
      units.json                  # 最近一次扫描得到的条目索引（Id、Key、Def 上下文、SourceHash）
      profile.json                # 当前 ModProfile（人工编辑字段见 HumanEditedFields）
      profile_history/profile_vN.json   # 每次真实内容变化的历史版本
      workshop.json               # Steam Workshop 公开元数据缓存（可选）
      glossary/Glossary_vN.json   # 不可变的术语表版本快照（只追加）
      glossary/glossary_log.jsonl # 术语变更审计追加日志
      batches/batch_NNN.json      # 每批的真实状态、用量、失败条目
      run_summary.json            # 最近一次运行摘要（失败条目）
      consistency.json            # 最近一次最终一致性检查报告（只读复核候选，不改译文）
```

> 语言文件名保持旧管线的约定：Keyed 为 `<packageId 的 . 替换为 _>_<源文件名>`；DefInjected 为 `DefInjected/<DefType>/<cleanPackageId>_AutoTranslated.xml`；键为 `<DefName>.<fieldPath>`。这保证 RimWorld 正常识别、旧语言包继续工作。

## 2. 为什么是 JSONL WAL 而不是 SQLite

计划允许 “SQLite 或等效持久化数据库”。本实现采用**纯托管等效持久化**：

- `translation_wal.jsonl` 追加式日志，每次状态变更（AI 接受 / 人工修改 / 状态变更 / 旧包导入）**整行写入并 fsync**，崩溃最多影响正在写的最后一行；读取时忽略损坏的末行并在 `LoadWarnings` 中记录，其余记录仍可恢复。
- `translation_snapshot.json` 为快速启动提供最新状态（`RcleStore.Compact()` 生成）；读取顺序：snapshot → 重放 WAL（按记录最终状态）。
- 内存索引为 `(packageId, unitId, targetLanguage)` → `TranslationRecord`（含 `Revision`），因此查重/人工保护/增量复用是 O(1) 字典查询；10,000 条规模见测试报告。
- 每 Mod 的 units 与分批 JSON 是独立原子写入文件（`RcleAtomicFile`：临时文件 + `File.Replace`，保留 `.bak`）。
- 不引入 `Microsoft.Data.Sqlite` / `System.Data.SQLite` 原生 interop：RimWorld 1.5/1.6 是 Mono/.NET Framework，1.7 是 .NET 10 Waylith 运行时，原生动态库的打包/加载风险高且原项目没有数据库层。该方案满足大规模翻译记忆、索引、批次记录、状态管理、事务性追加与可恢复性要求；接口集中在 `RcleStore`，未来可替换为 SQLite 实现。

## 3. 现有数据迁移（从旧版 ATC 升级）

1. **不删除、不重写原始 Mod**：RCLE 只读 `Defs`、`Languages`、`About` 等；只写 `!Translation_AI_Pack`。
2. **首次 RCLE 运行**：
   - 旧日志/设置不动；在 `AutoTranslatorSettings` 中仅新增带默认值的字段（`RcleEnabled=true` 等），Scribe 读取旧 XML 时缺字段使用默认值，无需单独迁移。
   - `RcleLegacyImporter.ImportFromPack` 读取既有 `!Translation_AI_Pack/Languages/<目标>/Keyed` 与 `DefInjected` 中属于该包的 XML（文件名以 `<cleanPackageId>_` 开头、且 key 匹配本次扫描出的 unit），把文本**原样**写入翻译记忆并标记 `state = imported`，同时写入本次扫描的 `SourceHash`。该导入只读包文件，不修改包。
   - 旧包里的其他语言、其他文件、其它 Mod 的条目不动。`Upload_Workspace` 不被导入（它不是已启用包）。
   - `imported` 状态在源文本哈希相同期间被 AI 拒绝覆盖（`protected:imported`）；仅当源文哈希变化时允许新 AI 译文替换旧值。人工编辑（`manual` / `manualLocked`）在任何情况下都不被 AI 覆盖。
3. **工作台人工修改**：`TranslationWorkbenchTab.SaveSnapshot` 保存后，会尽力把改动键调用 `RcleWorkbenchBridge.RecordManualEdits` 写入 RCLE 记忆（匹配已扫描的 units；状态 `manual`）。若未扫描过该 Mod，无 unit 可匹配，则保留原有 provenance 机制，下次扫描导入旧包时按 `imported` 保护。
4. **导出前备份**：`RcleLanguagePackWriter` 在覆盖既有 XML 前把旧文件复制到 `RCLE/ExportBackups/<UTC时间戳>/`；其时间戳目录、写入清单会出现在返回的 `RclePackWriteResult.BackupDir` / `FilesWritten` 中。若写入失败，原子写机制保证不留下半成品文件。
5. **不自动清旧**：RCLE 管线不会调用旧 `Detox` / `LegacyRepairer` / `ClearOldTranslationFiles`；旧维护功能仅在显式操作/旧管线回退时存在（属于原项目行为，本次不删除）。

## 4. 备份与回滚操作

### 4.1 程序内 API

- `RcleStore.CreateBackup(label)`：复制整个数据根（除 `backups/` 与临时文件）到 `backups/<UTC>_<label>/`，返回目录。
- `RcleStore.RestoreBackup(backupDir)`：仅接受 `backups/` 下的目录；删除当前非备份内容并恢复备份，随后重新加载内存索引。代码内自测覆盖回滚（见 `StoreRecoveryTests`）。
- `RcleStore.Compact()`：先 `CreateBackup("pre_compact")`，再写快照并清空 WAL。
- 导出器备份目录：`RCLE/ExportBackups/...`（见 `RcleLanguagePackWriter` 实现/测试）。
- 这些操作不接触原始 Mod；失败异常向上冒泡并记日志，不会静默吞掉数据损坏。

### 4.2 手工恢复

1. 关闭游戏；
2. 将 `!Translation_AI_Pack/RCLE/backups/<需要的备份目录>` 整目录复制回 `!Translation_AI_Pack/RCLE/`（保留 `backups/` 自身，不要删除它）；
3. 若需要恢复被覆盖的语言 XML，从 `!Translation_AI_Pack/RCLE/ExportBackups/<时间戳>/` 复制回 `!Translation_AI_Pack/Languages/...` 对应位置；
4. 重新启动游戏；RCLE 会从 `translation_wal.jsonl` + 可能存在的 snapshot 重新构建内存索引（若快照早于 WAL，重放会得到最新有效状态）。
5. 若要放弃 RCLE 数据完全回到旧版：关闭 `RcleEnabled`（设置页）→ 旧管线接管；RCLE 数据目录可保留不动（不影响旧管线），也可在备份后移走。

### 4.3 崩溃恢复

- WAL 最后一行若为半行：`RcleStore.Load()` 忽略该行并在 `LoadWarnings` 记录（不中断启动、不影响其它记录）。下一次写追加新行。
- `translation_snapshot.json` 若损坏：记录 warning，仍从 WAL 重放（可能全量）；需要时从 `backups/` 恢复。
- 单个 `batch_NNN.json` 或 `Glossary_vN.json` 损坏：读取函数容错，不会删除其它有效文件；从备份恢复后重跑可继续（已成功条目按 hash 复用，不重复调用 API）。

## 5. 增量与失效规则（真实实现）

| 变化 | 行为 |
|---|---|
| 源文本变化（同稳定 ID，新 SourceHash） | 旧记录不匹配 → 该 unit 重新进入待译；`ai` 旧值可被新译文替换；`imported` 旧值视为过期，允许新 AI 译文；`manual`/`manualLocked` 始终保留 |
| 新建/修改 unit | `units.json` 更新；旧已匹配译文继续复用（同 hash） |
| ModProfile 变化 | 仅影响新请求的上下文；不自动重译已完成译文；Manual profile 字段由人工保护 |
| 术语表新增（AI Candidate） | 历史译文不自动覆盖；最终一致性检查给出 `newTermRetroactive` 复核候选 |
| 人工修改/锁定术语 | 生成新术语表版本并记审计；旧译文不被自动覆盖；一致性报告提示 `missingTerm`；由用户按语义批量替换或重译 |
| Prompt/模型/API | 不自动重译已完成译文（缓存以源文 hash 为准）；新请求使用新的模型/上下文 |
| 源文件 mtime 变化但内容未变 | unit ID 与 SourceHash 不变 → 继续复用 |
| 失败条目 | 记录在 batch/run summary；不写原文充数；下一次运行仅重试未获有效译文的 unit |

## 6. 备份范围与限制（如实说明）

- RCLE 的备份覆盖自己的数据根与导出覆盖的 XML；**不**为旧版 `Detox` 的删除操作提供追溯保证（那属于旧管线，RCLE 不调用）。
- 旧版 `!Translation_AI_Pack/Backups` zip 机制继续存在、不受影响；RCLE 的备份格式是目录副本而非 zip。
- `translation_wal.jsonl` 为明文 JSONL（UTF-8，无 BOM），可人工审计；请勿直接并发编辑（RimWorld 运行中由 `RcleStore` 写）。
- API Key 不在 RCLE 数据/日志中；仍由现有 `ApiKeyConfig` 的 Scribe 设置保存（本次未改变旧设置的存储方式；只保证 RCLE 新增代码不写 Key）。详见 `docs/P0_SOURCE_AUDIT.md` 风险节。
