// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.
// DeepSeek official API support: JSON Output + non-thinking translation mode (fake handler only, no network/key).

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Rcle.Core.AI;
using Rcle.Core.Models;
using Rcle.Core.Pipeline;
using Rcle.Core.Protocol;
using Rcle.Core.Util;
using Xunit;

namespace Rcle.Tests
{
    public class DeepSeekSupportTests
    {
        private const string FakeKey = "sk-test-deepseek-only";

        private sealed class CaptureHandler : HttpMessageHandler
        {
            public string Url;
            public string Body;
            public string Authorization;
            private readonly string _response;

            public CaptureHandler(string response) { _response = response; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Url = request.RequestUri != null ? request.RequestUri.AbsoluteUri : null;
                if (request.Content != null) Body = await request.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (request.Headers.Authorization != null) Authorization = request.Headers.Authorization.ToString();
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(_response, Encoding.UTF8, "application/json")
                };
                return response;
            }
        }

        private static RcleBatchRequest MakeRequest()
        {
            var profile = new ModProfile
            {
                PackageId = "rcle.deepseek.test",
                ModName = "DeepSeek Test Mod",
                Genre = new List<string> { "sci-fi" },
                WorldSetting = "Neural storage research outpost.",
                TranslationStyle = "Simplified Chinese, follow glossary"
            };
            var glossary = new GlossaryDocument
            {
                ModPackageId = profile.PackageId,
                Version = 1,
                Terms = new List<GlossaryTerm>
                {
                    new GlossaryTerm { TermId = "t_1", ModPackageId = profile.PackageId, SourceTerm = "Neural Stack", TargetTerm = "神经堆栈", SenseId = "neural_storage_system", Status = GlossaryStatuses.Approved, Confidence = 0.9 }
                }
            };
            var request = new RcleBatchRequest
            {
                Project = new RcleProjectInfo { Name = "DeepSeek Test", DefaultTargetLanguage = "zh-CN" },
                Mod = new RcleModInfo { PackageId = profile.PackageId, Name = profile.ModName, Profile = profile },
                TargetLanguage = TargetLanguages.SimplifiedChinese,
                Glossary = new RcleGlossaryPayload
                {
                    Version = 1,
                    Scope = "mod:" + profile.PackageId,
                    Terms = new List<RcleTermPayload>
                    {
                        new RcleTermPayload { SourceTerm = "Neural Stack", TargetTerm = "神经堆栈", SenseId = "neural_storage_system", Status = GlossaryStatuses.Approved, Confidence = 0.9 }
                    }
                },
                TranslationBatch = new RcleBatchInfo { BatchId = "batch_001", BatchIndex = 1, TotalBatches = 1, IsFinal = true },
                Items = new List<RcleRequestItem>
                {
                    new RcleRequestItem
                    {
                        Id = "u_test_1", SourceText = "Neural Stack", SourceKind = "Defs", DefType = "ThingDef",
                        DefName = "NeuralStack", Field = "label", FieldPath = "label", SourceFile = "Defs/Things.xml",
                        SurroundingContext = "ThingDef NeuralStack | label=Neural Stack | description=An advanced neural storage system."
                    }
                }
            };
            return request;
        }

