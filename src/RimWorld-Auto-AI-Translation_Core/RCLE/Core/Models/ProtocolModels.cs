using System;
using System.Collections.Generic;

namespace Rcle.Core.Models
{
    /// <summary>One term hint attached to an item (cheap, helps the model choose the right sense).</summary>
    public sealed class RcleTermHint
    {
        public string SourceTerm { get; set; }
        public string SenseId { get; set; }
        public string TargetTerm { get; set; }
        public string Status { get; set; }
    }

    public sealed class RcleRequestItem
    {
        public string Id { get; set; }
        public string SourceText { get; set; }
        public string SourceKind { get; set; }
        public string DefType { get; set; }
        public string DefName { get; set; }
        public string Field { get; set; }
        public string FieldPath { get; set; }
        public string SourceFile { get; set; }
        public string SurroundingContext { get; set; }
        public Dictionary<string, string> NeighbourFields { get; set; }
        public string ParentDef { get; set; }
        public List<RcleTermHint> TermHints { get; set; }
    }

    public sealed class RcleTermPayload
    {
        public string SourceTerm { get; set; }
        public string TargetTerm { get; set; }
        public string SenseId { get; set; }
        public string Definition { get; set; }
        public string Domain { get; set; }
        public string UsageCondition { get; set; }
        public string Status { get; set; }
        public double Confidence { get; set; }
    }

    public sealed class RcleGlossaryPayload
    {
        public int Version { get; set; }
        public string Scope { get; set; }
        public List<RcleTermPayload> Terms { get; set; } = new List<RcleTermPayload>();
    }

    public sealed class RcleProjectInfo
    {
        public string Name { get; set; }
        public string DefaultTargetLanguage { get; set; }
    }

    public sealed class RcleModInfo
    {
        public string PackageId { get; set; }
        public string Name { get; set; }
        public string Author { get; set; }
        public string ModVersion { get; set; }
        public string WorkshopId { get; set; }
        public ModProfile Profile { get; set; }
    }

    public sealed class RcleBatchInfo
    {
        public string BatchId { get; set; }
        public int BatchIndex { get; set; }
        public int TotalBatches { get; set; }
        public bool IsFinal { get; set; }
    }

    /// <summary>
    /// Structured batch request (protocol rcle.batch.v1). This is what is serialized as the
    /// user message / content sent to the model. It carries project, per-mod profile,
    /// versioned glossary, batch info and item-level XML context on every request.
    /// </summary>
    public sealed class RcleBatchRequest
    {
        public string ProtocolVersion { get; set; } = "rcle.batch.v1";
        public RcleProjectInfo Project { get; set; }
        public RcleModInfo Mod { get; set; }
        public TargetLanguageSpec TargetLanguage { get; set; }
        public RcleGlossaryPayload Glossary { get; set; }
        public RcleBatchInfo TranslationBatch { get; set; }
        public List<RcleRequestItem> Items { get; set; } = new List<RcleRequestItem>();
    }

    /// <summary>One entry in the model's "translations" array.</summary>
    public sealed class RcleTranslationResponseItem
    {
        public string Id { get; set; }
        public string Translation { get; set; }
        public double? Confidence { get; set; }
    }

    public sealed class RcleUncertainItem
    {
        public string Id { get; set; }
        public string Reason { get; set; }
    }

    /// <summary>Structured model output (inside the assistant message content text).</summary>
    public sealed class RcleBatchResponse
    {
        public string BatchId { get; set; }
        public List<RcleTranslationResponseItem> Translations { get; set; } = new List<RcleTranslationResponseItem>();
        public List<GlossaryAddition> GlossaryAdditions { get; set; } = new List<GlossaryAddition>();
        public List<RcleUncertainItem> UncertainItems { get; set; } = new List<RcleUncertainItem>();
    }

    /// <summary>Per-input-item outcome after parsing + validation. Missing/invalid items have Accepted=false.</summary>
    public sealed class RcleItemOutcome
    {
        public string UnitId { get; set; }
        public string Translation { get; set; }
        public double? Confidence { get; set; }
        public bool Accepted { get; set; }
        public List<string> Issues { get; set; } = new List<string>();
        public bool Uncertain { get; set; }
        public string UncertainReason { get; set; }
    }

    /// <summary>Result of parsing one assistant message against its request.</summary>
    public sealed class RcleParsedResponse
    {
        public bool Parsed { get; set; }
        public string Error { get; set; }
        public string BatchId { get; set; }
        public List<RcleItemOutcome> Items { get; set; } = new List<RcleItemOutcome>();
        public List<GlossaryAddition> GlossaryAdditions { get; set; } = new List<GlossaryAddition>();
        public List<string> Warnings { get; set; } = new List<string>();
    }
}
