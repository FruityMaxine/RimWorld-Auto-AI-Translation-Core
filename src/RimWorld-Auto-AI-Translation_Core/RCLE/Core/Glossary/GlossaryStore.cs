// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Rcle.Core.Models;
using Rcle.Core.Storage;
using Rcle.Core.Util;

namespace Rcle.Core.Glossary
{
    /// <summary>
    /// 术语表的追加式（append-only）版本存储。每个 Mod 独占
    /// <c>layout.GlossaryDir(packageId)</c> 下的两个文件族：
    /// <list type="bullet">
    ///   <item><description><c>Glossary_v{N}.json</c>：不可变版本快照。只允许创建比现有最高版本更大的新版本，
    ///   永不覆盖、永不回退版本号，也不写任何“当前版本”指针文件。</description></item>
    ///   <item><description><c>glossary_log.jsonl</c>：追加式审计日志。<see cref="SaveNewVersion"/> 会把
    ///   <c>doc.ChangeLog</c> 中尚未出现在日志里的条目按文档顺序逐行追加（按变更内容键去重，所以一般就是
    ///   本次新版本的条目；文档累积的旧条目若尚未入日志也会补齐）。日志是版本快照的派生审计，
    ///   日志写入失败不会推翻已成功保存的版本文件，而是记入 <see cref="Warnings"/>。</description></item>
    /// </list>
    /// 读取当前版本 = 从最高 <c>Glossary_v*.json</c> 向下寻找第一个可解析且属于该 Mod 的快照。
    /// 损坏、版本字段与文件名不符、或 ModPackageId 不匹配的文件会被跳过并写入 <see cref="Warnings"/>，绝不抛出。
    /// 错误策略：<c>packageId</c> 为空 / <c>doc</c> 为空是调用契约错误，抛 <see cref="ArgumentException"/>；
    /// 版本回退或尝试覆盖已有版本抛 <see cref="InvalidOperationException"/>；文件级损坏只警告。
    /// </summary>
    public sealed class GlossaryStore
    {
        private static readonly Regex VersionFileRegex = new Regex(@"^Glossary_v(\d+)\.json$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        // 同一 glossary 目录的写入串行化；即使调用方为同一 Mod 创建了多个 GlossaryStore 实例也避免版本竞争。
        private static readonly ConcurrentDictionary<string, object> SaveGates = new ConcurrentDictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        private readonly RcleDataLayout _layout;
        private readonly object _sync = new object();
        private readonly List<string> _warnings = new List<string>();

        public RcleDataLayout Layout { get { return _layout; } }

        /// <summary>最近读取/保存期间累积的容错警告（只读快照）。</summary>
        public IReadOnlyList<string> Warnings
        {
            get { lock (_sync) { return _warnings.ToList(); } }
        }

        /// <summary>创建基于数据目录的存储；<paramref name="dataRoot"/> 为空时抛 <see cref="ArgumentException"/>。</summary>
        public GlossaryStore(string dataRoot) : this(new RcleDataLayout(dataRoot))
        {
        }

        public GlossaryStore(RcleDataLayout layout)
        {
            if (layout == null) throw new ArgumentNullException("layout");
            _layout = layout;
        }

        // ---------------------------------------------------------------- public API

        /// <summary>
        /// 读取该 Mod 的当前术语表：取最高可加载的 <c>Glossary_vN.json</c>。
        /// 尚无任何版本（或所有文件都损坏/不属于该 Mod）时返回 Version=0、ContentHash=""、
        /// Terms/Conflicts/ChangeLog 为空列表的空文档（ModPackageId=去首尾空白的 packageId）。
        /// </summary>
        public GlossaryDocument LoadCurrent(string packageId)
        {
            EnsurePackageId(packageId);
            List<KeyValuePair<int, string>> files = ListVersionFiles(packageId);
            for (int i = files.Count - 1; i >= 0; i--)
            {
                GlossaryDocument doc = TryLoadFile(packageId, files[i].Key, files[i].Value);
                if (doc != null) return doc;
            }
            return CreateEmptyDocument(packageId);
        }

        /// <summary>读取指定版本；不存在、损坏、版本字段/ModPackageId 不符时返回 null（并记警告）。version &lt; 1 返回 null。</summary>
        public GlossaryDocument LoadVersion(string packageId, int version)
        {
            EnsurePackageId(packageId);
            if (version < 1) return null;
            string path = _layout.GlossaryVersionPath(packageId, version);
            if (!File.Exists(path)) return null;
            return TryLoadFile(packageId, version, path);
        }

        /// <summary>
        /// 升序列出可成功加载的版本号（损坏/不匹配的文件不列入）。需要区分“存在但损坏的文件”时，
        /// 直接观察 <c>GlossaryDir</c> 或 <see cref="Warnings"/>。
        /// </summary>
        public List<int> ListVersions(string packageId)
        {
            EnsurePackageId(packageId);
            var result = new List<int>();
            var seen = new HashSet<int>();
            foreach (KeyValuePair<int, string> file in ListVersionFiles(packageId))
            {
                if (seen.Contains(file.Key)) continue;
                if (TryLoadFile(packageId, file.Key, file.Value) != null)
                {
                    result.Add(file.Key);
                    seen.Add(file.Key);
                }
            }
            return result;
        }

        /// <summary>
        /// 原子写入新版本快照并追加审计日志。规则：
        /// <list type="bullet">
        ///   <item><description>doc 非空；doc.ModPackageId 非空白（否则 <see cref="ArgumentException"/>）。</description></item>
        ///   <item><description>doc.Version &gt;= 1，且严格大于该 Mod 已存在的最高版本文件号（包括损坏文件所占的号）；
        ///   否则抛 <see cref="InvalidOperationException"/>，已有文件一个字节都不会被改动。</description></item>
        ///   <item><description>新文件用 <see cref="RcleAtomicFile"/> 原子落盘，且不做 .bak 备份（旧版本本身就是不可变历史）。</description></item>
        ///   <item><description>返回传入的同一个 doc 实例；不修改其中除文件写入外的任何内容（ContentHash 由引擎负责计算）。</description></item>
        /// </list>
        /// </summary>
        public GlossaryDocument SaveNewVersion(GlossaryDocument doc)
        {
            if (doc == null) throw new ArgumentNullException("doc");
            if (string.IsNullOrWhiteSpace(doc.ModPackageId)) throw new ArgumentException("doc.ModPackageId is required", "doc");
            if (doc.Version < 1) throw new ArgumentException("doc.Version must be >= 1", "doc");
            if (doc.Version == int.MaxValue) throw new ArgumentException("doc.Version is too large", "doc");
            string packageId = doc.ModPackageId.Trim();
            string path = _layout.GlossaryVersionPath(packageId, doc.Version);

            lock (GetSaveGate(packageId))
            {
                List<KeyValuePair<int, string>> files = ListVersionFiles(packageId);
                int highest = 0;
                foreach (KeyValuePair<int, string> file in files)
                {
                    if (file.Key > highest) highest = file.Key;
                }
                if (doc.Version <= highest)
                {
                    throw new InvalidOperationException("glossary version " + doc.Version + " must be greater than the highest existing version " + highest + " for '" + packageId + "'; existing versions are immutable");
                }
                if (File.Exists(path))
                {
                    // 与上一条防护重复，但覆盖“最高文件号解析失败/文件名异常”的极端情况。
                    throw new InvalidOperationException("glossary version file already exists for '" + packageId + "' version " + doc.Version + "; refusing to overwrite");
                }

                // 版本快照是不可变事实源：只创建新文件，不产生 .bak，绝不覆盖。
                RcleAtomicFile.WriteAllText(path, RcleJson.SerializeForStorage(doc), false);
                AppendUnloggedChanges(packageId, doc);
            }
            return doc;
        }

        /// <summary>读取 glossary_log.jsonl（按文件顺序）。无文件返回空列表；坏行跳过并记警告。</summary>
        public List<GlossaryChange> LoadLog(string packageId)
        {
            EnsurePackageId(packageId);
            var result = new List<GlossaryChange>();
            string path = _layout.GlossaryLogPath(packageId);
            if (!File.Exists(path)) return result;

            string[] lines;
            try
            {
                lines = File.ReadAllLines(path, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Warn("glossaryLogUnreadable:" + packageId + ":" + ex.Message);
                return result;
            }
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    GlossaryChange change = RcleJson.Deserialize<GlossaryChange>(line);
                    if (change != null) result.Add(change);
                    else Warn("glossaryLogLineIgnored:" + (i + 1) + ":null");
                }
                catch (Exception ex)
                {
                    Warn("glossaryLogLineIgnored:" + (i + 1) + ":" + ex.Message);
                }
            }
            return result;
        }

