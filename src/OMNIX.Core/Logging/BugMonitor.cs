using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Diagnostics;

namespace OMNIX.Core.Logging
{
    /// <summary>
    /// OMNIX bug monitor ("flight recorder").
    ///
    /// Canonical sendable file:
    ///   %LOCALAPPDATA%\OMNIX\logs\omnix-bugs.json
    ///
    /// It is one valid JSON document (not JSONL), updated atomically and
    /// capped, so the user can send the whole file and the maintainer can
    /// identify install, VSTO load, ribbon/pane, provider, tool, COM, UI and
    /// unhandled failures without asking for screenshots first.
    ///
    /// Privacy: messages/stacks pass export-grade redaction before disk.
    /// Prompts, document content, tool arguments, provider bodies, API keys,
    /// custom endpoints and user-profile paths are never intentionally stored.
    /// Recording must never throw into Office.
    /// </summary>
    public static class BugMonitor
    {
        public const string FileName = "omnix-bugs.json";
        public const string InstallEventsFileName = "install-events.jsonl";
        public const int SchemaVersion = 1;
        public const int MaxEvents = 500;
        public const int MaxBreadcrumbs = 300;
        public const long MaxDocumentBytes = 2L * 1024 * 1024;

        private static readonly object Gate = new object();
        private static readonly Queue<JObject> Breadcrumbs = new Queue<JObject>();
        private static readonly string SessionId = Guid.NewGuid().ToString("N").Substring(0, 16);
        private static long _sequence;
        private static string _overrideLogsDir;

        // Tests point the monitor at a temp folder. Production never sets this.
        internal static string OverrideLogsDir
        {
            get { lock (Gate) return _overrideLogsDir; }
            set
            {
                lock (Gate)
                {
                    _overrideLogsDir = value;
                    Breadcrumbs.Clear();
                    _sequence = 0;
                }
            }
        }

        public static string LogsDir
        {
            get
            {
                string over = OverrideLogsDir;
                if (!string.IsNullOrEmpty(over)) return over;
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return Path.Combine(local, "OMNIX", "logs");
            }
        }

        public static string BugFilePath { get { return Path.Combine(LogsDir, FileName); } }
        public static string InstallEventsPath { get { return Path.Combine(LogsDir, InstallEventsFileName); } }
        public static string CurrentSessionId { get { return SessionId; } }

        public static bool RecordError(string source, string message, Exception exception,
            string host, string officeVersion)
        {
            string category = InferCategory(source, message, exception);
            string severity = IsFatal(exception) || Contains(message, "FATAL") ? "fatal" : "error";
            return RecordEvent(severity, category, CleanToken(source, 80), message,
                exception, host, officeVersion, null, true);
        }

        public static bool RecordLifecycle(string operation, string message,
            string host, string officeVersion)
        {
            string severity = Contains(message, "FATAL") ? "fatal"
                : Contains(message, "Self-check") || Contains(message, "failed") ? "warning" : "info";
            string category = InferCategory(operation, message, null);
            if (category == "general") category = "vsto_load";
            return RecordEvent(severity, category, CleanToken(operation, 80), message,
                null, host, officeVersion, null, true);
        }

