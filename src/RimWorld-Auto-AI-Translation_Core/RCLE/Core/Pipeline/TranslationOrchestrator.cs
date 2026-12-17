using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Rcle.Core.Batching;
using Rcle.Core.Glossary;
using Rcle.Core.Models;
using Rcle.Core.Protocol;
using Rcle.Core.Storage;
using Rcle.Core.Text;
using Rcle.Core.Util;

namespace Rcle.Core.Pipeline
{
    public sealed class TranslationOrchestratorOptions
    {
        public string ProjectName { get; set; } = "RimWorld Modpack";
        /// <summary>Maximum transport attempts for one batch request (main request only).</summary>
        public int MaxTransportAttempts { get; set; } = 2;
        /// <summary>Maximum single-item retry requests per rejected item.</summary>
        public int MaxItemRetries { get; set; } = 1;
        public int RetryDelayMilliseconds { get; set; } = 250;
        public ModelBudget Budget { get; set; }
    }

    /// <summary>
    /// Runs one mod's translation batches sequentially. Every batch is planned against the
    /// current glossary version, sent with the mod profile + batch + item context, validated,
    /// stored and only then appended to the glossary (so the next batch inherits the new version).
    /// </summary>
    public sealed class TranslationOrchestrator
    {
        private sealed class BatchExecution
        {
            public int MainAttempts;
            public int RetriedItems;
            public List<string> RetriedUnitIds = new List<string>();
            public TokenUsage Usage = new TokenUsage();
            public List<TranslationRecord> AcceptedRecords = new List<TranslationRecord>();
            public List<FailedItem> Failures = new List<FailedItem>();
            public List<GlossaryAddition> Additions = new List<GlossaryAddition>();
            public string Error;
        }

        private readonly RcleStore _store;
        private readonly GlossaryEngine _glossaryEngine;
        private readonly IRcleTranslationTransport _transport;
        private readonly RcleTransportConfig _transportConfig;
        private readonly TranslationOrchestratorOptions _options;
        private readonly Action<string> _log;

        public TranslationOrchestrator(RcleStore store, GlossaryEngine glossaryEngine, IRcleTranslationTransport transport,
            RcleTransportConfig transportConfig, TranslationOrchestratorOptions options = null, Action<string> log = null)
        {
            if (store == null) throw new ArgumentNullException("store");
            if (glossaryEngine == null) throw new ArgumentNullException("glossaryEngine");
            if (transport == null) throw new ArgumentNullException("transport");
            if (transportConfig == null) throw new ArgumentNullException("transportConfig");
            _store = store;
            _glossaryEngine = glossaryEngine;
            _transport = transport;
            _transportConfig = transportConfig;
            _options = options ?? new TranslationOrchestratorOptions();
            _log = log;
        }

