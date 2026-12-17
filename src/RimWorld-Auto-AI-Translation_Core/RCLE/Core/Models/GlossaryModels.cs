using System;
using System.Collections.Generic;

namespace Rcle.Core.Models
{
    /// <summary>Glossary entry lifecycle. Values match the product specification (Candidate, Approved, ...).</summary>
    public static class GlossaryStatuses
    {
        public const string Candidate = "Candidate";
        public const string Approved = "Approved";
        public const string Locked = "Locked";
        public const string Conflict = "Conflict";
        public const string Deprecated = "Deprecated";

        public static bool IsHumanProtected(string status)
        {
            return string.Equals(status, Approved, StringComparison.OrdinalIgnoreCase)
                || string.Equals(status, Locked, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsAiMutable(string status)
        {
            return string.Equals(status, Candidate, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>One sense of a term in one mod's private glossary. Same sourceTerm may appear with multiple senseIds.</summary>
    public sealed class GlossaryTerm
    {
        public string TermId { get; set; }
        public string ModPackageId { get; set; }
        public string SourceTerm { get; set; }
        public string TargetTerm { get; set; }
        public string SenseId { get; set; }
        public string Definition { get; set; }
        public string Domain { get; set; }
        public string UsageCondition { get; set; }
        public List<string> Examples { get; set; } = new List<string>();
        public List<string> SourceEvidence { get; set; } = new List<string>();
        public double Confidence { get; set; }
        public string Status { get; set; } = GlossaryStatuses.Candidate;
        public int FirstSeenVersion { get; set; }
        public int LastConfirmedVersion { get; set; }
        public string CreatedBy { get; set; }
        public string UpdatedAtUtc { get; set; }
        public bool HumanModified { get; set; }
        public int UsageCount { get; set; }
    }

    /// <summary>Proposal returned by the AI or by a human for review.</summary>
    public sealed class GlossaryAddition
    {
        public string SourceTerm { get; set; }
        public string TargetTerm { get; set; }
        public string SenseId { get; set; }
        public string Definition { get; set; }
        public string Domain { get; set; }
        public string UsageCondition { get; set; }
        public List<string> Examples { get; set; }
        public List<string> SourceEvidence { get; set; }
        public double Confidence { get; set; }
    }

    public sealed class GlossaryConflict
    {
        public string ConflictId { get; set; }
        public string ModPackageId { get; set; }
        public string SourceTerm { get; set; }
        public string SenseId { get; set; }
        public string ExistingTermId { get; set; }
        public string ExistingTarget { get; set; }
        public string ProposedTarget { get; set; }
        public string ProposedDefinition { get; set; }
        public string ProposedDomain { get; set; }
        public double ProposedConfidence { get; set; }
        public string BatchId { get; set; }
        public string CreatedAtUtc { get; set; }
        /// <summary>Open / Resolved / Dismissed</summary>
        public string Status { get; set; } = "Open";
        public string Resolution { get; set; }
        public string ResolvedBy { get; set; }
        public string ResolvedAtUtc { get; set; }
        public int Version { get; set; }
    }

    /// <summary>Audit record. Append-only; never edited once a glossary version has been saved.</summary>
    public sealed class GlossaryChange
    {
        public int Version { get; set; }
        public string AtUtc { get; set; }
        public string Actor { get; set; }
        public string Operation { get; set; }
        public string TermId { get; set; }
        public string BatchId { get; set; }
        public string SourceTerm { get; set; }
        public string SenseId { get; set; }
        public string PreviousTarget { get; set; }
        public string NewTarget { get; set; }
        public string PreviousStatus { get; set; }
        public string NewStatus { get; set; }
        public string Note { get; set; }
    }

    /// <summary>Immutable snapshot persisted as Glossary_v{Version}.json.</summary>
    public sealed class GlossaryDocument
    {
        public int SchemaVersion { get; set; } = 1;
        public string ModPackageId { get; set; }
        public int Version { get; set; }
        public string CreatedAtUtc { get; set; }
        public string UpdatedAtUtc { get; set; }
        public string PreviousContentHash { get; set; } = "";
        public string ContentHash { get; set; }
        public List<GlossaryTerm> Terms { get; set; } = new List<GlossaryTerm>();
        public List<GlossaryConflict> Conflicts { get; set; } = new List<GlossaryConflict>();
        public List<GlossaryChange> ChangeLog { get; set; } = new List<GlossaryChange>();

        public GlossaryDocument Clone()
        {
            // JSON round-trip avoids missing deep-copy fields when the model evolves.
            return Rcle.Core.Util.RcleJson.Deserialize<GlossaryDocument>(Rcle.Core.Util.RcleJson.Serialize(this));
        }
    }

    public sealed class GlossaryAppendResult
    {
        public bool Changed { get; set; }
        public int Version { get; set; }
        public int AddedTerms { get; set; }
        public int AddedConflicts { get; set; }
        public int Unchanged { get; set; }
        public List<GlossaryConflict> Conflicts { get; set; } = new List<GlossaryConflict>();
    }
}
