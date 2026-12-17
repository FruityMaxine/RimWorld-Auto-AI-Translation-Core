// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.
// Maps the existing ApiKeyConfig / settings onto the RCLE structured transport configuration.
using System;
using Rcle.Core.Models;
using Rcle.Core.Pipeline;

namespace AutoTranslator_Core.Rcle.Integration
{
    public static class RcleApiConfigBridge
    {
        public static ApiKeyConfig GetFirstReadyConfig()
        {
            var settings = AutoTranslatorMod.Settings;
            if (settings == null || settings.ApiConfigs == null) return null;
            foreach (var cfg in settings.ApiConfigs)
            {
                if (AutoTranslatorAPI.IsConfigReady(cfg)) return cfg;
            }
            return null;
        }

        public static string ResolveBaseUrl(ApiKeyConfig cfg)
        {
            if (cfg == null) return "";
            string custom = AutoTranslatorAPI.CleanInput(cfg.CustomBaseUrl);
            if (!string.IsNullOrEmpty(custom))
            {
                if (!custom.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !custom.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    custom = "http://" + custom;
                Uri uri;
                if (Uri.TryCreate(custom, UriKind.Absolute, out uri))
                {
                    string clean = uri.AbsoluteUri.TrimEnd('/');
                    if (clean.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
                        clean = clean.Substring(0, clean.Length - 17);
                    else if (clean.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
                        clean = clean.Substring(0, clean.Length - 7);
                    return clean;
                }
                return custom.TrimEnd('/');
            }
            AutoTranslatorAPI.ProviderDef def;
            if (AutoTranslatorAPI.ProviderRegistry.TryGetValue(cfg.Provider, out def)) return def.BaseUrl.TrimEnd('/');
            return "https://api.openai.com/v1";
        }

        /// <summary>
        /// DeepL has no system prompt / context channel, so the RCLE structured pipeline does not
        /// use it. The legacy list-based path (and its own prompt) remains available when the user
        /// selects DeepL or an unsupported target language.
        /// </summary>
        public static bool TryBuildTransportConfig(ApiKeyConfig cfg, out RcleTransportConfig transport, out string error)
        {
            transport = null;
            error = null;
            if (cfg == null) { error = "NoReadyApiConfig"; return false; }
            if (cfg.Provider == TranslatorProvider.DeepL)
            {
                error = "DeepLDoesNotSupportStructuredContext";
                return false;
            }
            string baseUrl = ResolveBaseUrl(cfg);
            string model = AutoTranslatorAPI.CleanInput(cfg.SelectedModel);
            if (string.IsNullOrEmpty(baseUrl) || string.IsNullOrEmpty(model))
            {
                error = "IncompleteApiConfig";
                return false;
            }
            RcleProviderKind kind;
            if (cfg.Provider == TranslatorProvider.Google) kind = RcleProviderKind.GoogleGemini;
            else if (cfg.Provider == TranslatorProvider.DeepSeek) kind = RcleProviderKind.DeepSeek;
            else kind = RcleProviderKind.OpenAiCompatible;
            var settings = AutoTranslatorMod.Settings;
            int timeout = settings != null && settings.TimeoutSeconds > 0 ? settings.TimeoutSeconds : 120;
            try
            {
                var rp = AutoTranslatorAPI.GetRuntimeProfile(cfg.Provider, model);
                if (rp.TimeoutFloorSeconds > timeout) timeout = rp.TimeoutFloorSeconds;
            }
            catch { }
            if (timeout < 20) timeout = 20;
            if (timeout > 600) timeout = 600;

            transport = new RcleTransportConfig
            {
                ProviderKind = kind,
                BaseUrl = baseUrl,
                ApiKey = AutoTranslatorAPI.CleanInput(cfg.Key),
                Model = model,
                MaxOutputTokens = ResolveMaxOutputTokens(cfg),
                TimeoutSeconds = timeout,
                // Current DeepSeek models support JSON Output; the RCLE system prompt instructs JSON
                // and includes the schema, as DeepSeek docs require for response_format json_object.
                RequestJsonObject = cfg.Provider == TranslatorProvider.DeepSeek
            };
            return true;
        }

        public static int ResolveMaxOutputTokens(ApiKeyConfig cfg)
        {
            var settings = AutoTranslatorMod.Settings;
            if (settings != null && settings.RcleMaxOutputTokensOverride > 0) return Math.Min(settings.RcleMaxOutputTokensOverride, 60000);
            return 8192;
        }

        private static bool ModelContains(string model, string part)
        {
            return !string.IsNullOrEmpty(model) && model.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Conservative context-window heuristic (users can override it in RCLE settings). It only
        /// affects batch sizing; every request is still validated and shrunk/re-planned as needed.
        /// </summary>
        public static ModelBudget ResolveBudget(ApiKeyConfig cfg)
        {
            string model = cfg != null ? AutoTranslatorAPI.CleanInput(cfg.SelectedModel) : "";
            int context = 128000;
            if (ModelContains(model, "gemini")) context = 1000000;
            // DeepSeek API docs (2026-12): deepseek-flash (V4.1-Flash-1214) and deepseek-v4-pro
            // both have a 1M-token context window; legacy names are mapped by DeepSeek.
            else if (ModelContains(model, "deepseek")) context = 1000000;
            else if (ModelContains(model, "gpt-3.5")) context = 16384;
            else if (ModelContains(model, "gpt-4o") || ModelContains(model, "gpt-4.1") || ModelContains(model, "gpt-5") || ModelContains(model, "o1") || ModelContains(model, "o3") || ModelContains(model, "o4") || ModelContains(model, "grok")) context = 128000;
            else if (ModelContains(model, "claude")) context = 200000;
            else if (ModelContains(model, "qwen") || ModelContains(model, "glm") || ModelContains(model, "kimi") || ModelContains(model, "moonshot")) context = 64000;

            var settings = AutoTranslatorMod.Settings;
            if (settings != null && settings.RcleContextWindowOverride > 0) context = settings.RcleContextWindowOverride;
            int maxOut = ResolveMaxOutputTokens(cfg);
            if (maxOut > context / 2) maxOut = Math.Max(1024, context / 2);
            return new ModelBudget
            {
                ContextWindow = Math.Max(2048, context),
                MaxOutputTokens = maxOut,
                SafetyMarginTokens = 1500,
                MaxItemsPerBatch = 0
            };
        }
    }
}
