using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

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
            // Quoted secret assignments first, so a password containing
            // spaces is redacted whole, not just its first word. The
            // suffix group covers secret_key=, token_value=, session_id=
            // and aws_secret_access_key= shapes a bare \b missed.
            // Prefix/suffix segments are length+count bounded: unbounded,
            // a long hyphenated token with no keyword (a-a-a-...) retries
            // the prefix group at every '-' boundary and backtracks it
            // segment by segment -- quadratic, minutes at 51,200 chars,
            // on the log/diagnostic path. A longer real prefix still
            // redacts: the keyword itself starts a fresh match after '_'.
            // Same bound class as TextDirection.UrlOrEmail.
            new Regex(@"(?i)(?<![A-Za-z0-9])((?:[A-Za-z0-9]{1,32}[_-]){0,8}(?:api[_-]?key|access[_-]?token|refresh[_-]?token|auth[_-]?token|session[_-]?token|session[_-]?id|private[_-]?key|secret[_-]?key|access[_-]?key|password|passwd|secret|token)(?:[_-][A-Za-z0-9]{1,32}){0,8})\b(\s*""?\s*[:=]\s*"")[^""]*("")", RegexOptions.Compiled),
            new Regex(@"(?i)(?<![A-Za-z0-9])((?:[A-Za-z0-9]{1,32}[_-]){0,8}(?:api[_-]?key|access[_-]?token|refresh[_-]?token|auth[_-]?token|session[_-]?token|session[_-]?id|private[_-]?key|secret[_-]?key|access[_-]?key|password|passwd|secret|token)(?:[_-][A-Za-z0-9]{1,32}){0,8})\b(\s*'?\s*[:=]\s*')[^']*(')", RegexOptions.Compiled),
            // Authorization: Bearer <redacted> / Bearer <redacted> (base64 chars incl. +/=)
            new Regex(@"(?i)(authorization\s*[:=]\s*)?(bearer\s+)[A-Za-z0-9\-_\.\+/=~]{8,}", RegexOptions.Compiled),
            // JWTs (three base64url segments) and well-known key shapes:
            // sk-..., gsk_..., xai-..., AIza..., AKIA..., ghp_..., xoxb-...
            new Regex(@"\beyJ[A-Za-z0-9\-_]+\.[A-Za-z0-9\-_]+\.[A-Za-z0-9\-_]+\b", RegexOptions.Compiled),
            new Regex(@"\b(AKIA|ASIA)[A-Z0-9]{16}\b", RegexOptions.Compiled),
            new Regex(@"\b(ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{20,}\b", RegexOptions.Compiled),
            new Regex(@"\bgithub_pat_[A-Za-z0-9_]{20,}\b", RegexOptions.Compiled),
            new Regex(@"\bxox[baprs]-[A-Za-z0-9\-]{10,}\b", RegexOptions.Compiled),
            // Separator required for sk/gsk/xai/hf/nvapi/csk: the old
            // optional-separator form matched "skill_loaded_waiting_
            // build" (sk+ill_...) and redacted real monitor statuses
            // and chat words. AIza keys have no separator.
            new Regex(@"\b(sk|gsk|xai|hf|nvapi|csk|pplx|r8)[-_][A-Za-z0-9\-_]{10,}\b", RegexOptions.Compiled),
            // Fireworks fw_..., Voyage pa-... bare key shapes.
            new Regex(@"\b(fw|pa)[-_][A-Za-z0-9\-_]{16,}\b", RegexOptions.Compiled),
            new Regex(@"\bAIza[A-Za-z0-9\-_]{10,}\b", RegexOptions.Compiled),
            // key=value / "api_key": "value" / password / secret / token assignments
            new Regex(@"(?i)(?<![A-Za-z0-9])((?:[A-Za-z0-9]{1,32}[_-]){0,8}(?:api[_-]?key|access[_-]?token|refresh[_-]?token|auth[_-]?token|session[_-]?token|session[_-]?id|private[_-]?key|secret[_-]?key|access[_-]?key|password|passwd|secret|token)(?:[_-][A-Za-z0-9]{1,32}){0,8})\b(\s*""?\s*[:=]\s*""?)[^\s"",}]{4,}", RegexOptions.Compiled),
            // x-api-key / x-goog-api-key headers
            new Regex(@"(?i)(x-(api|goog-api)-key\s*[:=]\s*)[^\s"",}]{4,}", RegexOptions.Compiled),
            // Cookie / Set-Cookie headers (session credentials)
            // Stop before a JSON '",' / '"}' boundary: eating to end of
            // line destroyed every field after a cookie in one-line
            // JSON evidence. A real Cookie header still redacts whole.
            new Regex(@"(?i)((?:set-)?cookie""?\s*[:=]\s*""?)(?:(?!"",|""\})[^\r\n])+", RegexOptions.Compiled),
            // Google AI Studio keys: legacy AIza... and current AQ.... form
            new Regex(@"\bAQ\.[A-Za-z0-9\-_]{10,}", RegexOptions.Compiled),
            // Authorization with any scheme (ApiKey/Basic/Token ...), not only Bearer
            new Regex(@"(?i)(authorization\s*[:=]\s*)(?!<redacted>)[^\s"",}]+(\s+[^\s"",}]+)?", RegexOptions.Compiled),
            // URL userinfo: https://user:password@host -> https://<redacted>@host
            new Regex(@"(https?://)[^\s""'/@]{1,512}@", RegexOptions.Compiled),
            // bare "key": "value" / key=value assignments
            new Regex(@"(?i)(?<![A-Za-z0-9_])key(\s*""?\s*[:=]\s*""?)[^\s"",}]{8,}", RegexOptions.Compiled),
            // User profile paths on any drive, either slash direction:
            // C:\Users\<name>\ and C:/Users/<name>/ -> ...\<user>\
            new Regex(@"(?i)([A-Z]:[\\/]Users[\\/])[^\\/\s""]+", RegexOptions.Compiled),
            // UNC shares and POSIX home dirs carry account/server names.
            new Regex(@"\\\\[^\\/\s""]+\\[^\\/\s""]+", RegexOptions.Compiled),
            new Regex(@"(?i)(/(home|Users)/)[^/\s""]+", RegexOptions.Compiled),
            // URL query strings (may carry keys): keep scheme+host+path only.
            // Path part bounded (2048): unbounded, repeated https://a
            // segments with no '?'/'#' rescan to end-of-text per attempt
            // (quadratic); export redaction strips whole URLs regardless.
            new Regex(@"((?:https?|wss?)://[^\s""'?]{1,2048})\?[^\s""']+", RegexOptions.Compiled),
            // URL fragments carry OAuth-style tokens (#access_token=...):
            // same treatment as query strings in local logs.
            new Regex(@"((?:https?|wss?)://[^\s""'#]{1,2048})#[^\s""']+", RegexOptions.Compiled),
            // Email addresses (provider errors often echo the account email);
            // RFC-bounded parts: unbounded, a dotted token with no '@'
            // (a.a.a...) backtracks quadratically from every \b.
            new Regex(@"\b[A-Za-z0-9._%+\-]{1,64}@[A-Za-z0-9.\-]{1,255}\.[A-Za-z]{2,63}\b", RegexOptions.Compiled),
            // Compound secret names the \b-anchored patterns above miss:
            // client_secret, clientSecret, authToken, privateKey, pwd=,
            // connection-string segments (User Id=..;Password=.. is
            // covered, Pwd=.. was not).
            new Regex(@"(?i)\b(client[_-]?secret|auth[_-]?token|private[_-]?key|session[_-]?key|signing[_-]?key|encryption[_-]?key|pwd)\b(\s*""?\s*[:=]\s*""?)[^\s"",;}]{4,}", RegexOptions.Compiled),
            new Regex(@"(?i)\b(clientSecret|authToken|privateKey|sessionKey|signingKey|encryptionKey|secretKey|accessKey|sessionId|csrfToken)(\s*""?\s*[:=]\s*""?)[^\s"",;}]{4,}", RegexOptions.Compiled),
            // PEM private-key blocks: header through footer, whole block.
            // Body bounded (8k >> RSA-4096 PEM ~3.2k): repeated BEGIN
            // headers with no END otherwise rescan quadratically.
            new Regex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]{0,8192}?-----END [A-Z ]*PRIVATE KEY-----", RegexOptions.Compiled),
            // Dotted id.secret keys (Z.ai shape: 32 hex + "." + secret):
            // each half alone is under the opaque-token floor below.
            new Regex(@"\b[0-9a-fA-F]{32}\.[A-Za-z0-9\-_]{8,}\b", RegexOptions.Compiled),
            // Keyword + space + value (no ':'/'='): "api key AbCd...",
            // "password is hunter2...", "Authorization AbCd...",
            // "x-api-key AbCd..." -- bare keys in prose/chat. Value must carry a
            // digit (or be 20+ mixed-case) so prose like "token generation"
            // or "secret question" is not mangled in chat/monitor text.
            new Regex(@"(?i)\b(api[_\- ]?key|access[_\- ]?token|auth[_\- ]?token|secret|password|passwd|token|x-api-key|x-goog-api-key|authorization)(\s+(?:is\s+)?)(?:(?=[A-Za-z0-9\-_\./+=]*\d)[A-Za-z0-9\-_\./+=]{8,}|(?=[A-Za-z0-9\-_\./+=]*[a-z])(?=[A-Za-z0-9\-_\./+=]*[A-Z])[A-Za-z0-9\-_\./+=]{20,})", RegexOptions.Compiled),
            // Persian/Dari phrasing: "کلید من AbCd... است" / "رمز AbCd..."
            new Regex(@"(کلید|رمز|پسورد)(\s+(?:من\s+)?)(?:(?=[A-Za-z0-9\-_\./+=]*\d)[A-Za-z0-9\-_\./+=]{8,}|(?=[A-Za-z0-9\-_\./+=]*[a-z])(?=[A-Za-z0-9\-_\./+=]*[A-Z])[A-Za-z0-9\-_\./+=]{20,})", RegexOptions.Compiled),
            // Long opaque tokens (40+ chars of base64/hex-ish) not part of words
            new Regex(@"\b[A-Za-z0-9+/=_-]{40,}\b", RegexOptions.Compiled),
        };

        private static readonly string[] Replacements =
        {
            "$1$2<redacted>$3",
            "$1$2<redacted>$3",
            "$1$2<redacted>",
            "<redacted-jwt>",
            "<redacted-key>",
            "<redacted-key>",
            "<redacted-key>",
            "<redacted-key>",
            "<redacted-key>",
            "<redacted-key>",
            "<redacted-key>",
            "$1$2<redacted>",
            "$1<redacted>",
            "$1<redacted>",
            "<redacted-key>",
            "$1<redacted>",
            "$1<redacted>@",
            "key$1<redacted>",
            "$1<user>",
            "\\\\<redacted>",
            "$1<user>",
            "$1?<redacted>",
            "$1#<redacted>",
            "<redacted-email>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "<redacted-private-key>",
            "<redacted-key>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "<redacted-token>",
        };

        // Known secrets: pattern redaction alone cannot catch a bare
        // unprefixed key (32-char Mistral-style, UUID-style, custom token)
        // pasted into chat, which full-chat monitor recording would export
        // in clear. SettingsManager registers every stored provider key
        // here; exact occurrences (and URL-encoded forms) are removed
        // before the pattern passes, at every sink that redacts.
        private static readonly object KnownGate = new object();
        private static readonly System.Collections.Generic.HashSet<string>
            KnownSecrets = new System.Collections.Generic.HashSet<string>(
                StringComparer.Ordinal);
        // Registration order for bounded eviction. The old cap simply
        // stopped registering at 512 entries: after enough key rotations
        // in one long Office session the CURRENT key was never
        // registered and a bare paste of it reached logs/monitor in
        // clear. Now the oldest entries evict; re-registering (every
        // settings load/save does) refreshes an entry's position, so a
        // key still in use cannot age out.
        private static readonly System.Collections.Generic.LinkedList<string>
            KnownSecretOrder = new System.Collections.Generic.LinkedList<string>();
        private static readonly System.Collections.Generic.Dictionary<
            string, System.Collections.Generic.LinkedListNode<string>>
            KnownSecretNodes = new System.Collections.Generic.Dictionary<
                string, System.Collections.Generic.LinkedListNode<string>>(
                StringComparer.Ordinal);
        internal const int MaxKnownSecrets = 512;

        public static void RegisterKnownSecret(string secret)
        {
            if (string.IsNullOrEmpty(secret)) return;
            string s = secret.Trim();
            if (s.Length < 8) return; // too short: would redact common words
            lock (KnownGate)
            {
                RegisterKnownSecretLocked(s);
                try
                {
                    string encoded = Uri.EscapeDataString(s);
                    if (encoded != s)
                    {
                        RegisterKnownSecretLocked(encoded);
                        // Percent-encoding hex case varies by producer:
                        // lower only the %XX hex digits, never the
                        // secret's own letters (the old whole-string
                        // lowercase registered a different string and
                        // missed the real mixed-case encoding).
                        var variant = new StringBuilder(encoded.Length);
                        for (int i = 0; i < encoded.Length; i++)
                        {
                            if (encoded[i] == '%' && i + 2 < encoded.Length)
                            {
                                variant.Append('%');
                                variant.Append(char.ToLowerInvariant(encoded[i + 1]));
                                variant.Append(char.ToLowerInvariant(encoded[i + 2]));
                                i += 2;
                            }
                            else variant.Append(encoded[i]);
                        }
                        RegisterKnownSecretLocked(variant.ToString());
                    }
                }
                catch { }
            }
        }

        // Caller holds KnownGate.
        private static void RegisterKnownSecretLocked(string secret)
        {
            System.Collections.Generic.LinkedListNode<string> node;
            if (KnownSecretNodes.TryGetValue(secret, out node))
            {
                KnownSecretOrder.Remove(node);
                KnownSecretOrder.AddLast(node);
                return;
            }
            KnownSecrets.Add(secret);
            KnownSecretNodes[secret] = KnownSecretOrder.AddLast(secret);
            while (KnownSecrets.Count > MaxKnownSecrets)
            {
                string oldest = KnownSecretOrder.First.Value;
                KnownSecretOrder.RemoveFirst();
                KnownSecretNodes.Remove(oldest);
                KnownSecrets.Remove(oldest);
                KnownSplitPatterns.Remove(oldest);
            }
        }

        private static readonly System.Collections.Generic.Dictionary<
            string, Regex> KnownSplitPatterns =
            new System.Collections.Generic.Dictionary<string, Regex>(
                StringComparer.Ordinal);

        internal static void ClearKnownSecretsForTests()
        {
            lock (KnownGate)
            {
                KnownSecrets.Clear();
                KnownSecretOrder.Clear();
                KnownSecretNodes.Clear();
                KnownSplitPatterns.Clear();
            }
        }

        private static string RedactKnownSecrets(string text)
        {
            string[] secrets;
            lock (KnownGate)
            {
                if (KnownSecrets.Count == 0) return text;
                secrets = new string[KnownSecrets.Count];
                KnownSecrets.CopyTo(secrets);
            }
            // Longest first so a key containing another registered value
            // is removed whole, not in pieces.
            Array.Sort(secrets, (a, b) => b.Length.CompareTo(a.Length));
            string result = text;
            foreach (string secret in secrets)
                result = RemoveKnownSecret(result, secret);
            // Whitespace-split paste (key wrapped across lines/spaces in
            // chat) defeats exact match; literal-char regex with bounded
            // gaps catches it. Bounded secret/text sizes keep this cheap
            // and linear (no nested quantifiers over the secret itself).
            if (result.Length <= 262144)
                foreach (string secret in secrets)
                {
                    if (secret.Length > 128) continue;
                    Regex split;
                    lock (KnownGate)
                    {
                        if (!KnownSplitPatterns.TryGetValue(secret, out split))
                        {
                            var sb = new System.Text.StringBuilder();
                            foreach (char c in secret)
                            {
                                if (sb.Length > 0) sb.Append(@"\s{0,2}");
                                sb.Append(Regex.Escape(c.ToString()));
                            }
                            split = new Regex(sb.ToString(),
                                RegexOptions.Compiled);
                            KnownSplitPatterns[secret] = split;
                        }
                    }
                    result = RemoveKnownSecretMatches(result, split);
                }
            return result;
        }

        // Slice-rebuild removal: the secret value itself never flows
        // into the output string (only match positions/lengths do).
        // string.Replace(secret, marker) returned a value CodeQL
        // taints as cleartext sensitive data reaching the log sink
        // (cs/cleartext-storage-of-sensitive-information, v0.2 CI),
        // even though the secret argument is what was removed.
        private static string RemoveKnownSecret(string text, string secret)
        {
            int at = text.IndexOf(secret, StringComparison.Ordinal);
            if (at < 0) return text;
            var sb = new StringBuilder(text.Length);
            int start = 0;
            while (at >= 0)
            {
                sb.Append(text, start, at - start);
                sb.Append("<redacted-key>");
                start = at + secret.Length;
                at = start <= text.Length
                    ? text.IndexOf(secret, start, StringComparison.Ordinal)
                    : -1;
            }
            sb.Append(text, start, text.Length - start);
            return sb.ToString();
        }

        private static string RemoveKnownSecretMatches(string text,
            Regex split)
        {
            MatchCollection matches = split.Matches(text);
            if (matches.Count == 0) return text;
            var sb = new StringBuilder(text.Length);
            int start = 0;
            foreach (Match match in matches)
            {
                if (match.Index < start) continue;
                sb.Append(text, start, match.Index - start);
                sb.Append("<redacted-key>");
                start = match.Index + match.Length;
            }
            sb.Append(text, start, text.Length - start);
            return sb.ToString();
        }

        /// <summary>True when a registered secret still appears in
        /// text verbatim. The log sink fails closed on this instead
        /// of trusting every caller to have redacted first.</summary>
        internal static bool ContainsKnownSecret(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string[] secrets;
            lock (KnownGate)
            {
                if (KnownSecrets.Count == 0) return false;
                secrets = new string[KnownSecrets.Count];
                KnownSecrets.CopyTo(secrets);
            }
            foreach (string secret in secrets)
                if (text.IndexOf(secret, StringComparison.Ordinal) >= 0)
                    return true;
            return false;
        }

        // Slice-rebuild replacement (same CodeQL taint reason as
        // RemoveKnownSecret): Regex.Replace(input, marker) returns a
        // value tainted as cleartext sensitive data reaching the log
        // file sink, even though matches are what was removed. Only
        // match positions/lengths and captured scheme text flow into
        // the output; $1..$9 in the template expand from groups.
        private static string ReplaceMatches(string text, Regex pattern,
            string template)
        {
            MatchCollection matches = pattern.Matches(text);
            if (matches.Count == 0) return text;
            var sb = new StringBuilder(text.Length);
            int start = 0;
            foreach (Match match in matches)
            {
                if (match.Index < start) continue;
                sb.Append(text, start, match.Index - start);
                for (int i = 0; i < template.Length; i++)
                {
                    if (template[i] == '$' && i + 1 < template.Length &&
                        template[i + 1] >= '1' && template[i + 1] <= '9')
                    {
                        int g = template[i + 1] - '0';
                        if (g < match.Groups.Count)
                            sb.Append(match.Groups[g].Value);
                        i++;
                    }
                    else sb.Append(template[i]);
                }
                start = match.Index + match.Length;
            }
            sb.Append(text, start, text.Length - start);
            return sb.ToString();
        }

        // Slice-rebuild char removal/replacement for every logging
        // path whose result can reach a file sink: string.Replace on
        // (already redacted) text returns a value CodeQL taints as
        // cleartext sensitive data stored at writer.Write, even when
        // the replace only strips NUL/separators. Only kept slices
        // flow into the output.
        internal static string RemoveChars(string text, params char[] drop)
        {
            if (string.IsNullOrEmpty(text) || drop == null ||
                drop.Length == 0) return text ?? "";
            var sb = new StringBuilder(text.Length);
            int start = 0;
            for (int i = 0; i < text.Length; i++)
            {
                bool hit = false;
                for (int d = 0; d < drop.Length; d++)
                    if (text[i] == drop[d]) { hit = true; break; }
                if (!hit) continue;
                sb.Append(text, start, i - start);
                start = i + 1;
            }
            if (start == 0) return text;
            sb.Append(text, start, text.Length - start);
            return sb.ToString();
        }

        internal static string ReplaceChar(string text, char from, char to)
        {
            if (string.IsNullOrEmpty(text) ||
                text.IndexOf(from) < 0) return text ?? "";
            var sb = new StringBuilder(text.Length);
            int start = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] != from) continue;
                sb.Append(text, start, i - start);
                sb.Append(to);
                start = i + 1;
            }
            sb.Append(text, start, text.Length - start);
            return sb.ToString();
        }

        public static string Redact(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            string result = RedactKnownSecrets(text);
            for (int i = 0; i < Patterns.Length; i++)
                result = ReplaceMatches(result, Patterns[i], Replacements[i]);
            return result;
        }

        // Cheap secret-shape check for token fields (provider/tool/
        // operation ids): CleanToken only stripped characters, so a
        // secret-shaped value in a structured field survived into
        // the sendable bug file and its summary. One bounded regex
        // + exact known-secret lookup, safe on the summary hot path.
        // Keyword alone is not a credential: "password_reset",
        // "secretary", "authorization_check" are operation ids, and
        // a 40+ char hyphenated skill/model id is an id, not a key.
        // The bare-word/long-run forms redacted those real monitor
        // particles. Keywords count only assignment-shaped; the
        // long run only when mixed-case+digit (key-like entropy).
        private static readonly Regex SecretShapePattern = new Regex(
            @"(?i)(sk|gsk|xai|hf|nvapi|csk|pplx|r8|fw|pa)[-_][A-Za-z0-9\-_]{8,}" +
            @"|(ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{16,}|github_pat_[A-Za-z0-9_]{16,}" +
            @"|xox[baprs]-[A-Za-z0-9\-]{8,}|\bAIza[A-Za-z0-9\-_]{10,}" +
            @"|\b(AKIA|ASIA)[A-Z0-9]{16}\b|\bAQ\.[A-Za-z0-9\-_]{10,}" +
            @"|\beyJ[A-Za-z0-9\-_]{8,}\.|bearer\s+\S" +
            @"|(?i)(api[_-]?key|password|passwd|secret|authorization" +
            @"|private[_-]?key)\s*[:=]\s*\S",
            RegexOptions.Compiled);
        private static readonly Regex LongOpaquePattern = new Regex(
            @"^[A-Za-z0-9+/=_-]{40,}$", RegexOptions.Compiled);

        internal static bool ContainsSecretShape(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            string v = value.Trim();
            if (v.Length < 8) return false;
            string probe = v.Length > 512 ? v.Substring(0, 512) : v;
            lock (KnownGate)
            {
                // Substring too: tool=<prefix><known key> leaked when
                // only exact equality was checked.
                foreach (string known in KnownSecrets)
                    if (probe.IndexOf(known, StringComparison.Ordinal) >= 0)
                        return true;
            }
            if (SecretShapePattern.IsMatch(probe)) return true;
            if (LongOpaquePattern.IsMatch(v))
            {
                bool upper = false, lower = false, digit = false;
                foreach (char c in v)
                {
                    if (char.IsUpper(c)) upper = true;
                    else if (char.IsLower(c)) lower = true;
                    else if (char.IsDigit(c)) digit = true;
                }
                return upper && lower && digit;
            }
            return false;
        }

        // Any scheme://authority/path?query#fragment, incl. userinfo and
        // file:///C:/Users/... — export keeps the scheme only.
        private static readonly Regex UrlPattern = new Regex(
            @"(?i)\b([a-z][a-z0-9+.\-]{1,31})://[^\s""'<>\)\]]+", RegexOptions.Compiled);
        // Protocol-relative //host/path after whitespace or a quote/bracket.
        private static readonly Regex ProtocolRelativeUrlPattern = new Regex(
            @"(?<=[\s""'(=:]|^)//[^\s""'<>\)\]]+", RegexOptions.Compiled);

        /// <summary>
        /// Export-grade redaction for anything that can leave the machine
        /// (diagnostic report, structured errors): on top of Redact, every
        /// URL loses host, port, path, query and fragment — only the scheme
        /// survives ("https://&lt;redacted&gt;"). A custom provider endpoint
        /// is private data and must never appear in an exported report.
        /// Local-only logs keep using Redact, where the host is useful.
        /// </summary>
        private static readonly Regex EscapedUrlPattern = new Regex(
            @"(?i)\b([a-z][a-z0-9+.\-]{1,31}):\\/\\/[^\s""'<>\)\]]+", RegexOptions.Compiled);
        private static readonly Regex BareHostPattern = new Regex(
            @"(?i)\bwww\.[^\s""'<>\)\]]+", RegexOptions.Compiled);
        private static readonly Regex MailtoPattern = new Regex(
            @"(?i)\bmailto:[^\s""'<>\)\]]+", RegexOptions.Compiled);

        private static readonly Regex EmailPattern = new Regex(
            @"\b[A-Za-z0-9._%+\-]{1,64}@[A-Za-z0-9.\-]{1,255}\.[A-Za-z]{2,63}\b", RegexOptions.Compiled);
        // Any Windows drive path (not only C:\\Users\\…): document and
        // project folder names are private data in an exported report.
        // Spaces inside folder/file names are consumed when a later
        // segment still looks like a path (separator or extension),
        // so "C:\Users\Ali\My Documents\SecretPlan.xlsx" does not
        // leak its tail.
        private static readonly Regex DrivePathPattern = new Regex(
            @"\b[A-Za-z]:[\\/][^\s""'<>]*(?: [^\s""'<>]*[\\/][^\s""'<>]*| [^\s""'<>]*\.[A-Za-z0-9]{1,10}\b[^\s""'<>]*)*",
            RegexOptions.Compiled);
        // Bare endpoint without scheme: host:port/path?query and
        // host.tld/path?query (custom provider endpoints in errors).
        // Label length+count bounded: unbounded, a dotted token with
        // no port/query (a.a.a... 51,200 chars) backtracked segment
        // by segment from every position -- quadratic (fuzz gate).
        private static readonly Regex BareEndpointPattern = new Regex(
            @"(?i)\b[a-z0-9-]{1,63}(?:\.[a-z0-9-]{1,63}){1,8}(?::\d{2,5})(?:/[^\s""'<>]*)?" +
            @"|\b[a-z0-9-]{1,63}(?:\.[a-z0-9-]{1,63}){0,8}\.[a-z]{2,24}/[^\s""'<>]*\?[^\s""'<>]*",
            RegexOptions.Compiled);
        private static readonly Regex BareIpv4Pattern = new Regex(
            @"\b(?:\d{1,3}\.){3}\d{1,3}(?::\d{1,5})?\b", RegexOptions.Compiled);
        // Bare/bracketed IPv6 (LAN endpoint in an error): require "::"
        // so clock times (21:09:44) are never eaten.
        private static readonly Regex BareIpv6Pattern = new Regex(
            @"\[?[0-9a-fA-F:]*::[0-9a-fA-F:]+\]?(?::\d{1,5})?", RegexOptions.Compiled);

        public static string RedactForExport(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            // URLs first (whole), then the bare forms that appear outside
            // URLs; email-first would eat user:pass@host and leave the
            // path/port behind.
            string result = ReplaceMatches(
                RedactKnownSecrets(text), EscapedUrlPattern, "$1://<redacted>");
            result = ReplaceMatches(result, UrlPattern, "$1://<redacted>");
            result = ReplaceMatches(result, ProtocolRelativeUrlPattern, "//<redacted>");
            result = ReplaceMatches(result, BareHostPattern, "www.<redacted>");
            result = ReplaceMatches(result, MailtoPattern, "mailto:<redacted>");
            result = ReplaceMatches(result, EmailPattern, "<redacted-email>");
            result = ReplaceMatches(result, DrivePathPattern, "<redacted-path>");
            result = ReplaceMatches(result, BareEndpointPattern, "<redacted-host>");
            result = ReplaceMatches(result, BareIpv4Pattern, "<redacted-ip>");
            result = ReplaceMatches(result, BareIpv6Pattern, "<redacted-ip>");
            return Redact(result);
        }

        /// <summary>One structured, export-redacted error line (JSON) for
        /// errors.jsonl — this file feeds the diagnostic export, so URLs
        /// keep their scheme only (see RedactForExport).</summary>
        public static string StructuredError(string host, string officeVersion, string operation,
            string errorType, int hresult, string message, string stack)
        {
            DateTime utc = BugMonitor.MonotonicUtcNow();
            string cleanMessage = Clean(message, 500);
            var obj = new Newtonsoft.Json.Linq.JObject
            {
                ["tsUtc"] = BugMonitor.FormatUtc(utc),
                ["tsLocal"] = BugMonitor.FormatLocal(utc),
                ["sessionId"] = BugMonitor.CurrentSessionId,
                ["traceId"] = BugMonitor.CurrentTraceId,
                ["category"] = "error",
                ["severity"] = "error",
                ["status"] = "failed",
                ["summary"] = Clean(operation, 80) + " failed: " +
                    Clean(cleanMessage, 160),
                ["durationMs"] = 0,
                ["host"] = Clean(host, 32),
                ["officeVersion"] = Clean(officeVersion, 32),
                ["operation"] = Clean(operation, 80),
                ["errorType"] = Clean(errorType, 120),
                ["hresult"] = hresult,
                ["message"] = cleanMessage,
                ["stack"] = Clean(stack, 3000)
            };
            return obj.ToString(Newtonsoft.Json.Formatting.None);
        }

        private static string Clean(string value, int max)
        {
            // Bound before redaction (see BugMonitor.CleanText): never run
            // the regex passes over megabytes to keep a few hundred chars.
            string raw = (value ?? "").Trim();
            // Headroom must exceed the longest registered secret (4096
            // chars, 3x percent-encoded) or a secret straddling the cut
            // survives in clear in the kept prefix.
            int bound = max + 16384;
            if (raw.Length > bound) raw = raw.Substring(0, bound);
            return Truncate(RedactForExport(raw), max);
        }

        private static string Truncate(string value, int max)
        {
            if (value == null) return "";
            if (value.Length <= max) return value;
            string cut = value.Substring(0, max);
            if (cut.Length > 0 &&
                char.IsHighSurrogate(cut[cut.Length - 1]))
                cut = cut.Substring(0, cut.Length - 1);
            return cut + "…";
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

    /// <summary>
    /// Failure-proof log appending. Excel, Word and PowerPoint are separate
    /// processes sharing one logs folder, so rotation+append is serialized
    /// across processes with a named mutex (short wait; on timeout the line
    /// is appended without rotating rather than blocking Office). Locked
    /// files, a full disk, a read-only folder or a rotation race must never
    /// throw into the host: every failure returns false and the line is
    /// dropped. Append opens with FileShare.ReadWrite|Delete so a reader or
    /// a concurrent rotation never blocks a writer.
    /// </summary>
    public static class LogFileWriter
    {
        private const int MaxAppendAttempts = 3;
        private const int MutexWaitMs = 100;

        private static readonly object MutexGate = new object();
        // Speed lane: every journal/activity event appends twice
        // (jsonl + journey) on the caller's thread, and each append
        // used to pay Directory.CreateDirectory + a FileInfo
        // rotation stat. Cache created dirs and stat for rotation
        // only every 64 appends per path (first append always
        // checks; ~32 KB overshoot on a 5 MB cap is immaterial).
        private static readonly HashSet<string> KnownDirs =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, int> AppendsSinceRotateCheck =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private const int RotateCheckEveryAppends = 64;
        // One mutex per directory, cached and never disposed: the
        // single-slot cache disposed/replaced a mutex another thread
        // currently held (different dir), so its release hit the new
        // mutex (not owned) and the held one leaked unreleased.
        private static readonly Dictionary<string, Mutex> MutexByDir =
            new Dictionary<string, Mutex>(StringComparer.OrdinalIgnoreCase);
        private static bool _mutexUnavailable;

        /// <summary>Append text to path (redacted at the sink),
        /// rotating first
        /// when over the cap. Returns false when the line was dropped.
        /// Never throws.</summary>
        public static bool TryAppend(string path, string text)
        {
            return TryAppend(path, text, AppendOnce);
        }

        // appendOnce is injectable so tests can simulate disk-full/locked
        // failures deterministically; it may throw, TryAppend absorbs it.
        internal static bool TryAppend(string path, string text,
            Func<string, string, bool> appendOnce)
        {
            if (string.IsNullOrEmpty(path) || text == null || appendOnce == null) return false;
            // Sink-side redaction: TryAppend is public and documented
            // "already redacted", but safety must not depend on every
            // caller. Redact here too (idempotent on caller-redacted
            // lines) and fail closed if a registered secret somehow
            // survives -- drop the line, never write it in clear.
            text = LogRedactor.Redact(text);
            if (LogRedactor.ContainsKnownSecret(text)) return false;
            bool acquired = false;
            Mutex heldMutex = null;
            try
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(path));
                if (!string.IsNullOrEmpty(dir))
                {
                    bool known;
                    lock (MutexGate)
                    {
                        // Stream names are caller-controlled; the caches
                        // must not grow with every distinct name forever.
                        if (KnownDirs.Count > 256) KnownDirs.Clear();
                        if (AppendsSinceRotateCheck.Count > 256)
                            AppendsSinceRotateCheck.Clear();
                        known = KnownDirs.Contains(dir);
                    }
                    if (!known)
                    {
                        Directory.CreateDirectory(dir);
                        lock (MutexGate) KnownDirs.Add(dir);
                    }
                }
                acquired = AcquireCrossProcessMutex(dir, out heldMutex);
                // Rotate only while holding the cross-process mutex (or when
                // mutexes are unavailable and the caller serializes in-process);
                // a timed-out waiter appends without rotating.
                if (acquired || _mutexUnavailable)
                {
                    bool check;
                    lock (MutexGate)
                    {
                        int since;
                        check = !AppendsSinceRotateCheck.TryGetValue(path, out since) ||
                            since >= RotateCheckEveryAppends;
                        AppendsSinceRotateCheck[path] = check ? 0 : since + 1;
                    }
                    if (check) RotateIfNeeded(path);
                }
                for (int attempt = 1; attempt <= MaxAppendAttempts; attempt++)
                {
                    try
                    {
                        if (appendOnce(path, text)) return true;
                    }
                    catch (IOException) { /* locked file / disk full: bounded retry */ }
                    catch (UnauthorizedAccessException) { /* read-only folder/file */ }
                    if (attempt < MaxAppendAttempts) Thread.Sleep(attempt * 15);
                }
                // Append failed (dir deleted, disk full): forget the
                // cached dir so the next append recreates it.
                if (!string.IsNullOrEmpty(dir))
                    lock (MutexGate) KnownDirs.Remove(dir);
                return false;
            }
            catch
            {
                // Logging must never crash the add-in.
                return false;
            }
            finally
            {
                if (acquired && heldMutex != null)
                {
                    try { heldMutex.ReleaseMutex(); } catch { }
                }
            }
        }

        private static bool AppendOnce(string path, string text)
        {
            using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write,
                       FileShare.ReadWrite | FileShare.Delete))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(text);
                writer.Flush();
            }
            return true;
        }

        /// <summary>Best-effort rotation; a locked backup or a lost race
        /// leaves the current file in place for the next attempt. Never throws.</summary>
        internal static void RotateIfNeeded(string path)
        {
            try
            {
                if (!File.Exists(path) || !LogRedactor.ShouldRotate(new FileInfo(path).Length))
                    return;
                TryDelete(LogRedactor.BackupName(path, LogRedactor.KeepBackups));
                for (int i = LogRedactor.KeepBackups - 1; i >= 1; i--)
                    TryMove(LogRedactor.BackupName(path, i),
                            LogRedactor.BackupName(path, i + 1));
                TryMove(path, LogRedactor.BackupName(path, 1));
                // A locked/undeletable backup (.1 held by a reader, AV)
                // used to stall the whole chain: every later rotation
                // failed the same way and the log grew without bound.
                // Diagnostics are expendable; disk is not. Truncate in
                // place so the cap always holds.
                if (File.Exists(path) &&
                    LogRedactor.ShouldRotate(new FileInfo(path).Length))
                {
                    using (var stream = new FileStream(path, FileMode.Create,
                        FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    {
                        stream.SetLength(0);
                    }
                }
            }
            catch
            {
                // best effort
            }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static void TryMove(string from, string to)
        {
            try
            {
                if (!File.Exists(from)) return;
                if (File.Exists(to)) TryDelete(to);
                if (!File.Exists(to)) File.Move(from, to);
            }
            catch { }
        }

        private static bool AcquireCrossProcessMutex(string dir,
            out Mutex held)
        {
            held = null;
            try
            {
                Mutex mutex;
                lock (MutexGate)
                {
                    string key = dir ?? "";
                    if (!MutexByDir.TryGetValue(key, out mutex))
                    {
                        if (MutexByDir.Count > 256) MutexByDir.Clear();
                        try
                        {
                            mutex = new Mutex(false,
                                "Local\\OMNIX-Log-" + StableHash(key));
                            MutexByDir[key] = mutex;
                            _mutexUnavailable = false;
                        }
                        catch { _mutexUnavailable = true; mutex = null; }
                    }
                }
                if (mutex == null) return false;
                held = mutex;
                try { return mutex.WaitOne(MutexWaitMs); }
                catch (AbandonedMutexException) { return true; } // previous owner died; we hold it now
            }
            catch
            {
                _mutexUnavailable = true;
                held = null;
                return false;
            }
        }

        // FNV-1a: string.GetHashCode is not stable across processes.
        private static string StableHash(string value)
        {
            uint hash = 2166136261u;
            foreach (char ch in value.ToLowerInvariant())
            {
                hash ^= ch;
                hash *= 16777619u;
            }
            return hash.ToString("x8");
        }
    }

    /// <summary>
    /// Decides whether a WPF DispatcherUnhandledException may be marked
    /// handled. Ordinary managed UI exceptions are handled so a pane bug
    /// cannot crash Office; fatal/load failures and tight repeat loops are
    /// NOT handled (swallowing them would hide a broken add-in or spin the
    /// dispatcher). Pure decision logic — hosts only wire the event.
    /// </summary>
    public static class DispatcherExceptionPolicy
    {
        internal const int MaxHandledRepeats = 5;   // same exception per window
        internal const int MaxHandledTotal = 20;    // any exceptions per window
        private static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

        private static readonly object Gate = new object();
        private static int _lastKey;
        private static int _repeatCount;
        private static int _totalCount;
        private static DateTime _windowStartUtc = DateTime.MinValue;

        public static bool ShouldMarkHandled(Exception exception)
        {
            return ShouldMarkHandled(exception, DateTime.UtcNow);
        }

        internal static bool ShouldMarkHandled(Exception exception, DateTime nowUtc)
        {
            if (exception == null || IsFatal(exception)) return false;
            int key = KeyOf(exception);
            lock (Gate)
            {
                if (nowUtc - _windowStartUtc > Window || nowUtc < _windowStartUtc)
                {
                    _windowStartUtc = nowUtc;
                    _repeatCount = 0;
                    _totalCount = 0;
                    _lastKey = 0;
                }
                _repeatCount = key == _lastKey ? _repeatCount + 1 : 1;
                _lastKey = key;
                _totalCount++;
                return _repeatCount <= MaxHandledRepeats && _totalCount <= MaxHandledTotal;
            }
        }

        internal static void Reset()
        {
            lock (Gate)
            {
                _lastKey = 0;
                _repeatCount = 0;
                _totalCount = 0;
                _windowStartUtc = DateTime.MinValue;
            }
        }

        private static int KeyOf(Exception exception)
        {
            string message = exception.Message ?? "";
            if (message.Length > 120) message = message.Substring(0, 120);
            int hash = exception.GetType().FullName.GetHashCode();
            hash = hash * 31 + exception.HResult;
            hash = hash * 31 + message.GetHashCode();
            return hash == 0 ? 1 : hash;
        }

        private static bool IsFatal(Exception exception)
        {
            for (Exception ex = exception; ex != null; ex = ex.InnerException)
            {
                if (ex is OutOfMemoryException || ex is StackOverflowException ||
                    ex is AccessViolationException || ex is ThreadAbortException ||
                    ex is AppDomainUnloadedException || ex is BadImageFormatException ||
                    ex is TypeLoadException || ex is MissingMethodException ||
                    ex is MissingFieldException || ex is DllNotFoundException ||
                    ex is EntryPointNotFoundException || ex is InvalidProgramException ||
                    ex is System.Runtime.InteropServices.SEHException)
                    return true;
                // E_OUTOFMEMORY surfaced as a COM failure is still fatal.
                if (ex.HResult == unchecked((int)0x8007000E)) return true;
            }
            return false;
        }
    }
}
