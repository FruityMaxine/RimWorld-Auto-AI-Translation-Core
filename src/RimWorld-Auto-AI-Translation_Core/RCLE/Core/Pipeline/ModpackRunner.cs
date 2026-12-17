using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Rcle.Core.Models;

namespace Rcle.Core.Pipeline
{
    public sealed class ModpackJob
    {
        public ModProfile Profile { get; set; }
        public IList<TranslationUnit> Units { get; set; }
        public TargetLanguageSpec TargetLanguage { get; set; }
    }

    /// <summary>
    /// Organises several independent mods. Mods may run concurrently up to maxParallelMods,
    /// but batches inside one mod always run sequentially (the orchestrator owns that).
    /// A failure of one mod is captured in its summary and never aborts the other mods.
    /// </summary>
    public sealed class ModpackRunner
    {
        private readonly TranslationOrchestrator _orchestrator;
        private readonly Action<string> _log;

        public ModpackRunner(TranslationOrchestrator orchestrator, Action<string> log = null)
        {
            if (orchestrator == null) throw new ArgumentNullException("orchestrator");
            _orchestrator = orchestrator;
            _log = log;
        }

        public async Task<List<ModRunSummary>> RunAsync(IEnumerable<ModpackJob> jobs, int maxParallelMods = 2, CancellationToken cancellationToken = default(CancellationToken))
        {
            var jobList = jobs != null ? jobs.Where(j => j != null && j.Profile != null).ToList() : new List<ModpackJob>();
            int limit = Math.Max(1, maxParallelMods);
            var results = new ModRunSummary[jobList.Count];
            using (var semaphore = new SemaphoreSlim(limit, limit))
            {
                var tasks = new List<Task>();
                for (int i = 0; i < jobList.Count; i++)
                {
                    int index = i;
                    tasks.Add(Task.Run(async () =>
                    {
                        await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
                        try
                        {
                            if (cancellationToken.IsCancellationRequested)
                            {
                                results[index] = new ModRunSummary { ModPackageId = jobList[index].Profile.PackageId, Status = RunStatuses.Failed, Error = "cancelled" };
                                return;
                            }
                            results[index] = await _orchestrator.RunAsync(jobList[index].Profile, jobList[index].Units, jobList[index].TargetLanguage ?? TargetLanguages.SimplifiedChinese, cancellationToken).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            results[index] = new ModRunSummary { ModPackageId = jobList[index].Profile.PackageId, Status = RunStatuses.Failed, Error = "cancelled" };
                        }
                        catch (Exception ex)
                        {
                            results[index] = new ModRunSummary { ModPackageId = jobList[index].Profile.PackageId, Status = RunStatuses.Failed, Error = ex.Message };
                            if (_log != null) { try { _log("[RCLE] modpack mod failed: " + jobList[index].Profile.PackageId + ": " + ex.Message); } catch { } }
                        }
                        finally
                        {
                            try { semaphore.Release(); } catch { }
                        }
                    }, cancellationToken));
                }
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            return results.ToList();
        }
    }
}
