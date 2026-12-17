using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Rcle.Core.Storage
{
    /// <summary>
    /// File layout for all RCLE data. Everything lives under a caller-provided data root
    /// (in RimWorld: &lt;local pack&gt;/RCLE/); original mod folders are never written.
    /// </summary>
    public sealed class RcleDataLayout
    {
        public string RootDir { get; private set; }

        public RcleDataLayout(string rootDir)
        {
            if (string.IsNullOrWhiteSpace(rootDir)) throw new ArgumentException("rootDir is required", "rootDir");
            RootDir = Path.GetFullPath(rootDir);
        }

        public string ManifestPath { get { return Path.Combine(RootDir, "manifest.json"); } }
        public string TranslationWalPath { get { return Path.Combine(RootDir, "translation_wal.jsonl"); } }
        public string TranslationSnapshotPath { get { return Path.Combine(RootDir, "translation_snapshot.json"); } }
        public string BackupsDir { get { return Path.Combine(RootDir, "backups"); } }
        public string ReportsDir { get { return Path.Combine(RootDir, "reports"); } }
        public string ModsDir { get { return Path.Combine(RootDir, "mods"); } }
        public string RuntimeDir { get { return Path.Combine(RootDir, "runtime"); } }

        public static string SafeDirName(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "_unknown";
            var sb = new StringBuilder(value.Length);
            foreach (char c in value.Trim().ToLowerInvariant())
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '-' || c == '_';
                sb.Append(ok ? c : '_');
            }
            string s = sb.ToString().Trim('.', ' ');
            if (s.Length == 0) s = "_unknown";
            if (s.Length > 100) s = s.Substring(0, 100);
            return s;
        }

        public string ModDir(string packageId)
        {
            return Path.Combine(ModsDir, SafeDirName(packageId));
        }

        public string ModMetaPath(string packageId) { return Path.Combine(ModDir(packageId), "mod.json"); }
        public string UnitsPath(string packageId) { return Path.Combine(ModDir(packageId), "units.json"); }
        public string ProfilePath(string packageId) { return Path.Combine(ModDir(packageId), "profile.json"); }
        public string ProfileHistoryDir(string packageId) { return Path.Combine(ModDir(packageId), "profile_history"); }
        public string ProfileHistoryPath(string packageId, int version) { return Path.Combine(ProfileHistoryDir(packageId), "profile_v" + version + ".json"); }
        public string GlossaryDir(string packageId) { return Path.Combine(ModDir(packageId), "glossary"); }
        public string GlossaryVersionPath(string packageId, int version) { return Path.Combine(GlossaryDir(packageId), "Glossary_v" + version + ".json"); }
        public string GlossaryLogPath(string packageId) { return Path.Combine(GlossaryDir(packageId), "glossary_log.jsonl"); }
        public string BatchesDir(string packageId) { return Path.Combine(ModDir(packageId), "batches"); }
        public string BatchPath(string packageId, string batchId) { return Path.Combine(BatchesDir(packageId), batchId + ".json"); }
        public string BatchesIndexPath(string packageId) { return Path.Combine(BatchesDir(packageId), "index.json"); }
        public string FailuresPath(string packageId) { return Path.Combine(ModDir(packageId), "failures.jsonl"); }
        public string RunSummaryPath(string packageId) { return Path.Combine(ModDir(packageId), "run_summary.json"); }
        public string LastRunPath(string packageId) { return Path.Combine(ModDir(packageId), "last_run.json"); }
        public string ConsistencyPath(string packageId) { return Path.Combine(ModDir(packageId), "consistency.json"); }
        public string ConsistencyHistoryDir(string packageId) { return Path.Combine(ModDir(packageId), "consistency_history"); }
        public string ConsistencyHistoryPath(string packageId, string stamp) { return Path.Combine(ConsistencyHistoryDir(packageId), "consistency_" + stamp + ".json"); }
        public string RuntimeCachePath(string targetLanguage) { return Path.Combine(RuntimeDir, "runtime_cache_" + SafeDirName(targetLanguage) + ".json"); }
        public string RuntimeStatePath { get { return Path.Combine(RuntimeDir, "runtime_state.json"); } }

        public List<string> ListDataPackageDirs()
        {
            if (!Directory.Exists(ModsDir)) return new List<string>();
            return Directory.GetDirectories(ModsDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Reads packageId from whatever document exists in a mod data folder.</summary>
        public string ReadPackageIdFromDir(string dir)
        {
            try
            {
                string metaPath = Path.Combine(dir, "mod.json");
                if (File.Exists(metaPath))
                {
                    var meta = Rcle.Core.Util.RcleJson.Deserialize<ModDataMeta>(File.ReadAllText(metaPath, Encoding.UTF8));
                    if (meta != null && !string.IsNullOrEmpty(meta.PackageId)) return meta.PackageId;
                }
                string unitsPath = Path.Combine(dir, "units.json");
                if (File.Exists(unitsPath))
                {
                    using (var sr = new StreamReader(unitsPath, Encoding.UTF8))
                    using (var jr = new Newtonsoft.Json.JsonTextReader(sr))
                    {
                        var jo = Newtonsoft.Json.Linq.JObject.Load(jr);
                        string pkg = (string)jo["packageId"];
                        if (!string.IsNullOrEmpty(pkg)) return pkg;
                    }
                }
                string profilePath = Path.Combine(dir, "profile.json");
                if (File.Exists(profilePath))
                {
                    var p = Rcle.Core.Util.RcleJson.Deserialize<Rcle.Core.Models.ModProfile>(File.ReadAllText(profilePath, Encoding.UTF8));
                    if (p != null && !string.IsNullOrEmpty(p.PackageId)) return p.PackageId;
                }
            }
            catch { }
            return null;
        }

        public List<string> ListPackageIds()
        {
            var result = new List<string>();
            foreach (var dir in ListDataPackageDirs())
            {
                string pkg = ReadPackageIdFromDir(dir);
                if (!string.IsNullOrEmpty(pkg)) result.Add(pkg);
            }
            return result;
        }
    }

    public sealed class ModDataMeta
    {
        public string PackageId { get; set; }
        public string ModName { get; set; }
        public string RootDir { get; set; }
        public string FirstSeenAtUtc { get; set; }
        public string LastSeenAtUtc { get; set; }
    }
}
