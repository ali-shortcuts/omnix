using System;
using System.IO;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Logging
{
    /// <summary>
    /// Absolute per-user data roots. Environment.GetFolderPath can return
    /// an empty string when the Windows profile/AppData redirection is
    /// broken; Path.Combine("", "OMNIX") is then RELATIVE, so settings,
    /// logs, history and learning would be created under Office's current
    /// directory (often the user's Documents folder), split per launch
    /// folder, and survive uninstall because no sweep knows that path.
    /// Resolution therefore falls back special-folder -> environment
    /// variable -> %USERPROFILE%\AppData\... -> temp -> install folder,
    /// and never returns a relative path. The temp/install fallbacks are
    /// both inside trees the uninstaller already sweeps completely.
    /// </summary>
    public static class OmnixDataPaths
    {
        public static string LocalOmnixDir
        {
            get
            {
                return Join(ResolveAppData(
                    SafeSpecialFolder(Environment.SpecialFolder.LocalApplicationData),
                    SafeEnv("LOCALAPPDATA"), SafeEnv("USERPROFILE"),
                    "Local", null), "OMNIX");
            }
        }

        public static string RoamingOmnixDir
        {
            get
            {
                // Roaming unavailable: local OMNIX tree (swept on
                // uninstall) beats a relative path under Office's cwd.
                return Join(ResolveAppData(
                    SafeSpecialFolder(Environment.SpecialFolder.ApplicationData),
                    SafeEnv("APPDATA"), SafeEnv("USERPROFILE"),
                    "Roaming", LocalOmnixDir), "OMNIX");
            }
        }

        private static string SafeSpecialFolder(Environment.SpecialFolder folder)
        {
            try { return Environment.GetFolderPath(folder); }
            catch { return null; }
        }

        private static string SafeEnv(string name)
        {
            try { return Environment.GetEnvironmentVariable(name); }
            catch { return null; }
        }

        /// <summary>Pure resolution core (unit-tested): first rooted
        /// candidate wins; <paramref name="lastResort"/> is an already
        /// absolute OMNIX directory or null.</summary>
        internal static string ResolveAppData(string specialFolder,
            string envValue, string userProfile, string appDataLeaf,
            string lastResort)
        {
            // IsRooted tolerates surrounding quotes (a quoted
            // LOCALAPPDATA is still rooted); the resolved path must
            // not keep them -- a literal quote cannot exist in a
            // Windows path, so every write under it would fail.
            if (IsRooted(specialFolder)) return Unquote(specialFolder);
            if (IsRooted(envValue)) return Unquote(envValue);
            if (IsRooted(userProfile))
                return Join(Join(Unquote(userProfile), "AppData"), appDataLeaf);
            if (IsRooted(lastResort))
            {
                // lastResort already ends in \OMNIX; strip that whole
                // segment so the caller's Join(..., "OMNIX") does not
                // double it. A folder merely ending in the letters
                // OMNIX (MyOMNIX) is not the OMNIX segment.
                string trimmed = lastResort.Trim().Trim('"')
                    .TrimEnd('\\', '/');
                if (trimmed.EndsWith("\\OMNIX",
                        StringComparison.OrdinalIgnoreCase) ||
                    trimmed.EndsWith("/OMNIX",
                        StringComparison.OrdinalIgnoreCase))
                    return trimmed.Substring(0,
                        trimmed.Length - "OMNIX".Length)
                        .TrimEnd('\\', '/');
                return trimmed;
            }
            string temp = null;
            try { temp = Path.GetTempPath(); } catch { }
            if (IsRooted(temp)) return temp.Trim();
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                if (IsRooted(baseDir)) return baseDir.Trim();
            }
            catch { }
            // Practically unreachable on Windows; still absolute.
            return Path.DirectorySeparatorChar.ToString();
        }

        private static string Unquote(string path)
        {
            return (path ?? "").Trim().Trim('"').Trim();
        }

        internal static bool IsRooted(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string p = path.Trim().Trim('"');
            if (Path.IsPathRooted(p)) return true;
            // Windows forms must count as rooted even when this code is
            // unit-tested on a non-Windows OS.
            if (p.Length >= 3 && char.IsLetter(p[0]) && p[1] == ':' &&
                (p[2] == '\\' || p[2] == '/')) return true;
            if (p.StartsWith("\\\\", StringComparison.Ordinal)) return true;
            return false;
        }

        internal static string Join(string baseDir, string leaf)
        {
            if (string.IsNullOrEmpty(baseDir)) return leaf;
            // Keep Windows-style bases Windows-style (tests on Linux and
            // UNC/drive bases alike); Path.Combine would mix separators.
            if (baseDir.IndexOf('\\') >= 0 || baseDir.EndsWith(":", StringComparison.Ordinal))
                return baseDir.TrimEnd('\\', '/') + "\\" + leaf;
            return Path.Combine(baseDir, leaf);
        }
    }

    /// <summary>
    /// Layer 9 (Diagnostics): local file logger.
    /// Logs live in %LOCALAPPDATA%\OMNIX\logs\*.log and rotate at ~5 MB.
    /// NEVER log API keys or protected document content (Ironclad Rule 6).
    /// All writes go through LogFileWriter: disk-full, locked files and
    /// cross-process rotation races drop the line, never throw into Office.
    /// </summary>
    public static class Logger
    {
        private static readonly object Gate = new object();
        // Cap before redaction: a multi-megabyte provider body/stack in
        // one log call must not run 25 regex passes over all of it on
        // the Office UI thread. Rotation caps file size, not line cost.
        internal const int MaxLogLineChars = 20000;
        private static string _baseDir;
        private static bool _baseDirOverridden;
        private static string _defaultBaseDir;

        // Sink-failure accounting (monitor backlog): a dropped log
        // line used to vanish with no visible trace -- TryAppend
        // returned false and every caller ignored it, so the sendable
        // report could look complete while whole streams were lost
        // to a full disk / read-only folder. Counting must never log
        // (that would recurse into the failing sink) and never throw:
        // plain locked counters, surfaced in BuildSendableReport and
        // the monitor self-check.
        private static readonly object SinkGate = new object();
        private static long _sinkFailures;
        private static readonly System.Collections.Generic.Dictionary<string, long>
            _sinkFailuresByStream =
            new System.Collections.Generic.Dictionary<string, long>();
        private static string _lastSinkFailureStream = "";
        private static string _lastSinkFailureReason = "";
        private static string _lastSinkFailureUtc = "";

        internal static long SinkFailureCount
        {
            get { lock (SinkGate) return _sinkFailures; }
        }

        internal static void NoteSinkFailure(string stream, string reason)
        {
            try
            {
                string key = SafeStreamName(stream);
                lock (SinkGate)
                {
                    _sinkFailures++;
                    long count;
                    if (!_sinkFailuresByStream.TryGetValue(key, out count)
                        && _sinkFailuresByStream.Count >= 64)
                        key = "other";
                    _sinkFailuresByStream.TryGetValue(key, out count);
                    _sinkFailuresByStream[key] = count + 1;
                    _lastSinkFailureStream = key;
                    // Reason is a fixed internal token by contract;
                    // sanitize anyway so a future caller cannot put
                    // a secret/path into the sendable snapshot.
                    _lastSinkFailureReason =
                        string.IsNullOrEmpty(reason)
                            ? "" : SafeStreamName(reason);
                    _lastSinkFailureUtc =
                        BugMonitor.FormatUtc(BugMonitor.MonotonicUtcNow());
                }
            }
            catch { /* accounting must never crash the add-in */ }
        }

        /// <summary>Session sink-failure snapshot for the sendable
        /// report: total, per-stream breakdown, last failure.</summary>
        internal static Newtonsoft.Json.Linq.JObject SinkFailureSnapshot()
        {
            lock (SinkGate)
            {
                var byStream = new Newtonsoft.Json.Linq.JObject();
                foreach (var pair in _sinkFailuresByStream)
                    byStream[pair.Key] = pair.Value;
                return new Newtonsoft.Json.Linq.JObject
                {
                    ["total"] = _sinkFailures,
                    ["byStream"] = byStream,
                    ["lastStream"] = _lastSinkFailureStream,
                    ["lastReason"] = _lastSinkFailureReason,
                    ["lastUtc"] = _lastSinkFailureUtc,
                    ["scope"] = "session"
                };
            }
        }

        // Tests point Logger at a temp/blocked folder, mirroring
        // BugMonitor.OverrideLogsDir. Production never sets this.
        internal static string OverrideBaseDir
        {
            // Getter returns only an actual override (null
            // when canonical), so save/restore in tests
            // cannot pin the cached default as an override
            // and split Logger from BugMonitor.LogsDir.
            get
            {
                lock (Gate)
                    return _baseDirOverridden ? _baseDir : null;
            }
            set { lock (Gate) { _baseDir = value; _baseDirOverridden = value != null; } }
        }

        /// <summary>Set once by the host add-in (Excel/Word/PowerPoint + Office version)
        /// so structured error records carry their context.</summary>
        public static string HostName = "";
        public static string OfficeVersion = "";

        public static string BaseDir
        {
            get
            {
                if (_baseDir == null)
                    _baseDir = OmnixDataPaths.LocalOmnixDir;
                return _baseDir;
            }
        }

        // Single root: Logger and BugMonitor used different roots
        // (cached BaseDir vs OmnixDataPaths/override), splitting
        // evidence across folders. BugMonitor.LogsDir is canonical.
        public static string LogsDir
        {
            get
            {
                lock (Gate)
                {
                    if (_baseDir != null && _baseDirOverridden)
                        return Path.Combine(_baseDir, "logs");
                    // mon1337 crash: lanes that set the raw
                    // _baseDir field by reflection bypassed
                    // the override flag, so the journal went
                    // to BugMonitor.LogsDir while the reader
                    // looked under the pointed folder and
                    // the whole suite died FileNotFound.
                    // A non-default _baseDir is an override
                    // however it was set; the cached default
                    // (BaseDir getter) stays canonical.
                    if (_baseDir != null)
                    {
                        if (_defaultBaseDir == null)
                            _defaultBaseDir =
                                OmnixDataPaths.LocalOmnixDir;
                        if (!string.Equals(_baseDir,
                                _defaultBaseDir,
                                StringComparison.Ordinal))
                            return Path.Combine(_baseDir,
                                "logs");
                    }
                }
                return BugMonitor.LogsDir;
            }
        }

        public static string InstallLogPath { get { return Path.Combine(LogsDir, "install-debug.log"); } }

        public static void Startup(string message)
        {
            Write("startup-debug", message);
            // Flight recorder: static-ctor, VSTO startup, ribbon, pane and
            // shutdown milestones land in omnix-bugs.json even when the
            // add-in later fails to load far enough to show the pane.
            try
            {
                if (!BugMonitor.RecordLifecycle("startup", message, HostName, OfficeVersion))
                    NoteSinkFailure("bug-monitor", "record_failed");
            }
            catch { NoteSinkFailure("bug-monitor", "record_threw"); }
        }
        public static void Ui(string message)
        {
            Write("ui-debug", message);
            try
            {
                if (!BugMonitor.RecordStructured(
                    BugMonitor.ContainsFatal(message) ? "fatal"
                    : BugMonitor.ContainsRealFailure(message)
                        ? "warning" : "info",
                    "ui", "ui_log",
                    "recorded", message, null, 0, null,
                    HostName, OfficeVersion,
                    BugMonitor.CurrentTraceId, true))
                    NoteSinkFailure("bug-monitor", "record_failed");
            }
            catch { NoteSinkFailure("bug-monitor", "record_threw"); }
        }
        public static void Gateway(string message)
        {
            Write("gateway-debug", message);
            try
            {
                if (!BugMonitor.RecordStructured(
                    BugMonitor.ContainsFatal(message) ? "fatal"
                    : BugMonitor.ContainsRealFailure(message)
                        ? "warning" : "info",
                    "provider", "gateway_log",
                    "recorded", message, null, 0, null,
                    HostName, OfficeVersion,
                    BugMonitor.CurrentTraceId, true))
                    NoteSinkFailure("bug-monitor", "record_failed");
            }
            catch { NoteSinkFailure("bug-monitor", "record_threw"); }
        }
        // Bool so the journal can record a sink failure instead
        // of assuming every sink landed (multi-sink honesty).
        public static bool RuntimeJourney(string message)
        {
            return WriteCore("runtime-journey", message);
        }
        public static bool RuntimeEventJson(string json)
        {
            return WriteRawJsonLine("runtime-events", json);
        }
        public static void Install(string message)
        {
            Write("install-debug", message);
            try
            {
                if (!BugMonitor.RecordStructured(
                    BugMonitor.ContainsFatal(message) ? "fatal"
                    : BugMonitor.ContainsRealFailure(message)
                        ? "warning" : "info",
                    "install", "install_log",
                    "recorded", message, null, 0, null,
                    HostName, OfficeVersion,
                    BugMonitor.CurrentTraceId, true))
                    NoteSinkFailure("bug-monitor", "record_failed");
            }
            catch { NoteSinkFailure("bug-monitor", "record_threw"); }
        }
        public static void Error(string source, string message, Exception ex)
        {
            // Flatten the inner chain (bounded): only the outer
            // exception was recorded, losing the root cause that
            // usually lives in InnerException/AggregateException.
            string innerText = "";
            if (ex != null)
            {
                var queue = new System.Collections.Generic.Queue<Exception>();
                if (ex.InnerException != null)
                    queue.Enqueue(ex.InnerException);
                var agg = ex as AggregateException;
                if (agg != null)
                    foreach (Exception child in agg.InnerExceptions)
                        if (child != ex.InnerException)
                            queue.Enqueue(child);
                int shown = 0;
                while (queue.Count > 0 && shown < 5)
                {
                    Exception inner = queue.Dequeue();
                    innerText += " | inner: " + inner.GetType().Name +
                        ": " + inner.Message;
                    shown++;
                    var childAgg = inner as AggregateException;
                    if (childAgg != null)
                        foreach (Exception child in childAgg.InnerExceptions)
                            queue.Enqueue(child);
                    else if (inner.InnerException != null)
                        queue.Enqueue(inner.InnerException);
                }
                if (queue.Count > 0) innerText += " | inner: ...";
            }
            Write(source, message + (ex == null ? "" : " | " + ex.GetType().Name + ": " + ex.Message + innerText + " | stack: " + ex.StackTrace));
            // Structured, export-redacted error record for Diagnostics/export.
            try
            {
                string line = LogRedactor.StructuredError(HostName, OfficeVersion, source,
                    ex == null ? "" : ex.GetType().FullName,
                    ex == null ? 0 : ex.HResult,
                    (message ?? "") + (ex == null ? "" : " | " + ex.Message + innerText),
                    ex == null ? "" : ex.StackTrace);
                bool appended;
                lock (Gate)
                    appended = LogFileWriter.TryAppend(
                        Path.Combine(LogsDir, "errors.jsonl"),
                        line + Environment.NewLine);
                if (!appended)
                    NoteSinkFailure("errors", "append_failed");
            }
            catch { NoteSinkFailure("errors", "append_threw"); }
            // Canonical sendable bug file (valid JSON, categorized,
            // fingerprinted, with breadcrumbs + environment snapshot).
            try
            {
                if (!BugMonitor.RecordError(source, message, ex, HostName, OfficeVersion))
                    NoteSinkFailure("bug-monitor", "record_failed");
            }
            catch { NoteSinkFailure("bug-monitor", "record_threw"); }
        }

        /// <summary>Last structured errors, newest first, for the Diagnostics
        /// UI/export. Lines are export-redacted again on read so records
        /// written by older builds cannot leak a URL host+path.</summary>
        public static System.Collections.Generic.List<string> RecentErrors(int max)
        {
            Newtonsoft.Json.Linq.JObject ignored;
            return RecentErrors(max, out ignored);
        }

        /// <summary>RecentErrors plus an honest completeness
        /// signal: the plain list could not distinguish "these are
        /// all the errors" from "capped at max / older generations
        /// unread / malformed lines skipped / tail window cut", so
        /// a truncated view read as the whole history.</summary>
        internal static System.Collections.Generic.List<string>
            RecentErrors(int max,
                out Newtonsoft.Json.Linq.JObject meta)
        {
            return RecentErrors(max, out meta, LogsDir);
        }

        // Explicit logs dir: the bug-report export reads every
        // section from BugMonitor.LogsDir; reading errors from a
        // different root would mix two histories.
        internal static System.Collections.Generic.List<string>
            RecentErrors(int max,
                out Newtonsoft.Json.Linq.JObject meta,
                string logsDir)
        {
            var result = new System.Collections.Generic.List<string>();
            int malformedSkipped = 0;
            int generationsScanned = 0;
            int generationsNotScanned = 0;
            bool tailWindowTruncated = false;
            bool possiblyMore = false;
            bool readError = false;
            int missingGenerations = 0;
            int highestPresent = -1;
            int overflowValid = 0;
            bool maxCapped = max > 1000;
            int requestedMax = max;
            if (max > 1000) max = 1000;
            if (max > 0)
            {
            try
            {
                // Newest first ACROSS rotation generations: reading
                // only the current file returned almost nothing
                // right after a rotation, exactly when the errors
                // that caused it mattered. Each returned line is a
                // valid JSON object: a crash-truncated tail line
                // (partial append) is skipped, never handed to the
                // UI/export as if it were a structured record. (Not
                // sink-counted here: re-reading the same line would
                // recount it; export meta counts malformed lines.)
                string basePath = Path.Combine(logsDir, "errors.jsonl");
                for (int generation = 0;
                     generation <= LogRedactor.KeepBackups;
                     generation++)
                {
                    string path = generation == 0
                        ? basePath
                        : LogRedactor.BackupName(basePath, generation);
                    if (!File.Exists(path)) continue;
                    highestPresent = generation;
                    if (result.Count >= max)
                    {
                        generationsNotScanned++;
                        possiblyMore = true;
                        continue;
                    }
                    generationsScanned++;
                    try
                    {
                    var lines = new System.Collections.Generic.List<string>();
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                               FileShare.ReadWrite | FileShare.Delete))
                    {
                        // Bounded tail read: rotation normally caps
                        // this file, but a failed rotation must not
                        // make RecentErrors allocate an unbounded
                        // log inside Office.
                        const long tailBytes = 1024 * 1024;
                        bool partialFirstLine = stream.Length > tailBytes;
                        if (partialFirstLine)
                        {
                            tailWindowTruncated = true;
                            stream.Seek(-tailBytes, SeekOrigin.End);
                        }
                        using (var reader = new StreamReader(stream, Encoding.UTF8))
                        {
                            string line;
                            bool first = true;
                            while ((line = reader.ReadLine()) != null)
                            {
                                if (first && partialFirstLine) { first = false; continue; }
                                first = false;
                                lines.Add(line);
                            }
                        }
                    }
                    for (int i = lines.Count - 1; i >= 0; i--)
                    {
                        if (string.IsNullOrWhiteSpace(lines[i]))
                            continue;
                        try
                        {
                            Newtonsoft.Json.Linq.JObject.Parse(lines[i]);
                        }
                        catch { malformedSkipped++; continue; }
                        if (result.Count >= max)
                        {
                            // Count (don't just flag) valid errors
                            // beyond the cap within scanned
                            // generations: totalKnown stays exact
                            // instead of "possibly more".
                            overflowValid++;
                            possiblyMore = true;
                            continue;
                        }
                        // Structured, not plain-text: re-redacting
                        // serialized JSON let multi-word password /
                        // Digest patterns eat closing quotes and
                        // trailing fields, returning invalid JSON.
                        result.Add(RedactJsonLine(lines[i], true));
                    }
                    }
                    catch
                    {
                        // One locked generation must not abort
                        // the older ones.
                        readError = true;
                        NoteSinkFailure("errors", "read_failed");
                    }
                }
                for (int g = 0; g < highestPresent; g++)
                {
                    string p = g == 0 ? basePath
                        : LogRedactor.BackupName(basePath, g);
                    if (!File.Exists(p)) missingGenerations++;
                }
            }
            catch
            {
                readError = true;
                NoteSinkFailure("errors", "read_failed");
            }
            }
            meta = new Newtonsoft.Json.Linq.JObject
            {
                ["requestedMax"] = requestedMax,
                ["included"] = result.Count,
                ["totalKnown"] = result.Count + overflowValid,
                ["totalKnownIsFloor"] =
                    generationsNotScanned > 0 || readError ||
                    tailWindowTruncated ||
                    missingGenerations > 0,
                ["overflowValid"] = overflowValid,
                ["maxCapped"] = maxCapped,
                ["possiblyMore"] = possiblyMore,
                ["malformedSkipped"] = malformedSkipped,
                ["generationsScanned"] = generationsScanned,
                ["generationsNotScanned"] = generationsNotScanned,
                ["tailWindowTruncated"] = tailWindowTruncated,
                ["readError"] = readError,
                ["missingGenerations"] = missingGenerations,
                // A missing interior generation is a hole in
                // history: the scan of present files may be
                // complete, the history is not.
                ["scanComplete"] = !possiblyMore &&
                    generationsNotScanned == 0 && !readError &&
                    !tailWindowTruncated &&
                    missingGenerations == 0,
                ["malformedSkippedIsFloor"] = possiblyMore ||
                    generationsNotScanned > 0 || readError ||
                    tailWindowTruncated ||
                    missingGenerations > 0,
                ["truncated"] = possiblyMore ||
                    tailWindowTruncated || readError ||
                    generationsNotScanned > 0 ||
                    missingGenerations > 0
            };
            return result;
        }

        private static string Cap(string text)
        {
            return Cap(text, MaxLogLineChars);
        }

        private static string Cap(string text, int maxChars)
        {
            if (text == null) return "";
            if (text.Length <= maxChars) return text;
            string cut = text.Substring(0, maxChars);
            if (cut.Length > 0 &&
                char.IsHighSurrogate(cut[cut.Length - 1]))
                cut = cut.Substring(0, cut.Length - 1);
            return cut + "...[truncated]";
        }

        /// <summary>Redact, then cap. Capping first (the old order) cut
        /// the text at MaxLogLineChars before redaction: a registered
        /// secret straddling that cut no longer matched whole, and its
        /// kept prefix reached the log in clear. Redact a bounded
        /// headroom window instead (headroom exceeds the longest
        /// registered secret, percent-encoded), then cap the result.</summary>
        internal static string RedactCapped(string text)
        {
            return RedactCapped(text, MaxLogLineChars);
        }

        internal static string RedactCapped(string text, int maxChars)
        {
            if (text == null) return "";
            bool windowTruncated;
            string result = Cap(RedactWindowed(text, maxChars,
                LogRedactor.Redact, out windowTruncated), maxChars);
            // Shrink-redaction under the cap hid the lost tail:
            // the line looked complete (SafeDetail fix, Logger).
            if (windowTruncated &&
                result.IndexOf("[truncated]",
                    StringComparison.Ordinal) < 0)
                result += " ...[truncated]";
            return result;
        }

        internal static string RedactCappedExport(string text,
            int maxChars)
        {
            if (text == null) return "";
            bool windowTruncated;
            string result = Cap(RedactWindowed(text, maxChars,
                LogRedactor.RedactForExport,
                out windowTruncated), maxChars);
            if (windowTruncated &&
                result.IndexOf("[truncated]",
                    StringComparison.Ordinal) < 0)
                result += " ...[truncated]";
            return result;
        }

        /// <summary>Redact a bounded window, extending it while
        /// redaction SHRINKS the window below the cap: shrinkable
        /// filler (repeated secrets -> placeholders) pulled a
        /// boundary-straddling secret's clear prefix into the
        /// kept region, where the partial secret matched nothing.
        /// Doubling extension bounds re-redaction cost; the loop
        /// ends when the redacted window exceeds the cap (cap
        /// then cuts inside fully-redacted text) or the whole
        /// text has been redacted.</summary>
        internal static string RedactWindowed(string text,
            int maxChars, Func<string, string> redact)
        {
            bool ignored;
            return RedactWindowed(text, maxChars, redact,
                out ignored);
        }

        // windowTruncated: the bounded window never covered the
        // whole input, so a tail beyond it vanished even when
        // shrink-redaction brought the result under the cap --
        // callers recording evidence must flag that loss.
        internal static string RedactWindowed(string text,
            int maxChars, Func<string, string> redact,
            out bool windowTruncated)
        {
            windowTruncated = false;
            if (text == null) return "";
            long windowSize = (long)maxChars + 16384;
            // Bounded extension: shrinkable filler (cookie: +
            // 20MB) re-ran all patterns over doubling windows
            // to the full input on the caller thread.
            long windowCap = (long)maxChars + 16384 + 262144;
            while (true)
            {
                string window = text.Length <= windowSize
                    ? text
                    : text.Substring(0, (int)windowSize);
                string redacted = redact(window);
                if (window.Length >= text.Length ||
                    redacted.Length > maxChars ||
                    windowSize >= windowCap)
                {
                    windowTruncated =
                        window.Length < text.Length;
                    return redacted;
                }
                windowSize = Math.Min(windowSize * 2, windowCap);
            }
        }

        private static string SafeStreamName(string streamName)
        {
            // Stream name becomes a file name and a report key: a
            // secret-shaped source (Logger.Error(source,...)) must
            // not land on disk as the log's own name.
            if (LogRedactor.ContainsSecretShape(streamName))
                return "redacted";
            var sb = new StringBuilder();
            foreach (char c in (streamName ?? ""))
            {
                if (sb.Length >= 40) break;
                sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '-');
            }
            string name = sb.ToString().Trim('-');
            return name.Length == 0 ? "omnix" : name;
        }

        public static void Write(string streamName, string message)
        {
            WriteCore(streamName, message);
        }

        internal static bool WriteCore(string streamName, string message)
        {
            try
            {
                DateTime utc = BugMonitor.MonotonicUtcNow();
                var line = new StringBuilder();
                line.Append(BugMonitor.FormatUtc(utc))
                    .Append(" local=").Append(BugMonitor.FormatLocal(utc))
                    .Append(" [").Append(Thread.CurrentThread.ManagedThreadId)
                    .Append("] ")
                    .Append(LogRedactor.ReplaceLiteral(LogRedactor.ReplaceLiteral(RedactCapped(message), "\r", "\\r"), "\n", "\\n")).Append(Environment.NewLine);
                bool appended;
                lock (Gate)
                    appended = LogFileWriter.TryAppend(
                        Path.Combine(LogsDir, SafeStreamName(streamName) + ".log"),
                        line.ToString());
                if (!appended)
                    NoteSinkFailure(streamName, "append_failed");
                return appended;
            }
            catch
            {
                NoteSinkFailure(streamName, "append_threw");
                return false;
            }
        }

        // Rich chat particles are up to 32000 chars of text plus
        // envelope; the old 20000-char Cap sliced the JSON mid-string
        // and appended "...[truncated]", so runtime-events.jsonl
        // silently held invalid JSON exactly for the longest (most
        // diagnostic) events. Oversize now becomes a valid marker.
        internal const int MaxJsonLineChars = 65536;

        private static bool WriteRawJsonLine(string streamName, string json)
        {
            try
            {
                string line = json ?? "{}";
                // Size first: fully parsing/redacting an oversize
                // line only to discard it for a marker wasted
                // the caller thread on megabytes.
                if (line.Length > MaxJsonLineChars)
                {
                    string marker = OversizeJsonMarker(line);
                    lock (Gate)
                        return LogFileWriter.TryAppend(
                            Path.Combine(LogsDir,
                                SafeStreamName(streamName) +
                                ".jsonl"),
                            marker + Environment.NewLine);
                }
                // Structured redaction: re-redacting the
                // SERIALIZED line as plain text let the Digest
                // pattern eat everything after 'Digest' —
                // closing quote, trailing fields, final brace —
                // producing invalid JSONL. Redact string values
                // in the parsed tree and re-serialize instead.
                string redacted = RedactJsonLine(line, false);
                if (redacted.Length > MaxJsonLineChars ||
                    redacted.EndsWith("...[truncated]",
                        StringComparison.Ordinal))
                {
                    var marker = new Newtonsoft.Json.Linq.JObject
                    {
                        ["truncated"] = true,
                        ["originalChars"] = line.Length
                    };
                    try
                    {
                        var parsed = Newtonsoft.Json.Linq.JObject
                            .Parse(line);
                        foreach (string field in new[]
                        {
                            "seq", "seqSpace", "severity", "sessionId",
                            "tsUtc", "traceId", "category", "event",
                            "operation", "status", "durationMs",
                            "outcome", "host", "provider", "model",
                    "originalChars", "truncated"
                        })
                            if (parsed[field] != null &&
                                marker[field] == null)
                                marker[field] =
                                    parsed[field].DeepClone();
                        marker["truncated"] = true;
                        marker["originalChars"] = line.Length;
                    }
                    catch { /* identity unreadable: marker alone */ }
                    redacted = RedactJsonLine(marker.ToString(
                        Newtonsoft.Json.Formatting.None), false);
                }
                bool appended;
                lock (Gate)
                    appended = LogFileWriter.TryAppend(
                        Path.Combine(LogsDir, SafeStreamName(streamName) + ".jsonl"),
                        redacted + Environment.NewLine);
                if (!appended)
                    NoteSinkFailure(streamName, "append_failed");
                return appended;
            }
            catch
            {
                NoteSinkFailure(streamName, "append_threw");
                return false;
            }
        }

        // Oversize marker with identity from PARSED top-level
        // properties only (seq/event/trace/session/host/...):
        // identity inside chat text must not forge the marker.
        private static string OversizeJsonMarker(string line)
        {
            var marker = new Newtonsoft.Json.Linq.JObject
            {
                ["truncated"] = true,
                ["originalChars"] = (line ?? "").Length
            };
            try
            {
                var parsed = Newtonsoft.Json.Linq.JObject
                    .Parse(line ?? "");
                foreach (string field in new[]
                {
                    "seq", "seqSpace", "severity", "sessionId",
                    "tsUtc", "traceId", "category", "event",
                    "operation", "status", "durationMs",
                    "outcome", "host", "provider", "model",
                    "originalChars", "truncated"
                })
                    if (parsed[field] != null &&
                        marker[field] == null)
                        marker[field] =
                            parsed[field].DeepClone();
                marker["truncated"] = true;
                marker["originalChars"] = (line ?? "").Length;
            }
            catch { /* identity unreadable: marker alone */ }
            return RedactJsonLine(marker.ToString(
                Newtonsoft.Json.Formatting.None), false);
        }

        internal static string RedactJsonLine(string line,
            bool exportGrade)
        {
            try
            {
                // DateParseHandling.None: default parsing
                // rewrote date-shaped strings ("2026-12-24"
                // became a midnight timestamp, offsets were
                // re-serialized machine-local), altering the
                // recorded evidence.
                JToken token;
                using (var reader = new JsonTextReader(
                    new StringReader(line)))
                {
                    reader.DateParseHandling =
                        DateParseHandling.None;
                    token = JToken.Load(reader);
                }
                RedactJsonToken(token, null, false, exportGrade);
                return token.ToString(Formatting.None);
            }
            catch
            {
                // Invalid JSON kept its newlines: a forged second
                // physical line (fake request_complete) landed in
                // runtime-events.jsonl. Emit a valid marker with
                // the redacted text as ONE escaped string field.
                string text = LogRedactor.ReplaceLiteral(
                    LogRedactor.ReplaceLiteral(exportGrade
                        ? Logger.RedactCappedExport(line, 4000)
                        : RedactCapped(line, 4000),
                        "\r", "\\r"), "\n", "\\n");
                return new JObject
                {
                    ["event"] = "invalid_json_line",
                    ["status"] = "malformed",
                    ["originalChars"] = (line ?? "").Length,
                    ["text"] = text
                }.ToString(Formatting.None);
            }
        }

        private static bool IsTokenShapedName(string name)
        {
            if (name == null) return false;
            // Separator-bearing secrets (AbCd1234-EfGh5678_IjKl)
            // rejected by the bare-alnum check leaked as names.
            string stripped = name.Replace("-", "")
                .Replace("_", "").Replace(".", "");
            if (stripped.Length < 16) return false;
            bool digit = false, upper = false, lower = false;
            foreach (char c in stripped)
            {
                if (char.IsDigit(c)) digit = true;
                else if (char.IsUpper(c)) upper = true;
                else if (char.IsLower(c)) lower = true;
                else return false;
            }
            return digit && upper && lower;
        }

        private static bool IsSensitiveJsonKey(string key)
        {
            string raw = key ?? "";
            // Dotted/slashed names (api.key, access/token) are
            // the same credential names compacted. Whitespace
            // inside the key ("token\n", "api\tkey") defeated
            // both passes and leaked the value whole: compact
            // to alphanumerics only.
            var compact = new StringBuilder(raw.Length);
            foreach (char c in raw)
                if (char.IsLetterOrDigit(c))
                    compact.Append(char.ToLowerInvariant(c));
            string lower = compact.ToString();
            // Usage diagnostics are not credentials:
            // inputTokens/tokenUsage/sessionDurationMs were
            // redacted whole by substring needles.
            foreach (string allowed in new[]
            {
                "inputtokens", "outputtokens", "totaltokens",
                "tokenusage", "tokensused", "tokenlimit",
                "sessionduration", "sessiondurationms"
                // tokencount NOT allowed here: numeric exemption
                // lives in RedactJsonToken countValue, a string
                // under tokenCount is a credential.
            })
                if (lower == allowed) return false;
            foreach (string needle in new[]
            {
                "apikey", "password", "passwd", "secret",
                "authorization", "cookie", "credential",
                "privatekey", "accesskey", "masterkey",
                "passcode", "seedphrase", "mnemonic",
                "verificationcode", "onetimecode", "resetcode",
                "recoverycode", "activationcode", "authcode",
                "jwt", "dsn", "connectionstring", "signature",
                "tokenvalue", "tokenauth", "authtoken",
                // passphrase/backupCode/totp/clientAssertion
                // passed structured values through unchanged.
                "passphrase", "backupcode", "totp",
                "clientassertion", "assertion",
                // mfaCode/twoFactorCode/securityCode/
                // accessCode one-time codes leaked whole.
                "mfacode", "twofactor", "securitycode",
                "accesscode", "logincode", "smscode",
                "emailcode"
            })
                if (lower.Contains(needle)) return true;
            // Diagnostic token/session metadata, not credentials.
            foreach (string allowed in new[]
            {
                "authprovider", "tokentype", "tokenexpiresat",
                "authattempts", "sessionstartedat", "keyvalue",
                "sessionduration", "sessiondurationms"
            })
                if (lower == allowed) return false;
            // Segment-aware for short needles: shipping (pin),
            // author (auth) and inputTokens (token) are not
            // credentials; authToken/sessionId/pin are.
            var segments = new System.Collections.Generic
                .List<string>();
            var current = new StringBuilder();
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (!char.IsLetterOrDigit(c))
                {
                    if (current.Length > 0)
                    {
                        segments.Add(current.ToString()
                            .ToLowerInvariant());
                        current.Length = 0;
                    }
                    continue;
                }
                if (char.IsUpper(c) && current.Length > 0 &&
                    char.IsLower(raw[i - 1]))
                {
                    segments.Add(current.ToString()
                        .ToLowerInvariant());
                    current.Length = 0;
                }
                current.Append(c);
            }
            if (current.Length > 0)
                segments.Add(current.ToString().ToLowerInvariant());
            foreach (string segment in segments)
                foreach (string needle in new[]
                {
                    "token", "auth", "session", "pwd", "csrf",
                    "seed", "bearer", "otp", "pin", "sid", "key",
                    // Bare "pass" is the connection-string
                    // password name; segment match keeps
                    // "passage"/"passCount" diagnostics safe
                    // (count values exempted in RedactJsonToken).
                    "pass", "totp"
                })
                    if (segment == needle) return true;
            return lower == "key" || lower == "sid";
        }

        private static void RedactJsonToken(JToken token,
            string key, bool sensitiveContext, bool exportGrade)
        {
            // Sensitivity propagates through objects AND arrays
            // ({"credentials":{"value":...}} lost it at the
            // object level), covers numeric scalars
            // ({"api_key":123456789012}), wider names
            // (passwd/auth/session/privateKey), and property
            // NAMES (a secret used as a key leaked verbatim).
            bool sensitive = sensitiveContext ||
                IsSensitiveJsonKey(key);
            // Allowed diagnostic names (authProvider, keyValue)
            // carrying a token-shaped string are secrets wearing
            // a diagnostic name.
            var allowedScalar = token as JValue;
            if (!sensitive && allowedScalar != null &&
                allowedScalar.Type == JTokenType.String &&
                IsTokenShapedName(
                    (string)allowedScalar.Value ?? ""))
            {
                string compactAllowed = (key ?? "")
                    .ToLowerInvariant().Replace("_", "")
                    .Replace("-", "").Replace(".", "")
                    .Replace("/", "");
                if (compactAllowed == "authprovider" ||
                    compactAllowed == "keyvalue" ||
                    compactAllowed == "tokentype")
                    sensitive = true;
            }
            // Own 16-hex sessionId is diagnostic identity;
            // redacting it broke diagnostic session grouping.
            // Monitor join keys are not credentials: a short hex
            // sessionId/traceId must survive so runtime events
            // join to the bug file (truncation marker identity).
            var scalar = token as JValue;
            if (!sensitiveContext && scalar != null &&
                scalar.Type == JTokenType.String &&
                (key == "sessionId" || key == "traceId") &&
                System.Text.RegularExpressions.Regex.IsMatch(
                    (string)scalar.Value ?? "",
                    @"\A[0-9a-fA-F]{8,32}\z"))
                sensitive = false;
            var obj = token as JObject;
            if (obj != null)
            {
                var renames = new System.Collections.Generic
                    .List<JProperty>();
                foreach (JProperty prop in obj.Properties())
                {
                    RedactJsonToken(prop.Value, prop.Name,
                        sensitive, exportGrade);
                    string redactedName = exportGrade
                        ? LogRedactor.RedactForExport(prop.Name)
                        : LogRedactor.Redact(prop.Name);
                    // A token-shaped property NAME (secret used
                    // as key) matches no keyword pattern.
                    if (redactedName == prop.Name &&
                        IsTokenShapedName(prop.Name))
                        redactedName = "<redacted-name>";
                    if (redactedName != prop.Name)
                        renames.Add(prop);
                }
                foreach (JProperty prop in renames)
                {
                    JToken propValue = prop.Value;
                    string name = exportGrade
                        ? LogRedactor.RedactForExport(prop.Name)
                        : LogRedactor.Redact(prop.Name);
                    if (name == prop.Name &&
                        IsTokenShapedName(prop.Name))
                        name = "<redacted-name>";
                    prop.Remove();
                    if (obj[name] == null) obj[name] = propValue;
                    else
                    {
                        // Collision must not drop a field silently.
                        int n = 2;
                        while (obj[name + "#" + n] != null) n++;
                        obj[name + "#" + n] = propValue;
                    }
                }
                return;
            }
            var arr = token as JArray;
            if (arr != null)
            {
                foreach (JToken item in arr)
                    RedactJsonToken(item, key, sensitive,
                        exportGrade);
                return;
            }
            var value = token as JValue;
            if (value == null) return;
            // *Count exemption only for numeric/bool values: a
            // string under apiKeyCount is a credential.
            string compactKey = (key ?? "").ToLowerInvariant()
                .Replace("_", "").Replace("-", "");
            bool countValue = compactKey.EndsWith("count") &&
                (value.Type == JTokenType.Integer ||
                 value.Type == JTokenType.Float ||
                 value.Type == JTokenType.Boolean ||
                 (value.Type == JTokenType.String &&
                  System.Text.RegularExpressions.Regex.IsMatch(
                      (string)value.Value ?? "",
                      @"\A[0-9]{1,18}\z")));
            if (sensitive && !countValue &&
                value.Type != JTokenType.Null &&
                value.Type != JTokenType.Boolean)
            {
                value.Value = "<redacted>";
                return;
            }
            if (value.Type != JTokenType.String) return;
            value.Value = exportGrade
                ? LogRedactor.RedactForExport(
                    (string)value.Value ?? "")
                : LogRedactor.Redact(
                    (string)value.Value ?? "");
        }

        private static string TruncatedJsonMarker(string json)
        {
            // Identity from PARSED top-level properties only: the
            // regex took the first "seq"/"event" anywhere,
            // including inside chat text, and reconciliation
            // joined the forged identity.
            string seq = null, ev = null, trace = null;
            string tsUtc = null, session = null, host = null,
                status = null;
            try
            {
                var obj = (json ?? "").Length > 262144
                    ? null
                    : JToken.Parse(json ?? "") as JObject;
                if (obj != null)
                {
                    if (obj["seq"] != null &&
                        obj["seq"].Type == JTokenType.Integer)
                        seq = obj["seq"].ToString();
                    ev = SafeMarkerToken(obj["event"]);
                    trace = SafeMarkerId(obj["traceId"]);
                    // Identity particles beyond seq/event/trace:
                    // without ts/session/host/status the gap could
                    // not be placed in time or attributed, and
                    // diagnostic collect counted it as malformed.
                    // JObject.Parse converts ISO ts to Date token.
                    string ts = obj["tsUtc"] == null ? null
                        : obj["tsUtc"].Type == JTokenType.Date
                            ? BugMonitor.FormatUtc(
                                ((DateTime)obj["tsUtc"])
                                    .ToUniversalTime())
                            : obj["tsUtc"].Type == JTokenType.String
                                ? (string)obj["tsUtc"] : null;
                    DateTime parsedTs;
                    if (ts != null && DateTime.TryParse(ts,
                            System.Globalization.CultureInfo
                                .InvariantCulture,
                            System.Globalization.DateTimeStyles
                                .RoundtripKind, out parsedTs))
                        tsUtc = BugMonitor.FormatUtc(
                            parsedTs.ToUniversalTime());
                    session = SafeMarkerId(obj["sessionId"]);
                    host = SafeMarkerHost(obj["host"]);
                    status = SafeMarkerToken(obj["status"]);
                }
            }
            catch { }
            var sb = new StringBuilder();
            sb.Append("{\"truncated\":true,\"originalChars\":")
                .Append((json ?? "").Length);
            if (seq != null) sb.Append(",\"seq\":").Append(seq);
            if (ev != null)
                sb.Append(",\"event\":\"").Append(ev).Append("\"");
            if (trace != null)
                sb.Append(",\"traceId\":\"").Append(trace).Append("\"");
            if (tsUtc != null)
                sb.Append(",\"tsUtc\":\"").Append(tsUtc).Append("\"");
            if (session != null)
                sb.Append(",\"sessionId\":\"").Append(session)
                    .Append("\"");
            if (host != null)
                sb.Append(",\"host\":\"").Append(host).Append("\"");
            if (status != null)
                sb.Append(",\"status\":\"").Append(status)
                    .Append("\"");
            sb.Append("}");
            return sb.ToString();
        }

        private static string SafeMarkerToken(JToken token)
        {
            if (token == null ||
                token.Type != JTokenType.String) return null;
            string value = (string)token;
            // Token-shaped secret in event/status copied
            // verbatim into the truncation marker.
            return value != null &&
                System.Text.RegularExpressions.Regex.IsMatch(
                    value, @"\A[A-Za-z0-9_\-]{1,80}\z") &&
                !IsTokenShapedName(value)
                ? value : null;
        }

        private static string SafeMarkerId(JToken token)
        {
            if (token == null ||
                token.Type != JTokenType.String) return null;
            string value = (string)token;
            return value == "no-trace" ||
                value == "installer" ||
                (value != null &&
                 System.Text.RegularExpressions.Regex.IsMatch(
                     value, @"\A[0-9a-f]{16}\z"))
                ? value : null;
        }

        private static string SafeMarkerHost(JToken token)
        {
            if (token == null ||
                token.Type != JTokenType.String) return null;
            string value = (string)token;
            return value == "Excel" || value == "Word" ||
                value == "PowerPoint" || value == "unknown"
                ? value : null;
        }


    }
}
