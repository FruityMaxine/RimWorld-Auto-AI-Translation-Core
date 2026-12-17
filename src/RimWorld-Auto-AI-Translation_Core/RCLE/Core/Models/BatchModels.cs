using System;
using System.Collections.Generic;

namespace Rcle.Core.Models
{
    /// <summary>Dynamic batch budget derived from the actual model/API configuration (never a fixed string count).</summary>
    public sealed class ModelBudget
    {
        /// <summary>Total context window in tokens.</summary>
        public int ContextWindow { get; set; } = 128000;
        /// <summary>Tokens reserved for the model output of one request.</summary>
        public int MaxOutputTokens { get; set; } = 8192;
        /// <summary>Safety margin kept free (formatting, estimator error, hidden provider overhead).</summary>
        public int SafetyMarginTokens { get; set; } = 1500;
        /// <summary>Hard cap of items per request. 0 means only token limits apply.</summary>
        public int MaxItemsPerBatch { get; set; } = 0;
        /// <summary>Minimum estimated output tokens used to derive a lower bound for a batch.</summary>
        public int MinOutputTokensPerItem { get; set; } = 24;

        public int UsableInputTokens
        {
            get { return Math.Max(256, ContextWindow - MaxOutputTokens - SafetyMarginTokens); }
        }
    }

    public sealed class TokenUsage
    {
        public int PromptTokens { get; set; }
        public int CompletionTokens { get; set; }
        public int TotalTokens { get; set; }
        /// <summary>True when token counts were estimated locally instead of reported by the API.</summary>
        public bool Estimated { get; set; }
    }

    public sealed class BatchPlan
    {
        public string BatchId { get; set; }
        public List<TranslationUnit> Items { get; set; } = new List<TranslationUnit>();
        public int EstimatedBaseTokens { get; set; }
        public int EstimatedItemsTokens { get; set; }
        public int EstimatedInputTokens { get; set; }
        public int EstimatedOutputTokens { get; set; }
        /// <summary>True when this batch is an overflow split of a def that could not fit in one request.</summary>
        public bool IsSplitDef { get; set; }
    }

    public sealed class FailedItem
    {
        public string UnitId { get; set; }
        public string Reason { get; set; }
        public int Attempts { get; set; }
    }

    /// <summary>Persisted batch record. All numbers are real values produced by the run.</summary>
    public sealed class BatchRecord
    {
        public string BatchId { get; set; }
        public string ModPackageId { get; set; }
        public string TargetLanguage { get; set; }
        public int BatchIndex { get; set; }
        public int TotalBatchesAtPlanning { get; set; }
        public string Status { get; set; } = RunStatuses.Pending;
        public int GlossaryVersionUsed { get; set; }
        public int GlossaryVersionAfter { get; set; }
        public int ItemCount { get; set; }
        public int AcceptedCount { get; set; }
        public int FailedCount { get; set; }
        public int RetriedItems { get; set; }
        public int AttemptCount { get; set; }
        public int EstimatedInputTokens { get; set; }
        public int EstimatedOutputTokens { get; set; }
        public TokenUsage Usage { get; set; } = new TokenUsage();
        public string Provider { get; set; }
        public string Model { get; set; }
        public List<FailedItem> Failures { get; set; } = new List<FailedItem>();
        public string StartedAtUtc { get; set; }
        public string CompletedAtUtc { get; set; }
        public string Error { get; set; }
        public double? EstimatedCostUsd { get; set; }
        public List<string> RetriedUnitIds { get; set; } = new List<string>();
    }

    public sealed class ModRunSummary
    {
        public string ModPackageId { get; set; }
        public string Status { get; set; } = RunStatuses.Pending;
        public int BatchesExecuted { get; set; }
        public int ItemsConsidered { get; set; }
        public int ItemsReused { get; set; }
        public int ItemsTranslated { get; set; }
        public int ItemsFailed { get; set; }
        public int GlossaryVersion { get; set; }
        public int ConflictsCreated { get; set; }
        public int ConsistencyIssues { get; set; }
        public string Error { get; set; }
        public string StartedAtUtc { get; set; }
        public string CompletedAtUtc { get; set; }
        public List<FailedItem> Failures { get; set; } = new List<FailedItem>();
    }

    /// <summary>Aggregated state for the Modpack panel / coverage calculations.</summary>
    public sealed class ModStats
    {
        public string ModPackageId { get; set; }
        public string ModName { get; set; }
        public int UnitsTotal { get; set; }
        public int UnitsTranslated { get; set; }
        public int UnitsManual { get; set; }
        public int UnitsImported { get; set; }
        public int UnitsPending { get; set; }
        public int FailedItems { get; set; }
        public double Coverage { get; set; }
        public int GlossaryVersion { get; set; }
        public int GlossaryTerms { get; set; }
        public int OpenConflicts { get; set; }
        public int BatchesCompleted { get; set; }
        public int BatchesFailed { get; set; }
        public int TotalPromptTokens { get; set; }
        public int TotalCompletionTokens { get; set; }
        public string LastRunAtUtc { get; set; }
        public string LastRunStatus { get; set; }
    }

    public sealed class ModpackStats
    {
        public int Mods { get; set; }
        public int ModsScanned { get; set; }
        public int ModsTranslated { get; set; }
        public int ModsFailed { get; set; }
        public int UnitsTotal { get; set; }
        public int UnitsTranslated { get; set; }
        public int UnitsPending { get; set; }
        public double Coverage { get; set; }
        public int FailedItems { get; set; }
        public int OpenConflicts { get; set; }
        public List<ModStats> PerMod { get; set; } = new List<ModStats>();
    }
}
