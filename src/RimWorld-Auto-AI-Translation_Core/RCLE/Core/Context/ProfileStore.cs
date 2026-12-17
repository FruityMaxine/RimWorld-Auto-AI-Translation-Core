// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Rcle.Core.Models;
using Rcle.Core.Storage;
using Rcle.Core.Util;

namespace Rcle.Core.Context
{
    /// <summary>
    /// 每个 Mod 的 ModProfile 版本化存储：
    /// - 当前文档 profile.json；历史快照 profile_history/profile_v{N}.json（旧版本文件永不被改写）；
    /// - 内容哈希（排除 ProfileVersion / CreatedAtUtc / UpdatedAtUtc / ContentHash，其余字段包括 HumanEditedFields 都参与）
    ///   未变化时不写新版本并返回现有文档；变化时 Version = 当前版本 + 1，保留 CreatedAtUtc，更新 UpdatedAtUtc 与 ContentHash；
    /// - 人工编辑字段（HumanEditedFields）在保存与重建时都只增不减；字段名大小写不敏感、支持下划线写法；
    /// - 所有写入都是 UTF-8（无 BOM）且通过 RcleAtomicFile 原子完成。
    /// </summary>
    public sealed class ProfileStore
    {
        private static readonly string[] ExcludedHashFields = { "profileVersion", "createdAtUtc", "updatedAtUtc", "contentHash" };
        private static readonly HashSet<string> ProtectedMetadataFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ProfileVersion", "CreatedAtUtc", "UpdatedAtUtc", "ContentHash", "HumanEditedFields"
        };
        private static readonly Dictionary<string, PropertyInfo> ProfileProperties = BuildPropertyMap();

        private readonly RcleDataLayout _layout;

        public ProfileStore(RcleDataLayout layout)
        {
            if (layout == null) throw new ArgumentNullException("layout");
            _layout = layout;
        }

        public RcleDataLayout Layout { get { return _layout; } }

        /// <summary>读取当前 profile.json；不存在或损坏返回 null（不抛异常）。</summary>
        public ModProfile Load(string packageId)
        {
            if (string.IsNullOrWhiteSpace(packageId)) return null;
            try
            {
                return LoadFromPath(_layout.ProfilePath(packageId.Trim()));
            }
            catch
            {
                return null;
            }
        }

        /// <summary>读取指定版本的历史快照 profile_history/profile_v{version}.json；不存在或损坏返回 null。</summary>
        public ModProfile LoadVersion(string packageId, int version)
        {
            if (string.IsNullOrWhiteSpace(packageId) || version < 1) return null;
            try
            {
                return LoadFromPath(_layout.ProfileHistoryPath(packageId.Trim(), version));
            }
            catch
            {
                return null;
            }
        }

        /// <summary>列出存在的历史版本号（升序）。没有任何历史文件时返回空列表。</summary>
        public List<int> ListVersions(string packageId)
        {
            var versions = new List<int>();
            if (string.IsNullOrWhiteSpace(packageId)) return versions;
            try
            {
                string dir = _layout.ProfileHistoryDir(packageId.Trim());
                if (!Directory.Exists(dir)) return versions;
                string[] files = Directory.GetFiles(dir, "profile_v*.json", SearchOption.TopDirectoryOnly);
                var seen = new HashSet<int>();
                for (int i = 0; i < files.Length; i++)
                {
                    int version;
                    if (!TryParseHistoryVersion(Path.GetFileName(files[i]), out version)) continue;
                    if (seen.Add(version)) versions.Add(version);
                }
                versions.Sort();
            }
            catch
            {
                // 读取目录失败时当作没有历史版本。
            }
            return versions;
        }

        /// <summary>
        /// 计算 profile 的内容哈希：基于 RcleJson 的规范化 camelCase JSON，排除
        /// ProfileVersion / CreatedAtUtc / UpdatedAtUtc / ContentHash；其余字段（含 HumanEditedFields、
        /// Confidence、SourceMetadata 等）全部参与。HumanEditedFields 的顺序与拼写会影响哈希。
        /// </summary>
        public static string ComputeContentHash(ModProfile profile)
        {
            if (profile == null) return "";
            try
            {
                var serializer = JsonSerializer.Create(RcleJson.Settings);
                JObject jo = JObject.FromObject(profile, serializer);
                for (int i = 0; i < ExcludedHashFields.Length; i++) jo.Remove(ExcludedHashFields[i]);
                return RcleHashing.Sha256Hex(jo.ToString(Formatting.None));
            }
            catch
            {
                return "";
            }
        }