        public async Task<ModRunSummary> RunAsync(ModProfile profile, IList<TranslationUnit> units, TargetLanguageSpec targetLanguage, CancellationToken cancellationToken = default(CancellationToken))
        {
            var lang = targetLanguage ?? TargetLanguages.SimplifiedChinese;
            var summary = new ModRunSummary { ModPackageId = profile != null ? profile.PackageId : "", Status = RunStatuses.Running, StartedAtUtc = RcleTime.NowUtc() };
            if (profile == null || string.IsNullOrWhiteSpace(profile.PackageId))
            {
                summary.Status = RunStatuses.Failed;
                summary.Error = "profile missing packageId";
                return summary;
            }

            string packageId = profile.PackageId;
            var runUnits = units != null ? units.Where(u => u != null && !string.IsNullOrEmpty(u.Id)).ToList() : new List<TranslationUnit>();
            _store.SaveModMeta(packageId, profile.ModName, null);
            _store.SaveUnits(packageId, runUnits);

            var failures = new List<FailedItem>();
            var failedIds = new HashSet<string>(StringComparer.Ordinal);
            int itemsTranslated = 0;
            int itemsReused = 0;
            int conflictsCreated = 0;
            string fatalError = null;

            var pending = new List<TranslationUnit>();
            foreach (var unit in runUnits)
            {
                var rec = _store.GetEffectiveRecord(packageId, unit.Id, lang.Code);
                if (rec != null)
                {
                    bool hashMatches = string.Equals(rec.SourceHash, unit.SourceHash, StringComparison.Ordinal);
                    bool accepted = TranslationStates.IsAccepted(rec.State) && !string.IsNullOrWhiteSpace(rec.Translation);
                    bool humanOwned = string.Equals(rec.State, TranslationStates.Manual, StringComparison.OrdinalIgnoreCase)
                                      || string.Equals(rec.State, TranslationStates.ManualLocked, StringComparison.OrdinalIgnoreCase);
                    if (accepted && (hashMatches || humanOwned))
                    {
                        // Human-owned translations are preserved even if the English source changed.
                        // Imported legacy translations are only reused while the source hash matches.
                        itemsReused++;
                        continue;
                    }
                }
                pending.Add(unit);
            }

            summary.ItemsConsidered = runUnits.Count;
            summary.ItemsReused = itemsReused;

            try
            {
                int loopGuard = 0;
                while (pending.Count > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (++loopGuard > 20000) throw new InvalidOperationException("batch loop guard exceeded");
                    summary.Status = RunStatuses.Running;

                    var glossaryDoc = _glossaryEngine.LoadOrCreate(packageId);
                    var requestBuilder = new RcleRequestBuilder(_options.ProjectName, lang.Code);
                    var planner = new BatchPlanner(_options.Budget);
                    string systemPrompt = RclePromptBuilder.BuildSystemPrompt(lang);

                    int nextIndex = _store.NextBatchIndex(packageId);

                    // Fixed part of the request = system prompt + request skeleton (mod profile, rules, batch envelope).
                    RcleBatchRequest skeleton = requestBuilder.Build(profile, glossaryDoc, new List<GlossaryTerm>(), new List<TranslationUnit>(), "batch_000", 0, 0, false);
                    int promptBaseTokens = TokenEstimator.EstimateTokens(systemPrompt) + TokenEstimator.EstimateJsonTokens(skeleton) + 64;

                    // Plan a bounded prefix of the pending list. Full planning of tens of thousands of
                    // units per iteration would be quadratic; the first plan is exact either way.
                    int planWindow = Math.Min(pending.Count, 200);
                    List<TranslationUnit> planningSlice = pending.GetRange(0, planWindow);
                    // Reserve the glossary payload for the whole planning slice. The per-batch request
                    // selects only the terms relevant to its own items, so this is a safe upper bound
                    // and keeps planning linear even with very large glossaries.
                    GlossarySelection sliceSelection = GlossarySelector.SelectForUnits(glossaryDoc.Terms, planningSlice);
                    int extraGlossaryTokens = TokenEstimator.EstimateJsonTokens(sliceSelection.Terms) + 24;
                    List<BatchPlan> plans = planner.Plan(planningSlice, promptBaseTokens, extraGlossaryTokens, nextIndex);
                    if (plans == null || plans.Count == 0) break;
                    BatchPlan plan = plans[0];
                    int estimatedRemaining = (int)Math.Ceiling(pending.Count / (double)Math.Max(1, plan.Items.Count));
                    int totalBatches = (nextIndex - 1) + Math.Max(1, estimatedRemaining);
                    bool isFinal = plan.Items.Count >= pending.Count;

                    var selection = GlossarySelector.SelectForUnits(glossaryDoc.Terms, plan.Items);
                    RcleBatchRequest request = requestBuilder.Build(profile, glossaryDoc, selection.Terms, plan.Items, plan.BatchId, nextIndex, totalBatches, isFinal);

                    var batch = new BatchRecord
                    {
                        BatchId = plan.BatchId,
                        ModPackageId = packageId,
                        TargetLanguage = lang.Code,
                        BatchIndex = nextIndex,
                        TotalBatchesAtPlanning = totalBatches,
                        Status = RunStatuses.Running,
                        GlossaryVersionUsed = glossaryDoc.Version,
                        ItemCount = plan.Items.Count,
                        EstimatedInputTokens = plan.EstimatedInputTokens,
                        EstimatedOutputTokens = plan.EstimatedOutputTokens,
                        Provider = _transportConfig.ProviderKind.ToString(),
                        Model = _transportConfig.Model ?? "",
                        StartedAtUtc = RcleTime.NowUtc()
                    };
                    _store.SaveBatch(batch);
                    Log("batch " + plan.BatchId + " start: items=" + plan.Items.Count + " glossary=v" + glossaryDoc.Version + " estInput=" + plan.EstimatedInputTokens + " estOutput=" + plan.EstimatedOutputTokens);

                    BatchExecution execution = await ExecuteWithRetriesAsync(request, plan, profile, glossaryDoc, lang, nextIndex, totalBatches, cancellationToken).ConfigureAwait(false);

                    // Accept AI translations. RcleStore itself refuses human-owned records.
                    int batchAcceptedCount = 0;
                    if (execution.AcceptedRecords.Count > 0)
                    {
                        var storeRejected = new List<RejectedRecord>();
                        int acceptedByStore = _store.AcceptAiTranslations(execution.AcceptedRecords, storeRejected);
                        itemsTranslated += acceptedByStore;
                        batchAcceptedCount = acceptedByStore;
                        foreach (var rr in storeRejected)
                        {
                            if (rr.Reason == "unchanged") { batchAcceptedCount++; continue; }
                            string uid = rr.Record != null ? rr.Record.UnitId : "";
                            if (failedIds.Add(uid)) execution.Failures.Add(new FailedItem { UnitId = uid, Reason = rr.Reason, Attempts = 1 });
                        }
                    }

                    // Append proposed terms AFTER the batch has been accepted, so the next batch inherits them.
                    var additions = (execution.Additions ?? new List<GlossaryAddition>())
                        .Where(a => a != null && !string.IsNullOrWhiteSpace(a.SourceTerm) && !string.IsNullOrWhiteSpace(a.TargetTerm))
                        .ToList();
                    var currentGlossary = glossaryDoc;
                    if (additions.Count > 0)
                    {
                        var append = _glossaryEngine.AppendAiAdditions(currentGlossary, additions, plan.BatchId, plan.Items);
                        if (append != null)
                        {
                            conflictsCreated += append.AddedConflicts;
                            if (append.Changed) currentGlossary = _glossaryEngine.LoadOrCreate(packageId);
                        }
                    }
                    if (currentGlossary.Version == 0)
                    {
                        currentGlossary = _glossaryEngine.EnsureInitialVersion(currentGlossary);
                    }

                    foreach (var failure in execution.Failures)
                    {
                        if (failedIds.Add(failure.UnitId)) failures.Add(failure);
                        else
                        {
                            // Replace an older message for the same unit with the latest failure details.
                            var existing = failures.FirstOrDefault(f => f.UnitId == failure.UnitId);
                            if (existing != null) { existing.Reason = failure.Reason; existing.Attempts = failure.Attempts; }
                        }
                    }

                    batch.AcceptedCount = batchAcceptedCount;
                    batch.FailedCount = execution.Failures.Count;
                    batch.Failures = execution.Failures;
                    batch.RetriedItems = execution.RetriedItems;
                    batch.RetriedUnitIds = execution.RetriedUnitIds;
                    batch.AttemptCount = execution.MainAttempts;
                    batch.Usage = execution.Usage ?? new TokenUsage();
                    batch.GlossaryVersionAfter = currentGlossary.Version;
                    batch.CompletedAtUtc = RcleTime.NowUtc();
                    batch.Error = execution.Error;
                    if (batch.FailedCount == 0 && execution.Error == null) batch.Status = RunStatuses.Completed;
                    else if (batch.AcceptedCount > 0) batch.Status = RunStatuses.CompletedWithFailures;
                    else batch.Status = RunStatuses.Failed;
                    _store.SaveBatch(batch);
                    Log("batch " + plan.BatchId + " done: accepted=" + batch.AcceptedCount + " failed=" + batch.FailedCount + " glossaryAfter=v" + currentGlossary.Version + (batch.Error != null ? " error=" + batch.Error : ""));

                    // Every item of the plan leaves the pending set. Failed items remain recorded and
                    // will be picked up again by a resumed run (no silent loss, no infinite loop).
                    var plannedIds = new HashSet<string>(plan.Items.Select(u => u.Id), StringComparer.Ordinal);
                    pending.RemoveAll(u => plannedIds.Contains(u.Id));
                }
            }
            catch (OperationCanceledException)
            {
                summary.Error = "cancelled";
            }
            catch (Exception ex)
            {
                fatalError = ex.Message;
                summary.Error = fatalError;
                Log("fatal: " + ex);
            }

            // Final consistency pass over all current translations (read-only; never rewrites history).
            try
            {
                var finalGlossary = _glossaryEngine.LoadOrCreate(packageId);
                var latestRecords = _store.GetAllLatestRecords(packageId, lang.Code);
                var report = ConsistencyChecker.Run(finalGlossary, runUnits, latestRecords, lang.Code);
                if (report != null)
                {
                    _store.SaveModDocument(packageId, "consistency.json", report);
                    summary.ConsistencyIssues = report.Issues != null ? report.Issues.Count : 0;
                }
                summary.GlossaryVersion = finalGlossary.Version;
            }
            catch (Exception ex)
            {
                Log("consistency check failed: " + ex.Message);
            }

            summary.ItemsTranslated = itemsTranslated;
            summary.Failures = failures;
            summary.ItemsFailed = failures.Count;
            summary.ConflictsCreated = conflictsCreated;
            summary.CompletedAtUtc = RcleTime.NowUtc();
            if (fatalError != null) summary.Status = RunStatuses.Failed;
            else if (summary.Error == "cancelled") summary.Status = failures.Count > 0 || itemsTranslated > 0 ? RunStatuses.CompletedWithFailures : RunStatuses.Failed;
            else if (failures.Count > 0) summary.Status = (itemsTranslated == 0 && itemsReused == 0) ? RunStatuses.Failed : RunStatuses.CompletedWithFailures;
            else summary.Status = RunStatuses.Completed;

            try { _store.SaveRunSummary(packageId, summary); } catch { }
            return summary;
        }

