// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Rcle.Core.Models;
using Rcle.Core.Pipeline;
using Rcle.Core.Protocol;
using Rcle.Core.Util;

namespace Rcle.Core.AI
{
    /// <summary>
    /// RCLE 结构化协议的纯 HTTP 传输层。为两类供应商实现 <see cref="IRcleTranslationTransport"/>：
    /// <list type="bullet">
    /// <item><description>OpenAI-compatible：POST {BaseUrl}/chat/completions，带 system + user 消息；
    /// user 消息就是完整序列化的 <see cref="RcleBatchRequest"/>，因此 profile、glossary、批次元数据与
    /// 条目上下文都会真正送出。</description></item>
    /// <item><description>Google Gemini：POST {BaseUrl}/models/{model}:generateContent，带
    /// systemInstruction + contents；密钥只走 x-goog-api-key 请求头。</description></item>
    /// </list>
    /// 对网络/HTTP/供应商/取消问题，传输层从不抛异常：所有失败都以 <see cref="RcleTransportResult"/>
    /// 返回（Success=false、不含密钥的 Error、合适的 Retryable）。API key 从不记录日志，并在任何
    /// 错误文本（HTTP 响应体片段、异常消息）中替换为 "***"。
    /// </summary>
    public sealed class RcleHttpTransport : IRcleTranslationTransport
    {
        private static readonly HttpClient SharedClient = CreateSharedClient();
        private readonly HttpClient _httpClient;

        /// <summary>使用共享的 <see cref="HttpClient"/>（每次请求通过链接的取消令牌源控制超时）。</summary>
        public RcleHttpTransport() : this(SharedClient)
        {
        }

        /// <summary>使用传入的 <see cref="HttpClient"/>（用于依赖注入或测试中的假 handler）。</summary>
        public RcleHttpTransport(HttpClient httpClient)
        {
            if (httpClient == null) throw new ArgumentNullException("httpClient");
            _httpClient = httpClient;
        }

        private static HttpClient CreateSharedClient()
        {
            var client = new HttpClient();
            // 超时由每次请求的 CancellationTokenSource 控制（config.TimeoutSeconds，<=0 时 120 秒）。
            client.Timeout = Timeout.InfiniteTimeSpan;
            return client;
        }