        /// <summary>Record one proactive-audit finding with structured
        /// evidence and fa/en fix hints. Fingerprint is checkId+evidence so
        /// the same wrong detail dedupes instead of flooding the file.</summary>
        internal static bool RecordAuditFinding(JObject finding, string host, string officeVersion)
        {
            try
            {
                if (finding == null) return false;
                string checkId = CleanToken((string)finding["checkId"], 80);
                string severity = CleanToken((string)finding["severity"], 16);
                if (severity != "error" && severity != "fatal" && severity != "warning")
                    severity = "info";
                JObject ev = BuildEvent(severity,
                    "audit_" + CleanToken((string)finding["category"], 24),
                    checkId,
                    (string)finding["titleEn"] ?? checkId,
                    null, host, officeVersion, null);
                ev["checkId"] = checkId;
                ev["titleFa"] = CleanText((string)finding["titleFa"], 300);
                ev["titleEn"] = CleanText((string)finding["titleEn"], 300);
                ev["fixHintFa"] = CleanText((string)finding["fixHintFa"], 300);
                ev["fixHintEn"] = CleanText((string)finding["fixHintEn"], 300);
                ev["evidence"] = RedactToken(finding["evidence"] ?? new JObject());
                ev["fingerprint"] = FingerprintText(checkId + "|" +
                    (finding["evidence"] == null ? "" : finding["evidence"].ToString(
                        Newtonsoft.Json.Formatting.None)));
                lock (Gate)
                {
                    Breadcrumbs.Enqueue((JObject)ev.DeepClone());
                    while (Breadcrumbs.Count > MaxBreadcrumbs) Breadcrumbs.Dequeue();
                }
                return Persist(ev, null);
            }
            catch { return false; }
        }

        private static string FingerprintText(string basis)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(basis ?? ""));
                var sb = new StringBuilder();
                for (int i = 0; i < 8; i++) sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        public static bool RecordEvent(string severity, string category, string operation,
            string message, Exception exception, string host, string officeVersion,
            string traceId, bool persist)
        {
            try
            {
                JObject ev = BuildEvent(severity, category, operation, message,
                    exception, host, officeVersion, traceId);
                lock (Gate)
                {
                    Breadcrumbs.Enqueue((JObject)ev.DeepClone());
                    while (Breadcrumbs.Count > MaxBreadcrumbs) Breadcrumbs.Dequeue();
                }
                if (!persist) return true;
                // Attach the recent flight-recorder trail to failures so the
                // steps immediately before the bug survive a crash/restart.
                if (severity == "error" || severity == "fatal" || severity == "warning")
                    ev["breadcrumbs"] = BreadcrumbSnapshot(50);
                return Persist(ev, null);
            }
            catch { return false; }
        }

        public static bool SetEnvironment(EnvironmentInfo env)
        {
            if (env == null) return false;
            try
            {
                JObject snapshot = EnvironmentSnapshot(env);
                JObject ev = BuildEvent(env.IsReady ? "info" : "warning", "self_check",
                    "environment_snapshot",
                    env.IsReady ? "Environment ready" : "Environment needs check",
                    null, env.CurrentHost, env.OfficeVersionRaw, null);
                ev["environment"] = snapshot.DeepClone();
                lock (Gate)
                {
                    Breadcrumbs.Enqueue((JObject)ev.DeepClone());
                    while (Breadcrumbs.Count > MaxBreadcrumbs) Breadcrumbs.Dequeue();
                }
                return Persist(ev, snapshot);
            }
            catch { return false; }
        }

        internal static JObject EnvironmentSnapshot(EnvironmentInfo env)
        {
            var load = new JObject();
            if (env != null)
                foreach (KeyValuePair<string, int> pair in env.AddinLoadBehavior)
                    load[CleanToken(pair.Key, 32)] = pair.Value;
            var hintsFa = new JArray();
            var hintsEn = new JArray();
            if (env != null)
            {
                foreach (string hint in env.SelfCheckHints(true)) hintsFa.Add(CleanText(hint, 500));
                foreach (string hint in env.SelfCheckHints(false)) hintsEn.Add(CleanText(hint, 500));
            }
            return new JObject
            {
                ["host"] = env == null ? "" : CleanToken(env.CurrentHost, 32),
                ["office"] = env == null ? "" : CleanText(env.OfficeName, 80),
                ["officeVersion"] = env == null ? "" : CleanText(env.OfficeVersionRaw, 40),
                ["officeMajor"] = env == null ? 0 : env.OfficeMajor,
                ["bitness"] = env == null ? "" : CleanText(env.Bitness, 16),
                ["windows"] = env == null ? "" : CleanText(env.WindowsName, 40),
                ["windowsDisplay"] = env == null ? "" : CleanText(env.WindowsDisplay, 20),
                ["officeProduct"] = env == null ? "" : CleanText(env.OfficeProduct, 80),
                ["windowsBuild"] = env == null ? 0 : env.WindowsBuild,
                ["wordInstalled"] = env != null && env.WordInstalled,
                ["excelInstalled"] = env != null && env.ExcelInstalled,
                ["powerPointInstalled"] = env != null && env.PowerPointInstalled,
                ["dotNet48OrLater"] = env != null && env.DotNet48OrLater,
                ["vstoRuntimePresent"] = env != null && env.VstoRuntimePresent,
                ["addinLoadBehavior"] = load,
                ["ready"] = env != null && env.IsReady,
                ["hintsFa"] = hintsFa,
                ["hintsEn"] = hintsEn,
                ["processBitness"] = IntPtr.Size == 8 ? "64-bit" : "32-bit",
                ["clrVersion"] = Environment.Version.ToString()
            };
        }

