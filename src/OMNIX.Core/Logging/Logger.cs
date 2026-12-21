using System;
using System.IO;
using System.Text;
using System.Threading;

namespace OMNIX.Core.Logging
{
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
                {
                    string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    _baseDir = Path.Combine(localAppData, "OMNIX");
                }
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
            if (text == null) return "";
            return text.Length <= MaxLogLineChars
                ? text
                : text.Substring(0, MaxLogLineChars) + "...[truncated]";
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
                DateTime utc = DateTime.UtcNow;
                var line = new StringBuilder();
                line.Append(BugMonitor.FormatUtc(utc))
                    .Append(" local=").Append(BugMonitor.FormatLocal(utc))
                    .Append(" [").Append(Thread.CurrentThread.ManagedThreadId)
                    .Append("] ")
                    .Append(LogRedactor.Redact(Cap(message))).Append(Environment.NewLine);
                lock (Gate)
                    LogFileWriter.TryAppend(Path.Combine(LogsDir, SafeStreamName(streamName) + ".log"),
                        line.ToString());
            }
            catch
            {
                // Logging must never crash the add-in.
            }
        }

        private static void WriteRawJsonLine(string streamName, string json)
        {
            try
            {
                lock (Gate)
                    LogFileWriter.TryAppend(Path.Combine(LogsDir, SafeStreamName(streamName) + ".jsonl"),
                        LogRedactor.Redact(Cap(json ?? "{}")) + Environment.NewLine);
            }
            catch
            {
                // Diagnostics must never crash the add-in.
            }
        }
    }
}