        /// <summary>清空本实例累积的警告（便于长生命周期服务观察最近一次调用的警告）。</summary>
        public void ClearWarnings()
        {
            lock (_sync) { _warnings.Clear(); }
        }

        /// <summary>构造 Version=0 的空文档，字段与 <see cref="LoadCurrent"/> 在无文件时的返回一致。</summary>
        public static GlossaryDocument CreateEmptyDocument(string packageId)
        {
            return new GlossaryDocument
            {
                SchemaVersion = 1,
                ModPackageId = (packageId ?? "").Trim(),
                Version = 0,
                CreatedAtUtc = "",
                UpdatedAtUtc = "",
                PreviousContentHash = "",
                ContentHash = "",
                Terms = new List<GlossaryTerm>(),
                Conflicts = new List<GlossaryConflict>(),
                ChangeLog = new List<GlossaryChange>()
            };
        }

        // ---------------------------------------------------------------- loading helpers

        private static void EnsurePackageId(string packageId)
        {
            if (string.IsNullOrWhiteSpace(packageId)) throw new ArgumentException("packageId is required", "packageId");
        }

        private object GetSaveGate(string packageId)
        {
            string key = Path.GetFullPath(_layout.GlossaryDir(packageId));
            return SaveGates.GetOrAdd(key, delegate { return new object(); });
        }