        /// <summary>Host-safe self-check entry point. The JObject-returning
        /// detail stays internal: Excel/Word/PowerPoint host projects do not
        /// reference Newtonsoft.Json, and a public JObject return type made
        /// even calling SelfCheck fail there with CS0012.</summary>
        public static bool RunSelfCheck(EnvironmentInfo env)
        {
            try
            {
                JObject checks = SelfCheck(env);
                BugMonitorAudit.RunProactiveAudit(env);
                return checks != null && (bool)checks["ok"];
            }
            catch { return false; }
        }

        /// <summary>Self-check the monitor itself plus the detected
        /// environment. Records the result and returns it for UI/export.</summary>
        internal static JObject SelfCheck(EnvironmentInfo env)
        {
            var checks = new JObject();
            bool redactionOk = false;
            try
            {
                string canary = LogRedactor.RedactForExport(
                    "api_key=sk-canary123456789 https://user:pass@example.invalid/x?token=abc C:\\Users\\canary\\file");
                redactionOk = canary.IndexOf("canary123", StringComparison.Ordinal) < 0
                    && canary.IndexOf("example.invalid", StringComparison.Ordinal) < 0
                    && canary.IndexOf("canary\\file", StringComparison.Ordinal) < 0;
            }
            catch { }
            checks["redaction"] = redactionOk;
            checks["environmentReady"] = env != null && env.IsReady;
            checks["bugFilePath"] = "%LOCALAPPDATA%\\OMNIX\\logs\\" + FileName;
            bool recorded = RecordEvent(
                redactionOk && (env == null || env.IsReady) ? "info" : "warning",
                "self_check", "bug_monitor_self_check",
                "Bug monitor self-check: redaction=" + redactionOk +
                "; environmentReady=" + (env != null && env.IsReady),
                null, env == null ? Logger.HostName : env.CurrentHost,
                env == null ? Logger.OfficeVersion : env.OfficeVersionRaw, null, true);
            checks["bugFileWritable"] = recorded;
            checks["bugFileValidJson"] = ReadDocument(false) != null;
            // ok must honor the environment: a disabled add-in or missing
            // runtime is NOT a passing self-check.
            checks["ok"] = redactionOk && recorded && (bool)checks["bugFileValidJson"]
                && (env == null || env.IsReady);
            if (env != null) checks["environment"] = EnvironmentSnapshot(env);
            return checks;
        }

