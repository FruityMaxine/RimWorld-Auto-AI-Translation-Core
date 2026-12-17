// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Rcle.Core.AI;
using Rcle.Core.Models;
using Rcle.Core.Pipeline;
using Rcle.Core.Protocol;
using Rcle.Core.Text;
using Rcle.Core.Util;
using Xunit;

namespace Rcle.Tests
{
    /// <summary>
    /// Transport tests use a fake HttpMessageHandler only: no test in this class touches the
    /// network. API keys are fake fixtures. The handler snapshots method/URL/headers/body while
    /// the request is alive (the transport disposes its HttpRequestMessage afterwards).
    /// </summary>
    public class TransportHttpTransportTests
    {
        private const string OpenAiKey = "test-key-123";
        private const string GeminiKey = "gemini-key-abc";

        // ------------------------------------------------------------------
        // Fake handler / response helpers
        // ------------------------------------------------------------------

        private sealed class RecordedRequest
        {
            public string Method;
            public string Url;
            public string Body;
            public string ContentType;
            public string Charset;
            public readonly Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class RecordingHandler : HttpMessageHandler
        {
            private readonly Func<RecordedRequest, CancellationToken, Task<HttpResponseMessage>> _responder;

            public int CallCount { get; private set; }
            public RecordedRequest Last { get; private set; }

            public RecordingHandler(Func<RecordedRequest, CancellationToken, Task<HttpResponseMessage>> responder)
            {
                _responder = responder;
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var record = new RecordedRequest();
                record.Method = request.Method.Method;
                record.Url = request.RequestUri != null ? request.RequestUri.AbsoluteUri : null;
                if (request.Content != null)
                {
                    record.Body = await request.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (request.Content.Headers.ContentType != null)
                    {
                        record.ContentType = request.Content.Headers.ContentType.MediaType;
                        record.Charset = request.Content.Headers.ContentType.CharSet;
                    }
                }
                foreach (KeyValuePair<string, IEnumerable<string>> header in request.Headers)
                {
                    record.Headers[header.Key] = string.Join(", ", header.Value);
                }
                CallCount++;
                Last = record;
                return await _responder(record, cancellationToken).ConfigureAwait(false);
            }
        }

        private static HttpResponseMessage JsonResponse(string json, int status = 200)
        {
            return new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = new StringContent(json ?? "", Encoding.UTF8, "application/json")
            };
        }

        private static RcleTransportConfig OpenAiConfig()
        {
            return new RcleTransportConfig
            {
                ProviderKind = RcleProviderKind.OpenAiCompatible,
                BaseUrl = "https://api.example.test/v1/",
                ApiKey = OpenAiKey,
                Model = "fake-model-1",
                MaxOutputTokens = 2048,
                TimeoutSeconds = 30,
                RequestJsonObject = false
            };
        }

        private static RcleTransportConfig GeminiConfig()
        {
            return new RcleTransportConfig
            {
                ProviderKind = RcleProviderKind.GoogleGemini,
                BaseUrl = "https://generativelanguage.example.test/v1beta/",
                ApiKey = GeminiKey,
                Model = "gemini-test-1.5",
                MaxOutputTokens = 1024,
                TimeoutSeconds = 30,
                RequestJsonObject = false
            };
        }

        private static RcleHttpTransport NewTransport(RecordingHandler handler)
        {
            return new RcleHttpTransport(new HttpClient(handler));
        }

        private static string AssistantJson()
        {
            return "{\"batchId\":\"" + ProtocolFixtures.TransportBatchId + "\",\"translations\":[],\"glossaryAdditions\":[],\"uncertainItems\":[]}";
        }

        private static string OpenAiSuccessJson(string assistantText, int promptTokens = 123, int completionTokens = 45, int totalTokens = 168, string finishReason = "stop")
        {
            var message = new JObject();
            message["role"] = "assistant";
            message["content"] = assistantText;
            var choice = new JObject();
            choice["index"] = 0;
            choice["message"] = message;
            choice["finish_reason"] = finishReason;
            var usage = new JObject();
            usage["prompt_tokens"] = promptTokens;
            usage["completion_tokens"] = completionTokens;
            usage["total_tokens"] = totalTokens;
            var root = new JObject();
            root["id"] = "chatcmpl-test";
            root["object"] = "chat.completion";
            root["choices"] = new JArray(choice);
            root["usage"] = usage;
            return root.ToString(Formatting.None);
        }

