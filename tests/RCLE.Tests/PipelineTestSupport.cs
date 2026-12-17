using System;
using System.Collections.Generic;
using System.Linq;
using Rcle.Core.Models;
using Rcle.Core.Pipeline;
using Rcle.Core.Util;

namespace Rcle.Tests
{
    /// <summary>Deterministic in-memory model used by pipeline tests. Records every real request object.</summary>
    public sealed class RecordingTransport : IRcleTranslationTransport
    {
        private readonly Func<RcleBatchRequest, RcleTransportResult> _handler;
        public readonly List<RcleBatchRequest> Requests = new List<RcleBatchRequest>();
        public Func<RcleBatchRequest, int> DelayMs = null;

        public RecordingTransport(Func<RcleBatchRequest, RcleTransportResult> handler = null)
        {
            _handler = handler;
        }

        public int CallCount { get { lock (Requests) return Requests.Count; } }

        public List<RcleBatchRequest> Snapshot()
        {
            lock (Requests) return new List<RcleBatchRequest>(Requests);
        }

        public async System.Threading.Tasks.Task<RcleTransportResult> SendAsync(RcleBatchRequest request, RcleTransportConfig config, System.Threading.CancellationToken cancellationToken)
        {
            lock (Requests) Requests.Add(request);
            if (DelayMs != null)
            {
                int ms = DelayMs(request);
                if (ms > 0) await System.Threading.Tasks.Task.Delay(ms, cancellationToken).ConfigureAwait(false);
            }
            if (_handler != null) return _handler(request);
            return Reply(request, request.Items.ToDictionary(i => i.Id, i => i.SourceText));
        }

        /// <summary>Builds a valid structured assistant response for the request.</summary>
        public static RcleTransportResult Reply(RcleBatchRequest request, IDictionary<string, string> translationsById,
            IEnumerable<GlossaryAddition> additions = null, IEnumerable<RcleUncertainItem> uncertain = null,
            int promptTokens = 100, int completionTokens = 50)
        {
            var response = new RcleBatchResponse { BatchId = request.TranslationBatch.BatchId };
            foreach (var item in request.Items)
            {
                string t;
                if (translationsById.TryGetValue(item.Id, out t) && t != null)
                {
                    response.Translations.Add(new RcleTranslationResponseItem { Id = item.Id, Translation = t, Confidence = 0.95 });
                }
            }
            if (additions != null) response.GlossaryAdditions = additions.ToList();
            if (uncertain != null) response.UncertainItems = uncertain.ToList();
            return new RcleTransportResult
            {
                Success = true,
                AssistantText = RcleJson.Serialize(response),
                HttpStatus = 200,
                Retryable = false,
                Usage = new TokenUsage { PromptTokens = promptTokens, CompletionTokens = completionTokens, TotalTokens = promptTokens + completionTokens }
            };
        }

        public static GlossaryAddition Add(string source, string target, string sense, string definition = "", string domain = "", double confidence = 0.9)
        {
            return new GlossaryAddition
            {
                SourceTerm = source,
                TargetTerm = target,
                SenseId = sense,
                Definition = definition,
                Domain = domain,
                Confidence = confidence
            };
        }
    }
}
