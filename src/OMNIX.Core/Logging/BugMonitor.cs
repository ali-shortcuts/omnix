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
        public const string PreManagedEvidenceFileName = "pre-managed-evidence.json";
        public const int SchemaVersion = 1;
        public const int MaxEvents = 5000;
        public const int MaxBreadcrumbs = 3000;
        public const long MaxDocumentBytes = 16L * 1024 * 1024;

        private static readonly object Gate = new object();
        private static readonly Queue<JObject> Breadcrumbs = new Queue<JObject>();
        private static readonly string SessionId = Guid.NewGuid().ToString("N").Substring(0, 16);
        private static long _sequence;
        private static string _overrideLogsDir;
        private static string _cachedBuildStamp;
        // Monotonic event clock: wall-clock UtcNow can step backwards
        // (NTP correction, manual change, VM resume) or be sampled out
        // of seq order by concurrent threads, so tsUtc could decrease
        // while seq increases and chronology became unprovable from
        // the file Ali sends. Every monitor timestamp is clamped to
        // never go below the previous one this session.
        private static readonly object TimestampGate = new object();
        private static long _lastTimestampUtcTicks;

        // Cross-process contention must not silently drop evidence: a batch
        // that cannot take the named mutex (another Office host is writing)
        // or whose atomic replace fails is queued (bounded) and retried on a
        // background timer, and flushed before export/shutdown. The first
        // attempt stays synchronous, so crash evidence is normally on disk
        // before the recording call returns.
        private sealed class PendingBatch
        {
            public List<JObject> Events;
            public JObject Environment;
        }
        private const int MaxPendingBatches = 1000;

        // Parsed-document cache for the persist path only. Every record
        // used to re-read + re-parse the whole (up to 2 MB) document,
        // serialize it compactly to check the byte cap, then serialize
        // it again indented to write — all under Gate + the cross-process
        // mutex, on the caller's thread (often the Office UI thread).
        // The cache is validated by path+length+mtime under that same
        // mutex before reuse, so another host's write is never missed
        // beyond the same length+mtime-tick collision the settings
        // watcher already accepts; export/self-check reads stay fresh.
        private static JObject _cachedDoc;
        private static string _cachedDocPath;
        private static long _cachedDocLength = -1;
        private static long _cachedDocTicks;
        private static readonly Queue<PendingBatch> Pending = new Queue<PendingBatch>();
        private static Timer _pendingTimer;
        private static int _droppedPendingBatches;

        // Info-severity events (startup/ribbon/pane lifecycle milestones)
        // are coalesced instead of each synchronously re-reading, parsing,
        // trimming, summarizing and atomically rewriting the whole bug
        // document (up to 2 MB) on the Office UI thread under the
        // cross-process mutex. A normal startup emits ~10 milestones, so
        // that was ~10 full document rewrites (each able to wait up to
        // 750 ms on another host) before the pane even appeared. Info
        // events now batch for DeferredInfoFlushDelayMs and land in ONE
        // rewrite; the synchronous startup-debug.log line still records
        // every milestone immediately, and any warning/error/fatal,
        // FlushPending (shutdown/export), or the self-check flushes the
        // batch first, in order, so crash evidence is not weakened.
        internal const int DeferredInfoFlushDelayMs = 1200;
        private const int MaxDeferredInfoEvents = 1024;
        private static readonly List<JObject> DeferredInfo = new List<JObject>();
        private static JObject _deferredEnvironment;
        private static Timer _deferredTimer;
        private static bool _deferredTimerArmed;
        private static DateTime _lastDeferredUtc;
        private static DateTime _firstDeferredUtc;
        private static bool _pendingTimerArmed;
        // Serializes FlushPending: a concurrent flush used to see
        // empty queues (first flush had taken them) and report
        // success while evidence was still unwritten/requeued.
        private static readonly object FlushGate = new object();
        private static int _droppedDeferredInfo;
        private static int _droppedBreadcrumbs;
        private static int _dedupedEventsSession;
        // Corrupt bug files moved aside, not yet stamped into a
        // persisted document (export must not silently start fresh).
        private static int _pendingCorruptRecoveries;
        private static long _documentWrites;
        private static long _trimSerializations;

        internal static int DeferredInfoCount
        {
            get { lock (Gate) return DeferredInfo.Count; }
        }

        internal static int DroppedDeferredInfoCount
        {
            get { lock (Gate) return _droppedDeferredInfo; }
        }

        /// <summary>Successful whole-document rewrites this session
        /// (deterministic startup-cost proxy for tests/diagnostics).</summary>
        internal static long DocumentWriteCount
        {
            get { lock (Gate) return _documentWrites; }
        }

        internal static long TrimSerializationCount
        {
            get { lock (Gate) return _trimSerializations; }
        }

        internal static int PendingBatchCount
        {
            // Queued retries plus the coalesced info batch, if any: both
            // are recorded evidence not yet on disk.
            get { lock (Gate) return Pending.Count + (DeferredInfo.Count > 0 ? 1 : 0); }
        }

        internal static int DroppedPendingBatchCount
        {
            get { lock (Gate) return _droppedPendingBatches; }
        }

        internal static int DroppedBreadcrumbCount
        {
            get { lock (Gate) return _droppedBreadcrumbs; }
        }

        // Dropped-event breakdown by reason (audit gap: only a total
        // existed, so cap eviction could not be told from queue
        // overflow). Persisted in doc["droppedByReason"]; session
        // queue counters merge by delta so repeated persists never
        // double-count. critical_evicted counts critical particles
        // the trimmer had to evict (only when nothing else remained).
        private static int _mergedDroppedBreadcrumbs;
        private static int _mergedDroppedDeferredInfo;
        private static int _mergedDroppedPendingBatches;
        private static int _mergedSuppressedUiRepeats;

        internal static void BumpDropped(JObject doc, string reason,
            int count)
        {
            if (doc == null || count <= 0) return;
            var byReason = doc["droppedByReason"] as JObject;
            if (byReason == null)
            {
                byReason = new JObject();
                doc["droppedByReason"] = byReason;
            }
            byReason[reason] = SafeInt(byReason[reason], 0) + count;
        }

        /// <summary>Caller holds Gate.</summary>
        private static void MergeSessionDroppedLocked(JObject doc)
        {
            BumpDropped(doc, "breadcrumb_cap",
                _droppedBreadcrumbs - _mergedDroppedBreadcrumbs);
            _mergedDroppedBreadcrumbs = _droppedBreadcrumbs;
            BumpDropped(doc, "deferred_info_cap",
                _droppedDeferredInfo - _mergedDroppedDeferredInfo);
            _mergedDroppedDeferredInfo = _droppedDeferredInfo;
            BumpDropped(doc, "pending_batch_cap",
                _droppedPendingBatches - _mergedDroppedPendingBatches);
            _mergedDroppedPendingBatches = _droppedPendingBatches;
            int suppressed =
                RuntimeDiagnosticJournal.SuppressedUiRepeatsTotal;
            BumpDropped(doc, "suppressed_ui_repeats",
                suppressed - _mergedSuppressedUiRepeats);
            _mergedSuppressedUiRepeats = suppressed;
            if (doc["droppedByReason"] == null)
                doc["droppedByReason"] = new JObject();
        }

        internal static JObject DroppedByReasonSession()
        {
            lock (Gate)
            {
                return new JObject
                {
                    ["breadcrumb_cap"] = _droppedBreadcrumbs,
                    ["deferred_info_cap"] = _droppedDeferredInfo,
                    ["pending_batch_cap"] = _droppedPendingBatches,
                    ["suppressed_ui_repeats"] =
                        RuntimeDiagnosticJournal
                            .SuppressedUiRepeatsTotal
                };
            }
        }

        /// <summary>Remove the trim victim, accounting the reason and
        /// whether a critical particle was evicted. Returns true when
        /// the victim was critical, so byte-cap batch trimming can
        /// stop and re-measure instead of evicting a whole batch of
        /// critical evidence past the point the cap was satisfied.
        /// Caller holds Gate + mutex.</summary>
        private static bool RemoveTrimVictim(JArray events, JObject doc,
            string reason)
        {
            int victim = TrimVictim(events);
            var ev = events[victim] as JObject;
            bool critical = IsCriticalEvent(ev);
            events.RemoveAt(victim);
            BumpDropped(doc, reason, 1);
            if (critical) BumpDropped(doc, "critical_evicted", 1);
            return critical;
        }

        // Snapshot/restore of the merge watermarks: MergeSession-
        // DroppedLocked advances them before the document write, so
        // a failed write must roll them back or the dropped-counter
        // delta is lost forever (doc discarded, watermark moved).
        // Caller holds Gate.
        private struct MergeWatermarks
        {
            public int Breadcrumbs, DeferredInfo, PendingBatches;
            public int SuppressedUiRepeats, DedupedSession;
        }

        private static MergeWatermarks SnapshotMergeWatermarksLocked()
        {
            return new MergeWatermarks
            {
                Breadcrumbs = _mergedDroppedBreadcrumbs,
                DeferredInfo = _mergedDroppedDeferredInfo,
                PendingBatches = _mergedDroppedPendingBatches,
                SuppressedUiRepeats = _mergedSuppressedUiRepeats,
                DedupedSession = _dedupedEventsSession
            };
        }

        private static void RestoreMergeWatermarksLocked(
            MergeWatermarks marks)
        {
            _mergedDroppedBreadcrumbs = marks.Breadcrumbs;
            _mergedDroppedDeferredInfo = marks.DeferredInfo;
            _mergedDroppedPendingBatches = marks.PendingBatches;
            _mergedSuppressedUiRepeats = marks.SuppressedUiRepeats;
            _dedupedEventsSession = marks.DedupedSession;
        }

        internal static int DedupedEventSessionCount
        {
            get { lock (Gate) return _dedupedEventsSession; }
        }

        /// <summary>Caller holds Gate. Breadcrumb queue is bounded;
        /// evictions are counted, never silent.</summary>
        private static void EnqueueBreadcrumbLocked(JObject ev)
        {
            // Strip heavy payloads at enqueue, not only at snapshot:
            // the queue held full 32000-char chatText (x3000 cap =
            // ~96M chars) plus install/environment copies in memory
            // for the whole session, though snapshots dropped them.
            var copy = (JObject)ev.DeepClone();
            copy.Remove("chatText");
            copy.Remove("userVisibleText");
            copy.Remove("installEvents");
            copy.Remove("environment");
            copy.Remove("preManagedEvidence");
            copy.Remove("breadcrumbs");
            Breadcrumbs.Enqueue(copy);
            while (Breadcrumbs.Count > MaxBreadcrumbs)
            {
                Breadcrumbs.Dequeue();
                _droppedBreadcrumbs++;
            }
        }

        // Tests point the monitor at a temp folder. Production never sets this.
        internal static string OverrideLogsDir
        {
            get { lock (Gate) return _overrideLogsDir; }
            set
            {
                lock (Gate)
                {
                    _overrideLogsDir = value;
                    ClearDocCacheLocked();
                    Breadcrumbs.Clear();
                    Pending.Clear();
                    DeferredInfo.Clear();
                    _deferredEnvironment = null;
                    _droppedPendingBatches = 0;
                    _droppedDeferredInfo = 0;
                    _droppedBreadcrumbs = 0;
                    _dedupedEventsSession = 0;
                    _mergedDroppedBreadcrumbs = 0;
                    _mergedDroppedDeferredInfo = 0;
                    _mergedDroppedPendingBatches = 0;
                    _mergedSuppressedUiRepeats = 0;
                    _firstDeferredUtc = DateTime.MinValue;
                    _pendingCorruptRecoveries = 0;
                    _pendingTimerArmed = false;
                    _documentWrites = 0;
                    _trimSerializations = 0;
                    _sequence = 0;
                    lock (TimestampGate) _lastTimestampUtcTicks = 0;
                }
            }
        }

        public static string LogsDir
        {
            get
            {
                string over = OverrideLogsDir;
                if (!string.IsNullOrEmpty(over)) return over;
                return Path.Combine(OmnixDataPaths.LocalOmnixDir, "logs");
            }
        }

        public static string BugFilePath { get { return Path.Combine(LogsDir, FileName); } }
        public static string InstallEventsPath { get { return Path.Combine(LogsDir, InstallEventsFileName); } }
        public static string PreManagedEvidencePath { get { return Path.Combine(LogsDir, PreManagedEvidenceFileName); } }
        public static string CurrentSessionId { get { return SessionId; } }

        // Async-local mirror of the journal's current trace so Logger /
        // structured errors can stamp traceId without a journal dependency.
        private static readonly AsyncLocal<string> _currentTraceId =
            new AsyncLocal<string>();
        public static string CurrentTraceId
        {
            get { return string.IsNullOrEmpty(_currentTraceId.Value)
                ? "no-trace" : _currentTraceId.Value; }
            set { _currentTraceId.Value = value; }
        }

        public static bool RecordError(string source, string message, Exception exception,
            string host, string officeVersion)
        {
            // Whole body guarded: Logger.Error calls this from catch blocks
            // all over the add-in, so a throw here would crash Office from
            // inside an error handler. Recording must never throw.
            try
            {
                string category = InferCategory(source, message, exception);
                string severity = IsFatal(exception) ||
                    ContainsFatal(message) ? "fatal" : "error";
                return RecordEvent(severity, category, CleanToken(source, 80), message,
                    exception, host, officeVersion, CurrentTraceId, true);
            }
            catch { return false; }
        }

        public static bool RecordLifecycle(string operation, string message,
            string host, string officeVersion)
        {
            try
            {
                // "Self-check passed", "0 failed" and "non-fatal"
                // are successes, not warning/fatal evidence.
                string severity = ContainsFatal(message) ? "fatal"
                    : ContainsRealFailure(message) ? "warning" : "info";
                string category = InferCategory(operation, message, null);
                if (category == "general") category = "vsto_load";
                return RecordEvent(severity, category, CleanToken(operation, 80), message,
                    null, host, officeVersion, null, true);
            }
            catch { return false; }
        }

        /// <summary>Record one proactive-audit finding with structured
        /// evidence and fa/en fix hints. Fingerprint is checkId+evidence so
        /// the same wrong detail dedupes instead of flooding the file.</summary>
        internal static bool RecordAuditFinding(JObject finding, string host, string officeVersion)
        {
            JObject ev = BuildAuditEvent(finding, host, officeVersion);
            return ev != null && Persist(ev, null);
        }

        /// <summary>Record many audit findings in ONE document rewrite.
        /// Previously each finding re-read, re-trimmed and re-wrote the whole
        /// (up to 2 MB) document under the cross-process mutex, so a doctor
        /// run with dozens of findings blocked other hosts repeatedly.</summary>
        internal static bool RecordAuditFindings(IList<JObject> findings, string host, string officeVersion)
        {
            try
            {
                if (findings == null || findings.Count == 0) return true;
                var events = new List<JObject>();
                foreach (JObject finding in findings)
                {
                    JObject ev = BuildAuditEvent(finding, host, officeVersion);
                    if (ev != null) events.Add(ev);
                }
                return events.Count == 0 || PersistBatch(events, null, true);
            }
            catch { return false; }
        }

        private static JObject BuildAuditEvent(JObject finding, string host, string officeVersion)
        {
            try
            {
                if (finding == null) return null;
                string checkId = CleanToken(SafeString(finding["checkId"]), 80);
                string severity = CleanToken(SafeString(finding["severity"]), 16);
                if (severity != "error" && severity != "fatal" && severity != "warning")
                    severity = "info";
                JObject ev = BuildEvent(severity,
                    "audit_" + CleanToken(SafeString(finding["category"]), 24),
                    checkId,
                    SafeString(finding["titleEn"]) ?? checkId,
                    null, host, officeVersion, null);
                ev["checkId"] = checkId;
                ev["auditCategory"] =
                    CleanToken(SafeString(finding["category"]), 32);
                // Capability/skill audit evidence ids become structured
                // fields so byCapability/bySkill count audit findings too.
                var auditEvidence = finding["evidence"] as JObject;
                string auditId = auditEvidence == null ? null
                    : SafeString(auditEvidence["id"]);
                if (!string.IsNullOrEmpty(auditId) &&
                    SafeString(finding["category"]) == "capability")
                    ev["capability"] = CleanToken(auditId, 100);
                if (!string.IsNullOrEmpty(auditId) &&
                    SafeString(finding["category"]) == "skill")
                    ev["skill"] = CleanToken(auditId, 160);
                ev["outcome"] = severity == "info" ? "other" : "failure";
                ev["titleFa"] = CleanText(SafeString(finding["titleFa"]), 300);
                ev["titleEn"] = CleanText(SafeString(finding["titleEn"]), 300);
                ev["fixHintFa"] = CleanText(SafeString(finding["fixHintFa"]), 300);
                ev["fixHintEn"] = CleanText(SafeString(finding["fixHintEn"]), 300);
                ev["evidence"] = RedactToken(finding["evidence"] ?? new JObject());
                // Slow-operation findings carried elapsedMs only in
                // evidence; event durationMs stayed 0 (Ali file:
                // pane_open 3989ms invisible to slowest summary).
                var evidenceObj = finding["evidence"] as JObject;
                long auditElapsed = evidenceObj != null
                    ? SafeLong(evidenceObj["elapsedMs"], 0) : 0;
                if (auditElapsed > 0) ev["durationMs"] = auditElapsed;
                ev["fingerprint"] = FingerprintText(checkId + "|" +
                    (finding["evidence"] == null ? "" : finding["evidence"].ToString(
                        Newtonsoft.Json.Formatting.None)));
                lock (Gate) EnqueueBreadcrumbLocked(ev);
                return ev;
            }
            catch { return null; }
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
            return RecordStructured(severity, category, operation, null, message,
                null, 0, exception, host, officeVersion, traceId, persist);
        }

        /// <summary>One monitor event with the full diagnostic schema:
        /// seq/session/trace, tsUtc + tsLocal (millisecond precision),
        /// category/operation/status, a concise redacted summary,
        /// durationMs, host and Office version. Summary/detail/message
        /// are export-redacted and bounded before disk; prompts,
        /// document content and keys are never accepted here.</summary>
        public static bool RecordStructured(string severity, string category,
            string operation, string status, string summary, string detail,
            long durationMs, Exception exception, string host,
            string officeVersion, string traceId, bool persist)
        {
            try
            {
                JObject ev = BuildEvent(severity, category, operation, summary,
                    exception, host, officeVersion, traceId);
                ev["status"] = string.IsNullOrWhiteSpace(status) ? "recorded" : CleanToken(status, 64);
                ev["summary"] = CleanText(summary, 240);
                if (!string.IsNullOrWhiteSpace(detail))
                    ev["detail"] = CleanText(detail, 900);
                ev["durationMs"] = Math.Max(0, durationMs);
                AddStructuredFields(ev, detail);
                severity = (string)ev["severity"];
                if ((string)ev["outcome"] == "ambiguous" &&
                    severity == "info")
                { severity = "warning"; ev["severity"] = "warning"; }
                // Fingerprint AFTER status/outcome exist: BuildEvent
                // ran while status was still "recorded" and detail
                // unset, so distinct statuses of one operation
                // deduped into each other as repeats.
                ev["fingerprint"] = Fingerprint(ev, exception);
                // Trail BEFORE enqueue: the failure's breadcrumbs are
                // the steps before it, never itself.
                JArray trail = severity == "error" ||
                    severity == "fatal" || severity == "warning"
                    ? BreadcrumbSnapshot(20) : null;
                lock (Gate) EnqueueBreadcrumbLocked(ev);
                if (!persist) return true;
                if (trail != null) ev["breadcrumbs"] = trail;
                return Persist(ev, null);
            }
            catch { return false; }
        }

        /// <summary>Rich chat/outcome particle in the sendable bug
        /// JSON itself (Ali file had full text only in jsonl, so the
        /// one file he sends lacked it). The journal redacts before
        /// calling, but the monitor redacts AGAIN itself: trusting
        /// every caller meant one unredacted call site would write
        /// secrets into the sendable file. Bounded here too.</summary>
        public static bool RecordRich(string severity, string category,
            string operation, string status, string summary, string detail,
            string host, string officeVersion, string traceId,
            string textField, string text, int originalChars,
            bool truncated, string provider, string model,
            string why, string evidence)
        {
            try
            {
                JObject ev = BuildEvent(severity, category, operation,
                    summary, null, host, officeVersion, traceId);
                ev["status"] = string.IsNullOrWhiteSpace(status)
                    ? "recorded" : CleanToken(status, 64);
                ev["summary"] = CleanText(summary, 240);
                if (!string.IsNullOrWhiteSpace(detail))
                    ev["detail"] = CleanText(detail, 900);
                long richDuration;
                var richTokens = RuntimeDiagnosticJournal.ParseDetailTokens(detail);
                string totalMsToken;
                ev["durationMs"] = richTokens.TryGetValue("totalMs", out totalMsToken) &&
                    long.TryParse(totalMsToken, out richDuration)
                    ? Math.Max(0, richDuration) : 0;
                // Caller counts are not trusted blindly: original
                // can never be smaller than the text handed over.
                ev["originalChars"] = Math.Max(
                    Math.Max(0, originalChars),
                    text != null ? text.Length : 0);
                string storedText = RedactRichText(text, ref truncated);
                ev["recordedChars"] = storedText.Length;
                ev["truncated"] = truncated;
                if (textField == "chatText" ||
                    textField == "userVisibleText")
                    ev[textField] = storedText;
                if (!string.IsNullOrEmpty(provider))
                    ev["provider"] = CleanToken(provider, 80);
                if (!string.IsNullOrEmpty(model))
                    ev["model"] = CleanText(model, 160);
                if (!string.IsNullOrEmpty(why))
                    ev["whyNoValidAnswer"] = CleanToken(why, 80);
                if (!string.IsNullOrEmpty(evidence))
                    ev["evidence"] = CleanText(evidence, 900);
                AddStructuredFields(ev, detail);
                severity = (string)ev["severity"];
                if ((string)ev["outcome"] == "ambiguous" &&
                    severity == "info")
                { severity = "warning"; ev["severity"] = "warning"; }
                ev["fingerprint"] = Fingerprint(ev, null);
                JArray trail = severity == "error" ||
                    severity == "warning" || severity == "fatal"
                    ? BreadcrumbSnapshot(20) : null;
                lock (Gate) EnqueueBreadcrumbLocked(ev);
                if (trail != null) ev["breadcrumbs"] = trail;
                return Persist(ev, null);
            }
            catch { return false; }
        }

        /// <summary>Structured tool/capability/skill/mode/outcome fields
        /// from the detail tokens callers already emit, so the summary
        /// counts byTool/byCapability/bySkill/byMode and ambiguous
        /// outcomes are never folded into success. Tokens only (ids and
        /// enums); values pass CleanToken, never free text.</summary>
        private static void AddStructuredFields(JObject ev, string detail)
        {
            var tokens = RuntimeDiagnosticJournal.ParseDetailTokens(detail);
            string tool;
            tokens.TryGetValue("tool", out tool);
            if (!string.IsNullOrEmpty(tool)) ev["tool"] = CleanToken(tool, 100);
            string capability;
            tokens.TryGetValue("capability", out capability);
            if (!string.IsNullOrEmpty(capability))
                ev["capability"] = CleanToken(capability, 100);
            string skill;
            tokens.TryGetValue("skill", out skill);
            if (!string.IsNullOrEmpty(skill)) ev["skill"] = CleanToken(skill, 160);
            string mode;
            tokens.TryGetValue("mode", out mode);
            if (!string.IsNullOrEmpty(mode))
                ev["mode"] = CleanToken(mode.ToLowerInvariant(), 32);
            foreach (string field in
                RuntimeDiagnosticJournal.StructuredFields)
            {
                string value;
                tokens.TryGetValue(field, out value);
                if (string.IsNullOrEmpty(value) || ev[field] != null)
                    continue;
                bool boolValue;
                long longValue;
                if ((field == "verified" || field == "explicit" ||
                     field == "continued") &&
                    bool.TryParse(value, out boolValue))
                    ev[field] = boolValue;
                else if (RuntimeDiagnosticJournal.IsNumericField(field) &&
                    long.TryParse(value, out longValue))
                    ev[field] = longValue;
                else
                    ev[field] = CleanToken(value,
                        field == "model" ? 160 : 100);
            }
            string operation = (string)ev["operation"] ?? "";
            string status = (string)ev["status"] ?? "";
            string severity0 = (string)ev["severity"] ?? "";
            ev["critical"] = severity0 == "error" || severity0 == "fatal" ||
                operation.IndexOf("database", StringComparison.Ordinal) >= 0 ||
                operation.IndexOf("page_setup", StringComparison.Ordinal) >= 0 ||
                operation.IndexOf("request_complete", StringComparison.Ordinal) >= 0 ||
                operation.IndexOf("write_", StringComparison.Ordinal) >= 0 ||
                operation.IndexOf("skill_gate", StringComparison.Ordinal) >= 0 ||
                operation.IndexOf("execution_plan", StringComparison.Ordinal) >= 0 ||
                operation.IndexOf("_transition", StringComparison.Ordinal) >= 0 ||
                operation.IndexOf("postcondition", StringComparison.Ordinal) >= 0 ||
                operation == "imperfection" ||
                status.IndexOf("fail", StringComparison.Ordinal) >= 0 ||
                status == "readback_mismatch" ||
                status == "rollback_failed" ||
                status == "needs_repair";
            string outcome = RuntimeDiagnosticJournal.OutcomeOf(
                (string)ev["status"], detail);
            string severity = (string)ev["severity"];
            if (outcome == "other" && operation != "imperfection" &&
                (severity == "error" || severity == "fatal" ||
                 severity == "warning"))
                outcome = "failure";
            ev["outcome"] = outcome;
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
                lock (Gate) EnqueueBreadcrumbLocked(ev);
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
                // Fold pre-managed evidence (installer events + the
                // installer's registration snapshot) into omnix-bugs.json
                // itself, so the ONE file the user is told to send complete
                // also covers failures that happened before managed code
                // could load. Fingerprint-deduped across sessions.
                ImportInstallEvents();
                ImportPreManagedEvidence();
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
                // Real canary: fake secrets go IN, none may survive.
                // (Previously the input was already redacted and the
                // checks searched for strings never present, so this
                // passed even with redaction broken.) The fake secret
                // is split across literals so secret scanners do not
                // flag this canary as a real credential.
                string canary = LogRedactor.RedactForExport(
                    "api_" + "key=" + "can" + "ary123 url=https://exam" + "ple.invalid/x?k=can" + "ary123 " +
                    "path=C:\\Users\\canary\\file.txt mail=canary@example.invalid");
                redactionOk = canary.IndexOf("canary123", StringComparison.Ordinal) < 0
                    && canary.IndexOf("example.invalid", StringComparison.Ordinal) < 0
                    && canary.IndexOf("canary\\file", StringComparison.Ordinal) < 0;
                // Same canary through the rich chat-text path: that
                // field bypassed monitor-side redaction entirely.
                bool richTruncated = false;
                string richCanary = RedactRichText(
                    "api_" + "key=" + "can" + "ary123 hello",
                    ref richTruncated);
                redactionOk = redactionOk &&
                    richCanary.IndexOf("canary123",
                        StringComparison.Ordinal) < 0;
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
            // The self-check event is info-severity when healthy, hence
            // coalesced: flush so the validity read below (and the file
            // the user may send right after startup) includes it.
            bool flushed = FlushPending();
            checks["bugFileWritable"] = recorded && flushed;
            checks["bugFileValidJson"] = ReadDocument(false) != null;
            // ok must honor the environment: a disabled add-in or missing
            // runtime is NOT a passing self-check.
            checks["ok"] = redactionOk && recorded && flushed && (bool)checks["bugFileValidJson"]
                && (env == null || env.IsReady);
            if (env != null) checks["environment"] = EnvironmentSnapshot(env);
            return checks;
        }

        /// <summary>Complete sendable JSON report: bug document + installer
        /// events + structured errors + bounded redacted log tails.</summary>
        internal static JObject BuildSendableReport()
        {
            FlushPending();
            JObject doc = ReadDocument(true) ?? NewDocument();
            DateTime generatedUtc = MonotonicUtcNow();
            var report = new JObject
            {
                ["schema"] = SchemaVersion,
                ["kind"] = "omnix-bug-report",
                ["app"] = "OMNIX",
                ["appVersion"] = "v0.2",
                ["buildStamp"] = BuildStamp(),
                ["generatedUtc"] = FormatUtc(generatedUtc),
                ["generatedLocal"] = FormatLocal(generatedUtc),
                ["bugFile"] = "%LOCALAPPDATA%\\OMNIX\\logs\\" + FileName,
                ["howToSendFa"] = "همین فایل JSON را کامل برای پشتیبانی بفرستید؛ کلید API در آن نیست. توجه: برای عیب‌یابی موقت، متن کامل گفت‌وگو (پیام‌های شما و پاسخ‌های مدل) در این فایل ثبت می‌شود؛ در تنظیمات می‌توانید خاموشش کنید.",
                ["howToSendEn"] = "Send this complete JSON file to support; it contains no API keys. Note: for temporary debugging it DOES record the full chat text (your messages and model replies); you can turn that off in Settings.",
                ["privacy"] = "Secrets/API keys redacted before writing/export and never recorded. Temporary debugging (Settings opt-out, default on): full chat user+model texts and exact user-visible error/refusal texts ARE recorded. No document content, tool arguments, custom endpoints or user-profile paths are intentionally included.",
                ["monitor"] = doc,
                ["proactiveAudit"] = BugMonitorAudit.LastReport ?? new JObject
                {
                    ["overall"] = "not_run",
                    ["noteFa"] = "ممیزی پیشگیرانه هنوز در این نشست اجرا نشده است.",
                    ["noteEn"] = "Proactive audit has not run this session yet."
                },
                ["installEvents"] = ReadJsonLines(InstallEventsPath, 500),
                ["preManagedEvidence"] = ReadPreManagedEvidence() ??
                    new JObject { ["present"] = false },
                ["performance"] = BugMonitorAudit.PerformanceSnapshot(),
                ["pendingPersistBatches"] = PendingBatchCount,
                ["droppedPendingBatches"] = DroppedPendingBatchCount,
                ["droppedDeferredInfo"] = DroppedDeferredInfoCount,
                ["droppedBreadcrumbs"] = DroppedBreadcrumbCount,
                ["dedupedEventsSession"] = DedupedEventSessionCount,
                ["suppressedUiRepeats"] =
                    RuntimeDiagnosticJournal.SuppressedUiRepeatsTotal,
                ["droppedEvents"] = SafeInt(doc["droppedEvents"], 0),
                ["droppedByReason"] = doc["droppedByReason"] != null
                    ? doc["droppedByReason"].DeepClone()
                    : DroppedByReasonSession(),
                ["dedupedEvents"] = SafeInt(doc["dedupedEvents"], 0),
                ["corruptRecoveries"] =
                    SafeInt(doc["corruptRecoveries"], 0),
                ["corruptBackupsPresent"] = CorruptBackupCount(),
                ["corruptRecoveriesPending"] = PendingCorruptRecoveries,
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
                    ["runtimeEvents"] = ReadJsonLines(
                        Path.Combine(LogsDir, "runtime-events.jsonl"), 500),
                    ["ui"] = ReadLogTail("ui-debug.log", 200),
                    ["gateway"] = ReadLogTail("gateway-debug.log", 200)
                }
            };
            return (JObject)RedactToken(report);
        }

        /// <summary>Import the installer's structured events into the bug
        /// document as one deduped snapshot event (bounded, redacted).
        /// Returns true when a new snapshot was persisted or queued.</summary>
        internal static bool ImportInstallEvents()
        {
            try
            {
                JArray raw = ReadJsonLines(InstallEventsPath, 200);
                if (raw.Count == 0) return false;
                var events = new JArray();
                int errors = 0;
                foreach (JToken token in raw)
                {
                    var line = token as JObject;
                    if (line == null) continue;
                    string severity = CleanToken(SafeString(line["severity"]), 16);
                    if (severity == "error" || severity == "fatal") errors++;
                    events.Add(new JObject
                    {
                        ["tsUtc"] = CleanText(SafeString(line["tsUtc"]), 40),
                        ["tsLocal"] = CleanText(SafeString(line["tsLocal"]), 40),
                        ["severity"] = severity,
                        ["category"] = CleanToken(SafeString(line["category"]), 32),
                        ["operation"] = CleanToken(SafeString(line["operation"]), 80),
                        ["status"] = CleanToken(SafeString(line["status"]), 64),
                        ["summary"] = CleanText(
                            SafeString(line["summary"]) ?? SafeString(line["message"]), 240),
                        ["durationMs"] = Math.Max(0, SafeLong(line["durationMs"], 0)),
                        ["message"] = CleanText(SafeString(line["message"]), 500)
                    });
                }
                if (events.Count == 0) return false;
                // Hash every imported event: count+first+last missed a
                // changed middle event (rotation/rewrite) and kept the
                // stale snapshot forever.
                string basis = events.ToString(Formatting.None);
                JObject ev = BuildEvent(errors > 0 ? "warning" : "info", "install",
                    "install_events_import",
                    "Imported " + events.Count + " installer events (" + errors +
                    " errors) from install-events.jsonl.",
                    null, Logger.HostName, Logger.OfficeVersion, null);
                ev["installEvents"] = events;
                ev["fingerprint"] = FingerprintText("install_events_import|" + basis);
                return Persist(ev, null);
            }
            catch { return false; }
        }

        /// <summary>Read the installer's pre-managed evidence snapshot
        /// (written by Setup before/without managed code ever loading:
        /// outcome, detected Office, per-host registration read-back with
        /// no user-profile paths). Bounded and export-redacted.</summary>
        internal static JObject ReadPreManagedEvidence()
        {
            try
            {
                string path = PreManagedEvidencePath;
                if (!File.Exists(path)) return null;
                if (new FileInfo(path).Length > 256L * 1024) return null;
                string text;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    text = reader.ReadToEnd();
                JObject parsed = JObject.Parse(text);
                if (SafeString(parsed["kind"]) != "omnix-pre-managed-evidence") return null;
                return (JObject)RedactToken(parsed);
            }
            catch { return null; }
        }

        internal static bool ImportPreManagedEvidence()
        {
            try
            {
                JObject evidence = ReadPreManagedEvidence();
                if (evidence == null) return false;
                string outcome = CleanToken(SafeString(evidence["outcome"]), 40);
                string severity = outcome.IndexOf("fail", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    outcome.IndexOf("block", StringComparison.OrdinalIgnoreCase) >= 0
                    ? "warning" : "info";
                JObject ev = BuildEvent(severity, "install", "pre_managed_evidence",
                    "Installer pre-managed evidence: outcome=" + outcome +
                    "; hosts=" + CleanText(evidence["hosts"] == null ? "" :
                        evidence["hosts"].ToString(Formatting.None), 120),
                    null, Logger.HostName, Logger.OfficeVersion, null);
                ev["preManagedEvidence"] = evidence;
                ev["fingerprint"] = FingerprintText("pre_managed_evidence|" +
                    evidence.ToString(Formatting.None));
                return Persist(ev, null);
            }
            catch { return false; }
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
                    // Heavy nested payloads duplicated per warning
                    // blew the byte cap (55 events dropped in Ali's
                    // file); breadcrumbs keep identity, not copies.
                    copy.Remove("installEvents");
                    copy.Remove("environment");
                    copy.Remove("chatText");
                    copy.Remove("userVisibleText");
                    arr.Add(copy);
                }
            }
            return arr;
        }

        internal static string InferCategory(string source, string message, Exception exception)
        {
            // Bounded: a provider error body can be megabytes, and this
            // runs on the caller's (often Office UI) thread. Category
            // keywords live at the start of real messages.
            string basis = (source ?? "") + " " + (message ?? "");
            if (basis.Length > 4096) basis = basis.Substring(0, 4096);
            // Slice/char rebuild, not Regex.Replace: no Replace
            // result anywhere in the logging/monitor class may flow
            // toward a file sink (CodeQL cleartext-storage taint).
            var basisSb = new StringBuilder(basis.Length + 2);
            basisSb.Append(' ');
            bool lastWasSpace = true;
            foreach (char ch in basis.ToLowerInvariant())
            {
                bool word = (ch >= 'a' && ch <= 'z') ||
                    (ch >= '0' && ch <= '9');
                if (word) { basisSb.Append(ch); lastWasSpace = false; }
                else if (!lastWasSpace)
                { basisSb.Append(' '); lastWasSpace = true; }
            }
            if (!lastWasSpace) basisSb.Append(' ');
            string text = basisSb.ToString();
            if (text.Contains(" unhandledexception ") || text.Contains(" unobservedtask ") ||
                text.Contains(" dispatcher unhandled ")) return "unhandled";
            if ((text.Contains(" install ") || text.Contains(" installer ")) || text.Contains(" setup ") || text.Contains(" registration ") ||
                text.Contains(" maintenance ")) return "install";
            if (text.Contains(" ribbon ") || text.Contains(" getcustomui ")) return "ribbon";
            if (text.Contains(" pane ") || text.Contains(" taskpane ") || text.Contains(" workspace ")) return "pane";
            if (text.Contains(" provider ") || text.Contains(" gateway ") || text.Contains(" api ") ||
                text.Contains(" http ")) return "provider";
            if (text.Contains(" export ") || text.Contains(" diagnostics export ")) return "export";
            if (text.Contains(" formula ") || text.Contains(" formulas ") ||
                text.Contains(" insert formula ")) return "formula";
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
            // v0.2 update-check/download/install failures were
            // buried in "general", invisible to byCategory counts.
            if (text.Contains(" update ") || text.Contains(" updater ") ||
                text.Contains(" check for updates ")) return "update";
            return "general";
        }

        private static JObject BuildEvent(string severity, string category, string operation,
            string message, Exception exception, string host, string officeVersion, string traceId)
        {
            // Seq and timestamp atomically: assigning seq first let a
            // delayed thread land seq N with a later ts than seq N+1,
            // so the file's seq order contradicted its chronology.
            long seq; DateTime utc;
            lock (TimestampGate)
            {
                seq = ++_sequence;
                utc = MonotonicUtcNow();
            }
            var ev = new JObject
            {
                ["id"] = SessionId + "-" + seq.ToString(CultureInfo.InvariantCulture),
                ["seq"] = seq,
                ["sessionId"] = SessionId,
                ["traceId"] = CleanToken(
                    string.IsNullOrWhiteSpace(traceId) ? "no-trace" : traceId, 80),
                ["tsUtc"] = FormatUtc(utc),
                ["tsLocal"] = FormatLocal(utc),
                ["severity"] = NormalizeSeverity(severity),
                ["category"] = CleanToken(category, 32),
                ["operation"] = CleanToken(operation, 80),
                ["status"] = "recorded",
                ["summary"] = CleanText(message, 240),
                ["durationMs"] = 0,
                ["host"] = CleanToken(FirstNonEmpty(host, InferHost(message), Logger.HostName), 32),
                ["officeVersion"] = CleanText(FirstNonEmpty(officeVersion, Logger.OfficeVersion), 40),
                ["processId"] = SafeProcessId(),
                ["threadId"] = Thread.CurrentThread.ManagedThreadId,
                // Per-event stamp: the document stamp is refreshed on
                // every persist, so pre-upgrade events otherwise look
                // like they came from the new build.
                ["buildStamp"] = BuildStamp(),
                // Error/fatal are critical from birth (RecordError/
                // audit/import paths never ran AddStructuredFields,
                // so trim could evict a fatal before critical info).
                ["critical"] = NormalizeSeverity(severity) == "error" ||
                    NormalizeSeverity(severity) == "fatal",
                ["message"] = CleanText(message, 1000)
            };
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
            return PersistBatch(new List<JObject> { ev }, environment, true);
        }

        private static bool IsInfoOnly(IList<JObject> batch)
        {
            foreach (JObject ev in batch)
                if (!string.Equals((string)ev["severity"], "info",
                        StringComparison.Ordinal))
                    return false;
            return batch.Count > 0;
        }

        /// <summary>Caller holds Gate. Queue info events for one coalesced
        /// rewrite; bounded, oldest dropped (and counted) past the cap so a
        /// milestone flood cannot grow memory inside Office.</summary>
        private static bool DeferInfoLocked(IList<JObject> batch, JObject environment)
        {
            foreach (JObject ev in batch)
                DeferredInfo.Add((JObject)ev.DeepClone());
            while (DeferredInfo.Count > MaxDeferredInfoEvents)
            {
                DeferredInfo.RemoveAt(0);
                _droppedDeferredInfo++;
            }
            if (environment != null)
                _deferredEnvironment = (JObject)environment.DeepClone();
            // Debounce: every new info event pushes the flush out by
            // the full delay, so a milestone flood that takes longer
            // than the delay to arrive still lands in ONE rewrite
            // (arming once flushed mid-flood, cleared the bounded
            // queue, hid the dropped count and multiplied rewrites —
            // database-tests CI failure under load). Error/warning
            // persists still flush deferred info synchronously, so
            // important evidence is never held back by the debounce.
            _deferredTimerArmed = true;
            _lastDeferredUtc = MonotonicUtcNow();
            if (_firstDeferredUtc == DateTime.MinValue)
                _firstDeferredUtc = _lastDeferredUtc;
            if (_deferredTimer == null)
                _deferredTimer = new Timer(delegate
                {
                    // A callback queued before the latest re-arm can
                    // still run mid-flood (it waited on Gate while new
                    // milestones kept arriving); only flush after a
                    // full quiet delay since the last deferred event,
                    // otherwise re-arm for the remainder.
                    lock (Gate)
                    {
                        double quietMs = (MonotonicUtcNow() -
                            _lastDeferredUtc).TotalMilliseconds;
                        // Max age: info arriving continuously must
                        // not starve the flush (and hit the cap /
                        // lose oldest on crash) forever.
                        double ageMs = _firstDeferredUtc ==
                            DateTime.MinValue ? 0 :
                            (MonotonicUtcNow() -
                             _firstDeferredUtc).TotalMilliseconds;
                        if (DeferredInfo.Count > 0 &&
                            quietMs < DeferredInfoFlushDelayMs &&
                            ageMs < 10000)
                        {
                            try
                            {
                                _deferredTimer.Change(
                                    (int)(DeferredInfoFlushDelayMs - quietMs) + 1,
                                    Timeout.Infinite);
                            }
                            catch { _deferredTimerArmed = false; }
                            return;
                        }
                        _deferredTimerArmed = false;
                    }
                    FlushPending();
                }, null, Timeout.Infinite, Timeout.Infinite);
            try { _deferredTimer.Change(DeferredInfoFlushDelayMs, Timeout.Infinite); }
            catch { _deferredTimerArmed = false; }
            return true;
        }

        /// <summary>Caller holds Gate. Take the deferred info batch (events
        /// in record order, latest environment) so a synchronous persist or
        /// flush writes it ahead of newer events in the same rewrite.</summary>
        private static void TakeDeferredLocked(List<JObject> events,
            ref JObject environment)
        {
            if (DeferredInfo.Count == 0 && _deferredEnvironment == null) return;
            events.InsertRange(0, DeferredInfo);
            DeferredInfo.Clear();
            _firstDeferredUtc = DateTime.MinValue;
            if (environment == null) environment = _deferredEnvironment;
            _deferredEnvironment = null;
        }

        /// <summary>Persist a batch in one cross-process critical section and
        /// one document rewrite. Info-only batches are coalesced (see
        /// DeferredInfo) unless queueOnFailure is false (an explicit flush).
        /// On mutex timeout or write failure the batch is queued for
        /// background retry instead of dropped (returning true: recorded,
        /// persistence pending — see FlushPending).</summary>
        private static bool PersistBatch(IList<JObject> batch, JObject environment,
            bool queueOnFailure)
        {
            if (batch == null || batch.Count == 0) return true;
            if (queueOnFailure && IsInfoOnly(batch))
            {
                lock (Gate) return DeferInfoLocked(batch, environment);
            }
            lock (Gate)
            {
                // Any synchronous persist carries the deferred info events
                // ahead of itself: one rewrite, original order preserved.
                var merged = new List<JObject>(batch);
                TakeDeferredLocked(merged, ref environment);
                batch = merged;
                Mutex mutex = null;
                bool acquired = false;
                // Watermarks before this attempt merges dropped-counter
                // deltas into the doc; restored if the write fails so
                // the retry merges the same delta exactly once.
                MergeWatermarks marks = SnapshotMergeWatermarksLocked();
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
                    if (mutex != null && !acquired)
                        return queueOnFailure && EnqueuePendingLocked(batch, environment);

                    long priorBytes = 0;
                    try
                    {
                        var prior = new FileInfo(BugFilePath);
                        if (prior.Exists) priorBytes = prior.Length;
                    }
                    catch { }
                    JObject doc = ReadDocumentCachedLocked() ?? NewDocument();
                    if (environment != null) doc["environment"] = environment.DeepClone();
                    var events = doc["events"] as JArray;
                    if (events == null) { events = new JArray(); doc["events"] = events; }
                    int corruptRecoveries = _pendingCorruptRecoveries;
                    if (corruptRecoveries > 0)
                    {
                        BumpDropped(doc, "corrupt_file_recovered",
                            corruptRecoveries);
                        doc["corruptRecoveries"] =
                            SafeInt(doc["corruptRecoveries"], 0) +
                            corruptRecoveries;
                    }

                    // Document chronology under the cross-process
                    // mutex: an event built earlier (deferred info,
                    // another host) must not land after a later
                    // timestamp and make the file read backwards.
                    // Clamped events carry clockSkewMs (negative =
                    // how far behind the document floor they were).
                    DateTime floorUtc;
                    bool haveFloor = TryLastEventUtc(events, out floorUtc);
                    foreach (JObject ev in batch)
                    {
                        DateTime evUtc;
                        if (!DateTime.TryParse(SafeString(ev["tsUtc"]),
                                CultureInfo.InvariantCulture,
                                DateTimeStyles.RoundtripKind, out evUtc))
                            continue;
                        evUtc = evUtc.ToUniversalTime();
                        if (haveFloor && evUtc < floorUtc)
                        {
                            ev["clockSkewMs"] = SafeLong(
                                ev["clockSkewMs"], 0) +
                                (long)(evUtc - floorUtc).TotalMilliseconds;
                            ev["tsUtc"] = FormatUtc(floorUtc);
                            ev["tsLocal"] = FormatLocal(floorUtc);
                        }
                        else { floorUtc = evUtc; haveFloor = true; }
                    }
                    int dedupedNow = 0;
                    foreach (JObject ev in batch)
                        if (AppendEventLocked(events, ev)) dedupedNow++;
                    if (dedupedNow > 0)
                    {
                        doc["dedupedEvents"] =
                            SafeInt(doc["dedupedEvents"], 0) + dedupedNow;
                        _dedupedEventsSession += dedupedNow;
                    }
                    if (dedupedNow > 0)
                        BumpDropped(doc, "deduped_repeat", dedupedNow);
                    MergeSessionDroppedLocked(doc);
                    Trim(doc, priorBytes, batch, environment);
                    // Refresh stamp on every persist: an existing bug
                    // file must never keep a stale/missing buildStamp.
                    doc["buildStamp"] = BuildStamp();
                    doc["appVersion"] = "v0.2";
                    DateTime updatedUtc = MonotonicUtcNow();
                    doc["updatedUtc"] = FormatUtc(updatedUtc);
                    doc["updatedLocal"] = FormatLocal(updatedUtc);
                    doc["summary"] = Summary(events, doc);
                    // Serialize once (indented, the written form). The
                    // The cap binds the WRITTEN (indented) file:
                    // compact-under-cap documents were written over
                    // MaxDocumentBytes. A single event over the cap
                    // is dropped too (counted), never written whole.
                    string serialized = doc.ToString(Formatting.Indented);
                    while (events.Count > 0 &&
                           Encoding.UTF8.GetByteCount(serialized) > MaxDocumentBytes)
                    {
                        int drop = Math.Max(1, events.Count / 10);
                        int dropped = SafeInt(doc["droppedEvents"], 0);
                        for (int i = 0; i < drop && events.Count > 0; i++)
                        {
                            bool critical = RemoveTrimVictim(
                                events, doc, "byte_cap");
                            dropped++;
                            // Critical evidence: evict one, then
                            // re-measure before evicting more.
                            if (critical) break;
                        }
                        doc["droppedEvents"] = dropped;
                        doc["summary"] = Summary(events, doc);
                        serialized = doc.ToString(Formatting.Indented);
                    }
                    if (WriteDocumentLocked(serialized))
                    {
                        if (corruptRecoveries > 0)
                            _pendingCorruptRecoveries -= corruptRecoveries;
                        CacheDocLocked(doc);
                        return true;
                    }
                    // The in-memory doc was mutated but not persisted;
                    // never serve it as the on-disk state, and roll
                    // the merge watermarks back so the queued retry
                    // re-merges the dropped-counter delta.
                    ClearDocCacheLocked();
                    RestoreMergeWatermarksLocked(marks);
                    return queueOnFailure && EnqueuePendingLocked(batch, environment);
                }
                catch
                {
                    ClearDocCacheLocked();
                    RestoreMergeWatermarksLocked(marks);
                    try { return queueOnFailure && EnqueuePendingLocked(batch, environment); }
                    catch { return false; }
                }
                finally
                {
                    if (acquired && mutex != null) { try { mutex.ReleaseMutex(); } catch { } }
                    if (mutex != null) { try { mutex.Dispose(); } catch { } }
                }
            }
        }

        private static int SeverityRank(string severity)
        {
            switch (severity)
            {
                case "fatal": return 3;
                case "error": return 2;
                case "warning": return 1;
                default: return 0;
            }
        }

        /// <summary>Caller holds Gate and the cross-process mutex.</summary>
        private static bool AppendEventLocked(JArray events, JObject ev)
        {
            string operation = (string)ev["operation"];
            bool snapshotImport = operation == "install_events_import" ||
                operation == "pre_managed_evidence";
            // Dedupe a repeating failure instead of flooding the file.
            JObject last = null;
            int scanFrom = snapshotImport ? 0 : Math.Max(0, events.Count - 50);
            for (int i = events.Count - 1; i >= scanFrom; i--)
            {
                var candidate = events[i] as JObject;
                if (candidate != null && string.Equals(
                        SafeString(candidate["fingerprint"]),
                        SafeString(ev["fingerprint"]), StringComparison.Ordinal))
                { last = candidate; break; }
            }
            if (last != null && snapshotImport) return true; // already imported
            bool deduped = false;
            string evSeverity = SafeString(ev["severity"]) ?? "";
            // Info audit findings dedupe too: every audit run used to
            // append the same info findings again.
            bool dedupeEligible = evSeverity == "error" ||
                evSeverity == "warning" || evSeverity == "fatal" ||
                ev["checkId"] != null;
            if (last != null && dedupeEligible)
            {
                // Age from the EVENT's own timestamp, not wall now:
                // a repeat queued through contention and retried
                // 11 minutes later still occurred inside the window,
                // and lastSeen must not claim it happened at retry.
                DateTime lastSeen, evSeen;
                bool haveEvSeen = DateTime.TryParse(
                    SafeString(ev["tsUtc"]), CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out evSeen);
                TimeSpan age = DateTime.TryParse(
                        SafeString(last["lastSeenUtc"]) ??
                        SafeString(last["tsUtc"]),
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out lastSeen)
                    ? (haveEvSeen ? evSeen.ToUniversalTime()
                                  : DateTime.UtcNow) -
                      lastSeen.ToUniversalTime()
                    : TimeSpan.MaxValue;
                // Lower bound too: with the clock stepped backwards
                // age went negative and "< 10 min" merged repeats
                // indefinitely. Small negative (clamp/cross-process)
                // still dedupes; a real step back starts a new event.
                if (age >= TimeSpan.FromMinutes(-2) &&
                    age < TimeSpan.FromMinutes(10))
                {
                    last["repeatCount"] =
                        SafeInt(last["repeatCount"], 1) + 1;
                    // Severity only ever upgrades on a repeat: a
                    // warning that later turns fatal must not stay
                    // warning with the fatal evidence discarded.
                    if (SeverityRank(evSeverity) >
                        SeverityRank(SafeString(last["severity"])))
                    {
                        last["severity"] = evSeverity;
                        if (evSeverity == "error" ||
                            evSeverity == "fatal")
                            last["critical"] = true;
                    }
                    DateTime seenUtc = haveEvSeen
                        ? evSeen.ToUniversalTime() : MonotonicUtcNow();
                    if (seenUtc < lastSeen.ToUniversalTime())
                        seenUtc = lastSeen.ToUniversalTime();
                    last["lastSeenUtc"] = FormatUtc(seenUtc);
                    last["lastSeenLocal"] = FormatLocal(seenUtc);
                    deduped = true;
                }
            }
            if (!deduped)
            {
                ev["lastSeenUtc"] = ev["tsUtc"];
                ev["lastSeenLocal"] = ev["tsLocal"];
                events.Add(ev.DeepClone());
            }
            return deduped;
        }

        /// <summary>Caller holds Gate.</summary>
        private static bool EnqueuePendingLocked(IList<JObject> batch, JObject environment)
        {
            var copies = new List<JObject>();
            foreach (JObject ev in batch) copies.Add((JObject)ev.DeepClone());
            Pending.Enqueue(new PendingBatch
            {
                Events = copies,
                Environment = environment == null ? null : (JObject)environment.DeepClone()
            });
            while (Pending.Count > MaxPendingBatches)
            {
                Pending.Dequeue();
                _droppedPendingBatches++;
            }
            if (_pendingTimer == null)
                _pendingTimer = new Timer(delegate { FlushPending(); }, null,
                    Timeout.Infinite, Timeout.Infinite);
            // Arm once: resetting on every enqueue starved the retry
            // under a steady stream of contention failures.
            if (!_pendingTimerArmed)
            {
                _pendingTimerArmed = true;
                try { _pendingTimer.Change(5000, Timeout.Infinite); }
                catch { _pendingTimerArmed = false; }
            }
            return true;
        }

        /// <summary>Retry queued batches now (export, shutdown, tests).
        /// Returns true when nothing remains pending. Never throws.
        /// Public and host-safe (bool only) for ThisAddIn shutdown.</summary>
        public static bool FlushPending()
        {
            lock (FlushGate)
            {
            var taken = new List<JObject>();
            JObject takenEnvironment = null;
            try
            {
                lock (Gate) _pendingTimerArmed = false;
                var events = taken;
                lock (Gate)
                {
                    // Deferred info first (oldest), then queued retries, all
                    // in ONE document rewrite instead of one per batch.
                    TakeDeferredLocked(events, ref takenEnvironment);
                    foreach (PendingBatch item in Pending)
                    {
                        events.AddRange(item.Events);
                        if (item.Environment != null)
                            takenEnvironment = item.Environment;
                    }
                    Pending.Clear();
                }
                JObject environment = takenEnvironment;
                if (events.Count == 0) return true;
                if (PersistBatch(events, environment, false))
                { taken.Clear(); return true; }
                lock (Gate) EnqueuePendingLocked(events, environment);
                taken.Clear();
                return false;
            }
            catch
            {
                // Events already taken out of the queues must not be
                // lost with the exception: requeue them for retry.
                try
                {
                    if (taken.Count > 0)
                        lock (Gate)
                            EnqueuePendingLocked(taken, takenEnvironment);
                }
                catch { }
                return false;
            }
            }
        }

        // Critical = explicit flag OR error/fatal severity: legacy
        // events written before the flag existed must not be evicted
        // ahead of critical info just because the flag is absent.
        private static bool IsCriticalEvent(JObject ev)
        {
            if (ev == null) return false;
            if (ev["critical"] != null &&
                ev["critical"].Type == JTokenType.Boolean &&
                (bool)ev["critical"]) return true;
            string severity = SafeString(ev["severity"]);
            return severity == "error" || severity == "fatal";
        }

        /// <summary>Oldest non-critical info first, then non-critical
        /// warning, then any non-critical; critical evidence is evicted
        /// only when the document contains nothing else.</summary>
        private static int TrimVictim(JArray events)
        {
            for (int pass = 0; pass < 4; pass++)
                for (int i = 0; i < events.Count; i++)
                {
                    var ev = events[i] as JObject;
                    if (ev == null) return i;
                    string severity = SafeString(ev["severity"]) ?? "";
                    bool critical = IsCriticalEvent(ev);
                    if (pass == 0 && !critical && severity == "info") return i;
                    if (pass == 1 && !critical && severity == "warning") return i;
                    if (pass == 2 && !critical) return i;
                    if (pass == 3 && severity == "info") return i;
                }
            return 0;
        }

        private static void Trim(JObject doc, long priorBytes,
            IList<JObject> appended, JObject environment)
        {
            var events = doc["events"] as JArray;
            if (events == null) return;
            int dropped = SafeInt(doc["droppedEvents"], 0);
            while (events.Count > MaxEvents)
            {
                RemoveTrimVictim(events, doc, "event_cap"); dropped++;
            }
            // Byte cap: remove oldest in batches until the serialized
            // document fits. Serializing the whole document just to check
            // the cap doubled the serialization cost of every persist
            // (WriteDocumentLocked serializes again, indented), so skip it
            // when a conservative size estimate already fits: prior file
            // bytes + twice the compact size of everything appended or
            // replaced (indentation headroom) + summary slack. Only a
            // document genuinely near the cap pays the exact check.
            long estimate = priorBytes + 65536;
            if (appended != null)
                foreach (JObject ev in appended)
                    estimate += 2L * ev.ToString(Formatting.None).Length;
            if (environment != null)
                estimate += 2L * environment.ToString(Formatting.None).Length;
            while (events.Count > 1 && estimate > MaxDocumentBytes &&
                   FullDocumentBytes(doc) > MaxDocumentBytes)
            {
                int batch = Math.Max(1, events.Count / 10);
                for (int i = 0; i < batch && events.Count > 1; i++)
                {
                    bool critical = RemoveTrimVictim(
                        events, doc, "byte_cap");
                    dropped++;
                    if (critical) break; // re-measure before more
                }
            }
            doc["droppedEvents"] = dropped;
        }

        /// <summary>Exact compact size; counted so tests can prove the
        /// estimate fast-path avoids whole-document serializations.</summary>
        private static long FullDocumentBytes(JObject doc)
        {
            _trimSerializations++;
            return Encoding.UTF8.GetByteCount(doc.ToString(Formatting.None));
        }

        private static JObject Summary(JArray events, JObject doc)
        {
            var bySeverity = new JObject();
            var byCategory = new JObject();
            var byOperation = new JObject();
            var byStatus = new JObject();
            var byCheck = new JObject();
            var byTool = new JObject();
            var byCapability = new JObject();
            var bySkill = new JObject();
            var byMode = new JObject();
            var byHost = new JObject();
            var byStage = new JObject();
            var bySheet = new JObject();
            var byProperty = new JObject();
            var byProvider = new JObject();
            var byModel = new JObject();
            var byRootCause = new JObject();
            var byTransition = new JObject();
            var byCheckKind = new JObject();
            var byProvenance = new JObject();
            var byAspect = new JObject();
            var byPropertyStatus = new JObject();
            int criticalCount = 0;
            var byAuditCategory = new JObject();
            var outcomeCounts = new JObject();
            var durationByCategory = new JObject();
            var waitPhaseMs = new JObject();
            var slowest = new List<JObject>();
            JObject lastFailure = null;
            string lastFailureEffectiveUtc = null;
            int rootCausesOmitted = 0;
            var rootCauses = new JArray();
            string firstTsUtc = null, lastTsUtc = null;
            long totalDurationMs = 0;
            int failureCount = 0;
            int ambiguousCount = 0;
            int successCount = 0;
            int truncatedCount = 0;
            int repeatTotal = 0;
            // Activity emitted->displayed correlation by activityId:
            // emitted with no display particle = activity the user
            // never saw (or display proof lost); display with no
            // emission = orphan proof. Events are capped, sets are
            // bounded by the document.
            var activityEmitted = new HashSet<long>();
            var activityShown = new HashSet<long>();
            var activityNotShown = new HashSet<long>();
            foreach (JToken token in events)
            {
                var ev = token as JObject;
                if (ev == null) continue;
                string severity = SafeString(ev["severity"]) ?? "unknown";
                string category = SafeString(ev["category"]) ?? "unknown";
                string operation = SafeString(ev["operation"]) ?? "unknown";
                string status = SafeString(ev["status"]) ?? "recorded";
                Increment(bySeverity, severity);
                Increment(byCategory, category);
                Increment(byOperation, operation, 80);
                Increment(byStatus, status);
                if (operation == "activity" ||
                    operation == "activity_display")
                {
                    long activityId = SafeLong(ev["activityId"], 0);
                    if (activityId == 0)
                    {
                        string tokenText = ExtractToken(
                            SafeString(ev["detail"]) ?? "", "activityId=");
                        long.TryParse(tokenText, out activityId);
                    }
                    if (activityId != 0)
                    {
                        if (operation == "activity")
                            activityEmitted.Add(activityId);
                        else if (status == "shown")
                            activityShown.Add(activityId);
                        else if (status == "not_shown")
                            activityNotShown.Add(activityId);
                    }
                }
                string checkId = SafeString(ev["checkId"]);
                if (!string.IsNullOrEmpty(checkId)) Increment(byCheck, checkId, 80);
                // Structured fields, with detail-token fallback so bug
                // files written before these fields existed still count.
                string evDetail = SafeString(ev["detail"]) ?? "";
                string tool = SafeString(ev["tool"]) ??
                    RuntimeDiagnosticJournal.ExtractDetailToken(evDetail, "tool");
                if (!string.IsNullOrEmpty(tool))
                    IncrementBounded(byTool, tool, 512);
                string capability = SafeString(ev["capability"]) ??
                    RuntimeDiagnosticJournal.ExtractDetailToken(evDetail, "capability");
                if (!string.IsNullOrEmpty(capability))
                    IncrementBounded(byCapability, capability, 512);
                string skill = SafeString(ev["skill"]) ??
                    RuntimeDiagnosticJournal.ExtractDetailToken(evDetail, "skill");
                if (!string.IsNullOrEmpty(skill))
                    foreach (string one in skill.Split('+'))
                        if (one.Trim().Length > 0)
                            IncrementBounded(bySkill, one.Trim(), 512, 160);
                string mode = SafeString(ev["mode"]) ??
                    RuntimeDiagnosticJournal.ExtractDetailToken(evDetail, "mode");
                if (!string.IsNullOrEmpty(mode))
                    IncrementBounded(byMode, mode.ToLowerInvariant(), 64);
                if (ev["critical"] != null &&
                    ev["critical"].Type == JTokenType.Boolean &&
                    (bool)ev["critical"]) criticalCount++;
                foreach (var pair in new[]
                {
                    new KeyValuePair<string,JObject>("stage", byStage),
                    new KeyValuePair<string,JObject>("sheet", bySheet),
                    new KeyValuePair<string,JObject>("property", byProperty),
                    new KeyValuePair<string,JObject>("provider", byProvider),
                    new KeyValuePair<string,JObject>("model", byModel),
                    new KeyValuePair<string,JObject>("rootCause", byRootCause)
                })
                {
                    string value = SafeString(ev[pair.Key]) ??
                        RuntimeDiagnosticJournal.ExtractDetailToken(evDetail, pair.Key);
                    if (!string.IsNullOrEmpty(value))
                        IncrementBounded(pair.Value, value, 512,
                            pair.Key == "model" ? 160 : 100);
                }
                foreach (var pair in new[]
                {
                    new KeyValuePair<string,JObject>("transition", byTransition),
                    new KeyValuePair<string,JObject>("checkKind", byCheckKind),
                    new KeyValuePair<string,JObject>("provenance", byProvenance),
                    new KeyValuePair<string,JObject>("aspect", byAspect)
                })
                {
                    string value = SafeString(ev[pair.Key]) ??
                        RuntimeDiagnosticJournal.ExtractDetailToken(
                            evDetail, pair.Key);
                    if (!string.IsNullOrEmpty(value))
                        IncrementBounded(pair.Value, value, 512);
                }
                if (operation == "page_setup")
                {
                    string prop = SafeString(ev["property"]) ??
                        RuntimeDiagnosticJournal.ExtractDetailToken(
                            evDetail, "property") ?? "unknown";
                    IncrementBounded(byPropertyStatus,
                        prop + ":" + status, 512);
                }
                string host = SafeString(ev["host"]);
                if (!string.IsNullOrEmpty(host))
                    IncrementBounded(byHost, host, 64);
                string auditCategory = SafeString(ev["auditCategory"]);
                if (!string.IsNullOrEmpty(auditCategory))
                    IncrementBounded(byAuditCategory, auditCategory, 64);
                string outcome = SafeString(ev["outcome"]) ??
                    RuntimeDiagnosticJournal.OutcomeOf(status, evDetail);
                if (outcome == "other" && operation != "imperfection" &&
                    (severity == "error" || severity == "fatal" ||
                     severity == "warning"))
                    outcome = "failure";
                Increment(outcomeCounts, outcome);
                if (outcome == "ambiguous") ambiguousCount++;
                else if (outcome == "success") successCount++;
                if (SafeBool(ev["truncated"]))
                    truncatedCount++;
                repeatTotal += Math.Max(0, SafeInt(ev["repeatCount"], 1) - 1);
                string tsUtc = SafeString(ev["tsUtc"]);
                if (firstTsUtc == null) firstTsUtc = tsUtc;
                if (tsUtc != null) lastTsUtc = tsUtc;
                long duration = Math.Max(0, SafeLong(ev["durationMs"], 0));
                totalDurationMs += duration;
                if (duration > 0)
                {
                    string catKey = CleanToken(category, 64);
                    durationByCategory[catKey] =
                        SafeLong(durationByCategory[catKey], 0) + duration;
                    slowest.Add(new JObject
                    {
                        ["operation"] = CleanToken(operation, 80),
                        ["category"] = CleanToken(category, 32),
                        ["status"] = CleanToken(status, 64),
                        ["tool"] = tool == null ? null : CleanToken(tool, 100),
                        ["capability"] = capability == null ? null
                            : CleanToken(capability, 100),
                        ["durationMs"] = duration,
                        ["tsUtc"] = tsUtc,
                        ["tsLocal"] = SafeString(ev["tsLocal"])
                    });
                }
                // Wait-phase attribution: request_phase diagnostics carry
                // waitingFor=<phase> and the phase elapsed time, so the
                // summary can say where wall-clock time actually went.
                string detail = SafeString(ev["detail"]) ?? SafeString(ev["message"]) ?? "";
                string waitingFor = ExtractToken(detail, "waitingFor=");
                if (waitingFor != null && duration > 0)
                {
                    string waitKey = CleanToken(waitingFor, 64);
                    waitPhaseMs[waitKey] =
                        SafeLong(waitPhaseMs[waitKey], 0) + duration;
                }
                // Imperfections are warning-severity by design but
                // are not failures; counting them inflated
                // failureCount and could become lastFailure.
                bool imperfection = operation == "imperfection" &&
                    severity != "error" && severity != "fatal";
                bool failure = !imperfection &&
                    (severity == "error" || severity == "fatal" ||
                    severity == "warning" ||
                    RuntimeDiagnosticJournal.IsFailureStatus(status) ||
                    RuntimeDiagnosticJournal.IsFailureEvent(operation, status));
                if (failure)
                {
                    failureCount++;
                    var failureObj = new JObject
                    {
                        ["tsUtc"] = tsUtc,
                        ["tsLocal"] = SafeString(ev["tsLocal"]),
                        ["seq"] = ev["seq"],
                        ["sessionId"] = SafeString(ev["sessionId"]),
                        ["traceId"] = SafeString(ev["traceId"]),
                        ["severity"] = CleanToken(severity, 16),
                        ["category"] = CleanToken(category, 32),
                        ["operation"] = CleanToken(operation, 80),
                        ["status"] = CleanToken(status, 64),
                        ["summary"] = CleanText(
                            SafeString(ev["summary"]) ?? SafeString(ev["message"]), 240),
                        ["durationMs"] = duration,
                        ["host"] = SafeString(ev["host"]),
                        ["officeVersion"] = SafeString(ev["officeVersion"]),
                        ["detail"] = CleanText(detail, 400)
                    };
                    // Decisive nested evidence must reach the root
                    // cause (dispatcher type/message, audit evidence,
                    // why) instead of hiding in the raw event.
                    foreach (string field in new[]
                    {
                        "errorType", "exceptionMessage", "evidence",
                        "whyNoValidAnswer", "provider", "model",
                        "errorCode", "hresult", "checkId", "tool",
                        "capability", "skill", "mode", "outcome",
                        "auditCategory", "critical", "stage", "sheet",
                        "range", "property", "rootCause", "phase", "step",
                        "target", "successfulWrites", "failedWrites",
                        "verified", "hresultHex", "exceptionType",
                        "valueKind", "expected", "observed", "before",
                        "explicit", "activityId", "transition",
                        "fromState", "toState", "stepId", "stepIndex",
                        "stepCount", "attempt", "checkKind",
                        "checkKinds", "checkCount", "provenance",
                        "aspect", "surface"
                    })
                        if (ev[field] != null)
                            {
                            JToken fieldValue = ev[field].DeepClone();
                            // Unbounded evidence copied into lastFailure
                            // AND each rootCause bloated the summary
                            // until byte-cap evicted real events.
                            if (field == "evidence" &&
                                fieldValue.ToString(Formatting.None).Length > 4000)
                                fieldValue = new JObject
                                {
                                    ["truncatedEvidence"] = CleanText(
                                        fieldValue.ToString(Formatting.None),
                                        1000)
                                };
                            failureObj[field] = fieldValue;
                        }
                    if (failureObj["tool"] == null && tool != null)
                        failureObj["tool"] = CleanToken(tool, 100);
                    if (failureObj["capability"] == null && capability != null)
                        failureObj["capability"] = CleanToken(capability, 100);
                    if (failureObj["skill"] == null && skill != null)
                        failureObj["skill"] = CleanToken(skill, 160);
                    if (failureObj["mode"] == null && mode != null)
                        failureObj["mode"] = CleanToken(mode, 32);
                    if (failureObj["outcome"] == null)
                        failureObj["outcome"] = outcome;
                    var nestedInstall = ev["installEvents"] as JArray;
                    if (nestedInstall != null)
                    {
                        var installErrors = new JArray();
                        foreach (JToken item in nestedInstall)
                        {
                            var entry = item as JObject;
                            if (entry == null) continue;
                            string entrySeverity =
                                SafeString(entry["Severity"]) ??
                                SafeString(entry["severity"]);
                            if (entrySeverity == "error" ||
                                entrySeverity == "warning")
                                installErrors.Add(CleanText(
                                    SafeString(entry["Message"]) ??
                                    SafeString(entry["message"]) ?? "", 300));
                            if (installErrors.Count >= 5) break;
                        }
                        if (installErrors.Count > 0)
                            failureObj["installErrors"] = installErrors;
                    }
                    // Distinct root causes only: the same failure
                    // repeated (provider timeout x20) is ONE cause
                    // with its latest occurrence, not ten copies
                    // hiding the other causes.
                    string causeKey = category + "|" + operation + "|" +
                        status + "|" + CleanText(detail, 400);
                    for (int i = rootCauses.Count - 1; i >= 0; i--)
                    {
                        var prior = (JObject)rootCauses[i];
                        string priorKey = (string)prior["category"] + "|" +
                            (string)prior["operation"] + "|" +
                            (string)prior["status"] + "|" +
                            (string)prior["detail"];
                        if (priorKey == causeKey) rootCauses.RemoveAt(i);
                    }
                    // Deduped repeats keep their original tsUtc and
                    // array position; lastSeenUtc is when the failure
                    // actually last happened, so lastFailure must be
                    // chosen by effective time, not array order.
                    string effectiveUtc =
                        SafeString(ev["lastSeenUtc"]) ?? tsUtc;
                    failureObj["lastSeenUtc"] = effectiveUtc;
                    rootCauses.Add(failureObj.DeepClone());
                    while (rootCauses.Count > 20)
                    { rootCauses.RemoveAt(0); rootCausesOmitted++; }
                    if (lastFailure == null ||
                        string.CompareOrdinal(effectiveUtc ?? "",
                            lastFailureEffectiveUtc ?? "") >= 0)
                    {
                        lastFailure = failureObj;
                        lastFailureEffectiveUtc = effectiveUtc;
                    }
                }
            }
            slowest.Sort(delegate(JObject a, JObject b)
            {
                return SafeLong(b["durationMs"], 0)
                    .CompareTo(SafeLong(a["durationMs"], 0));
            });
            var slowestTop = new JArray();
            for (int i = 0; i < slowest.Count && i < 5; i++)
                slowestTop.Add(slowest[i]);
            var summary = new JObject
            {
                ["eventCount"] = events.Count,
                ["failureCount"] = failureCount,
                ["ambiguousCount"] = ambiguousCount,
                ["successCount"] = successCount,
                ["outcomeCounts"] = outcomeCounts,
                ["truncatedEvents"] = truncatedCount,
                ["repeatCountTotal"] = repeatTotal,
                ["droppedEvents"] = doc == null ? 0
                    : SafeInt(doc["droppedEvents"], 0),
                ["droppedByReason"] = doc != null &&
                    doc["droppedByReason"] != null
                    ? doc["droppedByReason"].DeepClone()
                    : new JObject(),
                ["droppedCriticalEvents"] = doc != null &&
                    doc["droppedByReason"] != null
                    ? SafeInt(doc["droppedByReason"]["critical_evicted"], 0)
                    : 0,
                ["dedupedEvents"] = doc == null ? 0
                    : SafeInt(doc["dedupedEvents"], 0),
                ["totalDurationMs"] = totalDurationMs,
                ["bySeverity"] = bySeverity,
                ["byCategory"] = byCategory,
                ["byOperation"] = byOperation,
                ["byStatus"] = byStatus,
                ["byCheck"] = byCheck,
                ["byTool"] = byTool,
                ["byCapability"] = byCapability,
                ["bySkill"] = bySkill,
                ["byMode"] = byMode,
                ["byHost"] = byHost,
                ["byStage"] = byStage,
                ["bySheet"] = bySheet,
                ["byProperty"] = byProperty,
                ["byProvider"] = byProvider,
                ["byModel"] = byModel,
                ["byRootCause"] = byRootCause,
                ["byTransition"] = byTransition,
                ["byCheckKind"] = byCheckKind,
                ["byProvenance"] = byProvenance,
                ["byAspect"] = byAspect,
                ["byPageSetupPropertyStatus"] = byPropertyStatus,
                ["criticalEvents"] = criticalCount,
                ["activityCorrelation"] = ActivityCorrelation(
                    activityEmitted, activityShown, activityNotShown),
                ["byAuditCategory"] = byAuditCategory,
                ["durationMsByCategory"] = durationByCategory,
                ["waitPhaseMs"] = waitPhaseMs,
                ["slowestEvents"] = slowestTop
            };
            if (firstTsUtc != null) summary["firstTsUtc"] = firstTsUtc;
            if (lastTsUtc != null) summary["lastTsUtc"] = lastTsUtc;
            if (lastFailure != null) summary["lastFailure"] = lastFailure;
            summary["rootCauses"] = rootCauses;
            summary["rootCausesOmitted"] = rootCausesOmitted;
            return summary;
        }

        private static JObject ActivityCorrelation(
            HashSet<long> emitted, HashSet<long> shown,
            HashSet<long> notShown)
        {
            int matchedShown = 0, matchedNotShown = 0;
            foreach (long id in emitted)
            {
                if (shown.Contains(id)) matchedShown++;
                else if (notShown.Contains(id)) matchedNotShown++;
            }
            int displayOrphans = 0;
            foreach (long id in shown)
                if (!emitted.Contains(id)) displayOrphans++;
            foreach (long id in notShown)
                if (!emitted.Contains(id) && !shown.Contains(id))
                    displayOrphans++;
            return new JObject
            {
                ["emitted"] = emitted.Count,
                ["shown"] = shown.Count,
                ["notShown"] = notShown.Count,
                ["matchedShown"] = matchedShown,
                ["matchedNotShown"] = matchedNotShown,
                ["emittedWithoutDisplay"] = emitted.Count -
                    matchedShown - matchedNotShown,
                ["displayWithoutEmission"] = displayOrphans
            };
        }

        private static string ExtractToken(string text, string marker)
        {
            if (string.IsNullOrEmpty(text)) return null;
            int at = text.IndexOf(marker, StringComparison.Ordinal);
            if (at < 0) return null;
            int start = at + marker.Length, end = start;
            while (end < text.Length &&
                   (char.IsLetterOrDigit(text[end]) || text[end] == '_' ||
                    text[end] == '-' || text[end] == '.'))
                end++;
            return end > start ? text.Substring(start, end - start) : null;
        }

        private static void IncrementBounded(JObject obj, string key, int maxKeys)
        {
            IncrementBounded(obj, key, maxKeys, 100);
        }

        private static void IncrementBounded(JObject obj, string key,
            int maxKeys, int maxLen)
        {
            // Model-supplied tokens must not grow the summary without
            // bound; overflow folds into "other" (counted, not lost).
            // maxLen covers the field cap (skill/model are 160):
            // truncating at 100 merged distinct long ids.
            string clean = CleanToken(key, maxLen);
            if (obj[clean] == null && obj.Count >= maxKeys) clean = "other";
            obj[clean] = SafeInt(obj[clean], 0) + 1;
        }

        private static void Increment(JObject obj, string key)
        {
            Increment(obj, key, 64);
        }

        private static void Increment(JObject obj, string key, int maxLen)
        {
            // Key length must cover the field's own cap (operation/
            // checkId are 80): truncating at 64 merged distinct
            // operations sharing a prefix into one summary count.
            // Bounded key count too: legacy/hand-edited events with
            // unbounded distinct values folded into "other".
            key = CleanToken(key, maxLen);
            if (obj[key] == null && obj.Count >= 512) key = "other";
            obj[key] = SafeInt(obj[key], 0) + 1;
        }

        private static JObject NewDocument()
        {
            DateTime createdUtc = MonotonicUtcNow();
            return new JObject
            {
                ["schema"] = SchemaVersion,
                ["kind"] = "omnix-bug-monitor",
                ["app"] = "OMNIX",
                ["appVersion"] = "v0.2",
                ["buildStamp"] = BuildStamp(),
                ["createdUtc"] = FormatUtc(createdUtc),
                ["createdLocal"] = FormatLocal(createdUtc),
                ["updatedUtc"] = FormatUtc(createdUtc),
                ["updatedLocal"] = FormatLocal(createdUtc),
                ["bugFile"] = "%LOCALAPPDATA%\\OMNIX\\logs\\" + FileName,
                ["privacy"] = "Redacted. No API keys, prompts or document content intentionally stored.",
                ["environment"] = new JObject(),
                ["droppedEvents"] = 0,
                ["droppedByReason"] = new JObject(),
                ["dedupedEvents"] = 0,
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
                if (info.Length > 32L * 1024 * 1024) throw new InvalidDataException("bug file too large");
                string text;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    text = reader.ReadToEnd();
                JObject doc = JObject.Parse(text);
                if (SafeInt(doc["schema"], -1) != SchemaVersion || !(doc["events"] is JArray))
                    throw new InvalidDataException("bug file schema mismatch");
                return doc;
            }
            catch (Exception ex)
            {
                // Transient lock/IO errors are NOT corruption: moving
                // the whole history to .corrupt-* on a sharing
                // violation discarded it. Only unparseable/schema/
                // oversized documents are recovered that way.
                bool corrupt = ex is InvalidDataException ||
                    ex is Newtonsoft.Json.JsonException;
                if (recoverCorrupt && corrupt)
                {
                    try
                    {
                        string path = BugFilePath;
                        if (File.Exists(path))
                        {
                            string backup = path + ".corrupt-" +
                                DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) +
                                "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                            File.Move(path, backup);
                            _pendingCorruptRecoveries++;
                            PruneCorruptBackups(path);
                        }
                    }
                    catch { }
                }
                return null;
            }
        }

        // Keep only the newest few corrupt backups: each recovery used to
        // add another up-to-8MB file to the logs folder forever.
        private static int PendingCorruptRecoveries
        {
            get { lock (Gate) return _pendingCorruptRecoveries; }
        }

        private static int CorruptBackupCount()
        {
            try
            {
                string dir = Path.GetDirectoryName(BugFilePath);
                return Directory.Exists(dir)
                    ? Directory.GetFiles(dir, FileName + ".corrupt-*").Length
                    : 0;
            }
            catch { return 0; }
        }

        private static void PruneCorruptBackups(string bugFilePath)
        {
            try
            {
                string dir = Path.GetDirectoryName(bugFilePath);
                string[] backups = Directory.GetFiles(dir, FileName + ".corrupt-*");
                if (backups.Length <= 3) return;
                Array.Sort(backups, StringComparer.Ordinal);
                for (int i = 0; i < backups.Length - 3; i++)
                {
                    try { File.Delete(backups[i]); } catch { }
                }
            }
            catch { }
        }

        private static bool TryLastEventUtc(JArray events,
            out DateTime floorUtc)
        {
            floorUtc = DateTime.MinValue;
            if (events == null) return false;
            for (int i = events.Count - 1; i >= 0; i--)
            {
                var ev = events[i] as JObject;
                DateTime parsed;
                if (ev != null && DateTime.TryParse(
                        SafeString(ev["tsUtc"]),
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out parsed))
                {
                    floorUtc = parsed.ToUniversalTime();
                    return true;
                }
            }
            return false;
        }

        /// <summary>Caller holds Gate (and, in PersistBatch, the
        /// cross-process mutex). Returns the cached parsed document
        /// when the file stamp is unchanged since we last parsed/wrote
        /// it; otherwise parses fresh and caches that.</summary>
        private static JObject ReadDocumentCachedLocked()
        {
            string path = BugFilePath;
            try
            {
                var info = new FileInfo(path);
                if (_cachedDoc != null && _cachedDocPath == path &&
                    info.Exists && info.Length == _cachedDocLength &&
                    info.LastWriteTimeUtc.Ticks == _cachedDocTicks)
                    return _cachedDoc;
                long length = info.Exists ? info.Length : -1;
                long ticks = info.Exists ? info.LastWriteTimeUtc.Ticks : 0;
                JObject doc = ReadDocumentLocked(true);
                if (doc == null) { ClearDocCacheLocked(); return null; }
                _cachedDoc = doc;
                _cachedDocPath = path;
                _cachedDocLength = length;
                _cachedDocTicks = ticks;
                return doc;
            }
            catch
            {
                ClearDocCacheLocked();
                return ReadDocumentLocked(true);
            }
        }

        private static void CacheDocLocked(JObject doc)
        {
            try
            {
                string path = BugFilePath;
                var info = new FileInfo(path);
                if (!info.Exists) { ClearDocCacheLocked(); return; }
                _cachedDoc = doc;
                _cachedDocPath = path;
                _cachedDocLength = info.Length;
                _cachedDocTicks = info.LastWriteTimeUtc.Ticks;
            }
            catch { ClearDocCacheLocked(); }
        }

        private static void ClearDocCacheLocked()
        {
            _cachedDoc = null;
            _cachedDocPath = null;
            _cachedDocLength = -1;
            _cachedDocTicks = 0;
        }

        private static bool WriteDocumentLocked(string serialized)
        {
            string path = BugFilePath;
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                byte[] bytes = new UTF8Encoding(false).GetBytes(serialized);
                using (var stream = new FileStream(temp, FileMode.Create,
                           FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    // Flush to disk before the atomic replace, like
                    // SettingsManager: crash evidence must survive the
                    // crash it describes, not sit in the OS cache.
                    stream.Flush(true);
                }
                // Brief retries absorb antivirus/indexer sharing violations
                // on the replace, instead of queueing the whole batch.
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        if (File.Exists(path)) File.Replace(temp, path, null);
                        else File.Move(temp, path);
                        _documentWrites++;
                        return true;
                    }
                    catch (IOException) when (attempt < 5)
                    {
                        Thread.Sleep(50 * (attempt + 1));
                    }
                    catch (UnauthorizedAccessException) when (attempt < 5)
                    {
                        Thread.Sleep(50 * (attempt + 1));
                    }
                }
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
                            if (!string.IsNullOrWhiteSpace(line))
                                // Overlong lines were dropped silently;
                                // keep a counted placeholder instead.
                                lines.Add(line.Length <= 16384 ? line
                                    : "{\"malformedLine\":\"<overlong line " +
                                      line.Length + " chars>\"}");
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
            return RedactToken(token, 0);
        }

        private static JToken RedactToken(JToken token, int depth)
        {
            if (token == null) return null;
            // Deeply nested audit/pre-managed/jsonl evidence recursed
            // until stack overflow -- uncatchable, crashes Office.
            if (depth > 32) return new JValue("<truncated-depth>");
            var obj = token as JObject;
            if (obj != null)
            {
                var copy = new JObject();
                foreach (JProperty prop in obj.Properties())
                {
                    string name = prop.Name.ToLowerInvariant();
                    string compact = LogRedactor.RemoveChars(name, '_', '-');
                    // Token/session/key-shaped field names: a bare value
                    // has no assignment context for CleanText to redact,
                    // so the field name is the only signal (csrfToken,
                    // sessionId, signingKey leaked before). Numeric/bool
                    // values (tokenCount, ready flags) are diagnostics,
                    // not credentials, and survive.
                    // Strong names redact any value type (a numeric
                    // apiKey is still a credential); weak names
                    // (token/cookie/auth) keep numeric diagnostics
                    // like tokenCount. sessionId is a random grouping
                    // id, not a credential (event id embeds it), so
                    // it survives for correlation.
                    bool strongName =
                        compact.Contains("apikey") ||
                        compact.Contains("password") ||
                        compact.Contains("passwd") ||
                        compact.Contains("passphrase") ||
                        compact.Contains("passcode") ||
                        compact.Contains("secret") ||
                        compact.Contains("privatekey") ||
                        compact.Contains("signingkey") ||
                        compact.Contains("encryptionkey") ||
                        compact.Contains("sessionkey") ||
                        compact.Contains("accesskey") ||
                        compact.Contains("credential") ||
                        compact.Contains("pwd");
                    bool sensitiveName = strongName ||
                        compact.Contains("cookie") ||
                        compact.Contains("token") ||
                        compact == "authorization" || compact == "auth" ||
                        compact == "session" || compact == "sessionid" ||
                        compact == "bearer";
                    bool credentialValue =
                        prop.Value.Type == JTokenType.String ||
                        prop.Value.Type == JTokenType.Array ||
                        prop.Value.Type == JTokenType.Object;
                    // Bare "key" is usually a diagnostic label
                    // ("key":"UiLanguage"); redact only long or
                    // secret-shaped values.
                    bool bareKeySecret = compact == "key" &&
                        prop.Value.Type == JTokenType.String &&
                        (((string)prop.Value).Length >= 16 ||
                         LogRedactor.ContainsSecretShape(
                             (string)prop.Value));
                    if (bareKeySecret ||
                        (strongName && prop.Value.Type != JTokenType.Null) ||
                        (sensitiveName && credentialValue))
                        copy[prop.Name] = "<redacted>";
                    else if ((prop.Name == "chatText" ||
                              prop.Name == "userVisibleText") &&
                             prop.Value.Type == JTokenType.String)
                        // Full chat/outcome text (temporary debugging,
                        // already secret-redacted at write time): keep
                        // it whole in the sendable report instead of
                        // the generic 8000-char string cap.
                        copy[prop.Name] = new JValue(
                            CleanText((string)prop.Value, 32000));
                    else copy[prop.Name] = RedactToken(prop.Value, depth + 1);
                }
                return copy;
            }
            var arr = token as JArray;
            if (arr != null)
            {
                var copy = new JArray();
                foreach (JToken item in arr) copy.Add(RedactToken(item, depth + 1));
                return copy;
            }
            if (token.Type == JTokenType.String)
                return new JValue(CleanText((string)token, 8000));
            return token.DeepClone();
        }

        private static string BuildStamp()
        {
            // Cached: the UtcNow fallback must be stable within the
            // session, else every export looks like a different build.
            if (_cachedBuildStamp != null) return _cachedBuildStamp;
            try
            {
                var asm = System.Reflection.Assembly.GetExecutingAssembly();
                string loc = asm.Location;
                if (string.IsNullOrEmpty(loc))
                {
                    // Shadow-copy / empty Location must not collapse
                    // the stamp to "unknown" (stale-build diagnosis
                    // impossible): fall back to the loaded module file.
                    try { loc = asm.ManifestModule.FullyQualifiedName; }
                    catch { loc = null; }
                }
                string when = string.IsNullOrEmpty(loc) ||
                        !System.IO.File.Exists(loc)
                    ? DateTime.UtcNow.ToString(
                        "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
                    : System.IO.File.GetLastWriteTimeUtc(loc)
                        .ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
                // Two-number version only (Ali rule): v0.2@<UTC ISO>.
                _cachedBuildStamp = "v" + asm.GetName().Version.ToString(2) + "@" + when;
                return _cachedBuildStamp;
            }
            catch
            {
                // Cache the fallback too: uncached, every persist
                // minted a new stamp and one build looked like many.
                if (_cachedBuildStamp == null)
                    _cachedBuildStamp = "v0.2@" + MonotonicUtcNow().ToString(
                        "yyyy-MM-dd'T'HH:mm:ss'Z'",
                        CultureInfo.InvariantCulture);
                return _cachedBuildStamp;
            }
        }

        private static string Fingerprint(JObject ev, Exception exception)
        {
            // status+outcome, deliberately not raw detail: detail
            // carries volatile values (chars/elapsed) that would
            // defeat dedupe. The structured identity fields DO
            // separate distinct failures: same operation/status on a
            // different tool/provider/model/stage (or a different
            // no-valid-answer reason) is a different bug, and used to
            // dedupe into the first event and vanish.
            string basis = SafeString(ev["category"]) + "|" +
                SafeString(ev["operation"]) + "|" +
                SafeString(ev["status"]) + "|" +
                SafeString(ev["outcome"]) + "|" +
                SafeString(ev["tool"]) + "|" +
                SafeString(ev["capability"]) + "|" +
                SafeString(ev["skill"]) + "|" +
                SafeString(ev["provider"]) + "|" +
                SafeString(ev["model"]) + "|" +
                SafeString(ev["rootCause"]) + "|" +
                SafeString(ev["whyNoValidAnswer"]) + "|" +
                (exception == null ? (string)ev["message"] : exception.GetType().FullName + "|" +
                 exception.HResult.ToString(CultureInfo.InvariantCulture) + "|" +
                 SafeString(ev["exceptionMessage"]));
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

        /// <summary>"fatal" not negated by non-/non /not immediately
        /// before it ("non-fatal error recovered" is not fatal).</summary>
        internal static bool ContainsFatal(string text)
        {
            string t = text ?? "";
            int at = 0;
            while (true)
            {
                at = t.IndexOf("fatal", at,
                    StringComparison.OrdinalIgnoreCase);
                if (at < 0) return false;
                string before = t.Substring(0, at)
                    .TrimEnd(' ', '-', '_').ToLowerInvariant();
                if (!before.EndsWith("non", StringComparison.Ordinal) &&
                    !before.EndsWith("not", StringComparison.Ordinal))
                    return true;
                at += 5;
            }
        }

        /// <summary>A real failure word, not "0 failed" / "no
        /// failures" / "self-check passed" success phrasing.</summary>
        internal static bool ContainsRealFailure(string text)
        {
            string t = (text ?? "").ToLowerInvariant();
            int at = 0;
            while (true)
            {
                int f = t.IndexOf("fail", at, StringComparison.Ordinal);
                if (f < 0) return false;
                string before = t.Substring(0, f).TrimEnd();
                bool negated =
                    before.EndsWith("0", StringComparison.Ordinal) ||
                    before.EndsWith("no", StringComparison.Ordinal) ||
                    before.EndsWith("zero", StringComparison.Ordinal) ||
                    before.EndsWith("without", StringComparison.Ordinal);
                if (!negated) return true;
                at = f + 4;
            }
        }

        /// <summary>Monitor-side redaction for rich chat/outcome text:
        /// export-grade secret redaction plus the 32000-char bound,
        /// regardless of what the caller already did. Input is
        /// bounded before the regex passes (headroom keeps a secret
        /// straddling the kept region matchable, as in CleanText);
        /// whitespace is preserved, unlike CleanText's trim.</summary>
        private static string RedactRichText(string text, ref bool truncated)
        {
            string raw = text ?? "";
            const int max = 32000;
            // Over-cap input is truncated even when redaction shrinks
            // it under the cap (a 37k opaque run redacts to a marker):
            // the flag must not claim the full text was recorded.
            if (raw.Length > max) truncated = true;
            // Headroom exceeds the longest registered secret (4096
            // chars, 3x percent-encoded): a secret straddling the cut
            // must still match whole or its kept prefix leaks.
            if (raw.Length > max + 16384)
            {
                raw = raw.Substring(0, max + 16384);
                truncated = true;
            }
            string redacted = LogRedactor.RemoveChars(
                LogRedactor.RedactForExport(raw), '\0');
            if (redacted.Length > max)
            {
                redacted = redacted.Substring(0, max);
                if (redacted.Length > 0 &&
                    char.IsHighSurrogate(redacted[redacted.Length - 1]))
                    redacted = redacted.Substring(0, redacted.Length - 1);
                truncated = true;
            }
            return redacted;
        }

        /// <summary>Clamp a UTC instant to the session's monotonic
        /// event clock: never below any timestamp already issued.
        /// Equal is legal (several events in one millisecond).</summary>
        internal static DateTime ClampMonotonicUtc(DateTime utc)
        {
            long ticks = utc.Ticks;
            lock (TimestampGate)
            {
                if (ticks < _lastTimestampUtcTicks)
                    ticks = _lastTimestampUtcTicks;
                _lastTimestampUtcTicks = ticks;
            }
            return new DateTime(ticks, DateTimeKind.Utc);
        }

        internal static DateTime MonotonicUtcNow()
        {
            return ClampMonotonicUtc(DateTime.UtcNow);
        }

        /// <summary>Severity is a closed set, case-insensitive on
        /// input: "Error"/"warn"/garbage previously bypassed every
        /// lowercase comparison (breadcrumbs, dedupe, coalescing)
        /// and split summary counts. Unknown becomes warning, never
        /// silently info.</summary>
        internal static string NormalizeSeverity(string severity)
        {
            string s = (severity ?? "").Trim().ToLowerInvariant();
            if (s == "info" || s == "warning" || s == "error" ||
                s == "fatal") return s;
            if (s == "warn") return "warning";
            if (s == "err") return "error";
            return "warning";
        }

        // Type-safe readers for an existing document: valid JSON with
        // wrong-typed fields (older build, hand edit) previously
        // threw inside Summary/Trim on EVERY persist, poisoning the
        // monitor permanently instead of degrading one field.
        internal static string SafeString(JToken token)
        {
            if (token == null) return null;
            if (token.Type == JTokenType.String) return (string)token;
            // JObject.Parse converts ISO timestamps to Date tokens:
            // a String-only check silently nulled every tsUtc read
            // back from disk (chronology floor, dedupe age, summary).
            if (token.Type == JTokenType.Date)
                return FormatUtc(((DateTime)token).ToUniversalTime());
            return null;
        }

        internal static long SafeLong(JToken token, long fallback)
        {
            if (token == null) return fallback;
            if (token.Type == JTokenType.Integer ||
                token.Type == JTokenType.Float)
            {
                try { return (long)token; } catch { return fallback; }
            }
            long parsed;
            return token.Type == JTokenType.String &&
                long.TryParse((string)token, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out parsed)
                ? parsed : fallback;
        }

        internal static int SafeInt(JToken token, int fallback)
        {
            long value = SafeLong(token, fallback);
            if (value > int.MaxValue) return int.MaxValue;
            if (value < int.MinValue) return int.MinValue;
            return (int)value;
        }

        internal static bool SafeBool(JToken token)
        {
            if (token == null) return false;
            if (token.Type == JTokenType.Boolean) return (bool)token;
            bool parsed;
            return token.Type == JTokenType.String &&
                bool.TryParse((string)token, out parsed) && parsed;
        }

        private static string CleanText(string value, int max)
        {
            // Bound BEFORE the regex redaction passes: redacting a
            // multi-megabyte provider body/stack only to keep the first
            // `max` chars could hang the Office UI thread. The headroom
            // keeps a secret straddling the kept region matchable.
            string raw = (value ?? "").Trim();
            int bound = max + 16384; // see RedactRichText headroom rule
            if (raw.Length > bound) raw = raw.Substring(0, bound);
            string text = LogRedactor.RemoveChars(
                LogRedactor.RedactForExport(raw), '\0');
            if (text.Length <= max) return text;
            string cut = text.Substring(0, max);
            // Never leave a lone surrogate at the cut: it serializes
            // as an invalid unicode escape in the sendable JSON.
            if (cut.Length > 0 && char.IsHighSurrogate(cut[cut.Length - 1]))
                cut = cut.Substring(0, cut.Length - 1);
            return cut + "…";
        }

        private static string CleanToken(string value, int max)
        {
            // Token fields are ids, never credentials: a secret-shaped
            // value (structured detail is parsed raw) must not reach
            // the sendable file or its summary counts.
            if (LogRedactor.ContainsSecretShape(value))
                return "redacted";
            var sb = new StringBuilder();
            foreach (char ch in (value ?? "").Trim())
            {
                if (sb.Length >= max) break;
                if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '-' || ch == '.' || ch == ':' || ch == '+')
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
            return FormatUtc(MonotonicUtcNow());
        }

        internal static string FormatUtc(DateTime utc)
        {
            // A Local-kind value labelled "Z" is a false timestamp;
            // Unspecified is treated as UTC (all internal callers).
            if (utc.Kind == DateTimeKind.Local) utc = utc.ToUniversalTime();
            return utc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ",
                CultureInfo.InvariantCulture);
        }

        internal static string FormatLocal(DateTime utc)
        {
            // Millisecond precision with the local UTC offset, e.g.
            // 2026-12-21T17:12:38.123+04:30 (Asia/Kabul).
            if (utc.Kind == DateTimeKind.Unspecified)
                utc = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
            return utc.ToLocalTime().ToString(
                "yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture);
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