        private void Warn(string message)
        {
            lock (_sync)
            {
                if (_warnings.Count >= 500) _warnings.RemoveAt(0);
                _warnings.Add(message);
            }
        }

        /// <summary>列出该 Mod glossary 目录下版本号合法的文件（升序，含损坏文件）。</summary>
        private List<KeyValuePair<int, string>> ListVersionFiles(string packageId)
        {
            var result = new List<KeyValuePair<int, string>>();
            string dir = _layout.GlossaryDir(packageId);
            if (!Directory.Exists(dir)) return result;
            string[] paths;
            try
            {
                paths = Directory.GetFiles(dir, "Glossary_v*.json");
            }
            catch (Exception ex)
            {
                Warn("glossaryDirUnreadable:" + packageId + ":" + ex.Message);
                return result;
            }
            foreach (string path in paths)
            {
                Match m = VersionFileRegex.Match(Path.GetFileName(path));
                if (!m.Success) continue;
                int version;
                if (!int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out version)) continue;
                if (version < 1) continue;
                result.Add(new KeyValuePair<int, string>(version, path));
            }
            result.Sort(delegate(KeyValuePair<int, string> a, KeyValuePair<int, string> b)
            {
                int c = a.Key.CompareTo(b.Key);
                if (c != 0) return c;
                return string.CompareOrdinal(a.Value, b.Value);
            });
            return result;
        }

