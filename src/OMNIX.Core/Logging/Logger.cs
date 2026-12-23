using System;
using System.IO;
using System.Text;
using System.Threading;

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

        public static string LogsDir { get { return Path.Combine(BaseDir, "logs"); } }

        public static string InstallLogPath { get { return Path.Combine(LogsDir, "install-debug.log"); } }

        public static void Startup(string message)
        {
            Write("startup-debug", message);
            // Flight recorder: static-ctor, VSTO startup, ribbon, pane and
            // shutdown milestones land in omnix-bugs.json even when the
            // add-in later fails to load far enough to show the pane.
            try { BugMonitor.RecordLifecycle("startup", message, HostName, OfficeVersion); }
            catch { /* logging must never crash the add-in */ }
        }
        public static void Ui(string message)
        {
            Write("ui-debug", message);
            try
            {
                BugMonitor.RecordStructured("info", "ui", "ui_log",
                    "recorded", message, null, 0, null,
                    HostName, OfficeVersion,
                    BugMonitor.CurrentTraceId, true);
            }
            catch { }
        }
        public static void Gateway(string message)
        {
            Write("gateway-debug", message);
            try
            {
                BugMonitor.RecordStructured("info", "provider", "gateway_log",
                    "recorded", message, null, 0, null,
                    HostName, OfficeVersion,
                    BugMonitor.CurrentTraceId, true);
            }
            catch { }
        }
        public static void RuntimeJourney(string message) { Write("runtime-journey", message); }
        public static void RuntimeEventJson(string json) { WriteRawJsonLine("runtime-events", json); }
        public static void Install(string message)
        {
            Write("install-debug", message);
            try
            {
                BugMonitor.RecordStructured("info", "install", "install_log",
                    "recorded", message, null, 0, null,
                    HostName, OfficeVersion,
                    BugMonitor.CurrentTraceId, true);
            }
            catch { }
        }
        public static void Error(string source, string message, Exception ex)
        {
            Write(source, message + (ex == null ? "" : " | " + ex.GetType().Name + ": " + ex.Message + " | stack: " + ex.StackTrace));
            // Structured, export-redacted error record for Diagnostics/export.
            try
            {
                string line = LogRedactor.StructuredError(HostName, OfficeVersion, source,
                    ex == null ? "" : ex.GetType().FullName,
                    ex == null ? 0 : ex.HResult,
                    (message ?? "") + (ex == null ? "" : " | " + ex.Message),
                    ex == null ? "" : ex.StackTrace);
                lock (Gate)
                    LogFileWriter.TryAppend(Path.Combine(LogsDir, "errors.jsonl"),
                        line + Environment.NewLine);
            }
            catch { }
            // Canonical sendable bug file (valid JSON, categorized,
            // fingerprinted, with breadcrumbs + environment snapshot).
            try { BugMonitor.RecordError(source, message, ex, HostName, OfficeVersion); }
            catch { /* logging must never crash the add-in */ }
        }

        /// <summary>Last structured errors, newest first, for the Diagnostics
        /// UI/export. Lines are export-redacted again on read so records
        /// written by older builds cannot leak a URL host+path.</summary>
        public static System.Collections.Generic.List<string> RecentErrors(int max)
        {
            var result = new System.Collections.Generic.List<string>();
            try
            {
                string path = Path.Combine(LogsDir, "errors.jsonl");
                if (!File.Exists(path)) return result;
                string[] lines;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                {
                    // Bounded tail read: rotation normally caps this file,
                    // but a failed rotation must not make RecentErrors
                    // allocate an unbounded log inside Office.
                    const long tailBytes = 1024 * 1024;
                    bool partialFirstLine = stream.Length > tailBytes;
                    if (partialFirstLine) stream.Seek(-tailBytes, SeekOrigin.End);
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        var all = new System.Collections.Generic.List<string>();
                        string line;
                        bool first = true;
                        while ((line = reader.ReadLine()) != null)
                        {
                            if (first && partialFirstLine) { first = false; continue; }
                            first = false;
                            all.Add(line);
                        }
                        lines = all.ToArray();
                    }
                }
                for (int i = lines.Length - 1; i >= 0 && result.Count < max; i--)
                    if (!string.IsNullOrWhiteSpace(lines[i]))
                        result.Add(LogRedactor.RedactForExport(lines[i]));
            }
            catch { }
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
            string window = text.Length <= maxChars + 16384
                ? text
                : text.Substring(0, maxChars + 16384);
            return Cap(LogRedactor.Redact(window), maxChars);
        }

        private static string SafeStreamName(string streamName)
        {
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
            try
            {
                DateTime utc = BugMonitor.MonotonicUtcNow();
                var line = new StringBuilder();
                line.Append(BugMonitor.FormatUtc(utc))
                    .Append(" local=").Append(BugMonitor.FormatLocal(utc))
                    .Append(" [").Append(Thread.CurrentThread.ManagedThreadId)
                    .Append("] ")
                    .Append(RedactCapped(message)).Append(Environment.NewLine);
                lock (Gate)
                    LogFileWriter.TryAppend(Path.Combine(LogsDir, SafeStreamName(streamName) + ".log"),
                        line.ToString());
            }
            catch
            {
                // Logging must never crash the add-in.
            }
        }

        // Rich chat particles are up to 32000 chars of text plus
        // envelope; the old 20000-char Cap sliced the JSON mid-string
        // and appended "...[truncated]", so runtime-events.jsonl
        // silently held invalid JSON exactly for the longest (most
        // diagnostic) events. Oversize now becomes a valid marker.
        internal const int MaxJsonLineChars = 65536;

        private static void WriteRawJsonLine(string streamName, string json)
        {
            try
            {
                string line = json ?? "{}";
                if (line.Length > MaxJsonLineChars)
                    line = "{\"truncated\":true,\"originalChars\":" +
                        line.Length + "}";
                lock (Gate)
                    LogFileWriter.TryAppend(Path.Combine(LogsDir, SafeStreamName(streamName) + ".jsonl"),
                        // Cap at the JSON limit, not the 20k log-line
                        // cap: RedactCapped(line) sliced 20k-64k rich
                        // particles mid-string into invalid JSON.
                        RedactCapped(line, MaxJsonLineChars) +
                        Environment.NewLine);
            }
            catch
            {
                // Diagnostics must never crash the add-in.
            }
        }
    }
}