        private static string GeminiSuccessJson(string text, int promptTokens = 11, int completionTokens = 22, int totalTokens = 33)
        {
            var part = new JObject();
            part["text"] = text;
            var content = new JObject();
            content["role"] = "model";
            content["parts"] = new JArray(part);
            var candidate = new JObject();
            candidate["content"] = content;
            candidate["finishReason"] = "STOP";
            var usage = new JObject();
            usage["promptTokenCount"] = promptTokens;
            usage["candidatesTokenCount"] = completionTokens;
            usage["totalTokenCount"] = totalTokens;
            var root = new JObject();
            root["candidates"] = new JArray(candidate);
            root["usageMetadata"] = usage;
            return root.ToString(Formatting.None);
        }

        // ------------------------------------------------------------------
        // OpenAI-compatible
        // ------------------------------------------------------------------

        [Fact]
        public async Task OpenAiCompatible_SendsCompleteStructuredRequest_AndParsesResponse()
        {
            RcleBatchRequest request = ProtocolFixtures.MakeTransportRequest();
            RcleTransportConfig config = OpenAiConfig();
            string assistant = AssistantJson();
            var handler = new RecordingHandler((rec, ct) => Task.FromResult(JsonResponse(OpenAiSuccessJson(assistant))));
            RcleHttpTransport transport = NewTransport(handler);

            RcleTransportResult result = await transport.SendAsync(request, config, CancellationToken.None);

            Assert.True(result.Success, result.Error);
            Assert.Equal(assistant, result.AssistantText);
            Assert.Null(result.Error);
            Assert.Equal(200, result.HttpStatus);
            Assert.False(result.Retryable);
            Assert.NotNull(result.Usage);
            Assert.Equal(123, result.Usage.PromptTokens);
            Assert.Equal(45, result.Usage.CompletionTokens);
            Assert.Equal(168, result.Usage.TotalTokens);
            Assert.False(result.Usage.Estimated);

            RecordedRequest sent = handler.Last;
            Assert.Equal(1, handler.CallCount);
            Assert.Equal("POST", sent.Method);
            Assert.Equal("https://api.example.test/v1/chat/completions", sent.Url);
            Assert.Equal("application/json", sent.ContentType);
            Assert.Equal("utf-8", sent.Charset);
            Assert.Equal("Bearer " + OpenAiKey, sent.Headers["Authorization"]);
            Assert.False(sent.Headers.ContainsKey("x-goog-api-key"));

            JObject body = JObject.Parse(sent.Body);
            Assert.Equal("fake-model-1", (string)body["model"]);
            Assert.Equal(2048, (int)body["max_tokens"]);
            Assert.False((bool)body["stream"]);
            Assert.Null(body["response_format"]);

            JArray messages = (JArray)body["messages"];
            Assert.Equal(2, messages.Count);
            Assert.Equal("system", (string)messages[0]["role"]);
            Assert.Equal("user", (string)messages[1]["role"]);

            string expectedSystem = RclePromptBuilder.BuildSystemPrompt(request.TargetLanguage);
            string expectedUser = RcleJson.Serialize(request);
            Assert.Equal(expectedSystem, (string)messages[0]["content"]);
            Assert.Equal(expectedUser, (string)messages[1]["content"]);

            // system prompt 是中性 prompt（不把旧题材假设送出去）。
            string systemLower = ((string)messages[0]["content"]).ToLowerInvariant();
            Assert.Contains(RclePromptBuilder.NeutralContextRule, (string)messages[0]["content"]);
            Assert.DoesNotContain("sci-fi, survival", systemLower);
            Assert.Contains("简体中文", (string)messages[0]["content"]);

            // user message 就是完整请求：profile / glossary / translationBatch / items 全部真实发送。
            JObject sentRequest = JObject.Parse((string)messages[1]["content"]);
            Assert.True(JToken.DeepEquals(JObject.Parse(expectedUser), sentRequest));
            Assert.Equal("rcle.batch.v1", (string)sentRequest["protocolVersion"]);
            Assert.Equal("rcle.test.medieval", (string)sentRequest["mod"]["packageId"]);
            Assert.Equal("River Lords", (string)sentRequest["mod"]["name"]);
            Assert.Equal("A feudal river kingdom of oath-bound lords", (string)sentRequest["mod"]["profile"]["worldSetting"]);
            Assert.Equal("High Middle Ages", (string)sentRequest["mod"]["profile"]["historicalEra"]);
            Assert.Equal("Medieval", (string)sentRequest["mod"]["profile"]["technologyLevel"]);
            Assert.Equal("Medieval", (string)sentRequest["mod"]["profile"]["genre"][0]);

            Assert.Equal(4, (int)sentRequest["glossary"]["version"]);
            Assert.Equal("mod:rcle.test.medieval", (string)sentRequest["glossary"]["scope"]);
            Assert.Equal(4, ((JArray)sentRequest["glossary"]["terms"]).Count);
            Assert.Contains((JArray)sentRequest["glossary"]["terms"], t => (string)t["sourceTerm"] == "Knight" && (string)t["targetTerm"] == "骑士" && (string)t["status"] == "Locked");

            Assert.Equal(ProtocolFixtures.TransportBatchId, (string)sentRequest["translationBatch"]["batchId"]);
            Assert.Equal(1, (int)sentRequest["translationBatch"]["batchIndex"]);
            Assert.Equal(3, (int)sentRequest["translationBatch"]["totalBatches"]);
            Assert.False((bool)sentRequest["translationBatch"]["isFinal"]);

            JArray items = (JArray)sentRequest["items"];
            Assert.Equal(4, items.Count);
            Assert.Equal("HoldBridge", (string)items[0]["defName"]);
            Assert.Equal("JobDef HoldBridge: a military command to defend the bridge at dawn.", (string)items[0]["surroundingContext"]);
            Assert.Equal("Hold the Bridge", (string)items[0]["neighbourFields"]["label"]);
            Assert.Equal(2, ((JArray)items[0]["termHints"]).Count);
            Assert.Equal("Knight", (string)items[2]["termHints"][0]["sourceTerm"]);
            Assert.Equal("骑士", (string)items[2]["termHints"][0]["targetTerm"]);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task OpenAiCompatible_ResponseFormat_IsAddedOnlyWhenRequested(bool requestJsonObject)
        {
            RcleTransportConfig config = OpenAiConfig();
            config.RequestJsonObject = requestJsonObject;
            var handler = new RecordingHandler((rec, ct) => Task.FromResult(JsonResponse(OpenAiSuccessJson(AssistantJson()))));
            RcleHttpTransport transport = NewTransport(handler);

            RcleTransportResult result = await transport.SendAsync(ProtocolFixtures.MakeTransportRequest(), config, CancellationToken.None);
            Assert.True(result.Success, result.Error);

            JObject body = JObject.Parse(handler.Last.Body);
            if (requestJsonObject)
            {
                Assert.NotNull(body["response_format"]);
                Assert.Equal("json_object", (string)body["response_format"]["type"]);
            }
            else
            {
                Assert.Null(body["response_format"]);
            }
        }

        [Fact]
        public async Task OpenAiCompatible_EmptyModel_FallsBackToLocalModel_AndNonPositiveMaxTokensIsOmitted()
        {
            RcleTransportConfig config = OpenAiConfig();
            config.Model = "";
            config.MaxOutputTokens = 0;
            var handler = new RecordingHandler((rec, ct) => Task.FromResult(JsonResponse(OpenAiSuccessJson(AssistantJson()))));
            RcleHttpTransport transport = NewTransport(handler);

            RcleTransportResult result = await transport.SendAsync(ProtocolFixtures.MakeTransportRequest(), config, CancellationToken.None);
            Assert.True(result.Success, result.Error);

            JObject body = JObject.Parse(handler.Last.Body);
            Assert.Equal("local-model", (string)body["model"]);
            Assert.Null(body["max_tokens"]);
        }

        [Theory]
        [InlineData("https://api.example.test/v1", "https://api.example.test/v1/chat/completions")]
        [InlineData("https://api.example.test/v1/", "https://api.example.test/v1/chat/completions")]
        [InlineData("https://api.example.test/v1///", "https://api.example.test/v1/chat/completions")]
        public async Task OpenAiCompatible_BaseUrlTrailingSlashes_AreNormalized(string baseUrl, string expectedUrl)
        {
            RcleTransportConfig config = OpenAiConfig();
            config.BaseUrl = baseUrl;
            var handler = new RecordingHandler((rec, ct) => Task.FromResult(JsonResponse(OpenAiSuccessJson(AssistantJson()))));
            RcleHttpTransport transport = NewTransport(handler);

            RcleTransportResult result = await transport.SendAsync(ProtocolFixtures.MakeTransportRequest(), config, CancellationToken.None);
            Assert.True(result.Success, result.Error);
            Assert.Equal(expectedUrl, handler.Last.Url);
        }

        [Fact]
        public async Task OpenAiCompatible_ArrayContentParts_AreConcatenated_SkippingNonTextParts()
        {
            string assistant = AssistantJson();
            int half = assistant.Length / 2;
            var parts = new JArray();
            var textPart = new JObject();
            textPart["type"] = "text";
            textPart["text"] = assistant.Substring(0, half);
            parts.Add(textPart);
            var imagePart = new JObject();
            imagePart["type"] = "image_url";
            imagePart["text"] = "SHOULD_BE_IGNORED";
            parts.Add(imagePart);
            var outputPart = new JObject();
            outputPart["type"] = "output_text";
            outputPart["text"] = assistant.Substring(half);
            parts.Add(outputPart);

            var message = new JObject();
            message["role"] = "assistant";
            message["content"] = parts;
            var choice = new JObject();
            choice["message"] = message;
            choice["finish_reason"] = "stop";
            var usage = new JObject();
            usage["prompt_tokens"] = 10;
            usage["completion_tokens"] = 20;
            usage["total_tokens"] = 30;
            var root = new JObject();
            root["choices"] = new JArray(choice);
            root["usage"] = usage;

            var handler = new RecordingHandler((rec, ct) => Task.FromResult(JsonResponse(root.ToString(Formatting.None))));
            RcleTransportResult result = await NewTransport(handler).SendAsync(ProtocolFixtures.MakeTransportRequest(), OpenAiConfig(), CancellationToken.None);

            Assert.True(result.Success, result.Error);
            Assert.Equal(assistant, result.AssistantText);
            Assert.DoesNotContain("SHOULD_BE_IGNORED", result.AssistantText);
            Assert.Equal(10, result.Usage.PromptTokens);
            Assert.Equal(30, result.Usage.TotalTokens);
        }

        [Fact]
        public async Task OpenAiCompatible_FinishReasonLength_StillReturnsText_WithInformationalError()
        {
            string assistant = AssistantJson();
            var handler = new RecordingHandler((rec, ct) => Task.FromResult(JsonResponse(OpenAiSuccessJson(assistant, finishReason: "length"))));
            RcleTransportResult result = await NewTransport(handler).SendAsync(ProtocolFixtures.MakeTransportRequest(), OpenAiConfig(), CancellationToken.None);

            Assert.True(result.Success);
            Assert.Equal(assistant, result.AssistantText);
            Assert.Equal("finishReasonLength", result.Error);
            Assert.True(result.Retryable);
            Assert.Equal(123, result.Usage.PromptTokens);
            Assert.Equal(45, result.Usage.CompletionTokens);
            Assert.Equal(168, result.Usage.TotalTokens);
        }

        [Fact]
        public async Task OpenAiCompatible_MissingUsage_IsEstimatedFromPromptAndResponseText()
        {
            RcleBatchRequest request = ProtocolFixtures.MakeTransportRequest();
            string assistant = AssistantJson();
            var message = new JObject();
            message["role"] = "assistant";
            message["content"] = assistant;
            var choice = new JObject();
            choice["message"] = message;
            choice["finish_reason"] = "stop";
            var root = new JObject();
            root["choices"] = new JArray(choice);
            // 无 usage 字段。

            var handler = new RecordingHandler((rec, ct) => Task.FromResult(JsonResponse(root.ToString(Formatting.None))));
            RcleTransportResult result = await NewTransport(handler).SendAsync(request, OpenAiConfig(), CancellationToken.None);

            Assert.True(result.Success, result.Error);
            Assert.NotNull(result.Usage);
            Assert.True(result.Usage.Estimated);
            int expectedPrompt = TokenEstimator.EstimateTokens(RclePromptBuilder.BuildSystemPrompt(request.TargetLanguage))
                + TokenEstimator.EstimateTokens(RcleJson.Serialize(request));
            int expectedCompletion = TokenEstimator.EstimateTokens(assistant);
            Assert.Equal(expectedPrompt, result.Usage.PromptTokens);
            Assert.Equal(expectedCompletion, result.Usage.CompletionTokens);
            Assert.Equal(expectedPrompt + expectedCompletion, result.Usage.TotalTokens);
        }

        [Fact]
        public async Task OpenAiCompatible_PartialUsage_FillsMissingCountsAndMarksEstimated()
        {
            string assistant = AssistantJson();
            var message = new JObject();
            message["role"] = "assistant";
            message["content"] = assistant;
            var choice = new JObject();
            choice["message"] = message;
            choice["finish_reason"] = "stop";
            var usage = new JObject();
            usage["prompt_tokens"] = 100;
            usage["completion_tokens"] = 20; // total_tokens 缺失
            var root = new JObject();
            root["choices"] = new JArray(choice);
            root["usage"] = usage;

            var handler = new RecordingHandler((rec, ct) => Task.FromResult(JsonResponse(root.ToString(Formatting.None))));
            RcleTransportResult result = await NewTransport(handler).SendAsync(ProtocolFixtures.MakeTransportRequest(), OpenAiConfig(), CancellationToken.None);

            Assert.True(result.Success, result.Error);
            Assert.Equal(100, result.Usage.PromptTokens);
            Assert.Equal(20, result.Usage.CompletionTokens);
            Assert.Equal(120, result.Usage.TotalTokens);
            Assert.True(result.Usage.Estimated);
        }

        // ------------------------------------------------------------------
        // Google Gemini
        // ------------------------------------------------------------------

        [Fact]
        public async Task GoogleGemini_SendsSystemInstructionAndContents_WithHeaderKey_AndSkipsThoughtParts()
        {
            RcleBatchRequest request = ProtocolFixtures.MakeTransportRequest();
            RcleTransportConfig config = GeminiConfig();
            string assistant = AssistantJson();
            int split = 24;

            var parts = new JArray();
            var thought1 = new JObject();
            thought1["thought"] = true;
            thought1["text"] = "internal reasoning that must not be sent";
            parts.Add(thought1);
            var text1 = new JObject();
            text1["text"] = assistant.Substring(0, split);
            parts.Add(text1);
            var thought2 = new JObject();
            thought2["thought"] = true;
            thought2["text"] = "more hidden reasoning";
            parts.Add(thought2);
            var text2 = new JObject();
            text2["text"] = assistant.Substring(split);
            parts.Add(text2);

            var content = new JObject();
            content["role"] = "model";
            content["parts"] = parts;
            var candidate = new JObject();
            candidate["content"] = content;
            candidate["finishReason"] = "STOP";
            var usage = new JObject();
            usage["promptTokenCount"] = 11;
            usage["candidatesTokenCount"] = 22;
            usage["totalTokenCount"] = 33;
            var root = new JObject();
            root["candidates"] = new JArray(candidate);
            root["usageMetadata"] = usage;

            var handler = new RecordingHandler((rec, ct) => Task.FromResult(JsonResponse(root.ToString(Formatting.None))));
            RcleTransportResult result = await NewTransport(handler).SendAsync(request, config, CancellationToken.None);

            Assert.True(result.Success, result.Error);
            Assert.Equal(assistant, result.AssistantText);
            Assert.Null(result.Error);
            Assert.Equal(200, result.HttpStatus);
            Assert.Equal(11, result.Usage.PromptTokens);
            Assert.Equal(22, result.Usage.CompletionTokens);
            Assert.Equal(33, result.Usage.TotalTokens);
            Assert.False(result.Usage.Estimated);

            RecordedRequest sent = handler.Last;
            Assert.Equal(1, handler.CallCount);
            Assert.Equal("POST", sent.Method);
            Assert.Equal("https://generativelanguage.example.test/v1beta/models/gemini-test-1.5:generateContent", sent.Url);
            Assert.DoesNotContain(GeminiKey, sent.Url);
            Assert.DoesNotContain(GeminiKey, sent.Body);
            Assert.False(sent.Headers.ContainsKey("Authorization"));
            Assert.Equal(GeminiKey, sent.Headers["x-goog-api-key"]);
            Assert.Equal("application/json", sent.ContentType);

            JObject body = JObject.Parse(sent.Body);
            Assert.Null(body["messages"]);
            Assert.Null(body["system_instruction"]); // 不使用已废弃字段
            string expectedSystem = RclePromptBuilder.BuildSystemPrompt(request.TargetLanguage);
            string expectedUser = RcleJson.Serialize(request);
            Assert.Equal(expectedSystem, (string)body["systemInstruction"]["parts"][0]["text"]);
            Assert.Equal("user", (string)body["contents"][0]["role"]);
            Assert.Equal(expectedUser, (string)body["contents"][0]["parts"][0]["text"]);
            Assert.Equal(1024, (int)body["generationConfig"]["maxOutputTokens"]);
            Assert.Equal("application/json", (string)body["generationConfig"]["responseMimeType"]);
            Assert.Null(body["generationConfig"]["responseFormat"]);

            JObject sentRequest = JObject.Parse((string)body["contents"][0]["parts"][0]["text"]);
            Assert.True(JToken.DeepEquals(JObject.Parse(expectedUser), sentRequest));
            Assert.Equal("A feudal river kingdom of oath-bound lords", (string)sentRequest["mod"]["profile"]["worldSetting"]);
            Assert.Equal(4, (int)sentRequest["glossary"]["version"]);
            Assert.Equal(ProtocolFixtures.TransportBatchId, (string)sentRequest["translationBatch"]["batchId"]);
            Assert.Equal("HoldBridge", (string)sentRequest["items"][0]["defName"]);
            Assert.Equal("JobDef HoldBridge: a military command to defend the bridge at dawn.", (string)sentRequest["items"][0]["surroundingContext"]);
        }

        [Fact]
        public async Task GoogleGemini_NonPositiveMaxOutputTokens_IsOmitted_AndJsonObjectFlagDoesNotLeakIntoBody()
        {
            RcleTransportConfig config = GeminiConfig();
            config.MaxOutputTokens = 0;
            config.RequestJsonObject = true;
            var handler = new RecordingHandler((rec, ct) => Task.FromResult(JsonResponse(GeminiSuccessJson(AssistantJson()))));
            RcleTransportResult result = await NewTransport(handler).SendAsync(ProtocolFixtures.MakeTransportRequest(), config, CancellationToken.None);

            Assert.True(result.Success, result.Error);
            JObject body = JObject.Parse(handler.Last.Body);
            Assert.Null(body["generationConfig"]["maxOutputTokens"]);
            Assert.Equal("application/json", (string)body["generationConfig"]["responseMimeType"]);
            Assert.Null(body["response_format"]);
            Assert.Null(body["generationConfig"]["response_format"]);
            Assert.Null(body["generationConfig"]["responseFormat"]);
        }

        [Fact]
        public async Task GoogleGemini_MissingUsage_IsEstimated()
        {
            RcleBatchRequest request = ProtocolFixtures.MakeTransportRequest();
            var part = new JObject();
            part["text"] = AssistantJson();
            var content = new JObject();
            content["parts"] = new JArray(part);
            var candidate = new JObject();
            candidate["content"] = content;
            var root = new JObject();
            root["candidates"] = new JArray(candidate);

            var handler = new RecordingHandler((rec, ct) => Task.FromResult(JsonResponse(root.ToString(Formatting.None))));
            RcleTransportResult result = await NewTransport(handler).SendAsync(request, GeminiConfig(), CancellationToken.None);

            Assert.True(result.Success, result.Error);
            Assert.True(result.Usage.Estimated);
            Assert.True(result.Usage.PromptTokens > 0);
            Assert.True(result.Usage.CompletionTokens > 0);
            Assert.Equal(result.Usage.PromptTokens + result.Usage.CompletionTokens, result.Usage.TotalTokens);
        }

        [Fact]
        public async Task GoogleGemini_HttpErrorBodyContainingKey_IsSanitized_AndKeyStaysOutOfUrl()
        {
            var handler = new RecordingHandler((rec, ct) => Task.FromResult(JsonResponse("upstream rejected gemini-key-abc", 403)));
            RcleTransportResult result = await NewTransport(handler).SendAsync(ProtocolFixtures.MakeTransportRequest(), GeminiConfig(), CancellationToken.None);

            Assert.False(result.Success);
            Assert.Equal(403, result.HttpStatus);
            Assert.False(result.Retryable);
            Assert.StartsWith("httpStatus 403: ", result.Error);
            Assert.DoesNotContain(GeminiKey, result.Error);
            Assert.Contains("***", result.Error);
            Assert.DoesNotContain(GeminiKey, handler.Last.Url);
            Assert.DoesNotContain(GeminiKey, handler.Last.Body);
        }

        // ------------------------------------------------------------------
        // HTTP 错误 / 信封错误 / 空文本
        // ------------------------------------------------------------------

        [Theory]
        [InlineData(429, true)]
        [InlineData(408, true)]
        [InlineData(500, true)]
        [InlineData(503, true)]
        [InlineData(401, false)]
        [InlineData(400, false)]
        [InlineData(403, false)]
        [InlineData(404, false)]
        public async Task Non2xx_ReturnsHttpStatusError_WithExpectedRetryableFlag(int status, bool retryable)
        {
            var handler = new RecordingHandler((rec, ct) => Task.FromResult(JsonResponse("{\"error\":{\"message\":\"upstream failure\"}}", status)));
            RcleTransportResult result = await NewTransport(handler).SendAsync(ProtocolFixtures.MakeTransportRequest(), OpenAiConfig(), CancellationToken.None);

            Assert.False(result.Success);
            Assert.Equal(status, result.HttpStatus);
            Assert.Equal(retryable, result.Retryable);
            Assert.StartsWith("httpStatus " + status + ": ", result.Error);
            Assert.Contains("upstream failure", result.Error);
            Assert.Null(result.AssistantText);
        }

        [Fact]
        public async Task HttpErrorBody_IsTruncatedTo500Chars_AndKeyIsMasked()
        {
            string body = "token=" + OpenAiKey + " " + new string('x', 900);
            var handler = new RecordingHandler((rec, ct) => Task.FromResult(JsonResponse(body, 500)));
            RcleTransportResult result = await NewTransport(handler).SendAsync(ProtocolFixtures.MakeTransportRequest(), OpenAiConfig(), CancellationToken.None);

            Assert.False(result.Success);
            Assert.Equal(500, result.HttpStatus);
            Assert.True(result.Retryable);
            Assert.DoesNotContain(OpenAiKey, result.Error);
            Assert.Contains("***", result.Error);
            Assert.Contains("token=***", result.Error);
            Assert.StartsWith("httpStatus 500: ", result.Error);
            Assert.True(result.Error.Length <= "httpStatus 500: ".Length + 500, "body snippet must be truncated to 500 chars, was " + result.Error.Length);
            Assert.NotNull(result.Usage);
        }

        [Theory]
        [InlineData("{\"choices\":[]}")]
        [InlineData("{\"choices\":[{\"message\":{\"content\":null}}]}")]
        [InlineData("{\"choices\":[{\"message\":{\"content\":\"   \"}}]}")]
        [InlineData("{\"choices\":[{\"message\":{}}]}")]
        [InlineData("{\"choices\":[{\"message\":{\"content\":[{\"type\":\"image_url\",\"text\":\"ignored\"}]}}]}")]
        public async Task OpenAiCompatible_EmptyAssistantText_IsRetryableFailure(string responseJson)
        {
            var handler = new RecordingHandler((rec, ct) => Task.FromResult(JsonResponse(responseJson)));
            RcleTransportResult result = await NewTransport(handler).SendAsync(ProtocolFixtures.MakeTransportRequest(), OpenAiConfig(), CancellationToken.None);

            Assert.False(result.Success);
            Assert.Equal("emptyAssistantText", result.Error);
            Assert.True(result.Retryable);
            Assert.Equal(200, result.HttpStatus);
            Assert.Null(result.AssistantText);
            Assert.NotNull(result.Usage);
        }

        [Theory]
        [InlineData("{\"candidates\":[]}")]
        [InlineData("{\"candidates\":[{\"content\":{\"parts\":[]}}]}")]
        [InlineData("{\"candidates\":[{\"content\":{\"parts\":[{\"thought\":true,\"text\":\"only hidden thinking\"}]}}]}")]
        public async Task GoogleGemini_EmptyAssistantText_IsRetryableFailure(string responseJson)
        {
            var handler = new RecordingHandler((rec, ct) => Task.FromResult(JsonResponse(responseJson)));
            RcleTransportResult result = await NewTransport(handler).SendAsync(ProtocolFixtures.MakeTransportRequest(), GeminiConfig(), CancellationToken.None);

            Assert.False(result.Success);
            Assert.Equal("emptyAssistantText", result.Error);
            Assert.True(result.Retryable);
            Assert.Equal(200, result.HttpStatus);
            Assert.Null(result.AssistantText);
        }

        [Theory]
        [InlineData("<html>bad gateway</html>")]
        [InlineData("[]")]
        [InlineData("not json")]
        [InlineData("")]
        public async Task InvalidProviderEnvelope_IsRetryableFailure(string responseBody)
        {
            var handler = new RecordingHandler((rec, ct) => Task.FromResult(JsonResponse(responseBody, 200)));
            RcleTransportResult result = await NewTransport(handler).SendAsync(ProtocolFixtures.MakeTransportRequest(), OpenAiConfig(), CancellationToken.None);

            Assert.False(result.Success);
            Assert.Equal("invalidProviderEnvelope", result.Error);
            Assert.True(result.Retryable);
            Assert.Equal(200, result.HttpStatus);
            Assert.Null(result.AssistantText);
            Assert.NotNull(result.Usage);
            Assert.True(result.Usage.Estimated);
        }

        // ------------------------------------------------------------------
        // 取消 / 超时 / 异常脱敏 / 非法参数
        // ------------------------------------------------------------------

        [Fact]
        public async Task CallerCancelledBeforeSend_ReturnsCancelled_WithoutCallingHandler()
        {
            var handler = new RecordingHandler((rec, ct) => Task.FromResult(JsonResponse(OpenAiSuccessJson(AssistantJson()))));
            var transport = NewTransport(handler);
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                RcleTransportResult result = await transport.SendAsync(ProtocolFixtures.MakeTransportRequest(), OpenAiConfig(), cts.Token);

                Assert.False(result.Success);
                Assert.Equal("cancelled", result.Error);
                Assert.False(result.Retryable);
                Assert.Equal(0, result.HttpStatus);
                Assert.Equal(0, handler.CallCount);
            }
        }

