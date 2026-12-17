// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

// 说明（截断修复与重试边界）：
// 解析器只做确定性的文本恢复：去 BOM / markdown 代码围栏、提取第一个 JSON 对象、
// 去尾逗号、转义字符串内的原始控制符、补齐被截断的结构闭括号（仅在截断点不在字符串内部时）。
// 不在字符串内部强行闭合引号：那样会接受半截译文，属于静默数据损坏；此类截断返回 Parsed=false。
// 若恢复出的文本仍不是合法 JSON，或根字段缺失（batchId/translations），返回 Parsed=false
// 并给出 Error；解析器自身不重试、不发起网络请求，是否重试以及如何重试由 orchestrator 决定。
// batchId 不一致、translations 缺失等致命结构错误下不会产生任何条目结果（无部分接受）。
// 单条译文缺失/非法、ID 重复/多余、校验器拒绝属于条目级问题：整批仍 Parsed=true。

using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Rcle.Core.Models;
using Rcle.Core.Text;

namespace Rcle.Core.Protocol
{
    /// <summary>
    /// 针对产生响应的那个请求，解析并严格校验一条 assistant 消息。
    /// <para>
    /// 条目匹配永远按响应里的 id（绝不按数组位置）；每个输入条目都按请求顺序得到唯一一个
    /// <see cref="RcleItemOutcome"/>。受保护标记校验委托给 <see cref="RcleTextValidator"/>，
    /// 任何校验器 issue 都会拒绝该条目。"looksUntranslated" 仅作为信息性 issue 保留，不会拒绝
    /// 其他方面合法的译文。JSON 响应尾部被截断时，仅在能确定性闭合的情况下修复；否则返回
    /// Parsed=false 与 Error "invalidJson: ..."，是否重试由 orchestrator 决定。
    /// </para>
    /// </summary>
    public static class RcleResponseParser
    {
        // 致命结构错误（RcleParsedResponse.Error）取值：
        //   emptyResponse / invalidRequest / invalidJson: <detail> / batchIdMismatch / missingTranslations
        // 条目级 issue（RcleItemOutcome.Issues）取值：
        //   missingFromResponse, duplicateId, missingTranslation, translationNotString, looksUntranslated
        //   以及 RcleTextValidator 原样报告的 issue（emptyTranslation, bracketTokenMissing:..., xmlTagMissing:... 等）
        // 非致命 warning（RcleParsedResponse.Warnings）取值：
        //   batchIdMissing, batchIdNotString, batchIdMismatch: ...
        //   invalidTranslationEntry:<idx>, translationIdMissing:<idx>, translationIdNotString:<idx>, translationIdEmpty:<idx>
        //   unknownId:<id>, duplicateId:<id>, unknownUncertainId:<id>, invalidUncertainItem:<idx>, invalidUncertainItems
        //   invalidGlossaryAddition:<idx>:<reason>, invalidGlossaryAdditions

        /// <summary>
        /// 解析一条 assistant 消息。坏输入不会抛异常：无法解析的文本返回 Parsed=false 且
        /// Error 非空。只有批次信封本身结构合法时才会产生逐条结果。
        /// </summary>
        public static RcleParsedResponse Parse(string rawAssistantText, RcleBatchRequest request)
        {
            var result = new RcleParsedResponse();
            try
            {
                if (request == null || request.TranslationBatch == null)
                {
                    return Fail(result, "invalidRequest");
                }
                if (string.IsNullOrWhiteSpace(rawAssistantText))
                {
                    return Fail(result, "emptyResponse");
                }

                string json;
                string extractError;
                if (!TryExtractJsonObject(rawAssistantText, out json, out extractError))
                {
                    return Fail(result, "invalidJson: " + (string.IsNullOrEmpty(extractError) ? "noJsonObject" : extractError));
                }

                JObject root;
                string parseError;
                if (!TryParseObjectWithRepair(json, out root, out parseError))
                {
                    return Fail(result, "invalidJson: " + (string.IsNullOrEmpty(parseError) ? "parseFailed" : parseError));
                }

                return ParseRoot(root, request, result);
            }
            catch (Exception ex)
            {
                // 解析器不向调用方抛异常：任何意外都转为 Parsed=false。
                result.Parsed = false;
                result.Error = "parserError: " + ShortMessage(ex);
                result.Items = new List<RcleItemOutcome>();
                result.GlossaryAdditions = new List<GlossaryAddition>();
                return result;
            }
        }

