using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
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
    /// API keys, custom endpoints and user-profile paths are never
    /// intentionally stored. Lane D (Ali, monitor completeness): the
    /// full provider prompt, model response, every action with its
    /// expected/actual, formula text written and verification
    /// expected-vs-actual ARE recorded (prompt/response gated by the
    /// disclosed MonitorFullChatText opt-out, default on), always
    /// secret-redacted via LogRedactor before disk.
    ///
    /// One-vs-two monitors decision (lane D, evidence in
    /// docs/MONITOR-COMPLETENESS.md): this monitor plus its
    /// append-only build-session spool is the ONE complete monitor
    /// and the source of truth. ShadowMonitor only duplicates the
    /// same capped batch (queue 5000 drop-oldest, doc 5000, flush
    /// debounced 5-30s, breadcrumbs stripped, strings cut at
    /// 32768) so it drops/delays exactly what the primary drops;
    /// DualMonitor records identity only (hash chain, no content)
    /// so it can prove a gap but never reconstruct prompt/formula/
    /// expected/actual. Both stay ONLY as witnesses: shadow for
    /// corrupt-primary reseed, dual for gap/tamper disagreement.
    /// Completeness must never depend on either.
    /// Recording must never throw into Office.
    /// </summary>
    public static class BugMonitor
    {
        public const string FileName = "omnix-bugs.json";
        public const string InstallEventsFileName = "install-events.jsonl";
        public const string PreManagedEvidenceFileName = "pre-managed-evidence.json";
        // mon0207d27: drop-counter sidecar journal. Session
        // drop counters used to exist only in memory until
        // the next successful document persist merged them:
        // a crash, a hard write failure (oversize document),
        // or sending the raw bug file before that persist
        // showed no loss at all. The sidecar (per-session
        // absolute totals) lands on disk when a counter
        // moves; the next successful persist merges other
        // sessions exactly once via doc watermarks.
        public const string DropCountersFileName =
            "omnix-bug-drop-counters.json";
        public const int SchemaVersion = 1;
        public const int MaxEvents = 5000;
        public const int MaxBreadcrumbs = 3000;
        public const long MaxDocumentBytes = 16L * 1024 * 1024;
        // Lane D: build-session spool. Every accepted event during
        // a database build is appended live to this JSONL (no
        // rotation, no cap, no dedupe) before deferral/trim can
        // lose it, and the in-memory/document caps below are
        // raised for the session so dropped counters do not move
        // during a build. Ali file evidence: 5,531 events dropped
        // (5,230 breadcrumb cap) in one build, so the raised caps
        // sit an order of magnitude above a real build; the spool
        // is the guarantee even past them.
        public const string SpoolFileName =
            "omnix-monitor-spool.jsonl";
        // Spool bound: no-rotate appends were unbounded, and
        // every write/mutation session now spools (prompt/
        // response included), so the file grew forever while
        // the sendable export reads only a 64MB tail. At the
        // start of an outermost session an oversize spool is
        // trimmed to its newest half behind a marker line,
        // trimmed lines counted as dropped; the live session
        // itself is never trimmed mid-build.
        public const long MaxSpoolBytes =
            64L * 1024 * 1024;
        public const long SpoolKeepTailBytes =
            32L * 1024 * 1024;
        public const int BuildSessionMaxEvents = 50000;
        public const int BuildSessionMaxBreadcrumbs = 50000;
        // Under the 32MB read cap: a build document must stay
        // readable by the next session/host.
        public const long BuildSessionMaxDocumentBytes =
            24L * 1024 * 1024;
        // Rich-text field caps (chars). Prompt/response carry the
        // whole provider round (system budget 32k + history 16k +
        // current 64k), formula the Excel limit, expected/actual
        // one check/action payload.
        public const int MaxPromptChars = 131072;
        public const int MaxResponseChars = 131072;
        public const int MaxFormulaChars = 8192;
        public const int MaxExpectedActualChars = 16384;
        // mon0307d27: hard read cap shared by the document
        // reader and the watermark lookup. They disagreed
        // (32MB vs 16MB), so a 17MB readable document's
        // watermarks were invisible: merged sidecar drops
        // read as unmerged and prune-fold double-counted.
        private const long MaxReadableDocumentBytes =
            32L * 1024 * 1024;

        private static readonly object Gate = new object();
        // LinkedList: eviction removes the oldest info node in
        // place. A Queue forced a full copy+rebuild of up to
        // 50,000 crumbs on every enqueue once full (build
        // sessions), stalling the UI thread the monitor watches.
        private static readonly LinkedList<JObject> Breadcrumbs =
            new LinkedList<JObject>();
        private static readonly string SessionId = Guid.NewGuid().ToString("N").Substring(0, 16);
        private static long _sequence;
        private static volatile string _overrideLogsDir;
        private static volatile string _defaultLogsDirForTests;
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

        // Lane D build session: depth-counted (gateway request +
        // build_database tool nest). While depth > 0 every
        // accepted event is spooled live and caps are raised.
        // Caller holds Gate for the counters; spool appends take
        // the log writer's own cross-process mutex.
        private static volatile int _buildSessionDepth;
        private static volatile string _buildSessionId;
        private static string _buildSessionLabel;
        private static long _spoolSequence;
        private static long _spoolFailures;
        private static long _spooledEvents;

        internal static bool InBuildSession
        {
            // Lock-free: DualMonitor/ShadowMonitor call this
            // under their own gates while FlushPending holds
            // Gate and calls into them -- locking Gate here
            // is a lock-order inversion deadlock (shard 2/8
            // hang, mon2107 flush race). Writers hold Gate;
            // volatile depth is enough for a boolean probe.
            get { return _buildSessionDepth > 0; }
        }

        internal static string BuildSessionId
        {
            get { return _buildSessionId; }
        }

        internal static long SpoolFailureCount
        {
            get { lock (Gate) return _spoolFailures; }
        }

        internal static long SpooledEventCount
        {
            get { lock (Gate) return _spooledEvents; }
        }

        public static string SpoolPath
        {
            get { return Path.Combine(LogsDir, SpoolFileName); }
        }

        // Effective caps: raised only inside a build session.
        // Caller may or may not hold Gate (Monitor reentrant).
        internal static int EffectiveMaxEvents
        {
            get
            {
                return _buildSessionDepth > 0
                    ? BuildSessionMaxEvents : MaxEvents;
            }
        }

        internal static int EffectiveMaxBreadcrumbs
        {
            get
            {
                return _buildSessionDepth > 0
                    ? BuildSessionMaxBreadcrumbs
                    : MaxBreadcrumbs;
            }
        }

        internal static long EffectiveMaxDocumentBytes
        {
            get
            {
                return _buildSessionDepth > 0
                    ? BuildSessionMaxDocumentBytes
                    : MaxDocumentBytes;
            }
        }

        private sealed class BuildSessionScope : IDisposable
        {
            private int _disposed;
            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                    return;
                EndBuildSession();
            }
        }

        /// <summary>Begin a no-drop build session (lane D): spool
        /// every accepted event live to SpoolFileName and raise
        /// event/breadcrumb/deferred/pending/document caps until
        /// the returned scope is disposed. Nested scopes count.
        /// Never throws into Office.</summary>
        public static IDisposable BeginBuildSession(string label)
        {
            try
            {
                // Bound the spool before a new outermost
                // session starts appending (cheap FileInfo
                // check when under the cap; the trim itself
                // runs under the log writer's cross-process
                // mutex, never under Gate).
                if (_buildSessionDepth == 0)
                {
                    try
                    {
                        LogFileWriter.TryTrimOversizeTail(
                            SpoolPath, MaxSpoolBytes,
                            SpoolKeepTailBytes);
                    }
                    catch { }
                }
                lock (Gate)
                {
                    if (_buildSessionDepth == 0)
                    {
                        _buildSessionId = Guid.NewGuid()
                            .ToString("N").Substring(0, 16);
                        _buildSessionLabel = CleanToken(
                            label ?? "build", 64);
                    }
                    _buildSessionDepth++;
                }
            }
            catch { }
            return new BuildSessionScope();
        }

        internal static void EndBuildSession()
        {
            try
            {
                bool ended = false;
                string endedLabel = null;
                lock (Gate)
                {
                    if (_buildSessionDepth > 0)
                        _buildSessionDepth--;
                    if (_buildSessionDepth == 0)
                    {
                        endedLabel = _buildSessionLabel;
                        _buildSessionId = null;
                        _buildSessionLabel = null;
                        ended = true;
                    }
                }
                // Shadow is debounced 5-30s; a build must not end
                // with its witness copy still only in memory.
                // A bare write_tool session is the exception:
                // it opens per write tool, so synchronously
                // flushing shadow + pending here rewrote both
                // whole documents (up to the raised session
                // caps) after EVERY write of an unpredicted
                // mutation — the pane hung between writes.
                // Its evidence is already live in the spool;
                // the deferred/shadow timers and export/
                // shutdown flush land the documents, exactly
                // as for any non-build event. Request-scoped
                // sessions (database_build/mutation_request,
                // which nest write_tool inside) still flush.
                if (ended && endedLabel != "write_tool")
                {
                    try { ShadowMonitor.Flush(); } catch { }
                    try { FlushPending(); } catch { }
                }
            }
            catch { }
        }

        // Append one accepted event to the build spool, live.
        // The wrapper carries spool order + build identity; the
        // event itself is the exact object the primary received
        // (already redacted at record time, and the log writer
        // re-redacts per JSON value + fails closed on a known
        // secret). No rotation: rotation deletes history.
        private static void SpoolEvent(JObject ev)
        {
            string sessionId;
            string label;
            long seq;
            lock (Gate)
            {
                if (_buildSessionDepth <= 0) return;
                sessionId = _buildSessionId;
                label = _buildSessionLabel;
                seq = ++_spoolSequence;
            }
            try
            {
                // Serialize the event in place: DeepClone +
                // wrapper + re-serialize walked a prompt-sized
                // event (131k chars) three times on the
                // caller's thread for every spooled event.
                // The wrapper fields are a guid, a CleanToken
                // label and a sequence; SerializeObject keeps
                // them escaped regardless.
                string line =
                    "{\"spoolSeq\":" + seq +
                    ",\"buildSession\":" +
                    JsonConvert.SerializeObject(sessionId) +
                    ",\"buildLabel\":" +
                    JsonConvert.SerializeObject(label) +
                    ",\"event\":" +
                    ev.ToString(Formatting.None) + "}";
                bool ok = LogFileWriter.TryAppendNoRotate(
                    SpoolPath,
                    line + Environment.NewLine);
                lock (Gate)
                {
                    if (ok) _spooledEvents++;
                    else
                    {
                        _spoolFailures++;
                        // A failed spool append is a dropped
                        // event copy: journal it to the drop
                        // sidecar now (crash must not erase
                        // it) and merge it into
                        // droppedByReason on the next persist,
                        // like every other drop reason. It
                        // used to live only in this session
                        // counter + export summary.
                        NoteDropCountersChangedLocked(false);
                    }
                }
            }
            catch
            {
                lock (Gate)
                {
                    _spoolFailures++;
                    NoteDropCountersChangedLocked(false);
                }
            }
        }

        // Parsed-document cache for the persist path only. Every record
        // used to re-read + re-parse the whole (up to 2 MB) document,
        // serialize it compactly to check the byte cap, then serialize
        // it again indented to write — all under Gate + the cross-process
        // mutex, on the caller's thread (often the Office UI thread).
        // The cache is validated by path+length+mtime+content hash
        // under that same mutex before reuse: length+mtime alone
        // missed an external write with the same length on a
        // coarse-mtime filesystem (or a restore preserving mtime),
        // and the stale cached doc then overwrote that host's
        // events. Hashing the bytes is far cheaper than the parse
        // + serializations the cache exists to skip; export and
        // self-check reads stay fresh.
        private static JObject _cachedDoc;
        // Fingerprint index over the cached document's events
        // (round 18): append dedupe scanned the whole events
        // array (up to MaxEvents) for EVERY appended event, and
        // a repeated warning (e.g. activity "incomplete" once
        // per gateway round) synchronously rewrote the whole
        // multi-MB document just to bump repeatCount -- ~6s per
        // no-progress gateway round on the CI runner. The index
        // makes dedupe O(1); _knownFingerprints lets a warning
        // whose fingerprint is already on disk coalesce in the
        // deferred lane like info (first occurrence still
        // persists synchronously; error/fatal never defer).
        // Candidate list per fingerprint, oldest-to-newest: the
        // monitor dedupe filters (session, phase series,
        // severity escalation) must see every same-fingerprint
        // event, so the index narrows the scan to those instead
        // of the whole document.
        private static readonly Dictionary<string, List<JObject>>
            _fingerprintIndex =
                new Dictionary<string, List<JObject>>(
                    StringComparer.Ordinal);
        private static readonly HashSet<string> _knownFingerprints =
            new HashSet<string>(StringComparer.Ordinal);
        private static JArray _fingerprintIndexEvents;
        private static int _fingerprintIndexCount = -1;
        private static string _cachedDocPath;
        private static long _cachedDocLength = -1;
        private static long _cachedDocTicks;
        private static string _cachedDocHash;
        private static readonly Queue<PendingBatch> Pending = new Queue<PendingBatch>();
        private static Timer _pendingTimer;
        private static int _droppedPendingBatches;
        // Test seams (internal, default off; production never sets
        // them): deterministic mutex/read failure and flush-race
        // injection, plus retry-timer arm counting.
        internal static bool SimulateMutexFailureForTests;
        internal static bool SimulateTransientReadFailureForTests;
        internal static Action FlushSnapshotHookForTests;
        private static int _pendingTimerArmCount;
        private static bool _pendingTimerArmed;
        internal static int PendingTimerArmCount
        {
            get { lock (Gate) return _pendingTimerArmCount; }
        }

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
        // mon1407: debounce starvation cap: info arriving
        // faster than the quiet delay deferred forever.
        internal const int DeferredInfoMaxAgeMs = 10000;
        private static DateTime _firstDeferredUtc;
        private const int MaxDeferredInfoEvents = 1024;
        private static readonly List<JObject> DeferredInfo = new List<JObject>();
        private static JObject _deferredEnvironment;
        private static Timer _deferredTimer;
        private static bool _deferredTimerArmed;

        internal static bool DeferredTimerArmed
        {
            get { lock (Gate) return _deferredTimerArmed; }
        }
        private static DateTime _lastDeferredUtc;
        private static int _droppedDeferredInfo;
        private static int _droppedBreadcrumbs;
        private static int _dedupedEventsSession;
        private static long _documentWrites;
        // mon1807d: dual-monitor snapshot queued after a
        // transient persist failure (mutex/read/write);
        // event batches already queued+retried, the
        // snapshot was dropped permanently, so the next
        // session compared against a stale/absent run
        // (mon0507 flake class). Caller holds Gate.
        private static JObject _pendingAuditSnapshot;
        private static string _pendingAuditSnapshotDir;
        // mon2337d26: a queued audit snapshot superseded
        // by a newer landed/queued run (or dropped on
        // deterministic failure / dir change) vanished
        // uncounted -- that run's dual-monitor evidence
        // was lost with no drop record anywhere.
        private static int _supersededAuditSnapshots;
        private static int _droppedAuditSnapshots;
        // mon0507: corrupt-file quarantines not yet stamped into
        // the bug document itself (export wrapper reported them,
        // the one file the user sends did not). Caller holds Gate.
        private static bool _dropSidecarDirty;
        private static DateTime _lastDropSidecarWriteUtc =
            DateTime.MinValue;
        private const int MaxDropCounterSessions = 128;
        private const int DropSidecarThrottleMs = 1000;
        private static int _pendingCorruptBackups;
        private static int _pendingCorruptBackupsPruned;
        private static string _pendingCorruptDir;
        // Recovery accounting not yet stamped into the document
        // (integration lane): corrupt quarantine, future-schema
        // preservation and orphan .tmp cleanup are counted in
        // droppedEvents/droppedByReason on the next persist,
        // never silently lost. Caller holds Gate.
        private static int _pendingCorruptRecoveries;
        private static int _pendingFutureSchema;
        private static int _pendingFutureSchemaEvents;
        private static int _pendingOrphanTmp;
        private static int _orphanTmpCleanedTotal;

        internal static int OrphanTmpCleanedCount
        {
            get { lock (Gate) return _orphanTmpCleanedTotal; }
        }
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

        internal static int PendingEventCount
        {
            get
            {
                lock (Gate)
                {
                    int total = DeferredInfo.Count;
                    foreach (PendingBatch batch in Pending)
                        total += batch.Events.Count;
                    return total;
                }
            }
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

        internal static int SupersededAuditSnapshotCount
        {
            get { lock (Gate) return _supersededAuditSnapshots; }
        }

        internal static int DroppedAuditSnapshotCount
        {
            get { lock (Gate) return _droppedAuditSnapshots; }
        }

        // mon0137d27: a queued audit snapshot was pending
        // evidence invisible to export (pendingPersist-
        // Batches counts event batches only), and queued
        // vs hard-dropped both read snapshotPersisted=
        // false. Surface the queue + which run it holds.
        internal static int PendingAuditSnapshotCount
        {
            get
            {
                lock (Gate)
                    return _pendingAuditSnapshot == null ? 0 : 1;
            }
        }

        internal static string PendingAuditSnapshotRunId
        {
            get
            {
                lock (Gate)
                    return _pendingAuditSnapshot == null
                        ? null
                        : SafeString(_pendingAuditSnapshot
                            ["runId"]);
            }
        }

        // Dropped-event breakdown by reason (audit gap: only a total
        // existed, so cap eviction could not be told from queue
        // overflow). Persisted in doc["droppedByReason"]; session
        // queue counters merge by delta so repeated persists never
        // double-count. critical_evicted counts critical particles
        // the trimmer had to evict (only when nothing else remained).
        private static int _mergedDroppedBreadcrumbs;
        private static long _mergedSinkFailures;
        private static readonly Dictionary<string, long>
            _mergedSinkByStream = new Dictionary<string, long>();
        private static long _mergedLogWriterAppendFailures;
        private static long _mergedLogWriterSecretBlocked;
        private static long _mergedLogWriterRotationTruncations;
        private static long _mergedLogWriterRotationFailures;
        private static long _mergedDroppedLogLines;
        private static int _mergedDroppedDeferredInfo;
        private static int _mergedDroppedPendingBatches;
        private static int _mergedSuppressedUiRepeats;
        private static int _mergedOrphanTerminals;
        private static int _mergedSupersededAuditSnapshots;
        private static int _mergedDroppedAuditSnapshots;
        private static long _mergedSpoolFailures;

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
            long merged = (long)Math.Max(0, SafeInt(byReason[reason], 0)) + count;
            byReason[reason] = merged > int.MaxValue
                ? int.MaxValue : (int)merged;
        }

        /// <summary>Caller holds Gate.</summary>
        /// <summary>Caller holds Gate. Fold this session's Logger
        /// sink-failure delta into the persisted cumulative
        /// snapshot (total + per-stream + last failure), so sink
        /// loss survives restart and is visible cross-process.</summary>
        private static void MergeSinkFailuresLocked(JObject doc)
        {
            JObject session = Logger.SinkFailureSnapshot();
            long sessionTotal = SafeLong(session["total"], 0);
            var persisted = doc["loggerSinkFailures"] as JObject;
            if (persisted == null)
            {
                persisted = new JObject
                {
                    ["total"] = 0,
                    ["byStream"] = new JObject(),
                    ["lastStream"] = "",
                    ["lastReason"] = "",
                    ["lastUtc"] = ""
                };
                doc["loggerSinkFailures"] = persisted;
            }
            long delta = sessionTotal - _mergedSinkFailures;
            if (delta > 0)
            {
                persisted["total"] =
                    SafeLong(persisted["total"], 0) + delta;
                var byStream = persisted["byStream"] as JObject;
                if (byStream == null)
                {
                    byStream = new JObject();
                    persisted["byStream"] = byStream;
                }
                var sessionBy = session["byStream"] as JObject;
                if (sessionBy != null)
                    foreach (JProperty prop in sessionBy.Properties())
                    {
                        long merged;
                        _mergedSinkByStream.TryGetValue(
                            prop.Name, out merged);
                        long streamDelta =
                            SafeLong(prop.Value, 0) - merged;
                        if (streamDelta > 0)
                            byStream[prop.Name] =
                                SafeLong(byStream[prop.Name], 0) +
                                streamDelta;
                        _mergedSinkByStream[prop.Name] =
                            SafeLong(prop.Value, 0);
                    }
                if (!string.IsNullOrEmpty(
                        SafeString(session["lastUtc"])))
                {
                    persisted["lastStream"] = session["lastStream"];
                    persisted["lastReason"] = session["lastReason"];
                    persisted["lastUtc"] = session["lastUtc"];
                }
            }
            _mergedSinkFailures = sessionTotal;
        }

        /// <summary>Cumulative sink failures for the sendable
        /// report: persisted total (all sessions/processes that
        /// merged) plus this session's not-yet-merged delta, so an
        /// export with nothing pending does not under-report.</summary>
        private static JObject SinkFailureReport(JObject doc)
        {
            lock (Gate)
            {
                var persisted = doc == null ? null
                    : doc["loggerSinkFailures"] as JObject;
                JObject report = persisted == null
                    ? Logger.SinkFailureSnapshot()
                    : (JObject)persisted.DeepClone();
                JObject session = Logger.SinkFailureSnapshot();
                long unmerged = SafeLong(session["total"], 0) -
                    _mergedSinkFailures;
                if (persisted != null && unmerged > 0)
                {
                    report["total"] =
                        SafeLong(report["total"], 0) + unmerged;
                    var byStream = report["byStream"] as JObject;
                    if (byStream == null)
                    {
                        byStream = new JObject();
                        report["byStream"] = byStream;
                    }
                    var sessionBy = session["byStream"] as JObject;
                    if (sessionBy != null)
                        foreach (JProperty prop in
                            sessionBy.Properties())
                        {
                            long merged;
                            _mergedSinkByStream.TryGetValue(
                                prop.Name, out merged);
                            long streamDelta =
                                SafeLong(prop.Value, 0) - merged;
                            if (streamDelta > 0)
                                byStream[prop.Name] = SafeLong(
                                    byStream[prop.Name], 0) +
                                    streamDelta;
                        }
                    if (!string.IsNullOrEmpty(
                            SafeString(session["lastUtc"])))
                    {
                        report["lastStream"] = session["lastStream"];
                        report["lastReason"] = session["lastReason"];
                        report["lastUtc"] = session["lastUtc"];
                    }
                }
                report["sessionTotal"] = session["total"];
                return report;
            }
        }

        /// <summary>Caller holds Gate. Fold this session's
        /// LogFileWriter counter deltas into the persisted
        /// cumulative snapshot, exactly like sink failures.</summary>
        private static void MergeLogWriterCountersLocked(JObject doc)
        {
            var persisted = doc["logWriterCounters"] as JObject;
            if (persisted == null)
            {
                persisted = new JObject
                {
                    ["appendFailures"] = 0,
                    ["secretBlockedLines"] = 0,
                    ["rotationTruncations"] = 0,
                    ["rotationFailures"] = 0
                };
                doc["logWriterCounters"] = persisted;
            }
            long append = LogFileWriter.AppendFailureCount;
            long secret = LogFileWriter.SecretBlockedLineCount;
            long rotation = LogFileWriter.RotationTruncationCount;
            long rotationFailures = LogFileWriter.RotationFailureCount;
            if (append > _mergedLogWriterAppendFailures)
                persisted["appendFailures"] =
                    SafeLong(persisted["appendFailures"], 0) +
                    (append - _mergedLogWriterAppendFailures);
            if (secret > _mergedLogWriterSecretBlocked)
                persisted["secretBlockedLines"] =
                    SafeLong(persisted["secretBlockedLines"], 0) +
                    (secret - _mergedLogWriterSecretBlocked);
            if (rotation > _mergedLogWriterRotationTruncations)
                persisted["rotationTruncations"] =
                    SafeLong(persisted["rotationTruncations"], 0) +
                    (rotation - _mergedLogWriterRotationTruncations);
            if (rotationFailures > _mergedLogWriterRotationFailures)
                persisted["rotationFailures"] =
                    SafeLong(persisted["rotationFailures"], 0) +
                    (rotationFailures -
                     _mergedLogWriterRotationFailures);
            _mergedLogWriterAppendFailures = append;
            _mergedLogWriterSecretBlocked = secret;
            _mergedLogWriterRotationTruncations = rotation;
            _mergedLogWriterRotationFailures = rotationFailures;
        }

        /// <summary>Cumulative LogFileWriter counters for the
        /// sendable report: persisted total plus this session's
        /// not-yet-merged delta, session totals alongside.</summary>
        private static JObject LogWriterCounterReport(JObject doc)
        {
            lock (Gate)
            {
                var persisted = doc == null ? null
                    : doc["logWriterCounters"] as JObject;
                long append = LogFileWriter.AppendFailureCount;
                long secret = LogFileWriter.SecretBlockedLineCount;
                long rotation =
                    LogFileWriter.RotationTruncationCount;
                long rotationFailures =
                    LogFileWriter.RotationFailureCount;
                return new JObject
                {
                    ["appendFailures"] = persisted == null
                        ? append - _mergedLogWriterAppendFailures
                        : SafeLong(persisted["appendFailures"], 0) +
                          Math.Max(0, append -
                              _mergedLogWriterAppendFailures),
                    ["secretBlockedLines"] = persisted == null
                        ? secret - _mergedLogWriterSecretBlocked
                        : SafeLong(persisted["secretBlockedLines"], 0) +
                          Math.Max(0, secret -
                              _mergedLogWriterSecretBlocked),
                    ["rotationTruncations"] = persisted == null
                        ? rotation -
                          _mergedLogWriterRotationTruncations
                        : SafeLong(persisted["rotationTruncations"], 0) +
                          Math.Max(0, rotation -
                              _mergedLogWriterRotationTruncations),
                    ["rotationFailures"] = persisted == null
                        ? rotationFailures -
                          _mergedLogWriterRotationFailures
                        : SafeLong(persisted["rotationFailures"], 0) +
                          Math.Max(0, rotationFailures -
                              _mergedLogWriterRotationFailures),
                    ["sessionAppendFailures"] = append,
                    ["sessionSecretBlockedLines"] = secret,
                    ["sessionRotationTruncations"] = rotation,
                    ["sessionRotationFailures"] = rotationFailures
                };
            }
        }

        private static void MergeSessionDroppedLocked(JObject doc)
        {
            MergeSinkFailuresLocked(doc);
            MergeLogWriterCountersLocked(doc);
            long droppedLines = LogFileWriter.DroppedLineCount;
            if (droppedLines > _mergedDroppedLogLines)
                BumpDropped(doc, "log_line_dropped",
                    (int)Math.Min(int.MaxValue,
                        droppedLines - _mergedDroppedLogLines));
            _mergedDroppedLogLines = droppedLines;
            // droppedTotal reconciles reasons (subset
            // reasons excluded to avoid double count).
            {
                long total = 0;
                var droppedReasons = doc["droppedByReason"]
                    as JObject;
                if (droppedReasons != null)
                    foreach (JProperty prop in
                             droppedReasons.Properties())
                    {
                        if (prop.Name == "critical_evicted" ||
                            prop.Name == "deduped_repeat")
                            continue;
                        total += Math.Max(0,
                            SafeLong(prop.Value, 0));
                    }
                doc["droppedTotal"] = total;
            }
            // Wrong-typed droppedByReason (hand edit / older build)
            // survived when every delta was 0 (BumpDropped returns
            // early) and then threw inside Summary on every persist.
            if (!(doc["droppedByReason"] is JObject))
                doc["droppedByReason"] = new JObject();
            // mon0137: negative/wrong-typed persisted counters
            // survived verbatim (summary reported -3 / {}).
            var reasons = (JObject)doc["droppedByReason"];
            foreach (JProperty prop in
                     new System.Collections.Generic.List<JProperty>(
                         reasons.Properties()))
            {
                int clean = SafeInt(prop.Value, 0);
                reasons[prop.Name] = clean < 0 ? 0 : clean;
            }
            if (SafeInt(doc["droppedEvents"], 0) < 0)
                doc["droppedEvents"] = 0;
            if (SafeInt(doc["dedupedEvents"], 0) < 0)
                doc["dedupedEvents"] = 0;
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
            // Orphan/duplicate terminals counted in the
            // journal surfaced nowhere in the bug file.
            int orphans =
                RuntimeDiagnosticJournal.OrphanTerminalCount;
            BumpDropped(doc, "orphan_terminal",
                orphans - _mergedOrphanTerminals);
            _mergedOrphanTerminals = orphans;
            BumpDropped(doc, "audit_snapshot_superseded",
                _supersededAuditSnapshots -
                _mergedSupersededAuditSnapshots);
            _mergedSupersededAuditSnapshots =
                _supersededAuditSnapshots;
            BumpDropped(doc, "audit_snapshot_dropped",
                _droppedAuditSnapshots -
                _mergedDroppedAuditSnapshots);
            _mergedDroppedAuditSnapshots =
                _droppedAuditSnapshots;
            if (_spoolFailures > _mergedSpoolFailures)
                BumpDropped(doc, "spool_append_failed",
                    (int)Math.Min(int.MaxValue,
                        _spoolFailures -
                        _mergedSpoolFailures));
            _mergedSpoolFailures = _spoolFailures;
            // mon0207d27: prior/other sessions' sidecar
            // counters merge here, exactly once.
            MergeSidecarDroppedLocked(doc);
            if (doc["droppedByReason"] == null)
                doc["droppedByReason"] = new JObject();
        }

        /// <summary>Export view of dropped-by-reason: the persisted
        /// document merged with this session's counters. When the
        /// flush that would merge session drops cannot land
        /// (mutex/write failure), the on-disk object alone hid them
        /// behind an empty {} while droppedDeferredInfo etc. showed
        /// the loss. Persisted plus the session delta not yet
        /// merged by a persist (mon0137).</summary>
        private static JObject MergedDroppedByReason(JObject doc)
        {
            var merged = doc != null &&
                    doc["droppedByReason"] is JObject
                ? (JObject)doc["droppedByReason"].DeepClone()
                : new JObject();
            foreach (JProperty prop in
                     new List<JProperty>(merged.Properties()))
                merged[prop.Name] =
                    Math.Max(0, SafeInt(prop.Value, 0));
            // mon0137: max(persisted, session) lost the unmerged
            // delta whenever persisted history (earlier sessions)
            // exceeded this session's total. Truth is persisted +
            // (session - alreadyMerged), saturating.
            lock (Gate)
            {
                AddUnmerged(merged, "breadcrumb_cap",
                    _droppedBreadcrumbs, _mergedDroppedBreadcrumbs);
                AddUnmerged(merged, "deferred_info_cap",
                    _droppedDeferredInfo, _mergedDroppedDeferredInfo);
                AddUnmerged(merged, "pending_batch_cap",
                    _droppedPendingBatches,
                    _mergedDroppedPendingBatches);
                AddUnmerged(merged, "suppressed_ui_repeats",
                    RuntimeDiagnosticJournal.SuppressedUiRepeatsTotal,
                    _mergedSuppressedUiRepeats);
                AddUnmerged(merged, "orphan_terminal",
                    RuntimeDiagnosticJournal.OrphanTerminalCount,
                    _mergedOrphanTerminals);
                AddUnmerged(merged, "audit_snapshot_superseded",
                    _supersededAuditSnapshots,
                    _mergedSupersededAuditSnapshots);
                AddUnmerged(merged, "audit_snapshot_dropped",
                    _droppedAuditSnapshots,
                    _mergedDroppedAuditSnapshots);
                AddUnmerged(merged, "spool_append_failed",
                    (int)Math.Min(int.MaxValue,
                        _spoolFailures),
                    (int)Math.Min(int.MaxValue,
                        _mergedSpoolFailures));
            }
            // mon0207d27: other sessions' sidecar drops the
            // document has not merged yet are part of the
            // truth beside this session's delta.
            JObject otherUnmerged =
                SidecarUnmergedByReason(doc,
                    ReadDropSidecar());
            foreach (JProperty prop in
                     otherUnmerged.Properties())
            {
                long total = (long)Math.Max(0,
                    SafeInt(merged[prop.Name], 0)) +
                    Math.Max(0, SafeInt(prop.Value, 0));
                merged[prop.Name] = total > int.MaxValue
                    ? int.MaxValue : (int)total;
            }
            return merged;
        }

        /// <summary>Headline droppedEvents (mon1437/1507):
        /// trim evictions (doc counter) PLUS every drop in
        /// the merged reasons. The headline counted only
        /// trim, contradicting droppedByReason beside it.
        /// mon0337d27 decision: unknown (future-build)
        /// reasons count too -- a rescued counter the
        /// headline ignores contradicts the reasons beside
        /// it, and a lost counter is worse than counting
        /// one this build cannot name. Only known subsets
        /// are excluded: event_cap/byte_cap/critical_evicted
        /// are already inside the trim counter, and
        /// deduped_repeat has its own dedupedEvents
        /// headline. Saturating.</summary>
        private static int DroppedEventsHeadline(JObject doc,
            JObject mergedReasons)
        {
            long total = doc == null ? 0
                : Math.Max(0, SafeInt(doc["droppedEvents"], 0));
            if (mergedReasons != null)
                foreach (JProperty prop in
                         mergedReasons.Properties())
                {
                    // Reasons stamped into the doc
                    // droppedEvents counter itself are
                    // excluded (counting them too
                    // double-counts); session-merged and
                    // unknown (future) reasons count.
                    if (prop.Name == "event_cap" ||
                        prop.Name == "byte_cap" ||
                        prop.Name == "critical_evicted" ||
                        prop.Name == "deduped_repeat" ||
                        prop.Name == "corrupt_file_recovered" ||
                        prop.Name == "future_schema_preserved" ||
                        prop.Name == "orphan_tmp_recovered")
                        continue;
                    total += Math.Max(0,
                        SafeInt(prop.Value, 0));
                }
            return total > int.MaxValue
                ? int.MaxValue : (int)total;
        }

        private static void AddUnmerged(JObject merged, string reason,
            int sessionTotal, int alreadyMerged)
        {
            int delta = sessionTotal - alreadyMerged;
            if (delta <= 0) return;
            long total = (long)Math.Max(0, SafeInt(merged[reason], 0)) + delta;
            merged[reason] = total > int.MaxValue
                ? int.MaxValue : (int)total;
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
                            .SuppressedUiRepeatsTotal,
                    ["audit_snapshot_superseded"] =
                        _supersededAuditSnapshots,
                    ["audit_snapshot_dropped"] =
                        _droppedAuditSnapshots,
                    ["spool_append_failed"] =
                        (int)Math.Min(int.MaxValue,
                            _spoolFailures)
                };
            }
        }

        private static readonly string[] DropCounterReasons =
        {
            "breadcrumb_cap", "deferred_info_cap",
            "pending_batch_cap", "suppressed_ui_repeats",
            "audit_snapshot_superseded",
            "audit_snapshot_dropped",
            "spool_append_failed"
        };

        public static string DropCountersPath
        {
            get { return Path.Combine(LogsDir,
                DropCountersFileName); }
        }

        // Caller holds Gate. Absolute session totals (the
        // sidecar stores absolutes, so a throttled/skipped
        // write loses nothing once a later write lands).
        private static JObject SessionDropTotalsLocked()
        {
            return new JObject
            {
                ["breadcrumb_cap"] = _droppedBreadcrumbs,
                ["deferred_info_cap"] = _droppedDeferredInfo,
                ["pending_batch_cap"] = _droppedPendingBatches,
                ["suppressed_ui_repeats"] =
                    RuntimeDiagnosticJournal
                        .SuppressedUiRepeatsTotal,
                ["audit_snapshot_superseded"] =
                    _supersededAuditSnapshots,
                ["audit_snapshot_dropped"] =
                    _droppedAuditSnapshots,
                ["spool_append_failed"] =
                    (int)Math.Min(int.MaxValue,
                        _spoolFailures)
            };
        }

        private static bool AnyDropTotal(JObject totals)
        {
            // mon0337d27: preserved unknown/invalid-token
            // counters are totals too; known-six-only made
            // a journal holding only future_cap read as
            // nothing to write.
            if (totals == null) return false;
            foreach (JProperty prop in totals.Properties())
                if (SafeInt(prop.Value, 0) > 0)
                    return true;
            return false;
        }

        // Tolerant sidecar read: null when absent,
        // unreadable, oversize or wrong kind. Never
        // quarantines (export/merge reads must not mutate);
        // the write path quarantines before overwriting.
        private static JObject ReadDropSidecar()
        {
            bool present, transient, oversized;
            return ReadDropSidecar(out present,
                out transient, out oversized);
        }

        // mon0237d27: absent, corrupt and transiently
        // unreadable (sharing violation while another
        // process replaces the file) were one null, so
        // the write path quarantined a valid sidecar as
        // corrupt and the export claimed present:false.
        private static JObject ReadDropSidecar(
            out bool present, out bool transient,
            out bool oversized)
        {
            present = false;
            transient = false;
            oversized = false;
            try
            {
                string path = DropCountersPath;
                var info = new FileInfo(path);
                if (!info.Exists) return null;
                present = true;
                // mon0307d27: an oversize-but-parseable
                // journal was quarantined whole and its
                // counters lost from every total. Salvage
                // up to a hard parse cap; the write path
                // rewrites it bounded and the particle
                // names it oversized.
                oversized = info.Length > 256 * 1024;
                if (info.Length > 4L * 1024 * 1024)
                    return null;
                JObject side = JObject.Parse(
                    File.ReadAllText(path));
                if (SafeString(side["kind"]) !=
                        "omnix-bug-drop-counters" ||
                    !(side["sessions"] is JObject))
                    return null;
                return side;
            }
            catch (Newtonsoft.Json.JsonException)
            { return null; }
            catch (IOException) { transient = present; return null; }
            catch (UnauthorizedAccessException)
            { transient = present; return null; }
            catch { return null; }
        }

        // Tolerant bug-document read for watermark lookup:
        // never quarantines, null when absent/unreadable.
        // mon0307d27: mirror ReadDocumentLocked validity
        // exactly (read cap, schema, events array). A
        // schema-mismatch document's watermarks hid
        // unmerged drops even though that document is
        // quarantined on the next persist, and a readable
        // 17MB document's watermarks were invisible.
        private static JObject ReadDocTolerant()
        {
            try
            {
                var info = new FileInfo(BugFilePath);
                if (!info.Exists ||
                    info.Length > MaxReadableDocumentBytes)
                    return null;
                JObject doc = JObject.Parse(
                    File.ReadAllText(BugFilePath));
                if (SafeInt(doc["schema"], -1) !=
                        SchemaVersion ||
                    !(doc["events"] is JArray))
                    return null;
                return doc;
            }
            catch { return null; }
        }

        // mon0307d27: reason names a sidecar entry or its
        // watermark carries beyond the known six (a newer
        // build's counter read by this one) were silently
        // dropped from every total. Rescue valid-token
        // unknown reasons under their own name, exactly
        // once via the same watermark.
        private static List<string> ReasonNames(
            JObject reasons, JObject markReasons)
        {
            var names = new List<string>(DropCounterReasons);
            foreach (JObject source in
                     new[] { reasons, markReasons })
            {
                if (source == null) continue;
                foreach (JProperty prop in
                         source.Properties())
                    if (!names.Contains(prop.Name) &&
                        ValidDropSessionId(prop.Name))
                        names.Add(prop.Name);
            }
            return names;
        }

        private static bool ValidDropSessionId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 64)
                return false;
            foreach (char c in id)
                if (!((c >= 'a' && c <= 'z') ||
                      (c >= 'A' && c <= 'Z') ||
                      (c >= '0' && c <= '9') ||
                      c == '-' || c == '_'))
                    return false;
            return true;
        }

        // mon0337d27: reserved bucket for counters whose
        // reason name is not a valid token. The amount is
        // rescued; the raw name (arbitrary hand-edited
        // text) is never copied into the document/export.
        private const string InvalidReasonName =
            "invalid_reason_name";

        private static bool ReasonCountValue(JToken token,
            out int count)
        {
            count = 0;
            if (token == null) return false;
            if (token.Type == JTokenType.Integer ||
                token.Type == JTokenType.Float)
            {
                count = Math.Max(0, SafeInt(token, 0));
                return true;
            }
            if (token.Type == JTokenType.String)
            {
                long parsed;
                if (!long.TryParse(
                        ((string)token).Trim(),
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out parsed))
                    return false;
                count = parsed < 0 ? 0
                    : parsed > int.MaxValue
                        ? int.MaxValue : (int)parsed;
                return true;
            }
            var obj = token as JObject;
            if (obj != null)
                foreach (string key in new[]
                    { "count", "value", "total" })
                    if (obj[key] != null &&
                        ReasonCountValue(obj[key], out count))
                        return true;
            return false;
        }

        private static void AddSalvagedReason(JObject into,
            string name, int count, bool maxOnly)
        {
            if (string.IsNullOrEmpty(name)) return;
            if (!ValidDropSessionId(name))
                name = InvalidReasonName;
            long prior = Math.Max(0, SafeInt(into[name], 0));
            long total = maxOnly
                ? Math.Max(prior, count) : prior + count;
            into[name] = total > int.MaxValue
                ? int.MaxValue : (int)total;
        }

        // mon0337d27: malformed-entry rescue. A sidecar or
        // watermark entry whose counters sit at top level
        // (no reasons object), in a reasons array of
        // {reason,count}, or in {count:n} value objects
        // was counted invalid and its counters merged
        // nowhere (watermarks likewise, so the delta
        // re-merged). Salvage every count-shaped counter
        // into a normalized reasons object; null when
        // nothing is salvageable (entry stays named
        // invalid, never silently dropped). Top-level
        // salvage only when a known reason is present at
        // top level, so future numeric metadata alone is
        // not mistaken for counters; duplicates take the
        // max (absolute totals never regress).
        private static JObject SalvagedEntryReasons(
            JObject entry)
        {
            if (entry == null) return null;
            var salvaged = new JObject();
            var reasonsObj = entry["reasons"] as JObject;
            if (reasonsObj != null)
                foreach (JProperty prop in
                         reasonsObj.Properties())
                {
                    int count;
                    if (ReasonCountValue(prop.Value,
                            out count))
                        AddSalvagedReason(salvaged,
                            prop.Name, count, true);
                }
            var reasonsArr = entry["reasons"] as JArray;
            if (reasonsArr != null)
                foreach (JToken item in reasonsArr)
                {
                    var obj = item as JObject;
                    if (obj == null) continue;
                    string name = SafeString(obj["reason"])
                        ?? SafeString(obj["name"]);
                    int count;
                    JToken value = obj["count"] ?? obj["value"]
                        ?? obj["total"];
                    if (name != null &&
                        ReasonCountValue(value, out count))
                        AddSalvagedReason(salvaged, name,
                            count, true);
                }
            bool topKnown = false;
            foreach (string reason in DropCounterReasons)
            {
                int count;
                if (entry[reason] != null &&
                    ReasonCountValue(entry[reason],
                        out count))
                    topKnown = true;
            }
            if (topKnown)
                foreach (JProperty prop in
                         entry.Properties())
                {
                    if (prop.Name == "updatedUtc" ||
                        prop.Name == "reasons" ||
                        prop.Name == "schema" ||
                        prop.Name == "kind" ||
                        prop.Name == "sessionId")
                        continue;
                    int count;
                    if (ReasonCountValue(prop.Value,
                            out count))
                        AddSalvagedReason(salvaged,
                            prop.Name, count, true);
                }
            return salvaged.Count == 0 ? null : salvaged;
        }

        // Canonical entry: reasons object of plain integer
        // counters with valid-token names and no top-level
        // counters. Anything else salvageable is malformed
        // (named invalid until the write path normalizes).
        private static bool IsCanonicalDropEntry(
            JObject entry)
        {
            if (entry == null) return false;
            var reasons = entry["reasons"] as JObject;
            if (reasons == null) return false;
            foreach (JProperty prop in reasons.Properties())
                if (!ValidDropSessionId(prop.Name) ||
                    prop.Value == null ||
                    prop.Value.Type != JTokenType.Integer)
                    return false;
            foreach (string reason in DropCounterReasons)
                if (entry[reason] != null) return false;
            return true;
        }

        // Unmerged sidecar delta against the document
        // watermarks. Caller holds Gate when mutating;
        // read-only callers may not.
        // mon0337d27: malformed entries/watermarks salvage
        // (SalvagedEntryReasons), invalid-token reasons
        // land in invalid_reason_name, and the OWN session
        // counts for the excess its journal holds beyond
        // both the watermark and this session's in-memory
        // totals (known excess and unknown reasons were
        // invisible until the next process).
        private static JObject SidecarUnmergedByReason(
            JObject doc, JObject side)
        {
            var unmerged = new JObject();
            if (side == null) return unmerged;
            var sessions = side["sessions"] as JObject;
            if (sessions == null) return unmerged;
            var marks = doc == null ? null
                : doc["dropCounterSessions"] as JObject;
            JObject ownTotals;
            lock (Gate) ownTotals = SessionDropTotalsLocked();
            foreach (JProperty session in sessions.Properties())
            {
                var reasons = SalvagedEntryReasons(
                    session.Value as JObject);
                if (reasons == null) continue;
                var markReasons = marks == null ? null
                    : SalvagedEntryReasons(
                        marks[session.Name] as JObject);
                foreach (string reason in
                         ReasonNames(reasons, markReasons))
                {
                    int total = Math.Max(0,
                        SafeInt(reasons[reason], 0));
                    int merged = markReasons == null ? 0
                        : Math.Max(0,
                            SafeInt(markReasons[reason], 0));
                    if (session.Name == SessionId)
                        merged = Math.Max(merged, Math.Max(0,
                            SafeInt(ownTotals[reason], 0)));
                    int delta = total - merged;
                    if (delta <= 0) continue;
                    long sum = (long)Math.Max(0,
                        SafeInt(unmerged[reason], 0)) + delta;
                    unmerged[reason] = sum > int.MaxValue
                        ? int.MaxValue : (int)sum;
                }
            }
            return unmerged;
        }

        // Caller holds Gate (+ cross-process mutex on the
        // persist paths). Merge other sessions' sidecar
        // counters into the document exactly once and
        // stamp this session's watermark; a failed write
        // discards the document, watermarks included, so
        // the retry merges the same delta once.
        private static void MergeSidecarDroppedLocked(
            JObject doc)
        {
            JObject side = ReadDropSidecar();
            var marks = doc["dropCounterSessions"] as JObject;
            if (marks == null)
            {
                marks = new JObject();
                doc["dropCounterSessions"] = marks;
            }
            JObject ownTotals = SessionDropTotalsLocked();
            if (side != null)
            {
                var sessions = side["sessions"] as JObject;
                if (sessions != null)
                    foreach (JProperty session in
                             sessions.Properties())
                    {
                        var entry = session.Value as JObject;
                        // mon0337d27: malformed entries and
                        // watermarks salvage; invalid-token
                        // reasons merge under the reserved
                        // name. The own session merges the
                        // journal excess beyond watermark
                        // and in-memory totals (the session
                        // delta itself already bumped).
                        var reasons =
                            SalvagedEntryReasons(entry);
                        if (reasons == null) continue;
                        var markReasons =
                            SalvagedEntryReasons(
                                marks[session.Name]
                                    as JObject);
                        bool own =
                            session.Name == SessionId;
                        var newMark = new JObject();
                        foreach (string reason in
                                 ReasonNames(reasons,
                                     markReasons))
                        {
                            int total = Math.Max(0,
                                SafeInt(reasons[reason], 0));
                            int merged = markReasons == null
                                ? 0 : Math.Max(0, SafeInt(
                                    markReasons[reason], 0));
                            int effective = own
                                ? Math.Max(merged, Math.Max(0,
                                    SafeInt(
                                        ownTotals[reason],
                                        0)))
                                : merged;
                            if (total > effective)
                                BumpDropped(doc, reason,
                                    total - effective);
                            newMark[reason] = Math.Max(
                                Math.Max(total, merged),
                                own ? Math.Max(0, SafeInt(
                                    ownTotals[reason], 0))
                                    : 0);
                        }
                        marks[session.Name] = new JObject
                        {
                            ["updatedUtc"] = own
                                ? UtcNow()
                                : SafeString(
                                    entry["updatedUtc"]),
                            ["reasons"] = newMark
                        };
                    }
            }
            // mon0237d27: own watermark never regresses
            // below a higher journaled absolute.
            // mon0337d27: unknown/invalid-token reasons in
            // the prior own watermark survive too.
            var priorOwnReasons = SalvagedEntryReasons(
                marks[SessionId] as JObject);
            if (priorOwnReasons != null)
                foreach (JProperty prop in
                         priorOwnReasons.Properties())
                    ownTotals[prop.Name] = Math.Max(
                        Math.Max(0, SafeInt(
                            ownTotals[prop.Name], 0)),
                        Math.Max(0, SafeInt(
                            prop.Value, 0)));
            marks[SessionId] = new JObject
            {
                ["updatedUtc"] = UtcNow(),
                ["reasons"] = ownTotals
            };
            // Bounded watermarks: oldest sessions first
            // (never this one). mon0237d27: never prune a
            // session still present in the sidecar -- the
            // next persist re-merged its full totals
            // (double count, no rewrite needed). Prune
            // only marks whose sidecar entry is gone;
            // present marks are bounded by the sidecar
            // cap itself, so this stays bounded.
            var sidecarPresent = new System.Collections.Generic
                .HashSet<string>();
            if (side != null &&
                side["sessions"] is JObject sideSessions)
                foreach (JProperty sp in
                         sideSessions.Properties())
                    sidecarPresent.Add(sp.Name);
            while (marks.Count > MaxDropCounterSessions)
            {
                string oldest = null;
                string oldestStamp = null;
                foreach (JProperty mark in marks.Properties())
                {
                    if (mark.Name == SessionId ||
                        sidecarPresent.Contains(mark.Name))
                        continue;
                    var entry = mark.Value as JObject;
                    string stamp = entry == null ? ""
                        : SafeString(entry["updatedUtc"]) ?? "";
                    if (oldest == null ||
                        string.CompareOrdinal(stamp,
                            oldestStamp) < 0)
                    {
                        oldest = mark.Name;
                        oldestStamp = stamp;
                    }
                }
                if (oldest == null) break;
                marks.Remove(oldest);
            }
        }

        /// <summary>Caller holds Gate. A drop counter just
        /// moved: journal it to the sidecar (throttled;
        /// first move writes immediately, FlushPending and
        /// hard failures force). Never throws.</summary>
        private static bool NoteDropCountersChangedLocked(
            bool force)
        {
            _dropSidecarDirty = true;
            return WriteDropSidecarLocked(force);
        }

        internal static void NoteSuppressedUiRepeat()
        {
            try
            {
                lock (Gate)
                    NoteDropCountersChangedLocked(false);
            }
            catch { }
        }

        // Caller holds Gate (+ mutex). Fold a pruned
        // sidecar session's unmerged delta into the
        // reserved "__pruned__" aggregate, which merges
        // exactly once like any session. Unknown document
        // watermarks fold the full total: a lost counter
        // is worse than a named aggregate.
        private static void FoldPrunedSessionLocked(
            JObject sessions, string victim, JObject marks)
        {
            try
            {
                var entry = sessions[victim] as JObject;
                // mon0337d27: malformed victim/watermark
                // salvage instead of folding nothing.
                var reasons = SalvagedEntryReasons(entry);
                if (reasons == null) return;
                var markReasons = marks == null ? null
                    : SalvagedEntryReasons(
                        marks[victim] as JObject);
                var agg = sessions["__pruned__"] as JObject;
                var aggReasons = SalvagedEntryReasons(agg);
                if (aggReasons == null)
                {
                    aggReasons = new JObject();
                    agg = new JObject
                    {
                        ["updatedUtc"] = UtcNow(),
                        ["reasons"] = aggReasons
                    };
                    sessions["__pruned__"] = agg;
                }
                foreach (string reason in
                         ReasonNames(reasons, markReasons))
                {
                    int total = Math.Max(0,
                        SafeInt(reasons[reason], 0));
                    int merged = markReasons == null ? 0
                        : Math.Max(0, SafeInt(
                            markReasons[reason], 0));
                    int delta = total - merged;
                    if (delta <= 0) continue;
                    long sum = (long)Math.Max(0, SafeInt(
                        aggReasons[reason], 0)) + delta;
                    aggReasons[reason] = sum > int.MaxValue
                        ? int.MaxValue : (int)sum;
                }
                // mon0337d27: salvaged agg reasons are a
                // copy; write them back (also normalizes a
                // malformed aggregate) or the fold is lost.
                agg["reasons"] = aggReasons;
                agg["updatedUtc"] = UtcNow();
            }
            catch { }
        }

        // Caller holds Gate. Best-effort atomic sidecar
        // write under the same cross-process mutex as the
        // document (reentrant when the caller already holds
        // it; short wait otherwise, dirty stays set so the
        // next move/flush retries with absolute totals).
        // Returns true when the journal is clean (landed
        // or nothing to write); false while dirty remains
        // (throttle, mutex outage, transient read/write).
        private static bool WriteDropSidecarLocked(bool force)
        {
            try
            {
                if (!_dropSidecarDirty) return true;
                DateTime nowUtc = DateTime.UtcNow;
                if (!force &&
                    (nowUtc - _lastDropSidecarWriteUtc)
                        .TotalMilliseconds <
                        DropSidecarThrottleMs)
                    return false;
                JObject totals = SessionDropTotalsLocked();
                if (!AnyDropTotal(totals) &&
                    !File.Exists(DropCountersPath))
                {
                    _dropSidecarDirty = false;
                    return true;
                }
                // The simulated mutex failure stands for a
                // real unavailable mutex; the sidecar uses
                // the same one and must not pretend it landed.
                if (SimulateMutexFailureForTests)
                    return false;
                Directory.CreateDirectory(LogsDir);
                Mutex mutex = null;
                bool acquired = false;
                try
                {
                    try
                    {
                        mutex = new Mutex(false,
                            "Local\\OMNIX-BugMonitor-" +
                            StableHash(LogsDir));
                        try { acquired = mutex.WaitOne(50); }
                        catch (AbandonedMutexException)
                        { acquired = true; }
                    }
                    catch (PlatformNotSupportedException)
                    {
                        if (mutex != null)
                        {
                            try { mutex.Dispose(); }
                            catch { }
                            mutex = null;
                        }
                        acquired = true;
                    }
                    catch { return false; }
                    if (!acquired) return false;
                    string path = DropCountersPath;
                    bool sidePresent, sideTransient,
                        sideOversized;
                    JObject side = ReadDropSidecar(
                        out sidePresent, out sideTransient,
                        out sideOversized);
                    // mon0237d27: transiently unreadable
                    // is not corrupt -- never quarantine or
                    // overwrite a valid journal on a sharing
                    // violation; stay dirty and retry.
                    if (side == null && sidePresent &&
                        sideTransient)
                        return false;
                    int recovered = 0;
                    int pruned = 0;
                    int invalidRescued = 0;
                    int malformedRescued = 0;
                    if (side == null && File.Exists(path))
                    {
                        // Malformed/oversize sidecar: keep
                        // the evidence aside, counted, never
                        // silently overwritten.
                        try
                        {
                            File.Move(path, path + ".corrupt-" +
                                Guid.NewGuid().ToString("N")
                                    .Substring(0, 8));
                        }
                        catch { }
                        try
                        {
                            recovered = Directory.GetFiles(
                                LogsDir, DropCountersFileName +
                                ".corrupt-*").Length;
                        }
                        catch { recovered = 1; }
                    }
                    if (side == null)
                        side = new JObject
                        {
                            ["schema"] = 1,
                            ["kind"] =
                                "omnix-bug-drop-counters",
                            ["sessions"] = new JObject()
                        };
                    else
                    {
                        recovered = Math.Max(recovered,
                            Math.Max(0, SafeInt(side[
                                "recoveredCorruptSidecars"], 0)));
                        pruned = Math.Max(0, SafeInt(
                            side["prunedSessions"], 0));
                        invalidRescued = Math.Max(0,
                            SafeInt(side[
                                "invalidSessionsRescued"], 0));
                        malformedRescued = Math.Max(0,
                            SafeInt(side[
                                "malformedSessionsRescued"],
                                0));
                        // mon0307d27: a salvaged oversize
                        // journal rewritten as-is stays
                        // oversize forever (unknown pad
                        // fields ride along). Rebuild the
                        // known particles only; sessions
                        // and counters are preserved.
                        if (sideOversized)
                            side = new JObject
                            {
                                ["schema"] = 1,
                                ["kind"] =
                                    "omnix-bug-drop-counters",
                                ["sessions"] =
                                    side["sessions"]
                            };
                    }
                    var sessions =
                        (JObject)side["sessions"];
                    // mon0237d27: journaled absolutes never
                    // regress on a rewrite. mon0337d27:
                    // salvaged prior own counters of every
                    // reason (unknown/invalid-token too)
                    // ride along, and they alone are a
                    // reason to write.
                    var priorOwnReasons =
                        SalvagedEntryReasons(
                            sessions[SessionId] as JObject);
                    if (priorOwnReasons != null)
                        foreach (JProperty prop in
                                 priorOwnReasons.Properties())
                            totals[prop.Name] = Math.Max(
                                Math.Max(0, SafeInt(
                                    totals[prop.Name], 0)),
                                Math.Max(0, SafeInt(
                                    prop.Value, 0)));
                    if (AnyDropTotal(totals))
                        sessions[SessionId] = new JObject
                        {
                            ["updatedUtc"] = UtcNow(),
                            ["reasons"] = totals
                        };
                    // mon0307d27: document watermarks read
                    // once for every fold below (each fold
                    // used to re-read/re-parse the whole
                    // document per pruned session).
                    JObject foldDoc = ReadDocTolerant();
                    var foldMarks = foldDoc == null ? null
                        : foldDoc["dropCounterSessions"]
                            as JObject;
                    // mon0307d27: retire invalid-id entries
                    // by folding their unmerged delta into
                    // __pruned__ (already-merged amounts
                    // excluded by watermark), counted.
                    // mon0337d27: malformed-but-salvageable
                    // invalid entries fold the same way;
                    // unsalvageable entries stay and keep
                    // counting as invalid in the particle.
                    foreach (JProperty session in
                             new List<JProperty>(
                                 sessions.Properties()))
                    {
                        if (session.Name == SessionId ||
                            ValidDropSessionId(session.Name))
                            continue;
                        var entry = session.Value as JObject;
                        if (SalvagedEntryReasons(entry)
                                == null)
                            continue;
                        FoldPrunedSessionLocked(sessions,
                            session.Name, foldMarks);
                        sessions.Remove(session.Name);
                        invalidRescued = (int)Math.Min(
                            int.MaxValue,
                            (long)invalidRescued + 1);
                    }
                    // mon0337d27: normalize malformed-but-
                    // salvageable entries to canonical form
                    // (counted), so invalidSessions does
                    // not block the audit forever over
                    // counters already rescued exactly.
                    foreach (JProperty session in
                             new List<JProperty>(
                                 sessions.Properties()))
                    {
                        if (!ValidDropSessionId(session.Name))
                            continue;
                        var entry = session.Value as JObject;
                        if (IsCanonicalDropEntry(entry))
                            continue;
                        var salvaged =
                            SalvagedEntryReasons(entry);
                        if (salvaged == null) continue;
                        sessions[session.Name] = new JObject
                        {
                            ["updatedUtc"] =
                                SafeString(
                                    entry["updatedUtc"])
                                ?? UtcNow(),
                            ["reasons"] = salvaged
                        };
                        malformedRescued = (int)Math.Min(
                            int.MaxValue,
                            (long)malformedRescued + 1);
                    }
                    while (sessions.Count >
                           MaxDropCounterSessions)
                    {
                        string oldest = null;
                        string oldestStamp = null;
                        foreach (JProperty session in
                                 sessions.Properties())
                        {
                            if (session.Name == SessionId ||
                                session.Name == "__pruned__")
                                continue;
                            var entry = session.Value
                                as JObject;
                            string stamp = entry == null
                                ? "" : SafeString(
                                    entry["updatedUtc"]) ?? "";
                            if (oldest == null ||
                                string.CompareOrdinal(stamp,
                                    oldestStamp) < 0)
                            {
                                oldest = session.Name;
                                oldestStamp = stamp;
                            }
                        }
                        if (oldest == null) break;
                        // mon0237d27: fold the victim's
                        // unmerged delta into the reserved
                        // aggregate instead of losing it;
                        // already-merged amounts (document
                        // watermark) are not folded again.
                        FoldPrunedSessionLocked(sessions,
                            oldest, foldMarks);
                        sessions.Remove(oldest);
                        pruned = (int)Math.Min(int.MaxValue,
                            (long)pruned + 1);
                    }
                    side["updatedUtc"] = UtcNow();
                    side["prunedSessions"] = pruned;
                    side["recoveredCorruptSidecars"] =
                        recovered;
                    side["invalidSessionsRescued"] =
                        invalidRescued;
                    side["malformedSessionsRescued"] =
                        malformedRescued;
                    string temp = path + "." +
                        Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        byte[] bytes = new UTF8Encoding(false)
                            .GetBytes(LogRedactor
                                .ProtectDocumentTextForStorage(
                                    side.ToString(
                                        Formatting.Indented)));
                        using (var stream = new FileStream(
                                   temp, FileMode.Create,
                                   FileAccess.Write,
                                   FileShare.None))
                        {
                            stream.Write(bytes, 0,
                                bytes.Length);
                            stream.Flush(true);
                        }
                        if (File.Exists(path))
                            File.Replace(temp, path, null);
                        else File.Move(temp, path);
                    }
                    catch
                    {
                        try
                        {
                            if (File.Exists(temp))
                                File.Delete(temp);
                        }
                        catch { }
                        return false;
                    }
                    _dropSidecarDirty = false;
                    _lastDropSidecarWriteUtc = nowUtc;
                }
                finally
                {
                    if (acquired && mutex != null)
                    {
                        try { mutex.ReleaseMutex(); }
                        catch { }
                    }
                    if (mutex != null)
                    {
                        try { mutex.Dispose(); } catch { }
                    }
                }
                return !_dropSidecarDirty;
            }
            catch { return false; }
        }

        // Export particle: sidecar presence + how much of
        // it the document has not merged yet (other
        // sessions vs watermarks, plus this session's
        // unmerged delta).
        internal static JObject
            DropCounterSidecarParticleForAudit()
        {
            JObject doc = ReadDocTolerant();
            bool watermarksUnknown = false;
            try
            {
                // mon0307d27: a present-but-unreadable
                // document means unmerged is an upper
                // bound, not an exact count; name it so
                // the audit cannot read pass over it.
                watermarksUnknown = doc == null &&
                    File.Exists(BugFilePath);
            }
            catch { }
            return DropSidecarExportParticle(doc,
                watermarksUnknown);
        }

        // mon0407d27: event core-field integrity for
        // the audit facet. The audit had no sequence
        // check at all, so duplicate/out-of-order/
        // invalid seq, garbage tsUtc/durationMs and
        // non-object events read pass. Missing seq
        // (legacy) is reported but not imperfect.
        internal static JObject
            EventIntegrityParticleForAudit()
        {
            JObject doc = ReadDocTolerant();
            if (doc == null)
            {
                bool present = false;
                try { present = File.Exists(BugFilePath); }
                catch { }
                return new JObject
                {
                    ["present"] = present,
                    ["unreadable"] = present,
                    ["imperfect"] = present
                };
            }
            var events = doc["events"] as JArray ??
                new JArray();
            JObject summary = Summary(events, doc);
            var particle = new JObject
            {
                ["present"] = true,
                ["unreadable"] = false
            };
            int imperfectTotal = 0;
            foreach (string key in new[]
                { "malformedEvents", "invalidSeqEvents",
                  "missingSeqEvents", "duplicateSeqEvents",
                  "outOfOrderSeqEvents", "missingTsEvents",
                  "invalidTsEvents",
                  "futureTsEvents",
                  "invalidDurationEvents",
                  "invalidLastSeenEvents",
                  "futureLastSeenEvents",
                  "lastSeenBeforeTsEvents",
                  "invalidRepeatCountEvents",
                  "duplicateIdEvents", "missingIdEvents",
                  "invalidWaitMsEvents",
                  "invalidPhaseElapsedEvents",
                  "invalidPreviousElapsedEvents",
                  "missingTsLocalEvents",
                  "invalidTsLocalEvents",
                  "mismatchedTsLocalEvents",
                  "invalidElapsedMsEvents",
                  "invalidStepMsEvents",
                  "invalidTotalMsEvents",
                  "missingLastSeenLocalEvents",
                  "invalidLastSeenLocalEvents",
                  "mismatchedLastSeenLocalEvents",
                  "missingSessionEvents",
                  "missingTraceEvents",
                  "crossSessionTraceEvents",
                  "crossProcessSessionEvents",
                  "missingProcessIdEvents",
                  "invalidProcessIdEvents",
                  "missingThreadIdEvents",
                  "invalidThreadIdEvents",
                  "invalidStepIndexEvents",
                  "invalidStepCountEvents",
                  "invalidAttemptEvents",
                  "invalidCheckCountEvents",
                  "invalidSuccessfulWritesEvents",
                  "invalidFailedWritesEvents",
                  "invalidGenerationEvents",
                  "invalidLinesEvents",
                  "invalidRejectionsEvents",
                  "conflictingThreadIdEvents",
                  "invalidPropertiesEvents",
                  "invalidClickEvents",
                  "invalidSuppressedRepeatsEvents",
                  "invalidBreadcrumbsOmittedEvents",
                  "invalidInnerExceptionsOmittedEvents",
                  "invalidClockSkewMsEvents",
                  "invalidHresultEvents",
                  "invalidActivityIdEvents",
                  "invalidDisagreementsEvents",
                  "invalidDisagreementsOmittedEvents",
                  "invalidChecksRunEvents",
                  "invalidChecksSkippedEvents",
                  "invalidFindingCountEvents",
                  "invalidAuditErrorsEvents",
                  "invalidAuditWarningsEvents",
                  "invalidAuditInfosEvents",
                  "invalidDualDisagreementsEvents",
                  "invalidBoolParticleEvents",
                  "invalidCharsEvents",
                  "invalidOmittedEvents",
                  "invalidCountEvents",
                  "invalidMsEvents",
                  "invalidEventParticleEvents",
                  "invalidBytesEvents",
                  "invalidIndexEvents",
                  "invalidWritesEvents",
                  "invalidDurationUnitEvents",
                  "invalidPluralCountEvents",
                  "invalidOffsetLengthEvents" })
            {
                int value = Math.Max(0,
                    SafeInt(summary[key], 0));
                particle[key] = value;
                // mon0437d27: missing tsUtc is the same
                // legacy class as missing seq.
                if (key != "missingSeqEvents" &&
                    key != "missingTsEvents" &&
                    key != "missingIdEvents" &&
                    key != "missingTsLocalEvents" &&
                    key != "missingLastSeenLocalEvents" &&
                    key != "missingSessionEvents" &&
                    key != "missingProcessIdEvents" &&
                    key != "missingThreadIdEvents" &&
                    key != "missingTraceEvents")
                    imperfectTotal += value;
            }
            particle["imperfect"] = imperfectTotal > 0;
            return particle;
        }

        private static JObject DropSidecarExportParticle(
            JObject doc)
        {
            return DropSidecarExportParticle(doc, false);
        }

        private static JObject DropSidecarExportParticle(
            JObject doc, bool docWatermarksUnknown)
        {
            bool sidePresent, sideTransient, sideOversized;
            JObject side = ReadDropSidecar(
                out sidePresent, out sideTransient,
                out sideOversized);
            long unmerged = 0;
            JObject other = SidecarUnmergedByReason(doc, side);
            foreach (JProperty prop in other.Properties())
                unmerged += Math.Max(0,
                    SafeInt(prop.Value, 0));
            lock (Gate)
            {
                unmerged += Math.Max(0, _droppedBreadcrumbs -
                    _mergedDroppedBreadcrumbs);
                unmerged += Math.Max(0, _droppedDeferredInfo -
                    _mergedDroppedDeferredInfo);
                unmerged += Math.Max(0,
                    _droppedPendingBatches -
                    _mergedDroppedPendingBatches);
                unmerged += Math.Max(0,
                    RuntimeDiagnosticJournal
                        .SuppressedUiRepeatsTotal -
                    _mergedSuppressedUiRepeats);
                unmerged += Math.Max(0,
                    _supersededAuditSnapshots -
                    _mergedSupersededAuditSnapshots);
                unmerged += Math.Max(0,
                    _droppedAuditSnapshots -
                    _mergedDroppedAuditSnapshots);
                unmerged += Math.Max(0L,
                    _spoolFailures - _mergedSpoolFailures);
            }
            var sessions = side == null ? null
                : side["sessions"] as JObject;
            int invalidSessions = 0;
            int unknownReasonSessions = 0;
            int invalidReasonSessions = 0;
            if (sessions != null)
                foreach (JProperty session in
                         sessions.Properties())
                {
                    var entry = session.Value as JObject;
                    // mon0337d27: malformed-but-salvageable
                    // is still named invalid until the
                    // write path normalizes it; merged
                    // unknown/invalid-token counters stay
                    // named for the audit (unmerged 0 is
                    // not "understood").
                    if (!ValidDropSessionId(session.Name) ||
                        !IsCanonicalDropEntry(entry))
                        invalidSessions++;
                    var salvaged =
                        SalvagedEntryReasons(entry);
                    if (salvaged == null) continue;
                    bool hasUnknown = false;
                    foreach (JProperty prop in
                             salvaged.Properties())
                    {
                        if (SafeInt(prop.Value, 0) <= 0)
                            continue;
                        if (prop.Name == InvalidReasonName)
                            invalidReasonSessions++;
                        else if (Array.IndexOf(
                                DropCounterReasons,
                                prop.Name) < 0)
                            hasUnknown = true;
                    }
                    if (hasUnknown) unknownReasonSessions++;
                }
            bool pendingWrite;
            lock (Gate) pendingWrite = _dropSidecarDirty;
            long unknownReasonDropped = 0;
            long invalidReasonDropped = 0;
            foreach (JProperty prop in other.Properties())
            {
                if (prop.Name == InvalidReasonName)
                    invalidReasonDropped += Math.Max(0,
                        SafeInt(prop.Value, 0));
                else if (Array.IndexOf(DropCounterReasons,
                        prop.Name) < 0)
                    unknownReasonDropped += Math.Max(0,
                        SafeInt(prop.Value, 0));
            }
            return new JObject
            {
                // mon0237d27: present-but-unreadable and
                // pending-write named, never present:false
                // over a corrupt/transient journal.
                ["present"] = sidePresent,
                ["unreadable"] = sidePresent && side == null,
                ["transientUnreadable"] = sideTransient,
                ["pendingWrite"] = pendingWrite,
                ["invalidSessions"] = invalidSessions,
                ["invalidSessionsRescued"] = side == null
                    ? 0 : Math.Max(0, SafeInt(side[
                        "invalidSessionsRescued"], 0)),
                ["oversized"] = sideOversized,
                ["schema"] = side == null ? 0
                    : SafeInt(side["schema"], 0),
                ["docWatermarksUnknown"] =
                    docWatermarksUnknown,
                ["unknownReasonDropped"] =
                    unknownReasonDropped > int.MaxValue
                        ? int.MaxValue
                        : (int)unknownReasonDropped,
                ["unknownReasonSessions"] =
                    unknownReasonSessions,
                ["invalidReasonDropped"] =
                    invalidReasonDropped > int.MaxValue
                        ? int.MaxValue
                        : (int)invalidReasonDropped,
                ["invalidReasonSessions"] =
                    invalidReasonSessions,
                ["malformedSessionsRescued"] = side == null
                    ? 0 : Math.Max(0, SafeInt(side[
                        "malformedSessionsRescued"], 0)),
                ["file"] = DropCountersFileName,
                ["sessions"] = sessions == null
                    ? 0 : sessions.Count,
                ["prunedSessions"] = side == null ? 0
                    : Math.Max(0, SafeInt(
                        side["prunedSessions"], 0)),
                ["recoveredCorruptSidecars"] = side == null
                    ? 0 : Math.Max(0, SafeInt(side[
                        "recoveredCorruptSidecars"], 0)),
                ["unmergedDropped"] = unmerged > int.MaxValue
                    ? int.MaxValue : (int)unmerged
            };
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
            // mon0407: legacy critical:"true" counted in the
            // summary but not here, so critical_evicted missed it.
            bool critical = ev != null && SafeBool(ev["critical"]);
            NoteTrimEvictedLocked(doc, ev);
            events.RemoveAt(victim);
            // Evicted fingerprints must not defer a later repeat
            // whose only copy just left (round 18).
            InvalidateFingerprintIndexLocked();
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
            public int OrphanTerminals;
            public int SupersededAudit, DroppedAudit;
            public long SpoolFailures;
            public long SinkFailures, LogWriterAppend;
            public long LogWriterSecret, LogWriterRotation;
            public long LogWriterRotationFailures;
            public Dictionary<string, long> SinkByStream;
        }

        private static MergeWatermarks SnapshotMergeWatermarksLocked()
        {
            return new MergeWatermarks
            {
                Breadcrumbs = _mergedDroppedBreadcrumbs,
                DeferredInfo = _mergedDroppedDeferredInfo,
                PendingBatches = _mergedDroppedPendingBatches,
                SuppressedUiRepeats = _mergedSuppressedUiRepeats,
                OrphanTerminals = _mergedOrphanTerminals,
                DedupedSession = _dedupedEventsSession,
                SupersededAudit =
                    _mergedSupersededAuditSnapshots,
                DroppedAudit = _mergedDroppedAuditSnapshots,
                SpoolFailures = _mergedSpoolFailures,
                SinkFailures = _mergedSinkFailures,
                LogWriterAppend = _mergedLogWriterAppendFailures,
                LogWriterSecret = _mergedLogWriterSecretBlocked,
                LogWriterRotation =
                    _mergedLogWriterRotationTruncations,
                LogWriterRotationFailures =
                    _mergedLogWriterRotationFailures,
                SinkByStream = new Dictionary<string, long>(
                    _mergedSinkByStream)
            };
        }

        private static void RestoreMergeWatermarksLocked(
            MergeWatermarks marks)
        {
            _mergedDroppedBreadcrumbs = marks.Breadcrumbs;
            _mergedDroppedDeferredInfo = marks.DeferredInfo;
            _mergedDroppedPendingBatches = marks.PendingBatches;
            _mergedSuppressedUiRepeats = marks.SuppressedUiRepeats;
            _mergedOrphanTerminals = marks.OrphanTerminals;
            _dedupedEventsSession = marks.DedupedSession;
            _mergedSupersededAuditSnapshots =
                marks.SupersededAudit;
            _mergedDroppedAuditSnapshots = marks.DroppedAudit;
            _mergedSpoolFailures = marks.SpoolFailures;
            _mergedSinkFailures = marks.SinkFailures;
            _mergedLogWriterAppendFailures = marks.LogWriterAppend;
            _mergedLogWriterSecretBlocked = marks.LogWriterSecret;
            _mergedLogWriterRotationTruncations =
                marks.LogWriterRotation;
            _mergedLogWriterRotationFailures =
                marks.LogWriterRotationFailures;
            _mergedSinkByStream.Clear();
            if (marks.SinkByStream != null)
                foreach (var kv in marks.SinkByStream)
                    _mergedSinkByStream[kv.Key] = kv.Value;
        }

        internal static int DedupedEventSessionCount
        {
            get { lock (Gate) return _dedupedEventsSession; }
        }

        /// <summary>Caller holds Gate. Breadcrumb queue is bounded;
        /// evictions are counted, never silent.</summary>
        // Identity fields a breadcrumb keeps. Full event clones
        // (~35 properties) made every warning carry a 20-event
        // trail that the shadow recorder, journal sinks and
        // persist sanitizer each re-cloned and re-redacted
        // property by property: one repeated warning cost ~16x
        // an info event synchronously even with its persist
        // deferred (CI round 18 segment arm). The trail's job is
        // lead-up identity; the owning events keep full detail.
        private static readonly string[] BreadcrumbFields =
        {
            "id", "seq", "tsUtc", "severity", "category",
            "operation", "status", "outcome", "host", "traceId",
            "fingerprint", "durationMs", "summary", "errorType",
            "hresult"
        };

        private static void EnqueueBreadcrumbLocked(JObject ev)
        {
            var copy = new JObject();
            foreach (string field in BreadcrumbFields)
            {
                JToken value = ev[field];
                if (value != null) copy[field] = value.DeepClone();
            }
            Breadcrumbs.AddLast(copy);
            bool crumbDropped = false;
            while (Breadcrumbs.Count > EffectiveMaxBreadcrumbs)
            {
                // Info flood must not evict error
                // breadcrumbs (integration mon0107):
                // drop oldest info first, in place.
                LinkedListNode<JObject> victim =
                    Breadcrumbs.First;
                for (var node = Breadcrumbs.First; node != null;
                     node = node.Next)
                    if (SafeString(node.Value["severity"]) ==
                        "info")
                    { victim = node; break; }
                Breadcrumbs.Remove(victim);
                crumbDropped = true;
                _droppedBreadcrumbs = (int)Math.Min(int.MaxValue, (long)_droppedBreadcrumbs + 1); // mon2237d26: long first, x+1 overflowed before Min
            }
            // mon0207d27: persist=false / audit-build paths
            // have no persist following; journal the drop.
            if (crumbDropped)
                NoteDropCountersChangedLocked(false);
        }

        // Tests point the monitor at a temp folder. Production never sets this.
        internal static string OverrideLogsDir
        {
            get { return _overrideLogsDir; } // lock-free, see InBuildSession
            set
            {
                lock (Gate)
                {
                    _overrideLogsDir = value;
                    ClearDocCacheLocked();
                    _pendingAuditSnapshot = null;
                    _pendingAuditSnapshotDir = null;
                    Breadcrumbs.Clear();
                    Pending.Clear();
                    DeferredInfo.Clear();
                    _buildSessionDepth = 0;
                    _buildSessionId = null;
                    _buildSessionLabel = null;
                    _spoolSequence = 0;
                    _spoolFailures = 0;
                    _mergedSpoolFailures = 0;
                    _spooledEvents = 0;
                    _deferredEnvironment = null;
                    _droppedPendingBatches = 0;
                    _droppedDeferredInfo = 0;
                    _droppedBreadcrumbs = 0;
                    _dedupedEventsSession = 0;
                    _mergedDroppedBreadcrumbs = 0;
                    _mergedDroppedDeferredInfo = 0;
                    _mergedDroppedPendingBatches = 0;
                    // Journal session totals are not reset
                    // by a logs-dir switch; watermark them
                    // so prior drops do not merge into the
                    // new document (sequence pollution).
                    _mergedSuppressedUiRepeats =
                        RuntimeDiagnosticJournal
                            .SuppressedUiRepeatsTotal;
                    _mergedOrphanTerminals =
                        RuntimeDiagnosticJournal
                            .OrphanTerminalCount;
                    // NET4: Logger/LogFileWriter session
                    // totals are likewise not reset by a
                    // logs-dir switch. Without watermarking
                    // them, a predecessor flood's dropped
                    // log lines (308k in shard 13) merged
                    // into the fresh document's
                    // droppedByReason/headline on first
                    // persist, contradicting the fresh
                    // document beside it (mon1437).
                    _mergedDroppedLogLines =
                        LogFileWriter.DroppedLineCount;
                    _mergedLogWriterAppendFailures =
                        LogFileWriter.AppendFailureCount;
                    _mergedLogWriterSecretBlocked =
                        LogFileWriter.SecretBlockedLineCount;
                    _mergedLogWriterRotationTruncations =
                        LogFileWriter.RotationTruncationCount;
                    _mergedLogWriterRotationFailures =
                        LogFileWriter.RotationFailureCount;
                    JObject sinkSnapshot =
                        Logger.SinkFailureSnapshot();
                    _mergedSinkFailures =
                        SafeLong(sinkSnapshot["total"], 0);
                    _mergedSinkByStream.Clear();
                    var sinkByStream =
                        sinkSnapshot["byStream"] as JObject;
                    if (sinkByStream != null)
                        foreach (JProperty prop in
                                 sinkByStream.Properties())
                            _mergedSinkByStream[prop.Name] =
                                SafeLong(prop.Value, 0);
                    _supersededAuditSnapshots = 0;
                    _droppedAuditSnapshots = 0;
                    _mergedSupersededAuditSnapshots = 0;
                    _mergedDroppedAuditSnapshots = 0;
                    _dropSidecarDirty = false;
                    _lastDropSidecarWriteUtc =
                        DateTime.MinValue;
                    _documentWrites = 0;
                    _trimSerializations = 0;
                    _pendingTimerArmCount = 0;
                    DisarmPendingTimerLocked();
                    _deferredTimerArmed = false;
                    _lastDeferredUtc = DateTime.MinValue;
                    _firstDeferredUtc = DateTime.MinValue;
                    if (_deferredTimer != null)
                    {
                        try
                        {
                            _deferredTimer.Change(Timeout.Infinite,
                                Timeout.Infinite);
                        }
                        catch { }
                    }
                    _pendingCorruptRecoveries = 0;
                    _pendingFutureSchema = 0;
                    _pendingFutureSchemaEvents = 0;
                    _pendingOrphanTmp = 0;
                    _orphanTmpCleanedTotal = 0;
                    _pendingCorruptBackups = 0;
                    _pendingCorruptDir = null;
                    _lastDroppedDeferredInfoTs = null;
                    PendingDroppedBySeverity.Clear();
                    MergedPendingDroppedBySeverity.Clear();
                    PendingDroppedLastTs.Clear();
                    SimulateMutexFailureForTests = false;
                    SimulateTransientReadFailureForTests = false;
                    FlushSnapshotHookForTests = null;
                    _sequence = 0;
                    lock (TimestampGate)
                    {
                        _lastTimestampUtcTicks = 0;
                        _anchorWallUtcTicks = 0;
                        _anchorStopwatchTicks = 0;
                        _futureDivergedSinceStopwatch = 0;
                    }
                }
                // Outside Gate: dual/shadow take their own locks
                // and dual compare takes Gate (lock inversion).
                try { DualMonitor.Reset(); } catch { }
                try { ShadowMonitor.ResetForTests(); } catch { }
            }
        }

        // Test-harness default root (internal; production never
        // sets it): consulted only when OverrideLogsDir is null,
        // so a test that points the monitor at its own folder and
        // later resets the override to null falls back to the
        // harness temp folder instead of the real user logs dir.
        // Without it every shard/lane process recorded into the
        // one shared omnix-bugs.json (20 MB locally): each
        // synchronous error persist re-hashed, re-summarized,
        // re-sealed and rewrote that whole document under the
        // cross-process mutex contended by every other test
        // process, and shard 4/16 stalled in Summary inside
        // BughuntNet2207Tests past the 20-minute CI timeout.
        // Unlike OverrideLogsDir, setting this clears no state:
        // it is the process default, not a per-test switch.
        internal static string DefaultLogsDirForTests
        {
            get { return _defaultLogsDirForTests; }
            set { _defaultLogsDirForTests = value; }
        }

        public static string LogsDir
        {
            get
            {
                string over = OverrideLogsDir;
                if (!string.IsNullOrEmpty(over)) return over;
                string testDefault = _defaultLogsDirForTests;
                if (!string.IsNullOrEmpty(testDefault))
                    return testDefault;
                return OMNIX.Core.Util.AppDataPaths.Local("logs");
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
                return RecordEvent(severity, category, source, message,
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
                // mon2307: "Error: pane did not open" / "crash on
                // startup" / "provider timeout" recorded as info
                // (deferred, invisible to failure counts).
                string severity = ContainsFatal(message) ? "fatal"
                    : ContainsRealFailure(message) ||
                      ContainsLifecycleFailure(message)
                        ? "warning" : "info";
                string category = InferCategory(operation, message, null);
                if (category == "general") category = "vsto_load";
                return RecordEvent(severity, category, operation, message,
                    null, host, officeVersion, CurrentTraceId, true);
            }
            catch { return false; }
        }

        /// <summary>Record one proactive-audit finding with structured
        /// evidence and fa/en fix hints. Fingerprint is checkId+evidence so
        /// the same wrong detail dedupes instead of flooding the file.</summary>
        internal static bool RecordAuditFinding(JObject finding, string host, string officeVersion)
        {
            // Route through the batch path so the singular form
            // also emits the journal particle (mon0237).
            return RecordAuditFindings(
                new List<JObject> { finding }, host, officeVersion);
        }

        /// <summary>Record many audit findings in ONE document rewrite.
        /// Previously each finding re-read, re-trimmed and re-wrote the whole
        /// (up to 2 MB) document under the cross-process mutex, so a doctor
        /// run with dozens of findings blocked other hosts repeatedly.</summary>
        internal static bool RecordAuditFindings(IList<JObject> findings, string host, string officeVersion)
        {
            bool queued;
            return RecordAuditFindings(findings, host, officeVersion,
                out queued);
        }

        /// <summary>True only when findings are ON DISK. Queued
        /// (mutex/write failure) reports false + queued=true;
        /// info findings persist synchronously instead of
        /// deferring, so a healthy audit is really stored.</summary>
        internal static bool RecordAuditFindings(IList<JObject> findings, string host, string officeVersion, out bool queued)
        {
            queued = false;
            try
            {
                if (findings == null || findings.Count == 0) return true;
                var events = new List<JObject>();
                foreach (JObject finding in findings)
                {
                    JObject ev = BuildAuditEvent(finding, host, officeVersion);
                    if (ev != null) events.Add(ev);
                }
                // mon0307: a finding that failed to build was
                // dropped yet findingsPersisted claimed true.
                // mon0337: queued/deferred also claimed persisted.
                bool stored = events.Count == 0;
                bool recorded = events.Count == 0 ||
                    PersistBatch(events, null, true, true, false,
                        out stored);
                queued = recorded && !stored;
                bool persisted = events.Count == findings.Count &&
                    stored;
                // mon0237: audit findings reached only the bug
                // document, never the runtime journal, so the
                // diagnostic export (journal-fed) showed no audit
                // evidence at all. Emit a journal-only particle
                // per finding (no BugMonitor mirror: the rich
                // finding above is the persisted record).
                foreach (JObject ev in events)
                {
                    string sev = SafeString(ev["severity"]);
                    RuntimeDiagnosticJournal.EventJournalOnly(
                        "proactive_audit", null,
                        sev == "info" ? "check_passed"
                            : sev == "warning" ? "check_failed"
                            : "check_error",
                        SafeLong(ev["durationMs"], 0) > 0
                            ? (long?)SafeLong(ev["durationMs"], 0)
                            : null,
                        "checkId=" + SafeString(ev["checkId"]) +
                        ";auditCategory=" +
                            SafeString(ev["auditCategory"]) +
                        ";severity=" + sev +
                        ";outcome=" + SafeString(ev["outcome"]) +
                        (SafeString(ev["auditRunId"]) == null ? ""
                            : ";auditRunId=" +
                              SafeString(ev["auditRunId"])));
                }
                return persisted;
            }
            catch { return false; }
        }

        private static JObject BuildAuditEvent(JObject finding, string host, string officeVersion)
        {
            try
            {
                if (finding == null) return null;
                // SafeString, not casts: one wrong-typed field
                // (numeric checkId/elapsedMs) threw and silently
                // dropped the whole finding.
                string rawCheckId =
                    SafeString(finding["checkId"]) ??
                    (finding["checkId"] == null ? null
                        : SafeLong(finding["checkId"], 0).ToString(
                            CultureInfo.InvariantCulture));
                string checkId = CleanToken(rawCheckId, 80);
                // mon0637d26 (dual): severity punctuation
                // CleanToken keeps (warn-ing, severe.,
                // crit-ical) folded to warning/error/
                // fatal in the dual monitor but became
                // info/other/check_passed here. One
                // spelling rule: strip non-alphanumerics,
                // then the shared alias map.
                string rawSeverity = FoldSeverityToken(
                    SafeString(finding["severity"]));
                string severity =
                    rawSeverity == "error" || rawSeverity == "fatal" ||
                    rawSeverity == "warning" || rawSeverity == "critical" ||
                    rawSeverity == "severe" || rawSeverity == "warn" ||
                    rawSeverity == "err" || rawSeverity == "info" ||
                    rawSeverity == "debug" || rawSeverity == "trace" ||
                    rawSeverity == "information" ||
                    rawSeverity == "verbose"
                        ? NormalizeSeverity(rawSeverity) : "info";
                JObject ev = BuildEvent(severity,
                    "audit_" + CleanToken(
                        SafeString(finding["category"]), 24),
                    checkId,
                    SafeString(finding["titleEn"]) ?? checkId,
                    null, host, officeVersion, CurrentTraceId);
                CleanTokenStamped(ev, "checkId",
                    rawCheckId, 80);
                // Dual-audit reconciliation: the run identity stamped
                // on the finding survives into the persisted event, so
                // startup vs About-view findings are matchable in the
                // sendable bug file. Kept out of the fingerprint
                // basis below, so repeat dedupe is unchanged.
                // SafeString, not a cast: an object/array runId
                // threw and dropped the whole finding. CleanToken
                // never returns empty ("unknown"), so a missing
                // runId was stamped "unknown" and unrelated runs
                // falsely reconciled as one dual-audit run; stamp
                // only a real run identity.
                string rawRunId = SafeString(finding["runId"]);
                if (rawRunId == null && finding["runId"] != null &&
                    (finding["runId"].Type == JTokenType.Integer ||
                     finding["runId"].Type == JTokenType.Float))
                    rawRunId = SafeLong(finding["runId"], 0).ToString(
                        CultureInfo.InvariantCulture);
                if (!string.IsNullOrWhiteSpace(rawRunId))
                {
                    string auditRunId = CleanToken(rawRunId, 64);
                    if (auditRunId != "unknown")
                        ev["auditRunId"] = auditRunId;
                }
                CleanTokenStamped(ev, "auditCategory",
                    SafeString(finding["category"]), 32);
                // Capability/skill audit evidence ids become structured
                // fields so byCapability/bySkill count audit findings too.
                var auditEvidence = finding["evidence"] as JObject;
                string auditId = auditEvidence == null ? null
                    : SafeString(auditEvidence["id"]) ??
                      (auditEvidence["id"] == null ? null
                          : SafeLong(auditEvidence["id"], 0).ToString(
                              CultureInfo.InvariantCulture));
                // mon0637d26 (dual): category case/
                // padding folded in dual identity but
                // this gate was exact, so byCapability/
                // bySkill counted nothing.
                string findingCategory = NormalizeFormC(
                    SafeString(finding["category"]) ?? "")
                    .Trim().ToLowerInvariant();
                if (!string.IsNullOrEmpty(auditId) &&
                    findingCategory == "capability")
                    CleanTokenStamped(ev, "capability",
                        auditId, 100);
                if (!string.IsNullOrEmpty(auditId) &&
                    findingCategory == "skill")
                    CleanTokenStamped(ev, "skill",
                        auditId, 160);
                ev["outcome"] = severity == "info" ? "other" : "failure";
                // mon0637d26 (dual): the journal particle
                // for every audit finding is critical
                // (proactive_audit, mon0837) while the
                // bug-doc event was not, so trim evicted
                // audit warnings first. Agree: critical.
                ev["critical"] = true;
                // mon1707d26: title/hint 300 caps silent.
                CleanTextStamped(ev, "titleFa",
                    SafeString(finding["titleFa"]), 300);
                CleanTextStamped(ev, "titleEn",
                    SafeString(finding["titleEn"]), 300);
                CleanTextStamped(ev, "fixHintFa",
                    SafeString(finding["fixHintFa"]), 300);
                CleanTextStamped(ev, "fixHintEn",
                    SafeString(finding["fixHintEn"]), 300);
                // Evidence is size-capped: one huge evidence array
                // blew the whole-document byte cap with a single
                // event (the trimmer keeps at least one event).
                JToken redactedEvidence =
                    RedactToken(finding["evidence"] ?? new JObject());
                string evidenceJson = redactedEvidence.ToString(
                    Newtonsoft.Json.Formatting.None);
                if (evidenceJson.Length > 65536)
                    ev["evidence"] = new JObject
                    {
                        ["truncated"] = true,
                        ["evidenceChars"] = evidenceJson.Length,
                        ["preview"] = CleanText(evidenceJson, 2000)
                    };
                else ev["evidence"] = redactedEvidence;
                // Slow-operation findings carried elapsedMs only in
                // evidence; event durationMs stayed 0 (Ali file:
                // pane_open 3989ms invisible to slowest summary).
                var evidenceObj = finding["evidence"] as JObject;
                long auditElapsed = evidenceObj != null
                    ? SafeLong(evidenceObj["elapsedMs"], 0) : 0;
                if (evidenceObj != null &&
                    evidenceObj["elapsedMs"] != null)
                {
                    ev["durationMs"] = CapDurationMs(auditElapsed);
                    // mon1637d26: audit elapsed cap was silent.
                    // mon2137d26: negative elapsed dropped
                    // with no stamp at all.
                    if (auditElapsed < 0 || auditElapsed >
                        30L * 24 * 60 * 60 * 1000)
                        ev["durationMsCapped"] = true;
                }
                // mon0007: host/Office/category are identity:
                // the same finding from Word merged into the
                // Excel event and byHost/byCategory froze.
                // mon1137: audit dedupe split on check/
                // category case while summary/dual fold them.
                ev["fingerprint"] = FingerprintText(
                    FoldToken(checkId) + "|" +
                    FoldToken(SafeString(ev["host"])) + "|" +
                    (SafeString(ev["officeVersion"]) ?? "")
                        .Trim() + "|" +
                    FoldToken(SafeString(ev["auditCategory"])) +
                    "|" + AuditFingerprintBasis(redactedEvidence));
                lock (Gate) EnqueueBreadcrumbLocked(ev);
                return ev;
            }
            catch { return null; }
        }

        // Evidence identity for dedupe: sorted keys, volatile
        // measurements removed. Hashing the raw evidence JSON made
        // the same finding (slow op with a new elapsedMs, disk with
        // new freeMb, provider with growing count) a brand-new
        // event every run, so repeatCount never grew and the file
        // flooded; key order alone also split identical findings.
        // Stored evidence keeps the full latest values.
        private static string AuditFingerprintBasis(JToken token)
        {
            var sb = new StringBuilder();
            AppendAuditBasis(token, sb);
            return sb.ToString();
        }

        /// <summary>Stable identity hash of audit evidence for
        /// dual-monitor comparison: volatile measurements excluded
        /// (same basis as dedupe), raw evidence never exposed.</summary>
        internal static string AuditFindingIdentity(JToken evidence)
        {
            return FingerprintText(AuditFingerprintBasis(
                evidence ?? new JObject()));
        }

        private static bool IsVolatileEvidenceKey(string name)
        {
            string raw = name ?? "";
            string n = raw.ToLowerInvariant();
            string compact = LogRedactor.RemoveChars(n, '_', '-', ' ', '.');
            if (compact == "count" || compact == "errors" ||
                // mon1237: p95 totalSamples/samplesDropped and
                // provider httpStatus/lastStatus are volatile
                // measurements; in the identity basis every
                // new sample / status change split the finding
                // into appeared+disappeared and reset dedupe.
                compact == "totalsamples" ||
                compact == "samplesdropped" ||
                compact == "httpstatus" ||
                compact == "laststatus" ||
                compact == "errorrate" ||
                compact == "warnings" || compact == "runid" ||
                compact == "sessionid" || compact == "traceid" ||
                compact == "seq" || compact == "pid" ||
                compact == "processid" || compact == "ts" ||
                n.Contains("timestamp") ||
                n.Contains("startedutc") || n.Contains("lastseen"))
                return true;
            // mon0337: exact-name list split the same finding on
            // errorCount/freeBytes/elapsedSeconds growth; volatile
            // measurements are suffix/prefix shaped, not exact.
            // mon0707: bare suffix/prefix matching also dropped
            // identity keys (account ends "count", items/problems
            // end "ms", freedom starts "free", tsunami starts
            // "ts"), merging distinct findings. Require a word
            // boundary: camelCase hump or _/- separator.
            foreach (string suffix in new[]
            {
                "count", "counts", "total", "bytes", "percent",
                "seconds", "ms", "mb", "kb", "gb"
            })
            {
                if (raw.Length <= suffix.Length ||
                    !n.EndsWith(suffix, StringComparison.Ordinal))
                    continue;
                int at = raw.Length - suffix.Length;
                bool camel = char.IsUpper(raw[at]) &&
                    (char.IsLower(raw[at - 1]) ||
                     char.IsDigit(raw[at - 1]));
                bool separated = raw[at - 1] == '_' ||
                    raw[at - 1] == '-' || raw[at - 1] == ' ' ||
                    raw[at - 1] == '.';
                if (camel || separated) return true;
            }
            foreach (string prefix in new[]
            {
                "elapsed", "duration", "free", "used", "size",
                "memory", "cpu", "workingset", "ts"
            })
            {
                if (raw.Length <= prefix.Length ||
                    !n.StartsWith(prefix, StringComparison.Ordinal))
                    continue;
                char next = raw[prefix.Length];
                if (char.IsUpper(next) || next == '_' ||
                    next == '-' || next == ' ' || next == '.' ||
                    char.IsDigit(next))
                    return true;
            }
            return false;
        }

        private static void AppendAuditBasis(JToken token,
            StringBuilder sb)
        {
            var obj = token as JObject;
            if (obj != null)
            {
                var names = new List<string>();
                foreach (JProperty prop in obj.Properties())
                    if (!IsVolatileEvidenceKey(prop.Name))
                        names.Add(prop.Name);
                // mon1137: evidence key case split one
                // finding's identity (Provider= vs provider=).
                names.Sort(delegate(string a, string b)
                {
                    int byFolded = string.CompareOrdinal(
                        a.ToLowerInvariant(),
                        b.ToLowerInvariant());
                    return byFolded != 0 ? byFolded
                        : string.CompareOrdinal(a, b);
                });
                sb.Append('{');
                // mon2137d: duplicate folded keys
                // (Provider + provider, same value) split
                // identity from the single-key form.
                // Identical folded entries count once;
                // conflicting values both stay (ambiguous
                // evidence is a different finding).
                var seenEntries =
                    new System.Collections.Generic.HashSet<string>(
                        StringComparer.Ordinal);
                foreach (string name in names)
                {
                    var entry = new StringBuilder();
                    // mon0107d26: provider_name /
                    // providerName / provider-name are one
                    // evidence key; separator/case spelling
                    // split identity like key case did.
                    entry.Append(LogRedactor.RemoveChars(
                            NormalizeFormC(name)
                                .ToLowerInvariant(),
                            '_', '-', ' ', '.'))
                        .Append('=');
                    AppendAuditBasis(obj[name], entry);
                    entry.Append(';');
                    if (seenEntries.Add(entry.ToString()))
                        sb.Append(entry.ToString());
                }
                sb.Append('}');
                return;
            }
            var arr = token as JArray;
            if (arr != null)
            {
                sb.Append('[');
                foreach (JToken item in arr)
                {
                    AppendAuditBasis(item, sb);
                    sb.Append(';');
                }
                sb.Append(']');
                return;
            }
            // mon1137: evidence string values are machine
            // tokens (provider/operation/colour); case and
            // padding split identity while every facet folds.
            // mon2137d: numeric spelling (1 vs 1.0 vs 1e2)
            // and a Date token vs its UTC string split
            // identity the same way (whole-count class,
            // mon1707). Canonicalize whole numbers to the
            // integer spelling and dates to the folded
            // UTC string the string branch produces.
            string scalar;
            if (token == null) scalar = "null";
            else if (token.Type == JTokenType.String)
            {
                // mon0107d26: string spellings of the
                // same scalar split identity from the
                // typed form ("1.0" vs 1, " True " vs
                // true, an offset timestamp vs its UTC
                // form). Canonicalize those spellings;
                // ordinary tokens keep the folded-string
                // basis. A leading-zero digit string is
                // a code, not a number, and stays a
                // string.
                string text = NormalizeFormC(
                    ((string)token).Trim());
                string lower = text.ToLowerInvariant();
                double parsedNumber;
                long parsedLong;
                DateTimeOffset parsedDate;
                // mon0137d26: yes/no boolean spellings
                // and .5 / 5. number spellings split
                // identity from the typed form, like
                // " True " / "1.0" did (mon0107d26).
                // mon0307d26: YAML on/off spellings too.
                // mon0407d26: YAML 1.1 y/n, Postgres t/f,
                // and null spellings ("null" / "~") split
                // identity from the typed forms the same
                // way.
                if (lower == "null" || text == "~")
                    scalar = "null";
                else if (lower == "true" || lower == "false" ||
                    lower == "yes" || lower == "no" ||
                    lower == "on" || lower == "off" ||
                    lower == "y" || lower == "n" ||
                    lower == "t" || lower == "f")
                    scalar = lower == "true" ||
                             lower == "yes" ||
                             lower == "on" ||
                             lower == "y" ||
                             lower == "t"
                        ? "true" : "false";
                // mon0637d26 (dual): >2^53 evidence ids
                // rounded through double, merging
                // distinct findings in dedupe and dual
                // compare. Integer spellings stay exact.
                else if (TryEvidenceRadixNumber(text,
                        out parsedLong))
                    scalar = parsedLong.ToString(
                        CultureInfo.InvariantCulture);
                else if (IsEvidenceNumberSpelling(text) &&
                    TryExactEvidenceInteger(text,
                        out parsedLong))
                    scalar = parsedLong.ToString(
                        CultureInfo.InvariantCulture);
                // mon0707d26 (dual): an integer id past
                // long/decimal range rounded through
                // double, splitting identity from the
                // exact JSON-number spelling (and
                // merging neighbours). A plain integer
                // spelling is already canonical: keep
                // its exact digits.
                else if (IsEvidenceNumberSpelling(text) &&
                    IsPlainIntegerSpelling(text))
                    scalar = CanonicalIntegerSpelling(
                        text);
                else if (IsEvidenceNumberSpelling(text) &&
                    double.TryParse(
                        LogRedactor.RemoveChars(text, '_'),
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture,
                        out parsedNumber) &&
                    !double.IsNaN(parsedNumber) &&
                    !double.IsInfinity(parsedNumber))
                    scalar = CanonicalEvidenceNumber(
                        parsedNumber);
                else if (text.Length > 10 &&
                    char.IsDigit(text[0]) &&
                    (text[10] == 'T' || text[10] == 't' ||
                     text[10] == ' ') &&
                    (lower.EndsWith("z",
                         StringComparison.Ordinal) ||
                     HasUtcOffsetSuffix(text)) &&
                    DateTimeOffset.TryParse(text,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out parsedDate))
                    scalar = JToken.FromObject(FormatUtc(
                            parsedDate.UtcDateTime)
                        .ToLowerInvariant())
                        .ToString(Formatting.None);
                else
                    scalar = JToken.FromObject(lower)
                        .ToString(Formatting.None);
            }
            else if (token.Type == JTokenType.Date)
                scalar = JToken.FromObject(FormatUtc(
                    ((DateTime)token).ToUniversalTime())
                    .ToLowerInvariant())
                    .ToString(Formatting.None);
            else if (token.Type == JTokenType.Integer)
            {
                // Exact long, never through double
                // (mon0637d26 >2^53 identity merge).
                try
                {
                    scalar = ((long)token).ToString(
                        CultureInfo.InvariantCulture);
                }
                catch
                {
                    scalar = token.ToString(
                        Formatting.None);
                }
            }
            else if (token.Type == JTokenType.Float)
            {
                double number;
                try { number = (double)token; }
                catch { number = double.NaN; }
                scalar = !double.IsNaN(number) &&
                    !double.IsInfinity(number)
                    ? CanonicalEvidenceNumber(number)
                    : token.ToString(Formatting.None);
            }
            else scalar = token.ToString(Formatting.None);
            sb.Append(scalar.Length).Append(':').Append(scalar);
        }

        private static string CanonicalEvidenceNumber(
            double number)
        {
            return number == Math.Truncate(number) &&
                number >= -9223372036854775808.0 &&
                number < 9223372036854775808.0
                ? ((long)number).ToString(
                    CultureInfo.InvariantCulture)
                : number.ToString("R",
                    CultureInfo.InvariantCulture);
        }

        // mon0407d26: 0x / 0o integer spellings
        // (YAML/C) split identity from the typed
        // number like "1.0" did.
        // Exact integer value of a number spelling
        // ("9007199254740993", "1_000", "5.0", "1e2")
        // when it is whole and fits a long; decimal
        // keeps >2^53 integers exact where double
        // rounded them together (mon0637d26).
        private static bool TryExactEvidenceInteger(
            string text, out long value)
        {
            value = 0;
            decimal parsed;
            if (!decimal.TryParse(
                    LogRedactor.RemoveChars(text, '_'),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out parsed))
                return false;
            if (parsed != decimal.Truncate(parsed) ||
                parsed < long.MinValue ||
                parsed > long.MaxValue)
                return false;
            value = (long)parsed;
            return true;
        }

        private static bool IsPlainIntegerSpelling(
            string text)
        {
            int i = text.Length > 0 &&
                    (text[0] == '-' || text[0] == '+')
                ? 1 : 0;
            if (i >= text.Length) return false;
            for (; i < text.Length; i++)
                if (!char.IsDigit(text[i]) &&
                    text[i] != '_')
                    return false;
            return true;
        }

        private static string CanonicalIntegerSpelling(
            string text)
        {
            string digits = LogRedactor.RemoveChars(
                text, '_');
            bool negative = digits.StartsWith("-",
                StringComparison.Ordinal);
            digits = digits.TrimStart('+', '-')
                .TrimStart('0');
            if (digits.Length == 0) return "0";
            return negative ? "-" + digits : digits;
        }

        private static bool TryEvidenceRadixNumber(
            string text, out long number)
        {
            number = 0;
            if (text.Length < 3 || text[0] != '0')
                return false;
            int radix = text[1] == 'x' || text[1] == 'X'
                ? 16
                : text[1] == 'o' || text[1] == 'O' ? 8 : 0;
            if (radix == 0) return false;
            string digits =
                LogRedactor.RemoveChars(
                    text.Substring(2), '_');
            if (digits.Length == 0) return false;
            foreach (char c in digits)
                if (!char.IsDigit(c) &&
                    !(radix == 16 &&
                      ((c >= 'a' && c <= 'f') ||
                       (c >= 'A' && c <= 'F'))) ||
                    (radix == 8 && c > '7'))
                    return false;
            try
            {
                number = Convert.ToInt64(digits, radix);
                return true;
            }
            catch { return false; }
        }

        private static bool IsEvidenceNumberSpelling(
            string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            int i = text[0] == '-' || text[0] == '+'
                ? 1 : 0;
            int intStart = i;
            // mon0407d26: grouped digits ("1_000",
            // YAML/Python spelling) split identity
            // from the typed number. A single
            // underscore between digits only.
            while (i < text.Length &&
                   (char.IsDigit(text[i]) ||
                    (text[i] == '_' && i > intStart &&
                     i + 1 < text.Length &&
                     char.IsDigit(text[i + 1]) &&
                     char.IsDigit(text[i - 1])))) i++;
            bool hasInt = i > intStart;
            // Leading zero: a code ("0123"), not a count.
            if (i - intStart > 1 && text[intStart] == '0')
                return false;
            if (i < text.Length && text[i] == '.')
            {
                i++;
                int fracStart = i;
                while (i < text.Length &&
                       char.IsDigit(text[i])) i++;
                // ".5" and "5." are number spellings;
                // a bare "." is not.
                if (!hasInt && i == fracStart)
                    return false;
            }
            else if (!hasInt) return false;
            if (i < text.Length &&
                (text[i] == 'e' || text[i] == 'E'))
            {
                i++;
                if (i < text.Length &&
                    (text[i] == '-' || text[i] == '+')) i++;
                int expStart = i;
                while (i < text.Length &&
                       char.IsDigit(text[i])) i++;
                if (i == expStart) return false;
            }
            return i == text.Length;
        }

        private static bool HasUtcOffsetSuffix(string text)
        {
            // +hh:mm / -hh:mm / +hhmm at the end.
            int n = text.Length;
            if (n >= 6 &&
                (text[n - 6] == '+' || text[n - 6] == '-') &&
                char.IsDigit(text[n - 5]) &&
                char.IsDigit(text[n - 4]) &&
                text[n - 3] == ':' &&
                char.IsDigit(text[n - 2]) &&
                char.IsDigit(text[n - 1]))
                return true;
            if (n >= 5 &&
                (text[n - 5] == '+' || text[n - 5] == '-') &&
                char.IsDigit(text[n - 4]) &&
                char.IsDigit(text[n - 3]) &&
                char.IsDigit(text[n - 2]) &&
                char.IsDigit(text[n - 1]))
                return true;
            // Hour-only offset (+04), mon0137d26.
            return n >= 4 &&
                (text[n - 3] == '+' || text[n - 3] == '-') &&
                char.IsDigit(text[n - 2]) &&
                char.IsDigit(text[n - 1]) &&
                char.IsDigit(text[n - 4]);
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
            return RecordStructuredCore(severity, category,
                operation, status, summary, detail,
                durationMs, exception, host, officeVersion,
                traceId, persist, null, null, null, null, 0,
                null);
        }

        // mon2137d26: journal-mirrored particles carry the
        // journal's own seq/tsUtc, stored detail, detail
        // truncation truth and outcome. Re-deriving them
        // from a synthetic detail string made the mirror
        // disagree with the journal (synthetic
        // detailTruncated, outcome kind remapping).
        internal static bool RecordStructuredMirrored(
            string severity, string category,
            string operation, string status, string summary,
            string parseDetail, long durationMs, string host,
            string officeVersion, string traceId,
            long stampSeq, DateTime stampUtc,
            string storedDetail, bool detailCut,
            int detailChars, string outcome)
        {
            return RecordStructuredCore(severity, category,
                operation, status, summary, parseDetail,
                durationMs, null, host, officeVersion,
                traceId, true, stampSeq, stampUtc,
                storedDetail, detailCut, detailChars,
                outcome);
        }

        private static bool RecordStructuredCore(
            string severity, string category,
            string operation, string status, string summary,
            string detail, long durationMs,
            Exception exception, string host,
            string officeVersion, string traceId,
            bool persist, long? stampSeq, DateTime? stampUtc,
            string storedDetail, bool? detailCutOverride,
            int detailCharsOverride, string outcomeOverride)
        {
            try
            {
                JObject ev = BuildEvent(severity, category, operation, summary,
                    exception, host, officeVersion, traceId,
                    stampSeq, stampUtc);
                if (string.IsNullOrWhiteSpace(status))
                {
                    ev["status"] = "recorded";
                    ev.Remove("statusChars");
                    ev.Remove("statusTruncated");
                }
                else ev["status"] = CleanTokenStamped(ev,
                    "status", status.ToLowerInvariant(),
                    64);
                // summary already stamped by BuildEvent from
                // the identical raw text and cap (MEM).
                bool detailCut = false;
                int detailChars = 0;
                if (storedDetail != null)
                {
                    // Journal cross-reference as a structured
                    // field: appending journalSeq= to the
                    // detail broke journal/mirror detail
                    // equality (mon2137d26 pair invariant).
                    if (stampSeq.HasValue)
                        ev["journalSeq"] = stampSeq.Value;
                    if (!string.IsNullOrEmpty(storedDetail))
                        ev["detail"] = storedDetail;
                    detailCut = detailCutOverride == true;
                    detailChars = detailCharsOverride;
                }
                else if (!string.IsNullOrWhiteSpace(detail))
                    ev["detail"] = CleanText(detail, 900,
                        out detailCut, out detailChars);
                ev["durationMs"] = CapDurationMs(durationMs);
                // mon1537d26: negative/huge duration silently
                // became a measured 0 / 30-day value.
                if (durationMs < 0 ||
                    durationMs > 30L * 24 * 60 * 60 * 1000)
                    ev["durationMsCapped"] = true;
                AddStructuredFields(ev, detail, status, operation,
                    outcomeOverride);
                if (detailCutOverride.HasValue)
                {
                    if (detailCut)
                    {
                        ev["detailTruncated"] = true;
                        ev["detailChars"] = detailChars;
                    }
                    else
                    {
                        ev.Remove("detailTruncated");
                        ev.Remove("detailChars");
                    }
                }
                else StampTruncation(ev, "detail", detailCut,
                    detailChars);
                severity = (string)ev["severity"];
                if (((string)ev["outcome"] == "ambiguous" ||
                     (string)ev["outcome"] == "failure") &&
                    severity == "info")
                { severity = "warning"; ev["severity"] = "warning"; }
                // Fingerprint AFTER status/outcome exist: BuildEvent
                // ran while status was still "recorded" and detail
                // unset, so distinct statuses of one operation
                // deduped into each other as repeats.
                ev["fingerprint"] = Fingerprint(ev, exception);
                // mon2137d26: snapshot BEFORE enqueue, under
                // one lock: the trail is the steps before
                // this failure, never itself or a concurrent
                // later event. Clone so persist mutations
                // cannot rewrite the breadcrumb copy.
                lock (Gate)
                {
                    if (persist && (severity == "error" ||
                        severity == "fatal" ||
                        severity == "warning"))
                    {
                        int crumbsOmitted;
                        ev["breadcrumbs"] =
                            BreadcrumbSnapshot(20,
                                SafeString(ev["traceId"]),
                                SafeString(ev["id"]),
                                out crumbsOmitted);
                        if (crumbsOmitted > 0)
                            ev["breadcrumbsOmitted"] =
                                crumbsOmitted;
                    }
                    EnqueueBreadcrumbLocked(
                        (JObject)ev.DeepClone());
                }
                if (!persist) return true;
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
        // Lane D rich text fields and their caps. chatText /
        // userVisibleText keep the historical 32000 cap;
        // prompt/response carry a whole provider round, formula
        // the Excel limit, expected/actual one action/check.
        internal static int RichTextCap(string textField)
        {
            switch (textField)
            {
                case "promptText": return MaxPromptChars;
                case "responseText": return MaxResponseChars;
                case "formulaText": return MaxFormulaChars;
                case "expectedText":
                case "actualText":
                    return MaxExpectedActualChars;
                default: return 32000;
            }
        }

        internal static bool IsRichTextField(string textField)
        {
            return textField == "chatText" ||
                textField == "userVisibleText" ||
                textField == "promptText" ||
                textField == "responseText" ||
                textField == "formulaText" ||
                textField == "expectedText" ||
                textField == "actualText";
        }

        public static bool RecordRich(string severity, string category,
            string operation, string status, string summary, string detail,
            string host, string officeVersion, string traceId,
            string textField, string text, int originalChars,
            bool truncated, string provider, string model,
            string why, string evidence)
        {
            return RecordRichCore(severity, category,
                operation, status, summary, detail, host,
                officeVersion, traceId, textField, text,
                originalChars, truncated, provider, model,
                why, evidence, null, null, null, null, 0,
                null, null, null, 0);
        }

        internal static bool RecordRichMirrored(
            string severity, string category,
            string operation, string status, string summary,
            string parseDetail, string host,
            string officeVersion, string traceId,
            string textField, string text, int originalChars,
            bool truncated, string provider, string model,
            string why, string evidence, long stampSeq,
            DateTime stampUtc, string storedDetail,
            bool detailCut, int detailChars, string outcome,
            string storedEvidence, bool? evidenceCut,
            int evidenceChars)
        {
            return RecordRichCore(severity, category,
                operation, status, summary, parseDetail, host,
                officeVersion, traceId, textField, text,
                originalChars, truncated, provider, model,
                why, evidence, stampSeq, stampUtc,
                storedDetail, detailCut, detailChars,
                outcome, storedEvidence, evidenceCut,
                evidenceChars);
        }

        internal static bool RecordRichMirrored(
            string severity, string category,
            string operation, string status, string summary,
            string parseDetail, string host,
            string officeVersion, string traceId,
            string textField, string text, int originalChars,
            bool truncated, string provider, string model,
            string why, string evidence, long stampSeq,
            DateTime stampUtc, string storedDetail,
            bool detailCut, int detailChars, string outcome,
            string storedEvidence, bool? evidenceCut,
            int evidenceChars, JObject extraTextFields)
        {
            return RecordRichCore(severity, category,
                operation, status, summary, parseDetail, host,
                officeVersion, traceId, textField, text,
                originalChars, truncated, provider, model,
                why, evidence, stampSeq, stampUtc,
                storedDetail, detailCut, detailChars,
                outcome, storedEvidence, evidenceCut,
                evidenceChars, extraTextFields);
        }

        private static bool RecordRichCore(
            string severity, string category,
            string operation, string status, string summary,
            string detail, string host,
            string officeVersion, string traceId,
            string textField, string text, int originalChars,
            bool truncated, string provider, string model,
            string why, string evidence, long? stampSeq,
            DateTime? stampUtc, string storedDetail,
            bool? detailCutOverride, int detailCharsOverride,
            string outcomeOverride, string storedEvidence,
            bool? evidenceCutOverride,
            int evidenceCharsOverride,
            JObject extraTextFields = null)
        {
            try
            {
                JObject ev = BuildEvent(severity, category, operation,
                    summary, null, host, officeVersion, traceId,
                    stampSeq, stampUtc);
                if (string.IsNullOrWhiteSpace(status))
                {
                    ev["status"] = "recorded";
                    ev.Remove("statusChars");
                    ev.Remove("statusTruncated");
                }
                else ev["status"] = CleanTokenStamped(ev,
                    "status", status.ToLowerInvariant(),
                    64);
                // summary already stamped by BuildEvent from
                // the identical raw text and cap (MEM).
                bool detailCut = false;
                int detailChars = 0;
                if (storedDetail != null)
                {
                    // Journal cross-reference as a structured
                    // field: appending journalSeq= to the
                    // detail broke journal/mirror detail
                    // equality (mon2137d26 pair invariant).
                    if (stampSeq.HasValue)
                        ev["journalSeq"] = stampSeq.Value;
                    if (!string.IsNullOrEmpty(storedDetail))
                        ev["detail"] = storedDetail;
                    detailCut = detailCutOverride == true;
                    detailChars = detailCharsOverride;
                }
                else if (!string.IsNullOrWhiteSpace(detail))
                    ev["detail"] = CleanText(detail, 900,
                        out detailCut, out detailChars);
                // Deterministic-build duration is the
                // request elapsed carried in the detail
                // (integration mon1937), not 0.
                long richElapsed = 0;
                var elapsedMatch = System.Text.RegularExpressions
                    .Regex.Match(detail ?? "",
                        @"elapsedMs=(\d+)");
                if (elapsedMatch.Success)
                    long.TryParse(elapsedMatch.Groups[1].Value,
                        out richElapsed);
                ev["durationMs"] = richElapsed;
                // Caller counts are not trusted blindly: original
                // can never be smaller than the text handed over.
                ev["originalChars"] = Math.Max(
                    Math.Max(0, originalChars),
                    text != null ? text.Length : 0);
                string storedText = RedactRichText(text,
                    ref truncated, RichTextCap(textField));
                if (IsRichTextField(textField))
                {
                    ev[textField] = storedText;
                    ev["recordedChars"] = storedText.Length;
                }
                else
                {
                    // mon1537d26: unknown field dropped the
                    // text while recordedChars claimed it
                    // was stored.
                    ev["recordedChars"] = 0;
                    if (!string.IsNullOrEmpty(text))
                    {
                        truncated = true;
                        ev["textFieldDropped"] =
                            CleanToken(textField, 64);
                    }
                }
                ev["truncated"] = truncated;
                if (!string.IsNullOrEmpty(provider))
                    CleanTokenStamped(ev, "provider",
                        provider, 80);
                if (!string.IsNullOrEmpty(model))
                {
                    // Secret-shaped model value is a leaked
                    // key, not a model id (integration
                    // mon2037).
                    if (LogRedactor.ContainsSecretShape(model))
                        ev["model"] = "redacted";
                    else
                        CleanTextStamped(ev, "model", model, 160);
                }
                else
                {
                    ev.Remove("modelChars");
                    ev.Remove("modelTruncated");
                }
                if (!string.IsNullOrEmpty(why))
                    CleanTokenStamped(ev,
                        "whyNoValidAnswer", why, 80);
                // mon2207d26: mirrored evidence is the
                // journal's stored evidence verbatim with
                // its stamps; re-cleaning here (trim,
                // newline kept, ellipsis cap, unsafe
                // removal) stored a different evidence
                // than the journal for the same particle.
                if (evidenceCutOverride.HasValue)
                {
                    if (storedEvidence != null)
                        ev["evidence"] = storedEvidence;
                    if (evidenceCutOverride.Value)
                    {
                        ev["evidenceTruncated"] = true;
                        ev["evidenceChars"] =
                            evidenceCharsOverride;
                    }
                    else
                    {
                        ev.Remove("evidenceChars");
                        ev.Remove("evidenceTruncated");
                    }
                }
                else if (!string.IsNullOrEmpty(evidence))
                    CleanTextStamped(ev, "evidence",
                        evidence, 900);
                else
                {
                    ev.Remove("evidenceChars");
                    ev.Remove("evidenceTruncated");
                }
                // Lane D extra rich fields (expectedText /
                // actualText / formulaText beside the main text):
                // re-redacted here at their own cap, never trusted
                // from the caller, with honest truncation stamps.
                if (extraTextFields != null)
                    foreach (JProperty prop in
                        extraTextFields.Properties())
                    {
                        if (!IsRichTextField(prop.Name) ||
                            prop.Name == textField)
                            continue;
                        string rawExtra =
                            prop.Value != null &&
                            prop.Value.Type == JTokenType.String
                                ? (string)prop.Value : null;
                        if (rawExtra == null) continue;
                        bool extraCut = false;
                        string storedExtra = RedactRichText(
                            rawExtra, ref extraCut,
                            RichTextCap(prop.Name));
                        ev[prop.Name] = storedExtra;
                        ev[prop.Name + "Chars"] =
                            rawExtra.Length;
                        if (extraCut)
                            ev[prop.Name + "Truncated"] = true;
                        else
                            ev.Remove(prop.Name + "Truncated");
                    }
                AddStructuredFields(ev, detail, status, operation,
                    outcomeOverride);
                if (detailCutOverride.HasValue)
                {
                    if (detailCut)
                    {
                        ev["detailTruncated"] = true;
                        ev["detailChars"] = detailChars;
                    }
                    else
                    {
                        ev.Remove("detailTruncated");
                        ev.Remove("detailChars");
                    }
                }
                else StampTruncation(ev, "detail", detailCut,
                    detailChars);
                severity = (string)ev["severity"];
                if (((string)ev["outcome"] == "ambiguous" ||
                     (string)ev["outcome"] == "failure") &&
                    severity == "info")
                { severity = "warning"; ev["severity"] = "warning"; }
                ev["fingerprint"] = Fingerprint(ev, null);
                lock (Gate)
                {
                    if (severity == "error" ||
                        severity == "warning" ||
                        severity == "fatal")
                    {
                        int crumbsOmitted;
                        ev["breadcrumbs"] =
                            BreadcrumbSnapshot(20,
                                SafeString(ev["traceId"]),
                                SafeString(ev["id"]),
                                out crumbsOmitted);
                        if (crumbsOmitted > 0)
                            ev["breadcrumbsOmitted"] =
                                crumbsOmitted;
                    }
                    EnqueueBreadcrumbLocked(
                        (JObject)ev.DeepClone());
                }
                return Persist(ev, null);
            }
            catch { return false; }
        }

        /// <summary>Structured tool/capability/skill/mode/outcome fields
        /// from the detail tokens callers already emit, so the summary
        /// counts byTool/byCapability/bySkill/byMode and ambiguous
        /// outcomes are never folded into success. Tokens only (ids and
        /// enums); values pass CleanToken, never free text.</summary>
        private static void AddStructuredFields(JObject ev, string detail,
            string originalStatus, string originalOperation,
            string outcomeOverride = null)
        {
            var tokens = RuntimeDiagnosticJournal.ParseDetailTokens(detail);
            string tool;
            tokens.TryGetValue("tool", out tool);
            if (!string.IsNullOrEmpty(tool))
                CleanTokenStamped(ev, "tool", tool, 100);
            string capability;
            tokens.TryGetValue("capability", out capability);
            if (!string.IsNullOrEmpty(capability))
                CleanTokenStamped(ev, "capability",
                    capability, 100);
            string skill;
            tokens.TryGetValue("skill", out skill);
            if (!string.IsNullOrEmpty(skill))
                CleanTokenStamped(ev, "skill", skill, 160);
            string mode;
            tokens.TryGetValue("mode", out mode);
            if (!string.IsNullOrEmpty(mode))
                ev["mode"] = CleanTokenStamped(ev, "mode",
                    mode.ToLowerInvariant(), 32);
            foreach (string field in
                RuntimeDiagnosticJournal.StructuredFields)
            {
                string value;
                tokens.TryGetValue(field, out value);
                if (string.IsNullOrEmpty(value))
                    continue;
                // mon1807d26: journal-measured identity
                // particles merge over the pre-cut stamp
                // (larger original wins, truncated sticky).
                if (ev[field] != null &&
                    !RuntimeDiagnosticJournal
                        .MergeIdentityParticle(ev, field,
                            value))
                    continue;
                // mon1337: ErrorCode.None is success evidence,
                // never a structured errorCode particle.
                if (field == "errorCode" && string.Equals(
                        value, "None",
                        StringComparison.OrdinalIgnoreCase))
                    continue;
                bool boolValue;
                long longValue;
                // mon2137d26: overflow ms token stored as
                // string, no capped stamp (see journal).
                if ((field == "phaseElapsedMs" ||
                     field == "previousElapsedMs" ||
                     field == "waitMs" ||
                     field == "elapsedMs") &&
                    IsMsOverflowToken(value))
                {
                    if (field == "phaseElapsedMs")
                    {
                        ev["phaseElapsedMsCapped"] = true;
                        ev["waitMsCapped"] = true;
                    }
                    else if (field == "previousElapsedMs")
                        ev["previousElapsedMsCapped"] = true;
                    else if (field == "waitMs")
                        ev["waitMsCapped"] = true;
                    else ev["durationMsCapped"] = true;
                    continue;
                }
                // mon0837d27: integral-float/bool
                // tokens (checkCount=3.0, explicit=1.0,
                // verified=0) promoted as strings, not
                // typed particles. One integral/bool
                // rule; fractional/garbage stays a
                // string so integrity counters see it.
                if ((field == "verified" || field == "explicit" ||
                     field == "continued" || field == "truncated" ||
                     field == "findingsPersisted" ||
                     field == "findingsQueued" ||
                     field == "snapshotPersisted" ||
                     field == "snapshotQueued" ||
                     field == "detailTruncated" ||
                     field.EndsWith("Truncated",
                         StringComparison.Ordinal) ||
                     field.EndsWith("Capped",
                         StringComparison.Ordinal)) &&
                    (bool.TryParse(value, out boolValue) ||
                     TryBoolParticle(new JValue(value),
                         out boolValue)))
                    ev[field] = boolValue;
                else if (RuntimeDiagnosticJournal.IsNumericField(field) &&
                    (long.TryParse(value, out longValue) ||
                     TryIntegralField(field,
                         new JValue(value),
                         out longValue)))
                    ev[field] = longValue;
                else
                    CleanTokenStamped(ev, field, value,
                        field == "model" ? 160 : 100);
            }
            // mon1007d27: generic suffix detail tokens
            // (latencyMs=, omittedFindings=,
            // droppedEvents=, auditPersisted=, ...) were
            // promoted by neither monitor. Typed when
            // usable; fractional/garbage stays a string
            // so the integrity counters see it. Bounded:
            // the detail text itself stays recorded.
            int genericPromoted = 0;
            foreach (var tokenPair in tokens)
            {
                if (genericPromoted >= 64) break;
                string field = tokenPair.Key;
                string kind = GenericParticleKind(field);
                if (kind == null ||
                    ev[field] != null ||
                    Array.IndexOf(
                        RuntimeDiagnosticJournal
                            .StructuredFields,
                        field) >= 0)
                    continue;
                string value = tokenPair.Value;
                if (string.IsNullOrEmpty(value))
                    continue;
                genericPromoted++;
                bool genericBool;
                long genericLong;
                if (kind == "bool" &&
                    TryBoolParticle(new JValue(value),
                        out genericBool))
                    ev[field] = genericBool;
                else if (kind == "ms" &&
                    IsMsOverflowToken(value))
                {
                    ev[field] = value.Trim()
                        .StartsWith("-")
                        ? 0 : MaxDurationMs;
                    ev[field + "Capped"] = true;
                }
                else if (kind != "bool" &&
                    TryIntegralField(field,
                        new JValue(value),
                        out genericLong))
                    ev[field] = kind == "ms"
                        ? CapDurationMs(genericLong)
                        : genericLong;
                else
                    CleanTokenStamped(ev, field, value,
                        100);
                if (kind == "ms" &&
                    ev[field] != null &&
                    ev[field].Type ==
                        JTokenType.Integer &&
                    SafeLong(ev[field], 0) >=
                        MaxDurationMs &&
                    TryIntegralField(field,
                        new JValue(value),
                        out genericLong) &&
                    genericLong > MaxDurationMs)
                    ev[field + "Capped"] = true;
            }
            // mon2107d26: duplicate evidence worst-wins
            // reconciliation existed only on the journal
            // side; mirror kept first verified/failed.
            foreach (string v in RuntimeDiagnosticJournal
                         .ExtractDetailTokens(detail,
                             "verified"))
                if (RuntimeDiagnosticJournal
                        .VerifiedTokenUnverified(v))
                    ev["verified"] = false;
            // mon0907d27: duplicate fractional/
            // overflow failedWrites wins structured
            // (see journal).
            long worstFailed = long.MinValue;
            string worstToken = null;
            foreach (string v in RuntimeDiagnosticJournal
                         .ExtractDetailTokens(detail,
                             "failedWrites"))
            {
                long n;
                if (TryIntegralField("failedWrites",
                        new JValue(v.TrimEnd('.')), out n))
                {
                    if (n > worstFailed) worstFailed = n;
                }
                else if (RuntimeDiagnosticJournal
                             .FailedWritesTokenAmbiguous(v) &&
                         worstToken == null)
                    worstToken = v.TrimEnd('.');
            }
            if (worstFailed > 0)
                ev["failedWrites"] = worstFailed;
            else if (worstToken != null)
                ev["failedWrites"] = worstToken;
            else if (worstFailed != long.MinValue)
                ev["failedWrites"] = worstFailed;
            // mon2107d26: exception type=/hresult=0x..
            // detail tokens never promoted on the
            // mirror (summary lastFailure read absent).
            string typeToken;
            if (ev["exceptionType"] == null &&
                tokens.TryGetValue("type", out typeToken) &&
                !string.IsNullOrEmpty(typeToken))
                CleanTokenStamped(ev, "exceptionType",
                    typeToken, 100);
            {
                string hrToken;
                if (!tokens.TryGetValue("hresult",
                        out hrToken))
                    tokens.TryGetValue("hresultHex",
                        out hrToken);
                long hrValue;
                bool hrParsed = false;
                if (!string.IsNullOrEmpty(hrToken))
                    hrParsed = hrToken.StartsWith("0x",
                            StringComparison
                                .OrdinalIgnoreCase)
                        ? long.TryParse(
                            hrToken.Substring(2),
                            NumberStyles.HexNumber,
                            CultureInfo.InvariantCulture,
                            out hrValue)
                        : long.TryParse(hrToken,
                            out hrValue);
                else hrValue = 0;
                if (hrParsed)
                    ev["hresult"] =
                        hrValue >= int.MinValue &&
                        hrValue <= int.MaxValue
                        ? (int)hrValue
                        : unchecked((int)hrValue);
            }
            // Wait attribution captured from the ORIGINAL detail:
            // the stored detail is CleanText-truncated to 900 chars,
            // so parsing waitingFor back out of it lost the phase
            // (or read a truncated token) whenever the token sat
            // past/straddling the cut. waitMs is present only when
            // the caller actually reported phaseElapsedMs, so a
            // missing duration stays distinguishable from a
            // measured zero in the summary.
            // HTTP status particle (integration mon1907):
            // http=504 in detail was summary-invisible.
            string httpToken;
            long httpValue;
            if (tokens.TryGetValue("http", out httpToken) &&
                long.TryParse(httpToken, out httpValue) &&
                httpValue >= 100 && httpValue <= 599)
                ev["http"] = httpValue;
            string waitingForToken;
            tokens.TryGetValue("waitingFor", out waitingForToken);
            if (!string.IsNullOrEmpty(waitingForToken))
                ev["waitingFor"] = CleanTokenStamped(ev,
                    "waitingFor",
                    waitingForToken.ToLowerInvariant(), 64);
            // mon2107d26: waitMs derivation sat inside
            // the waitingFor block; phaseElapsedMs
            // without waitingFor derived waitMs only
            // on the journal side.
            {
                string phaseElapsedToken;
                long phaseElapsedMs;
                if (tokens.TryGetValue("phaseElapsedMs",
                        out phaseElapsedToken) &&
                    IsMsOverflowToken(phaseElapsedToken))
                {
                    ev["phaseElapsedMsCapped"] = true;
                    ev["waitMsCapped"] = true;
                    ev.Remove("phaseElapsedMs");
                    ev.Remove("waitMs");
                }
                else if (tokens.TryGetValue("phaseElapsedMs",
                        out phaseElapsedToken) &&
                    long.TryParse(phaseElapsedToken,
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out phaseElapsedMs))
                {
                    // mon1637d26: huge wait silently became a
                    // measured 30-day waitMs; negative dropped
                    // indistinguishably from unreported.
                    if (phaseElapsedMs < 0 ||
                        phaseElapsedMs >
                            30L * 24 * 60 * 60 * 1000)
                    {
                        ev["waitMsCapped"] = true;
                        ev["phaseElapsedMsCapped"] = true;
                    }
                    if (phaseElapsedMs >= 0)
                        ev["waitMs"] =
                            CapDurationMs(phaseElapsedMs);
                }
            }
            // mon1637d26: completed-wait cap was silent too.
            string previousElapsedToken;
            long previousElapsedMs;
            if (tokens.TryGetValue("previousElapsedMs",
                    out previousElapsedToken) &&
                IsMsOverflowToken(previousElapsedToken))
            {
                ev["previousElapsedMsCapped"] = true;
                ev.Remove("previousElapsedMs");
            }
            else if (tokens.TryGetValue("previousElapsedMs",
                    out previousElapsedToken) &&
                long.TryParse(previousElapsedToken,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out previousElapsedMs) &&
                (previousElapsedMs < 0 ||
                 previousElapsedMs >
                     30L * 24 * 60 * 60 * 1000))
                ev["previousElapsedMsCapped"] = true;
            // mon1337: why= alias + errorCode critical, same
            // as the journal side (dual monitors must agree).
            string whyToken;
            if (ev["whyNoValidAnswer"] == null &&
                tokens.TryGetValue("why", out whyToken) &&
                !string.IsNullOrEmpty(whyToken))
                CleanTokenStamped(ev, "whyNoValidAnswer",
                    whyToken, 80);
            // mon1407: classify on the ORIGINAL status/operation:
            // the stored tokens are truncated to 64/80 chars, so a
            // failure word past (or straddling) the cut read as
            // outcome=other, non-critical, invisible to summary.
            string operation = (string.IsNullOrWhiteSpace(
                    originalOperation)
                ? (string)ev["operation"] ?? "" : originalOperation)
                .ToLowerInvariant();
            string status = (string.IsNullOrWhiteSpace(originalStatus)
                ? (string)ev["status"] ?? "" : originalStatus)
                .ToLowerInvariant();
            string severity0 = (string)ev["severity"] ?? "";
            // mon2207d26: first-token-only codeCritical
            // missed a real errorCode/hresult after a
            // None/S_OK first token (OutcomeOf scans
            // every occurrence; critical must too).
            bool codeCritical = false;
            foreach (string codeToken in
                RuntimeDiagnosticJournal
                    .ExtractDetailTokens(detail,
                        "errorCode"))
                if (!string.IsNullOrEmpty(codeToken) &&
                    !string.Equals(codeToken, "None",
                        StringComparison
                            .OrdinalIgnoreCase))
                    codeCritical = true;
            foreach (string hrKey in new[]
                { "hresult", "hresultHex" })
                foreach (string hrTok in
                    RuntimeDiagnosticJournal
                        .ExtractDetailTokens(detail, hrKey))
                {
                    long hrVal = 0;
                    bool hrOk = !string.IsNullOrEmpty(
                            hrTok) &&
                        (hrTok.StartsWith("0x",
                            StringComparison
                                .OrdinalIgnoreCase)
                            ? long.TryParse(
                                hrTok.Substring(2),
                                NumberStyles.HexNumber,
                                CultureInfo
                                    .InvariantCulture,
                                out hrVal)
                            : long.TryParse(hrTok,
                                out hrVal));
                    if (hrOk && hrVal != 0)
                        codeCritical = true;
                }
            ev["critical"] = codeCritical ||
                RuntimeDiagnosticJournal
                .IsCriticalEvent(operation, status, severity0);
            // mon2137d26: journal outcome is authoritative
            // for mirrored particles; recomputing here
            // remapped kinds (other+warning -> failure)
            // the journal recorded as other.
            string outcome = outcomeOverride ??
                RuntimeDiagnosticJournal.OutcomeOf(
                    status, detail);
            string severity = (string)ev["severity"];
            if (outcomeOverride == null &&
                outcome == "other" && operation != "imperfection" &&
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
                    null, env.CurrentHost, env.OfficeVersionRaw,
                    CurrentTraceId);
                ev["environment"] = snapshot.DeepClone();
                lock (Gate) EnqueueBreadcrumbLocked(ev);
                return Persist(ev, snapshot);
            }
            catch { return false; }
        }

        internal static JObject EnvironmentSnapshot(EnvironmentInfo env)
        {
            // mon1737d26: colliding cleaned keys
            // overwrote each other (a host's load
            // behavior silently dropped) and hint/env
            // cuts were silent. Keep every entry
            // (suffix like RedactToken) and name every
            // cut field in truncatedFields.
            var truncatedFields = new JArray();
            var load = new JObject();
            if (env != null)
                foreach (KeyValuePair<string, int> pair in env.AddinLoadBehavior)
                {
                    if (CleanTokenCore(pair.Key).Length > 32 &&
                        !truncatedFields.Any(
                            t => (string)t ==
                                "addinLoadBehavior"))
                        truncatedFields.Add(
                            "addinLoadBehavior");
                    string loadKey =
                        CleanToken(pair.Key, 32);
                    if (load[loadKey] != null)
                    {
                        int suffix = 2;
                        while (load[loadKey + "#" + suffix]
                               != null)
                            suffix++;
                        loadKey = loadKey + "#" + suffix;
                    }
                    load[loadKey] = pair.Value;
                }
            var hintsFa = new JArray();
            var hintsEn = new JArray();
            if (env != null)
            {
                foreach (string hint in env.SelfCheckHints(true))
                {
                    bool cut; int chars;
                    hintsFa.Add(CleanText(hint, 500,
                        out cut, out chars));
                    if (cut && !truncatedFields.Any(
                            t => (string)t == "hintsFa"))
                        truncatedFields.Add("hintsFa");
                }
                foreach (string hint in env.SelfCheckHints(false))
                {
                    bool cut; int chars;
                    hintsEn.Add(CleanText(hint, 500,
                        out cut, out chars));
                    if (cut && !truncatedFields.Any(
                            t => (string)t == "hintsEn"))
                        truncatedFields.Add("hintsEn");
                }
            }
            Func<string, string, int, string> envText =
                (field, raw, max) =>
                {
                    bool cut; int chars;
                    string stored = CleanText(raw, max,
                        out cut, out chars);
                    if (cut) truncatedFields.Add(field);
                    return stored;
                };
            var snapshot = new JObject
            {
                ["host"] = env == null ? ""
                    : CanonicalHost(CleanToken(env.CurrentHost, 32)),
                ["office"] = env == null ? "" : envText("office", env.OfficeName, 80),
                ["officeVersion"] = env == null ? "" : envText("officeVersion", env.OfficeVersionRaw, 40),
                ["officeMajor"] = env == null ? 0 : env.OfficeMajor,
                ["bitness"] = env == null ? "" : envText("bitness", env.Bitness, 16),
                ["windows"] = env == null ? "" : envText("windows", env.WindowsName, 40),
                ["windowsDisplay"] = env == null ? "" : envText("windowsDisplay", env.WindowsDisplay, 20),
                ["officeProduct"] = env == null ? "" : envText("officeProduct", env.OfficeProduct, 80),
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
            if (env != null &&
                CleanTokenCore(env.CurrentHost).Length > 32)
                truncatedFields.Add("host");
            if (truncatedFields.Count > 0)
                snapshot["truncatedFields"] =
                    truncatedFields;
            return snapshot;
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
                bool auditOk = BugMonitorAudit
                    .RunProactiveAudit(env);
                if (checks != null) checks["auditOk"] = auditOk;
                // Dual-monitor reconciliation/repair: neither
                // store silently loses history the other holds.
                bool shadowOk =
                    ShadowMonitor.ReconcileAndRepair();
                if (checks != null) checks["shadowOk"] = shadowOk;
                return checks != null && (bool)checks["ok"] &&
                    auditOk && shadowOk;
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
                env == null ? Logger.OfficeVersion : env.OfficeVersionRaw,
                CurrentTraceId, true);
            // The self-check event is info-severity when healthy, hence
            // coalesced: flush so the validity read below (and the file
            // the user may send right after startup) includes it.
            bool flushed = FlushPending();
            checks["bugFileWritable"] = recorded && flushed;
            JObject storedDoc = ReadDocument(false);
            checks["bugFileValidJson"] = storedDoc != null;
            // mon0407: a broken tamper-evidence chain is a
            // monitor finding, not a passing self-check.
            string chainStatus = storedDoc == null ? "unknown"
                : SafeString(VerifyChain(
                    storedDoc["events"] as JArray,
                    storedDoc)["status"]);
            checks["chainStatus"] = chainStatus;
            // Sink-loss counters visible in self-check
            // (integration lane), not only in the export.
            checks["logWriterAppendFailures"] =
                LogFileWriter.AppendFailureCount;
            checks["logWriterSecretBlockedLines"] =
                LogFileWriter.SecretBlockedLineCount;
            checks["logRotationTruncations"] =
                LogFileWriter.RotationTruncationCount;
            checks["logRotationFailures"] =
                LogFileWriter.RotationFailureCount;
            checks["orphanTerminals"] =
                RuntimeDiagnosticJournal.OrphanTerminalCount;
            // Dual-monitor comparison at self-check too:
            // disagreement is recorded as a bug, not only
            // found when Ali exports.
            bool dualDisagreement = false;
            try
            {
                JArray usedPrimary;
                JObject freshDoc = null;
                JObject dual = DualMonitor.CompareDualStable(
                    storedDoc == null ? null
                        : storedDoc["events"] as JArray,
                    delegate
                    {
                        freshDoc = ReadDocument(false);
                        return freshDoc == null ? null
                            : freshDoc["events"] as JArray;
                    }, out usedPrimary,
                    BuildEvictionAllowance(storedDoc),
                    delegate
                    {
                        return BuildEvictionAllowance(freshDoc);
                    });
                var comparison = dual["comparison"] as JObject;
                dualDisagreement = comparison != null &&
                    SafeBool(comparison["disagreement"]) &&
                    SafeLong(comparison[
                        "transientOnlySecondCount"], 0) == 0 &&
                    SafeLong(comparison[
                        "transientSnapshotCount"], 0) == 0;
                checks["dualMonitorDisagreement"] =
                    dualDisagreement;
                checks["dualMonitor"] = comparison;
                if (dualDisagreement)
                    RecordStructured("warning", "self_check",
                        DualMonitor.DisagreementOperation,
                        "disagreement",
                        "Dual monitor disagreement at self-check",
                        "onlyInPrimary=" + SafeLong(
                            comparison["onlyInPrimaryCount"], 0) +
                        ";onlyInSecond=" + SafeLong(
                            comparison["onlyInSecondCount"], 0) +
                        ";mismatches=" + SafeLong(
                            comparison["mismatchCount"], 0),
                        0, null,
                        env == null ? Logger.HostName
                            : env.CurrentHost,
                        env == null ? Logger.OfficeVersion
                            : env.OfficeVersionRaw, null, true);
            }
            catch
            {
                dualDisagreement = true;
                checks["dualMonitorDisagreement"] = true;
            }
            // ok must honor the environment: a disabled add-in or missing
            // runtime is NOT a passing self-check.
            checks["ok"] = redactionOk && recorded && flushed && (bool)checks["bugFileValidJson"]
                && chainStatus != "broken"
                && !dualDisagreement
                && (env == null || env.IsReady);
            if (env != null) checks["environment"] = EnvironmentSnapshot(env);
            return checks;
        }

        /// <summary>Complete sendable JSON report: bug document + installer
        /// events + structured errors + bounded redacted log tails.</summary>
        private static JObject ExportTruncationOf(
            JObject summary)
        {
            int included = summary == null ? 0
                : Math.Max(0, SafeInt(
                    summary["linesExported"], 0));
            int omitted = summary == null ? 0
                : Math.Max(0, SafeInt(
                    summary["omittedEarlierLines"], 0));
            return new JObject
            {
                ["included"] = included,
                ["totalKnown"] = included + omitted,
                ["omittedLines"] = omitted,
                ["malformedLines"] = summary == null ? 0
                    : Math.Max(0, SafeInt(
                        summary["malformedLinesExported"], 0) +
                        SafeInt(summary[
                            "omittedMalformedLines"], 0)),
                ["generationsScanned"] = summary == null ? 1
                    : Math.Max(1, SafeInt(
                        summary["generationsScanned"], 1)),
                ["truncated"] = omitted > 0 ||
                    (summary != null &&
                     SafeBool(summary["tailTruncated"]))
            };
        }

        private static JObject RecentErrorsTruncation(
            JObject summary)
        {
            var meta = summary == null ? null
                : summary["recentMeta"] as JObject;
            if (meta == null)
                return ExportTruncationOf(summary);
            int included = Math.Max(0,
                SafeInt(meta["included"], 0));
            int totalKnown = Math.Max(included,
                SafeInt(meta["totalKnown"], 0));
            return new JObject
            {
                ["included"] = included,
                ["totalKnown"] = totalKnown,
                ["totalKnownIsFloor"] =
                    SafeBool(meta["totalKnownIsFloor"]),
                ["omittedLines"] = Math.Max(0,
                    totalKnown - included),
                ["malformedLines"] = Math.Max(0,
                    SafeInt(meta["malformedSkipped"], 0)),
                ["generationsScanned"] = Math.Max(0,
                    SafeInt(meta["generationsScanned"], 0)),
                ["generationsNotScanned"] = Math.Max(0,
                    SafeInt(meta["generationsNotScanned"], 0)),
                ["truncated"] = SafeBool(meta["truncated"])
            };
        }

        private static JObject LogTailsTruncation(
            JObject summaries)
        {
            var result = new JObject();
            if (summaries != null)
                foreach (JProperty prop in
                         summaries.Properties())
                    result[prop.Name] = ExportTruncationOf(
                        prop.Value as JObject);
            return result;
        }

        internal static JObject BuildSendableReport()
        {
            bool flushOk = FlushPending();
            bool bugFileExisted = false;
            try { bugFileExisted = File.Exists(BugFilePath) ||
                Directory.Exists(BugFilePath); }
            catch { }
            bool transientReadFailure;
            JObject readDoc;
            lock (Gate)
                readDoc = ReadDocumentLocked(true,
                    out transientReadFailure);
            JObject doc = readDoc ?? NewDocument();
            // mon2307: a corrupt/oversized bug file was
            // quarantined and the export showed a fresh empty
            // monitor with no marker; support saw "nothing
            // happened". Say so, with the backup count.
            int corruptBackups = 0;
            try
            {
                string dir = Path.GetDirectoryName(BugFilePath);
                if (!string.IsNullOrEmpty(dir) &&
                    Directory.Exists(dir))
                    corruptBackups = Directory.GetFiles(dir,
                        FileName + ".corrupt-*").Length;
            }
            catch { }
            JObject preManaged = ReadPreManagedEvidence();
            if (preManaged == null)
            {
                // mon2307: present-but-unreadable (oversized /
                // malformed / wrong kind) reported present:false.
                bool preExists = false;
                long preBytes = 0;
                try
                {
                    preExists = File.Exists(PreManagedEvidencePath);
                    if (preExists)
                        preBytes = new FileInfo(
                            PreManagedEvidencePath).Length;
                }
                catch { }
                preManaged = preExists
                    ? new JObject
                    {
                        ["present"] = true,
                        ["unreadable"] = true,
                        ["bytes"] = preBytes
                    }
                    : new JObject { ["present"] = false };
            }
            // mon0507: summary/report copies were sanitized but
            // the monitor document's own raw counters exported
            // verbatim (negative droppedEvents contradicting the
            // summary beside it).
            foreach (string counter in new[]
                { "droppedEvents", "dedupedEvents",
                  "chainLegacySealed" })
                if (doc[counter] != null)
                    doc[counter] = Math.Max(0,
                        SafeInt(doc[counter], 0));
            var rawReasons = doc["droppedByReason"] as JObject;
            if (rawReasons != null)
                foreach (JProperty prop in
                    new List<JProperty>(rawReasons.Properties()))
                    rawReasons[prop.Name] = Math.Max(0,
                        SafeInt(prop.Value, 0));
            // mon0307: exported the stored summary as-is; a stale
            // or hand-edited summary contradicted its own events.
            var docEvents = doc["events"] as JArray;
            if (docEvents != null) doc["summary"] = Summary(docEvents, doc);
            // mon0107d27: headline/reasons/summary are
            // one snapshot (see below), computed once.
            var exportSummary = doc["summary"] as JObject;
            JObject exportReasons = exportSummary != null &&
                    exportSummary["droppedByReason"] is JObject
                ? (JObject)exportSummary["droppedByReason"]
                    .DeepClone()
                : MergedDroppedByReason(doc);
            int exportHeadline = exportSummary != null &&
                    exportSummary["droppedByReason"] is JObject &&
                    exportSummary["droppedEvents"] != null
                ? Math.Max(0, SafeInt(
                    exportSummary["droppedEvents"], 0))
                : DroppedEventsHeadline(doc, exportReasons);
            // Dual monitors (integration lane): compare the
            // independent second recorder against the primary
            // before building the report; disagreement is
            // recorded as a bug event and the document re-read
            // so the export contains that record too.
            var exportIncomplete = new JArray();
            JObject dualSection;
            bool dualExportEnabled = Settings.FeatureFlagGate
                .IsEnabled(Settings.FeatureFlag.DualMonitorExport);
            if (!dualExportEnabled)
            {
                dualSection = new JObject
                {
                    ["present"] = false,
                    ["disabledByFeatureFlag"] = true,
                    ["comparison"] = new JObject
                    {
                        ["disagreement"] = false
                    }
                };
                exportIncomplete.Add(new JObject
                {
                    ["section"] = "dualMonitor",
                    ["reason"] = "feature_flag_disabled"
                });
            }
            else try
            {
                JArray usedPrimary;
                dualSection = DualMonitor.CompareDualStable(
                    doc["events"] as JArray,
                    delegate
                    {
                        JObject fresh = ReadDocument(true);
                        if (fresh != null) doc = fresh;
                        return fresh == null ? null
                            : fresh["events"] as JArray;
                    }, out usedPrimary,
                    BuildEvictionAllowance(doc),
                    delegate
                    {
                        return BuildEvictionAllowance(doc);
                    });
            }
            catch
            {
                dualSection = new JObject
                {
                    ["present"] = false,
                    ["comparison"] = new JObject
                    {
                        ["disagreement"] = true,
                        ["dualError"] = true
                    }
                };
                exportIncomplete.Add(new JObject
                {
                    ["section"] = "dualMonitor",
                    ["reason"] = "dual_compare_failed"
                });
            }
            var dualComparison =
                dualSection["comparison"] as JObject;
            if (dualComparison != null &&
                SafeBool(dualComparison["disagreement"]) &&
                SafeLong(dualComparison[
                    "transientOnlySecondCount"], 0) == 0 &&
                SafeLong(dualComparison[
                    "transientSnapshotCount"], 0) == 0)
            {
                RecordStructured("warning", "self_check",
                    DualMonitor.DisagreementOperation,
                    "disagreement",
                    "Dual monitor disagreement: primary and " +
                    "second recorder differ",
                    "onlyInPrimary=" + SafeLong(
                        dualComparison["onlyInPrimaryCount"], 0) +
                    ";onlyInSecond=" + SafeLong(
                        dualComparison["onlyInSecondCount"], 0) +
                    ";mismatches=" + SafeLong(
                        dualComparison["mismatchCount"], 0) +
                    ";chainBreaks=" + SafeLong(
                        dualComparison["hashChainBreaks"], 0) +
                    ";secondDropped=" + SafeLong(
                        dualSection["droppedThisSession"], 0),
                    0, null, Logger.HostName,
                    Logger.OfficeVersion, null, true);
                FlushPending();
                doc = ReadDocument(true) ?? doc;
                try
                {
                    List<JObject> ignoredOnlySecond;
                    dualSection = DualMonitor.CompareAndExport(
                        doc["events"] as JArray,
                        BuildEvictionAllowance(doc),
                        out ignoredOnlySecond);
                }
                catch { }
            }
            NoteDualIncomplete(exportIncomplete, dualSection,
                doc);
            if (doc["events"] is JArray)
            {
                doc["summary"] = Summary(
                    (JArray)doc["events"], doc);
                exportSummary = doc["summary"] as JObject;
                if (exportSummary != null &&
                    exportSummary["droppedByReason"] is JObject)
                {
                    exportReasons = (JObject)exportSummary[
                        "droppedByReason"].DeepClone();
                    exportHeadline = Math.Max(0, SafeInt(
                        exportSummary["droppedEvents"], 0));
                }
            }
            // mon0437d27: errors.jsonl/breadcrumb summary
            // counters beside their arrays, computed from
            // the same snapshot so the capped export (and
            // its omitted-marker element) reconciles
            // exactly; absent errors.jsonl is named, not
            // identical to empty/unreadable.
            // mon0507d27: installEvents/runtimeEvents and
            // every text log tail get the same treatment
            // (they reconciled nowhere), and unreadable
            // is split from absent/empty for all of them.
            string errorsPath = Path.Combine(LogsDir,
                "errors.jsonl");
            JObject structuredErrorsSummary;
            JArray structuredErrors = ReadJsonLinesExport(
                errorsPath, 200, out structuredErrorsSummary);
            // Export consumes RecentErrors meta
            // (integration mon2207): exact totalKnown
            // within scanned generations, floor when older
            // generations were not scanned.
            JObject recentMeta;
            var recentLines = Logger.RecentErrors(200,
                out recentMeta, LogsDir);
            var recentArray = new JArray();
            for (int i = recentLines.Count - 1; i >= 0; i--)
            {
                try
                {
                    recentArray.Add(
                        JObject.Parse(recentLines[i]));
                }
                catch { }
            }
            // Rotated generation present: combined valid
            // lines (RecentErrors), cap 200. Otherwise mon
            // marker shape stays.
            if (File.Exists(errorsPath + ".1"))
                structuredErrors = recentArray;
            structuredErrorsSummary["recentMeta"] =
                recentMeta;
            JObject installEventsSummary;
            JArray installEventsExport = ReadJsonLinesExport(
                InstallEventsPath, 500,
                out installEventsSummary);
            JObject runtimeEventsSummary;
            JArray runtimeEventsExport = ReadJsonLinesExport(
                Path.Combine(LogsDir, "runtime-events.jsonl"),
                500, out runtimeEventsSummary);
            // Lane D: the build spool is part of the one
            // sendable file, whole (not the 500-line/2MB tail
            // other jsonl exports use): it is the no-drop record
            // of the build, prompt/formula/expected/actual
            // included.
            JObject spoolSummary;
            JArray spoolExport = ReadJsonLinesExport(
                SpoolPath, BuildSessionMaxEvents,
                out spoolSummary, MaxSpoolBytes, 300000);
            var logTails = new JObject();
            var logTailsSummary = new JObject();
            string[][] tailFiles =
            {
                new[] { "install", "install-debug.log" },
                new[] { "startup", "startup-debug.log" },
                new[] { "postInstallVerify",
                    "post-install-verify.log" },
                new[] { "vstoDeployment",
                    "vsto-deployment.log" },
                new[] { "registrationMaintenance",
                    "office-registration-maintenance.json" },
                new[] { "maintenanceTask",
                    "office-maintenance-task.json" },
                new[] { "runtimeJourney",
                    "runtime-journey.log" },
                new[] { "ui", "ui-debug.log" },
                new[] { "gateway", "gateway-debug.log" }
            };
            foreach (string[] tailFile in tailFiles)
            {
                JObject tailSummary;
                logTails[tailFile[0]] = ReadLogTail(
                    tailFile[1], 200, out tailSummary);
                logTailsSummary[tailFile[0]] = tailSummary;
            }
            // Keep the historical key order: runtimeEvents
            // (with its summary) sat between runtimeJourney
            // and ui; rebuild in that order.
            var orderedLogTails = new JObject();
            foreach (string key in new[]
                { "install", "startup", "postInstallVerify",
                  "vstoDeployment", "registrationMaintenance",
                  "maintenanceTask", "runtimeJourney" })
                orderedLogTails[key] = logTails[key];
            orderedLogTails["runtimeEvents"] =
                runtimeEventsExport;
            orderedLogTails["runtimeEventsSummary"] =
                runtimeEventsSummary;
            orderedLogTails["ui"] = logTails["ui"];
            orderedLogTails["gateway"] = logTails["gateway"];
            JArray breadcrumbExport =
                BreadcrumbSnapshot(
                    BuildSessionMaxBreadcrumbs);
            DateTime generatedUtc = MonotonicUtcNow();
            var report = new JObject
            {
                ["schema"] = SchemaVersion,
                ["kind"] = "omnix-bug-report",
                ["app"] = "OMNIX",
                ["appVersion"] = "v0.4",
                ["buildStamp"] = BuildStamp(),
                ["generatedUtc"] = FormatUtc(generatedUtc),
                ["generatedLocal"] = FormatLocal(generatedUtc),
                ["bugFile"] = "%LOCALAPPDATA%\\OMNIX\\logs\\" + FileName,
                ["howToSendFa"] = "همین فایل JSON را کامل برای پشتیبانی بفرستید؛ کلید API در آن نیست. توجه: برای عیب‌یابی موقت، متن کامل گفت‌وگو (پیام‌های شما و پاسخ‌های مدل) در این فایل ثبت می‌شود؛ در تنظیمات می‌توانید خاموشش کنید.",
                ["howToSendEn"] = "Send this complete JSON file to support; it contains no API keys. Note: for temporary debugging it DOES record the full prompt, chat text (your messages and model replies), every action with expected/actual and formulas written; you can turn prompt/chat recording off in Settings.",
                ["privacy"] = "Secrets/API keys redacted before writing/export and never recorded. Temporary debugging (Settings opt-out, default on): full provider prompt, model response, chat user+model texts and exact user-visible error/refusal texts ARE recorded. Every action is recorded live with expected/actual, formula text written and verification expected-vs-actual (secret-redacted). Custom endpoints and user-profile paths are not intentionally included.",
                ["monitor"] = doc,
                ["proactiveAudit"] = BugMonitorAudit.LastReport ?? new JObject
                {
                    ["overall"] = "not_run",
                    ["noteFa"] = "ممیزی پیشگیرانه هنوز در این نشست اجرا نشده است.",
                    ["noteEn"] = "Proactive audit has not run this session yet."
                },
                ["installEvents"] = installEventsExport,
                ["installEventsSummary"] =
                    installEventsSummary,
                ["preManagedEvidence"] = preManaged,
                ["performance"] = BugMonitorAudit.PerformanceSnapshot(),
                // Session-only counters beside all-time
                // totals need their scope labelled.
                ["corruptBackupsPresent"] = corruptBackups,
                ["corruptRecoveries"] = Math.Max(0,
                    SafeInt(doc["corruptRecoveries"], 0)),
                ["exportScope"] = new JObject
                {
                    ["currentSessionId"] = CurrentSessionId,
                    ["host"] = Logger.HostName,
                    ["sessionCounters"] = new JArray(
                        "pendingPersistBatches",
                        "droppedPendingBatches",
                        "droppedDeferredInfo",
                        "droppedBreadcrumbs",
                        "dedupedEventsSession",
                        "suppressedUiRepeats",
                        "droppedLogLines", "breadcrumbs"),
                    ["allTimeCounters"] = new JArray(
                        "droppedEvents", "droppedTotal",
                        "droppedByReason", "dedupedEvents",
                        "monitor", "installEvents",
                        "runtimeDiagnostics")
                },
                ["pendingPersistBatches"] = PendingBatchCount,
                // mon0137d27: queued audit snapshot beside
                // pending batches (it is pending evidence
                // FlushPending waits on, but counted nowhere).
                ["pendingAuditSnapshots"] =
                    PendingAuditSnapshotCount,
                ["droppedPendingBatches"] = DroppedPendingBatchCount,
                // mon0107d27: the count is dropped pending
                // EVENTS (mon1407), not batches; name the
                // unit beside pendingPersistBatches.
                ["droppedPendingEvents"] = DroppedPendingBatchCount,
                ["droppedDeferredInfo"] = DroppedDeferredInfoCount,
                ["droppedBreadcrumbs"] = DroppedBreadcrumbCount,
                ["supersededAuditSnapshots"] =
                    SupersededAuditSnapshotCount,
                ["droppedAuditSnapshots"] =
                    DroppedAuditSnapshotCount,
                ["dedupedEventsSession"] = DedupedEventSessionCount,
                ["suppressedUiRepeats"] =
                    RuntimeDiagnosticJournal.SuppressedUiRepeatsTotal,
                // mon0107d27: headline and reasons were
                // two separate merges after the summary's
                // third, so concurrent recording could
                // make all three disagree in one export.
                // One snapshot: the summary's own merged
                // reasons/headline (fallback: one merge).
                ["droppedEvents"] = exportHeadline,
                ["droppedByReason"] = exportReasons,
                // mon0107d27: top-level session counters
                // (droppedBreadcrumbs etc.) sat beside the
                // all-time merged droppedByReason with no
                // session breakdown to reconcile them --
                // a smaller session counter read as a
                // contradiction. Name the session view.
                ["droppedByReasonSession"] =
                    DroppedByReasonSession(),
                // mon0207d27: drop-counter sidecar state
                // beside the merged reasons it feeds.
                ["dropCounterSidecar"] =
                    DropSidecarExportParticle(doc),
                ["dedupedEvents"] = Math.Max(0,
                    SafeInt(doc["dedupedEvents"], 0)),
                ["recentStructuredErrors"] = structuredErrors,
                ["recentStructuredErrorsSummary"] =
                    structuredErrorsSummary,
                ["monitorSpool"] = spoolExport,
                ["monitorSpoolSummary"] = new JObject
                {
                    ["file"] = SpoolFileName,
                    ["spooledEventsSession"] =
                        SpooledEventCount,
                    ["spoolFailuresSession"] =
                        SpoolFailureCount,
                    ["inBuildSession"] = InBuildSession,
                    ["export"] = spoolSummary
                },
                ["breadcrumbs"] = breadcrumbExport,
                ["breadcrumbsSummary"] = new JObject
                {
                    ["exported"] = breadcrumbExport.Count,
                    ["droppedBreadcrumbs"] =
                        DroppedBreadcrumbCount,
                    ["cap"] = breadcrumbExport.Count >
                        MaxBreadcrumbs
                        ? BuildSessionMaxBreadcrumbs
                        : MaxBreadcrumbs
                },
                ["logTails"] = orderedLogTails,
                ["logTailsSummary"] = logTailsSummary,
                // Per-section export caps in one place
                // (integration mon2007), derived from the
                // same summaries beside each array so the
                // two can never disagree.
                ["exportTruncation"] = new JObject
                {
                    ["installEvents"] =
                        ExportTruncationOf(installEventsSummary),
                    ["recentStructuredErrors"] =
                        RecentErrorsTruncation(
                            structuredErrorsSummary),
                    ["runtimeEvents"] =
                        ExportTruncationOf(runtimeEventsSummary),
                    ["logTails"] = LogTailsTruncation(
                        logTailsSummary),
                    ["breadcrumbs"] = new JObject
                    {
                        ["included"] = breadcrumbExport.Count,
                        ["totalKnown"] = breadcrumbExport.Count +
                            DroppedBreadcrumbCount,
                        ["truncated"] =
                            DroppedBreadcrumbCount > 0
                    }
                }
            };
            // mon0237: a transient read failure (sharing
            // violation/antivirus lock) left the file untouched
            // but the export claimed it was quarantined aside.
            if (bugFileExisted && readDoc == null &&
                transientReadFailure)
                report["bugFileRecovery"] = new JObject
                {
                    ["quarantinedCorruptBugFile"] = false,
                    ["transientReadFailure"] = true,
                    ["corruptBackups"] = corruptBackups,
                    ["noteEn"] = "The bug file could not be read " +
                        "this once (transient lock/error); it was " +
                        "left untouched, not quarantined."
                };
            else if (bugFileExisted && readDoc == null)
                report["bugFileRecovery"] = new JObject
                {
                    ["quarantinedCorruptBugFile"] = true,
                    ["corruptBackups"] = corruptBackups,
                    ["noteEn"] = "The previous bug file was corrupt " +
                        "or oversized and was quarantined aside; " +
                        "this report starts from a fresh monitor."
                };
            else if (corruptBackups > 0)
                report["bugFileRecovery"] = new JObject
                {
                    ["quarantinedCorruptBugFile"] = false,
                    ["corruptBackups"] = corruptBackups
                };
            report["shadowMonitor"] =
                ShadowMonitor.ExportSnapshot();
            report["dualMonitor"] = dualSection;
            report["monitorReconciliation"] =
                ShadowMonitor.Reconcile(doc);
            report["exportIncomplete"] = exportIncomplete;
            report["corruptRecoveries"] = Math.Max(0,
                SafeInt(doc["corruptRecoveries"], 0));
            report["futureSchemaPreserved"] = Math.Max(0,
                SafeInt(doc["futureSchemaPreserved"], 0));
            report["futureSchemaEventsPreserved"] = Math.Max(0,
                SafeInt(doc["futureSchemaEventsPreserved"], 0));
            report["orphanTmpCleaned"] = OrphanTmpCleanedCount;
            // Export completeness (integration mon2037):
            // unreadable doc / unflushed pending must not
            // read as a complete export; pending events
            // embed so the evidence still travels.
            var pendingEvents = new JArray();
            lock (Gate)
            {
                foreach (PendingBatch batch in Pending)
                    if (batch.Events != null)
                        foreach (JObject ev in batch.Events)
                            pendingEvents.Add(ev.DeepClone());
                foreach (JObject ev in DeferredInfo)
                    pendingEvents.Add(ev.DeepClone());
            }
            report["pendingEvents"] = pendingEvents;
            report["flushOk"] = flushOk;
            report["monitorReadStatus"] =
                bugFileExisted && readDoc == null
                    ? "unreadable_or_future_schema"
                    : bugFileExisted ? "ok" : "absent";
            // Backup/recovery export honesty (integration
            // mon2107): backups beside the bug file are
            // not in the export; recovery accounting stamps
            // into the exported doc copy during export.
            int futureBackupsPresent = 0;
            int corruptBackupsPresent = 0;
            try
            {
                string logsDir = LogsDir;
                if (Directory.Exists(logsDir))
                {
                    futureBackupsPresent = Directory.GetFiles(
                        logsDir,
                        FileName + ".future-schema-*").Length;
                    corruptBackupsPresent = Directory.GetFiles(
                        logsDir,
                        FileName + ".corrupt-*").Length;
                }
            }
            catch { }
            int futurePending;
            int futurePendingEvents;
            int corruptPending;
            lock (Gate)
            {
                futurePending = _pendingFutureSchema;
                futurePendingEvents =
                    _pendingFutureSchemaEvents;
                corruptPending = _pendingCorruptRecoveries;
                if (futurePending > 0 || corruptPending > 0)
                {
                    StampRecoveryCountersLocked(doc);
                    // Recovery accounting durable after
                    // export alone (integration mon2207).
                    try
                    {
                        if (!File.Exists(BugFilePath) &&
                            !Directory.Exists(BugFilePath))
                        {
                            var docEvents2 =
                                doc["events"] as JArray;
                            if (docEvents2 != null)
                                doc["summary"] = Summary(
                                    docEvents2, doc);
                            WriteDocumentLocked(doc.ToString(
                                Formatting.Indented));
                        }
                    }
                    catch { }
                    _pendingFutureSchema = 0;
                    _pendingFutureSchemaEvents = 0;
                    _pendingCorruptRecoveries = 0;
                    _pendingOrphanTmp = 0;
                }
            }
            report["futureSchemaBackupsPresent"] =
                futureBackupsPresent;
            report["corruptBackupsPresent"] =
                corruptBackupsPresent;
            report["futureSchemaRecoveriesPending"] = 0;
            report["corruptRecoveriesPending"] = 0;
            if (corruptPending > 0)
                report["corruptRecoveries"] = Math.Max(0,
                    SafeInt(doc["corruptRecoveries"], 0));
            if (futurePending > 0)
            {
                report["futureSchemaPreserved"] = Math.Max(0,
                    SafeInt(doc["futureSchemaPreserved"], 0));
                report["futureSchemaEventsPreserved"] =
                    Math.Max(0, SafeInt(
                        doc["futureSchemaEventsPreserved"], 0));
                report["monitorReadStatus"] = "ok";
            }
            var exportIncompleteReasons = new JArray();
            if (futureBackupsPresent > 0 ||
                corruptBackupsPresent > 0)
                exportIncompleteReasons.Add(
                    "backups_not_included");
            if (!flushOk)
                exportIncompleteReasons.Add("flush_failed");
            if (SpoolFailureCount > 0)
                exportIncompleteReasons.Add(
                    "spool_append_failed");
            if (pendingEvents.Count > 0)
                exportIncompleteReasons.Add("pending_events");
            if (bugFileExisted && readDoc == null &&
                futurePending == 0)
                exportIncompleteReasons.Add(
                    "monitor_unreadable");
            report["exportIncompleteReasons"] =
                exportIncompleteReasons;
            {
                long reportTotal = 0;
                var reportReasons = report["droppedByReason"]
                    as JObject;
                if (reportReasons != null)
                    foreach (JProperty prop in
                             reportReasons.Properties())
                    {
                        if (prop.Name == "critical_evicted" ||
                            prop.Name == "deduped_repeat")
                            continue;
                        reportTotal += Math.Max(0,
                            SafeLong(prop.Value, 0));
                    }
                report["droppedTotal"] = reportTotal;
            }
            {
                var incomplete = report["exportIncomplete"]
                    as JArray;
                var meta = structuredErrorsSummary == null
                    ? null : structuredErrorsSummary[
                        "recentMeta"] as JObject;
                if (incomplete != null && meta != null &&
                    (SafeInt(meta["malformedSkipped"], 0) > 0 ||
                     SafeBool(meta["truncated"])))
                    incomplete.Add(new JObject
                    {
                        ["section"] =
                            "recentStructuredErrors",
                        ["malformedLines"] = Math.Max(0,
                            SafeInt(meta["malformedSkipped"],
                                0)),
                        ["generationsScanned"] = SafeInt(
                            meta["generationsScanned"], 0),
                        ["truncated"] =
                            SafeBool(meta["truncated"])
                    });
            }
            report["exportComplete"] = flushOk &&
                pendingEvents.Count == 0 &&
                futureBackupsPresent == 0 &&
                corruptBackupsPresent == 0 &&
                (!bugFileExisted || readDoc != null ||
                 futurePending > 0);
            report["droppedEventsIsFloor"] =
                SafeBool(doc["droppedEventsIsFloor"]);
            report["droppedEventsUnknownAdditional"] =
                SafeBool(doc["droppedEventsUnknownAdditional"]);
            report["corruptEventsLostUnknown"] =
                SafeBool(doc["corruptEventsLostUnknown"]);
            report["droppedEventsNote"] =
                SafeString(doc["droppedEventsNote"]) ?? "";
            var logWriterReport = LogWriterCounterReport(doc);
            report["loggerSinkFailures"] = SinkFailureReport(doc);
            report["loggerSinkFailuresSession"] =
                Logger.SinkFailureSnapshot();
            report["logWriterCounters"] = logWriterReport;
            report["logWriterAppendFailures"] =
                logWriterReport["appendFailures"];
            report["logWriterSecretBlockedLines"] =
                logWriterReport["secretBlockedLines"];
            report["logRotationTruncations"] =
                logWriterReport["rotationTruncations"];
            report["logWriterAppendFailuresSession"] =
                logWriterReport["sessionAppendFailures"];
            report["logWriterSecretBlockedLinesSession"] =
                logWriterReport["sessionSecretBlockedLines"];
            report["logRotationTruncationsSession"] =
                logWriterReport["sessionRotationTruncations"];
            report["logRotationFailures"] =
                logWriterReport["rotationFailures"];
            report["logRotationFailuresSession"] =
                logWriterReport["sessionRotationFailures"];
            var redacted = (JObject)RedactToken(report);
            // bugFile is a constant env-var particle (no username),
            // but the whole-report redaction ate it as an env path,
            // so the sendable file no longer said where it lives.
            string bugFileParticle =
                "%LOCALAPPDATA%\\OMNIX\\logs\\" + FileName;
            redacted["bugFile"] = bugFileParticle;
            // Recovery counters are plain counts; whole-report
            // redaction must never rename/drop them.
            redacted["corruptBackupsPresent"] =
                corruptBackupsPresent;
            redacted["futureSchemaBackupsPresent"] =
                futureBackupsPresent;
            redacted["corruptRecoveries"] = Math.Max(0,
                SafeInt(doc["corruptRecoveries"], 0));
            var monitor = redacted["monitor"] as JObject;
            if (monitor != null) monitor["bugFile"] = bugFileParticle;
            return redacted;
        }

        /// <summary>Import the installer's structured events into the bug
        /// document as one deduped snapshot event (bounded, redacted).
        /// Returns true when a new snapshot was persisted or queued.</summary>
        internal static bool ImportInstallEvents()
        {
            try
            {
                int omittedLines;
                JArray raw = ReadJsonLines(InstallEventsPath, 200,
                    out omittedLines);
                if (raw.Count == 0) return false;
                var events = new JArray();
                int errors = 0;
                int warnings = 0;
                // mon0407d27: ReadJsonLines wraps a
                // malformed/non-object line as
                // {malformedLine:...}; the import treated
                // that wrapper as a genuine installer
                // event with every field blank, so a
                // corrupt installer file read "Imported N
                // events (0 errors)" and the corruption
                // was named nowhere. Count and name
                // malformed lines apart, never as events.
                int malformed = 0;
                var malformedBasis =
                    new System.Text.StringBuilder();
                foreach (JToken token in raw)
                {
                    var line = token as JObject;
                    if (line == null) continue;
                    if (line["malformedLine"] != null &&
                        line["severity"] == null &&
                        line["operation"] == null &&
                        line["category"] == null &&
                        line["status"] == null &&
                        line["summary"] == null &&
                        line["message"] == null &&
                        line["tsUtc"] == null)
                    {
                        malformed++;
                        malformedBasis.Append(
                            SafeString(line["malformedLine"]) ??
                            "").Append('\n');
                        continue;
                    }
                    // SafeString + case fold: a numeric field threw
                    // and dropped the whole import; "Error" was not
                    // counted as an installer error.
                    string rawSeverity = CleanToken(
                        SafeString(line["severity"]) ??
                        SafeString(line["Severity"]) ??
                        SafeString(line["status"]) ??
                        SafeString(line["Status"]), 16)
                        .ToLowerInvariant();
                    // Status doubles as severity only for
                    // closed severity words; a lifecycle
                    // status (registered/ok) is not one.
                    if (line["severity"] == null &&
                        line["Severity"] == null &&
                        rawSeverity != "info" &&
                        rawSeverity != "warning" &&
                        rawSeverity != "warn" &&
                        rawSeverity != "error" &&
                        rawSeverity != "fatal" &&
                        rawSeverity != "critical")
                        rawSeverity = "";
                    // Closed set (integration mon2007):
                    // "Error"/"critical"/garbage preserved raw
                    // missed the error count and split
                    // bySeverity; unknown becomes warning.
                    string severity = rawSeverity == "info"
                        ? "info"
                        : NormalizeSeverity(rawSeverity);
                    if (severity == "error" ||
                        severity == "fatal") errors++;
                    else if (severity == "warning") warnings++;
                    // mon1737d26: imported installer
                    // evidence was cut/capped silently
                    // (summary/message/identity/duration),
                    // so a truncated failure looked whole.
                    var imported = new JObject
                    {
                        ["tsUtc"] = CleanText(SafeString(line["tsUtc"]) ??
                            SafeString(line["TsUtc"]), 40),
                        ["tsLocal"] = CleanText(SafeString(line["tsLocal"]) ??
                            SafeString(line["TsLocal"]), 40),
                        ["severity"] = severity
                    };
                    CleanTokenStamped(imported, "category",
                        SafeString(line["category"]) ??
                        SafeString(line["Category"]), 32);
                    CleanTokenStamped(imported, "operation",
                        SafeString(line["operation"]) ??
                        SafeString(line["Operation"]), 80);
                    imported["status"] = CleanTokenStamped(
                        imported, "status",
                        SafeString(line["status"]) ??
                        SafeString(line["Status"]), 64)
                        .ToLowerInvariant();
                    CleanTextStamped(imported, "summary",
                        SafeString(line["summary"]) ??
                        SafeString(line["Summary"]) ??
                        SafeString(line["message"]) ??
                        SafeString(line["Message"]), 240);
                    long rawDuration =
                        SafeLong(line["durationMs"] ??
                            line["DurationMs"], 0);
                    imported["durationMs"] =
                        CapDurationMs(rawDuration);
                    if (rawDuration < 0 || rawDuration >
                        30L * 24 * 60 * 60 * 1000)
                        imported["durationMsCapped"] = true;
                    CleanTextStamped(imported, "message",
                        SafeString(line["message"]) ??
                        SafeString(line["Message"]), 500);
                    events.Add(imported);
                }
                // An all-malformed installer file is
                // itself evidence (corrupt install log);
                // record the warning snapshot instead of
                // returning silence.
                if (events.Count == 0 && malformed == 0)
                    return false;
                // Hash every imported event: count+first+last missed a
                // changed middle event (rotation/rewrite) and kept the
                // stale snapshot forever.
                string basis = events.ToString(Formatting.None);
                // mon0737: explicit error/fatal/critical installer
                // lines imported as a mere warning snapshot, so
                // bySeverity/dual compare understated a failed
                // install (audit overall already separates
                // errors=fail from warnings=warn; warning-only
                // stays warning per mon2307).
                JObject ev = BuildEvent(
                    errors > 0 ? "error"
                        : warnings > 0 || malformed > 0
                            ? "warning" : "info",
                    "install",
                    "install_events_import",
                    "Imported " + events.Count + " installer events (" + errors +
                    " errors, " + warnings +
                    " warnings" +
                    (malformed > 0
                        ? ", malformed=" + malformed +
                          " malformed lines"
                        : "") +
                    ") from install-events.jsonl.",
                    null, Logger.HostName, Logger.OfficeVersion,
                    CurrentTraceId);
                ev["installEvents"] = events;
                ev["installEventsMalformed"] = malformed;
                // Past the line cap the snapshot is partial; say
                // how much was left out instead of looking whole.
                ev["installEventsOmitted"] = omittedLines;
                ev["installEventsTruncation"] = new JObject
                {
                    ["included"] = events.Count,
                    ["totalKnown"] = events.Count +
                        omittedLines + malformed,
                    ["omittedLines"] = omittedLines,
                    ["malformedLines"] = malformed,
                    ["truncated"] = omittedLines > 0
                };
                // mon0007: omitted-line count is snapshot
                // identity; without it a growing omitted count
                // looked already-imported and stayed 0.
                // mon0407d27: malformed content is
                // snapshot identity too; changing only a
                // corrupt line must re-import, not dedupe
                // against the previous corruption.
                ev["fingerprint"] = FingerprintText(
                    "install_events_import|" + omittedLines + "|" + basis +
                    "|" + malformed + "|" + malformedBasis);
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
                long preLength = new FileInfo(path).Length;
                if (preLength > 256L * 1024)
                {
                    // Same-size changed evidence must not
                    // dedupe as identical (mon0237).
                    string contentHash;
                    using (var stream = new FileStream(path,
                               FileMode.Open, FileAccess.Read,
                               FileShare.ReadWrite |
                               FileShare.Delete))
                    using (var sha = System.Security
                               .Cryptography.SHA256.Create())
                        contentHash = BitConverter.ToString(
                            sha.ComputeHash(stream))
                            .Replace("-", "")
                            .ToLowerInvariant();
                    return new JObject
                    {
                        ["present"] = true,
                        ["oversized"] = true,
                        ["bytes"] = preLength,
                        ["contentHash"] = contentHash,
                        ["kind"] =
                            "omnix-pre-managed-evidence"
                    };
                }
                string text;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    text = reader.ReadToEnd();
                JObject parsed;
                try { parsed = JObject.Parse(text); }
                catch
                {
                    // Malformed evidence is present evidence
                    // of a broken install, not absence
                    // (integration mon0237).
                    return new JObject
                    {
                        ["present"] = true,
                        ["outcome"] = "malformed_evidence",
                        ["bytes"] = preLength,
                        ["kind"] =
                            "omnix-pre-managed-evidence"
                    };
                }
                if (SafeString(parsed["kind"]) !=
                    "omnix-pre-managed-evidence") return null;
                return (JObject)RedactToken(parsed);
            }
            catch { return null; }
        }

        // Failed registration/verify flags anywhere in the
        // pre-managed evidence (per-host objects) mean the
        // install did not verify, whatever the outcome label.
        // mon0707: the installer writes registration evidence
        // for ALL THREE hosts, so an Excel-only machine's
        // verified install carried Word/PowerPoint
        // registered=false and imported as a warning failure.
        // Only hosts the evidence lists as installed count;
        // deployment/maintenance/manifest flags the installer
        // also writes were not failure evidence at all.
        private static bool PreManagedEvidenceFailed(JToken token,
            HashSet<string> listedHosts)
        {
            var obj = token as JObject;
            if (obj != null)
            {
                foreach (JProperty prop in obj.Properties())
                {
                    string name = prop.Name.ToLowerInvariant();
                    if (name == "registration" &&
                        prop.Value is JObject &&
                        listedHosts != null)
                    {
                        foreach (JProperty hostProp in
                                 ((JObject)prop.Value).Properties())
                            if (listedHosts.Contains(hostProp.Name) &&
                                PreManagedEvidenceFailed(
                                    hostProp.Value, listedHosts))
                                return true;
                        continue;
                    }
                    if (name == "registrationok" ||
                        name == "registered" ||
                        name == "verifyok" || name == "verified" ||
                        name == "deploymentok" ||
                        name == "maintenanceok" ||
                        name == "maintenancetaskinstalled" ||
                        name == "manifestmatcheshost")
                    {
                        bool parsedBool;
                        if (prop.Value.Type == JTokenType.Boolean &&
                            !(bool)prop.Value)
                            return true;
                        if (bool.TryParse(SafeString(prop.Value),
                                out parsedBool) && !parsedBool)
                            return true;
                        if ((prop.Value.Type == JTokenType.Integer ||
                             prop.Value.Type == JTokenType.Float) &&
                            SafeLong(prop.Value, 1) == 0)
                            return true;
                    }
                    if ((name == "verifyexitcode" ||
                         name == "exitcode" ||
                         name == "trustexitcode") &&
                        SafeLong(prop.Value, 0) != 0)
                        return true;
                    if (PreManagedEvidenceFailed(prop.Value,
                            listedHosts))
                        return true;
                }
                return false;
            }
            var arr = token as JArray;
            if (arr != null)
                foreach (JToken item in arr)
                    if (PreManagedEvidenceFailed(item, listedHosts))
                        return true;
            return false;
        }

        internal static bool ImportPreManagedEvidence()
        {
            try
            {
                JObject evidence = ReadPreManagedEvidence();
                if (evidence == null) return false;
                string outcome = CleanToken(
                    SafeString(evidence["outcome"]), 40);
                // mon0007: incomplete/cancelled/partial setup
                // and failed registration/verify evidence
                // imported as info and vanished from failures.
                bool badOutcome =
                    outcome.IndexOf("fail", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    outcome.IndexOf("block", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    outcome.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    outcome.IndexOf("denied", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    outcome.IndexOf("abort", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    outcome.IndexOf("incomplete", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    outcome.IndexOf("cancel", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    outcome.IndexOf("partial", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    outcome.IndexOf("not_installed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    outcome.IndexOf("unverified", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    outcome.IndexOf("malformed", StringComparison.OrdinalIgnoreCase) >= 0;
                HashSet<string> listedHosts = null;
                var hostsArr = evidence["hosts"] as JArray;
                if (hostsArr != null)
                {
                    listedHosts = new HashSet<string>(
                        StringComparer.OrdinalIgnoreCase);
                    foreach (JToken hostToken in hostsArr)
                    {
                        string hostName = SafeString(hostToken);
                        if (!string.IsNullOrEmpty(hostName))
                            listedHosts.Add(hostName);
                    }
                    if (listedHosts.Count == 0) listedHosts = null;
                }
                string severity = badOutcome ||
                    SafeBool(evidence["oversized"]) ||
                    PreManagedEvidenceFailed(evidence, listedHosts)
                    ? "warning" : "info";
                JObject ev = BuildEvent(severity, "install", "pre_managed_evidence",
                    "Installer pre-managed evidence: outcome=" + outcome +
                    "; hosts=" + CleanText(evidence["hosts"] == null ? "" :
                        evidence["hosts"].ToString(Formatting.None), 120),
                    null, Logger.HostName, Logger.OfficeVersion,
                    CurrentTraceId);
                ev["preManagedEvidence"] = evidence;
                ev["fingerprint"] = FingerprintText("pre_managed_evidence|" +
                    evidence.ToString(Formatting.None));
                return Persist(ev, null);
            }
            catch { return false; }
        }

        internal static JArray BreadcrumbSnapshot(int max)
        {
            int omitted;
            return BreadcrumbSnapshot(max, out omitted);
        }

        // mon0437d27: the per-event trail cap (20) skipped
        // older breadcrumbs silently; callers stamp the
        // skipped count on the event.
        internal static JArray BreadcrumbSnapshot(int max,
            out int omitted)
        {
            var arr = new JArray();
            lock (Gate)
            {
                int skip = Math.Max(0, Breadcrumbs.Count - Math.Max(0, max));
                omitted = skip;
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
                    copy.Remove("promptText");
                    copy.Remove("responseText");
                    copy.Remove("formulaText");
                    copy.Remove("expectedText");
                    copy.Remove("actualText");
                    copy.Remove("evidence");
                    copy.Remove("stack");
                    copy.Remove("innerExceptions");
                    arr.Add(copy);
                }
            }
            return arr;
        }

        // Per-event trail (integration mon1907): own trace
        // only, never the event itself; other traces'
        // steps are not this failure's breadcrumbs.
        internal static JArray BreadcrumbSnapshot(int max,
            string traceId, string excludeId, out int omitted)
        {
            var filtered = new List<JObject>();
            lock (Gate)
            {
                foreach (JObject ev in Breadcrumbs)
                {
                    if (!string.IsNullOrEmpty(excludeId) &&
                        SafeString(ev["id"]) == excludeId)
                        continue;
                    if (!string.IsNullOrEmpty(traceId) &&
                        traceId != "no-trace" &&
                        SafeString(ev["traceId"]) != traceId)
                        continue;
                    filtered.Add(ev);
                }
            }
            int skip = Math.Max(0,
                filtered.Count - Math.Max(0, max));
            omitted = skip;
            var arr = new JArray();
            for (int i = skip; i < filtered.Count; i++)
            {
                var copy = (JObject)filtered[i].DeepClone();
                copy.Remove("breadcrumbs");
                copy.Remove("installEvents");
                copy.Remove("environment");
                copy.Remove("chatText");
                copy.Remove("userVisibleText");
                copy.Remove("promptText");
                copy.Remove("responseText");
                copy.Remove("formulaText");
                copy.Remove("expectedText");
                copy.Remove("actualText");
                copy.Remove("evidence");
                copy.Remove("stack");
                copy.Remove("innerExceptions");
                arr.Add(copy);
            }
            return arr;
        }

        internal static string InferCategory(string source, string message, Exception exception)
        {
            // Bounded: a provider error body can be megabytes, and this
            // runs on the caller's (often Office UI) thread. Category
            // keywords live at the start of real messages.
            // Bound each part BEFORE concatenating: a multi-MB
            // message allocated a full copy only to keep 4096 chars.
            string srcPart = source ?? "";
            if (srcPart.Length > 1024)
                srcPart = srcPart.Substring(0, 1024);
            string msgPart = message ?? "";
            if (msgPart.Length > 3072)
                msgPart = msgPart.Substring(0, 3072);
            string basis = srcPart + " " + msgPart;
            // Slice/char rebuild, not Regex.Replace: no Replace
            // result anywhere in the logging/monitor class may flow
            // toward a file sink (CodeQL cleartext-storage taint).
            var basisSb = new StringBuilder(basis.Length + 2);
            basisSb.Append(' ');
            bool lastWasSpace = true;
            // Split CamelCase and letter/digit glue first:
            // "ProviderClient"/"http500" never matched the spaced
            // keywords and fell into "general".
            for (int i = 0; i < basis.Length; i++)
            {
                char raw = basis[i];
                if (i > 0 && !lastWasSpace)
                {
                    char prev = basis[i - 1];
                    bool camel = char.IsUpper(raw) &&
                        (char.IsLower(prev) || char.IsDigit(prev) ||
                         (char.IsUpper(prev) && i + 1 < basis.Length &&
                          char.IsLower(basis[i + 1])));
                    bool glue = (char.IsLetter(prev) &&
                            char.IsDigit(raw)) ||
                        (char.IsDigit(prev) && char.IsLetter(raw));
                    if (camel || glue)
                    { basisSb.Append(' '); lastWasSpace = true; }
                }
                char ch = char.ToLowerInvariant(raw);
                bool word = (ch >= 'a' && ch <= 'z') ||
                    (ch >= '0' && ch <= '9');
                if (word) { basisSb.Append(ch); lastWasSpace = false; }
                else if (!lastWasSpace)
                { basisSb.Append(' '); lastWasSpace = true; }
            }
            if (!lastWasSpace) basisSb.Append(' ');
            string text = basisSb.ToString();
            if (text.Contains(" unhandledexception ") ||
                text.Contains(" unhandled exception ") ||
                text.Contains(" unobservedtask ") ||
                text.Contains(" unobserved task ") ||
                text.Contains(" dispatcher unhandled ")) return "unhandled";
            // Page setup is a stage, not the installer: bare
            // "setup" below filed every page-setup failure
            // under install.
            if (text.Contains(" page setup ")) return "stage";
            if (text.Contains(" uninstall ") || text.Contains(" uninstaller ") || text.Contains(" uninstalling ")) return "uninstall";
            if ((text.Contains(" install ") || text.Contains(" installer ")) || text.Contains(" setup ") || text.Contains(" registration ") ||
                text.Contains(" maintenance ")) return "install";
            if (text.Contains(" ribbon ") || text.Contains(" getcustomui ") ||
                text.Contains(" get custom ui ")) return "ribbon";
            if (text.Contains(" pane ") || text.Contains(" taskpane ") || text.Contains(" workspace ")) return "pane";
            if (text.Contains(" provider ") || text.Contains(" gateway ") || text.Contains(" api ") ||
                text.Contains(" http ")) return "provider";
            if (text.Contains(" export ") || text.Contains(" diagnostics export ")) return "export";
            if (text.Contains(" formula ") || text.Contains(" formulas ") ||
                text.Contains(" insert formula ")) return "formula";
            if (text.Contains(" tool ") || text.Contains(" executor ") || text.Contains(" execution plan ") ||
                text.Contains(" build database ") || text.Contains(" database ") ||
                text.Contains(" capability ")) return "tool";
            if (exception != null && IsComException(exception)) return "com";
            if (text.Contains(" com ") || text.Contains(" hresult ") || text.Contains(" interop ")) return "com";
            if (text.Contains(" startup ") || text.Contains(" thisaddin ") || text.Contains(" vsto ") ||
                text.Contains(" add in ") || text.Contains(" addin ")) return "vsto_load";
            if (text.Contains(" undo ") || text.Contains(" redo ") || text.Contains(" change journal ") || text.Contains(" rollback ")) return "undo";
            if (text.Contains(" chat ")) return "chat";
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

        private static bool AnyTruncationStamp(JObject ev)
        {
            foreach (JProperty prop in ev.Properties())
                if (prop.Name.EndsWith("Truncated",
                        StringComparison.Ordinal) &&
                    SafeBool(prop.Value))
                    return true;
            return false;
        }

        private static bool InnerTruncated(JObject ev)
        {
            var inners = ev["innerExceptions"] as JArray;
            if (inners == null) return false;
            foreach (JToken t in inners)
            {
                var inner = t as JObject;
                if (inner != null &&
                    (SafeBool(inner["messageTruncated"]) ||
                     SafeBool(inner["errorTypeTruncated"])))
                    return true;
            }
            return false;
        }

        // mon1537d26: CleanText cuts were silent caps (ellipsis
        // only, original length lost, summary truncatedEvents
        // never counted them). Stamp chars+truncated whenever
        // the raw text exceeds the stored bound.
        private static void StampTruncation(JObject ev,
            string field, bool cut, int chars)
        {
            if (cut)
            {
                ev[field + "Chars"] = Math.Max(chars,
                    SafeInt(ev[field + "Chars"], 0));
                ev[field + "Truncated"] = true;
            }
            else if (field != "detail")
            {
                ev.Remove(field + "Chars");
                ev.Remove(field + "Truncated");
            }
        }

        private static string CleanTextStamped(JObject ev,
            string field, string raw, int max)
        {
            bool cut;
            int chars;
            string stored = CleanText(raw, max, out cut,
                out chars);
            ev[field] = stored;
            StampTruncation(ev, field, cut, chars);
            return stored;
        }

        // mon2207d26: journal officeVersion uses the
        // mirror's exact CleanText normalization (trim,
        // unsafe-unicode, ellipsis cap) instead of
        // SafeDetail's different basis.
        internal static string CleanTextMeasured(
            string value, int max, out bool cut,
            out int chars)
        {
            return CleanText(value, max, out cut,
                out chars);
        }

        private static JObject BuildEvent(string severity, string category, string operation,
            string message, Exception exception, string host, string officeVersion, string traceId)
        {
            return BuildEvent(severity, category, operation,
                message, exception, host, officeVersion,
                traceId, null, null);
        }

        private static JObject BuildEvent(string severity, string category, string operation,
            string message, Exception exception, string host, string officeVersion, string traceId,
            long? stampSeq, DateTime? stampUtc)
        {
            // Seq and timestamp allocated atomically: sampling the
            // clock after incrementing let a delayed thread stamp
            // seq N later than seq N+1, so seq order contradicted
            // tsUtc order under concurrency. Journal-mirrored
            // events reuse the journal's stamp (mon2137d26).
            long seq;
            DateTime utc;
            if (stampSeq.HasValue && stampUtc.HasValue)
            {
                seq = stampSeq.Value;
                utc = stampUtc.Value;
            }
            else AllocateStamp(out seq, out utc);
            // MEM (shard 4 stall): the initializer used to
            // clean traceId/category/operation/summary/host/
            // officeVersion/message and the stamped calls
            // below then cleaned the identical inputs again
            // and overwrote every one -- ~7 full redaction
            // passes per event for values never read.
            // Placeholders keep the serialized property
            // order; the stamped calls fill them exactly as
            // before.
            var ev = new JObject
            {
                ["id"] = SessionId + "-" + seq.ToString(CultureInfo.InvariantCulture),
                ["seq"] = seq,
                ["seqSpace"] = "bug",
                ["sessionId"] = SessionId,
                ["traceId"] = "",
                ["tsUtc"] = FormatUtc(utc),
                ["tsLocal"] = FormatLocal(utc),
                ["severity"] = NormalizeSeverity(severity),
                ["category"] = "",
                ["operation"] = "",
                ["status"] = "recorded",
                ["summary"] = "",
                ["durationMs"] = 0,
                ["host"] = "",
                ["officeVersion"] = "",
                ["processId"] = SafeProcessId(),
                ["threadId"] = Thread.CurrentThread.ManagedThreadId,
                ["message"] = ""
            };
            CleanTextStamped(ev, "summary", message, 240);
            CleanTextStamped(ev, "message", message, 1000);
            // mon1737d26: identity-token caps were silent:
            // a hash-suffixed operation/category/status/
            // traceId/host and a cut officeVersion looked
            // like the recorded identity, original length
            // lost (summary truncatedEvents never counted
            // them). Stamp chars+truncated like text.
            CleanTokenStamped(ev, "traceId",
                string.IsNullOrWhiteSpace(traceId)
                    ? "no-trace" : traceId, 80);
            ev["category"] = CleanTokenStamped(ev,
                "category",
                (category ?? "").ToLowerInvariant(), 32);
            CleanTokenStamped(ev, "operation",
                operation, 80);
            // mon2207d26: journal names it event too.
            ev["event"] = ev["operation"].DeepClone();
            ev["host"] = CanonicalHost(CleanTokenStamped(
                ev, "host", FirstNonEmpty(host,
                    InferHost(message), Logger.HostName),
                32));
            // Garbage host ("!!!") cleaned to empty and
            // split byHost from the real host; fall back to
            // inferred/logger host (integration mon0337).
            if (string.IsNullOrEmpty(SafeString(ev["host"])) ||
                (SafeString(ev["host"]) == "unknown" &&
                 !string.Equals(host, "unknown",
                     StringComparison.OrdinalIgnoreCase)))
                ev["host"] = CanonicalHost(CleanToken(
                    FirstNonEmpty(InferHost(message),
                        Logger.HostName), 32));
            CleanTextStamped(ev, "officeVersion",
                FirstNonEmpty(officeVersion,
                    Logger.OfficeVersion), 40);
            if (exception != null)
            {
                CleanTextStamped(ev, "errorType",
                    exception.GetType().FullName, 160);
                ev["hresult"] = exception.HResult;
                ev["hresultHex"] = "0x" + exception.HResult.ToString("X8", CultureInfo.InvariantCulture);
                CleanTextStamped(ev, "exceptionMessage",
                    exception.Message, 1000);
                CleanTextStamped(ev, "stack",
                    exception.StackTrace, 6000);
                // mon0007: an AggregateException recorded only
                // its first inner chain and deep chains were
                // silently truncated at five; record every
                // aggregate branch (bounded) and count the rest.
                var inner = new JArray();
                int innerOmitted = 0;
                CollectInnerExceptions(exception, inner,
                    ref innerOmitted, 0);
                if (inner.Count > 0) ev["innerExceptions"] = inner;
                if (innerOmitted > 0)
                    ev["innerExceptionsOmitted"] = innerOmitted;
            }
            // Critical default from severity: audit/environment/
            // import events bypass AddStructuredFields and carried
            // no critical flag, so trim evicted audit errors
            // before critical info and criticalEvents undercounted.
            ev["critical"] = RuntimeDiagnosticJournal.IsCriticalEvent(
                operation, SafeString(ev["status"]),
                SafeString(ev["severity"]));
            ev["fingerprint"] = Fingerprint(ev, exception);
            ev["repeatCount"] = 1;
            return ev;
        }

        private static void CollectInnerExceptions(Exception parent,
            JArray inner, ref int omitted, int depth)
        {
            var aggregate = parent as AggregateException;
            IEnumerable<Exception> children = aggregate != null
                ? (IEnumerable<Exception>)aggregate.InnerExceptions
                : parent.InnerException != null
                    ? new[] { parent.InnerException }
                    : new Exception[0];
            foreach (Exception ex in children)
            {
                if (inner.Count >= 10 || depth >= 5)
                {
                    omitted++;
                    continue;
                }
                // mon1707d26: inner 500/160 caps silent.
                var innerEv = new JObject
                {
                    ["hresult"] = ex.HResult,
                    ["hresultHex"] = "0x" + ex.HResult.ToString("X8", CultureInfo.InvariantCulture)
                };
                CleanTextStamped(innerEv, "errorType",
                    ex.GetType().FullName, 160);
                CleanTextStamped(innerEv, "message",
                    ex.Message, 500);
                inner.Add(innerEv);
                CollectInnerExceptions(ex, inner, ref omitted,
                    depth + 1);
            }
        }

        private static bool Persist(JObject ev, JObject environment)
        {
            bool ignoredStored;
            return PersistBatch(new List<JObject> { ev }, environment,
                true, true, true, out ignoredStored);
        }

        /// <summary>Caller holds Gate. A batch may coalesce in
        /// the deferred lane when every event is info, or a
        /// warning whose fingerprint is already persisted: the
        /// first occurrence is on disk synchronously, a repeat
        /// only moves repeatCount/lastSeen, and rewriting the
        /// whole document per repeat made each no-progress
        /// gateway round (activity "incomplete" warning) cost
        /// seconds on a large document (CI round 18). Error and
        /// fatal always persist synchronously; deferred repeats
        /// flush on the deferred timer, the next synchronous
        /// persist, FlushPending, export and shutdown, exactly
        /// like deferred info. Dual/shadow recorders already
        /// took the event before deferral.</summary>
        private static bool IsDeferrableBatch(IList<JObject> batch,
            JObject environment)
        {
            if (environment != null || batch == null ||
                batch.Count == 0) return false;
            foreach (JObject ev in batch)
            {
                string severity = (string)ev["severity"];
                if (severity == "info") continue;
                if (severity != "warning") return false;
                // Audit findings (checkId) are low-frequency and
                // read back immediately by the audit summary;
                // they keep synchronous persist.
                if (ev["checkId"] != null) return false;
                string fp = SafeString(ev["fingerprint"]);
                if (string.IsNullOrEmpty(fp) ||
                    !_knownFingerprints.Contains(fp))
                    return false;
            }
            return true;
        }

        /// <summary>Caller holds Gate. (Re)build the fingerprint
        /// index when the events array identity or count changes
        /// (trims/imports change the count; appends maintain it
        /// incrementally).</summary>
        private static void EnsureFingerprintIndexLocked(JArray events)
        {
            if (object.ReferenceEquals(_fingerprintIndexEvents,
                    events) &&
                _fingerprintIndexCount == events.Count) return;
            _fingerprintIndex.Clear();
            _knownFingerprints.Clear();
            if (events != null)
                foreach (JToken token in events)
                {
                    var ev = token as JObject;
                    if (ev == null) continue;
                    string fp = SafeString(ev["fingerprint"]);
                    if (string.IsNullOrEmpty(fp)) continue;
                    _knownFingerprints.Add(fp);
                    List<JObject> candidates;
                    if (!_fingerprintIndex.TryGetValue(fp,
                            out candidates))
                    {
                        candidates = new List<JObject>();
                        _fingerprintIndex[fp] = candidates;
                    }
                    candidates.Add(ev);
                }
            _fingerprintIndexEvents = events;
            _fingerprintIndexCount = events == null ? -1 : events.Count;
        }

        private static void InvalidateFingerprintIndexLocked()
        {
            _fingerprintIndex.Clear();
            _knownFingerprints.Clear();
            _fingerprintIndexEvents = null;
            _fingerprintIndexCount = -1;
        }

        // Order-only invalidation (in-place seq sort): candidate
        // lists would be stale newest-first, but the persisted
        // fingerprint set is unchanged, so warning repeats must
        // keep coalescing (round 18).
        private static void InvalidateFingerprintOrderLocked()
        {
            _fingerprintIndex.Clear();
            _fingerprintIndexEvents = null;
            _fingerprintIndexCount = -1;
        }

        /// <summary>Caller holds Gate. Queue info events for one coalesced
        /// rewrite; bounded, oldest dropped (and counted) past the cap so a
        /// milestone flood cannot grow memory inside Office.</summary>
        private static bool DeferInfoLocked(IList<JObject> batch, JObject environment)
        {
            foreach (JObject ev in batch)
                DeferredInfo.Add((JObject)ev.DeepClone());
            // One-pass trim: RemoveAt(0) per victim shifted
            // the whole list each time — at the build-session
            // cap (50,000) an info flood paid a 50k-pointer
            // memmove per event under Gate, stalling every
            // other recorder on the UI thread (same O(n^2)
            // the shadow trim already fixed).
            int deferredCap = InBuildSession
                ? BuildSessionMaxEvents
                : MaxDeferredInfoEvents;
            bool deferredDropped =
                DeferredInfo.Count > deferredCap;
            if (deferredDropped)
            {
                int excess = DeferredInfo.Count - deferredCap;
                DeferredInfo.RemoveRange(0, excess);
                _droppedDeferredInfo = (int)Math.Min(
                    int.MaxValue,
                    (long)_droppedDeferredInfo + excess);
                _lastDroppedDeferredInfoTs =
                    FormatUtc(MonotonicUtcNow());
            }
            if (deferredDropped)
                NoteDropCountersChangedLocked(false);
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
                        DateTime now = MonotonicUtcNow();
                        if (DeferredInfo.Count > 0 &&
                            !DeferredFlushDue(_firstDeferredUtc,
                                _lastDeferredUtc, now))
                        {
                            double quietMs = (now -
                                _lastDeferredUtc).TotalMilliseconds;
                            double ageMs = (now -
                                _firstDeferredUtc).TotalMilliseconds;
                            double wait = Math.Min(
                                DeferredInfoFlushDelayMs - quietMs,
                                DeferredInfoMaxAgeMs - ageMs);
                            try
                            {
                                _deferredTimer.Change(
                                    Math.Max(1, (int)wait + 1),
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

        /// <summary>Flush when quiet for the debounce delay OR
        /// the oldest deferred event reaches the max age
        /// (mon1407 starvation cap).</summary>
        internal static bool DeferredFlushDue(DateTime firstUtc,
            DateTime lastUtc, DateTime nowUtc)
        {
            if (firstUtc != DateTime.MinValue &&
                (nowUtc - firstUtc).TotalMilliseconds >=
                    DeferredInfoMaxAgeMs)
                return true;
            return (nowUtc - lastUtc).TotalMilliseconds >=
                DeferredInfoFlushDelayMs;
        }

        /// <summary>Caller holds Gate. Append the deferred info batch
        /// (record order) to events. Deferred info coexisting with
        /// queued pending batches is NEWER than them (a synchronous
        /// persist takes deferred info into its own batch before it
        /// can queue), so drains append pending first, then deferred,
        /// then the new batch. The deferred environment likewise
        /// overwrites a drained pending environment; callers keep a
        /// newer batch environment ahead of both.</summary>
        private static void TakeDeferredLocked(List<JObject> events,
            ref JObject environment)
        {
            if (DeferredInfo.Count == 0 && _deferredEnvironment == null) return;
            events.AddRange(DeferredInfo);
            DeferredInfo.Clear();
            _firstDeferredUtc = DateTime.MinValue;
            if (_deferredEnvironment != null)
                environment = _deferredEnvironment;
            _deferredEnvironment = null;
        }

        /// <summary>Caller holds Gate. Append queued retry batches in
        /// queue order; later batch environments win.</summary>
        private static void TakePendingLocked(List<JObject> events,
            ref JObject environment)
        {
            foreach (PendingBatch item in Pending)
            {
                events.AddRange(item.Events);
                if (item.Environment != null)
                    environment = item.Environment;
            }
            Pending.Clear();
        }

        /// <summary>Persist a batch in one cross-process critical section and
        /// one document rewrite. Info-only batches are coalesced (see
        /// DeferredInfo) unless queueOnFailure is false (an explicit flush).
        /// On mutex timeout or write failure the batch is queued for
        /// background retry instead of dropped (returning true: recorded,
        /// persistence pending — see FlushPending).</summary>
        private static bool PersistBatch(IList<JObject> batch, JObject environment,
            bool queueOnFailure, bool drainQueues,
            bool deferInfo, out bool stored)
        {
            // mon0337: queued/deferred is recorded, NOT stored;
            // callers claiming persistence must see the split.
            stored = false;
            if (batch == null || batch.Count == 0)
            { stored = true; return true; }
            // Dual monitors (integration lane): both independent
            // second recorders take every accepted event NOW,
            // before deferral/dedupe/trim or a failed rewrite
            // can lose it. Shadow has no dedupe, so it records
            // only on the new-batch path (drainQueues); dual
            // dedupes by id, so flush retries re-record safely.
            if (drainQueues)
            {
                // Lane D: spool FIRST, live, before deferral,
                // dedupe, trim or a failed rewrite can lose the
                // event. Flush retries (drainQueues=false) do not
                // re-spool: the event was spooled on acceptance.
                foreach (JObject ev in batch)
                    SpoolEvent(ev);
                try { ShadowMonitor.RecordBatch(batch); }
                catch { }
            }
            foreach (JObject ev in batch)
            {
                try { DualMonitor.Record(ev); } catch { }
            }
            if (deferInfo && queueOnFailure)
            {
                // Round 18: repeated warnings coalesce in the
                // deferred lane like info (see IsDeferrableBatch);
                // _knownFingerprints is Gate-guarded state.
                lock (Gate)
                {
                    if (IsDeferrableBatch(batch, environment))
                        return DeferInfoLocked(batch, environment);
                }
            }
            lock (Gate)
            {
                if (drainQueues)
                {
                    // A synchronous persist carries everything older
                    // that is not on disk yet ahead of itself, in
                    // record order: queued retries, then deferred
                    // info, then this batch, in ONE rewrite. Writing
                    // only the new batch let it land before older
                    // queued evidence, which then arrived out of
                    // order on the next flush. FlushPending passes
                    // drainQueues=false: its batch already is the
                    // drained snapshot, and arrivals during the
                    // attempt are newer and must stay behind it.
                    var merged = new List<JObject>();
                    JObject drainedEnvironment = null;
                    TakePendingLocked(merged, ref drainedEnvironment);
                    TakeDeferredLocked(merged, ref drainedEnvironment);
                    merged.AddRange(batch);
                    if (environment == null)
                        environment = drainedEnvironment;
                    batch = merged;
                }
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
                        if (SimulateMutexFailureForTests)
                            throw new UnauthorizedAccessException(
                                "simulated mutex failure");
                        mutex = new Mutex(false, "Local\\OMNIX-BugMonitor-" + StableHash(LogsDir));
                        try { acquired = mutex.WaitOne(750); }
                        catch (AbandonedMutexException) { acquired = true; }
                    }
                    catch (PlatformNotSupportedException)
                    {
                        // No named mutexes on this platform: the
                        // in-process Gate is the only guard available.
                        if (mutex != null)
                        {
                            try { mutex.Dispose(); } catch { }
                            mutex = null;
                        }
                    }
                    catch
                    {
                        // Fail CLOSED: any other mutex failure (access
                        // denied, handle exhaustion, ...) used to fall
                        // through to an unguarded read-modify-write
                        // racing another Office host, losing whichever
                        // document write landed first. Queue for the
                        // retry timer/flush instead.
                        return queueOnFailure &&
                            EnqueuePendingLocked(batch, environment);
                    }
                    if (mutex != null && !acquired)
                        return queueOnFailure && EnqueuePendingLocked(batch, environment);
                    if (acquired) CleanupOrphanTmpLocked();
                    else PruneStaleTempFilesLocked();

                    long priorBytes = 0;
                    try
                    {
                        var prior = new FileInfo(BugFilePath);
                        if (prior.Exists) priorBytes = prior.Length;
                    }
                    catch { }
                    bool transientReadFailure;
                    JObject doc = ReadDocumentCachedLocked(
                        out transientReadFailure);
                    if (transientReadFailure)
                    {
                        // The history file exists but could not be
                        // read (sharing/AV lock): writing a fresh
                        // document over it would destroy the history
                        // the user is meant to send. Queue and retry.
                        RestoreMergeWatermarksLocked(marks);
                        return queueOnFailure &&
                            EnqueuePendingLocked(batch, environment);
                    }
                    bool docExisted = doc != null;
                    if (doc == null) doc = NewDocument();
                    if (environment != null) doc["environment"] = environment.DeepClone();
                    var events = doc["events"] as JArray;
                    if (events == null) { events = new JArray(); doc["events"] = events; }
                    // mon0407: verify the tamper-evidence chain
                    // BEFORE appending/merging. A chain already
                    // broken on disk must never be re-sealed over
                    // by a legitimate persist (that would heal
                    // the evidence of editing); SealChain keeps
                    // the broken marker and only seals new tail
                    // events. Legacy unsealed events are tracked
                    // by reference so the sealed-legacy count is
                    // exact after trim/dedupe.
                    JObject priorChain = VerifyChain(events, doc);
                    var legacyRefs = new HashSet<JObject>();
                    if (SafeString(priorChain["status"]) ==
                            "unsealed_legacy")
                        foreach (JToken t in events)
                            if (t is JObject) legacyRefs.Add((JObject)t);
                    // mon0507: sealing a pre-docSeal document on
                    // first persist cannot retroactively prove
                    // its counters/marker; mark that honestly,
                    // like chainLegacySealed does for events.
                    if (docExisted &&
                        SafeString(priorChain["docSeal"]) ==
                            "absent_legacy" &&
                        !SafeBool(doc["chainLegacyDocSealed"]))
                        doc["chainLegacyDocSealed"] = true;
                    StampRecoveryCountersLocked(doc);
                    if (_pendingCorruptBackups > 0 &&
                        _pendingCorruptDir == LogsDir)
                        doc["corruptRecovery"] = new JObject
                        {
                            ["backups"] = _pendingCorruptBackups,
                            ["detectedUtc"] = UtcNow(),
                            ["noteEn"] = "A previous bug file was " +
                                "corrupt or oversized and was " +
                                "quarantined aside; this document " +
                                "starts after that recovery."
                        };

                    // Document chronology under the cross-process
                    // mutex: an event built earlier (deferred info,
                    // another host) must not land after a later
                    // timestamp and make the file read backwards.
                    // Clamped events carry clockSkewMs (negative =
                    // how far behind the document floor they were).
                    DateTime floorUtc;
                    bool haveFloor = TryLastEventUtc(events, out floorUtc);
                    // Future floor capped (integration
                    // mon2037): one +2h event froze every
                    // later event at that future stamp.
                    if (haveFloor)
                    {
                        DateTime cap = MonotonicUtcNow()
                            .AddMinutes(2);
                        if (floorUtc > cap) floorUtc = cap;
                    }
                    foreach (JObject ev in batch)
                    {
                        DateTime evUtc;
                        if (!TryParseUtc(SafeString(ev["tsUtc"]),
                                out evUtc))
                            continue;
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
                        if (AppendEventLocked(events, ev) == 1) dedupedNow++;
                    if (dedupedNow > 0)
                    {
                        long dedupedTotal =
                            (long)SafeInt(doc["dedupedEvents"], 0) +
                            dedupedNow;
                        doc["dedupedEvents"] = dedupedTotal > int.MaxValue
                            ? int.MaxValue : (int)dedupedTotal;
                        _dedupedEventsSession = (int)Math.Min(
                            int.MaxValue,
                            (long)_dedupedEventsSession + dedupedNow);
                    }
                    if (dedupedNow > 0)
                        BumpDropped(doc, "deduped_repeat", dedupedNow);
                    MergeSessionDroppedLocked(doc);
                    SanitizeDocumentBloatLocked(doc);
                    // Same-session disk order strictly by
                    // seq (integration mon0107).
                    {
                        string session0 = null;
                        bool sameSession = events.Count > 1;
                        foreach (JToken token in events)
                        {
                            var e0 = token as JObject;
                            string s0 = e0 == null ? null
                                : SafeString(e0["sessionId"]);
                            if (s0 == null) { sameSession = false; break; }
                            if (session0 == null) session0 = s0;
                            else if (session0 != s0)
                            { sameSession = false; break; }
                        }
                        if (sameSession)
                        {
                            var sorted = new List<JObject>();
                            foreach (JToken token in events)
                                sorted.Add((JObject)token);
                            sorted.Sort(delegate(JObject a,
                                JObject b)
                            {
                                return SafeLong(a["seq"], 0)
                                    .CompareTo(SafeLong(
                                        b["seq"], 0));
                            });
                            events.Clear();
                            foreach (JObject e0 in sorted)
                                events.Add(e0);
                            // Same count, new order: candidate
                            // lists would be stale newest-first.
                            InvalidateFingerprintOrderLocked();
                        }
                    }
                    Trim(doc, priorBytes, batch, environment);
                    {
                        long totalAfterTrim = 0;
                        var reasonsAfterTrim =
                            doc["droppedByReason"] as JObject;
                        if (reasonsAfterTrim != null)
                            foreach (JProperty prop in
                                     reasonsAfterTrim
                                         .Properties())
                            {
                                if (prop.Name ==
                                        "critical_evicted" ||
                                    prop.Name ==
                                        "deduped_repeat")
                                    continue;
                                totalAfterTrim += Math.Max(0,
                                    SafeLong(prop.Value, 0));
                            }
                        doc["droppedTotal"] = totalAfterTrim;
                    }
                    SealChain(events, doc, priorChain, legacyRefs);
                    // Refresh stamp on every persist: an existing bug
                    // file must never keep a stale/missing buildStamp.
                    doc["buildStamp"] = BuildStamp();
                    doc["appVersion"] = "v0.4";
                    DateTime updatedUtc = MonotonicUtcNow();
                    // Never stamp the document updated before its
                    // newest event (future floor from another host).
                    if (haveFloor && floorUtc > updatedUtc)
                        updatedUtc = floorUtc;
                    doc["updatedUtc"] = FormatUtc(updatedUtc);
                    doc["updatedLocal"] = FormatLocal(updatedUtc);
                    RefreshSummaryAndSeal(events, doc, priorChain);
                    // Serialize once (indented, the written form). The
                    // byte cap was defined on the compact form, and
                    // indented >= compact, so an indented document under
                    // the cap needs no second serialization; only an
                    // over-cap document pays the compact check, and only
                    // a genuinely over-cap one drops oldest events.
                    string serialized = doc.ToString(Formatting.Indented);
                    while (events.Count > 1 &&
                           Encoding.UTF8.GetByteCount(serialized) >
                               EffectiveMaxDocumentBytes &&
                           Encoding.UTF8.GetByteCount(
                               doc.ToString(Formatting.None)) >
                               EffectiveMaxDocumentBytes)
                    {
                        int drop = Math.Max(1, events.Count / 10);
                        int dropped = SafeInt(doc["droppedEvents"], 0);
                        for (int i = 0; i < drop && events.Count > 1; i++)
                        {
                            bool critical = RemoveTrimVictim(
                                events, doc, "byte_cap");
                            dropped = (int)Math.Min(int.MaxValue, (long)dropped + 1);
                            // Critical evidence: evict one, then
                            // re-measure before evicting more.
                            if (critical) break;
                        }
                        doc["droppedEvents"] = dropped;
                        SealChain(events, doc, priorChain, legacyRefs);
                        RefreshSummaryAndSeal(events, doc,
                            priorChain);
                        serialized = doc.ToString(Formatting.Indented);
                    }
                    if (WriteDocumentLocked(serialized))
                    {
                        CacheDocLocked(doc, serialized);
                        _pendingCorruptRecoveries = 0;
                        _pendingFutureSchema = 0;
                        _pendingFutureSchemaEvents = 0;
                        _pendingOrphanTmp = 0;
                        _pendingCorruptBackups = 0;
                        _pendingCorruptBackupsPruned = 0;
                    _pendingCorruptDir = null;
                        _pendingCorruptDir = null;
                        stored = true;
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
            switch (NormalizeSeverity(severity))
            {
                case "fatal": return 4;
                case "error": return 3;
                case "warning": return 2;
                case "info": return 1;
                default: return 0;
            }
        }

        /// <summary>Caller holds Gate and the cross-process mutex.</summary>
        // 0 = appended, 1 = deduped repeat, 2 = snapshot already
        // imported (not a repeat failure: counting it inflated
        // dedupedEvents/deduped_repeat on every self-check).
        private static int AppendEventLocked(JArray events, JObject ev)
        {
            string operation = SafeString(ev["operation"]);
            // mon0337: empty fingerprint matched empty fingerprint
            // (null == null), absorbing unrelated legacy events.
            string evFingerprint = SafeString(ev["fingerprint"]);
            bool snapshotImport = operation == "install_events_import" ||
                operation == "pre_managed_evidence";
            // Dedupe a repeating failure instead of flooding the file.
            JObject last = null;
            JObject escalation = null;
            // mon2307: full scan (bounded by MaxEvents): the
            // last-50 window split a repeat after 51 other events
            // into a second event with its own repeatCount.
            // Round 18: the fingerprint index narrows that scan
            // to same-fingerprint candidates, newest first, with
            // every filter below unchanged.
            EnsureFingerprintIndexLocked(events);
            List<JObject> fpCandidates = null;
            if (!string.IsNullOrEmpty(evFingerprint))
                _fingerprintIndex.TryGetValue(evFingerprint,
                    out fpCandidates);
            for (int i = fpCandidates == null ? -1
                     : fpCandidates.Count - 1; i >= 0; i--)
            {
                var candidate = fpCandidates[i];
                if (candidate == null ||
                    string.IsNullOrEmpty(evFingerprint) ||
                    !string.Equals(
                        SafeString(candidate["fingerprint"]),
                        evFingerprint,
                        StringComparison.Ordinal))
                    continue;
                if (snapshotImport) { last = candidate; break; }
                // Info dedupe is per-trace (audit findings
                // excepted: they recur across traces by
                // design): stopping at the last fingerprint
                // match (another trace) inserted a duplicate
                // instead of merging into the earlier
                // same-trace event (integration mon0337).
                if (NormalizeSeverity(
                        SafeString(ev["severity"])) == "info" &&
                    ev["checkId"] == null &&
                    SafeString(candidate["traceId"]) !=
                        SafeString(ev["traceId"]))
                    continue;
                // mon0407: a repeat in a NEW session merged into
                // the old event, pairing old sessionId/seq with
                // new traceId/lastSeq — correlation pointing at
                // no real occurrence. Session is identity.
                string candidateSession =
                    SafeString(candidate["sessionId"]);
                string evSession = SafeString(ev["sessionId"]);
                if (!string.IsNullOrEmpty(candidateSession) &&
                    !string.IsNullOrEmpty(evSession) &&
                    candidateSession != evSession)
                    continue;
                // mon0407: cumulative phaseElapsedMs heartbeats
                // are a per-trace series; merging trace B into
                // trace A's event destroyed the series and the
                // summary undercounted the wait. Distinct traces
                // stay distinct events (summary sums per trace).
                if (ev["phaseElapsedMs"] != null &&
                    candidate["phaseElapsedMs"] != null)
                {
                    string candidateTrace =
                        SafeString(candidate["traceId"]);
                    string evTraceId = SafeString(ev["traceId"]);
                    if (!string.IsNullOrEmpty(candidateTrace) &&
                        !string.IsNullOrEmpty(evTraceId) &&
                        candidateTrace != "no-trace" &&
                        evTraceId != "no-trace" &&
                        candidateTrace != evTraceId)
                        continue;
                }
                // Same fingerprint, different severity is an
                // ESCALATION (warning -> error/fatal), not a repeat:
                // merging it kept the old severity/count and the
                // escalation never appeared in bySeverity/lastFailure.
                // Keep scanning for a same-severity event to repeat
                // into; without one this lands as its own event.
                // mon0007: legacy "ERROR" severity never equalled
                // "error", splitting the repeat into a new event.
                if (string.Equals(
                        NormalizeSeverity(SafeString(candidate["severity"])),
                        NormalizeSeverity(SafeString(ev["severity"])),
                        StringComparison.Ordinal))
                { last = candidate; break; }
                // Escalation repeat (mon1107): merge into
                // the earlier event and upgrade it, rather
                // than a second event with frozen severity.
                if (escalation == null &&
                    SeverityRank(SafeString(ev["severity"])) >
                    SeverityRank(SafeString(
                        candidate["severity"])))
                    escalation = candidate;
            }
            if (last == null) last = escalation;
            if (last != null && snapshotImport)
            {
                // Already imported, but the repeat is real:
                // without repeatCount the dual comparator's
                // dedupe allowance stayed 0 and every export
                // after a second host's self-check disagreed
                // forever (integration mon0337). Return 2
                // still: a self-check re-import must not
                // inflate the deduped-events counter.
                long snapRepeats = (long)Math.Max(0,
                    SafeInt(last["repeatCount"], 1)) +
                    Math.Max(1, SafeInt(ev["repeatCount"], 1));
                last["repeatCount"] = snapRepeats >
                    int.MaxValue ? int.MaxValue
                    : (int)snapRepeats;
                last["lastRepeatTraceId"] =
                    SafeString(ev["traceId"]);
                last["lastRepeatSessionId"] =
                    SafeString(ev["sessionId"]);
                last["lastRepeatSeq"] = SafeLong(ev["seq"], 0);
                string importTs = SafeString(ev["tsUtc"]);
                if (importTs != null &&
                    (SafeString(last["lastSeenUtc"]) == null ||
                     string.CompareOrdinal(importTs,
                         SafeString(last["lastSeenUtc"])) > 0))
                    last["lastSeenUtc"] = importTs;
                return 2;
            }
            bool deduped = false;
            if (last != null &&
                (SafeString(ev["severity"]) == "error" ||
                 SafeString(ev["severity"]) == "warning" ||
                 SafeString(ev["severity"]) == "fatal" ||
                 // mon2307: info audit findings dedupe too (same
                 // checkId+evidence); other info stays per-event.
                 (SafeString(ev["severity"]) == "info" &&
                  SafeString(ev["operation"]) !=
                      "request_phase" &&
                  SafeString(ev["operation"]) != "activity" &&
                  SafeString(ev["operation"]) !=
                      "activity_display" &&
                  SafeString(ev["operation"]) !=
                      "request_start" &&
                  SafeString(ev["operation"]) !=
                      "request_complete" &&
                  SafeString(ev["operation"]) !=
                      "request_abort")))
            {
                // Fixed window from FIRST seen (tsUtc), measured
                // event-to-event: the old lastSeen-based window
                // slid on every repeat, so a failure recurring
                // every few minutes merged into one event forever,
                // its tsUtc/message/duration frozen at the first
                // occurrence. Event timestamps (not UtcNow) also
                // keep queued/deferred repeats deterministic.
                DateTime firstUtc = DateTime.MinValue;
                DateTime evUtc = DateTime.MinValue;
                bool haveAge = TryParseUtc(
                        SafeString(last["tsUtc"]), out firstUtc) &&
                    TryParseUtc(SafeString(ev["tsUtc"]), out evUtc);
                TimeSpan age = haveAge
                    ? evUtc - firstUtc
                    : TimeSpan.MaxValue;
                // Lower bound too: with the clock stepped backwards
                // age went negative and "< 10 min" merged repeats
                // indefinitely. Small negative (clamp/cross-process)
                // still dedupes; a real step back starts a new event.
                if (age >= TimeSpan.FromMinutes(-2) &&
                    age < TimeSpan.FromMinutes(10))
                {
                    last["repeatCount"] = (int)Math.Min(int.MaxValue,
                        (long)SafeInt(last["repeatCount"], 1) + 1);
                    if (SeverityRank(SafeString(ev["severity"])) >
                        SeverityRank(SafeString(last["severity"])))
                    {
                        last["severity"] = NormalizeSeverity(
                            SafeString(ev["severity"]));
                        if (SafeString(last["severity"]) == "error" ||
                            SafeString(last["severity"]) == "fatal")
                            last["critical"] = true;
                        last["buildStamp"] = ev["buildStamp"] != null
                            ? ev["buildStamp"].DeepClone()
                            : BuildStamp();
                    }
                    // Last-repeat identity (integration
                    // mon0337): correlation pointed at the
                    // first occurrence only.
                    last["lastRepeatTraceId"] =
                        SafeString(ev["traceId"]);
                    last["lastRepeatSessionId"] =
                        SafeString(ev["sessionId"]);
                    last["lastRepeatSeq"] =
                        SafeLong(ev["seq"], 0);
                    DateTime seenUtc = evUtc;
                    DateTime priorSeen;
                    if (TryParseUtc(
                            SafeString(last["lastSeenUtc"]),
                            out priorSeen) &&
                        priorSeen > seenUtc)
                        seenUtc = priorSeen;
                    last["lastSeenUtc"] = FormatUtc(seenUtc);
                    last["lastSeenLocal"] = FormatLocal(seenUtc);
                    // mon0337: merge froze first summary/detail; a
                    // repeat differing only in volatile counts
                    // kept showing stale values. Latest wins.
                    foreach (string field in new[]
                    {
                        "summary", "message", "detail", "explicit",
                        "continued",
                        // mon1537d26: latest evidence froze at
                        // the first occurrence for these.
                        "errorType", "hresult", "hresultHex",
                        "exceptionMessage", "stack",
                        "innerExceptions",
                        "innerExceptionsOmitted", "breadcrumbs",
                        "breadcrumbsOmitted",
                        "attempt", "stepIndex", "stepCount",
                        "checkCount", "activityId", "threadId",
                        "processId", "clockSkewMs",
                        "textFieldDropped",
                        // mon1637d26: non-identity structured
                        // particles froze at first occurrence.
                        "properties", "generation", "lines",
                        "rejections", "stepMs", "totalMs",
                        "click", "suppressedRepeats",
                        "checkKinds", "provenance"
                    })
                        // mon0707d27: fractional/garbage
                        // step/total ms overwrote the
                        // measured repeat evidence.
                        // mon0807d27: same verbatim class
                        // for every typed integral particle
                        // (attempt/stepIndex/stepCount/
                        // checkCount/activityId/threadId/
                        // processId/clockSkewMs/counts/
                        // hresult) and bool particle
                        // (explicit/continued): a
                        // fractional/garbage repeat keeps
                        // the measured value, an integral
                        // string/float repeat is stored
                        // normalized.
                        if (ev[field] != null &&
                            !((field == "stepMs" ||
                               field == "totalMs") &&
                              !IsValidMsToken(ev[field])))
                        {
                            long integralValue;
                            bool boolValue;
                            if (field == "explicit" ||
                                field == "continued")
                            {
                                if (TryBoolParticle(
                                        ev[field],
                                        out boolValue))
                                    last[field] = boolValue;
                            }
                            else if (field == "attempt" ||
                                field == "stepIndex" ||
                                field == "stepCount" ||
                                field == "checkCount" ||
                                field == "activityId" ||
                                field == "threadId" ||
                                field == "processId" ||
                                field == "clockSkewMs" ||
                                field == "properties" ||
                                field == "generation" ||
                                field == "lines" ||
                                field == "rejections" ||
                                field == "click" ||
                                field == "suppressedRepeats" ||
                                field ==
                                    "breadcrumbsOmitted" ||
                                field ==
                                    "innerExceptionsOmitted" ||
                                field == "hresult")
                            {
                                if (TryIntegralField(field,
                                        ev[field],
                                        out integralValue))
                                    last[field] =
                                        integralValue;
                            }
                            else
                                last[field] =
                                    ev[field].DeepClone();
                        }
                    // mon1007d27: generic suffix
                    // particles froze at the first
                    // occurrence in the merge; latest
                    // usable repeat wins, a fractional/
                    // garbage repeat keeps the measured
                    // value. Named particles keep their
                    // special merge rules above.
                    foreach (JProperty prop in
                             ev.Properties())
                    {
                        string kind =
                            GenericParticleKind(prop.Name);
                        if (kind == null ||
                            prop.Name == "repeatCount" ||
                            prop.Name ==
                                "auditRunIdsOmitted" ||
                            prop.Name == "durationMs" ||
                            prop.Name == "elapsedMs" ||
                            prop.Name == "waitMs" ||
                            prop.Name == "phaseElapsedMs" ||
                            prop.Name ==
                                "previousElapsedMs" ||
                            prop.Name == "stepMs" ||
                            prop.Name == "totalMs" ||
                            prop.Name == "clockSkewMs" ||
                            prop.Name ==
                                "successfulWrites" ||
                            prop.Name == "failedWrites" ||
                            prop.Name == "stepIndex" ||
                            prop.Name.EndsWith("Truncated",
                                StringComparison.Ordinal) ||
                            prop.Name.EndsWith("Capped",
                                StringComparison.Ordinal) ||
                            prop.Name.EndsWith("Chars",
                                StringComparison.Ordinal))
                            continue;
                        bool mergeBool;
                        long mergeLong;
                        if (kind == "bool")
                        {
                            if (TryBoolParticle(
                                    prop.Value,
                                    out mergeBool))
                                last[prop.Name] =
                                    mergeBool;
                        }
                        else if (TryIntegralField(
                                     prop.Name,
                                     prop.Value,
                                     out mergeLong))
                        {
                            if (kind == "ms" &&
                                mergeLong >
                                    MaxDurationMs)
                                last[prop.Name +
                                    "Capped"] = true;
                            last[prop.Name] =
                                kind == "ms"
                                    ? CapDurationMs(
                                        mergeLong)
                                    : mergeLong;
                        }
                    }
                    // mon0437d27: refreshed trail with no
                    // skip must not keep a stale omitted.
                    if (ev["breadcrumbs"] != null &&
                        ev["breadcrumbsOmitted"] == null)
                        last.Remove("breadcrumbsOmitted");
                    // Breadcrumbs are prior steps, never self:
                    // an escalation repeat's trail contains the
                    // earlier event it merges into (same id).
                    var lastCrumbs = last["breadcrumbs"] as JArray;
                    if (lastCrumbs != null)
                        for (int ci = lastCrumbs.Count - 1;
                             ci >= 0; ci--)
                        {
                            var crumb = lastCrumbs[ci] as JObject;
                            if (crumb != null &&
                                SafeString(crumb["id"]) != null &&
                                SafeString(crumb["id"]) ==
                                    SafeString(last["id"]))
                                lastCrumbs.RemoveAt(ci);
                        }
                    if (ev["seq"] != null)
                        last["lastSeq"] = ev["seq"].DeepClone();
                    // A repeat is newer evidence, not no evidence:
                    // keeping only the first occurrence froze the
                    // audit evidence/duration at the mildest value
                    // (slow op worsening stayed invisible).
                    if (ev["evidence"] != null)
                        last["evidence"] = ev["evidence"].DeepClone();
                    // mon2307: a repeat refreshes audit identity:
                    // keeping only run-1 auditRunId made the
                    // second (dual) audit run look missing.
                    foreach (string field in new[]
                    {
                        "titleFa", "titleEn", "fixHintFa", "fixHintEn",
                        "auditCategory", "capability", "skill"
                    })
                        if (ev[field] != null)
                            last[field] = ev[field].DeepClone();
                    string newRunId = SafeString(ev["auditRunId"]);
                    if (!string.IsNullOrEmpty(newRunId))
                    {
                        var runIds = last["auditRunIds"] as JArray;
                        if (runIds == null)
                        {
                            runIds = new JArray();
                            string priorRunId =
                                SafeString(last["auditRunId"]);
                            if (!string.IsNullOrEmpty(priorRunId))
                                runIds.Add(priorRunId);
                            last["auditRunIds"] = runIds;
                        }
                        bool seenRun = false;
                        foreach (JToken t in runIds)
                            if (SafeString(t) == newRunId)
                                seenRun = true;
                        if (!seenRun && runIds.Count < 32)
                            runIds.Add(newRunId);
                        else if (!seenRun)
                            // mon0007: run 33+ vanished silently.
                            last["auditRunIdsOmitted"] =
                                SafeInt(last["auditRunIdsOmitted"], 0) + 1;
                        last["auditRunId"] = newRunId;
                    }
                    // mon0737d27: fractional/garbage
                    // durationMs truncated/rounded into
                    // the max, over-cap stored uncapped.
                    long newDuration = IsValidMsToken(
                            ev["durationMs"])
                        ? SafeLong(ev["durationMs"], 0) : 0;
                    // Cumulative repeat duration (integration
                    // mon2007): durationMs keeps the max, but
                    // total time waited sums every occurrence.
                    long priorRepeatTotal = last["repeatDurationMs"]
                            != null
                        ? Math.Max(0, SafeLong(
                            last["repeatDurationMs"], 0))
                        : CapDurationMs(SafeLong(
                            last["durationMs"], 0));
                    last["repeatDurationMs"] = AddSaturating(
                        priorRepeatTotal,
                        CapDurationMs(newDuration));
                    long evMaxRepeat = Math.Max(
                        CapDurationMs(newDuration),
                        CapDurationMs(SafeLong(
                            ev["maxRepeatDurationMs"], 0)));
                    if (evMaxRepeat > SafeLong(
                            last["maxRepeatDurationMs"], 0))
                        last["maxRepeatDurationMs"] =
                            evMaxRepeat;
                    if (newDuration > SafeLong(last["durationMs"], 0))
                    {
                        if (newDuration > MaxDurationMs)
                            last["durationMsCapped"] = true;
                        last["durationMs"] =
                            CapDurationMs(newDuration);
                    }
                    // mon2207d26: elapsedMs froze at the
                    // first repeat while durationMs took
                    // the max; journal elapsedMs equals
                    // durationMs per particle.
                    if (IsValidMsToken(ev["elapsedMs"]))
                        last["elapsedMs"] =
                            SafeLong(last["durationMs"], 0);
                    // mon0007: waitMs froze at the first repeat,
                    // so summary wait totals lost every later
                    // wait; repeats accumulate like the summary
                    // sums distinct events. Latest trace wins so
                    // correlation points at the newest evidence.
                    // mon0737d27: verbatim copy let a
                    // fractional/garbage repeat overwrite
                    // the measured cumulative wait and an
                    // over-cap repeat stay uncapped (its
                    // capped stamp never propagated).
                    if (IsValidMsToken(ev["phaseElapsedMs"]))
                    {
                        long phaseValue = SafeLong(
                            ev["phaseElapsedMs"], 0);
                        if (phaseValue > MaxDurationMs)
                            last["phaseElapsedMsCapped"] =
                                true;
                        last["phaseElapsedMs"] =
                            CapDurationMs(phaseValue);
                    }
                    if (IsValidMsToken(ev["waitMs"]))
                    {
                        // mon0307: phaseElapsedMs is cumulative
                        // since phase start; summing heartbeats of
                        // one trace (10s+20s) invented a 30s wait.
                        // Distinct/no-trace repeats still sum.
                        string evTrace = SafeString(ev["traceId"]);
                        bool cumulative =
                            IsValidMsToken(
                                ev["phaseElapsedMs"]) &&
                            !string.IsNullOrEmpty(evTrace) &&
                            evTrace != "no-trace" &&
                            evTrace == SafeString(last["traceId"]);
                        last["waitMs"] = cumulative
                            ? Math.Max(SafeLong(last["waitMs"], 0),
                                Math.Max(0, SafeLong(ev["waitMs"], 0)))
                            : AddSaturating(
                                SafeLong(last["waitMs"], 0),
                                Math.Max(0, SafeLong(ev["waitMs"], 0)));
                    }
                    // mon1537d26: a repeat transition's
                    // completed wait vanished (previousElapsedMs
                    // froze at the first); completed waits
                    // accumulate like waitMs repeats.
                    if (IsValidMsToken(
                            ev["previousElapsedMs"]))
                        last["previousElapsedMs"] =
                            AddSaturating(
                                Math.Max(0, SafeLong(
                                    last["previousElapsedMs"], 0)),
                                Math.Max(0, SafeLong(
                                    ev["previousElapsedMs"], 0)));
                    if (SafeBool(ev["durationMsCapped"]))
                        last["durationMsCapped"] = true;
                    if (SafeBool(ev["waitMsCapped"]))
                        last["waitMsCapped"] = true;
                    if (SafeBool(ev["phaseElapsedMsCapped"]))
                        last["phaseElapsedMsCapped"] = true;
                    if (SafeBool(ev["previousElapsedMsCapped"]))
                        last["previousElapsedMsCapped"] = true;
                    // mon0237: write evidence kept the first
                    // (mild) repeat; a worse repeat (more failed
                    // writes, unverified) merged invisibly. Keep
                    // the worse evidence, like duration/wait.
                    // mon0807d27: fractional writes were
                    // truncated/rounded into the worse-
                    // evidence merge (5.5 successful
                    // became the new minimum 6); only a
                    // usable integral repeat merges.
                    long writesValue;
                    if (TryIntegralField("failedWrites",
                            ev["failedWrites"],
                            out writesValue))
                        last["failedWrites"] = Math.Max(
                            SafeLong(last["failedWrites"], 0),
                            writesValue);
                    if (TryIntegralField("successfulWrites",
                            ev["successfulWrites"],
                            out writesValue))
                        last["successfulWrites"] =
                            last["successfulWrites"] == null
                                ? writesValue
                                : Math.Min(
                                    SafeLong(last["successfulWrites"], 0),
                                    writesValue);
                    bool verifiedValue;
                    if (TryBoolParticle(ev["verified"],
                            out verifiedValue) &&
                        !verifiedValue)
                        last["verified"] = false;
                    else if (last["verified"] == null &&
                        TryBoolParticle(ev["verified"],
                            out verifiedValue))
                        last["verified"] = verifiedValue;
                    string newTrace = SafeString(ev["traceId"]);
                    if (!string.IsNullOrEmpty(newTrace) &&
                        newTrace != "no-trace")
                        last["traceId"] = newTrace;
                    // mon1407: sessionId froze at the first (or
                    // legacy absent) value beside the refreshed
                    // traceId, misattributing the merged event.
                    string newSession = SafeString(ev["sessionId"]);
                    if (!string.IsNullOrEmpty(newSession))
                        last["sessionId"] = newSession;
                    // mon1407: truncation particles froze at the
                    // first occurrence beside the latest detail:
                    // a truncated repeat never counted, and a
                    // short repeat kept stale detailTruncated.
                    // truncated is sticky (worse evidence, like
                    // verified); char counts follow the larger
                    // original; detail* describe the stored
                    // (latest) detail, including removal.
                    if (SafeBool(ev["truncated"]) ||
                        SafeBool(last["truncated"]))
                    {
                        last["truncated"] = true;
                        long originalValue;
                        if (TryIntegralField(
                                "originalChars",
                                ev["originalChars"],
                                out originalValue) &&
                            originalValue >=
                            SafeLong(last["originalChars"], 0))
                        {
                            last["originalChars"] =
                                originalValue;
                            long recordedValue;
                            if (TryIntegralField(
                                    "recordedChars",
                                    ev["recordedChars"],
                                    out recordedValue))
                                last["recordedChars"] =
                                    recordedValue;
                        }
                    }
                    foreach (string field in new[]
                    {
                        "detailTruncated", "detailChars",
                        "summaryTruncated", "summaryChars",
                        "messageTruncated", "messageChars",
                        "evidenceTruncated", "evidenceChars",
                        "modelTruncated", "modelChars",
                        "errorTypeTruncated", "errorTypeChars",
                        "exceptionMessageTruncated",
                        "exceptionMessageChars",
                        "stackTruncated", "stackChars",
                        "titleFaTruncated", "titleFaChars",
                        "titleEnTruncated", "titleEnChars",
                        "fixHintFaTruncated", "fixHintFaChars",
                        "fixHintEnTruncated", "fixHintEnChars",
                        // mon1737d26: identity particles
                        // follow the latest occurrence too.
                        "operationTruncated", "operationChars",
                        "categoryTruncated", "categoryChars",
                        "statusTruncated", "statusChars",
                        "traceIdTruncated", "traceIdChars",
                        "hostTruncated", "hostChars",
                        "officeVersionTruncated",
                        "officeVersionChars",
                        "checkIdTruncated", "checkIdChars",
                        "auditCategoryTruncated",
                        "auditCategoryChars",
                        "capabilityTruncated",
                        "capabilityChars",
                        "skillTruncated", "skillChars",
                        "providerTruncated", "providerChars",
                        "whyNoValidAnswerTruncated",
                        "whyNoValidAnswerChars",
                        "toolTruncated", "toolChars",
                        "modeTruncated", "modeChars",
                        "waitingForTruncated",
                        "waitingForChars",
                        // mon1807d26: structured-token
                        // stamps froze at first occurrence.
                        "stageTruncated", "stageChars",
                        "sheetTruncated", "sheetChars",
                        "rangeTruncated", "rangeChars",
                        "propertyTruncated", "propertyChars",
                        "rootCauseTruncated", "rootCauseChars",
                        "phaseTruncated", "phaseChars",
                        "stepTruncated", "stepChars",
                        "targetTruncated", "targetChars",
                        "exceptionTypeTruncated", "exceptionTypeChars",
                        "valueKindTruncated", "valueKindChars",
                        "expectedTruncated", "expectedChars",
                        "observedTruncated", "observedChars",
                        "beforeTruncated", "beforeChars",
                        "kindTruncated", "kindChars",
                        "transitionTruncated", "transitionChars",
                        "fromStateTruncated", "fromStateChars",
                        "toStateTruncated", "toStateChars",
                        "stepIdTruncated", "stepIdChars",
                        "checkKindTruncated", "checkKindChars",
                        "checkKindsTruncated", "checkKindsChars",
                        "provenanceTruncated", "provenanceChars",
                        "aspectTruncated", "aspectChars",
                        "surfaceTruncated", "surfaceChars",
                        "reasonTruncated", "reasonChars",
                        "versionTruncated", "versionChars",
                        "previousPhaseTruncated", "previousPhaseChars",
                        "auditRunIdTruncated", "auditRunIdChars",
                        // mon2107d26: value stamps froze
                        // at first occurrence.
                        "valueTruncated", "valueChars"
                    })
                    {
                        // mon0807d27: fractional *Chars /
                        // bool stamps overwrote the
                        // measured stamp verbatim; an
                        // unusable repeat keeps it, an
                        // absent stamp still removes
                        // (latest detail has none).
                        if (ev[field] == null)
                            last.Remove(field);
                        else if (field.EndsWith("Chars",
                                StringComparison.Ordinal))
                        {
                            long charsValue;
                            if (TryIntegralField(field,
                                    ev[field],
                                    out charsValue))
                                last[field] = charsValue;
                        }
                        else
                        {
                            bool stampValue;
                            if (TryBoolParticle(ev[field],
                                    out stampValue))
                                last[field] = stampValue;
                        }
                    }
                    deduped = true;
                }
            }
            if (!deduped)
            {
                ev["lastSeenUtc"] = ev["tsUtc"];
                // mon0707d27: verbatim copy stored an
                // untrusted tsLocal as lastSeenLocal.
                ev["lastSeenLocal"] = CleanLocalStamp(
                    ev["tsLocal"],
                    SafeString(ev["tsUtc"]));
                var storedClone = (JObject)ev.DeepClone();
                events.Add(storedClone);
                if (!string.IsNullOrEmpty(evFingerprint) &&
                    object.ReferenceEquals(
                        _fingerprintIndexEvents, events))
                {
                    _knownFingerprints.Add(evFingerprint);
                    List<JObject> candidates;
                    if (!_fingerprintIndex.TryGetValue(
                            evFingerprint, out candidates))
                    {
                        candidates = new List<JObject>();
                        _fingerprintIndex[evFingerprint] =
                            candidates;
                    }
                    candidates.Add(storedClone);
                    _fingerprintIndexCount = events.Count;
                }
            }
            return deduped ? 1 : 0;
        }

        /// <summary>Caller holds Gate. Arm the retry timer only if
        /// it is not already counting down: re-arming on every
        /// enqueue pushed the retry out by a full interval each
        /// time, so a steady stream of failures during contention
        /// starved the retry indefinitely.</summary>
        private static void ArmPendingTimerLocked()
        {
            if (_pendingTimerArmed) return;
            if (_pendingTimer == null)
                _pendingTimer = new Timer(delegate
                {
                    lock (Gate) _pendingTimerArmed = false;
                    FlushPending();
                }, null, Timeout.Infinite, Timeout.Infinite);
            try
            {
                _pendingTimer.Change(5000, Timeout.Infinite);
                _pendingTimerArmed = true;
                _pendingTimerArmCount++;
            }
            catch { _pendingTimerArmed = false; }
        }

        /// <summary>Caller holds Gate.</summary>
        private static void DisarmPendingTimerLocked()
        {
            _pendingTimerArmed = false;
            if (_pendingTimer != null)
            {
                try
                {
                    _pendingTimer.Change(Timeout.Infinite,
                        Timeout.Infinite);
                }
                catch { }
            }
        }

        /// <summary>Caller holds Gate.</summary>
        private static PendingBatch CopyPendingBatch(
            IList<JObject> batch, JObject environment)
        {
            var copies = new List<JObject>();
            foreach (JObject ev in batch)
                copies.Add((JObject)ev.DeepClone());
            return new PendingBatch
            {
                Events = copies,
                Environment = environment == null ? null
                    : (JObject)environment.DeepClone()
            };
        }

        /// <summary>Caller holds Gate. Cap total pending EVENTS
        /// at MaxEvents: coalescing drains everything into one
        /// mega-batch, so the batch cap never fired and pending
        /// memory was unbounded under sustained mutex/disk
        /// failure (mon1407). Oldest non-critical info first,
        /// then warning, then any; drops counted per event.</summary>
        private static void TrimPendingEventsLocked()
        {
            int total = 0;
            foreach (PendingBatch batch in Pending)
                total += batch.Events.Count;
            // Bulk trim, same victim order as the old
            // one-at-a-time loop (oldest non-critical info,
            // then warning, then any non-critical, then the
            // oldest overall): that loop rescanned from the
            // first batch and RemoveAt-shifted a mega-batch
            // for EVERY victim, so a sustained mutex failure
            // at the 50,000 build cap stalled Gate (and the
            // UI thread recording into it) quadratically.
            int excess = total - EffectiveMaxEvents;
            int removedTotal = 0;
            for (int pass = 0; pass < 3 && excess > 0; pass++)
            {
                foreach (PendingBatch batch in Pending)
                {
                    if (excess <= 0) break;
                    List<JObject> keptEvents = null;
                    for (int i = 0; i < batch.Events.Count; i++)
                    {
                        JObject ev = batch.Events[i];
                        bool victim = false;
                        if (excess > 0)
                        {
                            bool critical =
                                SafeBool(ev["critical"]);
                            string severity = NormalizeSeverity(
                                SafeString(ev["severity"]));
                            victim = pass == 0
                                ? !critical && severity == "info"
                                : pass == 1
                                    ? !critical &&
                                      severity == "warning"
                                    : !critical;
                        }
                        if (victim)
                        {
                            if (keptEvents == null)
                            {
                                keptEvents =
                                    new List<JObject>();
                                for (int k = 0; k < i; k++)
                                    keptEvents.Add(
                                        batch.Events[k]);
                            }
                            excess--;
                            removedTotal++;
                        }
                        else if (keptEvents != null)
                            keptEvents.Add(ev);
                    }
                    if (keptEvents != null)
                        batch.Events = keptEvents;
                }
            }
            if (excess > 0)
            {
                // Only critical evidence remains: drop the
                // oldest events overall rather than grow.
                foreach (PendingBatch batch in Pending)
                {
                    if (excess <= 0) break;
                    int take = Math.Min(excess,
                        batch.Events.Count);
                    if (take <= 0) continue;
                    batch.Events.RemoveRange(0, take);
                    excess -= take;
                    removedTotal += take;
                }
            }
            if (removedTotal > 0)
                _droppedPendingBatches = (int)Math.Min(
                    int.MaxValue,
                    (long)_droppedPendingBatches + removedTotal);
            // Drop emptied batches (keep environments of the
            // survivors; an emptied batch's environment is
            // superseded by later batches/flush callers).
            var kept = new Queue<PendingBatch>();
            foreach (PendingBatch batch in Pending)
                if (batch.Events.Count > 0) kept.Enqueue(batch);
            Pending.Clear();
            foreach (PendingBatch batch in kept)
                Pending.Enqueue(batch);
        }

        /// <summary>Caller holds Gate.</summary>
        private static bool EnqueuePendingLocked(IList<JObject> batch, JObject environment)
        {
            int droppedBefore = _droppedPendingBatches;
            Pending.Enqueue(CopyPendingBatch(batch, environment));
            while (Pending.Count > (InBuildSession
                ? 10000 : MaxPendingBatches))
            {
                // mon1407: count dropped EVENTS, not batches: a
                // drained deferred batch can hold 1000+ events,
                // and droppedByReason is an event breakdown.
                PendingBatch droppedBatch = Pending.Dequeue();
                _droppedPendingBatches = (int)Math.Min(
                    int.MaxValue, (long)_droppedPendingBatches +
                    droppedBatch.Events.Count);
            }
            TrimPendingEventsLocked();
            if (_droppedPendingBatches != droppedBefore)
                NoteDropCountersChangedLocked(false);
            ArmPendingTimerLocked();
            return true;
        }

        /// <summary>Caller holds Gate. Requeue a failed flush batch
        /// AHEAD of batches that arrived during the attempt: it is
        /// older than all of them, and tail-requeueing it inverted
        /// record order. Cap overflow drops the newest arrivals
        /// (counted), preserving the oldest evidence.</summary>
        private static void EnqueuePendingFrontLocked(
            IList<JObject> batch, JObject environment)
        {
            int droppedBefore = _droppedPendingBatches;
            var rebuilt = new Queue<PendingBatch>();
            rebuilt.Enqueue(CopyPendingBatch(batch, environment));
            foreach (PendingBatch item in Pending)
                rebuilt.Enqueue(item);
            while (rebuilt.Count > (InBuildSession
                ? 10000 : MaxPendingBatches))
            {
                // mon2237d26: `keep` was mutated by the
                // keep-- loop to -1, so the recount summed
                // EVERY queued event as dropped (1001 for
                // one tail event). Capture the tail batch
                // directly, unmutated.
                PendingBatch[] all = rebuilt.ToArray();
                int droppedEvents =
                    all[all.Length - 1].Events.Count;
                var kept = new Queue<PendingBatch>();
                for (int i = 0; i < all.Length - 1; i++)
                    kept.Enqueue(all[i]);
                rebuilt = kept;
                _droppedPendingBatches = (int)Math.Min(
                    int.MaxValue, (long)_droppedPendingBatches +
                    droppedEvents);
            }
            Pending.Clear();
            foreach (PendingBatch item in rebuilt)
                Pending.Enqueue(item);
            TrimPendingEventsLocked();
            if (_droppedPendingBatches != droppedBefore)
                NoteDropCountersChangedLocked(false);
            ArmPendingTimerLocked();
        }

        /// <summary>Retry queued batches now (export, shutdown, tests).
        /// Returns true only when nothing remains pending at the
        /// moment it returns. Never throws. Public and host-safe
        /// (bool only) for ThisAddIn shutdown.</summary>
        public static bool FlushPending()
        {
            try
            {
              // Gate is held across snapshot+persist (Monitor is
              // reentrant, and PersistBatch already held Gate for
              // the whole write): releasing it between snapshot
              // and persist made the snapshot batch invisible to a
              // concurrent synchronous persist, which then landed
              // ahead of the older queued evidence.
              lock (Gate)
              {
                // Loop: batches/deferred info arriving during an
                // attempt are newer than the snapshot and must land
                // after it, but they are still pending — returning
                // true after one snapshot write (the old behaviour)
                // lied to shutdown/export/self-check. Bounded so a
                // continuous arrival stream cannot spin forever;
                // hitting the bound reports the truthful pending
                // state instead of success.
                for (int attempt = 0; attempt < 10; attempt++)
                {
                    var events = new List<JObject>();
                    JObject environment = null;
                    lock (Gate)
                    {
                        // Queued retries (oldest), then deferred
                        // info, in ONE document rewrite.
                        TakePendingLocked(events, ref environment);
                        TakeDeferredLocked(events, ref environment);
                    }
                    Action hook = FlushSnapshotHookForTests;
                    if (hook != null) hook();
                    if (events.Count == 0)
                    {
                        lock (Gate)
                        {
                            if (Pending.Count == 0 &&
                                DeferredInfo.Count == 0)
                            {
                                // mon1807d: a queued audit
                                // snapshot is pending evidence
                                // too; flush it before claiming
                                // nothing remains.
                                if (!FlushPendingSnapshotLocked())
                                {
                                    NoteDropCountersChangedLocked(true);
                                    return false;
                                }
                                DisarmPendingTimerLocked();
                                // mon0207d27: shutdown/export
                                // flush journals exact drop
                                // totals past the throttle.
                                // mon0237d27: mutex outage /
                                // transient sidecar failure
                                // must not read as success.
                                return NoteDropCountersChangedLocked(true);
                            }
                        }
                        continue;
                    }
                    bool ignoredStored;
                    if (!PersistBatch(events, environment, false,
                            false, false, out ignoredStored))
                    {
                        lock (Gate)
                            EnqueuePendingFrontLocked(events, environment);
                        NoteDropCountersChangedLocked(true);
                        return false;
                    }
                }
                // mon0237d27: bound exit ignored deferred
                // info and a dirty sidecar journal.
                NoteDropCountersChangedLocked(true);
                return PendingBatchCount == 0 &&
                    DeferredInfo.Count == 0 &&
                    _pendingAuditSnapshot == null &&
                    !_dropSidecarDirty;
              }
            }
            catch { return false; }
        }

        /// <summary>Caller holds Gate. Retry a queued audit
        /// snapshot; true when none remains queued.</summary>
        private static bool FlushPendingSnapshotLocked()
        {
            if (_pendingAuditSnapshot == null) return true;
            if (_pendingAuditSnapshotDir != LogsDir)
            {
                _droppedAuditSnapshots = (int)Math.Min(
                    int.MaxValue,
                    (long)_droppedAuditSnapshots + 1);
                _pendingAuditSnapshot = null;
                _pendingAuditSnapshotDir = null;
                NoteDropCountersChangedLocked(true);
                return true;
            }
            bool transient;
            if (TryPersistAuditSnapshot(_pendingAuditSnapshot,
                    out transient))
            {
                _pendingAuditSnapshot = null;
                _pendingAuditSnapshotDir = null;
                return true;
            }
            if (!transient)
            {
                // Deterministic failure (oversize): retrying
                // forever would block every flush; drop it
                // and report this flush honestly.
                _droppedAuditSnapshots = (int)Math.Min(
                    int.MaxValue,
                    (long)_droppedAuditSnapshots + 1);
                _pendingAuditSnapshot = null;
                _pendingAuditSnapshotDir = null;
                NoteDropCountersChangedLocked(true);
            }
            return false;
        }

        // Trim victim rank (mon0007/mon0407 semantics):
        // oldest non-critical info first, then non-critical
        // warning, then any non-critical; critical evidence
        // keeps severity order, fatal last.
        private static int TrimRank(JObject ev)
        {
            if (ev == null) return 0;
            string severity = NormalizeSeverity(
                SafeString(ev["severity"]));
            // Legacy fatal/error without critical flag
            // evicted ahead of critical info.
            bool critical = SafeBool(ev["critical"]) ||
                severity == "error" || severity == "fatal";
            if (!critical && severity == "info") return 0;
            if (!critical && severity == "warning") return 1;
            if (!critical) return 2;
            if (severity == "info") return 3;
            if (severity == "warning") return 4;
            if (severity == "error") return 5;
            return 6; // fatal last
        }

        private static int TrimVictim(JArray events)
        {
            int best = 0;
            int bestRank = int.MaxValue;
            for (int i = 0; i < events.Count; i++)
            {
                int rank = TrimRank(events[i] as JObject);
                if (rank < bestRank)
                {
                    bestRank = rank;
                    best = i;
                    if (rank == 0) break;
                }
            }
            return best;
        }

        // Trim ledger for the dual-monitor allowance
        // (integration lane): per-severity evicted count in
        // repeat units (dual stream holds one record per
        // repeat) plus event units and last eviction stamp,
        // so only-in-second records are excused boundedly.
        private static void NoteTrimEvictedLocked(
            JObject doc, JObject ev)
        {
            if (doc == null || ev == null) return;
            string severity = NormalizeSeverity(
                SafeString(ev["severity"]));
            var ledger = doc["trimEvictedBySeverity"]
                as JObject;
            if (ledger == null)
            {
                ledger = new JObject();
                doc["trimEvictedBySeverity"] = ledger;
            }
            var slot = ledger[severity] as JObject;
            if (slot == null)
            {
                slot = new JObject { ["count"] = 0 };
                ledger[severity] = slot;
            }
            long repeats = Math.Max(1L, Math.Min(1000000L,
                SafeLong(ev["repeatCount"], 1)));
            long count = (long)Math.Max(0,
                SafeInt(slot["count"], 0)) + repeats;
            slot["count"] = count > int.MaxValue
                ? int.MaxValue : (int)count;
            long events = (long)Math.Max(0,
                SafeInt(slot["events"], 0)) + 1;
            slot["events"] = events > int.MaxValue
                ? int.MaxValue : (int)events;
            string ts = SafeString(ev["lastSeenUtc"]) ??
                SafeString(ev["tsUtc"]);
            if (ts != null &&
                (SafeString(slot["lastTsUtc"]) == null ||
                 string.CompareOrdinal(ts,
                     SafeString(slot["lastTsUtc"])) > 0))
                slot["lastTsUtc"] = ts;
        }

        private static void Trim(JObject doc, long priorBytes,
            IList<JObject> appended, JObject environment)
        {
            var events = doc["events"] as JArray;
            if (events == null) return;
            int dropped = SafeInt(doc["droppedEvents"], 0);
            // Byte-cap estimate fast path: prior file bytes +
            // twice the compact size of everything appended
            // (indentation headroom) + summary slack. Only a
            // document genuinely near the cap pays exact sizing.
            long estimate = priorBytes + 65536;
            if (appended != null)
                foreach (JObject ev in appended)
                    estimate += 2L *
                        ev.ToString(Formatting.None).Length;
            if (environment != null)
                estimate += 2L * environment
                    .ToString(Formatting.None).Length;
            int eventExcess = Math.Max(0,
                events.Count - EffectiveMaxEvents);
            if (eventExcess == 0 &&
                estimate <= EffectiveMaxDocumentBytes)
            {
                doc["droppedEvents"] = dropped;
                return;
            }
            // Size-accounted one-pass trim (integration lane):
            // victim order + exact compact sizes computed
            // ONCE. The old loop re-scanned for every victim
            // and re-serialized the whole document after every
            // batch under Gate + mutex.
            int count = events.Count;
            var order = new int[count];
            var sizes = new long[count];
            long totalEventBytes = 0;
            for (int i = 0; i < count; i++)
            {
                order[i] = i;
                var ev = events[i] as JObject;
                sizes[i] = ev == null ? 4
                    : Encoding.UTF8.GetByteCount(
                        ev.ToString(Formatting.None));
                totalEventBytes += sizes[i];
            }
            Array.Sort(order, delegate(int a, int b)
            {
                int rankA = TrimRank(events[a] as JObject);
                int rankB = TrimRank(events[b] as JObject);
                return rankA != rankB
                    ? rankA.CompareTo(rankB) : a.CompareTo(b);
            });
            // Written form is indented: budget compact event
            // bytes at 85% of the cap; the exact indented
            // check in PersistBatch still binds.
            long budget =
                EffectiveMaxDocumentBytes * 85 / 100;
            int victims = Math.Min(eventExcess, count);
            long removedBytes = 0;
            for (int i = 0; i < victims; i++)
                removedBytes += sizes[order[i]];
            while (estimate > EffectiveMaxDocumentBytes &&
                   totalEventBytes - removedBytes > budget &&
                   victims < count - 1)
            {
                removedBytes += sizes[order[victims]];
                victims++;
            }
            if (victims > 0)
            {
                int criticalEvicted = 0;
                for (int i = 0; i < victims; i++)
                {
                    var ev = events[order[i]] as JObject;
                    if (ev != null && SafeBool(ev["critical"]))
                        criticalEvicted++;
                    NoteTrimEvictedLocked(doc, ev);
                }
                var descending = new List<int>();
                for (int i = 0; i < victims; i++)
                    descending.Add(order[i]);
                descending.Sort();
                for (int i = descending.Count - 1; i >= 0; i--)
                    events.RemoveAt(descending[i]);
                InvalidateFingerprintIndexLocked();
                int eventCapVictims = Math.Min(eventExcess,
                    victims);
                if (eventCapVictims > 0)
                    BumpDropped(doc, "event_cap",
                        eventCapVictims);
                if (victims > eventCapVictims)
                    BumpDropped(doc, "byte_cap",
                        victims - eventCapVictims);
                if (criticalEvicted > 0)
                    BumpDropped(doc, "critical_evicted",
                        criticalEvicted);
                dropped = (int)Math.Min(int.MaxValue,
                    (long)dropped + victims);
                _trimSerializations++;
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

        /// <summary>A stored tsUtc that does not parse is not a
        /// timestamp; copying it into the summary exported
        /// arbitrary (credential-shaped) text as one.</summary>
        private static string CleanUtcStamp(string text)
        {
            DateTime parsed;
            return text != null && TryParseUtc(text, out parsed)
                ? FormatUtc(parsed) : null;
        }

        // mon0807: an empty/whitespace structured field is
        // absent, not a value: ?? only fell through on null,
        // so tool="" shadowed the detail token and the event
        // vanished from byTool/byProvider/wait/outcome.
        private static string FirstNonEmpty(string structured,
            string fallback)
        {
            return string.IsNullOrWhiteSpace(structured)
                ? fallback : structured;
        }

        // mon1007 backlog decision: machine-token facets
        // (tool/provider/rootCause/...) fold case/whitespace
        // like byOperation/byCheck; display facets (model,
        // sheet) keep case and only trim.
        private static string FoldToken(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            // Summary folds ~50 tokens per event on every persist;
            // most are already folded machine tokens. Fast path
            // returns the input untouched (no Trim/ToLower
            // allocations) when folding would change nothing.
            if (!char.IsWhiteSpace(value[0]) &&
                !char.IsWhiteSpace(value[value.Length - 1]))
            {
                bool folded = true;
                for (int i = 0; i < value.Length; i++)
                    // ASCII only: string-level lowering has
                    // multi-char mappings char-level cannot
                    // see (e.g. U+0130), so non-ASCII tokens
                    // keep the exact slow path.
                    if (value[i] >= 128 ||
                        char.ToLowerInvariant(value[i]) != value[i])
                    { folded = false; break; }
                if (folded) return value;
            }
            return value.Trim().ToLowerInvariant();
        }

        // mon1137: free-text identity components split one
        // failure on whitespace runs (double space / tab /
        // newline from different emitters). Collapse runs;
        // case stays (display text, like model/sheet).
        private static string CollapseWs(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            // Fast path: no leading/trailing whitespace, no
            // whitespace run and no non-space whitespace means
            // the regex+Trim below would return the input as-is.
            bool clean = !char.IsWhiteSpace(value[0]) &&
                !char.IsWhiteSpace(value[value.Length - 1]);
            for (int i = 0; clean && i < value.Length; i++)
            {
                char c = value[i];
                if (c != ' ' && char.IsWhiteSpace(c)) clean = false;
                else if (c == ' ' && i + 1 < value.Length &&
                         value[i + 1] == ' ') clean = false;
            }
            if (clean) return value;
            return Regex.Replace(value, @"\s+", " ")
                .Trim();
        }

        // mon0807: one typed reader for ms fields. SafeLong
        // parses numeric strings (durationMs accepted them)
        // but waitMs/phaseElapsedMs type gates rejected them,
        // and mere phaseElapsedMs presence (garbage/-1/object)
        // enabled cumulative delta grouping.
        // mon0637d27: SafeLong truncates 99.5, rounds
        // "99.5" and reads -0.5 as measured zero, so
        // fractional wait/phase ms was invented evidence.
        // Same integral rule as durationMs
        // (ValidIntegralToken): integral string/float
        // valid, fractional/garbage/bool/negative not.
        // Integer tokens keep full long range and positive
        // overflow strings stay capped-measured evidence
        // (mon2137d26), never unknown.
        private static bool IsValidMsToken(JToken token)
        {
            if (token == null) return false;
            if (token.Type == JTokenType.Integer)
                return SafeLong(token, -1) >= 0;
            if (token.Type == JTokenType.String &&
                IsMsOverflowToken((string)token) &&
                !((string)token).Trim().StartsWith("-"))
                return true;
            long value;
            return ValidIntegralToken(token, 0,
                9007199254740991L, out value);
        }

        // mon0637d27: a tsLocal stamp must carry its UTC
        // offset (writers emit FormatLocal); a zone-less
        // or date-only value is not a local timestamp.
        private static bool TryParseLocalStamp(string text,
            out DateTimeOffset local)
        {
            local = DateTimeOffset.MinValue;
            if (string.IsNullOrWhiteSpace(text))
                return false;
            string t = text.Trim();
            int sep = t.IndexOf('T');
            if (sep < 0) sep = t.IndexOf(' ');
            if (sep < 0) return false;
            string tail = t.Substring(sep);
            if (!tail.EndsWith("Z",
                    StringComparison.OrdinalIgnoreCase) &&
                tail.IndexOf('+') < 0 &&
                tail.LastIndexOf('-') <= 0)
                return false;
            return DateTimeOffset.TryParse(t,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None, out local);
        }

        // mon0637d27: stored tsLocal/lastSeenLocal was
        // copied verbatim (CleanText only), exporting
        // malformed/credential-shaped text as a timestamp
        // and silently trusting a stamp hours away from
        // its UTC twin. Missing stays missing (legacy);
        // present-but-untrusted is re-derived from UTC.
        private static string CleanLocalStamp(JToken token,
            string utcText)
        {
            if (token == null ||
                token.Type == JTokenType.Null ||
                (token.Type == JTokenType.String &&
                 string.IsNullOrWhiteSpace((string)token)))
                return null;
            DateTime utc;
            bool hasUtc = TryParseUtc(utcText, out utc);
            string text = SafeLocalString(token);
            DateTimeOffset local;
            if (text != null &&
                TryParseLocalStamp(text, out local) &&
                (!hasUtc || Math.Abs(
                    (local.UtcDateTime - utc)
                        .TotalMilliseconds) <= 1000))
                return CleanText(text, 40);
            return hasUtc ? FormatLocal(utc) : null;
        }

        // mon1337: legacy session-less events still carry the
        // session in the id prefix (SessionId-seq); without it
        // every session-less traceless wait merged into one
        // cumulative group ("session:").
        private static string SessionIdentity(JObject ev)
        {
            string session = FoldToken(SafeString(ev["sessionId"]));
            if (session.Length > 0) return session;
            string id = SafeString(ev["id"]) ?? "";
            int dash = id.LastIndexOf('-');
            if (dash >= 8 && dash < id.Length - 1)
            {
                bool suffixNumeric = true;
                for (int i = dash + 1; i < id.Length; i++)
                    if (!char.IsDigit(id[i])) suffixNumeric = false;
                if (suffixNumeric)
                    return FoldToken(id.Substring(0, dash));
            }
            return "";
        }

        // mon1337: legacy detail-only heartbeat particles:
        // waitingFor/previousPhase fell back to the detail but
        // phaseElapsedMs/waitMs/phase did not, triple-counting
        // one wait (full duration per heartbeat + transition).
        private static long DetailMs(JObject ev, string field)
        {
            string text = RuntimeDiagnosticJournal
                .ExtractDetailToken(
                    SafeString(ev["detail"]) ??
                    SafeString(ev["message"]), field);
            long value;
            return text != null && long.TryParse(text,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture, out value) &&
                value >= 0 ? value : -1;
        }

        private static string PhaseIdentity(JObject ev)
        {
            return FoldToken(FirstNonEmpty(
                SafeString(ev["phase"]),
                RuntimeDiagnosticJournal.ExtractDetailToken(
                    SafeString(ev["detail"]) ??
                    SafeString(ev["message"]), "phase")));
        }

        // mon0837: the wait-phase cap summed both maps, so a
        // phase present as measured AND unknown counted twice
        // and new phases folded into other_omitted at half
        // the intended distinct-key cap.
        private static int DistinctWaitPhaseKeys(JObject measured,
            JObject unknown)
        {
            var keys = new HashSet<string>();
            foreach (JProperty prop in measured.Properties())
                keys.Add(prop.Name);
            foreach (JProperty prop in unknown.Properties())
                keys.Add(prop.Name);
            return keys.Count;
        }

        // Volatile detail tokens never discriminate a root
        // cause (integration mon0337).
        private static readonly string[] VolatileDetailTokens =
        {
            "elapsedMs=", "durationMs=", "chars=",
            "previousElapsedMs=", "journalSeq=", "attempt=",
            "generation=", "activityId=", "stepIndex=",
            "stepCount=", "seq=", "threadId=", "processId="
        };

        private static string StableCauseDetail(string detail)
        {
            if (string.IsNullOrEmpty(detail)) return detail;
            // Fast path: no volatile token present means the
            // regex below cannot match; skip it (Summary runs
            // this per failure event on every persist).
            bool any = false;
            foreach (string token in VolatileDetailTokens)
                if (detail.IndexOf(token,
                        StringComparison.Ordinal) >= 0)
                { any = true; break; }
            if (!any) return detail;
            return System.Text.RegularExpressions.Regex.Replace(
                detail,
                @"\b(elapsedMs|durationMs|chars|previousElapsedMs|journalSeq|attempt|generation|activityId|stepIndex|stepCount|seq|threadId|processId)=[^;\s]+",
                "");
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
            var waitPhaseCounts = new JObject();
            var waitPhaseUnknown = new JObject();
            // mon0307: cumulative phaseElapsedMs series per
            // session|trace|phase: last (max) value seen, so
            // heartbeats contribute only their delta.
            var cumulativeWait = new Dictionary<string, long>();
            // mon0607: heartbeat durationMs is the same cumulative
            // snapshot; totals need its delta too.
            var cumulativeDuration =
                new Dictionary<string, long>();
            // Heartbeat durationMs is a cumulative phase
            // snapshot: per session|trace|phase maximum,
            // summed (integration mon0237). Keying without
            // session merged two hosts' waits into one.
            var heartbeatByTrace =
                new Dictionary<string, long>();
            var slowest = new List<JObject>();
            JObject lastFailure = null;
            DateTime lastFailureEffectiveUtc = DateTime.MinValue;
            int rootCausesOmitted = 0;
            // mon0007: distinct cause keys ever seen; eviction
            // counting overcounted when an evicted cause recurred.
            var allCauseKeys = new HashSet<string>();
            var rootCauses = new JArray();
            DateTime firstTs = DateTime.MaxValue;
            DateTime lastTs = DateTime.MinValue;
            long totalDurationMs = 0;
            int unknownSeverityEvents = 0;
            int failureCount = 0;
            long failureOccurrences = 0;
            int ambiguousCount = 0;
            int successCount = 0;
            int truncatedCount = 0;
            int objectCount = 0;
            int malformedCount = 0;
            // mon0407d27: core-field integrity. Object
            // events with garbage seq/tsUtc/durationMs
            // counted as fully valid (malformedEvents
            // only counts non-object tokens), and no
            // sequence check existed anywhere: duplicate
            // or out-of-order seq in one session, seq as
            // string/negative/float/>2^53, unparseable or
            // future tsUtc and negative/over-cap/
            // non-numeric durationMs were all invisible.
            int invalidSeqCount = 0;
            int missingSeqCount = 0;
            int duplicateSeqCount = 0;
            int outOfOrderSeqCount = 0;
            int missingTsCount = 0;
            int invalidTsCount = 0;
            int futureTsCount = 0;
            int invalidDurationCount = 0;
            // mon0537d27: lastSeenUtc/repeatCount integrity
            // (see classification below).
            int invalidLastSeenCount = 0;
            int futureLastSeenCount = 0;
            int lastSeenBeforeTsCount = 0;
            int invalidRepeatCount = 0;
            // mon0607d27: duplicate/missing event id.
            int duplicateIdCount = 0;
            int missingIdCount = 0;
            // mon0637d27: wait/phase ms + tsLocal integrity.
            int invalidWaitMsCount = 0;
            int invalidPhaseElapsedCount = 0;
            int invalidPreviousElapsedCount = 0;
            int missingTsLocalCount = 0;
            int invalidTsLocalCount = 0;
            int mismatchedTsLocalCount = 0;
            // mon0707d27: elapsed/step/total ms,
            // lastSeenLocal and session/trace identity.
            int invalidElapsedCount = 0;
            int invalidStepCount = 0;
            int invalidTotalCount = 0;
            int missingLastSeenLocalCount = 0;
            int invalidLastSeenLocalCount = 0;
            int mismatchedLastSeenLocalCount = 0;
            int missingSessionCount = 0;
            int missingTraceCount = 0;
            int crossSessionTraceCount = 0;
            // mon0737d27: session reuse across
            // processes + processId integrity.
            int crossProcessSessionCount = 0;
            int missingProcessIdCount = 0;
            int invalidProcessIdCount = 0;
            // mon0807d27: threadId + step particles.
            int missingThreadIdCount = 0;
            int invalidThreadIdCount = 0;
            int invalidStepIndexCount = 0;
            int invalidStepCountCount = 0;
            int invalidAttemptCount = 0;
            // mon0837d27: health counts likewise.
            int invalidCheckCountCount = 0;
            int invalidSuccessfulWritesCount = 0;
            int invalidFailedWritesCount = 0;
            int invalidGenerationCount = 0;
            int invalidLinesCount = 0;
            int invalidRejectionsCount = 0;
            // mon0907d27: remaining typed particles
            // + thread-pair conflict + bool/chars
            // stamp aggregates.
            int conflictingThreadIdCount = 0;
            int invalidBoolParticleCount = 0;
            int invalidCharsCount = 0;
            // mon0937d27: generic *Omitted/*Count
            // particles (omittedFindings,
            // disagreementCount, ...) had no integrity
            // class; only the named few were counted.
            int invalidOmittedCount = 0;
            int invalidCountCount = 0;
            // mon1007d27: generic *Ms/*Events/*Bytes/
            // *Index/*Writes particles likewise had
            // no integrity class.
            int invalidMsCount = 0;
            int invalidEventParticleCount = 0;
            int invalidBytesCount = 0;
            int invalidIndexCount = 0;
            int invalidWritesCount = 0;
            // mon1037d27: duration-unit (*Seconds/
            // *Minutes), plural-count noun and
            // *Offset/*Length particles likewise.
            int invalidDurationUnitCount = 0;
            int invalidPluralCountCount = 0;
            int invalidOffsetLengthCount = 0;
            string[] typedFields =
            {
                "properties", "click",
                "suppressedRepeats",
                "breadcrumbsOmitted",
                "innerExceptionsOmitted",
                "clockSkewMs", "hresult", "activityId",
                "disagreements",
                "disagreementsOmitted", "checksRun",
                "checksSkipped", "findingCount",
                "auditErrors", "auditWarnings",
                "auditInfos", "dualDisagreements"
            };
            string[] typedKeys =
            {
                "invalidPropertiesEvents",
                "invalidClickEvents",
                "invalidSuppressedRepeatsEvents",
                "invalidBreadcrumbsOmittedEvents",
                "invalidInnerExceptionsOmittedEvents",
                "invalidClockSkewMsEvents",
                "invalidHresultEvents",
                "invalidActivityIdEvents",
                "invalidDisagreementsEvents",
                "invalidDisagreementsOmittedEvents",
                "invalidChecksRunEvents",
                "invalidChecksSkippedEvents",
                "invalidFindingCountEvents",
                "invalidAuditErrorsEvents",
                "invalidAuditWarningsEvents",
                "invalidAuditInfosEvents",
                "invalidDualDisagreementsEvents"
            };
            var invalidTyped =
                new Dictionary<string, int>();
            foreach (string typedKey in typedKeys)
                invalidTyped[typedKey] = 0;
            string[] boolFields =
            {
                "verified", "explicit", "continued",
                "truncated", "critical",
                "findingsPersisted", "findingsQueued",
                "snapshotPersisted", "snapshotQueued",
                "detailTruncated"
            };
            var processBySession =
                new Dictionary<string, long>();
            var sessionByTrace =
                new Dictionary<string, string>();
            var seenIds = new HashSet<string>();
            var seenSeq = new HashSet<string>();
            var maxSeqBySession =
                new Dictionary<string, long>();
            DateTime futureCutoffUtc =
                DateTime.UtcNow.AddDays(1);
            long repeatTotal = 0;
            // Activity emitted->displayed correlation by activityId:
            // emitted with no display particle = activity the user
            // never saw (or display proof lost); display with no
            // emission = orphan proof. Events are capped, sets are
            // bounded by the document.
            // Per-session keys: activityId is a per-process counter
            // and the document outlives sessions, so bare ids from
            // different sessions collided into one activity.
            var activityEmitted = new HashSet<string>();
            var activityShown = new HashSet<string>();
            var activityNotShown = new HashSet<string>();
            // mon0537d27: correlation reconciliation --
            // activity events that cannot correlate
            // (missing/invalid id, unknown display
            // status) and duplicate emissions/displays
            // were dropped/set-collapsed silently.
            int activityEmittedEvents = 0;
            int activityDisplayEvents = 0;
            int activityMissingId = 0;
            int activityInvalidId = 0;
            int activityUnknownDisplay = 0;
            int activityDupEmitted = 0;
            int activityDupDisplay = 0;
            foreach (JToken token in events)
            {
                var ev = token as JObject;
                // Non-object poison tokens are not events: they
                // inflated eventCount while every other counter
                // skipped them. Count them apart, never silently.
                if (ev == null) { malformedCount++; continue; }
                objectCount++;
                // mon0407d27 core-field integrity (see
                // counters above). Missing seq is legacy,
                // counted apart and never an imperfection
                // by itself; present-but-invalid is.
                JToken seqToken = ev["seq"];
                long seqParsed;
                if (seqToken == null ||
                    seqToken.Type == JTokenType.Null)
                    missingSeqCount++;
                else if (!ValidIntegralToken(seqToken, 1,
                             9007199254740991L,
                             out seqParsed))
                    invalidSeqCount++;
                else
                {
                    string seqSession = FoldToken(
                        SafeString(ev["sessionId"]));
                    if (!string.IsNullOrEmpty(seqSession))
                    {
                        long seqValue = seqParsed;
                        if (!seenSeq.Add(seqSession + "|" +
                                seqValue.ToString(
                                    CultureInfo.InvariantCulture)))
                            duplicateSeqCount++;
                        long sessionMax;
                        if (maxSeqBySession.TryGetValue(
                                seqSession, out sessionMax) &&
                            seqValue < sessionMax)
                            outOfOrderSeqCount++;
                        if (!maxSeqBySession.TryGetValue(
                                seqSession, out sessionMax) ||
                            seqValue > sessionMax)
                            maxSeqBySession[seqSession] =
                                seqValue;
                    }
                }
                // mon0607d27: one particle stored twice
                // (same id) double-counted everywhere and
                // was named nowhere; absent/empty id is the
                // legacy class, like missing seq/ts.
                string eventId = FoldToken(
                    SafeString(ev["id"]));
                if (eventId.Length == 0)
                    missingIdCount++;
                else if (!seenIds.Add(eventId))
                    duplicateIdCount++;
                // mon0437d27: absent/null/empty/whitespace
                // tsUtc is one legacy no-timestamp class
                // (missingTsEvents, like missingSeqEvents);
                // empty counted invalid while absent
                // counted nowhere. Non-empty garbage and
                // wrong-typed values stay invalid.
                JToken tsToken = ev["tsUtc"];
                DateTime tsParsedForLocal =
                    DateTime.MinValue;
                bool tsOkForLocal = false;
                if (tsToken == null ||
                    tsToken.Type == JTokenType.Null ||
                    (tsToken.Type == JTokenType.String &&
                     string.IsNullOrWhiteSpace(
                         (string)tsToken)))
                    missingTsCount++;
                else
                {
                    string tsText = SafeString(tsToken);
                    DateTime tsParsed;
                    if (string.IsNullOrEmpty(tsText) ||
                        !TryParseUtc(tsText, out tsParsed))
                        invalidTsCount++;
                    else
                    {
                        tsOkForLocal = true;
                        tsParsedForLocal = tsParsed;
                        if (tsParsed > futureCutoffUtc)
                            futureTsCount++;
                    }
                }
                JToken durationToken = ev["durationMs"];
                long durationParsed;
                if (durationToken != null &&
                    durationToken.Type != JTokenType.Null &&
                    !ValidIntegralToken(durationToken, 0,
                        30L * 24 * 60 * 60 * 1000,
                        out durationParsed))
                    invalidDurationCount++;
                // mon0637d27: present-but-invalid wait/
                // phase ms (fractional/garbage/bool/
                // negative) counted like durationMs;
                // absent is legacy, over-cap integral
                // stays capped-measured, not invalid.
                if (ev["waitMs"] != null &&
                    ev["waitMs"].Type != JTokenType.Null &&
                    !IsValidMsToken(ev["waitMs"]))
                    invalidWaitMsCount++;
                if (ev["phaseElapsedMs"] != null &&
                    ev["phaseElapsedMs"].Type !=
                        JTokenType.Null &&
                    !IsValidMsToken(ev["phaseElapsedMs"]))
                    invalidPhaseElapsedCount++;
                if (ev["previousElapsedMs"] != null &&
                    ev["previousElapsedMs"].Type !=
                        JTokenType.Null &&
                    !IsValidMsToken(
                        ev["previousElapsedMs"]))
                    invalidPreviousElapsedCount++;
                // mon0637d27: tsLocal classes. Missing/
                // empty is legacy; malformed (incl.
                // wrong-typed) and a stamp whose instant
                // disagrees with tsUtc are imperfections.
                JToken tsLocalToken = ev["tsLocal"];
                if (tsLocalToken == null ||
                    tsLocalToken.Type == JTokenType.Null ||
                    (tsLocalToken.Type == JTokenType.String &&
                     string.IsNullOrWhiteSpace(
                         (string)tsLocalToken)))
                    missingTsLocalCount++;
                else
                {
                    string tsLocalText =
                        SafeString(tsLocalToken);
                    DateTimeOffset tsLocalParsed;
                    if (tsLocalText == null ||
                        !TryParseLocalStamp(tsLocalText,
                            out tsLocalParsed))
                        invalidTsLocalCount++;
                    else if (tsOkForLocal && Math.Abs(
                        (tsLocalParsed.UtcDateTime -
                            tsParsedForLocal)
                            .TotalMilliseconds) > 1000)
                        mismatchedTsLocalCount++;
                }
                // mon0707d27: elapsed/step/total ms follow
                // the waitMs integral rule; fractional
                // was truncated/rounded, garbage/bool/
                // negative silently accepted, none counted.
                if (ev["elapsedMs"] != null &&
                    ev["elapsedMs"].Type != JTokenType.Null &&
                    !IsValidMsToken(ev["elapsedMs"]))
                    invalidElapsedCount++;
                if (ev["stepMs"] != null &&
                    ev["stepMs"].Type != JTokenType.Null &&
                    !IsValidMsToken(ev["stepMs"]))
                    invalidStepCount++;
                if (ev["totalMs"] != null &&
                    ev["totalMs"].Type != JTokenType.Null &&
                    !IsValidMsToken(ev["totalMs"]))
                    invalidTotalCount++;
                // mon0707d27: lastSeenLocal classes,
                // mirroring tsLocal. Missing counts only
                // when its lastSeenUtc twin is present
                // (no pair at all is the legacy class);
                // mismatch is against lastSeenUtc.
                JToken seenUtcToken = ev["lastSeenUtc"];
                bool seenUtcPresent = seenUtcToken != null &&
                    seenUtcToken.Type != JTokenType.Null &&
                    !(seenUtcToken.Type ==
                          JTokenType.String &&
                      string.IsNullOrWhiteSpace(
                          (string)seenUtcToken));
                JToken seenLocalToken = ev["lastSeenLocal"];
                if (seenLocalToken == null ||
                    seenLocalToken.Type == JTokenType.Null ||
                    (seenLocalToken.Type ==
                         JTokenType.String &&
                     string.IsNullOrWhiteSpace(
                         (string)seenLocalToken)))
                {
                    if (seenUtcPresent)
                        missingLastSeenLocalCount++;
                }
                else
                {
                    string seenLocalText =
                        SafeString(seenLocalToken);
                    DateTimeOffset seenLocalParsed;
                    DateTime seenUtcParsed;
                    if (seenLocalText == null ||
                        !TryParseLocalStamp(seenLocalText,
                            out seenLocalParsed))
                        invalidLastSeenLocalCount++;
                    else if (seenUtcPresent &&
                        TryParseUtc(
                            SafeString(seenUtcToken),
                            out seenUtcParsed) &&
                        Math.Abs(
                            (seenLocalParsed.UtcDateTime -
                                seenUtcParsed)
                                .TotalMilliseconds) > 1000)
                        mismatchedLastSeenLocalCount++;
                }
                // mon0707d27: session/trace identity.
                // Missing/blank/wrong-typed session and
                // missing/blank/no-trace trace are the
                // legacy class; one traceId reused in a
                // different session is a duplicate trace
                // identity. Repeats within one session/
                // trace are normal particles.
                string sessionFold = FoldToken(
                    SafeString(ev["sessionId"]));
                string traceFold = FoldToken(
                    SafeString(ev["traceId"]));
                if (sessionFold.Length == 0)
                    missingSessionCount++;
                if (traceFold.Length == 0 ||
                    traceFold == "no-trace")
                    missingTraceCount++;
                else if (sessionFold.Length > 0)
                {
                    string traceSession;
                    if (!sessionByTrace.TryGetValue(
                            traceFold, out traceSession))
                        sessionByTrace[traceFold] =
                            sessionFold;
                    else if (traceSession != sessionFold)
                        crossSessionTraceCount++;
                }
                // mon0737d27: sessionId is a per-process
                // identity; the same session carried by a
                // second processId is reuse/copying and
                // merges two processes' seq/activity
                // correlation. Missing processId is the
                // legacy class; present-but-unusable
                // (fractional/garbage/bool/<=0, incl. the
                // SafeProcessId failure sentinel 0) is
                // invalid. Integral string/float forms
                // are the same process, never reuse.
                JToken processToken = ev["processId"];
                if (processToken == null ||
                    processToken.Type == JTokenType.Null ||
                    (processToken.Type ==
                         JTokenType.String &&
                     string.IsNullOrWhiteSpace(
                         (string)processToken)))
                    missingProcessIdCount++;
                else
                {
                    long processValue;
                    if (!ValidIntegralToken(processToken,
                            1, int.MaxValue,
                            out processValue))
                        invalidProcessIdCount++;
                    else if (sessionFold.Length > 0)
                    {
                        long sessionProcess;
                        if (!processBySession.TryGetValue(
                                sessionFold,
                                out sessionProcess))
                            processBySession[sessionFold] =
                                processValue;
                        else if (sessionProcess !=
                                 processValue)
                            crossProcessSessionCount++;
                    }
                }
                // mon0807d27: threadId is written on
                // every event (ManagedThreadId) yet had
                // no integrity classes: fractional/
                // garbage/bool/<=0 counted nowhere.
                // Missing is the legacy class, like
                // processId. Same threadId in another
                // process is normal, never reuse.
                // mon0907d27: the journal spelling
                // "thread" alone read missing, an
                // invalid alias was ignored, and a
                // differing pair (thread=9,
                // threadId=11) was invisible: one
                // identity, two spellings, conflict
                // named.
                JToken threadToken = ev["threadId"];
                JToken threadAlias = ev["thread"];
                bool threadIdPresent =
                    threadToken != null &&
                    threadToken.Type != JTokenType.Null &&
                    !(threadToken.Type ==
                          JTokenType.String &&
                      string.IsNullOrWhiteSpace(
                          (string)threadToken));
                bool threadAliasPresent =
                    threadAlias != null &&
                    threadAlias.Type != JTokenType.Null &&
                    !(threadAlias.Type ==
                          JTokenType.String &&
                      string.IsNullOrWhiteSpace(
                          (string)threadAlias));
                if (!threadIdPresent &&
                    !threadAliasPresent)
                    missingThreadIdCount++;
                else
                {
                    long threadValue = 0;
                    long aliasValue = 0;
                    bool threadOk = !threadIdPresent ||
                        TryIntegralField("threadId",
                            threadToken, out threadValue);
                    bool aliasOk = !threadAliasPresent ||
                        TryIntegralField("thread",
                            threadAlias, out aliasValue);
                    if (!threadOk || !aliasOk)
                        invalidThreadIdCount++;
                    else if (threadIdPresent &&
                             threadAliasPresent &&
                             threadValue != aliasValue)
                        conflictingThreadIdCount++;
                }
                // mon0807d27: present-but-unusable
                // stepIndex/stepCount/attempt
                // (fractional/garbage/bool/negative)
                // counted like every other typed
                // particle; absent is optional-field
                // legacy and counts nowhere.
                foreach (string stepField in new[]
                    { "stepIndex", "stepCount",
                      "attempt", "checkCount",
                      "successfulWrites",
                      "failedWrites", "generation",
                      "lines", "rejections" })
                {
                    JToken stepToken = ev[stepField];
                    if (stepToken == null ||
                        stepToken.Type ==
                            JTokenType.Null ||
                        (stepToken.Type ==
                             JTokenType.String &&
                         string.IsNullOrWhiteSpace(
                             (string)stepToken)))
                        continue;
                    long stepValue;
                    if (TryIntegralField(stepField,
                            stepToken, out stepValue))
                        continue;
                    if (stepField == "stepIndex")
                        invalidStepIndexCount++;
                    else if (stepField == "stepCount")
                        invalidStepCountCount++;
                    else if (stepField == "attempt")
                        invalidAttemptCount++;
                    else if (stepField == "checkCount")
                        invalidCheckCountCount++;
                    else if (stepField ==
                             "successfulWrites")
                        invalidSuccessfulWritesCount++;
                    else if (stepField == "failedWrites")
                        invalidFailedWritesCount++;
                    else if (stepField == "generation")
                        invalidGenerationCount++;
                    else if (stepField == "lines")
                        invalidLinesCount++;
                    else
                        invalidRejectionsCount++;
                }
                // mon0907d27: every remaining typed
                // particle follows the same rule;
                // absent/blank is optional legacy.
                for (int ti = 0; ti < typedFields.Length;
                     ti++)
                {
                    JToken typedToken =
                        ev[typedFields[ti]];
                    if (typedToken == null ||
                        typedToken.Type ==
                            JTokenType.Null ||
                        (typedToken.Type ==
                             JTokenType.String &&
                         string.IsNullOrWhiteSpace(
                             (string)typedToken)))
                        continue;
                    long typedValue;
                    if (!TryIntegralField(
                            typedFields[ti], typedToken,
                            out typedValue))
                        invalidTyped[typedKeys[ti]]++;
                }
                // mon0907d27: bool particles and
                // *Chars/*Truncated/*Capped stamps:
                // a fractional/garbage stamp was
                // silently trusted/dropped nowhere
                // counted. One aggregate each (the
                // stamp family is open-ended).
                bool badBoolParticle = false;
                bool badCharsParticle = false;
                bool badOmittedParticle = false;
                bool badCountParticle = false;
                bool badMsParticle = false;
                bool badEventParticle = false;
                bool badBytesParticle = false;
                bool badIndexParticle = false;
                bool badWritesParticle = false;
                bool badDurationUnitParticle = false;
                bool badPluralCountParticle = false;
                bool badOffsetLengthParticle = false;
                foreach (string boolField in boolFields)
                {
                    JToken boolToken = ev[boolField];
                    if (boolToken == null ||
                        boolToken.Type ==
                            JTokenType.Null ||
                        (boolToken.Type ==
                             JTokenType.String &&
                         string.IsNullOrWhiteSpace(
                             (string)boolToken)))
                        continue;
                    bool boolParsed;
                    if (!TryBoolParticle(boolToken,
                            out boolParsed))
                        badBoolParticle = true;
                }
                foreach (JProperty prop in
                         ev.Properties())
                {
                    JToken stampToken = prop.Value;
                    if (stampToken == null ||
                        stampToken.Type ==
                            JTokenType.Null ||
                        (stampToken.Type ==
                             JTokenType.String &&
                         string.IsNullOrWhiteSpace(
                             (string)stampToken)))
                        continue;
                    if (prop.Name.EndsWith("Chars",
                            StringComparison.Ordinal))
                    {
                        long charsValue;
                        if (!TryIntegralField(prop.Name,
                                stampToken,
                                out charsValue))
                            badCharsParticle = true;
                    }
                    else if (prop.Name.EndsWith(
                                 "Truncated",
                                 StringComparison
                                     .Ordinal) ||
                             prop.Name.EndsWith("Capped",
                                 StringComparison
                                     .Ordinal) ||
                             prop.Name.EndsWith(
                                 "Persisted",
                                 StringComparison
                                     .Ordinal) ||
                             prop.Name.EndsWith("Queued",
                                 StringComparison
                                     .Ordinal) ||
                             // mon1037d27: generic bool
                             // suffixes producers emit
                             // (detailsVisible=,
                             // headerShown=,
                             // writeSucceeded=,
                             // providerPending=, ...).
                             prop.Name.EndsWith("Visible",
                                 StringComparison
                                     .Ordinal) ||
                             prop.Name.EndsWith("Enabled",
                                 StringComparison
                                     .Ordinal) ||
                             prop.Name.EndsWith("Succeeded",
                                 StringComparison
                                     .Ordinal) ||
                             prop.Name.EndsWith("Attempted",
                                 StringComparison
                                     .Ordinal) ||
                             prop.Name.EndsWith("Shown",
                                 StringComparison
                                     .Ordinal) ||
                             prop.Name.EndsWith("Pending",
                                 StringComparison
                                     .Ordinal) ||
                             prop.Name.EndsWith("Available",
                                 StringComparison
                                     .Ordinal) ||
                             prop.Name.EndsWith("Activated",
                                 StringComparison
                                     .Ordinal) ||
                             prop.Name.EndsWith("Collapsed",
                                 StringComparison
                                     .Ordinal) ||
                             prop.Name.EndsWith("Clicked",
                                 StringComparison
                                     .Ordinal) ||
                             prop.Name.EndsWith("Requested",
                                 StringComparison
                                     .Ordinal) ||
                             prop.Name.EndsWith("Offered",
                                 StringComparison
                                     .Ordinal))
                    {
                        bool stampParsed;
                        if (!TryBoolParticle(stampToken,
                                out stampParsed))
                            badBoolParticle = true;
                    }
                    // mon0937d27: generic suffix counts;
                    // named particles keep their own
                    // counters, never double-counted.
                    else if ((prop.Name.EndsWith("Omitted",
                                 StringComparison.Ordinal) ||
                              prop.Name.StartsWith("omitted",
                                 StringComparison.Ordinal)) &&
                             prop.Name !=
                                 "breadcrumbsOmitted" &&
                             prop.Name !=
                                 "innerExceptionsOmitted" &&
                             prop.Name !=
                                 "disagreementsOmitted")
                    {
                        long omittedValue;
                        if (!TryIntegralField(prop.Name,
                                stampToken,
                                out omittedValue))
                            badOmittedParticle = true;
                    }
                    else if (prop.Name.EndsWith("Count",
                                 StringComparison.Ordinal) &&
                             prop.Name != "checkCount" &&
                             prop.Name != "repeatCount" &&
                             prop.Name != "stepCount" &&
                             prop.Name != "findingCount")
                    {
                        long countValue;
                        if (!TryIntegralField(prop.Name,
                                stampToken,
                                out countValue))
                            badCountParticle = true;
                    }
                    // mon1007d27: generic ms/event/size/
                    // index/write particles; named ones
                    // keep their own counters.
                    else if (prop.Name.EndsWith("Ms",
                                 StringComparison.Ordinal) &&
                             prop.Name != "durationMs" &&
                             prop.Name != "elapsedMs" &&
                             prop.Name != "waitMs" &&
                             prop.Name != "phaseElapsedMs" &&
                             prop.Name !=
                                 "previousElapsedMs" &&
                             prop.Name != "stepMs" &&
                             prop.Name != "totalMs" &&
                             prop.Name != "clockSkewMs")
                    {
                        if (!IsValidMsToken(stampToken))
                            badMsParticle = true;
                    }
                    else if (prop.Name.EndsWith("Events",
                                 StringComparison.Ordinal))
                    {
                        long eventsValue;
                        if (!TryIntegralField(prop.Name,
                                stampToken,
                                out eventsValue))
                            badEventParticle = true;
                    }
                    else if (prop.Name.EndsWith("Bytes",
                                 StringComparison.Ordinal))
                    {
                        long bytesValue;
                        if (!TryIntegralField(prop.Name,
                                stampToken,
                                out bytesValue))
                            badBytesParticle = true;
                    }
                    else if (prop.Name.EndsWith("Index",
                                 StringComparison.Ordinal) &&
                             prop.Name != "stepIndex")
                    {
                        long indexValue;
                        if (!TryIntegralField(prop.Name,
                                stampToken,
                                out indexValue))
                            badIndexParticle = true;
                    }
                    else if (prop.Name.EndsWith("Writes",
                                 StringComparison.Ordinal) &&
                             prop.Name !=
                                 "successfulWrites" &&
                             prop.Name != "failedWrites")
                    {
                        long writesValue;
                        if (!TryIntegralField(prop.Name,
                                stampToken,
                                out writesValue))
                            badWritesParticle = true;
                    }
                    // mon1037d27: duration-unit,
                    // plural-count noun and offset/
                    // length particles; named audit
                    // particles keep their counters.
                    else if (prop.Name.EndsWith("Seconds",
                                 StringComparison.Ordinal) ||
                             prop.Name.EndsWith("Minutes",
                                 StringComparison.Ordinal))
                    {
                        long unitValue;
                        if (!TryIntegralField(prop.Name,
                                stampToken,
                                out unitValue))
                            badDurationUnitParticle = true;
                    }
                    else if ((prop.Name.EndsWith("Errors",
                                 StringComparison.Ordinal) ||
                              prop.Name.EndsWith("Warnings",
                                 StringComparison.Ordinal) ||
                              prop.Name.EndsWith("Failures",
                                 StringComparison.Ordinal) ||
                              prop.Name.EndsWith("Rows",
                                 StringComparison.Ordinal) ||
                              prop.Name.EndsWith("Items",
                                 StringComparison.Ordinal) ||
                              prop.Name.EndsWith("Records",
                                 StringComparison.Ordinal) ||
                              prop.Name.EndsWith("Turns",
                                 StringComparison.Ordinal) ||
                              prop.Name.EndsWith("Calls",
                                 StringComparison.Ordinal) ||
                              prop.Name.EndsWith("Attempts",
                                 StringComparison.Ordinal) ||
                              prop.Name.EndsWith("Retries",
                                 StringComparison.Ordinal) ||
                              prop.Name.EndsWith("Requests",
                                 StringComparison.Ordinal)) &&
                             prop.Name != "auditErrors" &&
                             prop.Name != "auditWarnings")
                    {
                        long pluralValue;
                        if (!TryIntegralField(prop.Name,
                                stampToken,
                                out pluralValue))
                            badPluralCountParticle = true;
                    }
                    else if (prop.Name.EndsWith("Offset",
                                 StringComparison.Ordinal) ||
                             prop.Name.EndsWith("Length",
                                 StringComparison.Ordinal))
                    {
                        long offsetValue;
                        if (!TryIntegralField(prop.Name,
                                stampToken,
                                out offsetValue))
                            badOffsetLengthParticle = true;
                    }
                }
                if (badBoolParticle)
                    invalidBoolParticleCount++;
                if (badCharsParticle)
                    invalidCharsCount++;
                if (badOmittedParticle)
                    invalidOmittedCount++;
                if (badCountParticle)
                    invalidCountCount++;
                if (badMsParticle)
                    invalidMsCount++;
                if (badEventParticle)
                    invalidEventParticleCount++;
                if (badBytesParticle)
                    invalidBytesCount++;
                if (badIndexParticle)
                    invalidIndexCount++;
                if (badWritesParticle)
                    invalidWritesCount++;
                if (badDurationUnitParticle)
                    invalidDurationUnitCount++;
                if (badPluralCountParticle)
                    invalidPluralCountCount++;
                if (badOffsetLengthParticle)
                    invalidOffsetLengthCount++;
                // mon2307: legacy/hand-edited docs carry ERROR /
                // Recorded / excel; writers normalise, so the
                // summary must too or counts split and failures
                // are missed.
                string rawSeverity = SafeString(ev["severity"]);
                if (rawSeverity != "info" &&
                    rawSeverity != "warning" &&
                    rawSeverity != "error" &&
                    rawSeverity != "fatal")
                    unknownSeverityEvents++;
                string severity = NormalizeSeverity(rawSeverity);
                // mon0607d27: empty/whitespace split from
                // the missing defaults into "" buckets.
                string category = (SafeString(ev["category"]) ??
                    "").Trim().ToLowerInvariant();
                if (category.Length == 0)
                    category = "unknown";
                string operation = SafeString(ev["operation"]) ?? "";
                if (string.IsNullOrWhiteSpace(operation))
                    operation = "unknown";
                // mon0937: operationKey kept padding/case, so
                // byOperation split Insert_Table/insert_table/
                // " INSERT_TABLE " and padded request_phase /
                // imperfection / page_setup escaped their
                // special handling entirely.
                string operationKey =
                    operation.Trim().ToLowerInvariant();
                string status = (SafeString(ev["status"]) ??
                    "").Trim().ToLowerInvariant();
                if (status.Length == 0)
                    status = "recorded";
                Increment(bySeverity, severity, 16);
                Increment(byCategory, category, 32);
                Increment(byOperation, operationKey, 80);
                Increment(byStatus, status, 64);
                if (operationKey == "activity" ||
                    operationKey == "activity_display")
                {
                    if (operationKey == "activity")
                        activityEmittedEvents++;
                    else
                        activityDisplayEvents++;
                    // mon0807d27: SafeLong truncated
                    // 7.5 to 7 and rounded "7.5" to 8,
                    // so a corrupt emission correlated
                    // with a real display. Only an
                    // integral id >= 1 correlates; a
                    // present-but-unusable structured
                    // id is invalid and is not rescued
                    // by a detail token. The detail
                    // fallback (absent structured id)
                    // likewise rejects activityId=8.5:
                    // leading digits alone invented 8.
                    long activityId = 0;
                    bool idTokenPresent =
                        ev["activityId"] != null &&
                        ev["activityId"].Type !=
                            JTokenType.Null &&
                        !(ev["activityId"].Type ==
                              JTokenType.String &&
                          string.IsNullOrWhiteSpace(
                              (string)ev["activityId"]));
                    bool idInvalid = false;
                    if (idTokenPresent)
                    {
                        if (!TryIntegralField(
                                "activityId",
                                ev["activityId"],
                                out activityId))
                        {
                            activityId = 0;
                            idInvalid = true;
                        }
                    }
                    else
                    {
                        string tokenText = ExtractToken(
                            SafeString(ev["detail"]) ?? "", "activityId=");
                        // Leading digits only: activityId=8abc is
                        // still emission 8, not a lost correlation.
                        if (tokenText != null)
                        {
                            int digits = 0;
                            while (digits < tokenText.Length &&
                                   char.IsDigit(tokenText[digits]))
                                digits++;
                            bool fractionalToken =
                                digits > 0 &&
                                digits + 1 < tokenText.Length &&
                                tokenText[digits] == '.' &&
                                char.IsDigit(
                                    tokenText[digits + 1]);
                            if (digits > 0 &&
                                !fractionalToken)
                            {
                                if (!long.TryParse(
                                        tokenText.Substring(
                                            0, digits),
                                        out activityId) ||
                                    activityId <= 0)
                                {
                                    activityId = 0;
                                    idInvalid = true;
                                }
                            }
                            else
                                idInvalid = true;
                        }
                    }
                    if (idInvalid)
                        activityInvalidId++;
                    else if (activityId == 0)
                        activityMissingId++;
                    if (activityId > 0)
                    {
                        // mon1137: session id case split the
                        // emitted/shown correlation.
                        string activityKey =
                            FoldToken(SafeString(ev["sessionId"])) +
                            "|" +
                            activityId.ToString(
                                CultureInfo.InvariantCulture);
                        if (operationKey == "activity")
                        {
                            if (!activityEmitted.Add(
                                    activityKey))
                                activityDupEmitted++;
                        }
                        else if (status == "shown")
                        {
                            if (!activityShown.Add(
                                    activityKey))
                                activityDupDisplay++;
                        }
                        else if (status == "not_shown")
                        {
                            if (!activityNotShown.Add(
                                    activityKey))
                                activityDupDisplay++;
                        }
                        else
                            activityUnknownDisplay++;
                    }
                }
                // mon1237: legacy detail-only checkId/host/
                // auditCategory/critical counted nowhere while
                // other facets fall back to detail tokens.
                string checkId = FirstNonEmpty(
                    SafeString(ev["checkId"]),
                    RuntimeDiagnosticJournal.ExtractDetailToken(
                        SafeString(ev["detail"]) ?? "", "checkId"));
                if (!string.IsNullOrWhiteSpace(checkId))
                    // mon0937: byCheck split A.Slow/a.slow.
                    Increment(byCheck,
                        checkId.Trim().ToLowerInvariant(), 80);
                // Structured fields, with detail-token fallback so bug
                // files written before these fields existed still count.
                string evDetail = SafeString(ev["detail"]) ?? "";
                string tool = FirstNonEmpty(
                    SafeString(ev["tool"]),
                    RuntimeDiagnosticJournal.ExtractDetailToken(evDetail, "tool"));
                if (!string.IsNullOrEmpty(tool))
                {
                    tool = FoldToken(tool);
                    IncrementBounded(byTool, tool, 512);
                }
                string capability = FirstNonEmpty(
                    SafeString(ev["capability"]),
                    RuntimeDiagnosticJournal.ExtractDetailToken(evDetail, "capability"));
                if (!string.IsNullOrEmpty(capability))
                {
                    capability = FoldToken(capability);
                    IncrementBounded(byCapability, capability, 512);
                }
                string skill = FirstNonEmpty(
                    SafeString(ev["skill"]),
                    RuntimeDiagnosticJournal.ExtractDetailToken(evDetail, "skill"));
                if (!string.IsNullOrEmpty(skill))
                    foreach (string one in skill.Split('+'))
                        if (one.Trim().Length > 0)
                            IncrementBounded(bySkill,
                                FoldToken(one), 512, 160);
                string mode = FirstNonEmpty(
                    SafeString(ev["mode"]),
                    RuntimeDiagnosticJournal.ExtractDetailToken(evDetail, "mode"));
                if (!string.IsNullOrEmpty(mode))
                {
                    mode = FoldToken(mode);
                    IncrementBounded(byMode, mode, 64);
                }
                // mon0237: stored critical="true" counted 0.
                if (SafeBool(ev["critical"]) ||
                    // mon1337: legacy errorCode particles were
                    // not critical in the summary either.
                    (!string.IsNullOrEmpty(FirstNonEmpty(
                        SafeString(ev["errorCode"]),
                        RuntimeDiagnosticJournal
                            .ExtractDetailToken(
                                evDetail, "errorCode"))) &&
                     !string.Equals(FirstNonEmpty(
                        SafeString(ev["errorCode"]),
                        RuntimeDiagnosticJournal
                            .ExtractDetailToken(
                                evDetail, "errorCode")), "None",
                        StringComparison.OrdinalIgnoreCase)) ||
                    string.Equals(RuntimeDiagnosticJournal
                        .ExtractDetailToken(evDetail, "critical"),
                        "true", StringComparison.OrdinalIgnoreCase) ||
                    // Writer makes every error/fatal critical;
                    // a legacy event without the field is too.
                    severity == "error" || severity == "fatal")
                    criticalCount++;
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
                    string value = FirstNonEmpty(
                        SafeString(ev[pair.Key]),
                        RuntimeDiagnosticJournal.ExtractDetailToken(evDetail, pair.Key));
                    if (!string.IsNullOrEmpty(value))
                    {
                        // mon0907 backlog: bySheet displayed
                        // the _enc_ storage form; decode for
                        // display (distinct names stay
                        // distinct JSON keys).
                        if (pair.Key == "sheet")
                            IncrementSheetDisplay(pair.Value,
                                RuntimeDiagnosticJournal
                                    .DecodeSheetToken(value));
                        else if (pair.Key == "model" ||
                                 pair.Key == "property")
                            // Display facets: model ids and
                            // canonical PascalCase Office
                            // property names keep case, trim only.
                            IncrementBounded(pair.Value,
                                value.Trim(), 512,
                                pair.Key == "model" ? 160 : 100);
                        else
                            IncrementBounded(pair.Value,
                                FoldToken(value), 512, 100);
                    }
                }
                foreach (var pair in new[]
                {
                    new KeyValuePair<string,JObject>("transition", byTransition),
                    new KeyValuePair<string,JObject>("checkKind", byCheckKind),
                    new KeyValuePair<string,JObject>("provenance", byProvenance),
                    new KeyValuePair<string,JObject>("aspect", byAspect)
                })
                {
                    string value = FirstNonEmpty(
                        SafeString(ev[pair.Key]),
                        RuntimeDiagnosticJournal.ExtractDetailToken(
                            evDetail, pair.Key));
                    if (!string.IsNullOrEmpty(value))
                        IncrementBounded(pair.Value,
                            FoldToken(value), 512);
                }
                if (operationKey == "page_setup")
                {
                    string prop = FirstNonEmpty(
                        SafeString(ev["property"]),
                        RuntimeDiagnosticJournal.ExtractDetailToken(
                            evDetail, "property")) ?? "unknown";
                    IncrementBounded(byPropertyStatus,
                        prop.Trim() + ":" + status, 512);
                }
                string host = FirstNonEmpty(SafeString(ev["host"]),
                    RuntimeDiagnosticJournal.ExtractDetailToken(
                        evDetail, "host"));
                if (!string.IsNullOrEmpty(host))
                    IncrementBounded(byHost,
                        CanonicalHost(CleanToken(host, 32)), 64);
                string auditCategory = FirstNonEmpty(
                    SafeString(ev["auditCategory"]),
                    RuntimeDiagnosticJournal.ExtractDetailToken(
                        evDetail, "auditCategory"));
                if (!string.IsNullOrEmpty(auditCategory))
                    IncrementBounded(byAuditCategory,
                        FoldToken(auditCategory), 64);
                // mon0937d27: the stored outcome
                // particle overrode worse evidence:
                // outcome=success with verified=false,
                // failedWrites>0 or a failed status
                // counted as clean success, and a
                // garbage outcome got its own bucket.
                // Worst evidence wins; only a valid
                // particle may raise "other".
                string derivedOutcome =
                    RuntimeDiagnosticJournal.OutcomeOf(
                        status, evDetail);
                bool verifiedBad = false;
                JToken verifiedToken = ev["verified"];
                if (verifiedToken != null &&
                    verifiedToken.Type !=
                        JTokenType.Null &&
                    !(verifiedToken.Type ==
                          JTokenType.String &&
                      string.IsNullOrWhiteSpace(
                          (string)verifiedToken)))
                {
                    bool verifiedValue;
                    verifiedBad = !TryBoolParticle(
                        verifiedToken, out verifiedValue) ||
                        !verifiedValue;
                }
                bool failedWritesBad = false;
                JToken failedToken = ev["failedWrites"];
                if (failedToken != null &&
                    failedToken.Type != JTokenType.Null &&
                    !(failedToken.Type ==
                          JTokenType.String &&
                      string.IsNullOrWhiteSpace(
                          (string)failedToken)))
                {
                    long failedValue;
                    failedWritesBad =
                        !TryIntegralField("failedWrites",
                            failedToken, out failedValue) ||
                        failedValue != 0;
                }
                if ((verifiedBad || failedWritesBad) &&
                    derivedOutcome != "failure")
                    derivedOutcome = "ambiguous";
                string storedOutcome = (SafeString(
                    ev["outcome"]) ?? "")
                    .Trim().ToLowerInvariant();
                string outcome;
                if (storedOutcome != "success" &&
                    storedOutcome != "failure" &&
                    storedOutcome != "ambiguous" &&
                    storedOutcome != "other")
                    outcome = derivedOutcome;
                else if (derivedOutcome == "failure" ||
                         storedOutcome == "failure")
                    outcome = "failure";
                else if (derivedOutcome == "ambiguous" ||
                         storedOutcome == "ambiguous")
                    outcome = "ambiguous";
                else if (storedOutcome == "success" ||
                         derivedOutcome == "success")
                    outcome = "success";
                else outcome = "other";
                if (outcome == "other" && operationKey != "imperfection" &&
                    (severity == "error" || severity == "fatal" ||
                     severity == "warning"))
                    outcome = "failure";
                Increment(outcomeCounts, outcome, 32);
                if (outcome == "ambiguous") ambiguousCount++;
                else if (outcome == "success") successCount++;
                // mon1807d26: hand list missed capability/
                // skill/provider/tool/mode/stage stamps;
                // any *Truncated stamp counts.
                if (SafeBool(ev["truncated"]) ||
                    AnyTruncationStamp(ev) ||
                    InnerTruncated(ev))
                    truncatedCount++;
                // mon0537d27: present-but-unusable
                // repeatCount (0/negative/garbage/
                // fractional) silently read as 1 (or a
                // truncated 2 for 2.5); count it and use
                // the honest single occurrence everywhere.
                bool repeatInvalid;
                int repeatValue = ValidRepeatCount(
                    ev["repeatCount"], out repeatInvalid);
                if (repeatInvalid) invalidRepeatCount++;
                repeatTotal = Math.Min(int.MaxValue, repeatTotal +
                    Math.Max(0, repeatValue - 1));
                string tsUtc = SafeString(ev["tsUtc"]);
                // First/last are min/max EFFECTIVE time (tsUtc and
                // dedupe lastSeenUtc), not array ends: a deduped
                // repeat keeps its old array position.
                // mon0537d27: lastSeenUtc had no integrity
                // class and future effective times poisoned
                // first/last. Classify lastSeen like tsUtc
                // (absent/empty = legacy, never invalid).
                DateTime parsedTsUtc = DateTime.MinValue;
                bool tsParsedOk = tsUtc != null &&
                    TryParseUtc(tsUtc, out parsedTsUtc);
                JToken lastSeenToken = ev["lastSeenUtc"];
                string lastSeenText =
                    SafeString(lastSeenToken);
                DateTime parsedLastSeen;
                bool lastSeenParsedOk = false;
                if (lastSeenToken != null &&
                    lastSeenToken.Type != JTokenType.Null &&
                    !(lastSeenToken.Type ==
                          JTokenType.String &&
                      string.IsNullOrWhiteSpace(lastSeenText)))
                {
                    if (lastSeenText == null ||
                        !TryParseUtc(lastSeenText,
                            out parsedLastSeen))
                    {
                        invalidLastSeenCount++;
                        parsedLastSeen = DateTime.MinValue;
                    }
                    else
                    {
                        lastSeenParsedOk = true;
                        if (parsedLastSeen > futureCutoffUtc)
                            futureLastSeenCount++;
                        if (tsParsedOk &&
                            parsedLastSeen < parsedTsUtc)
                            lastSeenBeforeTsCount++;
                    }
                }
                else
                    parsedLastSeen = DateTime.MinValue;
                foreach (DateTime candidate in new[]
                    { tsParsedOk ? parsedTsUtc
                          : DateTime.MinValue,
                      lastSeenParsedOk ? parsedLastSeen
                          : DateTime.MinValue })
                {
                    // Future candidates stay in first/last:
                    // the chronology floor is max effective
                    // time (mon2037a); the future counters
                    // above name them untrustworthy.
                    if (candidate == DateTime.MinValue)
                        continue;
                    if (candidate < firstTs) firstTs = candidate;
                    if (candidate > lastTs) lastTs = candidate;
                }
                // mon0237: summary bypassed the 30-day cap writers
                // apply; a legacy/hand-edited huge duration poisoned
                // total/slowest forever.
                long duration = CapDurationMs(SafeLong(ev["durationMs"], 0));
                // mon0607: a request_phase heartbeat's durationMs
                // is the cumulative phaseElapsedMs snapshot, not
                // an event duration: 10s+20s heartbeats of one
                // 20s wait summed totalDurationMs to 30s. Totals
                // take the per-trace delta (decrease = new wait
                // instance); slowest keeps the true snapshot.
                long durationContribution = duration;
                // mon1137: trace/session/phase case split the
                // cumulative groups, double-counting one wait.
                string durationTrace =
                    FoldToken(SafeString(ev["traceId"]));
                // mon0637: traceless heartbeats (traceId
                // "no-trace") skipped delta grouping, so one
                // cumulative wait summed in full per heartbeat
                // and again at the previous-phase transition.
                // Group them by session: sequential cumulative
                // snapshots of one phase are one wait; the
                // transition below closes the group.
                if (string.IsNullOrEmpty(durationTrace) ||
                    durationTrace == "no-trace")
                    durationTrace = "session:" +
                        SessionIdentity(ev);
                if (status == "heartbeat")
                {
                    string hbPhase = PhaseIdentity(ev);
                    if (hbPhase.Length == 0)
                        hbPhase = FoldToken(
                            RuntimeDiagnosticJournal
                                .ExtractDetailToken(
                                    SafeString(ev["detail"]) ??
                                    SafeString(ev["message"]),
                                    "waitingFor"));
                    string hbKey = SessionIdentity(ev) +
                        "|" + durationTrace + "|" + hbPhase;
                    long hbPrev;
                    heartbeatByTrace.TryGetValue(hbKey,
                        out hbPrev);
                    if (duration > hbPrev)
                        heartbeatByTrace[hbKey] = duration;
                }
                JToken phaseElapsedToken = ev["phaseElapsedMs"];
                if (operationKey == "request_phase" &&
                    (IsValidMsToken(phaseElapsedToken) ||
                     DetailMs(ev, "phaseElapsedMs") >= 0))
                {
                    string group =
                        SessionIdentity(ev) +
                        "|" + durationTrace + "|" +
                        PhaseIdentity(ev);
                    long seenDuration;
                    if (cumulativeDuration.TryGetValue(group,
                            out seenDuration) &&
                        duration >= seenDuration)
                        durationContribution =
                            duration - seenDuration;
                    cumulativeDuration[group] = duration;
                }
                long repeatDurationTotal = Math.Max(0, SafeLong(
                    ev["repeatDurationMs"], 0));
                if (repeatDurationTotal > durationContribution &&
                    operationKey != "request_phase")
                    durationContribution = repeatDurationTotal;
                totalDurationMs = AddSaturating(totalDurationMs,
                    durationContribution);
                if (duration > 0)
                {
                    string catKey = EscapeOverflowKey(
                        CleanToken(category, 64));
                    if (durationByCategory[catKey] == null &&
                        durationByCategory.Count >= 512 &&
                        !IsOverflowFamilyKey(catKey))
                        catKey = "other_omitted";
                    if (durationContribution > 0)
                        durationByCategory[catKey] = AddSaturating(
                            SafeLong(durationByCategory[catKey], 0),
                            durationContribution);
                    slowest.Add(new JObject
                    {
                        ["operation"] = CleanToken(operation, 80),
                        ["category"] = CleanToken(category, 32),
                        ["status"] = CleanToken(status, 64),
                        ["tool"] = tool == null ? null : CleanToken(tool, 100),
                        ["capability"] = capability == null ? null
                            : CleanToken(capability, 100),
                        ["durationMs"] = duration,
                        // mon0707: raw ts fields copied a
                        // credential-shaped stored value into
                        // the summary verbatim.
                        ["tsUtc"] = CleanUtcStamp(tsUtc),
                        ["tsLocal"] = CleanLocalStamp(
                            ev["tsLocal"], tsUtc)
                    });
                }
                // Wait-phase attribution: prefer the structured
                // waitingFor/waitMs captured from the untruncated
                // detail at record time. The detail fallback (old
                // documents) rejects a token running into the
                // truncation marker instead of inventing a phase
                // from its surviving prefix. A phase with no
                // reported duration counts as unknown, never as a
                // measured zero; waitingFor=none is not a wait.
                string detail = SafeString(ev["detail"]) ?? SafeString(ev["message"]) ?? "";
                // mon0937: waitingFor=" none " was not the
                // no-wait token and invented a "none" phase.
                string waitingFor = (FirstNonEmpty(
                    SafeString(ev["waitingFor"]),
                    ExtractWaitPhase(detail)) ?? "").Trim();
                if (!string.IsNullOrEmpty(waitingFor) &&
                    !string.Equals(waitingFor, "none",
                        StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(waitingFor, "unknown",
                        StringComparison.OrdinalIgnoreCase))
                {
                    string waitKey = EscapeOverflowKey(
                        CleanToken(waitingFor, 64)
                        .ToLowerInvariant());
                    if (waitPhaseMs[waitKey] == null &&
                        waitPhaseUnknown[waitKey] == null &&
                        DistinctWaitPhaseKeys(waitPhaseMs,
                            waitPhaseUnknown) >= 512 &&
                        !IsOverflowFamilyKey(waitKey))
                        waitKey = "other_omitted";
                    // Phase occurrence count incl. measured
                    // zero-duration phases (integration
                    // mon2007).
                    waitPhaseCounts[waitKey] =
                        ((int?)waitPhaseCounts[waitKey] ?? 0) + 1;
                    JToken waitMsToken = ev["waitMs"];
                    // mon1337: legacy detail-only waitMs is the
                    // phaseElapsedMs detail token.
                    long legacyWaitMs = IsValidMsToken(waitMsToken)
                        ? -1 : DetailMs(ev, "phaseElapsedMs");
                    if (legacyWaitMs >= 0)
                        waitMsToken = new JValue(legacyWaitMs);
                    // mon0237: negative waitMs was clamped to a
                    // measured zero (invented evidence) and huge
                    // waitMs bypassed the 30-day cap.
                    if (IsValidMsToken(waitMsToken))
                    {
                        long waitValue =
                            CapDurationMs(SafeLong(waitMsToken, 0));
                        // mon0307: phaseElapsedMs is cumulative
                        // since phase start; summing one trace's
                        // heartbeats (10+20+30) double-counted a
                        // 30s wait as 60s. Contribute the delta;
                        // a decrease is a new wait instance.
                        string waitTrace =
                            FoldToken(SafeString(ev["traceId"]));
                        if (string.IsNullOrEmpty(waitTrace) ||
                            waitTrace == "no-trace")
                            waitTrace = "session:" +
                                SessionIdentity(ev);
                        if (IsValidMsToken(ev["phaseElapsedMs"]) ||
                            DetailMs(ev, "phaseElapsedMs") >= 0)
                        {
                            string group = SessionIdentity(ev) +
                                "|" + waitTrace + "|" + waitKey +
                                "|" + PhaseIdentity(ev);
                            long seen;
                            if (cumulativeWait.TryGetValue(group,
                                    out seen) && waitValue >= seen)
                                waitValue -= seen;
                            cumulativeWait[group] =
                                CapDurationMs(SafeLong(waitMsToken, 0));
                        }
                        waitPhaseMs[waitKey] = AddSaturating(
                            SafeLong(waitPhaseMs[waitKey], 0), waitValue);
                    }
                    // mon2307: never invent phase duration from
                    // a generic event's total duration; only a
                    // request_phase event's duration IS the phase
                    // duration. Otherwise unreported = unknown.
                    // A duration-only heartbeat's durationMs is
                    // a cumulative snapshot, not an additive
                    // phase duration: adding it here double-
                    // counted the wait already reported in
                    // heartbeatDurationMs (integration mon0237).
                    // Structured phaseElapsedMs/waitMs
                    // heartbeats take the delta path above.
                    else if (status == "heartbeat")
                    {
                        // Counted in heartbeatDurationMs.
                    }
                    else if (duration > 0 &&
                        operationKey == "request_phase")
                        waitPhaseMs[waitKey] = AddSaturating(
                            SafeLong(waitPhaseMs[waitKey], 0), duration);
                    else
                        waitPhaseUnknown[waitKey] =
                            ((int?)waitPhaseUnknown[waitKey] ?? 0) + 1;
                }
                // mon0607: a transition reports the COMPLETED
                // previous phase (previousPhase/previousElapsedMs)
                // while waitingFor/waitMs describe the new phase
                // at ~0. The finished wait was never attributed:
                // short phases with no heartbeat vanished and the
                // tail after the last heartbeat was lost, incl.
                // the final phase before complete (waitingFor=
                // none). Attribute the delta over heartbeats
                // already counted for that trace/phase.
                string previousPhase = FirstNonEmpty(
                    SafeString(ev["previousPhase"]),
                    RuntimeDiagnosticJournal.ExtractDetailToken(
                        evDetail, "previousPhase"));
                long previousElapsed = -1;
                JToken previousElapsedToken =
                    ev["previousElapsedMs"];
                if (IsValidMsToken(previousElapsedToken))
                    previousElapsed =
                        SafeLong(previousElapsedToken, -1);
                else
                {
                    string previousElapsedText =
                        RuntimeDiagnosticJournal.ExtractDetailToken(
                            evDetail, "previousElapsedMs");
                    long parsedPrevious;
                    if (previousElapsedText != null &&
                        long.TryParse(previousElapsedText,
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture,
                            out parsedPrevious))
                        previousElapsed = parsedPrevious;
                }
                if (!string.IsNullOrEmpty(previousPhase) &&
                    previousElapsed >= 0 &&
                    Array.IndexOf(OMNIX.Core.Agent
                        .RequestPhaseTracker.KnownPhases,
                        previousPhase.Trim().ToLowerInvariant())
                        >= 0)
                {
                    string previousWait = OMNIX.Core.Agent
                        .RequestPhaseTracker.WaitingFor(
                            previousPhase);
                    // mon1337: exiting a waitingFor=none phase
                    // (no_valid_answer/terminal) never closed
                    // its duration group, so the next instance
                    // counted as a delta over the closed wait.
                    // Close for every known previous phase; only
                    // wait attribution stays gated below.
                    {
                        string closeTrace =
                            FoldToken(SafeString(ev["traceId"]));
                        if (string.IsNullOrEmpty(closeTrace) ||
                            closeTrace == "no-trace")
                            closeTrace = "session:" +
                                SessionIdentity(ev);
                        cumulativeDuration.Remove(
                            SessionIdentity(ev) + "|" +
                            closeTrace + "|" +
                            FoldToken(previousPhase));
                    }
                    if (!string.IsNullOrEmpty(previousWait) &&
                        previousWait != "none" &&
                        previousWait != "unknown")
                    {
                        string previousKey = EscapeOverflowKey(
                            CleanToken(
                            previousWait, 64).ToLowerInvariant());
                        if (waitPhaseMs[previousKey] == null &&
                            waitPhaseUnknown[previousKey] == null &&
                            DistinctWaitPhaseKeys(waitPhaseMs,
                                waitPhaseUnknown) >= 512 &&
                            !IsOverflowFamilyKey(previousKey))
                            previousKey = "other_omitted";
                        // 7-day sanity clamp (integration
                        // mon0237): the 30-day duration cap
                        // let one foreign huge completed-wait
                        // value poison waitPhaseMs.
                        long previousValue = Math.Min(
                            7L * 24 * 3600 * 1000,
                            CapDurationMs(previousElapsed));
                        string previousTrace =
                            FoldToken(SafeString(ev["traceId"]));
                        if (string.IsNullOrEmpty(previousTrace) ||
                            previousTrace == "no-trace")
                            previousTrace = "session:" +
                                SessionIdentity(ev);
                        {
                            string group = SessionIdentity(ev) +
                                "|" +
                                previousTrace + "|" + previousKey +
                                "|" + FoldToken(previousPhase);
                            long seenWait;
                            if (cumulativeWait.TryGetValue(group,
                                    out seenWait))
                                // mon0637: previousElapsed is
                                // the completed phase total;
                                // below the heartbeat already
                                // counted (clock skew) it adds
                                // nothing, never its full value
                                // on top.
                                previousValue =
                                    previousValue >= seenWait
                                        ? previousValue - seenWait
                                        : 0;
                            // The phase is complete: close the
                            // cumulative groups so a later wait
                            // in the same trace/session/phase
                            // counts fresh instead of as a
                            // delta over this closed wait.
                            cumulativeWait.Remove(group);
                            cumulativeDuration.Remove(
                                SessionIdentity(ev) + "|" +
                                previousTrace + "|" +
                                FoldToken(previousPhase));
                        }
                        // mon0937: previousElapsedMs=0 is a
                        // measured zero-length phase; skipping
                        // it left neither measured nor unknown.
                        waitPhaseMs[previousKey] =
                            AddSaturating(SafeLong(
                                waitPhaseMs[previousKey], 0),
                                previousValue);
                    }
                }
                // Imperfections are warning-severity by design but
                // are not failures; counting them inflated
                // failureCount and could become lastFailure.
                bool imperfection = operationKey == "imperfection" &&
                    severity != "error" && severity != "fatal";
                bool failure = !imperfection &&
                    operationKey != "diagnosis" &&
                    operationKey != "dual_monitor_disagreement" &&
                    (severity == "error" || severity == "fatal" ||
                    severity == "warning" ||
                    // mon1237: outcome=failure at info severity
                    // counted in outcomeCounts but was no
                    // failure (no lastFailure/rootCauses).
                    outcome == "failure" ||
                    RuntimeDiagnosticJournal.IsFailureStatus(status) ||
                    RuntimeDiagnosticJournal.IsFailureEvent(operationKey, status));
                if (failure)
                {
                    failureCount++;
                    // mon1537d26: failureCount counts stored
                    // events; occurrences are repeat-weighted.
                    bool repeatInvalid2;
                    failureOccurrences = Math.Min(int.MaxValue,
                        failureOccurrences + ValidRepeatCount(
                            ev["repeatCount"],
                            out repeatInvalid2));
                    // mon0607: identity/copied fields were
                    // DeepCloned verbatim from the stored event,
                    // so a legacy/hand-edited credential in
                    // provider/rootCause/evidence/host/traceId
                    // was copied into the stored summary
                    // lastFailure/rootCauses. Sanitize exactly
                    // like the writers; cause identity below
                    // reads these sanitized values.
                    var failureObj = new JObject
                    {
                        ["id"] = SafeString(ev["id"]) == null
                            ? null : CleanToken(
                                SafeString(ev["id"]), 100),
                        ["fingerprint"] =
                            SafeString(ev["fingerprint"]) == null
                            ? null : CleanToken(
                                SafeString(ev["fingerprint"]), 100),
                        ["repeatCount"] = repeatValue,
                        ["tsUtc"] = CleanUtcStamp(tsUtc),
                        ["tsLocal"] = CleanLocalStamp(
                            ev["tsLocal"], tsUtc),
                        // mon0707: seq DeepCloned raw; a
                        // wrong-typed seq carried arbitrary
                        // (credential-shaped) content into
                        // lastFailure/rootCauses.
                        // mon0807d27: SafeLong still
                        // truncated a fractional seq.
                        ["seq"] = IntegralFieldToken(
                            "seq", ev["seq"]),
                        ["sessionId"] =
                            SafeString(ev["sessionId"]) == null
                            ? null : CleanToken(
                                SafeString(ev["sessionId"]), 64),
                        ["traceId"] =
                            SafeString(ev["traceId"]) == null
                            ? null : CleanToken(
                                SafeString(ev["traceId"]), 80),
                        ["severity"] = CleanToken(severity, 16),
                        ["category"] = CleanToken(category, 32),
                        ["operation"] = CleanToken(operation, 80),
                        ["status"] = CleanToken(status, 64),
                        ["summary"] = CleanText(
                            SafeString(ev["summary"]) ?? SafeString(ev["message"]), 240),
                        ["durationMs"] = duration,
                        ["host"] = host == null
                            ? null : CanonicalHost(CleanToken(
                                host, 32)),
                        ["officeVersion"] = CleanText(
                            SafeString(ev["officeVersion"]), 40),
                        ["detail"] = CleanText(detail, 900)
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
                        "explicit", "activityId",
                        "threadId", "thread", "processId",
                        "transition",
                        "fromState", "toState", "stepId", "stepIndex",
                        "stepCount", "attempt", "checkKind",
                        "checkKinds", "checkCount", "provenance",
                        "aspect", "surface", "waitingFor", "waitMs",
                        // mon2137d26: truncation/clamp/wait
                        // stamps dropped from lastFailure.
                        "phaseElapsedMs", "previousPhase",
                        "previousElapsedMs", "detailTruncated",
                        "detailChars", "durationMsCapped",
                        "waitMsCapped",
                        "previousElapsedMsCapped",
                        "phaseElapsedMsCapped", "truncated",
                        "originalChars", "recordedChars",
                        "evidenceTruncated", "evidenceChars",
                        "elapsedMs", "stepMs", "totalMs"
                    })
                        if (ev[field] != null)
                        {
                            // Copied-field bloat bounded
                            // (integration mon2107): a 1MB
                            // target cloned whole into
                            // summary/rootCauses.
                            string copiedText = ev[field]
                                .ToString(Formatting.None);
                            failureObj[field] =
                                copiedText.Length > 2000
                                ? (JToken)new JObject
                                {
                                    ["truncatedField"] = field,
                                    ["originalChars"] =
                                        copiedText.Length
                                }
                                : ev[field].DeepClone();
                        }
                    if (string.IsNullOrWhiteSpace(SafeString(failureObj["tool"])) && tool != null)
                        failureObj["tool"] = CleanToken(tool, 100);
                    if (string.IsNullOrWhiteSpace(SafeString(failureObj["capability"])) && capability != null)
                        failureObj["capability"] = CleanToken(capability, 100);
                    if (string.IsNullOrWhiteSpace(SafeString(failureObj["skill"])) && skill != null)
                        failureObj["skill"] = CleanToken(skill, 160);
                    if (string.IsNullOrWhiteSpace(SafeString(failureObj["mode"])) && mode != null)
                        failureObj["mode"] = CleanToken(mode, 32);
                    if (string.IsNullOrWhiteSpace(
                            SafeString(failureObj["outcome"])))
                        failureObj["outcome"] = outcome;
                    // mon0607: legacy detail-only fields counted
                    // in byRootCause/byProvider/byStage but were
                    // dropped from the root cause itself (only
                    // tool/capability/skill/mode backfilled).
                    foreach (string field in new[]
                    {
                        "provider", "model", "rootCause", "stage",
                        "sheet", "property", "phase", "step",
                        "target", "transition", "fromState",
                        "toState", "checkKind", "provenance",
                        "aspect", "surface", "auditCategory",
                        "checkId", "errorCode"
                    })
                        if (string.IsNullOrWhiteSpace(
                                SafeString(failureObj[field])))
                        {
                            string fromDetail =
                                RuntimeDiagnosticJournal
                                    .ExtractDetailToken(
                                        evDetail, field);
                            if (!string.IsNullOrEmpty(fromDetail))
                                failureObj[field] = fromDetail;
                        }
                    foreach (string field in new[]
                    {
                        "whyNoValidAnswer", "provider", "errorCode",
                        "checkId", "tool", "capability", "skill",
                        "mode", "auditCategory", "stage", "sheet",
                        "property", "rootCause", "phase", "step",
                        "target", "transition", "fromState",
                        "toState", "stepId", "checkKind",
                        "checkKinds",
                        "provenance", "aspect", "surface",
                        "waitingFor", "hresultHex", "outcome",
                        "previousPhase"
                    })
                    {
                        string value =
                            SafeString(failureObj[field]);
                        if (value != null)
                            failureObj[field] = CleanToken(value,
                                field == "skill" ? 160 : 100);
                    }
                    // mon0807: checkKinds was the one copied
                    // field in no sanitizer list: a stored
                    // credential-shaped/nested value reached
                    // lastFailure/rootCauses verbatim.
                    if (failureObj["checkKinds"] != null &&
                        SafeString(failureObj["checkKinds"]) == null)
                        failureObj.Remove("checkKinds");
                    foreach (string field in new[]
                    {
                        "errorType", "exceptionType",
                        "exceptionMessage", "model", "range",
                        "valueKind", "expected", "observed",
                        "before"
                    })
                    {
                        string value =
                            SafeString(failureObj[field]);
                        if (value != null)
                            failureObj[field] = CleanText(value,
                                field == "exceptionMessage"
                                    ? 1000 : 200);
                    }
                    if (failureObj["evidence"] != null)
                    {
                        string evidenceText =
                            SafeString(failureObj["evidence"]);
                        failureObj["evidence"] =
                            evidenceText != null
                            ? (JToken)CleanText(evidenceText, 900)
                            : RedactToken(failureObj["evidence"]);
                    }
                    // mon0237: copied waitMs verbatim exported
                    // negative/huge waits in lastFailure/rootCauses.
                    if (failureObj["waitMs"] != null)
                    {
                        // mon0637d27: fractional waitMs
                        // exported truncated; drop it like
                        // the negative clamp below.
                        long copiedWait =
                            IsValidMsToken(failureObj["waitMs"])
                                ? SafeLong(
                                    failureObj["waitMs"], -1)
                                : -1;
                        // mon2137d26: negative clamp was
                        // silent in lastFailure.
                        if (copiedWait < 0)
                        {
                            failureObj.Remove("waitMs");
                            failureObj["waitMsCapped"] = true;
                        }
                        else
                        {
                            if (copiedWait > MaxDurationMs)
                                failureObj["waitMsCapped"] =
                                    true;
                            failureObj["waitMs"] =
                                CapDurationMs(copiedWait);
                        }
                    }
                    // mon2137d26: summary duration clamp
                    // (negative/huge legacy) unstamped.
                    {
                        long rawDur = SafeLong(
                            ev["durationMs"], 0);
                        if (rawDur < 0 ||
                            rawDur > MaxDurationMs)
                            failureObj["durationMsCapped"] =
                                true;
                    }
                    // mon0707: typed fields DeepCloned raw above
                    // (successfulWrites/verified/activityId/
                    // hresult/...): a wrong-typed stored value
                    // carried arbitrary credential-shaped
                    // content into the summary. Keep only the
                    // typed value; garbage is dropped, not copied.
                    foreach (string field in new[]
                    {
                        "successfulWrites", "failedWrites",
                        "activityId", "threadId", "thread",
                        "processId", "stepIndex",
                        "stepCount",
                        "attempt", "checkCount", "hresult",
                        "phaseElapsedMs", "previousElapsedMs",
                        "detailChars", "originalChars",
                        "recordedChars", "evidenceChars",
                        "elapsedMs", "stepMs", "totalMs"
                    })
                        if (failureObj[field] != null)
                        {
                            // mon0637d27: fractional phase
                            // ms exported rounded/truncated;
                            // integral negative evidence
                            // stays as recorded.
                            long integralCheck;
                            if ((field == "phaseElapsedMs" ||
                                 field ==
                                     "previousElapsedMs") &&
                                !IsValidMsToken(
                                    failureObj[field]) &&
                                !ValidIntegralToken(
                                    failureObj[field],
                                    -9007199254740991L, -1,
                                    out integralCheck))
                            {
                                failureObj.Remove(field);
                                continue;
                            }
                            // mon0707d27: fractional
                            // elapsed was truncated by
                            // SafeLong into lastFailure;
                            // step/total never reached it.
                            // Same integral rule as waitMs,
                            // capped like durationMs.
                            if ((field == "elapsedMs" ||
                                 field == "stepMs" ||
                                 field == "totalMs") &&
                                !IsValidMsToken(
                                    failureObj[field]))
                            {
                                failureObj.Remove(field);
                                continue;
                            }
                            // mon0807d27: SafeLong
                            // truncated fractional
                            // activity/step/attempt/
                            // check/write/hresult/chars
                            // values into lastFailure.
                            // One integral rule for every
                            // typed field; unusable is
                            // dropped, never invented.
                            long typed;
                            if (field == "elapsedMs" ||
                                field == "stepMs" ||
                                field == "totalMs")
                                // IsValidMsToken above
                                // already proved integral
                                // >= 0; over-cap clamps
                                // instead of dropping.
                                failureObj[field] =
                                    CapDurationMs(SafeLong(
                                        failureObj[field],
                                        0));
                            else if (!TryIntegralField(
                                    field,
                                    failureObj[field],
                                    out typed))
                                failureObj.Remove(field);
                            else failureObj[field] = typed;
                        }
                    foreach (string field in new[]
                    {
                        "verified", "explicit", "critical",
                        "detailTruncated", "durationMsCapped",
                        "waitMsCapped",
                        "previousElapsedMsCapped",
                        "phaseElapsedMsCapped", "truncated",
                        "evidenceTruncated"
                    })
                        if (failureObj[field] != null)
                        {
                            // mon1237: numeric verified=1/
                            // critical=1 dropped here too.
                            // mon0807d27: a fractional
                            // float truncated to a bool;
                            // one bool-particle rule.
                            bool boolParticle;
                            if (TryBoolParticle(
                                    failureObj[field],
                                    out boolParticle))
                                failureObj[field] =
                                    boolParticle;
                            else failureObj.Remove(field);
                        }
                    // mon0907d27: lastFailure carries
                    // both thread spellings; a conflict
                    // is flagged, threadId canonical.
                    if (failureObj["thread"] != null &&
                        failureObj["threadId"] != null &&
                        SafeLong(failureObj["thread"], -1) !=
                            SafeLong(
                                failureObj["threadId"], -2))
                    {
                        failureObj["thread"] =
                            failureObj["threadId"]
                                .DeepClone();
                        failureObj["threadConflict"] = true;
                    }
                    else if (failureObj["thread"] != null &&
                             failureObj["threadId"] == null)
                        failureObj["threadId"] =
                            failureObj["thread"].DeepClone();
                    else if (failureObj["threadId"] != null &&
                             failureObj["thread"] == null)
                        failureObj["thread"] =
                            failureObj["threadId"]
                                .DeepClone();
                    // mon0907 backlog: lastFailure/rootCauses
                    // sheet was the _enc_ storage form.
                    if (SafeString(failureObj["sheet"]) != null)
                        failureObj["sheet"] = CleanText(
                            RuntimeDiagnosticJournal.DecodeSheetToken(
                                SafeString(failureObj["sheet"])), 100);
                    var nestedInstall = ev["installEvents"] as JArray;
                    if (nestedInstall != null)
                    {
                        var installErrors = new JArray();
                        foreach (JToken item in nestedInstall)
                        {
                            var entry = item as JObject;
                            if (entry == null) continue;
                            // mon0407: importer counts
                            // critical/warn; summary filter
                            // accepted only error/fatal/warning.
                            string entrySeverity = (
                                SafeString(entry["Severity"]) ??
                                SafeString(entry["severity"]) ?? "")
                                .Trim().ToLowerInvariant();
                            if (entrySeverity == "error" ||
                                entrySeverity == "fatal" ||
                                entrySeverity == "critical" ||
                                entrySeverity == "warning" ||
                                entrySeverity == "warn")
                                installErrors.Add(CleanText(
                                    SafeString(entry["Message"]) ??
                                    SafeString(entry["message"]) ?? "", 300));
                            if (installErrors.Count >= 5)
                            {
                                // mon2307: cap must say how many
                                // installer errors were left out.
                                int omittedInstall = 0;
                                bool pastCap = false;
                                foreach (JToken rest in nestedInstall)
                                {
                                    if (rest == item) pastCap = true;
                                    else if (pastCap)
                                    {
                                        var restEntry = rest as JObject;
                                        if (restEntry == null) continue;
                                        string restSeverity = (
                                            SafeString(restEntry["Severity"]) ??
                                            SafeString(restEntry["severity"]) ??
                                            "").Trim().ToLowerInvariant();
                                        if (restSeverity == "error" ||
                                            restSeverity == "fatal" ||
                                            restSeverity == "critical" ||
                                            restSeverity == "warning" ||
                                            restSeverity == "warn")
                                            omittedInstall++;
                                    }
                                }
                                if (omittedInstall > 0)
                                    failureObj["installErrorsOmitted"] =
                                        omittedInstall;
                                break;
                            }
                        }
                        if (installErrors.Count > 0)
                            failureObj["installErrors"] = installErrors;
                    }
                    // Distinct root causes only: the same failure
                    // repeated (provider timeout x20) is ONE cause
                    // with its latest occurrence, not ten copies
                    // hiding the other causes.
                    // mon2307: exception type/provider/host are
                    // part of the cause; same text from a
                    // different type/host is a distinct cause.
                    // mon0007: exceptionMessage is cause identity:
                    // same type/host, "disk full" vs "access
                    // denied" collapsed into one root cause.
                    // mon0237: identity must use the same cleaned
                    // tokens the prior-key reconstruction reads
                    // (long/dirty tokens never matched, duplicating
                    // one cause) and include summary: same detail,
                    // "disk full" vs "access denied" collapsed.
                    // Severity discriminates and volatile
                    // detail tokens (attempt=N...) do not:
                    // attempt variants merged, Excel warning
                    // vs Word fatal split (integration
                    // mon0337).
                    string causeKey = FoldToken(CleanToken(category, 32)) + "|" +
                        FoldToken(CleanToken(operation, 80)) + "|" +
                        FoldToken(CleanToken(status, 64)) + "|" +
                        FoldToken(severity) + "|" +
                        CollapseWs(StableCauseDetail(
                            CleanText(detail, 900))) + "|" +
                        CollapseWs(CleanText(
                            SafeString(ev["summary"]) ??
                            SafeString(ev["message"]), 240)) + "|" +
                        FoldToken(FirstNonEmpty(SafeString(failureObj["errorType"]), SafeString(failureObj["exceptionType"]))) + "|" +
                        FoldToken(SafeString(failureObj["provider"])) + "|" +
                        (SafeString(failureObj["host"]) ?? "") +
                        "|" +
                        CollapseWs(SafeString(
                            failureObj["exceptionMessage"])) +
                        "|" + FoldToken(CleanToken(
                            SafeString(failureObj["rootCause"]),
                            100)) +
                        "|" + FoldToken(CleanToken(
                            SafeString(failureObj["checkId"]), 100)) +
                        "|" + FoldToken(CleanToken(
                            SafeString(failureObj["tool"]), 100)) +
                        "|" + FoldToken(CleanToken(
                            SafeString(failureObj["stage"]), 100)) +
                        // mon0837: model/errorCode are cause
                        // identity: same text from another
                        // model or with another error code is
                        // a distinct cause, not a repeat.
                        "|" + (SafeString(failureObj["model"]) ??
                            "") +
                        "|" + FoldToken(CleanToken(
                            SafeString(failureObj["errorCode"]),
                            100)) +
                        // mon0907: structured identity fields
                        // were ignored: same text on another
                        // sheet/property/capability collapsed.
                        "|" + FoldToken(SafeString(
                            failureObj["capability"])) +
                        "|" + (SafeString(failureObj["sheet"]) ??
                            "") +
                        "|" + (SafeString(
                            failureObj["property"]) ?? "") +
                        "|" + (SafeString(failureObj["range"]) ??
                            "") +
                        "|" + FoldToken(SafeString(failureObj["phase"])) +
                        // mon1237: skill/mode/officeVersion are
                        // fingerprint identity but were not
                        // cause identity; distinct causes merged.
                        "|" + CanonicalSkillSet(
                            SafeString(failureObj["skill"])) +
                        "|" + FoldToken(SafeString(
                            failureObj["mode"])) +
                        "|" + (SafeString(
                            failureObj["officeVersion"]) ?? "") +
                        "|" + FoldToken(FirstNonEmpty(
                            SafeString(failureObj["exceptionType"]),
                            SafeString(failureObj["errorType"]))) +
                        "|" + SafeLong(failureObj["hresult"], 0)
                            .ToString(CultureInfo.InvariantCulture);
                    allCauseKeys.Add(causeKey);
                    bool supersededByNewerCause = false;
                    for (int i = rootCauses.Count - 1; i >= 0; i--)
                    {
                        var prior = (JObject)rootCauses[i];
                        string priorKey =
                            FoldToken(SafeString(prior["category"])) + "|" +
                            FoldToken(SafeString(prior["operation"])) + "|" +
                            FoldToken(SafeString(prior["status"])) + "|" +
                            FoldToken(SafeString(prior["severity"])) + "|" +
                            CollapseWs(StableCauseDetail(
                                SafeString(prior["detail"]))) + "|" +
                            CollapseWs(SafeString(
                                prior["summary"])) + "|" +
                            FoldToken(FirstNonEmpty(SafeString(prior["errorType"]), SafeString(prior["exceptionType"]))) + "|" +
                            FoldToken(SafeString(prior["provider"])) + "|" +
                            (SafeString(prior["host"]) ?? "") + "|" +
                            CollapseWs(SafeString(
                                prior["exceptionMessage"])) +
                            "|" + FoldToken(CleanToken(
                                SafeString(prior["rootCause"]), 100)) +
                            "|" + FoldToken(CleanToken(
                                SafeString(prior["checkId"]), 100)) +
                            "|" + FoldToken(CleanToken(
                                SafeString(prior["tool"]), 100)) +
                            "|" + FoldToken(CleanToken(
                                SafeString(prior["stage"]), 100)) +
                            "|" + (SafeString(prior["model"]) ??
                                "") +
                            "|" + FoldToken(CleanToken(
                                SafeString(prior["errorCode"]),
                                100)) +
                            "|" + FoldToken(SafeString(
                                prior["capability"])) +
                            "|" + (SafeString(prior["sheet"]) ??
                                "") +
                            "|" + (SafeString(
                                prior["property"]) ?? "") +
                            "|" + (SafeString(prior["range"]) ??
                                "") +
                            "|" + FoldToken(SafeString(prior["phase"])) +
                            "|" + CanonicalSkillSet(
                                SafeString(prior["skill"])) +
                            "|" + FoldToken(SafeString(
                                prior["mode"])) +
                            "|" + (SafeString(
                                prior["officeVersion"]) ?? "") +
                            "|" + FoldToken(FirstNonEmpty(
                                SafeString(prior["exceptionType"]),
                                SafeString(prior["errorType"]))) +
                            "|" + SafeLong(prior["hresult"], 0)
                                .ToString(
                                    CultureInfo.InvariantCulture);
                        if (priorKey == causeKey)
                        {
                            // mon0837: keep the last-EFFECTIVE
                            // occurrence, not the last arrival:
                            // an older copy later in the array
                            // replaced the newer occurrence.
                            DateTime priorSeen, thisSeen;
                            if (!TryParseUtc(SafeString(
                                    prior["lastSeenUtc"]),
                                    out priorSeen))
                                priorSeen = DateTime.MinValue;
                            string thisRaw =
                                SafeString(ev["lastSeenUtc"]);
                            DateTime thisParsed, thisTsParsed;
                            // mon1237: lastSeen earlier than
                            // tsUtc demoted the newest failure;
                            // effective time is the max.
                            string thisEffective =
                                thisRaw != null && TryParseUtc(
                                    thisRaw, out thisParsed) &&
                                (!TryParseUtc(tsUtc, out thisTsParsed) ||
                                 thisParsed >= thisTsParsed)
                                    ? thisRaw : tsUtc;
                            if (!TryParseUtc(thisEffective,
                                    out thisSeen))
                                thisSeen = DateTime.MinValue;
                            if (thisSeen >= priorSeen)
                                rootCauses.RemoveAt(i);
                            else
                                supersededByNewerCause = true;
                        }
                    }
                    // Deduped repeats keep their original tsUtc and
                    // array position; lastSeenUtc is when the failure
                    // actually last happened, so lastFailure must be
                    // chosen by effective time, not array order.
                    // mon0407: empty/malformed lastSeenUtc kept
                    // overriding a valid tsUtc, so the newest
                    // failure lost lastFailure/rootCauses to an
                    // older one (first/last times disagreed).
                    string lastSeenRaw = SafeString(ev["lastSeenUtc"]);
                    DateTime lastSeenParsed, tsParsed22;
                    string effectiveUtc =
                        lastSeenRaw != null &&
                        TryParseUtc(lastSeenRaw, out lastSeenParsed) &&
                        (!TryParseUtc(tsUtc, out tsParsed22) ||
                         lastSeenParsed >= tsParsed22)
                            ? lastSeenRaw : tsUtc;
                    failureObj["lastSeenUtc"] =
                        CleanUtcStamp(effectiveUtc);
                    string lastSeenLocalRaw =
                        SafeString(ev["lastSeenLocal"]);
                    // mon0637d27: same trust rule as
                    // tsLocal against the effective UTC.
                    failureObj["lastSeenLocal"] =
                        string.IsNullOrWhiteSpace(
                            lastSeenLocalRaw)
                            ? CleanLocalStamp(
                                ev["tsLocal"], effectiveUtc)
                            : CleanLocalStamp(
                                ev["lastSeenLocal"],
                                effectiveUtc);
                    // Keep the latest 20 by EFFECTIVE time in
                    // chronological order: evicting by array
                    // position dropped a deduped failure last
                    // seen most recently (old array slot) while
                    // older causes stayed.
                    DateTime causeUtc;
                    if (!TryParseUtc(effectiveUtc, out causeUtc))
                        causeUtc = DateTime.MinValue;
                    int insertAt = rootCauses.Count;
                    while (insertAt > 0)
                    {
                        DateTime priorUtc;
                        if (!TryParseUtc(SafeString(
                                ((JObject)rootCauses[insertAt - 1])
                                    ["lastSeenUtc"]), out priorUtc))
                            priorUtc = DateTime.MinValue;
                        if (priorUtc <= causeUtc) break;
                        insertAt--;
                    }
                    if (!supersededByNewerCause)
                        rootCauses.Insert(insertAt,
                            failureObj.DeepClone());
                    while (rootCauses.Count > 20)
                        rootCauses.RemoveAt(0);
                    rootCausesOmitted = Math.Max(0,
                        allCauseKeys.Count - rootCauses.Count);
                    // Parsed compare, not lexical: offset/fraction
                    // variants of the same instant sort wrong as text.
                    DateTime effectiveParsed;
                    if (!TryParseUtc(effectiveUtc, out effectiveParsed))
                        effectiveParsed = DateTime.MinValue;
                    if (lastFailure == null ||
                        effectiveParsed >= lastFailureEffectiveUtc)
                    {
                        lastFailure = failureObj;
                        lastFailureEffectiveUtc = effectiveParsed;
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
            JObject mergedReasons = MergedDroppedByReason(doc);
            var summary = new JObject
            {
                ["eventCount"] = objectCount,
                ["malformedEvents"] = malformedCount,
                ["invalidSeqEvents"] = invalidSeqCount,
                ["missingSeqEvents"] = missingSeqCount,
                ["duplicateSeqEvents"] = duplicateSeqCount,
                ["outOfOrderSeqEvents"] =
                    outOfOrderSeqCount,
                ["missingTsEvents"] = missingTsCount,
                ["invalidTsEvents"] = invalidTsCount,
                ["futureTsEvents"] = futureTsCount,
                ["invalidDurationEvents"] =
                    invalidDurationCount,
                ["invalidLastSeenEvents"] =
                    invalidLastSeenCount,
                ["futureLastSeenEvents"] =
                    futureLastSeenCount,
                ["lastSeenBeforeTsEvents"] =
                    lastSeenBeforeTsCount,
                ["invalidRepeatCountEvents"] =
                    invalidRepeatCount,
                ["duplicateIdEvents"] = duplicateIdCount,
                ["missingIdEvents"] = missingIdCount,
                ["invalidWaitMsEvents"] =
                    invalidWaitMsCount,
                ["invalidPhaseElapsedEvents"] =
                    invalidPhaseElapsedCount,
                ["invalidPreviousElapsedEvents"] =
                    invalidPreviousElapsedCount,
                ["missingTsLocalEvents"] =
                    missingTsLocalCount,
                ["invalidTsLocalEvents"] =
                    invalidTsLocalCount,
                ["mismatchedTsLocalEvents"] =
                    mismatchedTsLocalCount,
                ["invalidElapsedMsEvents"] =
                    invalidElapsedCount,
                ["invalidStepMsEvents"] =
                    invalidStepCount,
                ["invalidTotalMsEvents"] =
                    invalidTotalCount,
                ["missingLastSeenLocalEvents"] =
                    missingLastSeenLocalCount,
                ["invalidLastSeenLocalEvents"] =
                    invalidLastSeenLocalCount,
                ["mismatchedLastSeenLocalEvents"] =
                    mismatchedLastSeenLocalCount,
                ["missingSessionEvents"] =
                    missingSessionCount,
                ["missingTraceEvents"] =
                    missingTraceCount,
                ["crossSessionTraceEvents"] =
                    crossSessionTraceCount,
                ["crossProcessSessionEvents"] =
                    crossProcessSessionCount,
                ["missingProcessIdEvents"] =
                    missingProcessIdCount,
                ["invalidProcessIdEvents"] =
                    invalidProcessIdCount,
                ["missingThreadIdEvents"] =
                    missingThreadIdCount,
                ["invalidThreadIdEvents"] =
                    invalidThreadIdCount,
                ["invalidStepIndexEvents"] =
                    invalidStepIndexCount,
                ["invalidStepCountEvents"] =
                    invalidStepCountCount,
                ["invalidAttemptEvents"] =
                    invalidAttemptCount,
                ["invalidCheckCountEvents"] =
                    invalidCheckCountCount,
                ["invalidSuccessfulWritesEvents"] =
                    invalidSuccessfulWritesCount,
                ["invalidFailedWritesEvents"] =
                    invalidFailedWritesCount,
                ["invalidGenerationEvents"] =
                    invalidGenerationCount,
                ["invalidLinesEvents"] =
                    invalidLinesCount,
                ["invalidRejectionsEvents"] =
                    invalidRejectionsCount,
                ["conflictingThreadIdEvents"] =
                    conflictingThreadIdCount,
                ["invalidBoolParticleEvents"] =
                    invalidBoolParticleCount,
                ["invalidCharsEvents"] =
                    invalidCharsCount,
                ["invalidOmittedEvents"] =
                    invalidOmittedCount,
                ["invalidCountEvents"] =
                    invalidCountCount,
                ["invalidMsEvents"] =
                    invalidMsCount,
                ["invalidEventParticleEvents"] =
                    invalidEventParticleCount,
                ["invalidBytesEvents"] =
                    invalidBytesCount,
                ["invalidIndexEvents"] =
                    invalidIndexCount,
                ["invalidWritesEvents"] =
                    invalidWritesCount,
                ["invalidDurationUnitEvents"] =
                    invalidDurationUnitCount,
                ["invalidPluralCountEvents"] =
                    invalidPluralCountCount,
                ["invalidOffsetLengthEvents"] =
                    invalidOffsetLengthCount,
                ["failureCount"] = failureCount,
                ["unknownSeverityEvents"] =
                    unknownSeverityEvents,
                ["logWriterAppendFailures"] = doc == null ? 0
                    : Math.Max(0, SafeLong(
                        (doc["logWriterCounters"] as JObject)
                            == null ? null
                            : doc["logWriterCounters"]
                                ["appendFailures"], 0)),
                ["logWriterSecretBlockedLines"] = doc == null
                    ? 0 : Math.Max(0, SafeLong(
                        (doc["logWriterCounters"] as JObject)
                            == null ? null
                            : doc["logWriterCounters"]
                                ["secretBlockedLines"], 0)),
                ["logRotationTruncations"] = doc == null ? 0
                    : Math.Max(0, SafeLong(
                        (doc["logWriterCounters"] as JObject)
                            == null ? null
                            : doc["logWriterCounters"]
                                ["rotationTruncations"], 0)),
                ["logRotationFailures"] = doc == null ? 0
                    : Math.Max(0, SafeLong(
                        (doc["logWriterCounters"] as JObject)
                            == null ? null
                            : doc["logWriterCounters"]
                                ["rotationFailures"], 0)),
                ["loggerSinkFailures"] = doc == null ? 0
                    : Math.Max(0, SafeLong(
                        (doc["loggerSinkFailures"] as JObject)
                            == null ? null
                            : doc["loggerSinkFailures"]["total"],
                        0)),
                ["failureOccurrences"] = failureOccurrences,
                ["ambiguousCount"] = ambiguousCount,
                ["successCount"] = successCount,
                ["outcomeCounts"] = outcomeCounts,
                ["truncatedEvents"] = truncatedCount,
                ["repeatCountTotal"] = repeatTotal,
                // mon0407: export-only path (no persist) showed
                // negative persisted counters verbatim;
                // sanitization lived only on the persist path.
                // mon1437: headline includes pending/deferred
                // cap drops, not only trim evictions.
                ["droppedEvents"] = DroppedEventsHeadline(doc,
                    mergedReasons),
                ["droppedByReason"] = mergedReasons,
                ["droppedEventsIsFloor"] = doc != null &&
                    SafeBool(doc["droppedEventsIsFloor"]),
                ["droppedEventsUnknownAdditional"] =
                    doc != null && SafeBool(
                        doc["droppedEventsUnknownAdditional"]),
                ["corruptEventsLostUnknown"] = doc != null &&
                    SafeBool(doc["corruptEventsLostUnknown"]),
                ["droppedEventsNote"] = doc == null ? ""
                    : SafeString(doc["droppedEventsNote"]) ?? "",
                ["droppedCriticalEvents"] = Math.Max(0, SafeInt(
                    mergedReasons["critical_evicted"], 0)),
                ["dedupedEvents"] = doc == null ? 0
                    : Math.Max(0, SafeInt(doc["dedupedEvents"], 0)),
                ["recoveriesOmittedTotal"] = doc == null ? 0
                    : Math.Max(0, SafeInt(
                        doc["recoveriesOmittedTotal"], 0)),
                ["totalDurationMs"] = totalDurationMs,
                ["heartbeatDurationMs"] =
                    heartbeatByTrace.Values.Sum(),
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
                    activityEmitted, activityShown,
                    activityNotShown, activityEmittedEvents,
                    activityDisplayEvents, activityMissingId,
                    activityInvalidId, activityUnknownDisplay,
                    activityDupEmitted, activityDupDisplay),
                ["byAuditCategory"] = byAuditCategory,
                ["durationMsByCategory"] = durationByCategory,
                ["waitPhaseMs"] = waitPhaseMs,
                ["waitPhaseCounts"] = waitPhaseCounts,
                ["waitPhaseUnknown"] = waitPhaseUnknown,
                ["slowestEvents"] = slowestTop,
                // mon0937: top-5 cap was silent.
                ["slowestEventsTotal"] = slowest.Count,
                ["slowestEventsOmitted"] =
                    Math.Max(0, slowest.Count - slowestTop.Count)
            };
            foreach (string typedKey in typedKeys)
                summary[typedKey] = invalidTyped[typedKey];
            if (firstTs != DateTime.MaxValue)
                summary["firstTsUtc"] = FormatUtc(firstTs);
            if (lastTs != DateTime.MinValue)
                summary["lastTsUtc"] = FormatUtc(lastTs);
            if (lastFailure != null) summary["lastFailure"] = lastFailure;
            summary["chain"] = VerifyChain(events, doc);
            summary["rootCauses"] = rootCauses;
            summary["rootCausesOmitted"] = rootCausesOmitted;
            return summary;
        }

        private static JObject ActivityCorrelation(
            HashSet<string> emitted, HashSet<string> shown,
            HashSet<string> notShown, int emittedEvents,
            int displayEvents, int missingId, int invalidId,
            int unknownDisplay, int dupEmitted,
            int dupDisplay)
        {
            int matchedShown = 0, matchedNotShown = 0;
            foreach (string id in emitted)
            {
                if (shown.Contains(id)) matchedShown++;
                else if (notShown.Contains(id)) matchedNotShown++;
            }
            int shownAndNotShown = 0;
            foreach (string id in shown)
                if (notShown.Contains(id)) shownAndNotShown++;
            int displayOrphans = 0;
            foreach (string id in shown)
                if (!emitted.Contains(id)) displayOrphans++;
            foreach (string id in notShown)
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
                ["shownAndNotShown"] = shownAndNotShown,
                ["displayWithoutEmission"] = displayOrphans,
                // mon0537d27 reconciliation counters.
                ["emittedEvents"] = emittedEvents,
                ["displayEvents"] = displayEvents,
                ["missingActivityIdEvents"] = missingId,
                ["invalidActivityIdEvents"] = invalidId,
                ["unknownDisplayStatusEvents"] =
                    unknownDisplay,
                ["duplicateEmittedEvents"] = dupEmitted,
                ["duplicateDisplayEvents"] = dupDisplay
            };
        }

        private static string ExtractToken(string text, string marker)
        {
            if (string.IsNullOrEmpty(text)) return null;
            int at = 0;
            while (true)
            {
                // mon1237: ActivityId= produced no correlation
                // while every other detail token folds case.
                at = text.IndexOf(marker, at,
                    StringComparison.OrdinalIgnoreCase);
                if (at < 0) return null;
                // Word boundary: xactivityId=7 is not an emission.
                if (at == 0 || !(char.IsLetterOrDigit(text[at - 1]) ||
                        text[at - 1] == '_'))
                    break;
                at += marker.Length;
            }
            int start = at + marker.Length, end = start;
            while (end < text.Length &&
                   (char.IsLetterOrDigit(text[end]) || text[end] == '_' ||
                    text[end] == '-' || text[end] == '.'))
                end++;
            return end > start ? text.Substring(start, end - start) : null;
        }

        /// <summary>Legacy waitingFor= parse from stored detail:
        /// word-boundary marker only, and a token that runs into
        /// the CleanText truncation marker (or the very end of a
        /// truncated string) is a prefix of the real phase, not
        /// the phase itself, so it is rejected.</summary>
        private static string ExtractWaitPhase(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            const string marker = "waitingFor=";
            int at = 0;
            while (true)
            {
                // mon1237: WaitingFor= produced no wait phase.
                at = text.IndexOf(marker, at,
                    StringComparison.OrdinalIgnoreCase);
                if (at < 0) return null;
                if (at > 0 && (char.IsLetterOrDigit(text[at - 1]) ||
                        text[at - 1] == '_'))
                { at += marker.Length; continue; }
                int start = at + marker.Length, end = start;
                while (end < text.Length &&
                       (char.IsLetterOrDigit(text[end]) ||
                        text[end] == '_' || text[end] == '-' ||
                        text[end] == '.'))
                    end++;
                // mon1237: empty first token hid the real one.
                if (end == start)
                { at = end; continue; }
                bool truncatedTail = end < text.Length &&
                    text[end] == '\u2026';
                if (truncatedTail) return null;
                return text.Substring(start, end - start);
            }
        }

        /// <summary>mon0737: a REAL key literally named
        /// "other_omitted" merged with the synthetic overflow
        /// bucket in streaming summary maps, whichever arrived
        /// first (aggregate maps could pick an unused bucket
        /// name after seeing all keys; streaming cannot).
        /// Escape the whole bucket family injectively:
        /// other_omitted -&gt; other_omitted_real,
        /// other_omitted_real -&gt; other_omitted_real_real,
        /// other_omitted_2 -&gt; other_omitted_2_real. The image
        /// stays inside the family with a _real suffix, so no
        /// unescaped key can collide with an escaped one and
        /// the bucket name itself is never a real key.</summary>
        internal static string EscapeOverflowKey(string key)
        {
            return EscapeSyntheticKey(key, "other_omitted", true);
        }

        internal static string EscapeSyntheticKey(string key,
            string synthetic, bool numericVariants)
        {
            if (string.IsNullOrEmpty(key)) return key;
            string lower = key.ToLowerInvariant();
            if (!lower.StartsWith(synthetic,
                    StringComparison.Ordinal))
                return key;
            string rest = lower.Substring(synthetic.Length);
            if (numericVariants && rest.Length > 1 &&
                rest[0] == '_')
            {
                int i = 1;
                while (i < rest.Length && char.IsDigit(rest[i])) i++;
                if (i > 1) rest = rest.Substring(i);
            }
            while (rest.StartsWith("_real",
                    StringComparison.Ordinal))
                rest = rest.Substring(5);
            return rest.Length == 0 ? key + "_real" : key;
        }

        /// <summary>Escaped bucket-family keys bypass the cap:
        /// there are only key-length/5 of them (the _real
        /// chain), so the map stays bounded, and a real
        /// other_omitted arriving after the bucket exists is
        /// not folded into the overflow it is distinct from.
        /// Numeric variants (other_omitted_2) are unbounded in
        /// count, so they stay subject to the cap like any
        /// other late key.</summary>
        internal static bool IsOverflowFamilyKey(string escapedKey)
        {
            if (string.IsNullOrEmpty(escapedKey)) return false;
            string lower = escapedKey.ToLowerInvariant();
            if (!lower.StartsWith("other_omitted_real",
                    StringComparison.Ordinal))
                return false;
            string rest = lower.Substring(13);
            while (rest.StartsWith("_real",
                    StringComparison.Ordinal))
                rest = rest.Substring(5);
            return rest.Length == 0;
        }

        /// <summary>bySheet display keys keep spaces and
        /// punctuation (decoded sheet names); only the
        /// synthetic bucket family is escaped and over-long
        /// names hash-suffix instead of truncating into a
        /// collision. Redacted like every summary key.</summary>
        private static void IncrementSheetDisplay(JObject obj,
            string display)
        {
            string clean = LogRedactor.RedactForExport(
                (display ?? "").Trim());
            if (clean.Length == 0) clean = "unknown";
            if (clean.Length > 100)
                clean = clean.Substring(0, 90) + "-h" +
                    Sha256Hex(clean).Substring(0, 8);
            clean = EscapeOverflowKey(clean);
            if (obj[clean] == null && obj.Count >= 512 &&
                !IsOverflowFamilyKey(clean))
                clean = "other_omitted";
            obj[clean] = ((int?)obj[clean] ?? 0) + 1;
        }

        private static void IncrementBounded(JObject obj, string key,
            int maxKeys, int maxKeyLength = 100)
        {
            // Model-supplied tokens must not grow the summary without
            // bound; overflow folds into "other_omitted" (counted,
            // not lost, and never merged into a real "other" key:
            // mon0707, same class as the aggregate bucket).
            // Key width matches the field width: truncating model/
            // skill keys at 100 merged distinct long names.
            string clean = EscapeOverflowKey(
                CleanToken(key, maxKeyLength));
            if (obj[clean] == null && obj.Count >= maxKeys &&
                !IsOverflowFamilyKey(clean))
                clean = "other_omitted";
            obj[clean] = ((int?)obj[clean] ?? 0) + 1;
        }

        private static void Increment(JObject obj, string key,
            int maxKeyLength = 64)
        {
            // Width matches the field (operation/checkId 80):
            // truncated summary keys collide/mislead support.
            key = EscapeOverflowKey(CleanToken(key, maxKeyLength));
            // mon0307: byOperation/byStatus/byCategory/byCheck
            // grew without bound unlike every bounded map;
            // overflow folds into "other_omitted" (counted, not
            // lost, never merged into a real key: mon0737).
            if (obj[key] == null && obj.Count >= 512 &&
                !IsOverflowFamilyKey(key))
                key = "other_omitted";
            obj[key] = ((int?)obj[key] ?? 0) + 1;
        }

        private static JObject NewDocument()
        {
            DateTime createdUtc = MonotonicUtcNow();
            return new JObject
            {
                ["schema"] = SchemaVersion,
                ["kind"] = "omnix-bug-monitor",
                ["app"] = "OMNIX",
                ["appVersion"] = "v0.4",
                ["buildStamp"] = BuildStamp(),
                ["createdUtc"] = FormatUtc(createdUtc),
                ["createdLocal"] = FormatLocal(createdUtc),
                ["updatedUtc"] = FormatUtc(createdUtc),
                ["updatedLocal"] = FormatLocal(createdUtc),
                ["bugFile"] = "%LOCALAPPDATA%\\OMNIX\\logs\\" + FileName,
                ["privacy"] = "Secrets/API keys redacted before writing and never recorded. Temporary debugging (Settings opt-out, default on): full provider prompt, model response, chat user+model texts and exact user-visible error/refusal texts ARE recorded. Every action is recorded live with expected/actual, formula text written and verification expected-vs-actual (secret-redacted). Custom endpoints and user-profile paths are not intentionally included.",
                ["environment"] = new JObject(),
                ["droppedEvents"] = 0,
                ["droppedByReason"] = new JObject(),
                ["dedupedEvents"] = 0,
                ["chainHead"] = ChainGenesis,
                ["chainLegacySealed"] = 0,
                ["summary"] = new JObject { ["eventCount"] = 0 },
                ["events"] = new JArray()
            };
        }

        private static JObject ReadDocument(bool recoverCorrupt)
        {
            bool transientFailure;
            lock (Gate)
                return ReadDocumentLocked(recoverCorrupt,
                    out transientFailure);
        }

        /// <summary>Caller holds Gate. Only DEFINITE corruption
        /// (unparseable JSON, schema mismatch, absurd size) is
        /// quarantined aside. A transient read failure (sharing
        /// violation, antivirus lock, access denied, anything
        /// unclassified) sets transientFailure and leaves the file
        /// exactly where it is: the old catch-all quarantined the
        /// whole history on any read error and the next persist
        /// replaced it with a fresh document, so one locked read
        /// erased the evidence file the user is meant to send.
        /// Callers that would write must queue instead of writing
        /// over an unread history.</summary>
        private static JObject ReadDocumentLocked(bool recoverCorrupt,
            out bool transientFailure)
        {
            transientFailure = false;
            try
            {
                string path = BugFilePath;
                if (!File.Exists(path)) return null;
                if (SimulateTransientReadFailureForTests)
                    throw new IOException("simulated transient read failure");
                var info = new FileInfo(path);
                if (info.Length > MaxReadableDocumentBytes)
                {
                    // Valid oversized doc salvaged, not
                    // corrupt-recovered (integration
                    // mon2207): parse bounded, keep newest
                    // events fitting the cap, count trim.
                    if (info.Length > 256L * 1024 * 1024)
                        throw new InvalidDataException(
                            "bug file too large");
                    string bigText;
                    using (var stream = new FileStream(path,
                               FileMode.Open, FileAccess.Read,
                               FileShare.ReadWrite |
                               FileShare.Delete))
                    using (var reader = new StreamReader(
                               stream, Encoding.UTF8))
                        bigText = reader.ReadToEnd();
                    JObject bigDoc = JObject.Parse(bigText);
                    int bigSchema = SafeInt(
                        bigDoc["schema"], -1);
                    if (bigSchema > SchemaVersion)
                    {
                        if (recoverCorrupt)
                            PreserveFutureSchemaLocked(
                                bigSchema,
                                bigDoc["events"] is JArray
                                    ? ((JArray)bigDoc["events"])
                                        .Count : 0);
                        return null;
                    }
                    if (bigSchema != SchemaVersion ||
                        !(bigDoc["events"] is JArray))
                        throw new InvalidDataException(
                            "bug file schema mismatch");
                    var bigEvents = (JArray)bigDoc["events"];
                    int originalCount = bigEvents.Count;
                    long budget = MaxDocumentBytes * 85 / 100;
                    long used = 0;
                    int keepFrom = bigEvents.Count;
                    for (int i = bigEvents.Count - 1;
                         i >= 0; i--)
                    {
                        long size = Encoding.UTF8.GetByteCount(
                            bigEvents[i].ToString(
                                Formatting.None));
                        if (used + size > budget &&
                            keepFrom < bigEvents.Count)
                            break;
                        used += size;
                        keepFrom = i;
                    }
                    var kept = new JArray();
                    for (int i = keepFrom;
                         i < bigEvents.Count; i++)
                        kept.Add(bigEvents[i]);
                    bigDoc["events"] = kept;
                    int trimmedEvents = originalCount -
                        kept.Count;
                    bigDoc["lastRecovery"] = new JObject
                    {
                        ["reason"] = "oversized_recovered",
                        ["trimmedEvents"] = trimmedEvents,
                        ["originalEvents"] = originalCount
                    };
                    var recoveryHistory =
                        bigDoc["recoveries"] as JArray;
                    if (recoveryHistory == null)
                    {
                        recoveryHistory = new JArray();
                        bigDoc["recoveries"] = recoveryHistory;
                    }
                    recoveryHistory.Add(
                        bigDoc["lastRecovery"].DeepClone());
                    // Cap history at append time only: a
                    // seeded/legacy history is a known field,
                    // not bloat to prune on every persist.
                    if (recoveryHistory.Count > 50)
                    {
                        int excess =
                            recoveryHistory.Count - 50;
                        for (int i = 0; i < excess; i++)
                            recoveryHistory.RemoveAt(0);
                        bigDoc["recoveriesOmittedTotal"] =
                            SafeInt(bigDoc[
                                "recoveriesOmittedTotal"], 0) +
                            excess;
                    }
                    if (trimmedEvents > 0)
                    {
                        bigDoc["oversizedDocTrimmedEvents"] =
                            SafeInt(bigDoc[
                                "oversizedDocTrimmedEvents"], 0) +
                            trimmedEvents;
                        BumpDropped(bigDoc,
                            "oversized_doc_trimmed",
                            trimmedEvents);
                        bigDoc["droppedEvents"] = (int)Math.Min(
                            int.MaxValue,
                            (long)SafeInt(
                                bigDoc["droppedEvents"], 0) +
                            trimmedEvents);
                    }
                    return bigDoc;
                }
                string text;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    text = reader.ReadToEnd();
                JObject doc = JObject.Parse(text);
                // SafeInt: schema as string "1" threw a cast that
                // the catch-all classified transient, queueing
                // every persist forever over a readable document.
                int schema = SafeInt(doc["schema"], -1);
                if (schema > SchemaVersion)
                {
                    // Future schema (integration lane): a newer
                    // build's document is preserved whole and
                    // counted, never quarantined as corruption
                    // and never overwritten by this build.
                    if (recoverCorrupt)
                        PreserveFutureSchemaLocked(schema,
                            doc["events"] is JArray
                                ? ((JArray)doc["events"]).Count
                                : 0);
                    return null;
                }
                if (schema != SchemaVersion ||
                    !(doc["events"] is JArray) ||
                    (doc["kind"] != null &&
                     SafeString(doc["kind"]) !=
                         "omnix-bug-monitor"))
                    throw new InvalidDataException("bug file schema mismatch");
                return doc;
            }
            catch (JsonException)
            {
                if (recoverCorrupt) QuarantineCorruptDocumentLocked();
                return null;
            }
            catch (InvalidDataException)
            {
                // Our own schema/size verdicts above. (InvalidData
                // is an IOException subclass, so this must precede
                // the transient IOException arm.)
                if (recoverCorrupt) QuarantineCorruptDocumentLocked();
                return null;
            }
            catch
            {
                transientFailure = true;
                return null;
            }
        }

        /// <summary>Caller holds Gate.</summary>
        private static void QuarantineCorruptDocumentLocked()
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
                    _pendingCorruptBackups = Math.Max(
                        _pendingCorruptBackups,
                        Directory.GetFiles(
                            Path.GetDirectoryName(path),
                            FileName + ".corrupt-*").Length);
                    _pendingCorruptDir =
                        Path.GetDirectoryName(path);
                }
            }
            catch { }
        }

        // Keep only the newest few corrupt backups: each recovery used to
        // add another up-to-8MB file to the logs folder forever.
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
                    try
                    {
                        File.Delete(backups[i]);
                        _pendingCorruptBackupsPruned++;
                    }
                    catch { }
                }
            }
            catch { }
        }

        /// <summary>Chronology floor = max effective time over the
        /// whole document (tsUtc and dedupe lastSeenUtc). The old
        /// last-array-event scan let a new event land before an
        /// earlier future timestamp / deduped repeat.</summary>
        private static bool TryLastEventUtc(JArray events,
            out DateTime floorUtc)
        {
            floorUtc = DateTime.MinValue;
            if (events == null) return false;
            bool found = false;
            foreach (JToken token in events)
            {
                var ev = token as JObject;
                if (ev == null) continue;
                foreach (string candidate in new[]
                    { SafeString(ev["tsUtc"]),
                      SafeString(ev["lastSeenUtc"]) })
                {
                    DateTime parsed;
                    if (candidate != null &&
                        TryParseUtc(candidate, out parsed))
                    {
                        if (!found || parsed > floorUtc)
                            floorUtc = parsed;
                        found = true;
                    }
                }
            }
            return found;
        }


        /// <summary>Caller holds Gate. Preserve a future-schema
        /// document beside the bug file and count it for the
        /// next persist stamp.</summary>
        private static void PreserveFutureSchemaLocked(
            int schema, int eventCount)
        {
            try
            {
                string path = BugFilePath;
                if (!File.Exists(path)) return;
                string backup = path + ".future-schema-" +
                    schema.ToString(CultureInfo.InvariantCulture) +
                    "-" + DateTime.UtcNow.ToString(
                        "yyyyMMddHHmmss",
                        CultureInfo.InvariantCulture) +
                    "-" + Guid.NewGuid().ToString("N")
                        .Substring(0, 8);
                File.Move(path, backup);
                _pendingFutureSchema++;
                _pendingFutureSchemaEvents +=
                    Math.Max(0, eventCount);
                ClearDocCacheLocked();
            }
            catch { }
        }

        /// <summary>Caller holds Gate + cross-process mutex.
        /// Temp files orphaned by a crash mid-replace are
        /// removed and counted (integration lane): under the
        /// mutex no live writer owns one, so age does not
        /// matter; without the mutex only stale ones prune.</summary>
        private static void CleanupOrphanTmpLocked()
        {
            try
            {
                string dir = LogsDir;
                if (!Directory.Exists(dir)) return;
                foreach (string temp in Directory.GetFiles(
                    dir, FileName + ".*.tmp"))
                {
                    try
                    {
                        File.Delete(temp);
                        _pendingOrphanTmp++;
                        _orphanTmpCleanedTotal++;
                    }
                    catch { }
                }
            }
            catch { }
        }

        /// <summary>Caller holds Gate. Stamp pending recovery
        /// accounting into the document: reasons beside the
        /// headline, counters for each recovery kind, and the
        /// floor semantics (a corrupt/orphan file counts 1,
        /// its true event loss is unknown).</summary>

        // Non-event bloat (integration mon2107): a 20MB
        // environment/unknown field evicted every event
        // under the byte cap. Oversized sections become a
        // counted marker before events are touched.
        private static void SanitizeDocumentBloatLocked(
            JObject doc)
        {
            try
            {
                var known = new HashSet<string>
                {
                    "schema", "kind", "app", "appVersion",
                    "buildStamp", "createdUtc", "createdLocal",
                    "updatedUtc", "updatedLocal", "bugFile",
                    "privacy", "environment", "droppedEvents",
                    "droppedEventsIsFloor",
                    "droppedEventsUnknownAdditional",
                    "corruptEventsLostUnknown", "droppedEventsNote",
                    "droppedByReason", "dedupedEvents", "summary",
                    "events", "loggerSinkFailures",
                    "logWriterCounters", "mutexUnavailablePersists",
                    "corruptRecoveries", "futureSchemaPreserved",
                    "futureSchemaEventsPreserved",
                    "orphanTmpEventsLostUnknown",
                    "corruptBackupsPruned",
                    "futureSchemaBackupsPruned",
                    "oversizedFieldsTruncated",
                    "trimEvictedBySeverity", "chainHead",
                    "chainLegacySealed", "chainLegacyDocSealed",
                    "chainLegacySummarySealed", "docSeal",
                    "summarySeal", "lastAuditSnapshot",
                    "lastAuditSnapshotsByHost", "corruptRecovery",
                    "dropCounterSessions", "environmentByHost",
                    "recoveries", "recoveriesOmittedTotal",
                    "lastRecovery", "droppedTotal",
                    "restoredFromShadowUtc"
                };
                int truncated = 0;
                foreach (JProperty prop in
                    new List<JProperty>(doc.Properties()))
                {
                    if (prop.Name == "events" ||
                        prop.Name == "summary")
                        continue;
                    long limit = prop.Name == "environment"
                        ? 256L * 1024
                        : known.Contains(prop.Name)
                            ? 1024L * 1024 : 64L * 1024;
                    string text = prop.Value == null ? ""
                        : prop.Value.ToString(Formatting.None);
                    if (text.Length <= limit) continue;
                    doc[prop.Name] = new JObject
                    {
                        ["truncatedField"] = prop.Name,
                        ["originalChars"] = text.Length
                    };
                    truncated++;
                }
                if (truncated > 0)
                {
                    doc["oversizedFieldsTruncated"] =
                        SafeInt(doc["oversizedFieldsTruncated"],
                            0) + truncated;
                    BumpDropped(doc,
                        "oversized_field_truncated", truncated);
                }
            }
            catch { }
        }

        private static void StampRecoveryCountersLocked(
            JObject doc)
        {
            if (doc == null) return;
            int corrupt = _pendingCorruptRecoveries;
            int future = _pendingFutureSchema;
            int futureEvents = _pendingFutureSchemaEvents;
            int orphan = _pendingOrphanTmp;
            if (corrupt > 0)
            {
                BumpDropped(doc, "corrupt_file_recovered",
                    corrupt);
                doc["corruptRecoveries"] =
                    SafeInt(doc["corruptRecoveries"], 0) + corrupt;
                doc["droppedEvents"] = (int)Math.Min(
                    int.MaxValue,
                    (long)SafeInt(doc["droppedEvents"], 0) +
                        corrupt);
                doc["corruptEventsLostUnknown"] = true;
            }
            if (future > 0)
            {
                int loss = Math.Max(future, futureEvents);
                BumpDropped(doc, "future_schema_preserved",
                    loss);
                doc["futureSchemaPreserved"] =
                    SafeInt(doc["futureSchemaPreserved"], 0) +
                    future;
                doc["futureSchemaEventsPreserved"] =
                    SafeInt(doc["futureSchemaEventsPreserved"],
                        0) + futureEvents;
                doc["droppedEvents"] = (int)Math.Min(
                    int.MaxValue,
                    (long)SafeInt(doc["droppedEvents"], 0) +
                        loss);
            }
            if (orphan > 0)
            {
                BumpDropped(doc, "orphan_tmp_recovered",
                    orphan);
                doc["droppedEvents"] = (int)Math.Min(
                    int.MaxValue,
                    (long)SafeInt(doc["droppedEvents"], 0) +
                        orphan);
                doc["orphanTmpEventsLostUnknown"] = true;
            }
            if (_pendingCorruptBackupsPruned > 0)
            {
                doc["corruptBackupsPruned"] =
                    SafeInt(doc["corruptBackupsPruned"], 0) +
                    _pendingCorruptBackupsPruned;
                BumpDropped(doc, "corrupt_backup_pruned",
                    _pendingCorruptBackupsPruned);
            }
            // Recovery history capped at newest 50;
            // omissions counted, never silent.

            if (doc["corruptRecoveries"] == null)
                doc["corruptRecoveries"] = 0;
            if (doc["futureSchemaPreserved"] == null)
                doc["futureSchemaPreserved"] = 0;
            if (doc["futureSchemaEventsPreserved"] == null)
                doc["futureSchemaEventsPreserved"] = 0;
            if (doc["droppedEventsIsFloor"] == null)
                doc["droppedEventsIsFloor"] = false;
            if (doc["droppedEventsUnknownAdditional"] == null)
                doc["droppedEventsUnknownAdditional"] = false;
            if (doc["corruptEventsLostUnknown"] == null)
                doc["corruptEventsLostUnknown"] = false;
            if (doc["droppedEventsNote"] == null)
                doc["droppedEventsNote"] = "";
            if (SafeBool(doc["corruptEventsLostUnknown"]) ||
                SafeBool(doc["orphanTmpEventsLostUnknown"]) ||
                SafeInt(doc["corruptRecoveries"], 0) > 0)
            {
                doc["droppedEventsIsFloor"] = true;
                doc["droppedEventsUnknownAdditional"] = true;
                doc["droppedEventsNote"] =
                    "droppedEvents is a floor (minimum): each " +
                    "recovered corrupt/orphan file counts 1, " +
                    "but the number of events it held is unknown.";
            }
        }

        /// <summary>Caller holds Gate + mutex. Temp files orphaned
        /// by a crash mid-replace accumulated in the logs folder
        /// forever; prune only stale ones so a live writer on a
        /// platform without named mutexes is never disturbed.</summary>
        private static void PruneStaleTempFilesLocked()
        {
            try
            {
                string dir = LogsDir;
                if (!Directory.Exists(dir)) return;
                DateTime cutoff = DateTime.UtcNow.AddHours(-1);
                foreach (string temp in Directory.GetFiles(
                    dir, FileName + ".*.tmp"))
                {
                    try
                    {
                        if (File.GetLastWriteTimeUtc(temp) < cutoff)
                            File.Delete(temp);
                    }
                    catch { }
                }
            }
            catch { }
        }

        /// <summary>Caller holds Gate (and, in PersistBatch, the
        /// cross-process mutex). Returns the cached parsed document
        /// when the file stamp is unchanged since we last parsed/wrote
        /// it; otherwise parses fresh and caches that.</summary>

        // --------------------------------------------------------------
        // Tamper-evidence hash chain (mon0407). Every persisted event
        // carries chainPrev/chainHash: SHA-256 over the previous
        // event's hash plus the canonical (key-sorted) event without
        // the chain fields. The document stores chainHead, so tail
        // truncation is detected too. This is tamper-EVIDENCE, not
        // tamper-proofing: there is no secret key on the user's
        // machine, so a determined editor can recompute the whole
        // chain; what it catches is the realistic case — an event
        // edited, deleted, reordered or truncated without re-sealing
        // everything after it. A chain found broken on disk is
        // NEVER re-sealed over by a later legitimate persist: the
        // chainBroken marker persists and only new tail events are
        // sealed, so the evidence of editing survives. Dedupe merge
        // and trim legitimately mutate/remove events, so a chain
        // that verified valid before the persist is re-sealed whole.
        // --------------------------------------------------------------

        private static readonly string ChainGenesis =
            Sha256Hex("omnix-bug-chain-v1");

        internal static string Sha256Hex(string text)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(
                    Encoding.UTF8.GetBytes(text ?? ""));
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash)
                    sb.Append(b.ToString("x2",
                        CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        private static bool IsChainHash(string value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (char c in value)
                if (!((c >= '0' && c <= '9') ||
                      (c >= 'a' && c <= 'f')))
                    return false;
            return true;
        }

        private static void AppendCanonical(JToken token,
            StringBuilder sb)
        {
            AppendCanonical(token, sb, false);
        }

        // skipChainKeys drops chainPrev/chainHash at the ROOT
        // object only (ChainHashOf): the old form DeepCloned the
        // whole event per hash, and verify+seal hash every event
        // on every synchronous persist, so a growing bug document
        // paid two full clones per event per gateway round.
        // Canonical output is byte-identical (names are sorted
        // either way; nested chainPrev/chainHash keys, if any,
        // are kept exactly as the clone form kept them).
        private static void AppendCanonical(JToken token,
            StringBuilder sb, bool skipChainKeys)
        {
            var obj = token as JObject;
            if (obj != null)
            {
                var props = new List<JProperty>();
                foreach (JProperty prop in obj.Properties())
                {
                    if (skipChainKeys &&
                        (prop.Name == "chainPrev" ||
                         prop.Name == "chainHash"))
                        continue;
                    props.Add(prop);
                }
                props.Sort((a, b) => string.CompareOrdinal(
                    a.Name, b.Name));
                sb.Append('{');
                foreach (JProperty prop in props)
                {
                    sb.Append(JsonConvert.ToString(prop.Name))
                        .Append(':');
                    AppendCanonical(prop.Value, sb, false);
                    sb.Append(',');
                }
                sb.Append('}');
                return;
            }
            var arr = token as JArray;
            if (arr != null)
            {
                sb.Append('[');
                foreach (JToken item in arr)
                {
                    AppendCanonical(item, sb);
                    sb.Append(',');
                }
                sb.Append(']');
                return;
            }
            if (token == null) { sb.Append("null"); return; }
            // Parse-stability: sealing hashes the in-memory
            // event (timestamp fields are strings), verifying
            // hashes the document re-read from disk, where
            // JObject.Parse has turned ISO timestamps into
            // Date tokens and trims trailing fractional zeros
            // (.120 -> .12). Hashing the raw token form made
            // a healthy file verify broken whenever a
            // millisecond ended in 0. Normalize both forms
            // to the same UTC instant string. A zone-less
            // value is UTC, matching TryParseUtc.
            if (token.Type == JTokenType.Date)
            {
                DateTime dt = (DateTime)token;
                sb.Append(JsonConvert.ToString(FormatUtc(
                    dt.Kind == DateTimeKind.Local
                        ? dt.ToUniversalTime()
                        : DateTime.SpecifyKind(dt,
                            DateTimeKind.Utc))));
                return;
            }
            if (token.Type == JTokenType.String)
            {
                string text = (string)token;
                DateTime parsedUtc;
                if (text != null && text.Length >= 20 &&
                    text[4] == '-' && text[7] == '-' &&
                    text[10] == 'T' &&
                    TryParseUtc(text, out parsedUtc))
                {
                    sb.Append(JsonConvert.ToString(
                        FormatUtc(parsedUtc)));
                    return;
                }
            }
            sb.Append(token.ToString(Formatting.None));
        }

        private static string ChainHashOf(JObject ev, string prev)
        {
            var sb = new StringBuilder();
            sb.Append(prev).Append('\n');
            AppendCanonical(ev, sb, true);
            return Sha256Hex(sb.ToString());
        }

        /// <summary>Verify the chain over the stored events.
        /// Status: valid / broken / unsealed_legacy (pre-chain
        /// document, nothing sealed yet) / empty. Never throws.</summary>
        internal static JObject VerifyChain(JArray events, JObject doc)
        {
            int sealedCount = 0, unsealed = 0;
            int firstBroken = -1;
            string reason = null;
            string prev = ChainGenesis;
            int count = events == null ? 0 : events.Count;
            for (int i = 0; i < count; i++)
            {
                var ev = events[i] as JObject;
                if (ev == null)
                {
                    if (firstBroken < 0)
                    { firstBroken = i; reason = "malformed_event"; }
                    continue;
                }
                string hash = SafeString(ev["chainHash"]);
                string evPrev = SafeString(ev["chainPrev"]);
                if (!IsChainHash(hash) || !IsChainHash(evPrev))
                {
                    unsealed++;
                    continue;
                }
                sealedCount++;
                if (firstBroken < 0)
                {
                    if (evPrev != prev)
                    { firstBroken = i; reason = "prev_mismatch"; }
                    else if (ChainHashOf(ev, evPrev) != hash)
                    { firstBroken = i; reason = "hash_mismatch"; }
                }
                prev = hash;
            }
            string storedHead = doc == null ? null
                : SafeString(doc["chainHead"]);
            if (firstBroken < 0 && sealedCount > 0 &&
                unsealed > 0)
            {
                // Whole-document atomic writes never produce a
                // partial seal; some-sealed/some-not is editing.
                reason = "partial_seal";
                for (int i = 0; i < count; i++)
                {
                    var ev = events[i] as JObject;
                    if (ev != null &&
                        !IsChainHash(SafeString(ev["chainHash"])))
                    { firstBroken = i; break; }
                }
            }
            // mon0637: a present-but-wrong-typed seal/head
            // (numeric/object) read as absent legacy and the
            // edited document verified valid. Present means
            // it must be a hash.
            if (firstBroken < 0 && doc != null &&
                ((doc["chainHead"] != null &&
                  !IsChainHash(storedHead)) ||
                 (doc["docSeal"] != null &&
                  !IsChainHash(SafeString(doc["docSeal"]))) ||
                 (doc["summarySeal"] != null &&
                  !IsChainHash(SafeString(doc["summarySeal"])))))
            {
                firstBroken = -2;
                reason = "seal_malformed";
            }
            // mon0707: deleting chainHead together with both
            // seals downgraded a sealed document to valid.
            // Sealed events prove chainHead was written (the
            // chain era always stored it), so its absence is
            // deletion, not a legacy document. A genuinely
            // unsealed legacy document has no sealed events.
            if (firstBroken < 0 && sealedCount > 0 &&
                doc != null && doc["chainHead"] == null)
            {
                firstBroken = -2;
                reason = "head_missing";
            }
            // mon0807: stripping chainPrev/chainHash from EVERY
            // event kept head+seals, read unsealed_legacy, and
            // the next persist re-sealed/laundered the tamper.
            // A non-genesis head, either seal, or a legacy-seal
            // count proves the chain era: no sealed events is
            // then deletion, not legacy. Genuine legacy has
            // none of these.
            if (firstBroken < 0 && sealedCount == 0 &&
                unsealed > 0 && doc != null &&
                ((IsChainHash(storedHead) &&
                  storedHead != ChainGenesis) ||
                 doc["docSeal"] != null ||
                 doc["summarySeal"] != null ||
                 SafeInt(doc["chainLegacySealed"], 0) > 0))
            {
                firstBroken = -2;
                reason = "seal_stripped";
            }
            if (firstBroken < 0 && IsChainHash(storedHead) &&
                storedHead != prev &&
                (sealedCount > 0 || count == 0))
            {
                // Remaining prefix verifies but the head does not
                // match: tail events were deleted (or appended
                // without sealing).
                firstBroken = count;
                reason = "head_mismatch";
            }
            var marker = doc == null ? null
                : doc["chainBroken"] as JObject;
            // mon0507: the chain sealed only events[]; counters,
            // the chainBroken marker, identity and environment
            // could be edited undetected. docSeal covers every
            // top-level field except events/summary/docSeal
            // (summary is derived and recomputed on export;
            // chainHead inside the seal binds it to the chain).
            string docSealState = "absent";
            if (doc != null)
            {
                string storedSeal = SafeString(doc["docSeal"]);
                if (storedSeal == null && doc["docSeal"] != null)
                    docSealState = "mismatch";
                else if (storedSeal == null &&
                         doc["summarySeal"] != null)
                    // summarySeal is a later field, always
                    // written together with docSeal: its
                    // presence without docSeal is deletion,
                    // not a legacy document.
                    docSealState = "mismatch";
                else if (storedSeal == null)
                    docSealState = "absent_legacy";
                else if (IsChainHash(storedSeal) &&
                         storedSeal == DocSealOf(doc))
                    docSealState = "sealed";
                else
                {
                    docSealState = "mismatch";
                    if (firstBroken < 0 && marker == null)
                    {
                        firstBroken = -2;
                        reason = "doc_seal_mismatch";
                    }
                }
            }
            // mon0537: summary was excluded from docSeal as
            // "derived", but the stored summary is what a reader
            // of the raw file sees: zeroing failureCount and
            // deleting lastFailure read valid/sealed. summarySeal
            // (itself docSeal-covered) seals the stored summary;
            // export still recomputes the truth, and now the
            // tamper is named instead of silently corrected.
            string summarySealState = "absent";
            if (doc != null)
            {
                string storedSummarySeal =
                    SafeString(doc["summarySeal"]);
                var storedSummary = doc["summary"] as JObject;
                if (storedSummarySeal == null &&
                    doc["summarySeal"] != null)
                    summarySealState = "mismatch";
                else if (storedSummarySeal == null)
                    summarySealState = docSealState == "mismatch"
                        ? "absent" : "absent_legacy";
                else if (IsChainHash(storedSummarySeal) &&
                         storedSummary != null &&
                         storedSummarySeal ==
                             SummarySealOf(storedSummary))
                    summarySealState = "sealed";
                else
                {
                    summarySealState = "mismatch";
                    if (firstBroken < 0 && marker == null)
                    {
                        firstBroken = -2;
                        reason = "summary_seal_mismatch";
                    }
                }
            }
            if ((docSealState == "mismatch" ||
                 summarySealState == "mismatch") &&
                firstBroken < 0 && marker == null)
            {
                firstBroken = -2;
                reason = docSealState == "mismatch"
                    ? "doc_seal_mismatch"
                    : "summary_seal_mismatch";
            }
            string status;
            if (count == 0 && firstBroken == -1 && marker == null)
                status = "empty";
            else if (sealedCount == 0 && unsealed > 0 &&
                     firstBroken == -1 && marker == null)
                status = "unsealed_legacy";
            else if (firstBroken != -1 || marker != null)
                status = "broken";
            else status = "valid";
            var result = new JObject
            {
                ["status"] = status,
                ["sealedEvents"] = sealedCount,
                ["unsealedEvents"] = unsealed,
                ["head"] = prev,
                ["docSeal"] = docSealState,
                ["summarySeal"] = summarySealState
            };
            if (status == "broken")
            {
                result["firstBrokenIndex"] = firstBroken >= 0
                    ? firstBroken
                    : marker == null ? -1
                    : SafeInt(marker["firstBrokenIndex"], -1);
                result["reason"] = reason ??
                    SafeString(marker["reason"]) ??
                    "previously_broken";
            }
            if (doc != null &&
                SafeInt(doc["chainLegacySealed"], 0) > 0)
                result["legacySealed"] =
                    SafeInt(doc["chainLegacySealed"], 0);
            return result;
        }

        /// <summary>Caller holds Gate + mutex. Seal after
        /// append/dedupe/trim. priorChain is the verification of
        /// the document as read from disk, before this persist
        /// mutated it.</summary>
        private static void SealChain(JArray events, JObject doc,
            JObject priorChain, HashSet<JObject> legacyRefs)
        {
            string priorStatus = SafeString(priorChain["status"]);
            if (priorStatus == "broken")
            {
                if (!(doc["chainBroken"] is JObject))
                    doc["chainBroken"] = new JObject
                    {
                        ["firstBrokenIndex"] =
                            SafeInt(priorChain["firstBrokenIndex"], -1),
                        ["reason"] =
                            SafeString(priorChain["reason"]) ??
                            "previously_broken",
                        ["detectedUtc"] = UtcNow()
                    };
                // Seal only the unsealed tail (events appended by
                // this persist); existing hashes stay untouched
                // so the break remains exactly where it was.
                int tailStart = events.Count;
                while (tailStart > 0)
                {
                    var ev = events[tailStart - 1] as JObject;
                    if (ev == null ||
                        IsChainHash(SafeString(ev["chainHash"])))
                        break;
                    tailStart--;
                }
                string prev = ChainGenesis;
                for (int i = tailStart - 1; i >= 0; i--)
                {
                    var ev = events[i] as JObject;
                    if (ev != null &&
                        IsChainHash(SafeString(ev["chainHash"])))
                    { prev = SafeString(ev["chainHash"]); break; }
                }
                for (int i = tailStart; i < events.Count; i++)
                {
                    var ev = events[i] as JObject;
                    if (ev == null) continue;
                    ev["chainPrev"] = prev;
                    ev["chainHash"] = ChainHashOf(ev, prev);
                    prev = SafeString(ev["chainHash"]);
                }
                if (events.Count > 0)
                {
                    var last = events[events.Count - 1] as JObject;
                    if (last != null &&
                        IsChainHash(SafeString(last["chainHash"])))
                        doc["chainHead"] =
                            SafeString(last["chainHash"]);
                }
                return;
            }
            // Valid / legacy / empty before this persist: re-seal
            // whole (dedupe merge and trim legitimately changed
            // the event set). Legacy events sealed for the first
            // time are counted, never claimed always-sealed.
            int legacySealedNow = 0;
            string chainPrev = ChainGenesis;
            foreach (JToken token in events)
            {
                var ev = token as JObject;
                if (ev == null) continue;
                if (legacyRefs != null && legacyRefs.Contains(ev))
                    legacySealedNow++;
                ev["chainPrev"] = chainPrev;
                ev["chainHash"] = ChainHashOf(ev, chainPrev);
                chainPrev = SafeString(ev["chainHash"]);
            }
            doc["chainHead"] = chainPrev;
            if (legacySealedNow > 0)
                doc["chainLegacySealed"] =
                    SafeInt(doc["chainLegacySealed"], 0) +
                    legacySealedNow;
        }

        /// <summary>Document seal over every top-level field
        /// except events (chain-sealed), summary (derived,
        /// recomputed on export) and docSeal itself. Includes
        /// chainHead, so the seal is bound to the event chain.
        /// Same tamper-evidence limits as the chain: no secret,
        /// a determined editor can recompute it.</summary>
        private static string DocSealOf(JObject doc)
        {
            var clone = (JObject)doc.DeepClone();
            clone.Remove("events");
            clone.Remove("summary");
            clone.Remove("docSeal");
            var sb = new StringBuilder();
            sb.Append("omnix-doc-seal-v1\n");
            AppendCanonical(clone, sb);
            return Sha256Hex(sb.ToString());
        }

        /// <summary>Caller holds Gate + mutex. Recompute the
        /// summary and (re)seal the document. A doc seal found
        /// mismatched on disk is NEVER re-sealed over: the stale
        /// seal stays so the evidence of editing survives, same
        /// rule as the event chain.</summary>
        private static string SummarySealOf(JObject summary)
        {
            var sb = new StringBuilder();
            sb.Append("omnix-summary-seal-v1\n");
            AppendCanonical(summary, sb);
            return Sha256Hex(sb.ToString());
        }

        private static void RefreshSummaryAndSeal(JArray events,
            JObject doc, JObject priorChain)
        {
            // mon0537: a summary-seal mismatch is never re-sealed
            // over either; stale seals stay as evidence.
            bool reseal = SafeString(priorChain["docSeal"]) !=
                    "mismatch" &&
                SafeString(priorChain["summarySeal"]) !=
                    "mismatch";
            if (reseal)
            {
                doc.Remove("docSeal");
                doc.Remove("summarySeal");
                // Sealing a pre-summarySeal document cannot
                // retroactively prove its stored summary.
                if (SafeString(priorChain["docSeal"]) ==
                        "sealed" &&
                    SafeString(priorChain["summarySeal"]) ==
                        "absent_legacy" &&
                    !SafeBool(doc["chainLegacySummarySealed"]))
                    doc["chainLegacySummarySealed"] = true;
            }
            doc["summary"] = Summary(events, doc);
            if (!reseal) return;
            var chain = doc["summary"]["chain"] as JObject;
            if (chain != null)
            {
                chain["docSeal"] = "sealed";
                chain["summarySeal"] = "sealed";
            }
            doc["summarySeal"] =
                SummarySealOf((JObject)doc["summary"]);
            doc["docSeal"] = DocSealOf(doc);
        }

        // Canonical host of a snapshot, "" when host-less.
        private static string SnapshotHostOf(JObject snapshot)
        {
            string raw = snapshot == null ? null
                : SafeString(snapshot["host"]);
            return string.IsNullOrWhiteSpace(raw) ? ""
                : CanonicalHost(CleanToken(raw, 32));
        }

        // True when incoming may replace existing: no
        // startedUtc on either side keeps legacy behaviour;
        // an older-started snapshot never regresses a newer.
        private static bool SnapshotNotOlder(JObject incoming,
            JObject existing)
        {
            if (existing == null) return true;
            DateTime inc, cur;
            if (!TryParseUtc(SafeString(
                    incoming["startedUtc"]), out inc) ||
                !TryParseUtc(SafeString(
                    existing["startedUtc"]), out cur))
                return true;
            return inc >= cur;
        }

        /// <summary>Persisted dual-monitor snapshot (mon0507):
        /// the previous audit run's finding identities, stored
        /// in the bug document (docSeal-covered) so a later
        /// session/process compares against it instead of only
        /// consecutive in-memory runs. Returns false when the
        /// snapshot could not be stored; never throws.</summary>
        internal static bool PersistAuditSnapshot(JObject snapshot)
        {
            if (snapshot == null) return false;
            lock (Gate)
            {
                // mon0107d27: count a queued snapshot this
                // landing supersedes BEFORE the write, so
                // the write merges the counter it claims
                // in its summary (it was incremented after
                // the write and lost on restart). Rolled
                // back on deterministic failure, where the
                // queued snapshot survives.
                string landedHost0 = SnapshotHostOf(snapshot);
                string queuedHost0 = _pendingAuditSnapshot ==
                    null ? null
                    : SnapshotHostOf(_pendingAuditSnapshot);
                bool supersedeCounted =
                    _pendingAuditSnapshot != null &&
                    SafeString(_pendingAuditSnapshot
                        ["runId"]) !=
                    SafeString(snapshot["runId"]) &&
                    (queuedHost0 == null ||
                     landedHost0.Length == 0 ||
                     queuedHost0.Length == 0 ||
                     string.Equals(landedHost0, queuedHost0,
                         StringComparison.OrdinalIgnoreCase));
                if (supersedeCounted)
                    _supersededAuditSnapshots =
                        (int)Math.Min(int.MaxValue,
                            (long)_supersededAuditSnapshots
                            + 1);
                bool transient;
                if (TryPersistAuditSnapshot(snapshot,
                        out transient))
                {
                    // A landed snapshot supersedes any queued
                    // older one; it must never resurrect.
                    // mon1907d: only for the same host (or a
                    // host-less snapshot, which is latest
                    // overall): a Word persist dropped a
                    // queued Excel snapshot forever.
                    string landedHost = SnapshotHostOf(snapshot);
                    string queuedHost = _pendingAuditSnapshot ==
                        null ? null
                        : SnapshotHostOf(_pendingAuditSnapshot);
                    if (queuedHost == null ||
                        landedHost.Length == 0 ||
                        queuedHost.Length == 0 ||
                        string.Equals(landedHost, queuedHost,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        // Superseded queued run counted
                        // before the write (mon0107d27).
                        _pendingAuditSnapshot = null;
                        _pendingAuditSnapshotDir = null;
                    }
                    // Stale/cap/wipe counters moved inside
                    // the landed write; journal totals too.
                    NoteDropCountersChangedLocked(false);
                    return true;
                }
                if (transient)
                {
                    // mon2337d26: newer queued run overwrites
                    // the older queued one; count it (unless
                    // the pre-write count already did).
                    if (!supersedeCounted &&
                        _pendingAuditSnapshot != null &&
                        SafeString(_pendingAuditSnapshot
                            ["runId"]) !=
                        SafeString(snapshot["runId"]))
                        _supersededAuditSnapshots =
                            (int)Math.Min(int.MaxValue,
                                (long)_supersededAuditSnapshots
                                + 1);
                    _pendingAuditSnapshot =
                        (JObject)snapshot.DeepClone();
                    _pendingAuditSnapshotDir = LogsDir;
                    NoteDropCountersChangedLocked(false);
                    ArmPendingTimerLocked();
                }
                else if (!transient)
                {
                    // mon0137d27 (backlog): deterministic
                    // hard failure (oversize) dropped this
                    // snapshot uncounted -- the queued-
                    // snapshot flush path counted its hard
                    // drop, this path did not, so neither
                    // export nor file showed the loss.
                    if (supersedeCounted &&
                        _supersededAuditSnapshots > 0)
                        // Queued run was not superseded
                        // after all.
                        _supersededAuditSnapshots--;
                    _droppedAuditSnapshots =
                        (int)Math.Min(int.MaxValue,
                            (long)_droppedAuditSnapshots + 1);
                    // mon0207d27 backlog: the document
                    // cannot be rewritten (hard failure),
                    // so force the counter to the sidecar
                    // now, before any next persist.
                    NoteDropCountersChangedLocked(true);
                }
                return false;
            }
        }

        // Caller holds Gate. transient=true for mutex/read/
        // write failures worth retrying; oversize is not.
        private static bool TryPersistAuditSnapshot(
            JObject snapshot, out bool transient)
        {
            transient = false;
            // mon0107d27: this write refreshed the summary
            // (merged view) without merging session dropped
            // counters into the document, so the file's
            // summary claimed deltas its droppedByReason
            // lacked and restart lost them. Merge like
            // PersistBatch; roll watermarks back on failure.
            MergeWatermarks marks =
                SnapshotMergeWatermarksLocked();
            // mon0137d27: stale/cap/wipe losses counted
            // below before MergeSessionDroppedLocked, so
            // this write persists them; a failed write
            // must roll them back or the retry recounts
            // a loss that never landed.
            int supersededBefore = _supersededAuditSnapshots;
            int droppedBefore = _droppedAuditSnapshots;
            {

                Mutex mutex = null;
                bool acquired = false;
                try
                {
                    Directory.CreateDirectory(LogsDir);
                    try
                    {
                        if (SimulateMutexFailureForTests)
                            throw new UnauthorizedAccessException(
                                "simulated mutex failure");
                        mutex = new Mutex(false,
                            "Local\\OMNIX-BugMonitor-" +
                            StableHash(LogsDir));
                        try { acquired = mutex.WaitOne(750); }
                        catch (AbandonedMutexException)
                        { acquired = true; }
                    }
                    catch (PlatformNotSupportedException)
                    {
                        if (mutex != null)
                        {
                            try { mutex.Dispose(); } catch { }
                            mutex = null;
                        }
                    }
                    catch { transient = true; return false; }
                    if (mutex != null && !acquired)
                    { transient = true; return false; }
                    bool transientReadFailure;
                    JObject doc = ReadDocumentCachedLocked(
                        out transientReadFailure);
                    if (transientReadFailure)
                    { transient = true; return false; }
                    bool docExisted = doc != null;
                    if (doc == null) doc = NewDocument();
                    var events = doc["events"] as JArray;
                    if (events == null)
                    { events = new JArray(); doc["events"] = events; }
                    JObject priorChain = VerifyChain(events, doc);
                    var legacyRefs = new HashSet<JObject>();
                    if (SafeString(priorChain["status"]) ==
                            "unsealed_legacy")
                        foreach (JToken t in events)
                            if (t is JObject)
                                legacyRefs.Add((JObject)t);
                    if (docExisted &&
                        SafeString(priorChain["docSeal"]) ==
                            "absent_legacy" &&
                        !SafeBool(doc["chainLegacyDocSealed"]))
                        doc["chainLegacyDocSealed"] = true;
                    if (_pendingCorruptBackups > 0 &&
                        _pendingCorruptDir == LogsDir)
                        doc["corruptRecovery"] = new JObject
                        {
                            ["backups"] = _pendingCorruptBackups,
                            ["detectedUtc"] = UtcNow()
                        };
                    // mon0637: the snapshot was stored raw; a
                    // credential-shaped runId/checkId/category
                    // or aggregates key reached the bug file
                    // verbatim. Redact like every other path
                    // (hash fields survive via RedactToken).
                    var storedSnapshot =
                        (JObject)RedactToken(snapshot);
                    // mon1907d: an older-started snapshot
                    // landing late (queued retry, second
                    // process) regressed the slots; the next
                    // dual compare ran against a stale run.
                    JObject priorLegacy =
                        doc["lastAuditSnapshot"] as JObject;
                    bool notOlderThanLegacy = SnapshotNotOlder(
                        storedSnapshot, priorLegacy);
                    if (notOlderThanLegacy)
                        doc["lastAuditSnapshot"] = storedSnapshot;
                    // mon0837: one shared snapshot slot meant
                    // Excel and Word audits clobbered each
                    // other's previous run and compared across
                    // hosts. Keep a per-host slot too (bounded);
                    // the legacy slot stays for older readers.
                    // CleanToken(null) is "unknown", not empty:
                    // a host-less snapshot must stay host-less.
                    string rawSnapshotHost =
                        SafeString(storedSnapshot["host"]);
                    string snapshotHost =
                        string.IsNullOrWhiteSpace(rawSnapshotHost)
                            ? "" : CanonicalHost(CleanToken(
                                rawSnapshotHost, 32));
                    bool storedAnywhere = notOlderThanLegacy;
                    bool hostSlotCapDropped = false;
                    if (string.IsNullOrEmpty(snapshotHost))
                    {
                        // A host-less (legacy) snapshot is the
                        // latest overall; per-host slots from
                        // before it are stale and must not
                        // shadow it on load. An older-started
                        // one must not wipe newer slots.
                        if (notOlderThanLegacy)
                        {
                            // mon0137d27: wiped per-host
                            // baselines vanished uncounted.
                            var wiped = doc[
                                "lastAuditSnapshotsByHost"]
                                as JObject;
                            if (wiped != null &&
                                wiped.Count > 0)
                                _supersededAuditSnapshots =
                                    (int)Math.Min(
                                        int.MaxValue,
                                        (long)
                                        _supersededAuditSnapshots
                                        + wiped.Count);
                            doc.Remove(
                                "lastAuditSnapshotsByHost");
                        }
                    }
                    else
                    {
                        var byHost = doc["lastAuditSnapshotsByHost"]
                            as JObject;
                        if (byHost == null)
                        {
                            byHost = new JObject();
                            doc["lastAuditSnapshotsByHost"] = byHost;
                        }
                        bool slotFree =
                            byHost[snapshotHost] != null ||
                            byHost.Count < 8;
                        if (slotFree &&
                            SnapshotNotOlder(storedSnapshot,
                                byHost[snapshotHost] as JObject))
                        {
                            byHost[snapshotHost] =
                                (JObject)storedSnapshot.DeepClone();
                            storedAnywhere = true;
                        }
                        else if (!slotFree)
                            // mon0137d27: 9th host's slot
                            // silently never stored; legacy
                            // held it only until the next
                            // host overwrote legacy.
                            hostSlotCapDropped = true;
                    }
                    if (hostSlotCapDropped)
                        _droppedAuditSnapshots =
                            (int)Math.Min(int.MaxValue,
                                (long)_droppedAuditSnapshots
                                + 1);
                    else if (!storedAnywhere)
                        // mon0137d27: stale incoming stored
                        // nowhere (both slots newer) yet
                        // returned true uncounted; caller
                        // believed this run became the
                        // dual-monitor baseline.
                        _supersededAuditSnapshots =
                            (int)Math.Min(int.MaxValue,
                                (long)_supersededAuditSnapshots
                                + 1);
                    MergeSessionDroppedLocked(doc);
                    SealChain(events, doc, priorChain, legacyRefs);
                    doc["buildStamp"] = BuildStamp();
                    doc["appVersion"] = "v0.4";
                    DateTime updatedUtc = MonotonicUtcNow();
                    DateTime floorUtc;
                    if (TryLastEventUtc(events, out floorUtc) &&
                        floorUtc > updatedUtc)
                        updatedUtc = floorUtc;
                    doc["updatedUtc"] = FormatUtc(updatedUtc);
                    doc["updatedLocal"] = FormatLocal(updatedUtc);
                    RefreshSummaryAndSeal(events, doc, priorChain);
                    string serialized =
                        doc.ToString(Formatting.Indented);
                    if (Encoding.UTF8.GetByteCount(serialized) >
                            MaxDocumentBytes &&
                        Encoding.UTF8.GetByteCount(
                            doc.ToString(Formatting.None)) >
                            MaxDocumentBytes)
                    {
                        ClearDocCacheLocked();
                        RestoreMergeWatermarksLocked(marks);
                        _supersededAuditSnapshots =
                            supersededBefore;
                        _droppedAuditSnapshots = droppedBefore;
                        return false;
                    }
                    if (!WriteDocumentLocked(serialized))
                    {
                        ClearDocCacheLocked();
                        RestoreMergeWatermarksLocked(marks);
                        _supersededAuditSnapshots =
                            supersededBefore;
                        _droppedAuditSnapshots = droppedBefore;
                        transient = true;
                        return false;
                    }
                    CacheDocLocked(doc, serialized);
                    _pendingCorruptBackups = 0;
                    _pendingCorruptDir = null;
                    return true;
                }
                catch
                {
                    ClearDocCacheLocked();
                    RestoreMergeWatermarksLocked(marks);
                    _supersededAuditSnapshots =
                        supersededBefore;
                    _droppedAuditSnapshots = droppedBefore;
                    transient = true;
                    return false;
                }
                finally
                {
                    if (acquired && mutex != null)
                    { try { mutex.ReleaseMutex(); } catch { } }
                    if (mutex != null)
                    { try { mutex.Dispose(); } catch { } }
                }
            }
        }

        /// <summary>Previous audit snapshot from the persisted
        /// bug document, or null when absent/malformed. Read
        /// only: never quarantines, never throws.</summary>
        internal static JObject LoadLastAuditSnapshot()
        {
            return LoadLastAuditSnapshot(null);
        }

        // mon0837: prefer this host's own previous snapshot;
        // fall back to the legacy shared slot (another host's
        // run, which the caller labels host_changed instead of
        // comparing against it).
        internal static JObject LoadLastAuditSnapshot(string host)
        {
            try
            {
                JObject doc = ReadDocument(false);
                JObject snapshot = null;
                if (doc != null && !string.IsNullOrEmpty(host))
                {
                    var byHost = doc["lastAuditSnapshotsByHost"]
                        as JObject;
                    if (byHost != null)
                        foreach (JProperty prop in
                                 byHost.Properties())
                            // mon1907d: compare canonical
                            // hosts, so a legacy EXCEL.EXE
                            // slot answers an Excel load.
                            if (string.Equals(
                                    CanonicalHost(CleanToken(
                                        prop.Name, 32)),
                                    CanonicalHost(CleanToken(
                                        host, 32)),
                                    StringComparison
                                        .OrdinalIgnoreCase))
                                snapshot = prop.Value as JObject;
                }
                if (snapshot == null)
                    snapshot = doc == null ? null
                        : doc["lastAuditSnapshot"] as JObject;
                if (snapshot == null ||
                    string.IsNullOrEmpty(
                        SafeString(snapshot["runId"])) ||
                    !(snapshot["findings"] is JArray) ||
                    !(snapshot["skippedAreas"] is JArray))
                    return null;
                // mon0807: the snapshot is docSeal-covered at
                // persist, but load never checked: an edited
                // snapshot (docSeal mismatch) drove the dual
                // comparison, suppressing/fabricating
                // disagreements. A broken chain means honestly
                // not compared; genuine legacy (no seals to
                // check) still loads.
                JObject chain = VerifyChain(
                    doc["events"] as JArray, doc);
                if (SafeString(chain["status"]) == "broken")
                    return null;
                return (JObject)snapshot.DeepClone();
            }
            catch { return null; }
        }

        private static string HashBytes(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(bytes));
        }

        private static JObject ReadDocumentCachedLocked(
            out bool transientFailure)
        {
            transientFailure = false;
            string path = BugFilePath;
            try
            {
                var info = new FileInfo(path);
                if (_cachedDoc != null && _cachedDocPath == path &&
                    info.Exists && info.Length == _cachedDocLength &&
                    info.LastWriteTimeUtc.Ticks == _cachedDocTicks &&
                    _cachedDocHash != null)
                {
                    // Stamp match is not identity: verify content.
                    byte[] bytes;
                    using (var stream = new FileStream(path,
                               FileMode.Open, FileAccess.Read,
                               FileShare.ReadWrite | FileShare.Delete))
                    {
                        bytes = new byte[stream.Length];
                        int read = 0;
                        while (read < bytes.Length)
                        {
                            int n = stream.Read(bytes, read,
                                bytes.Length - read);
                            if (n <= 0) break;
                            read += n;
                        }
                        if (read != bytes.Length)
                            throw new IOException("short read");
                    }
                    if (HashBytes(bytes) == _cachedDocHash)
                        return _cachedDoc;
                    ClearDocCacheLocked();
                }
                long length = info.Exists ? info.Length : -1;
                long ticks = info.Exists ? info.LastWriteTimeUtc.Ticks : 0;
                string hash = null;
                if (info.Exists && length <= 64L * 1024 * 1024)
                {
                    try { hash = HashBytes(File.ReadAllBytes(path)); }
                    catch { hash = null; }
                }
                JObject doc = ReadDocumentLocked(true,
                    out transientFailure);
                if (doc == null) { ClearDocCacheLocked(); return null; }
                // Only cache when the stamp still matches what we
                // hashed: an external change mid-read must not pin
                // a hash that does not describe the parsed doc.
                var after = new FileInfo(path);
                if (hash != null && after.Exists &&
                    after.Length == length &&
                    after.LastWriteTimeUtc.Ticks == ticks)
                {
                    _cachedDoc = doc;
                    _cachedDocPath = path;
                    _cachedDocLength = length;
                    _cachedDocTicks = ticks;
                    _cachedDocHash = hash;
                }
                else ClearDocCacheLocked();
                return doc;
            }
            catch
            {
                ClearDocCacheLocked();
                return ReadDocumentLocked(true, out transientFailure);
            }
        }

        private static void CacheDocLocked(JObject doc,
            string serialized)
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
                _cachedDocHash = HashBytes(
                    new UTF8Encoding(false).GetBytes(serialized));
            }
            catch { ClearDocCacheLocked(); }
        }

        private static void ClearDocCacheLocked()
        {
            _cachedDoc = null;
            _cachedDocPath = null;
            _cachedDocLength = -1;
            _cachedDocTicks = 0;
            _cachedDocHash = null;
            // Fingerprint knowledge was derived from the cached
            // document; without it a warning repeat must persist
            // synchronously again (safe direction, round 18).
            InvalidateFingerprintIndexLocked();
        }

        private static bool WriteDocumentLocked(string serialized)
        {
            // Last protection barrier before disk: a document read
            // back or restored whole must never re-persist a
            // registered secret in clear (see
            // LogRedactor.ProtectDocumentTextForStorage). Clean
            // documents pass byte-identical.
            serialized = LogRedactor
                .ProtectDocumentTextForStorage(serialized);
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

        // mon0437d27: reconcile a capped jsonl export:
        // lines actually exported (the omitted-marker
        // element is not a line), malformed lines among
        // them, and what the cap/tail left out.
        // mon0507d27: present/unreadable come from the
        // same read snapshot (a second File.Exists probe
        // could disagree with the array beside it), and
        // malformed/blank lines the cap left out are
        // counted too, so exported+omitted reconciles
        // the whole tail window.
        private static JObject JsonLinesExportSummary(
            JArray arr, bool present, bool unreadable,
            int blankLines)
        {
            int omitted = 0;
            int omittedMalformed = 0;
            bool tailTruncated = false;
            int malformed = 0;
            int lines = 0;
            foreach (JToken token in arr)
            {
                var obj = token as JObject;
                if (obj != null &&
                    obj["omittedEarlierLines"] != null)
                {
                    omitted = Math.Max(0, SafeInt(
                        obj["omittedEarlierLines"], 0));
                    omittedMalformed = Math.Max(0, SafeInt(
                        obj["omittedMalformedLines"], 0));
                    tailTruncated =
                        SafeBool(obj["tailTruncated"]);
                    continue;
                }
                lines++;
                if (obj != null &&
                    obj["malformedLine"] != null)
                    malformed++;
            }
            return new JObject
            {
                ["present"] = present,
                ["unreadable"] = unreadable,
                ["linesExported"] = lines,
                ["malformedLinesExported"] = malformed,
                ["omittedEarlierLines"] = omitted,
                ["omittedMalformedLines"] = omittedMalformed,
                ["blankLinesSkipped"] = Math.Max(0,
                    blankLines),
                ["tailTruncated"] = tailTruncated
            };
        }

        // Export form: the cap must say what it left out. The
        // plain form silently dropped earlier lines, so a capped
        // install/runtime/error tail looked complete.
        private static JArray ReadJsonLinesExport(string path,
            int max, out JObject summary,
            long tailBytes = 2L * 1024 * 1024,
            int maxLineChars = 65536)
        {
            int omitted; bool partialTail;
            int omittedMalformed; int blankLines;
            bool present; bool unreadable;
            JArray arr = ReadJsonLines(path, max, out omitted,
                out partialTail, out omittedMalformed,
                out blankLines, out present, out unreadable,
                tailBytes, maxLineChars);
            if (omitted > 0 || partialTail)
            {
                var marker = new JObject
                {
                    ["omittedEarlierLines"] = omitted,
                    ["omittedMalformedLines"] =
                        omittedMalformed,
                    ["tailTruncated"] = partialTail
                };
                arr.Insert(0, marker);
            }
            summary = JsonLinesExportSummary(arr, present,
                unreadable, blankLines);
            return arr;
        }

        private static JArray ReadJsonLines(string path, int max,
            out int omitted)
        {
            bool partialTail; int omittedMalformed;
            int blankLines; bool present; bool unreadable;
            return ReadJsonLines(path, max, out omitted,
                out partialTail, out omittedMalformed,
                out blankLines, out present, out unreadable);
        }

        private static JArray ReadJsonLines(string path, int max,
            out int omitted, out bool partialTail,
            out int omittedMalformed, out int blankLines,
            out bool present, out bool unreadable,
            long tailBytes = 2L * 1024 * 1024,
            int maxLineChars = 65536)
        {
            omitted = 0;
            omittedMalformed = 0;
            blankLines = 0;
            partialTail = false;
            present = false;
            unreadable = false;
            var arr = new JArray();
            var lines = new List<string>();
            try
            {
                // mon0507d27: a directory (or any non-file)
                // in the evidence file's place read exactly
                // like absent; name it present+unreadable.
                if (Directory.Exists(path))
                {
                    present = true;
                    unreadable = true;
                    return arr;
                }
                if (!File.Exists(path)) return arr;
                present = true;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                {
                    long tail = tailBytes;
                    bool partial = stream.Length > tail;
                    partialTail = partial;
                    if (partial) stream.Seek(-tail, SeekOrigin.End);
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        string line; bool first = true;
                        while ((line = reader.ReadLine()) != null)
                        {
                            if (first && partial) { first = false; continue; }
                            first = false;
                            // Blank lines are torn-write
                            // evidence; count, don't vanish.
                            if (string.IsNullOrWhiteSpace(line))
                            {
                                blankLines++;
                                continue;
                            }
                            // An overlong line is evidence too: it
                            // used to vanish silently (an installer
                            // error with a long summary undercounted
                            // errors). Keep a bounded marker.
                            // mon0407: Logger writes rich lines
                            // up to 65536 chars; the 16384 export
                            // cap replaced exactly the longest,
                            // most diagnostic runtime events with
                            // a malformed marker.
                            if (line.Length > maxLineChars)
                                lines.Add("{\"malformedLine\":" +
                                    "\"<overlong line omitted: " +
                                    line.Length + " chars>\"}");
                            else lines.Add(line);
                        }
                    }
                }
            }
            catch (FileNotFoundException)
            {
                present = false;
                return arr;
            }
            catch (DirectoryNotFoundException)
            {
                present = false;
                return arr;
            }
            catch
            {
                // mon0507d27: locked/IO failure exported
                // like an empty file, and lines already
                // read before the failure were thrown
                // away. Name unreadable; still export
                // the partial lines actually read.
                present = true;
                unreadable = true;
            }
            omitted = Math.Max(0, lines.Count - max);
            // mon0507d27: malformed among the omitted
            // earlier lines counted nowhere, so a file
            // corrupt at the head exported malformed=0.
            // Same classification as exported lines:
            // unparseable, or the overlong marker.
            for (int i = 0; i < omitted; i++)
            {
                try
                {
                    JObject parsed = JObject.Parse(lines[i]);
                    if (parsed["malformedLine"] != null)
                        omittedMalformed++;
                }
                catch { omittedMalformed++; }
            }
            for (int i = omitted; i < lines.Count; i++)
            {
                try { arr.Add(RedactToken(JObject.Parse(lines[i]))); }
                catch
                {
                    // mon1737d26: malformed-line 500
                    // cap silent, original length lost.
                    bool cut; int chars;
                    string storedLine = CleanText(
                        lines[i], 500, out cut,
                        out chars);
                    var malformed = new JObject
                    {
                        ["malformedLine"] = storedLine
                    };
                    if (cut)
                    {
                        malformed["malformedLineChars"] =
                            chars;
                        malformed[
                            "malformedLineTruncated"] =
                            true;
                    }
                    arr.Add(malformed);
                }
            }
            return arr;
        }

        // mon0507d27: text tails reconcile like jsonl:
        // present/unreadable split from empty/absent,
        // linesExported excludes the omitted-marker
        // string, truncated (>1000 char) lines counted
        // exported and omitted.
        private static JArray ReadLogTail(string fileName,
            int maxLines, out JObject summary)
        {
            var arr = new JArray();
            var lines = new List<string>();
            var truncated = new List<bool>();
            bool present = false;
            bool unreadable = false;
            bool partial = false;
            try
            {
                string path = Path.Combine(LogsDir, fileName);
                if (Directory.Exists(path))
                {
                    present = true;
                    unreadable = true;
                }
                else if (File.Exists(path))
                {
                    present = true;
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                               FileShare.ReadWrite | FileShare.Delete))
                    {
                        const long tail = 512L * 1024;
                        partial = stream.Length > tail;
                        if (partial) stream.Seek(-tail, SeekOrigin.End);
                        using (var reader = new StreamReader(stream, Encoding.UTF8))
                        {
                            string line; bool first = true;
                            while ((line = reader.ReadLine()) != null)
                            {
                                if (first && partial) { first = false; continue; }
                                first = false;
                                // Overlong line: keep the original
                                // length, not just an ellipsis, so the
                                // reader knows how much is missing.
                                truncated.Add(line.Length > 1000);
                                lines.Add(line.Length > 1000
                                    ? CleanText(line, 1000) +
                                      " <truncated from " + line.Length +
                                      " chars>"
                                    : CleanText(line, 1000));
                            }
                        }
                    }
                }
            }
            catch (FileNotFoundException) { present = false; }
            catch (DirectoryNotFoundException)
            {
                present = false;
            }
            catch
            {
                present = true;
                unreadable = true;
            }
            // Caps must not be silent: a tail that dropped
            // earlier lines/content looked like the whole log.
            // Rotated generations included oldest first
            // (mon0137): .2/.1 evidence vanished at rotation.
            try
            {
                string basePath = Path.Combine(LogsDir, fileName);
                var rotatedLines = new List<string>();
                var rotatedTrunc = new List<bool>();
                for (int gen = 2; gen >= 1; gen--)
                {
                    string genPath = basePath + "." + gen;
                    if (!File.Exists(genPath)) continue;
                    present = true;
                    foreach (string line in
                             File.ReadAllLines(genPath))
                    {
                        rotatedTrunc.Add(line.Length > 1000);
                        rotatedLines.Add(line.Length > 1000
                            ? CleanText(line, 1000) +
                              " <truncated from " +
                              line.Length + " chars>"
                            : CleanText(line, 1000));
                    }
                }
                if (rotatedLines.Count > 0)
                {
                    rotatedLines.AddRange(lines);
                    lines = rotatedLines;
                    rotatedTrunc.AddRange(truncated);
                    truncated = rotatedTrunc;
                }
            }
            catch { }
            int omittedLines = Math.Max(0,
                lines.Count - maxLines);
            if (partial)
                arr.Add("<omitted earlier log content: file " +
                    "larger than the 512KB tail" +
                    (omittedLines > 0
                        ? "; also omitted " + omittedLines +
                          " earlier lines in the tail"
                        : "") + ">");
            else if (omittedLines > 0)
                arr.Add("<omitted " + omittedLines +
                    " earlier lines>");
            int truncatedExported = 0;
            int omittedTruncated = 0;
            for (int i = 0; i < lines.Count; i++)
            {
                if (!truncated[i]) continue;
                if (i < omittedLines) omittedTruncated++;
                else truncatedExported++;
            }
            for (int i = omittedLines; i < lines.Count; i++)
                arr.Add(lines[i]);
            summary = new JObject
            {
                ["present"] = present,
                ["unreadable"] = unreadable,
                ["linesExported"] = lines.Count -
                    omittedLines,
                ["omittedEarlierLines"] = omittedLines,
                ["tailTruncated"] = partial,
                ["truncatedLinesExported"] =
                    truncatedExported,
                ["omittedTruncatedLines"] = omittedTruncated
            };
            return arr;
        }
        private static JToken RedactToken(JToken token)
        {
            return RedactToken(token, 0);
        }

        private static JToken RedactToken(JToken token, int depth)
        {
            if (token == null) return null;
            // Programmatically built evidence can nest far deeper
            // than the JSON parser allows; unbounded recursion
            // here is a stack-overflow crash inside Office.
            if (depth > 32) return new JValue("<truncated-depth>");
            var obj = token as JObject;
            if (obj != null)
            {
                var copy = new JObject();
                // mon0337: {"name":"api_key","value":"plain"}
                // leaked here; the JSON sink already redacted the
                // value sibling of a secret-named pair.
                // mon1337: last sibling won, so
                // {name:api_key,key:theme,value:...} leaked;
                // ANY secret-named sibling redacts the value.
                bool siblingSecret = false;
                foreach (JProperty prop in obj.Properties())
                    if ((string.Equals(prop.Name, "name",
                             StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(prop.Name, "key",
                             StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(prop.Name, "field",
                             StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(prop.Name, "label",
                             StringComparison.OrdinalIgnoreCase)) &&
                        prop.Value != null &&
                        prop.Value.Type == JTokenType.String &&
                        LogRedactor.IsSecretKeyName(
                            (string)prop.Value, true))
                        siblingSecret = true;
                foreach (JProperty prop in obj.Properties())
                {
                    // Property NAMES were copied verbatim: a secret
                    // used as an evidence key leaked even though
                    // every value was redacted. Ordinary diagnostic
                    // keys pass untouched; only names carrying
                    // assignment/path/contact shape pay redaction.
                    // mon0407: bare credential as property name
                    // (sk-.../ghp_...) has none of the old trigger
                    // chars and survived verbatim. Every name
                    // pays redaction; ordinary diagnostic keys
                    // pass through unchanged.
                    string outName = CleanText(prop.Name, 200);
                    if (outName.Length == 0) outName = "redacted-key";
                    if (copy[outName] != null)
                    {
                        int suffix = 2;
                        while (copy[outName + "#" + suffix] != null)
                            suffix++;
                        outName = outName + "#" + suffix;
                    }
                    string name = prop.Name.ToLowerInvariant();
                    string compact = LogRedactor.RemoveChars(name, '_', '-');
                    // mon0337: ONE sensitive-name list shared with
                    // the JSON sink (LogRedactor.IsSecretKeyName);
                    // bare "key" stays a diagnostic label here.
                    bool sensitiveName =
                        prop.Name == "sessionId" ||
                        LogRedactor.IsSecretKeyValue(prop.Name,
                            prop.Value, false) ||
                        (siblingSecret && string.Equals(prop.Name,
                            "value", StringComparison.OrdinalIgnoreCase));
                    bool countLike =
                        compact.Contains("count") ||
                        compact.Contains("total") ||
                        compact.Contains("used") ||
                        compact.Contains("limit") ||
                        compact.Contains("remaining") ||
                        compact.Contains("budget");
                    bool credentialValue =
                        (prop.Value.Type == JTokenType.String &&
                         !(countLike &&
                           long.TryParse(
                               (string)prop.Value,
                               out long _))) ||
                        prop.Value.Type == JTokenType.Array ||
                        prop.Value.Type == JTokenType.Object ||
                        (!countLike &&
                         (prop.Value.Type == JTokenType.Integer ||
                          prop.Value.Type == JTokenType.Float));
                    if ((prop.Name == "chainHash" ||
                         prop.Name == "chainPrev" ||
                         prop.Name == "chainHead" ||
                         prop.Name == "docSeal" ||
                         prop.Name == "summarySeal" ||
                         prop.Name == "identity" ||
                         prop.Name == "digest") &&
                        prop.Value.Type == JTokenType.String &&
                        IsChainHash((string)prop.Value))
                        // Tamper-evidence hashes are diagnostic
                        // evidence, not credentials: redacting them
                        // in the export destroyed verifiability.
                        copy[outName] = prop.Value.DeepClone();
                    else if (prop.Name == "sessionId" &&
                             prop.Value.Type ==
                                 JTokenType.String &&
                             (string)prop.Value == SessionId)
                        // Own session id is a join key, not a
                        // credential (mon0137); foreign ids
                        // still redact below.
                        copy[outName] = prop.Value.DeepClone();
                    else if (sensitiveName && credentialValue)
                        copy[outName] = "<redacted>";
                    else if (IsRichTextField(prop.Name) &&
                             prop.Value.Type == JTokenType.String)
                        // Full chat/prompt/response/formula/
                        // expected/actual text (temporary
                        // debugging, already secret-redacted at
                        // write time): keep it whole in the
                        // sendable report at its field cap
                        // instead of the generic 8000-char cap.
                        copy[outName] = new JValue(
                            CleanTextMarked(
                                (string)prop.Value,
                                RichTextCap(prop.Name)));
                    else copy[outName] = RedactToken(prop.Value, depth + 1);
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
                return new JValue(CleanTextMarked(
                    (string)token, 8000));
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
                // Two-number version only (Ali rule): v0.4@<UTC ISO>.
                _cachedBuildStamp = "v" + asm.GetName().Version.ToString(2) + "@" + when;
                return _cachedBuildStamp;
            }
            catch
            {
                // Cache the fallback too: uncached, every persist
                // minted a new stamp and one build looked like many.
                if (_cachedBuildStamp == null)
                    _cachedBuildStamp = "v0.4@" + MonotonicUtcNow().ToString(
                        "yyyy-MM-dd'T'HH:mm:ss'Z'",
                        CultureInfo.InvariantCulture);
                return _cachedBuildStamp;
            }
        }

        // Inner exception type+message identity (mon0007):
        // same outer, different inner root cause deduped away.
        private static string InnerFingerprintBasis(JObject ev)
        {
            var inners = ev["innerExceptions"] as JArray;
            if (inners == null || inners.Count == 0) return "";
            var sb = new StringBuilder();
            foreach (JToken token in inners)
            {
                var inner = token as JObject;
                if (inner == null) continue;
                // mon1237: inner message verbatim split dedupe
                // on volatile numbers/case/whitespace that the
                // outer message path normalizes.
                sb.Append(FoldToken(SafeString(inner["errorType"])))
                  .Append(":")
                  .Append(NormalizeFingerprintMessage(
                      Regex.Replace(
                          SafeString(inner["message"]) ?? "",
                          @"\b\d+(\.\d+)?\s*(ms|s|sec|seconds|chars|bytes)\b",
                          "N", RegexOptions.IgnoreCase)))
                  .Append(";");
            }
            return sb.ToString();
        }

        private static string NormalizeFingerprintMessage(
            string message)
        {
            if (string.IsNullOrEmpty(message)) return "";
            // mon1137: whitespace runs and volatile-token
            // case (DurationMs=) split one repeat.
            return CollapseWs(Regex.Replace(message,
                @"\b(durationMs|elapsedMs|chars|waitMs)=\d+",
                delegate(Match m)
                {
                    return m.Groups[1].Value.ToLowerInvariant() +
                        "=N";
                }, RegexOptions.IgnoreCase));
        }

        // mon1237 (backlog): skill is a '+'-joined SET (the
        // summary splits it per skill); beta+alpha vs
        // alpha+beta, and a duplicated member, split one
        // failure's fingerprint and froze repeatCount.
        private static string CanonicalSkillSet(string skill)
        {
            if (string.IsNullOrWhiteSpace(skill)) return "";
            var members = new List<string>();
            foreach (string one in skill.Split('+'))
            {
                string folded = FoldToken(one);
                if (folded.Length > 0 &&
                    !members.Contains(folded))
                    members.Add(folded);
            }
            members.Sort(StringComparer.Ordinal);
            return string.Join("+", members.ToArray());
        }

        private static string Fingerprint(JObject ev, Exception exception)
        {
            // status+outcome, deliberately not detail: detail carries
            // volatile values (chars/elapsed) that would defeat
            // dedupe, while status is what separates distinct
            // failures of one operation.
            // mon1007: token identity folds case like the
            // summary facets; model/sheet/range/expected keep
            // case (display identity).
            string basis = FoldToken(SafeString(ev["category"])) + "|" +
                FoldToken(SafeString(ev["operation"])) + "|" +
                FoldToken(SafeString(ev["status"])) + "|" +
                FoldToken(SafeString(ev["outcome"])) + "|" +
                // Structured identity: distinct tool/provider/model/
                // stage failures of one operation deduped into each
                // other, freezing the first identity in counts and
                // lastFailure and losing the later evidence.
                FoldToken(SafeString(ev["tool"])) + "|" +
                FoldToken(SafeString(ev["capability"])) + "|" +
                CanonicalSkillSet(SafeString(ev["skill"])) + "|" +
                FoldToken(SafeString(ev["mode"])) + "|" +
                FoldToken(SafeString(ev["provider"])) + "|" +
                SafeString(ev["model"]) + "|" +
                FoldToken(SafeString(ev["whyNoValidAnswer"])) + "|" +
                FoldToken(SafeString(ev["stage"])) + "|" +
                SafeString(ev["sheet"]) + "|" +
                SafeString(ev["range"]) + "|" +
                SafeString(ev["target"]) + "|" +
                FoldToken(SafeString(ev["errorCode"])) + "|" +
                SafeString(ev["property"]) + "|" +
                FoldToken(SafeString(ev["checkId"])) + "|" +
                // mon2307: host + wait phase + phase/step/rootCause
                // are identity too: Excel vs Word and
                // waitingFor=provider vs com deduped into each
                // other, freezing byHost/wait counts at the first.
                FoldToken(SafeString(ev["host"])) + "|" +
                FoldToken(SafeString(ev["waitingFor"])) + "|" +
                FoldToken(SafeString(ev["phase"])) + "|" +
                FoldToken(SafeString(ev["step"])) + "|" +
                FoldToken(SafeString(ev["rootCause"])) + "|" +
                // mon0007: Office version + transition identity:
                // Excel 15 vs 16 and a_to_b vs c_to_d deduped
                // into one event, freezing the first.
                SafeString(ev["officeVersion"]) + "|" +
                FoldToken(SafeString(ev["transition"])) + "|" +
                FoldToken(SafeString(ev["fromState"])) + "|" +
                FoldToken(SafeString(ev["toState"])) + "|" +
                FoldToken(SafeString(ev["checkKind"])) + "|" +
                // mon0337: aspect/surface/exception/value identity
                // gaps deduped distinct imperfections and provider
                // failures into the first event.
                FoldToken(SafeString(ev["aspect"])) + "|" +
                FoldToken(SafeString(ev["surface"])) + "|" +
                FoldToken(SafeString(ev["reason"])) + "|" +
                FoldToken(SafeString(ev["kind"])) + "|" +
                FoldToken(SafeString(ev["version"])) + "|" +
                // mon1237: errorType/exceptionType are aliases
                // (exception-object vs detail-token path); as
                // separate components one failure split.
                FoldToken(FirstNonEmpty(
                    SafeString(ev["exceptionType"]),
                    SafeString(ev["errorType"]))) + "|" +
                FoldToken(SafeString(ev["hresultHex"])) + "|" +
                FoldToken(SafeString(ev["valueKind"])) + "|" +
                SafeString(ev["expected"]) + "|" +
                SafeString(ev["observed"]) + "|" +
                SafeString(ev["before"]) + "|" +
                FoldToken(SafeString(ev["previousPhase"])) + "|" +
                FoldToken(SafeString(ev["auditCategory"])) + "|" +
                FoldToken(SafeString(ev["stepId"])) + "|" +
                // verified/explicit/continued are NOT identity:
                // a worse repeat merges and keeps worse evidence.
                InnerFingerprintBasis(ev) + "|" +
                SafeString(ev["chatText"]) + "|" +
                SafeString(ev["userVisibleText"]) + "|" +
                SafeString(ev["promptText"]) + "|" +
                SafeString(ev["responseText"]) + "|" +
                SafeString(ev["formulaText"]) + "|" +
                SafeString(ev["expectedText"]) + "|" +
                SafeString(ev["actualText"]) + "|" +
                // mon0237: volatile durationMs=/chars= in the
                // journal summary split every repeat into a new
                // event; exception branch excluded summary, so
                // distinct summaries merged into the first.
                NormalizeFingerprintMessage(
                    SafeString(ev["message"])) +
                (exception == null ? "" :
                 "|" + exception.GetType().FullName + "|" +
                 exception.HResult.ToString(CultureInfo.InvariantCulture) + "|" +
                 NormalizeFingerprintMessage(Regex.Replace(
                     SafeString(ev["exceptionMessage"]) ?? "",
                     @"\b\d+(\.\d+)?\s*(ms|s|sec|seconds|chars|bytes)\b",
                     "N", RegexOptions.IgnoreCase)));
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
            // Word-boundary Latin names ("password"/"excellent"
            // matched Word/Excel as substrings), Persian host
            // names, earliest mention wins instead of fixed order.
            string text = message ?? "";
            string best = "";
            int bestAt = int.MaxValue;
            foreach (var pair in new[]
            {
                new KeyValuePair<string, string>("Excel", "Excel"),
                new KeyValuePair<string, string>("Word", "Word"),
                new KeyValuePair<string, string>(
                    "PowerPoint", "PowerPoint"),
                new KeyValuePair<string, string>("اکسل", "Excel"),
                new KeyValuePair<string, string>("ورد", "Word"),
                new KeyValuePair<string, string>(
                    "پاورپوینت", "PowerPoint")
            })
            {
                int at = 0;
                while (at < text.Length)
                {
                    int found = text.IndexOf(pair.Key, at,
                        StringComparison.OrdinalIgnoreCase);
                    if (found < 0) break;
                    int end = found + pair.Key.Length;
                    // Boundary for Persian names too: مورد
                    // ("about") contains ورد and attributed any
                    // "about the error" message to Word.
                    bool boundary =
                        (found == 0 ||
                          !char.IsLetterOrDigit(text[found - 1])) &&
                        (end >= text.Length ||
                          !char.IsLetterOrDigit(text[end]));
                    if (boundary)
                    {
                        if (found < bestAt)
                        { bestAt = found; best = pair.Value; }
                        break;
                    }
                    at = found + 1;
                }
            }
            return best;
        }

        internal static string CanonicalHost(string host)
        {
            // mon1907d: process-name hosts (EXCEL.EXE,
            // WINWORD.EXE, POWERPNT.EXE) split the per-host
            // snapshot slot from Excel/Word/PowerPoint.
            if (host != null && host.EndsWith(".exe",
                    StringComparison.OrdinalIgnoreCase))
                host = host.Substring(0, host.Length - 4);
            string hostKey = host == null ? null
                : LogRedactor.RemoveChars(host, '-', '_', ' ');
            if (string.Equals(hostKey, "winword",
                    StringComparison.OrdinalIgnoreCase))
                return "Word";
            if (string.Equals(hostKey, "powerpnt",
                    StringComparison.OrdinalIgnoreCase))
                return "PowerPoint";
            // CleanToken strips spaces, so "Microsoft Excel"
            // arrives as MicrosoftExcel and split byHost.
            if (string.Equals(hostKey, "excel",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(hostKey, "microsoftexcel",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(hostKey, "msexcel",
                    StringComparison.OrdinalIgnoreCase)) return "Excel";
            if (string.Equals(hostKey, "word",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(hostKey, "microsoftword",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(hostKey, "msword",
                    StringComparison.OrdinalIgnoreCase)) return "Word";
            if (string.Equals(hostKey, "powerpoint",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(hostKey, "microsoftpowerpoint",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(hostKey, "mspowerpoint",
                    StringComparison.OrdinalIgnoreCase))
                return "PowerPoint";
            return host;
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

        // True when text ends with word as a whole word (start of
        // text or a non-letter/digit before it).
        private static bool EndsWithWord(string text, string word)
        {
            if (!text.EndsWith(word, StringComparison.Ordinal))
                return false;
            int at = text.Length - word.Length;
            return at == 0 || !char.IsLetterOrDigit(text[at - 1]);
        }

        /// <summary>"fatal" not negated by non-/non /not immediately
        /// before it ("non-fatal error recovered" is not fatal).</summary>
        // mon2307: lifecycle failure wording beyond "fail*":
        // error/crash/timeout/exception/blocked as whole words,
        // with the same negation guard class as ContainsFatal.
        internal static bool ContainsLifecycleFailure(string text)
        {
            string t = " " + (text ?? "").ToLowerInvariant() + " ";
            foreach (string word in new[]
            {
                "error", "crash", "crashed", "timeout", "timed out",
                "exception", "blocked", "denied", "unavailable",
                "did not open", "not responding", "hung"
            })
            {
                int at = 0;
                while (true)
                {
                    at = t.IndexOf(word, at, StringComparison.Ordinal);
                    if (at < 0) break;
                    char before = at > 0 ? t[at - 1] : ' ';
                    int end = at + word.Length;
                    // mon1407: plurals (errors/timeouts/crashes)
                    // defeated the whole-word boundary.
                    if (end < t.Length && t[end] == 's' &&
                        (end + 1 >= t.Length ||
                         !char.IsLetter(t[end + 1])))
                        end++;
                    else if (end + 1 < t.Length &&
                        t[end] == 'e' && t[end + 1] == 's' &&
                        (end + 2 >= t.Length ||
                         !char.IsLetter(t[end + 2])))
                        end += 2;
                    char after = end < t.Length ? t[end] : ' ';
                    if (!char.IsLetter(before) && !char.IsLetter(after))
                    {
                        string prefix = t.Substring(0, at);
                        // mon0707: "error-free" / "no-error" /
                        // "crash-free" reassurance recorded as
                        // a lifecycle failure.
                        string tail = t.Substring(end);
                        bool freeSuffix =
                            (tail.StartsWith("-free",
                                 StringComparison.Ordinal) &&
                             (tail.Length == 5 ||
                              !char.IsLetter(tail[5]))) ||
                            (tail.StartsWith(" free",
                                 StringComparison.Ordinal) &&
                             (tail.Length == 5 ||
                              !char.IsLetter(tail[5])));
                        if (!freeSuffix &&
                            !prefix.EndsWith("no ", StringComparison.Ordinal) &&
                            !prefix.EndsWith("no-", StringComparison.Ordinal) &&
                            !prefix.EndsWith("non-", StringComparison.Ordinal) &&
                            !prefix.EndsWith("not ", StringComparison.Ordinal) &&
                            !prefix.EndsWith("without ", StringComparison.Ordinal) &&
                            !prefix.EndsWith("0 ", StringComparison.Ordinal) &&
                            !prefix.EndsWith("zero ", StringComparison.Ordinal) &&
                            !prefix.EndsWith("zero-", StringComparison.Ordinal))
                            return true;
                    }
                    at = end;
                }
            }
            return false;
        }

        internal static bool ContainsFatal(string text)
        {
            string t = text ?? "";
            int at = 0;
            while (true)
            {
                at = t.IndexOf("fatal", at,
                    StringComparison.OrdinalIgnoreCase);
                if (at < 0) return false;
                // Word-boundary negation only: bare EndsWith made
                // "knot fatal" reassurance and missed "not a
                // fatal" / "no fatal errors"; "fatality" is not
                // the word fatal at all.
                int end = at + 5;
                if (end < t.Length && char.IsLetter(t[end]))
                { at = end; continue; }
                // mon0707: "fatal-free" is reassurance.
                string tail = t.Substring(end);
                if ((tail.StartsWith("-free",
                         StringComparison.OrdinalIgnoreCase) ||
                     tail.StartsWith(" free",
                         StringComparison.OrdinalIgnoreCase)) &&
                    (tail.Length == 5 ||
                     !char.IsLetter(tail[5])))
                { at = end; continue; }
                string before = t.Substring(0, at)
                    .TrimEnd(' ', '-', '_', ':', ';', ',')
                    .ToLowerInvariant();
                bool negated =
                    EndsWithWord(before, "0") ||
                    EndsWithWord(before, "zero") ||
                    EndsWithWord(before, "non") ||
                    EndsWithWord(before, "not") ||
                    EndsWithWord(before, "no") ||
                    EndsWithWord(before, "never") ||
                    EndsWithWord(before, "without") ||
                    EndsWithWord(before, "isn't") ||
                    EndsWithWord(before, "isnt") ||
                    EndsWithWord(before, "wasn't") ||
                    EndsWithWord(before, "weren't") ||
                    EndsWithWord(before, "didn't") ||
                    EndsWithWord(before, "doesn't") ||
                    EndsWithWord(before, "hasn't") ||
                    EndsWithWord(before, "haven't") ||
                    before.EndsWith("not a", StringComparison.Ordinal) ||
                    before.EndsWith("not an", StringComparison.Ordinal) ||
                    before.EndsWith("not the", StringComparison.Ordinal) ||
                    before.EndsWith("not at all", StringComparison.Ordinal) ||
                    before.EndsWith("never was", StringComparison.Ordinal) ||
                    before.EndsWith("no longer", StringComparison.Ordinal);
                if (!negated) return true;
                at = end;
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
                // Idioms that are not failures: failover/fail-safe
                // completing is success; failure-free is reassurance.
                // A later real "failed" in the same text still counts.
                string rest = t.Substring(f);
                if (rest.StartsWith("failover", StringComparison.Ordinal) ||
                    rest.StartsWith("failsafe", StringComparison.Ordinal) ||
                    rest.StartsWith("fail-safe", StringComparison.Ordinal) ||
                    rest.StartsWith("failure-free", StringComparison.Ordinal) ||
                    rest.StartsWith("fail-free", StringComparison.Ordinal))
                { at = f + 4; continue; }
                // Zero-count suffix (integration mon2207):
                // failed=0 / failureCount: 0 is lifecycle
                // evidence, not a failure.
                if (System.Text.RegularExpressions.Regex
                        .IsMatch(rest,
                            @"^fail\w*\s*[:=]\s*0(?!\d)"))
                { at = f + 4; continue; }
                string before = t.Substring(0, f)
                    .TrimEnd(' ', '-', '_', ':', ';', ',');
                // "10 failed"/"20 failures" end in 0 but are real;
                // "piano failed" ends in "no" but is not negation.
                bool negated =
                    EndsWithWord(before, "0") ||
                    EndsWithWord(before, "no") ||
                    EndsWithWord(before, "not") ||
                    EndsWithWord(before, "non") ||
                    EndsWithWord(before, "zero") ||
                    EndsWithWord(before, "without") ||
                    EndsWithWord(before, "never") ||
                    EndsWithWord(before, "isn't") ||
                    EndsWithWord(before, "wasn't") ||
                    EndsWithWord(before, "didn't") ||
                    EndsWithWord(before, "doesn't") ||
                    EndsWithWord(before, "hasn't") ||
                    EndsWithWord(before, "haven't") ||
                    before.EndsWith("not a", StringComparison.Ordinal) ||
                    before.EndsWith("no longer", StringComparison.Ordinal);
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
        // Shared by the journal and this monitor so the stored
        // rich text is byte-identical in both (extra fields reach
        // the mirror raw and are re-redacted here).
        internal static string RedactRichText(string text,
            ref bool truncated, int max = 32000)
        {
            string raw = text ?? "";
            if (max < 1) max = 32000;
            // Over-cap input is truncated even when redaction shrinks
            // it under the cap (a 37k opaque run redacts to a marker):
            // the flag must not claim the full text was recorded.
            if (raw.Length > max) truncated = true;
            if (raw.Length <= max)
            {
                string whole = RedactRichSegment(raw);
                if (whole.Length <= max) return whole;
                // Redaction expanded past the cap: cut the already
                // safe text head+tail, never the raw.
                truncated = true;
                return HeadTailCut(whole, max);
            }
            // Head+tail, not head-only: a prompt is system+history+
            // current turn, so head-only truncation at the cap lost
            // exactly the user's current request; a tool result's
            // final error line sits at its tail. Each segment is
            // redacted with KnownSecretHeadroom of overlap past its
            // cut, so a secret straddling either cut still matches
            // whole before the segment is trimmed to size.
            long headroom = LogRedactor.KnownSecretHeadroom;
            const string marker =
                "\n...[monitor truncated middle]...\n";
            int budget = Math.Max(2, max - marker.Length);
            int headChars = budget * 2 / 5;
            int tailChars = budget - headChars;
            int headWindow = (int)Math.Min(raw.Length,
                (long)headChars + headroom);
            string head = RedactRichSegment(
                raw.Substring(0, headWindow));
            if (head.Length > headChars)
            {
                head = head.Substring(0, headChars);
                if (head.Length > 0 &&
                    char.IsHighSurrogate(head[head.Length - 1]))
                    head = head.Substring(0, head.Length - 1);
            }
            int tailWindow = (int)Math.Min(raw.Length,
                (long)tailChars + headroom);
            string tail = RedactRichSegment(raw.Substring(
                raw.Length - tailWindow));
            if (tail.Length > tailChars)
            {
                tail = tail.Substring(tail.Length - tailChars);
                if (tail.Length > 0 &&
                    char.IsLowSurrogate(tail[0]))
                    tail = tail.Substring(1);
            }
            return head + marker + tail;
        }

        private static string RedactRichSegment(string raw)
        {
            return RemoveUnsafeUnicode(
                LogRedactor.RemoveChars(
                    LogRedactor.RedactForExport(raw), '\0'));
        }

        private static string HeadTailCut(string safe, int max)
        {
            const string marker =
                "\n...[monitor truncated middle]...\n";
            int budget = Math.Max(2, max - marker.Length);
            int headChars = budget * 2 / 5;
            int tailChars = budget - headChars;
            string head = safe.Substring(0, headChars);
            if (head.Length > 0 &&
                char.IsHighSurrogate(head[head.Length - 1]))
                head = head.Substring(0, head.Length - 1);
            string tail = safe.Substring(
                safe.Length - tailChars);
            if (tail.Length > 0 &&
                char.IsLowSurrogate(tail[0]))
                tail = tail.Substring(1);
            return head + marker + tail;
        }

        /// <summary>Clamp a UTC instant to the session's monotonic
        /// event clock: never below any timestamp already issued.
        /// Equal is legal (several events in one millisecond).</summary>
        // Stopwatch-anchored monotonic clock (integration lane):
        // a wall-clock jump must not poison/freeze chronology.
        private static long _anchorWallUtcTicks;
        private static long _anchorStopwatchTicks;
        private static long _futureDivergedSinceStopwatch;
        private const long ClockSlackTicks =
            2L * 60 * TimeSpan.TicksPerSecond;
        private const long ClockReanchorStopwatchSeconds = 900;

        /// <summary>Clamp a UTC instant to the session's monotonic
        /// event clock: never below any timestamp already issued.
        /// Equal is legal (several events in one millisecond).</summary>
        internal static DateTime ClampMonotonicUtc(DateTime utc)
        {
            return ClampMonotonicUtc(utc,
                Stopwatch.GetTimestamp());
        }

        // stopwatchTicks injectable for deterministic tests.
        internal static DateTime ClampMonotonicUtc(DateTime utc,
            long stopwatchTicks)
        {
            long ticks = utc.Ticks;
            lock (TimestampGate)
            {
                if (_anchorWallUtcTicks == 0)
                {
                    _anchorWallUtcTicks = ticks;
                    _anchorStopwatchTicks = stopwatchTicks;
                    if (ticks > _lastTimestampUtcTicks)
                        _lastTimestampUtcTicks = ticks;
                    return new DateTime(_lastTimestampUtcTicks,
                        DateTimeKind.Utc);
                }
                long elapsedTicks = (long)((stopwatchTicks -
                    _anchorStopwatchTicks) *
                    (double)TimeSpan.TicksPerSecond /
                    Stopwatch.Frequency);
                if (elapsedTicks < 0) elapsedTicks = 0;
                long estimate = _anchorWallUtcTicks + elapsedTicks;
                long issued;
                if (ticks > estimate + ClockSlackTicks)
                {
                    // Future jump: do not poison the clock. Issue
                    // the stopwatch estimate; only re-anchor if
                    // wall stays diverged for a long stopwatch
                    // span (e.g. wake from sleep, where the
                    // stopwatch may not have advanced), so a
                    // transient jump never freezes chronology.
                    if (_futureDivergedSinceStopwatch == 0)
                        _futureDivergedSinceStopwatch =
                            stopwatchTicks;
                    long divergedSeconds = (long)((stopwatchTicks -
                        _futureDivergedSinceStopwatch) /
                        (double)Stopwatch.Frequency);
                    if (divergedSeconds >=
                        ClockReanchorStopwatchSeconds)
                    {
                        _anchorWallUtcTicks = ticks;
                        _anchorStopwatchTicks = stopwatchTicks;
                        _futureDivergedSinceStopwatch = 0;
                        issued = ticks;
                    }
                    else issued = estimate;
                }
                else if (ticks < estimate - ClockSlackTicks)
                {
                    // Backwards step: keep issuing the advancing
                    // estimate instead of freezing at the last
                    // stamp; durations/order stay truthful.
                    _futureDivergedSinceStopwatch = 0;
                    issued = estimate;
                }
                else
                {
                    _futureDivergedSinceStopwatch = 0;
                    _anchorWallUtcTicks = ticks;
                    _anchorStopwatchTicks = stopwatchTicks;
                    issued = ticks;
                }
                if (issued < _lastTimestampUtcTicks)
                    issued = _lastTimestampUtcTicks;
                _lastTimestampUtcTicks = issued;
                return new DateTime(issued, DateTimeKind.Utc);
            }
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
        // One severity spelling rule for both monitors
        // (mon0637d26): letters/digits only, lowercased
        // (warn-ing -> warning, severe. -> severe).
        internal static string FoldSeverityToken(
            string severity)
        {
            var sb = new StringBuilder();
            foreach (char ch in NormalizeFormC(
                         severity ?? ""))
                if (char.IsLetterOrDigit(ch))
                    sb.Append(char.ToLowerInvariant(ch));
            return sb.ToString();
        }

        internal static string NormalizeSeverity(string severity)
        {
            string s = FoldSeverityToken(severity);
            if (s == "info" || s == "warning" || s == "error" ||
                s == "fatal") return s;
            if (s == "warn") return "warning";
            if (s == "err" || s == "severe") return "error";
            // Unknown severities (incl. "critical", outside
            // the closed set) become warning, counted in
            // summary unknownSeverityEvents (integration
            // mon2007); debug/trace/information are info.
            if (s == "critical") return "warning";
            if (s == "debug" || s == "trace" ||
                s == "information" || s == "verbose") return "info";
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

        // tsLocal read back from disk is a Date token:
        // SafeString formats it as UTC "Z", erasing the
        // local offset in every recomputed summary
        // (integration mon0337). Local fields keep local form.
        internal static string SafeLocalString(JToken token)
        {
            if (token == null) return null;
            if (token.Type == JTokenType.String)
                return (string)token;
            if (token.Type == JTokenType.Date)
                return FormatLocal(
                    ((DateTime)token).ToUniversalTime());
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
            if (token.Type == JTokenType.String &&
                long.TryParse((string)token, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out parsed))
                return parsed;
            // mon1237: decimal-string ms ("5000.0") rejected
            // while float 5000.0 and string "5000" measured.
            double decimalParsed;
            if (token.Type == JTokenType.String &&
                double.TryParse(((string)token).Trim(),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out decimalParsed) &&
                !double.IsNaN(decimalParsed) &&
                !double.IsInfinity(decimalParsed))
            {
                if (decimalParsed >= long.MaxValue)
                    return long.MaxValue;
                if (decimalParsed <= long.MinValue)
                    return long.MinValue;
                return (long)Math.Round(decimalParsed);
            }
            return fallback;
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
            // mon1237: numeric boolean particles (critical=1
            // in older/hand-edited documents) counted as
            // false while critical="true" was accepted:
            // critical/truncated/snapshot flags vanished.
            if (token.Type == JTokenType.Integer ||
                token.Type == JTokenType.Float)
                return SafeLong(token, 0) != 0;
            bool parsed;
            if (token.Type == JTokenType.String &&
                bool.TryParse(((string)token).Trim(), out parsed))
                return parsed;
            long numeric;
            return token.Type == JTokenType.String &&
                long.TryParse(((string)token).Trim(),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out numeric) &&
                numeric != 0;
        }

        /// <summary>Cap a recorded duration at 30 days: absurd
        /// values (long.MaxValue from a broken caller/clock) poison
        /// slowest/total summaries forever.</summary>
        /// <summary>mon0537d27: usable repeatCount or the
        /// honest single occurrence. Absent/null is legacy
        /// 1 (never invalid); integer/integral-float/
        /// numeric-string &gt;= 1 is usable like every other
        /// legacy numeric particle; zero/negative/garbage/
        /// fractional/bool/object is invalid and reads 1,
        /// never a truncated invention.</summary>
        internal static int ValidRepeatCount(JToken token,
            out bool invalid)
        {
            invalid = false;
            if (token == null ||
                token.Type == JTokenType.Null)
                return 1;
            if (token.Type == JTokenType.Integer ||
                token.Type == JTokenType.Float ||
                token.Type == JTokenType.String)
            {
                double value;
                bool parsed;
                if (token.Type == JTokenType.String)
                    parsed = double.TryParse(
                        ((string)token).Trim(),
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture,
                        out value);
                else
                {
                    try { value = (double)token; parsed = true; }
                    catch { value = 0; parsed = false; }
                }
                if (parsed && !double.IsNaN(value) &&
                    !double.IsInfinity(value) &&
                    value >= 1 && value <= int.MaxValue &&
                    value == Math.Floor(value))
                    return (int)value;
            }
            invalid = true;
            return 1;
        }

        /// <summary>mon0607d27: one integral-particle rule
        /// for seq/durationMs, matching ValidRepeatCount:
        /// integer, integral float and numeric string in
        /// range are the usable legacy forms every reader
        /// (SafeLong) already measures; fractional,
        /// garbage, bool/object and out-of-range are
        /// invalid. The strict Integer-only integrity
        /// check counted measured values invalid and
        /// skipped string/float seq dup/order checks.</summary>
        internal static bool ValidIntegralToken(
            JToken token, long min, long max, out long value)
        {
            value = 0;
            if (token == null ||
                (token.Type != JTokenType.Integer &&
                 token.Type != JTokenType.Float &&
                 token.Type != JTokenType.String))
                return false;
            // mon0807d27: exact integer forms first:
            // the double path rounded a >2^53 count
            // (9007199254740993 read ...992) and the
            // range check then trusted the rounding.
            long exact;
            if (token.Type == JTokenType.Integer &&
                long.TryParse(token.ToString(),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out exact))
            {
                if (exact < min || exact > max)
                    return false;
                value = exact;
                return true;
            }
            if (token.Type == JTokenType.String &&
                long.TryParse(((string)token).Trim(),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out exact))
            {
                if (exact < min || exact > max)
                    return false;
                value = exact;
                return true;
            }
            double parsed;
            if (token.Type == JTokenType.String)
            {
                if (!double.TryParse(
                        ((string)token).Trim(),
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture,
                        out parsed))
                    return false;
            }
            else
            {
                try { parsed = (double)token; }
                catch { return false; }
            }
            // mon0837d27: a float (or float string)
            // past 2^53 cannot name an exact integer;
            // accepting it invented the rounded value.
            // Exact integer/string forms above keep
            // full long range.
            if (double.IsNaN(parsed) ||
                double.IsInfinity(parsed) ||
                parsed != Math.Floor(parsed) ||
                Math.Abs(parsed) > 9007199254740991.0 ||
                parsed < min || parsed > max)
                return false;
            value = (long)parsed;
            return true;
        }

        /// <summary>mon0807d27: one bool-particle rule.
        /// SafeBool truncates a fractional float
        /// (verified=0.5 read false, 1.5 read true) and
        /// rejects the integral string "1.0" every
        /// numeric reader accepts. A bool particle is a
        /// JSON bool, an integral number, or a bool /
        /// integral numeric string; fractional and
        /// garbage forms are not evidence either way.
        /// </summary>
        internal static bool TryBoolParticle(
            JToken token, out bool value)
        {
            value = false;
            if (token == null) return false;
            if (token.Type == JTokenType.Boolean)
            {
                value = (bool)token;
                return true;
            }
            if (token.Type == JTokenType.String &&
                bool.TryParse(((string)token).Trim(),
                    out value))
                return true;
            long numeric;
            if (!ValidIntegralToken(token,
                    -9007199254740991L,
                    9007199254740991L, out numeric))
                return false;
            value = numeric != 0;
            return true;
        }

        /// <summary>mon1007d27: generic typed-particle
        /// family by suffix ("ms" / "count" / "bool"),
        /// or null. Named particles keep their own
        /// rules; callers skip them. The family is
        /// open-ended (latencyMs, omittedFindings,
        /// droppedEvents, payloadBytes, ...), so a
        /// closed field list silently lost every new
        /// producer particle.</summary>
        internal static string GenericParticleKind(
            string field)
        {
            if (string.IsNullOrEmpty(field) ||
                field.Length > 48)
                return null;
            foreach (char c in field)
                if (!char.IsLetter(c))
                    return null;
            if (field.EndsWith("Truncated",
                    StringComparison.Ordinal) ||
                field.EndsWith("Capped",
                    StringComparison.Ordinal) ||
                field.EndsWith("Persisted",
                    StringComparison.Ordinal) ||
                field.EndsWith("Queued",
                    StringComparison.Ordinal) ||
                // mon1037d27: bool suffixes real
                // producers emit (detailsVisible=,
                // headerShown=, writeSucceeded=,
                // providerPending=, tabActivated=).
                field.EndsWith("Visible",
                    StringComparison.Ordinal) ||
                field.EndsWith("Enabled",
                    StringComparison.Ordinal) ||
                field.EndsWith("Succeeded",
                    StringComparison.Ordinal) ||
                field.EndsWith("Attempted",
                    StringComparison.Ordinal) ||
                field.EndsWith("Shown",
                    StringComparison.Ordinal) ||
                field.EndsWith("Pending",
                    StringComparison.Ordinal) ||
                field.EndsWith("Available",
                    StringComparison.Ordinal) ||
                field.EndsWith("Activated",
                    StringComparison.Ordinal) ||
                field.EndsWith("Collapsed",
                    StringComparison.Ordinal) ||
                field.EndsWith("Clicked",
                    StringComparison.Ordinal) ||
                field.EndsWith("Requested",
                    StringComparison.Ordinal) ||
                field.EndsWith("Offered",
                    StringComparison.Ordinal))
                return field.Length > 6 ? "bool" : null;
            if (field.EndsWith("Ms",
                    StringComparison.Ordinal))
                return field.Length > 2 ? "ms" : null;
            if (field.EndsWith("Omitted",
                    StringComparison.Ordinal) ||
                (field.StartsWith("omitted",
                     StringComparison.Ordinal) &&
                 field.Length > 7 &&
                 char.IsUpper(field[7])) ||
                field.EndsWith("Count",
                    StringComparison.Ordinal) ||
                field.EndsWith("Chars",
                    StringComparison.Ordinal) ||
                field.EndsWith("Events",
                    StringComparison.Ordinal) ||
                field.EndsWith("Bytes",
                    StringComparison.Ordinal) ||
                field.EndsWith("Index",
                    StringComparison.Ordinal) ||
                field.EndsWith("Writes",
                    StringComparison.Ordinal) ||
                // mon1037d27: duration units
                // (boundSeconds=, stallSeconds=),
                // plural count nouns
                // (checkFailures=, historyTurns=,
                // toolCalls=) and offset/length
                // (nextOffset=, queryLength=).
                field.EndsWith("Seconds",
                    StringComparison.Ordinal) ||
                field.EndsWith("Minutes",
                    StringComparison.Ordinal) ||
                field.EndsWith("Errors",
                    StringComparison.Ordinal) ||
                field.EndsWith("Warnings",
                    StringComparison.Ordinal) ||
                field.EndsWith("Failures",
                    StringComparison.Ordinal) ||
                field.EndsWith("Rows",
                    StringComparison.Ordinal) ||
                field.EndsWith("Items",
                    StringComparison.Ordinal) ||
                field.EndsWith("Records",
                    StringComparison.Ordinal) ||
                field.EndsWith("Turns",
                    StringComparison.Ordinal) ||
                field.EndsWith("Calls",
                    StringComparison.Ordinal) ||
                field.EndsWith("Attempts",
                    StringComparison.Ordinal) ||
                field.EndsWith("Retries",
                    StringComparison.Ordinal) ||
                field.EndsWith("Requests",
                    StringComparison.Ordinal) ||
                field.EndsWith("Offset",
                    StringComparison.Ordinal) ||
                field.EndsWith("Length",
                    StringComparison.Ordinal))
                return "count";
            return null;
        }

        /// <summary>mon0807d27: usable range for a
        /// typed integral particle copied between
        /// monitor surfaces (dedupe merge, lastFailure).
        /// Identity particles are positive, hresult is
        /// a signed 32-bit code, clock skew is signed,
        /// counts/chars are non-negative. Fractional,
        /// garbage and bool forms are never usable
        /// (ValidIntegralToken).</summary>
        internal static bool TryIntegralField(
            string field, JToken token, out long value)
        {
            long min = 0;
            // mon0837d27: counts keep exact >2^53
            // integer/string forms; the float path
            // in ValidIntegralToken caps itself.
            long max = long.MaxValue;
            if (field == "activityId" ||
                field == "threadId" || field == "thread" ||
                field == "processId" || field == "seq")
                min = 1;
            if (field == "threadId" || field == "thread" ||
                field == "processId")
                max = int.MaxValue;
            if (field == "hresult")
            {
                min = int.MinValue;
                max = int.MaxValue;
            }
            if (field == "clockSkewMs")
                min = long.MinValue;
            // Signed phase evidence: an integral
            // negative phaseElapsedMs stays as
            // recorded (mon2137d26), never dropped
            // by the non-negative count rule.
            if (field == "phaseElapsedMs" ||
                field == "previousElapsedMs")
            {
                min = long.MinValue;
                max = long.MaxValue;
            }
            return ValidIntegralToken(token, min, max,
                out value);
        }

        /// <summary>mon0807d27: integral particle as a
        /// token, or null when unusable (never a
        /// truncated/rounded invention).</summary>
        private static JToken IntegralFieldToken(
            string field, JToken token)
        {
            long value;
            return TryIntegralField(field, token,
                out value) ? (JToken)value : null;
        }

        internal static long CapDurationMs(long durationMs)
        {
            const long max = 30L * 24 * 60 * 60 * 1000;
            return durationMs < 0 ? 0
                : durationMs > max ? max : durationMs;
        }

        internal const long MaxDurationMs =
            30L * 24 * 60 * 60 * 1000;

        // mon2137d26: one sequence/timestamp allocator for
        // journal + mirror. Two counters meant the same
        // particle carried unrelated seq values (and
        // different tsUtc) in the two files, so a journal
        // line could never be joined to its mirror event.
        internal static void AllocateStamp(out long seq,
            out DateTime utc)
        {
            lock (TimestampGate)
            {
                seq = ++_sequence;
                utc = ClampMonotonicUtc(DateTime.UtcNow);
            }
        }

        // mon2137d26: an ms token past long range
        // (phaseElapsedMs=99999999999999999999) failed
        // TryParse on both sides and was stored as a
        // string with no capped stamp and no waitMs:
        // overflow evidence read as unreported.
        internal static bool IsMsOverflowToken(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            string t = value.Trim();
            int i = (t.StartsWith("+") ||
                     t.StartsWith("-")) ? 1 : 0;
            if (i >= t.Length) return false;
            for (; i < t.Length; i++)
                if (!char.IsDigit(t[i])) return false;
            long parsed;
            return !long.TryParse(t,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture, out parsed);
        }

        private static long AddSaturating(long a, long b)
        {
            if (b > 0 && a > long.MaxValue - b) return long.MaxValue;
            if (b < 0 && a < long.MinValue - b) return long.MinValue;
            return a + b;
        }

        /// <summary>Drop lone surrogates (invalid JSON escapes in
        /// the sendable file) and bidi override/isolate controls
        /// (display spoofing in support tooling). ZWNJ/ZWJ stay:
        /// Persian text needs them.</summary>
        // mon2207d26: one unsafe-unicode rule for journal
        // rich text/detail and the mirror (bidi/lone
        // surrogates stored only on the journal side).
        internal static string RemoveUnsafeUnicode(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            StringBuilder sb = null;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                bool lone = char.IsHighSurrogate(ch) &&
                        (i + 1 >= text.Length ||
                         !char.IsLowSurrogate(text[i + 1])) ||
                    char.IsLowSurrogate(ch) &&
                        (i == 0 || !char.IsHighSurrogate(text[i - 1]));
                bool bidi = (ch >= '\u202A' && ch <= '\u202E') ||
                    (ch >= '\u2066' && ch <= '\u2069') ||
                    ch == '\uFEFF';
                if (lone || bidi)
                {
                    if (sb == null)
                    {
                        sb = new StringBuilder(text.Length);
                        sb.Append(text, 0, i);
                    }
                    continue;
                }
                if (sb != null) sb.Append(ch);
            }
            return sb == null ? text : sb.ToString();
        }

        private static string CleanText(string value, int max)
        {
            bool ignoredCut;
            int ignoredChars;
            return CleanText(value, max, out ignoredCut,
                out ignoredChars);
        }

        // mon1707d26: truncation truth is the ACTUAL cut,
        // not raw length vs cap. Redaction can lengthen
        // (password=1 -> password=<redacted>) past the cap
        // with raw under it (cut, previously unstamped) or
        // shrink a long secret under the cap (stored
        // complete, previously stamped truncated). A raw
        // text past the pre-redaction bound also loses its
        // tail even when the redacted window shrinks under
        // the cap. chars = larger of raw/redacted basis.
        private static string CleanText(string value, int max,
            out bool cut, out int chars)
        {
            // Bound BEFORE the regex redaction passes: redacting a
            // multi-megabyte provider body/stack only to keep the first
            // `max` chars could hang the Office UI thread. The headroom
            // keeps a secret straddling the kept region matchable.
            string raw = (value ?? "").Trim();
            int rawChars = raw.Length;
            // mon1407: scale with the longest registered secret,
            // not a fixed 16384 (see RedactRichText).
            long bound = (long)max + LogRedactor.KnownSecretHeadroom;
            if (raw.Length > bound) raw = raw.Substring(0, (int)bound);
            string text = RemoveUnsafeUnicode(
                LogRedactor.RemoveChars(
                    LogRedactor.RedactForExport(raw), '\0'));
            // Stamp when the stored text cannot hold the
            // full original: actual cut, or original past
            // the cap shrunk under it by redaction (old
            // raw-only basis missed the lengthened cut).
            cut = text.Length > max || rawChars > max;
            chars = Math.Max(rawChars, text.Length);
            // mon2137d26: the ellipsis counts inside the
            // cap; max+1 stored lengths disagreed with
            // the journal's exact-max SafeDetail.
            if (text.Length <= max && rawChars <= bound)
                return text;
            if (max <= 0) return "";
            string cutText = text.Substring(0,
                Math.Min(text.Length, max - 1));
            // Never leave a lone surrogate at the cut: it serializes
            // as an invalid unicode escape in the sendable JSON.
            if (cutText.Length > 0 && char.IsHighSurrogate(cutText[cutText.Length - 1]))
                cutText = cutText.Substring(0, cutText.Length - 1);
            return cutText + "…";
        }

        // mon0637d26 (dual-monitor): composed vs
        // decomposed Unicode spelling of one token
        // (café vs cafe+combining acute) split a
        // finding into appeared+disappeared and split
        // evidence identity, fabricating a dual-monitor
        // disagreement. One normalization for every
        // identity-forming string.
        // mon0707d26 (dual-monitor): fullwidth spelling
        // (ｗａｒｎｉｎｇ, a CJK-IME paste) and zero-width
        // joiner/non-joiner inside a token split the
        // same finding the same way, and a fullwidth
        // severity became info/other in the bug doc
        // while the dual monitor read warning.
        // Compatibility normalization folds fullwidth
        // (and ligature/presentation forms) to the
        // plain spelling; zero-width format characters
        // carry no identity and are dropped. Display
        // text never passes through here.
        internal static string NormalizeFormC(string value)
        {
            if (string.IsNullOrEmpty(value)) return value ?? "";
            for (int i = 0; i < value.Length; i++)
            {
                if (char.IsHighSurrogate(value[i]) &&
                    (i + 1 >= value.Length ||
                     !char.IsLowSurrogate(value[i + 1])))
                    return value;
                if (char.IsLowSurrogate(value[i]) &&
                    (i == 0 ||
                     !char.IsHighSurrogate(value[i - 1])))
                    return value;
            }
            // mon0737d26 (backlog): blanket FormKC merged
            // distinct identity -- circled 1 = 1,
            // superscript 2 = 2, roman IV = IV, fraction
            // 1/2, parenthesized (s) -- so the dual
            // monitor read two different findings as one
            // and dedupe merged them. Compatibility
            // folding is only for width/presentation
            // spellings of the same letters/digits:
            // fullwidth, halfwidth katakana, ligatures,
            // math alphanumeric, letterlike variants.
            // Symbol/number compatibility forms (No/Nl/So
            // categories) keep their identity. Canonical
            // composition (FormC) still applies.
            var foldedSb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                if (ch >= '\uFF01' && ch <= '\uFF5E')
                {
                    foldedSb.Append((char)(ch - 0xFEE0));
                    continue;
                }
                if (ch == '\u3000')
                {
                    foldedSb.Append(' ');
                    continue;
                }
                if (ch == '\u00B5') { foldedSb.Append('\u03BC'); continue; }
                if (ch == '\u2126') { foldedSb.Append('\u03A9'); continue; }
                if (ch == '\u212B') { foldedSb.Append('\u00C5'); continue; }
                int unitLength =
                    char.IsHighSurrogate(ch) ? 2 : 1;
                string unit = value.Substring(i, unitLength);
                System.Globalization.UnicodeCategory cat =
                    char.GetUnicodeCategory(value, i);
                // mon1407d26 (fresh): modifier letters
                // (superscript h/x) and ordinal indicators
                // are distinct symbols, same class as
                // superscript digits: folding them merged
                // different findings into one identity.
                bool letterOrDigit =
                    ch != '\u00AA' && ch != '\u00BA' &&
                    (cat == System.Globalization
                        .UnicodeCategory.UppercaseLetter ||
                    cat == System.Globalization
                        .UnicodeCategory.LowercaseLetter ||
                    cat == System.Globalization
                        .UnicodeCategory.TitlecaseLetter ||
                    cat == System.Globalization
                        .UnicodeCategory.OtherLetter ||
                    cat == System.Globalization
                        .UnicodeCategory.DecimalDigitNumber);
                bool halfwidthKatakana =
                    ch >= '\uFF61' && ch <= '\uFF9F';
                if (letterOrDigit || halfwidthKatakana)
                {
                    string foldedUnit;
                    try
                    {
                        foldedUnit = unit.Normalize(
                            NormalizationForm.FormKC);
                    }
                    catch { foldedUnit = unit; }
                    bool asciiLettersOrDigits =
                        foldedUnit.Length > 0;
                    foreach (char fc in foldedUnit)
                        if (!((fc >= 'A' && fc <= 'Z') ||
                              (fc >= 'a' && fc <= 'z') ||
                              (fc >= '0' && fc <= '9')))
                            asciiLettersOrDigits = false;
                    foldedSb.Append(
                        asciiLettersOrDigits ||
                        halfwidthKatakana
                            ? foldedUnit : unit);
                }
                else foldedSb.Append(unit);
                i += unitLength - 1;
            }
            string folded;
            try
            {
                folded = foldedSb.ToString().Normalize(
                    NormalizationForm.FormC);
            }
            catch { folded = foldedSb.ToString(); }
            StringBuilder sb = null;
            for (int i = 0; i < folded.Length; i++)
            {
                char ch = folded[i];
                if (ch == '\u200b' || ch == '\u200c' ||
                    ch == '\u200d' || ch == '\ufeff')
                {
                    if (sb == null)
                    {
                        sb = new StringBuilder(
                            folded.Length);
                        sb.Append(folded, 0, i);
                    }
                    continue;
                }
                if (sb != null) sb.Append(ch);
            }
            return sb == null ? folded : sb.ToString();
        }

        // mon1737d26: token core before the hash-suffix
        // bound, so stamped callers can record the
        // original length the bound cut away.
        private static string CleanTokenCore(string value)
        {
            int ignoredChars;
            return CleanTokenCore(value, 32, out ignoredChars);
        }

        // mon0837 huge token: NormalizeFormC +
        // RedactForExport ran over a 2M-char tool name
        // before the 100-char cap (44 s locally). Bound
        // BEFORE normalize/redact like CleanText
        // (max + known-secret headroom, so a secret
        // straddling the kept region stays matchable);
        // chars keeps the larger raw/core basis and a
        // full-input hash rides in the core so tokens
        // differing only past the bound keep distinct
        // TruncateToken identities. The journal's
        // SafeTokenMeasured shares this core so both
        // monitors measure/store identically.
        internal static string CleanTokenCore(string value,
            int max, out int chars)
        {
            // mon0537: token fields (operation/category/traceId/
            // provider/tool/status...) only stripped punctuation,
            // so a credential passed as a token (sk-...) was
            // stored and exported verbatim. Redact first, then
            // tokenize; ordinary diagnostic tokens pass unchanged.
            string trimmed = (value ?? "").Trim();
            long bound = (long)Math.Max(0, max) +
                LogRedactor.KnownSecretHeadroom;
            bool bounded = trimmed.Length > bound;
            string window = trimmed;
            if (bounded)
            {
                window = trimmed.Substring(0, (int)bound);
                if (window.Length > 0 &&
                    char.IsHighSurrogate(
                        window[window.Length - 1]))
                    window = window.Substring(
                        0, window.Length - 1);
            }
            string raw = NormalizeFormC(window);
            if (raw.Length > 0)
                raw = LogRedactor.RedactForExport(raw);
            var sb = new StringBuilder();
            foreach (char ch in raw)
            {
                // mon1337: '@' kept (@cf/ models; emails already
                // redacted) and overlong tokens hash-suffix
                // instead of truncating into a merged identity.
                if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '-' || ch == '.' || ch == ':' || ch == '+' || ch == '/' || ch == '@')
                    sb.Append(ch);
            }
            string core = sb.ToString();
            chars = bounded
                ? Math.Max(trimmed.Length, core.Length)
                : core.Length;
            if (bounded && core.Length > 0)
                core = core + "\u0001" + Sha256Hex(trimmed);
            return core;
        }

        internal static string CleanToken(string value, int max)
        {
            int ignoredChars;
            string core = CleanTokenCore(value, max,
                out ignoredChars);
            if (core.Length == 0) return "unknown";
            return TruncateToken(core, max);
        }

        // mon1737d26: CleanToken bound was silent (hash
        // suffix only, original length lost). Stamp
        // chars+truncated whenever the core exceeds the
        // bound, mirroring CleanTextStamped.
        private static string CleanTokenStamped(JObject ev,
            string field, string raw, int max)
        {
            int coreChars;
            string core = CleanTokenCore(raw, max,
                out coreChars);
            string stored = core.Length == 0 ? "unknown"
                : TruncateToken(core, max);
            ev[field] = stored;
            // mon2107d26: re-capping an already-stamped
            // token overwrote the producer's original
            // length (waitingForChars 500 -> 70) or
            // removed the stamp; larger original wins,
            // truncated is sticky (mon1807d26 rule).
            long existingChars = SafeLong(
                ev[field + "Chars"], 0);
            bool existingTruncated = SafeBool(
                ev[field + "Truncated"]);
            if (coreChars > max ||
                existingChars > coreChars)
            {
                ev[field + "Chars"] = Math.Max(
                    coreChars, existingChars);
                ev[field + "Truncated"] = true;
            }
            else if (existingTruncated)
                ev[field + "Truncated"] = true;
            else
            {
                ev.Remove(field + "Chars");
                ev.Remove(field + "Truncated");
            }
            return stored;
        }

        // mon1737d26: export string caps were silent
        // (ellipsis only). Carry the original length in
        // a tail marker sized inside the cap, so the
        // whole-report re-redaction cannot cut it off.
        private static string CleanTextMarked(string value,
            int max)
        {
            bool cut;
            int chars;
            string stored = CleanText(value, max, out cut,
                out chars);
            if (!cut) return stored;
            string marker = " <truncated from " + chars +
                " chars>";
            if (marker.Length >= max) return stored;
            // -1: CleanText appends its own ellipsis.
            return CleanText(value,
                max - marker.Length - 1) + marker;
        }

        /// <summary>Bound a token keeping identity (hash) AND its
        /// classification tail: prefix+hash alone cut the failure
        /// word off long statuses/operations, so every later
        /// re-derivation (summary, export, trim) read them as
        /// non-failures. The last two underscore segments ride
        /// after the hash (error_free stays reassuring,
        /// x_failed stays a failure).</summary>
        internal static string TruncateToken(string token, int max)
        {
            if (token == null || token.Length <= max) return token;
            string hash = "-h" + Sha256Hex(token).Substring(0, 8);
            int lastUnderscore = token.LastIndexOf('_');
            int prevUnderscore = lastUnderscore > 0
                ? token.LastIndexOf('_', lastUnderscore - 1) : -1;
            string tail = prevUnderscore >= 0
                ? token.Substring(prevUnderscore + 1)
                : lastUnderscore > 0
                    ? token.Substring(lastUnderscore + 1) : null;
            if (tail == null || tail.Length == 0 || tail.Length > 24 ||
                max - hash.Length - 1 - tail.Length < 4)
                return token.Substring(0, max - hash.Length) + hash;
            int prefix = max - hash.Length - 1 - tail.Length;
            return token.Substring(0, prefix) + hash + "_" + tail;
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

        /// <summary>Parse a stored timestamp as UTC: a zone-less
        /// value is UTC (all internal writers), never local —
        /// DateTime.ToUniversalTime on an Unspecified value shifts
        /// it by the local offset (Kabul +04:30) and falsifies
        /// chronology, dedupe age and first/last summary times.</summary>
        internal static bool TryParseUtc(string text, out DateTime utc)
        {
            DateTime parsed;
            // Fast path for the exact FormatUtc stamp every
            // internal writer emits; Summary parses several
            // stamps per event on every persist and the general
            // TryParse is an order of magnitude slower. Anything
            // else falls through to the general parse unchanged.
            if (text != null && text.Length == 24 &&
                DateTime.TryParseExact(text,
                    "yyyy-MM-dd'T'HH:mm:ss.fff'Z'",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out parsed))
            {
                utc = DateTime.SpecifyKind(parsed,
                    DateTimeKind.Utc);
                return true;
            }
            if (!DateTime.TryParse(text, CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out parsed))
            { utc = DateTime.MinValue; return false; }
            utc = parsed.Kind == DateTimeKind.Local
                ? parsed.ToUniversalTime()
                : DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
            return true;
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

        // "no fatal errors" / "fatal: 0" / "isn't fatal" are
        // reassurance, not a fatal: the lookbehind-only check
        // recorded them at fatal severity, poisoning lastFailure.
        internal static bool HasFatalWord(string message)
        {
            string msg = Regex.Replace(message ?? "",
                @"(?i)\b(no|not|never|without|isn't|aren't|wasn't|weren't|non[- ]?)\s*fatal\b",
                "");
            msg = Regex.Replace(msg,
                @"(?i)\bfatal(\s+errors?)?\s*[:=]\s*(0|none|no|zero)\b", "");
            msg = Regex.Replace(msg, @"(?i)\b0\s+fatal\b", "");
            msg = Regex.Replace(msg,
                @"(?i)\bfatal[-_ ]free\b", "");
            return Regex.IsMatch(msg, @"\bfatal\b",
                RegexOptions.IgnoreCase);
        }

        /// <summary>Identity-specific in-flight proof for the
        /// dual comparator: this exact event is queued/deferred
        /// in this process, not merely some unrelated batch.</summary>
        // Events inside an in-flight PersistBatch (dual
        // comparator identity proof, mon1107).
        private static readonly Dictionary<string, int>
            InFlightIds = new Dictionary<string, int>(
                StringComparer.Ordinal);

        internal static bool IsPendingEventId(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            lock (Gate)
            {
                if (InFlightIds.ContainsKey(id)) return true;
                foreach (PendingBatch batch in Pending)
                    if (batch.Events != null)
                        foreach (JObject ev in batch.Events)
                            if (SafeString(ev["id"]) == id)
                                return true;
                foreach (JObject ev in DeferredInfo)
                    if (SafeString(ev["id"]) == id)
                        return true;
                return false;
            }
        }
        /// <summary>Primary document for dual-monitor
        /// reconciliation (fresh read, corrupt recovery on).</summary>
        internal static JObject ReadPrimaryDocument()
        {
            return ReadDocument(true);
        }
        /// <summary>Restore the primary store from shadow events
        /// after primary loss/corruption. Events keep their
        /// identity/fingerprints; a restore marker event is added
        /// by the caller-visible summary accounting.</summary>
        internal static bool RestorePrimaryFromShadow(JArray events)
        {
            lock (Gate)
            {
                try
                {
                    Directory.CreateDirectory(LogsDir);
                    JObject doc = NewDocument();
                    doc["events"] = events ?? new JArray();
                    doc["restoredFromShadowUtc"] =
                        FormatUtc(MonotonicUtcNow());
                    doc["summary"] = Summary(
                        (JArray)doc["events"], doc);
                    bool ok = WriteDocumentLocked(
                        doc.ToString(Formatting.Indented));
                    if (ok) CacheDocLocked(doc,
                        doc.ToString(Formatting.Indented));
                    return ok;
                }
                catch { return false; }
            }
        }

        private static long SaturatingAdd(long a, long b)
        {
            long r = a + b;
            return r < 0 ? long.MaxValue : r;
        }

        // Session pending-drop ledger by severity (dual-monitor
        // allowance): pending-cap drops are excused per severity
        // with a last-drop timestamp, never unbounded.
        private static readonly Dictionary<string, long>
            PendingDroppedBySeverity =
            new Dictionary<string, long>(StringComparer.Ordinal);
        private static readonly Dictionary<string, long>
            MergedPendingDroppedBySeverity =
            new Dictionary<string, long>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string>
            PendingDroppedLastTs =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private static string _lastDroppedDeferredInfoTs;

        internal static void NotePendingDroppedLocked(
            string severity, string tsUtc)
        {
            string key = severity == "fatal" ? "error"
                : severity == "warning" || severity == "info" ||
                  severity == "error" ? severity : "info";
            long n;
            PendingDroppedBySeverity.TryGetValue(key, out n);
            PendingDroppedBySeverity[key] = n + 1;
            if (tsUtc != null) PendingDroppedLastTs[key] = tsUtc;
        }

        /// legacy trim pool (event_cap+byte_cap minus ledger
        /// total -- old documents returned allowance zero and
        /// false-disagreed every legitimately evicted warning
        /// forever), and deferred-info cap drops (doc + this
        /// session's unmerged delta).</summary>
        internal static DualMonitor.EvictionAllowance
            BuildEvictionAllowance(JObject doc)
        {
            var allowance = new DualMonitor.EvictionAllowance();
            if (doc == null) return allowance;
            var ledger = doc["trimEvictedBySeverity"] as JObject;
            long ledgerTotal = 0;
            if (ledger != null)
                foreach (JProperty prop in ledger.Properties())
                {
                    var slot = prop.Value as JObject;
                    if (slot == null) continue;
                    long count = Math.Max(0,
                        SafeLong(slot["count"], 0));
                    long events = slot["events"] == null
                        ? count
                        : Math.Max(0, SafeLong(slot["events"], 0));
                    ledgerTotal = SaturatingAdd(ledgerTotal,
                        events);
                    if (prop.Name == "warning")
                    {
                        allowance.Warning = count;
                        allowance.WarningLastTs =
                            SafeString(slot["lastTsUtc"]);
                    }
                    else if (prop.Name == "info")
                    {
                        allowance.Info = count;
                        allowance.InfoLastTs =
                            SafeString(slot["lastTsUtc"]);
                    }
                    else if (prop.Name == "error" ||
                        prop.Name == "fatal")
                    {
                        allowance.TrimError = SaturatingAdd(
                            allowance.TrimError, count);
                        string trimTs =
                            SafeString(slot["lastTsUtc"]);
                        if (trimTs != null &&
                            (allowance.TrimErrorLastTs == null ||
                             string.CompareOrdinal(trimTs,
                                 allowance.TrimErrorLastTs) > 0))
                            allowance.TrimErrorLastTs = trimTs;
                    }
                }
            var byReason = doc["droppedByReason"] as JObject;
            if (byReason != null)
            {
                long trimDropped = SaturatingAdd(Math.Max(0,
                        SafeLong(byReason["event_cap"], 0)),
                    Math.Max(0, SafeLong(byReason["byte_cap"], 0)));
                allowance.Legacy = Math.Max(0,
                    trimDropped - ledgerTotal);
                allowance.DeferredInfo = Math.Max(0,
                    SafeLong(byReason["deferred_info_cap"], 0));
            }
            var pendingLedger =
                doc["pendingDroppedBySeverity"] as JObject;
            long pendingLedgerTotal = 0;
            if (pendingLedger != null)
                foreach (JProperty prop in
                    pendingLedger.Properties())
                {
                    var slot = prop.Value as JObject;
                    if (slot == null) continue;
                    long count = Math.Max(0,
                        SafeLong(slot["count"], 0));
                    pendingLedgerTotal = SaturatingAdd(
                        pendingLedgerTotal,
                        slot["events"] == null ? count
                            : Math.Max(0, SafeLong(
                                slot["events"], 0)));
                    string lastTs = SafeString(
                        slot["lastTsUtc"]);
                    if (prop.Name == "error" ||
                        prop.Name == "fatal")
                    {
                        allowance.PendingError = SaturatingAdd(
                            allowance.PendingError, count);
                        allowance.PendingErrorLastTs = lastTs;
                    }
                    else if (prop.Name == "warning")
                    {
                        allowance.PendingWarning = count;
                        allowance.PendingWarningLastTs = lastTs;
                    }
                    else if (prop.Name == "info")
                    {
                        allowance.PendingInfo = count;
                        allowance.PendingInfoLastTs = lastTs;
                    }
                }
            if (byReason != null)
            {
                // Pre-ledger pending drops: any-severity pool
                // bounded by the document's newest event.
                long pendingTotal = Math.Max(0, SafeLong(
                    byReason["pending_batch_cap"], 0));
                allowance.PendingAny = Math.Max(0,
                    pendingTotal - pendingLedgerTotal);
            }
            allowance.DeferredInfoLastTs = SafeString(
                doc["droppedDeferredInfoLastTsUtc"]);
            lock (Gate)
            {
                allowance.DeferredInfo = SaturatingAdd(
                    allowance.DeferredInfo, Math.Max(0,
                    _droppedDeferredInfo -
                    _mergedDroppedDeferredInfo));
                if (_lastDroppedDeferredInfoTs != null &&
                    (allowance.DeferredInfoLastTs == null ||
                     string.CompareOrdinal(
                         _lastDroppedDeferredInfoTs,
                         allowance.DeferredInfoLastTs) > 0))
                    allowance.DeferredInfoLastTs =
                        _lastDroppedDeferredInfoTs;
                foreach (KeyValuePair<string, long> pair in
                    PendingDroppedBySeverity)
                {
                    long merged;
                    MergedPendingDroppedBySeverity.TryGetValue(
                        pair.Key, out merged);
                    long delta = Math.Max(0, pair.Value - merged);
                    if (delta == 0) continue;
                    string lastTs;
                    PendingDroppedLastTs.TryGetValue(
                        pair.Key, out lastTs);
                    if (pair.Key == "error")
                    {
                        allowance.PendingError = SaturatingAdd(
                            allowance.PendingError, delta);
                        if (lastTs != null &&
                            (allowance.PendingErrorLastTs == null ||
                             string.CompareOrdinal(lastTs,
                                 allowance.PendingErrorLastTs) > 0))
                            allowance.PendingErrorLastTs = lastTs;
                    }
                    else if (pair.Key == "warning")
                    {
                        allowance.PendingWarning =
                            SaturatingAdd(
                                allowance.PendingWarning, delta);
                        if (lastTs != null &&
                            (allowance.PendingWarningLastTs ==
                                 null ||
                             string.CompareOrdinal(lastTs,
                                 allowance
                                     .PendingWarningLastTs) > 0))
                            allowance.PendingWarningLastTs =
                                lastTs;
                    }
                    else if (pair.Key == "info")
                    {
                        allowance.PendingInfo = SaturatingAdd(
                            allowance.PendingInfo, delta);
                        if (lastTs != null &&
                            (allowance.PendingInfoLastTs == null ||
                             string.CompareOrdinal(lastTs,
                                 allowance.PendingInfoLastTs) > 0))
                            allowance.PendingInfoLastTs = lastTs;
                    }
                }
            }
            if (allowance.PendingAny > 0 &&
                allowance.PendingAnyLastTs == null &&
                doc["events"] is JArray)
                foreach (JToken token in (JArray)doc["events"])
                {
                    var ev = token as JObject;
                    string ts = ev == null ? null
                        : SafeString(ev["tsUtc"]);
                    if (ts != null &&
                        (allowance.PendingAnyLastTs == null ||
                         string.CompareOrdinal(ts,
                             allowance.PendingAnyLastTs) > 0))
                        allowance.PendingAnyLastTs = ts;
                }
            if (allowance.DeferredInfo > 0 &&
                allowance.DeferredInfoLastTs == null &&
                doc["events"] is JArray)
            {
                // Pre-ts-bound document: bound the excuse by
                // the document's newest event instead of
                // excusing future losses forever.
                foreach (JToken token in (JArray)doc["events"])
                {
                    var ev = token as JObject;
                    string ts = ev == null ? null
                        : SafeString(ev["tsUtc"]);
                    if (ts != null &&
                        (allowance.DeferredInfoLastTs == null ||
                         string.CompareOrdinal(ts,
                             allowance.DeferredInfoLastTs) > 0))
                        allowance.DeferredInfoLastTs = ts;
                }
            }
            return allowance;
        }

        /// <summary>Integration-lane form: dropped = findings
        /// that never became events (null/unbuildable), so an
        /// all-dropped audit returns false counted, never a
        /// silent success.</summary>
        internal static bool RecordAuditFindings(
            IList<JObject> findings, string host,
            string officeVersion, out int dropped)
        {
            dropped = 0;
            if (findings == null || findings.Count == 0)
                return true;
            int buildable = 0;
            foreach (JObject finding in findings)
                if (finding != null) buildable++;
            dropped = findings.Count - buildable;
            bool queued;
            bool ok = RecordAuditFindings(findings, host,
                officeVersion, out queued);
            return ok && dropped == 0;
        }

        private static void NoteDualIncomplete(
            JArray exportIncomplete, JObject dual, JObject doc)
        {
            if (dual == null) return;
            if (!SafeBool(dual["present"]) &&
                !SafeBool(dual["disabledByFeatureFlag"]) &&
                doc != null && doc["events"] is JArray &&
                ((JArray)doc["events"]).Count > 0)
                exportIncomplete.Add(new JObject
                {
                    ["section"] = "dualMonitor",
                    ["reason"] = "second_stream_missing"
                });
            if (SafeLong(dual["secondEventsTailOmitted"], 0) > 0)
                exportIncomplete.Add(new JObject
                {
                    ["section"] = "dualMonitor",
                    ["reason"] = "second_stream_tail_omitted",
                    ["omitted"] =
                        SafeLong(dual["secondEventsTailOmitted"], 0),
                    ["exported"] = 500
                });
        }

        internal static long EvictedWarningAllowance(JObject doc,
            out string lastTsUtc)
        {
            var allowance = BuildEvictionAllowance(doc);
            lastTsUtc = allowance.WarningLastTs;
            return allowance.Warning;
        }

    }
}