        private async Task<BatchExecution> ExecuteWithRetriesAsync(RcleBatchRequest request, BatchPlan plan, ModProfile profile, GlossaryDocument glossaryDoc,
            TargetLanguageSpec lang, int batchIndex, int totalBatches, CancellationToken ct)
        {
            var exec = new BatchExecution();
            RcleParsedResponse parsed = null;
            RcleTransportResult last = null;

            for (int attempt = 1; attempt <= Math.Max(1, _options.MaxTransportAttempts); attempt++)
            {
                ct.ThrowIfCancellationRequested();
                exec.MainAttempts = attempt;
                RcleTransportResult tr = await SafeSendAsync(request, ct).ConfigureAwait(false);
                last = tr;
                if (tr.Usage != null) exec.Usage = tr.Usage;
                if (tr.Success)
                {
                    parsed = RcleResponseParser.Parse(tr.AssistantText, request);
                    if (parsed != null && parsed.Parsed) break;
                    if (attempt < _options.MaxTransportAttempts && _options.RetryDelayMilliseconds > 0)
                        await Task.Delay(_options.RetryDelayMilliseconds, ct).ConfigureAwait(false);
                    continue;
                }
                if (!tr.Retryable || attempt >= _options.MaxTransportAttempts) break;
                if (_options.RetryDelayMilliseconds > 0)
                    await Task.Delay(_options.RetryDelayMilliseconds, ct).ConfigureAwait(false);
            }

            if (parsed == null || !parsed.Parsed)
            {
                string err = parsed != null && !string.IsNullOrEmpty(parsed.Error) ? parsed.Error : (last != null ? last.Error : "noResponse");
                exec.Error = err;
                foreach (var u in plan.Items) exec.Failures.Add(new FailedItem { UnitId = u.Id, Reason = "requestFailed:" + err, Attempts = exec.MainAttempts });
                return exec;
            }

            var outcomeById = new Dictionary<string, RcleItemOutcome>(StringComparer.Ordinal);
            foreach (var o in parsed.Items ?? new List<RcleItemOutcome>())
            {
                if (o != null && o.UnitId != null) outcomeById[o.UnitId] = o;
            }
            if (!string.IsNullOrEmpty(parsed.Error)) exec.Error = parsed.Error;
            if (parsed.GlossaryAdditions != null) exec.Additions.AddRange(parsed.GlossaryAdditions);

            var rejectedUnits = new List<TranslationUnit>();
            var retryIssues = new Dictionary<string, List<string>>(StringComparer.Ordinal);

            foreach (var unit in plan.Items)
            {
                RcleItemOutcome outcome;
                if (!outcomeById.TryGetValue(unit.Id, out outcome))
                {
                    rejectedUnits.Add(unit);
                    retryIssues[unit.Id] = new List<string> { "missingOutcome" };
                    continue;
                }
                if (outcome.Accepted && !string.IsNullOrWhiteSpace(outcome.Translation))
                {
                    exec.AcceptedRecords.Add(MakeRecord(profile.PackageId, unit, outcome, lang, plan.BatchId, glossaryDoc.Version));
                }
                else
                {
                    rejectedUnits.Add(unit);
                    retryIssues[unit.Id] = outcome.Issues != null && outcome.Issues.Count > 0 ? new List<string>(outcome.Issues) : new List<string> { "rejected" };
                }
            }

            // Single-item retries for rejected items only (does not block the rest of the mod).
            int maxRetries = Math.Max(0, _options.MaxItemRetries);
            if (rejectedUnits.Count > 0 && maxRetries > 0 && exec.Error == null)
            {
                var requestBuilder = new RcleRequestBuilder(_options.ProjectName, lang.Code);
                foreach (var unit in rejectedUnits)
                {
                    ct.ThrowIfCancellationRequested();
                    var finalIssues = retryIssues[unit.Id];
                    for (int r = 0; r < maxRetries; r++)
                    {
                        exec.RetriedItems++;
                        exec.RetriedUnitIds.Add(unit.Id);
                        var sel = GlossarySelector.SelectForUnits(glossaryDoc.Terms, new List<TranslationUnit> { unit });
                        string retryBatchId = plan.BatchId + "_r" + (r + 1);
                        RcleBatchRequest single = requestBuilder.Build(profile, glossaryDoc, sel.Terms, new List<TranslationUnit> { unit }, retryBatchId, batchIndex, totalBatches, false);
                        RcleTransportResult tr = await SafeSendAsync(single, ct).ConfigureAwait(false);
                        if (tr.Usage != null) AccumulateUsage(exec.Usage, tr.Usage);
                        if (!tr.Success || string.IsNullOrEmpty(tr.AssistantText)) { finalIssues = new List<string> { "retryFailed:" + (tr.Error ?? "") }; continue; }
                        var p2 = RcleResponseParser.Parse(tr.AssistantText, single);
                        if (p2 == null || !p2.Parsed) { finalIssues = new List<string> { "retryParseFailed:" + (p2 != null ? p2.Error : "") }; continue; }
                        if (p2.GlossaryAdditions != null) exec.Additions.AddRange(p2.GlossaryAdditions);
                        RcleItemOutcome o2 = null;
                        foreach (var o in p2.Items ?? new List<RcleItemOutcome>()) if (o != null && o.UnitId == unit.Id) { o2 = o; break; }
                        if (o2 != null && o2.Accepted && !string.IsNullOrWhiteSpace(o2.Translation))
                        {
                            exec.AcceptedRecords.Add(MakeRecord(profile.PackageId, unit, o2, lang, plan.BatchId, glossaryDoc.Version));
                            finalIssues = null;
                            break;
                        }
                        finalIssues = (o2 != null && o2.Issues != null && o2.Issues.Count > 0) ? new List<string>(o2.Issues) : new List<string> { "retryRejected" };
                    }
                    if (finalIssues != null)
                    {
                        exec.Failures.Add(new FailedItem { UnitId = unit.Id, Reason = string.Join("; ", finalIssues.Take(3)), Attempts = exec.MainAttempts + exec.RetriedItems });
                    }
                }
            }
            else
            {
                foreach (var unit in rejectedUnits)
                {
                    exec.Failures.Add(new FailedItem { UnitId = unit.Id, Reason = string.Join("; ", retryIssues[unit.Id].Take(3)), Attempts = exec.MainAttempts });
                }
            }
            return exec;
        }

