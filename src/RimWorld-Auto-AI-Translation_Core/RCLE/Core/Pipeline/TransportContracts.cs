using System;
using System.Threading;
using System.Threading.Tasks;
using Rcle.Core.Models;

namespace Rcle.Core.Pipeline
{
    public enum RcleProviderKind
    {
        /// <summary>OpenAI-style /chat/completions endpoint (OpenAI, Grok, OpenRouter, GLM, Alibaba, custom, LM Studio...).</summary>
        OpenAiCompatible = 0,
        GoogleGemini = 1,
        /// <summary>DeepSeek official API: OpenAI-compatible plus JSON mode and non-thinking translation mode.</summary>
        DeepSeek = 2
    }

    public sealed class RcleTransportConfig
    {
        public RcleProviderKind ProviderKind { get; set; } = RcleProviderKind.OpenAiCompatible;
        public string BaseUrl { get; set; }
        public string ApiKey { get; set; }
        public string Model { get; set; }
        public int MaxOutputTokens { get; set; } = 8192;
        public int TimeoutSeconds { get; set; } = 120;
        /// <summary>Optional: ask the API for a JSON object response if the provider supports json_object mode.</summary>
        public bool RequestJsonObject { get; set; }
    }

    public sealed class RcleTransportResult
    {
        public bool Success { get; set; }
        /// <summary>The assistant message text (which must itself contain the RCLE batch JSON object).</summary>
        public string AssistantText { get; set; }
        public string Error { get; set; }
        public int HttpStatus { get; set; }
        public TokenUsage Usage { get; set; } = new TokenUsage();
        public bool Retryable { get; set; }
    }

    /// <summary>
    /// Transport abstraction: builds/sends the actual HTTP request for a structured batch request
    /// and returns the raw assistant text. The pipeline owns parsing, validation, retry and storage.
    /// </summary>
    public interface IRcleTranslationTransport
    {
        Task<RcleTransportResult> SendAsync(RcleBatchRequest request, RcleTransportConfig config, CancellationToken cancellationToken);
    }
}
