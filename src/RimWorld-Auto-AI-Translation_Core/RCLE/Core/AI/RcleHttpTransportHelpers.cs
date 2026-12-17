// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using Newtonsoft.Json.Linq;
using Rcle.Core.Models;
using Rcle.Core.Pipeline;
using Rcle.Core.Text;

namespace Rcle.Core.AI
{
    /// <summary>
    /// <see cref="RcleHttpTransport"/> 使用的纯函数辅助：两类供应商的 URL / 请求体构造、assistant 文本提取、
    /// usage 解析与估算、以及不含密钥的错误文本处理。与网络代码分离，方便通过假的
    /// <see cref="System.Net.Http.HttpMessageHandler"/> 做单元测试。
    /// </summary>
    internal static class RcleHttpTransportHelpers
    {
        public const string DefaultOpenAiModel = "local-model";

        /// <summary>去掉首尾空白以及所有尾部 '/'。</summary>
        public static string NormalizeBaseUrl(string baseUrl)
        {
            return (baseUrl ?? "").Trim().TrimEnd('/');
        }

        /// <summary>OpenAI-compatible 端点：BaseUrl（无尾部 '/'）+ "/chat/completions"。</summary>
        public static string BuildOpenAiUrl(string baseUrl)
        {
            return NormalizeBaseUrl(baseUrl) + "/chat/completions";
        }

        /// <summary>
        /// Gemini 端点：BaseUrl（无尾部 '/'）+ "/models/" + 转义后的 model + ":generateContent"。
        /// API key 绝不进入该 URL。
        /// </summary>
        public static string BuildGeminiUrl(string baseUrl, string model)
        {
            return NormalizeBaseUrl(baseUrl) + "/models/" + Uri.EscapeDataString(model ?? "") + ":generateContent";
        }

        /// <summary>构造 OpenAI-compatible chat completions 请求体。</summary>
        public static JObject BuildOpenAiBody(string model, string systemPrompt, string userContent, int maxOutputTokens, bool requestJsonObject)
        {
            var messages = new JArray();
            var systemMessage = new JObject();
            systemMessage["role"] = "system";
            systemMessage["content"] = systemPrompt ?? "";
            messages.Add(systemMessage);
            var userMessage = new JObject();
            userMessage["role"] = "user";
            userMessage["content"] = userContent ?? "";
            messages.Add(userMessage);

            var body = new JObject();
            body["model"] = string.IsNullOrWhiteSpace(model) ? DefaultOpenAiModel : model;
            body["messages"] = messages;
            if (maxOutputTokens > 0) body["max_tokens"] = maxOutputTokens;
            body["stream"] = false;
            if (requestJsonObject)
            {
                var responseFormat = new JObject();
                responseFormat["type"] = "json_object";
                body["response_format"] = responseFormat;
            }
            return body;
        }

        /// <summary>构造 Gemini generateContent 请求体（systemInstruction + contents）。</summary>
        public static JObject BuildGeminiBody(string systemPrompt, string userContent, int maxOutputTokens)
        {
            var systemParts = new JArray();
            var systemPart = new JObject();
            systemPart["text"] = systemPrompt ?? "";
            systemParts.Add(systemPart);
            var systemInstruction = new JObject();
            systemInstruction["parts"] = systemParts;

            var userParts = new JArray();
            var userPart = new JObject();
            userPart["text"] = userContent ?? "";
            userParts.Add(userPart);
            var userContentObject = new JObject();
            userContentObject["role"] = "user";
            userContentObject["parts"] = userParts;
            var contents = new JArray();
            contents.Add(userContentObject);

            var generationConfig = new JObject();
            if (maxOutputTokens > 0) generationConfig["maxOutputTokens"] = maxOutputTokens;
            generationConfig["responseMimeType"] = "application/json";

            var body = new JObject();
            body["systemInstruction"] = systemInstruction;
            body["contents"] = contents;
            body["generationConfig"] = generationConfig;
            return body;
        }