        [Fact]
        public async Task CallerCancellationDuringSend_ReturnsCancelled_WithoutThrowing()
        {
            var handler = new RecordingHandler(async (rec, ct) =>
            {
                await Task.Delay(5000, ct).ConfigureAwait(false);
                return JsonResponse(OpenAiSuccessJson(AssistantJson()));
            });
            var transport = NewTransport(handler);
            using (var cts = new CancellationTokenSource())
            {
                cts.CancelAfter(40);
                RcleTransportResult result = await transport.SendAsync(ProtocolFixtures.MakeTransportRequest(), OpenAiConfig(), cts.Token);

                Assert.False(result.Success);
                Assert.Equal("cancelled", result.Error);
                Assert.False(result.Retryable);
                Assert.Equal(0, result.HttpStatus);
            }
        }

        [Fact]
        public async Task Timeout_ReturnsTimeout_Retryable()
        {
            var handler = new RecordingHandler(async (rec, ct) =>
            {
                // 模拟慢响应：由传输层 config.TimeoutSeconds=1 的 CTS 触发取消。
                await Task.Delay(5000, ct).ConfigureAwait(false);
                return JsonResponse(OpenAiSuccessJson(AssistantJson()));
            });
            RcleTransportConfig config = OpenAiConfig();
            config.TimeoutSeconds = 1;
            RcleHttpTransport transport = NewTransport(handler);

            RcleTransportResult result = await transport.SendAsync(ProtocolFixtures.MakeTransportRequest(), config, CancellationToken.None);

            Assert.False(result.Success);
            Assert.Equal("timeout", result.Error);
            Assert.True(result.Retryable);
            Assert.Equal(0, result.HttpStatus);
            Assert.Null(result.AssistantText);
        }

