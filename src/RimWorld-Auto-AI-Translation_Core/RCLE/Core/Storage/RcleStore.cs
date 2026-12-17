using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Rcle.Core.Models;
using Rcle.Core.Util;

namespace Rcle.Core.Storage
{
    public sealed class TranslationSnapshot
    {
        public int SchemaVersion { get; set; } = 1;
        public long SnapshotSeq { get; set; }
        public string CreatedAtUtc { get; set; }
        public List<TranslationRecord> Records { get; set; } = new List<TranslationRecord>();
    }

    public sealed class WalEntry
    {
        public long Seq { get; set; }
        public string Kind { get; set; }
        public string AtUtc { get; set; }
        public List<TranslationRecord> Records { get; set; } = new List<TranslationRecord>();
    }

    public sealed class UnitsDocument
    {
        public int SchemaVersion { get; set; } = 1;
        public string PackageId { get; set; }
        public string SavedAtUtc { get; set; }
        public int Count { get; set; }
        public List<TranslationUnit> Units { get; set; } = new List<TranslationUnit>();
    }

    public sealed class RejectedRecord
    {
        public TranslationRecord Record { get; set; }
        public string Reason { get; set; }
    }

    /// <summary>
    /// Pure-managed persistent translation memory ("equivalent database"):
    ///   * append-only checksum-less JSONL write-ahead log (one flushed line per accepted change set);
    ///   * latest-state snapshot for fast start-up (compaction is explicit and backed up);
    ///   * per-mod unit index, batch records and run summaries as atomic JSON files;
    ///   * full-folder backups with verified rollback.
    /// There is no native SQLite dependency on purpose: RimWorld runs on different runtimes
    /// (Mono/.NET Framework for 1.5/1.6, .NET 10 for 1.7) and a native SQLite interop would
    /// add deployment risk. All queries used by RCLE are index lookups over the in-memory map.
    /// </summary>
    public sealed class RcleStore
    {
        private readonly object _sync = new object();
        private readonly Dictionary<string, TranslationRecord> _records = new Dictionary<string, TranslationRecord>(StringComparer.Ordinal);
        private long _seq;
        private readonly List<string> _loadWarnings = new List<string>();

        public RcleDataLayout Layout { get; private set; }
        public IReadOnlyList<string> LoadWarnings { get { lock (_sync) return _loadWarnings.ToList(); } }

        public RcleStore(string dataRoot) : this(new RcleDataLayout(dataRoot)) { }

        public RcleStore(RcleDataLayout layout)
        {
            if (layout == null) throw new ArgumentNullException("layout");
            Layout = layout;
            Load();
        }

        private static string Key(string packageId, string unitId, string targetLanguage)
        {
            return (packageId ?? "").Trim().ToLowerInvariant() + "\u0001" + (unitId ?? "") + "\u0001" + (targetLanguage ?? "").Trim().ToLowerInvariant();
        }

        private static string Key(TranslationRecord r)
        {
            return Key(r.ModPackageId, r.UnitId, r.TargetLanguage);
        }

        private static TranslationRecord Clone(TranslationRecord r)
        {
            if (r == null) return null;
            return new TranslationRecord
            {
                ModPackageId = r.ModPackageId,
                UnitId = r.UnitId,
                TargetLanguage = r.TargetLanguage,
                SourceHash = r.SourceHash,
                SourceText = r.SourceText,
                Translation = r.Translation,
                State = r.State,
                Revision = r.Revision,
                BatchId = r.BatchId,
                GlossaryVersion = r.GlossaryVersion,
                Confidence = r.Confidence,
                Provider = r.Provider,
                Model = r.Model,
                UpdatedAtUtc = r.UpdatedAtUtc,
                Note = r.Note
            };
        }

        // ------------------------------------------------------------------ load / replay