        /// <summary>Complete sendable JSON report: bug document + installer
        /// events + structured errors + bounded redacted log tails.</summary>
        internal static JObject BuildSendableReport()
        {
            JObject doc = ReadDocument(true) ?? NewDocument();
            var report = new JObject
            {
                ["schema"] = SchemaVersion,
                ["kind"] = "omnix-bug-report",
                ["app"] = "OMNIX",
                ["appVersion"] = "v0.1",
                ["generatedUtc"] = UtcNow(),
                ["bugFile"] = "%LOCALAPPDATA%\\OMNIX\\logs\\" + FileName,
                ["howToSendFa"] = "همین فایل JSON را کامل برای پشتیبانی بفرستید؛ کلید API و محتوای سند در آن نیست.",
                ["howToSendEn"] = "Send this complete JSON file to support; it contains no API keys or document content.",
                ["privacy"] = "Redacted before writing/export. No prompts, document content, tool arguments, provider bodies, API keys, custom endpoints or user-profile paths are intentionally included.",
                ["monitor"] = doc,
                ["proactiveAudit"] = BugMonitorAudit.LastReport ?? new JObject
                {
                    ["overall"] = "not_run",
                    ["noteFa"] = "ممیزی پیشگیرانه هنوز در این نشست اجرا نشده است.",
                    ["noteEn"] = "Proactive audit has not run this session yet."
                },
                ["installEvents"] = ReadJsonLines(InstallEventsPath, 500),
                ["recentStructuredErrors"] = ReadJsonLines(Path.Combine(LogsDir, "errors.jsonl"), 200),
                ["breadcrumbs"] = BreadcrumbSnapshot(MaxBreadcrumbs),
                ["logTails"] = new JObject
                {
                    ["install"] = ReadLogTail("install-debug.log", 200),
                    ["startup"] = ReadLogTail("startup-debug.log", 200),
                    ["postInstallVerify"] = ReadLogTail("post-install-verify.log", 200),
                    ["vstoDeployment"] = ReadLogTail("vsto-deployment.log", 200),
                    ["registrationMaintenance"] = ReadLogTail("office-registration-maintenance.json", 200),
                    ["maintenanceTask"] = ReadLogTail("office-maintenance-task.json", 200),
                    ["runtimeJourney"] = ReadLogTail("runtime-journey.log", 200),
                    ["ui"] = ReadLogTail("ui-debug.log", 200),
                    ["gateway"] = ReadLogTail("gateway-debug.log", 200)
                }
            };
            return (JObject)RedactToken(report);
        }

        internal static JArray BreadcrumbSnapshot(int max)
        {
            var arr = new JArray();
            lock (Gate)
            {
                int skip = Math.Max(0, Breadcrumbs.Count - Math.Max(0, max));
                int i = 0;
                foreach (JObject ev in Breadcrumbs)
                {
                    if (i++ < skip) continue;
                    var copy = (JObject)ev.DeepClone();
                    copy.Remove("breadcrumbs");
                    arr.Add(copy);
                }
            }
            return arr;
        }

        internal static string InferCategory(string source, string message, Exception exception)
        {
            string text = " " + Regex.Replace(
                ((source ?? "") + " " + (message ?? "")).ToLowerInvariant(),
                "[^a-z0-9]+", " ") + " ";
            if (text.Contains(" unhandledexception ") || text.Contains(" unobservedtask ") ||
                text.Contains(" dispatcher unhandled ")) return "unhandled";
            if ((text.Contains(" install ") || text.Contains(" installer ")) || text.Contains(" setup ") || text.Contains(" registration ") ||
                text.Contains(" maintenance ")) return "install";
            if (text.Contains(" ribbon ") || text.Contains(" getcustomui ")) return "ribbon";
            if (text.Contains(" pane ") || text.Contains(" taskpane ") || text.Contains(" workspace ")) return "pane";
            if (text.Contains(" provider ") || text.Contains(" gateway ") || text.Contains(" api ") ||
                text.Contains(" http ")) return "provider";
            if (text.Contains(" tool ") || text.Contains(" executor ") || text.Contains(" execution plan ") ||
                text.Contains(" build database ") || text.Contains(" capability ")) return "tool";
            if (exception != null && IsComException(exception)) return "com";
            if (text.Contains(" com ") || text.Contains(" hresult ") || text.Contains(" interop ")) return "com";
            if (text.Contains(" startup ") || text.Contains(" thisaddin ") || text.Contains(" vsto ") ||
                text.Contains(" add in ") || text.Contains(" addin ")) return "vsto_load";
            if (text.Contains(" ui ") || text.Contains(" dispatcher ") || text.Contains(" xaml ")) return "ui";
            if (text.Contains(" diagnostic ") || text.Contains(" self check ") || text.Contains(" self check ")) return "self_check";
            if (text.Contains(" settings ") || text.Contains(" history ") ||
                text.Contains(" storage ")) return "settings";
            if (text.Contains(" localization ") || text.Contains(" language ") ||
                text.Contains(" rtl ")) return "localization";
            if (text.Contains(" skill ")) return "skill";
            if (text.Contains(" network ") || text.Contains(" dns ") ||
                text.Contains(" tls ")) return "network";
            return "general";
        }

