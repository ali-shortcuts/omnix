using System;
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
            new Regex(@"\b(sk|gsk|xai|hf|nvapi|csk)[-_][A-Za-z0-9\-_]{10,}\b", RegexOptions.Compiled),
            new Regex(@"\bAIza[A-Za-z0-9\-_]{10,}\b", RegexOptions.Compiled),
            // key=value / "api_key": "value" / password / secret / token assignments
            new Regex(@"(?i)(?<![A-Za-z0-9])((?:[A-Za-z0-9]{1,32}[_-]){0,8}(?:api[_-]?key|access[_-]?token|refresh[_-]?token|auth[_-]?token|session[_-]?token|session[_-]?id|private[_-]?key|secret[_-]?key|access[_-]?key|password|passwd|secret|token)(?:[_-][A-Za-z0-9]{1,32}){0,8})\b(\s*""?\s*[:=]\s*""?)[^\s"",}]{4,}", RegexOptions.Compiled),
            // x-api-key / x-goog-api-key headers
            new Regex(@"(?i)(x-(api|goog-api)-key\s*[:=]\s*)[^\s"",}]{4,}", RegexOptions.Compiled),
            // Cookie / Set-Cookie headers (session credentials)
            new Regex(@"(?i)((?:set-)?cookie\s*[:=]\s*)[^\r\n]+", RegexOptions.Compiled),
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
            new Regex(@"(https?://[^\s""'?]{1,2048})\?[^\s""']+", RegexOptions.Compiled),
            // URL fragments carry OAuth-style tokens (#access_token=...):
            // same treatment as query strings in local logs.
            new Regex(@"(https?://[^\s""'#]{1,2048})#[^\s""']+", RegexOptions.Compiled),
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
        private static readonly Regex DrivePathPattern = new Regex(
            @"\b[A-Za-z]:[\\/][^\s""'<>]*", RegexOptions.Compiled);
        private static readonly Regex BareIpv4Pattern = new Regex(
            @"\b(?:\d{1,3}\.){3}\d{1,3}(?::\d{1,5})?\b", RegexOptions.Compiled);

        public static string RedactForExport(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            // URLs first (whole), then the bare forms that appear outside
            // URLs; email-first would eat user:pass@host and leave the
            // path/port behind.
            string result = EscapedUrlPattern.Replace(text, "$1://<redacted>");
            result = UrlPattern.Replace(result, "$1://<redacted>");
            result = ProtocolRelativeUrlPattern.Replace(result, "//<redacted>");
            result = BareHostPattern.Replace(result, "www.<redacted>");
            result = MailtoPattern.Replace(result, "mailto:<redacted>");
            result = EmailPattern.Replace(result, "<redacted-email>");
            result = DrivePathPattern.Replace(result, "<redacted-path>");
            result = BareIpv4Pattern.Replace(result, "<redacted-ip>");
            return Redact(result);
        }

        /// <summary>One structured, export-redacted error line (JSON) for
        /// errors.jsonl — this file feeds the diagnostic export, so URLs
        /// keep their scheme only (see RedactForExport).</summary>
        public static string StructuredError(string host, string officeVersion, string operation,
            string errorType, int hresult, string message, string stack)
        {
            DateTime utc = DateTime.UtcNow;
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
            int bound = max + 4096;
            if (raw.Length > bound) raw = raw.Substring(0, bound);
            return Truncate(RedactForExport(raw), max);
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
        private static Mutex _mutex;
        private static string _mutexName;
        private static bool _mutexUnavailable;

        /// <summary>Append text (already redacted) to path, rotating first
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
            bool acquired = false;
            try
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(path));
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                acquired = AcquireCrossProcessMutex(dir);
                // Rotate only while holding the cross-process mutex (or when
                // mutexes are unavailable and the caller serializes in-process);
                // a timed-out waiter appends without rotating.
                if (acquired || _mutexUnavailable) RotateIfNeeded(path);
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
                return false;
            }
            catch
            {
                // Logging must never crash the add-in.
                return false;
            }
            finally
            {
                if (acquired) ReleaseCrossProcessMutex();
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
            try { if (File.Exists(from) && !File.Exists(to)) File.Move(from, to); } catch { }
        }

        private static bool AcquireCrossProcessMutex(string dir)
        {
            try
            {
                Mutex mutex;
                lock (MutexGate)
                {
                    string name = "Local\\OMNIX-Log-" + StableHash(dir ?? "");
                    if (_mutex == null || _mutexName != name)
                    {
                        if (_mutex != null) { try { _mutex.Dispose(); } catch { } }
                        _mutex = null;
                        _mutexName = name;
                        _mutexUnavailable = false;
                        try { _mutex = new Mutex(false, name); }
                        catch { _mutexUnavailable = true; }
                    }
                    mutex = _mutex;
                }
                if (mutex == null) return false;
                try { return mutex.WaitOne(MutexWaitMs); }
                catch (AbandonedMutexException) { return true; } // previous owner died; we hold it now
            }
            catch
            {
                _mutexUnavailable = true;
                return false;
            }
        }

        private static void ReleaseCrossProcessMutex()
        {
            try
            {
                Mutex mutex;
                lock (MutexGate) { mutex = _mutex; }
                if (mutex != null) mutex.ReleaseMutex();
            }
            catch { }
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