        public void Load()
        {
            lock (_sync)
            {
                _records.Clear();
                _loadWarnings.Clear();
                _seq = 0;

                if (File.Exists(Layout.TranslationSnapshotPath))
                {
                    try
                    {
                        var snap = RcleJson.Deserialize<TranslationSnapshot>(File.ReadAllText(Layout.TranslationSnapshotPath, Encoding.UTF8));
                        if (snap != null)
                        {
                            _seq = Math.Max(_seq, snap.SnapshotSeq);
                            if (snap.Records != null)
                            {
                                foreach (var r in snap.Records)
                                {
                                    if (r == null || string.IsNullOrEmpty(r.UnitId) || string.IsNullOrEmpty(r.ModPackageId)) continue;
                                    _records[Key(r)] = r;
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        _loadWarnings.Add("snapshotUnreadable:" + ex.Message);
                    }
                }

                if (File.Exists(Layout.TranslationWalPath))
                {
                    int lineNo = 0;
                    foreach (string line in File.ReadLines(Layout.TranslationWalPath, Encoding.UTF8))
                    {
                        lineNo++;
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        WalEntry entry;
                        try
                        {
                            entry = RcleJson.Deserialize<WalEntry>(line);
                        }
                        catch (Exception ex)
                        {
                            // A crash can leave a partial last line. The rest of the log remains usable.
                            _loadWarnings.Add("walLineIgnored:" + lineNo + ":" + ex.Message);
                            continue;
                        }
                        if (entry == null) continue;
                        if (entry.Seq > _seq) _seq = entry.Seq;
                        if (entry.Records != null)
                        {
                            foreach (var r in entry.Records)
                            {
                                if (r == null || string.IsNullOrEmpty(r.UnitId) || string.IsNullOrEmpty(r.ModPackageId)) continue;
                                _records[Key(r)] = r;
                            }
                        }
                    }
                }
            }
        }

        private void AppendEntry(string kind, List<TranslationRecord> records)
        {
            _seq++;
            var entry = new WalEntry { Seq = _seq, Kind = kind, AtUtc = RcleTime.NowUtc(), Records = records ?? new List<TranslationRecord>() };
            RcleAtomicFile.AppendLine(Layout.TranslationWalPath, RcleJson.Serialize(entry));
            if (records != null)
            {
                foreach (var r in records) _records[Key(r)] = r;
            }
        }

        // ------------------------------------------------------------------ translation memory

        public TranslationRecord GetEffectiveRecord(string packageId, string unitId, string targetLanguage)
        {
            lock (_sync)
            {
                TranslationRecord r;
                if (_records.TryGetValue(Key(packageId, unitId, targetLanguage), out r)) return Clone(r);
                return null;
            }
        }

        public List<TranslationRecord> GetAllLatestRecords(string packageId, string targetLanguage)
        {
            lock (_sync)
            {
                string p = (packageId ?? "").Trim().ToLowerInvariant();
                string l = (targetLanguage ?? "").Trim().ToLowerInvariant();
                return _records.Values
                    .Where(r => string.Equals((r.ModPackageId ?? "").Trim(), p, StringComparison.OrdinalIgnoreCase)
                             && string.Equals((r.TargetLanguage ?? "").Trim(), l, StringComparison.OrdinalIgnoreCase))
                    .Select(Clone)
                    .OrderBy(r => r.UnitId, StringComparer.Ordinal)
                    .ToList();
            }
        }

        public int CountEffectiveRecords(string targetLanguage)
        {
            lock (_sync)
            {
                string l = (targetLanguage ?? "").Trim().ToLowerInvariant();
                return _records.Values.Count(r => string.Equals((r.TargetLanguage ?? "").Trim(), l, StringComparison.OrdinalIgnoreCase));
            }
        }

        /// <summary>
        /// Accept one AI result. Human-owned states (manual, manualLocked, imported legacy)
        /// can never be overwritten here.
        /// </summary>
        public bool AcceptAiTranslation(TranslationRecord record, out string reason)
        {
            var rejected = new List<RejectedRecord>();
            int count = AcceptAiTranslations(new List<TranslationRecord> { record }, rejected);
            reason = rejected.Count > 0 ? rejected[0].Reason : null;
            return count > 0;
        }

        /// <summary>
        /// Batch AI acceptance with one WAL append. Checks human-owned protection atomically.
        /// </summary>
        public int AcceptAiTranslations(IList<TranslationRecord> records, IList<RejectedRecord> rejected = null)
        {
            if (records == null || records.Count == 0) return 0;
            lock (_sync)
            {
                var accepted = new List<TranslationRecord>();
                var pending = new Dictionary<string, TranslationRecord>(StringComparer.Ordinal);
                string now = RcleTime.NowUtc();

                foreach (var input in records)
                {
                    if (input == null) continue;
                    if (string.IsNullOrEmpty(input.ModPackageId) || string.IsNullOrEmpty(input.UnitId) || string.IsNullOrEmpty(input.TargetLanguage) || input.Translation == null)
                    {
                        if (rejected != null) rejected.Add(new RejectedRecord { Record = input, Reason = "invalidRecord" });
                        continue;
                    }
                    string k = Key(input);
                    TranslationRecord existing;
                    if (!pending.TryGetValue(k, out existing)) _records.TryGetValue(k, out existing);

                    string reason = null;
                    if (existing != null)
                    {
                        if (TranslationStates.IsHumanOwned(existing.State))
                        {
                            // Imported (legacy pack) translations are protected while the source text is
                            // unchanged. If the source hash changed, the old imported value is stale and
                            // a fresh AI translation may replace it. Human edits are always preserved.
                            bool staleImported = string.Equals(existing.State, TranslationStates.Imported, StringComparison.OrdinalIgnoreCase)
                                && !string.Equals(existing.SourceHash, input.SourceHash, StringComparison.Ordinal);
                            if (!staleImported) reason = "protected:" + existing.State;
                        }
                        else if (existing.State == TranslationStates.Ai
                                 && string.Equals(existing.SourceHash, input.SourceHash, StringComparison.Ordinal)
                                 && string.Equals(existing.Translation, input.Translation, StringComparison.Ordinal))
                        {
                            reason = "unchanged";
                        }
                    }

                    if (reason != null)
                    {
                        if (rejected != null) rejected.Add(new RejectedRecord { Record = Clone(input), Reason = reason });
                        continue;
                    }

                    var rec = Clone(input);
                    rec.State = TranslationStates.Ai;
                    rec.Revision = existing != null ? existing.Revision + 1 : 1;
                    if (string.IsNullOrEmpty(rec.UpdatedAtUtc)) rec.UpdatedAtUtc = now;
                    if (rec.SourceText == null) rec.SourceText = existing != null ? existing.SourceText : null;
                    pending[k] = rec;
                    accepted.Add(rec);
                }

                if (accepted.Count > 0) AppendEntry("ai", accepted);
                return accepted.Count;
            }
        }

        /// <summary>Human edited or locked translation. Always wins over AI/imported records.</summary>
        public TranslationRecord SetManualTranslation(TranslationRecord record, bool locked, string note = null)
        {
            if (record == null) throw new ArgumentNullException("record");
            if (string.IsNullOrEmpty(record.ModPackageId) || string.IsNullOrEmpty(record.UnitId) || string.IsNullOrEmpty(record.TargetLanguage) || string.IsNullOrWhiteSpace(record.Translation))
                throw new ArgumentException("manual translation requires mod, unit, language and non-empty text");
            lock (_sync)
            {
                TranslationRecord existing;
                _records.TryGetValue(Key(record), out existing);
                var rec = Clone(record);
                rec.State = locked ? TranslationStates.ManualLocked : TranslationStates.Manual;
                rec.Revision = existing != null ? existing.Revision + 1 : 1;
                rec.UpdatedAtUtc = RcleTime.NowUtc();
                if (!string.IsNullOrEmpty(note)) rec.Note = note;
                AppendEntry("manual", new List<TranslationRecord> { rec });
                return Clone(rec);
            }
        }

        public bool SetRecordState(string packageId, string unitId, string targetLanguage, string newState, string note = null)
        {
            if (string.IsNullOrEmpty(newState)) return false;
            lock (_sync)
            {
                TranslationRecord existing;
                if (!_records.TryGetValue(Key(packageId, unitId, targetLanguage), out existing)) return false;
                if (string.Equals(existing.State, newState, StringComparison.OrdinalIgnoreCase)) return false;
                var rec = Clone(existing);
                rec.State = newState;
                rec.Revision = existing.Revision + 1;
                rec.UpdatedAtUtc = RcleTime.NowUtc();
                if (!string.IsNullOrEmpty(note)) rec.Note = note;
                AppendEntry("state", new List<TranslationRecord> { rec });
                return true;
            }
        }

        /// <summary>
        /// Import an existing translation (legacy pack / community patch). Imported records are
        /// user-owned and never overwritten by AI; only a human edit can replace them.
        /// </summary>
        public bool ImportTranslation(TranslationRecord record, bool overwriteExisting)
        {
            if (record == null || string.IsNullOrEmpty(record.ModPackageId) || string.IsNullOrEmpty(record.UnitId) || string.IsNullOrEmpty(record.TargetLanguage)) return false;
            lock (_sync)
            {
                TranslationRecord existing;
                _records.TryGetValue(Key(record), out existing);
                if (existing != null)
                {
                    if (TranslationStates.IsHumanOwned(existing.State)) return false;
                    if (!overwriteExisting) return false;
                }
                var rec = Clone(record);
                rec.State = TranslationStates.Imported;
                rec.Revision = existing != null ? existing.Revision + 1 : 1;
                rec.UpdatedAtUtc = RcleTime.NowUtc();
                AppendEntry("import", new List<TranslationRecord> { rec });
                return true;
            }
        }

        // ------------------------------------------------------------------ unit index

        public void SaveModMeta(string packageId, string modName, string rootDir)
        {
            lock (_sync)
            {
                ModDataMeta meta = null;
                try
                {
                    string p = Layout.ModMetaPath(packageId);
                    if (File.Exists(p)) meta = RcleJson.Deserialize<ModDataMeta>(File.ReadAllText(p, Encoding.UTF8));
                }
                catch { }
                if (meta == null) meta = new ModDataMeta { PackageId = packageId, FirstSeenAtUtc = RcleTime.NowUtc() };
                meta.PackageId = packageId;
                if (!string.IsNullOrEmpty(modName)) meta.ModName = modName;
                if (!string.IsNullOrEmpty(rootDir)) meta.RootDir = rootDir;
                meta.LastSeenAtUtc = RcleTime.NowUtc();
                RcleAtomicFile.WriteAllText(Layout.ModMetaPath(packageId), RcleJson.SerializeForStorage(meta));
            }
        }

        public ModDataMeta LoadModMeta(string packageId)
        {
            try
            {
                string p = Layout.ModMetaPath(packageId);
                if (!File.Exists(p)) return null;
                return RcleJson.Deserialize<ModDataMeta>(File.ReadAllText(p, Encoding.UTF8));
            }
            catch { return null; }
        }

        public void SaveUnits(string packageId, IList<TranslationUnit> units)
        {
            if (string.IsNullOrEmpty(packageId)) throw new ArgumentException("packageId required");
            lock (_sync)
            {
                var doc = new UnitsDocument
                {
                    PackageId = packageId,
                    SavedAtUtc = RcleTime.NowUtc(),
                    Count = units != null ? units.Count : 0,
                    Units = units != null ? units.ToList() : new List<TranslationUnit>()
                };
                RcleAtomicFile.WriteAllText(Layout.UnitsPath(packageId), RcleJson.Serialize(doc));
            }
        }

        public List<TranslationUnit> LoadUnits(string packageId)
        {
            lock (_sync)
            {
                try
                {
                    string p = Layout.UnitsPath(packageId);
                    if (!File.Exists(p)) return new List<TranslationUnit>();
                    var doc = RcleJson.Deserialize<UnitsDocument>(File.ReadAllText(p, Encoding.UTF8));
                    return doc != null && doc.Units != null ? doc.Units : new List<TranslationUnit>();
                }
                catch { return new List<TranslationUnit>(); }
            }
        }

        // ------------------------------------------------------------------ batches / summaries

        public void SaveBatch(BatchRecord batch)
        {
            if (batch == null || string.IsNullOrEmpty(batch.ModPackageId) || string.IsNullOrEmpty(batch.BatchId)) throw new ArgumentException("batch requires ModPackageId and BatchId");
            lock (_sync)
            {
                RcleAtomicFile.WriteAllText(Layout.BatchPath(batch.ModPackageId, batch.BatchId), RcleJson.SerializeForStorage(batch));
            }
        }

        public BatchRecord LoadBatch(string packageId, string batchId)
        {
            try
            {
                string p = Layout.BatchPath(packageId, batchId);
                if (!File.Exists(p)) return null;
                return RcleJson.Deserialize<BatchRecord>(File.ReadAllText(p, Encoding.UTF8));
            }
            catch { return null; }
        }

        public List<BatchRecord> LoadBatches(string packageId)
        {
            var result = new List<BatchRecord>();
            string dir = Layout.BatchesDir(packageId);
            if (!Directory.Exists(dir)) return result;
            foreach (string file in Directory.GetFiles(dir, "batch_*.json"))
            {
                try
                {
                    var b = RcleJson.Deserialize<BatchRecord>(File.ReadAllText(file, Encoding.UTF8));
                    if (b != null) result.Add(b);
                }
                catch { }
            }
            result.Sort((a, b) => a.BatchIndex.CompareTo(b.BatchIndex));
            return result;
        }

        public int NextBatchIndex(string packageId)
        {
            var batches = LoadBatches(packageId);
            int max = 0;
            foreach (var b in batches) if (b.BatchIndex > max) max = b.BatchIndex;
            return max + 1;
        }

        public void SaveRunSummary(string packageId, ModRunSummary summary)
        {
            if (summary == null || string.IsNullOrEmpty(packageId)) return;
            lock (_sync) RcleAtomicFile.WriteAllText(Layout.RunSummaryPath(packageId), RcleJson.SerializeForStorage(summary));
        }

        public ModRunSummary LoadRunSummary(string packageId)
        {
            try
            {
                string p = Layout.RunSummaryPath(packageId);
                if (!File.Exists(p)) return null;
                return RcleJson.Deserialize<ModRunSummary>(File.ReadAllText(p, Encoding.UTF8));
            }
            catch { return null; }
        }

        public void SaveModDocument(string packageId, string fileName, object value)
        {
            string path = Path.Combine(Layout.ModDir(packageId), fileName);
            lock (_sync) RcleAtomicFile.WriteAllText(path, RcleJson.SerializeForStorage(value));
        }

        public T LoadModDocument<T>(string packageId, string fileName) where T : class
        {
            try
            {
                string path = Path.Combine(Layout.ModDir(packageId), fileName);
                if (!File.Exists(path)) return null;
                return RcleJson.Deserialize<T>(File.ReadAllText(path, Encoding.UTF8));
            }
            catch { return null; }
        }

        // ------------------------------------------------------------------ backup / rollback / compaction

        public string CreateBackup(string label)
        {
            lock (_sync)
            {
                string stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
                string safeLabel = string.IsNullOrWhiteSpace(label) ? "backup" : RcleDataLayout.SafeDirName(label);
                string backupDir = Path.Combine(Layout.BackupsDir, stamp + "_" + safeLabel);
                CopyDataRoot(Layout.RootDir, backupDir, true);
                return backupDir;
            }
        }

        private static bool IsUnder(string path, string root)
        {
            string p = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return p.StartsWith(r, StringComparison.OrdinalIgnoreCase);
        }

        private static void CopyDataRoot(string sourceRoot, string destRoot, bool excludeBackups)
        {
            Directory.CreateDirectory(destRoot);
            foreach (string file in Directory.GetFiles(sourceRoot))
            {
                string name = Path.GetFileName(file);
                if (name.IndexOf(".tmp-", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                File.Copy(file, Path.Combine(destRoot, name), true);
            }
            foreach (string dir in Directory.GetDirectories(sourceRoot))
            {
                string name = Path.GetFileName(dir);
                if (excludeBackups && string.Equals(name, "backups", StringComparison.OrdinalIgnoreCase)) continue;
                CopyDataRoot(dir, Path.Combine(destRoot, name), excludeBackups);
            }
        }

        /// <summary>Restore the whole data root from a backup folder created by CreateBackup.</summary>
        public bool RestoreBackup(string backupDir)
        {
            if (string.IsNullOrEmpty(backupDir) || !Directory.Exists(backupDir)) return false;
            if (!IsUnder(backupDir, Layout.BackupsDir)) throw new InvalidOperationException("refusing to restore from a folder outside backups/: " + backupDir);
            lock (_sync)
            {
                // Keep backups intact; replace everything else with the backup content.
                foreach (string file in Directory.GetFiles(Layout.RootDir))
                {
                    File.Delete(file);
                }
                foreach (string dir in Directory.GetDirectories(Layout.RootDir))
                {
                    if (string.Equals(Path.GetFileName(dir), "backups", StringComparison.OrdinalIgnoreCase)) continue;
                    Directory.Delete(dir, true);
                }
                CopyDataRoot(backupDir, Layout.RootDir, false);
                Load();
                return true;
            }
        }

        /// <summary>Write a snapshot of the latest state and clear the WAL. Creates a backup first.</summary>
        public string Compact()
        {
            lock (_sync)
            {
                string backup = CreateBackup("pre_compact");
                var snap = new TranslationSnapshot
                {
                    SnapshotSeq = _seq,
                    CreatedAtUtc = RcleTime.NowUtc(),
                    Records = _records.Values.Select(Clone).OrderBy(r => r.ModPackageId).ThenBy(r => r.TargetLanguage).ThenBy(r => r.UnitId).ToList()
                };
                RcleAtomicFile.WriteAllText(Layout.TranslationSnapshotPath, RcleJson.Serialize(snap));
                RcleAtomicFile.WriteAllText(Layout.TranslationWalPath, "");
                return backup;
            }
        }
    }
}