        /// <summary>
        /// 从原始 assistant 文本中提取一个 JSON 对象。处理开头的 UTF-8 BOM、Markdown 代码围栏、
        /// 前后说明文字，以及 JSON 字符串内的花括号/转义引号。首个 "{" 会被切到与之匹配的 "}"
        /// （能识别字符串与转义）；尾部截断的对象会作为待修复候选返回，供 <see cref="Parse"/> 尝试闭合。
        /// 完全没有对象时（例如顶层是数组，或文本里没有 "{"）返回 false 且 error 非空。
        /// 返回的 json 可能仍需 Parse 中的确定性修复。
        /// </summary>
        public static bool TryExtractJsonObject(string raw, out string json, out string error)
        {
            json = null;
            error = null;
            try
            {
                string text = StripLeadingBomAndWhitespace(raw);
                if (text == null || text.Length == 0)
                {
                    error = "emptyInput";
                    return false;
                }
                if (text[0] == '[')
                {
                    // 顶层是数组而不是对象：按协议拒绝，避免从数组里捞出第一个元素对象误当根对象。
                    error = "topLevelNotObject";
                    return false;
                }

                var fenced = new List<string>();
                int cursor = 0;
                while (cursor < text.Length)
                {
                    int open = text.IndexOf("```", cursor, StringComparison.Ordinal);
                    if (open < 0) break;
                    int after = open + 3;
                    int close = text.IndexOf("```", after, StringComparison.Ordinal);
                    if (close < 0)
                    {
                        fenced.Add(text.Substring(after));
                        break;
                    }
                    fenced.Add(text.Substring(after, close - after));
                    cursor = close + 3;
                }

                string fallback = null;
                for (int i = 0; i < fenced.Count; i++)
                {
                    string content = fenced[i];
                    string trimmed = content.TrimStart();
                    if (trimmed.Length == 0) continue;
                    if (trimmed[0] == '[')
                    {
                        error = "topLevelNotObject";
                        return false;
                    }
                    string parsedCandidate;
                    string fallbackCandidate;
                    if (TryFindCandidateInContent(content, out parsedCandidate, out fallbackCandidate))
                    {
                        json = parsedCandidate;
                        return true;
                    }
                    if (fallback == null && fallbackCandidate != null) fallback = fallbackCandidate;
                }

                // 没有代码围栏，或围栏内容全部失败时，回退到整段文本（比如围栏只是示例文本）。
                {
                    string parsedCandidate;
                    string fallbackCandidate;
                    if (TryFindCandidateInContent(text, out parsedCandidate, out fallbackCandidate))
                    {
                        json = parsedCandidate;
                        return true;
                    }
                    if (fallback == null && fallbackCandidate != null) fallback = fallbackCandidate;
                }

                if (fallback != null)
                {
                    // 返回最靠前的候选（可能是截断或待修复的 JSON）；Parse 会再次尝试修复，
                    // 仍失败时给出 invalidJson: <detail>。
                    json = fallback;
                    return true;
                }

                error = "noJsonObject";
                return false;
            }
            catch (Exception ex)
            {
                json = null;
                error = "extractError: " + ShortMessage(ex);
                return false;
            }
        }

        // ------------------------------------------------------------------
        // 根对象处理
        // ------------------------------------------------------------------

