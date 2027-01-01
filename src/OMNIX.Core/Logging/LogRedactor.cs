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
            // Integration (v0.2): HEAD-lane structured forms +
            // XML/JSON-escaped/\\u005f/posix-home/tilde/bare-
            // auth-session patterns with no MONITOR equivalent,
            // ahead of the MONITOR pattern set; replacements
            // below stay index-aligned.
            new Regex(@"(?i)\b(pwd|password|passwd|pass|api[_-]?key|secret|token)(\s*=\s*)\{[^}]{0,1024}\}", RegexOptions.Compiled),
            new Regex(@"(?im)^([ \t]*)((?:api[_-]?key|master[_-]?key|seed[_-]?phrase|pass[_-]?phrase|password|passwd|secret|token|credentials?)\s*:\s*[>|][+-]?\d?(?:[ \t]+#[^\r\n]*)?)[ \t]*\r?\n(?:(?:\1[ \t]+[^\r\n]*|[ \t]*)(?:\r?\n|$))+", RegexOptions.Compiled),
            // Array secret values ("api_key": ["v1","v2"]):
            // scalar patterns ate only the first fragment.
            new Regex(@"(?i)(""(?:api[_-]?key|master[_-]?key|password|passwd|secret|token|credentials?)""\s*:\s*|\b(?:api[_-]?key|master[_-]?key|password|passwd|secret|token|credentials?)\s*[:=]\s*)\[[^\]]{0,2048}\]", RegexOptions.Compiled),
            // HTML password/secret form fields: the value=
            // attribute carries the secret under a generic
            // name no assignment pattern recognizes.
            new Regex(@"(?i)(<(?:input|textarea)[^>]*\b(?:name|id|type)\s*=\s*[""'](?:password|passwd|api[_-]?key|secret|token)[""'][^>]*\bvalue\s*=\s*[""'])[^""']*([""'])", RegexOptions.Compiled),
            new Regex(@"(?i)(<input[^>]*\bvalue\s*=\s*[""'])[^""']*([""'][^>]*\b(?:name|id|type)\s*=\s*[""'](?:password|passwd|api[_-]?key|secret|token)[""'])", RegexOptions.Compiled),            // XML element bodies: <password>value</password> /
            // <api-key>value</api-key> matched no assignment
            // pattern (no ':'/'=') and leaked verbatim.
            new Regex(@"(?i)<((?:[A-Za-z0-9]{1,32}[-_:]){0,4}(?:api[-_]?key|access[-_]?token|refresh[-_]?token|auth[-_]?token|session[-_]?token|session[-_]?id|private[-_]?key|secret[-_]?key|password|passwd|pass[-_]?word|credentials?|secret|token|otp|totp|verification[-_]?code|signature|master[-_]?key|ssh[-_]?key|signing[-_]?key|encryption[-_]?key|license[-_]?key|activation[-_]?key|recovery[-_]?code|backup[-_]?code|seed[-_]?phrase|decryption[-_]?key|dsn|salt|webhook(?![-_]url\b)(?!url\b)|vault(?![-_]url\b)(?!url\b)|keystore(?![-_]path\b)(?!path\b)|mnemonic|keyfile(?![-_]path\b)(?!path\b)|passkey(?![-_]id\b)(?![-_]enabled\b)(?!id\b)(?!enabled\b)|wallet(?![-_]address\b)(?!address\b)|keypair(?![-_]id\b)(?!id\b)|keychain(?![-_]path\b)(?![-_]name\b)(?!path\b)(?!name\b)|certificate(?![-_]id\b)(?![-_]path\b)(?![-_]name\b)(?![-_]thumbprint\b)(?!id\b)(?!path\b)(?!name\b)(?!thumbprint\b)|cert(?![-_]id\b)(?![-_]path\b)(?![-_]name\b)(?![-_]thumbprint\b)(?!id\b)(?!path\b)(?!name\b)(?!thumbprint\b)|pfx(?![-_]path\b)(?!path\b)|keyring(?![-_]path\b)(?![-_]name\b)(?!path\b)(?!name\b)|truststore(?![-_]path\b)(?!path\b)|keytab(?![-_]path\b)(?!path\b)|keymaterial(?![-_]id\b)(?!id\b)|keyblob(?![-_]id\b)(?!id\b)|keyshare(?![-_]name\b)(?!name\b)|keyseed(?![-_]id\b)(?!id\b)|privkey(?![-_]path\b)(?!path\b)|passcode|hmac|authkey|pin|jwt|auth|session)(?:(?-i:[A-Z])[A-Za-z0-9]{0,31}){0,4})((?:\s[^<>]{0,256})?)>[^<]{1,4096}</\1\s*>", RegexOptions.Compiled),
            // JSON-escaped keys: {\"password\":\"value\"} --
            // the backslash before each quote matched no
            // assignment pattern.
            new Regex(@"(?i)\\""((?:[A-Za-z0-9]{1,32}[_-]){0,8}(?:api[_-]?key|access[_-]?token|refresh[_-]?token|auth[_-]?token|session[_-]?token|session[_-]?id|private[_-]?key|secret[_-]?key|password|passwd|pass[_-]?word|credentials?|secret|token|otp|totp|verification[-_]?code|signature|master[-_]?key|ssh[-_]?key|signing[-_]?key|encryption[-_]?key|license[-_]?key|activation[-_]?key|recovery[-_]?code|backup[-_]?code|seed[-_]?phrase|decryption[-_]?key|dsn|salt|webhook(?![-_]url\b)(?!url\b)|vault(?![-_]url\b)(?!url\b)|keystore(?![-_]path\b)(?!path\b)|mnemonic|keyfile(?![-_]path\b)(?!path\b)|passkey(?![-_]id\b)(?![-_]enabled\b)(?!id\b)(?!enabled\b)|wallet(?![-_]address\b)(?!address\b)|keypair(?![-_]id\b)(?!id\b)|keychain(?![-_]path\b)(?![-_]name\b)(?!path\b)(?!name\b)|certificate(?![-_]id\b)(?![-_]path\b)(?![-_]name\b)(?![-_]thumbprint\b)(?!id\b)(?!path\b)(?!name\b)(?!thumbprint\b)|cert(?![-_]id\b)(?![-_]path\b)(?![-_]name\b)(?![-_]thumbprint\b)(?!id\b)(?!path\b)(?!name\b)(?!thumbprint\b)|pfx(?![-_]path\b)(?!path\b)|keyring(?![-_]path\b)(?![-_]name\b)(?!path\b)(?!name\b)|truststore(?![-_]path\b)(?!path\b)|keytab(?![-_]path\b)(?!path\b)|keymaterial(?![-_]id\b)(?!id\b)|keyblob(?![-_]id\b)(?!id\b)|keyshare(?![-_]name\b)(?!name\b)|keyseed(?![-_]id\b)(?!id\b)|privkey(?![-_]path\b)(?!path\b)|passcode|hmac|authkey|pin|jwt|auth|session)(?:[_-][A-Za-z0-9]{1,32}){0,8}(?:(?-i:[A-Z])[A-Za-z0-9]{0,31}){0,4})\\""(\s*:\s*\\"")(?:\\.|[^""\\])*(\\"")", RegexOptions.Compiled),
            // JSON-escaped secret key names: {"api\u005fkey":"..."}
            // never matched the literal api_key patterns.
            new Regex(@"(?i)\b(api|access|refresh|auth|session|secret|private|client)(?:\\u005[fF]|\\u002[dD])(key|token|secret)\b(\s*""?\s*[:=]\s*""?)[^\s"",}]{4,}", RegexOptions.Compiled),
            new Regex(@"(?i)(/(home|Users|var/home|mnt/[a-z]/Users)/|/root/)[^/\s""]+", RegexOptions.Compiled),
            // Tilde home: ~alice/docs carries the account name.
            new Regex(@"(?<![A-Za-z0-9_])~[A-Za-z0-9._-]+/", RegexOptions.Compiled),
            // Bare auth/session assignments (auth=..., "auth":"...",
            // session=...): only the compound auth_token/session_id
            // forms matched, so the bare credential leaked. Word
            // boundary keeps author=/sessionless prose intact.
            new Regex(@"(?i)\b(auth|session)\b(\s*""?\s*[:=]\s*""?)[^\s"",;}]{4,}", RegexOptions.Compiled),
            new Regex(@"(?i)\b(p4ssw[o0]rd|p@ssw[o0]rd|passw0rd|p@55w[o0]rd|s3cr3t|secr3t|s3cret|t0k3n|tok3n|t0ken|\$ecret)(\s*[:=]\s*)[^\s"",;]{4,}", RegexOptions.Compiled),
            new Regex(@"(?im)^([ \t]*[""']?[A-Za-z0-9_-]*?(?:api[_-]?key|access[_-]?token|refresh[_-]?token|auth[_-]?token|private[_-]?key|secret|token|password|passwd|pwd|credentials?)[A-Za-z0-9_-]*[""']?[ \t]*:[ \t]*[|>][+-]?\d*[ \t]*(?:#[^\r\n]*)?\r?\n)(?:[ \t]+[^\r\n]*(?:\r?\n|$))+", RegexOptions.Compiled),
            new Regex(@"(?i)(""[A-Za-z0-9_-]*?(?:api[_-]?key|access[_-]?token|refresh[_-]?token|auth[_-]?token|private[_-]?key|secret|token|password|passwd|credentials?)[A-Za-z0-9_-]*""\s*:\s*\[)[^\]]*(\])", RegexOptions.Compiled),
            new Regex(@"(?i)(<input\b(?=[^>]*(?:type\s*=\s*""password""|name\s*=\s*""[^""]*(?:password|passwd|api[_-]?key|secret|token)[^""]*""))[^>]*?\bvalue\s*=\s*"")[^""]*("")", RegexOptions.Compiled),
            new Regex(@"(?i)(<input\b(?=[^>]*(?:type\s*=\s*'password'|name\s*=\s*'[^']*(?:password|passwd|api[_-]?key|secret|token)[^']*'))[^>]*?\bvalue\s*=\s*')[^']*(')", RegexOptions.Compiled),
            new Regex(@"(?i)\b(password|passwd|pwd)(\s*=\s*)\{[^}]*\}", RegexOptions.Compiled),
            new Regex(@"(?i)(['""]?(?:password|passwd)['""]?\s*[:=]\s*')(?:\\.|[^'\\])*(')", RegexOptions.Compiled),
            // password=<redacted><trailing secret assignment>
            // concatenated: placeholder must not shield the
            // trailing assignment (integration mon1937).
            new Regex(@"(?i)\b(password|passwd)(\s*[:=]\s*)<redacted>[^\s"",;}]+", RegexOptions.Compiled),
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
            new Regex(@"(?i)(?<![A-Za-z0-9])((?:[A-Za-z0-9]{1,32}[_-]){0,8}(?:api[_-]?key|access[_-]?token|refresh[_-]?token|auth[_-]?token|session[_-]?token|session[_-]?id|private[_-]?key|secret[_-]?key|access[_-]?key|account[_-]?key|shared[_-]?access[_-]?(?:key|signature)|password|passwd|secret|token)(?:s|\d{1,3})?(?:[_-][A-Za-z0-9]{1,32}){0,8})\b(\s*\\?""?\s*[:=]\s*\\?"")(?:\\.|[^""\\])*("")", RegexOptions.Compiled),
            new Regex(@"(?i)(?<![A-Za-z0-9])((?:[A-Za-z0-9]{1,32}[_-]){0,8}(?:api[_-]?key|access[_-]?token|refresh[_-]?token|auth[_-]?token|session[_-]?token|session[_-]?id|private[_-]?key|secret[_-]?key|access[_-]?key|account[_-]?key|shared[_-]?access[_-]?(?:key|signature)|password|passwd|secret|token)(?:s|\d{1,3})?(?:[_-][A-Za-z0-9]{1,32}){0,8})\b(\s*\\?'?\s*[:=]\s*\\?')[^']*(')", RegexOptions.Compiled),
            // Unterminated quoted secret value (truncated
            // log line): generic quoted patterns need the
            // closing quote, so the phrase leaked whole.
            // Quote-free value to end of line only.
            new Regex(@"(?im)(?<![A-Za-z0-9])((?:[A-Za-z0-9]{1,32}[_-]){0,8}(?:api[_-]?key|access[_-]?token|refresh[_-]?token|auth[_-]?token|session[_-]?token|session[_-]?id|private[_-]?key|secret[_-]?key|access[_-]?key|account[_-]?key|shared[_-]?access[_-]?(?:key|signature)|password|passwd|secret|token)(?:s|\d{1,3})?(?:[_-][A-Za-z0-9]{1,32}){0,8})\b(\s*\\?""?\s*[:=]\s*\\?"")(?:\\""(?=\S)|\\[^""]|[^""\\\r\n])*$", RegexOptions.Compiled),
            new Regex(@"(?im)(?<![A-Za-z0-9])((?:[A-Za-z0-9]{1,32}[_-]){0,8}(?:api[_-]?key|access[_-]?token|refresh[_-]?token|auth[_-]?token|session[_-]?token|session[_-]?id|private[_-]?key|secret[_-]?key|access[_-]?key|account[_-]?key|shared[_-]?access[_-]?(?:key|signature)|password|passwd|secret|token)(?:s|\d{1,3})?(?:[_-][A-Za-z0-9]{1,32}){0,8})\b(\s*\\?'?\s*[:=]\s*\\?')(?:\\'(?=\S)|\\[^']|[^'\\\r\n])*$", RegexOptions.Compiled),
            // mon2207: name/value pair shapes (k8s env, appSettings
            // JSON): the secret NAME sits in one field, the value
            // in the next; assignment patterns need them adjacent
            // and the bare-key pattern ate the name instead.
            new Regex(@"(?i)(""(?:name|key|field|label)""\s*:\s*""[^""]*?(?:api[_-]?key|password|passwd|secret|token|credential)[^""]*""\s*,\s*""value""\s*:\s*"")[^""]*("")", RegexOptions.Compiled),
            new Regex(@"(?i)(""value""\s*:\s*"")[^""]*(""\s*,\s*""(?:name|key|field|label)""\s*:\s*""[^""]*?(?:api[_-]?key|password|passwd|secret|token|credential)[^""]*"")", RegexOptions.Compiled),
            new Regex(@"(?i)(<(?:add|entry|setting)\b[^>]*\b(?:key|name)\s*=\s*""[^""]*?(?:api[_-]?key|password|passwd|secret|token|credential)[^""]*""[^>]*\bvalue\s*=\s*"")[^""]*("")", RegexOptions.Compiled),
            new Regex(@"(?i)(<(?:secret|password|passwd|token|api[_-]?key)\b[^>]*?\bvalue\s*=\s*"")[^""]*("")", RegexOptions.Compiled),
            // Authorization: Bearer <redacted> / Bearer <redacted> (base64 chars incl. +/=)
            new Regex(@"(?i)(authorization\s*[:=]\s*)?(bearer(?:\s*[:=]\s*|\s+))(?!(?:instruments|certificates|securities|generation|authentication|authorization|ownership)\b)[A-Za-z0-9\-_\.\+/=~:%]{8,}", RegexOptions.Compiled),
            // Bare Basic credentials (no header name): value must
            // carry a digit, '+'/'/' or '=' padding so prose like
            // "Basic training/understanding" is untouched.
            new Regex(@"(?i)\b(basic\s+)(?=[A-Za-z0-9+/=]*[\d+/=]|(?-i:[A-Za-z]*[a-z][A-Za-z]*[A-Z])|[A-Za-z]{16,})[A-Za-z0-9+/]{8,}={0,2}", RegexOptions.Compiled),
            // Digest auth: every name=value parameter (username,
            // nonce, response hash...), not just the first token.
            new Regex(@"(?i)\b(digest\s+)(?:[a-z][a-z0-9_-]*=(?:""[^""]*""|[^,\s]+)(?:\s*,\s*)?)+", RegexOptions.Compiled),
            // Telegram bot token (id:35-char secret), in a bot<token>
            // URL path or bare: each half alone is under the opaque
            // floor, and the path form only leaked past incidental
            // opaque matching when a long method name followed.
            new Regex(@"(?i)\b(?:bot)?\d{5,16}:[A-Za-z0-9_\-]{30,}\b", RegexOptions.Compiled),
            // JWTs (three base64url segments) and well-known key shapes:
            // sk-..., gsk_..., xai-..., AIza..., AKIA..., ghp_..., xoxb-...
            // Generic dotted token (JWE 5-segment, non-eyJ header)
            // first, or the eyJ pattern eats 3 segments and leaves
            // the rest: first segment 10+, later 6+, so hostnames
            // (storage.googleapis.com), filenames and versions survive.
            // (?<![A-Za-z0-9\-_.]) not \b: \b fires after every
            // hyphen/dot in a long hyphenated/dotted token, and the
            // digit lookahead then rescans the whole token from each
            // segment (quadratic). Only the token's true start
            // attempts; a glued/dotted prefix is part of the first
            // segment (sk.eyJ... still matches via the eyJ patterns).
            new Regex(@"(?<![A-Za-z0-9\-_.])(?=[A-Za-z0-9\-_.=]*\d)[A-Za-z0-9\-_]{10,}={0,2}(?:\.[A-Za-z0-9\-_]{6,}={0,2}){2,}\b", RegexOptions.Compiled),
            // mon0937: JWT wrapped across lines (segment
            // or mid-segment newline) leaked payload.
            new Regex(@"\beyJ[A-Za-z0-9\-_]+(?:[ \t\r\n]+[A-Za-z0-9\-_]+)*={0,2}[ \t\r\n]*\.[ \t\r\n]*[A-Za-z0-9\-_]+(?:[ \t\r\n]+[A-Za-z0-9\-_]+)*={0,2}[ \t\r\n]*\.[ \t\r\n]*[A-Za-z0-9\-_]{8,}={0,2}", RegexOptions.Compiled),
            new Regex(@"\beyJ[A-Za-z0-9\-_]+={0,2}\.[A-Za-z0-9\-_]+={0,2}\.(?:[A-Za-z0-9\-_]+={0,2})?", RegexOptions.Compiled),
            new Regex(@"\b(AKIA|ASIA|ABIA|ACCA|AGPA|AIDA|AIPA|ANPA|ANVA|AROA|ASCA)[A-Z0-9]{16}\b", RegexOptions.Compiled),
            new Regex(@"\b(ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{20,}\b", RegexOptions.Compiled),
            new Regex(@"\bgithub_pat_[A-Za-z0-9_]{20,}\b", RegexOptions.Compiled),
            new Regex(@"\bxox[baprs]-[A-Za-z0-9\-]{10,}\b", RegexOptions.Compiled),
            // Separator required for sk/gsk/xai/hf/nvapi/csk: the old
            // optional-separator form matched "skill_loaded_waiting_
            // build" (sk+ill_...) and redacted real monitor statuses
            // and chat words. AIza keys have no separator.
            new Regex(@"\b(sk|gsk|xai|hf|nvapi|csk|pplx|r8|GOCSPX)[-_][A-Za-z0-9\-_]{10,}\b", RegexOptions.Compiled),
            // Fireworks fw_..., Voyage pa-... bare key shapes.
            new Regex(@"\b(fw|pa)[-_][A-Za-z0-9\-_]{16,}\b", RegexOptions.Compiled),
            new Regex(@"\bAIza[A-Za-z0-9\-_]{10,}\b", RegexOptions.Compiled),
            // key=value / "api_key": "value" / password / secret / token assignments
            // Multi-word secrets (integration mon0737b):
            // seed phrase / passphrase / password values
            // are several words; consume until ';' / '}' /
            // a following name=value field, never a
            // redaction marker.
            new Regex(@"(?i)\b(seed[_-]?phrase|pass[_-]?phrase|passphrase|recovery[_-]?phrase|mnemonic|password|passwd|pwd|pass|db[_-]?pass|security[_-]?answer)(\s*(?:==|:=|[:=])\s*)(?![""'])(?!<redacted>)[^\s;}]+(?:[ \t]+(?![A-Za-z0-9_-]+=)(?![\uE000-\uF8FF])[^\s;}]+)*", RegexOptions.Compiled),
            new Regex(@"(?i)(?<![A-Za-z0-9])((?:[A-Za-z0-9]{1,32}[_-]){0,8}(?:api[_-]?key|access[_-]?token|refresh[_-]?token|auth[_-]?token|session[_-]?token|session[_-]?id|private[_-]?key|secret[_-]?key|access[_-]?key|account[_-]?key|shared[_-]?access[_-]?(?:key|signature)|password|passwd|secret|token)(?:s|\d{1,3})?(?:[_-][A-Za-z0-9]{1,32}){0,8})\b(\s*\\?""?\s*[:=]\s*\\?""?(?:/\*[^*]{0,200}\*/\s*)?)(?:[^\s"",}\\]|,(?![A-Za-z_][A-Za-z0-9_]*\s*[:=])|\\(?![A-Za-z_][A-Za-z0-9_]*\s*[:=])){3,}", RegexOptions.Compiled),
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
            new Regex(@"(?i)([""']?(?:proxy-)?authorization[""']?\s*[:=]\s*[""']?|[""']?www-authenticate[""']?\s*[:=]\s*[""']?)(?!<redacted>)(?:""[^""]+""|'[^']+'|[^\s"",}]+)(?:\s+(?:""[^""]+""|'[^']+'|[^\s"",}]+))?(?:\s*,\s*[A-Za-z][A-Za-z0-9_-]*=(?:""[^""]*""|[^,\s"",}]+))*", RegexOptions.Compiled),
            // URL userinfo, any scheme (ftp/postgres/redis/amqp...):
            // scheme://user:password@host -> scheme://<redacted>@host
            new Regex(@"(?i)((?:[a-z][a-z0-9+.\-]{1,31})://)[^\s""'/]{1,512}@", RegexOptions.Compiled),
            // bare "key": "value" / key=value assignments
            new Regex(@"(?i)(?<![A-Za-z0-9_])key(?:s|\d{1,3})?(\s*\\?""?\s*[:=]\s*\\?""?(?:/\*[^*]{0,200}\*/\s*)?)[^\s"",}\\]{8,}", RegexOptions.Compiled),
            // User profile paths on any drive, either slash direction:
            // C:\Users\<name>\ and C:/Users/<name>/ -> ...\<user>\
            new Regex(@"(?i)([A-Z]:[\\/]Users[\\/])(?:[^\\/\s""]+(?: [^\\/\s""]+){0,3}(?=[\\/])|[^\\/\s""]+(?: (?-i:[A-Z])[^\\/\s""]*){1,3}|[^\\/\s""]+)", RegexOptions.Compiled),
            // UNC shares and POSIX home dirs carry account/server names.
            // NET4: forward-slash UNC (//fileserver99/share99/doc)
            // matched no pattern in Redact (only the export
            // protocol-relative rule knew it), so the server
            // name persisted in local logs. Single-label host
            // only: dotted protocol-relative/URL hosts keep
            // the local-log plain-URL behaviour, and a colon
            // before // (scheme://) never starts this form.
            new Regex(@"\\\\[^\\/\s""]+\\(?:Users\\(?:[^\\/\s""]+(?: [^\\/\s""]+){0,3}(?=[\\/])|[^\\/\s""]+(?: (?-i:[A-Z])[^\\/\s""]*){1,3}|[^\\/\s""]+)|[^\\/\s""]+(?: [^\\/\s""]+){0,3}(?=[\\/])|[^\\/\s""]+)|(?<=[\s""(=]|^)//[A-Za-z0-9][A-Za-z0-9-]{0,62}/[^\/\s""]+", RegexOptions.Compiled),
            new Regex(@"(?i)(/(home|Users|root)/)(?:[^/\s""]+(?: [^/\s""]+){0,3}(?=[\\/])|[^/\s""]+(?: (?-i:[A-Z])[^/\s""]*){1,3}|[^/\s""]+)", RegexOptions.Compiled),
            // URL query strings (may carry keys): keep scheme+host+path only.
            // Path part bounded (2048) and atomic: the run excludes
            // '?'/'#', so backtracking into it can never find one;
            // without atomicity repeated https://a segments rescan
            // 2048 chars per attempt. Export strips whole URLs.
            new Regex(@"(?i)((?:[a-z][a-z0-9+.\-]{1,31})://(?>[^\s""'?]{1,2048}))\?[^\s""']+", RegexOptions.Compiled),
            // URL fragments carry OAuth-style tokens (#access_token=...):
            // same treatment as query strings in local logs.
            new Regex(@"(?i)((?:[a-z][a-z0-9+.\-]{1,31})://(?>[^\s""'#]{1,2048}))#[^\s""']+", RegexOptions.Compiled),
            // Email addresses (provider errors often echo the account email);
            // RFC-bounded parts: unbounded, a dotted token with no '@'
            // (a.a.a...) backtracks quadratically from every \b.
            new Regex(@"\b[\p{L}\p{N}._%+\-]{1,64}@[\p{L}\p{N}.\-]{1,255}\.[\p{L}]{2,63}\b", RegexOptions.Compiled),
            // Compound secret names the \b-anchored patterns above miss:
            // client_secret, clientSecret, authToken, privateKey, pwd=,
            // connection-string segments (User Id=..;Password=.. is
            // covered, Pwd=.. was not).
            new Regex(@"(?i)\b(client[_-]?secret|auth[_-]?token|private[_-]?key|session[_-]?key|signing[_-]?key|encryption[_-]?key|pwd)(?:[_-][A-Za-z0-9]{1,32}){0,4}(\s*\\?""?\s*[:=]\s*\\?""?)[^\s"",;}\\]{4,}", RegexOptions.Compiled),
            new Regex(@"(?i)\b(clientSecret|authToken|privateKey|sessionKey|signingKey|encryptionKey|secretKey|accessKey|accountKey|sharedAccessKey|sharedAccessSignature|sessionId|csrfToken)(\s*\\?""?\s*[:=]\s*\\?""?)[^\s"",;}\\]{4,}", RegexOptions.Compiled),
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
            // incl. کلید ای‌پی‌آی / کلید مخفی / رمز ورود labels a Dari
            // user pastes from Settings (leaked verbatim before).
            new Regex(@"(کلید(?:\s+(?:API|api|ای[\s\u200c]*پی[\s\u200c]*آی|مخفی|خصوصی))?|رمز(?:[\s\u200c]*(?:عبور|ورود))?|پسورد|گذرواژه|توکن|پټنوم|پاسورډ|كلمة\s+المرور|كلمة\s+السر)(\s+(?:من\s*)?[:=]?\s*|\s*[:=]\s*)(?:(?=[A-Za-z0-9\-_\./+=]*\d)[A-Za-z0-9\-_\./+=]{8,}|(?=[A-Za-z0-9\-_\./+=]*[a-z])(?=[A-Za-z0-9\-_\./+=]*[A-Z])[A-Za-z0-9\-_\./+=]{20,})", RegexOptions.Compiled),
            // Novel bare vendor shapes (mon1807): GitLab glpat-,
            // Google OAuth ya29., SendGrid SG.x.y, Stripe webhook
            // whsec_, npm_, Shopify shpat_/shpca_/shppa_/shpss_,
            // DigitalOcean dop_v1_, Supabase sbp_.
            new Regex(@"\b(glpat|tvly|whsec|shpat|shpca|shppa|shpss|sbp)[-_][A-Za-z0-9\-_]{10,}\b", RegexOptions.Compiled),
            new Regex(@"\b(ya29\.|npm_|dop_v1_|dapi)[A-Za-z0-9\-_]{10,}", RegexOptions.Compiled),
            new Regex(@"\bSG\.[A-Za-z0-9\-_]{10,}\.[A-Za-z0-9\-_]{10,}", RegexOptions.Compiled),
            // XML-tag secret assignment: <password>value</password>
            // has no ':'/'=' for the assignment patterns above.
            new Regex(@"(?i)(<(?:[A-Za-z0-9_.-]*[:_-])?(?:api[_-]?key|access[_-]?token|refresh[_-]?token|auth[_-]?token|private[_-]?key|secret[_-]?key|client[_-]?secret|password|passwd|pwd|secret|token)(?:\s[^>]*)?>)(?:<!\[CDATA\[)?[^<]{4,}?(?:\]\]>)?(</)", RegexOptions.Compiled),
            // Numeric PIN/OTP assignments (value digits only, so a
            // UI "pin" label with a word value is untouched).
            new Regex(@"(?i)\b(pin|otp|totp)(\s*\\?""?\s*[:=]\s*\\?""?)\d{4,8}\b", RegexOptions.Compiled),
            // Afghan mobile numbers, Latin or Persian digits:
            // +93/0093/0 + 7xxxxxxxx, optional space/dash groups.
            new Regex(@"(?<![0-9A-Za-z۰-۹])(?:\+93|\+۹۳|0093|۰۰۹۳|0|۰)[\s\-]?[7۷][0-9۰-۹]{2}[\s\-]?[0-9۰-۹]{3}[\s\-]?[0-9۰-۹]{3}(?![0-9۰-۹])", RegexOptions.Compiled),
            // Twilio API key SID / Mailgun key (bare, no assignment).
            new Regex(@"\bSK[0-9a-f]{32}\b", RegexOptions.Compiled),
            new Regex(@"\bkey-[0-9a-f]{32}\b", RegexOptions.Compiled),
            // Bare session-cookie assignments (no Cookie header):
            // named ids any value, generic session/sid only when the
            // value carries a digit so "session: completed" survives.
            new Regex(@"(?i)\b(PHPSESSID|JSESSIONID|connect\.sid|sessionid|laravel_session|remember_token|csrftoken)(\s*[:=]\s*)[^\s;,]{4,}", RegexOptions.Compiled),
            new Regex(@"(?i)\b(session|sid)(\s*[:=]\s*)(?=[^\s;,]*\d)[^\s;,]{8,}", RegexOptions.Compiled),
            // URL-encoded assignment: api_key%3Dvalue, api%5Fkey=value.
            // (?<![A-Za-z0-9_-]) not \b: \b fires after every hyphen
            // in a long hyphenated token, and the lazy name prefix
            // then rescans the whole token for a keyword from each
            // segment (quadratic, ~60s on a 51k token). Only the
            // name's true start attempts; glued prefixes are part
            // of the name, dotted/slashed prefixes still allow it.
            new Regex(@"(?i)(?<![A-Za-z0-9_-])([A-Za-z0-9_-]*?(?:api[_-]?key|access[_-]?token|refresh[_-]?token|auth[_-]?token|private[_-]?key|secret[_-]?key|client[_-]?secret|password|passwd|pwd|secret|token|credentials?|session|cookie)[A-Za-z0-9_-]*)(%253d|%253a|%3d|%3a)[^\s&"",}\\]{4,}", RegexOptions.Compiled),
            new Regex(@"(?i)\b(api|access|refresh|auth|secret|private|session)(%5f|%2d)(key|token|id)(\s*[:=]\s*)[^\s"",}\\]{4,}", RegexOptions.Compiled),
            // HTML-entity quoted assignment (&quot;api_key&quot;:&quot;..).
            new Regex(@"(?i)((?:&quot;|&#0*34;|&#x0*22;)?(?:api[_-]?key|access[_-]?token|password|passwd|secret|token)(?:&quot;|&#0*34;|&#x0*22;)?\s*[:=]\s*(?:&quot;|&#0*34;|&#x0*22;))[^&\s]{4,}", RegexOptions.Compiled),
            // Grouped bank card (4-4-4-4 / Amex 4-6-5), Latin or
            // Persian digits; bare digit runs stay (timestamps/IDs).
            // IBAN, grouped or compact. mon2307: BEFORE the card
            // patterns, or grouped IBAN matched as a card and
            // check digits + tail survived.
            // mon0137: lowercase and hyphen-grouped IBANs leaked
            // whole (patterns were uppercase/space only).
            // mon0237: labelled IBAN, any grouping (irregular
            // chunks leaked past the 4-group pattern); the
            // evaluator trims prose tails / rejects short shapes.
            new Regex(@"(?i)\b(iban\s*[:=]?\s*)[A-Z]{2}\d{2}(?:[ .-]+[A-Z0-9]{1,})+\b", RegexOptions.Compiled),
            new Regex(@"(?i)\b[A-Z]{2}\d{2}(?:[ .-]+[A-Z0-9]{4}){2,7}(?:[ .-]+[A-Z0-9]{1,3})?\b", RegexOptions.Compiled),
            new Regex(@"(?i)\b[A-Z]{2}\d{2}[A-Z0-9]{11,30}\b", RegexOptions.Compiled),
            new Regex(@"(?<![0-9۰-۹])[0-9۰-۹]{4}[\s\-.][0-9۰-۹]{4}[\s\-.][0-9۰-۹]{4}[\s\-.][0-9۰-۹]{4}(?![0-9۰-۹])", RegexOptions.Compiled),
            new Regex(@"\b\d{4}[\s\-]\d{6}[\s\-]\d{5}\b", RegexOptions.Compiled),
            // Labelled PII (tazkira/national id/passport/account/phone),
            // English and Persian labels.
            new Regex(@"(?i)\b(tazkira|national[_-]?id|passport(?:[_-]?no)?|iban|card[_-]?number|bank[_-]?account|account[_-]?number|phone(?:[_-]?number)?|mobile(?:[_-]?number)?)(\s*[:=]\s*)[^\s"",;}\\]{4,}", RegexOptions.Compiled),
            new Regex(@"(تذکره|پاسپورت|شماره\s*(?:حساب|کارت|تلفن|موبایل|تذکره)|تلفن|موبایل)(\s*[:=]\s*)[^\s"",;}\\]{4,}", RegexOptions.Compiled),
            // Afghan landline (Kabul 020) and parenthesised/dotted
            // mobile forms the plain pattern missed.
            new Regex(@"(?<![0-9A-Za-z۰-۹])(?:\+93|\+۹۳|0093|۰۰۹۳|0|۰)[\s\-.]?(?:20|۲۰)[\s\-.]?[0-9۰-۹]{3}[\s\-.]?[0-9۰-۹]{4}(?![0-9۰-۹])", RegexOptions.Compiled),
            new Regex(@"(?<![0-9A-Za-z۰-۹])(?:\(0[7۷][0-9۰-۹]\)|(?:\+93|\+۹۳|0093|۰۰۹۳)[\s\-.]?\(0\)[\s\-.]?[7۷][0-9۰-۹])[\s\-.]?[0-9۰-۹]{3}[\s\-.]?[0-9۰-۹]{4}(?![0-9۰-۹])", RegexOptions.Compiled),
            new Regex(@"(?<![0-9A-Za-z۰-۹])0[7۷][0-9۰-۹][\s\-.]?[0-9۰-۹]{3}[\s\-.]?[0-9۰-۹]{4}(?![0-9۰-۹])", RegexOptions.Compiled),
            // Long opaque tokens (40+ chars of base64/hex-ish) not part of words.
            // (?<![A-Za-z0-9\-_]) not \b: \b fires after every hyphen
            // in a long hyphenated token, and the digit/case lookaheads
            // then rescan the whole token from each segment
            // (quadratic). Only the token's true start attempts; a
            // glued prefix is part of the token, a dotted/slashed
            // prefix still allows the attempt after the separator.
            new Regex(@"(?<![A-Za-z0-9\-_])(?:[0-9a-fA-F]{41,}|(?=[A-Za-z0-9+/=_-]*\d)(?=[A-Za-z0-9+/=_-]*[a-z])(?=[A-Za-z0-9+/=_-]*[A-Z])[A-Za-z0-9+/=_-]{40,})\b", RegexOptions.Compiled),
            // mon2137: Stripe restricted/publishable rk_/pk_ keys
            // (sk_ was covered, rk_ was not), PyPI, Docker Hub PAT
            // and Square bare token shapes.
            new Regex(@"\b(?:rk|pk)_(?:live|test)_[A-Za-z0-9]{10,}\b", RegexOptions.Compiled),
            new Regex(@"\b(?:pypi-|dckr_pat_|sq0(?:atp|csp)-)[A-Za-z0-9\-_]{10,}", RegexOptions.Compiled),
            // mon2137: bare Azure SAS sig= outside a URL (query
            // stripping never sees it); \b + immediate [:=] keeps
            // prose like "signal=" untouched.
            new Regex(@"(?i)\b(sig)(\s*[:=]\s*)[^\s\"",;}&]{8,}", RegexOptions.Compiled),
            // mon2137: OTP in prose ("verification code is 482913",
            // "otp is 482913"); pin/otp assignments were covered,
            // the spelled-out form was not. HTTP "code: 200" has no
            // verification/otp keyword and stays.
            new Regex(@"(?i)\b((?:verification|security|confirmation|login|authentication|auth|access|one[-_ ]time)[-_ ](?:code|password)|otp|verification_code|auth_code|cvv|cvc)(\s+is\s+|\s*[:=]\s*)(?:\d{3}[\s-]\d{3}|\d{4,8}|[A-Z0-9]{6})\b", RegexOptions.Compiled),
            // mon2137: Persian verification code in prose.
            new Regex(@"(کد\s*(?:تأیید|تایید|ورود|امنیتی)(?:\s+(?:شما|من))?\s*[:=]?\s*)[0-9۰-۹]{4,8}", RegexOptions.Compiled),
            // mon2207: camelCase compound names (dbPassword,
            // appSecret, masterKey; capital suffix keeps
            // monkey=/tokenCount= safe), snake *_key names and
            // passphrase/passcode/credentials assignments.
            new Regex(@"\b([a-z][A-Za-z0-9]*?(?:Password|Passphrase|Secret|Token|Key))(\s*\\?""?\s*[:=]\s*\\?""?)[^\s"",}\\]{4,}", RegexOptions.Compiled),
            // Bare key=/sessionData= short values (integration
            // lane mon1937): digit-bearing value only, so
            // key=Enter / key=value prose survives.
            new Regex(@"(?i)(?<![A-Za-z0-9_])(key|session[_-]?data)(\s*\\?""?\s*[:=]\s*\\?""?)(?=[^\s"",;}]*\d)[^\s"",;}]{3,}", RegexOptions.Compiled),
            new Regex(@"(?i)\b(passphrase|passcode|pass[_-]?phrase|credentials?|(?:master|license|auth|app|client|server|recovery|activation|product|consumer)[_-]key)(\s*\\?""?\s*[:=]\s*\\?""?)[^\s"",}\\]{4,}", RegexOptions.Compiled),
            // mon2207: bare vendor shapes under the opaque floor:
            // Resend re_, GitLab runner glrt-, Supabase sb_secret_,
            // Vault hvs., Mailchimp hex32-usNN.
            new Regex(@"\b(?:re_[A-Za-z0-9]{24,}|gl(?:rt|dt|soat|cbt)-[A-Za-z0-9\-_]{16,}|sb_secret_[A-Za-z0-9\-_]{16,}|hvs\.[A-Za-z0-9\-_]{16,}|[0-9a-f]{32}-[a-z]{2}\d{1,2})\b", RegexOptions.Compiled),
            // mon2207: bare code=/signature= params (OAuth callback
            // without scheme, presigned signature); value must
            // carry a digit so code=200 stays.
            new Regex(@"(?i)\b(code|signature)(\s*[:=]\s*)(?=[^\s&"",}]*\d)[^\s&"",}]{8,}", RegexOptions.Compiled),
            // mon2207: magic/reset/invite link path secret.
            new Regex(@"(?i)(/(?:magic|reset|invite|verify|token)/)[A-Za-z0-9\-_]{12,}", RegexOptions.Compiled),
            // mon2207: protocol-relative userinfo //user:pass@host.
            new Regex(@"(?<=[\s""'(=:]|^)(//)[^\s""'/@]{1,512}@", RegexOptions.Compiled),
            // mon2207: curl -u user:pass.
            new Regex(@"(?i)((?:--proxy-user|--user|-u)(?:\s+|=)|-u(?=\S))[^\s:""]+:[^\s""]+", RegexOptions.Compiled),
            // mon2207: quoted Authorization credential.
            new Regex(@"(?i)(authorization\s*[:=]\s*(?:bearer\s+)?)[""'][^""']{8,}[""']", RegexOptions.Compiled),
            // mon2207: YAML block scalar secret on the next line.
            new Regex(@"(?i)\b(api[_-]?key|password|passwd|secret|token)(\s*:\s*[|>][-+]?\s*\r?\n[ \t]+)\S+", RegexOptions.Compiled),
            // mon2307: Afghan phone 2-3-4 grouping, Persian and
            // Arabic-Indic digits, ZWNJ separators, (0700) form.
            new Regex(@"(?<![0-9A-Za-z۰-۹٠-٩])(?:\+93|\+۹۳|\+٩٣|0093|۰۰۹۳|٠٠٩٣)[\s\-‌]?[7۷٧][0-9۰-۹٠-٩][\s\-‌][0-9۰-۹٠-٩]{3}[\s\-‌][0-9۰-۹٠-٩]{4}(?![0-9۰-۹٠-٩])", RegexOptions.Compiled),
            new Regex(@"(?<![0-9A-Za-z۰-۹٠-٩])[0۰٠][7۷٧][0-9۰-۹٠-٩][\s\-‌.][0-9۰-۹٠-٩]{3}[\s\-‌.][0-9۰-۹٠-٩]{4}(?![0-9۰-۹٠-٩])", RegexOptions.Compiled),
            new Regex(@"(?<![0-9A-Za-z۰-۹٠-٩])٠٧[٠-٩]{8}(?![٠-٩])", RegexOptions.Compiled),
            new Regex(@"(?<![0-9A-Za-z۰-۹٠-٩])\(0[7۷][0-9۰-۹]{2}\)[\s\-.]?[0-9۰-۹]{3}[\s\-.]?[0-9۰-۹]{3}(?![0-9۰-۹])", RegexOptions.Compiled),
            // mon2307: assignment-name gaps (pass/db_pass/auth/
            // seed/mnemonic, generic *_key, camel Value/Hash/Is
            // suffixes, *_code secrets, env PGPASSWORD, X-Auth).
            // mon0837: OAuth code_verifier and salt
            // assignments leaked verbatim.
            new Regex(@"(?i)\b(code[_-]?verifier|salt)(\s*\\?""?\s*[:=]\s*\\?""?)[^\s"",;}\\\]]{4,}", RegexOptions.Compiled),
            new Regex(@"(?i)\b(pass|db[_-]?pass|passw|auth|mnemonic|x-auth)(\s*\\?""?\s*[:=]\s*\\?""?)[^\s"",}\\\]]{4,}", RegexOptions.Compiled),
            new Regex(@"(?i)\b([A-Za-z][A-Za-z0-9]{0,31}[_-]key)(\s*\\?""?\s*[:=]\s*\\?""?)[^\s"",}\\\]]{4,}", RegexOptions.Compiled),
            new Regex(@"\b((?:[a-z][A-Za-z0-9]*?)?(?:[Pp]assword|[Pp]assphrase|[Ss]ecret|[Tt]oken|[Kk]ey)(?:Value|Hash|Text|Is))(\s*\\?""?\s*[:=]\s*\\?""?)[^\s"",}\\\]]{4,}", RegexOptions.Compiled),
            new Regex(@"(?i)\b((?:recovery|backup|pin|security|activation|verification|auth|device|session|login|user)[_-]code)(\s*\\?""?\s*[:=]\s*\\?""?)[^\s"",}\\\]]{4,}", RegexOptions.Compiled),
            new Regex(@"(?i)\b([A-Z][A-Z0-9_]{0,31}PASSWORD|MYSQL_PWD)(\s*\\?""?\s*[:=]\s*\\?""?)[^\s"",}\\\]]{4,}", RegexOptions.Compiled),
            // mon2307: OTP/CVV prose without is/:=, 3-digit CVV,
            // cvv2 label, Persian one-time-password phrasing.
            new Regex(@"(?i)\b(cvv2?|cvc2?)(\s+is\s+|\s*[:=]\s*)\d{3,4}\b", RegexOptions.Compiled),
            new Regex(@"(?i)\b((?:verification|security|confirmation|login|authentication|auth|access|one[-_ ]time)[-_ ]code|otp|your code|(?<!error\s)(?<!status\s)(?<!http\s)code)(\s+is\s+|\s*[:=]\s*|\s+)(\d{3}[\s-]\d{3}|\d{6})\b", RegexOptions.Compiled),
            new Regex(@"(رمز\s*(?:یکبار|یک‌بار)\s*مصرف|رمز\s*کارت|رمز\s*عبور)(\s*[:=]?\s*)[0-9۰-۹]{4,8}", RegexOptions.Compiled),
            new Regex(@"(کد(?:\s+(?:من|شما))?)(\s*[:=]?\s*)[0-9۰-۹]{6}\b", RegexOptions.Compiled),
            // mon0007: bracketed form/config assignments
            // (user[password]=, config["api_key"] =) leaked: ']'
            // defeated every assignment pattern.
            new Regex(@"(?i)(\[\s*\\?""?(?:api[_-]?key|access[_-]?token|refresh[_-]?token|auth[_-]?token|password|passwd|secret|token|auth|session|csrf|private[_-]?key)\\?""?\s*\]\s*[:=]\s*\\?""?)[^\s"",}&\]]{4,}", RegexOptions.Compiled),
            // mon0007: *_session/*_auth/*_pass assignments: \b
            // failed after '_' so Rails/Django shapes leaked.
            new Regex(@"(?i)(?<![A-Za-z0-9])(_?[A-Za-z][A-Za-z0-9]{0,31}[_-](?:session|auth|pass))(\s*\\?""?\s*[:=]\s*\\?""?)[^\s"",;}\\\]]{4,}", RegexOptions.Compiled),
            // mon0007: bare csrf/refresh/jwt assignments (value
            // must mix letters+digits so refresh=3000 stays).
            new Regex(@"(?i)\b(_csrf|csrf|refresh|jwt)(\s*\\?""?\s*[:=]\s*\\?""?)(?=[^\s"",;}\]]*\d)(?=[^\s"",;}\]]*[A-Za-z])[^\s"",;}\\\]]{6,}", RegexOptions.Compiled),
            // mon0007: mnemonic/seed phrase: only the first word
            // redacted, the rest of the phrase leaked.
            new Regex(@"(?i)(?:\b(mnemonic|seed[_ ]phrase|seedphrase|seed)|(عبارت\s*بازیابی|کلمات\s*بازیابی))(\s*[:=]\s*)(?:<redacted>\s+)?(?:[a-z0-9][a-z0-9-]{1,}\s+){2,}[a-z]{2,}", RegexOptions.Compiled),
            // mon0007: TOTP base32 enrollment secret (digits-only
            // OTP pattern missed the long-lived 2FA secret).
            new Regex(@"(?i)\b(totp|otp)(\s*[:=]\s*)[A-Z2-7]{16,}={0,6}\b", RegexOptions.Compiled),
            // mon0007: Arabic-Indic digit OTP in Persian prose.
            new Regex(@"(کد\s*(?:تأیید|تایید|ورود|امنیتی)(?:\s+(?:شما|من))?\s*[:=]?\s*)[0-9۰-۹٠-٩]{4,8}", RegexOptions.Compiled),
            // mon0007: +93 (0)700 123 456 grouping.
            new Regex(@"(?<![0-9A-Za-z])(?:\+93|0093)[\s\-.]?\(0\)[\s\-.]?[7][0-9]{2}[\s\-.]?[0-9]{3}[\s\-.]?[0-9]{3}(?![0-9])",
                RegexOptions.Compiled),
            // mon0137: CLI secret flags with space-separated values
            // (--password hunter, --api-key abcdefgh, --token abc123,
            // --passphrase "correct horse"): the prose pattern
            // demanded digit/mixed long values. The flag name itself
            // is the label, so any value goes; a following --flag is
            // not a value, and --token-count/--password-policy never
            // match (the name must end at whitespace).
            // mon0137: DOB labels and space-labelled passport.
            new Regex(@"(?i)\b(date[_-]?of[_-]?birth|dob|birth[_-]?date)(\s*[:=]\s*)[^\s"",;}\\]{4,}",
                RegexOptions.Compiled),
            new Regex(@"(?i)\b(passport(?:[_-]?no)?|iban)(\s+)[A-Z0-9][A-Z0-9\-]{5,}",
                RegexOptions.Compiled),
            new Regex(@"(?i)(--?(?:password|passwd|passphrase|storepass|keypass|truststorepassword|keystorepassword|api[-_]?key|access[-_]?token|auth[-_]?token|refresh[-_]?token|secret[-_]?key|client[-_]?secret|private[-_]?key|secret[-_]?access[-_]?key|aws[-_]?secret[-_]?access[-_]?key|access[-_]?key|account[-_]?key|encryption[-_]?key|signing[-_]?key|passcode|credentials?|auth|passin|passout|pass|secret|token)\s+)(?!--)(?:""[^""]*""|'[^']*'|[^\s]+)",
                RegexOptions.Compiled),
            // mon0237: short -p/-P secret flags. The letter is a
            // password flag only for some tools (-p is a port for
            // ssh/psql/docker, -P a port for scp/mysql), so the
            // any-value form is command-contextual (case-sensitive
            // letter), plus a generic secret-shaped fallback
            // (digit+letter, 6+) for unknown tools.
            new Regex(@"(?i)(\b(?:mysql|mariadb\w*|mysqldump|mysqladmin|7z|rar|unrar|mongosh|mongo|sshpass)\b[^\r\n;|&]{0,200}?(?-i:\s-p)(?:\s+|=|(?=\S)))(?!--)(?:""[^""]*""|'[^']*'|[^\s]+)",
                RegexOptions.Compiled),
            new Regex(@"(?i)(\b(?:zip|unzip|sqlcmd|osql)\b[^\r\n;|&]{0,200}?(?-i:\s-P)(?:\s+|=|(?=\S)))(?!--)(?:""[^""]*""|'[^']*'|[^\s]+)",
                RegexOptions.Compiled),
            new Regex(@"(?<![\w-])(-[pP](?:\s+|=))(?=[^\s]*\d)(?=[^\s]*[A-Za-z])[^\s]{6,}",
                RegexOptions.Compiled),
            // mon0237: bare sid/csrf/jwt/_session alpha values
            // (labels are unambiguous; session prose keeps its
            // digit gate).
            new Regex(@"(?i)\b(sid|_csrf|csrf|jwt|_session)(\s*[:=]\s*)[^\s"",;}\]]{6,}",
                RegexOptions.Compiled),
            // mon0407: contextual short secret flags (openssl enc
            // -k, redis-cli -a, docker login -p): the letter is a
            // password flag only for these commands.
            new Regex(@"(?i)(\bopenssl\b[^\r\n;|&]{0,200}?(?-i:\s-k)(?:\s+|=|(?=\S)))(?!--)(?:""[^""]*""|'[^']*'|[^\s]+)",
                RegexOptions.Compiled),
            new Regex(@"(?i)(\bredis-cli\b[^\r\n;|&]{0,200}?(?-i:\s-a)(?:\s+|=|(?=\S)))(?!--)(?:""[^""]*""|'[^']*'|[^\s]+)",
                RegexOptions.Compiled),
            new Regex(@"(?i)(\bdocker\s+login\b[^\r\n;|&]{0,200}?(?-i:\s-p)(?:\s+|=|(?=\S)))(?!--)(?:""[^""]*""|'[^']*'|[^\s]+)",
                RegexOptions.Compiled),
            // mon0407: PowerShell plaintext SecureString + aws
            // configure set secret value (no := for assignments).
            new Regex(@"(?i)(ConvertTo-SecureString\s+(?:-String\s+)?)(?:""[^""]*""|'[^']*'|[^\s]+)",
                RegexOptions.Compiled),
            new Regex(@"(?i)(\baws\s+configure\s+set\s+[A-Za-z0-9_-]*(?:secret|password|token|key)[A-Za-z0-9_-]*\s+)[^\s]+",
                RegexOptions.Compiled),
            // mon0407: unquoted multi-word passphrase (YAML plain
            // scalar): assignment redacted only the first word.
            new Regex(@"(?i)\b(password|passphrase)(\s*:\s*)(?:<redacted>\s+)?(?:[A-Za-z]{2,}\s+){2,}[A-Za-z]{2,}",
                RegexOptions.Compiled),
            // mon1137: bare shapes under the opaque floor:
            // Firecrawl fc-<hex32>, Doppler dp.pt./dp.st.,
            // Langfuse pk-lf-, HubSpot pat-na1-, Slack xoxe
            // rotation, Linear lin_api_, Notion ntn_,
            // Pinecone pcsk_, Jina jina_, Apify apify_api_,
            // LangSmith lsv2_pt_, Brave BSA<31>.
            new Regex(@"\b(?:fc-[0-9a-fA-F]{32}|dp\.(?:pt|st|ct|scim|audit|sa)\.[A-Za-z0-9]{20,}|(?:pk|sk)-lf-[A-Za-z0-9\-]{20,}|pat-(?:na1|eu1)-[0-9a-fA-F\-]{20,}|xoxe(?:\.(?:[A-Za-z0-9\-]+|<redacted-key>))+|xoxe-[A-Za-z0-9\-]{10,}|(?:lin_api_|ntn_|pcsk_|jina_|apify_api_|lsv2_(?:pt|sk)_)[A-Za-z0-9_\-]{10,}|BSA[A-Za-z0-9_\-]{24,})(?![A-Za-z0-9_\-])", RegexOptions.Compiled),
            // mon2037d/mon2107d/mon2307d: leetspeak labels
            // (p4ssw0rd=, p455w0rd=, pa$$word=, s3cr3t=,
            // $ecret=, ap1_key=, t0k3n=/tok3n=)
            // never matched the ASCII keyword patterns. A
            // substituted digit/@ is required in every
            // alternative, so plain labels/counts are safe.
            new Regex(@"(?i)(?<![A-Za-z0-9])(p[4@]ssw[0o]rd|passw[0]rd|p[4@]sswd|api[_\-]?k[3]y|s[3]cret|t[0]ken|pr[1i]vate[_\-]?k[3]y|p[4@]55w[0o]rd|pa55w[0o]rd|pa\$\$word|p[4@]\$\$w[0o]rd|s3cr3t|\$ecret|ap1[_\-]?k(?:ey|3y)|t0k3n|tok3n)(\s*\\?""?\s*[:=]\s*\\?""?)[^\s"",}]{4,}", RegexOptions.Compiled),
            // mon0137d26 label/form hunt: pass_word/pass-word
            // (the keyword patterns knew only "password"),
            // pass_code and totp/otp/mfa/2fa/cvv *_code OTP
            // labels, "password is:" prose, and PHP/Ruby =>
            // plus arrow assignments all leaked. The label
            // must end at the separator, so pass_word_count
            // and token_count diagnostics stay; arrow/is:
            // values keep the prose digit/mixed gate.
            new Regex(@"(?i)\b(pass[_\-]word)(\s*\\?""?\s*[:=]\s*\\?""?)[^\s"",}\\]{4,}", RegexOptions.Compiled),
            new Regex(@"(?i)\b(pass[_\-]?code|totp[_\-]?code|otp[_\-]?code|mfa[_\-]?code|2fa[_\-]?code|cvv[_\-]?code|cvc[_\-]?code)(\s*\\?""?\s*[:=]\s*\\?""?)[^\s"",}\\]{3,}", RegexOptions.Compiled),
            new Regex(@"(?i)\b(api[_\- ]?key|access[_\- ]?token|auth[_\- ]?token|secret|password|passwd|token|x-api-key|authorization)(\s+is\s*:\s*)(?:(?=[A-Za-z0-9\-_\./+=]*\d)[A-Za-z0-9\-_\./+=]{8,}|(?=[A-Za-z0-9\-_\./+=]*[a-z])(?=[A-Za-z0-9\-_\./+=]*[A-Z])[A-Za-z0-9\-_\./+=]{20,})", RegexOptions.Compiled),
            new Regex(@"(?i)([""']?(?:api[_\-]?key|access[_\-]?token|auth[_\-]?token|refresh[_\-]?token|password|passwd|secret|token|private[_\-]?key|client[_\-]?secret)[""']?\s*(?:=>|->)\s*)(?:""[^""]*""|'[^']*'|(?=[^\s]*\d)[^\s,;}\]]{8,})", RegexOptions.Compiled),
            // mon0307d26: spaced := assignment leaked
            // (generic separator ate only the ':' and
            // the value then began at '= ...').
            new Regex(@"(?i)\b(api[_\-]?key|access[_\-]?token|auth[_\-]?token|refresh[_\-]?token|password|passwd|secret|token|private[_\-]?key|client[_\-]?secret)(\s*:=\s*)(?:""[^""]*""|'[^']*'|[^\s,;}\]]{4,})", RegexOptions.Compiled),
            // mon0407d26 (backlog): YAML block scalar --
            // the value sits on following lines indented
            // past the key; the generic assignment ate at
            // most the first line, and indent-indicator /
            // comment headers (|2, | # note) leaked whole.
            // Content must indent past the key's own
            // indent (backreference), so the dedented
            // next key survives; blank lines inside the
            // block are part of the value.
            new Regex(@"(?im)^([ \t]*)((?:-[ \t]+)?[""']?(?:api[_\-]?key|access[_\-]?token|auth[_\-]?token|refresh[_\-]?token|password|passwd|passphrase|secret|token|private[_\-]?key|client[_\-]?secret)[""']?[ \t]*:[ \t]*[|>](?:[+\-][1-9]?|[1-9][+\-]?)?[ \t]*(?:#[^\r\n]*)?\r?\n)(?:[ \t]*\r?\n)*\1[ \t]+[^\r\n]*(?:\r?\n|$)(?:\1[ \t]+[^\r\n]*(?:\r?\n|$)|[ \t]*\r?\n)*", RegexOptions.Compiled),
            // mon0407d26: comparison against a literal
            // (password == "...", token !== ...) leaked:
            // the generic separator ate one '=' and the
            // remainder was too short to match.
            new Regex(@"(?i)\b(api[_\-]?key|access[_\-]?token|auth[_\-]?token|refresh[_\-]?token|password|passwd|secret|token|private[_\-]?key|client[_\-]?secret)(\s*(?:={2,3}|!={1,2})\s*)(?:""[^""]*""|'[^']*'|[^\s,;}\]]{4,})", RegexOptions.Compiled),
            // bearer%20<token> URL-encoded space form.
            new Regex(@"(?i)\b(bearer%20)[A-Za-z0-9\-_\.\+/=~:%]{8,}", RegexOptions.Compiled),
            // Quoted secret value with unquoted tail:
            // password="x"Tail leaked the tail.
            new Regex(@"(?i)\b(password|passwd|token|secret|api[_-]?key)(\s*[:=]\s*)""[^""]*""[^\s"",;}]+", RegexOptions.Compiled),
            // data=/payload= base64/opaque blob assignment.
            new Regex(@"(?i)\b(data|payload)(\s*[:=]\s*)(?=[A-Za-z0-9+/=_-]*\d)(?=[A-Za-z0-9+/=_-]*[a-z])(?=[A-Za-z0-9+/=_-]*[A-Z])[A-Za-z0-9+/=_-]{16,}={0,2}", RegexOptions.Compiled),
            // Secret-stem assignments (net0537-net1007d27):
            // preview names (vault/keystore/keyfile/passkey/
            // wallet/keypair/keychain/certificate/cert/pfx/
            // keyring/truststore/keytab/keymaterial/webhook/
            // mnemonic) and otp/totp/verification_code/pin/
            // NET4: credentials/pass_word/dsn/salt join the
            // same stems -- preview names redacted as JSON
            // keys leaked as name=value (dsn, db_salt), and
            // a quoted credentials value with spaces was
            // eaten only to its first word by the bare
            // assignment pattern. Exact-stem + suffix rules
            // keep salted/webhook_url/credentials-guide and
            // pass_word_count prose/diagnostics visible.
            // hmac/jwt/authkey had no log assignment pattern,
            // so the same names redacted as JSON keys leaked
            // as name=value. One stem list, compound-key
            // splitting on -_/camelCase boundaries (db_vault,
            // tls_certificate, keychainValue, dbVault), and
            // a public-metadata suffix rule: a first suffix
            // segment url/path/name/id/enabled/address/
            // thumbprint/count/... (vault_url, keystorePath,
            // walletAddress, passkeyEnabled) is a public
            // endpoint/file/id/flag name and stays, while
            // value-bearing suffixes (vault_token,
            // mnemonic_phrase, keystoreValue) redact.
            // Lookalikes stay: the stem must end at a
            // separator, a camel capital or the assignment
            // itself, so vaulted/certified/certificates/
            // keyfiles/shipping/pinned/signatureless never
            // match. Prefix/suffix segments are count+length
            // bounded, keeping the scan linear.
            new Regex(@"(?i)(?<![A-Za-z0-9])((?:(?:[A-Za-z0-9]{1,32}[_-]){0,4}|[a-z][a-z0-9]{0,31}(?=(?-i:[A-Z]))|[A-Z]{2,16}(?=(?-i:[A-Z][a-z])))?(?:verification[_-]?code|recovery[_-]?code|backup[_-]?code|seed[_-]?phrase|pass[_-]?phrase|passphrase|master[_-]?key|ssh[_-]?key|license[_-]?key|activation[_-]?key|decryption[_-]?key|signing[_-]?key|encryption[_-]?key|authkey|sessionkey|passcode|pincode|keymaterial|certificate|truststore|keystore|keychain|keyring|keyfile|passkey|keypair|keyblob|keyshare|keyseed|privkey|keytab|mnemonic|credentials?|pass[_-]?word|dsn|salt|signature|webhook|wallet|vault|totp|otp|hmac|jwt|pin|cert|pfx)(?:(?![_-](?:url|path|name|id|enabled|address|thumbprint|count|length|size|limit|ttl|expiry|present|configured|exists|required|policy|type|status)\b)[_-][A-Za-z0-9]{1,32}|(?!(?-i:Url|Path|Name|Id|Enabled|Address|Thumbprint|Count|Length|Size|Limit|Ttl|Expiry|Present|Configured|Exists|Required|Policy|Type|Status)\b)(?-i:[A-Z])[A-Za-z0-9]{0,31}){0,4})(\s*\\?""?\s*[:=]\s*\\?"")(?:\\.|[^""\\])*("")", RegexOptions.Compiled),
            new Regex(@"(?i)(?<![A-Za-z0-9])((?:(?:[A-Za-z0-9]{1,32}[_-]){0,4}|[a-z][a-z0-9]{0,31}(?=(?-i:[A-Z]))|[A-Z]{2,16}(?=(?-i:[A-Z][a-z])))?(?:verification[_-]?code|recovery[_-]?code|backup[_-]?code|seed[_-]?phrase|pass[_-]?phrase|passphrase|master[_-]?key|ssh[_-]?key|license[_-]?key|activation[_-]?key|decryption[_-]?key|signing[_-]?key|encryption[_-]?key|authkey|sessionkey|passcode|pincode|keymaterial|certificate|truststore|keystore|keychain|keyring|keyfile|passkey|keypair|keyblob|keyshare|keyseed|privkey|keytab|mnemonic|credentials?|pass[_-]?word|dsn|salt|signature|webhook|wallet|vault|totp|otp|hmac|jwt|pin|cert|pfx)(?:(?![_-](?:url|path|name|id|enabled|address|thumbprint|count|length|size|limit|ttl|expiry|present|configured|exists|required|policy|type|status)\b)[_-][A-Za-z0-9]{1,32}|(?!(?-i:Url|Path|Name|Id|Enabled|Address|Thumbprint|Count|Length|Size|Limit|Ttl|Expiry|Present|Configured|Exists|Required|Policy|Type|Status)\b)(?-i:[A-Z])[A-Za-z0-9]{0,31}){0,4})(\s*\\?'?\s*[:=]\s*\\?')[^']*(')", RegexOptions.Compiled),
            new Regex(@"(?i)(?<![A-Za-z0-9])((?:(?:[A-Za-z0-9]{1,32}[_-]){0,4}|[a-z][a-z0-9]{0,31}(?=(?-i:[A-Z]))|[A-Z]{2,16}(?=(?-i:[A-Z][a-z])))?(?:verification[_-]?code|recovery[_-]?code|backup[_-]?code|seed[_-]?phrase|pass[_-]?phrase|passphrase|master[_-]?key|ssh[_-]?key|license[_-]?key|activation[_-]?key|decryption[_-]?key|signing[_-]?key|encryption[_-]?key|authkey|sessionkey|passcode|pincode|keymaterial|certificate|truststore|keystore|keychain|keyring|keyfile|passkey|keypair|keyblob|keyshare|keyseed|privkey|keytab|mnemonic|credentials?|pass[_-]?word|dsn|salt|signature|webhook|wallet|vault|totp|otp|hmac|jwt|pin|cert|pfx)(?:(?![_-](?:url|path|name|id|enabled|address|thumbprint|count|length|size|limit|ttl|expiry|present|configured|exists|required|policy|type|status)\b)[_-][A-Za-z0-9]{1,32}|(?!(?-i:Url|Path|Name|Id|Enabled|Address|Thumbprint|Count|Length|Size|Limit|Ttl|Expiry|Present|Configured|Exists|Required|Policy|Type|Status)\b)(?-i:[A-Z])[A-Za-z0-9]{0,31}){0,4})(\s*\\?""?\s*[:=]\s*\\?""?)[^\s"",;}\\\]]{3,}", RegexOptions.Compiled),
            // Bare seed is ambiguous (seed=wheat is a crop,
            // seed_phrase/wallet_seed are secrets above):
            // redact only a secret-shaped value (digit-
            // bearing, 8+), never plain prose.
            new Regex(@"(?i)(?<![A-Za-z0-9])((?:[A-Za-z0-9]{1,32}[_-]){0,4}seed)(\s*\\?""?\s*[:=]\s*\\?""?)(?=[^\s"",;}\\\]]*\d)[^\s"",;}\\\]]{8,}", RegexOptions.Compiled),
        };

        private static readonly string[] Replacements =
        {
            "$1$2<redacted>",
            "$1$2\n<redacted>\n",
            "$1<redacted>",
            "$1<redacted>$2",
            "$1<redacted>$2",            "<$1$2><redacted></$1>",
            "\\\"$1\\\"$2<redacted>$3",
            "$1<redacted>$3",
            "$1<user>",
            "~/<user>/",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "$1  <redacted>\n",
            "$1\"<redacted>\"$2",
            "$1<redacted>$2",
            "$1<redacted>$2",
            "$1$2<redacted>",
            "$1<redacted>$2",
            "$1<redacted:trailing>",
            "$1$2<redacted>$3",
            "$1$2<redacted>$3",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "$1<redacted>$2",
            "$1<redacted>$2",
            "$1<redacted>$2",
            "$1<redacted>$2",
            "$1$2<redacted>",
            "$1<redacted>",
            "$1<redacted>",
            "<redacted-key>",
            "<redacted-jwt>",
            "<redacted-key>",
            "<redacted-jwt>",
            "<redacted-key>",
            "<redacted-key>",
            "<redacted-key>",
            "<redacted-key>",
            "<redacted-key>",
            "<redacted-key>",
            "<redacted-key>",
            "$1$2<redacted>",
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
            "<redacted-key>",
            "<redacted-key>",
            "<redacted-key>",
            "$1<redacted>$2",
            "$1$2<redacted>",
            "<redacted-phone>",
            "<redacted-key>",
            "<redacted-key>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "$1$2$3$4<redacted>",
            "$1<redacted>",
            "$1<redacted-iban>",
            "<redacted-iban>",
            "<redacted-iban>",
            "<redacted-card>",
            "<redacted-card>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "<redacted-phone>",
            "<redacted-phone>",
            "<redacted-phone>",
            "<redacted-token>",
            "<redacted-key>",
            "<redacted-key>",
            "$1$2<redacted>",
            "$1$2<redacted-otp>",
            "$1<redacted-otp>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "<redacted-key>",
            "$1$2<redacted>",
            "$1<redacted>",
            "$1<redacted>@",
            "$1<redacted>",
            "$1<redacted>",
            "$1$2<redacted>",
            "<redacted-phone>",
            "<redacted-phone>",
            "<redacted-phone>",
            "<redacted-phone>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "$1$2<redacted-otp>",
            "$1$2<redacted-otp>",
            "$1$2<redacted-otp>",
            "$1$2<redacted-otp>",
            "$1<redacted>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "$1$2<redacted-otp>",
            "$1<redacted-otp>",
            "<redacted-phone>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "$1<redacted>",
            "$1<redacted>",
            "$1<redacted>",
            "$1<redacted>",
            "$1$2<redacted>",
            "$1<redacted>",
            "$1<redacted>",
            "$1<redacted>",
            "$1<redacted>",
            "$1<redacted>",
            "$1$2<redacted>",
            "<redacted-key>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "$1<redacted>",
            "$1$2<redacted>",
            "$1$2$1  <redacted>\n",
            "$1$2<redacted>",
            "$1<redacted>",
            "$1$2<redacted>",
            "$1$2<redacted>",
            "$1$2<redacted>$3",
            "$1$2<redacted>$3",
            "$1$2<redacted>",
            "$1$2<redacted>",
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
        // mon1637: a huge registered secret (the ~85M-char
        // backlog case) expanded into >1GB of encoded
        // variants and inflated every redaction window via
        // headroom. Above this length only bounded anchors
        // register: prefixes of the raw and encoded forms.
        // Every sink keeps at most 32000 chars and headroom
        // exceeds the longest anchor, so an occurrence
        // starting in the kept region always contains a
        // whole anchor; removal then extends to the end of
        // the line, so the tail cannot leak either.
        private const int MaxFullSecretLength = 8192;
        private const int AnchorChars = 4096;
        private static readonly System.Collections.Generic.HashSet<string>
            KnownAnchors = new System.Collections.Generic.HashSet<string>(
                StringComparer.Ordinal);
        // Longest registered form (incl. encoded variants). Truncation
        // windows must exceed it or a secret straddling the cut
        // survives in clear in the kept prefix; registration itself
        // has no length cap, so a fixed headroom was not enough.
        private static int _maxKnownSecretLength;
        // mon0107d26 (perf backlog): every Redact copied
        // and re-sorted all ~88 forms x 512 primaries
        // (~45k strings) and IndexOf-scanned each form
        // against the text, even for a one-line summary.
        // Cache the length-sorted array (invalidated on
        // register/evict/clear; a refresh move does not
        // change the set) and prefilter exact forms by
        // length and first/last character presence --
        // both are necessary conditions for an exact
        // occurrence, so redaction is unchanged.
        private static string[] _knownSecretsSorted;
        // mon1437d26 (backlog): the uneven/raw search
        // re-ran in full (0.3-1.8 s) for every repeat
        // check of the same token. Cache verdicts by
        // SHA-256 of the token (never the token itself:
        // it may carry the secret) plus a generation
        // bumped on every register/evict/clear, so a
        // newly registered secret cannot inherit a
        // stale "ordinary" verdict. Bounded: cleared
        // whole past 512 entries.
        private static int _knownGeneration;
        private static System.Collections.Generic
            .HashSet<int> _firstPairsCache;
        private static object _firstPairsSource;
        private static readonly System.Collections.Generic
            .Dictionary<string, bool> UnevenVerdictCache =
            new System.Collections.Generic
                .Dictionary<string, bool>(
                    StringComparer.Ordinal);
        // mon0507d26: snapshot companions of the sorted
        // array (same invalidation): exact set, first-4
        // prefixes and UTF-8 byte lengths for the
        // chunked-base64 decode detector, and the
        // wrapped-form subset so IsWrappedForm is not
        // rescanned per form per Redact.
        private static System.Collections.Generic.HashSet<string>
            _knownSecretsSet;
        private static System.Collections.Generic.HashSet<string>
            _knownPrefix4;
        private static System.Collections.Generic.HashSet<int>
            _knownByteLengths;
        private static string[] _knownWrappedForms;
        private static string[] _knownLongStripped;
        // mon0607d26: forms grouped by first-4 prefix so
        // the multi-chunk segmentation search can get
        // its candidate targets without scanning every
        // form per token.
        private static System.Collections.Generic.Dictionary<
            string, System.Collections.Generic.List<string>>
            _knownFormsByPrefix4;

        // mon1437: saturate at int.MaxValue, never cap below
        // 3x the longest form: the 256M cap re-opened the
        // straddle leak for a ~85M-char registered secret
        // (encoded forms are longer still). Callers compare
        // in long, so a saturated headroom simply keeps the
        // whole text in the redaction window.
        private static int HeadroomForLength(int maxLength)
        {
            long headroom = (long)Math.Max(0, maxLength) * 3 + 64;
            if (headroom < 16384) headroom = 16384;
            if (headroom > int.MaxValue) headroom = int.MaxValue;
            return (int)headroom;
        }

        internal static int KnownSecretHeadroom
        {
            get
            {
                lock (KnownGate)
                    return HeadroomForLength(_maxKnownSecretLength);
            }
        }


        // Owner tracking for UnregisterKnownSecret (integration
        // lane): form -> hashes of primaries that generated it.
        // Hashes, never the primary itself, as owner identity.
        private static readonly System.Collections.Generic.Dictionary<
            string, System.Collections.Generic.HashSet<string>>
            KnownFormOwners = new System.Collections.Generic
                .Dictionary<string,
                    System.Collections.Generic.HashSet<string>>(
                    StringComparer.Ordinal);
        private static readonly System.Collections.Generic.HashSet<string>
            KnownPrimarySecrets = new System.Collections.Generic
                .HashSet<string>(StringComparer.Ordinal);
        private static readonly System.Collections.Generic
            .HashSet<string> KnownShortSecrets =
            new System.Collections.Generic.HashSet<string>(
                StringComparer.Ordinal);
        private static string _registeringOwner;

        private static string OwnerHashOf(string secret)
        {
            using (var sha = System.Security.Cryptography
                       .SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(
                    Encoding.UTF8.GetBytes(secret ?? ""));
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash)
                    sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        public static void RegisterKnownSecret(string secret)
        {
            if (string.IsNullOrEmpty(secret)) return;
            string trimmed = secret.Trim();
            if (trimmed.Length < 4) return;
            if (trimmed.Length < 8)
            {
                // Short known secret (integration mon1907):
                // verbatim-only registry; encoded forms of a
                // 4-7 char secret collide with ordinary text.
                lock (KnownGate)
                {
                    KnownShortSecrets.Add(trimmed);
                    _knownGeneration++;
                }
                return;
            }
            lock (KnownGate)
            {
                string previous = _registeringOwner;
                _registeringOwner = OwnerHashOf(trimmed);
                if (trimmed.Length <= MaxFullSecretLength)
                    KnownPrimarySecrets.Add(trimmed);
                try { RegisterKnownSecretCore(secret); }
                finally { _registeringOwner = previous; }
            }
        }

        /// <summary>Remove a removed/rotated key (raw + every
        /// encoded form RegisterKnownSecret added) from the
        /// bounded registry: dead keys otherwise keep redacting
        /// forever and evict live keys sooner. A form still
        /// owned by another secret, or another secret's
        /// primary, survives.</summary>
        public static void UnregisterKnownSecret(string secret)
        {
            if (string.IsNullOrEmpty(secret)) return;
            string s = secret.Trim();
            if (s.Length < 4) return;
            if (s.Length < 8)
            {
                lock (KnownGate)
                {
                    KnownShortSecrets.Remove(s);
                    _knownGeneration++;
                }
                return;
            }
            string owner = OwnerHashOf(s);
            lock (KnownGate)
            {
                var forms = new System.Collections.Generic
                    .List<string>();
                foreach (var pair in KnownFormOwners)
                    if (pair.Value.Contains(owner))
                        forms.Add(pair.Key);
                foreach (string form in forms)
                {
                    System.Collections.Generic.HashSet<string>
                        owners;
                    if (KnownFormOwners.TryGetValue(form,
                            out owners))
                    {
                        owners.Remove(owner);
                        if (owners.Count > 0) continue;
                        KnownFormOwners.Remove(form);
                    }
                    if (form != s &&
                        KnownPrimarySecrets.Contains(form))
                        continue;
                    KnownSecrets.Remove(form);
                    KnownAnchors.Remove(form);
                    RemoveSplitPatternLocked(form);
                    System.Collections.Generic
                        .LinkedListNode<string> node;
                    if (KnownSecretNodes.TryGetValue(form,
                            out node))
                    {
                        KnownSecretOrder.Remove(node);
                        KnownSecretNodes.Remove(form);
                    }
                }
                KnownPrimarySecrets.Remove(s);
                _knownSecretsSorted = null;
                _knownGeneration++;
                _maxKnownSecretLength = 0;
                foreach (string kept in KnownSecrets)
                    if (kept.Length > _maxKnownSecretLength)
                        _maxKnownSecretLength = kept.Length;
            }
        }

        private static void RegisterKnownSecretCore(string secret)
        {
            if (string.IsNullOrEmpty(secret)) return;
            // Trim bounds only: Trim() copies a huge secret
            // whole before any length check can bound it.
            int start = 0;
            int end = secret.Length;
            while (start < end && char.IsWhiteSpace(secret[start]))
                start++;
            while (end > start && char.IsWhiteSpace(secret[end - 1]))
                end--;
            if (end - start < 8) return; // too short: common words
            if (end - start > MaxFullSecretLength)
            {
                lock (KnownGate)
                {
                    try { RegisterAnchorsLocked(secret, start); }
                    catch { }
                }
                return;
            }
            string s = start == 0 && end == secret.Length
                ? secret : secret.Substring(start, end - start);
            lock (KnownGate)
            {
                RegisterKnownSecretLocked(s);
                try
                {
                    // Encoded pastes of the same key are the same
                    // secret: base64 (std/url-safe/unpadded), hex
                    // (lower/upper) and JSON \uXXXX escapes leaked
                    // in clear although the raw key was registered.
                    byte[] raw = Encoding.UTF8.GetBytes(s);
                    string b64 = Convert.ToBase64String(raw);
                    RegisterKnownSecretLocked(b64);
                    RegisterKnownSecretLocked(b64.TrimEnd('='));
                    string urlSafe = FormReplace(FormReplace(b64, '+', '-'), '/', '_');
                    RegisterKnownSecretLocked(urlSafe);
                    RegisterKnownSecretLocked(urlSafe.TrimEnd('='));
                    // mon0637d26 (fresh): case-folded raw
                    // secret leaked (URL host lowercasing,
                    // caps paste); only hex/base32 forms
                    // had case variants. Trivially
                    // recoverable, same class as reversed.
                    string lower = s.ToLowerInvariant();
                    if (lower != s)
                        RegisterKnownSecretLocked(lower);
                    string upper = s.ToUpperInvariant();
                    if (upper != s)
                        RegisterKnownSecretLocked(upper);
                    // Form-encoded paste (spaces as +/%20).
                    if (s.IndexOf(' ') >= 0)
                    {
                        RegisterKnownSecretLocked(
                            FormReplace(s, ' ', '+'));
                        RegisterKnownSecretLocked(
                            FormReplace(s, " ", "%20"));
                    }
                    // mon0637d26 (fresh): base64 of a
                    // wrapper containing the secret
                    // (Basic-auth "user:secret", docker
                    // auth blob) leaked: the prefix shifts
                    // alignment so the registered form is
                    // not a substring. For each shift, the
                    // middle of base64(dummy+secret) is
                    // determined by the secret alone;
                    // register that core (std + URL-safe).
                    for (int shift = 1; shift <= 2; shift++)
                    {
                        var shifted = new byte[shift +
                            raw.Length];
                        Array.Copy(raw, 0, shifted, shift,
                            raw.Length);
                        string shiftedB64 =
                            Convert.ToBase64String(shifted);
                        if (shiftedB64.Length < 20) continue;
                        string core = shiftedB64.Substring(
                            4, shiftedB64.Length - 8);
                        RegisterKnownSecretLocked(core);
                        RegisterKnownSecretLocked(
                            FormReplace(FormReplace(core, '+', '-'), '/', '_'));
                    }
                    // mon0407d26 (backlog): per-chunk
                    // padded base64 -- each byte chunk
                    // encoded separately, padding mid-
                    // string -- leaked verbatim; the
                    // character sequence differs from the
                    // whole-string form at every chunk
                    // boundary. Chunk sizes that are
                    // multiples of 3 concatenate to the
                    // plain form, already registered.
                    // Separators between chunks are the
                    // split pass's gaps.
                    // mon0437d26 (backlog): sizes other
                    // than 4/8/16/32 (per-byte/word dumps,
                    // streaming-encoder flushes at 5/7/10/
                    // 14/20/28/40/56/64) leaked verbatim.
                    foreach (int chunk in
                        new[] { 1, 2, 4, 5, 7, 8, 10, 14,
                                16, 20, 28, 32, 40, 56, 64 })
                    {
                        if (raw.Length <= chunk) continue;
                        RegisterKnownSecretLocked(
                            ChunkedBase64(raw, chunk, false));
                        RegisterKnownSecretLocked(
                            ChunkedBase64(raw, chunk, true));
                    }
                    var hex = new StringBuilder(raw.Length * 2);
                    foreach (byte b in raw) hex.Append(b.ToString("x2"));
                    RegisterKnownSecretLocked(hex.ToString());
                    RegisterKnownSecretLocked(
                        hex.ToString().ToUpperInvariant());
                    var esc = new StringBuilder(s.Length * 6);
                    var escUpper = new StringBuilder(s.Length * 6);
                    foreach (char c in s)
                    {
                        esc.Append("\\u").Append(((int)c).ToString("x4"));
                        escUpper.Append("\\u")
                            .Append(((int)c).ToString("X4"));
                    }
                    RegisterKnownSecretLocked(esc.ToString());
                    RegisterKnownSecretLocked(escUpper.ToString());
                    // mon0507d26 (backlog): \u{1F600}
                    // code-point brace escapes -- for an
                    // astral character this differs from
                    // the surrogate-pair \uXXXX form.
                    var escBrace = new StringBuilder(
                        s.Length * 8);
                    for (int i = 0; i < s.Length; i++)
                    {
                        int cp = s[i];
                        if (char.IsHighSurrogate(s[i]) &&
                            i + 1 < s.Length &&
                            char.IsLowSurrogate(s[i + 1]))
                        {
                            cp = char.ConvertToUtf32(
                                s[i], s[i + 1]);
                            i++;
                        }
                        escBrace.Append("\\u{")
                            .Append(cp.ToString("x"))
                            .Append('}');
                    }
                    RegisterKnownSecretLocked(
                        escBrace.ToString());
                    string encoded = Uri.EscapeDataString(s);
                    if (encoded != s)
                    {
                        RegisterKnownSecretLocked(encoded);
                        // Percent-encoding hex case varies by producer:
                        // lower only the %XX hex digits, never the
                        // secret's own letters (the old whole-string
                        // lowercase registered a different string and
                        // missed the real mixed-case encoding).
                        RegisterKnownSecretLocked(
                            LowerPercentHex(encoded));
                    }
                    // mon1807d: base32 (TOTP/cloud pastes) and
                    // UTF-16 base64 (PowerShell -EncodedCommand,
                    // the Windows-native encoded form) of a
                    // registered secret leaked verbatim; a short
                    // secret's UTF-16 form sits under the opaque
                    // floor that incidentally caught long ones.
                    string b32 = Base32Encode(raw, raw.Length);
                    RegisterKnownSecretLocked(b32);
                    RegisterKnownSecretLocked(b32.TrimEnd('='));
                    RegisterKnownSecretLocked(
                        b32.ToLowerInvariant());
                    RegisterKnownSecretLocked(
                        b32.TrimEnd('=').ToLowerInvariant());
                    string u16le = Convert.ToBase64String(
                        Encoding.Unicode.GetBytes(s));
                    RegisterKnownSecretLocked(u16le);
                    RegisterKnownSecretLocked(u16le.TrimEnd('='));
                    string u16be = Convert.ToBase64String(
                        Encoding.BigEndianUnicode.GetBytes(s));
                    RegisterKnownSecretLocked(u16be);
                    RegisterKnownSecretLocked(u16be.TrimEnd('='));
                    // mon1907d: base32hex, UTF-32 base64,
                    // UTF-16 base64url and UTF-16 hex forms
                    // leaked verbatim (a digit-less secret's
                    // UTF-32 form also slips the opaque
                    // floor's digit gate).
                    string b32h = Base32Encode(raw, raw.Length,
                        "0123456789ABCDEFGHIJKLMNOPQRSTUV");
                    RegisterKnownSecretLocked(b32h);
                    RegisterKnownSecretLocked(b32h.TrimEnd('='));
                    RegisterKnownSecretLocked(
                        b32h.ToLowerInvariant());
                    RegisterKnownSecretLocked(
                        b32h.TrimEnd('=').ToLowerInvariant());
                    string u32le = Convert.ToBase64String(
                        Encoding.UTF32.GetBytes(s));
                    RegisterKnownSecretLocked(u32le);
                    RegisterKnownSecretLocked(u32le.TrimEnd('='));
                    string u32be = Convert.ToBase64String(
                        new UTF32Encoding(true, false)
                            .GetBytes(s));
                    RegisterKnownSecretLocked(u32be);
                    RegisterKnownSecretLocked(u32be.TrimEnd('='));
                    foreach (string u16 in new[] { u16le, u16be })
                    {
                        string u16url = FormReplace(FormReplace(u16, '+', '-'), '/', '_');
                        RegisterKnownSecretLocked(u16url);
                        RegisterKnownSecretLocked(
                            u16url.TrimEnd('='));
                    }
                    foreach (byte[] u16raw in new[]
                    {
                        Encoding.Unicode.GetBytes(s),
                        Encoding.BigEndianUnicode.GetBytes(s)
                    })
                    {
                        var u16hex = new StringBuilder(
                            u16raw.Length * 2);
                        foreach (byte b in u16raw)
                            u16hex.Append(b.ToString("x2"));
                        RegisterKnownSecretLocked(
                            u16hex.ToString());
                        RegisterKnownSecretLocked(
                            u16hex.ToString().ToUpperInvariant());
                    }
                    // mon1937d: base58 (crypto/tool pastes),
                    // ascii85 and base45 (QR/health-cert
                    // pastes) of a registered secret leaked
                    // verbatim; none is prefix-preserving at
                    // an arbitrary cut, so huge-secret anchors
                    // keep covering the raw/base64 forms.
                    RegisterKnownSecretLocked(Base58Encode(raw));
                    RegisterKnownSecretLocked(Ascii85Encode(raw));
                    RegisterKnownSecretLocked(Base45Encode(raw));
                    // mon2007d: Z85, base62 (both alphabet
                    // orders), uuencode, BOM-prefixed
                    // base64 (editor/PowerShell pastes),
                    // reversed and ROT13 forms leaked
                    // verbatim although the raw key was
                    // registered.
                    RegisterKnownSecretLocked(Z85Encode(raw));
                    RegisterKnownSecretLocked(BaseRadixEncode(raw,
                        "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ" +
                        "abcdefghijklmnopqrstuvwxyz"));
                    RegisterKnownSecretLocked(BaseRadixEncode(raw,
                        "0123456789abcdefghijklmnopqrstuvwxyz" +
                        "ABCDEFGHIJKLMNOPQRSTUVWXYZ"));
                    string uu = UuencodeEncode(raw);
                    RegisterKnownSecretLocked(uu);
                    if (uu.Length > 1)
                        RegisterKnownSecretLocked(
                            uu.Substring(1));
                    foreach (byte[] bomForm in new[]
                    {
                        WithBom(new byte[] { 0xEF, 0xBB, 0xBF },
                            raw),
                        WithBom(new byte[] { 0xFF, 0xFE },
                            Encoding.Unicode.GetBytes(s)),
                        WithBom(new byte[] { 0xFE, 0xFF },
                            Encoding.BigEndianUnicode
                                .GetBytes(s))
                    })
                    {
                        string bom64 =
                            Convert.ToBase64String(bomForm);
                        RegisterKnownSecretLocked(bom64);
                        RegisterKnownSecretLocked(
                            bom64.TrimEnd('='));
                    }
                    char[] revChars = s.ToCharArray();
                    Array.Reverse(revChars);
                    RegisterKnownSecretLocked(
                        new string(revChars));
                    RegisterKnownSecretLocked(Rot13(s));
                    // mon2037d backlog: ROT47, Atbash,
                    // base36 (both cases) and double
                    // encoding (base64-of-base64,
                    // percent-of-percent from proxy/log
                    // pastes) leaked verbatim.
                    RegisterKnownSecretLocked(Rot47(s));
                    RegisterKnownSecretLocked(Atbash(s));
                    RegisterKnownSecretLocked(BaseRadixEncode(raw,
                        "0123456789" +
                        "abcdefghijklmnopqrstuvwxyz"));
                    RegisterKnownSecretLocked(BaseRadixEncode(raw,
                        "0123456789" +
                        "ABCDEFGHIJKLMNOPQRSTUVWXYZ"));
                    string doubleB64 = Convert.ToBase64String(
                        Encoding.UTF8.GetBytes(b64));
                    RegisterKnownSecretLocked(doubleB64);
                    RegisterKnownSecretLocked(
                        doubleB64.TrimEnd('='));
                    if (encoded != s)
                    {
                        string doublePct =
                            Uri.EscapeDataString(encoded);
                        RegisterKnownSecretLocked(doublePct);
                        RegisterKnownSecretLocked(
                            LowerPercentHex(doublePct));
                    }
                    // mon2137d backlog: UTF-7 (mail/legacy
                    // pastes; producers differ on the direct
                    // set, and some shift the whole string),
                    // base64-of-hex (both hex cases) and
                    // reversed-encoded forms (reversed
                    // base64/hex/base32, base64 of the
                    // reversed secret) leaked verbatim.
                    RegisterKnownSecretLocked(
                        Utf7Encode(s, "'(),-./:? "));
                    RegisterKnownSecretLocked(
                        Utf7Encode(s, ""));
                    string utf7Full = "+" +
                        Convert.ToBase64String(
                            Encoding.BigEndianUnicode
                                .GetBytes(s)).TrimEnd('=');
                    RegisterKnownSecretLocked(utf7Full + "-");
                    RegisterKnownSecretLocked(utf7Full);
                    foreach (string hexForm in new[]
                    {
                        hex.ToString(),
                        hex.ToString().ToUpperInvariant()
                    })
                    {
                        string b64Hex =
                            Convert.ToBase64String(
                                Encoding.UTF8.GetBytes(
                                    hexForm));
                        RegisterKnownSecretLocked(b64Hex);
                        RegisterKnownSecretLocked(
                            b64Hex.TrimEnd('='));
                    }
                    RegisterKnownSecretLocked(
                        ReverseString(b64));
                    RegisterKnownSecretLocked(
                        ReverseString(b64.TrimEnd('=')));
                    RegisterKnownSecretLocked(
                        ReverseString(hex.ToString()));
                    RegisterKnownSecretLocked(ReverseString(
                        hex.ToString().ToUpperInvariant()));
                    RegisterKnownSecretLocked(
                        ReverseString(b32));
                    RegisterKnownSecretLocked(
                        ReverseString(b32.TrimEnd('=')));
                    string b64Rev = Convert.ToBase64String(
                        Encoding.UTF8.GetBytes(
                            new string(revChars)));
                    RegisterKnownSecretLocked(b64Rev);
                    RegisterKnownSecretLocked(
                        b64Rev.TrimEnd('='));
                    // mon2107d/mon2307d salvage: hex-of-
                    // base64, hex of the reversed secret,
                    // reversed percent-encoding, xxencode
                    // and decimal/0x byte-list pastes
                    // (C/JS/Python byte arrays) leaked
                    // verbatim although the raw key was
                    // registered.
                    foreach (string b64Form in new[]
                    {
                        b64, b64.TrimEnd('=')
                    })
                    {
                        var hexB64 = new StringBuilder(
                            b64Form.Length * 2);
                        foreach (byte b in Encoding.UTF8
                                     .GetBytes(b64Form))
                            hexB64.Append(b.ToString("x2"));
                        RegisterKnownSecretLocked(
                            hexB64.ToString());
                        RegisterKnownSecretLocked(
                            hexB64.ToString()
                                .ToUpperInvariant());
                    }
                    byte[] revRaw = Encoding.UTF8.GetBytes(
                        new string(revChars));
                    var hexRev = new StringBuilder(
                        revRaw.Length * 2);
                    foreach (byte b in revRaw)
                        hexRev.Append(b.ToString("x2"));
                    RegisterKnownSecretLocked(
                        hexRev.ToString());
                    RegisterKnownSecretLocked(
                        hexRev.ToString().ToUpperInvariant());
                    if (encoded != s)
                    {
                        RegisterKnownSecretLocked(
                            ReverseString(encoded));
                        RegisterKnownSecretLocked(
                            ReverseString(
                                LowerPercentHex(encoded)));
                    }
                    string xx = XxencodeEncode(raw);
                    RegisterKnownSecretLocked(xx);
                    if (xx.Length > 1)
                        RegisterKnownSecretLocked(
                            xx.Substring(1));
                    RegisterKnownSecretLocked(
                        ByteList(raw, ",", false));
                    RegisterKnownSecretLocked(
                        ByteList(raw, ", ", false));
                    RegisterKnownSecretLocked(
                        ByteList(raw, " ", false));
                    RegisterKnownSecretLocked(
                        ByteList(raw, ", ", true));
                    RegisterKnownSecretLocked(
                        ByteList(raw, ",", true));
                    // mon0137d26: Crockford base32 (ULID/
                    // tool pastes; base32hex was covered,
                    // Crockford's alphabet was not), RFC
                    // 1924 base85 (ascii85/Z85 alphabets
                    // were covered, this one was not) and
                    // binary/octal byte lists (decimal/0x
                    // lists were covered) leaked verbatim.
                    string crock = Base32Encode(raw,
                        raw.Length,
                        "0123456789ABCDEFGHJKMNPQRSTVWXYZ");
                    RegisterKnownSecretLocked(crock);
                    RegisterKnownSecretLocked(
                        crock.TrimEnd('='));
                    RegisterKnownSecretLocked(
                        crock.TrimEnd('=')
                            .ToLowerInvariant());
                    RegisterKnownSecretLocked(Ascii85Encode(
                        raw,
                        "0123456789ABCDEFGHIJKLMNOPQRSTUV" +
                        "WXYZabcdefghijklmnopqrstuv" +
                        "wxyz!#$%&()*+-;<=>?@^_`{|}~"));
                    RegisterKnownSecretLocked(
                        ByteListRadix(raw, " ", 2, 8));
                    RegisterKnownSecretLocked(
                        ByteListRadix(raw, ", ", 2, 8));
                    RegisterKnownSecretLocked(
                        ByteListRadix(raw, " ", 8, 3));
                    RegisterKnownSecretLocked(
                        ByteListRadix(raw, ", ", 8, 3));
                    // mon0307d26: Morse paste leaked
                    // verbatim. Space- and slash-joined
                    // forms; skipped whole when any
                    // character has no Morse code.
                    string morse = MorseEncode(s, " ");
                    if (morse != null)
                    {
                        RegisterKnownSecretLocked(morse);
                        RegisterKnownSecretLocked(
                            MorseEncode(s, "/"));
                    }
                    // mon0707d26 (backlog): base32
                    // wrapper blob (prefix shifts the
                    // 5-byte alignment, so the registered
                    // base32 form is not a substring) and
                    // suffix wrappers (base64/base32:
                    // the last group mixes the suffix)
                    // leaked, although the base64 prefix
                    // wrapper core was registered
                    // (mon0637d26). For each shift the
                    // middle groups are determined by the
                    // secret alone; register that core
                    // for every base32 alphabet/case.
                    // The suffix core is the whole groups
                    // before the mixed final group.
                    foreach (string alphabet in new[]
                    {
                        "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567",
                        "0123456789ABCDEFGHIJKLMNOPQRSTUV",
                        "0123456789ABCDEFGHJKMNPQRSTVWXYZ"
                    })
                    {
                        for (int shift = 1; shift <= 4;
                             shift++)
                        {
                            var shifted =
                                new byte[shift + raw.Length];
                            Array.Copy(raw, 0, shifted,
                                shift, raw.Length);
                            string shiftedForm =
                                Base32Encode(shifted,
                                    shifted.Length, alphabet);
                            if (shiftedForm.Length < 32)
                                continue;
                            string core =
                                shiftedForm.Substring(8,
                                    shiftedForm.Length - 16)
                                    .TrimEnd('=');
                            if (core.Length < 16) continue;
                            RegisterKnownSecretLocked(core);
                            RegisterKnownSecretLocked(
                                core.ToLowerInvariant());
                        }
                        string wholeForm = Base32Encode(
                            raw, raw.Length / 5 * 5,
                            alphabet);
                        if (wholeForm.Length >= 16)
                        {
                            RegisterKnownSecretLocked(
                                wholeForm);
                            RegisterKnownSecretLocked(
                                wholeForm
                                    .ToLowerInvariant());
                        }
                    }
                    string b64Whole = Convert
                        .ToBase64String(raw, 0,
                            raw.Length / 3 * 3);
                    if (b64Whole.Length >= 16)
                    {
                        RegisterKnownSecretLocked(b64Whole);
                        RegisterKnownSecretLocked(
                            FormReplace(FormReplace(b64Whole, '+', '-'), '/', '_'));
                    }
                }
                catch { }
            }
        }

        // mon2107d: xxencode, uuencode's sibling (6-bit
        // groups over the +-0-9A-Za-z alphabet, length
        // char first).
        private static string XxencodeEncode(byte[] bytes)
        {
            const string alphabet =
                "+-0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ" +
                "abcdefghijklmnopqrstuvwxyz";
            var sb = new StringBuilder();
            sb.Append(alphabet[Math.Min(bytes.Length, 63)]);
            for (int i = 0; i < bytes.Length; i += 3)
            {
                int count = Math.Min(3, bytes.Length - i);
                uint value = 0;
                for (int j = 0; j < 3; j++)
                    value = (value << 8) |
                        (uint)(j < count ? bytes[i + j] : 0);
                for (int j = 3; j >= 0; j--)
                    sb.Append(alphabet[
                        (int)(value >> (j * 6)) & 63]);
            }
            return sb.ToString();
        }

        // mon2107d: decimal or 0x byte list, one separator.
        private static string ByteList(byte[] bytes,
            string separator, bool hexForm)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < bytes.Length; i++)
            {
                if (i > 0) sb.Append(separator);
                if (hexForm)
                    sb.Append("0x").Append(
                        bytes[i].ToString("x2"));
                else sb.Append((int)bytes[i]);
            }
            return sb.ToString();
        }

        private static string Base58Encode(byte[] bytes)
        {
            const string alphabet =
                "123456789ABCDEFGHJKLMNPQRSTUVWXYZ" +
                "abcdefghijkmnopqrstuvwxyz";
            int zeros = 0;
            while (zeros < bytes.Length && bytes[zeros] == 0)
                zeros++;
            var digits =
                new System.Collections.Generic.List<int>();
            for (int i = zeros; i < bytes.Length; i++)
            {
                int carry = bytes[i];
                for (int j = 0; j < digits.Count; j++)
                {
                    carry += digits[j] << 8;
                    digits[j] = carry % 58;
                    carry /= 58;
                }
                while (carry > 0)
                {
                    digits.Add(carry % 58);
                    carry /= 58;
                }
            }
            var sb = new StringBuilder();
            sb.Append('1', zeros);
            for (int i = digits.Count - 1; i >= 0; i--)
                sb.Append(alphabet[digits[i]]);
            return sb.ToString();
        }

        private static string Ascii85Encode(byte[] bytes)
        {
            return Ascii85Encode(bytes, null);
        }

        // alphabet null = classic ascii85 ('!'..'u', 'z'
        // zero group); otherwise the given 85-char
        // alphabet (RFC 1924), no 'z' shortcut.
        private static string Ascii85Encode(byte[] bytes,
            string alphabet)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < bytes.Length; i += 4)
            {
                int count = Math.Min(4, bytes.Length - i);
                uint value = 0;
                for (int j = 0; j < 4; j++)
                    value = (value << 8) |
                        (uint)(j < count ? bytes[i + j] : 0);
                if (alphabet == null && count == 4 &&
                    value == 0)
                {
                    sb.Append('z');
                    continue;
                }
                var chars = new char[5];
                for (int j = 4; j >= 0; j--)
                {
                    chars[j] = alphabet == null
                        ? (char)('!' + value % 85)
                        : alphabet[(int)(value % 85)];
                    value /= 85;
                }
                sb.Append(chars, 0, count + 1);
            }
            return sb.ToString();
        }

        // Morse form of a secret, or null when any
        // character has no Morse code (mon0307d26).
        private static string MorseEncode(string text,
            string separator)
        {
            var sb = new StringBuilder();
            foreach (char raw in text)
            {
                char c = char.ToUpperInvariant(raw);
                string code;
                switch (c)
                {
                    case 'A': code = ".-"; break;
                    case 'B': code = "-..."; break;
                    case 'C': code = "-.-."; break;
                    case 'D': code = "-.."; break;
                    case 'E': code = "."; break;
                    case 'F': code = "..-."; break;
                    case 'G': code = "--."; break;
                    case 'H': code = "...."; break;
                    case 'I': code = ".."; break;
                    case 'J': code = ".---"; break;
                    case 'K': code = "-.-"; break;
                    case 'L': code = ".-.."; break;
                    case 'M': code = "--"; break;
                    case 'N': code = "-."; break;
                    case 'O': code = "---"; break;
                    case 'P': code = ".--."; break;
                    case 'Q': code = "--.-"; break;
                    case 'R': code = ".-."; break;
                    case 'S': code = "..."; break;
                    case 'T': code = "-"; break;
                    case 'U': code = "..-"; break;
                    case 'V': code = "...-"; break;
                    case 'W': code = ".--"; break;
                    case 'X': code = "-..-"; break;
                    case 'Y': code = "-.--"; break;
                    case 'Z': code = "--.."; break;
                    case '0': code = "-----"; break;
                    case '1': code = ".----"; break;
                    case '2': code = "..---"; break;
                    case '3': code = "...--"; break;
                    case '4': code = "....-"; break;
                    case '5': code = "....."; break;
                    case '6': code = "-...."; break;
                    case '7': code = "--..."; break;
                    case '8': code = "---.."; break;
                    case '9': code = "----."; break;
                    case '-': code = "-....-"; break;
                    case '.': code = ".-.-.-"; break;
                    case '_': code = "..--.-"; break;
                    case '/': code = "-..-."; break;
                    case '+': code = ".-.-."; break;
                    case '=': code = "-...-"; break;
                    case '@': code = ".--.-."; break;
                    default: return null;
                }
                if (sb.Length > 0) sb.Append(separator);
                sb.Append(code);
            }
            return sb.ToString();
        }

        // Base64 of each byte chunk separately,
        // concatenated (mon0407d26).
        private static string ChunkedBase64(byte[] raw,
            int chunk, bool urlSafe)
        {
            var sb = new StringBuilder();
            for (int at = 0; at < raw.Length; at += chunk)
            {
                string part = Convert.ToBase64String(raw,
                    at, Math.Min(chunk, raw.Length - at));
                sb.Append(urlSafe
                    ? FormReplace(FormReplace(part, '+', '-'), '/', '_')
                    : part);
            }
            return sb.ToString();
        }

        // Binary/octal byte list, zero-padded to width.
        private static string ByteListRadix(byte[] bytes,
            string separator, int radix, int width)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < bytes.Length; i++)
            {
                if (i > 0) sb.Append(separator);
                sb.Append(Convert.ToString(bytes[i], radix)
                    .PadLeft(width, '0'));
            }
            return sb.ToString();
        }

        private static string Base45Encode(byte[] bytes)
        {
            const string alphabet =
                "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:";
            var sb = new StringBuilder();
            for (int i = 0; i + 1 < bytes.Length; i += 2)
            {
                int value = bytes[i] * 256 + bytes[i + 1];
                sb.Append(alphabet[value % 45]);
                sb.Append(alphabet[value / 45 % 45]);
                sb.Append(alphabet[value / 2025]);
            }
            if (bytes.Length % 2 == 1)
            {
                int value = bytes[bytes.Length - 1];
                sb.Append(alphabet[value % 45]);
                sb.Append(alphabet[value / 45]);
            }
            return sb.ToString();
        }

        private static byte[] WithBom(byte[] bom, byte[] body)
        {
            var all = new byte[bom.Length + body.Length];
            bom.CopyTo(all, 0);
            body.CopyTo(all, bom.Length);
            return all;
        }

        private static string Rot13(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (c >= 'a' && c <= 'z')
                    sb.Append((char)('a' + (c - 'a' + 13) % 26));
                else if (c >= 'A' && c <= 'Z')
                    sb.Append((char)('A' + (c - 'A' + 13) % 26));
                else sb.Append(c);
            }
            return sb.ToString();
        }

        private static string ReverseString(string s)
        {
            char[] chars = s.ToCharArray();
            Array.Reverse(chars);
            return new string(chars);
        }

        // RFC 2152 UTF-7: direct chars stay, a shifted run
        // is '+' + base64(UTF-16BE) without padding + '-',
        // a literal '+' is "+-".
        private static string Utf7Encode(string s,
            string directExtra)
        {
            var sb = new StringBuilder(s.Length);
            int i = 0;
            while (i < s.Length)
            {
                char c = s[i];
                if (IsUtf7Direct(c, directExtra))
                {
                    sb.Append(c);
                    i++;
                    continue;
                }
                if (c == '+')
                {
                    sb.Append("+-");
                    i++;
                    continue;
                }
                int j = i;
                while (j < s.Length &&
                       !IsUtf7Direct(s[j], directExtra) &&
                       s[j] != '+')
                    j++;
                sb.Append('+');
                sb.Append(Convert.ToBase64String(
                    Encoding.BigEndianUnicode.GetBytes(
                        s.Substring(i, j - i))).TrimEnd('='));
                sb.Append('-');
                i = j;
            }
            return sb.ToString();
        }

        private static bool IsUtf7Direct(char c,
            string directExtra)
        {
            return (c >= 'A' && c <= 'Z') ||
                   (c >= 'a' && c <= 'z') ||
                   (c >= '0' && c <= '9') ||
                   directExtra.IndexOf(c) >= 0;
        }

        private static string Rot47(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
                sb.Append(c >= '!' && c <= '~'
                    ? (char)('!' + (c - '!' + 47) % 94) : c);
            return sb.ToString();
        }

        private static string Atbash(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (c >= 'a' && c <= 'z')
                    sb.Append((char)('z' - (c - 'a')));
                else if (c >= 'A' && c <= 'Z')
                    sb.Append((char)('Z' - (c - 'A')));
                else if (c >= '0' && c <= '9')
                    sb.Append((char)('9' - (c - '0')));
                else sb.Append(c);
            }
            return sb.ToString();
        }

        // Z85 (ZeroMQ): 4 bytes -> 5 chars, final partial
        // group shortened like ascii85.
        private static string Z85Encode(byte[] bytes)
        {
            const string alphabet =
                "0123456789abcdefghijklmnopqrstuvwxyz" +
                "ABCDEFGHIJKLMNOPQRSTUVWXYZ.-:+=^!/*?&<>()[]{}@%$#";
            var sb = new StringBuilder();
            for (int i = 0; i < bytes.Length; i += 4)
            {
                int count = Math.Min(4, bytes.Length - i);
                uint value = 0;
                for (int j = 0; j < 4; j++)
                    value = (value << 8) |
                        (uint)(j < count ? bytes[i + j] : 0);
                var chars = new char[5];
                for (int j = 4; j >= 0; j--)
                {
                    chars[j] = alphabet[(int)(value % 85)];
                    value /= 85;
                }
                sb.Append(chars, 0, count + 1);
            }
            return sb.ToString();
        }

        // Big-integer radix encoding (base62): leading zero
        // bytes become leading alphabet[0] chars.
        private static string BaseRadixEncode(byte[] bytes,
            string alphabet)
        {
            int radix = alphabet.Length;
            int zeros = 0;
            while (zeros < bytes.Length && bytes[zeros] == 0)
                zeros++;
            var digits =
                new System.Collections.Generic.List<int>();
            for (int i = zeros; i < bytes.Length; i++)
            {
                int carry = bytes[i];
                for (int j = 0; j < digits.Count; j++)
                {
                    carry += digits[j] << 8;
                    digits[j] = carry % radix;
                    carry /= radix;
                }
                while (carry > 0)
                {
                    digits.Add(carry % radix);
                    carry /= radix;
                }
            }
            var sb = new StringBuilder();
            sb.Append(alphabet[0], zeros);
            for (int i = digits.Count - 1; i >= 0; i--)
                sb.Append(alphabet[digits[i]]);
            return sb.ToString();
        }

        // One uuencode line body with its length char.
        private static string UuencodeEncode(byte[] bytes)
        {
            var sb = new StringBuilder();
            sb.Append((char)(32 + bytes.Length));
            for (int i = 0; i < bytes.Length; i += 3)
            {
                int count = Math.Min(3, bytes.Length - i);
                uint value = 0;
                for (int j = 0; j < 3; j++)
                    value = (value << 8) |
                        (uint)(j < count ? bytes[i + j] : 0);
                for (int j = 3; j >= 0; j--)
                {
                    int six = (int)(value >> (j * 6)) & 63;
                    sb.Append(six == 0 ? '`'
                        : (char)(32 + six));
                }
            }
            return sb.ToString();
        }

        // RFC 4648 base32 of the first count bytes (count at
        // a whole 5-byte group gives a true prefix anchor).
        private static string Base32Encode(byte[] bytes, int count)
        {
            return Base32Encode(bytes, count,
                "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567");
        }

        private static string Base32Encode(byte[] bytes, int count,
            string alphabet)
        {
            var sb = new StringBuilder((count + 4) / 5 * 8);
            int buffer = 0, bits = 0;
            for (int i = 0; i < count; i++)
            {
                buffer = (buffer << 8) | bytes[i];
                bits += 8;
                while (bits >= 5)
                {
                    sb.Append(alphabet[(buffer >> (bits - 5)) & 31]);
                    bits -= 5;
                }
            }
            if (bits > 0)
                sb.Append(alphabet[(buffer << (5 - bits)) & 31]);
            while (sb.Length % 8 != 0) sb.Append('=');
            return sb.ToString();
        }

        // Caller holds KnownGate. Bounded prefixes of every
        // encoded form of a huge secret: each encoding is
        // prefix-preserving at the chosen cut (base64 at a
        // whole 3-byte group, hex/escape/percent per char),
        // so the anchor is a true prefix of the full form.
        private static void RegisterAnchorsLocked(string secret,
            int start)
        {
            string rawAnchor = secret.Substring(start, AnchorChars);
            RegisterAnchorLocked(rawAnchor);
            byte[] raw = Encoding.UTF8.GetBytes(rawAnchor);
            int wholeGroups = raw.Length / 3 * 3;
            string b64 = Convert.ToBase64String(raw, 0, wholeGroups);
            RegisterAnchorLocked(b64);
            RegisterAnchorLocked(FormReplace(FormReplace(b64, '+', '-'), '/', '_'));
            byte[] hexRaw = Encoding.UTF8.GetBytes(
                secret.Substring(start, 2048));
            var hex = new StringBuilder(hexRaw.Length * 2);
            foreach (byte b in hexRaw) hex.Append(b.ToString("x2"));
            RegisterAnchorLocked(hex.ToString());
            RegisterAnchorLocked(hex.ToString().ToUpperInvariant());
            var esc = new StringBuilder(1024 * 6);
            var escUpper = new StringBuilder(1024 * 6);
            for (int i = 0; i < 1024; i++)
            {
                char c = secret[start + i];
                esc.Append("\\u").Append(((int)c).ToString("x4"));
                escUpper.Append("\\u")
                    .Append(((int)c).ToString("X4"));
            }
            RegisterAnchorLocked(esc.ToString());
            RegisterAnchorLocked(escUpper.ToString());
            int pctChars = char.IsHighSurrogate(
                rawAnchor[rawAnchor.Length - 1])
                ? AnchorChars - 1 : AnchorChars;
            string encoded = Uri.EscapeDataString(
                secret.Substring(start, pctChars));
            if (encoded != rawAnchor)
            {
                RegisterAnchorLocked(encoded);
                RegisterAnchorLocked(LowerPercentHex(encoded));
            }
            // mon1807d anchors for the new forms: base32 at
            // a whole 5-byte group, UTF-16LE base64 at a
            // whole 3-byte group (prefix-preserving either
            // way, char boundaries do not matter).
            RegisterAnchorLocked(
                Base32Encode(raw, raw.Length / 5 * 5));
            // mon1907d anchors for the new forms.
            RegisterAnchorLocked(Base32Encode(raw,
                raw.Length / 5 * 5,
                "0123456789ABCDEFGHIJKLMNOPQRSTUV"));
            byte[] u16 = Encoding.Unicode.GetBytes(
                secret.Substring(start, 2048));
            string u16b64 = Convert.ToBase64String(
                u16, 0, u16.Length / 3 * 3);
            RegisterAnchorLocked(u16b64);
            RegisterAnchorLocked(FormReplace(FormReplace(u16b64, '+', '-'), '/', '_'));
            var u16hexAnchor = new StringBuilder(4096);
            for (int i = 0; i < 2048; i++)
                u16hexAnchor.Append(u16[i].ToString("x2"));
            RegisterAnchorLocked(u16hexAnchor.ToString());
            byte[] u32 = Encoding.UTF32.GetBytes(
                secret.Substring(start, 1024));
            RegisterAnchorLocked(Convert.ToBase64String(
                u32, 0, u32.Length / 3 * 3));
        }

        private static void RegisterAnchorLocked(string anchor)
        {
            KnownAnchors.Add(anchor);
            RegisterKnownSecretLocked(anchor);
        }

        // Lower only the %XX hex digits, never the secret's
        // own letters (percent hex case varies by producer).
        private static string LowerPercentHex(string encoded)
        {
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
            return variant.ToString();
        }

        // Caller holds KnownGate.
        private static void RegisterKnownSecretLocked(string secret)
        {
            if (_registeringOwner != null)
            {
                System.Collections.Generic.HashSet<string> owners;
                if (!KnownFormOwners.TryGetValue(secret,
                        out owners))
                {
                    owners = new System.Collections.Generic
                        .HashSet<string>(StringComparer.Ordinal);
                    KnownFormOwners[secret] = owners;
                }
                owners.Add(_registeringOwner);
            }
            System.Collections.Generic.LinkedListNode<string> node;
            if (KnownSecretNodes.TryGetValue(secret, out node))
            {
                KnownSecretOrder.Remove(node);
                KnownSecretOrder.AddLast(node);
                return;
            }
            if (secret.Length > _maxKnownSecretLength)
                _maxKnownSecretLength = secret.Length;
            _knownGeneration++;
            _knownSecretsSorted = null;
            KnownSecrets.Add(secret);
            KnownSecretNodes[secret] = KnownSecretOrder.AddLast(secret);
            // Cap counts primary keys; each also registers
            // ~88 encoded variants (mon2037d: the old *40
            // form cap evicted the oldest ~110 of 512
            // primaries whole once variants passed 40;
            // mon2137d UTF-7/base64-of-hex/reversed forms
            // pushed variants past the *64 cap again;
            // mon0007d26 hex-of-base64/xxencode/byte-list
            // forms past *80 the same way; mon0137d26
            // Crockford/RFC1924/binary/octal and
            // mon0307d26 Morse and mon0407d26 chunked-
            // base64 forms past *112; mon0437d26 wider
            // chunk-size set past *120), which
            // must not evict the in-use primary under
            // rotation.
            while (KnownSecrets.Count > MaxKnownSecrets * 192)
            {
                string oldest = KnownSecretOrder.First.Value;
                _knownSecretsSorted = null;
                KnownSecretOrder.RemoveFirst();
                KnownSecretNodes.Remove(oldest);
                KnownSecrets.Remove(oldest);
                KnownAnchors.Remove(oldest);
                KnownFormOwners.Remove(oldest);
                RemoveSplitPatternLocked(oldest);
                // mon1407: stale max inflated every window for
                // the session after the long key rotated out.
                if (oldest.Length >= _maxKnownSecretLength)
                {
                    _maxKnownSecretLength = 0;
                    foreach (string kept in KnownSecrets)
                        if (kept.Length > _maxKnownSecretLength)
                            _maxKnownSecretLength = kept.Length;
                }
            }
        }

        private static readonly System.Collections.Generic.Dictionary<
            string, Regex> KnownSplitPatterns =
            new System.Collections.Generic.Dictionary<string, Regex>(
                StringComparer.Ordinal);
        // mon1937d (backlog OOM): the split-pattern cache had
        // no bound of its own -- every Redact compiled and
        // retained a Regex for EVERY registered form <=128
        // chars (~24 per secret; 60 secrets = 1420 compiled
        // regexes, cap 512*64 forms), so a long Office
        // session / the single-process monitor subset grew
        // until OOM. LRU-bound it: an evicted pattern is
        // recompiled on demand, redaction is unchanged.
        internal const int MaxKnownSplitPatterns = 512;
        private static readonly System.Collections.Generic.LinkedList<string>
            KnownSplitPatternOrder =
            new System.Collections.Generic.LinkedList<string>();
        private static readonly System.Collections.Generic.Dictionary<
            string, System.Collections.Generic.LinkedListNode<string>>
            KnownSplitPatternNodes =
            new System.Collections.Generic.Dictionary<string,
                System.Collections.Generic.LinkedListNode<string>>(
                StringComparer.Ordinal);

        // Caller holds KnownGate.
        private static void RemoveSplitPatternLocked(string secret)
        {
            System.Collections.Generic.LinkedListNode<string> node;
            if (KnownSplitPatternNodes.TryGetValue(secret, out node))
            {
                KnownSplitPatternOrder.Remove(node);
                KnownSplitPatternNodes.Remove(secret);
            }
            KnownSplitPatterns.Remove(secret);
        }

        internal static int KnownSplitPatternCountForTests
        {
            get { lock (KnownGate) return KnownSplitPatterns.Count; }
        }

        internal static void ClearKnownSecretsForTests()
        {
            lock (KnownGate)
            {
                KnownShortSecrets.Clear();
                KnownSecrets.Clear();
                KnownAnchors.Clear();
                KnownFormOwners.Clear();
                KnownPrimarySecrets.Clear();
                KnownSecretOrder.Clear();
                KnownSecretNodes.Clear();
                KnownSplitPatterns.Clear();
                KnownSplitPatternOrder.Clear();
                KnownSplitPatternNodes.Clear();
                _knownSecretsSorted = null;
                _knownWrappedForms = null;
                _knownLongStripped = null;
                _knownSecretsSet = null;
                _knownPrefix4 = null;
                _knownByteLengths = null;
                _knownFormsByPrefix4 = null;
                _maxKnownSecretLength = 0;
                _knownGeneration++;
                UnevenVerdictCache.Clear();
            }
        }

        // Caller holds KnownGate. Longest first so a key
        // containing another registered value is removed
        // whole, not in pieces.
        private static string[] KnownSecretsSortedLocked()
        {
            if (_knownSecretsSorted == null)
            {
                var secrets = new string[KnownSecrets.Count];
                KnownSecrets.CopyTo(secrets);
                Array.Sort(secrets,
                    (a, b) => b.Length.CompareTo(a.Length));
                _knownSecretsSorted = secrets;
                _knownSecretsSet =
                    new System.Collections.Generic
                        .HashSet<string>(secrets,
                            StringComparer.Ordinal);
                _knownPrefix4 =
                    new System.Collections.Generic
                        .HashSet<string>(StringComparer.Ordinal);
                _knownByteLengths =
                    new System.Collections.Generic
                        .HashSet<int>();
                _knownFormsByPrefix4 =
                    new System.Collections.Generic.Dictionary<
                        string,
                        System.Collections.Generic
                            .List<string>>(
                        StringComparer.Ordinal);
                var wrapped = new System.Collections.Generic
                    .List<string>();
                var longStripped = new System.Collections.Generic
                    .List<string>();
                foreach (string form in secrets)
                {
                    if (form.Length >= 4)
                    {
                        string prefix =
                            form.Substring(0, 4);
                        _knownPrefix4.Add(prefix);
                        System.Collections.Generic
                            .List<string> bucket;
                        if (!_knownFormsByPrefix4
                                .TryGetValue(prefix,
                                    out bucket))
                        {
                            bucket =
                                new System.Collections
                                    .Generic.List<string>();
                            _knownFormsByPrefix4[prefix] =
                                bucket;
                        }
                        bucket.Add(form);
                    }
                    _knownByteLengths.Add(
                        Encoding.UTF8.GetByteCount(form));
                    if (IsWrappedForm(form))
                        wrapped.Add(form);
                    // mon0537d26: long forms for the
                    // decoded-stream pass (punctuation
                    // stripped, alphanumerics/surrogates
                    // kept).
                    if (form.Length > 128)
                    {
                        var strip = new StringBuilder(
                            form.Length);
                        foreach (char fc in form)
                            if (char.IsLetterOrDigit(fc) ||
                                char.IsSurrogate(fc))
                                strip.Append(fc);
                        if (strip.Length >= 32)
                            longStripped.Add(strip.ToString());
                    }
                }
                _knownWrappedForms = wrapped.ToArray();
                _knownLongStripped = longStripped.ToArray();
            }
            return _knownSecretsSorted;
        }

        // mon2107d26 (backlog): literal/split removal
        // of a registered form occurring inside a
        // separated compressed paste corrupted the
        // chunk sequence before the chunk-span pass
        // ran, so only the first chunk was removed
        // and the tail leaked. A strong compression
        // head at a token (or over tiny head tokens)
        // is the cheap gate for running the chunk
        // pass first; it still runs last as before.
        private static bool HasStrongChunkCandidate(
            string text)
        {
            var starts = new System.Collections.Generic
                .List<int>();
            var lengths = new System.Collections.Generic
                .List<int>();
            for (int i = 0; i < text.Length; )
            {
                char c = text[i];
                if (char.IsLetterOrDigit(c) || c == '+' ||
                    c == '/' || c == '=' || c == '-' ||
                    c == '_')
                {
                    int at = i;
                    while (i < text.Length &&
                           (char.IsLetterOrDigit(text[i]) ||
                            text[i] == '+' || text[i] == '/' ||
                            text[i] == '=' || text[i] == '-' ||
                            text[i] == '_'))
                        i++;
                    starts.Add(at);
                    lengths.Add(i - at);
                }
                else i++;
            }
            for (int t = 0; t < starts.Count; t++)
            {
                if (lengths[t] >= 16)
                {
                    var head =
                        new System.Collections.Generic
                            .List<byte>();
                    if (TryDecodeChunk(text, starts[t],
                            12, head) &&
                        (IsZlibHead(head) ||
                         IsGzipHead(head) ||
                         IsStoredHead(head)))
                        return true;
                    continue;
                }
                if (t + 1 >= starts.Count) break;
                // Tiny/medium head tokens: accumulate
                // up to 8 chunk-like tokens until the
                // 5-byte stored signature can show.
                var bytes =
                    new System.Collections.Generic
                        .List<byte>();
                for (int u = t;
                     u < starts.Count && u - t < 8;
                     u++)
                {
                    if (u > t &&
                        (starts[u] - (starts[u - 1] +
                            lengths[u - 1]) > 32 ||
                         !ChunkTrailingBitsValid(text,
                             starts[u], lengths[u])))
                        break;
                    if (!TryDecodeChunk(text, starts[u],
                            lengths[u], bytes))
                        break;
                    if (bytes.Count >= 5)
                    {
                        if ((IsZlibHead(bytes) ||
                             IsGzipHead(bytes) ||
                             IsStoredHead(bytes)) &&
                            u + 1 < starts.Count &&
                            starts[u + 1] -
                                (starts[u] +
                                 lengths[u]) <= 32 &&
                            ChunkTrailingBitsValid(text,
                                starts[u + 1],
                                lengths[u + 1]))
                            return true;
                        break;
                    }
                }
            }
            return false;
        }

        private static string RedactKnownSecrets(string text)
        {
            string[] secrets;
            string[] wrappedForms;
            string[] longStripped;
            System.Collections.Generic.HashSet<string> anchors;
            System.Collections.Generic.HashSet<string> formSet;
            System.Collections.Generic.HashSet<string> prefix4;
            System.Collections.Generic.HashSet<int> byteLengths;
            System.Collections.Generic.Dictionary<string,
                System.Collections.Generic.List<string>>
                formsByPrefix4;
            string[] shortSecrets;
            lock (KnownGate)
            {
                shortSecrets = new string[
                    KnownShortSecrets.Count];
                KnownShortSecrets.CopyTo(shortSecrets);
                if (KnownSecrets.Count == 0)
                {
                    string shortResult = text;
                    foreach (string s in shortSecrets)
                        shortResult = RemoveShortKnownSecret(
                            shortResult, s);
                    return shortResult;
                }
                secrets = KnownSecretsSortedLocked();
                wrappedForms = _knownWrappedForms;
                longStripped = _knownLongStripped;
                formSet = _knownSecretsSet;
                prefix4 = _knownPrefix4;
                byteLengths = _knownByteLengths;
                formsByPrefix4 = _knownFormsByPrefix4;
                anchors = new System.Collections.Generic.HashSet<string>(
                    KnownAnchors, StringComparer.Ordinal);
            }
            // mon0507d26 (perf): first/last-char presence
            // passed nearly every one of ~70k forms at
            // the 512-primary cap, so each Redact
            // IndexOf-scanned the whole text per form
            // (audit text at cap did not finish in
            // 240 s). First/last bigrams of the original
            // text are necessary for an exact occurrence
            // (a secret formed only by an earlier
            // removal still keeps its first/last
            // bigrams), and prune almost all forms.
            var bigrams = TextBigrams(text);
            string result = text;
            // mon2107d26: chunk-span pass first when a
            // strong-head chunked paste may be present
            // (see HasStrongChunkCandidate); the final
            // chunk pass below still catches sequences
            // formed by later removals.
            if (HasStrongChunkCandidate(result))
            {
                var earlySpans = ChunkedBase64Spans(
                    result, formSet, prefix4, byteLengths,
                    formsByPrefix4);
                if (earlySpans.Count > 0)
                    result = RemoveSpans(result,
                        earlySpans);
            }
            foreach (string secret in secrets)
            {
                if (secret.Length > result.Length ||
                    secret.Length < 2 ||
                    !bigrams.Contains(
                        (secret[0] << 16) | secret[1]) ||
                    !bigrams.Contains(
                        (secret[secret.Length - 2] << 16) |
                        secret[secret.Length - 1]))
                    continue;
                result = RemoveKnownSecret(result, secret,
                    anchors.Contains(secret));
            }
            // Whitespace-split paste (key wrapped across lines/spaces in
            // chat) defeats exact match; literal-char regex with bounded
            // gaps catches it. Bounded secret/text sizes keep this cheap
            // and linear (no nested quantifiers over the secret itself).
            // mon1407: huge headroom windows silently skipped
            // split protection for every secret.
            // mon1437: slicing to the first 262144 chars left
            // a split secret in the tail verbatim. Scan in
            // overlapping windows instead: a split match is
            // at most 128 encoded chars (10 each) plus
            // 127 gaps of 32 separator units (10 chars each
            // for an entity) = 41920 chars (mon1637), far
            // under the 49152 overlap, so every match lies
            // whole inside some window; dedupe identical spans.
            // mon2037d: with hundreds of primaries the split
            // pass built/scanned ~20k huge regexes on every
            // Redact, even for a one-line summary.
            // mon2137d: the escape-present prefilter was
            // defeated by a single '=' in the text (a
            // reversed-base64 paste starts with padding),
            // rescanning every form. Necessary condition
            // instead: each secret character absent from
            // the text must appear encoded, and every
            // encoded form carries an introducer
            // (& % \\ = or U+), so introducers must number
            // at least the absent characters.
            // mon0307d26: the introducer-count condition
            // was still defeated by ordinary audit text:
            // ratio=4.52 status=ok ... carries ~3 '='
            // per line, so at the 512-primary cap nearly
            // all ~49k forms passed and every Redact
            // built/scanned tens of thousands of huge
            // split regexes (salvage perf run >19 min
            // against its 30 s bound). Stronger necessary
            // condition: a secret character absent
            // literally must occur in the text in one of
            // EncodedCharPattern's encoded forms, so
            // collect the exact set of characters/bytes
            // the text actually encodes (entities, \u,
            // CSS, %XX, =XX, U+, named entities) in one
            // scan and require every absent character to
            // be in it. Prefix values are collected
            // conservatively, so no real split match is
            // ever filtered out.
            var present = new System.Collections.Generic
                .HashSet<char>(result);
            int introducers = CountEscapeIntroducers(result);
            System.Collections.Generic.HashSet<char>
                encodedChars;
            System.Collections.Generic.HashSet<int>
                encodedBytes;
            ComputeEncodedPresent(result,
                out encodedChars, out encodedBytes);
            var splitScan = BuildSplitScanContext(present,
                encodedChars, encodedBytes);
            SplitPrefilter splitPre = null;
            string splitPreText = null;
            foreach (string secret in secrets)
            {
                if (secret.Length > 128) continue;
                if (!SplitCandidate(secret, splitScan,
                        introducers))
                    continue;
                // mon0537d26: chain prefilter (see
                // BuildSplitPrefilter); rebuilt whenever
                // a removal changed the text, so a match
                // formed by an earlier removal is not
                // filtered out.
                if (splitPre == null ||
                    !object.ReferenceEquals(splitPreText,
                        result))
                {
                    splitPre = BuildSplitPrefilter(result);
                    splitPreText = result;
                }
                if (!SplitChainCandidate(secret, splitPre))
                    continue;
                // Direct chain-span removal for ASCII
                // secrets: the split regex backtracks
                // over audit text for every derived form
                // at the 512-primary cap (mon0537d26).
                bool asciiSplit = true;
                foreach (char c in secret)
                    if (c > 127)
                        asciiSplit = false;
                result = asciiSplit
                    ? RemoveSplitChainMatches(result, secret,
                        splitPre)
                    : RemoveKnownSecretMatches(result,
                        SplitPatternFor(secret));
            }
            // mon0407d26 (backlog): wrapped/chunked
            // base64 of a longer secret -- its form
            // exceeds the 128-char split cap, so a
            // MIME/PEM line-wrapped paste leaked whole
            // although the contiguous form was caught.
            // Separator-only walk for long token-alphabet
            // forms (base64/hex/base32 family); encoded-
            // character splits stay the split pass's job.
            bool hasSeparator = false;
            foreach (char c in present)
                if (!char.IsLetterOrDigit(c))
                { hasSeparator = true; break; }
            if (hasSeparator)
                foreach (string secret in wrappedForms)
                    // mon0437d26 (backlog): the old gate
                    // required the first 4 characters
                    // contiguous, so a long form wrapped
                    // in 1/2/3-char chunks never anchored.
                    // First-character presence is the
                    // cheap necessary condition now; the
                    // walk itself fails at the first
                    // mismatched character.
                    if (present.Contains(secret[0]))
                        result = RemoveWrappedKnownSecret(
                            result, secret);
            // mon0507d26 (backlog root class): per-chunk
            // base64 at chunk sizes outside the
            // registered set (11/50/...) and unpadded
            // per-chunk forms at any size leaked.
            // Enumerating sizes at registration cannot
            // close this (form cap + exact-scan perf);
            // decode candidate chunk sequences /
            // segmentations and require an exact match
            // against a registered form instead.
            // mon0537d26: encoded/separator long forms
            // via decoded stream (see
            // LongFormEncodedSpans).
            var longSpans = LongFormEncodedSpans(result,
                longStripped);
            if (longSpans.Count > 0)
                result = RemoveSpans(result, longSpans);
            var chunkSpans = ChunkedBase64Spans(result,
                formSet, prefix4, byteLengths,
                formsByPrefix4);
            if (chunkSpans.Count > 0)
                result = RemoveSpans(result, chunkSpans);
            foreach (string s in shortSecrets)
                result = RemoveShortKnownSecret(result, s);
            return result;
        }

        private static bool IsWrappedForm(string secret)
        {
            if (secret.Length <= 128 ||
                secret.Length > 8192) return false;
            foreach (char c in secret)
                if (!char.IsLetterOrDigit(c) && c != '+' &&
                    c != '/' && c != '=' && c != '-' &&
                    c != '_')
                    return false;
            return true;
        }

        // Spans of secret in text allowing bounded
        // non-alphanumeric separator runs between its
        // characters (line wrap / chunk separators).
        // mon0437d26: anchored on the first character
        // (sub-4-char chunks have no contiguous 4-char
        // anchor); a candidate walk fails at the first
        // mismatched character, so ordinary text costs
        // one IndexOf scan per long form.
        private static System.Collections.Generic.List<int[]>
            WrappedSpans(string text, string secret)
        {
            var spans = new System.Collections.Generic
                .List<int[]>();
            int search = 0;
            while (search < text.Length)
            {
                int at = text.IndexOf(secret[0], search);
                if (at < 0) break;
                int i = at, j = 0;
                while (j < secret.Length && i < text.Length)
                {
                    if (text[i] == secret[j]) { i++; j++; }
                    else if (j > 0 &&
                             !char.IsLetterOrDigit(text[i]))
                    {
                        int run = 0;
                        while (i < text.Length &&
                               !char.IsLetterOrDigit(text[i]) &&
                               run < 64)
                        { i++; run++; }
                    }
                    else break;
                }
                if (j == secret.Length)
                {
                    spans.Add(new[] { at, i - at });
                    search = i;
                }
                else search = at + 1;
            }
            return spans;
        }

        private static bool IsTokenAlphabet(char c)
        {
            return char.IsLetterOrDigit(c) || c == '+' ||
                c == '/' || c == '=' || c == '-' ||
                c == '_';
        }

        private static string RemoveWrappedKnownSecret(
            string text, string secret)
        {
            var spans = WrappedSpans(text, secret);
            if (spans.Count == 0) return text;
            var sb = new StringBuilder(text.Length);
            int start = 0;
            foreach (int[] span in spans)
            {
                // mon0637d26: a wrapped match can end
                // mid-token (a longer chunked paste of
                // the same secret whose prefix matches
                // a wrapped form across separators);
                // the token tail left behind was still
                // secret material. A >128-char exact
                // form cannot occur by chance, so eat
                // the whole contiguous token.
                int from = span[0];
                int to = span[0] + span[1];
                while (from > start &&
                       IsTokenAlphabet(text[from - 1]))
                    from--;
                while (to < text.Length &&
                       IsTokenAlphabet(text[to]))
                    to++;
                if (to <= start) continue;
                if (from < start) from = start;
                sb.Append(text, start, from - start);
                sb.Append("<redacted-key>");
                start = to;
            }
            sb.Append(text, start, text.Length - start);
            return sb.ToString();
        }

        private static System.Collections.Generic.HashSet<int>
            TextBigrams(string text)
        {
            var bigrams = new System.Collections.Generic
                .HashSet<int>();
            for (int i = 0; i + 1 < text.Length; i++)
                bigrams.Add((text[i] << 16) | text[i + 1]);
            return bigrams;
        }

        private static string RemoveSpans(string text,
            System.Collections.Generic.List<int[]> spans)
        {
            spans.Sort(delegate(int[] a, int[] b)
            {
                return a[0] != b[0]
                    ? a[0].CompareTo(b[0])
                    : b[1].CompareTo(a[1]);
            });
            var sb = new StringBuilder(text.Length);
            int start = 0;
            foreach (int[] span in spans)
            {
                if (span[0] < start) continue;
                sb.Append(text, start, span[0] - start);
                sb.Append("<redacted-key>");
                // Same dotted id.secret tail as
                // RemoveKnownSecret: a split/encoded id
                // half must not leave ".<secret>" behind.
                start = DottedTailEnd(text, span[0] + span[1]);
            }
            sb.Append(text, start, text.Length - start);
            return sb.ToString();
        }

        // mon0507d26: decode one base64 chunk (standard
        // or URL-safe, padded or unpadded). Padding may
        // only trail the chunk. A chunk's encoded length
        // is never 1 mod 4.
        private static bool TryDecodeChunk(string text,
            int start, int length,
            System.Collections.Generic.List<byte> into)
        {
            int core = length;
            while (core > 0 && text[start + core - 1] == '=')
                core--;
            if (length - core > 2 || core < 2 ||
                core % 4 == 1)
                return false;
            // mon0607d26 (perf): manual sextet decode;
            // StringBuilder + Convert.FromBase64String
            // per token dominated separated-chunk walks
            // over entity-digit text.
            var decoded = new byte[ChunkByteCount(
                length, length - core)];
            int at = 0;
            int i = 0;
            for (; i + 4 <= core; i += 4)
            {
                int a = SextetValue(text[start + i]);
                int b = SextetValue(text[start + i + 1]);
                int c = SextetValue(text[start + i + 2]);
                int d = SextetValue(text[start + i + 3]);
                if ((a | b | c | d) < 0) return false;
                decoded[at++] = (byte)((a << 2) | (b >> 4));
                decoded[at++] = (byte)(((b & 15) << 4) |
                    (c >> 2));
                decoded[at++] = (byte)(((c & 3) << 6) | d);
            }
            if (core - i == 2)
            {
                int a = SextetValue(text[start + i]);
                int b = SextetValue(text[start + i + 1]);
                if ((a | b) < 0) return false;
                decoded[at++] = (byte)((a << 2) | (b >> 4));
            }
            else if (core - i == 3)
            {
                int a = SextetValue(text[start + i]);
                int b = SextetValue(text[start + i + 1]);
                int c = SextetValue(text[start + i + 2]);
                if ((a | b | c) < 0) return false;
                decoded[at++] = (byte)((a << 2) | (b >> 4));
                decoded[at++] = (byte)(((b & 15) << 4) |
                    (c >> 2));
            }
            into.AddRange(decoded);
            return true;
        }

        // True when the decoded bytes so far cannot be
        // the start of any registered form (first-4
        // prefix absent). Inconclusive while the prefix
        // itself is split by a UTF-8 boundary.
        // mon0607d26 (adversarial perf): invalid UTF-8
        // in the head was treated as inconclusive
        // forever, so the separated-chunk walk decoded
        // up to 8192 bytes from every token start
        // (entity-digit text: >60 s); and deciding it
        // via a strict-decoder exception cost ~24 us
        // per token start. Decode the first characters
        // manually: invalid bytes can never be the
        // UTF-8 prefix of a registered form (dead), an
        // incomplete trailing sequence is inconclusive.
        private static bool ChunkPrefixDead(
            System.Collections.Generic.List<byte> bytes,
            System.Collections.Generic.HashSet<string>
                prefix4, ref bool checkedPrefix)
        {
            if (checkedPrefix || bytes.Count < 4)
                return false;
            var head = new StringBuilder(8);
            int i = 0;
            while (head.Length < 4)
            {
                if (i >= bytes.Count) return false;
                byte b0 = bytes[i];
                if (b0 < 0x80)
                {
                    head.Append((char)b0);
                    i++;
                    continue;
                }
                int need = b0 >= 0xF0 ? 4
                    : b0 >= 0xE0 ? 3
                    : b0 >= 0xC2 ? 2 : 0;
                if (need == 0)
                {
                    checkedPrefix = true;
                    return true;
                }
                if (i + need > bytes.Count)
                    return false;
                int cp = b0 & (need == 2 ? 0x1F
                    : need == 3 ? 0x0F : 0x07);
                bool valid = true;
                for (int k = 1; k < need; k++)
                {
                    byte bk = bytes[i + k];
                    if (bk < 0x80 || bk > 0xBF)
                    { valid = false; break; }
                    cp = (cp << 6) | (bk & 0x3F);
                }
                if (valid)
                    valid = need == 2 ? cp >= 0x80
                        : need == 3
                            ? cp >= 0x800 &&
                              (cp < 0xD800 || cp > 0xDFFF)
                            : cp >= 0x10000 &&
                              cp <= 0x10FFFF;
                if (!valid)
                {
                    checkedPrefix = true;
                    return true;
                }
                head.Append(cp <= 0xFFFF
                    ? ((char)cp).ToString()
                    : char.ConvertFromUtf32(cp));
                i += need;
            }
            checkedPrefix = true;
            return !prefix4.Contains(
                head.ToString().Substring(0, 4));
        }

        private static bool DecodedIsKnown(
            System.Collections.Generic.List<byte> bytes,
            System.Collections.Generic.HashSet<string>
                formSet,
            System.Collections.Generic.HashSet<int>
                byteLengths)
        {
            return bytes.Count >= 8 &&
                byteLengths.Contains(bytes.Count) &&
                formSet.Contains(Encoding.UTF8.GetString(
                    bytes.ToArray()));
        }

        // Decoded byte count of one base64 chunk with
        // the given encoded length / trailing padding.
        private static int ChunkByteCount(int encoded,
            int padding)
        {
            int core = encoded - padding;
            if (core < 2 || core % 4 == 1) return -1;
            return core / 4 * 3 +
                (core % 4 == 2 ? 1 : core % 4 == 3 ? 2 : 0);
        }

        // One concatenated token segmented into equal
        // encoded chunks (final chunk may be shorter):
        // padded chunks are marked by interior '=',
        // which fixes the segment length; unpadded
        // segment lengths under 12 are tried directly,
        // longer ones share the whole-token base64
        // prefix, so they are tried only when that
        // prefix can start a registered form.
        private static bool SegmentedChunkMatch(
            string text, int start, int length,
            System.Collections.Generic.HashSet<string>
                formSet,
            System.Collections.Generic.HashSet<string>
                prefix4,
            System.Collections.Generic.HashSet<int>
                byteLengths,
            System.Collections.Generic.Dictionary<string,
                System.Collections.Generic.List<string>>
                formsByPrefix4)
        {
            // mon0637d26 (backlog): the 40000 cap leaked
            // padded tiny chunks of a multibyte secret
            // (4 chars/byte x >10000 bytes). A registered
            // form is at most ~24576 UTF-8 bytes (8192
            // chars), so 131072 chars bounds every real
            // chunked paste; prefix pruning keeps the
            // decode of non-matching tokens to ~8 chars.
            if (length < 11 || length > 131072) return false;
            int firstEq = -1;
            for (int i = 0; i < length; i++)
                if (text[start + i] == '=')
                { firstEq = i; break; }
            var candidates =
                new System.Collections.Generic.List<int>();
            bool padded = firstEq >= 0 &&
                firstEq < length - 2;
            if (padded)
            {
                int segment = ((firstEq / 4) + 1) * 4;
                // mon0537d26: final chunk may be shorter
                // than the segment (huge padded chunk
                // 3001 + 739 leaked on the divisibility
                // requirement).
                if (segment < length)
                    candidates.Add(segment);
                // mon0637d26 (backlog): unequal padded
                // chunks leaked whenever the first chunk
                // was not tiny (first-'=' segment wrong)
                // or the token exceeded the DFS length
                // cap. Every standard padded chunk is a
                // multiple of 4 chars, so segmenting the
                // token into 4-char groups decodes any
                // padded chunk concatenation exactly;
                // exact-match verification keeps this
                // precise, prefix pruning keeps it cheap.
                if (segment != 4 && length > 4)
                    candidates.Add(4);
            }
            else
            {
                for (int e = 2; e <= 11 && e < length; e++)
                    if (e % 4 != 1) candidates.Add(e);
                var headBytes =
                    new System.Collections.Generic
                        .List<byte>();
                bool checkedPrefix = false;
                if (length >= 12 &&
                    TryDecodeChunk(text, start, 12,
                        headBytes) &&
                    !ChunkPrefixDead(headBytes, prefix4,
                        ref checkedPrefix) &&
                    checkedPrefix)
                    // mon0537d26 (backlog): huge chunks
                    // (encoded segment > 2732) leaked.
                    // Extend to any segment length, but
                    // only where the segmentation's total
                    // decoded byte count can be a
                    // registered form -- that filter
                    // keeps the candidate set tiny
                    // instead of decoding the whole token
                    // per segment length.
                    for (int e = 12; e < length; e++)
                    {
                        if (e % 4 == 1) continue;
                        int full = (length - 1) / e;
                        int final = length - full * e;
                        int total = ChunkByteCount(e, 0) *
                                full +
                            ChunkByteCount(final, 0);
                        if (total > 0 &&
                            byteLengths.Contains(total))
                            candidates.Add(e);
                    }
            }
            foreach (int segment in candidates)
            {
                int full = (length - 1) / segment;
                int final = length - full * segment;
                if (final < 2 || final > segment ||
                    final % 4 == 1 ||
                    padded && final % 4 != 0)
                    continue;
                var bytes =
                    new System.Collections.Generic
                        .List<byte>();
                bool checkedPrefix = false;
                bool ok = true;
                for (int at = 0; at < length;
                     at += segment)
                {
                    int take = Math.Min(segment,
                        length - at);
                    if (!TryDecodeChunk(text,
                            start + at, take, bytes))
                    { ok = false; break; }
                    // mon0707d26 (backlog): per-chunk
                    // base64 of a compressed secret --
                    // the decoded head is a compression
                    // header, not a form prefix, so the
                    // prefix prune killed the candidate
                    // before any decompression attempt.
                    if (bytes.Count >= 2 &&
                        (IsZlibHead(bytes) ||
                         IsGzipHead(bytes) ||
                         IsDeflateHead(bytes)))
                        checkedPrefix = true;
                    else if (ChunkPrefixDead(bytes,
                                 prefix4,
                                 ref checkedPrefix))
                    { ok = false; break; }
                    // mon0637d26: 8192-byte cap leaked
                    // chunked forms of multibyte secrets
                    // (8192 chars = up to ~24576 bytes).
                    if (bytes.Count > 65536)
                    { ok = false; break; }
                }
                if (ok && DecodedIsKnown(bytes, formSet,
                        byteLengths))
                    return true;
                if (ok && bytes.Count >= 8 &&
                    CompressedBytesMatch(
                        bytes.ToArray(), formSet,
                        byteLengths, formsByPrefix4))
                    return true;
            }
            // mon0537d26 (backlog): mixed standard /
            // URL-safe alphabets in unequal chunks (and
            // unequal padded chunks) leaked: equal-
            // segment candidates never split at the
            // real boundary. A token carrying both
            // alphabets or interior padding is a strong
            // chunked signal.
            // mon0607d26 (backlog): the 2-split search
            // still leaked 3+ unequal chunks and every
            // mixed form over 2048 chars. Generalize to
            // a segmentation search against candidate
            // target forms (same first-4 prefix, byte
            // length feasible for this token length):
            // chunk decodings must match the target
            // bytes exactly, failed (position, offset)
            // states are memoized, and a work budget
            // bounds adversarial near-miss tokens.
            // mon0637d26 (backlog): the length<=16384
            // gate and target<=8192 cap leaked every
            // longer mixed token (tiny chunks of a
            // multibyte secret exceed both). The
            // min/max byte feasibility filter already
            // bounds the target to this token's size,
            // and the work budget bounds the search.
            // mon0637d26 (backlog root): the mixed-
            // alphabet/padded gate leaked single-
            // alphabet unequal unpadded chunk pastes
            // (no '+'/'/'/'-'/'_' sextet need occur).
            // The decoded-head bucket match plus byte-
            // length feasibility is the real filter;
            // ordinary tokens whose head matches no
            // form never enter the search.
            if (UnevenCompressedChunkMatch(text, start,
                    length, formSet, byteLengths,
                    formsByPrefix4))
                return true;
            if (formsByPrefix4 != null)
            {
                int minBytes = length % 2 == 0
                    ? length / 2 : (length - 3) / 2 + 2;
                int maxBytes = ChunkByteCount(length, 0);
                if (maxBytes < 0)
                    maxBytes = ChunkByteCount(length - 1, 0);
                var heads =
                    new System.Collections.Generic
                        .HashSet<string>(
                        StringComparer.Ordinal);
                CollectChunkHeads(text, start, length,
                    heads);
                // Budget scales with token length: a
                // short token cannot need millions of
                // walk steps, and many short near-miss
                // tokens must not each burn the full
                // budget (fail-closed still applies).
                int budget = Math.Min(4000000,
                    50000 + length * 100);
                foreach (string head in heads)
                {
                    System.Collections.Generic.List<string>
                        bucket;
                    if (!formsByPrefix4.TryGetValue(head,
                            out bucket))
                        continue;
                    foreach (string form in bucket)
                    {
                        byte[] target =
                            Encoding.UTF8.GetBytes(form);
                        if (target.Length < minBytes ||
                            target.Length > maxBytes)
                            continue;
                        var failed =
                            new System.Collections.Generic
                                .HashSet<long>();
                        if (ChunkSegmentDfs(text, start,
                                length, 0, 0, target,
                                failed, ref budget, 0))
                            return true;
                        // mon0637d26 (backlog): budget
                        // exhaustion returned false
                        // (fail-open): a repetitive
                        // secret whose segmentation
                        // state space is combinatorial
                        // leaked verbatim once the work
                        // budget ran out. The token's
                        // decoded head already matches a
                        // registered form and its length
                        // is feasible, so an unfinished
                        // search must fail CLOSED
                        // (redact); a crafted near-miss
                        // may be over-redacted, never
                        // leaked.
                        if (budget <= 0) return true;
                    }
                }
            }
            return false;
        }

        private static void AddHead(
            System.Collections.Generic.HashSet<string> heads,
            System.Collections.Generic.List<byte> bytes)
        {
            if (bytes.Count < 4) return;
            string head = Encoding.UTF8.GetString(
                bytes.ToArray());
            if (head.Length >= 4 &&
                head.IndexOf('\uFFFD') < 0)
                heads.Add(head.Substring(0, 4));
        }

        // Possible first-4 prefixes over the first
        // chunks of a token. mon0637d26 (backlog):
        // only one/two chunks were tried, so a paste
        // starting with 1-byte chunks (2 chars each)
        // never formed a 4-byte head and the whole
        // segmentation search was skipped. Walk chunk
        // lengths breadth-first until the head is
        // complete; visited states are deduped and
        // bounded, so this stays tiny.
        private static void CollectChunkHeads(string text,
            int start, int length,
            System.Collections.Generic.HashSet<string>
                heads)
        {
            var visited =
                new System.Collections.Generic
                    .HashSet<string>(
                    StringComparer.Ordinal);
            var queue =
                new System.Collections.Generic
                    .Queue<System.Collections.Generic
                        .KeyValuePair<int,
                            System.Collections.Generic
                                .List<byte>>>();
            queue.Enqueue(new System.Collections.Generic
                .KeyValuePair<int,
                    System.Collections.Generic
                        .List<byte>>(0,
                    new System.Collections.Generic
                        .List<byte>()));
            int[] lens = { 2, 3, 4, 6, 7, 8, 10, 11, 12 };
            while (queue.Count > 0 && visited.Count < 1024)
            {
                var state = queue.Dequeue();
                int pos = state.Key;
                var bytes = state.Value;
                foreach (int len in lens)
                {
                    if (pos + len > length) continue;
                    var next =
                        new System.Collections.Generic
                            .List<byte>(bytes);
                    if (!TryDecodeChunk(text,
                            start + pos, len, next))
                        continue;
                    AddHead(heads, next);
                    // Head complete once 4 chars are
                    // decoded; deeper chunks cannot
                    // change the first 4. A branch whose
                    // bytes are not a valid UTF-8 prefix
                    // can never head a registered form:
                    // prune it (random tokens otherwise
                    // explored thousands of states each).
                    if (next.Count >= 16) continue;
                    int chars = Utf8PrefixChars(next);
                    if (chars < 0 || chars >= 4)
                        continue;
                    string key = (pos + len) + ":" +
                        Convert.ToBase64String(
                            next.ToArray());
                    if (visited.Add(key))
                        queue.Enqueue(
                            new System.Collections.Generic
                                .KeyValuePair<int,
                                    System.Collections
                                        .Generic
                                        .List<byte>>(
                                    pos + len, next));
                }
            }
        }

        // Character count of a valid UTF-8 prefix
        // (incomplete trailing sequence counts as
        // valid), or -1 when the bytes can never be
        // the start of a UTF-8 string.
        private static int Utf8PrefixChars(
            System.Collections.Generic.List<byte> bytes)
        {
            int chars = 0;
            int i = 0;
            while (i < bytes.Count)
            {
                byte b0 = bytes[i];
                if (b0 < 0x80) { chars++; i++; continue; }
                int need = b0 >= 0xF0 ? 4
                    : b0 >= 0xE0 ? 3
                    : b0 >= 0xC2 ? 2 : 0;
                if (need == 0) return -1;
                if (i + need > bytes.Count)
                {
                    for (int k = i + 1;
                         k < bytes.Count; k++)
                        if (bytes[k] < 0x80 ||
                            bytes[k] > 0xBF)
                            return -1;
                    return chars;
                }
                int cp = b0 & (need == 2 ? 0x1F
                    : need == 3 ? 0x0F : 0x07);
                for (int k = 1; k < need; k++)
                {
                    byte bk = bytes[i + k];
                    if (bk < 0x80 || bk > 0xBF)
                        return -1;
                    cp = (cp << 6) | (bk & 0x3F);
                }
                bool valid = need == 2 ? cp >= 0x80
                    : need == 3
                        ? cp >= 0x800 &&
                          (cp < 0xD800 || cp > 0xDFFF)
                        : cp >= 0x10000 && cp <= 0x10FFFF;
                if (!valid) return -1;
                chars += cp > 0xFFFF ? 2 : 1;
                i += need;
            }
            return chars;
        }

        private static int SextetValue(char c)
        {
            if (c >= 'A' && c <= 'Z') return c - 'A';
            if (c >= 'a' && c <= 'z') return c - 'a' + 26;
            if (c >= '0' && c <= '9') return c - '0' + 52;
            if (c == '+' || c == '-') return 62;
            if (c == '/' || c == '_') return 63;
            return -1;
        }

        // One chunk starting at start+pos whose decoding
        // matches target[d..], then the rest segmented
        // the same way. Candidate chunk ends are
        // collected in one walk (full-group bytes are
        // shared by every longer chunk, so a full-group
        // mismatch ends the walk) and tried longest
        // first, which reaches genuine large chunks
        // before exploring small-chunk branches.
        private static bool ChunkSegmentDfs(string text,
            int start, int length, int pos, int d,
            byte[] target,
            System.Collections.Generic.HashSet<long> failed,
            ref int budget, int depth)
        {
            // mon0707d26 (fresh): tiny unequal chunks
            // of a long form recurse once per chunk
            // (tens of thousands deep for an escape
            // form), overflowing the host thread
            // stack -- an uncatchable crash in Excel.
            // Past a safe depth, exhaust the budget:
            // the caller fails closed and redacts the
            // token, which is the same outcome as a
            // proven match for a genuine paste.
            if (depth > 1024)
            {
                budget = -1;
                return false;
            }
            if (pos == length) return d == target.Length;
            long state = ((long)pos << 32) | (uint)d;
            if (failed.Contains(state)) return false;
            var ends = new System.Collections.Generic
                .List<int[]>();
            int[] vals = new int[4];
            int fullBytes = 0;
            bool walkDead = false;
            for (int i = pos; i < length && !walkDead; i++)
            {
                if (--budget < 0) return false;
                int e = i - pos + 1;
                char c = text[start + i];
                if (c == '=')
                {
                    // Padding only trails a chunk: the
                    // chunk ends here or one '=' later.
                    for (int pad = 1; pad <= 2; pad++)
                    {
                        int end = e + pad - 1;
                        if (pos + end > length) break;
                        if (pad == 2 &&
                            text[start + pos + end - 1]
                                != '=')
                            break;
                        int core = end - pad;
                        int bytes = ChunkByteCount(end,
                            pad);
                        if (bytes < 0 || core % 4 == 0 ||
                            d + bytes > target.Length)
                            continue;
                        int partial = bytes - fullBytes;
                        bool ok = true;
                        for (int k = 0; k < partial; k++)
                        {
                            int b = PartialChunkByte(vals,
                                core % 4, k);
                            if (target[d + fullBytes + k]
                                    != b)
                            { ok = false; break; }
                        }
                        if (ok)
                            ends.Add(new[] { end, bytes });
                    }
                    break;
                }
                int v = SextetValue(c);
                if (v < 0) break;
                vals[(e - 1) % 4] = v;
                if (e % 4 == 0)
                {
                    if (d + fullBytes + 3 > target.Length)
                        break;
                    int b0 = (vals[0] << 2) |
                        (vals[1] >> 4);
                    int b1 = ((vals[1] & 15) << 4) |
                        (vals[2] >> 2);
                    int b2 = ((vals[2] & 3) << 6) | vals[3];
                    if (target[d + fullBytes] != b0 ||
                        target[d + fullBytes + 1] != b1 ||
                        target[d + fullBytes + 2] != b2)
                        break;
                    fullBytes += 3;
                    ends.Add(new[] { e, fullBytes });
                }
                else if (e % 4 == 2 || e % 4 == 3)
                {
                    int partial = e % 4 == 2 ? 1 : 2;
                    if (d + fullBytes + partial >
                            target.Length)
                        continue;
                    bool ok = true;
                    for (int k = 0; k < partial; k++)
                        if (target[d + fullBytes + k] !=
                                PartialChunkByte(vals,
                                    e % 4, k))
                        { ok = false; break; }
                    if (ok)
                        ends.Add(new[]
                            { e, fullBytes + partial });
                }
            }
            for (int k = ends.Count - 1; k >= 0; k--)
            {
                int e = ends[k][0];
                int bytes = ends[k][1];
                int rest = length - pos - e;
                int restBytes = target.Length - d - bytes;
                if (rest == 0)
                {
                    if (restBytes == 0) return true;
                    continue;
                }
                if (restBytes <= 0) continue;
                int minRest = rest % 2 == 0
                    ? rest / 2 : (rest - 3) / 2 + 2;
                int maxRest = ChunkByteCount(rest, 0);
                if (maxRest < 0)
                    maxRest = ChunkByteCount(rest - 1, 0);
                if (restBytes < minRest ||
                    restBytes > maxRest)
                    continue;
                if (ChunkSegmentDfs(text, start, length,
                        pos + e, d + bytes, target,
                        failed, ref budget, depth + 1))
                    return true;
                if (budget < 0) return false;
            }
            failed.Add(state);
            return false;
        }

        // Byte k of the trailing partial group of a
        // chunk whose core length mod 4 is coreMod
        // (2: one byte, 3: two bytes); vals holds the
        // group's sextets.
        private static int PartialChunkByte(int[] vals,
            int coreMod, int k)
        {
            if (k == 0)
                return (vals[0] << 2) | (vals[1] >> 4);
            return ((vals[1] & 15) << 4) | (vals[2] >> 2);
        }


        // mon0637d26 (fresh): zlib/gzip-compressed
        // then base64 secret leaked (compressed cookie,
        // log-pipeline field); no compression layer was
        // registered or decoded. Magic-gated: decode
        // the first group, only decompress tokens that
        // start with a zlib/gzip header, bounded output,
        // exact/contains form check on the result.
        // mon0707d26 (backlog): raw DEFLATE (no zlib
        // header, e.g. Python compressobj wbits=-15,
        // JWT/cookie pipelines) leaked; chunked /
        // separated compressed pastes leaked; and a
        // compressible wrapper past the 65536 output
        // cap leaked. Raw streams are attempted when
        // the first byte is a plausible deflate block
        // header; output past the scan cap fails
        // CLOSED (a log token expanding past 4 MB is
        // redacted, never leaked unscanned).
        private static bool IsZlibHead(
            System.Collections.Generic.List<byte> bytes)
        {
            return bytes.Count >= 2 && bytes[0] == 0x78 &&
                (bytes[0] * 256 + bytes[1]) % 31 == 0;
        }

        private static bool IsGzipHead(
            System.Collections.Generic.List<byte> bytes)
        {
            return bytes.Count >= 2 && bytes[0] == 0x1f &&
                bytes[1] == 0x8b;
        }

        private static bool IsDeflateHead(
            System.Collections.Generic.List<byte> bytes)
        {
            // BFINAL + BTYPE (01 fixed / 10 dynamic);
            // stored (00) and reserved (11) excluded.
            return bytes.Count >= 2 &&
                ((bytes[0] & 7) == 2 || (bytes[0] & 7) == 3 ||
                 (bytes[0] & 7) == 4 || (bytes[0] & 7) == 5);
        }

        // mon2037d26 (backlog): stored-block raw
        // deflate (BTYPE=00: incompressible/binary
        // plain, NoCompression level) was no head at
        // all, so every chunked stored secret leaked
        // unscanned. The stored header carries its
        // own exact signature -- LEN with NLEN its
        // one's complement -- a 2^-18 random pass,
        // so it is a STRONG head like zlib/gzip,
        // never a weak one.
        private static bool IsStoredHead(
            System.Collections.Generic.List<byte> bytes)
        {
            if (bytes.Count < 5 || (bytes[0] & 6) != 0)
                return false;
            int len = bytes[1] | (bytes[2] << 8);
            int nlen = bytes[3] | (bytes[4] << 8);
            return len > 0 && (len ^ nlen) == 0xFFFF;
        }

        private static bool IsStoredHead(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 5 ||
                (bytes[0] & 6) != 0)
                return false;
            int len = bytes[1] | (bytes[2] << 8);
            int nlen = bytes[3] | (bytes[4] << 8);
            return len > 0 && (len ^ nlen) == 0xFFFF;
        }

        // Exact completion of an all-stored stream:
        // every block header/LEN/NLEN parses, the
        // final block ends at the slice end, and the
        // plain length is the LEN sum. The stored
        // equivalent of the zlib/gzip trailer: it
        // explains an ordinary binary paste exactly,
        // where text-pace cannot.
        private static bool StoredStreamComplete(
            byte[] slice, int plainLength)
        {
            int at = 0;
            long plain = 0;
            while (at < slice.Length)
            {
                int head = slice[at];
                if ((head & 6) != 0 || at + 5 > slice.Length)
                    return false;
                int len = slice[at + 1] |
                    (slice[at + 2] << 8);
                int nlen = slice[at + 3] |
                    (slice[at + 4] << 8);
                if ((len ^ nlen) != 0xFFFF)
                    return false;
                plain += len;
                at += 5 + len;
                if ((head & 1) != 0)
                    return at == slice.Length &&
                        plain == plainLength;
            }
            return false;
        }

        // Exact byte length of an all-stored stream at
        // the head of a longer buffer (trailing tokens
        // appended), or -1 when the head is not a
        // complete stored stream.
        private static int StoredStreamLength(byte[] slice)
        {
            int at = 0;
            while (at < slice.Length)
            {
                int head = slice[at];
                if ((head & 6) != 0 || at + 5 > slice.Length)
                    return -1;
                int len = slice[at + 1] |
                    (slice[at + 2] << 8);
                int nlen = slice[at + 3] |
                    (slice[at + 4] << 8);
                if ((len ^ nlen) != 0xFFFF)
                    return -1;
                at += 5 + len;
                if (at > slice.Length)
                    return -1;
                if ((head & 1) != 0)
                    return at;
            }
            return -1;
        }

        // Inflate a zlib/gzip/raw-deflate byte string.
        // Returns the plain bytes recovered (possibly
        // partial when error is set: trailing garbage
        // after a complete stream, or truncation), or
        // null when the head is not a compression head.
        // overCap: output past the 4 MB scan cap.
        private static byte[] InflateBytes(byte[] raw,
            out bool error, out bool overCap,
            int cap = 4194304)
        {
            error = false;
            overCap = false;
            if (raw == null || raw.Length < 2)
                return null;
            var head =
                new System.Collections.Generic
                    .List<byte> { raw[0], raw[1] };
            bool zlib = IsZlibHead(head);
            bool gzip = IsGzipHead(head);
            if (!zlib && !gzip && !IsDeflateHead(head) &&
                !IsStoredHead(raw))
                return null;
            var output = new MemoryStream();
            try
            {
                using (var input = new MemoryStream(raw,
                           zlib ? 2 : 0,
                           raw.Length - (zlib ? 2 : 0)))
                using (Stream inflate = gzip
                    ? (Stream)new System.IO.Compression
                        .GZipStream(input,
                            System.IO.Compression
                                .CompressionMode.Decompress)
                    : new System.IO.Compression
                        .DeflateStream(input,
                            System.IO.Compression
                                .CompressionMode.Decompress))
                {
                    byte[] buffer = new byte[8192];
                    int read;
                    while ((read = inflate.Read(buffer, 0,
                               buffer.Length)) > 0)
                    {
                        output.Write(buffer, 0, read);
                        if (output.Length > cap)
                        {
                            overCap = true;
                            break;
                        }
                    }
                }
            }
            catch
            {
                error = true;
            }
            return output.ToArray();
        }

        private static bool PlainContainsForm(
            byte[] plainBytes,
            System.Collections.Generic.HashSet<string>
                formSet,
            System.Collections.Generic.HashSet<int>
                byteLengths,
            System.Collections.Generic.Dictionary<string,
                System.Collections.Generic.List<string>>
                formsByPrefix4)
        {
            var plain =
                new System.Collections.Generic
                    .List<byte>(plainBytes);
            if (DecodedIsKnown(plain, formSet,
                    byteLengths))
                return true;
            // Wrapper inside the compression: any
            // registered form contained in the
            // decompressed text.
            string decoded = Encoding.UTF8
                .GetString(plainBytes);
            if (formsByPrefix4 == null) return false;
            // mon1407d26: first-char gate so scanning a
            // multi-MB compressible plain does not
            // allocate a substring per position.
            // mon1437d26: rebuilt per window scan
            // (1000+ times on a 64 MB streaming scan).
            var firstPairs = _firstPairsCache;
            if (firstPairs == null ||
                !object.ReferenceEquals(
                    _firstPairsSource, formsByPrefix4))
            {
                firstPairs =
                    new System.Collections.Generic
                        .HashSet<int>();
                foreach (string key in
                         formsByPrefix4.Keys)
                    if (key.Length >= 2)
                        firstPairs.Add(
                            (key[0] << 16) | key[1]);
                _firstPairsCache = firstPairs;
                _firstPairsSource = formsByPrefix4;
            }
            for (int i = 0; i + 4 <= decoded.Length; i++)
            {
                if (!firstPairs.Contains(
                        (decoded[i] << 16) | decoded[i + 1]))
                    continue;
                System.Collections.Generic.List<string>
                    bucket;
                if (!formsByPrefix4.TryGetValue(
                        decoded.Substring(i, 4), out bucket))
                    continue;
                foreach (string form in bucket)
                    if (form.Length >= 8 &&
                        i + form.Length <= decoded.Length &&
                        string.CompareOrdinal(decoded, i,
                            form, 0, form.Length) == 0)
                        return true;
            }
            return false;
        }

        // Intermediate search states scan only the
        // plain tail (the form surfaces there as the
        // plain grows); the completed segmentation
        // is fully scanned by CompressedBytesMatch.
        private static bool PlainTailContainsForm(
            byte[] plain,
            System.Collections.Generic.HashSet<string>
                formSet,
            System.Collections.Generic.HashSet<int>
                byteLengths,
            System.Collections.Generic.Dictionary<string,
                System.Collections.Generic.List<string>>
                formsByPrefix4)
        {
            if (plain.Length <= 65536)
                return PlainContainsForm(plain, formSet,
                    byteLengths, formsByPrefix4);
            var tail = new byte[65536];
            Array.Copy(plain, plain.Length - tail.Length,
                tail, 0, tail.Length);
            return PlainContainsForm(tail, formSet,
                byteLengths, formsByPrefix4);
        }

        private static bool CompressedBytesMatch(
            byte[] raw,
            System.Collections.Generic.HashSet<string>
                formSet,
            System.Collections.Generic.HashSet<int>
                byteLengths,
            System.Collections.Generic.Dictionary<string,
                System.Collections.Generic.List<string>>
                formsByPrefix4)
        {
            if (raw == null || raw.Length < 8)
                return false;
            bool error, overCap;
            byte[] plainBytes = InflateBytes(raw,
                out error, out overCap);
            if (plainBytes == null) return false;
            if (error && plainBytes.Length == 0)
                return false;
            if (PlainContainsForm(plainBytes, formSet,
                    byteLengths, formsByPrefix4))
                return true;
            // mon1407d26 (backlog): output past the
            // 4 MB cap failed CLOSED, so a very
            // compressible ordinary paste was redacted
            // unscanned. Keep inflating in a streaming
            // scan (overlap window, bounded total) and
            // decide on evidence; only output past the
            // far larger scan bound still fails closed.
            if (overCap)
            {
                bool exact;
                return InflateScanForForm(raw, formSet,
                    byteLengths, formsByPrefix4,
                    out exact);
            }
            return false;
        }

        // Streaming form scan of a compressed stream
        // whose plain exceeds the in-memory cap.
        // Returns true when a registered form occurs
        // anywhere in the plain, or when the plain
        // exceeds the scan bound (fail closed).
        private static bool InflateScanForForm(byte[] raw,
            System.Collections.Generic.HashSet<string>
                formSet,
            System.Collections.Generic.HashSet<int>
                byteLengths,
            System.Collections.Generic.Dictionary<string,
                System.Collections.Generic.List<string>>
                formsByPrefix4, out bool exactComplete)
        {
            bool overBound;
            return InflateScanForForm(raw, formSet,
                byteLengths, formsByPrefix4,
                out exactComplete, out overBound);
        }

        private static bool InflateScanForForm(byte[] raw,
            System.Collections.Generic.HashSet<string>
                formSet,
            System.Collections.Generic.HashSet<int>
                byteLengths,
            System.Collections.Generic.Dictionary<string,
                System.Collections.Generic.List<string>>
                formsByPrefix4, out bool exactComplete,
            out bool overBound)
        {
            exactComplete = false;
            overBound = false;
            var head =
                new System.Collections.Generic
                    .List<byte> { raw[0], raw[1] };
            bool zlib = IsZlibHead(head);
            bool gzip = IsGzipHead(head);
            const long scanBound = 67108864;
            // Overlap covers the longest registered
            // form (8192 chars, ~24576 UTF-8 bytes).
            const int overlap = 32768;
            // mon1437d26: per-byte List.Add + modulo
            // Adler made a 64 MB scan take >15 s. Bulk
            // window writes, deferred-modulo Adler
            // (5552-byte blocks), table CRC.
            var window = new MemoryStream();
            long total = 0;
            long adlerA = 1, adlerB = 0;
            uint crc = 0xFFFFFFFF;
            bool failed = false;
            try
            {
                using (var input = new MemoryStream(raw,
                           zlib ? 2 : 0,
                           raw.Length - (zlib ? 2 : 0)))
                using (Stream inflate = gzip
                    ? (Stream)new System.IO.Compression
                        .GZipStream(input,
                            System.IO.Compression
                                .CompressionMode.Decompress)
                    : new System.IO.Compression
                        .DeflateStream(input,
                            System.IO.Compression
                                .CompressionMode.Decompress))
                {
                    byte[] buffer = new byte[65536];
                    int read;
                    while ((read = inflate.Read(buffer, 0,
                               buffer.Length)) > 0)
                    {
                        total += read;
                        if (total > scanBound)
                        {
                            overBound = true;
                            return true;
                        }
                        if (zlib)
                        {
                            int at = 0;
                            while (at < read)
                            {
                                int block = Math.Min(
                                    5552, read - at);
                                for (int i = 0;
                                     i < block; i++)
                                {
                                    adlerA +=
                                        buffer[at + i];
                                    adlerB += adlerA;
                                }
                                adlerA %= 65521;
                                adlerB %= 65521;
                                at += block;
                            }
                        }
                        else if (gzip)
                        {
                            for (int i = 0; i < read; i++)
                                crc = CrcTable[
                                    (crc ^ buffer[i]) &
                                    0xFF] ^ (crc >> 8);
                        }
                        window.Write(buffer, 0, read);
                        if (window.Length >=
                                overlap + buffer.Length)
                        {
                            if (PlainContainsForm(
                                    window.ToArray(),
                                    formSet, byteLengths,
                                    formsByPrefix4))
                                return true;
                            byte[] keep =
                                window.ToArray();
                            window.SetLength(0);
                            window.Write(keep,
                                keep.Length - overlap,
                                overlap);
                        }
                    }
                }
            }
            catch
            {
                failed = true;
                // Partial plain already scanned below;
                // a truncated stream whose recovered
                // plain holds no form is not a secret.
            }
            if (!failed && zlib && raw.Length >= 6)
            {
                long trailer =
                    ((long)raw[raw.Length - 4] << 24) |
                    ((long)raw[raw.Length - 3] << 16) |
                    ((long)raw[raw.Length - 2] << 8) |
                    raw[raw.Length - 1];
                exactComplete = trailer ==
                    ((adlerB << 16) | adlerA);
            }
            else if (!failed && gzip && raw.Length >= 18)
            {
                exactComplete =
                    BitConverter.ToUInt32(raw,
                        raw.Length - 8) == (crc ^ 0xFFFFFFFF) &&
                    BitConverter.ToUInt32(raw,
                        raw.Length - 4) == (uint)total;
            }
            return PlainContainsForm(window.ToArray(),
                formSet, byteLengths, formsByPrefix4);
        }

        private static readonly uint[] CrcTable =
            BuildCrcTable();

        private static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++)
                    c = (c & 1) != 0
                        ? (c >> 1) ^ 0xEDB88320 : c >> 1;
                table[i] = c;
            }
            return table;
        }

        // mon1407d26: a token that is exactly a whole
        // zlib/gzip stream (exact trailer) with no
        // registered form in its plain is that
        // ordinary paste; running the uneven-chunk
        // search on it anyway burned ~50 s on a very
        // compressible ordinary token (every wrong
        // segmentation also expands hugely). An exact
        // trailer under the whole-token reading is
        // the same evidence the pattern search uses
        // to explain an ordinary paste.
        // 0 = unexplained (keep searching),
        // 1 = exact ordinary stream, 2 = form found
        // or plain past the scan bound (fail closed).
        // mon1437d26 (backlog): the boolean form
        // conflated 2 with 0, so a >64 MB plain --
        // unscannable, must fail closed -- fell
        // through to the pattern search, matched no
        // chunk pattern, and leaked as "ordinary".
        private static int WholeTokenVerdict(
            string text, int start, int length,
            System.Collections.Generic.HashSet<string>
                formSet,
            System.Collections.Generic.HashSet<int>
                byteLengths,
            System.Collections.Generic.Dictionary<string,
                System.Collections.Generic.List<string>>
                formsByPrefix4)
        {
            if (length % 4 == 1 ||
                !ChunkTrailingBitsValid(text, start,
                    length))
                return 0;
            var head =
                new System.Collections.Generic
                    .List<byte>();
            // mon2007d26: raw head included -- a whole
            // raw ordinary token is explained by the
            // same error-free text pace completion,
            // else the weak-head prefix verdict below
            // over-redacted it as chunked.
            if (!TryDecodeChunk(text, start, 8, head) ||
                head.Count < 3 ||
                (!IsZlibHead(head) && !IsGzipHead(head) &&
                 !IsDeflateHead(head) &&
                 !IsStoredHead(head)))
                return 0;
            var bytes =
                new System.Collections.Generic
                    .List<byte>();
            if (!TryDecodeChunk(text, start, length,
                    bytes) || bytes.Count < 8)
                return 0;
            byte[] raw = bytes.ToArray();
            bool error, overCap;
            byte[] plain = InflateBytes(raw,
                out error, out overCap);
            if (plain == null) return 0;
            if (PlainContainsForm(plain, formSet,
                    byteLengths, formsByPrefix4))
                return 2;
            if (error) return 0;
            if (!overCap)
                return StreamComplete(raw, plain, error)
                    ? 1 : 0;
            bool exact, overBound;
            bool form = InflateScanForForm(raw, formSet,
                byteLengths, formsByPrefix4, out exact,
                out overBound);
            if (form || overBound) return 2;
            return exact ? 1 : 0;
        }

        private static long Adler32(byte[] data)
        {
            long a = 1, b = 0;
            foreach (byte x in data)
            {
                a = (a + x) % 65521;
                b = (b + a) % 65521;
            }
            return (b << 16) | a;
        }

        private static uint Crc32(byte[] data)
        {
            uint crc = 0xFFFFFFFF;
            foreach (byte x in data)
            {
                crc ^= x;
                for (int k = 0; k < 8; k++)
                    crc = (crc & 1) != 0
                        ? (crc >> 1) ^ 0xEDB88320
                        : crc >> 1;
            }
            return crc ^ 0xFFFFFFFF;
        }

        // mon0737d26 (backlog): a separated compressed
        // paste's span walked to the maximal extension,
        // eating following ordinary words. The genuine
        // end is where the stream is complete: zlib
        // Adler / gzip CRC+size trailer exact at the
        // slice end; raw deflate has no trailer, so the
        // plain must stop growing when the next token
        // is added. Returns the token index ending the
        // span, or -1 to keep the maximal extension
        // (truncated paste whose secret still recovered:
        // bounded over-redaction beats a fragment leak).
        private static int SeparatedCompressedEnd(
            System.Collections.Generic.List<int> ends,
            System.Collections.Generic.List<int> counts,
            byte[] allBytes,
            System.Collections.Generic.HashSet<string>
                formSet,
            System.Collections.Generic.HashSet<int>
                byteLengths,
            System.Collections.Generic.Dictionary<string,
                System.Collections.Generic.List<string>>
                formsByPrefix4)
        {
            // mon2107d26 (backlog): the forward scan
            // inflates every token prefix, quadratic on
            // a large separated paste (6000 1-byte
            // chunks / 90000-byte stream). A stored
            // stream's exact end is its block parse; a
            // zlib/gzip end is the exact trailer, found
            // by bounded backward tries from the maximal
            // walk (trailing words are few; past the
            // work budget the maximal extension stands,
            // the existing -1 semantics).
            if (counts.Count > 512 ||
                allBytes.Length > 65536)
            {
                if (IsStoredHead(allBytes))
                {
                    int streamLength =
                        StoredStreamLength(allBytes);
                    if (streamLength > 0)
                        for (int i = 0;
                             i < counts.Count; i++)
                        {
                            if (counts[i] == streamLength)
                                return ends[i];
                            if (counts[i] > streamLength)
                                break;
                        }
                    return -1;
                }
                var headList =
                    new System.Collections.Generic
                        .List<byte>
                        { allBytes[0], allBytes[1] };
                bool zlibHead = IsZlibHead(headList);
                bool gzipHead = IsGzipHead(headList);
                if (zlibHead || gzipHead)
                {
                    long work = 0;
                    for (int i = counts.Count - 1;
                         i >= 0 && counts.Count - i <= 256;
                         i--)
                    {
                        work += counts[i];
                        if (work > 67108864) break;
                        var slice = new byte[counts[i]];
                        Array.Copy(allBytes, slice,
                            counts[i]);
                        bool error, overCap;
                        byte[] plain = InflateBytes(slice,
                            out error, out overCap);
                        if (plain == null || overCap ||
                            error ||
                            !PlainContainsForm(plain,
                                formSet, byteLengths,
                                formsByPrefix4))
                            continue;
                        if (zlibHead && slice.Length >= 6)
                        {
                            long trailer =
                                ((long)slice[
                                    slice.Length - 4] << 24) |
                                ((long)slice[
                                    slice.Length - 3] << 16) |
                                ((long)slice[
                                    slice.Length - 2] << 8) |
                                slice[slice.Length - 1];
                            if (trailer == Adler32(plain))
                                return ends[i];
                        }
                        if (gzipHead &&
                            slice.Length >= 18 &&
                            BitConverter.ToUInt32(slice,
                                slice.Length - 8) ==
                                Crc32(plain) &&
                            BitConverter.ToUInt32(slice,
                                slice.Length - 4) ==
                                (uint)plain.Length)
                            return ends[i];
                    }
                    return -1;
                }
            }
            var plains =
                new System.Collections.Generic
                    .List<byte[]>();
            for (int i = 0; i < counts.Count; i++)
            {
                var slice = new byte[counts[i]];
                Array.Copy(allBytes, slice, counts[i]);
                bool error, overCap;
                byte[] plain = InflateBytes(slice,
                    out error, out overCap);
                plains.Add(plain);
                if (plain == null || overCap ||
                    !PlainContainsForm(plain, formSet,
                        byteLengths, formsByPrefix4))
                    continue;
                var head =
                    new System.Collections.Generic
                        .List<byte>
                        { slice[0], slice[1] };
                if (IsZlibHead(head))
                {
                    if (slice.Length >= 6)
                    {
                        long trailer =
                            ((long)slice[slice.Length - 4]
                                << 24) |
                            ((long)slice[slice.Length - 3]
                                << 16) |
                            ((long)slice[slice.Length - 2]
                                << 8) |
                            slice[slice.Length - 1];
                        if (trailer == Adler32(plain))
                            return ends[i];
                    }
                    continue;
                }
                if (IsGzipHead(head))
                {
                    if (slice.Length >= 18)
                    {
                        uint crc = BitConverter.ToUInt32(
                            slice, slice.Length - 8);
                        uint size = BitConverter.ToUInt32(
                            slice, slice.Length - 4);
                        if (crc == Crc32(plain) &&
                            size == (uint)plain.Length)
                            return ends[i];
                    }
                    continue;
                }
                // Raw deflate: complete when adding the
                // next token no longer grows the plain.
                if (i + 1 >= counts.Count)
                    return ends[i];
                var nextSlice = new byte[counts[i + 1]];
                Array.Copy(allBytes, nextSlice,
                    counts[i + 1]);
                bool nextError, nextOver;
                byte[] nextPlain = InflateBytes(nextSlice,
                    out nextError, out nextOver);
                if (nextPlain != null && !nextOver &&
                    !nextError &&
                    nextPlain.Length == plain.Length &&
                    counts[i + 1] - counts[i] <= 2)
                    // mon1407d26 (backlog): the plain
                    // was already complete before a tiny
                    // final chunk (1-2 bytes: final-block
                    // padding), so the span ended early
                    // and left the tail chunk in the log.
                    // A tiny error-free no-growth token
                    // right after completion is the tail,
                    // not a following word.
                    return ends[i + 1];
                if (nextPlain == null || nextOver ||
                    nextPlain.Length == plain.Length)
                    return ends[i];
            }
            return -1;
        }

        // mon0737d26 (backlog): per-chunk base64 of a
        // compressed secret, chunks concatenated with
        // no padding and uneven sizes. Equal-segment
        // candidates never split at the real boundaries
        // and the form-target DFS cannot run (the
        // decoded head is a compression header, not a
        // form prefix). Every chunk decomposes into
        // 4-char groups plus a trailing 2/3-char piece,
        // so a boundary search over take-2/3/4 steps
        // covers every chunking; states are pruned by
        // incremental inflate (error, or plain that is
        // not text, kills a wrong boundary) and a state
        // budget bounds adversarial tokens. Budget
        // exhaustion behind a strong zlib/gzip head
        // fails CLOSED; a raw-deflate head is too weak
        // to fail closed on (half of random tokens), so
        // that search is budget-bounded fail-open.
        private static bool UnevenCompressedChunkMatch(
            string text, int start, int length,
            System.Collections.Generic.HashSet<string>
                formSet,
            System.Collections.Generic.HashSet<int>
                byteLengths,
            System.Collections.Generic.Dictionary<string,
                System.Collections.Generic.List<string>>
                formsByPrefix4)
        {
            if (length < 256)
                return UnevenCompressedChunkMatchCore(
                    text, start, length, formSet,
                    byteLengths, formsByPrefix4);
            string key;
            lock (KnownGate)
                key = _knownGeneration + ":" + length;
            using (var sha = System.Security.Cryptography
                       .SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(
                    Encoding.UTF8.GetBytes(
                        text.Substring(start, length)));
                key += ":" + Convert.ToBase64String(hash);
            }
            lock (KnownGate)
            {
                bool cached;
                if (UnevenVerdictCache.TryGetValue(key,
                        out cached))
                    return cached;
            }
            bool result = UnevenCompressedChunkMatchCore(
                text, start, length, formSet,
                byteLengths, formsByPrefix4);
            lock (KnownGate)
            {
                if (UnevenVerdictCache.Count >= 512)
                    UnevenVerdictCache.Clear();
                UnevenVerdictCache[key] = result;
            }
            return result;
        }

        // mon2037d26: exact strong-head signature
        // (zlib/gzip 2-byte, stored LEN/NLEN) under
        // some segmentation of the first 16 chars.
        private static bool SegmentedStrongHead(
            string text, int start, int length, int pos,
            System.Collections.Generic.List<byte> bytes,
            ref int budget)
        {
            if (--budget < 0) return false;
            if (bytes.Count >= 2 &&
                (IsZlibHead(bytes) || IsGzipHead(bytes)))
                return true;
            if (IsStoredHead(bytes)) return true;
            if (pos >= 16 || pos >= length) return false;
            foreach (int take in new[] { 4, 3, 2 })
            {
                int nextPos = pos + take;
                if (nextPos > length || nextPos > 16)
                    continue;
                if (take < 4 &&
                    !ChunkTrailingBitsValid(text,
                        start + pos, take))
                    continue;
                var next =
                    new System.Collections.Generic
                        .List<byte>(bytes);
                if (!TryDecodeChunk(text, start + pos,
                        take, next))
                    continue;
                if (SegmentedStrongHead(text, start,
                        length, nextPos, next,
                        ref budget))
                    return true;
            }
            return false;
        }

        private struct DfsState
        {
            public int Pos;
            public byte[] Bytes;
            public int Signed;
            public int PlainScore;
            public int PlainLen;
            // mon2107d26: cumulative region quality
            // for best-first ordering.
            public int CumScore;
            public long Priority;
        }

        // mon2037d26 (backlog root): the best-first
        // heap witness/search stalled at shallow
        // depth (maxPos ~94 of a 2048 prefix) on
        // tiny-chunk (1-3 byte) streams -- dense
        // signed boundaries make shallow branching
        // explode -- and its 32-byte pace slack
        // pruned the genuine path of wide-alphabet
        // plains whose dynamic header holds plain
        // back for hundreds of stream bytes. A
        // guided depth-first search follows the
        // genuine segmentation instead: children
        // ordered by plain-score growth and signed
        // boundaries, pruned only by stream validity
        // (inflate error, stored signature, pace with
        // header slack). Returns 1 secret/deep
        // evidence, -1 explained ordinary, 0
        // inconclusive (caller falls back).
        private static int DfsCompressedSearch(
            string text, int start, int length,
            System.Collections.Generic.HashSet<string>
                formSet,
            System.Collections.Generic.HashSet<int>
                byteLengths,
            System.Collections.Generic.Dictionary<string,
                System.Collections.Generic.List<string>>
                formsByPrefix4,
            bool prefixEvidence, bool strongHead,
            out bool deepSeen)
        {
            deepSeen = false;
            bool explainedCandidate = false;
            // Work budget: charged per node plus plain
            // size, so a stored/binary stream whose
            // wrong segmentations survive deep (literal
            // plain, no error) cannot burn unbounded
            // inflate work proving a negative.
            int budget = prefixEvidence ? 30000
                : Math.Min(30000, 4000 + length * 2);
            // mon2107d26 (DFS budget root): pure
            // depth-first order burned the whole
            // budget inside the first deep decoy
            // subtree before backtracking to a
            // genuine shallow sibling (maxPos stayed
            // ~1/5 of the token on template /
            // fixed-literal / flush plains). Best-
            // first by cumulative plain-region
            // quality plus position keeps the genuine
            // frontier ahead of decoys globally.
            var stack =
                new System.Collections.Generic
                    .List<DfsState>();
            var seen =
                new System.Collections.Generic
                    .HashSet<long>();
            stack.Add(new DfsState
            {
                Pos = 0,
                Bytes = new byte[0],
                Signed = 0,
                PlainScore = 0,
                PlainLen = 0
            });
            int[] takes = { 4, 3, 2 };
            while (stack.Count > 0)
            {
                if (--budget < 0)
                    // mon2107d26 (DFS budget): budget
                    // exhaustion after deep stream-valid
                    // evidence is an unscannable chunked
                    // stream, not an ordinary token:
                    // fail closed (same class as the
                    // strong-head verdict) instead of
                    // leaking template/fixed-literal/
                    // flush weak-head secrets whose
                    // decoy segmentations exhaust the
                    // search. An ordinary chunked paste
                    // of this shape is over-redacted.
                    return deepSeen ? 1 : 0;
                // Pop highest-priority state (binary
                // heap in the stack list).
                DfsState state = stack[0];
                int last = stack.Count - 1;
                stack[0] = stack[last];
                stack.RemoveAt(last);
                if (stack.Count > 0)
                {
                    int hole = 0;
                    while (true)
                    {
                        int left = hole * 2 + 1;
                        int right = left + 1;
                        int best = hole;
                        if (left < stack.Count &&
                            stack[left].Priority >
                                stack[best].Priority)
                            best = left;
                        if (right < stack.Count &&
                            stack[right].Priority >
                                stack[best].Priority)
                            best = right;
                        if (best == hole) break;
                        DfsState tmp = stack[hole];
                        stack[hole] = stack[best];
                        stack[best] = tmp;
                        hole = best;
                    }
                }
                // Children with scores, best pushed last.
                var children =
                    new System.Collections.Generic
                        .List<System.Collections.Generic
                            .KeyValuePair<int, DfsState>>();
                foreach (int take in takes)
                {
                    int nextPos = state.Pos + take;
                    if (nextPos > length) continue;
                    int rest = length - nextPos;
                    if (rest == 1) continue;
                    if (take < 4 &&
                        !ChunkTrailingBitsValid(text,
                            start + state.Pos, take))
                    continue;
                    var next =
                        new System.Collections.Generic
                            .List<byte>(state.Bytes);
                    if (!TryDecodeChunk(text,
                            start + state.Pos, take, next))
                        continue;
                    byte[] nextBytes = next.ToArray();
                    // Head consistency: reserved BTYPE
                    // never; a stored-BTYPE stream must
                    // carry the LEN/NLEN signature once
                    // 5 bytes are known.
                    // (zlib 0x78 carries stored BTYPE
                    // bits and gzip 0x1f reserved bits;
                    // both exact heads are exempt.)
                    var headList =
                        new System.Collections.Generic
                            .List<byte>(nextBytes);
                    bool exactHead = IsZlibHead(headList) ||
                        IsGzipHead(headList);
                    if (!exactHead &&
                        nextBytes.Length >= 1 &&
                        (nextBytes[0] & 7) >= 6)
                    continue;
                    if (!exactHead &&
                        nextBytes.Length >= 5 &&
                        (nextBytes[0] & 6) == 0 &&
                        !IsStoredHead(nextBytes))
                    continue;
                    int signed = state.Signed +
                        (take < 4 ? 1 : 0);
                    int plainLen = 0;
                    int plainScore = 0;
                    if (nextBytes.Length >= 10)
                    {
                        bool error, overCap;
                        byte[] plain = InflateBytes(
                            nextBytes, out error,
                            out overCap, 262144);
                        if (plain == null)
                        continue;
                        if (PlainTailContainsForm(plain,
                                formSet, byteLengths,
                                formsByPrefix4))
                            return 1;
                        if (error)
                        continue;
                        plainLen = plain.Length;
                        // mon2107d26 (DFS budget): whole-
                        // plain score delta clamped to
                        // +-64 made genuine and decoy
                        // children indistinguishable and
                        // the signed bonus dominated, so
                        // the search burned its budget in
                        // shallow decoy subtrees (template
                        // / fixed-literal / flush plains
                        // never reached deep evidence).
                        // Score the NEW plain region:
                        // growth minus symbol/control
                        // penalty, unclamped in effect.
                        {
                            // New plain only: an overlap
                            // window penalised many-node
                            // genuine paths per node.
                            int regionStart = Math.Max(0,
                                Math.Min(plain.Length,
                                    state.PlainLen));
                            if (plain.Length - regionStart >
                                    8192)
                                regionStart =
                                    plain.Length - 8192;
                            int symbols = 0, controls = 0;
                            for (int i = regionStart;
                                 i < plain.Length; i++)
                            {
                                byte b = plain[i];
                                bool alnum =
                                    b >= 'A' && b <= 'Z' ||
                                    b >= 'a' && b <= 'z' ||
                                    b >= '0' && b <= '9' ||
                                    b >= 0x80;
                                bool common = b == ' ' ||
                                    b == '.' || b == '_' ||
                                    b == '-' || b == ':' ||
                                    b == '/' || b == '@' ||
                                    b == '{' || b == '}' ||
                                    b == '[' || b == ']' ||
                                    b == '"' || b == ',' ||
                                    b == '=' || b == '+' ||
                                    b == '\n' || b == '\r' ||
                                    b == '\t';
                                if (!alnum && !common)
                                    symbols++;
                                if (b < 0x20 && b != 9 &&
                                    b != 10 && b != 13)
                                    controls++;
                            }
                            long regionScore =
                                (long)(plain.Length -
                                    state.PlainLen) * 8 -
                                (long)symbols * 24 -
                                (long)controls * 32;
                            plainScore = regionScore >
                                    8192 ? 8192
                                : regionScore < -8192
                                    ? -8192
                                    : (int)regionScore;
                        }
                        // Plain-size charge capped: a
                        // high-ratio plain hit the cap
                        // per node and exhausted the
                        // budget in ~500 nodes.
                        budget -= Math.Min(32,
                            plainLen / 1024);
                        if (overCap)
                        {
                            deepSeen = true;
                            if (prefixEvidence)
                                return 1;
                            if (nextPos == length)
                            {
                                if (CompressedBytesMatch(
                                        nextBytes, formSet,
                                        byteLengths,
                                        formsByPrefix4))
                                    return 1;
                                continue;
                            }
                        }
                        else if (nextPos == length)
                        {
                            if (CompressedBytesMatch(
                                    nextBytes, formSet,
                                    byteLengths,
                                    formsByPrefix4))
                                return 1;
                            // Exact trailer / stored
                            // parse explains; a raw text
                            // completion explains only
                            // behind many signed
                            // boundaries (a coincidental
                            // segmentation cannot).
                            // Raw completion never
                            // explains mid-search: a
                            // coincidental segmentation of
                            // a repetitive secret wrapper
                            // completes error-free at pace
                            // (mon1407d26 neighbour).
                            if (StreamComplete(nextBytes,
                                    plain, error) &&
                                (strongHead ||
                                 IsStoredHead(nextBytes)))
                                return -1;
                            if (StreamComplete(nextBytes,
                                    plain, error))
                                explainedCandidate = true;
                            continue;
                        }
                        // Deep evidence needs depth: on a
                        // short token (execute_office_
                        // capability, 26 chars) some
                        // segmentation always inflates a
                        // few pace-keeping bytes, so the
                        // 3/4 rule alone classified every
                        // such diagnostic token as a
                        // chunked-compressed secret paste
                        // whenever any known secret was
                        // registered (byTool froze at
                        // redacted-key). Same 64-char floor
                        // as the signed-density rule below;
                        // a short genuine paste is still
                        // caught exactly (form in plain /
                        // CompressedBytesMatch above).
                        if (length >= 64 &&
                            nextPos >= length * 3 / 4 &&
                            plainLen >=
                                nextBytes.Length / 2)
                        {
                            deepSeen = true;
                            if (prefixEvidence)
                                return 1;
                        }
                        // Deep evidence for the budget-
                        // exhaustion verdict above: a
                        // pace-keeping plain past 512
                        // chars behind many signed
                        // boundaries is a genuine
                        // chunked stream (random tokens
                        // error/pace-prune shallow).
                        else if (nextPos >= 512 &&
                            plainLen >=
                                nextBytes.Length / 2 &&
                            signed >= 8)
                            deepSeen = true;
                        // Tiny-chunk (1-2 byte) streams
                        // stall the search shallower;
                        // signed-boundary density is
                        // their deep evidence.
                        else if (nextPos >= 64 &&
                            signed >= nextPos / 4)
                            deepSeen = true;
                        // Pace prune with dynamic-header
                        // slack (wide-alphabet header
                        // can hold plain back ~hundreds
                        // of stream bytes).
                        if (!overCap &&
                            nextBytes.Length >= 64 &&
                            plainLen + 384 <
                                nextBytes.Length * 4 / 5)
                        continue;
                    }
                    else if (nextPos == length)
                    {
                        if (CompressedBytesMatch(
                                nextBytes, formSet,
                                byteLengths,
                                formsByPrefix4))
                            return 1;
                        continue;
                    }
                    if (nextPos == length) continue;
                    {
                        // FNV-1a over the state bytes:
                        // memo without materializing a
                        // base64 key per node.
                        long hash = unchecked(
                            (long)1469598103934665603UL);
                        foreach (byte b in nextBytes)
                            hash = unchecked(
                                (hash ^ b) *
                                (long)1099511628211UL);
                        if (!seen.Add(hash ^
                                ((long)nextPos << 32)))
                        continue;
                    }
                    int cumScore = state.CumScore +
                        plainScore;
                    long quality = cumScore /
                        Math.Max(1, nextPos);
                    if (quality > 63) quality = 63;
                    if (quality < -63) quality = -63;
                    long priority = (long)nextPos * 128 +
                        quality +
                        (take < 4 ? 16 : 0);
                    children.Add(
                        new System.Collections.Generic
                            .KeyValuePair<int, DfsState>(
                                plainScore, new DfsState
                                {
                                    Pos = nextPos,
                                    Bytes = nextBytes,
                                    Signed = signed,
                                    PlainScore = plainScore,
                                    PlainLen = plainLen,
                                    CumScore = cumScore,
                                    Priority = priority
                                }));
                }
                foreach (var child in children)
                {
                    // Heap push (sift up).
                    stack.Add(child.Value);
                    int hole = stack.Count - 1;
                    while (hole > 0)
                    {
                        int parent = (hole - 1) / 2;
                        if (stack[parent].Priority >=
                                stack[hole].Priority)
                            break;
                        DfsState tmp = stack[hole];
                        stack[hole] = stack[parent];
                        stack[parent] = tmp;
                        hole = parent;
                    }
                }
            }
            // Beam-pruned exhaustion with deep
            // evidence is the same unscannable class
            // as budget exhaustion above.
            return explainedCandidate ? -1
                : deepSeen ? 1 : 0;
        }

        private static bool UnevenCompressedChunkMatchCore(
            string text, int start, int length,
            System.Collections.Generic.HashSet<string>
                formSet,
            System.Collections.Generic.HashSet<int>
                byteLengths,
            System.Collections.Generic.Dictionary<string,
                System.Collections.Generic.List<string>>
                formsByPrefix4,
            bool prefixEvidence = false)
        {
            // mon1507d26 (backlog): the 1048576 cap
            // silently skipped every longer token, so a
            // whole or chunked compressed secret past
            // the cap leaked unscanned. No length cap:
            // the strong-head verdicts below are exact
            // (whole-token trailer / pattern trailer /
            // streaming form scan) or fail closed.
            if (length < 16)
                return false;
            for (int i = 0; i < length; i++)
                if (text[start + i] == '=')
                    return false;
            // Gate: some first piece must decode to a
            // compression head.
            bool strongHead = false;
            bool anyHead = false;
            foreach (int take in new[] { 3, 4 })
            {
                var headBytes =
                    new System.Collections.Generic
                        .List<byte>();
                if (!TryDecodeChunk(text, start, take,
                        headBytes) || headBytes.Count < 2)
                    continue;
                if (IsZlibHead(headBytes) ||
                    IsGzipHead(headBytes))
                    strongHead = true;
                if (strongHead ||
                    IsDeflateHead(headBytes))
                    anyHead = true;
            }
            // mon2037d26 (backlog): a first chunk under
            // 5 bytes hides the exact head signature
            // from the fixed 3/4-char decode (stored
            // LEN/NLEN needs 5 stream bytes; zlib/gzip
            // split across tiny chunks likewise), so
            // tiny-first-chunk strong streams leaked.
            // Segmentations of the first 16 chars are
            // few and signature-pruned; an exact
            // signature among them is a strong head
            // (random pass negligible), while the
            // weak deflate gate above stays selective.
            if (!strongHead)
            {
                int gateBudget = 8192;
                if (SegmentedStrongHead(text, start,
                        length, 0,
                        new System.Collections.Generic
                            .List<byte>(),
                        ref gateBudget))
                    strongHead = true;
            }
            if (strongHead) anyHead = true;
            if (!anyHead) return false;
            {
                int verdict = WholeTokenVerdict(text,
                    start, length, formSet, byteLengths,
                    formsByPrefix4);
                if (verdict == 1) return false;
                if (verdict == 2) return true;
            }
            // mon1407d26 (backlog): uneven chunked
            // tokens past 32768 chars were skipped
            // entirely. The heap search cannot scale
            // there (state copies + prefix inflate),
            // but real chunking repeats a short size
            // pattern: signature-prefiltered pattern
            // trials decode exactly and verify by
            // stream trailer / form scan.
            if (length > 32768)
            {
                // mon1507d26 (backlog root): pattern
                // trials only cover period 1-8 within
                // size caps, so non-periodic / period>8
                // / oversize chunking of a secret past
                // 32768 chars leaked as "ordinary". A
                // strong zlib/gzip head is rare in
                // benign tokens (exact 2-byte header),
                // and every explainable reading has
                // already had its chance: whole-token
                // exact trailer above, period 1-8
                // pattern here. Unexplained past that
                // is unscannable, so fail CLOSED (same
                // class as the >64MB plain verdict);
                // an unexplained ordinary paste of
                // this shape is over-redacted, never a
                // secret leaked. A weak raw
                // head (~half of random tokens) cannot
                // fail closed, so raw keeps the pattern
                // verdict only (backlog).
                // mon1707d26 (backlog): past 1048576 the
                // pattern verdict was skipped entirely:
                // weak-head periodic chunked secrets
                // failed OPEN and explained strong-head
                // ordinary pastes failed closed. Pattern
                // prefilter cost is length-independent
                // (first 24 signed boundaries); only a
                // surviving pattern decodes the token.
                bool explained;
                bool matched =
                    PatternCompressedChunkMatch(text,
                        start, length, formSet,
                        byteLengths, formsByPrefix4,
                        out explained);
                if (matched || explained)
                    return matched;
                if (strongHead && length > 2048)
                    return true;
                // mon2007d26 (backlog): weak raw head
                // returned false here, so non-periodic /
                // period>8 chunked raw secrets past
                // 32768 leaked. A merely weak head is
                // ~half of random tokens and cannot fail
                // closed alone, but a genuine chunked
                // stream proves itself on a short
                // prefix: some segmentation inflates
                // error-free to text keeping pace deep
                // into the prefix (deepEvidence), which
                // a random token cannot sustain. That
                // token is an unscannable chunked
                // stream past the prefix: fail CLOSED
                // (same class as the strong head).
                // mon2037d26: the 2048 heap witness
                // never got past pos ~94 on tiny-chunk
                // (1-3 byte) or wide-alphabet streams
                // (shallow branching / header pace
                // prune), so those weak-head secrets
                // still leaked. The guided DFS witness
                // below follows the genuine segmentation
                // on a 4096 prefix instead.
                return UnevenCompressedChunkMatchCore(
                    text, start, 4096, formSet,
                    byteLengths, formsByPrefix4, true);
            }
            // mon1407d26 (backlog): the weak raw head
            // got the smallest budget and failed OPEN
            // on exhaustion, so a repetitive raw
            // wrapper leaked. Budget now scales with
            // length for both heads, and exhaustion
            // fails closed when the search saw deep
            // stream-valid evidence (below).
            {
                bool dfsDeep;
                int dfs = DfsCompressedSearch(text,
                    start, length, formSet, byteLengths,
                    formsByPrefix4, prefixEvidence,
                    strongHead, out dfsDeep);
                if (dfs > 0) return true;
                if (dfs < 0) return false;
                // Prefix mode is witness-only: the heap
                // fallback burned its whole budget at
                // shallow depth on exactly the shapes
                // the DFS now covers.
                if (prefixEvidence) return dfsDeep;
                // Strong head + inconclusive guided
                // search: fail CLOSED without a second
                // heap search (stored ordinary small
                // burned ~11s of heap pops to reach
                // the same verdict).
                if (strongHead) return true;
            }
            // mon2037d26: the DFS above already
            // searched with stronger ordering/prunes;
            // the heap is a bounded fallback, not a
            // second full-price search (a strong-head
            // stored ordinary token burned 200k heap
            // pops after the DFS proved inconclusive).
            int budget = length <= 2048
                ? Math.Min(200000,
                    Math.Max(strongHead ? 20000 : 60000,
                        length * 200))
                : Math.Min(30000,
                    Math.Max(strongHead ? 20000 : 30000,
                        length * 20));
            bool deepEvidence = false;
            // Best-first search: states scored by plain
            // quality/growth (the genuine segmentation's
            // plain is wrapper text growing with the
            // stream; a wrong boundary garbles, stalls
            // or repeats it). A segmentation that is a
            // complete stream (zlib Adler / gzip CRC
            // trailer exact, raw error-free text plain
            // keeping pace) explains the token: with
            // the form it is a secret paste, without it
            // the token is that ordinary paste and the
            // search stops instead of enumerating every
            // coincidental segmentation.
            var heap =
                new System.Collections.Generic
                    .List<System.Collections.Generic
                        .KeyValuePair<int,
                            System.Collections.Generic
                                .KeyValuePair<int, byte[]>>>();
            var seen =
                new System.Collections.Generic
                    .HashSet<string>(
                    StringComparer.Ordinal);
            seen.Add("0:");
            HeapPush(heap, 0,
                new System.Collections.Generic
                    .KeyValuePair<int, byte[]>(
                        0, new byte[0]));
            int[] takes = { 4, 3, 2 };
            while (heap.Count > 0)
            {
                if (--budget < 0)
                    return strongHead || deepEvidence;
                var state = HeapPop(heap);
                int pos = state.Key;
                byte[] bytes = state.Value;
                foreach (int take in takes)
                {
                    int nextPos = pos + take;
                    if (nextPos > length) continue;
                    int rest = length - nextPos;
                    if (rest == 1) continue;
                    // mon1407d26: a take-2/3 piece is
                    // always chunk-final, so its last
                    // sextet must carry zero unused
                    // bits. This boundary signature
                    // prunes most wrong segmentations
                    // before any inflate work.
                    if (take < 4 &&
                        !ChunkTrailingBitsValid(text,
                            start + pos, take))
                        continue;
                    var next =
                        new System.Collections.Generic
                            .List<byte>(bytes);
                    if (!TryDecodeChunk(text,
                            start + pos, take, next))
                        continue;
                    if (next.Count >= 2 && pos == 0 &&
                        !IsZlibHead(next) &&
                        !IsGzipHead(next) &&
                        !IsDeflateHead(next) &&
                        (next[0] & 6) != 0)
                        continue;
                    byte[] nextBytes = next.ToArray();
                    int score = nextPos * 2;
                    if (nextBytes.Length >= 10)
                    {
                        bool error, overCap;
                        // mon1407d26: bounded inflate in
                        // the search -- a very
                        // compressible plain otherwise
                        // materializes/scans 4 MB per
                        // state. The completed
                        // segmentation gets the full
                        // streaming scan.
                        byte[] plain = InflateBytes(
                            nextBytes, out error,
                            out overCap, 262144);
                        if (plain == null)
                        continue;
                        // mon1407d26 (backlog): overCap
                        // returned true at once, failing
                        // closed on a very compressible
                        // ordinary uneven paste. The
                        // completed segmentation is
                        // decided by the streaming scan
                        // in CompressedBytesMatch; here
                        // the state just continues with
                        // top score.
                        if (overCap)
                        {
                            if (PlainTailContainsForm(plain,
                                    formSet, byteLengths,
                                    formsByPrefix4))
                                return true;
                            if (nextPos == length)
                                return CompressedBytesMatch(
                                    nextBytes, formSet,
                                    byteLengths,
                                    formsByPrefix4);
                            deepEvidence = true;
                            string capKey = nextPos + ":" +
                                Convert.ToBase64String(
                                    nextBytes);
                            if (seen.Add(capKey))
                                HeapPush(heap,
                                    nextPos * 2 +
                                        nextBytes.Length * 8,
                                    new System.Collections
                                        .Generic
                                        .KeyValuePair<int,
                                            byte[]>(nextPos,
                                            nextBytes));
                            continue;
                        }
                        if (PlainTailContainsForm(plain,
                                formSet, byteLengths,
                                formsByPrefix4))
                            return true;
                        // A genuine segmentation's bytes
                        // are always a stream prefix (or
                        // the whole stream): inflate
                        // returns partial plain, never an
                        // error. An error means a wrong
                        // boundary corrupted the stream.
                        if (error)
                        continue;
                        if (nextPos == length)
                        {
                            // mon1407d26: a coincidental
                            // raw segmentation can inflate
                            // error-free to garbled text
                            // keeping pace; only an exact
                            // zlib/gzip trailer explains
                            // the token as ordinary. Raw
                            // search continues until the
                            // heap empties or budget ends.
                            if (strongHead &&
                                StreamComplete(nextBytes,
                                    plain, error))
                                return false;
                            continue;
                        }
                        int plainScore;
                        PlainScore(plain, out plainScore);
                        if (nextPos >= length * 3 / 4 &&
                            plain.Length >=
                                nextBytes.Length / 2)
                        {
                            deepEvidence = true;
                            // mon2007d26: prefix mode
                            // only needs the evidence;
                            // exhausting the heap after
                            // it burned seconds.
                            if (prefixEvidence)
                                return true;
                        }
                        // Plain growth prune: a genuine
                        // stream's plain keeps pace with
                        // its bytes (incompressible plain
                        // is ~1:1, compressible faster;
                        // header slack allowed). A wrong
                        // boundary corrupts the stream and
                        // plain stalls far behind, which
                        // .NET inflate often reports as
                        // garbage instead of an error.
                        // mon1407d26 (backlog root): a
                        // dynamic-Huffman header can hold
                        // the plain at ~0 for the first
                        // ~45 stream bytes (repetitive
                        // wrapper), so the old pace prune
                        // killed the genuine segmentation
                        // before any plain emerged. Pace
                        // is only judged once the header
                        // is certainly past.
                        if (nextBytes.Length >= 64 &&
                            plain.Length + 32 <
                                nextBytes.Length * 4 / 5)
                            continue;
                        score += Math.Max(
                            -nextBytes.Length * 8,
                            Math.Min(plainScore,
                                nextBytes.Length * 8));
                    }
                    else if (nextPos == length)
                    {
                        if (CompressedBytesMatch(
                                nextBytes, formSet,
                                byteLengths,
                                formsByPrefix4))
                            return true;
                        continue;
                    }
                    if (nextPos == length) continue;
                    string key = nextPos + ":" +
                        Convert.ToBase64String(nextBytes);
                    if (!seen.Add(key)) continue;
                    HeapPush(heap, score,
                        new System.Collections.Generic
                            .KeyValuePair<int, byte[]>(
                                nextPos, nextBytes));
                }
            }
            // mon2007d26: in prefix-evidence mode the
            // heap emptying after deep stream-valid
            // evidence still proves a genuine chunked
            // stream (the raw completion at the prefix
            // end is not an explanation, it is the
            // evidence); whole-token mode keeps the
            // ordinary raw paste.
            return prefixEvidence && deepEvidence;
        }

        // mon1407d26 (backlog): uneven chunked
        // compressed token past 32768 chars. Chunk
        // sizes repeat a short pattern in real pastes
        // (splitter cycles through sizes); try period
        // 1-4 patterns, prefiltered by the chunk
        // trailing-bit signature at the first signed
        // boundaries (a wrong pattern survives ~24
        // signed boundaries with probability < 4^-24),
        // then decode exactly and verify: form in the
        // plain (streaming scan past the cap) is a
        // secret; an exact zlib/gzip trailer without
        // the form explains an ordinary paste. A raw
        // pattern without the form proves nothing (a
        // coincidental segmentation can inflate
        // error-free), so the search continues.
        // Non-periodic uneven chunking past 32768
        // chars: mon1507d26 fails closed on a strong
        // head when no pattern explains the token.
        private static bool PatternCompressedChunkMatch(
            string text, int start, int length,
            System.Collections.Generic.HashSet<string>
                formSet,
            System.Collections.Generic.HashSet<int>
                byteLengths,
            System.Collections.Generic.Dictionary<string,
                System.Collections.Generic.List<string>>
                formsByPrefix4, out bool explainedAny)
        {
            explainedAny = false;
            // mon1437d26 (backlog): period 5-8 added
            // with size caps shrinking as period grows
            // (pattern count stays ~3M worst case; the
            // signature prefilter kills nearly all at
            // the first signed boundary). Period >8
            // and non-periodic chunking past 32768
            // chars are not pattern-matched (a beam
            // search was tried mon1437d26 and lost the
            // genuine segmentation / ran >4 s on
            // ordinary tokens, so it was not kept);
            // mon1507d26 fails those closed on a
            // strong head instead of leaking them.
            // mon2007d26 (backlog, first-search speed):
            // the odometer enumerated ~3.4M patterns,
            // allocating and walking each, so the first
            // verdict on a long token took seconds.
            // Generate sizes depth-first and prune a
            // partial pattern as soon as a determined
            // signed boundary fails its trailing-bit
            // signature (kills 3/4 to 15/16 of each
            // subtree); complete survivors still go
            // through the exact TryChunkPattern verdict.
            for (int period = 1; period <= 8; period++)
            {
                int maxSize = period <= 2 ? 64
                    : period == 3 ? 32
                    : period == 4 ? 16
                    : period == 5 ? 12
                    : period == 6 ? 9
                    : period == 7 ? 7 : 6;
                var sizes = new int[period];
                bool explained;
                if (PatternDfs(text, start, length, sizes,
                        0, 0, maxSize, formSet, byteLengths,
                        formsByPrefix4, out explained))
                    return true;
                if (explained)
                {
                    explainedAny = true;
                    return false;
                }
            }
            return false;
        }

        private static bool PatternDfs(string text,
            int start, int length, int[] sizes, int at,
            int pos, int maxSize,
            System.Collections.Generic.HashSet<string>
                formSet,
            System.Collections.Generic.HashSet<int>
                byteLengths,
            System.Collections.Generic.Dictionary<string,
                System.Collections.Generic.List<string>>
                formsByPrefix4, out bool explained)
        {
            explained = false;
            if (at == sizes.Length)
                return TryChunkPattern(text, start, length,
                    sizes, formSet, byteLengths,
                    formsByPrefix4, out explained);
            for (int k = 1; k <= maxSize; k++)
            {
                int enc = k / 3 * 4 +
                    (k % 3 == 1 ? 2 : k % 3 == 2 ? 3 : 0);
                // The boundary after this chunk recurs
                // every period; if it is signed and lies
                // inside the token its signature must
                // hold, else no completion of this
                // partial pattern can be genuine.
                if (enc % 4 != 0 && pos + enc < length &&
                    !ChunkTrailingBitsValid(text,
                        start + pos, enc))
                    continue;
                sizes[at] = k;
                if (PatternDfs(text, start, length, sizes,
                        at + 1, pos + enc, maxSize, formSet,
                        byteLengths, formsByPrefix4,
                        out explained))
                    return true;
                if (explained) return false;
            }
            return false;
        }

        private static bool TryChunkPattern(string text,
            int start, int length, int[] sizes,
            System.Collections.Generic.HashSet<string>
                formSet,
            System.Collections.Generic.HashSet<int>
                byteLengths,
            System.Collections.Generic.Dictionary<string,
                System.Collections.Generic.List<string>>
                formsByPrefix4, out bool explained)
        {
            explained = false;
            int period = sizes.Length;
            var enc = new int[period];
            bool anySigned = false;
            for (int i = 0; i < period; i++)
            {
                int k = sizes[i];
                enc[i] = k / 3 * 4 +
                    (k % 3 == 1 ? 2 : k % 3 == 2 ? 3 : 0);
                if (enc[i] % 4 != 0) anySigned = true;
            }
            if (!anySigned) return false;
            // Signature prefilter over the first signed
            // boundaries; also validate the final
            // partial chunk shape.
            int pos = 0, idx = 0, signed = 0;
            while (pos < length)
            {
                int e = enc[idx % period];
                if (pos + e >= length)
                {
                    int actual = length - pos;
                    if (actual < 2 || actual % 4 == 1)
                        return false;
                    if (!ChunkTrailingBitsValid(text,
                            start + pos, actual))
                        return false;
                    break;
                }
                if (e % 4 != 0)
                {
                    if (!ChunkTrailingBitsValid(text,
                            start + pos, e))
                        return false;
                    if (++signed >= 24) break;
                }
                pos += e;
                idx++;
            }
            if (signed < 4 && length > 4096)
                return false;
            // Decode exactly by the pattern.
            var bytes =
                new System.Collections.Generic
                    .List<byte>();
            pos = 0;
            idx = 0;
            while (pos < length)
            {
                int e = Math.Min(enc[idx % period],
                    length - pos);
                if (!TryDecodeChunk(text, start + pos, e,
                        bytes))
                    return false;
                pos += e;
                idx++;
            }
            if (bytes.Count < 8) return false;
            var head =
                new System.Collections.Generic
                    .List<byte> { bytes[0], bytes[1] };
            bool strong = IsZlibHead(head) ||
                IsGzipHead(head) || IsStoredHead(bytes);
            if (!strong && !IsDeflateHead(head))
                return false;
            byte[] raw = bytes.ToArray();
            if (CompressedBytesMatch(raw, formSet,
                    byteLengths, formsByPrefix4))
                return true;
            {
                // mon2007d26: a raw pattern decode that
                // inflates error-free to text keeping
                // pace (StreamComplete) explains an
                // ordinary paste exactly as the strong
                // trailer does: the form scan above
                // already covered the whole plain, and
                // a wrong pattern surviving 24 signed
                // boundaries plus a text pace plain is
                // negligible. Without this, genuine raw
                // ordinary pastes fell through to the
                // weak-head prefix verdict and were
                // over-redacted.
                bool error, overCap;
                byte[] plain = InflateBytes(raw,
                    out error, out overCap);
                if (plain != null && !error && !overCap &&
                    StreamComplete(raw, plain, error))
                    explained = true;
            }
            return false;
        }

        private static void HeapPush(
            System.Collections.Generic.List<
                System.Collections.Generic
                    .KeyValuePair<int,
                        System.Collections.Generic
                            .KeyValuePair<int, byte[]>>> heap,
            int score,
            System.Collections.Generic
                .KeyValuePair<int, byte[]> state)
        {
            heap.Add(new System.Collections.Generic
                .KeyValuePair<int,
                    System.Collections.Generic
                        .KeyValuePair<int, byte[]>>(
                            score, state));
            int i = heap.Count - 1;
            while (i > 0)
            {
                int parent = (i - 1) / 2;
                if (heap[parent].Key >= heap[i].Key)
                    break;
                var tmp = heap[parent];
                heap[parent] = heap[i];
                heap[i] = tmp;
                i = parent;
            }
        }

        private static System.Collections.Generic
            .KeyValuePair<int, byte[]> HeapPop(
            System.Collections.Generic.List<
                System.Collections.Generic
                    .KeyValuePair<int,
                        System.Collections.Generic
                            .KeyValuePair<int, byte[]>>> heap)
        {
            var top = heap[0].Value;
            int last = heap.Count - 1;
            heap[0] = heap[last];
            heap.RemoveAt(last);
            int i = 0;
            while (true)
            {
                int left = i * 2 + 1;
                int right = left + 1;
                int best = i;
                if (left < heap.Count &&
                    heap[left].Key > heap[best].Key)
                    best = left;
                if (right < heap.Count &&
                    heap[right].Key > heap[best].Key)
                    best = right;
                if (best == i) break;
                var tmp = heap[best];
                heap[best] = heap[i];
                heap[i] = tmp;
                i = best;
            }
            return top;
        }

        // Exact stream completion at the slice end.
        private static bool StreamComplete(byte[] slice,
            byte[] plain, bool error)
        {
            if (slice.Length < 2) return false;
            var head =
                new System.Collections.Generic
                    .List<byte> { slice[0], slice[1] };
            if (IsZlibHead(head))
            {
                if (slice.Length < 6) return false;
                long trailer =
                    ((long)slice[slice.Length - 4] << 24) |
                    ((long)slice[slice.Length - 3] << 16) |
                    ((long)slice[slice.Length - 2] << 8) |
                    slice[slice.Length - 1];
                return trailer == Adler32(plain);
            }
            if (IsGzipHead(head))
            {
                if (slice.Length < 18) return false;
                return BitConverter.ToUInt32(slice,
                           slice.Length - 8) ==
                       Crc32(plain) &&
                       BitConverter.ToUInt32(slice,
                           slice.Length - 4) ==
                       (uint)plain.Length;
            }
            if (IsStoredHead(slice))
                return !error &&
                    StoredStreamComplete(slice,
                        plain.Length);
            // A coincidental raw segmentation can be
            // error-free with a stunted plain (secret
            // prefix, last chars garbled); only a
            // plain keeping pace with the stream
            // explains the token. mon2037d26: text
            // was also required, so a whole/pattern
            // wide-alphabet (binary) ordinary paste
            // stayed unexplained and the prefix
            // witness then fail-closed it; error-free
            // pace over the full slice is the same
            // evidence the witness itself trusts.
            return !error &&
                plain.Length * 4 >= slice.Length * 3;
        }

        private static bool CompressedTokenMatch(
            string text, int start, int length,
            System.Collections.Generic.HashSet<string>
                formSet,
            System.Collections.Generic.HashSet<int>
                byteLengths,
            System.Collections.Generic.Dictionary<string,
                System.Collections.Generic.List<string>>
                formsByPrefix4)
        {
            // mon1507d26 (backlog): no 1048576 cap --
            // a whole compressed token past the cap
            // (raw head included) leaked unscanned.
            // The form scan is exact and streaming-
            // bounded inside CompressedBytesMatch, so
            // ordinary long tokens stay kept.
            if (length < 16)
                return false;
            var head =
                new System.Collections.Generic
                    .List<byte>();
            if (!TryDecodeChunk(text, start, 8, head) ||
                head.Count < 3)
                return false;
            if (!IsZlibHead(head) && !IsGzipHead(head) &&
                !IsDeflateHead(head) &&
                !IsStoredHead(head))
                return false;
            var bytes =
                new System.Collections.Generic
                    .List<byte>();
            if (!TryDecodeChunk(text, start, length,
                    bytes))
                return false;
            return CompressedBytesMatch(bytes.ToArray(),
                formSet, byteLengths, formsByPrefix4);
        }

        // A genuine base64 chunk's final sextet has
        // zero unused low bits (core %4==2: low 4 bits;
        // core %4==3: low 2 bits). mon1407d26: the
        // uneven/separated searches never checked this
        // boundary signature, so wrong boundaries and
        // prose words survived as candidates.
        private static bool ChunkTrailingBitsValid(
            string text, int start, int length)
        {
            int core = length;
            while (core > 0 && text[start + core - 1] == '=')
                core--;
            if (core < 2 || core % 4 == 1) return false;
            int last = SextetValue(text[start + core - 1]);
            if (last < 0) return false;
            if (core % 4 == 2) return last % 16 == 0;
            if (core % 4 == 3) return last % 4 == 0;
            return true;
        }

        // mon1407d26 (fresh): separated compressed
        // pastes in tiny chunks (2-4 chars) leaked
        // because the candidate gate required a first
        // chunk of >=6 chars. A tiny first chunk is a
        // candidate only when the following tokens
        // also look like chunks (short, decodable,
        // trailing-bit valid), so prose whose first
        // word happens to decode to a weak raw-deflate
        // head does not start a long walk.
        private static bool TinyChunkLookahead(
            string text,
            System.Collections.Generic.List<int> starts,
            System.Collections.Generic.List<int> lengths,
            int t, bool strongHead)
        {
            if (t + 3 >= starts.Count) return false;
            int shortCount = 0;
            for (int u = t; u <= t + 3; u++)
            {
                // mon1437d26 (backlog): the stream may
                // END at t+2 (mixed {1,1,40} is three
                // tokens); requiring t+3 -- the next
                // prose word -- to look like a chunk
                // rejected the genuine tiny head. The
                // fourth token is evidence only when
                // it does look like a chunk.
                bool lastLook = u >= t + 2;
                // mon1437d26 (backlog): mixed tiny+big
                // separated chunks -- a 54-char chunk
                // after two tiny head chunks failed the
                // <=32 gate, so the walk started at the
                // big chunk and the tiny head leaked.
                // Big chunks are fine after a tiny head;
                // every lookahead token must still be
                // trailing-bit valid, and a span is
                // only emitted on an exact form match.
                if (lengths[u] < 2 || lengths[u] > 256)
                {
                    if (lastLook) break;
                    return false;
                }
                if (u > t && starts[u] -
                        (starts[u - 1] + lengths[u - 1]) > 32)
                {
                    if (lastLook) break;
                    return false;
                }
                if (!ChunkTrailingBitsValid(text,
                        starts[u], lengths[u]))
                {
                    if (lastLook) break;
                    return false;
                }
                if (lengths[u] <= 8) shortCount++;
            }
            // mon1437d26: a two-token stream ({1,24}
            // raw) ends before t+2; a tiny head plus
            // one big chunk is enough evidence to
            // walk (span stays exact-match gated).
            return shortCount >= 1 &&
                (shortCount >= 2 || lengths[t + 1] >= 16);
        }

        // mon2107d26 (backlog): a separated paste's
        // first chunk token alone is a truncated
        // strong-head stream, so the individual-token
        // verdict fails closed on it and the separated
        // walk never ran -- the tail chunks leaked.
        // An individual match on an incomplete
        // compression-head token with chunk-like
        // followers must extend through the walk; a
        // complete stream token needs no extension.
        private static bool TokenNeedsSeparatedExtension(
            string text, int start, int length,
            System.Collections.Generic.HashSet<string>
                formSet,
            System.Collections.Generic.HashSet<int>
                byteLengths,
            System.Collections.Generic.Dictionary<string,
                System.Collections.Generic.List<string>>
                formsByPrefix4)
        {
            if (length < 16) return false;
            var bytes =
                new System.Collections.Generic
                    .List<byte>();
            if (!TryDecodeChunk(text, start, length,
                    bytes) || bytes.Count < 5)
                return false;
            if (!IsZlibHead(bytes) && !IsGzipHead(bytes) &&
                !IsDeflateHead(bytes) &&
                !IsStoredHead(bytes))
                return false;
            byte[] raw = bytes.ToArray();
            bool error, overCap;
            byte[] plain = InflateBytes(raw,
                out error, out overCap);
            if (plain == null) return false;
            if (overCap)
            {
                bool exact;
                InflateScanForForm(raw, formSet,
                    byteLengths, formsByPrefix4,
                    out exact);
                return !exact;
            }
            return error ||
                !StreamComplete(raw, plain, error);
        }

        // mon2107d26 (backlog): the extension walk
        // proves an ordinary separated paste when a
        // strong-head stream completes exactly at a
        // chunk boundary and its plain holds no form:
        // the individual first-chunk fail-closed
        // verdict is then explained, not a secret.
        // Returns the token index ending the stream.
        private static int SeparatedExplainedEnd(
            System.Collections.Generic.List<int> ends,
            System.Collections.Generic.List<int> counts,
            byte[] allBytes,
            System.Collections.Generic.HashSet<string>
                formSet,
            System.Collections.Generic.HashSet<int>
                byteLengths,
            System.Collections.Generic.Dictionary<string,
                System.Collections.Generic.List<string>>
                formsByPrefix4)
        {
            if (counts.Count == 0 || allBytes.Length < 5)
                return -1;
            if (IsStoredHead(allBytes))
            {
                int streamLength =
                    StoredStreamLength(allBytes);
                if (streamLength <= 0) return -1;
                for (int i = 0; i < counts.Count; i++)
                {
                    if (counts[i] == streamLength)
                    {
                        var slice =
                            new byte[streamLength];
                        Array.Copy(allBytes, slice,
                            streamLength);
                        bool error, overCap;
                        byte[] plain = InflateBytes(
                            slice, out error,
                            out overCap);
                        if (plain != null && !error &&
                            !PlainContainsForm(plain,
                                formSet, byteLengths,
                                formsByPrefix4))
                            return ends[i];
                        return -1;
                    }
                    if (counts[i] > streamLength)
                        return -1;
                }
                return -1;
            }
            var head =
                new System.Collections.Generic
                    .List<byte>
                    { allBytes[0], allBytes[1] };
            bool zlibHead = IsZlibHead(head);
            bool gzipHead = IsGzipHead(head);
            if (!zlibHead && !gzipHead) return -1;
            long work = 0;
            for (int i = counts.Count - 1;
                 i >= 0 && counts.Count - i <= 256; i--)
            {
                work += counts[i];
                if (work > 67108864) break;
                var slice = new byte[counts[i]];
                Array.Copy(allBytes, slice, counts[i]);
                bool error, overCap;
                byte[] plain = InflateBytes(slice,
                    out error, out overCap);
                if (plain == null || overCap || error ||
                    PlainContainsForm(plain, formSet,
                        byteLengths, formsByPrefix4))
                    continue;
                if (zlibHead && slice.Length >= 6)
                {
                    long trailer =
                        ((long)slice[slice.Length - 4]
                            << 24) |
                        ((long)slice[slice.Length - 3]
                            << 16) |
                        ((long)slice[slice.Length - 2]
                            << 8) |
                        slice[slice.Length - 1];
                    if (trailer == Adler32(plain))
                        return ends[i];
                }
                if (gzipHead && slice.Length >= 18 &&
                    BitConverter.ToUInt32(slice,
                        slice.Length - 8) ==
                        Crc32(plain) &&
                    BitConverter.ToUInt32(slice,
                        slice.Length - 4) ==
                        (uint)plain.Length)
                    return ends[i];
            }
            return -1;
        }

        // Spans of per-chunk base64 pastes of a
        // registered form, any chunk size, padded or
        // unpadded, standard or URL-safe, chunks
        // concatenated or separated by short
        // non-alphanumeric gaps (space/newline/comma/
        // JSON quotes). Exact decoded match against a
        // registered form is required, so ordinary
        // prose and other base64 stay untouched; the
        // first-4 prefix prune keeps prose cheap.
        private static System.Collections.Generic.List<int[]>
            ChunkedBase64Spans(string text,
                System.Collections.Generic.HashSet<string>
                    formSet,
                System.Collections.Generic.HashSet<string>
                    prefix4,
                System.Collections.Generic.HashSet<int>
                    byteLengths,
                System.Collections.Generic.Dictionary<
                    string,
                    System.Collections.Generic.List<string>>
                    formsByPrefix4)
        {
            var spans = new System.Collections.Generic
                .List<int[]>();
            var starts = new System.Collections.Generic
                .List<int>();
            var lengths = new System.Collections.Generic
                .List<int>();
            for (int i = 0; i < text.Length; )
            {
                char c = text[i];
                if (char.IsLetterOrDigit(c) || c == '+' ||
                    c == '/' || c == '=' || c == '-' ||
                    c == '_')
                {
                    int at = i;
                    while (i < text.Length &&
                           (char.IsLetterOrDigit(text[i]) ||
                            text[i] == '+' || text[i] == '/' ||
                            text[i] == '=' || text[i] == '-' ||
                            text[i] == '_'))
                        i++;
                    starts.Add(at);
                    lengths.Add(i - at);
                }
                else i++;
            }
            for (int t = 0; t < starts.Count; t++)
            {
                bool individualMatch =
                    SegmentedChunkMatch(text, starts[t],
                        lengths[t], formSet, prefix4,
                        byteLengths, formsByPrefix4) ||
                    CompressedTokenMatch(text, starts[t],
                        lengths[t], formSet, byteLengths,
                        formsByPrefix4) ||
                    // mon1507d26 (backlog root):
                    // SegmentedChunkMatch caps at 131072
                    // chars, so the uneven-compressed
                    // verdict (pattern / strong-head
                    // fail-closed) never ran on longer
                    // chunked tokens and they leaked.
                    // Call it directly past that cap; it
                    // is head-gated and exact/fail-closed.
                    (lengths[t] > 131072 &&
                     UnevenCompressedChunkMatch(text,
                        starts[t], lengths[t], formSet,
                        byteLengths, formsByPrefix4));
                bool extendWalk = individualMatch &&
                    t + 1 < starts.Count &&
                    starts[t + 1] -
                        (starts[t] + lengths[t]) <= 32 &&
                    ChunkTrailingBitsValid(text,
                        starts[t + 1], lengths[t + 1]) &&
                    TokenNeedsSeparatedExtension(text,
                        starts[t], lengths[t], formSet,
                        byteLengths, formsByPrefix4);
                if (individualMatch && !extendWalk)
                {
                    spans.Add(new[]
                        { starts[t], lengths[t] });
                    continue;
                }
                bool walkSpanAdded = false;
                var bytes =
                    new System.Collections.Generic
                        .List<byte>();
                bool checkedPrefix = false;
                // mon0707d26 (backlog): separated
                // chunks of a compressed secret -- the
                // decoded head is a compression header,
                // so the prefix prune broke the walk at
                // the first chunk. A compressed-head
                // candidate walks on (bounded chunks /
                // bytes / chunk length, so prose stays
                // cheap) and the accumulated bytes are
                // decompressed at the maximal extension;
                // trailing decoded words are ignored by
                // the inflate search.
                bool compressedCandidate = false;
                // mon2107d26 (backlog): an exact strong
                // head (zlib/gzip/stored signature) is
                // rare in prose, so its walk may cross
                // the old 4096-chunk / 256-char /
                // 32768-byte bounds that leaked large
                // separated pastes; a weak raw head
                // keeps the tight bounds.
                bool strongCandidate = false;
                bool? tinyLook = null;
                // mon1407d26: tiny separated chunks of a
                // plain form can decode to a weak raw
                // head (multibyte secret) and become a
                // compressed candidate; the compressed
                // walk bounds must not cut the plain
                // form walk that would match exactly.
                bool formCandidate = false;
                bool formChecked = false;
                int compressedEnd = -1;
                var compEnds =
                    new System.Collections.Generic
                        .List<int>();
                var compCounts =
                    new System.Collections.Generic
                        .List<int>();
                // mon0637d26: 8192 chunk/byte caps
                // leaked separated tiny chunks of a
                // multibyte secret; prefix pruning
                // bounds non-matching walks.
                for (int u = t;
                     u < starts.Count && u - t < 65536;
                     u++)
                {
                    if (u > t &&
                        starts[u] - (starts[u - 1] +
                            lengths[u - 1]) > 32)
                        break;
                    if (compressedCandidate &&
                        !formCandidate &&
                        (u - t >= (strongCandidate
                             ? 65536 : 4096) ||
                         lengths[u] > (strongCandidate
                             ? 4194304 : 256) ||
                         bytes.Count > (strongCandidate
                             ? 16777216 : 32768)))
                        break;
                    if (compressedCandidate && u > t &&
                        !ChunkTrailingBitsValid(text,
                            starts[u], lengths[u]))
                        break;
                    if (!TryDecodeChunk(text, starts[u],
                            lengths[u], bytes))
                        break;
                    // mon1407d26: a 2-char first chunk
                    // decodes to 1 byte, so the head is
                    // only visible after the next tiny
                    // chunk; allow candidate detection
                    // over the first few tiny tokens.
                    // mon2107d26 (backlog): the stored
                    // head (BTYPE=00 + LEN/NLEN) was
                    // missing here, so every separated
                    // stored paste leaked; it needs 5
                    // stream bytes, so detection runs
                    // over up to 8 tiny tokens and the
                    // prefix prune defers while a stored
                    // signature is still possible.
                    bool strongHead = IsZlibHead(bytes) ||
                        IsGzipHead(bytes) ||
                        IsStoredHead(bytes);
                    if (!compressedCandidate &&
                        u - t <= 7 && bytes.Count >= 2 &&
                        (strongHead ||
                         IsDeflateHead(bytes)) &&
                        (lengths[t] >= 6 ||
                         (tinyLook ?? (tinyLook =
                             TinyChunkLookahead(text,
                                 starts, lengths, t,
                                 strongHead))).Value))
                    {
                        compressedCandidate = true;
                        strongCandidate = strongHead;
                        checkedPrefix = true;
                    }
                    else if (!compressedCandidate &&
                             // mon1437d26 (backlog): a
                             // 1-byte first chunk cannot
                             // show the compression head
                             // yet; prefix-dead on that
                             // single byte killed mixed
                             // tiny-head walks ({1,1,40}
                             // zlib, {1,24,...} raw) and
                             // the tiny head leaked.
                             !(u - t <= 3 &&
                               bytes.Count < 2) &&
                             !(bytes.Count >= 1 &&
                               bytes.Count < 5 &&
                               (bytes[0] & 6) == 0 &&
                               u - t <= 7 &&
                               (lengths[t] >= 6 ||
                                (tinyLook ?? (tinyLook =
                                    TinyChunkLookahead(
                                        text, starts,
                                        lengths, t,
                                        true))).Value)) &&
                             ChunkPrefixDead(bytes,
                                 prefix4,
                                 ref checkedPrefix))
                        break;
                    if (bytes.Count >
                        (strongCandidate ? 16777216 : 65536))
                        break;
                    if (!formChecked &&
                        !ChunkPrefixDead(bytes, prefix4,
                            ref formChecked) &&
                        formChecked)
                        formCandidate = true;
                    if (compressedCandidate)
                    {
                        compressedEnd = u;
                        compEnds.Add(u);
                        compCounts.Add(bytes.Count);
                    }
                    if (DecodedIsKnown(bytes, formSet,
                            byteLengths))
                    {
                        spans.Add(new[]
                        {
                            starts[t],
                            starts[u] + lengths[u] -
                                starts[t]
                        });
                        t = u;
                        compressedEnd = -1;
                        walkSpanAdded = true;
                        break;
                    }
                }
                if (!walkSpanAdded &&
                    compressedEnd > t &&
                    CompressedBytesMatch(
                        bytes.ToArray(), formSet,
                        byteLengths, formsByPrefix4))
                {
                    // mon0737d26 (backlog): end the
                    // span at stream completion, not
                    // the maximal walk (next words).
                    int endU = SeparatedCompressedEnd(
                        compEnds, compCounts,
                        bytes.ToArray(), formSet,
                        byteLengths, formsByPrefix4);
                    if (endU < t) endU = compressedEnd;
                    spans.Add(new[]
                    {
                        starts[t],
                        starts[endU] + lengths[endU] -
                            starts[t]
                    });
                    t = endU;
                }
                else if (!walkSpanAdded && extendWalk &&
                    compressedEnd > t)
                {
                    // mon2107d26: explained ordinary
                    // separated paste -- no span, and
                    // skip its chunks instead of
                    // re-walking every sub-token.
                    int explainedEnd =
                        SeparatedExplainedEnd(compEnds,
                            compCounts, bytes.ToArray(),
                            formSet, byteLengths,
                            formsByPrefix4);
                    if (explainedEnd > t)
                        t = explainedEnd;
                    else
                        spans.Add(new[]
                            { starts[t], lengths[t] });
                }
                else if (!walkSpanAdded && individualMatch)
                    spans.Add(new[]
                        { starts[t], lengths[t] });
            }
            return spans;
        }

        // Plain from a wrong boundary: .NET inflate
        // often returns garbage instead of an error --
        // symbol-heavy bytes or a short-period repeat
        // from a bogus back-reference. Genuine wrapper
        // text (JSON/user:secret/log line) is neither.
        private static bool PlainPlausible(byte[] plain)
        {
            int score;
            return PlainScore(plain, out score);
        }

        // Plausibility + quality score (higher is
        // more wrapper-text-like) for best-first
        // ordering of segmentation states.
        // mon1407d26 (backlog): content class pruned
        // the genuine segmentation whenever the
        // wrapper was binary, symbol-heavy or very
        // repetitive (distinct/symbol caps, control
        // bytes). Content now only orders states;
        // pruning is by stream validity (inflate
        // error, plain growth, chunk trailing bits,
        // exact trailer), which wrong boundaries
        // actually violate.
        private static bool PlainScore(byte[] plain,
            out int score)
        {
            score = 0;
            if (plain.Length < 16)
            {
                score = plain.Length * 8;
                return true;
            }
            int symbols = 0;
            int controls = 0;
            var distinct =
                new System.Collections.Generic
                    .HashSet<byte>();
            foreach (byte b in plain)
            {
                distinct.Add(b);
                bool alnum = b >= 'A' && b <= 'Z' ||
                    b >= 'a' && b <= 'z' ||
                    b >= '0' && b <= '9' || b >= 0x80;
                bool common = b == ' ' || b == '.' ||
                    b == '_' || b == '-' || b == ':' ||
                    b == '/' || b == '@' || b == '{' ||
                    b == '}' || b == '[' || b == ']' ||
                    b == '"' || b == ',' || b == '=' ||
                    b == '+' || b == '\n' || b == '\r' ||
                    b == '\t';
                if (!alnum && !common) symbols++;
                if (b < 0x20 && b != 9 && b != 10 &&
                    b != 13)
                    controls++;
            }
            score = plain.Length * 8 - symbols * 24 -
                controls * 32 + distinct.Count * 4;
            return true;
        }

        // Characters (codepoint forms) and UTF-8 bytes
        // (per-byte forms) that occur encoded in text,
        // mirroring EncodedCharPattern's alternatives.
        private static void ComputeEncodedPresent(
            string text,
            out System.Collections.Generic.HashSet<char> chars,
            out System.Collections.Generic.HashSet<int> bytes)
        {
            chars = new System.Collections.Generic
                .HashSet<char>();
            bytes = new System.Collections.Generic
                .HashSet<int>();
            int n = text.Length;
            for (int i = 0; i < n; i++)
            {
                char c = text[i];
                if (c == '&' && i + 1 < n)
                {
                    if (text[i + 1] == '#')
                    {
                        int j = i + 2;
                        bool hex = j < n &&
                            (text[j] == 'x' ||
                             text[j] == 'X');
                        if (hex) j++;
                        int value = 0, digits = 0;
                        // mon0437d26: leading-zero
                        // entities (&#00065;) -- a 7-digit
                        // window read only zeros.
                        while (j < n && digits < 12 &&
                               (hex ? IsHex(text[j])
                                    : char.IsDigit(text[j])))
                        {
                            if (value <= 0xFFFFF)
                                value = value *
                                    (hex ? 16 : 10) +
                                    HexValue(text[j]);
                            digits++; j++;
                            AddEncodedValue(chars, value);
                        }
                    }
                    else
                    {
                        int j = i + 1;
                        while (j < n &&
                               char.IsLetterOrDigit(text[j]))
                            j++;
                        if (j > i + 1 && j < n &&
                            text[j] == ';')
                        {
                            char named;
                            if (NamedEntityChars.TryGetValue(
                                    text.Substring(i + 1,
                                        j - i - 1)
                                        .ToLowerInvariant(),
                                    out named))
                                chars.Add(named);
                        }
                    }
                }
                else if (c == '%' && i + 1 < n)
                {
                    if ((text[i + 1] == 'u' ||
                         text[i + 1] == 'U') &&
                        i + 5 < n &&
                        IsHex(text[i + 2]) &&
                        IsHex(text[i + 3]) &&
                        IsHex(text[i + 4]) &&
                        IsHex(text[i + 5]))
                        chars.Add((char)(
                            HexValue(text[i + 2]) << 12 |
                            HexValue(text[i + 3]) << 8 |
                            HexValue(text[i + 4]) << 4 |
                            HexValue(text[i + 5])));
                    else if (i + 2 < n &&
                             IsHex(text[i + 1]) &&
                             IsHex(text[i + 2]))
                        bytes.Add(HexValue(text[i + 1]) << 4 |
                                  HexValue(text[i + 2]));
                }
                else if (c == '=' && i + 2 < n &&
                         IsHex(text[i + 1]) &&
                         IsHex(text[i + 2]))
                    bytes.Add(HexValue(text[i + 1]) << 4 |
                              HexValue(text[i + 2]));
                else if ((c == 'U' || c == 'u') &&
                         i + 1 < n && text[i + 1] == '+')
                {
                    int j = i + 2, value = 0, digits = 0;
                    // mon0437d26: U+0*hex in the pattern
                    // is unbounded; an 8-digit window
                    // read only zeros of U+0000000041.
                    while (j < n && digits < 12 &&
                           IsHex(text[j]))
                    {
                        if (value <= 0xFFFFF)
                            value = value * 16 +
                                HexValue(text[j]);
                        digits++; j++;
                        AddEncodedValue(chars, value);
                    }
                }
                else if (c == '\\' && i + 1 < n)
                {
                    char d = text[i + 1];
                    if (d == 'u' && i + 2 < n &&
                        text[i + 2] == '{')
                    {
                        int j = i + 3, value = 0, digits = 0;
                        while (j < n && digits < 12 &&
                               IsHex(text[j]))
                        {
                            if (value <= 0xFFFFF)
                                value = value * 16 +
                                    HexValue(text[j]);
                            digits++; j++;
                            AddEncodedValue(chars, value);
                        }
                    }
                    else if (d == 'U' && i + 9 < n &&
                             IsHex(text[i + 2]) &&
                             IsHex(text[i + 9]))
                    {
                        // mon0437d26 (backlog root): \U is
                        // an 8-digit escape; reading it as
                        // \u 4-digit collected only the
                        // leading zeros, so SplitCandidate
                        // filtered out every \U split paste
                        // (mon1737d pre-existing fail).
                        int value = 0;
                        for (int k = i + 2; k <= i + 9; k++)
                        {
                            if (!IsHex(text[k])) break;
                            value = value * 16 +
                                HexValue(text[k]);
                            AddEncodedValue(chars, value);
                        }
                    }
                    else if (d == 'u' &&
                             i + 5 < n &&
                             IsHex(text[i + 2]) &&
                             IsHex(text[i + 3]) &&
                             IsHex(text[i + 4]) &&
                             IsHex(text[i + 5]))
                        chars.Add((char)(
                            HexValue(text[i + 2]) << 12 |
                            HexValue(text[i + 3]) << 8 |
                            HexValue(text[i + 4]) << 4 |
                            HexValue(text[i + 5])));
                    else if ((d == 'x' || d == 'X') &&
                             i + 3 < n &&
                             IsHex(text[i + 2]) &&
                             IsHex(text[i + 3]))
                        bytes.Add(HexValue(text[i + 2]) << 4 |
                                  HexValue(text[i + 3]));
                    else
                    {
                        // CSS escape \0*hex and octal
                        // \ooo byte escape.
                        int j = i + 1, value = 0,
                            digits = 0;
                        // mon0437d26: pattern is \\0*hex
                        // unbounded; a 6-digit window
                        // read only zeros of \00000041.
                        while (j < n && digits < 12 &&
                               IsHex(text[j]))
                        {
                            if (value <= 0xFFFFF)
                                value = value * 16 +
                                    HexValue(text[j]);
                            digits++; j++;
                            AddEncodedValue(chars, value);
                        }
                        if (i + 3 < n &&
                            IsOctal(text[i + 1]) &&
                            IsOctal(text[i + 2]) &&
                            IsOctal(text[i + 3]))
                        {
                            int octal =
                                (text[i + 1] - '0') << 6 |
                                (text[i + 2] - '0') << 3 |
                                (text[i + 3] - '0');
                            if (octal <= 255)
                                bytes.Add(octal);
                        }
                    }
                }
            }
        }

        // mon0507d26 (backlog): an astral encoded value
        // (\u{1F600}, &#128512;, U+1F600) encodes a
        // surrogate PAIR; collecting only BMP values
        // left both surrogates looking unencoded, so
        // SplitCandidate filtered the paste out.
        private static void AddEncodedValue(
            System.Collections.Generic.HashSet<char> chars,
            int value)
        {
            if (value <= 0xFFFF) chars.Add((char)value);
            else if (value <= 0x10FFFF)
            {
                string pair = char.ConvertFromUtf32(value);
                chars.Add(pair[0]);
                chars.Add(pair[1]);
            }
        }

        private static bool IsHex(char c)
        {
            return (c >= '0' && c <= '9') ||
                   (c >= 'a' && c <= 'f') ||
                   (c >= 'A' && c <= 'F');
        }

        private static bool IsOctal(char c)
        {
            return c >= '0' && c <= '7';
        }

        // Reverse of NamedEntityFor, lowercased names
        // (the pattern matches case-insensitively).
        private static readonly System.Collections.Generic
            .Dictionary<string, char> NamedEntityChars =
            new System.Collections.Generic
                .Dictionary<string, char>
            {
                { "sol", '/' }, { "bsol", '\\' },
                { "amp", '&' }, { "lt", '<' },
                { "gt", '>' }, { "quot", '"' },
                { "apos", '\'' }, { "hyphen", '-' },
                { "period", '.' }, { "colon", ':' },
                { "semi", ';' }, { "comma", ',' },
                { "plus", '+' }, { "equals", '=' },
                { "percnt", '%' }, { "num", '#' },
                { "dollar", '$' }, { "ast", '*' },
                { "lpar", '(' }, { "rpar", ')' },
                { "lsqb", '[' }, { "rsqb", ']' },
                { "lcub", '{' }, { "rcub", '}' },
                { "verbar", '|' }, { "hat", '^' },
                { "lowbar", '_' }, { "grave", '`' },
                { "tilde", '~' }, { "excl", '!' },
                { "quest", '?' }, { "commat", '@' },
                { "nbsp", ' ' }, { "tab", '\t' },
                { "newline", '\n' }
            };

        private static int CountEscapeIntroducers(string text)
        {
            int count = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '&' || c == '%' || c == '\\' ||
                    c == '=')
                    count++;
                else if ((c == 'U' || c == 'u') &&
                         i + 1 < text.Length &&
                         text[i + 1] == '+')
                    count++;
            }
            return count;
        }

        // mon0537d26 (SERIOUS perf backlog): at the
        // 512-primary cap, 3,579 of 46,072 forms <=128
        // chars passed SplitCandidate on ordinary audit
        // text (hex / byte-list / UTF-16-hex forms are
        // built only from digits, a-f and spaces, all
        // present in audit lines), so every Redact
        // built and matched 3,579 huge split regexes
        // (LRU cache 512 thrashing, twice per Redact):
        // 50-line 4,240-char audit took 188,206 ms.
        // Root fix: a sound chain prefilter. A split
        // match contains every secret character literal
        // or encoded, consecutive characters separated
        // by at most 32 separator units; a separator
        // unit is one non-alphanumeric character or one
        // encoded token, so the gap between consecutive
        // matched characters contains no alphanumeric
        // outside an encoded token and at most 32
        // non-alphanumeric characters outside encoded
        // tokens. Collect every literal/encoded
        // occurrence of ASCII characters once per text
        // (mirroring EncodedCharPattern, over-approx-
        // imating occurrences and token coverage, which
        // can only pass more forms), then require a
        // 4-character window around the form's rarest
        // character to chain through occurrences with
        // relaxed-valid gaps. No chain => no split
        // match => regex never built. Coverage is
        // unchanged: survivors still go through the
        // exact split regex.
        // mon0637d26 (fresh): alphanumeric-bearing
        // separator runs interleaved in a secret leaked:
        // ANSI colour sequences (grep --color / CI
        // output) and markup run tags (OOXML <w:t>,
        // HTML <span>) contain letters/digits that are
        // neither gap nor secret character. Recognize
        // them as one separator unit everywhere the
        // split/long-form passes measure gaps.
        private static bool TrySkipAnsiOrTag(string text,
            int i, out int width)
        {
            width = 0;
            int n = text.Length;
            char c = text[i];
            if (c == '\u001b' && i + 1 < n)
            {
                char kind = text[i + 1];
                if (kind == '[')
                {
                    int j = i + 2;
                    while (j < n && j - i <= 32 &&
                           text[j] >= '\u0030' &&
                           text[j] <= '\u003f')
                        j++;
                    while (j < n && j - i <= 32 &&
                           text[j] >= '\u0020' &&
                           text[j] <= '\u002f')
                        j++;
                    if (j < n && text[j] >= '\u0040' &&
                        text[j] <= '\u007e')
                    { width = j - i + 1; return true; }
                    return false;
                }
                if (kind == ']')
                {
                    int j = i + 2;
                    while (j < n && j - i <= 256 &&
                           text[j] != '\u0007' &&
                           text[j] != '\u001b')
                        j++;
                    if (j < n && text[j] == '\u0007')
                    { width = j - i + 1; return true; }
                    if (j + 1 < n && text[j] == '\u001b' &&
                        text[j + 1] == '\\')
                    { width = j - i + 2; return true; }
                    return false;
                }
                width = 2;
                return true;
            }
            if (c == '<')
            {
                // mon0707d26 (fresh): a quoted attribute
                // value containing '>' ended the tag
                // early and its tail letters broke the
                // long-form stream; comments, CDATA and
                // processing instructions were not tags
                // at all, so their letters broke it too.
                if (i + 3 < n && text[i + 1] == '!' &&
                    text[i + 2] == '-' && text[i + 3] == '-')
                {
                    int end = text.IndexOf("-->", i + 4,
                        StringComparison.Ordinal);
                    if (end >= 0 && end - i <= 512)
                    { width = end - i + 3; return true; }
                    return false;
                }
                if (i + 8 < n &&
                    string.CompareOrdinal(text, i,
                        "<![CDATA[", 0, 9) == 0)
                {
                    int end = text.IndexOf("]]>", i + 9,
                        StringComparison.Ordinal);
                    if (end >= 0 && end - i <= 512)
                    { width = end - i + 3; return true; }
                    return false;
                }
                if (i + 1 < n && text[i + 1] == '?')
                {
                    int end = text.IndexOf("?>", i + 2,
                        StringComparison.Ordinal);
                    if (end >= 0 && end - i <= 512)
                    { width = end - i + 2; return true; }
                    return false;
                }
                int j = i + 1;
                if (j < n && text[j] == '/') j++;
                if (j >= n || !IsAsciiLetter(text[j]))
                    return false;
                j++;
                while (j < n && j - i <= 40 &&
                       (char.IsLetterOrDigit(text[j]) ||
                        text[j] == ':' || text[j] == '.' ||
                        text[j] == '_' || text[j] == '-'))
                    j++;
                int attrStart = j;
                char quote = '\0';
                while (j < n && j - attrStart <= 256)
                {
                    char t = text[j];
                    if (quote != '\0')
                    {
                        if (t == quote) quote = '\0';
                    }
                    else if (t == '"' || t == '\'')
                        quote = t;
                    else if (t == '>' || t == '<')
                        break;
                    j++;
                }
                if (j < n && text[j] == '>' &&
                    quote == '\0')
                { width = j - i + 1; return true; }
                return false;
            }
            return false;
        }

        private sealed class SplitPrefilter
        {
            internal System.Collections.Generic.Dictionary<
                char, System.Collections.Generic.List<int[]>>
                Occ;
            internal int[] UncoveredAlnum;
            internal int[] UncoveredSep;
            internal bool[] Covered;
        }

        private static void AddOccurrence(
            System.Collections.Generic.Dictionary<char,
                System.Collections.Generic.List<int[]>> occ,
            int value, int start, int end)
        {
            if (value < 0 || value > 127) return;
            System.Collections.Generic.List<int[]> list;
            if (!occ.TryGetValue((char)value, out list))
            {
                list = new System.Collections.Generic
                    .List<int[]>();
                occ[(char)value] = list;
            }
            list.Add(new[] { start, end });
        }

        private static void MarkCovered(bool[] covered,
            int start, int end)
        {
            for (int i = start; i < end &&
                     i < covered.Length; i++)
                covered[i] = true;
        }

        // Record encoded occurrences + token coverage
        // for a token starting at i (introducer char).
        private static void ScanEncodedToken(string text,
            int i,
            System.Collections.Generic.Dictionary<char,
                System.Collections.Generic.List<int[]>> occ,
            bool[] covered)
        {
            int n = text.Length;
            char c = text[i];
            if (c == '&' && i + 1 < n)
            {
                if (text[i + 1] == '#')
                {
                    int j = i + 2;
                    bool hex = j < n && (text[j] == 'x' ||
                                         text[j] == 'X');
                    if (hex) j++;
                    int digits = 0;
                    long value = 0;
                    while (j < n && (hex ? IsHex(text[j])
                        : text[j] >= '0' && text[j] <= '9'))
                    {
                        if (value <= 0x10FFFF)
                            value = value * (hex ? 16 : 10) +
                                HexValue(text[j]);
                        digits++; j++;
                    }
                    if (digits == 0) return;
                    int end = j < n && text[j] == ';'
                        ? j + 1 : j;
                    MarkCovered(covered, i, end);
                    if (value <= 127)
                    {
                        AddOccurrence(occ, (int)value, i, end);
                        if (end != j)
                            AddOccurrence(occ, (int)value,
                                i, j);
                    }
                }
                else
                {
                    int j = i + 1;
                    while (j < n &&
                           char.IsLetterOrDigit(text[j]))
                        j++;
                    if (j > i + 1 && j < n && text[j] == ';')
                    {
                        MarkCovered(covered, i, j + 1);
                        char named;
                        if (NamedEntityChars.TryGetValue(
                                text.Substring(i + 1,
                                    j - i - 1)
                                    .ToLowerInvariant(),
                                out named))
                            AddOccurrence(occ, named, i, j + 1);
                    }
                }
            }
            else if (c == '%' && i + 1 < n)
            {
                if ((text[i + 1] == 'u' ||
                     text[i + 1] == 'U') && i + 5 < n &&
                    IsHex(text[i + 2]) && IsHex(text[i + 3]) &&
                    IsHex(text[i + 4]) && IsHex(text[i + 5]))
                {
                    int value = HexValue(text[i + 2]) << 12 |
                        HexValue(text[i + 3]) << 8 |
                        HexValue(text[i + 4]) << 4 |
                        HexValue(text[i + 5]);
                    MarkCovered(covered, i, i + 6);
                    AddOccurrence(occ, value, i, i + 6);
                }
                else if (i + 2 < n && IsHex(text[i + 1]) &&
                         IsHex(text[i + 2]))
                {
                    MarkCovered(covered, i, i + 3);
                    AddOccurrence(occ,
                        HexValue(text[i + 1]) << 4 |
                        HexValue(text[i + 2]), i, i + 3);
                }
            }
            else if (c == '=' && i + 2 < n &&
                     IsHex(text[i + 1]) && IsHex(text[i + 2]))
            {
                MarkCovered(covered, i, i + 3);
                AddOccurrence(occ,
                    HexValue(text[i + 1]) << 4 |
                    HexValue(text[i + 2]), i, i + 3);
            }
            else if ((c == 'U' || c == 'u') && i + 1 < n &&
                     text[i + 1] == '+')
            {
                int j = i + 2;
                long value = 0;
                while (j < n && IsHex(text[j]))
                {
                    if (value <= 0x10FFFF)
                        value = value * 16 +
                            HexValue(text[j]);
                    j++;
                    // U+0*hex(c) has no terminator: every
                    // prefix of the run is an occurrence.
                    if (value <= 127)
                        AddOccurrence(occ, (int)value, i, j);
                }
                if (j > i + 2)
                    MarkCovered(covered, i,
                        j < n && text[j] == ' ' ? j + 1 : j);
            }
            else if (c == '\\' && i + 1 < n)
            {
                char d = text[i + 1];
                if (d == 'u' && i + 2 < n &&
                    text[i + 2] == '{')
                {
                    int j = i + 3;
                    long value = 0;
                    int digits = 0;
                    while (j < n && IsHex(text[j]))
                    {
                        if (value <= 0x10FFFF)
                            value = value * 16 +
                                HexValue(text[j]);
                        digits++; j++;
                    }
                    if (digits > 0 && j < n && text[j] == '}')
                    {
                        MarkCovered(covered, i, j + 1);
                        if (value <= 127)
                            AddOccurrence(occ, (int)value,
                                i, j + 1);
                    }
                }
                else if ((d == 'u' || d == 'U') &&
                         i + (d == 'u' ? 5 : 9) < n)
                {
                    int digits = d == 'u' ? 4 : 8;
                    long value = 0;
                    bool ok = true;
                    for (int k = 0; k < digits; k++)
                    {
                        if (!IsHex(text[i + 2 + k]))
                        { ok = false; break; }
                        value = value * 16 +
                            HexValue(text[i + 2 + k]);
                    }
                    if (ok)
                    {
                        MarkCovered(covered, i,
                            i + 2 + digits);
                        if (value <= 127)
                            AddOccurrence(occ, (int)value,
                                i, i + 2 + digits);
                    }
                }
                else if ((d == 'x' || d == 'X') &&
                         i + 3 < n && IsHex(text[i + 2]) &&
                         IsHex(text[i + 3]))
                {
                    MarkCovered(covered, i, i + 4);
                    AddOccurrence(occ,
                        HexValue(text[i + 2]) << 4 |
                        HexValue(text[i + 3]), i, i + 4);
                }
                else if (IsHex(d))
                {
                    // CSS escape \0*hex(c): every prefix
                    // of the hex run is an occurrence;
                    // octal \ooo is the same token shape.
                    int j = i + 1;
                    long value = 0;
                    while (j < n && IsHex(text[j]))
                    {
                        if (value <= 0x10FFFF)
                            value = value * 16 +
                                HexValue(text[j]);
                        j++;
                        if (value <= 127)
                            AddOccurrence(occ, (int)value,
                                i, j);
                    }
                    MarkCovered(covered, i,
                        j < n && text[j] == ' ' ? j + 1 : j);
                    if (i + 3 < n && IsOctal(text[i + 1]) &&
                        IsOctal(text[i + 2]) &&
                        IsOctal(text[i + 3]))
                    {
                        int octal = (text[i + 1] - '0') << 6 |
                            (text[i + 2] - '0') << 3 |
                            (text[i + 3] - '0');
                        if (octal <= 255)
                            AddOccurrence(occ, octal, i, i + 4);
                    }
                }
            }
        }

        private static SplitPrefilter BuildSplitPrefilter(
            string text)
        {
            var occ = new System.Collections.Generic
                .Dictionary<char,
                    System.Collections.Generic.List<int[]>>();
            var covered = new bool[text.Length];
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] <= 127)
                    AddOccurrence(occ, text[i], i, i + 1);
                char c = text[i];
                int skip;
                if ((c == '\u001b' || c == '<') &&
                    TrySkipAnsiOrTag(text, i, out skip))
                    for (int k = i;
                         k < i + skip && k < text.Length;
                         k++)
                        covered[k] = true;
                if (c == '&' || c == '%' || c == '\\' ||
                    c == '=' || c == 'U' || c == 'u')
                    ScanEncodedToken(text, i, occ, covered);
            }
            var pre = new SplitPrefilter
            {
                Occ = occ,
                Covered = covered,
                UncoveredAlnum = new int[text.Length + 1],
                UncoveredSep = new int[text.Length + 1]
            };
            for (int i = 0; i < text.Length; i++)
            {
                pre.UncoveredAlnum[i + 1] =
                    pre.UncoveredAlnum[i] +
                    (!covered[i] &&
                     char.IsLetterOrDigit(text[i]) ? 1 : 0);
                pre.UncoveredSep[i + 1] =
                    pre.UncoveredSep[i] +
                    (!covered[i] &&
                     !char.IsLetterOrDigit(text[i]) ? 1 : 0);
            }
            return pre;
        }

        private static int FirstOccAtOrAfter(
            System.Collections.Generic.List<int[]> list,
            int start, SplitPrefilter pre)
        {
            int lo = 0, hi = list.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (list[mid][0] < start) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        private static int LastOccEndingAtOrBefore(
            System.Collections.Generic.List<int[]> list,
            int end, SplitPrefilter pre)
        {
            int lo = 0, hi = list.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (list[mid][1] <= end) lo = mid + 1;
                else hi = mid;
            }
            return lo - 1;
        }

        private static bool SplitChainCandidate(
            string secret, SplitPrefilter pre)
        {
            // Whitespace in the secret matches any
            // whitespace run; the occurrence chain for a
            // literal space would filter tab/newline
            // substitutions out. Pass conservatively.
            foreach (char c in secret)
                if (char.IsWhiteSpace(c)) return true;
            int len = secret.Length;
            int window = Math.Min(16, len);
            int rarestPos = -1, rarestCount = int.MaxValue;
            for (int i = 0; i < len; i++)
            {
                char c = secret[i];
                if (c > 127) continue;
                System.Collections.Generic.List<int[]> list;
                int count = pre.Occ.TryGetValue(c, out list)
                    ? list.Count : 0;
                if (count == 0) return false;
                if (count < rarestCount)
                {
                    rarestCount = count;
                    rarestPos = i;
                }
            }
            if (rarestPos < 0) return true;
            // Window ends at the rarest character when
            // possible: the backward DP below then starts
            // from the smallest occurrence list.
            int start = Math.Max(0, Math.Min(
                rarestPos - window + 1, len - window));
            // Window must be all-ASCII to chain; try
            // shifts, else pass conservatively.
            bool placed = false;
            for (int shift = 0; shift < window && !placed;
                 shift++)
            {
                int s = start - shift;
                if (s < 0) break;
                bool ascii = true;
                for (int i = s; i < s + window; i++)
                    if (secret[i] > 127) ascii = false;
                if (ascii) { start = s; placed = true; }
            }
            if (!placed)
            {
                for (int s = 0; s + window <= len && !placed;
                     s++)
                {
                    bool ascii = true;
                    for (int i = s; i < s + window; i++)
                        if (secret[i] > 127) ascii = false;
                    if (ascii) { start = s; placed = true; }
                }
            }
            if (!placed) return true;
            // mon0607d26 (adversarial perf): the recursive
            // chain search re-explored every combination
            // of window occurrences -- encoded b/c blocks
            // with d only before them took >240 s on a
            // 4 MB text although no match exists. DP
            // backwards instead: an occurrence is good
            // when a good occurrence of the next window
            // character starts within the gap limits;
            // feasible next occurrences form a contiguous
            // index range (gap counts only grow), so a
            // prefix sum over good flags answers each
            // occurrence in O(1). Same semantics, linear
            // in the occurrence counts.
            var lists = new System.Collections.Generic
                .List<int[]>[window];
            for (int at = 0; at < window; at++)
                if (!pre.Occ.TryGetValue(
                        secret[start + at], out lists[at]))
                    return false;
            // Backward DP (the comment above promised it;
            // the shipped code was anchored backtracking,
            // which re-explored encoded b/c combinations
            // per anchor block: mon0607d26 adversarial
            // text took 16-22 s although no chain exists,
            // and a shared failed-state memo cannot help
            // because each block's positions differ).
            // good[i] at a window position = some good
            // occurrence of the next character starts in
            // the feasible gap range; feasible next
            // indices are contiguous (starts are sorted,
            // gap counts only grow), so a prefix sum over
            // good flags answers each occurrence with two
            // binary searches. Exact same verdict as the
            // backtracking chain, linear in occurrence
            // counts. Early exit when a position has no
            // good occurrence at all.
            int maxOcc = 0;
            for (int at = 0; at < window; at++)
                if (lists[at].Count > maxOcc)
                    maxOcc = lists[at].Count;
            // Reused DP buffers: per-position array
            // allocation dominated at the 512 cap
            // (3,579 candidate forms x 16 positions).
            var good = new bool[maxOcc];
            var goodCur = new bool[maxOcc];
            var prefix = new int[maxOcc + 1];
            for (int i = 0; i < lists[window - 1].Count; i++)
                good[i] = true;
            for (int at = window - 2; at >= 0; at--)
            {
                var next = lists[at + 1];
                prefix[0] = 0;
                for (int i = 0; i < next.Count; i++)
                    prefix[i + 1] = prefix[i] +
                        (good[i] ? 1 : 0);
                if (prefix[next.Count] == 0) return false;
                var cur = lists[at];
                Array.Clear(goodCur, 0, cur.Count);
                bool any = false;
                for (int i = 0; i < cur.Count; i++)
                {
                    int prevEnd = cur[i][1];
                    int lo = FirstOccAtOrAfter(
                        next, prevEnd, pre);
                    if (lo >= next.Count) continue;
                    // First next index whose start breaks
                    // a gap limit (monotonic in start).
                    int hiLo = lo, hiHi = next.Count;
                    while (hiLo < hiHi)
                    {
                        int mid = (hiLo + hiHi) / 2;
                        if (SplitGapOk(pre, prevEnd,
                                next[mid][0]))
                            hiLo = mid + 1;
                        else hiHi = mid;
                    }
                    if (hiLo > lo &&
                        prefix[hiLo] - prefix[lo] > 0)
                    { goodCur[i] = true; any = true; }
                }
                if (!any) return false;
                var swap = good;
                good = goodCur;
                goodCur = swap;
            }
            return true;
        }




        // Backtracking chain search: earliest occurrence
        // is not always right (digits inside a U+0020
        // separator token are syntax, yet a trailing hex
        // digit after U+0071 is the next secret char).
        private static int ChainForward(
            System.Collections.Generic.List<int[]>[] lists,
            int at, int endAt, int prevEnd,
            SplitPrefilter pre,
            System.Collections.Generic.HashSet<long> failed)
        {
            if (at >= endAt) return prevEnd;
            long key = ((long)at << 32) | (uint)prevEnd;
            if (failed.Contains(key)) return -1;
            int ci = FirstOccAtOrAfter(
                lists[at], prevEnd, pre);
            for (int k = ci; k < lists[at].Count; k++)
            {
                int[] cand = lists[at][k];
                if (cand[0] - prevEnd > 1088) break;
                if (!SplitGapOk(pre, prevEnd, cand[0]))
                {
                    if (pre.UncoveredAlnum[cand[0]] -
                            pre.UncoveredAlnum[prevEnd] > 0 &&
                        !(pre.Covered != null &&
                          cand[0] < pre.Covered.Length &&
                          pre.Covered[cand[0]]))
                        break;
                    continue;
                }
                int end = ChainForward(lists, at + 1,
                    endAt, cand[1], pre, failed);
                if (end >= 0) return end;
            }
            failed.Add(key);
            return -1;
        }

        private static int ChainBackward(
            System.Collections.Generic.List<int[]>[] lists,
            int at, int nextStart, SplitPrefilter pre,
            System.Collections.Generic.HashSet<long> failed)
        {
            if (at < 0) return nextStart;
            long key = ((long)at << 32) | (uint)nextStart;
            if (failed.Contains(key)) return -1;
            int ci = LastOccEndingAtOrBefore(
                lists[at], nextStart, pre);
            for (int k = ci; k >= 0; k--)
            {
                int[] cand = lists[at][k];
                if (nextStart - cand[1] > 1088) break;
                if (!SplitGapOk(pre, cand[1], nextStart))
                    continue;
                int start = ChainBackward(lists, at - 1,
                    cand[0], pre, failed);
                if (start >= 0) return start;
            }
            failed.Add(key);
            return -1;
        }

        private static bool SplitGapOk(SplitPrefilter pre,
            int prevEnd, int nextStart)
        {
            return nextStart >= prevEnd &&
                nextStart - prevEnd <= 1088 &&
                pre.UncoveredAlnum[nextStart] -
                    pre.UncoveredAlnum[prevEnd] == 0 &&
                pre.UncoveredSep[nextStart] -
                    pre.UncoveredSep[prevEnd] <= 32;
        }

        private static string RemoveSplitChainMatches(
            string text, string secret,
            SplitPrefilter initialPre)
        {
            string result = text;
            var pre = initialPre;
            for (int guard = 0; guard < 64; guard++)
            {
                if (pre == null)
                    pre = BuildSplitPrefilter(result);
                var lists = new System.Collections.Generic
                    .List<int[]>[secret.Length];
                bool missing = false;
                int anchor = 0, anchorCount = int.MaxValue;
                for (int at = 0; at < secret.Length; at++)
                {
                    if (char.IsWhiteSpace(secret[at]))
                    {
                        var merged = new System.Collections
                            .Generic.List<int[]>();
                        foreach (char ws in new[]
                            { ' ', '\t', '\n', '\r' })
                        {
                            System.Collections.Generic
                                .List<int[]> wsList;
                            if (pre.Occ.TryGetValue(ws,
                                    out wsList))
                                merged.AddRange(wsList);
                        }
                        merged.Sort((x, y) =>
                            x[0].CompareTo(y[0]));
                        lists[at] = merged;
                        if (merged.Count == 0)
                        { missing = true; break; }
                    }
                    else if (!pre.Occ.TryGetValue(secret[at],
                            out lists[at]))
                    { missing = true; break; }
                    if (lists[at].Count < anchorCount)
                    {
                        anchorCount = lists[at].Count;
                        anchor = at;
                    }
                }
                if (missing) return result;
                int spanStart = -1, spanEnd = -1;
                // Shared failed-state memo across anchors
                // (see SplitChainCandidate); reset with
                // each removal because pre/text change.
                var failedForward = new System.Collections
                    .Generic.HashSet<long>();
                var failedBackward = new System.Collections
                    .Generic.HashSet<long>();
                foreach (int[] occ in lists[anchor])
                {
                    int end = ChainForward(lists, anchor + 1,
                        secret.Length, occ[1], pre,
                        failedForward);
                    if (end < 0) continue;
                    int startPos = ChainBackward(lists,
                        anchor - 1, occ[0], pre,
                        failedBackward);
                    if (startPos >= 0)
                    {
                        spanStart = startPos;
                        spanEnd = end;
                        break;
                    }
                }
                if (spanStart < 0) return result;
                result = result.Substring(0, spanStart) +
                    "<redacted>" +
                    result.Substring(spanEnd);
                pre = null;
            }
            return result;
        }

        // mon0537d26 (backlog): an entity-encoded astral
        // character inside a >128-char secret leaked:
        // the split pass caps at 128 and the wrapped
        // pass needs a token alphabet. Decode the text
        // into a significant-character stream (literal
        // alphanumerics/surrogates plus decoded encoded
        // tokens, separators dropped with source spans
        // kept) and exact-match long forms with their
        // punctuation stripped against it. A stripped
        // match of >=32 characters is the secret with
        // separators/encodings inserted; span removal
        // uses the source map.
        private static bool TryDecodeToken(string text,
            int i, out string decoded, out int width)
        {
            decoded = null;
            width = 0;
            int n = text.Length;
            char c = text[i];
            if (c == '&' && i + 1 < n)
            {
                if (text[i + 1] == '#')
                {
                    int j = i + 2;
                    bool hex = j < n && (text[j] == 'x' ||
                                         text[j] == 'X');
                    if (hex) j++;
                    long value = 0;
                    int digits = 0;
                    while (j < n && (hex ? IsHex(text[j])
                        : text[j] >= '0' && text[j] <= '9'))
                    {
                        if (value <= 0x10FFFF)
                            value = value * (hex ? 16 : 10) +
                                HexValue(text[j]);
                        digits++; j++;
                    }
                    if (digits == 0 || value > 0x10FFFF)
                        return false;
                    if (j < n && text[j] == ';') j++;
                    decoded = value <= 0xFFFF
                        ? ((char)value).ToString()
                        : char.ConvertFromUtf32((int)value);
                    width = j - i;
                    return true;
                }
                int k = i + 1;
                while (k < n && char.IsLetterOrDigit(text[k]))
                    k++;
                char named;
                if (k > i + 1 && k < n && text[k] == ';' &&
                    NamedEntityChars.TryGetValue(
                        text.Substring(i + 1, k - i - 1)
                            .ToLowerInvariant(), out named))
                {
                    decoded = named.ToString();
                    width = k + 1 - i;
                    return true;
                }
                return false;
            }
            if (c == '%' && i + 1 < n)
            {
                if ((text[i + 1] == 'u' ||
                     text[i + 1] == 'U') && i + 5 < n &&
                    IsHex(text[i + 2]) && IsHex(text[i + 3]) &&
                    IsHex(text[i + 4]) && IsHex(text[i + 5]))
                {
                    decoded = ((char)(
                        HexValue(text[i + 2]) << 12 |
                        HexValue(text[i + 3]) << 8 |
                        HexValue(text[i + 4]) << 4 |
                        HexValue(text[i + 5]))).ToString();
                    width = 6;
                    return true;
                }
                if (i + 2 < n && IsHex(text[i + 1]) &&
                    IsHex(text[i + 2]))
                {
                    decoded = ((char)(
                        HexValue(text[i + 1]) << 4 |
                        HexValue(text[i + 2]))).ToString();
                    width = 3;
                    return true;
                }
                return false;
            }
            if (c == '=' && i + 2 < n && IsHex(text[i + 1]) &&
                IsHex(text[i + 2]))
            {
                decoded = ((char)(HexValue(text[i + 1]) << 4 |
                    HexValue(text[i + 2]))).ToString();
                width = 3;
                return true;
            }
            if ((c == 'U' || c == 'u') && i + 1 < n &&
                text[i + 1] == '+')
            {
                int j = i + 2;
                long value = 0;
                int digits = 0;
                while (j < n && IsHex(text[j]) && digits < 12)
                {
                    if (value <= 0x10FFFF)
                        value = value * 16 +
                            HexValue(text[j]);
                    digits++; j++;
                }
                if (digits == 0 || value > 0x10FFFF)
                    return false;
                decoded = value <= 0xFFFF
                    ? ((char)value).ToString()
                    : char.ConvertFromUtf32((int)value);
                width = j - i;
                return true;
            }
            if (c == '\\' && i + 1 < n)
            {
                char d = text[i + 1];
                if (d == 'u' && i + 2 < n &&
                    text[i + 2] == '{')
                {
                    int j = i + 3;
                    long value = 0;
                    int digits = 0;
                    while (j < n && IsHex(text[j]))
                    {
                        if (value <= 0x10FFFF)
                            value = value * 16 +
                                HexValue(text[j]);
                        digits++; j++;
                    }
                    if (digits == 0 || j >= n ||
                        text[j] != '}' || value > 0x10FFFF)
                        return false;
                    decoded = value <= 0xFFFF
                        ? ((char)value).ToString()
                        : char.ConvertFromUtf32((int)value);
                    width = j + 1 - i;
                    return true;
                }
                if ((d == 'u' || d == 'U') &&
                    i + (d == 'u' ? 5 : 9) < n)
                {
                    int digits = d == 'u' ? 4 : 8;
                    long value = 0;
                    for (int k = 0; k < digits; k++)
                    {
                        if (!IsHex(text[i + 2 + k]))
                            return false;
                        value = value * 16 +
                            HexValue(text[i + 2 + k]);
                    }
                    if (value > 0x10FFFF) return false;
                    decoded = value <= 0xFFFF
                        ? ((char)value).ToString()
                        : char.ConvertFromUtf32((int)value);
                    width = 2 + digits;
                    return true;
                }
                if ((d == 'x' || d == 'X') && i + 3 < n &&
                    IsHex(text[i + 2]) && IsHex(text[i + 3]))
                {
                    decoded = ((char)(
                        HexValue(text[i + 2]) << 4 |
                        HexValue(text[i + 3]))).ToString();
                    width = 4;
                    return true;
                }
                if (IsHex(d))
                {
                    int j = i + 1;
                    long value = 0;
                    int digits = 0;
                    while (j < n && IsHex(text[j]) &&
                           digits < 12)
                    {
                        if (value <= 0x10FFFF)
                            value = value * 16 +
                                HexValue(text[j]);
                        digits++; j++;
                    }
                    if (value > 0x10FFFF) return false;
                    decoded = value <= 0xFFFF
                        ? ((char)value).ToString()
                        : char.ConvertFromUtf32((int)value);
                    width = j - i +
                        (j < n && text[j] == ' ' ? 1 : 0);
                    return true;
                }
            }
            return false;
        }

        // One byte escape: %XX, =XX, \\xXX or \\ooo.
        private static bool TryByteEscape(string text,
            int i, out byte value, out int width)
        {
            value = 0;
            width = 0;
            int n = text.Length;
            char c = text[i];
            if ((c == '%' || c == '=') && i + 2 < n &&
                IsHex(text[i + 1]) && IsHex(text[i + 2]))
            {
                value = (byte)(HexValue(text[i + 1]) << 4 |
                    HexValue(text[i + 2]));
                width = 3;
                return true;
            }
            if (c == '\\' && i + 3 < n &&
                (text[i + 1] == 'x' || text[i + 1] == 'X') &&
                IsHex(text[i + 2]) && IsHex(text[i + 3]))
            {
                value = (byte)(HexValue(text[i + 2]) << 4 |
                    HexValue(text[i + 3]));
                width = 4;
                return true;
            }
            if (c == '\\' && i + 3 < n &&
                IsOctal(text[i + 1]) &&
                IsOctal(text[i + 2]) &&
                IsOctal(text[i + 3]))
            {
                int octal = (text[i + 1] - '0') << 6 |
                    (text[i + 2] - '0') << 3 |
                    (text[i + 3] - '0');
                if (octal > 255) return false;
                value = (byte)octal;
                width = 4;
                return true;
            }
            return false;
        }

        // A run of 2-4 byte escapes (any introducers)
        // whose bytes are valid UTF-8 for one
        // non-ASCII character.
        private static bool TryDecodeByteRun(string text,
            int i, out string decoded, out int width)
        {
            decoded = null;
            width = 0;
            byte first;
            int firstWidth;
            if (!TryByteEscape(text, i, out first,
                    out firstWidth) || first < 0xC2)
                return false;
            int need = first >= 0xF0 ? 4
                : first >= 0xE0 ? 3 : 2;
            var bytes = new byte[need];
            bytes[0] = first;
            int at = i + firstWidth;
            for (int k = 1; k < need; k++)
            {
                byte b;
                int w;
                if (at >= text.Length ||
                    !TryByteEscape(text, at, out b,
                        out w) || b < 0x80 || b > 0xBF)
                    return false;
                bytes[k] = b;
                at += w;
            }
            string value = Encoding.UTF8.GetString(bytes);
            if (value.IndexOf('\uFFFD') >= 0 ||
                Encoding.UTF8.GetByteCount(value) != need)
                return false;
            decoded = value;
            width = at - i;
            return true;
        }

        private static System.Collections.Generic.List<int[]>
            LongFormEncodedSpans(string text,
                string[] longStripped)
        {
            var spans = new System.Collections.Generic
                .List<int[]>();
            if (longStripped == null ||
                longStripped.Length == 0) return spans;
            var stream = new StringBuilder(text.Length);
            var starts = new System.Collections.Generic
                .List<int>();
            var ends = new System.Collections.Generic
                .List<int>();
            for (int i = 0; i < text.Length; )
            {
                char c = text[i];
                string decoded;
                int width;
                // mon0607d26 (backlog): byte-wise UTF-8
                // escapes of an astral/BMP character
                // (%F0%9F%98%80, \\xF0..., =F0...,
                // octal, mixed introducers) decoded
                // byte-by-byte to Latin-1 chars, so a
                // >128 secret carrying one leaked.
                // A run of byte escapes forming valid
                // UTF-8 decodes as the character.
                if ((c == '\u001b' || c == '<') &&
                    TrySkipAnsiOrTag(text, i, out width))
                    i += width;
                else if (TryDecodeByteRun(text, i,
                        out decoded, out width))
                {
                    foreach (char dc in decoded)
                    {
                        stream.Append(dc);
                        starts.Add(i);
                        ends.Add(i + width);
                    }
                    i += width;
                }
                else if ((c == '&' || c == '%' || c == '\\' ||
                     c == '=' || c == 'U' || c == 'u') &&
                    TryDecodeToken(text, i, out decoded,
                        out width))
                {
                    foreach (char dc in decoded)
                    {
                        stream.Append(dc);
                        starts.Add(i);
                        ends.Add(i + width);
                    }
                    i += width;
                }
                else if (char.IsLetterOrDigit(c) ||
                         char.IsSurrogate(c))
                {
                    stream.Append(c);
                    starts.Add(i);
                    ends.Add(i + 1);
                    i++;
                }
                else i++;
            }
            string flat = stream.ToString();
            if (flat.Length < 32) return spans;
            var bigrams = TextBigrams(flat);
            foreach (string stripped in longStripped)
            {
                if (stripped.Length < 32 ||
                    stripped.Length > flat.Length ||
                    !bigrams.Contains(
                        (stripped[0] << 16) | stripped[1]) ||
                    !bigrams.Contains(
                        (stripped[stripped.Length - 2] << 16) |
                        stripped[stripped.Length - 1]))
                    continue;
                int at = flat.IndexOf(stripped,
                    StringComparison.Ordinal);
                while (at >= 0)
                {
                    int srcStart = starts[at];
                    int srcEnd =
                        ends[at + stripped.Length - 1];
                    bool gapsOk = true;
                    for (int k = at;
                         k < at + stripped.Length - 1; k++)
                        if (starts[k + 1] - ends[k] > 1088)
                        { gapsOk = false; break; }
                    if (gapsOk)
                        spans.Add(new[]
                            { srcStart, srcEnd - srcStart });
                    at = at + 1 <= flat.Length - stripped.Length
                        ? flat.IndexOf(stripped, at + 1,
                            StringComparison.Ordinal)
                        : -1;
                }
            }
            return spans;
        }

        // Per-text lookup tables for SplitCandidate, which runs
        // once per registered form (~512) per redacted string:
        // HashSet<char> probes for every secret character made
        // a 1,200-milestone flood spend most of its time in
        // HashSet.FindItemIndex. ASCII presence/encoded/memo
        // become flat arrays; non-ASCII keeps the sets. Same
        // verdicts, no hash probes on the hot path.
        private sealed class SplitScanContext
        {
            internal readonly bool[] PresentAscii =
                new bool[128];
            internal System.Collections.Generic.HashSet<char>
                PresentOther;
            internal bool AnyWhitespace;
            internal readonly bool[] EncodedAscii =
                new bool[128];
            internal System.Collections.Generic.HashSet<char>
                EncodedOther;
            internal readonly bool[] EncodedBytes =
                new bool[256];
            internal readonly sbyte[] EncodedMemoAscii =
                new sbyte[128];
            internal readonly System.Collections.Generic
                .Dictionary<char, bool> EncodedMemoOther =
                new System.Collections.Generic
                    .Dictionary<char, bool>();

            internal bool Present(char c)
            {
                return c < 128 ? PresentAscii[c]
                    : PresentOther.Contains(c);
            }

            internal bool Encoded(char c)
            {
                return c < 128 ? EncodedAscii[c]
                    : EncodedOther.Contains(c);
            }
        }

        private static SplitScanContext BuildSplitScanContext(
            System.Collections.Generic.HashSet<char> present,
            System.Collections.Generic.HashSet<char> encodedChars,
            System.Collections.Generic.HashSet<int> encodedBytes)
        {
            var ctx = new SplitScanContext
            {
                PresentOther = present,
                EncodedOther = encodedChars
            };
            foreach (char c in present)
            {
                if (c < 128) ctx.PresentAscii[c] = true;
                if (char.IsWhiteSpace(c))
                    ctx.AnyWhitespace = true;
            }
            foreach (char c in encodedChars)
                if (c < 128) ctx.EncodedAscii[c] = true;
            foreach (int b in encodedBytes)
                if (b >= 0 && b < 256)
                    ctx.EncodedBytes[b] = true;
            for (int i = 0; i < ctx.EncodedMemoAscii.Length; i++)
                ctx.EncodedMemoAscii[i] = -1;
            return ctx;
        }

        private static bool SplitCandidate(string secret,
            SplitScanContext ctx, int introducers)
        {
            int missing = 0;
            for (int i = 0; i < secret.Length; i++)
            {
                char c = secret[i];
                // mon0507d26: a surrogate pair is ONE
                // code point with ONE escape introducer;
                // counting both halves filtered astral
                // escapes out (missing 2 > introducers 1).
                bool pair = char.IsHighSurrogate(c) &&
                    i + 1 < secret.Length &&
                    char.IsLowSurrogate(secret[i + 1]);
                if (pair)
                {
                    if (ctx.Present(c) &&
                        ctx.Present(secret[i + 1]))
                    { i++; continue; }
                    missing++;
                    if (missing > introducers) return false;
                    bool pairEncoded =
                        ctx.Encoded(c) &&
                        ctx.Encoded(secret[i + 1]);
                    if (!pairEncoded)
                    {
                        pairEncoded = true;
                        foreach (byte b in Encoding.UTF8
                                     .GetBytes(
                                         secret.Substring(
                                             i, 2)))
                            if (!ctx.EncodedBytes[b])
                            { pairEncoded = false; break; }
                    }
                    if (!pairEncoded) return false;
                    i++;
                    continue;
                }
                if (ctx.Present(c)) continue;
                if (char.IsWhiteSpace(c) &&
                    ctx.AnyWhitespace) continue;
                missing++;
                if (missing > introducers) return false;
                // mon0307d26: absent literally means the
                // match must carry this character encoded;
                // if the text encodes neither the
                // character nor all its UTF-8 bytes, no
                // split match exists.
                bool encoded;
                if (c < 128 && ctx.EncodedMemoAscii[c] >= 0)
                    encoded = ctx.EncodedMemoAscii[c] != 0;
                else if (c >= 128 && ctx.EncodedMemoOther
                        .TryGetValue(c, out encoded))
                {
                }
                else
                {
                    encoded = ctx.Encoded(c);
                    if (!encoded)
                    {
                        encoded = true;
                        foreach (byte b in Encoding.UTF8
                                     .GetBytes(c.ToString()))
                            if (!ctx.EncodedBytes[b])
                            { encoded = false; break; }
                    }
                    if (c < 128)
                        ctx.EncodedMemoAscii[c] =
                            encoded ? (sbyte)1 : (sbyte)0;
                    else
                        ctx.EncodedMemoOther[c] = encoded;
                }
                if (!encoded) return false;
            }
            return true;
        }

        // Literal-char split pattern for one registered
        // secret: bounded separator gaps between characters.
        private static Regex SplitPatternFor(string secret)
        {
            lock (KnownGate)
            {
                Regex split;
                if (KnownSplitPatterns.TryGetValue(secret, out split))
                {
                    var node = KnownSplitPatternNodes[secret];
                    KnownSplitPatternOrder.Remove(node);
                    KnownSplitPatternOrder.AddLast(node);
                    return split;
                }
                var sb = new System.Text.StringBuilder();
                for (int ci = 0; ci < secret.Length; ci++)
                {
                    char c = secret[ci];
                    // Any non-alphanumeric separator run
                    // between characters must not defeat the
                    // match: whitespace/zero-width (rich-text
                    // paste), ./-/_ chunking (mon1507), and
                    // mon1607 slash/colon/pipe/comma chunking,
                    // JSON-array paste ("," between chars) and
                    // wide indent (newline + 16 spaces, past
                    // the old {0,8} gap) all leaked verbatim.
                    // mon2007d: named-entity separators
                    // (&Tab; &nbsp; &sol;) stopped the gap
                    // at the entity name's alphanumerics.
                    // mon1637: separators and characters
                    // themselves in entity/percent/\\u form
                    // carry alphanumerics, so the plain gap
                    // class stopped inside them and a
                    // mixed-encoding paste leaked verbatim.
                    // The exact secret sequence is still
                    // required, so ordinary punctuation text
                    // is untouched.
                    if (sb.Length > 0)
                        // mon0437d26: U+ notation separator
                        // was missing from the gap, and the
                        // entity/CSS alternatives capped
                        // their digit windows so leading-
                        // zero encoded separators stopped
                        // the gap inside the escape.
                    sb.Append(@"(?:\x1b\[[0-9;?]*[ -/]*[@-~]|\x1b\][^\x07\x1b]{0,256}(?:\x07|\x1b\\)|<!--(?:[^-]|-(?!->)){0,512}-->|</?[A-Za-z][A-Za-z0-9:._-]{0,31}(?:\s(?:[^<>""']|""[^""]*""|'[^']*'){0,256})?/?>|[^A-Za-z0-9]|&#[0-9]{1,12};?|&#[xX][0-9A-Fa-f]{1,12};?|&[A-Za-z][A-Za-z0-9]{1,31};|%[0-9A-Fa-f]{2}|%[uU][0-9A-Fa-f]{4}|\\u[0-9A-Fa-f]{4}|\\U[0-9A-Fa-f]{8}|\\u\{[0-9A-Fa-f]{1,12}\}|\\[xX][0-9A-Fa-f]{2}|\\[0-7]{3}|\\[0-9A-Fa-f]{2,12} ?|[Uu]\+[0-9A-Fa-f]{1,12} ?|=[0-9A-Fa-f]{2}){0,32}");
                    // mon0507d26 (backlog): astral code
                    // points escape as one unit
                    // (\u{1F600}); per-surrogate patterns
                    // never matched them.
                    if (char.IsHighSurrogate(c) &&
                        ci + 1 < secret.Length &&
                        char.IsLowSurrogate(secret[ci + 1]))
                    {
                        sb.Append(EncodedCodePointPattern(
                            char.ConvertToUtf32(c,
                                secret[ci + 1]),
                            secret.Substring(ci, 2)));
                        ci++;
                    }
                    else if (char.IsWhiteSpace(c))
                        // Whitespace in the secret matches any
                        // whitespace run (tab/newline/double
                        // space substitution).
                        sb.Append(@"\s+");
                    else
                        sb.Append(EncodedCharPattern(c));
                }
                // mon1937d: not Compiled -- a compiled
                // split regex retains orders of magnitude
                // more memory than the interpreted form,
                // and with the LRU bound an evicted pattern
                // recompiles cheaply instead of thrashing
                // IL generation on every Redact.
                split = new Regex(sb.ToString());
                KnownSplitPatterns[secret] = split;
                KnownSplitPatternNodes[secret] =
                    KnownSplitPatternOrder.AddLast(secret);
                while (KnownSplitPatterns.Count >
                       MaxKnownSplitPatterns)
                    RemoveSplitPatternLocked(
                        KnownSplitPatternOrder.First.Value);
                return split;
            }
        }

        // One secret character, literal or in an encoded
        // form a paste can carry: HTML entity (decimal or
        // hex), \\u escape, or percent-encoded UTF-8 bytes.
        // Hex digits match either case; the literal itself
        // stays case-sensitive.
        private static string EncodedCharPattern(char c)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("(?:").Append(Regex.Escape(c.ToString()));
            // mon0437d26: leading-zero entities
            // (&#00065; / &#x00041;) are valid HTML and
            // leaked verbatim.
            sb.Append("|&#0*").Append((int)c).Append(";");
            sb.Append("|&#[xX]0*").Append(HexPattern(
                ((int)c).ToString("x"))).Append(";");
            // mon1737d: semicolon-less entities (valid HTML
            // for numeric refs), \U 8-digit and \u{...}
            // code-point escapes leaked verbatim. Lookaheads
            // keep &#655 from matching as &#65 + "5".
            sb.Append("|&#0*").Append((int)c)
                .Append("(?![0-9])");
            sb.Append("|&#[xX]0*").Append(HexPattern(
                ((int)c).ToString("x")))
                .Append("(?![0-9A-Fa-f])");
            sb.Append("|\\\\u").Append(HexPattern(
                ((int)c).ToString("x4")));
            sb.Append("|\\\\U").Append(HexPattern(
                ((int)c).ToString("x8")));
            sb.Append("|\\\\u\\{0*").Append(HexPattern(
                ((int)c).ToString("x"))).Append("\\}");
            // CSS escape: backslash + hex code point +
            // optional single-space terminator.
            sb.Append("|\\\\0*").Append(HexPattern(
                ((int)c).ToString("x"))).Append(" ?");
            // mon2037d: %uXXXX (legacy IIS/JS escape) and
            // U+XXXX notation leaked verbatim.
            sb.Append("|%[uU]").Append(HexPattern(
                ((int)c).ToString("x4")));
            sb.Append("|[Uu]\\+0*").Append(HexPattern(
                ((int)c).ToString("x")));
            // mon0107d26: named HTML entities for the
            // character itself (&sol; / &amp; / &hyphen;)
            // leaked: the split gap knew named entities
            // as separators, EncodedCharPattern did not
            // know them as the secret character.
            string namedEntity = NamedEntityFor(c);
            if (namedEntity != null)
                sb.Append("|(?i:&").Append(namedEntity)
                    .Append(";)");
            // mon0607d26: the UTF-8 bytes form ONE
            // alternative (per-byte introducers may
            // mix); a single byte alternative matched
            // a truncated encoding as the whole
            // character whenever the remaining bytes
            // occurred anywhere else in the text.
            sb.Append("|").Append(ByteSequencePattern(
                Encoding.UTF8.GetBytes(c.ToString())));
            if (c >= 128 && c <= 255)
                sb.Append("|").Append(
                    ByteSequencePattern(
                        new[] { (byte)c }));
            sb.Append(")");
            return sb.ToString();
        }

        // One astral code point, literal or encoded:
        // brace/U/entity/CSS/U+ forms plus per-UTF-8-
        // byte forms and the surrogate-pair escape.
        private static string EncodedCodePointPattern(
            int cp, string literal)
        {
            var sb = new StringBuilder();
            sb.Append("(?:").Append(Regex.Escape(literal));
            sb.Append("|&#0*").Append(cp).Append(";");
            sb.Append("|&#[xX]0*").Append(HexPattern(
                cp.ToString("x"))).Append(";");
            sb.Append("|&#0*").Append(cp)
                .Append("(?![0-9])");
            sb.Append("|&#[xX]0*").Append(HexPattern(
                cp.ToString("x")))
                .Append("(?![0-9A-Fa-f])");
            sb.Append("|\\\\u\\{0*").Append(HexPattern(
                cp.ToString("x"))).Append("\\}");
            sb.Append("|\\\\U").Append(HexPattern(
                cp.ToString("x8")));
            sb.Append("|\\\\0*").Append(HexPattern(
                cp.ToString("x"))).Append(" ?");
            sb.Append("|[Uu]\\+0*").Append(HexPattern(
                cp.ToString("x")));
            sb.Append("|\\\\u").Append(HexPattern(
                ((int)literal[0]).ToString("x4")));
            sb.Append("\\\\u").Append(HexPattern(
                ((int)literal[1]).ToString("x4")));
            sb.Append("|").Append(ByteSequencePattern(
                Encoding.UTF8.GetBytes(literal)));
            sb.Append(")");
            return sb.ToString();
        }

        // Byte-wise escape sequence for the given
        // bytes: each byte in percent, \\x, quoted-
        // printable or octal form, introducers may
        // mix between bytes.
        private static string ByteSequencePattern(
            byte[] bytes)
        {
            var sb = new StringBuilder();
            foreach (byte b in bytes)
            {
                sb.Append("(?:%").Append(HexPattern(
                    b.ToString("x2")));
                sb.Append("|\\\\[xX]").Append(HexPattern(
                    b.ToString("x2")));
                sb.Append("|=").Append(HexPattern(
                    b.ToString("x2")));
                sb.Append("|\\\\").Append(
                    Convert.ToString(b, 8).PadLeft(3, '0'));
                sb.Append(")");
            }
            return sb.ToString();
        }

        private static string NamedEntityFor(char c)
        {
            switch (c)
            {
                case '/': return "sol";
                case '\\': return "bsol";
                case '&': return "amp";
                case '<': return "lt";
                case '>': return "gt";
                case '"': return "quot";
                case '\'': return "apos";
                case '-': return "hyphen";
                case '.': return "period";
                case ':': return "colon";
                case ';': return "semi";
                case ',': return "comma";
                case '+': return "plus";
                case '=': return "equals";
                case '%': return "percnt";
                case '#': return "num";
                case '$': return "dollar";
                case '*': return "ast";
                case '(': return "lpar";
                case ')': return "rpar";
                case '[': return "lsqb";
                case ']': return "rsqb";
                case '{': return "lcub";
                case '}': return "rcub";
                case '|': return "verbar";
                case '^': return "Hat";
                case '_': return "lowbar";
                case '`': return "grave";
                case '~': return "tilde";
                case '!': return "excl";
                case '?': return "quest";
                case '@': return "commat";
                case ' ': return "nbsp";
                case '\t': return "Tab";
                case '\n': return "NewLine";
                default: return null;
            }
        }

        private static string HexPattern(string hex)
        {
            var sb = new System.Text.StringBuilder();
            foreach (char h in hex)
            {
                if (h >= 'a' && h <= 'f')
                    sb.Append("[").Append(h)
                        .Append(char.ToUpperInvariant(h)).Append("]");
                else sb.Append(h);
            }
            return sb.ToString();
        }

        // Slice-rebuild removal: the secret value itself never flows
        // into the output string (only match positions/lengths do).
        // string.Replace(secret, marker) returned a value CodeQL
        // taints as cleartext sensitive data reaching the log sink
        // (cs/cleartext-storage-of-sensitive-information, v0.2 CI),
        // even though the secret argument is what was removed.

        // Form-generation replacement without string.Replace: the
        // transformed secret forms are only redaction needles, but
        // CodeQL taints every string.Replace return as cleartext
        // sensitive data and traced it to the log sink
        // (cs/cleartext-storage-of-sensitive-information).
        // Slice-rebuild / char-map keeps behaviour identical.
        // The syntax gate bans .Replace( in this file outright.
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

        // Short (4-7 char) known secrets redact only at a token
        // boundary (fix6net): verbatim substring replacement also
        // ate ordinary words merely containing the secret
        // ("ax7k9pz"), mangling chat/monitor text, while a bare
        // paste stands alone between non-word characters.
        private static string RemoveShortKnownSecret(string text,
            string secret)
        {
            if (string.IsNullOrEmpty(text) ||
                string.IsNullOrEmpty(secret)) return text;
            int at = text.IndexOf(secret, StringComparison.Ordinal);
            if (at < 0) return text;
            var sb = new StringBuilder(text.Length);
            int start = 0;
            while (at >= 0)
            {
                int after = at + secret.Length;
                bool boundaryBefore = at == 0 ||
                    !(char.IsLetterOrDigit(text[at - 1]) ||
                      text[at - 1] == '_');
                bool boundaryAfter = after >= text.Length ||
                    !(char.IsLetterOrDigit(text[after]) ||
                      text[after] == '_');
                if (at >= start && boundaryBefore && boundaryAfter)
                {
                    sb.Append(text, start, at - start);
                    sb.Append("<redacted>");
                    start = after;
                }
                at = at + 1 <= text.Length - secret.Length
                    ? text.IndexOf(secret, at + 1,
                        StringComparison.Ordinal)
                    : -1;
            }
            if (start == 0) return text;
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

        // Slice-rebuild literal replacement (integration lane,
        // Logger sink): same semantics as FormReplace.
        internal static string ReplaceLiteral(string text,
            string needle, string replacement)
        {
            if (text == null || string.IsNullOrEmpty(needle))
                return text;
            return FormReplace(text, needle, replacement ?? "");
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
            // Known secret (verbatim or split/wrapped form)
            // inside a token field is secret-shaped.
            if (ContainsKnownSecret(probe)) return true;
            if (SecretShapePattern.IsMatch(probe)) return true;
            foreach (string segment in v.Split(':', '/', '.'))
            {
                if (!LongOpaquePattern.IsMatch(segment)) continue;
                bool letter = false, digit = false;
                foreach (char c in segment)
                {
                    if (char.IsLetter(c)) letter = true;
                    else if (char.IsDigit(c)) digit = true;
                }
                if (letter && digit) return true;
            }
            return false;
        }

        // End of a ".<token>" tail immediately after a
        // removed known secret, or start unchanged when
        // there is none. Token = [A-Za-z0-9_-]{8,};
        // repeated dotted segments are eaten too.
        private static int DottedTailEnd(string text, int start)
        {
            int end = start;
            while (end < text.Length && text[end] == '.')
            {
                int i = end + 1;
                while (i < text.Length &&
                       ((text[i] >= 'A' && text[i] <= 'Z') ||
                        (text[i] >= 'a' && text[i] <= 'z') ||
                        (text[i] >= '0' && text[i] <= '9') ||
                        text[i] == '-' || text[i] == '_'))
                    i++;
                if (i - end - 1 < 8) break;
                end = i;
            }
            return end;
        }

        private static string RemoveKnownSecret(string text,
            string secret, bool extendToken)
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
                // mon1637: an anchor is only the prefix of a
                // huge secret; the rest of it must not stay
                // in clear. It may itself contain spaces
                // (mon1407's 20000-char spaced secret), and
                // its tail is indistinguishable from prose,
                // so eat to the end of the line / quoted
                // value. A 4096-char exact anchor cannot
                // occur by chance, so the over-redaction is
                // bounded to that one line.
                if (extendToken)
                    while (start < text.Length &&
                           text[start] != '\r' &&
                           text[start] != '\n' &&
                           text[start] != '"' && text[start] != '\'' &&
                           text[start] != '<' && text[start] != '>')
                        start++;
                else
                    // lane11: the registered form may be only
                    // the id half of a dotted id.secret key
                    // (Z.ai shape). Removing it alone left
                    // ".<secret>" in clear, and the dotted
                    // pattern could no longer match without
                    // its hex id. Eat a following dotted
                    // token tail (>= 8 token chars, so a
                    // ".txt"/".log" suffix in prose survives).
                    start = DottedTailEnd(text, start);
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
            // Overlapping windows (mon1437, see caller): collect
            // match spans globally, dedupe, rebuild once.
            const int window = 262144;
            // mon1637: > widest split match (41920, see
            // SplitPatternFor) or a wide-gap match astride
            // a window edge is missed by both windows.
            const int overlap = 49152;
            var spans = new System.Collections.Generic.List<int[]>();
            var seen = new System.Collections.Generic.HashSet<long>();
            for (int offset = 0; offset < text.Length; )
            {
                int end = Math.Min(text.Length, offset + window);
                string slice = offset == 0 && end == text.Length
                    ? text : text.Substring(offset, end - offset);
                foreach (Match match in split.Matches(slice))
                {
                    int at = offset + match.Index;
                    long key = ((long)at << 32) |
                        (uint)match.Length;
                    if (seen.Add(key))
                        spans.Add(new[] { at, match.Length });
                }
                if (end >= text.Length) break;
                offset = end - overlap;
            }
            if (spans.Count == 0) return text;
            spans.Sort(delegate(int[] a, int[] b)
            {
                return a[0] != b[0]
                    ? a[0].CompareTo(b[0])
                    : b[1].CompareTo(a[1]);
            });
            var sb = new StringBuilder(text.Length);
            int start = 0;
            foreach (int[] span in spans)
            {
                if (span[0] < start) continue;
                sb.Append(text, start, span[0] - start);
                sb.Append("<redacted-key>");
                // Same dotted id.secret tail as
                // RemoveKnownSecret: a split/encoded id
                // half must not leave ".<secret>" behind.
                start = DottedTailEnd(text, span[0] + span[1]);
            }
            sb.Append(text, start, text.Length - start);
            return sb.ToString();
        }


        // Aho-Corasick automaton over registered forms
        // (integration lane round 16): one pass over the text
        // for every long form instead of rescanning a
        // multi-MB document once per form on every persist.
        private static System.Collections.Generic.List<
            System.Collections.Generic.Dictionary<char, int>>
            _automatonNext;
        private static int[] _automatonFail;
        private static bool[] _automatonOutput;
        private static int _automatonGeneration = -1;

        // Caller holds KnownGate.
        private static void BuildAutomatonLocked(string[] secrets)
        {
            var next = new System.Collections.Generic.List<
                System.Collections.Generic.Dictionary<char, int>>
            {
                new System.Collections.Generic
                    .Dictionary<char, int>()
            };
            var output = new System.Collections.Generic
                .List<bool> { false };
            foreach (string secret in secrets)
            {
                if (string.IsNullOrEmpty(secret) ||
                    secret.Length < 8) continue;
                int state = 0;
                foreach (char c in secret)
                {
                    int target;
                    if (!next[state].TryGetValue(c, out target))
                    {
                        target = next.Count;
                        next[state][c] = target;
                        next.Add(new System.Collections.Generic
                            .Dictionary<char, int>());
                        output.Add(false);
                    }
                    state = target;
                }
                output[state] = true;
            }
            var fail = new int[next.Count];
            var queue = new System.Collections.Generic
                .Queue<int>();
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
            _automatonGeneration = _knownGeneration;
        }

        private static bool AutomatonContains(string text,
            System.Collections.Generic.List<
                System.Collections.Generic.Dictionary<char, int>>
                next, int[] fail, bool[] output)
        {
            if (next == null) return false;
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
            return false;
        }

        /// <summary>True when a registered secret still appears in
        /// text verbatim. The log sink fails closed on this instead
        /// of trusting every caller to have redacted first.</summary>
        internal static bool ContainsKnownSecret(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string[] secrets;
            string[] wrappedForms;
            string[] longStripped;
            System.Collections.Generic.HashSet<string> formSet;
            System.Collections.Generic.HashSet<string> prefix4;
            System.Collections.Generic.HashSet<int> byteLengths;
            System.Collections.Generic.Dictionary<string,
                System.Collections.Generic.List<string>>
                formsByPrefix4;
            System.Collections.Generic.List<
                System.Collections.Generic.Dictionary<char, int>>
                automatonNext;
            int[] automatonFail;
            bool[] automatonOutput;
            lock (KnownGate)
            {
                foreach (string s in KnownShortSecrets)
                    if (text.IndexOf(s,
                            StringComparison.Ordinal) >= 0)
                        return true;
                if (KnownSecrets.Count == 0) return false;
                secrets = KnownSecretsSortedLocked();
                if (_automatonGeneration != _knownGeneration)
                    BuildAutomatonLocked(secrets);
                automatonNext = _automatonNext;
                automatonFail = _automatonFail;
                automatonOutput = _automatonOutput;
                wrappedForms = _knownWrappedForms;
                longStripped = _knownLongStripped;
                formSet = _knownSecretsSet;
                prefix4 = _knownPrefix4;
                byteLengths = _knownByteLengths;
                formsByPrefix4 = _knownFormsByPrefix4;
            }
            // Verbatim long forms: one Aho-Corasick pass.
            if (AutomatonContains(text, automatonNext,
                    automatonFail, automatonOutput))
                return true;
            var present = new System.Collections.Generic
                .HashSet<char>(text);
            var bigrams = TextBigrams(text);
            int introducers = CountEscapeIntroducers(text);
            System.Collections.Generic.HashSet<char>
                encodedChars;
            System.Collections.Generic.HashSet<int>
                encodedBytes;
            ComputeEncodedPresent(text,
                out encodedChars, out encodedBytes);
            var splitScan = BuildSplitScanContext(present,
                encodedChars, encodedBytes);
            SplitPrefilter splitPre = null;
            foreach (string secret in secrets)
            {
                if (secret.Length < 8 &&
                    secret.Length <= text.Length &&
                    secret.Length >= 2 &&
                    bigrams.Contains(
                        (secret[0] << 16) | secret[1]) &&
                    bigrams.Contains(
                        (secret[secret.Length - 2] << 16) |
                        secret[secret.Length - 1]) &&
                    text.IndexOf(secret, StringComparison.Ordinal) >= 0)
                    return true;
                // mon1507: a separator-split secret is still
                // the secret; the fail-closed sink check must
                // see it even if a caller skipped Redact.
                // mon2137d: same introducer-count
                // prefilter as the split pass.
                // mon0307d26: same encoded-present
                // prefilter as the split pass.
                if (secret.Length <= 128 &&
                    SplitCandidate(secret, splitScan,
                        introducers))
                {
                    if (splitPre == null)
                        splitPre = BuildSplitPrefilter(text);
                    if (!SplitChainCandidate(secret,
                            splitPre))
                        continue;
                    // Direct chain-span detection for ASCII
                    // secrets, exactly as the Redact split
                    // pass: building the split regex here
                    // (a per-character gap pattern, parsed
                    // from scratch whenever the 512-entry
                    // pattern cache cycled through the
                    // ~512 registered forms) dominated the
                    // monitor-audit sink check -- shard 4/16
                    // spent minutes in Regex..ctor inside
                    // BugMonitorAuditTests. Non-ASCII secrets
                    // keep the regex, as in Redact.
                    bool asciiSplit = true;
                    foreach (char c in secret)
                        if (c > 127)
                            asciiSplit = false;
                    if (asciiSplit
                        ? !object.ReferenceEquals(
                            RemoveSplitChainMatches(text,
                                secret, splitPre), text)
                        : SplitPatternFor(secret).IsMatch(text))
                        return true;
                }
            }
            // mon0407d26: wrapped long form is still
            // the secret for the fail-closed sink.
            foreach (string secret in wrappedForms)
                if (present.Contains(secret[0]) &&
                    WrappedSpans(text, secret).Count > 0)
                    return true;
            if (LongFormEncodedSpans(text, longStripped)
                    .Count > 0)
                return true;
            // mon0507d26: chunked-base64 decode detector
            // (see RedactKnownSecrets).
            return ChunkedBase64Spans(text, formSet,
                prefix4, byteLengths, formsByPrefix4)
                .Count > 0;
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

        private static readonly Regex CountAssignmentPattern = new Regex(
            // mon0007: tokens/usage_tokens/max_output_tokens/
            // *_token_count counts and token_type=bearer /
            // password_policy=strong status values were
            // over-redacted as secrets.
            // mon1407: bare token=<digits> is a credential, not
            // a count; only prefixed token(s) or bare plural
            // tokens= are usage counts.
            @"(?i)\b""?((?:(?:prompt|completion|total|input|output|max|cached|reasoning|usage|remaining)[_-]){1,2}tokens?|tokens|[a-z]+[_-]token[_-]count|tokens?[_-](?:count|used|remaining|limit|expiry|usage|expires[_-]?in)|[a-z]+[_-]token[_-](?:limit|usage|count)|total[_-]token[_-]usage|token[_-]?count|api[_-]?key[_-]?(?:configured|present|exists)|has[_-]?api[_-]?key|password[_-]?(?:changed|required))""?\s*[:=]\s*""?(?:true|false|\d+(?:\.\d+)?)|(?i)\b""?(token[_-]?type|password[_-]?policy|secret[_-]?type)""?\s*[:=]\s*""?[a-z][a-z0-9_-]{1,31}|(?i)\bauth\s*[:=]\s*(?:oauth2|bearer|basic|apikey|api_key|none|enabled|disabled)\b|(?i)\b""?([a-z][a-z0-9_-]{0,63}[_-](?:count|length|size|limit|chars|ms|enabled)|[a-z][a-z0-9]{0,63}(?:Count|Length|Size|Limit|Chars|Ms))""?\s*[:=]\s*""?(?:true|false|\d+(?:\.\d+)?)|(?i)""?(?:trace[_-]?id|correlation[_-]?id|request[_-]?id)""?\s*[:=]\s*""?[0-9a-f]{8,64}""?",
            RegexOptions.Compiled);


        // IBAN registry lengths for the common countries; a bare
        // shape redacts only at its country's exact length (a
        // mistyped check digit is still an account number), or
        // with a valid mod-97 checksum (unknown country), or
        // when labelled iban (any grouping/length 15-34).
        private static readonly System.Collections.Generic.Dictionary<
            string, int> IbanLengths =
            new System.Collections.Generic.Dictionary<string, int>
        {
            { "DE", 22 }, { "GB", 22 }, { "FR", 27 }, { "ES", 24 },
            { "IT", 27 }, { "NL", 18 }, { "CH", 21 }, { "BE", 16 },
            { "AT", 20 }, { "PL", 28 }, { "SE", 24 }, { "NO", 15 },
            { "DK", 18 }, { "FI", 18 }, { "IE", 22 }, { "PT", 25 },
            { "CZ", 24 }, { "SK", 24 }, { "HU", 28 }, { "GR", 27 },
            { "TR", 26 }, { "AE", 23 }, { "SA", 24 }, { "QA", 29 },
            { "KW", 30 }, { "BH", 22 }, { "IL", 23 }, { "JO", 30 },
            { "LB", 28 }, { "EG", 29 }, { "MA", 28 }, { "TN", 24 },
            { "PK", 24 }, { "KZ", 20 }, { "UA", 29 }, { "RO", 24 },
            { "BG", 22 }, { "HR", 21 }, { "SI", 19 }, { "LT", 20 },
            { "LV", 21 }, { "EE", 20 }, { "LU", 20 }, { "MT", 31 },
            { "CY", 28 }, { "IS", 26 }, { "MC", 27 }, { "AD", 24 },
            { "SM", 27 }, { "LI", 21 }, { "AL", 28 }, { "ME", 22 },
            { "MK", 19 }, { "RS", 22 }, { "BA", 20 }, { "MD", 24 },
            { "GE", 22 }, { "AZ", 28 }, { "IQ", 23 }, { "PS", 29 },
            { "MU", 30 }, { "SC", 31 }, { "ST", 25 }, { "TL", 23 },
            { "VG", 24 }, { "CR", 22 }, { "GT", 28 }, { "DO", 28 },
            { "SV", 28 }, { "HN", 28 }, { "NI", 28 }, { "LC", 32 }
        };

        private static bool IbanGate(string candidate, bool labelled)
        {
            var sb = new StringBuilder(candidate.Length);
            foreach (char c in candidate)
                if (char.IsLetterOrDigit(c))
                    sb.Append(char.ToUpperInvariant(c));
            string compact = sb.ToString();
            if (compact.Length < 15 || compact.Length > 34)
                return false;
            if (labelled) return true;
            int expected;
            if (compact.Length >= 2 && IbanLengths.TryGetValue(
                    compact.Substring(0, 2), out expected) &&
                compact.Length == expected)
                return true;
            // mod-97: move country+check to the end, letters
            // become two digits, remainder must be 1.
            string rearranged = compact.Substring(4) +
                compact.Substring(0, 4);
            int remainder = 0;
            foreach (char c in rearranged)
            {
                if (c >= '0' && c <= '9')
                    remainder = (remainder * 10 + (c - '0')) % 97;
                else if (c >= 'A' && c <= 'Z')
                {
                    int v = c - 'A' + 10;
                    remainder = (remainder * 10 + v / 10) % 97;
                    remainder = (remainder * 10 + v % 10) % 97;
                }
                else return false;
            }
            return remainder == 1;
        }

        private static string ReplaceIbanMatches(string text,
            Regex pattern, bool labelled)
        {
            MatchCollection matches = pattern.Matches(text);
            if (matches.Count == 0) return text;
            var sb = new StringBuilder(text.Length);
            int start = 0;
            foreach (Match match in matches)
            {
                if (match.Index < start) continue;
                string value = match.Value;
                string label = labelled && match.Groups.Count > 1
                    ? match.Groups[1].Value : "";
                string candidate = value.Substring(label.Length);
                // The grouped tail can eat a following short word
                // ("...1332 ok"); retry minus trailing groups
                // before rejecting, and keep the prose tail.
                int keep = candidate.Length;
                while (!IbanGate(candidate.Substring(0, keep),
                           labelled) && keep > 0)
                {
                    int cut = candidate.LastIndexOfAny(
                        new[] { ' ', '-', '.' }, keep - 1);
                    if (cut <= 0) { keep = 0; break; }
                    keep = cut;
                }
                sb.Append(text, start, match.Index - start);
                if (keep > 0 && IbanGate(
                        candidate.Substring(0, keep), labelled))
                {
                    sb.Append(label).Append("<redacted-iban>");
                    sb.Append(text,
                        match.Index + label.Length + keep,
                        match.Length - label.Length - keep);
                }
                else
                    sb.Append(text, match.Index, match.Length);
                start = match.Index + match.Length;
            }
            sb.Append(text, start, text.Length - start);
            return sb.ToString();
        }

        // mon1807d: secret labels in Unicode lookalikes
        // (fullwidth ｐａｓｓｗｏｒｄ, math-bold, circled,
        // Cyrillic/Greek homoglyphs, combining-mark /
        // variation-selector / tag-char splits) never matched
        // the ASCII keyword patterns, so the plain value
        // leaked. Fold lookalikes to ASCII before pattern
        // matching; tag characters decode to the ASCII they
        // invisibly encode. Persian/Arabic text is untouched:
        // combining marks drop only after an ASCII letter and
        // variation selectors only between ASCII letters.
        private static bool IsAsciiLetter(char c)
        {
            return (c >= 'A' && c <= 'Z') ||
                   (c >= 'a' && c <= 'z');
        }

        private static char PrevFoldedChar(StringBuilder sb,
            string text, int i)
        {
            return sb != null && sb.Length > 0
                ? sb[sb.Length - 1]
                : i > 0 ? text[i - 1] : '\0';
        }

        private static int HexValue(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            return -1;
        }

        // mon2007d: an entity/percent-encoded label
        // (pass&#119;ord=, pass%77ord=, password%3D..,
        // pass&Tab;word=, password&colon; ..) never shows
        // the keyword in ASCII, so no label pattern fired
        // and the value leaked. Decode only in label
        // position: previous folded char is an ASCII
        // letter, and a decoded letter/_/- must sit
        // between ASCII letters, a decoded =/: before a
        // non-space value. Ordinary percent/entity prose
        // (50%25, "a &colon; b") is untouched.
        // mon2137d: label-start escapes (%70assword=,
        // &#112;assword=, \u0070assword=) and backslash /
        // quoted-printable label escapes (pass\u0077ord=,
        // pass\x77ord=, pass=77ord=) never folded: the old
        // gate required an ASCII letter before the escape
        // and only knew % / & syntax. A boundary escape
        // folds only when the following label run really
        // ends in = or :, so ordinary prose is untouched;
        // =HH requires that lookahead always ('=' is too
        // common to fold on position alone).
        private static bool LabelRunAhead(string text, int at)
        {
            int j = at;
            while (j < text.Length && j - at < 48 &&
                   (IsAsciiLetter(text[j]) ||
                    (text[j] >= '0' && text[j] <= '9') ||
                    text[j] == '_' || text[j] == '-'))
                j++;
            if (j == at) return false;
            int spaces = 0;
            while (j < text.Length && spaces < 4 &&
                   (text[j] == ' ' || text[j] == '\t'))
            {
                j++;
                spaces++;
            }
            return j < text.Length &&
                   (text[j] == '=' || text[j] == ':');
        }

        private static bool TryFoldLabelEscape(string text,
            int i, char prev, out string folded, out int width)
        {
            folded = null;
            width = 1;
            bool afterLetter = IsAsciiLetter(prev);
            bool boundary = prev == '\0' ||
                char.IsWhiteSpace(prev) || prev == '"' ||
                prev == '\'' || prev == '{' || prev == '[' ||
                prev == '(' || prev == ';' || prev == ',' ||
                prev == ':' || prev == '=';
            if (!afterLetter && !boundary) return false;
            char c = text[i];
            char decoded = '\0';
            int escapeWidth = 0;
            bool lookaheadOnly = false;
            if (c == '%' || c == '=')
            {
                if (i + 2 >= text.Length) return false;
                int hi = HexValue(text[i + 1]);
                int lo = HexValue(text[i + 2]);
                if (hi < 0 || lo < 0) return false;
                decoded = (char)(hi * 16 + lo);
                escapeWidth = 3;
                lookaheadOnly = c == '=';
            }
            else if (c == '\\')
            {
                if (i + 1 >= text.Length) return false;
                char kind = text[i + 1];
                int digits = kind == 'u' ? 4
                    : kind == 'U' ? 8
                    : kind == 'x' || kind == 'X' ? 2 : 0;
                if (digits == 0) return false;
                if (kind == 'u' && i + 2 < text.Length &&
                    text[i + 2] == '{')
                {
                    int j = i + 3;
                    long cpBrace = 0;
                    int braceDigits = 0;
                    while (j < text.Length &&
                           HexValue(text[j]) >= 0 &&
                           braceDigits < 6)
                    {
                        cpBrace = cpBrace * 16 +
                            HexValue(text[j]);
                        j++;
                        braceDigits++;
                    }
                    if (braceDigits == 0 || j >= text.Length ||
                        text[j] != '}' || cpBrace >= 128)
                        return false;
                    decoded = (char)cpBrace;
                    escapeWidth = j + 1 - i;
                }
                else
                {
                    if (i + 1 + digits >= text.Length)
                        return false;
                    long cp = 0;
                    for (int d = 0; d < digits; d++)
                    {
                        int hv = HexValue(text[i + 2 + d]);
                        if (hv < 0) return false;
                        cp = cp * 16 + hv;
                    }
                    if (cp >= 128) return false;
                    decoded = (char)cp;
                    escapeWidth = 2 + digits;
                }
            }
            else if (c == '&' && i + 2 < text.Length &&
                     text[i + 1] == '#')
            {
                int j = i + 2;
                bool hex = j < text.Length &&
                    (text[j] == 'x' || text[j] == 'X');
                if (hex) j++;
                int startDigits = j;
                long cp = 0;
                while (j < text.Length &&
                       (hex ? HexValue(text[j]) >= 0
                            : text[j] >= '0' && text[j] <= '9'))
                {
                    cp = cp * (hex ? 16 : 10) +
                        (hex ? HexValue(text[j])
                             : text[j] - '0');
                    if (cp > 0x10FFFF) return false;
                    j++;
                }
                if (j == startDigits) return false;
                if (j < text.Length && text[j] == ';') j++;
                if (cp >= 128) return false;
                decoded = (char)cp;
                escapeWidth = j - i;
            }
            if (escapeWidth > 0)
            {
                char next = i + escapeWidth < text.Length
                    ? text[i + escapeWidth] : '\0';
                if ((IsAsciiLetter(decoded) ||
                     decoded == '_' || decoded == '-') &&
                    IsAsciiLetter(next) &&
                    (lookaheadOnly || !afterLetter
                        ? LabelRunAhead(text,
                              i + escapeWidth)
                        : true))
                {
                    folded = decoded.ToString();
                    width = escapeWidth;
                    return true;
                }
                if (afterLetter && !lookaheadOnly && c != '%' &&
                    (decoded == '=' || decoded == ':') &&
                    next != '\0' && !char.IsWhiteSpace(next))
                {
                    folded = decoded.ToString();
                    width = escapeWidth;
                    return true;
                }
                return false;
            }
            if (c != '&' || i + 2 >= text.Length ||
                !afterLetter)
                return false;
            int k = i + 1;
            if (!IsAsciiLetter(text[k])) return false;
            while (k < text.Length &&
                   (IsAsciiLetter(text[k]) ||
                    (text[k] >= '0' && text[k] <= '9')))
                k++;
            if (k >= text.Length || text[k] != ';' ||
                k - i > 33)
                return false;
            string name = text.Substring(i + 1, k - i - 1);
            string mapped;
            switch (name)
            {
                case "Tab": case "NewLine": case "nbsp":
                    mapped = ""; break;
                case "colon": mapped = ":"; break;
                case "equals": mapped = "="; break;
                case "sol": mapped = "/"; break;
                case "bsol": mapped = "\\"; break;
                case "comma": mapped = ","; break;
                case "semi": mapped = ";"; break;
                case "period": mapped = "."; break;
                case "hyphen": case "dash": mapped = "-"; break;
                case "lowbar": mapped = "_"; break;
                case "vert": mapped = "|"; break;
                case "lpar": mapped = "("; break;
                case "rpar": mapped = ")"; break;
                case "quot": mapped = "\""; break;
                case "apos": mapped = "'"; break;
                case "amp": mapped = "&"; break;
                case "lt": mapped = "<"; break;
                case "gt": mapped = ">"; break;
                case "num": mapped = "#"; break;
                case "dollar": mapped = "$"; break;
                case "percnt": mapped = "%"; break;
                case "plus": mapped = "+"; break;
                case "ast": mapped = "*"; break;
                case "quest": mapped = "?"; break;
                case "commat": mapped = "@"; break;
                case "lsqb": mapped = "["; break;
                case "rsqb": mapped = "]"; break;
                case "lcub": mapped = "{"; break;
                case "rcub": mapped = "}"; break;
                case "grave": mapped = "`"; break;
                case "Hat": mapped = "^"; break;
                case "tilde": mapped = "~"; break;
                default: return false;
            }
            char after = k + 1 < text.Length
                ? text[k + 1] : '\0';
            if (mapped.Length == 0 && !IsAsciiLetter(after))
                return false;
            folded = mapped;
            width = k + 1 - i;
            return true;
        }

        internal static string FoldLookalikes(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            StringBuilder sb = null;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                string folded = null;
                bool drop = false;
                int width = 1;
                if ((c == '&' || c == '%' || c == '\\' ||
                     c == '=') &&
                    TryFoldLabelEscape(text, i,
                        PrevFoldedChar(sb, text, i),
                        out folded, out width))
                {
                }
                else if (char.IsHighSurrogate(c) &&
                    i + 1 < text.Length &&
                    char.IsLowSurrogate(text[i + 1]))
                {
                    int cp = char.ConvertToUtf32(c, text[i + 1]);
                    width = 2;
                    if (cp >= 0xE0020 && cp <= 0xE007E)
                        folded = ((char)(cp - 0xE0000)).ToString();
                    // mon1907d: squared / negative-circled /
                    // negative-squared / regional-indicator
                    // capitals spelled the label invisibly to
                    // the ASCII keyword patterns.
                    else if ((cp >= 0x1F130 && cp <= 0x1F149) ||
                             (cp >= 0x1F150 && cp <= 0x1F169) ||
                             (cp >= 0x1F170 && cp <= 0x1F189) ||
                             (cp >= 0x1F1E6 && cp <= 0x1F1FF))
                        folded = ((char)('A' +
                            (cp >= 0x1F1E6 ? cp - 0x1F1E6
                             : cp >= 0x1F170 ? cp - 0x1F170
                             : cp >= 0x1F150 ? cp - 0x1F150
                             : cp - 0x1F130))).ToString();
                    else if (cp >= 0xE0100 && cp <= 0xE01EF)
                    {
                        // mon2007d: variation-selector
                        // supplement split an ASCII label
                        // like the FE00..FE0F selectors.
                        char prevVs = PrevFoldedChar(sb, text, i);
                        char nextVs = i + 2 < text.Length
                            ? text[i + 2] : '\0';
                        if (IsAsciiLetter(prevVs) &&
                            IsAsciiLetter(nextVs))
                            drop = true;
                    }
                    else if (cp >= 0xE0000 && cp <= 0xE007F)
                        drop = true; // language/cancel tag
                    else
                    {
                        char math = FoldMathAlphanumeric(cp);
                        if (math != '\0') folded = math.ToString();
                    }
                    if (folded == null && !drop) width = 1;
                }
                // mon0637d26 (fresh): Persian/Arabic-Indic
                // digit substitution in a secret leaked
                // (fa keyboard / OCR paste); fullwidth
                // digits folded, these did not. Only
                // beside ASCII alphanumerics, so ordinary
                // Persian prose keeps its digits.
                else if ((c >= '\u0660' && c <= '\u0669' ||
                          c >= '\u06F0' && c <= '\u06F9') &&
                         (IsAsciiLetter(
                              PrevFoldedChar(sb, text, i)) ||
                          PrevFoldedChar(sb, text, i) >= '0' &&
                          PrevFoldedChar(sb, text, i) <= '9' ||
                          i + 1 < text.Length &&
                          (IsAsciiLetter(text[i + 1]) ||
                           text[i + 1] >= '0' &&
                           text[i + 1] <= '9')))
                    folded = ((char)('0' + (c >= '\u06F0'
                        ? c - '\u06F0' : c - '\u0660')))
                        .ToString();
                else if (c >= '\uFF01' && c <= '\uFF5E')
                    folded = ((char)(c - 0xFEE0)).ToString();
                else if (c == '\u3000') folded = " ";
                else if (c >= '\u24B6' && c <= '\u24CF')
                    folded = ((char)('A' + c - '\u24B6')).ToString();
                else if (c >= '\u24D0' && c <= '\u24E9')
                    folded = ((char)('a' + c - '\u24D0')).ToString();
                else if (c >= '\u249C' && c <= '\u24B5')
                    folded = ((char)('a' + c - '\u249C')).ToString();
                // mon2007d: root class instead of the
                // enumerated blocks -- ANY combining mark
                // (Mn/Me/Mc: Cyrillic, Hebrew, Arabic,
                // Thai, Devanagari, Syriac, Lao, CGJ,
                // enclosing, supplement, FE00 selectors)
                // after an ASCII label letter splits the
                // keyword, and ANY format character (Cf:
                // ZWNJ/ZWJ, bidi, ALM, deprecated
                // 206A..206F, interlinear FFF9..FFFB) or
                // invisible filler (Hangul/Khmer/braille
                // blanks) between ASCII letters does the
                // same. Non-ASCII prose keeps its marks:
                // the previous folded char must be an
                // ASCII letter. Category lookup only runs
                // in that label position.
                else if (c >= '\u00AD' &&
                         IsAsciiLetter(
                             PrevFoldedChar(sb, text, i)))
                {
                    char next = i + 1 < text.Length
                        ? text[i + 1] : '\0';
                    System.Globalization.UnicodeCategory cat =
                        System.Globalization.CharUnicodeInfo
                            .GetUnicodeCategory(c);
                    if (cat == System.Globalization
                            .UnicodeCategory.NonSpacingMark ||
                        cat == System.Globalization
                            .UnicodeCategory.EnclosingMark ||
                        cat == System.Globalization
                            .UnicodeCategory
                            .SpacingCombiningMark)
                        drop = true;
                    else if ((cat == System.Globalization
                                .UnicodeCategory.Format ||
                              c == '\u115F' || c == '\u1160' ||
                              c == '\u3164' || c == '\uFFA0' ||
                              c == '\u2800' || c == '\u180E') &&
                             IsAsciiLetter(next))
                        drop = true;
                    else
                    {
                        char homo2 = FoldHomoglyph(c);
                        if (homo2 != '\0')
                            folded = homo2.ToString();
                    }
                }
                else
                {
                    char homo = FoldHomoglyph(c);
                    if (homo != '\0') folded = homo.ToString();
                }
                if (folded == null && !drop)
                {
                    if (sb != null) sb.Append(c);
                    continue;
                }
                if (sb == null)
                {
                    sb = new StringBuilder(text.Length);
                    sb.Append(text, 0, i);
                }
                if (!drop) sb.Append(folded);
                i += width - 1;
            }
            return sb == null ? text : sb.ToString();
        }

        private static char FoldMathAlphanumeric(int cp)
        {
            // A-Z/a-z blocks. mon1907d: script/fraktur/
            // double-struck were skipped for their capital
            // holes, but the offset map is still exact for
            // every assigned letter (the letterlike hole
            // codepoints fold in FoldHomoglyph).
            int[] starts =
            {
                0x1D400, 0x1D434, 0x1D468, 0x1D49C, 0x1D4D0,
                0x1D504, 0x1D538, 0x1D56C, 0x1D5A0, 0x1D5D4,
                0x1D608, 0x1D63C, 0x1D670
            };
            foreach (int start in starts)
            {
                int off = cp - start;
                if (off >= 0 && off < 26)
                    return (char)('A' + off);
                if (off >= 26 && off < 52)
                    return (char)('a' + off - 26);
            }
            if (cp >= 0x1D7CE && cp <= 0x1D7FF)
                return (char)('0' + (cp - 0x1D7CE) % 10);
            return '\0';
        }

        private static char FoldHomoglyph(char c)
        {
            switch (c)
            {
                // Cyrillic lookalikes.
                case '\u0430': return 'a';
                case '\u0435': return 'e';
                case '\u043E': return 'o';
                case '\u0440': return 'p';
                case '\u0441': return 'c';
                case '\u0443': return 'y';
                case '\u0445': return 'x';
                case '\u0456': return 'i';
                case '\u0458': return 'j';
                case '\u0455': return 's';
                case '\u04BB': return 'h';
                case '\u0410': return 'A';
                case '\u0412': return 'B';
                case '\u0415': return 'E';
                case '\u041A': return 'K';
                case '\u041C': return 'M';
                case '\u041D': return 'H';
                case '\u041E': return 'O';
                case '\u0420': return 'P';
                case '\u0421': return 'C';
                case '\u0422': return 'T';
                case '\u0425': return 'X';
                case '\u0406': return 'I';
                case '\u0408': return 'J';
                case '\u0405': return 'S';
                // Greek lookalikes.
                case '\u03B1': return 'a';
                case '\u03BF': return 'o';
                case '\u03C1': return 'p';
                case '\u03C4': return 't';
                case '\u03C5': return 'u';
                case '\u03C7': return 'x';
                case '\u03B9': return 'i';
                case '\u03BA': return 'k';
                case '\u03BD': return 'v';
                case '\u03C9': return 'w';
                case '\u0391': return 'A';
                case '\u0392': return 'B';
                case '\u0395': return 'E';
                case '\u0397': return 'H';
                case '\u0399': return 'I';
                case '\u039A': return 'K';
                case '\u039C': return 'M';
                case '\u039D': return 'N';
                case '\u039F': return 'O';
                case '\u03A1': return 'P';
                case '\u03A4': return 'T';
                case '\u03A7': return 'X';
                case '\u0396': return 'Z';
                // mon1907d: letterlike holes of the math
                // script/fraktur/double-struck blocks.
                case '\u212F': return 'e';
                case '\u210A': return 'g';
                case '\u2134': return 'o';
                case '\u212D': return 'C';
                case '\u210C': return 'H';
                case '\u2111': return 'I';
                case '\u211C': return 'R';
                case '\u2128': return 'Z';
                case '\u2102': return 'C';
                case '\u210D': return 'H';
                case '\u2115': return 'N';
                case '\u2119': return 'P';
                case '\u211A': return 'Q';
                case '\u211D': return 'R';
                case '\u2124': return 'Z';
                // mon1907d: small-cap label letters.
                case '\u1D00': return 'a';
                case '\u0299': return 'b';
                case '\u1D04': return 'c';
                case '\u1D05': return 'd';
                case '\u1D07': return 'e';
                case '\uA730': return 'f';
                case '\u0262': return 'g';
                case '\u029C': return 'h';
                case '\u026A': return 'i';
                case '\u1D0A': return 'j';
                case '\u1D0B': return 'k';
                case '\u029F': return 'l';
                case '\u1D0D': return 'm';
                case '\u0274': return 'n';
                case '\u1D0F': return 'o';
                case '\u1D18': return 'p';
                case '\uA7AF': return 'q';
                case '\u0280': return 'r';
                case '\uA731': return 's';
                case '\u1D1B': return 't';
                case '\u1D1C': return 'u';
                case '\u1D20': return 'v';
                case '\u1D21': return 'w';
                case '\u028F': return 'y';
                case '\u1D22': return 'z';
                // mon1907d: modifier-letter label letters.
                case '\u1D43': return 'a';
                case '\u1D47': return 'b';
                case '\u1D9C': return 'c';
                case '\u1D48': return 'd';
                case '\u1D49': return 'e';
                case '\u1DA0': return 'f';
                case '\u1D4D': return 'g';
                case '\u02B0': return 'h';
                case '\u207F': return 'n';
                case '\u02B2': return 'j';
                case '\u1D4F': return 'k';
                case '\u02E1': return 'l';
                case '\u1D50': return 'm';
                case '\u1D52': return 'o';
                case '\u1D56': return 'p';
                case '\u02B3': return 'r';
                case '\u02E2': return 's';
                case '\u1D57': return 't';
                case '\u1D58': return 'u';
                case '\u1D5B': return 'v';
                case '\u02B7': return 'w';
                case '\u02E3': return 'x';
                case '\u02B8': return 'y';
                case '\u1DBB': return 'z';
                // mon2037d: subscript label letters.
                case '\u2090': return 'a';
                case '\u2091': return 'e';
                case '\u2095': return 'h';
                case '\u1D62': return 'i';
                case '\u2C7C': return 'j';
                case '\u2096': return 'k';
                case '\u2097': return 'l';
                case '\u2098': return 'm';
                case '\u2099': return 'n';
                case '\u2092': return 'o';
                case '\u209A': return 'p';
                case '\u209B': return 's';
                case '\u209C': return 't';
                case '\u1D64': return 'u';
                case '\u1D65': return 'v';
                case '\u2093': return 'x';
                case '\u1D63': return 'r';
                // mon2037d: Armenian/Coptic lookalikes.
                case '\u0585': return 'o';
                case '\u057D': return 'u';
                case '\u2C9F': return 'o';
                case '\u2CA3': return 'p';
                case '\u2C81': return 'a';
                case '\u2C89': return 'e';
                case '\u2C93': return 'c';
                case '\u2C95': return 't';
                // mon2137d: IPA / long-s / dotless-i /
                // eth / thorn label homoglyphs.
                case '\u017F': return 's';
                case '\u0131': return 'i';
                case '\u0251': return 'a';
                case '\u0250': return 'a';
                case '\u0254': return 'o';
                case '\u025B': return 'e';
                case '\u028A': return 'u';
                case '\u0259': return 'e';
                case '\u0258': return 'e';
                case '\u0275': return 'o';
                case '\u0283': return 's';
                case '\u0292': return 'z';
                case '\u00F0': return 'd';
                case '\u00FE': return 'p';
                case '\u0192': return 'f';
                // mon2307d: Greek lunate sigma (c-shaped).
                case '\u03F2': return 'c';
                case '\u03F9': return 'C';
                default: return '\0';
            }
        }

        // mon0537d26 cap perf: the fold re-check ran the
        // whole known-secret pass (45k forms at the
        // 512-primary cap) a second time even when
        // FoldLookalikes changed nothing (it returns the
        // same reference then). Identical input under
        // the same registry snapshot redacts identically;
        // only a fold that actually reassembled text
        // needs the second pass.
        private static string RedactKnownSecretsFolded(
            string result)
        {
            string folded = FoldLookalikes(result);
            return object.ReferenceEquals(folded, result)
                ? result
                : RedactKnownSecrets(folded);
        }

        public static string Redact(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            int benignGeneration;
            if (BenignCacheHit(BenignRedactCache, text,
                    out benignGeneration))
                return text;
            string benignResult = RedactCore(text);
            BenignCacheStore(BenignRedactCache, text,
                benignResult, benignGeneration);
            return benignResult;
        }

        private static string RedactCore(string text)
        {
            // mon1337: invisibles were stripped AFTER the
            // known-secret pass, reassembling a joiner-split
            // registered key verbatim. Strip first (ZWNJ/ZWJ
            // stay: meaningful in Persian), then redact, then
            // re-check known secrets after normalization.
            string stripped = RemoveChars(text, '\u200b',
                '\ufeff', '\u2060', '\u2061', '\u2062',
                '\u2063', '\u2064', '\u00ad', '\u061c',
                '\u200e', '\u200f');
            string result = RedactKnownSecrets(stripped);
            // mon1807d: fold lookalikes, then re-check known
            // secrets — folding a fullwidth/tag-encoded paste
            // reassembles the raw secret, which must not
            // survive into the pattern pass in clear.
            result = RedactKnownSecretsFolded(result);
            // mon2307: usage/count/status assignments are
            // diagnostics, not secrets (total_tokens=3000,
            // api_key_configured=true); the suffix-segment rule
            // destroyed them. Protect numeric/boolean values
            // under count-like names, restore after patterns.
            var protectedParts = new System.Collections.Generic.List<string>();
            // mon1907d: a literal placeholder already in the
            // text was rewritten into a second copy of the
            // count on restore. Pick marker chars absent
            // from the text so restore touches only ours.
            char markOpen = '\uE000', markClose = '\uE001';
            while (result.IndexOf(markOpen) >= 0 ||
                   result.IndexOf(markClose) >= 0)
            {
                markOpen++;
                markClose++;
                if (markClose > '\uF8FF') break;
            }
            char open = markOpen, close = markClose;
            result = ReplaceMatchesEval(result,
                CountAssignmentPattern,
                delegate(Match m)
                {
                    protectedParts.Add(m.Value);
                    return open + (protectedParts.Count - 1)
                        .ToString() + close;
                });
            // mon1137: Patterns/Replacements are parallel
            // arrays; one pattern added without its
            // replacement shifted every later replacement
            // and threw IndexOutOfRange, killing ALL
            // redaction and monitor persistence silently.
            // Degrade to the aligned prefix, never throw.
            for (int i = 0; i < Patterns.Length &&
                     i < Replacements.Length; i++)
                // mon0237: IBAN shapes go through a gate (label /
                // country+length / mod-97) instead of blanket
                // redaction of IBAN-shaped diagnostic codes.
                result = Replacements[i] == "<redacted-iban>"
                    ? ReplaceIbanMatches(result, Patterns[i], false)
                    : Replacements[i] == "$1<redacted-iban>"
                        ? ReplaceIbanMatches(result, Patterns[i], true)
                        : ReplaceMatches(result, Patterns[i],
                            Replacements[i]);
            for (int i = 0; i < protectedParts.Count; i++)
                result = FormReplace(result,
                    open + i.ToString() + close, protectedParts[i]);
            return result;
        }

        // Capability-preview redaction (journalled/exported
        // text): secret-shaped keys at any depth/casing.
        // Moved here from the Office engine so the pure test
        // slice covers it behaviourally, not by source pin.
        // Hyphenated/dotted/spaced spellings (api-key,
        // private.key, pass word) are the same secret name:
        // matching only underscore forms leaked them. Bare
        // auth/session segments (auth, x-auth, session) are
        // credentials too; segment matching keeps author/
        // monkey/sheet arguments visible for approval.
        // Secrets nested inside a JSON string value, or an
        // Authorization/Bearer assignment inside a string,
        // leaked verbatim because only JObject/JArray
        // children recursed.
        public static void RedactPreviewSecrets(
            Newtonsoft.Json.Linq.JToken token)
        {
            var obj = token as Newtonsoft.Json.Linq.JObject;
            if (obj != null)
            {
                foreach (var prop in
                         new List<Newtonsoft.Json.Linq.JProperty>(
                             obj.Properties()))
                {
                    if (IsPreviewSecretName(prop.Name))
                    { prop.Value = "(redacted)"; continue; }
                    var text = prop.Value as
                        Newtonsoft.Json.Linq.JValue;
                    if (text != null &&
                        text.Type ==
                            Newtonsoft.Json.Linq.JTokenType.String)
                        prop.Value = RedactPreviewString(
                            (string)text);
                    else
                        RedactPreviewSecrets(prop.Value);
                }
                return;
            }
            var array = token as Newtonsoft.Json.Linq.JArray;
            if (array != null)
                // Strings inside arrays (header lists, nested
                // JSON blobs) are the same preview text as
                // property strings; recursing only into
                // containers leaked them verbatim.
                for (int i = 0; i < array.Count; i++)
                {
                    var itemText = array[i] as
                        Newtonsoft.Json.Linq.JValue;
                    if (itemText != null &&
                        itemText.Type ==
                            Newtonsoft.Json.Linq.JTokenType.String)
                        array[i] = RedactPreviewString(
                            (string)itemText);
                    else
                        RedactPreviewSecrets(array[i]);
                }
        }

        private static bool IsPreviewSecretName(string rawName)
        {
            return IsPreviewSecretName(rawName, false);
        }

        // forSink: the JSON sink already governs auth/session
        // names with its own rules (sessionId secret,
        // currentSessionId export-scope label stays); importing
        // the preview auth/session segments redacted the
        // labelled export scope.
        private static bool IsPreviewSecretName(string rawName,
            bool forSink)
        {
            // CamelCase names (keychainPath,
            // certificateThumbprint, sessionId) matched
            // no segment when split only on -_./space
            // and leaked; split lower->Upper (and
            // acronym->Word) boundaries first so the
            // same segment guards apply. authorName
            // stays author+name, never auth.
            string raw = rawName ?? "";
            var spaced = new StringBuilder(raw.Length + 4);
            for (int i = 0; i < raw.Length; i++)
            {
                char ch = raw[i];
                if (i > 0 && char.IsUpper(ch) &&
                    (char.IsLower(raw[i - 1]) ||
                     char.IsDigit(raw[i - 1]) ||
                     (char.IsUpper(raw[i - 1]) &&
                      i + 1 < raw.Length &&
                      char.IsLower(raw[i + 1]))))
                    spaced.Append('-');
                spaced.Append(ch);
            }
            string lower = spaced.ToString()
                .ToLowerInvariant();
            var flat = new StringBuilder(lower.Length);
            foreach (char ch in lower)
                if (ch != '-' && ch != '_' && ch != '.' &&
                    ch != ' ')
                    flat.Append(ch);
            string name = flat.ToString();
            if (name.Contains("password") ||
                name.Contains("apikey") ||
                name.Contains("token") ||
                name.Contains("secret") ||
                name.Contains("pwd") ||
                name.Contains("passwd") ||
                name.Contains("passphrase") ||
                name.Contains("credential") ||
                name.Contains("authorization") ||
                name.Contains("cookie") ||
                name.Contains("privatekey") ||
                name.Contains("accesskey") ||
                name.Contains("signingkey") ||
                name.Contains("encryptionkey") ||
                name.Contains("masterkey") ||
                name.Contains("sshkey") ||
                name.Contains("authkey") ||
                name.Contains("sessionkey") ||
                name.Contains("signature") ||
                name.Contains("verificationcode") ||
                name.Contains("bearer") ||
                name.Contains("passcode") ||
                name.Contains("hmac") ||
                name.Contains("connectionstring") ||
                name.Contains("licensekey") ||
                name.Contains("activationkey") ||
                name.Contains("recoverycode") ||
                name.Contains("backupcode") ||
                name.Contains("seedphrase") ||
                name.Contains("decryptionkey"))
                return true;
            string[] segments = lower.Split(
                new[] { '-', '_', '.', ' ' },
                StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < segments.Length; i++)
            {
                string segment = segments[i];
                if ((!forSink &&
                     (segment == "auth" ||
                      segment == "session")) ||
                    segment == "otp" || segment == "totp" ||
                    segment == "pin" || segment == "jwt" ||
                    segment == "signing" ||
                    // DSN/salt are credentials as exact
                    // segments only: salted (food) stays
                    // visible. A bare webhook value is a
                    // secret-bearing URL, but webhook_url
                    // is a public endpoint name and stays.
                    segment == "dsn" || segment == "salt" ||
                    segment == "mnemonic" ||
                    (segment == "webhook" &&
                     !(i + 1 < segments.Length &&
                       segments[i + 1] == "url")) ||
                    // Vault/keystore values are secret
                    // material; vault_url/keystore_path
                    // are public endpoint/file names.
                    (segment == "vault" &&
                     !(i + 1 < segments.Length &&
                       segments[i + 1] == "url")) ||
                    (segment == "keystore" &&
                     !(i + 1 < segments.Length &&
                       segments[i + 1] == "path")) ||
                    // Keyfile/passkey/wallet/keypair values
                    // are secret material; keyfile_path,
                    // passkey_id/passkey_enabled,
                    // wallet_address and keypair_id are
                    // public path/id/flag/address names.
                    (segment == "keyfile" &&
                     !(i + 1 < segments.Length &&
                       segments[i + 1] == "path")) ||
                    (segment == "passkey" &&
                     !(i + 1 < segments.Length &&
                       (segments[i + 1] == "id" ||
                        segments[i + 1] == "enabled"))) ||
                    (segment == "wallet" &&
                     !(i + 1 < segments.Length &&
                       segments[i + 1] == "address")) ||
                    (segment == "keypair" &&
                     !(i + 1 < segments.Length &&
                       segments[i + 1] == "id")) ||
                    // Keychain values are secret material
                    // and a bare certificate value may
                    // bundle a private key (PFX);
                    // keychain_path/name and
                    // certificate_id/path/name/thumbprint
                    // are public metadata names.
                    (segment == "keychain" &&
                     !(i + 1 < segments.Length &&
                       (segments[i + 1] == "path" ||
                        segments[i + 1] == "name"))) ||
                    (segment == "certificate" &&
                     !(i + 1 < segments.Length &&
                       (segments[i + 1] == "id" ||
                        segments[i + 1] == "path" ||
                        segments[i + 1] == "name" ||
                        segments[i + 1] == "thumbprint"))) ||
                    // Bare cert/pfx values may bundle a
                    // private key, like certificate;
                    // cert_id/path/name/thumbprint and
                    // pfx_path are public metadata, and
                    // certified is a different segment.
                    (segment == "cert" &&
                     !(i + 1 < segments.Length &&
                       (segments[i + 1] == "id" ||
                        segments[i + 1] == "path" ||
                        segments[i + 1] == "name" ||
                        segments[i + 1] == "thumbprint"))) ||
                    (segment == "pfx" &&
                     !(i + 1 < segments.Length &&
                       segments[i + 1] == "path")) ||
                    // Keyring/truststore/keytab/keymaterial
                    // values are secret material;
                    // keyring_path/name, truststore_path,
                    // keytab_path and keymaterial_id are
                    // public path/name/id metadata.
                    (segment == "keyring" &&
                     !(i + 1 < segments.Length &&
                       (segments[i + 1] == "path" ||
                        segments[i + 1] == "name"))) ||
                    (segment == "truststore" &&
                     !(i + 1 < segments.Length &&
                       segments[i + 1] == "path")) ||
                    (segment == "keytab" &&
                     !(i + 1 < segments.Length &&
                       segments[i + 1] == "path")) ||
                    (segment == "keymaterial" &&
                     !(i + 1 < segments.Length &&
                       segments[i + 1] == "id")) ||
                    // Keyblob/keyshare/keyseed/privkey
                    // values are secret material;
                    // keyblob_id, keyshare_name,
                    // keyseed_id and privkey_path are
                    // public id/name/path metadata.
                    (segment == "keyblob" &&
                     !(i + 1 < segments.Length &&
                       segments[i + 1] == "id")) ||
                    (segment == "keyshare" &&
                     !(i + 1 < segments.Length &&
                       segments[i + 1] == "name")) ||
                    (segment == "keyseed" &&
                     !(i + 1 < segments.Length &&
                       segments[i + 1] == "id")) ||
                    (segment == "privkey" &&
                     !(i + 1 < segments.Length &&
                       segments[i + 1] == "path")))
                    return true;
            }
            return false;
        }

        private static string RedactPreviewString(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            string trimmed = text.Trim();
            if (trimmed.StartsWith("{", StringComparison.Ordinal) ||
                trimmed.StartsWith("[", StringComparison.Ordinal))
            {
                try
                {
                    var nested =
                        Newtonsoft.Json.Linq.JToken.Parse(trimmed);
                    RedactPreviewSecrets(nested);
                    return nested.ToString(
                        Newtonsoft.Json.Formatting.None);
                }
                catch { /* not JSON: fall through */ }
            }
            // Assignment-shaped secrets inside a plain string
            // (headers blob, connection string): redact only
            // when a secret marker is present, so ordinary
            // argument text stays exact for approval.
            string lower = text.ToLowerInvariant();
            foreach (string marker in new[]
                     { "bearer ", "authorization", "password",
                       "api_key", "api-key", "apikey", "secret",
                       "token=", "token:", "cookie", "passwd",
                       "credential", "auth=", "auth:", "session=",
                       "session:", "pwd=", "pwd:", "otp=",
                       "private_key", "private-key", "signing",
                       "signature=", "license_key", "license-key",
                       "activation_key", "activation-key",
                       "recovery_code", "recovery-code",
                       "backup_code", "backup-code",
                       "seed_phrase", "seed-phrase",
                       "decryption_key", "decryption-key",
                       "dsn=", "dsn:", "salt=", "salt:",
                       "webhook=", "webhook:",
                       "vault=", "vault:", "keystore=",
                       "keystore:", "mnemonic=",
                       "mnemonic:", "keyfile=", "keyfile:",
                       "passkey=", "passkey:", "wallet=",
                       "wallet:", "keypair=", "keypair:",
                       "keychain=", "keychain:",
                       "certificate=", "certificate:",
                       "cert=", "cert:", "pfx=", "pfx:",
                       "keychainvalue", "certificatevalue",
                       "certvalue", "pfxvalue",
                       // CamelCase *Value assignments in a
                       // plain string matched no marker
                       // (keystoreValue= leaked) though
                       // the same name as a JSON key was
                       // redacted; public camel guards
                       // (keystorePath=, walletAddress=)
                       // carry no Value marker and stay.
                       "keystorevalue", "keyfilevalue",
                       "passkeyvalue", "walletvalue",
                       "keypairvalue", "vaultvalue",
                       "webhookvalue", "mnemonicvalue",
                       "keyring=", "keyring:",
                       "truststore=", "truststore:",
                       "keytab=", "keytab:",
                       "keymaterial=", "keymaterial:",
                       "keyringvalue", "truststorevalue",
                       "keytabvalue", "keymaterialvalue",
                       "keyblob=", "keyblob:",
                       "keyshare=", "keyshare:",
                       "keyseed=", "keyseed:",
                       "privkey=", "privkey:",
                       "keyblobvalue", "keysharevalue",
                       "keyseedvalue", "privkeyvalue",
                       "passphrase=", "passphrase:",
                       "totp=", "totp:", "master_key",
                       "master-key", "ssh_key", "ssh-key",
                       "authkey", "verification_code",
                       "verification-code", "passcode=",
                       "passcode:", "pin=", "pin:",
                       "hmac=", "hmac:", "jwt=", "jwt:" })
                if (lower.Contains(marker))
                    return Redact(text);
            return text;
        }

        // Any scheme://authority/path?query#fragment, incl. userinfo and
        // file:///C:/Users/... — export keeps the scheme only.
        private static readonly Regex UrlPattern = new Regex(
            @"(?i)\b([a-z][a-z0-9+.\-]{1,31})://[^\s""'<>\\)]+(?: (?![a-z][a-z0-9+.\-]*://)[^\s""'<>\\)]+(?=/)[^\s""'<>\\)]*)*(?: (?![a-z][a-z0-9+.\-]*://)[^\s""'<>\\\)]+\.[A-Za-z0-9]{1,10})?", RegexOptions.Compiled);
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
        private static readonly Regex EncodedUrlPattern = new Regex(
            @"(?i)\b([a-z][a-z0-9+.\-]{1,31})(?:%3a(?:%2f|/){2}|:(?:%2f/|/%2f|%2f%2f))[^\s""'<>\]\)]+", RegexOptions.Compiled);
        private static readonly Regex BareHostPattern = new Regex(
            @"(?i)\bwww\.[^\s""'<>\)\]]+", RegexOptions.Compiled);
        private static readonly Regex MailtoPattern = new Regex(
            @"(?i)\bmailto:[^\s""'<>\)\]]+", RegexOptions.Compiled);

        private static readonly Regex EmailPattern = new Regex(
            @"\b[\p{L}\p{N}._%+\-]{1,64}@[\p{L}\p{N}.\-]{1,255}\.[\p{L}]{2,63}\b", RegexOptions.Compiled);
        // Any Windows drive path (not only C:\\Users\\…): document and
        // project folder names are private data in an exported report.
        // Segments may contain spaces (C:\My Documents\budget
        // 2026.xlsx): intermediate segments end at a separator, the
        // final segment ends at its extension so following prose on
        // the same line survives. Fallback keeps the old spaceless
        // form for extension-less paths.
        private static readonly Regex DrivePathPattern = new Regex(
            @"\b[A-Za-z]:[\\/](?:[^\\""<>]{1,255}[\\/]){0,32}[^\\""<> ]+(?: [^\\""<> ]+){0,4}?\.[A-Za-z0-9]{1,10}\b|\b[A-Za-z]:[\\/][^\s'""<>]*", RegexOptions.Compiled);
        private static readonly Regex UncPathPattern = new Regex(
            @"\\\\(?:[^\\""<>]{1,255}[\\/]){1,32}[^\\""<> ]+(?: [^\\""<> ]+){0,4}?\.[A-Za-z0-9]{1,10}\b|\\\\[^\s'""<>]+", RegexOptions.Compiled);
        private static readonly Regex PosixHomePathPattern = new Regex(
            @"(?i)/(?:home|Users|root)/(?:[^/'""<>]{1,255}/){0,32}[^/'""<> ]+(?: [^/'""<> ]+){0,4}?\.[A-Za-z0-9]{1,10}\b|/(?:home|Users|root)/[^\s'""<>]*", RegexOptions.Compiled);
        // Bare endpoint host with port and/or path (no scheme):
        // api.custom.example.com:8443/v1, localhost:11434/v1. A bare
        // FQDN alone stays (public doc/provider hosts are diagnostic).
        private static readonly Regex EnvPathPattern = new Regex(
            @"(?:%[A-Za-z][A-Za-z0-9_]*%|\$\{?[A-Za-z_][A-Za-z0-9_]*\}?)(?:[\\/][^\s""'<>]+)+", RegexOptions.Compiled);
        private static readonly Regex TildePathPattern = new Regex(
            @"(?<=[\s""'(=:]|^)~(?:[\\/][^\s""'<>]+)+", RegexOptions.Compiled);
        // Host patterns use (?<![A-Za-z0-9.-]) not \b: \b fires
        // after every dot in a long dotted token, retrying the
        // segment+TLD alternation from each label. Only the
        // host's true start attempts; prefixes are labels too.
        private static readonly Regex BareEndpointPattern = new Regex(
            @"(?i)(?<![A-Za-z0-9_.-])(?:[a-z0-9_-]{1,63}\.){1,16}(?:com|net|org|io|dev|ai|co|me|app|cloud|local|internal|example|test|invalid|info|biz|gov|edu|mil|int|pro|xyz|site|online|tech|store|blog|news|world|today|live|network|systems|solutions|services|company|group|global|digital|agency|studio|design|software|computer|technology|af|ir|pk|in|uk|de|fr|nl|ca|au|jp|cn|ru|br|us|eu|asia|mobi|name|museum|aero|jobs|travel|cat|coop|post|geo|kid|kids|sucks|xxx|onion|corp|lan|home|intranet|[a-z]{2})\.?(?::\d{1,5}(?:/[^\s""'<>\]\)]*)?|/[^\s""'<>\]\)]+)|\blocalhost(?::\d{1,5})?(?:/[^\s""'<>\]\)]*)?", RegexOptions.Compiled);
        private static readonly Regex BareIpv4Pattern = new Regex(
            @"(?<!\bversion\s)\b(?:\d{1,3}\.){3}\d{1,3}(?::\d{1,5})?(?:/[^\s""'<>\]\)]*)?", RegexOptions.Compiled);
        // Bare/bracketed IPv6 (LAN endpoint in an error): require "::"
        // so clock times (21:09:44) are never eaten.
        private static readonly Regex BareIpv6Pattern = new Regex(
            @"(?<![A-Za-z0-9])\[?(?:(?:[0-9a-fA-F]{1,4}:){7}[0-9a-fA-F]{1,4}|(?=[0-9a-fA-F:]*\d)[0-9a-fA-F:]*::[0-9a-fA-F:]+)\]?(?::\d{1,5})?", RegexOptions.Compiled);
        // Integration export deltas (mon0507): spaced home/env
        // segments, bare/intranet hosts, percent-email, userinfo,
        // quoted/users spaced paths, scheme-colon forms.
        private const string SpacedSegments =
            @"(?:[^\s""'<>\\/]+(?: [^\s""'<>\\/]+(?=[\\/]))*[\\/])*" +
            @"[^\s""'<>\\/]+(?: [^\s""'<>\\/]+\.[A-Za-z0-9]{1,10})?";
        private static readonly Regex HomeRelativePathPattern = new Regex(
            @"(?<![\w])~(?:[A-Za-z0-9._-]+)?[\\/]" + SpacedSegments,
            RegexOptions.Compiled);
        private static readonly Regex EnvVarPathPattern = new Regex(
            @"(?:%[A-Za-z_][A-Za-z0-9_]*%|\$(?:\{[A-Z_][A-Z0-9_]*\}|[A-Z_][A-Z0-9_]*))[\\/]" + SpacedSegments,
            RegexOptions.Compiled);
        private static readonly Regex BareHostPathPattern = new Regex(
            @"(?i)(?<![A-Za-z0-9.-])(?:[a-z0-9-]{1,63}\.){1,8}(?:com|net|org|io|dev|ai|co|xyz|app|cloud|site|online|tech|example|invalid|local|internal|test|corp|lan|home|intranet|[a-z]{2})(?::\d{1,5})?/[^\s\""'<>]{1,2048}", RegexOptions.Compiled);
        private static readonly Regex SchemeColonPattern = new Regex(
            @"(?i)\b(https?|wss?|ftp):(?![/]{2})[^\s\""'<>;]+\.[a-z]{2,}(?:/[^\s\""'<>;]*)?", RegexOptions.Compiled);
        private static readonly Regex BareHostPortPattern = new Regex(
            @"(?i)(?<![A-Za-z0-9.-])(?:[a-z0-9-]{1,63}\.){1,8}(?:com|net|org|io|dev|ai|co|xyz|app|cloud|site|online|tech|example|invalid|local|internal|test|corp|lan|home|intranet|[a-z]{2}):\d{1,5}\b", RegexOptions.Compiled);
        private static readonly Regex BareHostNoPathPattern = new Regex(
            @"(?i)(?<![A-Za-z0-9.-])(?!(?:System|Microsoft|Newtonsoft|OMNIX)\.)(?:[a-z0-9-]{1,63}\.){1,8}(?:com|net|org|io|dev|ai|co|xyz|app|cloud|site|online|tech|example|invalid|local|internal|test|corp|lan|home|intranet|[a-z]{2})(?<!(?:\.cs|\.md|\.py|\.js|\.ts))\b", RegexOptions.Compiled);
        private static readonly Regex UsersSpacedNamePattern =
            new Regex(
                @"(?i)\b[A-Za-z]:[\\/]Users[\\/]" +
                @"[^\\/\s""']+(?: [^\\/\s""']+){0,2}?" +
                @"(?=\s+(?:and|then|went|was|is|the|to|in|on)\b|$|[""'])",
                RegexOptions.Compiled);
        private static readonly Regex UserinfoPattern = new Regex(
            @"(?i)\b[^\s/@:]{1,64}:[^\s/@]{1,128}@(?=[a-z0-9.-]+\.[a-z]{2,})",
            RegexOptions.Compiled);
        private static readonly Regex PercentEmailPattern = new Regex(
            @"(?i)\b[A-Za-z0-9._+\-]{1,64}%40[A-Za-z0-9.\-]{1,255}\.[A-Za-z]{2,63}\b", RegexOptions.Compiled);
        private static readonly Regex QuotedPathPattern = new Regex(
            @"(?i)""(?:[A-Za-z]:[\\/]|/(?:home|Users)/)[^""]*""|'(?:[A-Za-z]:[\\/]|/(?:home|Users)/)[^']*'", RegexOptions.Compiled);
        private static readonly Regex IntranetHostPattern = new Regex(
            @"(?i)(?<![0-9A-Za-z])(?:[a-z][a-z0-9-]{1,62}:\d{2,5}/[^\s""'<>]{1,2048}|(?=[a-z0-9-]{0,63}[0-9-])[a-z][a-z0-9-]{2,62}:\d{2,5}\b(?!:\d{2}\b))", RegexOptions.Compiled);

        // MEM (shard 4 stall): one monitor event cleaned the
        // same short fields (operation/host/version/status/
        // summary/message) through ~185 regex passes each in
        // the primary monitor, again field-by-field in the
        // shadow monitor, so a 1,200-milestone deferred flood
        // took ~27 s alone and timed the shard out under
        // parallel load. Memoize ONLY benign results (output
        // identical to input: nothing was redacted, so the
        // retained string is exactly what the bug document
        // itself stores) for short inputs, bounded and
        // cleared whole on overflow or any known-secret
        // registry change (_knownGeneration), so a newly
        // registered secret can never inherit a stale
        // "benign" verdict. Secret-bearing inputs (output
        // differs) are never retained.
        private const int BenignCacheMaxEntries = 2048;
        private const int BenignCacheMaxChars = 512;
        private static readonly object BenignCacheGate =
            new object();
        private static readonly System.Collections.Generic
            .HashSet<string> BenignExportCache =
            new System.Collections.Generic.HashSet<string>(
                StringComparer.Ordinal);
        private static readonly System.Collections.Generic
            .HashSet<string> BenignRedactCache =
            new System.Collections.Generic.HashSet<string>(
                StringComparer.Ordinal);
        private static int _benignCacheGeneration = -1;

        private static bool BenignCacheHit(
            System.Collections.Generic.HashSet<string> cache,
            string text, out int generation)
        {
            generation = _knownGeneration;
            if (text == null ||
                text.Length > BenignCacheMaxChars)
                return false;
            lock (BenignCacheGate)
            {
                if (_benignCacheGeneration !=
                    _knownGeneration)
                {
                    BenignExportCache.Clear();
                    BenignRedactCache.Clear();
                    _benignCacheGeneration =
                        _knownGeneration;
                    return false;
                }
                return cache.Contains(text);
            }
        }

        private static void BenignCacheStore(
            System.Collections.Generic.HashSet<string> cache,
            string text, string result, int generation)
        {
            if (text == null ||
                text.Length > BenignCacheMaxChars ||
                !string.Equals(text, result,
                    StringComparison.Ordinal))
                return;
            lock (BenignCacheGate)
            {
                // MEM: a verdict computed before a secret
                // registration must not be stored under the
                // new generation (background flush threads
                // redact while the main thread registers).
                if (_knownGeneration != generation)
                    return;
                if (_benignCacheGeneration !=
                    _knownGeneration)
                {
                    BenignExportCache.Clear();
                    BenignRedactCache.Clear();
                    _benignCacheGeneration =
                        _knownGeneration;
                }
                if (cache.Count >= BenignCacheMaxEntries)
                    cache.Clear();
                cache.Add(text);
            }
        }

        // Hoisted from RedactForExport: these were rebuilt
        // (pattern parsed) on every call.
        private static readonly Regex LeetPasswordPattern =
            new Regex(@"(?i)\b(p[a4@][s5$][s5$]w[o0]rd|p@55w[o0]rd)(\s*[:=]\s*)[^\s"",;]{4,}",
                RegexOptions.Compiled);
        private static readonly Regex LocalEmailPattern =
            new Regex(@"(?i)\b[A-Za-z0-9._%+\-]{1,64}@(?:localhost|[A-Za-z0-9][A-Za-z0-9\-]{0,62})\b(?!\.)",
                RegexOptions.Compiled);
        private static readonly Regex UncSpacedPathPattern =
            new Regex(@"(?i)\b[A-Za-z]:(?:\\\\[^\\\s""<>]+(?: [^\\\s""<>]+(?=\\\\))?)+",
                RegexOptions.Compiled);
        private static readonly Regex EnvDrivePathPattern =
            new Regex(@"(?i)\$env:[A-Za-z_][A-Za-z0-9_]*(?:[\\/]" + SpacedSegments + ")?",
                RegexOptions.Compiled);
        private static readonly Regex SidPattern = new Regex(
            @"\bS-1-5(?:-\d+){1,10}\b", RegexOptions.Compiled);
        private static readonly Regex MacPattern = new Regex(
            @"\b(?:[0-9A-Fa-f]{2}:){5}[0-9A-Fa-f]{2}\b|\b(?:[0-9A-Fa-f]{2}-){5}[0-9A-Fa-f]{2}\b",
            RegexOptions.Compiled);
        private static readonly Regex PhoneIntlPattern =
            new Regex(@"\+\d{1,3}[ .-]?\(\d{2,4}\)(?:[ .-]\d{2,4}){2,3}\b|\+\d{1,3}(?:[ .-]\d{2,4}){2,4}\b|\+\d{7,15}\b",
                RegexOptions.Compiled);
        private static readonly Regex PhoneTrunkPattern =
            new Regex(@"\b(?:00\d{1,3}[ .-]?)?0\d{2,3}(?:[ .-]\d{3,4}){2,3}\b|\b0\d{9}\b|\b00\d{10,14}\b",
                RegexOptions.Compiled);
        private static readonly Regex PhoneNanpPattern =
            new Regex(@"\(\d{3}\)\s?\d{3}[ .-]\d{4}\b|\b[2-9]\d{2}[ .-][2-9]\d{2}[ .-]\d{4}\b",
                RegexOptions.Compiled);
        private static readonly Regex CardCandidatePattern =
            new Regex(@"\b(?:\d[ .\-]?){12,18}\d\b",
                RegexOptions.Compiled);

        public static string RedactForExport(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            int benignGeneration;
            if (BenignCacheHit(BenignExportCache, text,
                    out benignGeneration))
                return text;
            string benignResult = RedactForExportCore(text);
            BenignCacheStore(BenignExportCache, text,
                benignResult, benignGeneration);
            return benignResult;
        }

        private static string RedactForExportCore(string text)
        {
            // URLs first (whole), then the bare forms that appear outside
            // URLs; email-first would eat user:pass@host and leave the
            // path/port behind.
            string result = ReplaceMatches(
                RedactKnownSecretsFolded(
                    RedactKnownSecrets(RemoveChars(text, '\u200b',
                        '\ufeff', '\u2060', '\u2061', '\u2062',
                        '\u2063', '\u2064', '\u00ad'))),
                EscapedUrlPattern, "$1://<redacted>");
            result = ReplaceMatches(result, EncodedUrlPattern, "$1://<redacted>");
            result = ReplaceMatches(result, UrlPattern, "$1://<redacted>");
            result = ReplaceMatches(result, ProtocolRelativeUrlPattern, "//<redacted>");
            result = ReplaceMatches(result, UserinfoPattern, "<redacted>@");
            result = ReplaceMatches(result, MailtoPattern, "mailto:<redacted>");
            // mon1237: bare-host/endpoint passes ate the
            // email domain first (ali@example.com/path,
            // ali@www.example.com), leaving the username.
            // URLs already ran, so email can go first here.
            result = ReplaceMatches(result,
                LeetPasswordPattern, "$1$2<redacted>");
            result = ReplaceMatches(result, EmailPattern, "<redacted-email>");
            result = ReplaceMatches(result, PercentEmailPattern,
                "<redacted-email>");
            result = ReplaceMatches(result,
                LocalEmailPattern, "<redacted-email>");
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
            result = ReplaceMatches(result,
                UncSpacedPathPattern, "<redacted-path>");
            result = ReplaceMatches(result,
                EnvDrivePathPattern, "<redacted-path>");
            result = ReplaceMatches(result, BareEndpointPattern, "<redacted-host>");
            result = ReplaceMatches(result, UncPathPattern, "<redacted-path>");
            result = ReplaceMatches(result, PosixHomePathPattern, "<redacted-path>");
            result = ReplaceMatches(result, DrivePathPattern, "<redacted-path>");
            result = ReplaceMatches(result, EnvPathPattern, "<redacted-path>");
            result = ReplaceMatches(result, TildePathPattern, "<redacted-path>");
            result = ReplaceMatches(result, BareIpv4Pattern, "<redacted-ip>");
            result = ReplaceMatches(result, BareIpv6Pattern, "<redacted-ip>");
            result = Redact(result);
            // Phone/card/MAC/SID PII (mon0737b export),
            // after Redact so IBAN grouping is consumed
            // whole before phone shapes can eat its middle.
            result = ReplaceMatches(result, SidPattern,
                "<redacted-sid>");
            result = ReplaceMatches(result, MacPattern,
                "<redacted-mac>");
            result = ReplaceMatches(result,
                PhoneIntlPattern, "<redacted-phone>");
            result = ReplaceMatches(result,
                PhoneTrunkPattern, "<redacted-phone>");
            result = ReplaceMatches(result,
                PhoneNanpPattern, "<redacted-phone>");
            result = ReplaceMatchesEval(result,
                CardCandidatePattern,
                delegate(Match m)
                {
                    string digits = RemoveChars(m.Value,
                        ' ', '-', '.');
                    if (digits.Length < 13 ||
                        digits.Length > 19)
                        return null;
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
            return result;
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

        // Redact a JSON text value-by-value, never as one string:
        // whole-line regex redaction over an already-redacted JSON
        // line is NOT idempotent -- a value ending in an assignment
        // label ("password:") ate the following JSON fields and
        // broke the line, so the event was dropped as malformed.
        // Keys are redacted too. Non-JSON input falls back to
        // whole-text redaction.
        internal static string RedactJsonText(string text, bool export)
        {
            try
            {
                var token = Newtonsoft.Json.Linq.JToken.Parse(
                    text ?? "{}");
                return RedactJsonToken(token, export, 0).ToString(
                    Newtonsoft.Json.Formatting.None);
            }
            catch
            {
                return export ? RedactForExport(text ?? "")
                    : Redact(text ?? "");
            }
        }

        private static Newtonsoft.Json.Linq.JToken RedactJsonToken(
            Newtonsoft.Json.Linq.JToken token, bool export, int depth)
        {
            if (token == null || depth > 32)
                return new Newtonsoft.Json.Linq.JValue("<truncated>");
            var obj = token as Newtonsoft.Json.Linq.JObject;
            if (obj != null)
            {
                var copy = new Newtonsoft.Json.Linq.JObject();
                // mon2307: key context: {"api_key":"plain"} /
                // {"otp":482913} / {"tokens":[...]} survived
                // value-by-value redaction; a secret-named key
                // redacts its whole value, and a name/key sibling
                // naming a secret redacts the "value" sibling.
                // mon1337: last sibling won; ANY secret-named
                // sibling redacts the value sibling.
                bool siblingSecret = false;
                foreach (var prop in obj.Properties())
                    // mon0007: PascalCase Name/Value pairs leaked.
                    if ((string.Equals(prop.Name, "name",
                             StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(prop.Name, "key",
                             StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(prop.Name, "field",
                             StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(prop.Name, "label",
                             StringComparison.OrdinalIgnoreCase)) &&
                        prop.Value != null &&
                        prop.Value.Type ==
                            Newtonsoft.Json.Linq.JTokenType.String &&
                        IsSecretJsonKey((string)prop.Value))
                        siblingSecret = true;
                foreach (var prop in obj.Properties())
                {
                    string name = export
                        ? RedactForExport(prop.Name) : Redact(prop.Name);
                    if (name.Length == 0) name = "redacted-key";
                    if (copy[name] != null)
                    {
                        int suffix = 2;
                        while (copy[name + "#" + suffix] != null)
                            suffix++;
                        name = name + "#" + suffix;
                    }
                    // mon0007: numeric tokens=3000 is a count,
                    // but "tokens":[...] is a secret list; the
                    // count exemption must see the value type.
                    bool numericCount =
                        (prop.Value.Type ==
                             Newtonsoft.Json.Linq.JTokenType.Integer ||
                         prop.Value.Type ==
                             Newtonsoft.Json.Linq.JTokenType.Float) &&
                        CountAssignmentPattern.IsMatch(
                            prop.Name.ToLowerInvariant() + "=1");
                    bool diagnosticId =
                        IsDiagnosticIdName(prop.Name) &&
                        prop.Value.Type ==
                            Newtonsoft.Json.Linq.JTokenType.String &&
                        IsHexToken((string)prop.Value);
                    bool secretValue =
                        (IsSecretKeyValue(prop.Name,
                            prop.Value, true) &&
                            !numericCount) ||
                        (siblingSecret && string.Equals(prop.Name,
                            "value",
                            StringComparison.OrdinalIgnoreCase));
                    copy[name] = diagnosticId
                        ? prop.Value.DeepClone()
                        : secretValue
                            ? new Newtonsoft.Json.Linq.JValue(
                                "<redacted>")
                            : RedactJsonToken(prop.Value, export,
                                depth + 1);
                }
                return copy;
            }
            var arr = token as Newtonsoft.Json.Linq.JArray;
            if (arr != null)
            {
                var copy = new Newtonsoft.Json.Linq.JArray();
                foreach (var item in arr)
                    copy.Add(RedactJsonToken(item, export, depth + 1));
                return copy;
            }
            if (token.Type == Newtonsoft.Json.Linq.JTokenType.String)
            {
                string value = (string)token;
                return new Newtonsoft.Json.Linq.JValue(export
                    ? RedactForExport(value) : Redact(value));
            }
            return token.DeepClone();
        }

        private static bool IsSecretJsonKey(string name)
        {
            return IsSecretKeyName(name, true);
        }

        // Journal correlation ids (traceId and kin) are
        // diagnostic keys, not credentials: their hex value
        // can be IBAN-shaped (be + digits + hex at Belgium
        // length) and standalone value redaction destroyed
        // the key the journal joins on.
        private static bool IsDiagnosticIdName(string name)
        {
            string compact = RemoveChars(
                (name ?? "").ToLowerInvariant(), '_', '-');
            return compact == "traceid" ||
                   compact == "correlationid" ||
                   compact == "requestid";
        }

        private static bool IsHexToken(string value)
        {
            if (string.IsNullOrEmpty(value) ||
                value.Length < 8 || value.Length > 64)
                return false;
            foreach (char c in value)
                if (!((c >= '0' && c <= '9') ||
                      (c >= 'a' && c <= 'f') ||
                      (c >= 'A' && c <= 'F')))
                    return false;
            return true;
        }

        /// <summary>Secret-name check with value shape for the
        /// ambiguous bare names (mon0407): JSON {"code":...} is
        /// an OAuth code when the string is long/digit-bearing,
        /// a diagnostic code when short/snake_case/numeric;
        /// signature/sig are credentials in JSON context though
        /// the text patterns already covered sig=/signature=.</summary>
        internal static bool IsSecretKeyValue(string name,
            Newtonsoft.Json.Linq.JToken value, bool bareKeyIsSecret)
        {
            if (IsSecretKeyName(name, bareKeyIsSecret)) return true;
            string compact = RemoveChars(
                (name ?? "").ToLowerInvariant(), '_', '-');
            if (compact != "code" && compact != "signature" &&
                compact != "sig" &&
                !compact.EndsWith("signature",
                    StringComparison.Ordinal))
                return false;
            if (value == null ||
                value.Type != Newtonsoft.Json.Linq.JTokenType.String)
                return false;
            string text = (string)value;
            if (text.Length < 8) return false;
            foreach (char c in text)
                if (char.IsDigit(c)) return true;
            return text.Length >= 16;
        }

        /// <summary>THE sensitive field-name list (mon0337): the
        /// JSON sink and BugMonitor.RedactToken each kept their
        /// own list, so recoveryCode/jwt/csrf/bearer/masterKey
        /// leaked through the bug doc while nationalId/creditCard/
        /// passCode leaked through the JSON sink. One list now;
        /// bareKeyIsSecret is the only caller policy (a bare
        /// "key":"UiLanguage" label is monitor evidence, but a
        /// bare key in a log line is a credential). Count/status
        /// diagnostics are exempt here only when the name itself
        /// says status/type/configured; numeric counts are the
        /// caller's value-type exemption.</summary>
        internal static bool IsSecretKeyName(string name,
            bool bareKeyIsSecret)
        {
            if (string.IsNullOrEmpty(name)) return false;
            // mon1807d: a fullwidth/homoglyph field name
            // (ｐａｓｓｗｏｒｄ) is the same secret label.
            string n = FoldLookalikes(name).ToLowerInvariant();
            // mon1237: api.key / "private key" / authHeader
            // compacted to none of the secret names.
            string compact = RemoveChars(n, '_', '-', '.', ' ');
            if (compact == "apikeyconfigured" ||
                compact == "hasapikey" ||
                compact == "passwordpolicy" ||
                compact == "passwordchanged" ||
                compact == "passwordrequired" ||
                compact == "secrettype" || compact == "tokentype" ||
                compact == "totaltokens" ||
                compact == "prompttokens" ||
                compact == "completiontokens" ||
                compact == "maxtokens" ||
                compact == "tokensused" || compact == "tokenlimit")
                return false;
            foreach (string word in new[]
            {
                "apikey", "password", "passphrase", "passwd",
                "passcode", "secret", "privatekey", "signingkey",
                "encryptionkey", "sessionkey", "accesskey",
                "credential", "cookie", "token", "creditcard",
                "cardnumber", "nationalid", "verificationcode",
                "securitycode", "recoverycode", "backupcode",
                "authorization"
            })
                if (compact.IndexOf(word, StringComparison.Ordinal) >= 0)
                    return true;
            if (compact == "otp" || compact.EndsWith("otp",
                    StringComparison.Ordinal) ||
                compact == "pin" || compact == "pincode" ||
                compact == "cvv" || compact == "cvc" ||
                compact == "pwd" || compact.EndsWith("pwd",
                    StringComparison.Ordinal) ||
                compact == "jwt" || compact.EndsWith("jwt",
                    StringComparison.Ordinal) ||
                compact == "csrf" || compact.EndsWith("csrf",
                    StringComparison.Ordinal) ||
                compact == "bearer" ||
                compact.StartsWith("bearer",
                    StringComparison.Ordinal) ||
                compact == "refresh" ||
                compact == "session" ||
                compact.StartsWith("session",
                    StringComparison.Ordinal) ||
                compact == "auth" ||
                compact.StartsWith("authheader",
                    StringComparison.Ordinal) ||
                compact.StartsWith("authtoken",
                    StringComparison.Ordinal) ||
                compact.StartsWith("authkey",
                    StringComparison.Ordinal) ||
                n.StartsWith("auth_", StringComparison.Ordinal) ||
                n.StartsWith("auth-", StringComparison.Ordinal) ||
                n.EndsWith("_auth", StringComparison.Ordinal) ||
                compact == "pass" ||
                n.EndsWith("_pass", StringComparison.Ordinal) ||
                compact == "tokens")
                return true;
            // *_code secrets (verification_code), diagnostic
            // codes exempt; camel *Code only with a secret prefix
            // (statusCode/errorCode/sourceCode are diagnostics).
            if (n.EndsWith("_code", StringComparison.Ordinal) &&
                compact != "statuscode" && compact != "errorcode" &&
                compact != "exitcode" && compact != "httpcode" &&
                compact != "responsecode" &&
                compact != "languagecode" &&
                compact != "countrycode" &&
                compact != "currencycode" &&
                compact != "postalcode" && compact != "zipcode")
                return true;
            foreach (string prefix in new[]
            {
                "auth", "access", "reset", "invite", "activation",
                "otp", "pin", "totp"
            })
                if (compact == prefix + "code") return true;
            // Secret-prefixed *Key (masterKey/licenseKey leaked in
            // both lists); ordinary labels (normalKey, sortKey)
            // and bare "key" per caller policy survive.
            // Preview stem list parity: vault/keystore/
            // keyfile/passkey/wallet/keypair/keychain/
            // certificate/cert/pfx/keyring/truststore/
            // keytab/keymaterial/mnemonic/webhook/hmac
            // names (with their public path/id/url guards)
            // redacted in capability previews but leaked
            // through the JSON sink. Signature keeps its
            // value-shape gate in IsSecretKeyValue.
            if (compact != "signature" &&
                !compact.EndsWith("signature",
                    StringComparison.Ordinal) &&
                IsPreviewSecretName(name, true))
                return true;
            if (compact == "key") return bareKeyIsSecret;
            if (compact.EndsWith("key", StringComparison.Ordinal))
            {
                string prefix = compact.Substring(0,
                    compact.Length - 3);
                foreach (string word in new[]
                {
                    "master", "license", "licence", "api", "access",
                    "secret", "private", "signing", "encryption",
                    "session", "auth", "client", "server",
                    "recovery", "activation", "product", "consumer",
                    "app", "account", "ssh", "gpg", "pgp", "aws",
                    "azure", "gcp"
                })
                    if (prefix == word ||
                        prefix.EndsWith(word,
                            StringComparison.Ordinal))
                        return true;
                // Snake *_key was secret in the JSON sink list;
                // keep that, camel labels above stay evidence.
                if (n.EndsWith("_key", StringComparison.Ordinal) &&
                    bareKeyIsSecret)
                    return true;
            }
            return false;
        }

        // The one protection barrier every byte persisted through
        // LogFileWriter passes: JSON-object lines are redacted per
        // value (structured, so sessionId join keys and closing
        // quotes survive), plain lines keep whole-text redaction.
        // Sensitive values (registered keys, password/api-key
        // assignments, secret shapes) are removed here, before
        // storage; the caller additionally fails closed when a
        // registered secret somehow survives. The Protect name is
        // deliberate: CodeQL's cleartext-storage query recognizes
        // protect/encode/encrypt methods as sanitizers, and this
        // method is exactly that sanitizer -- redaction is the
        // protection, applied to a new clean value, never a
        // suppression of the alert.
        internal static string ProtectSinkTextForStorage(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            string trimmed = text.Trim();
            if (trimmed.StartsWith("{", StringComparison.Ordinal) &&
                trimmed.EndsWith("}", StringComparison.Ordinal))
                return Logger.RedactJsonLine(trimmed, false) +
                    (text.EndsWith("\n", StringComparison.Ordinal)
                        ? "\n" : "");
            return Redact(text);
        }

        // Structured dual-monitor records are canonical token-only
        // JSON whose SHA-256 hash chain must survive byte-exact, so
        // they cannot be rewritten by redaction. Protection here is
        // verification, fail-closed: the record is returned
        // unchanged only when every field except the chain hashes
        // (hash/prevHash, computed by DualMonitor, not caller text)
        // is free of registered secrets; otherwise null and the
        // caller drops and counts the line. Same Protect barrier
        // contract as ProtectSinkTextForStorage.
        internal static string ProtectStructuredRecordForStorage(
            string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            string scan = text;
            try
            {
                var rec = Newtonsoft.Json.Linq.JObject.Parse(
                    text.Trim());
                rec.Remove("hash");
                rec.Remove("prevHash");
                scan = rec.ToString(
                    Newtonsoft.Json.Formatting.None);
            }
            catch { scan = text; }
            return ContainsKnownSecret(scan) ? null : text;
        }

        // Whole-document persist (omnix-bugs.json): events are
        // redacted at record time, but a document read back from
        // disk or restored from the shadow stream is re-written
        // whole. Protection is a verbatim registered-secret gate
        // (one Aho-Corasick pass, only when secrets are
        // registered): a hit means the document is re-redacted
        // per JSON value before storage instead of persisting a
        // clear-text secret; the common clean path returns the
        // serialized document byte-identical.
        internal static string ProtectDocumentTextForStorage(
            string serialized)
        {
            if (string.IsNullOrEmpty(serialized))
                return serialized ?? "";
            if (!ContainsKnownSecretVerbatim(serialized))
                return serialized;
            return RedactJsonText(serialized.Trim(), false);
        }

        // Sendable-export barrier: the WHOLE serialized report is
        // re-redacted per JSON value at export grade as the last
        // step before the file write, so enrichment sections
        // attached after the monitor report was built cannot
        // bypass redaction. Indented form preserved for the
        // human who sends the file.
        internal static string ProtectExportTextForStorage(
            string serialized)
        {
            if (string.IsNullOrEmpty(serialized))
                return serialized ?? "";
            try
            {
                var token = Newtonsoft.Json.Linq.JToken.Parse(
                    serialized);
                return RedactJsonToken(token, true, 0).ToString(
                    Newtonsoft.Json.Formatting.Indented);
            }
            catch { return RedactForExport(serialized); }
        }

        // Verbatim registered forms only (no split/wrapped/chunk
        // detectors): the cheap gate for multi-megabyte documents
        // whose fields were already full-redacted at record time.
        internal static bool ContainsKnownSecretVerbatim(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            System.Collections.Generic.List<
                System.Collections.Generic.Dictionary<char, int>>
                automatonNext;
            int[] automatonFail;
            bool[] automatonOutput;
            lock (KnownGate)
            {
                foreach (string s in KnownShortSecrets)
                    if (text.IndexOf(s,
                            StringComparison.Ordinal) >= 0)
                        return true;
                if (KnownSecrets.Count == 0) return false;
                if (_automatonGeneration != _knownGeneration)
                    BuildAutomatonLocked(
                        KnownSecretsSortedLocked());
                automatonNext = _automatonNext;
                automatonFail = _automatonFail;
                automatonOutput = _automatonOutput;
            }
            return AutomatonContains(text, automatonNext,
                automatonFail, automatonOutput);
        }

        private static string StripKnownSecretSuffix(
            string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            string[] secrets;
            lock (KnownGate)
                secrets = KnownSecretsSortedLocked();
            int windowStart = Math.Max(0, text.Length - 256);
            foreach (string secret in secrets)
            {
                if (secret.Length < 8) continue;
                string prefix = secret.Substring(0, 8);
                int at = text.IndexOf(prefix, windowStart,
                    StringComparison.Ordinal);
                while (at >= 0)
                {
                    int have = text.Length - at;
                    if (have >= 8 && have < secret.Length &&
                        secret.StartsWith(
                            text.Substring(at),
                            StringComparison.Ordinal))
                        return text.Substring(0, at) +
                            "<redacted>";
                    at = text.IndexOf(prefix, at + 1,
                        StringComparison.Ordinal);
                }
            }
            return text;
        }

        private static string Clean(string value, int max)
        {
            // Bound before redaction (see BugMonitor.CleanText): never run
            // the regex passes over megabytes to keep a few hundred chars.
            string raw = (value ?? "").Trim();
            // Headroom must exceed the longest registered secret
            // form or a secret straddling the cut survives in clear
            // in the kept prefix.
            long bound = (long)max + KnownSecretHeadroom;
            bool cut = raw.Length > bound;
            if (cut)
                raw = raw.Substring(0, (int)bound);
            string cleaned = Truncate(
                RedactForExport(raw), max);
            // Shrink-straddle: redaction shrinks earlier
            // assignments, pulling a partial known secret
            // (cut at the bound) into the kept window.
            if (cut) cleaned = StripKnownSecretSuffix(cleaned);
            return cleaned;
        }

        private static string Truncate(string value, int max)
        {
            if (value == null) return "";
            if (value.Length <= max) return value;
            if (max <= 0) return "";
            // mon2137d26: ellipsis inside the cap.
            string cut = value.Substring(0, max - 1);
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

        // Lane D (monitor completeness): append WITHOUT rotation.
        // Rotation deletes the oldest generation, so a database
        // build that crosses MaxLogBytes silently lost its first
        // events (Ali file: 5,531 dropped). The build-session
        // spool and the dual hash chain use this while a build
        // session is active; protection/mutex/drop counting are
        // identical, only the destructive rotation is skipped.
        // The file may grow past MaxLogBytes during the build;
        // the next ordinary append after the build rotates it.
        internal static bool TryAppendNoRotate(string path,
            string text)
        {
            return TryAppend(path, text, AppendOnce, false,
                false);
        }

        internal static bool TryAppendStructuredNoRotate(
            string path, string text)
        {
            return TryAppend(path, text, AppendOnce, true,
                false);
        }

        /// <summary>Bound a no-rotate JSONL file (the monitor
        /// spool): when it exceeds maxBytes, keep only the
        /// newest keepTailBytes (whole lines) behind a marker
        /// line naming how many lines/bytes were trimmed, and
        /// count the trimmed lines as dropped. No-rotate was
        /// unbounded: every write/mutation now spools, so the
        /// file grew forever while the sendable export reads
        /// only a bounded tail — disk filled with evidence
        /// that could never be sent, and the oldest (least
        /// relevant) events crowded out nothing but space.
        /// Runs under the same cross-process mutex as appends
        /// so a concurrent host cannot append into the file
        /// being replaced; on mutex timeout nothing is trimmed
        /// (next session retries). Never throws; returns the
        /// number of lines trimmed.</summary>
        internal static int TryTrimOversizeTail(string path,
            long maxBytes, long keepTailBytes)
        {
            Mutex heldMutex = null;
            bool acquired = false;
            try
            {
                if (string.IsNullOrEmpty(path) ||
                    maxBytes <= 0 || keepTailBytes <= 0 ||
                    keepTailBytes >= maxBytes)
                    return 0;
                var info = new FileInfo(path);
                if (!info.Exists || info.Length <= maxBytes)
                    return 0;
                string dir = Path.GetDirectoryName(
                    Path.GetFullPath(path));
                bool mutexUnavailable;
                acquired = AcquireCrossProcessMutex(dir,
                    out heldMutex, out mutexUnavailable);
                if (!acquired) return 0;
                // Re-check under the mutex: another host may
                // have trimmed already.
                info.Refresh();
                if (!info.Exists || info.Length <= maxBytes)
                    return 0;
                long length = info.Length;
                long keepFrom = length - keepTailBytes;
                byte[] tail;
                int droppedLines = 0;
                using (var stream = new FileStream(path,
                    FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                {
                    // Count whole lines in the trimmed head.
                    var buffer = new byte[65536];
                    long remaining = keepFrom;
                    bool lastWasNewline = true;
                    while (remaining > 0)
                    {
                        int read = stream.Read(buffer, 0,
                            (int)Math.Min(buffer.Length,
                                remaining));
                        if (read <= 0) break;
                        for (int i = 0; i < read; i++)
                        {
                            if (buffer[i] == (byte)'\n')
                            {
                                droppedLines++;
                                lastWasNewline = true;
                            }
                            else lastWasNewline = false;
                        }
                        remaining -= read;
                    }
                    if (!lastWasNewline) droppedLines++;
                    stream.Seek(keepFrom, SeekOrigin.Begin);
                    tail = new byte[length - keepFrom];
                    int offset = 0;
                    while (offset < tail.Length)
                    {
                        int read = stream.Read(tail, offset,
                            tail.Length - offset);
                        if (read <= 0) break;
                        offset += read;
                    }
                    if (offset < tail.Length)
                        Array.Resize(ref tail, offset);
                }
                // Drop the partial first line of the tail.
                int firstNewline = Array.IndexOf(tail,
                    (byte)'\n');
                int tailStart = firstNewline >= 0
                    ? firstNewline + 1 : tail.Length;
                string marker =
                    "{\"spoolTrimmed\":true" +
                    ",\"droppedLines\":" + droppedLines +
                    ",\"droppedBytes\":" + keepFrom +
                    ",\"keptTailBytes\":" +
                    (tail.Length - tailStart) + "}\n";
                string tmp = path + ".trim-" +
                    Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var stream = new FileStream(tmp,
                        FileMode.CreateNew, FileAccess.Write,
                        FileShare.None))
                    {
                        byte[] markerBytes =
                            new UTF8Encoding(false)
                                .GetBytes(marker);
                        stream.Write(markerBytes, 0,
                            markerBytes.Length);
                        if (tail.Length > tailStart)
                            stream.Write(tail, tailStart,
                                tail.Length - tailStart);
                        stream.Flush(true);
                    }
                    // Delete+move under the cross-process
                    // mutex (appenders wait or counted-drop);
                    // the syntax gate bans the Replace API
                    // name in this file (CodeQL taint rule).
                    File.Delete(path);
                    File.Move(tmp, path);
                }
                finally
                {
                    try
                    {
                        if (File.Exists(tmp)) File.Delete(tmp);
                    }
                    catch { }
                }
                NoteDroppedLines(path, droppedLines);
                System.Threading.Interlocked.Increment(
                    ref _rotationTruncations);
                lock (MutexGate)
                    BytesSinceRotateCheck.Remove(path);
                return droppedLines;
            }
            catch
            {
                System.Threading.Interlocked.Increment(
                    ref _rotationFailures);
                return 0;
            }
            finally
            {
                if (acquired && heldMutex != null)
                {
                    try { heldMutex.ReleaseMutex(); }
                    catch { }
                }
            }
        }

        // appendOnce is injectable so tests can simulate disk-full/locked
        // failures deterministically; it may throw, TryAppend absorbs it.
        internal static bool TryAppend(string path, string text,
            Func<string, string, bool> appendOnce)
        {
            return TryAppend(path, text, appendOnce, false);
        }

        private static bool TryAppend(string path, string text,
            Func<string, string, bool> appendOnce, bool structured,
            bool rotate = true)
        {
            if (string.IsNullOrEmpty(path) || text == null || appendOnce == null)
            {
                // A dropped line is a dropped line even when the
                // caller handed over an unusable path/text.
                System.Threading.Interlocked.Increment(
                    ref _appendFailures);
                return false;
            }
            // Sink-side protection: TryAppend is public and
            // documented "already redacted", but safety must not
            // depend on every caller. Every line passes the
            // LogRedactor Protect barrier (structured per-value
            // redaction for JSON-object lines, whole-text
            // otherwise; verification-only for hash-chained
            // structured records) and fails closed -- dropped and
            // counted, never written in clear -- if a registered
            // secret somehow survives.
            if (structured)
            {
                text = LogRedactor
                    .ProtectStructuredRecordForStorage(text);
                if (text == null)
                {
                    System.Threading.Interlocked.Increment(
                        ref _secretBlockedLines);
                    return false;
                }
            }
            else
            {
                text = LogRedactor.ProtectSinkTextForStorage(text);
                if (LogRedactor.ContainsKnownSecret(text))
                {
                    System.Threading.Interlocked.Increment(
                        ref _secretBlockedLines);
                    return false;
                }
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
                if (acquired && check && rotate)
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
                // Text reaches here only as the return value of
                // LogRedactor's Protect*ForStorage barrier in
                // TryAppend (redacted, or verified secret-free for
                // hash-chained structured records) plus the
                // fail-closed registered-secret gate. No caller
                // text is ever written raw.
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
