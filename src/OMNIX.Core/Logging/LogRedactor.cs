using System;
using System.Text.RegularExpressions;

namespace OMNIX.Core.Logging
{
    /// <summary>
    /// Pure redaction + rotation policy for local logs. Every log line passes
    /// through Redact before it touches disk: API keys, bearer tokens,
    /// passwords, user-profile paths and long opaque tokens never persist.
    /// </summary>
    public static class LogRedactor
    {
        public const long MaxLogBytes = 5L * 1024 * 1024;
        public const int KeepBackups = 3;

        private static readonly Regex[] Patterns =
        {
            // Authorization: Bearer xxx / Bearer xxx
            new Regex(@"(?i)(authorization\s*[:=]\s*)?(bearer\s+)[A-Za-z0-9\-_\.]{8,}", RegexOptions.Compiled),
            // sk-..., sk-proj-..., gsk_..., xai-..., AIza... and similar key shapes
            new Regex(@"\b(sk|gsk|xai|hf|nvapi|AIza)[-_]?[A-Za-z0-9\-_]{10,}\b", RegexOptions.Compiled),
            // key=value / "api_key": "value" / password / secret / token assignments
            new Regex(@"(?i)\b(api[_-]?key|access[_-]?token|refresh[_-]?token|password|passwd|secret|token)\b(\s*""?\s*[:=]\s*""?)[^\s"",}]{4,}", RegexOptions.Compiled),
            // x-api-key / x-goog-api-key headers
            new Regex(@"(?i)(x-(api|goog-api)-key\s*[:=]\s*)[^\s"",}]{4,}", RegexOptions.Compiled),
            // Windows user profile paths: C:\Users\<name>\ -> C:\Users\<user>\
            new Regex(@"(?i)([A-Z]:\\Users\\)[^\\/\s""]+", RegexOptions.Compiled),
            // URL query strings (may carry keys): keep scheme+host+path only
            new Regex(@"(https?://[^\s""'?]+)\?[^\s""']+", RegexOptions.Compiled),
            // Long opaque tokens (40+ chars of base64/hex-ish) not part of words
            new Regex(@"\b[A-Za-z0-9+/=_-]{40,}\b", RegexOptions.Compiled),
        };

        private static readonly string[] Replacements =
        {
            "$1$2<redacted>",
            "<redacted-key>",
            "$1$2<redacted>",
            "$1<redacted>",
            "$1<user>",
            "$1?<redacted>",
            "<redacted-token>",
        };

        public static string Redact(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            string result = text;
            for (int i = 0; i < Patterns.Length; i++)
                result = Patterns[i].Replace(result, Replacements[i]);
            return result;
        }

        /// <summary>One structured, redacted error line (JSON) for errors.jsonl.</summary>
        public static string StructuredError(string host, string officeVersion, string operation,
            string errorType, int hresult, string message, string stack)
        {
            var obj = new Newtonsoft.Json.Linq.JObject
            {
                ["tsUtc"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                ["host"] = Clean(host, 32),
                ["officeVersion"] = Clean(officeVersion, 32),
                ["operation"] = Clean(operation, 80),
                ["errorType"] = Clean(errorType, 120),
                ["hresult"] = hresult,
                ["message"] = Truncate(Redact(message), 500),
                ["stack"] = Truncate(Redact(stack), 3000)
            };
            return obj.ToString(Newtonsoft.Json.Formatting.None);
        }

        private static string Clean(string value, int max)
        {
            return Truncate(Redact((value ?? "").Trim()), max);
        }

        private static string Truncate(string value, int max)
        {
            if (value == null) return "";
            return value.Length <= max ? value : value.Substring(0, max) + "…";
        }

        /// <summary>Rotation decision: rotate when the file exceeds the cap.</summary>
        public static bool ShouldRotate(long sizeBytes)
        {
            return sizeBytes > MaxLogBytes;
        }

        /// <summary>Backup file name for generation n (1 = newest backup).</summary>
        public static string BackupName(string path, int generation)
        {
            return path + "." + generation;
        }
    }
}