        /// <summary>
        /// 发送一个结构化批次请求，返回原始 assistant 文本与用量。包括取消/超时在内都不抛异常：
        /// 请检查 Success/Error/Retryable。
        /// </summary>
        public async Task<RcleTransportResult> SendAsync(RcleBatchRequest request, RcleTransportConfig config, CancellationToken cancellationToken)
        {
            if (request == null) return Failure("invalidRequest", false);
            if (config == null) return Failure("invalidConfig", false);
            if (cancellationToken.IsCancellationRequested) return Failure("cancelled", false);
            if (string.IsNullOrWhiteSpace(config.BaseUrl)) return Failure("invalidConfig: missingBaseUrl", false);

            string apiKey = config.ApiKey ?? "";
            string systemPrompt = RclePromptBuilder.BuildSystemPrompt(request.TargetLanguage);
            string userContent = RcleJson.Serialize(request);
            RcleProviderKind kind = config.ProviderKind;
            string model = string.IsNullOrWhiteSpace(config.Model) ? RcleHttpTransportHelpers.DefaultOpenAiModel : config.Model;

            string url;
            string bodyJson;
            try
            {
                if (kind == RcleProviderKind.GoogleGemini)
                {
                    url = RcleHttpTransportHelpers.BuildGeminiUrl(config.BaseUrl, model);
                    bodyJson = RcleHttpTransportHelpers.BuildGeminiBody(systemPrompt, userContent, config.MaxOutputTokens).ToString(Formatting.None);
                }
                else
                {
                    url = RcleHttpTransportHelpers.BuildOpenAiUrl(config.BaseUrl);
                    JObject body = RcleHttpTransportHelpers.BuildOpenAiBody(model, systemPrompt, userContent, config.MaxOutputTokens, config.RequestJsonObject);
                    if (kind == RcleProviderKind.DeepSeek)
                    {
                        // DeepSeek docs (2026-12): thinking is ON by default for deepseek-flash /
                        // deepseek-v4-pro. Translation batches do not need a reasoning trace, so use
                        // non-thinking mode. JSON Output ({type: json_object}) is also supported and
                        // requires JSON instructions in the prompt (our system prompt includes them).
                        body["thinking"] = new JObject { { "type", "disabled" } };
                        if (body["response_format"] == null)
                        {
                            body["response_format"] = new JObject { { "type", "json_object" } };
                        }
                    }
                    bodyJson = body.ToString(Formatting.None);
                }
            }
            catch (Exception ex)
            {
                return Failure(RcleHttpTransportHelpers.Sanitize(ShortMessage(ex), apiKey), false);
            }

            // 超时：config.TimeoutSeconds <= 0 时使用 120 秒。毫秒数封顶，避免 CancelAfter 溢出。
            int timeoutSeconds = config.TimeoutSeconds <= 0 ? 120 : config.TimeoutSeconds;
            int timeoutMs = timeoutSeconds > 2147483 ? int.MaxValue : timeoutSeconds * 1000;

            using (var timeoutCts = new CancellationTokenSource())
            using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token))
            {
                try
                {
                    timeoutCts.CancelAfter(timeoutMs);
                }
                catch
                {
                    // 极端平台限制下仍保留调用方的取消能力。
                }

                try
                {
                    using (var httpRequest = new HttpRequestMessage(HttpMethod.Post, url))
                    {
                        httpRequest.Content = new StringContent(bodyJson, Encoding.UTF8, "application/json");

                        if (kind == RcleProviderKind.GoogleGemini)
                        {
                            // Gemini 的 key 只放请求头，绝不放 URL。
                            if (!string.IsNullOrWhiteSpace(apiKey)) httpRequest.Headers.TryAddWithoutValidation("x-goog-api-key", apiKey.Trim());
                        }
                        else
                        {
                            if (!string.IsNullOrWhiteSpace(apiKey)) httpRequest.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey.Trim());
                        }

                        using (HttpResponseMessage response = await _httpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseContentRead, linkedCts.Token).ConfigureAwait(false))
                        {
                            int status = (int)response.StatusCode;
                            string responseText = response.Content != null
                                ? await response.Content.ReadAsStringAsync().ConfigureAwait(false)
                                : "";

                            if (status < 200 || status >= 300)
                            {
                                // 非 2xx：脱敏后截断响应体（最多 500 字符），不记录请求头或 key。
                                string snippet = RcleHttpTransportHelpers.Truncate(
                                    RcleHttpTransportHelpers.Sanitize((responseText ?? "").Trim(), apiKey), 500);
                                var httpFailure = Failure("httpStatus " + status + ": " + snippet, RcleHttpTransportHelpers.IsRetryableStatus(status));
                                httpFailure.HttpStatus = status;
                                httpFailure.Usage = RcleHttpTransportHelpers.EstimatePromptUsage(systemPrompt, userContent);
                                return httpFailure;
                            }

                            return ParseProviderResponse(kind, responseText, status, systemPrompt, userContent);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    // 调用方取消 => cancelled 且不可重试；超时（含 HttpClient 自身的 Timeout）=> timeout 可重试。
                    bool callerCancelled = cancellationToken.IsCancellationRequested;
                    return Failure(callerCancelled ? "cancelled" : "timeout", !callerCancelled);
                }
                catch (Exception ex)
                {
                    string message = RcleHttpTransportHelpers.Sanitize(ShortMessage(ex), apiKey);
                    return Failure(message, RcleHttpTransportHelpers.IsRetryableException(ex));
                }
            }
        }

        private static RcleTransportResult ParseProviderResponse(RcleProviderKind kind, string responseText, int status, string systemPrompt, string userContent)
        {
            JObject root;
            try
            {
                if (string.IsNullOrWhiteSpace(responseText)) throw new JsonReaderException("empty response body");
                root = JObject.Parse(responseText);
            }
            catch (Exception)
            {
                // 外层 JSON 解析失败（例如网关返回 HTML 错误页或纯文本）：不当作正常文本，允许重试。
                var envelopeFailure = Failure("invalidProviderEnvelope", true);
                envelopeFailure.HttpStatus = status;
                envelopeFailure.Usage = RcleHttpTransportHelpers.EstimateUsage(systemPrompt, userContent, responseText);
                return envelopeFailure;
            }

            string assistantText;
            bool finishReasonLength = false;
            bool found;
            if (kind == RcleProviderKind.GoogleGemini)
            {
                found = RcleHttpTransportHelpers.TryExtractGeminiText(root, out assistantText);
            }
            else
            {
                found = RcleHttpTransportHelpers.TryExtractOpenAiText(root, out assistantText, out finishReasonLength);
            }
            if (!found) assistantText = null;

            TokenUsage usage = RcleHttpTransportHelpers.ReadUsage(root, kind, systemPrompt, userContent, assistantText);

            if (!found || string.IsNullOrWhiteSpace(assistantText))
            {
                var empty = Failure("emptyAssistantText", true);
                empty.HttpStatus = status;
                empty.Usage = usage;
                return empty;
            }

            var result = new RcleTransportResult
            {
                Success = true,
                AssistantText = assistantText,
                Error = null,
                HttpStatus = status,
                Usage = usage,
                Retryable = false
            };
            if (finishReasonLength)
            {
                // 文本被输出上限截断：仍然返回已有文本（解析器可尝试修复），同时告知调用方可重试。
                result.Error = "finishReasonLength";
                result.Retryable = true;
            }
            return result;
        }

        private static RcleTransportResult Failure(string error, bool retryable)
        {
            return new RcleTransportResult
            {
                Success = false,
                AssistantText = null,
                Error = error ?? "",
                HttpStatus = 0,
                Retryable = retryable,
                Usage = new TokenUsage()
            };
        }

        private static string ShortMessage(Exception ex)
        {
            if (ex == null) return "unknown";
            string message = (ex.Message ?? "").Trim();
            if (message.Length == 0) return ex.GetType().Name;
            return message;
        }
    }
}
