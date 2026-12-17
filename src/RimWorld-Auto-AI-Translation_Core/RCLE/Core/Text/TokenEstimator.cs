using System;
using System.Text;
using Rcle.Core.Util;

namespace Rcle.Core.Text
{
    /// <summary>
    /// Lightweight, deterministic token estimate used for token-aware batching.
    /// It intentionally over-estimates mixed CJK/Latin JSON content. Providers may override
    /// the estimate with actual usage reported by the API.
    /// </summary>
    public static class TokenEstimator
    {
        public static int EstimateTokens(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            double tokens = 0;
            int asciiRun = 0;
            foreach (char c in text)
            {
                if (c < 128)
                {
                    if (char.IsWhiteSpace(c))
                    {
                        if (asciiRun > 0) { tokens += Math.Ceiling(asciiRun / 4.0); asciiRun = 0; }
                        tokens += 0.25;
                    }
                    else
                    {
                        asciiRun++;
                    }
                }
                else
                {
                    if (asciiRun > 0) { tokens += Math.Ceiling(asciiRun / 4.0); asciiRun = 0; }
                    // CJK characters typically cost about one token each; other scripts about 0.7.
                    tokens += (c >= 0x2E80 && c <= 0x9FFF) || (c >= 0xF900 && c <= 0xFAFF) ? 1.15 : 0.7;
                }
            }
            if (asciiRun > 0) tokens += Math.Ceiling(asciiRun / 4.0);
            return (int)Math.Ceiling(tokens);
        }

        public static int EstimateJsonTokens(object value)
        {
            return EstimateTokens(RcleJson.Serialize(value));
        }

        public static int EstimateUtf8BytesAsTokens(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            return (int)Math.Ceiling(Encoding.UTF8.GetByteCount(text) / 3.0);
        }
    }
}