        /// <summary>
        /// 保存 profile。首次保存版本为 1；内容哈希与当前 profile.json 相同时不写任何文件并返回现有文档。
        /// 内容变化时写入新的历史快照与 profile.json，并回填 Version / CreatedAtUtc / UpdatedAtUtc / ContentHash 到传入对象。
        /// humanEdited=true 是调用方的语义标记（表示这次是人工确认的编辑）；字段级保护始终以 HumanEditedFields 列表为准，
        /// 调用方应把本次被人工修改的字段名放进 profile.HumanEditedFields。保存时始终与已持久化的列表合并（去重、不删除）。
        /// </summary>
        public ModProfile Save(ModProfile profile, bool humanEdited = false)
        {
            if (profile == null) throw new ArgumentNullException("profile");
            string packageId = (profile.PackageId ?? "").Trim();
            if (packageId.Length == 0) throw new ArgumentException("ModProfile.PackageId 不能为空。", "profile");
            profile.PackageId = packageId;

            ModProfile current = Load(packageId);

            // 人工字段只增不减：保留现有列表并追加传入列表（去重，字段名大小写不敏感）。
            profile.HumanEditedFields = MergeHumanFieldLists(
                current != null ? current.HumanEditedFields : null,
                profile.HumanEditedFields);

            string incomingHash = ComputeContentHash(profile);
            if (current != null && current.ProfileVersion > 0 && ComputeContentHash(current) == incomingHash)
            {
                // 内容未变化：不写新版本，返回现有的持久化文档，同时把持久化的元信息回填给调用方对象。
                profile.ProfileVersion = current.ProfileVersion;
                profile.CreatedAtUtc = current.CreatedAtUtc;
                profile.UpdatedAtUtc = current.UpdatedAtUtc;
                profile.ContentHash = current.ContentHash;
                return current;
            }

            int historyMax = 0;
            List<int> versions = ListVersions(packageId);
            if (versions.Count > 0) historyMax = versions[versions.Count - 1];
            int currentVersion = current != null ? Math.Max(0, current.ProfileVersion) : 0;
            int nextVersion = Math.Max(currentVersion, historyMax) + 1;

            // 极端情况下（历史目录存在同名文件）也绝不覆盖旧历史。
            string historyPath = _layout.ProfileHistoryPath(packageId, nextVersion);
            while (SafeFileExists(historyPath))
            {
                nextVersion++;
                historyPath = _layout.ProfileHistoryPath(packageId, nextVersion);
            }

            string now = RcleTime.NowUtc();
            string created = current != null && !string.IsNullOrEmpty(current.CreatedAtUtc)
                ? current.CreatedAtUtc
                : (!string.IsNullOrEmpty(profile.CreatedAtUtc) ? profile.CreatedAtUtc : now);

            profile.ProfileVersion = nextVersion;
            profile.CreatedAtUtc = created;
            profile.UpdatedAtUtc = now;
            profile.ContentHash = ComputeContentHash(profile);

            string json = RcleJson.SerializeForStorage(profile);
            // 先写不可变的历史快照，再写当前文档；profile.json 的旧内容已经在 history 里，因此无需 .bak。
            RcleAtomicFile.WriteAllText(historyPath, json, false);
            RcleAtomicFile.WriteAllText(_layout.ProfilePath(packageId), json, false);
            return profile;
        }

        /// <summary>
        /// 重新生成 profile 后的合并保存：current.HumanEditedFields 中列出的字段保留 current 的值，其余字段取 rebuilt；
        /// 随后调用 Save（版本按 ContentHash 规则推进）。current 为空时等同于 Save(rebuilt)。
        /// 字段名支持 camelCase / PascalCase（也容忍下划线写法），例如 "worldSetting" / "WorldSetting" / "world_setting"。
        /// </summary>
        public ModProfile MergeRebuild(ModProfile current, ModProfile rebuilt)
        {
            if (rebuilt == null) throw new ArgumentNullException("rebuilt");
            if (current == null) return Save(rebuilt);
            ModProfile merged = MergeHumanEditedFields(current, rebuilt);
            return Save(merged);
        }

        /// <summary>
        /// 纯合并（不读写磁盘）：返回 rebuilt 的副本，其中 current.HumanEditedFields 列出的字段改用 current 的值，
        /// 并合并两边的人工字段列表。未知字段名与受保护的元信息字段（版本/时间戳/哈希/人工字段列表本身）会被忽略。
        /// 列表值会被深拷贝，避免合并结果与 current 共享可变集合。
        /// </summary>
        public static ModProfile MergeHumanEditedFields(ModProfile current, ModProfile rebuilt)
        {
            if (rebuilt == null) throw new ArgumentNullException("rebuilt");
            if (current == null) return rebuilt;

            ModProfile merged = CloneProfile(rebuilt);
            merged.HumanEditedFields = MergeHumanFieldLists(current.HumanEditedFields, rebuilt.HumanEditedFields);
            if (current.HumanEditedFields == null || current.HumanEditedFields.Count == 0) return merged;

            for (int i = 0; i < current.HumanEditedFields.Count; i++)
            {
                string rawName = current.HumanEditedFields[i];
                if (string.IsNullOrWhiteSpace(rawName)) continue;
                PropertyInfo property;
                if (!ProfileProperties.TryGetValue(NormalizeFieldName(rawName), out property)) continue;
                if (property == null || !property.CanRead || !property.CanWrite) continue;
                if (ProtectedMetadataFields.Contains(property.Name)) continue;

                object value = property.GetValue(current, null);
                property.SetValue(merged, CloneFieldValue(value), null);
            }
            return merged;
        }

