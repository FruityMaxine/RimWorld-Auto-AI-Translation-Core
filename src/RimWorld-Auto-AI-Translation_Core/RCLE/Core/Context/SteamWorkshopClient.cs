// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Rcle.Core.Models;
using Rcle.Core.Util;

namespace Rcle.Core.Context
{
    /// <summary>
    /// Steam 创意工坊公开元数据客户端（不需要 API key）。
    /// 调用 POST https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/，
    /// 表单为 itemcount=1&amp;publishedfileids[0]=&lt;id&gt;。
    /// 任何网络 / HTTP / 解析失败都返回 null（或带 Warnings 的对象），绝不向调用层抛出，也绝不阻止翻译；
    /// 超时或取消只影响当前这一次调用（取消同样返回 null）。不记录任何敏感信息。
    /// </summary>
    public sealed class SteamWorkshopClient
    {
        public const string Endpoint = "https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/";
        public const string SourceName = "steam_workshop";
        public const string WorkshopUrlPrefix = "https://steamcommunity.com/sharedfiles/filedetails/?id=";
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

        private readonly HttpClient _httpClient;

        public SteamWorkshopClient(HttpClient httpClient)
        {
            _httpClient = httpClient ?? CreateDefaultHttpClient();
        }

        /// <summary>创建默认 HttpClient（15 秒超时，Accept: application/json）。调用方负责生命周期。</summary>
        public static HttpClient CreateDefaultHttpClient()
        {
            var client = new HttpClient();
            client.Timeout = DefaultTimeout;
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            return client;
        }

        /// <summary>构造 GetPublishedFileDetails 的 application/x-www-form-urlencoded 请求体。</summary>
        public static string BuildRequestBody(string workshopId)
        {
            return "itemcount=1&publishedfileids[0]=" + (workshopId ?? "");
        }

        /// <summary>
        /// 获取创意工坊元数据。workshopId 必须是纯数字（去除首尾空白后）；失败、HTTP 非 2xx、取消、超时均返回 null。
        /// 作者名不可从该公开接口获得：AuthorName 留空，CreatorSteamId 填 creator，不编造作者名。
        /// </summary>
        public async Task<WorkshopMetadata> FetchAsync(string workshopId, CancellationToken cancellationToken = default(CancellationToken))
        {
            string id = NormalizeWorkshopId(workshopId);
            if (id.Length == 0 || _httpClient == null) return null;

            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Post, Endpoint))
                {
                    request.Content = new StringContent(BuildRequestBody(id), Encoding.UTF8, "application/x-www-form-urlencoded");
                    using (HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false))
                    {
                        if (response == null || !response.IsSuccessStatusCode) return null;
                        string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        return Parse(json, id);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // TaskCanceledException（超时/取消）属于 OperationCanceledException：只影响本次调用，返回 null。
                return null;
            }
            catch
            {
                // 网络错误、IO 错误等一律降级为“无工坊元数据”。
                return null;
            }
        }

        /// <summary>
        /// 纯解析方法：把 GetPublishedFileDetails 的 JSON 响应解析为 <see cref="WorkshopMetadata"/>。
        /// result != 1、缺少 publishedfiledetails[0]、无效 JSON 或 ID 为空时返回 null，不抛异常。
        /// consumer_app_id 与 file_size 会被安全解析但不落库（当前 WorkshopMetadata 模型没有对应字段）。
        /// </summary>
        public static WorkshopMetadata Parse(string json, string workshopId)
        {
            string id = NormalizeWorkshopId(workshopId);
            if (id.Length == 0 || string.IsNullOrWhiteSpace(json)) return null;

            try
            {
                JObject root = JObject.Parse(json);
                JToken response = root["response"];
                if (response == null) return null;
                var details = response["publishedfiledetails"] as JArray;
                if (details == null || details.Count == 0) return null;
                var detail = details[0] as JObject;
                if (detail == null) return null;

                int result = ReadInt(detail["result"], -1);
                if (result != 1) return null;

                var metadata = new WorkshopMetadata();
                metadata.WorkshopId = id;
                metadata.Title = ReadText(detail["title"]).Trim();
                metadata.Description = ReadText(detail["description"]).Trim();

                var tags = new List<string>();
                var tagArray = detail["tags"] as JArray;
                if (tagArray != null)
                {
                    foreach (JToken tagToken in tagArray)
                    {
                        var tagObject = tagToken as JObject;
                        if (tagObject == null) continue;
                        string tag = ReadText(tagObject["tag"]).Trim();
                        if (tag.Length == 0) continue;
                        if (!ContainsIgnoreCase(tags, tag)) tags.Add(tag);
                    }
                }
                metadata.Tags = tags;

                metadata.CreatorSteamId = ReadText(detail["creator"]).Trim();
                metadata.AuthorName = "";

                long updated = ReadLong(detail["time_updated"], 0);
                if (updated < 0) updated = 0;
                metadata.TimeUpdatedUnix = updated;
                metadata.TimeUpdatedUtc = FormatUnixUtc(updated);

                // 这两项按要求做安全解析；当前 WorkshopMetadata 没有对应属性，因此不保存。
                ReadLong(detail["consumer_app_id"], 0);
                ReadLong(detail["file_size"], 0);

                metadata.Url = WorkshopUrlPrefix + id;
                metadata.Source = SourceName;
                metadata.FetchedAtUtc = RcleTime.NowUtc();
                if (metadata.Warnings == null) metadata.Warnings = new List<string>();
                return metadata;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>创意工坊 ID 规范化：trim 后必须为纯数字，否则返回空字符串（不发起请求）。</summary>
        public static string NormalizeWorkshopId(string workshopId)
        {
            string id = (workshopId ?? "").Trim();
            if (id.Length == 0) return "";
            for (int i = 0; i < id.Length; i++)
            {
                if (id[i] < '0' || id[i] > '9') return "";
            }
            return id;
        }

        private static string FormatUnixUtc(long unixSeconds)
        {
            if (unixSeconds <= 0) return "";
            try
            {
                DateTime utc = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).UtcDateTime;
                return utc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            }
            catch
            {
                return "";
            }
        }

        private static string ReadText(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined) return "";
            if (token.Type == JTokenType.String) return (string)token ?? "";
            if (token.Type == JTokenType.Integer) return token.ToString();
            return "";
        }

        private static int ReadInt(JToken token, int fallback)
        {
            long value = ReadLong(token, long.MinValue);
            if (value == long.MinValue) return fallback;
            if (value > int.MaxValue) return int.MaxValue;
            if (value < int.MinValue) return int.MinValue;
            return (int)value;
        }

        private static long ReadLong(JToken token, long fallback)
        {
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined) return fallback;
            if (token.Type == JTokenType.Integer)
            {
                try { return Convert.ToInt64(((JValue)token).Value, CultureInfo.InvariantCulture); }
                catch { return fallback; }
            }
            if (token.Type == JTokenType.Float)
            {
                try { return Convert.ToInt64(((JValue)token).Value, CultureInfo.InvariantCulture); }
                catch { return fallback; }
            }
            if (token.Type == JTokenType.String)
            {
                long parsed;
                if (long.TryParse(((string)token ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)) return parsed;
                return fallback;
            }
            return fallback;
        }

        private static bool ContainsIgnoreCase(List<string> list, string value)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
    }
}
