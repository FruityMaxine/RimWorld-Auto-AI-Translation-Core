# 数据、迁移与备份

## 数据位置

全部位于 `<RimWorld>/Mods/!Translation_AI_Pack/`；**不写任何原始 Mod**。

```text
!Translation_AI_Pack/
├─ About/ LoadFolders.xml
├─ Languages/<lang>/{Keyed,DefInjected}/...   # 标准 RimWorld 语言 XML
└─ RCLE/
   ├─ translation_wal.jsonl          # 追加式翻译记忆 WAL（每行一次变更）
   ├─ translation_snapshot.json      # Compact 快照
   ├─ backups/<时间戳>_<label>/       # 完整数据备份
   ├─ ExportBackups/<时间戳>/          # 覆盖语言 XML 前备份
   ├─ runtime/runtime_cache_<lang>.json
   └─ mods/<小写 packageId>/
      ├─ mod.json / units.json / profile.json
      ├─ profile_history/profile_vN.json
      ├─ workshop.json
      ├─ glossary/Glossary_vN.json + glossary_log.jsonl
      ├─ batches/batch_NNN.json
      ├─ run_summary.json / consistency.json
```

- 文件名沿用旧规则：Keyed 为 `<cleanPkg>_<源文件名>`；DefInjected 为 `DefInjected/<DefType>/<cleanPkg>_AutoTranslated.xml`；键为 `DefName.fieldPath`。
- `state`：`ai` / `manual` / `manualLocked` / `imported`。人工与导入在源文未变时不受 AI 覆盖。

## 为什么不用 SQLite

采用**纯托管等效持久化**：JSONL WAL（整行 fsync 追加）+ snapshot + 内存索引（`(packageId, unitId, targetLanguage)`）。

- 崩溃最多影响末行；读取时忽略损坏末行并记录 warning，其余记录仍用。
- 避免在 1.5/1.6 Mono 与 1.7 .NET 10 两套运行时上引入原生 SQLite interop。
- 满足大规模 TM、索引查询、批次记录、状态与备份；接口集中在 `RcleStore`，可替换实现。

## 从旧版升级

1. 旧设置新增字段均带默认值（`RcleEnabled=true` 等），Scribe 加载旧 XML 不需要额外迁移。
2. 首次 RCLE 运行：从旧 `!Translation_AI_Pack/Languages/<目标>` 读取该包匹配的 Keyed / DefInjected（文件名前缀符合 `<cleanPackageId>_`）→ 写入 TM，标 `imported`，**只读包、不修改包**。
3. 旧包按文件修改时间从新到旧读取；后写入的 `_CloudCorrections` / 人工文件优先。
4. `imported` 在源文 hash 相同期间拒绝 AI 覆盖；源文变化后视为过期，可由新 AI 翻译替换。`manual` / `manualLocked` 永不自动覆盖。
5. 工作台保存修改时尽力镜像到 RCLE TM（`manual`）；没有对应 unit 的旧键仍由 provenance / 导入保护。
6. RCLE 不调用旧 `Detox` / `LegacyRepairer` / `ClearOldTranslationFiles`。导出覆盖前备份到 `RCLE/ExportBackups/`。

## 备份与回滚

| API | 行为 |
|---|---|
| `RcleStore.CreateBackup(label)` | 复制数据根（不含 `backups/` 与临时文件）到 `backups/<UTC>_<label>/` |
| `RcleStore.RestoreBackup(dir)` | 仅接受 `backups/` 下的目录；恢复并重新加载 |
| `RcleStore.Compact()` | 先备份（`pre_compact`）→ 写 snapshot → 清空 WAL |
| 导出器 | 覆盖前复制旧 XML 到 `RCLE/ExportBackups/<UTC>/` |

手工恢复：

1. 关闭游戏。
2. 把 `RCLE/backups/<需要的目录>` 内容复制回 `RCLE/`（保留 `backups/`）。
3. 如需恢复 XML：从 `RCLE/ExportBackups/<时间戳>/` 复制回 `Languages/...`。
4. 重启游戏；WAL + snapshot 会重建内存索引。
5. 要完全回到旧版：关闭 RCLE 开关即可；RCLE 数据目录可保留或备份后移走。

## 增量与失效

| 变化 | 行为 |
|---|---|
| 源文变化（同 ID、新 SourceHash） | 旧记录不匹配 → 该条重新待译；AI 旧值可替换；`imported` 视为过期；`manual` 保留 |
| 源文件 mtime 变化但文本未变 | ID / hash 不变 → 继续复用 |
| 术语表新增 | 不改历史译文；一致性报告给出 `newTermRetroactive` 候选 |
| 人工修改术语 | 新版本 + 审计；旧译文不自动覆盖；`missingTerm` 提示 |
| Prompt / 模型变化 | 不自动重译已完成条目 |
| 失败条目 | 记入批次 / run summary；不写原文冒充；下次只重试未成功条目 |

## 限制

- RCLE 备份只覆盖自身数据与导出覆盖的 XML；旧 `Detox` 的删除不可追溯（RCLE 不调用）。
- WAL 为明文 JSONL，运行中不要手工并发编辑。
- API Key 不在 RCLE 数据 / 日志中；由现有 `ApiKeyConfig` 设置保存（明文 Scribe，原项目行为）。