        private GlossaryDocument TryLoadFile(string packageId, int expectedVersion, string path)
        {
            string text;
            try
            {
                text = File.ReadAllText(path, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Warn("glossaryVersionUnreadable:" + expectedVersion + ":" + ex.Message);
                return null;
            }

            GlossaryDocument doc;
            try
            {
                doc = RcleJson.Deserialize<GlossaryDocument>(text);
            }
            catch (Exception ex)
            {
                Warn("glossaryVersionCorrupt:" + expectedVersion + ":" + ex.Message);
                return null;
            }
            if (doc == null)
            {
                Warn("glossaryVersionCorrupt:" + expectedVersion + ":null");
                return null;
            }
            if (doc.Version != expectedVersion)
            {
                Warn("glossaryVersionMismatch:file=" + expectedVersion + ":doc=" + doc.Version);
                return null;
            }
            if (string.IsNullOrWhiteSpace(doc.ModPackageId)
                || !string.Equals(doc.ModPackageId.Trim(), packageId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                Warn("glossaryPackageMismatch:file=" + expectedVersion + ":doc=" + (doc.ModPackageId ?? ""));
                return null;
            }
            NormalizeLists(doc);
            return doc;
        }

        /// <summary>把历史/手工文件里缺失的列表补成空列表（只修复内存对象，不改磁盘，不视为内容变化）。</summary>
        public static void NormalizeLists(GlossaryDocument doc)
        {
            if (doc == null) return;
            if (doc.Terms == null) doc.Terms = new List<GlossaryTerm>();
            if (doc.Conflicts == null) doc.Conflicts = new List<GlossaryConflict>();
            if (doc.ChangeLog == null) doc.ChangeLog = new List<GlossaryChange>();
            if (doc.PreviousContentHash == null) doc.PreviousContentHash = "";
            if (doc.ContentHash == null) doc.ContentHash = "";
        }

        // ---------------------------------------------------------------- audit log append

        /// <summary>
        /// 把 doc.ChangeLog 中尚未出现在 glossary_log.jsonl 的条目按顺序追加。去重键覆盖所有字段，
        /// 因此同一文档重复保存（正常情况下会被 SaveNewVersion 拒绝）或日志重放都不会产生重复行。
        /// 日志读取/写入失败只警告，不影响版本快照这一事实源。
        /// </summary>
        private void AppendUnloggedChanges(string packageId, GlossaryDocument doc)
        {
            try
            {
                if (doc.ChangeLog == null || doc.ChangeLog.Count == 0) return;
                string logPath = _layout.GlossaryLogPath(packageId);
                var existing = new HashSet<string>(StringComparer.Ordinal);
                if (File.Exists(logPath))
                {
                    try
                    {
                        foreach (string line in File.ReadLines(logPath, Encoding.UTF8))
                        {
                            if (string.IsNullOrWhiteSpace(line)) continue;
                            try
                            {
                                GlossaryChange c = RcleJson.Deserialize<GlossaryChange>(line);
                                if (c != null) existing.Add(ChangeKey(c));
                            }
                            catch
                            {
                                // 单行损坏（如崩溃截断）忽略：它不影响以后追加的完整性。
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Warn("glossaryLogUnreadableForAppend:" + packageId + ":" + ex.Message);
                    }
                }
                foreach (GlossaryChange change in doc.ChangeLog)
                {
                    if (change == null) continue;
                    string key = ChangeKey(change);
                    if (!existing.Add(key)) continue;
                    RcleAtomicFile.AppendLine(logPath, RcleJson.Serialize(change));
                }
            }
            catch (Exception ex)
            {
                Warn("glossaryLogAppendFailed:" + packageId + ":" + ex.Message);
            }
        }

        private static string ChangeKey(GlossaryChange c)
        {
            return (c.Version.ToString(CultureInfo.InvariantCulture)
                + "\u001f" + (c.AtUtc ?? "")
                + "\u001f" + (c.Actor ?? "")
                + "\u001f" + (c.Operation ?? "")
                + "\u001f" + (c.TermId ?? "")
                + "\u001f" + (c.BatchId ?? "")
                + "\u001f" + (c.SourceTerm ?? "")
                + "\u001f" + (c.SenseId ?? "")
                + "\u001f" + (c.PreviousTarget ?? "")
                + "\u001f" + (c.NewTarget ?? "")
                + "\u001f" + (c.PreviousStatus ?? "")
                + "\u001f" + (c.NewStatus ?? "")
                + "\u001f" + (c.Note ?? ""));
        }
    }
}