        private static JObject BuildEvent(string severity, string category, string operation,
            string message, Exception exception, string host, string officeVersion, string traceId)
        {
            long seq = Interlocked.Increment(ref _sequence);
            var ev = new JObject
            {
                ["id"] = SessionId + "-" + seq.ToString(CultureInfo.InvariantCulture),
                ["seq"] = seq,
                ["sessionId"] = SessionId,
                ["tsUtc"] = UtcNow(),
                ["severity"] = CleanToken(severity, 16),
                ["category"] = CleanToken(category, 32),
                ["operation"] = CleanToken(operation, 80),
                ["host"] = CleanToken(FirstNonEmpty(host, InferHost(message), Logger.HostName), 32),
                ["officeVersion"] = CleanText(FirstNonEmpty(officeVersion, Logger.OfficeVersion), 40),
                ["processId"] = SafeProcessId(),
                ["threadId"] = Thread.CurrentThread.ManagedThreadId,
                ["message"] = CleanText(message, 1000)
            };
            if (!string.IsNullOrEmpty(traceId)) ev["traceId"] = CleanToken(traceId, 80);
            if (exception != null)
            {
                ev["errorType"] = CleanText(exception.GetType().FullName, 160);
                ev["hresult"] = exception.HResult;
                ev["hresultHex"] = "0x" + exception.HResult.ToString("X8", CultureInfo.InvariantCulture);
                ev["exceptionMessage"] = CleanText(exception.Message, 1000);
                ev["stack"] = CleanText(exception.StackTrace, 6000);
                var inner = new JArray();
                int depth = 0;
                for (Exception ex = exception.InnerException; ex != null && depth < 5; ex = ex.InnerException, depth++)
                {
                    inner.Add(new JObject
                    {
                        ["errorType"] = CleanText(ex.GetType().FullName, 160),
                        ["hresult"] = ex.HResult,
                        ["hresultHex"] = "0x" + ex.HResult.ToString("X8", CultureInfo.InvariantCulture),
                        ["message"] = CleanText(ex.Message, 500)
                    });
                }
                if (inner.Count > 0) ev["innerExceptions"] = inner;
            }
            ev["fingerprint"] = Fingerprint(ev, exception);
            ev["repeatCount"] = 1;
            return ev;
        }