        /// <summary>
        /// 从 OpenAI-compatible 响应提取 assistant 文本：choices[0].message.content（字符串，
        /// 或由 text/output_text 分区的 text 拼接）。同时报告 choices[0].finish_reason 是否为 "length"。
        /// </summary>
        public static bool TryExtractOpenAiText(JObject root, out string text, out bool finishReasonLength)
        {
            text = null;
            finishReasonLength = false;
            if (root == null) return false;
            JArray choices = root["choices"] as JArray;
            if (choices == null || choices.Count == 0) return false;
            JObject choice = choices[0] as JObject;
            if (choice == null) return false;

            JToken finishToken = choice["finish_reason"];
            if (finishToken != null && finishToken.Type == JTokenType.String)
            {
                finishReasonLength = string.Equals((string)finishToken, "length", StringComparison.Ordinal);
            }

            JObject message = choice["message"] as JObject;
            if (message == null) return false;
            JToken content = message["content"];
            if (content == null || content.Type == JTokenType.Null) return false;
            if (content.Type == JTokenType.String)
            {
                text = (string)content;
                return true;
            }

            JArray parts = content as JArray;
            if (parts == null) return false;
            var sb = new StringBuilder();
            for (int i = 0; i < parts.Count; i++)
            {
                JObject part = parts[i] as JObject;
                if (part == null) continue;
                JToken typeToken = part["type"];
                if (typeToken == null || typeToken.Type != JTokenType.String) continue;
                string type = (string)typeToken;
                if (!string.Equals(type, "text", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(type, "output_text", StringComparison.OrdinalIgnoreCase)) continue;
                JToken textToken = part["text"];
                if (textToken != null && textToken.Type == JTokenType.String) sb.Append((string)textToken);
            }
            if (sb.Length == 0) return false;
            text = sb.ToString();
            return true;
        }

        /// <summary>
        /// 从 Gemini 响应提取 assistant 文本：按顺序拼接 candidates[0].content.parts 中所有非
        /// thought=true 分区的 text。
        /// </summary>
        public static bool TryExtractGeminiText(JObject root, out string text)
        {
            text = null;
            if (root == null) return false;
            JArray candidates = root["candidates"] as JArray;
            if (candidates == null || candidates.Count == 0) return false;
            JObject candidate = candidates[0] as JObject;
            if (candidate == null) return false;
            JObject content = candidate["content"] as JObject;
            if (content == null) return false;
            JArray parts = content["parts"] as JArray;
            if (parts == null) return false;

            var sb = new StringBuilder();
            for (int i = 0; i < parts.Count; i++)
            {
                JObject part = parts[i] as JObject;
                if (part == null) continue;
                JToken thoughtToken = part["thought"];
                if (thoughtToken != null && thoughtToken.Type == JTokenType.Boolean && (bool)thoughtToken) continue;
                JToken textToken = part["text"];
                if (textToken != null && textToken.Type == JTokenType.String) sb.Append((string)textToken);
            }
            if (sb.Length == 0) return false;
            text = sb.ToString();
            return true;
        }

        /// <summary>
        /// 读取供应商上报的 token 用量。usage 对象或任一计数缺失时，用 <see cref="TokenEstimator"/>
        /// 在本地估算缺失值，并把 <see cref="TokenUsage.Estimated"/> 置为 true。
        /// </summary>
        public static TokenUsage ReadUsage(JObject root, RcleProviderKind kind, string systemPrompt, string userContent, string assistantText)
        {
            int? prompt = null;
            int? completion = null;
            int? total = null;
            if (root != null)
            {
                if (kind == RcleProviderKind.GoogleGemini)
                {
                    JObject usage = root["usageMetadata"] as JObject;
                    if (usage != null)
                    {
                        prompt = ReadInt(usage["promptTokenCount"]);
                        completion = ReadInt(usage["candidatesTokenCount"]);
                        total = ReadInt(usage["totalTokenCount"]);
                    }
                }
                else
                {
                    JObject usage = root["usage"] as JObject;
                    if (usage != null)
                    {
                        prompt = ReadInt(usage["prompt_tokens"]);
                        completion = ReadInt(usage["completion_tokens"]);
                        total = ReadInt(usage["total_tokens"]);
                    }
                }
            }
            return CombineUsage(prompt, completion, total, systemPrompt, userContent, assistantText);
        }

        /// <summary>完全估算的用量（没有供应商计数可用）。</summary>
        public static TokenUsage EstimateUsage(string systemPrompt, string userContent, string assistantText)
        {
            return CombineUsage(null, null, null, systemPrompt, userContent, assistantText);
        }

        /// <summary>仅提示词已发送时的估算用量（HTTP 错误路径）。</summary>
        public static TokenUsage EstimatePromptUsage(string systemPrompt, string userContent)
        {
            int prompt = EstimatePromptTokens(systemPrompt, userContent);
            return new TokenUsage { PromptTokens = prompt, CompletionTokens = 0, TotalTokens = prompt, Estimated = true };
        }

        private static TokenUsage CombineUsage(int? prompt, int? completion, int? total, string systemPrompt, string userContent, string assistantText)
        {
            if (!prompt.HasValue && !completion.HasValue && !total.HasValue)
            {
                return EstimateUsageOnly(systemPrompt, userContent, assistantText);
            }
            bool estimated = false;
            int p;
            int c;
            int t;
            if (prompt.HasValue) p = prompt.Value;
            else
            {
                p = EstimatePromptTokens(systemPrompt, userContent);
                estimated = true;
            }
            if (completion.HasValue) c = completion.Value;
            else
            {
                c = TokenEstimator.EstimateTokens(assistantText ?? "");
                estimated = true;
            }
            if (total.HasValue) t = total.Value;
            else
            {
                t = p + c;
                estimated = true;
            }
            return new TokenUsage { PromptTokens = p, CompletionTokens = c, TotalTokens = t, Estimated = estimated };
        }

        private static TokenUsage EstimateUsageOnly(string systemPrompt, string userContent, string assistantText)
        {
            int prompt = EstimatePromptTokens(systemPrompt, userContent);
            int completion = TokenEstimator.EstimateTokens(assistantText ?? "");
            return new TokenUsage { PromptTokens = prompt, CompletionTokens = completion, TotalTokens = prompt + completion, Estimated = true };
        }

        private static int EstimatePromptTokens(string systemPrompt, string userContent)
        {
            return TokenEstimator.EstimateTokens(systemPrompt ?? "") + TokenEstimator.EstimateTokens(userContent ?? "");
        }

        private static int? ReadInt(JToken token)
        {
            if (token == null) return null;
            if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float) return null;
            try
            {
                double value = token.Value<double>();
                if (double.IsNaN(value) || value < 0) return null;
                if (value > int.MaxValue) return int.MaxValue;
                return (int)Math.Round(value);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>把任意文本中的 API key（原始形式及 URL 转义形式）替换为 "***"。</summary>
        public static string Sanitize(string text, string apiKey)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            string result = text;
            if (!string.IsNullOrEmpty(apiKey))
            {
                if (result.IndexOf(apiKey, StringComparison.Ordinal) >= 0) result = result.Replace(apiKey, "***");
                string trimmed = apiKey.Trim();
                if (trimmed.Length > 0 && !string.Equals(trimmed, apiKey, StringComparison.Ordinal))
                {
                    if (result.IndexOf(trimmed, StringComparison.Ordinal) >= 0) result = result.Replace(trimmed, "***");
                }
                string escaped = null;
                try { escaped = Uri.EscapeDataString(apiKey); }
                catch { escaped = null; }
                if (!string.IsNullOrEmpty(escaped) && !string.Equals(escaped, apiKey, StringComparison.Ordinal) && !string.Equals(escaped, trimmed, StringComparison.Ordinal))
                {
                    if (result.IndexOf(escaped, StringComparison.Ordinal) >= 0) result = result.Replace(escaped, "***");
                }
            }
            return result;
        }

        /// <summary>硬截断为至多 <paramref name="maxChars"/> 个字符。</summary>
        public static string Truncate(string text, int maxChars)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (maxChars <= 0) return "";
            if (text.Length <= maxChars) return text;
            return text.Substring(0, maxChars);
        }

        /// <summary>值得重试的 HTTP 状态：408、429、5xx 以及合成状态 0。</summary>
        public static bool IsRetryableStatus(int status)
        {
            return status == 0 || status == 408 || status == 429 || status >= 500;
        }

        /// <summary>网络类异常可重试；配置/编程错误不可重试。</summary>
        public static bool IsRetryableException(Exception ex)
        {
            if (ex == null) return false;
            if (ex is System.Net.Http.HttpRequestException) return true;
            if (ex is IOException) return true;
            if (ex is TimeoutException) return true;
            if (ex is WebException) return true;
            if (ex is System.Net.Sockets.SocketException) return true;
            return false;
        }
    }
}