        private static RcleParsedResponse ParseRoot(JObject root, RcleBatchRequest request, RcleParsedResponse result)
        {
            List<string> warnings = result.Warnings ?? new List<string>();
            result.Warnings = warnings;

            // 1) batchId 必须存在且与请求完全一致（区分大小写），否则整批不成立。
            string expectedBatchId = request.TranslationBatch.BatchId;
            JToken batchIdToken = root["batchId"];
            string responseBatchId = null;
            if (batchIdToken == null || batchIdToken.Type == JTokenType.Null)
            {
                warnings.Add("batchIdMissing");
            }
            else if (batchIdToken.Type != JTokenType.String)
            {
                warnings.Add("batchIdNotString");
            }
            else
            {
                responseBatchId = (string)batchIdToken;
            }
            result.BatchId = responseBatchId;
            if (responseBatchId == null || !string.Equals(responseBatchId, expectedBatchId, StringComparison.Ordinal))
            {
                if (responseBatchId != null)
                {
                    warnings.Add("batchIdMismatch: expected '" + (expectedBatchId ?? "") + "', got '" + responseBatchId + "'");
                }
                return Fail(result, "batchIdMismatch");
            }

            // 2) translations 必须是数组；缺失或类型错误是致命结构错误。
            JArray translations = root["translations"] as JArray;
            if (translations == null)
            {
                warnings.Add("missingTranslations");
                return Fail(result, "missingTranslations");
            }

            // 3) 请求侧的 id 集合与输入顺序（按 id 对齐，绝不按位置）。
            List<RcleRequestItem> requestItems = request.Items ?? new List<RcleRequestItem>();
            var requestIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < requestItems.Count; i++)
            {
                RcleRequestItem item = requestItems[i];
                if (item != null && !string.IsNullOrEmpty(item.Id)) requestIds.Add(item.Id);
            }

            // 4) 先收齐所有 translations 条目，才能判断重复 id（重复时该 id 的所有出现都无效）。
            var entriesById = new Dictionary<string, List<TranslationEntry>>(StringComparer.Ordinal);
            for (int i = 0; i < translations.Count; i++)
            {
                JToken element = translations[i];
                JObject obj = element as JObject;
                if (obj == null)
                {
                    warnings.Add("invalidTranslationEntry:" + i);
                    continue;
                }

                JToken idToken = obj["id"];
                if (idToken == null || idToken.Type == JTokenType.Null)
                {
                    warnings.Add("translationIdMissing:" + i);
                    continue;
                }
                if (idToken.Type != JTokenType.String)
                {
                    warnings.Add("translationIdNotString:" + i);
                    continue;
                }
                string id = (string)idToken;
                if (string.IsNullOrWhiteSpace(id))
                {
                    warnings.Add("translationIdEmpty:" + i);
                    continue;
                }
                if (!requestIds.Contains(id))
                {
                    // 多余/未知 id：警告并忽略，不影响有效项。
                    warnings.Add("unknownId:" + id);
                    continue;
                }

                var entry = ReadTranslationEntry(obj, id);
                List<TranslationEntry> list;
                if (!entriesById.TryGetValue(id, out list))
                {
                    list = new List<TranslationEntry>();
                    entriesById[id] = list;
                }
                list.Add(entry);
            }

            foreach (KeyValuePair<string, List<TranslationEntry>> kv in entriesById)
            {
                if (kv.Value != null && kv.Value.Count > 1) warnings.Add("duplicateId:" + kv.Key);
            }

            // 5) uncertainItems：只对已知输入 id 生效；仍按校验结果决定 Accepted。
            Dictionary<string, string> uncertain = ParseUncertainItems(root, requestIds, warnings);

