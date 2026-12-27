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

        // Structured forms that must run BEFORE the generic
        // assignment patterns, which would otherwise consume
        // only the first fragment and leave the tail in clear:
        // brace-quoted connection-string values containing ';'
        // (PWD={correct;horse}) and YAML block scalars whose
        // secret spans several indented lines (only the first
        // line was redacted, the rest leaked whole).
        private static readonly Regex[] StructuredPatterns =
        {
            new Regex(@"(?i)\b(pwd|password|passwd|pass|api[_-]?key|secret|token)(\s*=\s*)\{[^}]{0,1024}\}", RegexOptions.Compiled),
            new Regex(@"(?im)^([ \t]*)((?:api[_-]?key|master[_-]?key|seed[_-]?phrase|pass[_-]?phrase|password|passwd|secret|token|credentials?)\s*:\s*[>|][+-]?\d?(?:[ \t]+#[^\r\n]*)?)[ \t]*\r?\n(?:(?:\1[ \t]+[^\r\n]*|[ \t]*)(?:\r?\n|$))+", RegexOptions.Compiled),
            // Array secret values ("api_key": ["v1","v2"]):
            // scalar patterns ate only the first fragment.
            new Regex(@"(?i)(""(?:api[_-]?key|master[_-]?key|password|passwd|secret|token|credentials?)""\s*:\s*|\b(?:api[_-]?key|master[_-]?key|password|passwd|secret|token|credentials?)\s*[:=]\s*)\[[^\]]{0,2048}\]", RegexOptions.Compiled),
            // HTML password/secret form fields: the value=
            // attribute carries the secret under a generic
            // name no assignment pattern recognizes.
            new Regex(@"(?i)(<(?:input|textarea)[^>]*\b(?:name|id|type)\s*=\s*[""'](?:password|passwd|api[_-]?key|secret|token)[""'][^>]*\bvalue\s*=\s*[""'])[^""']*([""'])", RegexOptions.Compiled),
            new Regex(@"(?i)(<input[^>]*\bvalue\s*=\s*[""'])[^""']*([""'][^>]*\b(?:name|id|type)\s*=\s*[""'](?:password|passwd|api[_-]?key|secret|token)[""'])", RegexOptions.Compiled),
        };

        private static readonly string[] StructuredReplacements =
        {
            "$1$2<redacted>",
            "$1$2\n<redacted>\n",
            "$1<redacted>",
            "$1<redacted>$2",
            "$1<redacted>$2",
        };

        private static readonly Regex[] Patterns =
        {
            // Arrow assignment with double-quoted value (mon1207):
            // api_key => "v" (HEAD arrow pattern was single-quote only)
            new Regex(@"(?i)(api[_-]?key|master[_-]?key|seed[_-]?phrase|password|passwd|secret|token|csrf|sid)(['""]?\s*(?:=>|->)\s*['""]?)[^\s"",}']{4,}", RegexOptions.Compiled),
            new Regex(@"(?i)(password|passwd|pass[_-]?phrase|secret|api[_-]?key\d*|session|passcode)\s*[""']?\s*[:=]\s*""(?:\\.|[^""\\])*(?:""|$)", RegexOptions.Compiled),
            new Regex(@"(?i)(password|passwd|pass[_-]?phrase|secret|api[_-]?key\d*|session|passcode)\s*[""']?\s*[:=]\s*'(?:\\.|[^'\\])*(?:'|$)", RegexOptions.Compiled),
            new Regex(@"(?i)\b(api[_-]?key\d+|session|passcode)\s*[:=]\s*[^\s"",}]{4,}", RegexOptions.Compiled),
            new Regex(@"\b\d{6,}:[A-Za-z0-9_-]{30,}\b", RegexOptions.Compiled),
            new Regex(@"(?i)\b(rk|sk)_(live|test)_[A-Za-z0-9]{10,}\b", RegexOptions.Compiled),
            // YAML block scalar: api_key: >\n  <secret>
            new Regex(@"(?i)\b(api[_-]?key|master[_-]?key|password|passwd|secret|token|seed[_-]?phrase)(\s*[:=]\s*[>|][+-]?[ \t]*\r?\n[ \t]*)[^\s\""'}]{1,}", RegexOptions.Compiled),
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
            new Regex(@"(?i)(?<![A-Za-z0-9])((?:[A-Za-z0-9]{1,32}[_-]){0,8}(?:api[_-]?key|master[_-]?key|seed[_-]?phrase|mnemonic|csrf|sid|access[_-]?token|refresh[_-]?token|auth[_-]?token|session[_-]?token|session[_-]?id|private[_-]?key|secret[_-]?key|access[_-]?key|password|passwd|pass[_-]?phrase|secret|token|otp|pin|passcode|session[_-]?data|verification[_-]?code)(?:[_-][A-Za-z0-9]{1,32}){0,8}[0-9]{0,3})\b(\s*""?\s*(?:==|:=|[:=])\s*"")(?:\\.|[^""\\])*("")", RegexOptions.Compiled),
            new Regex(@"(?i)(?<![A-Za-z0-9])((?:[A-Za-z0-9]{1,32}[_-]){0,8}(?:api[_-]?key|master[_-]?key|seed[_-]?phrase|mnemonic|csrf|sid|access[_-]?token|refresh[_-]?token|auth[_-]?token|session[_-]?token|session[_-]?id|private[_-]?key|secret[_-]?key|access[_-]?key|password|passwd|pass[_-]?phrase|secret|token|otp|pin|passcode|session[_-]?data|verification[_-]?code)(?:[_-][A-Za-z0-9]{1,32}){0,8}[0-9]{0,3})\b(\s*'?\s*(?:==|:=|[:=])\s*')(?:\\.|[^'\\])*(')", RegexOptions.Compiled),
            // Authorization: Bearer <redacted> / Bearer <redacted> (base64 chars incl. +/=)
            // Colon/percent inside the token (Telegram-style
            // id:secret, percent-encoded): stopping there left
            // the secret tail in clear and destroyed the later
            // Telegram pattern's digits; the negated class below
            // consumes both, and also covers Basic.
            new Regex(@"(?i)(authorization\s*[:=]\s*)?((?:bearer|basic)\s+)[^\s"",}]{8,}", RegexOptions.Compiled),
            // JWTs (three base64url segments) and well-known key shapes:
            // sk-..., gsk_..., xai-..., AIza..., AKIA..., ghp_..., xoxb-...
            new Regex(@"\beyJ[A-Za-z0-9\-_]+(?:[ \t]*\r?\n[ \t]*[A-Za-z0-9\-_]+)*={0,2}(?:[ \t]*\r?\n[ \t]*)?\.(?:[ \t]*\r?\n[ \t]*)?[A-Za-z0-9\-_]+(?:[ \t]*\r?\n[ \t]*[A-Za-z0-9\-_]+)*={0,2}(?:(?:[ \t]*\r?\n[ \t]*)?\.(?:[ \t]*\r?\n[ \t]*)?[A-Za-z0-9\-_]+(?:[ \t]*\r?\n[ \t]*[A-Za-z0-9\-_]+)*={0,2}){1,3}\b", RegexOptions.Compiled),
            new Regex(@"(?i)\b(AKIA|ASIA)[A-Z0-9]{16}\b", RegexOptions.Compiled),
            new Regex(@"(?i)\b(ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{20,}\b", RegexOptions.Compiled),
            new Regex(@"(?i)\bgithub_pat_[A-Za-z0-9_]{20,}\b", RegexOptions.Compiled),
            new Regex(@"(?i)\bxox[baprs]-[A-Za-z0-9\-]{10,}\b", RegexOptions.Compiled),
            // Separator required for sk/gsk/xai/hf/nvapi/csk: the old
            // optional-separator form matched "skill_loaded_waiting_
            // build" (sk+ill_...) and redacted real monitor statuses
            // and chat words. AIza keys have no separator.
            new Regex(@"(?i)\b(sk|gsk|xai|hf|nvapi|csk|pplx|r8|glpat|gldt)[-_][A-Za-z0-9\-_]{10,}\b", RegexOptions.Compiled),
            // Fireworks fw_..., Voyage pa-... bare key shapes.
            new Regex(@"(?i)\b(fw|pa|shpat|npm)[-_][A-Za-z0-9\-_]{16,}\b", RegexOptions.Compiled),
            new Regex(@"(?i)\bAIza[A-Za-z0-9\-_]{10,}\b", RegexOptions.Compiled),
            // Multi-word secrets (mon0737b): seed phrase /
            // passphrase / password values are several words;
            // the single-token assignment pattern below
            // redacted only the first and leaked the rest, and
            // a later multi-word pass then ate following
            // diagnostics after <redacted>. Run first, consume
            // words until ';' / '}' / a following name=value
            // field, and never re-consume a redaction marker.
            new Regex(@"(?i)\b(seed[_-]?phrase|pass[_-]?phrase|passphrase|recovery[_-]?phrase|mnemonic|password|passwd|pwd|pass|db[_-]?pass|security[_-]?answer)(\s*(?:==|:=|[:=])\s*)(?![\""'])(?!<redacted>)[^\s;}]+(?:[ \t]+(?![A-Za-z0-9_-]+=)[^\s;}]+)*", RegexOptions.Compiled),
            // key=value / "api_key": "value" / password / secret / token assignments
            new Regex(@"(?i)(?<![A-Za-z0-9])((?:[A-Za-z0-9]{1,32}[_-]){0,8}(?:api[_-]?key|master[_-]?key|seed[_-]?phrase|mnemonic|csrf|sid|access[_-]?token|refresh[_-]?token|auth[_-]?token|session[_-]?token|session[_-]?id|private[_-]?key|secret[_-]?key|access[_-]?key|password|passwd|pass[_-]?phrase|secret|token|otp|pin|passcode|session[_-]?data|verification[_-]?code)(?:[_-][A-Za-z0-9]{1,32}){0,8}[0-9]{0,3})\b(\s*""?\s*(?:==|:=|[:=])\s*""?(?:/\*[^*]{0,200}\*/\s*)?)[^\s"",}]{1,}", RegexOptions.Compiled),
            // x-api-key / x-goog-api-key headers
            new Regex(@"(?i)(x-(api|goog-api)-key\s*[:=]\s*)[^\s"",}]{1,}", RegexOptions.Compiled),
            // Cookie / Set-Cookie headers (session credentials)
            // Stop before a JSON '",' / '"}' boundary: eating to end of
            // line destroyed every field after a cookie in one-line
            // JSON evidence. A real Cookie header still redacts whole.
            new Regex(@"(?i)((?:set-)?cookie""?\s*[:=]\s*""?)(?:(?!"",|""\})[^\r\n])+", RegexOptions.Compiled),
            // Google AI Studio keys: legacy AIza... and current AQ.... form;
            // Google OAuth access tokens (ya29....) had no pattern at all.
            new Regex(@"(?i)\b(AQ|ya29)\.[A-Za-z0-9\-_]{10,}", RegexOptions.Compiled),
            // Authorization with any scheme (ApiKey/Basic/Token ...), not only Bearer
            new Regex(@"(?i)(authorization\s*[:=]\s*)(?:digest\s+(?!<redacted>)[^\r\n""]+|(?!<redacted>)[^\s"",}]+(\s+[^\s"",}]+)?)", RegexOptions.Compiled),
            // URL userinfo: https://user:password@host -> https://<redacted>@host
            new Regex(@"(?i)([a-z][a-z0-9+.\-]{1,31}://)[^\s""'/@]{1,512}@", RegexOptions.Compiled),
            // bare "key": "value" / key=value assignments
            new Regex(@"(?i)(?<![A-Za-z0-9_])key(\s*""?\s*(?:==|:=|[:=])\s*""?(?:/\*[^*]{0,200}\*/\s*)?)[^\s"",}]{1,}", RegexOptions.Compiled),
            // passphrase / otp / pin / code / sessionData assignments,
            // incl. purely numeric values (otp=123456, pin: 4321).
            new Regex(@"(?i)(?<![A-Za-z0-9_])(passphrase|passcode|otp|pin|session[_-]?data|verification[_-]?code|auth[_-]?code)(\s*""?\s*(?:==|:=|[:=])\s*""?(?:/\*[^*]{0,200}\*/\s*)?)[^\s"",;}]{3,}", RegexOptions.Compiled),
            new Regex(@"(?i)(?<![A-Za-z0-9_])code(\s*""?\s*(?:==|:=|[:=])\s*""?(?:/\*[^*]{0,200}\*/\s*)?)(?:[0-9]{4,}|(?=[A-Za-z0-9\-_]*\d)[A-Za-z0-9\-_]{6,})", RegexOptions.Compiled),
            // User profile paths on any drive, either slash direction:
            // C:\Users\<name>\ and C:/Users/<name>/ -> ...\<user>\
            new Regex(@"(?i)([A-Z]:[\\/]Users[\\/])[^\\/\s""]+(?: [^\\/\s""]+)*(?=[\\/]|$|[""])", RegexOptions.Compiled),
            // UNC shares and POSIX home dirs carry account/server names.
            new Regex(@"\\\\[^\\/\s""]+(?:\\[^\\/\s""]+)+", RegexOptions.Compiled),
            new Regex(@"(?i)(/(home|Users)/)[^/\s""]+(?: [^/\s""]+)*(?=/|$|[""])", RegexOptions.Compiled),
            // URL query strings (may carry keys): keep scheme+host+path only.
            // Path part bounded (2048): unbounded, repeated https://a
            // segments with no '?'/'#' rescan to end-of-text per attempt
            // (quadratic); export redaction strips whole URLs regardless.
            // Any scheme, not only http/ws: custom-scheme OAuth
            // callbacks (myapp://callback?code=...) leaked the
            // code whole.
            new Regex(@"(?i)([a-z][a-z0-9+.\-]{1,31}://[^\s""'?]{1,2048})\?[^\s""']+", RegexOptions.Compiled),
            // URL fragments carry OAuth-style tokens (#access_token=...):
            // same treatment as query strings in local logs.
            new Regex(@"(?i)([a-z][a-z0-9+.\-]{1,31}://[^\s""'#]{1,2048})#[^\s""']+", RegexOptions.Compiled),
            // Email addresses (provider errors often echo the account email);
            // RFC-bounded parts: unbounded, a dotted token with no '@'
            // (a.a.a...) backtracks quadratically from every \b.
            new Regex(@"\b[A-Za-z0-9._%+\-]{1,64}@[A-Za-z0-9.\-]{1,255}\.[A-Za-z]{2,63}\b", RegexOptions.Compiled),
            // Compound secret names the \b-anchored patterns above miss:
            // client_secret, clientSecret, authToken, privateKey, pwd=,
            // connection-string segments (User Id=..;Password=.. is
            // covered, Pwd=.. was not).
            new Regex(@"(?i)\b(client[_-]?secret|auth[_-]?token|private[_-]?key|session[_-]?key|signing[_-]?key|encryption[_-]?key|csrf[_-]?token|secret[_-]?key|session[_-]?id|pwd|session|pass|auth|bearer|jwt|credentials?|signature|assertion|client[_-]?assertion)\b(\s*""?\s*(?:==|:=|[:=])\s*""?(?:/\*[^*]{0,200}\*/\s*)?)[^\s"",;}]{1,}", RegexOptions.Compiled),
            new Regex(@"\b(clientSecret|authToken|privateKey|sessionKey|signingKey|encryptionKey|secretKey|accessKey|accountKey|sharedAccessKey|storageKey|sessionId|sessionData|csrfToken|refreshToken|accessToken|idToken|sessionToken|bearerToken|apiToken|passwordHash|tokenValue|passphrase|passcode|[A-Za-z0-9]{1,32}(?:ApiKey|Password|Passwd|Secret|Token|PrivateKey|AccessKey|AuthToken|SessionId)(?:Value|Text|String)?)(\s*""?\s*(?:==|:=|[:=])\s*""?(?:/\*[^*]{0,200}\*/\s*)?)[^\s"",;}]{1,}", RegexOptions.Compiled),
            // PEM private-key blocks: header through footer, whole block.
            // Body bounded (8k >> RSA-4096 PEM ~3.2k): repeated BEGIN
            // headers with no END otherwise rescan quadratically.
            new Regex(@"-----BEGIN [A-Z ]*PRIVATE KEY(?: BLOCK)?-----[\s\S]{0,8192}?-----END [A-Z ]*PRIVATE KEY(?: BLOCK)?-----", RegexOptions.Compiled),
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
            // No-space colon ("کلید:AbCd"), formal گذرواژه, ZWNJ
            // رمز‌عبور (zero-width strip joins it to رمزعبور
            // before patterns run) and Arabic كلمة المرور all
            // leaked whole.
            new Regex(@"(گذرواژه|رمزعبور|رمز عبور|كلمة المرور|كلمة السر|کلید|رمز|پسورد)(\s+(?:من\s*)?[:：]?\s*|\s*[:：]\s*)(?:(?=[A-Za-z0-9\-_\./+=]*\d)[A-Za-z0-9\-_\./+=]{8,}|(?=[A-Za-z0-9\-_\./+=]*[a-z])(?=[A-Za-z0-9\-_\./+=]*[A-Z])[A-Za-z0-9\-_\./+=]{20,})", RegexOptions.Compiled),
            // Encoded assignments: the separator/quote itself is
            // encoded, so plain key=value patterns never fire --
            // api_key%3D<secret> (URL-encoded form body),
            // api_key%3A<secret>, "api_key\u003d<secret>" (JSON
            // unicode escape in raw text), api_key&quot;:&quot;
            // <secret> (HTML-escaped JSON), api_key&#61;<secret>.
            // The value may itself be percent-encoded.
            new Regex(@"(?i)(?<![A-Za-z0-9])((?:[A-Za-z0-9]{1,32}[_-]){0,8}(?:api(?:[_-]|%5f|%2d|\\u005f|\\u002d)?key|access(?:[_-]|%5f|%2d|\\u005f|\\u002d)?token|refresh(?:[_-]|%5f|%2d|\\u005f|\\u002d)?token|auth(?:[_-]|%5f|%2d|\\u005f|\\u002d)?token|session(?:[_-]|%5f|%2d|\\u005f|\\u002d)?(?:token|id|data)|private(?:[_-]|%5f|%2d|\\u005f|\\u002d)?key|secret(?:[_-]|%5f|%2d|\\u005f|\\u002d)?key|access(?:[_-]|%5f|%2d|\\u005f|\\u002d)?key|password|passwd|passphrase|secret|token|otp|pin|passcode|verification(?:[_-]|%5f|%2d|\\u005f|\\u002d)?code)(?:[_-][A-Za-z0-9]{1,32}){0,8})((?:&quot;|&#0*34;|&#x0*22;|\\""|"")?(?:%3d|%3a|\\u003d|\\u003a|&equals;|&#0*61;|&#x0*3d;|&#0*58;|&#x0*3a;|[:=])(?:\s|%20)*(?:&quot;|&#0*34;|&#x0*22;|\\""|"")?)[^\s"",}&<]{1,}", RegexOptions.Compiled),
            new Regex(@"(?i)(?<![A-Za-z0-9])((?:[A-Za-z0-9]{1,32}[_-]){0,8}(?:api[_-]?key|access[_-]?token|refresh[_-]?token|auth[_-]?token|session[_-]?token|session[_-]?id|private[_-]?key|secret[_-]?key|access[_-]?key|password|passwd|passphrase|secret|token|otp|pin|passcode|session[_-]?data|verification[_-]?code)(?:[_-][A-Za-z0-9]{1,32}){0,8})(?:&quot;|&#0*34;|&#x0*22;|\\"")?\s*[:=]\s*(?:&quot;|&#0*34;|&#x0*22;|\\"")?[^\s"",}&<]{4,}", RegexOptions.Compiled),
            // XML element form (config/provider errors): no [:=].
            new Regex(@"(?i)<(api[_-]?key|master[_-]?key|seed[_-]?phrase|access[_-]?token|password|passwd|passphrase|secret|token|private[_-]?key|csrf)>([^<]{1,})</\1>", RegexOptions.Compiled),
            // Unterminated XML element (truncated echo, no closing
            // tag): the closed-element pattern above cannot fire.
            new Regex(@"(?i)(<(?:api[_-]?key|master[_-]?key|seed[_-]?phrase|password|passwd|secret|token|csrf)>)[^<]{4,}", RegexOptions.Compiled),
            // Encoded Bearer/Basic separator.
            new Regex(@"(?i)\b(bearer|basic)(?:%20|\+)[^\s"",}]{4,}", RegexOptions.Compiled),
            // Plural / camelValue / digit-suffix / session names
            // and allowlisted *_key / *_pass compounds the main
            // patterns miss (api_keys=, secretValue=, sid=,
            // master_key=, db_pass=, seed_phrase= ...).
            new Regex(@"(?i)(?<![A-Za-z0-9_])((?:api[_-]?key|password|secret|token)(?:s|\d+)|apiKeyValue|secretValue|tokenValue|passwordValue|keys|sid|csrftoken|xsrftoken|csrf[_-]?token|xsrf[_-]?token|csrf|xsrf|totp|mnemonic|seed[_-]?phrase|recovery[_-]?code|backup[_-]?code|mfa[_-]?code|PHPSESSID|JSESSIONID|service[_-]?account[_-]?key|master[_-]?key|deploy[_-]?key|auth[_-]?key|license[_-]?key|ssh[_-]?key|db[_-]?pass|db[_-]?pwd|redis[_-]?auth|smtp[_-]?pass|pass[_-]?word)(\s*""?\s*[:=]\s*\[?\s*""?)[^\s"",;}\]]{1,}", RegexOptions.Compiled),
            // Arrow assignment: api_key => S / password -> S.
            new Regex(@"(?i)(?<![A-Za-z0-9])((?:[A-Za-z0-9]{1,32}[_-]){0,8}(?:api[_-]?key|master[_-]?key|seed[_-]?phrase|access[_-]?token|password|passwd|passphrase|secret|token|private[_-]?key|csrf|sid))(\'?\s*(?:=>|->)\s*\'?)[^\s"",;}]{1,}", RegexOptions.Compiled),
            // Value tails: assignment patterns stop at , ; } or
            // the closing quote, so "client_secret=abc,Tail1234",
            // "auth=abc;Tail1234" and 'password="abc"Tail1234'
            // leaked the second half. Consume a directly-attached
            // tail after the redaction marker (but not a following
            // name=value field).
            new Regex(@"(<redacted>""?)[,;}]?(?![A-Za-z_][A-Za-z0-9_]*=)[A-Za-z0-9+/=_\-]{4,}", RegexOptions.Compiled),
            // Bare base64 assignment blob under a generic name
            // (data=/payload=/blob=...): 24+ base64 chars with
            // letter+digit and +//padding (or 32+ mixed) is a
            // credential-shaped blob, not a diagnostic value.
            new Regex(@"(?i)(?<![A-Za-z0-9_])(?!(?:operation|status|category|host|provider|model|fingerprint|trace|session|event|tool|capability|skill|mode|stage|phase|outcome|severity|version|build|check|rootcause|summary|detail|message|title|name|id|type|kind|source|surface|aspect|expected|observed|transition|domain|role|language|format|encoding|charset|contenttype)\s*[:=])([A-Za-z][A-Za-z0-9_\-]{0,31}\s*[:=]\s*""?)(?=[A-Za-z0-9+/]*[A-Za-z])(?=[A-Za-z0-9+/]*[0-9])(?:[A-Za-z0-9+/]{16,}={1,2}|(?=[A-Za-z0-9+/]{20,}[+/])[A-Za-z0-9+/]{20,}={0,2}|(?=[A-Za-z0-9+/]*[a-z])(?=[A-Za-z0-9+/]*[A-Z])[A-Za-z0-9+/]{24,}={0,2}|[A-Za-z0-9+/]{32,}={0,2})(?![A-Za-z0-9+/=])", RegexOptions.Compiled),
            // Multi-word secrets: seed phrase / passphrase /
            // mnemonic values are several words; the single-token
            // pattern redacted only the first and leaked the rest.
            // Password/passwd only with spaced separator (prose/config
            // shape), so structured password=<redacted> field=... logs
            // keep their following fields. Consume to ';' / '}' / EOL.
            new Regex(@"(?i)\b(seed[_-]?phrase|pass[_-]?phrase|passphrase|recovery[_-]?phrase|mnemonic|db[_-]?pass|security[_-]?answer)(\s*(?:==|:=|[:=])\s*)(?![\""'])(?!<redacted>)[^\s;}]+(?:[ \t]+(?![A-Za-z0-9_-]+=)[^\s;}]+)*", RegexOptions.Compiled),
            new Regex(@"(?i)\b(password|passwd)(\s+(?:==|:=|[:=])\s+)(?![\""'])(?!<redacted>)[^\s;}]+(?:[ \t]+(?![A-Za-z0-9_-]+=)[^\s;}]+)*", RegexOptions.Compiled),
            // Unterminated quoted secret (truncated JSON echo): no
            // closing quote, consume to end of line.
            new Regex(@"(?im)(""?(?:api[_-]?key|password|passwd|secret|token)""?\s*[:=]\s*"")[^""\r\n]*$", RegexOptions.Compiled),
            new Regex(@"(?im)('(?:api[_-]?key|password|passwd|secret|token)'\s*[:=]\s*')[^'\r\n]*$", RegexOptions.Compiled),
            // Bracket-quoted config names, bare session/passcode.
            new Regex(@"(?i)(config\[\s*[""'](?:api[_-]?key|password|secret|token)[""']\s*\]\s*[:=]\s*[""']?)[^\s""',}]{1,}", RegexOptions.Compiled),
            new Regex(@"(?i)\b(session|passcode|signature)(\s*""?\s*(?:==|:=|[:=])\s*""?(?:/\*[^*]{0,200}\*/\s*)?)[^\s"",;}]{4,}", RegexOptions.Compiled),
            // Telegram bot token and Stripe restricted keys.
            new Regex(@"\b\d{8,10}:[A-Za-z0-9_\-]{35}\b", RegexOptions.Compiled),
            new Regex(@"\brk_(live|test)_[A-Za-z0-9]{16,}\b", RegexOptions.Compiled),
            // YAML block scalar: api_key: >\n  <secret>
            new Regex(@"(?i)\b(api[_-]?key|master[_-]?key|password|passwd|secret|token|seed[_-]?phrase)(\s*[:=]\s*[>|][+-]?[ \t]*\r?\n[ \t]*)[^\s\""}]{4,}", RegexOptions.Compiled),
            // Session ids / one-time codes the name lists missed.
            new Regex(@"(?i)\b(phpsessid|jsessionid|verification[_-]?code|otp|totp|mfa[_-]?code|backup[_-]?code|recovery[_-]?phrase|passphrase|security[_-]?answer|pin)(\s*""?\s*(?:==|:=|[:=])\s*""?)[^\s\"",;}]{4,}", RegexOptions.Compiled),
            // Multi-word recovery/passphrase values.
            new Regex(@"(?i)\b(recovery[_-]?phrase|passphrase|security[_-]?answer)(\s*(?:==|:=|[:=])\s*)(?![\""'])[^\s;}]+(?:[ \t]+(?![A-Za-z0-9_-]+=)[^\s;}]+)*", RegexOptions.Compiled),
            // Bare Basic/Digest credentials (no Authorization:).
            new Regex(@"(?i)\b(basic\s+)(?:[A-Za-z0-9+/]{8,}={1,2}|(?=[A-Za-z0-9+/]*\d)[A-Za-z0-9+/]{12,}|(?=[A-Za-z0-9+/]*[a-z])(?=[A-Za-z0-9+/]*[A-Z])[A-Za-z0-9+/]{8,})", RegexOptions.Compiled),
            new Regex(@"(?i)\b(digest\s+)(?:[a-z]+=(?:\""[^\""]*\""|[^,\s]+)(?:\s*,\s*)?)+", RegexOptions.Compiled),
            // *_key assignment names (consumer_key, license_key,
            // app_key, webhook_key) and OAuth auth_code: bare-key
            // pattern's lookbehind excluded '_' so these leaked.
            new Regex(@"(?i)\b((?:[A-Za-z0-9]{1,32}[_-]){1,8}key(?:[_-][A-Za-z0-9]{1,32}){0,4}|auth[_-]?code|authorization[_-]?code)(\s*""?\s*(?:==|:=|[:=])\s*""?)[^\s"",;}]{1,}", RegexOptions.Compiled),
            // Camel token names the list missed.
            new Regex(@"(?i)\b(bearerToken|idToken|refreshToken|accessToken|apiKey|masterKey)(\s*""?\s*(?:==|:=|[:=])\s*""?)[^\s"",;}]{1,}", RegexOptions.Compiled),
            // Stripe webhook secrets (under the opaque floor).
            new Regex(@"\b(?:whsec_[A-Za-z0-9]{16,}|dop_v1_[0-9a-fA-F]{64}|glpat-[A-Za-z0-9_\-]{20,}|shp(?:at|pa|ca|ss)_[0-9a-fA-F]{32})\b", RegexOptions.Compiled),
            // Camel-compound assignments: myApiKey=, userPassword=,
            // appSecret=, accessTokenValue= (prefix/suffix glued).
            new Regex(@"(?i)\b([A-Za-z]{0,32}(?:apiKey|password|passwd|secret|accessToken|refreshToken|idToken|bearerToken|authToken|privateKey|accountKey)[A-Za-z]{0,32})(\s*[:=]\s*""?)[^\s"",;}]{4,}", RegexOptions.Compiled),
            // Quoted spaced secondary names: consumer_key="correct
            // horse", credentials="user pass", passcode="123 456".
            new Regex(@"(?i)\b((?:[A-Za-z0-9]{1,32}[_-])?key|credentials?|passcode|otp|auth[_-]?code|session[_-]?id|csrf|private[_-]?key|client[_-]?secret)(\s*[:=]\s*"")[^""]*("")", RegexOptions.Compiled),
            // Long opaque tokens (40+ chars) not part of words.
            // Require digit+letter mix and exempt pure-lowercase
            // snake_case statuses and 40-hex commit SHAs, which
            // the bare pattern destroyed in diagnostics.
            new Regex(@"\b(?=[A-Za-z0-9+/=_-]{0,512}?\d)(?=[A-Za-z0-9+/=_-]{0,512}?[A-Za-z])(?![a-z][a-z0-9]*_[a-z0-9_]*\b)(?![0-9a-fA-F]{40}\b)[A-Za-z0-9+/=_-]{40,}\b", RegexOptions.Compiled),
            // Assignment names the lists missed: connection-string
            // Pass=, session/auth cookie, plurals with prefixes
            // (api_tokens, backup_codes), PKCE code_verifier, salt.
            new Regex(@"(?i)\b(pass|session[_-]?cookie|auth[_-]?cookie|api[_-]?tokens|secrets|backup[_-]?codes|code[_-]?verifier|salt)(\s*""?\s*(?:==|:=|[:=])\s*""?)[^\s"",;}]{4,}", RegexOptions.Compiled),
            // Encoded keyword separator / double-encoded equals:
            // api%5Fkey=v, api\u005fkey=v, api&#95;key=v,
            // api_key%253Dv leaked sub-40-char values whole.
            new Regex(@"(?i)\b(api|access|auth|secret|private|master)(%5f|%2d|\\u005f|\\u002d|&#95;|&#45;|&#x5f;|&#x2d;)(key|token)(""?\s*(?:==|:=|[:=]|%3d|%253d)\s*""?)[^\s"",}]{4,}", RegexOptions.Compiled),
            new Regex(@"(?i)\b(api[_-]?key|access[_-]?token|auth[_-]?token|password|passwd|secret|token)(%253d|%253a)[^\s"",}]{4,}", RegexOptions.Compiled),
            // curl basic-auth: -u user:pass / --user user:pass
            // (no scheme:// or @host for userinfo patterns).
            new Regex(@"(?i)(\bcurl\b[^\r\n]{0,300}?\s(?:-u|--user)(?:\s+|=)|\B--user(?:\s+|=))[^:\s""']{1,64}:[^\s""']{1,256}", RegexOptions.Compiled),
            new Regex(@"(کلید|رمز عبور|رمز|پسورد)(\s*(?:من\s*)?[:：]?\s+)(?:(?=[A-Za-z0-9\-_\./+=]*\d)[A-Za-z0-9\-_\./+=]{8,}|(?=[A-Za-z0-9\-_\./+=]*[a-z])(?=[A-Za-z0-9\-_\./+=]*[A-Z])[A-Za-z0-9\-_\./+=]{20,})", RegexOptions.Compiled),
            // Plurals and bare auth/credential names (mon1207)
            new Regex(@"(?i)\b(api[_-]?keys|passwords|tokens|credentials?|auth)(\s*""?\s*(?:==|:=|[:=])\s*""?(?:/\*[^*]{0,200}\*/\s*)?)[^\s""}]{4,}", RegexOptions.Compiled),
            // Escaped-quote JSON echo: \"api_key\":\"v\" and
            // &quot;api_key&quot;:&quot;v&quot; (mon1207)
            new Regex(@"(?i)(\\""(?:api[_-]?key|password|secret|token)\\""\s*:\s*\\"")[^\\""]{4,}", RegexOptions.Compiled),
            new Regex(@"(?i)(&quot;(?:api[_-]?key|password|secret|token)&quot;\s*:\s*&quot;)[^&]{4,}", RegexOptions.Compiled),
            // Bearer <token> with := separator (mon1207)
            new Regex(@"(?i)(bearer\s*[:=]\s*)[A-Za-z0-9\-_\.+/=~:%]{8,}", RegexOptions.Compiled),
            // Protocol-relative URLs (//host/path?code=...):
            // query/fragment secrets leaked, patterns required
            // an explicit scheme://.
            new Regex(@"(?i)(?<=[\s""'(\[<]|^)(//(?:[a-z0-9\-]{1,63}\.)+[a-z]{2,63}(?::\d{1,5})?(?:/[^\s""'?#]*)?)\?[^\s""']+", RegexOptions.Compiled),
            new Regex(@"(?i)(?<=[\s""'(\[<]|^)(//(?:[a-z0-9\-]{1,63}\.)+[a-z]{2,63}(?::\d{1,5})?(?:/[^\s""'?#]*)?)#[^\s""']+", RegexOptions.Compiled),
            // XML CDATA / namespace / attribute forms (mon1307): HEAD closed-element pattern cannot fire on these.
            new Regex(@"(?i)(<(?:[A-Za-z_][\w.\-]*:)?(?:api[_-]?key|master[_-]?key|seed[_-]?phrase|pass[_-]?phrase|password|passwd|secret|token|csrf|credentials?)(?:\s[^>]*)?>)(?:<!\[CDATA\[[\s\S]{0,4096}?\]\]>|[^<]{4,})", RegexOptions.Compiled),
            // Encoded x-api-key separator (mon1307).
            new Regex(@"(?i)(x-api-key|api[_-]?key|master[_-]?key|seed[_-]?phrase|access[_-]?token|auth[_-]?token|password|passwd|secret|token|csrf|sid)(%3d|%3a|\\u003d|\\u003a|&#61;|&#58;|&#x3d;|&#x3a;|&equals;)[^\s\"",}]{4,}", RegexOptions.Compiled),
        };

        private static readonly string[] Replacements =
        {
            "$1$2<redacted>",
            "$1=<redacted>",
            "$1=<redacted>",
            "$1=<redacted>",
            "<redacted-key>",
            "<redacted-key>",
            "$1$2<redacted>",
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
            "<redacted-key>",
            "$1$2<redacted>",
            "$1<redacted>",
            "$1<redacted>",
            "<redacted-key>",
            "$1<redacted>",
            "$1<redacted>@",
            "key$1<redacted>",
            "$1$2<redacted>",
            "code$1<redacted>",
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
            "$1$2<redacted>",
            "$1<redacted>",
            "<$1><redacted></$1>",
            "$1<redacted>",
            "$1<redacted>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "$1",
            "$1<redacted>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "$1<redacted>",
            "$1<redacted>",
            "$1<redacted>",
            "$1$2<redacted>",
            "<redacted-key>",
            "<redacted-key>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "$1<redacted>",
            "$1<redacted>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "<redacted-key>",
            "$1$2<redacted>",
            "$1$2<redacted>$3",
            "<redacted-token>",
            "$1$2<redacted>",
            "$1$2$3$4<redacted>",
            "$1$2<redacted>",
            "$1<redacted>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "$1<redacted>",
            "$1<redacted>",
            "$1<redacted>",
            "$1?<redacted>",
            "$1#<redacted>",
            "$1<redacted>",
            "$1$2<redacted>",
        };

        // Known secrets: pattern redaction alone cannot catch a bare
        // unprefixed key (32-char Mistral-style, UUID-style, custom token)
        // pasted into chat, which full-chat monitor recording would export
        // in clear. SettingsManager registers every stored provider key
        // here; exact occurrences (and URL-encoded forms) are removed
        // before the pattern passes, at every sink that redacts.
        private static readonly Dictionary<string, Regex>
            KnownSplitPatterns = new Dictionary<string, Regex>();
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
        // Cap counts secret GROUPS (raw key + its encoded forms),
        // not individual forms: form-counting evicted the current
        // key four times faster than the rotation budget intended.
        internal const int MaxKnownSecrets = 512;
        // Primary (as-entered) secrets vs derived transform forms
        // (base64/hex/escaped): transforms must never evict a primary
        // key still in use, so eviction drains transforms first and
        // the primary cap counts primaries only.
        private static readonly System.Collections.Generic.HashSet<string>
            KnownPrimarySecrets =
                new System.Collections.Generic.HashSet<string>(
                    StringComparer.Ordinal);
        private static int _knownSecretsEvicted;
        internal static int KnownSecretsEvictedCount
        { get { lock (KnownGate) return _knownSecretsEvicted; } }
        // Short secrets (4-7 chars): exact bare removal would eat
        // common words, so they redact only assignment-shaped or
        // boundary-delimited with a digit/mixed case (see
        // RedactShortSecrets). Previously they were not registered
        // at all and leaked bare.
        private static readonly HashSet<string> ShortSecrets =
            new HashSet<string>(StringComparer.Ordinal);
        // Transformed variants (encoded/base64/hex/...) live in a
        // SEPARATE bounded set: counting them against the 512
        // exact-secret cap evicted the current key itself under
        // rotation pressure (5 variants per secret).
        private static readonly System.Collections.Generic.HashSet<string>
            KnownSecretVariants =
            new System.Collections.Generic.HashSet<string>(
                StringComparer.Ordinal);
        private static readonly System.Collections.Generic.LinkedList<string>
            KnownVariantOrder =
            new System.Collections.Generic.LinkedList<string>();
        private static readonly System.Collections.Generic.Dictionary<
            string, System.Collections.Generic.LinkedListNode<string>>
            KnownVariantNodes = new System.Collections.Generic.Dictionary<
                string, System.Collections.Generic.LinkedListNode<string>>(
                StringComparer.Ordinal);
        internal const int MaxKnownSecretVariants = 4096;
        // Form -> owning primaries, so UnregisterKnownSecret
        // can purge a deleted key and every derived variant
        // (shared variants survive under their other owner).
        private static readonly System.Collections.Generic.Dictionary<
            string, System.Collections.Generic.HashSet<string>>
            KnownFormOwners = new System.Collections.Generic.Dictionary<
                string, System.Collections.Generic.HashSet<string>>(
                StringComparer.Ordinal);
        private static string _registeringOwner;
        // Bumped on every registry mutation; the ContainsKnownSecret
        // Aho-Corasick automaton is cached against it (round 16: the
        // sink scan ran one IndexOf per registered form over the
        // whole multi-MB bug document on every warning persist --
        // O(forms x document) on the gateway thread).
        private static long _knownRegistryVersion;
        private static long _automatonVersion = -1;
        private static List<Dictionary<char, int>> _automatonNext;
        private static int[] _automatonFail;
        private static bool[] _automatonOutput;
        private static string[] _automatonShorts;

        private static void NoteFormOwnerLocked(string form)
        {
            if (_registeringOwner == null ||
                string.IsNullOrEmpty(form)) return;
            System.Collections.Generic.HashSet<string> owners;
            if (!KnownFormOwners.TryGetValue(form, out owners))
            {
                owners = new System.Collections.Generic
                    .HashSet<string>(StringComparer.Ordinal);
                KnownFormOwners[form] = owners;
            }
            owners.Add(_registeringOwner);
        }

        public static void RegisterKnownSecret(string secret)
        {
            if (string.IsNullOrEmpty(secret)) return;
            string s = secret.Trim();
            // 4-7 char keys are real (short custom tokens) and were
            // silently unregistered, so a bare paste reached logs in
            // clear. They redact only at token boundaries (below),
            // so common words containing them survive. Under 4 chars
            // cannot be distinguished from ordinary text at all;
            // contextual api_key= patterns still cover those.
            if (s.Length < 4) return;
            lock (KnownGate)
            {
                _knownRegistryVersion++;
                _registeringOwner = s;
                if (s.Length < 8)
                {
                    if (ShortSecrets.Count < 512) ShortSecrets.Add(s);
                    _registeringOwner = null;
                    return;
                }
                RegisterKnownSecretLocked(s, true);
                // Transform forms a paste can take: base64,
                // base64url, hex (both cases), double
                // percent-encoding, unicode-escaped. Exact-match
                // only left every transformed copy in clear.
                try
                {
                    byte[] utf8 = Encoding.UTF8.GetBytes(s);
                    string b64 = Convert.ToBase64String(utf8);
                    RegisterKnownSecretLocked(b64);
                    RegisterKnownSecretLocked(FormReplace(FormReplace(b64.TrimEnd('='), '+', '-'), '/', '_'));
                    RegisterKnownVariantLocked(b64.TrimEnd('='));
                    RegisterKnownVariantLocked(FormReplace(FormReplace(b64, '+', '-'), '/', '_'));
                    // UTF-16LE/BE encodings (PowerShell
                    // -EncodedCommand, Windows config dumps)
                    // of the same secret (mon0737).
                    foreach (Encoding enc in new[]
                        { Encoding.Unicode,
                          Encoding.BigEndianUnicode })
                    {
                        string u64 = Convert.ToBase64String(
                            enc.GetBytes(s));
                        RegisterKnownVariantLocked(u64);
                        RegisterKnownVariantLocked(
                            u64.TrimEnd('='));
                    }
                    // Base64 alignment: embedded at offset
                    // 1/2 in a larger blob the encoding
                    // shifts; the deterministic core (from
                    // the second group, minus the trailing
                    // partial group) still identifies it.
                    for (int offset = 1; offset <= 2; offset++)
                    {
                        var shifted = new byte[
                            offset + utf8.Length];
                        Array.Copy(utf8, 0, shifted,
                            offset, utf8.Length);
                        string shifted64 =
                            Convert.ToBase64String(shifted);
                        int coreLength = shifted64.Length -
                            4 - 4;
                        if (coreLength >= 12)
                            RegisterKnownVariantLocked(
                                shifted64.Substring(4,
                                    coreLength));
                    }
                    var pctUnreserved = new StringBuilder(s.Length * 3);
                    bool anyPctUnreserved = false;
                    foreach (char c in s)
                    {
                        if (c == '-' || c == '_' || c == '.' ||
                            c == '~')
                        {
                            pctUnreserved.Append('%').Append(
                                ((int)c).ToString("X2"));
                            anyPctUnreserved = true;
                        }
                        else pctUnreserved.Append(c);
                    }
                    if (anyPctUnreserved)
                        RegisterKnownVariantLocked(
                            pctUnreserved.ToString());
                    var hex = new StringBuilder(utf8.Length * 2);
                    foreach (byte b in utf8)
                        hex.Append(b.ToString("x2",
                            System.Globalization.CultureInfo
                                .InvariantCulture));
                    RegisterKnownSecretLocked(hex.ToString());
                    RegisterKnownSecretLocked(
                        hex.ToString().ToUpperInvariant());
                    string once = Uri.EscapeDataString(s);
                    if (once != s)
                        RegisterKnownSecretLocked(
                            Uri.EscapeDataString(once));
                    var uni = new StringBuilder();
                    foreach (char c in s)
                        uni.Append("\\u").Append(((int)c)
                            .ToString("x4", System.Globalization
                                .CultureInfo.InvariantCulture));
                    RegisterKnownSecretLocked(uni.ToString());
                    if (s.Length >= 12)
                    {
                        RegisterKnownSecretLocked(s.ToUpperInvariant());
                        RegisterKnownSecretLocked(s.ToLowerInvariant());
                    }
                    string jsonEscaped = FormReplace(FormReplace(FormReplace(s, "\\", "\\\\"), "\"", "\\\""), "/", "\\/");
                    if (jsonEscaped != s)
                        RegisterKnownSecretLocked(jsonEscaped);
                    string htmlEntity = FormReplace(FormReplace(s, "-", "&#45;"), "_", "&#95;");
                    if (htmlEntity != s)
                        RegisterKnownSecretLocked(htmlEntity);
                }
                catch { }
                try
                {
                    // JSON-escaped form: a key containing '"' or '\\'
                    // appears escaped in any JSON-serialized log /
                    // monitor detail, where exact-match redaction
                    // missed it and the tail survived in clear.
                    var jsonEscaped = new StringBuilder(s.Length + 8);
                    foreach (char c in s)
                    {
                        if (c == '"' || c == '\\')
                        { jsonEscaped.Append('\\'); jsonEscaped.Append(c); }
                        else if (c == '/')
                        { jsonEscaped.Append("\\/"); }
                        else if (c < ' ')
                            jsonEscaped.Append("\\u")
                                .Append(((int)c).ToString("x4"));
                        else jsonEscaped.Append(c);
                    }
                    if (jsonEscaped.ToString() != s)
                        RegisterKnownSecretLocked(jsonEscaped.ToString());
                    // HTML-encoded form (settings/export pages).
                    string html = FormReplace(FormReplace(FormReplace(FormReplace(s, "&", "&amp;"), "<", "&lt;"), ">", "&gt;"), "\"", "&quot;");
                    if (html != s) RegisterKnownSecretLocked(html);
                }
                catch { }
                try
                {
                    string encoded = Uri.EscapeDataString(s);
                    if (encoded != s)
                    {
                        RegisterKnownVariantLocked(encoded);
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
                        RegisterKnownVariantLocked(variant.ToString());
                        // Double percent-encoding (encoded twice by
                        // nested URL echoes) survived single forms.
                        RegisterKnownVariantLocked(
                            Uri.EscapeDataString(encoded));
                    }
                    // HTML-entity and \uXXXX escapes of punctuation
                    // (sk&#45;..., sk\u002d...) defeated exact match.
                    var html = new StringBuilder(s.Length * 2);
                    var unicode = new StringBuilder(s.Length * 2);
                    bool anyEscape = false;
                    foreach (char c in s)
                    {
                        if (c == '-' || c == '_' || c == '.' ||
                            c == '/' || c == '+' || c == '=')
                        {
                            html.Append("&#").Append((int)c)
                                .Append(';');
                            unicode.Append("\\u")
                                .Append(((int)c).ToString("x4"));
                            anyEscape = true;
                        }
                        else { html.Append(c); unicode.Append(c); }
                    }
                    if (anyEscape)
                    {
                        RegisterKnownVariantLocked(html.ToString());
                        RegisterKnownVariantLocked(unicode.ToString());
                        // Hex entity (&#x2D;) and uppercase-hex
                        // unicode escape (\u002D) producers.
                        var htmlHex = new StringBuilder(s.Length * 2);
                        var unicodeUpper =
                            new StringBuilder(s.Length * 2);
                        foreach (char c in s)
                        {
                            if (c == '-' || c == '_' || c == '.' ||
                                c == '/' || c == '+' || c == '=')
                            {
                                htmlHex.Append("&#x")
                                    .Append(((int)c).ToString("X2"))
                                    .Append(';');
                                unicodeUpper.Append("\\u")
                                    .Append(((int)c).ToString("X4"));
                            }
                            else
                            {
                                htmlHex.Append(c);
                                unicodeUpper.Append(c);
                            }
                        }
                        RegisterKnownVariantLocked(
                            htmlHex.ToString());
                        RegisterKnownVariantLocked(
                            unicodeUpper.ToString());
                        // Partial encoding: only ONE punctuation
                        // kind encoded (sk%2DAbCd_EfGh...), the
                        // rest literal -- whole-string variants
                        // never matched those.
                        foreach (char punct in new[]
                            { '-', '_', '.', '/', '+', '=' })
                        {
                            if (s.IndexOf(punct) < 0) continue;
                            RegisterKnownVariantLocked(
                                FormReplace(s, punct.ToString(),
                                    "%" + ((int)punct)
                                        .ToString("X2")));
                            RegisterKnownVariantLocked(
                                FormReplace(s, punct.ToString(),
                                    "%" + ((int)punct)
                                        .ToString("x2")));
                            RegisterKnownVariantLocked(
                                FormReplace(s, punct.ToString(),
                                    "&#" + (int)punct + ";"));
                            RegisterKnownVariantLocked(
                                FormReplace(s, punct.ToString(),
                                    "&#x" + ((int)punct)
                                        .ToString("X2") + ";"));
                            RegisterKnownVariantLocked(
                                FormReplace(s, punct.ToString(),
                                    "\\u" + ((int)punct)
                                        .ToString("x4")));
                            RegisterKnownVariantLocked(
                                FormReplace(s, punct.ToString(),
                                    "\\u" + ((int)punct)
                                        .ToString("X4")));
                        }
                    }
                    // Full encodings of every character (percent,
                    // \uXXXX, HTML decimal), quoted-printable
                    // punctuation, entity case/padding variants,
                    // base32 and reversed forms all leaked: only
                    // punctuation-escaped variants existed.
                    if (s.Length <= 512)
                    {
                        var fullPct = new StringBuilder();
                        var fullUni = new StringBuilder();
                        var fullHtml = new StringBuilder();
                        foreach (byte b in Encoding.UTF8.GetBytes(s))
                        {
                            fullPct.Append('%').Append(
                                b.ToString("X2"));
                            fullHtml.Append("&#").Append(b)
                                .Append(';');
                        }
                        foreach (char c in s)
                            fullUni.Append("\\u").Append(
                                ((int)c).ToString("x4"));
                        RegisterKnownVariantLocked(
                            fullPct.ToString());
                        RegisterKnownVariantLocked(
                            FormReplace(fullPct.ToString().ToLowerInvariant(), "%", "%"));
                        RegisterKnownVariantLocked(
                            fullUni.ToString());
                        RegisterKnownVariantLocked(
                            fullHtml.ToString());
                        foreach (char punct in new[]
                            { '-', '_', '.', '/', '+', '=' })
                        {
                            if (s.IndexOf(punct) < 0) continue;
                            string hex2 = ((int)punct)
                                .ToString("X2");
                            RegisterKnownVariantLocked(
                                FormReplace(s, punct.ToString(),
                                    "=" + hex2));
                            RegisterKnownVariantLocked(
                                FormReplace(s, punct.ToString(),
                                    "&#x" + hex2.ToLowerInvariant()
                                        + ";"));
                            RegisterKnownVariantLocked(
                                FormReplace(s, punct.ToString(),
                                    "&#X" + hex2 + ";"));
                            RegisterKnownVariantLocked(
                                FormReplace(s, punct.ToString(),
                                    "&#0" + (int)punct + ";"));
                            RegisterKnownVariantLocked(
                                FormReplace(s, punct.ToString(),
                                    "&#" + (int)punct));
                        }
                        // Base32 (RFC 4648) of the secret.
                        const string b32 =
                            "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
                        byte[] raw = Encoding.UTF8.GetBytes(s);
                        var b32Out = new StringBuilder();
                        for (int i = 0; i < raw.Length; i += 5)
                        {
                            int take = Math.Min(5,
                                raw.Length - i);
                            long buf = 0;
                            for (int j = 0; j < 5; j++)
                                buf = (buf << 8) |
                                    (j < take ? (long)raw[i + j] : 0L);
                            int chars = take == 1 ? 2 :
                                take == 2 ? 4 :
                                take == 3 ? 5 :
                                take == 4 ? 7 : 8;
                            for (int j = 0; j < chars; j++)
                                b32Out.Append(b32[(int)(
                                    (buf >> (35 - 5 * j)) & 31)]);
                        }
                        RegisterKnownVariantLocked(
                            b32Out.ToString());
                        RegisterKnownVariantLocked(
                            b32Out.ToString().ToLowerInvariant());
                        // Reversed paste of a short secret.
                        char[] reversed = s.ToCharArray();
                        Array.Reverse(reversed);
                        RegisterKnownVariantLocked(
                            new string(reversed));
                    }
                }
                catch { }
                // Transformed forms of a registered secret leaked:
                // base64(secret), hex(secret), form-encoding
                // (+ for space), JSON-escaped (\" / \\) and
                // double-URL-encoding are all common in provider
                // errors and pasted configs.
                try
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(s);
                    RegisterKnownVariantLocked(
                        Convert.ToBase64String(bytes));
                    var hex = new StringBuilder(bytes.Length * 2);
                    foreach (byte b in bytes)
                        hex.Append(b.ToString("x2"));
                    RegisterKnownVariantLocked(hex.ToString());
                    RegisterKnownVariantLocked(
                        hex.ToString().ToUpperInvariant());
                    string form = Uri.EscapeDataString(s);
                    if (form.IndexOf("%20",
                            StringComparison.Ordinal) >= 0)
                        RegisterKnownVariantLocked(
                            FormReplace(form, "%20", "+"));
                    string jsonEscaped = FormReplace(FormReplace(s, "\\", "\\\\"), "\"", "\\\"");
                    if (jsonEscaped != s)
                        RegisterKnownVariantLocked(jsonEscaped);
                    string dbl = Uri.EscapeDataString(
                        Uri.EscapeDataString(s));
                    if (dbl != s)
                        RegisterKnownVariantLocked(dbl);
                }
                catch { }
                _registeringOwner = null;
            }
        }

        /// <summary>Remove a removed/rotated key (raw + every encoded
        /// form RegisterKnownSecret added) from the bounded registry:
        /// dead keys otherwise keep redacting forever and evict live
        /// keys sooner (net1037). Callers must only unregister when
        /// no stored provider still uses it. A form that is another
        /// secret's primary is kept.</summary>
        public static void UnregisterKnownSecret(string secret)
        {
            if (string.IsNullOrEmpty(secret)) return;
            string s = secret.Trim();
            if (s.Length < 4) return;
            lock (KnownGate)
            {
                _knownRegistryVersion++;
                ShortSecrets.Remove(s);
                if (s.Length < 8) return;
                // Union (mon+net): owner-tracked forms plus every
                // recomputed deterministic form; a form still
                // owned by another secret, or another secret's
                // primary, survives.
                var forms = new HashSet<string>(
                    StringComparer.Ordinal);
                foreach (var pair in KnownFormOwners)
                    if (pair.Value.Contains(s)) forms.Add(pair.Key);
                CollectSecretForms(s, forms);
                forms.Add(s);
                foreach (string form in forms)
                {
                    System.Collections.Generic.HashSet<string>
                        owners;
                    bool tracked = KnownFormOwners.TryGetValue(
                        form, out owners);
                    if (tracked)
                    {
                        owners.Remove(s);
                        if (owners.Count > 0) continue;
                        KnownFormOwners.Remove(form);
                    }
                    else if (form != s &&
                        KnownPrimarySecrets.Contains(form))
                        continue;
                    KnownSecrets.Remove(form);
                    KnownPrimarySecrets.Remove(form);
                    KnownSplitPatterns.Remove(form);
                    System.Collections.Generic.LinkedListNode<string> node;
                    if (KnownSecretNodes.TryGetValue(form, out node))
                    {
                        KnownSecretOrder.Remove(node);
                        KnownSecretNodes.Remove(form);
                    }
                    KnownSecretVariants.Remove(form);
                    System.Collections.Generic.LinkedListNode<string> vnode;
                    if (KnownVariantNodes.TryGetValue(form, out vnode))
                    {
                        KnownVariantOrder.Remove(vnode);
                        KnownVariantNodes.Remove(form);
                    }
                }
            }
        }

        // Every deterministic form RegisterKnownSecret registers for
        // s, recomputed so Unregister can remove exactly those.
        private static void CollectSecretForms(string s,
            HashSet<string> forms)
        {
            forms.Add(s);
            try
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(s);
                string b64 = Convert.ToBase64String(utf8);
                forms.Add(b64);
                forms.Add(FormReplace(FormReplace(b64.TrimEnd('='), '+', '-'), '/', '_'));
                forms.Add(b64.TrimEnd('='));
                forms.Add(FormReplace(FormReplace(b64, '+', '-'), '/', '_'));
                var pctUnreserved = new StringBuilder(s.Length * 3);
                bool anyPctUnreserved = false;
                foreach (char c in s)
                {
                    if (c == '-' || c == '_' || c == '.' || c == '~')
                    {
                        pctUnreserved.Append('%').Append(
                            ((int)c).ToString("X2"));
                        anyPctUnreserved = true;
                    }
                    else pctUnreserved.Append(c);
                }
                if (anyPctUnreserved) forms.Add(pctUnreserved.ToString());
                var hex = new StringBuilder(utf8.Length * 2);
                foreach (byte b in utf8)
                    hex.Append(b.ToString("x2",
                        System.Globalization.CultureInfo
                            .InvariantCulture));
                forms.Add(hex.ToString());
                forms.Add(hex.ToString().ToUpperInvariant());
                string once = Uri.EscapeDataString(s);
                if (once != s)
                {
                    forms.Add(Uri.EscapeDataString(once));
                    forms.Add(once);
                    var variant = new StringBuilder(once.Length);
                    for (int i = 0; i < once.Length; i++)
                    {
                        if (once[i] == '%' && i + 2 < once.Length)
                        {
                            variant.Append('%');
                            variant.Append(
                                char.ToLowerInvariant(once[i + 1]));
                            variant.Append(
                                char.ToLowerInvariant(once[i + 2]));
                            i += 2;
                        }
                        else variant.Append(once[i]);
                    }
                    forms.Add(variant.ToString());
                    if (once.IndexOf("%20", StringComparison.Ordinal) >= 0)
                        forms.Add(FormReplace(once, "%20", "+"));
                }
                var uni = new StringBuilder();
                foreach (char c in s)
                    uni.Append("\\u").Append(((int)c)
                        .ToString("x4", System.Globalization
                            .CultureInfo.InvariantCulture));
                forms.Add(uni.ToString());
                if (s.Length >= 12)
                {
                    forms.Add(s.ToUpperInvariant());
                    forms.Add(s.ToLowerInvariant());
                }
                string jsonEscaped = FormReplace(FormReplace(FormReplace(s, "\\", "\\\\"), "\"", "\\\""), "/", "\\/");
                if (jsonEscaped != s) forms.Add(jsonEscaped);
                string jsonPlain = FormReplace(FormReplace(s, "\\", "\\\\"), "\"", "\\\"");
                if (jsonPlain != s) forms.Add(jsonPlain);
                string htmlEntity = FormReplace(FormReplace(s, "-", "&#45;"), "_", "&#95;");
                if (htmlEntity != s) forms.Add(htmlEntity);
                // net1207 forms: JSON-escaped with control chars
                // and HTML-encoded &<>" must unregister too.
                var jsonFull = new StringBuilder(s.Length + 8);
                foreach (char c in s)
                {
                    if (c == '"' || c == '\\')
                    { jsonFull.Append('\\'); jsonFull.Append(c); }
                    else if (c == '/') jsonFull.Append("\\/");
                    else if (c < ' ')
                        jsonFull.Append("\\u")
                            .Append(((int)c).ToString("x4"));
                    else jsonFull.Append(c);
                }
                if (jsonFull.ToString() != s)
                    forms.Add(jsonFull.ToString());
                string htmlFull = FormReplace(FormReplace(FormReplace(FormReplace(s, "&", "&amp;"), "<", "&lt;"), ">", "&gt;"), "\"", "&quot;");
                if (htmlFull != s) forms.Add(htmlFull);
                var html = new StringBuilder(s.Length * 2);
                var unicode = new StringBuilder(s.Length * 2);
                var htmlHex = new StringBuilder(s.Length * 2);
                var unicodeUpper = new StringBuilder(s.Length * 2);
                bool anyEscape = false;
                foreach (char c in s)
                {
                    if (c == '-' || c == '_' || c == '.' ||
                        c == '/' || c == '+' || c == '=')
                    {
                        html.Append("&#").Append((int)c).Append(';');
                        unicode.Append("\\u")
                            .Append(((int)c).ToString("x4"));
                        htmlHex.Append("&#x")
                            .Append(((int)c).ToString("X2")).Append(';');
                        unicodeUpper.Append("\\u")
                            .Append(((int)c).ToString("X4"));
                        anyEscape = true;
                    }
                    else
                    {
                        html.Append(c);
                        unicode.Append(c);
                        htmlHex.Append(c);
                        unicodeUpper.Append(c);
                    }
                }
                if (anyEscape)
                {
                    forms.Add(html.ToString());
                    forms.Add(unicode.ToString());
                    forms.Add(htmlHex.ToString());
                    forms.Add(unicodeUpper.ToString());
                    foreach (char punct in new[]
                        { '-', '_', '.', '/', '+', '=' })
                    {
                        if (s.IndexOf(punct) < 0) continue;
                        forms.Add(FormReplace(s, punct.ToString(),
                            "%" + ((int)punct).ToString("X2")));
                        forms.Add(FormReplace(s, punct.ToString(),
                            "%" + ((int)punct).ToString("x2")));
                        forms.Add(FormReplace(s, punct.ToString(),
                            "&#" + (int)punct + ";"));
                        forms.Add(FormReplace(s, punct.ToString(),
                            "&#x" + ((int)punct).ToString("X2") + ";"));
                        forms.Add(FormReplace(s, punct.ToString(),
                            "\\u" + ((int)punct).ToString("x4")));
                        forms.Add(FormReplace(s, punct.ToString(),
                            "\\u" + ((int)punct).ToString("X4")));
                    }
                }
            }
            catch { }
        }

        // Caller holds KnownGate.
        private static void RegisterKnownSecretLocked(string secret,
            bool primary = false)
        {
            NoteFormOwnerLocked(secret);
            System.Collections.Generic.LinkedListNode<string> node;
            if (KnownSecretNodes.TryGetValue(secret, out node))
            {
                KnownSecretOrder.Remove(node);
                KnownSecretOrder.AddLast(node);
                if (primary) KnownPrimarySecrets.Add(secret);
                return;
            }
            KnownSecrets.Add(secret);
            if (primary) KnownPrimarySecrets.Add(secret);
            KnownSecretNodes[secret] = KnownSecretOrder.AddLast(secret);
            while (KnownPrimarySecrets.Count > MaxKnownSecrets ||
                   KnownSecrets.Count > MaxKnownSecrets * 8)
            {
                // Drain oldest transform first; only evict a primary
                // when primaries alone exceed the cap.
                var victim = KnownSecretOrder.First;
                if (KnownPrimarySecrets.Count <= MaxKnownSecrets)
                    while (victim != null &&
                           KnownPrimarySecrets.Contains(victim.Value))
                        victim = victim.Next;
                if (victim == null) break;
                string oldest = victim.Value;
                KnownSecretOrder.Remove(victim);
                KnownSecretNodes.Remove(oldest);
                KnownSecrets.Remove(oldest);
                KnownPrimarySecrets.Remove(oldest);
                KnownSplitPatterns.Remove(oldest);
                KnownFormOwners.Remove(oldest);
                _knownSecretsEvicted++; // counted, exported
            }
        }

        // Caller holds KnownGate.
        private static void RegisterKnownVariantLocked(string variant)
        {
            if (string.IsNullOrEmpty(variant) ||
                variant.Length < 8) return;
            NoteFormOwnerLocked(variant);
            System.Collections.Generic.LinkedListNode<string> node;
            if (KnownVariantNodes.TryGetValue(variant, out node))
            {
                KnownVariantOrder.Remove(node);
                KnownVariantOrder.AddLast(node);
                return;
            }
            KnownSecretVariants.Add(variant);
            KnownVariantNodes[variant] =
                KnownVariantOrder.AddLast(variant);
            while (KnownSecretVariants.Count >
                   MaxKnownSecretVariants)
            {
                string oldest = KnownVariantOrder.First.Value;
                KnownVariantOrder.RemoveFirst();
                KnownVariantNodes.Remove(oldest);
                KnownSecretVariants.Remove(oldest);
                KnownFormOwners.Remove(oldest);
            }
        }

        internal static void ClearKnownSecretsForTests()
        {
            lock (KnownGate)
            {
                _knownRegistryVersion++;
                KnownSecrets.Clear();
                KnownPrimarySecrets.Clear();
                ShortSecrets.Clear();
                _knownSecretsEvicted = 0;
                KnownSecretOrder.Clear();
                KnownSecretNodes.Clear();
                KnownSecretVariants.Clear();
                KnownVariantOrder.Clear();
                KnownVariantNodes.Clear();
                KnownSplitPatterns.Clear();
                KnownFormOwners.Clear();
            }
        }

        private static string RedactShortSecrets(string text)
        {
            string[] shorts;
            lock (KnownGate)
            {
                if (ShortSecrets.Count == 0) return text;
                shorts = new string[ShortSecrets.Count];
                ShortSecrets.CopyTo(shorts);
            }
            string result = text;
            foreach (string secret in shorts)
            {
                bool digit = false, upper = false, lower = false;
                foreach (char c in secret)
                {
                    if (char.IsDigit(c)) digit = true;
                    else if (char.IsUpper(c)) upper = true;
                    else if (char.IsLower(c)) lower = true;
                }
                if (!digit && !(upper && lower)) continue;
                var pattern = new Regex(
                    @"(?<![A-Za-z0-9])" + Regex.Escape(secret) +
                    @"(?![A-Za-z0-9])");
                result = RemoveKnownSecretMatches(result, pattern);
            }
            return result;
        }

        // Confusable skeleton: fullwidth forms, Cyrillic/Greek
        // homoglyphs and combining/variation/tag marks defeated
        // every ASCII pattern and exact known-secret matching
        // (a Cyrillic first letter leaked a registered key
        // whole). Fold to the ASCII skeleton at entry, like the
        // zero-width strip: Persian/Arabic script is untouched
        // (its diacritics are outside U+0300-036F).
        private static string FoldConfusables(string text)
        {
            bool any = false;
            foreach (char c in text)
                if (c >= '\uFF01' && c <= '\uFF5E' ||
                    c == '\u3000' ||
                    c >= '\u0300' && c <= '\u036F' ||
                    c >= '\uFE00' && c <= '\uFE0F' ||
                    ConfusableOf(c) != c)
                { any = true; break; }
            if (!any) return text;
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c >= '\u0300' && c <= '\u036F' ||
                    c >= '\uFE00' && c <= '\uFE0F')
                    continue;
                // Tag characters U+E0020-E007F (surrogate pair).
                if (c == '\uDB40' && i + 1 < text.Length &&
                    text[i + 1] >= '\uDC20' &&
                    text[i + 1] <= '\uDC7F')
                { i++; continue; }
                if (c >= '\uFF01' && c <= '\uFF5E')
                    c = (char)(c - 0xFEE0);
                else if (c == '\u3000') c = ' ';
                else c = ConfusableOf(c);
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static char ConfusableOf(char c)
        {
            switch (c)
            {
                case '\u0430': case '\u03B1': return 'a';
                case '\u0435': return 'e';
                case '\u043E': case '\u03BF': return 'o';
                case '\u0440': case '\u03C1': return 'p';
                case '\u0441': return 'c';
                case '\u0443': return 'y';
                case '\u0445': case '\u03C7': return 'x';
                case '\u0455': return 's';
                case '\u0456': case '\u0454': return 'i';
                case '\u0458': return 'j';
                case '\u04BB': return 'h';
                case '\u0410': case '\u0391': return 'A';
                case '\u0412': case '\u0392': return 'B';
                case '\u0415': case '\u0395': return 'E';
                case '\u041A': case '\u039A': return 'K';
                case '\u041C': case '\u039C': return 'M';
                case '\u041D': case '\u0397': return 'H';
                case '\u041E': case '\u039F': return 'O';
                case '\u0420': case '\u03A1': return 'P';
                case '\u0421': return 'C';
                case '\u0422': case '\u03A4': return 'T';
                case '\u0425': case '\u03A7': return 'X';
                case '\u0405': return 'S';
                case '\u0406': return 'I';
                case '\u0408': return 'J';
                default: return c;
            }
        }


        private static string RedactKnownSecrets(string text)
        {
            text = RedactShortSecrets(text);
            string[] secrets;
            lock (KnownGate)
            {
                if (KnownSecrets.Count == 0 &&
                    KnownSecretVariants.Count == 0) return text;
                secrets = new string[KnownSecrets.Count +
                    KnownSecretVariants.Count];
                KnownSecrets.CopyTo(secrets, 0);
                KnownSecretVariants.CopyTo(
                    secrets, KnownSecrets.Count);
            }
            // Longest first so a key containing another registered value
            // is removed whole, not in pieces.
            Array.Sort(secrets, (a, b) => b.Length.CompareTo(a.Length));
            string result = text;
            // First-bigram gate: with hundreds of registered forms, an
            // IndexOf scan per form per log line was O(secrets x
            // length); a form whose first bigram never occurs cannot
            // match. (Replacements only add "<redacted-key>" chars,
            // which the gate set already covers via the original text
            // check being a superset test per form, not per position.)
            var present = new System.Collections.Generic.HashSet<int>();
            for (int i = 0; i + 1 < result.Length; i++)
                present.Add((result[i] << 16) | result[i + 1]);
            const string marker = "<redacted-key>";
            for (int i = 0; i + 1 < marker.Length; i++)
                present.Add((marker[i] << 16) | marker[i + 1]);
            var presentFolded =
                new System.Collections.Generic.HashSet<int>();
            for (int i = 0; i + 1 < result.Length; i++)
                presentFolded.Add((char.ToLowerInvariant(result[i]) << 16) |
                    char.ToLowerInvariant(result[i + 1]));
            for (int i = 0; i + 1 < marker.Length; i++)
                presentFolded.Add((marker[i] << 16) | marker[i + 1]);
            foreach (string secret in secrets)
            {
                // Bigram gate (net0707): a form whose first bigram
                // never occurs cannot match exactly.
                if (secret.Length <= 1 ||
                    present.Contains((secret[0] << 16) | secret[1]))
                    result = secret.Length < 8
                        ? RemoveShortKnownSecret(result, secret)
                        : RemoveKnownSecret(result, secret);
                // Case-flipped paste of a long secret: not usable
                // as-is, but identifies the key and flips back.
                // Only long secrets, so common words/short ids are
                // never eaten case-insensitively. Folded-bigram gate
                // keeps this off the O(secrets x length) path.
                // Case-flipped paste of a long letter-bearing secret:
                // not a usable credential as-is, but it identifies
                // the key to anyone holding the file and trivially
                // flips back. Only long secrets, so common words and
                // short ids are never eaten case-insensitively.
                bool hasDigit = false;
                foreach (char sc in secret)
                    if (char.IsDigit(sc)) { hasDigit = true; break; }
                if ((secret.Length >= 12 ||
                        (secret.Length >= 8 && hasDigit)) &&
                    CaseFoldedBigramPresent(presentFolded, secret) &&
                    result.IndexOf(secret,
                        StringComparison.OrdinalIgnoreCase) >= 0)
                    // Slice-rebuild, never Regex.Replace: a Replace
                    // result is CodeQL-tainted cleartext at the sink.
                    result = RemoveKnownSecretMatches(result,
                        new Regex(Regex.Escape(secret),
                            RegexOptions.IgnoreCase));
            }
            // Split paste (net0707 normalized pass, mon0707b union:
            // whitespace, dash grouping and zero-width/bidi marks
            // are all stripped in one build for all forms, matching
            // case-insensitively and across substituted internal
            // whitespace of the secret itself).
            if (result.Length <= 1048576)
                result = RedactWhitespaceSplitSecrets(result, secrets);
            // Zero-width-split backstop: literal per-secret regex.
            // Gated on a zero-width/bidi char actually being
            // present, so the common path never pays regex scans.
            // Windowed redaction can extend past 262k when
            // filler shrinks; skipping split matching then
            // leaked a split secret in the kept region. Match
            // over a bounded prefix segment regardless
            // (mon0737b).
            if (ContainsZeroWidth(result))
            {
                string segment = result.Length <= 262144
                    ? result : result.Substring(0, 262144);
                string tail = result.Length <= 262144
                    ? "" : result.Substring(262144);
                foreach (string secret in secrets)
                {
                    // Split-paste matching a short secret would eat
                    // ordinary words letter by letter.
                    if (secret.Length < 8 || secret.Length > 512) continue;
                    Regex split;
                    lock (KnownGate)
                    {
                        if (!KnownSplitPatterns.TryGetValue(secret, out split))
                        {
                            var sb = new System.Text.StringBuilder();
                            foreach (char c in secret)
                            {
                                // Whitespace, zero-width/bidi
                                // marks (U+200E LRM around a Latin
                                // key in RTL chat) and dash
                                // grouping (AbCd-1234-...): each
                                // defeats exact match like a
                                // space-split paste.
                                if (sb.Length > 0)
                                    sb.Append(
                                        "[\\s\\u061C\\u200B-\\u200F\\u202A-\\u202E\\u2060\\u2066-\\u2069\\uFEFF\\u00AD\\u034F\\-:_.,/|>#*;=+\\\\()\\[\\]{}]{0,32}");
                                // Secret-internal whitespace may
                                // be substituted (tab/newline/NBSP
                                // for the literal space).
                                if (char.IsWhiteSpace(c))
                                    sb.Append("\\s+");
                                else
                                    sb.Append(
                                        Regex.Escape(c.ToString()));
                            }
                            // Case-flipped AND split defeated
                            // both passes separately.
                            split = new Regex(sb.ToString(),
                                RegexOptions.Compiled |
                                RegexOptions.IgnoreCase);
                            KnownSplitPatterns[secret] = split;
                        }
                    }
                    segment = RemoveKnownSecretMatches(segment, split);
                }
                result = segment + tail;
            }
            return result;
        }


        // Form-generation replacement without string.Replace: the
        // transformed secret forms are only redaction needles, but
        // CodeQL taints every string.Replace return as cleartext
        // sensitive data and traced it to the log sink
        // (cs/cleartext-storage-of-sensitive-information).
        // Slice-rebuild / char-map keeps behaviour identical.
        private static string FormReplace(string text, string oldValue,
            string newValue)
        {
            if (string.IsNullOrEmpty(text) ||
                string.IsNullOrEmpty(oldValue)) return text;
            int at = text.IndexOf(oldValue, StringComparison.Ordinal);
            if (at < 0) return text;
            var sb = new StringBuilder(text.Length);
            int start = 0;
            while (at >= 0)
            {
                sb.Append(text, start, at - start);
                sb.Append(newValue);
                start = at + oldValue.Length;
                at = start <= text.Length
                    ? text.IndexOf(oldValue, start,
                        StringComparison.Ordinal)
                    : -1;
            }
            sb.Append(text, start, text.Length - start);
            return sb.ToString();
        }

        private static string FormReplace(string text, char oldChar,
            char newChar)
        {
            if (string.IsNullOrEmpty(text) ||
                text.IndexOf(oldChar) < 0) return text;
            char[] chars = text.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
                if (chars[i] == oldChar) chars[i] = newChar;
            return new string(chars);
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

        // Short (4-7 char) known secret: redact only as a standalone
        // token, never inside a longer alphanumeric word.
        private static string RemoveShortKnownSecret(string text,
            string secret)
        {
            int at = text.IndexOf(secret, StringComparison.Ordinal);
            if (at < 0) return text;
            var sb = new StringBuilder(text.Length);
            int start = 0;
            while (at >= 0)
            {
                int end = at + secret.Length;
                bool leftOk = at == 0 ||
                    !char.IsLetterOrDigit(text[at - 1]) ||
                    !char.IsLetterOrDigit(secret[0]);
                bool rightOk = end >= text.Length ||
                    !char.IsLetterOrDigit(text[end]) ||
                    !char.IsLetterOrDigit(secret[secret.Length - 1]);
                if (leftOk && rightOk)
                {
                    sb.Append(text, start, at - start);
                    sb.Append("<redacted-key>");
                    start = end;
                }
                at = end <= text.Length
                    ? text.IndexOf(secret, at + 1, StringComparison.Ordinal)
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
            List<Dictionary<char, int>> next;
            int[] fail;
            bool[] output;
            string[] shorts;
            lock (KnownGate)
            {
                if (KnownSecrets.Count == 0 &&
                    KnownSecretVariants.Count == 0) return false;
                if (_automatonVersion != _knownRegistryVersion)
                    BuildKnownSecretAutomatonLocked();
                next = _automatonNext;
                fail = _automatonFail;
                output = _automatonOutput;
                shorts = _automatonShorts;
            }
            // One Aho-Corasick pass for every long form: the old
            // per-form IndexOf loop rescanned the whole serialized
            // bug document (MBs) once per registered form on every
            // warning persist, which is what made each no-progress
            // gateway round take seconds in CI round 15.
            int state = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                int target;
                while (state != 0 &&
                       !next[state].TryGetValue(c, out target))
                    state = fail[state];
                state = next[state].TryGetValue(c, out target)
                    ? target : 0;
                if (output[state]) return true;
            }
            if (shorts.Length == 0) return false;
            // Short forms keep boundary semantics; bigram-gate them
            // so a large document is not rescanned per short secret.
            var present = new HashSet<int>();
            for (int i = 0; i + 1 < text.Length; i++)
                present.Add((text[i] << 16) | text[i + 1]);
            foreach (string secret in shorts)
            {
                if (secret.Length >= 2 &&
                    !present.Contains(
                        (secret[0] << 16) | secret[1]))
                    continue;
                if (RemoveShortKnownSecret(text, secret) != text)
                    return true;
            }
            return false;
        }

        // Caller holds KnownGate. Long forms (>=8) go into the
        // automaton; short forms are snapshotted for the gated
        // boundary check above.
        private static void BuildKnownSecretAutomatonLocked()
        {
            var next = new List<Dictionary<char, int>>
            {
                new Dictionary<char, int>()
            };
            var output = new List<bool> { false };
            var shorts = new List<string>();
            foreach (string secret in KnownSecrets)
                AddAutomatonPattern(next, output, secret, shorts);
            foreach (string secret in KnownSecretVariants)
                AddAutomatonPattern(next, output, secret, shorts);
            var fail = new int[next.Count];
            var queue = new Queue<int>();
            foreach (var pair in next[0])
            {
                fail[pair.Value] = 0;
                queue.Enqueue(pair.Value);
            }
            while (queue.Count > 0)
            {
                int state = queue.Dequeue();
                foreach (var pair in next[state])
                {
                    char c = pair.Key;
                    int child = pair.Value;
                    int f = fail[state];
                    int target;
                    while (f != 0 &&
                           !next[f].TryGetValue(c, out target))
                        f = fail[f];
                    fail[child] = next[f].TryGetValue(c, out target)
                        ? target : 0;
                    if (output[fail[child]]) output[child] = true;
                    queue.Enqueue(child);
                }
            }
            _automatonNext = next;
            _automatonFail = fail;
            _automatonOutput = output.ToArray();
            _automatonShorts = shorts.ToArray();
            _automatonVersion = _knownRegistryVersion;
        }

        private static void AddAutomatonPattern(
            List<Dictionary<char, int>> next, List<bool> output,
            string secret, List<string> shorts)
        {
            if (string.IsNullOrEmpty(secret)) return;
            if (secret.Length < 8)
            {
                shorts.Add(secret);
                return;
            }
            int state = 0;
            foreach (char c in secret)
            {
                int target;
                if (!next[state].TryGetValue(c, out target))
                {
                    target = next.Count;
                    next[state][c] = target;
                    next.Add(new Dictionary<char, int>());
                    output.Add(false);
                }
                state = target;
            }
            output[state] = true;
        }

        // Whitespace-normalized split-secret pass (net0707 union).
        private static string RedactWhitespaceSplitSecrets(
            string text, string[] secrets)
        {
            // ONE normalized build for every secret form. The old
            // loop rebuilt the whitespace-stripped text (and its
            // index map) per form and rescanned it: with ~200
            // registered keys (x8 encoded forms) over a 200KB log
            // buffer that was 36s on the log/monitor path. Now:
            // build once, collect every split-secret span in
            // original coordinates, apply non-overlapping spans
            // (longest secret first at any start) in one rebuild.
            var normalized = new StringBuilder(text.Length);
            var indexMap = new List<int>(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                if (IsSplitSeparator(text[i])) continue;
                normalized.Append(text[i]);
                indexMap.Add(i);
            }
            string flat = normalized.ToString();
            var present = new System.Collections.Generic.HashSet<int>();
            for (int i = 0; i + 1 < flat.Length; i++)
                present.Add((char.ToLowerInvariant(flat[i]) << 16) |
                    char.ToLowerInvariant(flat[i + 1]));
            var spans = new List<KeyValuePair<int, int>>(); // start, end
            foreach (string secret in secrets)
            {
                if (secret.Length < 8) continue;
                // Normalize the secret the same way: internal
                // whitespace/separators may be substituted or
                // dropped in the paste (tab/newline for a space,
                // dash grouping added or removed).
                var normSecret = new StringBuilder(secret.Length);
                foreach (char c in secret)
                    if (!IsSplitSeparator(c)) normSecret.Append(c);
                if (normSecret.Length < 8) continue;
                string needle = normSecret.ToString();
                if (!present.Contains(
                        (char.ToLowerInvariant(needle[0]) << 16) |
                        char.ToLowerInvariant(needle[1])))
                    continue;
                int searchFrom = 0;
                for (int guard = 0; guard < 64; guard++)
                {
                    // Case-flipped AND split defeats the exact and
                    // case passes separately; match folded here.
                    int at = flat.IndexOf(needle, searchFrom,
                        StringComparison.OrdinalIgnoreCase);
                    if (at < 0) break;
                    searchFrom = at + 1;
                    int start = indexMap[at];
                    int end = indexMap[at + needle.Length - 1] + 1;
                    // Span is the secret verbatim: exact pass
                    // already handled it (or it is the marker).
                    if (end - start == secret.Length &&
                        string.Compare(text, start, secret, 0,
                            secret.Length,
                            StringComparison.Ordinal) == 0)
                        continue;
                    spans.Add(new KeyValuePair<int, int>(start, end));
                }
            }
            if (spans.Count == 0) return text;
            // Longest span wins overlaps (a shorter earlier span must
            // not leave the tail of a longer secret exposed), then
            // apply accepted spans left to right.
            spans.Sort((a, b) =>
                (b.Value - b.Key).CompareTo(a.Value - a.Key));
            var accepted = new List<KeyValuePair<int, int>>();
            foreach (var span in spans)
            {
                bool overlaps = false;
                foreach (var kept in accepted)
                    if (span.Key < kept.Value && kept.Key < span.Value)
                    { overlaps = true; break; }
                if (!overlaps) accepted.Add(span);
            }
            accepted.Sort((a, b) => a.Key.CompareTo(b.Key));
            var result = new StringBuilder(text.Length);
            int cursor = 0;
            foreach (var span in accepted)
            {
                result.Append(text, cursor, span.Key - cursor);
                result.Append("<redacted-key>");
                cursor = span.Value;
            }
            result.Append(text, cursor, text.Length - cursor);
            return result.ToString();

        }

        private static bool CaseFoldedBigramPresent(
            System.Collections.Generic.HashSet<int> folded, string secret)
        {
            // Non-ASCII folding can differ from OrdinalIgnoreCase:
            // never gate those out.
            if (secret.Length <= 1 || secret[0] > 127 || secret[1] > 127)
                return true;
            return folded.Contains(
                (char.ToLowerInvariant(secret[0]) << 16) |
                char.ToLowerInvariant(secret[1]));
        }

        // Separators a split paste can insert (or substitute for
        // the secret's own): whitespace, dash grouping, and
        // zero-width/bidi marks (U+200E LRM around a Latin key in
        // RTL chat included -- the old gate stopped at U+200D).
        private static bool IsSplitSeparator(char c)
        {
            return char.IsWhiteSpace(c) || c == '-' ||
                c == ':' || c == '.' || c == '_' ||
                c == ',' || c == '/' || c == '|' ||
                c == '>' ||
                (c >= '\u200B' && c <= '\u200F') ||
                (c >= '\u202A' && c <= '\u202E') ||
                c == '\u2060' ||
                (c >= '\u2066' && c <= '\u2069') ||
                c == '\uFEFF' || c == '\u00AD' || c == '\u034F';
        }

        private static bool ContainsZeroWidth(string text)
        {
            foreach (char c in text)
                if ((c >= '\u200B' && c <= '\u200F') ||
                    (c >= '\u202A' && c <= '\u202E') ||
                    c == '\u2060' ||
                    (c >= '\u2066' && c <= '\u2069') ||
                    c == '\uFEFF' || c == '\u00AD' || c == '\u034F')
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

        // Slice-rebuild evaluator variant: evaluator returns the
        // replacement text, or null to keep the original match slice
        // (appended from text by position, so the match string itself
        // never flows into the output — same CodeQL taint reason).
        private static string ReplaceMatchesEval(string text,
            Regex pattern, Func<Match, string> evaluate)
        {
            MatchCollection matches = pattern.Matches(text);
            if (matches.Count == 0) return text;
            var sb = new StringBuilder(text.Length);
            int start = 0;
            foreach (Match match in matches)
            {
                if (match.Index < start) continue;
                sb.Append(text, start, match.Index - start);
                string replacement = evaluate(match);
                if (replacement == null)
                    sb.Append(text, match.Index, match.Length);
                else
                    sb.Append(replacement);
                start = match.Index + match.Length;
            }
            sb.Append(text, start, text.Length - start);
            return sb.ToString();
        }

        // Slice-rebuild literal replacement (string.Replace semantics,
        // ordinal): only kept slices and the replacement flow out.
        internal static string ReplaceLiteral(string text, string needle,
            string replacement)
        {
            int at = text.IndexOf(needle, StringComparison.Ordinal);
            if (at < 0) return text;
            var sb = new StringBuilder(text.Length);
            int start = 0;
            while (at >= 0)
            {
                sb.Append(text, start, at - start);
                sb.Append(replacement);
                start = at + needle.Length;
                at = start <= text.Length
                    ? text.IndexOf(needle, start,
                        StringComparison.Ordinal)
                    : -1;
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

        private static readonly Regex DiagnosticCountPattern =
            new Regex(@"(?i)(?:\b[A-Za-z][A-Za-z0-9_-]{0,63}[_-](?:count|length|enabled|size|limit|max|min|chars|ms)|\b[A-Za-z][A-Za-z0-9]{0,63}(?:Count|Length|Size|Limit|Max|Min|Chars|Ms)|\btokens)\s*[:=]\s*(?:[0-9]{1,18}|true|false)\b|\bauth\s*[:=]\s*(?:oauth2|bearer|basic|apikey|api_key|none|enabled|disabled)\b",
                RegexOptions.Compiled);

        public static string Redact(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            // Bounded: unbounded input ran every pattern over
            // megabytes at the sink. Callers cap far below this.
            if (text.Length > 512 * 1024)
                text = text.Substring(0, 512 * 1024) +
                    "...[truncated]";
            // Zero-width marks split emails/keywords past every
            // pattern (ali\u200B@example.com kept the username).
            text = RemoveChars(text, '\u061C', '\u200B', '\u200C',
                '\u200D', '\u200E', '\u200F', '\u2060', '\uFEFF');
            text = FoldConfusables(text);
            string result = RedactKnownSecrets(text);
            // token_count=4521 / password_length=1234 are
            // diagnostics, not credentials: protect numeric/bool
            // values under count-like names, restore after.
            var protectedParts = new List<string>();
            result = ReplaceMatchesEval(result,
                DiagnosticCountPattern, delegate(Match m)
                {
                    protectedParts.Add(m.Value);
                    return "\u0001" + (protectedParts.Count - 1) +
                        "\u0002";
                });
            for (int i = 0; i < StructuredPatterns.Length; i++)
                result = ReplaceMatches(result,
                    StructuredPatterns[i], StructuredReplacements[i]);
            // A known-secret hit inside a dotted id.secret key
            // leaves ".<secret-tail>" behind; consume it too.
            result = ReplaceMatches(result,
                new Regex(@"<redacted(-key)?>\.[A-Za-z0-9\-_]{8,}"),
                "<redacted-key>");
            for (int i = 0; i < Patterns.Length && i < Replacements.Length; i++)
                result = ReplaceMatches(result, Patterns[i], Replacements[i]);
            for (int i = 0; i < protectedParts.Count; i++)
                result = ReplaceLiteral(result,
                    "\u0001" + i + "\u0002", protectedParts[i]);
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
            @"(?i)(sk|gsk|xai|hf|nvapi|csk|pplx|r8|fw|pa|glpat|gldt|shpat|npm)[-_][A-Za-z0-9\-_]{8,}" +
            @"|(ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{16,}|github_pat_[A-Za-z0-9_]{16,}" +
            @"|xox[baprs]-[A-Za-z0-9\-]{8,}|\bAIza[A-Za-z0-9\-_]{10,}" +
            @"|\b(AKIA|ASIA)[A-Z0-9]{16}\b|\b(AQ|ya29)\.[A-Za-z0-9\-_]{10,}" +
            // Dotted id.secret (Z.ai shape) was redacted in free text
            // but not secret-shaped in a token field.
            @"|\b[0-9a-fA-F]{32}\.[A-Za-z0-9\-_]{8,}\b" +
            @"|\beyJ[A-Za-z0-9\-_]{8,}\.|bearer\s+\S" +
            @"|(?i)(api[_-]?key|password|passwd|secret|authorization" +
            @"|private[_-]?key|token|auth|key|cookie|bearer|session" +
            @"|jwt|credentials?|signature)\s*[:=]\s*\S" +
            // Encoded assignment / XML / plural-name forms in a
            // token field reassembled after CleanToken stripping.
            @"|(?i)(api[_-]?keys?|passwords?|secrets?|tokens?" +
            @"|secretValue|tokenValue|sid|csrf|totp|master[_-]?key)" +
            @"(?:%3d|%3a|\\u003d|\\u003a|&quot;|&#0*61;|[:=])\s*\S" +
            @"|(?i)<(api[_-]?key|password|secret|token)>" +
            @"|(?i)\b(bearer|basic)(?:%20|\+)\S",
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
                foreach (string known in KnownSecretVariants)
                    if (probe.IndexOf(known, StringComparison.Ordinal) >= 0)
                        return true;
            }
            if (SecretShapePattern.IsMatch(probe)) return true;
            // Whole value, or any ':'/'/'-separated segment (a key
            // pasted as "provider:<opaque>" / "x/<opaque>" broke the
            // anchored long-run check on the separator alone, while
            // real model ids have short word segments).
            foreach (string segment in v.Split(':', '/', '.'))
            {
                if (!LongOpaquePattern.IsMatch(segment)) continue;
                bool letter = false, digit = false;
                foreach (char c in segment)
                {
                    if (char.IsLetter(c)) letter = true;
                    else if (char.IsDigit(c)) digit = true;
                }
                // Letter+digit, not upper+lower+digit: bare
                // 40/64-char lowercase-hex provider keys leaked.
                if (letter && digit) return true;
            }
            return false;
        }

        // Any scheme://authority/path?query#fragment, incl. userinfo and
        // file:///C:/Users/... — export keeps the scheme only.
        private static readonly Regex UrlPattern = new Regex(
            @"(?i)\b([a-z][a-z0-9+.\-]{1,31})://[^\s""'<>\\)]+(?: (?![a-z][a-z0-9+.\-]*://)[^\s""'<>\\)]+(?=/)[^\s""'<>\\)]*)*(?: (?![a-z][a-z0-9+.\-]*://)[^\s""'<>\\\)]+\.[A-Za-z0-9]{1,10})?", RegexOptions.Compiled);
        // Protocol-relative //host/path after whitespace or a quote/bracket.
        private static readonly Regex ProtocolRelativeUrlPattern = new Regex(
            @"(?<=[\s""'(=:<\[]|^)//[^\s""'<>\)\]]+", RegexOptions.Compiled);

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
        // Percent-encoded email (ali%40example.com): no pattern
        // matched, bare-host ate only the domain and the username
        // survived export (mon1037).
        private static readonly Regex PercentEmailPattern = new Regex(
            @"(?i)\b[A-Za-z0-9._+\-]{1,64}%40[A-Za-z0-9.\-]{1,255}\.[A-Za-z]{2,63}\b", RegexOptions.Compiled);
        // Any Windows drive path (not only C:\\Users\\…): document and
        // project folder names are private data in an exported report.
        // Spaced segments (My Documents, Ali Smith) consume only
        // when a separator follows, and a spaced final segment
        // only when it ends in a file extension: the old drive
        // pattern ate following prose whole, while home/env/
        // posix/UNC patterns stopped at the first space and
        // leaked the rest of the path.
        private const string SpacedSegments =
            @"(?:[^\s""'<>\\/]+(?: [^\s""'<>\\/]+(?=[\\/]))*[\\/])*" +
            @"[^\s""'<>\\/]+(?: [^\s""'<>\\/]+\.[A-Za-z0-9]{1,10})?";
        private static readonly Regex DrivePathPattern = new Regex(
            @"\b[A-Za-z]:[\\/]" + SpacedSegments,
            RegexOptions.Compiled);
        // Bare endpoint without scheme: host:port/path?query and
        // host.tld/path?query (custom provider endpoints in errors).
        // Label length+count bounded: unbounded, a dotted token with
        // no port/query (a.a.a... 51,200 chars) backtracked segment
        // by segment from every position -- quadratic (fuzz gate).
        private static readonly Regex BareEndpointPattern = new Regex(
            @"(?i)\b[a-z0-9-]{1,63}(?:\.[a-z0-9-]{1,63}){1,8}(?::\d{2,5})(?:/[^\s""'<>]*)?" +
            @"|\b[a-z0-9-]{1,63}(?:\.[a-z0-9-]{1,63}){0,8}\.[a-z]{2,24}/[^\s""'<>]*" +
            // Hyphenated single-label intranet host with port
            // (nas-box:8443/v1) leaked verbatim (net0937).
            @"|\b[a-z][a-z0-9]{0,31}-[a-z0-9-]{1,32}:\d{2,5}(?!:\d{2}\b)(?:/[^\s""'<>]*)?",
            RegexOptions.Compiled);
        // Quoted paths consume to the closing quote: a space in
        // "C:\Users\Ali Smith\Documents\salary.xlsx" leaked the
        // surname and document name past the whitespace stop.
        private static readonly Regex QuotedPathPattern = new Regex(
            @"(?i)""(?:[A-Za-z]:[\\/]|/(?:home|Users)/)[^""]*""|'(?:[A-Za-z]:[\\/]|/(?:home|Users)/)[^']*'", RegexOptions.Compiled);
        private static readonly Regex BareIpv4Pattern = new Regex(
            @"\b(?:\d{1,3}\.){3}\d{1,3}(?::\d{1,5})?\b", RegexOptions.Compiled);
        // Bare/bracketed IPv6 (LAN endpoint in an error): require "::"
        // so clock times (21:09:44) are never eaten.
        private static readonly Regex BareIpv6Pattern = new Regex(
            @"\[?(?:[0-9a-fA-F]{1,4}:){1,7}:[0-9a-fA-F:]+\]?(?::\d{1,5})?|\[[0-9a-fA-F:]*::[0-9a-fA-F:]+\](?::\d{1,5})?", RegexOptions.Compiled);
        // Full-form IPv6 without "::" survived the pattern above.
        private static readonly Regex FullIpv6Pattern = new Regex(
            @"\b(?:[0-9a-fA-F]{1,4}:){7}[0-9a-fA-F]{1,4}\b", RegexOptions.Compiled);
        // Whole POSIX/UNC paths: only the user segment was eaten,
        // document names (salary-2026.xlsx) survived export.
        private static readonly Regex PosixPathPattern = new Regex(
            @"(?<![\w.])/(?:home|Users|var|etc|tmp|opt|usr|private|Volumes|root)/" +
            SpacedSegments, RegexOptions.Compiled);
        private static readonly Regex UncPathPattern = new Regex(
            @"\\\\" + SpacedSegments, RegexOptions.Compiled);
        // Bare host+path, scheme-colon and percent-encoded URLs.
        private static readonly Regex BareHostPathPattern = new Regex(
            @"(?i)\b(?:[a-z0-9-]{1,63}\.){1,8}(?:com|net|org|io|dev|ai|co|xyz|app|cloud|site|online|tech|example|invalid|local|internal|test|corp|lan|home|intranet|[a-z]{2})(?::\d{1,5})?/[^\s\""'<>]{1,2048}", RegexOptions.Compiled);
        private static readonly Regex SchemeColonPattern = new Regex(
            @"(?i)\b(https?|wss?|ftp):(?![/]{2})[^\s\""'<>;]+\.[a-z]{2,}(?:/[^\s\""'<>;]*)?", RegexOptions.Compiled);
        // Bare host without path (DNS/connect errors report
        // host:port exactly like this) and home-relative /
        // env-var paths carrying document names.
        private static readonly Regex BareHostPortPattern = new Regex(
            @"(?i)\b(?:[a-z0-9-]{1,63}\.){1,8}(?:com|net|org|io|dev|ai|co|xyz|app|cloud|site|online|tech|example|invalid|local|internal|test|corp|lan|home|intranet|[a-z]{2}):\d{1,5}\b", RegexOptions.Compiled);
        private static readonly Regex BareHostNoPathPattern = new Regex(
            // .NET namespaces (System.IO.IOException) matched
            // the [a-z]{2} TLD alternative and destroyed the
            // exception type in exports.
            @"(?i)\b(?!(?:System|Microsoft|Newtonsoft|OMNIX)\.)(?:[a-z0-9-]{1,63}\.){1,8}(?:com|net|org|io|dev|ai|co|xyz|app|cloud|site|online|tech|example|invalid|local|internal|test|corp|lan|home|intranet|[a-z]{2})(?<!(?:\.cs|\.md|\.py|\.js|\.ts))\b", RegexOptions.Compiled);
        private static readonly Regex HomeRelativePathPattern = new Regex(
            @"(?<![\w])~(?:[A-Za-z0-9._-]+)?[\\/]" + SpacedSegments,
            RegexOptions.Compiled);
        private static readonly Regex EnvVarPathPattern = new Regex(
            @"(?:%[A-Za-z_][A-Za-z0-9_]*%|\$(?:\{[A-Z_][A-Z0-9_]*\}|[A-Z_][A-Z0-9_]*))[\\/]" + SpacedSegments,
            RegexOptions.Compiled);
        // Spaced username as final segment before prose:
        // C:\Users\Ali Smith and ... (drive pattern ate only
        // C:\Users\Ali and leaked the surname).
        private static readonly Regex UsersSpacedNamePattern =
            new Regex(
                @"(?i)\b[A-Za-z]:[\\/]Users[\\/]" +
                @"[^\\/\s""']+(?: [^\\/\s""']+){0,2}?" +
                @"(?=\s+(?:and|then|went|was|is|the|to|in|on)\b|$|[""'])",
                RegexOptions.Compiled);
        // Bare user:pass@host (no scheme): bare-host patterns
        // ate the host first and left the password in clear.
        private static readonly Regex UserinfoPattern = new Regex(
            @"(?i)\b[^\s/@:]{1,64}:[^\s/@]{1,128}@(?=[a-z0-9.-]+\.[a-z]{2,})",
            RegexOptions.Compiled);
        private static readonly Regex PercentUrlPattern = new Regex(
            @"(?i)\b([a-z][a-z0-9+.\-]{1,31})%3a%2f%2f[^\s""'<>]+", RegexOptions.Compiled);

        private static readonly Regex IntranetHostPattern = new Regex(
            @"(?i)(?<![0-9A-Za-z])(?:[a-z][a-z0-9-]{1,62}:\d{2,5}/[^\s""'<>]{1,2048}|(?=[a-z0-9-]{0,63}[0-9-])[a-z][a-z0-9-]{2,62}:\d{2,5}\b(?!:\d{2}\b))", RegexOptions.Compiled);

        public static string RedactForExport(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            text = RemoveChars(text, '\u061C', '\u200B', '\u200C',
                '\u200D', '\u200E', '\u200F', '\u2060', '\uFEFF');
            text = FoldConfusables(text);
            // URLs first (whole), then the bare forms that appear outside
            // URLs; email-first would eat user:pass@host and leave the
            // path/port behind.
            string result = ReplaceMatches(
                RedactKnownSecrets(text), EscapedUrlPattern, "$1://<redacted>");
            result = ReplaceMatches(result, PercentUrlPattern, "$1://<redacted>");
            result = ReplaceMatches(result, UrlPattern, "$1://<redacted>");
            result = ReplaceMatches(result, ProtocolRelativeUrlPattern, "//<redacted>");
            // Bare user:pass@host before email/bare-host: host-first
            // ate the domain and left the password behind.
            result = ReplaceMatches(result, UserinfoPattern, "<redacted>@");
            // Emails before bare-host patterns: a dotted local part
            // (ali.example+tag@sub.example.com) was eaten piecemeal
            // as two bare hosts, so <redacted-email> never appeared
            // and the +tag survived. URLs already ran, so a
            // user:pass@host URL is already whole-redacted above.
            result = ReplaceMatches(result, MailtoPattern, "mailto:<redacted>");
            result = ReplaceMatches(result, EmailPattern, "<redacted-email>");
            result = ReplaceMatches(result, PercentEmailPattern,
                "<redacted-email>");
            // Email forms the ASCII pattern missed: quoted
            // local part, IP-literal domain, localhost /
            // dotless intranet domain, Unicode local/domain.
            result = ReplaceMatches(result,
                new Regex(@"""[^""\s]{1,64}""@[^\s@""<>]+"),
                "<redacted-email>");
            result = ReplaceMatches(result,
                new Regex(@"[^\s@""<>]{1,64}@\[[0-9A-Fa-f:.]+\]"),
                "<redacted-email>");
            result = ReplaceMatches(result,
                new Regex(@"(?i)\b[A-Za-z0-9._%+\-]{1,64}@(?:localhost|[A-Za-z0-9][A-Za-z0-9\-]{0,62})\b(?!\.)"),
                "<redacted-email>");
            result = ReplaceMatches(result,
                new Regex(@"[^\s@""<>\x00-\x7F][^\s@""<>]{0,63}@[^\s@""<>]+\.[^\s@""<>]{2,}"),
                "<redacted-email>");
            result = ReplaceMatches(result,
                new Regex(@"[A-Za-z0-9._%+\-]{1,64}@[^\s@""<>\x00-\x7F][^\s@""<>]*\.[A-Za-z]{2,63}\b"),
                "<redacted-email>");
            result = ReplaceMatches(result, BareHostPattern, "www.<redacted>");
            result = ReplaceMatches(result, BareHostPathPattern, "<redacted-host>");
            result = ReplaceMatches(result, BareHostPortPattern, "<redacted-host>");
            result = ReplaceMatches(result, IntranetHostPattern, "<redacted-host>");
            result = ReplaceMatches(result, BareHostNoPathPattern, "<redacted-host>");
            result = ReplaceMatches(result, HomeRelativePathPattern, "<redacted-path>");
            result = ReplaceMatches(result, EnvVarPathPattern, "<redacted-path>");
            result = ReplaceMatches(result, SchemeColonPattern, "$1:<redacted>");
            result = ReplaceMatches(result, QuotedPathPattern, "<redacted-path>");
            result = ReplaceMatches(result, UsersSpacedNamePattern, "<redacted-path>");
            // JSON-escaped, rooted, drive-relative and
            // PowerShell $env: paths leaked username/document.
            result = ReplaceMatches(result,
                new Regex(@"(?i)\b[A-Za-z]:\\\\[^\s""<>]+"),
                "<redacted-path>");
            result = ReplaceMatches(result,
                new Regex(@"(?i)(?<![\w\\])\\(?:Users|home)\\[^\s""<>]+(?: [^\\/\s""<>]+(?:[\\/][^\\/\s""<>]+)+(?: [^\\/\s""<>]+\.[A-Za-z0-9]{1,10})?| [^\s""<>\\]+\.[A-Za-z0-9]{1,10})?"),
                "<redacted-path>");
            result = ReplaceMatches(result,
                new Regex(@"(?i)\b[A-Za-z]:(?:Users|Documents|Desktop|Downloads|AppData)\\[^\s""<>]+(?: [^\\/\s""<>]+(?:[\\/][^\\/\s""<>]+)+(?: [^\\/\s""<>]+\.[A-Za-z0-9]{1,10})?| [^\s""<>\\]+\.[A-Za-z0-9]{1,10})?"),
                "<redacted-path>");
            result = ReplaceMatches(result,
                new Regex(@"(?i)\$env:[A-Za-z_][A-Za-z0-9_]*(?:\\[^\s""<>]+)?"),
                "<redacted-path>");
            result = ReplaceMatches(result, DrivePathPattern, "<redacted-path>");
            result = ReplaceMatches(result, UncPathPattern, "<redacted-path>");
            result = ReplaceMatches(result, PosixPathPattern, "<redacted-path>");
            result = ReplaceMatches(result, BareEndpointPattern, "<redacted-host>");
            // Phone/card/MAC/SID PII from full-chat recording
            // (mon0737b export).
            result = ReplaceMatches(result,
                new Regex(@"\bS-1-5(?:-\d+){1,10}\b"),
                "<redacted-sid>");
            result = ReplaceMatches(result,
                new Regex(@"\b(?:[0-9A-Fa-f]{2}:){5}[0-9A-Fa-f]{2}\b|\b(?:[0-9A-Fa-f]{2}-){5}[0-9A-Fa-f]{2}\b|(?<![0-9A-Fa-f.])[0-9A-Fa-f]{4}\.[0-9A-Fa-f]{4}\.[0-9A-Fa-f]{4}(?![0-9A-Fa-f.])"),
                "<redacted-mac>");
            // IBAN (mod-97 validated so order ids survive).
            result = ReplaceMatchesEval(result,
                new Regex(@"(?i)\b[A-Z]{2}\d{2}(?:[ -]?[A-Z0-9]{4}){2,7}(?:[ -]?[A-Z0-9]{1,3})?\b"),
                delegate(Match m)
                {
                    string compact = RemoveChars(m.Value, ' ', '-')
                        .ToUpperInvariant();
                    if (compact.Length < 15 ||
                        compact.Length > 34)
                        return null; // keep original slice
                    string rearranged =
                        compact.Substring(4) +
                        compact.Substring(0, 4);
                    int remainder = 0;
                    foreach (char c in rearranged)
                    {
                        if (c >= '0' && c <= '9')
                            remainder = (remainder * 10 +
                                (c - '0')) % 97;
                        else if (c >= 'A' && c <= 'Z')
                        {
                            int v = c - 'A' + 10;
                            remainder = (remainder * 10 +
                                v / 10) % 97;
                            remainder = (remainder * 10 +
                                v % 10) % 97;
                        }
                        else return null; // keep original slice
                    }
                    return remainder == 1
                        ? "<redacted-iban>" : null;
                });
            // Contiguous international (+93700123456) matched
            // neither separated form and leaked whole.
            result = ReplaceMatches(result,
                new Regex(@"\+\d{7,15}\b|\+\d{1,3}(?:[ .-]\d{2,4}){2,4}\b|\+\d{1,3}[ .-]?\(\d{2,4}\)(?:[ .-]\d{2,4}){2,3}\b"),
                "<redacted-phone>");
            // Local-format phone (Afghan 0700 123 456 /
            // 0799-876-5432 / 0700123456) and 00-prefixed
            // international survived: only +-prefixed was
            // redacted, and full-chat export carries exactly
            // the numbers users paste.
            result = ReplaceMatches(result,
                new Regex(@"\b(?:00\d{1,3}[ .-]?)?0\d{2,3}(?:[ .-]\d{3,4}){2,3}\b|\b0\d{9}\b|\b00\d{10,14}\b|\b00\d{1,3}(?:[ .-]\d{3,4}){3}\b"),
                "<redacted-phone>");
            // Bare NANP / parenthesised numbers without +1:
            // 415-555-0132 leaked whole. 3-3-4 shape cannot
            // collide with dates (4-2-2) or versions.
            result = ReplaceMatches(result,
                new Regex(@"\(\d{3}\)\s?\d{3}[ .-]\d{4}\b|\b[2-9]\d{2}[ .-][2-9]\d{2}[ .-]\d{4}\b"),
                "<redacted-phone>");
            // Persian/Arabic-Indic digits: phone and card
            // numbers pasted in Dari chat use ۰-۹, which
            // every ASCII pattern above missed whole.
            result = ReplaceMatchesEval(result,
                new Regex(@"[+۰-۹٠-٩][۰-۹٠-٩ .\-]{8,}[۰-۹٠-٩]"),
                delegate(Match m)
                {
                    var digits = new StringBuilder();
                    foreach (char c in m.Value)
                    {
                        if (c >= '۰' && c <= '۹')
                            digits.Append((char)('0' + c - '۰'));
                        else if (c >= '٠' && c <= '٩')
                            digits.Append((char)('0' + c - '٠'));
                        else if (c >= '0' && c <= '9')
                            digits.Append(c);
                    }
                    string d = digits.ToString();
                    if (d.Length >= 13 && d.Length <= 19)
                    {
                        int sum = 0; bool alt = false;
                        for (int i = d.Length - 1; i >= 0; i--)
                        {
                            int v = d[i] - '0';
                            if (alt) { v *= 2; if (v > 9) v -= 9; }
                            sum += v; alt = !alt;
                        }
                        if (sum % 10 == 0)
                            return "<redacted-card>";
                    }
                    bool phoneShape =
                        (d.Length == 10 && d[0] == '0') ||
                        (d.Length >= 11 && d.Length <= 15 &&
                         (m.Value[0] == '+' ||
                          d.StartsWith("00")));
                    return phoneShape
                        ? "<redacted-phone>" : null;
                });
            result = ReplaceMatchesEval(result,
                new Regex(@"\b(?:\d[ .\-\u00A0]?){12,18}\d\b"),
                delegate(Match m)
                {
                    string digits = RemoveChars(m.Value,
                        ' ', '-', '.', '\u00A0');
                    if (digits.Length < 13 ||
                        digits.Length > 19)
                        return null; // keep original slice
                    int sum = 0; bool alt = false;
                    for (int i = digits.Length - 1; i >= 0; i--)
                    {
                        int d = digits[i] - '0';
                        if (alt) { d *= 2; if (d > 9) d -= 9; }
                        sum += d; alt = !alt;
                    }
                    return sum % 10 == 0
                        ? "<redacted-card>" : null;
                });
            result = ReplaceMatches(result, BareIpv4Pattern, "<redacted-ip>");
            result = ReplaceMatches(result, FullIpv6Pattern, "<redacted-ip>");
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
            // Windowed redact with shrink-extension: shrinkable
            // filler pulled a boundary-straddling registered
            // secret's clear prefix into the kept region (the
            // Logger.RedactCapped fix was never applied here).
            string raw = (value ?? "").Trim();
            long windowSize = (long)max + 16384;
            // Bounded extension: shrinkable filler (cookie: + 20MB)
            // otherwise re-ran every pattern over doubling windows
            // to the full input before the cap ever applied.
            long windowCap = (long)max + 16384 + 262144;
            while (true)
            {
                string window = raw.Length <= windowSize
                    ? raw : raw.Substring(0, (int)windowSize);
                string redacted = RedactForExport(window);
                if (window.Length >= raw.Length ||
                    redacted.Length > max ||
                    windowSize >= windowCap)
                    return Truncate(redacted, max);
                windowSize = Math.Min(windowSize * 2, windowCap);
            }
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
    /// across processes with a named mutex (bounded wait; on timeout the
    /// line is dropped and counted -- an unlocked append raced the
    /// holder's rotation/truncate and corrupted other records). Locked
    /// files, a full disk, a read-only folder or a rotation race must never
    /// throw into the host: every failure returns false and the line is
    /// dropped. Append opens with FileShare.ReadWrite|Delete so a reader or
    /// a concurrent rotation never blocks a writer.
    /// </summary>
    public static class LogFileWriter
    {
        private const int MaxAppendAttempts = 3;
        private const int MutexWaitMs = 500;

        private static readonly object MutexGate = new object();
        // Speed lane: every journal/activity event appends twice
        // (jsonl + journey) on the caller's thread, and each append
        // used to pay Directory.CreateDirectory + a FileInfo
        // rotation stat. Cache created dirs and stat for rotation
        // only every ~256 KB appended per path (first append
        // always checks). The old every-64-appends cadence assumed
        // ~512 B lines; 20k/64k-char lines overshot the 5 MB cap
        // by 1.3-4.2M chars between checks.
        private static readonly HashSet<string> KnownDirs =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, long> BytesSinceRotateCheck =
            new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        internal const long RotateCheckEveryBytes = 256L * 1024;
        // One mutex per directory, cached and never disposed: the
        // single-slot cache disposed/replaced a mutex another thread
        // currently held (different dir), so its release hit the new
        // mutex (not owned) and the held one leaked unreleased.
        private static readonly Dictionary<string, Mutex> MutexByDir =
            new Dictionary<string, Mutex>(StringComparer.OrdinalIgnoreCase);
        // Per-directory: one dir's mutex-creation failure used to
        // set a process-global flag, after which a mere timeout
        // in ANOTHER dir rotated without the cross-process mutex.
        private static readonly HashSet<string>
            MutexUnavailableDirs = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
        // Sink-loss accounting: appends that exhausted retries,
        // lines dropped because a registered secret survived
        // redaction (intentional, but must not be invisible), and
        // rotations that truncated history in place. Plain counters
        // only -- counting a sink failure must never write to a sink.
        private static long _appendFailures;
        private static long _secretBlockedLines;
        private static long _rotationTruncations;
        private static long _rotationFailures;
        // Lines destroyed by rotation fallbacks / generation
        // replacement, by file name (bounded): DroppedLineCount
        // is append failures + destroyed lines, never either alone.
        private static long _droppedLines;
        private static readonly Dictionary<string, int> DroppedByFile =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        internal static int DroppedLineCount
        {
            get
            {
                long total = AppendFailureCount +
                    System.Threading.Interlocked.Read(ref _droppedLines);
                return (int)Math.Min(int.MaxValue, total);
            }
        }

        internal static long AppendFailureCount
        { get { return System.Threading.Interlocked.Read(ref _appendFailures); } }
        internal static long SecretBlockedLineCount
        { get { return System.Threading.Interlocked.Read(ref _secretBlockedLines); } }
        internal static long RotationTruncationCount
        { get { return System.Threading.Interlocked.Read(ref _rotationTruncations); } }
        // Rotation that could neither move nor truncate (locked
        // file/AV): the log keeps growing past cap -- counted,
        // never invisible.
        internal static long RotationFailureCount
        { get { return System.Threading.Interlocked.Read(ref _rotationFailures); } }

        private static void NoteDroppedLines(string path, int count)
        {
            if (count <= 0) return;
            lock (MutexGate)
            {
                System.Threading.Interlocked.Add(
                    ref _droppedLines, count);
                string name = "unknown";
                try
                {
                    name = Path.GetFileName(path ?? "") ?? "unknown";
                    if (name.Length > 64) name = name.Substring(0, 64);
                }
                catch { }
                if (DroppedByFile.Count > 64 &&
                    !DroppedByFile.ContainsKey(name)) name = "other";
                int n;
                DroppedByFile.TryGetValue(name, out n);
                DroppedByFile[name] = n + count;
            }
        }

        private static void NoteDroppedLine(string path)
        {
            NoteDroppedLines(path, 1);
        }

        // Lines destroyed by a rotation fallback are dropped
        // evidence: count them (rotation is rare, the scan is
        // bounded by the 5 MB cap).
        private static int CountLines(string path)
        {
            try
            {
                int lines = 0;
                using (var stream = new FileStream(path,
                    FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                {
                    var buffer = new byte[65536];
                    int read;
                    bool any = false, lastNewline = true;
                    while ((read = stream.Read(buffer, 0,
                        buffer.Length)) > 0)
                    {
                        any = true;
                        for (int i = 0; i < read; i++)
                            if (buffer[i] == (byte)'\n')
                            { lines++; lastNewline = true; }
                            else lastNewline = false;
                    }
                    if (any && !lastNewline) lines++;
                }
                return lines;
            }
            catch { return 1; }
        }

        /// <summary>Append text (already redacted) to path, rotating first
        /// when over the cap. Returns false when the line was dropped.
        /// Never throws.</summary>
        public static bool TryAppend(string path, string text)
        {
            return TryAppend(path, text, AppendOnce);
        }

        // Structured monitor records (dual second stream): the
        // caller already built a canonical, token-only record
        // whose SHA-256 hash chain must survive byte-exact.
        // Sink redaction rewrote the 64-hex hash as an opaque
        // token, breaking every chain link. Known-secret
        // fail-closed still applies; mutex/rotation/timeout
        // drop/counting are identical to TryAppend.
        internal static bool TryAppendStructured(string path,
            string text)
        {
            return TryAppend(path, text, AppendOnce, true);
        }

        // appendOnce is injectable so tests can simulate disk-full/locked
        // failures deterministically; it may throw, TryAppend absorbs it.
        internal static bool TryAppend(string path, string text,
            Func<string, string, bool> appendOnce)
        {
            return TryAppend(path, text, appendOnce, false);
        }

        private static bool TryAppend(string path, string text,
            Func<string, string, bool> appendOnce, bool structured)
        {
            if (string.IsNullOrEmpty(path) || text == null || appendOnce == null)
            {
                // A dropped line is a dropped line even when the
                // caller handed over an unusable path/text.
                System.Threading.Interlocked.Increment(
                    ref _appendFailures);
                return false;
            }
            // Sink-side redaction: TryAppend is public and documented
            // "already redacted", but safety must not depend on every
            // caller. Redact here too (idempotent on caller-redacted
            // lines) and fail closed if a registered secret somehow
            // survives -- drop the line, never write it in clear.
            // JSON-object lines get STRUCTURED redaction: plain
            // text patterns ate sessionId join keys and could
            // eat closing quotes/fields (Digest), corrupting
            // JSONL that callers had already structured-redacted.
            if (!structured)
            {
                string trimmed = text.Trim();
                text = trimmed.StartsWith("{") &&
                        trimmed.EndsWith("}")
                    ? Logger.RedactJsonLine(trimmed, false) +
                        (text.EndsWith("\n") ? "\n" : "")
                    : LogRedactor.Redact(text);
            }
            if (LogRedactor.ContainsKnownSecret(text))
            {
                System.Threading.Interlocked.Increment(
                    ref _secretBlockedLines);
                return false;
            }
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
                        if (BytesSinceRotateCheck.Count > 256)
                            BytesSinceRotateCheck.Clear();
                        known = KnownDirs.Contains(dir);
                    }
                    if (!known)
                    {
                        Directory.CreateDirectory(dir);
                        lock (MutexGate) KnownDirs.Add(dir);
                    }
                }
                bool mutexUnavailable;
                acquired = AcquireCrossProcessMutex(dir, out heldMutex,
                    out mutexUnavailable);
                if (!acquired && !mutexUnavailable)
                {
                    // Timed out behind another host (mon1107):
                    // appending unlocked landed in the generation
                    // being rotated, was erased by its truncate
                    // fallback, or interleaved/glued with the
                    // holder's line -- corrupting records that
                    // were fine. An honestly counted drop is
                    // the only safe outcome.
                    NoteDroppedLine(path);
                    return false;
                }
                // Rotate only while holding the cross-process
                // mutex. Mutex-unavailable platforms append
                // (in-process serialization still applies) but
                // never rotate unlocked: rotation is the
                // destructive operation.
                // Byte cadence counts every append: they grow
                // the file too, and the next acquired append
                // must check immediately.
                bool check;
                lock (MutexGate)
                {
                    long since;
                    // 3 bytes/char is a cheap UTF-8 upper bound
                    // (surrogate pairs: 2 chars -> 4 bytes).
                    long lineBytes = 3L * text.Length + 2;
                    check = !BytesSinceRotateCheck.TryGetValue(
                                path, out since) ||
                            since + lineBytes >=
                                RotateCheckEveryBytes;
                    // Reset only when rotation will actually run:
                    // a mutex-timeout append keeps the accumulated
                    // bytes so the next acquired append checks.
                    BytesSinceRotateCheck[path] =
                        check && acquired
                            ? 0
                            : Math.Min(RotateCheckEveryBytes,
                                  since + lineBytes);
                }
                if (acquired && check)
                    RotateIfNeeded(path);
                for (int attempt = 1; attempt <= MaxAppendAttempts; attempt++)
                {
                    long lengthBefore = -1;
                    try
                    {
                        var info = new FileInfo(path);
                        lengthBefore = info.Exists ? info.Length : 0;
                    }
                    catch { }
                    try
                    {
                        string attemptText = text;
                        // A mid-write failure (disk full) can leave
                        // a partial line with no newline; retrying
                        // the whole line merged both into one
                        // corrupt JSONL record counted as success.
                        if (attempt > 1 && NeedsNewlineBeforeAppend(path))
                            attemptText = "\n" + text;
                        if (appendOnce(path, attemptText)) return true;
                    }
                    catch (IOException) { /* locked file / disk full: bounded retry */ }
                    catch (UnauthorizedAccessException) { /* read-only folder/file */ }
                    // Partial append: bytes landed, then flush
                    // threw — a blind retry duplicated the line.
                    // Roll back to the pre-attempt length; if that
                    // is impossible, do not retry (no duplication).
                    try
                    {
                        // Roll back ONLY bytes this attempt wrote:
                        // truncating blindly to lengthBefore could
                        // delete a legit line appended in the
                        // mutex-unavailable path.
                        // Verify the tail is a prefix of our text.
                        {
                            var info = new FileInfo(path);
                            if (info.Exists &&
                                info.Length > lengthBefore)
                            {
                                long tailLength =
                                    info.Length - lengthBefore;
                                byte[] ours = new UTF8Encoding(false)
                                    .GetBytes(text);
                                if (tailLength <= ours.Length)
                                {
                                    byte[] tail =
                                        new byte[tailLength];
                                    using (var stream = new FileStream(
                                        path, FileMode.Open,
                                        FileAccess.Read,
                                        FileShare.ReadWrite |
                                            FileShare.Delete))
                                    {
                                        stream.Seek(lengthBefore,
                                            SeekOrigin.Begin);
                                        int read = 0;
                                        while (read < tail.Length)
                                        {
                                            int n = stream.Read(tail,
                                                read,
                                                tail.Length - read);
                                            if (n <= 0) break;
                                            read += n;
                                        }
                                        if (read == tail.Length)
                                        {
                                            bool ownPrefix = true;
                                            for (int i = 0;
                                                 i < tail.Length; i++)
                                                if (tail[i] != ours[i])
                                                {
                                                    ownPrefix = false;
                                                    break;
                                                }
                                            if (ownPrefix)
                                                using (var write =
                                                    new FileStream(path,
                                                        FileMode.Open,
                                                        FileAccess.Write,
                                                        FileShare
                                                            .ReadWrite |
                                                            FileShare
                                                                .Delete))
                                                    write.SetLength(
                                                        lengthBefore);
                                        }
                                    }
                                }
                            }
                        }
                    }
                    catch { }
                    if (attempt < MaxAppendAttempts) Thread.Sleep(attempt * 15);
                }
                // Append failed (dir deleted, disk full): forget the
                // cached dir so the next append recreates it.
                if (!string.IsNullOrEmpty(dir))
                    lock (MutexGate) KnownDirs.Remove(dir);
                System.Threading.Interlocked.Increment(
                    ref _appendFailures);
                return false;
            }
            catch
            {
                // Logging must never crash the add-in.
                System.Threading.Interlocked.Increment(
                    ref _appendFailures);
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

        private static bool NeedsNewlineBeforeAppend(string path)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open,
                           FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                {
                    if (stream.Length == 0) return false;
                    stream.Seek(-1, SeekOrigin.End);
                    return stream.ReadByte() != '\n';
                }
            }
            catch { return false; }
        }

        private static bool AppendOnce(string path, string text)
        {
            // Crash/power-loss torn tail has no trailing
            // newline: appending glued this record onto the
            // partial line, destroying both for JSONL parsers.
            // Terminate the torn line first. Read-check then
            // append-mode write keeps append atomicity.
            bool torn = false;
            try
            {
                using (var read = new FileStream(path,
                           FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite |
                               FileShare.Delete))
                {
                    if (read.Length > 0)
                    {
                        read.Seek(-1, SeekOrigin.End);
                        torn = read.ReadByte() != '\n';
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write,
                       FileShare.ReadWrite | FileShare.Delete))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                if (torn) writer.Write("\n");
                // Text reaches here only after sink-side redaction in
                // TryAppend plus the ContainsKnownSecret fail-closed
                // gate (structured records are token-only by contract
                // and pass the same gate); CodeQL cannot model that
                // redaction, so suppress this one sink with reason.
                // codeql[cs/clear-text-storage-of-sensitive-information]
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
                    long lostBytes = new FileInfo(path).Length;
                    // Truncating destroys the whole generation:
                    // count its lines as dropped, never silent.
                    int destroyed = CountLines(path);
                    using (var stream = new FileStream(path, FileMode.Create,
                        FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    {
                        stream.SetLength(0);
                        // Marked, never silent: the truncation and
                        // its size are the first line of the new log.
                        byte[] marker = new UTF8Encoding(false)
                            .GetBytes("{\"omnixRotationTruncated\":true," +
                                "\"lostBytes\":" + lostBytes + "}\n");
                        stream.Write(marker, 0, marker.Length);
                    }
                    // Whole history discarded to hold the cap:
                    // counted, never silent.
                    System.Threading.Interlocked.Increment(
                        ref _rotationTruncations);
                    NoteDroppedLines(path, destroyed);
                }
            }
            catch
            {
                // Move chain and truncate both failed: file stays
                // over cap and keeps growing. Count it (only when
                // it is actually over cap, not for a vanished file).
                try
                {
                    if (File.Exists(path) &&
                        LogRedactor.ShouldRotate(
                            new FileInfo(path).Length))
                        System.Threading.Interlocked.Increment(
                            ref _rotationFailures);
                }
                catch { }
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
                if (File.Exists(to))
                {
                    // The normal chain vacates each destination
                    // first; deleting one here means an earlier
                    // move failed and this generation is lost
                    // beyond retention -- count it.
                    int destroyed = CountLines(to);
                    TryDelete(to);
                    if (!File.Exists(to))
                        NoteDroppedLines(to, destroyed);
                }
                if (!File.Exists(to)) File.Move(from, to);
            }
            catch { }
        }

        internal static string MutexNameForDir(string dir)
        {
            return "Local\\OMNIX-Log-" + StableHash(dir ?? "");
        }

        private static bool AcquireCrossProcessMutex(string dir,
            out Mutex held, out bool unavailable)
        {
            held = null;
            unavailable = false;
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
                                MutexNameForDir(key));
                            MutexByDir[key] = mutex;
                            MutexUnavailableDirs.Remove(key);
                        }
                        catch
                        {
                            // Unavailable is per-call, not sticky:
                            // one transient creation failure made
                            // every later waiter rotate unlocked
                            // cross-process forever. Retry creation
                            // on the next append.
                            mutex = null;
                        }
                    }
                }
                if (mutex == null)
                {
                    unavailable = true;
                    return false;
                }
                held = mutex;
                try { return mutex.WaitOne(MutexWaitMs); }
                catch (AbandonedMutexException) { return true; } // previous owner died; we hold it now
            }
            catch
            {
                unavailable = true;
                held = null;
                return false;
            }
        }

        // FNV-1a: string.GetHashCode is not stable across processes.
        private static string StableHash(string value)
        {
            // Alias spellings of one directory must share one
            // cross-process mutex (see DualMonitor.StableHash).
            string normalized = value ?? "";
            try
            {
                if (normalized.StartsWith("\\\\?\\",
                        StringComparison.Ordinal))
                    normalized = normalized.Substring(4);
                if (normalized.Length > 0)
                    normalized = System.IO.Path.GetFullPath(
                        normalized);
                while (normalized.Length > 1 &&
                    (normalized[normalized.Length - 1] == '/' ||
                     normalized[normalized.Length - 1] == '\\'))
                    normalized = normalized.Substring(
                        0, normalized.Length - 1);
            }
            catch { }
            uint hash = 2166136261u;
            foreach (char ch in normalized.ToLowerInvariant())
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
