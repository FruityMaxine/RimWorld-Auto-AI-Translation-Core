using System;
using System.Collections.Generic;
using System.IO;
using Rcle.Core.Glossary;
using Rcle.Core.Models;
using Rcle.Core.Storage;
using Rcle.Core.Util;

namespace Rcle.Tests
{
    /// <summary>Shared builders for the Glossary/Consistency test files (does not modify TestWorkspace).</summary>
    internal static class GlossaryTestKit
    {
        public static GlossaryAddition Add(string source, string target, string sense = null, string definition = "", string domain = "",
            string usageCondition = "", double confidence = 0.9, string[] evidence = null, string[] examples = null)
        {
            return new GlossaryAddition
            {
                SourceTerm = source,
                TargetTerm = target,
                SenseId = sense,
                Definition = definition,
                Domain = domain,
                UsageCondition = usageCondition,
                Confidence = confidence,
                SourceEvidence = evidence != null ? new List<string>(evidence) : null,
                Examples = examples != null ? new List<string>(examples) : null
            };
        }

        public static GlossaryStore NewStore(TestWorkspace ws)
        {
            return new GlossaryStore(new RcleDataLayout(ws.DataRoot));
        }

        public static GlossaryEngine NewEngine(TestWorkspace ws)
        {
            return new GlossaryEngine(NewStore(ws));
        }

        /// <summary>Fresh store + engine, ensures v1 and returns the v1 document.</summary>
        public static GlossaryDocument NewInitialized(TestWorkspace ws, string packageId, out GlossaryEngine engine)
        {
            engine = NewEngine(ws);
            var v0 = engine.LoadOrCreate(packageId);
            return engine.EnsureInitialVersion(v0);
        }

        public static GlossaryTerm Find(GlossaryDocument doc, string sourceTerm, string senseId)
        {
            string sourceKey = RcleIds.NormalizeTermKey(sourceTerm);
            string senseKey = RcleIds.NormalizeSenseKey(senseId);
            foreach (var t in doc.Terms)
            {
                if (t == null) continue;
                if (RcleIds.NormalizeTermKey(t.SourceTerm) == sourceKey && RcleIds.NormalizeSenseKey(t.SenseId) == senseKey) return t;
            }
            return null;
        }

        public static GlossaryTerm FindById(GlossaryDocument doc, string termId)
        {
            foreach (var t in doc.Terms)
            {
                if (t != null && t.TermId == termId) return t;
            }
            return null;
        }

        public static GlossaryConflict FindConflict(GlossaryDocument doc, string conflictId)
        {
            foreach (var c in doc.Conflicts)
            {
                if (c != null && c.ConflictId == conflictId) return c;
            }
            return null;
        }

        public static List<GlossaryChange> ChangesFor(GlossaryDocument doc, int version)
        {
            var list = new List<GlossaryChange>();
            foreach (var c in doc.ChangeLog)
            {
                if (c != null && c.Version == version) list.Add(c);
            }
            return list;
        }

        public static string Sha256OfFile(string path)
        {
            return RcleHashing.Sha256FileHex(path);
        }

        /// <summary>Deep structural copy for before/after comparisons (JSON round-trip through the project's serializer).</summary>
        public static T Copy<T>(T value)
        {
            return RcleJson.Deserialize<T>(RcleJson.Serialize(value));
        }

        public static string Json(object value)
        {
            return RcleJson.Serialize(value);
        }

        public static string VersionPath(TestWorkspace ws, string packageId, int version)
        {
            return new RcleDataLayout(ws.DataRoot).GlossaryVersionPath(packageId, version);
        }

        public static string GlossaryDir(TestWorkspace ws, string packageId)
        {
            return new RcleDataLayout(ws.DataRoot).GlossaryDir(packageId);
        }

        public static string LogPath(TestWorkspace ws, string packageId)
        {
            return new RcleDataLayout(ws.DataRoot).GlossaryLogPath(packageId);
        }

        public static int CountFiles(string dir, string pattern)
        {
            if (!Directory.Exists(dir)) return 0;
            return Directory.GetFiles(dir, pattern).Length;
        }
    }
}