        [Fact]
        public async Task HandlerException_IsSanitized_AndNetworkFailureIsRetryable()
        {
            var handler = new RecordingHandler((rec, ct) =>
            {
                throw new HttpRequestException("upstream refused connection for " + OpenAiKey + " at /v1?key=" + OpenAiKey);
            });
            RcleTransportResult result = await NewTransport(handler).SendAsync(ProtocolFixtures.MakeTransportRequest(), OpenAiConfig(), CancellationToken.None);

            Assert.False(result.Success);
            Assert.True(result.Retryable);
            Assert.Equal(0, result.HttpStatus);
            Assert.False(string.IsNullOrEmpty(result.Error));
            Assert.DoesNotContain(OpenAiKey, result.Error);
            Assert.Contains("***", result.Error);
            Assert.Contains("upstream refused connection", result.Error);
        }

        [Fact]
        public async Task NonNetworkException_IsSanitized_AndNotRetryable()
        {
            var handler = new RecordingHandler((rec, ct) =>
            {
                throw new InvalidOperationException("bad configuration for " + OpenAiKey);
            });
            RcleTransportResult result = await NewTransport(handler).SendAsync(ProtocolFixtures.MakeTransportRequest(), OpenAiConfig(), CancellationToken.None);

            Assert.False(result.Success);
            Assert.False(result.Retryable);
            Assert.Equal(0, result.HttpStatus);
            Assert.DoesNotContain(OpenAiKey, result.Error);
            Assert.Contains("***", result.Error);
            Assert.Contains("bad configuration", result.Error);
        }

