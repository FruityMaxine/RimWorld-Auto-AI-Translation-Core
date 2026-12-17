using System;
using System.Collections.Generic;

namespace Rcle.Core.Models
{
    /// <summary>
    /// Canonical translation states. Kept as constants instead of a closed enum so that
    /// future channels (cloud review, pack import, ...) can be added without breaking
    /// deserialization of older records.
    /// </summary>
    public static class TranslationStates
    {
        public const string Ai = "ai";
        public const string AiReviewed = "aiReviewed";
        /// <summary>Imported from an existing local pack. Treated as user-owned: never auto-overwritten.</summary>
        public const string Imported = "imported";
        /// <summary>Human edit. Highest priority; AI output must never overwrite it.</summary>
        public const string Manual = "manual";
        /// <summary>Human locked. Highest priority and additionally used as a hard constraint for reviews.</summary>
        public const string ManualLocked = "manualLocked";

        public static bool IsHumanOwned(string state)
        {
            return string.Equals(state, Manual, StringComparison.OrdinalIgnoreCase)
                || string.Equals(state, ManualLocked, StringComparison.OrdinalIgnoreCase)
                || string.Equals(state, Imported, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsAccepted(string state)
        {
            return string.Equals(state, Ai, StringComparison.OrdinalIgnoreCase)
                || string.Equals(state, AiReviewed, StringComparison.OrdinalIgnoreCase)
                || IsHumanOwned(state);
        }
    }

    /// <summary>Where a piece of text was collected from.</summary>
    public static class TranslationKinds
    {
        public const string Keyed = "Keyed";
        public const string Defs = "Defs";
        public const string DefInjected = "DefInjected";
        public const string Runtime = "Runtime";
    }

    public static class RunStatuses
    {
        public const string Pending = "pending";
        public const string Running = "running";
        public const string Completed = "completed";
        public const string CompletedWithFailures = "completedWithFailures";
        public const string Failed = "failed";
    }

    /// <summary>
    /// One addressable, translatable text unit. <see cref="Id"/> is a deterministic locator id
    /// (mod + file + def + field path + occurrence), independent from the text content so that
    /// an edited source keeps the same id and the old translation can be invalidated by hash.
    /// </summary>
    public sealed class TranslationUnit
    {
        public string Id { get; set; }
        public string ModPackageId { get; set; }
        public string SourceKind { get; set; }
        /// <summary>Export key used by the existing language pack: keyed key or "DefName.fieldPath".</summary>
        public string Key { get; set; }
        public string DefType { get; set; }
        public string DefName { get; set; }
        public string Field { get; set; }
        /// <summary>Field path relative to the def, e.g. "description" or "verbs.0.label".</summary>
        public string FieldPath { get; set; }
        public string SourceFile { get; set; }
        public string SourceLanguage { get; set; }
        public string SourceText { get; set; }
        public string SurroundingContext { get; set; }
        public Dictionary<string, string> NeighbourFields { get; set; }
        public string ParentDef { get; set; }
        public int OccurrenceIndex { get; set; }
        public string SourceHash { get; set; }
        public string FileFingerprint { get; set; }

        public TranslationUnit Clone()
        {
            var clone = (TranslationUnit)MemberwiseClone();
            if (NeighbourFields != null) clone.NeighbourFields = new Dictionary<string, string>(NeighbourFields, StringComparer.OrdinalIgnoreCase);
            return clone;
        }
    }

    /// <summary>A single persistent translation memory record (latest revision is authoritative).</summary>
    public sealed class TranslationRecord
    {
        public string ModPackageId { get; set; }
        public string UnitId { get; set; }
        public string TargetLanguage { get; set; }
        public string SourceHash { get; set; }
        public string SourceText { get; set; }
        public string Translation { get; set; }
        public string State { get; set; }
        public int Revision { get; set; }
        public string BatchId { get; set; }
        public int GlossaryVersion { get; set; }
        public double? Confidence { get; set; }
        public string Provider { get; set; }
        public string Model { get; set; }
        public string UpdatedAtUtc { get; set; }
        public string Note { get; set; }
    }

    /// <summary>Keyed item read from a language XML file.</summary>
    public sealed class KeyedSourceItem
    {
        public string Key { get; set; }
        public string Text { get; set; }
        public string SourceFile { get; set; }
        public string SourceLanguage { get; set; }
    }

    /// <summary>One candidate extracted from a Defs XML file with semantic context.</summary>
    public sealed class DefTextCandidate
    {
        public string DefType { get; set; }
        public string DefName { get; set; }
        public string Field { get; set; }
        public string FieldPath { get; set; }
        public string Text { get; set; }
        public string ParentDef { get; set; }
        public string SurroundingContext { get; set; }
        public Dictionary<string, string> NeighbourFields { get; set; }
        public string SourceFile { get; set; }
        public int OccurrenceIndex { get; set; }
    }
}