            // 6) 按请求顺序为每个输入 item 生成唯一 outcome。
            string langCode = request.TargetLanguage != null && !string.IsNullOrWhiteSpace(request.TargetLanguage.Code)
                ? request.TargetLanguage.Code
                : "zh-CN";
            var outcomes = new List<RcleItemOutcome>(requestItems.Count);
            for (int i = 0; i < requestItems.Count; i++)
            {
                RcleRequestItem item = requestItems[i];
                if (item == null) continue;

                var outcome = new RcleItemOutcome
                {
                    UnitId = item.Id,
                    Translation = null,
                    Confidence = null,
                    Accepted = false,
                    Issues = new List<string>(),
                    Uncertain = false,
                    UncertainReason = null
                };

                string uncertainReason;
                if (item.Id != null && uncertain.TryGetValue(item.Id, out uncertainReason))
                {
                    outcome.Uncertain = true;
                    outcome.UncertainReason = uncertainReason;
                }

                List<TranslationEntry> entries = null;
                if (!string.IsNullOrEmpty(item.Id)) entriesById.TryGetValue(item.Id, out entries);

                if (entries == null || entries.Count == 0)
                {
                    outcome.Issues.Add("missingFromResponse");
                    outcomes.Add(outcome);
                    continue;
                }
                if (entries.Count > 1)
                {
                    // 重复 id：不任取一个，该 id 的 outcome 直接判无效。
                    outcome.Issues.Add("duplicateId");
                    outcomes.Add(outcome);
                    continue;
                }

                TranslationEntry entry = entries[0];
                outcome.Confidence = entry.Confidence;
                if (entry.TranslationIssues.Count > 0)
                {
                    outcome.Issues.AddRange(entry.TranslationIssues);
                    outcomes.Add(outcome);
                    continue;
                }

                outcome.Translation = entry.Translation;
                TextValidationResult validation;
                try
                {
                    validation = RcleTextValidator.Validate(item.SourceText, entry.Translation, langCode);
                }
                catch (Exception ex)
                {
                    outcome.Accepted = false;
                    outcome.Issues.Add("validatorError: " + ShortMessage(ex));
                    outcomes.Add(outcome);
                    continue;
                }

                if (validation == null)
                {
                    outcome.Accepted = false;
                    outcome.Issues.Add("validationFailed");
                }
                else if (!validation.IsValid)
                {
                    outcome.Accepted = false;
                    if (validation.Issues != null && validation.Issues.Count > 0) outcome.Issues.AddRange(validation.Issues);
                    else outcome.Issues.Add("validationFailed");
                }
                else
                {
                    // 校验通过。未译提示只是信息：Accepted 保持 true，提示保留在 Issues 中。
                    outcome.Accepted = true;
                    if (validation.LooksUntranslated) outcome.Issues.Add("looksUntranslated");
                }
                outcomes.Add(outcome);
            }

            // 7) glossaryAdditions：清洗但不做冲突判定（冲突由 glossary engine 记录，不覆盖旧术语）。
            result.Items = outcomes;
            result.GlossaryAdditions = ParseGlossaryAdditions(root, warnings);
            result.Parsed = true;
            result.Error = null;
            return result;
        }

        private static RcleParsedResponse Fail(RcleParsedResponse result, string error)
        {
            result.Parsed = false;
            result.Error = error;
            // 致命结构错误：不产生部分接受的条目。
            result.Items = new List<RcleItemOutcome>();
            result.GlossaryAdditions = new List<GlossaryAddition>();
            return result;
        }

        private static TranslationEntry ReadTranslationEntry(JObject obj, string id)
        {
            var entry = new TranslationEntry { Id = id, Translation = null, Confidence = ReadNullableConfidence(obj["confidence"]), TranslationIssues = new List<string>() };
            JToken translationToken = obj["translation"];
            if (translationToken == null)
            {
                entry.TranslationIssues.Add("missingTranslation");
            }
            else if (translationToken.Type == JTokenType.Null)
            {
                // 显式 null 既是没有译文（missing）也不是字符串（notString），两种提示都保留。
                entry.TranslationIssues.Add("missingTranslation");
                entry.TranslationIssues.Add("translationNotString");
            }
            else if (translationToken.Type != JTokenType.String)
            {
                entry.TranslationIssues.Add("translationNotString");
            }
            else
            {
                entry.Translation = (string)translationToken;
                // 空字符串/空白交给 RcleTextValidator 报告 emptyTranslation。
            }
            return entry;
        }