        [Fact]
        public async Task NullRequestOrConfigOrBlankBaseUrl_ReturnsFailure_WithoutCallingHandler()
        {
            var handler = new RecordingHandler((rec, ct) => Task.FromResult(JsonResponse(OpenAiSuccessJson(AssistantJson()))));
            var transport = NewTransport(handler);
            RcleBatchRequest request = ProtocolFixtures.MakeTransportRequest();

            RcleTransportResult nullRequest = await transport.SendAsync(null, OpenAiConfig(), CancellationToken.None);
            Assert.False(nullRequest.Success);
            Assert.False(nullRequest.Retryable);
            Assert.False(string.IsNullOrEmpty(nullRequest.Error));

            RcleTransportResult nullConfig = await transport.SendAsync(request, null, CancellationToken.None);
            Assert.False(nullConfig.Success);
            Assert.False(nullConfig.Retryable);
            Assert.False(string.IsNullOrEmpty(nullConfig.Error));

            RcleTransportConfig blank = OpenAiConfig();
            blank.BaseUrl = "   ";
            RcleTransportResult blankBaseUrl = await transport.SendAsync(request, blank, CancellationToken.None);
            Assert.False(blankBaseUrl.Success);
            Assert.False(blankBaseUrl.Retryable);
            Assert.False(string.IsNullOrEmpty(blankBaseUrl.Error));

            Assert.Equal(0, handler.CallCount);
        }

        [Fact]
        public void Transport_ImplementsInterface_AndRejectsNullHttpClient()
        {
            IRcleTranslationTransport transport = new RcleHttpTransport(new HttpClient(new RecordingHandler((rec, ct) => Task.FromResult(JsonResponse("{}")))));
            Assert.NotNull(transport);
            Assert.Throws<ArgumentNullException>(() => new RcleHttpTransport((HttpClient)null));
        }
    }
}