        private static bool Persist(JObject ev, JObject environment)
        {
            lock (Gate)
            {
                Mutex mutex = null;
                bool acquired = false;
                try
                {
                    Directory.CreateDirectory(LogsDir);
                    try
                    {
                        mutex = new Mutex(false, "Local\\OMNIX-BugMonitor-" + StableHash(LogsDir));
                        try { acquired = mutex.WaitOne(750); }
                        catch (AbandonedMutexException) { acquired = true; }
                    }
                    catch { mutex = null; }
                    if (mutex != null && !acquired) return false;

                    JObject doc = ReadDocumentLocked(true) ?? NewDocument();
                    if (environment != null) doc["environment"] = environment.DeepClone();
                    var events = doc["events"] as JArray;
                    if (events == null) { events = new JArray(); doc["events"] = events; }

                    // Dedupe a repeating failure instead of flooding the file.
                    JObject last = null;
                    for (int i = events.Count - 1; i >= 0 && i >= events.Count - 50; i--)
                    {
                        var candidate = events[i] as JObject;
                        if (candidate != null && string.Equals(
                                (string)candidate["fingerprint"],
                                (string)ev["fingerprint"], StringComparison.Ordinal))
                        { last = candidate; break; }
                    }
                    bool deduped = false;
                    if (last != null &&
                        string.Equals((string)last["fingerprint"], (string)ev["fingerprint"], StringComparison.Ordinal) &&
                        ((string)ev["severity"] == "error" || (string)ev["severity"] == "warning" ||
                         (string)ev["severity"] == "fatal"))
                    {
                        DateTime lastSeen;
                        if (DateTime.TryParse((string)last["lastSeenUtc"] ?? (string)last["tsUtc"],
                                CultureInfo.InvariantCulture,
                                DateTimeStyles.RoundtripKind, out lastSeen) &&
                            DateTime.UtcNow - lastSeen.ToUniversalTime() < TimeSpan.FromMinutes(10))
                        {
                            last["repeatCount"] = ((int?)last["repeatCount"] ?? 1) + 1;
                            last["lastSeenUtc"] = UtcNow();
                            deduped = true;
                        }
                    }
                    if (!deduped)
                    {
                        ev["lastSeenUtc"] = ev["tsUtc"];
                        events.Add(ev.DeepClone());
                    }
                    Trim(doc);
                    doc["updatedUtc"] = UtcNow();
                    doc["summary"] = Summary(events);
                    return WriteDocumentLocked(doc);
                }
                catch { return false; }
                finally
                {
                    if (acquired && mutex != null) { try { mutex.ReleaseMutex(); } catch { } }
                    if (mutex != null) { try { mutex.Dispose(); } catch { } }
                }
            }
        }

        private static void Trim(JObject doc)
        {
            var events = doc["events"] as JArray;
            if (events == null) return;
            int dropped = (int?)doc["droppedEvents"] ?? 0;
            while (events.Count > MaxEvents) { events.RemoveAt(0); dropped++; }
            // Byte cap: remove oldest until the serialized document fits.
            while (events.Count > 1 &&
                   Encoding.UTF8.GetByteCount(doc.ToString(Formatting.None)) > MaxDocumentBytes)
            {
                events.RemoveAt(0); dropped++;
            }
            doc["droppedEvents"] = dropped;
        }

        private static JObject Summary(JArray events)
        {
            var bySeverity = new JObject();
            var byCategory = new JObject();
            var byCheck = new JObject();
            foreach (JToken token in events)
            {
                var ev = token as JObject;
                if (ev == null) continue;
                Increment(bySeverity, (string)ev["severity"] ?? "unknown");
                Increment(byCategory, (string)ev["category"] ?? "unknown");
                string checkId = (string)ev["checkId"];
                if (!string.IsNullOrEmpty(checkId)) Increment(byCheck, checkId);
            }
            return new JObject
            {
                ["eventCount"] = events.Count,
                ["bySeverity"] = bySeverity,
                ["byCategory"] = byCategory,
                ["byCheck"] = byCheck
            };
        }

        private static void Increment(JObject obj, string key)
        {
            key = CleanToken(key, 32);
            obj[key] = ((int?)obj[key] ?? 0) + 1;
        }

        private static JObject NewDocument()
        {
            return new JObject
            {
                ["schema"] = SchemaVersion,
                ["kind"] = "omnix-bug-monitor",
                ["app"] = "OMNIX",
                ["appVersion"] = "v0.1",
                ["createdUtc"] = UtcNow(),
                ["updatedUtc"] = UtcNow(),
                ["bugFile"] = "%LOCALAPPDATA%\\OMNIX\\logs\\" + FileName,
                ["privacy"] = "Redacted. No API keys, prompts or document content intentionally stored.",
                ["environment"] = new JObject(),
                ["droppedEvents"] = 0,
                ["summary"] = new JObject { ["eventCount"] = 0 },
                ["events"] = new JArray()
            };
        }