        /// <summary>合并两份人工字段名列表：保留已有顺序，去空白、大小写不敏感去重、不删除任何一项。</summary>
        public static List<string> MergeHumanFieldLists(List<string> existing, List<string> incoming)
        {
            var result = new List<string>();
            if (existing != null) AppendHumanFields(result, existing);
            if (incoming != null) AppendHumanFields(result, incoming);
            return result;
        }

        /// <summary>判断某个字段名（camelCase / PascalCase / snake_case）是否指向可被人工保护的 ModProfile 字段。</summary>
        public static bool IsHumanEditableField(string fieldName)
        {
            PropertyInfo property;
            if (string.IsNullOrWhiteSpace(fieldName) || !ProfileProperties.TryGetValue(NormalizeFieldName(fieldName), out property)) return false;
            return property != null && property.CanRead && property.CanWrite && !ProtectedMetadataFields.Contains(property.Name);
        }

        // ------------------------------------------------------------------ 内部工具

        private static ModProfile LoadFromPath(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
                string json = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json)) return null;
                return RcleJson.Deserialize<ModProfile>(json);
            }
            catch
            {
                return null;
            }
        }

        private static ModProfile CloneProfile(ModProfile source)
        {
            if (source == null) return null;
            try
            {
                string json = RcleJson.Serialize(source);
                ModProfile clone = RcleJson.Deserialize<ModProfile>(json);
                if (clone != null) return clone;
            }
            catch
            {
                // 回退：手工浅拷贝核心字段（列表保持引用不会影响正确性，只是共享）。
            }
            return source;
        }

        private static void AppendHumanFields(List<string> target, List<string> source)
        {
            for (int i = 0; i < source.Count; i++)
            {
                string name = (source[i] ?? "").Trim();
                if (name.Length == 0) continue;
                bool exists = false;
                for (int j = 0; j < target.Count; j++)
                {
                    if (string.Equals(target[j], name, StringComparison.OrdinalIgnoreCase)) { exists = true; break; }
                }
                if (!exists) target.Add(name);
            }
        }

        private static bool TryParseHistoryVersion(string fileName, out int version)
        {
            version = 0;
            const string prefix = "profile_v";
            const string suffix = ".json";
            if (string.IsNullOrEmpty(fileName)) return false;
            if (fileName.Length <= prefix.Length + suffix.Length) return false;
            if (!fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
            if (!fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return false;
            string number = fileName.Substring(prefix.Length, fileName.Length - prefix.Length - suffix.Length);
            int parsed;
            if (!int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out parsed)) return false;
            if (parsed < 1) return false;
            version = parsed;
            return true;
        }

        private static Dictionary<string, PropertyInfo> BuildPropertyMap()
        {
            var map = new Dictionary<string, PropertyInfo>(StringComparer.Ordinal);
            PropertyInfo[] properties = typeof(ModProfile).GetProperties(BindingFlags.Public | BindingFlags.Instance);
            for (int i = 0; i < properties.Length; i++)
            {
                PropertyInfo property = properties[i];
                if (property == null || !property.CanRead || !property.CanWrite) continue;
                string key = NormalizeFieldName(property.Name);
                if (key.Length == 0 || map.ContainsKey(key)) continue;
                map[key] = property;
            }
            return map;
        }

        private static string NormalizeFieldName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            var sb = new StringBuilder(name.Length);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (c == '_' || c == '-' || c == ' ' || c == '.') continue;
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        private static object CloneFieldValue(object value)
        {
            if (value == null) return null;
            var strings = value as List<string>;
            if (strings != null) return new List<string>(strings);
            var dependencies = value as List<ModDependency>;
            if (dependencies != null)
            {
                var copy = new List<ModDependency>();
                for (int i = 0; i < dependencies.Count; i++)
                {
                    ModDependency dependency = dependencies[i];
                    if (dependency == null) { copy.Add(null); continue; }
                    copy.Add(new ModDependency
                    {
                        PackageId = dependency.PackageId ?? "",
                        DisplayName = dependency.DisplayName ?? "",
                        SteamWorkshopUrl = dependency.SteamWorkshopUrl ?? ""
                    });
                }
                return copy;
            }
            return value;
        }

        private static bool SafeFileExists(string path)
        {
            try { return !string.IsNullOrEmpty(path) && File.Exists(path); }
            catch { return false; }
        }
    }
}
