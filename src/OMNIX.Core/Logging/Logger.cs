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
    /// </summary>
    public static class Logger
    {
        private static readonly object Gate = new object();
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

        public static void Startup(string message) { Write("startup-debug", message); }
        public static void Ui(string message) { Write("ui-debug", message); }
        public static void Gateway(string message) { Write("gateway-debug", message); }
        public static void RuntimeJourney(string message) { Write("runtime-journey", message); }
        public static void RuntimeEventJson(string json) { WriteRawJsonLine("runtime-events", json); }
        public static void Install(string message) { Write("install-debug", message); }
        public static void Error(string source, string message, Exception ex)
        {
            Write(source, message + (ex == null ? "" : " | " + ex.GetType().Name + ": " + ex.Message + " | stack: " + ex.StackTrace));
            // Structured, redacted error record for the Diagnostics section/export.
            try
            {
                string line = LogRedactor.StructuredError(HostName, OfficeVersion, source,
                    ex == null ? "" : ex.GetType().FullName,
                    ex == null ? 0 : ex.HResult,
                    (message ?? "") + (ex == null ? "" : " | " + ex.Message),
                    ex == null ? "" : ex.StackTrace);
                lock (Gate)
                {
                    Directory.CreateDirectory(LogsDir);
                    string path = Path.Combine(LogsDir, "errors.jsonl");
                    RotateIfNeeded(path);
                    File.AppendAllText(path, line + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }
        }

        /// <summary>Last structured errors, newest first, for the Diagnostics UI.</summary>
        public static System.Collections.Generic.List<string> RecentErrors(int max)
        {
            var result = new System.Collections.Generic.List<string>();
            try
            {
                string path = Path.Combine(LogsDir, "errors.jsonl");
                if (!File.Exists(path)) return result;
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                for (int i = lines.Length - 1; i >= 0 && result.Count < max; i--)
                    if (!string.IsNullOrWhiteSpace(lines[i])) result.Add(lines[i]);
            }
            catch { }
            return result;
        }

        public static void Write(string streamName, string message)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(LogsDir);
                    string path = Path.Combine(LogsDir, streamName + ".log");
                    RotateIfNeeded(path);
                    var line = new StringBuilder();
                    line.Append(DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append("Z [")
                        .Append(Thread.CurrentThread.ManagedThreadId).Append("] ").Append(LogRedactor.Redact(message))
                        .Append(Environment.NewLine);
                    File.AppendAllText(path, line.ToString(), Encoding.UTF8);
                }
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
                {
                    Directory.CreateDirectory(LogsDir);
                    string path = Path.Combine(LogsDir, streamName + ".jsonl");
                    RotateIfNeeded(path);
                    File.AppendAllText(path, LogRedactor.Redact(json ?? "{}") + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch
            {
                // Diagnostics must never crash the add-in.
            }
        }

        private static void RotateIfNeeded(string path)
        {
            try
            {
                if (File.Exists(path) && LogRedactor.ShouldRotate(new FileInfo(path).Length))
                {
                    string oldest = LogRedactor.BackupName(path, LogRedactor.KeepBackups);
                    if (File.Exists(oldest)) File.Delete(oldest);
                    for (int i = LogRedactor.KeepBackups - 1; i >= 1; i--)
                    {
                        string from = LogRedactor.BackupName(path, i);
                        if (File.Exists(from)) File.Move(from, LogRedactor.BackupName(path, i + 1));
                    }
                    File.Move(path, LogRedactor.BackupName(path, 1));
                }
            }
            catch
            {
                // best effort
            }
        }
    }
}