        private static JObject ReadDocument(bool recoverCorrupt)
        {
            lock (Gate) return ReadDocumentLocked(recoverCorrupt);
        }

        private static JObject ReadDocumentLocked(bool recoverCorrupt)
        {
            try
            {
                string path = BugFilePath;
                if (!File.Exists(path)) return null;
                var info = new FileInfo(path);
                if (info.Length > 8L * 1024 * 1024) throw new InvalidDataException("bug file too large");
                string text;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    text = reader.ReadToEnd();
                JObject doc = JObject.Parse(text);
                if ((int?)doc["schema"] != SchemaVersion || !(doc["events"] is JArray))
                    throw new InvalidDataException("bug file schema mismatch");
                return doc;
            }
            catch
            {
                if (recoverCorrupt)
                {
                    try
                    {
                        string path = BugFilePath;
                        if (File.Exists(path))
                        {
                            string backup = path + ".corrupt-" +
                                DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                            if (!File.Exists(backup)) File.Move(path, backup);
                        }
                    }
                    catch { }
                }
                return null;
            }
        }

        private static bool WriteDocumentLocked(JObject doc)
        {
            string path = BugFilePath;
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, doc.ToString(Formatting.Indented), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                return true;
            }
            catch
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                return false;
            }
        }

        private static JArray ReadJsonLines(string path, int max)
        {
            var arr = new JArray();
            try
            {
                if (!File.Exists(path)) return arr;
                var lines = new List<string>();
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                {
                    const long tail = 2L * 1024 * 1024;
                    bool partial = stream.Length > tail;
                    if (partial) stream.Seek(-tail, SeekOrigin.End);
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        string line; bool first = true;
                        while ((line = reader.ReadLine()) != null)
                        {
                            if (first && partial) { first = false; continue; }
                            first = false;
                            if (!string.IsNullOrWhiteSpace(line) && line.Length <= 16384) lines.Add(line);
                        }
                    }
                }
                for (int i = Math.Max(0, lines.Count - max); i < lines.Count; i++)
                {
                    try { arr.Add(RedactToken(JObject.Parse(lines[i]))); }
                    catch { arr.Add(new JObject { ["malformedLine"] = CleanText(lines[i], 500) }); }
                }
            }
            catch { }
            return arr;
        }

        private static JArray ReadLogTail(string fileName, int maxLines)
        {
            var arr = new JArray();
            try
            {
                string path = Path.Combine(LogsDir, fileName);
                if (!File.Exists(path)) return arr;
                var lines = new List<string>();
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                {
                    const long tail = 512L * 1024;
                    bool partial = stream.Length > tail;
                    if (partial) stream.Seek(-tail, SeekOrigin.End);
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        string line; bool first = true;
                        while ((line = reader.ReadLine()) != null)
                        {
                            if (first && partial) { first = false; continue; }
                            first = false;
                            lines.Add(CleanText(line, 1000));
                        }
                    }
                }
                for (int i = Math.Max(0, lines.Count - maxLines); i < lines.Count; i++) arr.Add(lines[i]);
            }
            catch { }
            return arr;
        }

        private static JToken RedactToken(JToken token)
        {
            if (token == null) return null;
            var obj = token as JObject;
            if (obj != null)
            {
                var copy = new JObject();
                foreach (JProperty prop in obj.Properties())
                {
                    string name = prop.Name.ToLowerInvariant();
                    if (name.Contains("apikey") || name.Contains("api_key") ||
                        name.Contains("password") || name.Contains("secret") ||
                        name == "authorization" || name == "token")
                        copy[prop.Name] = "<redacted>";
                    else copy[prop.Name] = RedactToken(prop.Value);
                }
                return copy;
            }
            var arr = token as JArray;
            if (arr != null)
            {
                var copy = new JArray();
                foreach (JToken item in arr) copy.Add(RedactToken(item));
                return copy;
            }
            if (token.Type == JTokenType.String)
                return new JValue(CleanText((string)token, 8000));
            return token.DeepClone();
        }

        private static string Fingerprint(JObject ev, Exception exception)
        {
            string basis = (string)ev["category"] + "|" + (string)ev["operation"] + "|" +
                (exception == null ? (string)ev["message"] : exception.GetType().FullName + "|" +
                 exception.HResult.ToString(CultureInfo.InvariantCulture));
            if (exception != null && !string.IsNullOrEmpty(exception.StackTrace))
            {
                int frames = 0;
                foreach (string line in exception.StackTrace.Split('\n'))
                {
                    Match m = Regex.Match(line, @"^\s*at\s+([A-Za-z0-9_`.+]+)\s*\(");
                    if (!m.Success) continue;
                    basis += "|" + m.Groups[1].Value;
                    if (++frames >= 3) break;
                }
            }
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(basis ?? ""));
                var sb = new StringBuilder();
                for (int i = 0; i < 8; i++) sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        private static bool IsComException(Exception exception)
        {
            for (Exception ex = exception; ex != null; ex = ex.InnerException)
            {
                string name = ex.GetType().FullName ?? "";
                if (name.IndexOf("COMException", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                int hr = ex.HResult;
                // Common Office/COM HRESULT families (RPC, dispatch, VSTO load).
                if (hr == unchecked((int)0x80010105) || hr == unchecked((int)0x80020009) ||
                    hr == unchecked((int)0x80040154) || hr == unchecked((int)0x80004005))
                    return true;
            }
            return false;
        }

        private static bool IsFatal(Exception exception)
        {
            for (Exception ex = exception; ex != null; ex = ex.InnerException)
                if (ex is OutOfMemoryException || ex is AccessViolationException ||
                    ex is BadImageFormatException || ex is TypeLoadException ||
                    ex is MissingMethodException || ex is DllNotFoundException)
                    return true;
            return false;
        }

        private static string InferHost(string message)
        {
            string text = message ?? "";
            if (text.IndexOf("Excel", StringComparison.OrdinalIgnoreCase) >= 0) return "Excel";
            if (text.IndexOf("Word", StringComparison.OrdinalIgnoreCase) >= 0) return "Word";
            if (text.IndexOf("PowerPoint", StringComparison.OrdinalIgnoreCase) >= 0) return "PowerPoint";
            return "";
        }

        private static string FirstNonEmpty(params string[] values)
        {
            foreach (string value in values)
                if (!string.IsNullOrWhiteSpace(value)) return value;
            return "";
        }

        private static bool Contains(string text, string needle)
        {
            return (text ?? "").IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string CleanText(string value, int max)
        {
            string text = LogRedactor.RedactForExport((value ?? "").Trim());
            text = text.Replace("\0", "");
            return text.Length <= max ? text : text.Substring(0, max) + "…";
        }

        private static string CleanToken(string value, int max)
        {
            var sb = new StringBuilder();
            foreach (char ch in (value ?? "").Trim())
            {
                if (sb.Length >= max) break;
                if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '-' || ch == '.' || ch == ':')
                    sb.Append(ch);
            }
            return sb.Length == 0 ? "unknown" : sb.ToString();
        }

        private static int SafeProcessId()
        {
            try { using (Process p = Process.GetCurrentProcess()) return p.Id; }
            catch { return 0; }
        }

        private static string UtcNow()
        {
            return DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        }

        private static string StableHash(string value)
        {
            uint hash = 2166136261u;
            foreach (char ch in (value ?? "").ToLowerInvariant())
            {
                hash ^= ch;
                hash *= 16777619u;
            }
            return hash.ToString("x8", CultureInfo.InvariantCulture);
        }
    }
}