        private TranslationRecord MakeRecord(string packageId, TranslationUnit unit, RcleItemOutcome outcome, TargetLanguageSpec lang, string batchId, int glossaryVersion)
        {
            return new TranslationRecord
            {
                ModPackageId = packageId,
                UnitId = unit.Id,
                TargetLanguage = lang.Code,
                SourceHash = unit.SourceHash,
                SourceText = unit.SourceText,
                Translation = outcome.Translation,
                State = TranslationStates.Ai,
                BatchId = batchId,
                GlossaryVersion = glossaryVersion,
                Confidence = outcome != null ? outcome.Confidence : null,
                Provider = _transportConfig.ProviderKind.ToString(),
                Model = _transportConfig.Model ?? "",
                UpdatedAtUtc = RcleTime.NowUtc()
            };
        }

        private async Task<RcleTransportResult> SafeSendAsync(RcleBatchRequest request, CancellationToken ct)
        {
            try
            {
                RcleTransportResult r = await _transport.SendAsync(request, _transportConfig, ct).ConfigureAwait(false);
                if (r == null) return new RcleTransportResult { Success = false, Error = "nullTransportResult", Retryable = true };
                return r;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                return new RcleTransportResult { Success = false, Error = "transportException: " + ex.Message, Retryable = true };
            }
        }

        private static void AccumulateUsage(TokenUsage target, TokenUsage add)
        {
            if (target == null || add == null) return;
            target.PromptTokens += add.PromptTokens;
            target.CompletionTokens += add.CompletionTokens;
            target.TotalTokens += add.TotalTokens;
            target.Estimated = target.Estimated || add.Estimated;
        }

        private void Log(string msg)
        {
            if (_log != null) { try { _log("[RCLE] " + msg); } catch { } }
        }
    }
}
