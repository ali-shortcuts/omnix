using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

namespace OMNIX.Core.Ui
{
    public enum UpdateCheckStatus
    {
        Failed,
        UpToDate,
        UpdateAvailable
    }

    public sealed class UpdateCheckResult
    {
        public UpdateCheckStatus Status;
        // Exactly two numbers ("0.3"), never the raw tag.
        public string LatestVersion = "";
        public string ReleaseUrl = "";
    }

    /// <summary>
    /// Pure parsing for the About page's check-for-updates:
    /// the fixed GitHub latest-release JSON in, a two-number
    /// verdict out. No network here (the caller fetches the
    /// one fixed API URL), no download/install ever -- an
    /// available update only opens the releases page.
    /// Draft/prerelease payloads, malformed tags and
    /// oversized bodies fail closed; a release URL pointing
    /// anywhere but this repo's GitHub releases falls back
    /// to the fixed releases page, never to a network-
    /// supplied origin.
    /// </summary>
    public static class UpdateCheck
    {
        public const string LatestReleaseApiUrl =
            "https://api.github.com/repos/ali-shortcuts/omnix/releases/latest";
        public const string ReleasesUrl =
            "https://github.com/ali-shortcuts/omnix/releases";

        private const int MaxJsonChars = 262144;

        public static UpdateCheckResult ParseRelease(
            string json, string currentVersion)
        {
            var failed = new UpdateCheckResult
            {
                Status = UpdateCheckStatus.Failed
            };
            if (string.IsNullOrWhiteSpace(json) ||
                json.Length > MaxJsonChars ||
                !IsStrictJson(json))
                return failed;
            JObject root;
            try
            {
                // Duplicate keys last-won in JObject.Parse:
                // {"draft":true,"draft":false,...} offered a
                // draft as a published update, and a doubled
                // tag_name hid the first tag from every
                // other parser. Fail closed on duplicates,
                // and on trailing content after the object.
                using (var reader = new JsonTextReader(
                    new StringReader(json)))
                {
                    // No reinterpretation: date-looking
                    // strings stay strings, and a number
                    // past double range (1e999) fails
                    // closed instead of overflowing to
                    // Infinity and still offering the
                    // release. Depth is capped explicitly
                    // so nesting cannot crash the click.
                    reader.DateParseHandling =
                        DateParseHandling.None;
                    reader.FloatParseHandling =
                        FloatParseHandling.Decimal;
                    reader.MaxDepth = 64;
                    root = JObject.Load(reader, new JsonLoadSettings
                    {
                        DuplicatePropertyNameHandling =
                            DuplicatePropertyNameHandling.Error,
                        CommentHandling = CommentHandling.Ignore
                    });
                    if (reader.Read()) return failed;
                }
            }
            catch { return failed; }
            // A case-variant key ("Draft":true beside
            // "draft":false) was ignored by the exact-name
            // lookups below and offered a draft: GitHub
            // emits exact lowercase names, anything else
            // is not the payload this parser trusts.
            foreach (var property in root.Properties())
            {
                string name = property.Name;
                if ((string.Equals(name, "draft",
                         StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(name, "prerelease",
                         StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(name, "tag_name",
                         StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(name, "html_url",
                         StringComparison.OrdinalIgnoreCase)) &&
                    name != "draft" && name != "prerelease" &&
                    name != "tag_name" && name != "html_url")
                    return failed;
            }
            // draft/prerelease must be JSON false when
            // present: a string "true" (or 1) slipped past
            // the boolean check and offered a draft as a
            // published update.
            if (!IsFalseOrAbsent(root["draft"]) ||
                !IsFalseOrAbsent(root["prerelease"]))
                return failed;
            // A non-string tag_name/html_url threw
            // ArgumentException out of the cast and
            // crashed the About click: malformed network
            // JSON fails closed instead.
            string tag = StringValue(root["tag_name"]);
            string latest = TwoNumberVersion(tag);
            if (latest == null) return failed;
            string current = TwoNumberVersion(currentVersion);
            if (current == null) return failed;
            // Compare the full numeric tag (0.2.1 is newer
            // than 0.2) but display exactly two numbers.
            string compareTag = tag.Trim();
            if (compareTag.StartsWith("v",
                    StringComparison.OrdinalIgnoreCase))
                compareTag = compareTag.Substring(1);
            bool newer = KnowledgePack.CompareVersions(
                compareTag, currentVersion.Trim()
                    .TrimStart('v', 'V')) > 0;
            return new UpdateCheckResult
            {
                Status = newer
                    ? UpdateCheckStatus.UpdateAvailable
                    : UpdateCheckStatus.UpToDate,
                LatestVersion = latest,
                ReleaseUrl = SafeReleaseUrl(
                    StringValue(root["html_url"]))
            };
        }

        // Newtonsoft's reader is lenient JSON: single
        // quotes, comments, trailing commas and unquoted
        // keys all parsed, so a non-JSON body could offer
        // a release every strict parser rejects (the
        // smuggle class duplicate keys were closed for).
        // GitHub emits strict JSON; scan outside strings
        // and fail closed on anything lenient-only.
        private static bool IsStrictJson(string json)
        {
            bool inString = false;
            char prev = '\0';
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (inString)
                {
                    if (c == '\\')
                    {
                        // Only the strict JSON escapes:
                        // \\' (and \\/x-style leniency)
                        // parsed in Newtonsoft and offered
                        // a release strict parsers reject;
                        // \\u needs exactly 4 hex digits.
                        if (i + 1 >= json.Length) return false;
                        char esc = json[i + 1];
                        if (esc == 'u')
                        {
                            if (i + 5 >= json.Length)
                                return false;
                            for (int k = i + 2; k <= i + 5; k++)
                            {
                                char h = json[k];
                                if (!((h >= '0' && h <= '9') ||
                                      (h >= 'a' && h <= 'f') ||
                                      (h >= 'A' && h <= 'F')))
                                    return false;
                            }
                            i += 5;
                        }
                        else if (esc == '"' || esc == '\\' ||
                                 esc == '/' || esc == 'b' ||
                                 esc == 'f' || esc == 'n' ||
                                 esc == 'r' || esc == 't')
                            i++;
                        else return false;
                        continue;
                    }
                    if (c == '"') { inString = false; prev = '"'; }
                    else if (c < ' ') return false;
                    continue;
                }
                if (c == ' ' || c == '\t' || c == '\r' ||
                    c == '\n')
                    continue;
                if (c == '"') { inString = true; continue; }
                if (c == '\'' || c == '/' || c == '\uFEFF' ||
                    c < ' ')
                    return false;
                if ((c == '}' || c == ']') && prev == ',')
                    return false;
                if (char.IsLetter(c))
                {
                    // Exponent of a number (1e5) is the one
                    // letter strict JSON allows bare.
                    if ((c == 'e' || c == 'E') &&
                        prev >= '0' && prev <= '9')
                    {
                        prev = c;
                        continue;
                    }
                    int start = i;
                    while (i + 1 < json.Length &&
                           char.IsLetter(json[i + 1]))
                        i++;
                    string word = json.Substring(
                        start, i - start + 1);
                    if (word != "true" && word != "false" &&
                        word != "null")
                        return false;
                    prev = 'x';
                    continue;
                }
                if (c == '+' && prev != 'e' && prev != 'E')
                    return false;
                if (c == '.' && (prev < '0' || prev > '9'))
                    return false;
                if ((c == '-' || (c >= '0' && c <= '9')) &&
                    (prev == '\0' || prev == ':' ||
                     prev == ',' || prev == '[' ||
                     prev == '{'))
                {
                    // Strict number grammar at the one
                    // place a number may start: Newtonsoft
                    // accepted 01 / -01 / 1. and offered
                    // a release strict parsers reject.
                    int j = i;
                    if (json[j] == '-') j++;
                    if (j >= json.Length) return false;
                    if (json[j] == '0') j++;
                    else if (json[j] >= '1' && json[j] <= '9')
                        while (j < json.Length &&
                               json[j] >= '0' && json[j] <= '9')
                            j++;
                    else return false;
                    if (j < json.Length && json[j] == '.')
                    {
                        j++;
                        if (j >= json.Length ||
                            json[j] < '0' || json[j] > '9')
                            return false;
                        while (j < json.Length &&
                               json[j] >= '0' && json[j] <= '9')
                            j++;
                    }
                    if (j < json.Length &&
                        (json[j] == 'e' || json[j] == 'E'))
                    {
                        j++;
                        if (j < json.Length &&
                            (json[j] == '+' || json[j] == '-'))
                            j++;
                        if (j >= json.Length ||
                            json[j] < '0' || json[j] > '9')
                            return false;
                        while (j < json.Length &&
                               json[j] >= '0' && json[j] <= '9')
                            j++;
                    }
                    // The token must end at a delimiter:
                    // 01 / 1..2 / 0x10 otherwise resume
                    // scanning mid-number and pass.
                    if (j < json.Length &&
                        json[j] != ',' && json[j] != '}' &&
                        json[j] != ']' && json[j] != ' ' &&
                        json[j] != '\t' && json[j] != '\r' &&
                        json[j] != '\n')
                        return false;
                    i = j - 1;
                    prev = '0';
                    continue;
                }
                prev = c;
            }
            return !inString;
        }

        private static bool IsFalseOrAbsent(JToken token)
        {
            return token == null ||
                (token.Type == JTokenType.Boolean &&
                 !(bool)token);
        }

        private static string StringValue(JToken token)
        {
            return token != null &&
                token.Type == JTokenType.String
                ? (string)token : null;
        }

        // "v0.3" / "0.10" / "v0.2.1" -> "0.3" / "0.10" /
        // "0.2"; anything else (words, suffixes, empty
        // parts, huge parts) is not a release version.
        private static string TwoNumberVersion(string version)
        {
            if (string.IsNullOrWhiteSpace(version)) return null;
            string t = version.Trim();
            if (t.StartsWith("v",
                    StringComparison.OrdinalIgnoreCase))
                t = t.Substring(1);
            string[] parts = t.Split('.');
            if (parts.Length < 2 || parts.Length > 4) return null;
            foreach (string part in parts)
            {
                if (part.Length == 0 || part.Length > 6)
                    return null;
                foreach (char c in part)
                    if (c < '0' || c > '9') return null;
            }
            return int.Parse(parts[0]) + "." +
                int.Parse(parts[1]);
        }

        private static string SafeReleaseUrl(string url)
        {
            Uri uri;
            if (!string.IsNullOrWhiteSpace(url) &&
                Uri.TryCreate(url.Trim(), UriKind.Absolute,
                    out uri) &&
                string.Equals(uri.Scheme, Uri.UriSchemeHttps,
                    StringComparison.OrdinalIgnoreCase) &&
                string.Equals(uri.Host, "github.com",
                    StringComparison.OrdinalIgnoreCase) &&
                // Default port only, and the releases path
                // itself or below it: github.com:8443 and
                // .../releasesXYZ are not the release page.
                uri.IsDefaultPort &&
                (string.Equals(uri.AbsolutePath,
                     "/ali-shortcuts/omnix/releases",
                     StringComparison.OrdinalIgnoreCase) ||
                 uri.AbsolutePath.StartsWith(
                     "/ali-shortcuts/omnix/releases/",
                     StringComparison.OrdinalIgnoreCase)) &&
                uri.UserInfo.Length == 0)
                return uri.ToString();
            return ReleasesUrl;
        }
    }
}
