using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Rcle.Core.Models;
using Rcle.Core.Storage;
using Rcle.Core.Util;

namespace Rcle.Tests
{
    /// <summary>Disposable isolated temp workspace shared by all RCLE tests.</summary>
    public sealed class TestWorkspace : IDisposable
    {
        public string Root { get; private set; }

        public TestWorkspace(string label = "rcle-test")
        {
            Root = Path.Combine(Path.GetTempPath(), label + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string DataRoot { get { return Path.Combine(Root, "data"); } }
        public string ModsRoot { get { return Path.Combine(Root, "mods"); } }
        public string PackRoot { get { return Path.Combine(Root, "AI_Pack"); } }

        public RcleStore NewStore()
        {
            return new RcleStore(DataRoot);
        }

        public string WriteFile(string relativePath, string content)
        {
            string path = Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, content, new UTF8Encoding(false));
            return path;
        }

        public string ModDir(string packageId)
        {
            string dir = Path.Combine(ModsRoot, packageId);
            Directory.CreateDirectory(dir);
            return dir;
        }

        public string WriteModFile(string packageId, string relativePath, string content)
        {
            string path = Path.Combine(ModDir(packageId), relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, content, new UTF8Encoding(false));
            return path;
        }

        public TranslationUnit MakeUnit(string packageId, string key, string sourceText, string id = null)
        {
            var u = new TranslationUnit
            {
                Id = id ?? ("u_test_" + RcleHashing.ShortHex(packageId + "|" + key, 12)),
                ModPackageId = packageId,
                SourceKind = TranslationKinds.Keyed,
                Key = key,
                Field = key,
                FieldPath = key,
                SourceFile = "Keyed/Test.xml",
                SourceLanguage = "English",
                SourceText = sourceText,
                SourceHash = RcleHashing.Sha256Hex(sourceText),
                OccurrenceIndex = 0
            };
            return u;
        }

        public TranslationRecord MakeRecord(TranslationUnit unit, string translation, string lang = "zh-CN", string state = TranslationStates.Ai)
        {
            return new TranslationRecord
            {
                ModPackageId = unit.ModPackageId,
                UnitId = unit.Id,
                TargetLanguage = lang,
                SourceHash = unit.SourceHash,
                SourceText = unit.SourceText,
                Translation = translation,
                State = state
            };
        }

        public void Dispose()
        {
            try { if (Directory.Exists(Root)) Directory.Delete(Root, true); } catch { }
        }
    }
}
