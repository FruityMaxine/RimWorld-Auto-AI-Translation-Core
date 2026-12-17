// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Rcle.Core.Context;
using Rcle.Core.Models;
using Xunit;

namespace Rcle.Tests
{
    public class ContextWorkshopTests
    {
        private const string SuccessJson =
            "{\"response\":{\"publishedfiledetails\":[{" +
            "\"publishedfileid\":\"123456\"," +
            "\"result\":1," +
            "\"title\":\"Medieval Overhaul\"," +
            "\"description\":\"Adds knights, lords, manors and fiefs.\"," +
            "\"tags\":[{\"tag\":\"Medieval\"},{\"tag\":\"Overhaul\"}]," +
            "\"creator\":\"76561198000000000\"," +
            "\"time_updated\":1700000000," +
            "\"consumer_app_id\":294100," +
            "\"file_size\":123456" +
            "}]}}";

        private sealed class StubHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

            public StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
            {
                _responder = responder;
            }

            public int Calls;
            public HttpMethod Method;
            public Uri RequestUri;
            public string Body;
            public string ContentType;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Calls++;
                Method = request.Method;
                RequestUri = request.RequestUri;
                if (request.Content != null)
                {
                    if (request.Content.Headers.ContentType != null) ContentType = request.Content.Headers.ContentType.ToString();
                    Body = await request.Content.ReadAsStringAsync();
                }
                return await _responder(request, cancellationToken);
            }
        }

        private static HttpResponseMessage JsonResponse(string json, HttpStatusCode status = HttpStatusCode.OK)
        {
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(json ?? "", Encoding.UTF8, "application/json")
            };
        }

        [Fact]
        public async Task Fetch_PostsExpectedFormToSteamEndpoint_AndParsesMetadata()
        {
            var handler = new StubHandler((request, token) => Task.FromResult(JsonResponse(SuccessJson)));
            using (var http = new HttpClient(handler))
            {
                var client = new SteamWorkshopClient(http);

                WorkshopMetadata meta = await client.FetchAsync(" 123456 ");

                Assert.NotNull(meta);
                Assert.Equal(1, handler.Calls);
                Assert.Equal(HttpMethod.Post, handler.Method);
                Assert.Equal(SteamWorkshopClient.Endpoint, handler.RequestUri.ToString());
                Assert.Equal("https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/", handler.RequestUri.ToString());
                Assert.Equal("itemcount=1&publishedfileids[0]=123456", handler.Body);
                Assert.NotNull(handler.ContentType);
                Assert.StartsWith("application/x-www-form-urlencoded", handler.ContentType);

                Assert.Equal("123456", meta.WorkshopId);
                Assert.Equal("Medieval Overhaul", meta.Title);
                Assert.Equal("Adds knights, lords, manors and fiefs.", meta.Description);
                Assert.Equal(new[] { "Medieval", "Overhaul" }, meta.Tags);
                Assert.Equal("76561198000000000", meta.CreatorSteamId);
                Assert.Equal("", meta.AuthorName);
                Assert.Equal(1700000000L, meta.TimeUpdatedUnix);
                Assert.Equal("2023-11-14T22:13:20.000Z", meta.TimeUpdatedUtc);
                Assert.Equal("https://steamcommunity.com/sharedfiles/filedetails/?id=123456", meta.Url);
                Assert.Equal("steam_workshop", meta.Source);
                Assert.False(string.IsNullOrWhiteSpace(meta.FetchedAtUtc));
                Assert.EndsWith("Z", meta.FetchedAtUtc);
                Assert.NotNull(meta.Warnings);
            }
        }

        [Fact]
        public void Parse_MapsDetails_WithoutNetwork()
        {
            WorkshopMetadata meta = SteamWorkshopClient.Parse(SuccessJson, "123456");

            Assert.NotNull(meta);
            Assert.Equal("123456", meta.WorkshopId);
            Assert.Equal("Medieval Overhaul", meta.Title);
            Assert.Equal("Medieval", meta.Tags[0]);
            Assert.Equal("Overhaul", meta.Tags[1]);
            Assert.Equal("76561198000000000", meta.CreatorSteamId);
            Assert.Equal("", meta.AuthorName);
            Assert.Equal("steam_workshop", meta.Source);
            Assert.NotNull(meta.FetchedAtUtc);
        }

        [Fact]
        public void Parse_ResultNotOne_ReturnsNull()
        {
            string failedResult = SuccessJson.Replace("\"result\":1", "\"result\":9");
            Assert.Null(SteamWorkshopClient.Parse(failedResult, "123456"));
            Assert.Null(SteamWorkshopClient.Parse("{\"response\":{\"publishedfiledetails\":[{\"title\":\"No result\"}]}}", "123456"));
            Assert.Null(SteamWorkshopClient.Parse("{\"response\":{\"publishedfiledetails\":[]}}", "123456"));
            Assert.Null(SteamWorkshopClient.Parse("{\"response\":{}}", "123456"));
            Assert.Null(SteamWorkshopClient.Parse("{}", "123456"));
        }

        [Fact]
        public void Parse_InvalidJsonOrMissingId_ReturnsNull()
        {
            Assert.Null(SteamWorkshopClient.Parse("not json at all", "123456"));
            Assert.Null(SteamWorkshopClient.Parse("", "123456"));
            Assert.Null(SteamWorkshopClient.Parse(null, "123456"));
            Assert.Null(SteamWorkshopClient.Parse(SuccessJson, ""));
            Assert.Null(SteamWorkshopClient.Parse(SuccessJson, "abc"));
        }

        [Fact]
        public void Parse_MissingOptionalFields_AreSafeDefaults()
        {
            const string json =
                "{\"response\":{\"publishedfiledetails\":[{\"result\":\"1\",\"title\":\"Minimal\",\"creator\":12345}]}}";
            WorkshopMetadata meta = SteamWorkshopClient.Parse(json, "42");

            Assert.NotNull(meta);
            Assert.Equal("Minimal", meta.Title);
            Assert.Equal("", meta.Description);
            Assert.Empty(meta.Tags);
            Assert.Equal("12345", meta.CreatorSteamId);
            Assert.Equal("", meta.AuthorName);
            Assert.Equal(0L, meta.TimeUpdatedUnix);
            Assert.Equal("", meta.TimeUpdatedUtc);
            Assert.Equal("https://steamcommunity.com/sharedfiles/filedetails/?id=42", meta.Url);
        }

        [Fact]
        public async Task Fetch_Http500_ReturnsNull_WithoutThrowing()
        {
            var handler = new StubHandler((request, token) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
                {
                    Content = new StringContent("server exploded", Encoding.UTF8, "text/plain")
                }));
            using (var http = new HttpClient(handler))
            {
                var client = new SteamWorkshopClient(http);
                WorkshopMetadata meta = await client.FetchAsync("123456");
                Assert.Null(meta);
                Assert.Equal(1, handler.Calls);
            }
        }

        [Fact]
        public async Task Fetch_InvalidJson_ReturnsNull_WithoutThrowing()
        {
            var handler = new StubHandler((request, token) => Task.FromResult(JsonResponse("<html>not json</html>")));
            using (var http = new HttpClient(handler))
            {
                var client = new SteamWorkshopClient(http);
                WorkshopMetadata meta = await client.FetchAsync("123456");
                Assert.Null(meta);
            }
        }

        [Fact]
        public async Task Fetch_ResultNotOne_ReturnsNull()
        {
            var handler = new StubHandler((request, token) =>
                Task.FromResult(JsonResponse(SuccessJson.Replace("\"result\":1", "\"result\":0"))));
            using (var http = new HttpClient(handler))
            {
                var client = new SteamWorkshopClient(http);
                WorkshopMetadata meta = await client.FetchAsync("123456");
                Assert.Null(meta);
            }
        }

        [Fact]
        public async Task Fetch_NetworkError_ReturnsNull_WithoutThrowing()
        {
            var handler = new StubHandler((request, token) => { throw new HttpRequestException("connection refused"); });
            using (var http = new HttpClient(handler))
            {
                var client = new SteamWorkshopClient(http);
                WorkshopMetadata meta = await client.FetchAsync("123456");
                Assert.Null(meta);
            }
        }

        [Fact]
        public async Task Fetch_TimeoutTaskCanceled_ReturnsNull_WithoutThrowing()
        {
            var handler = new StubHandler((request, token) => { throw new TaskCanceledException("simulated HttpClient timeout"); });
            using (var http = new HttpClient(handler))
            {
                var client = new SteamWorkshopClient(http);
                WorkshopMetadata meta = await client.FetchAsync("123456");
                Assert.Null(meta);
            }
        }

        [Fact]
        public async Task Fetch_CanceledToken_ReturnsNull_WithoutThrowing()
        {
            var handler = new StubHandler((request, token) =>
            {
                token.ThrowIfCancellationRequested();
                return Task.FromResult(JsonResponse(SuccessJson));
            });
            using (var http = new HttpClient(handler))
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                var client = new SteamWorkshopClient(http);
                WorkshopMetadata meta = await client.FetchAsync("123456", cts.Token);
                Assert.Null(meta);
            }
        }

        [Fact]
        public async Task Fetch_InvalidWorkshopId_DoesNotIssueRequest()
        {
            var handler = new StubHandler((request, token) => Task.FromResult(JsonResponse(SuccessJson)));
            using (var http = new HttpClient(handler))
            {
                var client = new SteamWorkshopClient(http);
                Assert.Null(await client.FetchAsync(""));
                Assert.Null(await client.FetchAsync("   "));
                Assert.Null(await client.FetchAsync("abc123"));
                Assert.Null(await client.FetchAsync("123/456"));
                Assert.Null(await client.FetchAsync(null));
                Assert.Equal(0, handler.Calls);
                Assert.Equal("", SteamWorkshopClient.NormalizeWorkshopId("not-a-number"));
                Assert.Equal("123456", SteamWorkshopClient.NormalizeWorkshopId(" 123456 "));
            }
        }

        [Fact]
        public void CreateDefaultHttpClient_HasTimeoutAndJsonAcceptHeader()
        {
            using (HttpClient client = SteamWorkshopClient.CreateDefaultHttpClient())
            {
                Assert.Equal(SteamWorkshopClient.DefaultTimeout, client.Timeout);
                Assert.True(client.DefaultRequestHeaders.Accept.Count > 0);
                Assert.Contains("application/json", client.DefaultRequestHeaders.Accept.ToString());
            }
        }
    }
}