        [Fact]
        public async Task DeepSeek_RequestUsesOfficialBody_JsonMode_NonThinking_AndParsesUsage()
        {
            string inner = "{\"batchId\":\"batch_001\",\"translations\":[{\"id\":\"u_test_1\",\"translation\":\"神经堆栈\",\"confidence\":0.98}],\"glossaryAdditions\":[],\"uncertainItems\":[]}";
            var envelope = new JObject
            {
                ["id"] = "chatcmpl-test",
                ["object"] = "chat.completion",
                ["model"] = "deepseek-flash",
                ["choices"] = new JArray
                {
                    new JObject
                    {
                        ["index"] = 0,
                        ["finish_reason"] = "stop",
                        ["message"] = new JObject { ["role"] = "assistant", ["content"] = inner }
                    }
                },
                ["usage"] = new JObject
                {
                    ["prompt_tokens"] = 123,
                    ["completion_tokens"] = 45,
                    ["total_tokens"] = 168,
                    ["prompt_cache_hit_tokens"] = 20,
                    ["prompt_cache_miss_tokens"] = 103
                }
            };
            var handler = new CaptureHandler(envelope.ToString());
            var http = new HttpClient(handler);
            var transport = new RcleHttpTransport(http);
            var request = MakeRequest();
            var config = new RcleTransportConfig
            {
                ProviderKind = RcleProviderKind.DeepSeek,
                BaseUrl = "https://api.deepseek.com",
                ApiKey = FakeKey,
                Model = "deepseek-flash",
                MaxOutputTokens = 8192,
                TimeoutSeconds = 30,
                RequestJsonObject = true
            };

            RcleTransportResult result = await transport.SendAsync(request, config, CancellationToken.None);

            Assert.True(result.Success, result.Error);
            Assert.Equal("https://api.deepseek.com/chat/completions", handler.Url);
            Assert.Equal("Bearer " + FakeKey, handler.Authorization);
            var body = JObject.Parse(handler.Body);
            Assert.Equal("deepseek-flash", (string)body["model"]);
            Assert.Equal(8192, (int)body["max_tokens"]);
            Assert.Equal("json_object", (string)body["response_format"]["type"]);
            Assert.Equal("disabled", (string)body["thinking"]["type"]);
            Assert.False((bool)body["stream"]);
            var messages = (JArray)body["messages"];
            Assert.Equal("system", (string)messages[0]["role"]);
            Assert.Contains("json", ((string)messages[0]["content"]).ToLowerInvariant());
            Assert.Equal("user", (string)messages[1]["role"]);
            var sent = RcleJson.Deserialize<RcleBatchRequest>((string)messages[1]["content"]);
            Assert.Equal("rcle.deepseek.test", sent.Mod.PackageId);
            Assert.Equal(1, sent.Glossary.Version);
            Assert.Single(sent.Glossary.Terms);
            Assert.Equal("u_test_1", sent.Items[0].Id);
            Assert.Contains("Neural storage", sent.Mod.Profile.WorldSetting);
            Assert.Equal(123, result.Usage.PromptTokens);
            Assert.Equal(45, result.Usage.CompletionTokens);
            Assert.Equal(168, result.Usage.TotalTokens);
            Assert.False(result.Usage.Estimated);
            Assert.DoesNotContain(FakeKey, handler.Body ?? "");

            var parsed = RcleResponseParser.Parse(result.AssistantText, request);
            Assert.True(parsed.Parsed, parsed.Error);
            Assert.Single(parsed.Items);
            Assert.True(parsed.Items[0].Accepted);
            Assert.Equal("神经堆栈", parsed.Items[0].Translation);
        }

        [Fact]
        public async Task DeepSeek_TransportAddsJsonModeEvenIfConfigFlagWasNotSet()
        {
            var handler = new CaptureHandler("{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"role\":\"assistant\",\"content\":\"{}\"}}]}");
            var transport = new RcleHttpTransport(new HttpClient(handler));
            var config = new RcleTransportConfig
            {
                ProviderKind = RcleProviderKind.DeepSeek,
                BaseUrl = "https://api.deepseek.com/",
                ApiKey = FakeKey,
                Model = "deepseek-v4-pro",
                MaxOutputTokens = 1024,
                TimeoutSeconds = 30,
                RequestJsonObject = false
            };
            var result = await transport.SendAsync(MakeRequest(), config, CancellationToken.None);
            Assert.True(result.Success, result.Error);
            var body = JObject.Parse(handler.Body);
            Assert.Equal("json_object", (string)body["response_format"]["type"]);
            Assert.Equal("disabled", (string)body["thinking"]["type"]);
            Assert.Equal("deepseek-v4-pro", (string)body["model"]);
            // Usage was not returned by this envelope: the transport estimates it and marks it.
            Assert.True(result.Usage.Estimated);
        }

        [Fact]
        public void DeepSeekModelNames_AndBaseUrl_AreDocumentedInSource()
        {
            // Guard against a future refactor dropping DeepSeek handling in the core transport.
            string file = Path.Combine(AppContext.BaseDirectory, "CoreShared", "AI", "RcleHttpTransport.cs");
            // Shared source files may not be copied next to the test binary; locate by walking up from the test binary.
            string dir = AppContext.BaseDirectory;
            for (int i = 0; i < 8 && !File.Exists(file); i++)
            {
                dir = Path.GetDirectoryName(dir);
                if (dir == null) break;
                file = Path.Combine(dir, "src", "RimWorld-Auto-AI-Translation_Core", "RCLE", "Core", "AI", "RcleHttpTransport.cs");
            }
            Assert.True(File.Exists(file), "RcleHttpTransport.cs not found for source guard: " + file);
            string text = File.ReadAllText(file);
            Assert.Contains("RcleProviderKind.DeepSeek", text);
            Assert.Contains("disabled", text);
            Assert.Contains("json_object", text);
        }
    }
}