        private static Dictionary<string, string> ParseUncertainItems(JObject root, HashSet<string> requestIds, List<string> warnings)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            JToken token = root["uncertainItems"];
            if (token == null || token.Type == JTokenType.Null) return map;
            JArray array = token as JArray;
            if (array == null)
            {
                warnings.Add("invalidUncertainItems");
                return map;
            }
            for (int i = 0; i < array.Count; i++)
            {
                JObject obj = array[i] as JObject;
                if (obj == null)
                {
                    warnings.Add("invalidUncertainItem:" + i);
                    continue;
                }
                JToken idToken = obj["id"];
                if (idToken == null || idToken.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)idToken))
                {
                    warnings.Add("invalidUncertainItem:" + i);
                    continue;
                }
                string id = (string)idToken;
                if (!requestIds.Contains(id))
                {
                    warnings.Add("unknownUncertainId:" + id);
                    continue;
                }
                JToken reasonToken = obj["reason"];
                string reason = reasonToken != null && reasonToken.Type == JTokenType.String ? (string)reasonToken : "";
                string existing;
                if (map.TryGetValue(id, out existing))
                {
                    if (reason.Length > 0 && existing.IndexOf(reason, StringComparison.Ordinal) < 0)
                    {
                        map[id] = existing.Length == 0 ? reason : existing + "; " + reason;
                    }
                }
                else
                {
                    map[id] = reason;
                }
            }
            return map;
        }

        private static List<GlossaryAddition> ParseGlossaryAdditions(JObject root, List<string> warnings)
        {
            var additions = new List<GlossaryAddition>();
            JToken token = root["glossaryAdditions"];
            if (token == null || token.Type == JTokenType.Null) return additions;
            JArray array = token as JArray;
            if (array == null)
            {
                warnings.Add("invalidGlossaryAdditions");
                return additions;
            }
            for (int i = 0; i < array.Count; i++)
            {
                JObject obj = array[i] as JObject;
                if (obj == null)
                {
                    warnings.Add("invalidGlossaryAddition:" + i + ":notObject");
                    continue;
                }
                string sourceTerm = ReadTrimmedString(obj["sourceTerm"]);
                string targetTerm = ReadTrimmedString(obj["targetTerm"]);
                if (string.IsNullOrEmpty(sourceTerm))
                {
                    warnings.Add("invalidGlossaryAddition:" + i + ":missingSourceTerm");
                    continue;
                }
                if (string.IsNullOrEmpty(targetTerm))
                {
                    warnings.Add("invalidGlossaryAddition:" + i + ":missingTargetTerm");
                    continue;
                }
                // senseId 允许为空（保留空串，由 glossary engine 处理）；其余文本字段缺失时用空串。
                string senseId = ReadTrimmedString(obj["senseId"]);
                string definition = ReadTrimmedString(obj["definition"]);
                string domain = ReadTrimmedString(obj["domain"]);
                string usageCondition = ReadTrimmedString(obj["usageCondition"]);
                additions.Add(new GlossaryAddition
                {
                    SourceTerm = sourceTerm,
                    TargetTerm = targetTerm,
                    SenseId = senseId ?? "",
                    Definition = definition ?? "",
                    Domain = domain ?? "",
                    UsageCondition = usageCondition ?? "",
                    Examples = ReadStringList(obj["examples"]),
                    SourceEvidence = ReadStringList(obj["sourceEvidence"]),
                    Confidence = ReadClampedConfidence(obj["confidence"], 0.0)
                });
            }
            return additions;
        }

        // ------------------------------------------------------------------
        // JSON 提取与修复
        // ------------------------------------------------------------------

        private static bool TryFindCandidateInContent(string content, out string parsedCandidate, out string fallbackCandidate)
        {
            parsedCandidate = null;
            fallbackCandidate = null;
            int pos = content.IndexOf('{');
            while (pos >= 0)
            {
                string candidate;
                bool complete;
                SliceObject(content, pos, out candidate, out complete);
                if (fallbackCandidate == null) fallbackCandidate = candidate;

                JObject ignored;
                string ignoredError;
                if (TryParseObjectWithRepair(candidate, out ignored, out ignoredError))
                {
                    parsedCandidate = candidate;
                    return true;
                }

                if (!complete)
                {
                    // 从首个 "{" 起的对象在尾部截断且无法确定性恢复：不再向其中的嵌套对象回退，
                    // 否则会把单个 translation 条目误当成根对象。是否重试由 orchestrator 决定。
                    break;
                }
                pos = content.IndexOf('{', pos + 1);
            }
            return false;
        }

        /// <summary>
        /// Slices the object starting at <paramref name="start"/> until its matching "}", honouring
        /// JSON strings and backslash escapes. When the object is cut off, the remainder of the
        /// content is returned with complete=false.
        /// </summary>
        private static void SliceObject(string content, int start, out string candidate, out bool complete)
        {
            int depth = 0;
            bool inString = false;
            bool escape = false;
            for (int i = start; i < content.Length; i++)
            {
                char c = content[i];
                if (inString)
                {
                    if (escape) escape = false;
                    else if (c == '\\') escape = true;
                    else if (c == '"') inString = false;
                    continue;
                }
                if (c == '"')
                {
                    inString = true;
                    continue;
                }
                if (c == '{')
                {
                    depth++;
                }
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        candidate = content.Substring(start, i - start + 1);
                        complete = true;
                        return;
                    }
                }
            }
            candidate = content.Substring(start);
            complete = false;
        }

        internal static bool TryParseObjectWithRepair(string candidate, out JObject obj, out string error)
        {
            obj = null;
            error = null;
            if (string.IsNullOrWhiteSpace(candidate))
            {
                error = "emptyJson";
                return false;
            }

            // 尝试 1：直接解析提取出的对象串。
            JObject parsed;
            string directError;
            if (TryParseObject(candidate, out parsed, out directError))
            {
                obj = parsed;
                return true;
            }
            error = directError;

            // 尝试 2：去尾逗号，并把字符串内的原始换行/制表符转义为 \n/\t 等合法转义。
            string cleaned = CleanJsonText(candidate);
            if (!string.Equals(cleaned, candidate, StringComparison.Ordinal))
            {
                string cleanedError;
                if (TryParseObject(cleaned, out parsed, out cleanedError))
                {
                    obj = parsed;
                    return true;
                }
                error = cleanedError ?? error;
            }

            // 尝试 3：为尾部截断补上字符串引号与缺失闭括号，再做一次清理后解析。
            string closed;
            if (TryCloseTruncatedJson(cleaned, out closed))
            {
                string cleanedClosed = CleanJsonText(closed);
                string closedError;
                if (TryParseObject(cleanedClosed, out parsed, out closedError))
                {
                    obj = parsed;
                    return true;
                }
                error = closedError ?? error;
            }
            return false;
        }

        private static bool TryParseObject(string text, out JObject obj, out string error)
        {
            obj = null;
            error = null;
            if (string.IsNullOrWhiteSpace(text))
            {
                error = "emptyJson";
                return false;
            }
            try
            {
                JToken token = JToken.Parse(text);
                if (token == null || token.Type != JTokenType.Object)
                {
                    error = "topLevelNotObject";
                    return false;
                }
                obj = (JObject)token;
                return true;
            }
            catch (JsonException ex)
            {
                error = ShortMessage(ex);
                return false;
            }
            catch (Exception ex)
            {
                error = ShortMessage(ex);
                return false;
            }
        }

        private static string CleanJsonText(string json)
        {
            return EscapeControlCharsInStrings(RemoveTrailingCommas(json));
        }

        /// <summary>移除字符串外部、后面只有空白并紧跟 "}" 或 "]" 的尾逗号。</summary>
        private static string RemoveTrailingCommas(string json)
        {
            if (string.IsNullOrEmpty(json)) return json;
            var sb = new StringBuilder(json.Length);
            bool inString = false;
            bool escape = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (inString)
                {
                    sb.Append(c);
                    if (escape) escape = false;
                    else if (c == '\\') escape = true;
                    else if (c == '"') inString = false;
                    continue;
                }
                if (c == '"')
                {
                    inString = true;
                    sb.Append(c);
                    continue;
                }
                if (c == ',')
                {
                    int j = i + 1;
                    while (j < json.Length && char.IsWhiteSpace(json[j])) j++;
                    if (j < json.Length && (json[j] == '}' || json[j] == ']'))
                    {
                        // 跳过这个尾逗号；后面的空白照常处理。
                        continue;
                    }
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>把 JSON 字符串内出现的原始控制字符转义（否则属于非法 JSON，例如真实换行）。</summary>
        private static string EscapeControlCharsInStrings(string json)
        {
            if (string.IsNullOrEmpty(json)) return json;
            StringBuilder sb = null;
            bool inString = false;
            bool escape = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (inString)
                {
                    if (escape)
                    {
                        escape = false;
                        if (c < 0x20)
                        {
                            if (sb == null)
                            {
                                sb = new StringBuilder(json.Length + 16);
                                sb.Append(json, 0, i);
                            }
                            AppendEscapedControl(sb, c);
                        }
                        else if (sb != null)
                        {
                            sb.Append(c);
                        }
                        continue;
                    }
                    if (c == '\\')
                    {
                        escape = true;
                        if (sb != null) sb.Append(c);
                        continue;
                    }
                    if (c == '"')
                    {
                        inString = false;
                        if (sb != null) sb.Append(c);
                        continue;
                    }
                    if (c < 0x20)
                    {
                        if (sb == null)
                        {
                            sb = new StringBuilder(json.Length + 16);
                            sb.Append(json, 0, i);
                        }
                        AppendEscapedControl(sb, c);
                        continue;
                    }
                    if (sb != null) sb.Append(c);
                    continue;
                }
                if (c == '"') inString = true;
                if (sb != null) sb.Append(c);
            }
            return sb == null ? json : sb.ToString();
        }

        private static void AppendEscapedControl(StringBuilder sb, char c)
        {
            switch (c)
            {
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                default:
                    sb.Append("\\u").Append(((int)c).ToString("x4"));
                    break;
            }
        }

        /// <summary>
        /// 为结构性截断的 JSON 对象/数组补上缺失的 "}"/"]"（按开启的逆序）。文本已平衡、已损坏，
        /// 或截断发生在字符串字面量内部时返回 false：闭合这种字符串会接受半截译文，因此故意判失败
        /// （Parsed=false，由调用方重试）。补全结果仍可能非法（例如键不完整），由调用方解析验证。
        /// </summary>
        private static bool TryCloseTruncatedJson(string json, out string closed)
        {
            closed = null;
            if (string.IsNullOrEmpty(json)) return false;
            var stack = new Stack<char>();
            bool inString = false;
            bool escape = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (inString)
                {
                    if (escape) escape = false;
                    else if (c == '\\') escape = true;
                    else if (c == '"') inString = false;
                    continue;
                }
                if (c == '"')
                {
                    inString = true;
                    continue;
                }
                if (c == '{') stack.Push('}');
                else if (c == '[') stack.Push(']');
                else if (c == '}' || c == ']')
                {
                    if (stack.Count == 0 || stack.Peek() != c) return false;
                    stack.Pop();
                }
            }
            // 字符串内部被截断：不补引号（避免接受半截译文）；结构已平衡：无需修复。
            if (inString || stack.Count == 0) return false;

            var sb = new StringBuilder(json);
            while (stack.Count > 0) sb.Append(stack.Pop());
            closed = sb.ToString();
            return true;
        }

        private static string StripLeadingBomAndWhitespace(string raw)
        {
            if (raw == null) return null;
            int i = 0;
            while (i < raw.Length && (char.IsWhiteSpace(raw[i]) || raw[i] == '\uFEFF')) i++;
            if (i >= raw.Length) return "";
            return raw.Substring(i);
        }

        // ------------------------------------------------------------------
        // 标量读取辅助
        // ------------------------------------------------------------------

        private static double? ReadNullableConfidence(JToken token)
        {
            if (token == null) return null;
            if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float) return null;
            try
            {
                double value = token.Value<double>();
                if (double.IsNaN(value)) return null;
                if (value < 0.0) return 0.0;
                if (value > 1.0) return 1.0;
                return value;
            }
            catch
            {
                return null;
            }
        }

        private static double ReadClampedConfidence(JToken token, double fallback)
        {
            double? value = ReadNullableConfidence(token);
            return value.HasValue ? value.Value : fallback;
        }

        private static string ReadTrimmedString(JToken token)
        {
            if (token == null || token.Type != JTokenType.String) return null;
            return ((string)token).Trim();
        }

        private static List<string> ReadStringList(JToken token)
        {
            var list = new List<string>();
            JArray array = token as JArray;
            if (array == null) return list;
            for (int i = 0; i < array.Count; i++)
            {
                JToken element = array[i];
                if (element == null || element.Type != JTokenType.String) continue;
                string value = ((string)element).Trim();
                if (value.Length == 0) continue;
                list.Add(value);
            }
            return list;
        }

        private static string ShortMessage(Exception ex)
        {
            if (ex == null) return "unknown";
            string message = (ex.Message ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (message.Length > 240) message = message.Substring(0, 240) + "...";
            return message.Length == 0 ? ex.GetType().Name : message;
        }

        private sealed class TranslationEntry
        {
            public string Id;
            public string Translation;
            public double? Confidence;
            public List<string> TranslationIssues;
        }
    }
}
