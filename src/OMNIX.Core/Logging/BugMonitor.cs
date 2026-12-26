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
    /// API keys, document content, tool arguments, provider bodies,
    /// custom endpoints and user-profile paths are never intentionally
    /// stored. ONE disclosed exception (temporary debugging, Settings
    /// opt-out, default on): full chat user+model texts and exact
    /// user-visible error/refusal texts ARE recorded, secret-redacted.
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
        // Stopwatch anchor for the monotonic clock: wall time is
        // only trusted within a slack of anchor+elapsed. A future
        // wall jump (NTP/manual/VM) used to poison _lastTimestamp
        // and freeze every later timestamp at that future instant
        // until real time caught up (potentially years).
        private static long _anchorWallUtcTicks;
        private static long _anchorStopwatchTicks;
        private static long _futureDivergedSinceStopwatch;
        internal const long ClockSlackTicks =
            2L * 60 * TimeSpan.TicksPerSecond;
        internal const long ClockReanchorStopwatchSeconds = 900;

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
        // Event cap too: 1000 batches x unbounded batch size was an
        // unbounded memory queue under sustained contention.
        private const int MaxPendingEvents = 5000;
        private static int _pendingEventCount;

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
        private static long _cachedDocCreationTicks;
        private static string _cachedDocHash;
        private static string _lastWrittenDocPath;
        private static string _lastWrittenDocHash;
        private static readonly Queue<PendingBatch> Pending = new Queue<PendingBatch>();
        private static int _droppedPendingBatches;
        private static int _droppedPendingEvents;
        private static int _mergedDroppedLogLines;
        private static int _mergedDedupedDelta;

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
        internal const int DeferredInfoFlushDelayMs = 30000;
        private const int MaxDeferredInfoEvents = 1024;
        private static readonly List<JObject> DeferredInfo = new List<JObject>();
        private static JObject _deferredEnvironment;
        private static Timer _deferredTimer;
        // Stopwatch ticks, not wall/monotonic-clamped time: after a
        // wall-clock step back the clamped clock freezes, quiet/age
        // never grew, and the deferred flush re-armed forever.
        private static long _lastDeferredTicks;
        private static long _firstDeferredTicks;
        // Serializes FlushPending: a concurrent flush used to see
        // empty queues (first flush had taken them) and report
        // success while evidence was still unwritten/requeued.
        private static readonly object FlushGate = new object();
        private static int _droppedDeferredInfo;
        // Ids dual-recorded but not yet primary-persisted
        // (synchronous persist or dequeued flush batch):
        // IsPendingEventId missed them, so an in-flight
        // only-in-second event read as permanent loss.
        private static readonly Dictionary<string, int>
            InFlightIds = new Dictionary<string, int>(
                StringComparer.Ordinal);
        private static string _lastDroppedDeferredInfoTs;
        // Per-severity pending-batch cap drops (count+lastTs),
        // merged into the document ledger for the dual
        // comparator allowance.
        private static readonly Dictionary<string, long>
            PendingDroppedBySeverity =
                new Dictionary<string, long>(
                    StringComparer.Ordinal);
        private static readonly Dictionary<string, long>
            MergedPendingDroppedBySeverity =
                new Dictionary<string, long>(
                    StringComparer.Ordinal);
        private static readonly Dictionary<string, long>
            PendingDroppedEventsBySeverity =
                new Dictionary<string, long>(
                    StringComparer.Ordinal);
        private static readonly Dictionary<string, long>
            MergedPendingDroppedEventsBySeverity =
                new Dictionary<string, long>(
                    StringComparer.Ordinal);
        private static readonly Dictionary<string, string>
            PendingDroppedLastTs =
                new Dictionary<string, string>(
                    StringComparer.Ordinal);
        private static int _droppedBreadcrumbs;
        private static int _dedupedEventsSession;
        // Corrupt bug files moved aside, not yet stamped into a
        // persisted document (export must not silently start fresh).
        private static int _pendingCorruptRecoveries;
        private static int _pendingFutureSchema;
        private static int _pendingFutureSchemaEvents;
        private static int _pendingOrphanTmp;
        private static int _pendingOversizedTrimmedEvents;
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

        /// <summary>Identity-specific in-flight proof for the
        /// dual comparator: this exact event is queued/deferred
        /// in this process, not merely some unrelated batch.</summary>
        internal static bool IsPendingEventId(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            lock (Gate)
            {
                foreach (PendingBatch batch in Pending)
                    if (batch.Events != null)
                        foreach (JObject ev in batch.Events)
                            if (SafeString(ev["id"]) == id)
                                return true;
                foreach (JObject ev in DeferredInfo)
                    if (SafeString(ev["id"]) == id)
                        return true;
                return InFlightIds.ContainsKey(id);
            }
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
        private static int _mergedDroppedPendingEvents;
        private static int _mergedSuppressedUiRepeats;
        private static int _mergedOrphanTerminals;
        // Pending-cap loss counted in EVENTS too: one dropped batch
        // can hold hundreds of audit events, so batches alone
        // understated the loss. Mutex-unavailable persists (named
        // mutex creation failed, write proceeded unlocked across
        // processes) and Logger sink failures were session-only:
        // both now merge by delta into the persisted document, so
        // the file Ali sends after a restart still shows them.
        private static long _mutexUnavailablePersists;
        private static long _knownSecretSinkRedactions;
        private static long _mergedMutexUnavailablePersists;
        private static long _mergedSinkFailures;
        private static readonly Dictionary<string, long>
            _mergedSinkByStream = new Dictionary<string, long>();
        // LogFileWriter counters (append failures / secret-blocked
        // lines / rotation truncations) were still session-only:
        // after a restart the sendable file showed zero even though
        // lines had been lost. Same delta-merge as sink failures.
        private static long _mergedLogWriterAppendFailures;
        private static long _mergedLogWriterSecretBlocked;
        private static long _mergedLogWriterRotationTruncations;
        private static long _mergedLogWriterRotationFailures;
        // Corrupt/future backups pruned by retention: deleting the
        // oldest backup silently erased the only copy of that
        // history with no count anywhere.
        private static int _pendingCorruptBackupsPruned;
        private static int _pendingFutureBackupsPruned;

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
            // Saturating: a crafted/legacy doc near int.MaxValue
            // wrapped negative and read as "nothing dropped".
            byReason[reason] = (int)Math.Min(int.MaxValue,
                (long)SafeInt(byReason[reason], 0) + count);
        }

        /// <summary>Saturating int add for persisted counters.</summary>
        private static int SaturatingAddInt(int a, int b)
        {
            long sum = (long)a + b;
            if (sum > int.MaxValue) return int.MaxValue;
            if (sum < int.MinValue) return int.MinValue;
            return (int)sum;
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
            if (_lastDroppedDeferredInfoTs != null)
            {
                string existing = SafeString(
                    doc["droppedDeferredInfoLastTsUtc"]);
                if (existing == null || string.CompareOrdinal(
                        _lastDroppedDeferredInfoTs, existing) > 0)
                    doc["droppedDeferredInfoLastTsUtc"] =
                        _lastDroppedDeferredInfoTs;
            }
            BumpDropped(doc, "pending_batch_cap",
                _droppedPendingEvents - _mergedDroppedPendingEvents);
            _mergedDroppedPendingEvents = _droppedPendingEvents;
            foreach (KeyValuePair<string, long> pair in
                PendingDroppedBySeverity)
            {
                long merged;
                MergedPendingDroppedBySeverity.TryGetValue(
                    pair.Key, out merged);
                long delta = pair.Value - merged;
                MergedPendingDroppedBySeverity[pair.Key] =
                    pair.Value;
                if (delta <= 0) continue;
                var ledger = doc["pendingDroppedBySeverity"]
                    as JObject;
                if (ledger == null)
                {
                    ledger = new JObject();
                    doc["pendingDroppedBySeverity"] = ledger;
                }
                var slot = ledger[pair.Key] as JObject;
                if (slot == null)
                {
                    slot = new JObject { ["count"] = 0 };
                    ledger[pair.Key] = slot;
                }
                long total = Math.Max(0,
                    SafeLong(slot["count"], 0)) + delta;
                slot["count"] = total > int.MaxValue
                    ? int.MaxValue : (int)total;
                long evTotalSession, evMerged;
                PendingDroppedEventsBySeverity.TryGetValue(
                    pair.Key, out evTotalSession);
                MergedPendingDroppedEventsBySeverity
                    .TryGetValue(pair.Key, out evMerged);
                MergedPendingDroppedEventsBySeverity[pair.Key] =
                    evTotalSession;
                long evSlotTotal = Math.Max(0,
                    SafeLong(slot["events"], 0)) +
                    Math.Max(0, evTotalSession - evMerged);
                slot["events"] = evSlotTotal > int.MaxValue
                    ? int.MaxValue : (int)evSlotTotal;
                string lastTs;
                if (PendingDroppedLastTs.TryGetValue(
                        pair.Key, out lastTs) && lastTs != null)
                {
                    string existing = SafeString(
                        slot["lastTsUtc"]);
                    if (existing == null ||
                        string.CompareOrdinal(lastTs,
                            existing) > 0)
                        slot["lastTsUtc"] = lastTs;
                }
            }
            _mergedDroppedPendingBatches = _droppedPendingBatches;
            int suppressed =
                RuntimeDiagnosticJournal.SuppressedUiRepeatsTotal;
            BumpDropped(doc, "suppressed_ui_repeats",
                suppressed - _mergedSuppressedUiRepeats);
            _mergedSuppressedUiRepeats = suppressed;
            BumpDropped(doc, "pending_events_cap",
                _droppedPendingEvents - _mergedDroppedPendingEvents);
            _mergedDroppedPendingEvents = _droppedPendingEvents;
            BumpDropped(doc, "log_line_dropped",
                (int)Math.Max(0, LogFileWriter.DroppedLineCount -
                    _mergedDroppedLogLines));
            _mergedDroppedLogLines = LogFileWriter.DroppedLineCount;
            // Orphan/duplicate terminals were counted in the
            // journal but surfaced nowhere: a dropped terminal
            // left no trace in the bug file at all.
            int orphans =
                RuntimeDiagnosticJournal.OrphanTerminalCount;
            BumpDropped(doc, "orphan_terminal",
                orphans - _mergedOrphanTerminals);
            _mergedOrphanTerminals = orphans;
            if (doc["droppedByReason"] == null)
                doc["droppedByReason"] = new JObject();
            MergeSinkFailuresLocked(doc);
            MergeLogWriterCountersLocked(doc);
            if (_pendingCorruptBackupsPruned > 0)
            {
                doc["corruptBackupsPruned"] = SaturatingAddInt(
                    SafeInt(doc["corruptBackupsPruned"], 0),
                    _pendingCorruptBackupsPruned);
                BumpDropped(doc, "corrupt_backup_pruned",
                    _pendingCorruptBackupsPruned);
                // Not cleared here: PersistBatch clears on write
                // success, watermark rollback covers merge deltas;
                // a failed write must re-merge the same count.
            }
            if (_pendingFutureBackupsPruned > 0)
            {
                doc["futureSchemaBackupsPruned"] = SaturatingAddInt(
                    SafeInt(doc["futureSchemaBackupsPruned"], 0),
                    _pendingFutureBackupsPruned);
                BumpDropped(doc, "future_backup_pruned",
                    _pendingFutureBackupsPruned);
            }
            long mutexDelta = _mutexUnavailablePersists -
                _mergedMutexUnavailablePersists;
            if (mutexDelta > 0)
                doc["mutexUnavailablePersists"] =
                    SafeLong(doc["mutexUnavailablePersists"], 0) +
                    mutexDelta;
            _mergedMutexUnavailablePersists =
                _mutexUnavailablePersists;
        }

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

        internal static long DroppedPendingEventCount
        {
            get { lock (Gate) return _droppedPendingEvents; }
        }

        internal static long MutexUnavailablePersistCount
        {
            get { lock (Gate) return _mutexUnavailablePersists; }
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
                    ["pending_events_cap"] = _droppedPendingEvents,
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
            // Per-severity eviction ledger (outside droppedByReason
            // so droppedTotal never double-counts): primary trim is
            // severity-ranked, not FIFO, so the dual comparator
            // needs to know warnings were legitimately evicted --
            // and until when -- instead of calling them lost.
            string evictedSeverity = NormalizeSeverity(
                SafeString(ev == null ? null : ev["severity"]));
            var ledger = doc["trimEvictedBySeverity"] as JObject;
            if (ledger == null)
            {
                ledger = new JObject();
                doc["trimEvictedBySeverity"] = ledger;
            }
            var slot = ledger[evictedSeverity] as JObject;
            if (slot == null)
            {
                slot = new JObject { ["count"] = 0 };
                ledger[evictedSeverity] = slot;
            }
            // Dual stream holds one record per repeat: counting
            // the evicted event once under-excused its repeats
            // and false-disagreed the comparator.
            long evictedRepeats = Math.Max(1L, Math.Min(
                1000000L, SafeLong(ev == null ? null
                    : ev["repeatCount"], 1)));
            long slotTotal = (long)Math.Max(0,
                SafeInt(slot["count"], 0)) + evictedRepeats;
            slot["count"] = slotTotal > int.MaxValue
                ? int.MaxValue : (int)slotTotal;
            // Event-unit count beside the repeat-unit count:
            // droppedByReason trim totals are per-event, and
            // subtracting repeat-units from them (legacy pool)
            // mixed units and under-excused pre-ledger trims.
            long slotEvents = (long)Math.Max(0,
                SafeInt(slot["events"], 0)) + 1;
            slot["events"] = slotEvents > int.MaxValue
                ? int.MaxValue : (int)slotEvents;
            string evictedTs = SafeString(ev == null ? null
                : ev["lastSeenUtc"]) ??
                SafeString(ev == null ? null : ev["tsUtc"]);
            if (evictedTs != null && (SafeString(slot["lastTsUtc"]) == null ||
                    string.CompareOrdinal(evictedTs,
                        SafeString(slot["lastTsUtc"])) > 0))
                slot["lastTsUtc"] = evictedTs;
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
            public int PendingEvents;
            public long MutexUnavailable, SinkFailures;
            public long LogWriterAppend, LogWriterSecret;
            public long LogWriterRotation;
            public long LogWriterRotationFailures;
            public Dictionary<string, long> SinkByStream;
            public int DroppedLogLines, DedupedDelta;
            public Dictionary<string, long> PendingSeverity;
            public Dictionary<string, long> PendingEventsSeverity;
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
                PendingEvents = _mergedDroppedPendingEvents,
                MutexUnavailable = _mergedMutexUnavailablePersists,
                SinkFailures = _mergedSinkFailures,
                LogWriterAppend = _mergedLogWriterAppendFailures,
                LogWriterSecret = _mergedLogWriterSecretBlocked,
                LogWriterRotation =
                    _mergedLogWriterRotationTruncations,
                LogWriterRotationFailures =
                    _mergedLogWriterRotationFailures,
                SinkByStream = new Dictionary<string, long>(
                    _mergedSinkByStream),
                DroppedLogLines = _mergedDroppedLogLines,
                DedupedDelta = _mergedDedupedDelta,
                PendingSeverity = new Dictionary<string, long>(
                    MergedPendingDroppedBySeverity),
                PendingEventsSeverity =
                    new Dictionary<string, long>(
                        MergedPendingDroppedEventsBySeverity)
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
            _mergedDroppedPendingEvents = marks.PendingEvents;
            _mergedMutexUnavailablePersists = marks.MutexUnavailable;
            _mergedSinkFailures = marks.SinkFailures;
            _mergedLogWriterAppendFailures = marks.LogWriterAppend;
            _mergedLogWriterSecretBlocked = marks.LogWriterSecret;
            _mergedLogWriterRotationTruncations =
                marks.LogWriterRotation;
            _mergedLogWriterRotationFailures =
                marks.LogWriterRotationFailures;
            _mergedSinkByStream.Clear();
            if (marks.SinkByStream != null)
                foreach (KeyValuePair<string, long> pair in
                    marks.SinkByStream)
                    _mergedSinkByStream[pair.Key] = pair.Value;
            _mergedDroppedLogLines = marks.DroppedLogLines;
            _mergedDedupedDelta = marks.DedupedDelta;
            MergedPendingDroppedBySeverity.Clear();
            if (marks.PendingSeverity != null)
                foreach (KeyValuePair<string, long> pair in
                    marks.PendingSeverity)
                    MergedPendingDroppedBySeverity[pair.Key] =
                        pair.Value;
            MergedPendingDroppedEventsBySeverity.Clear();
            if (marks.PendingEventsSeverity != null)
                foreach (KeyValuePair<string, long> pair in
                    marks.PendingEventsSeverity)
                    MergedPendingDroppedEventsBySeverity[pair.Key] =
                        pair.Value;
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
            // Stacks duplicated into every later warning's trail blew
            // the byte cap; the owning event keeps its stack, the
            // breadcrumb keeps identity (errorType/hresult) only.
            copy.Remove("stack");
            copy.Remove("innerExceptions");
            copy.Remove("evidence");
            Breadcrumbs.Enqueue(copy);
            while (Breadcrumbs.Count > MaxBreadcrumbs)
            {
                // Info flood must not evict error breadcrumbs:
                // drop oldest info first.
                var list = Breadcrumbs.ToList();
                int victim = list.FindIndex(b =>
                    SafeString(b["severity"]) == "info");
                if (victim < 0) victim = 0;
                list.RemoveAt(victim);
                Breadcrumbs.Clear();
                foreach (var b in list) Breadcrumbs.Enqueue(b);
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
                    _droppedPendingEvents = 0;
                    _pendingEventCount = 0;
                    _documentWrites = 0;
                    _trimSerializations = 0;
                    _droppedDeferredInfo = 0;
                    _droppedBreadcrumbs = 0;
                    _dedupedEventsSession = 0;
                    _mergedDedupedDelta = 0;
                    _mergedDroppedBreadcrumbs = 0;
                    _mergedDroppedDeferredInfo = 0;
                    _mergedDroppedPendingBatches = 0;
                    _mergedDroppedPendingEvents = 0;
                    _mergedSuppressedUiRepeats = 0;
                    _mergedOrphanTerminals = 0;
                    _pendingCorruptRecoveries = 0;
                    _pendingFutureSchema = 0;
                    _pendingFutureSchemaEvents = 0;
                    _pendingOrphanTmp = 0;
                    _pendingOversizedTrimmedEvents = 0;
                    _mergedDroppedLogLines = 0;
                    _firstDeferredTicks = 0;
                    _lastDeferredTicks = 0;
                    InFlightIds.Clear();
                    _lastDroppedDeferredInfoTs = null;
                    PendingDroppedBySeverity.Clear();
                    MergedPendingDroppedBySeverity.Clear();
                    PendingDroppedLastTs.Clear();
                    PendingDroppedEventsBySeverity.Clear();
                    MergedPendingDroppedEventsBySeverity.Clear();
                    _sequence = 0;
                }
                lock (TimestampGate)
                {
                    _anchorWallUtcTicks = 0;
                    _anchorStopwatchTicks = 0;
                    _futureDivergedSinceStopwatch = 0;
                    _lastTimestampUtcTicks = 0;
                }
                try { DualMonitor.Reset(); } catch { }
                try { ShadowMonitor.ResetForTests(); } catch { }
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
                    HasFatalWord(message) ? "fatal" : "error";
                return RecordEvent(severity, category, CleanToken(source, 80), message,
                    exception, host, officeVersion, CurrentTraceId, true);
            }
            catch { return false; }
        }


        public static bool FlushPending()
        {
            lock (FlushGate) return FlushPendingDrain();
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
            // "fatal-free"/"fatal_free" reassurance matched
            // \bfatal\b and recorded fatal severity.
            msg = Regex.Replace(msg,
                @"(?i)\bfatal[-_ ]free\b", "");
            return Regex.IsMatch(msg, @"\bfatal\b",
                RegexOptions.IgnoreCase);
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
            int dropped;
            return RecordAuditFindings(findings, host,
                officeVersion, out dropped);
        }

        /// <summary>As above, with the count of findings dropped
        /// before persist (null/unbuildable): all-dropped used to
        /// return true, so the audit claimed findings recorded
        /// that never existed in the document.</summary>
        internal static bool RecordAuditFindings(
            IList<JObject> findings, string host,
            string officeVersion, out int dropped)
        {
            dropped = 0;
            try
            {
                if (findings == null || findings.Count == 0)
                    return true;
                var events = new List<JObject>();
                foreach (JObject finding in findings)
                {
                    JObject ev = BuildAuditEvent(finding, host, officeVersion);
                    if (ev != null) events.Add(ev);
                    else dropped++;
                }
                if (events.Count == 0) return false;
                return PersistBatch(events, null, true);
            }
            catch { return false; }
        }

        private static JObject BuildAuditEvent(JObject finding, string host, string officeVersion)
        {
            try
            {
                if (finding == null) return null;
                string checkId = CleanToken(SafeString(finding["checkId"]), 80);
                // Closed severity set, same rule as BuildEvent:
                // explicit info stays info, but unknown/missing/
                // case-variant ("Error", "critical", garbage) used
                // to fall through to info and silently hide a
                // failure finding. Unknown becomes warning.
                string rawSeverity =
                    (SafeString(finding["severity"]) ?? "")
                    .Trim().ToLowerInvariant();
                string severity = rawSeverity == "info"
                    ? "info" : NormalizeSeverity(rawSeverity);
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
                if (auditElapsed > 0) ev["durationMs"] = CapDurationMs(auditElapsed);
                // Volatile measurements (elapsed/free/size/count)
                // in the hash meant the same slow/disk finding
                // never deduped and flooded the cap every audit.
                // Host+severity in the fingerprint: a Word error
                // with the same checkId+evidence as an Excel
                // warning deduped INTO the warning and vanished.
                ev["fingerprint"] = FingerprintText(checkId + "|" +
                    SafeString(ev["host"]) + "|" +
                    SafeString(ev["severity"]) + "|" +
                    (finding["evidence"] == null ? ""
                        : StableEvidence(finding["evidence"]).ToString(
                            Newtonsoft.Json.Formatting.None)));
                lock (Gate) EnqueueBreadcrumbLocked(ev);
                return ev;
            }
            catch { return null; }
        }

        /// <summary>Evidence copy with volatile measurement keys
        /// removed (recursively, bounded depth) for fingerprinting.</summary>
        private static JToken StableEvidence(JToken token)
        {
            return StableEvidence(token, 0);
        }

        private static JToken StableEvidence(JToken token, int depth)
        {
            if (token == null || depth > 16)
                return token == null ? null : token.DeepClone();
            var obj = token as JObject;
            if (obj != null)
            {
                var copy = new JObject();
                foreach (JProperty prop in obj.Properties())
                {
                    string name = prop.Name.ToLowerInvariant();
                    if (name == "elapsedms" || name == "durationms" ||
                        name == "freemb" || name == "sizekb" ||
                        name == "sizebytes" || name == "count" ||
                        name == "agehours" || name == "daysold" ||
                        name == "percent" || name == "usedmb" ||
                        name == "totalmb" || name == "ms")
                        continue;
                    copy[prop.Name] =
                        StableEvidence(prop.Value, depth + 1);
                }
                return copy;
            }
            var arr = token as JArray;
            if (arr != null)
            {
                var copy = new JArray();
                foreach (JToken item in arr)
                    copy.Add(StableEvidence(item, depth + 1));
                return copy;
            }
            return token.DeepClone();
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
                {
                    ev["detail"] = CleanText(detail, 900);
                    if (detail.Length > 900)
                    {
                        ev["detailTruncated"] = true;
                        ev["detailOriginalChars"] = detail.Length;
                    }
                }
                ev["durationMs"] = CapDurationMs(durationMs);
                AddStructuredFields(ev, detail);
                severity = (string)ev["severity"];
                // outcome=failure at info severity was invisible
                // to failureCount/lastFailure/rootCauses.
                if (((string)ev["outcome"] == "ambiguous" ||
                     (string)ev["outcome"] == "failure") &&
                    severity == "info")
                { severity = "warning"; ev["severity"] = "warning"; }
                // Fingerprint AFTER status/outcome exist: BuildEvent
                // ran while status was still "recorded" and detail
                // unset, so distinct statuses of one operation
                // deduped into each other as repeats.
                ev["fingerprint"] = Fingerprint(ev, exception);
                // Trail BEFORE enqueue, in the SAME lock as the
                // total + enqueue: separate acquisitions let the
                // trail include later-seq events and the omitted
                // count include arrivals after the trail.
                JArray trail;
                int breadcrumbTotal;
                lock (Gate)
                {
                    trail = severity == "error" ||
                        severity == "fatal" || severity == "warning"
                        ? BreadcrumbSnapshot(20, SafeString(ev["traceId"])) : null;
                    breadcrumbTotal = BreadcrumbEligibleCount(SafeString(ev["traceId"]));
                    EnqueueBreadcrumbLocked(ev);
                }
                if (!persist) return true;
                if (trail != null)
                {
                    ev["breadcrumbs"] = trail;
                    if (breadcrumbTotal > trail.Count)
                        ev["breadcrumbsOmitted"] =
                            breadcrumbTotal - trail.Count;
                }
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
                    ? CapDurationMs(richDuration) : 0;
                // Caller counts are not trusted blindly: original
                // can never be smaller than the text handed over.
                ev["originalChars"] = Math.Max(
                    Math.Max(0, originalChars),
                    text != null ? text.Length : 0);
                string storedText = RedactRichText(text, ref truncated);
                ev["recordedChars"] = (textField == "chatText" ||
                    textField == "userVisibleText")
                    ? storedText.Length : 0;
                // Unknown-field text dropped whole is truncation,
                // even when caller said truncated=false.
                if (textField != "chatText" &&
                    textField != "userVisibleText" &&
                    !string.IsNullOrEmpty(text))
                    truncated = true;
                ev["truncated"] = truncated;
                if (textField == "chatText" ||
                    textField == "userVisibleText")
                    ev[textField] = storedText;
                else
                    // Unknown field: text was dropped while
                    // recordedChars claimed it was stored.
                    ev["textFieldDropped"] = CleanToken(textField, 40);
                if (!string.IsNullOrEmpty(provider))
                    ev["provider"] = CleanToken(provider, 80);
                if (!string.IsNullOrEmpty(model))
                    // CleanText alone kept a bare opaque key pasted
                    // as the model id (under the 40-char free-text
                    // floor); token-shape check first, text clean
                    // after (model ids keep '/'/'@' structure).
                    ev["model"] = LogRedactor.ContainsSecretShape(model)
                        ? "redacted" : CleanText(model, 160);
                if (!string.IsNullOrEmpty(why))
                    ev["whyNoValidAnswer"] = CleanToken(why, 80);
                if (!string.IsNullOrEmpty(evidence))
                    ev["evidence"] = CleanText(evidence, 900);
                AddStructuredFields(ev, detail);
                severity = (string)ev["severity"];
                // outcome=failure at info severity was invisible
                // to failureCount/lastFailure/rootCauses.
                if (((string)ev["outcome"] == "ambiguous" ||
                     (string)ev["outcome"] == "failure") &&
                    severity == "info")
                { severity = "warning"; ev["severity"] = "warning"; }
                ev["fingerprint"] = Fingerprint(ev, null);
                JArray trail;
                int breadcrumbTotal;
                lock (Gate)
                {
                    trail = severity == "error" ||
                        severity == "warning" || severity == "fatal"
                        ? BreadcrumbSnapshot(20, SafeString(ev["traceId"])) : null;
                    breadcrumbTotal = BreadcrumbEligibleCount(SafeString(ev["traceId"]));
                    EnqueueBreadcrumbLocked(ev);
                }
                if (trail != null)
                {
                    ev["breadcrumbs"] = trail;
                    if (breadcrumbTotal > trail.Count)
                        ev["breadcrumbsOmitted"] =
                            breadcrumbTotal - trail.Count;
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
            // errorCode/http/waitingFor lived only in detail text;
            // summary/lastFailure could not see them.
            foreach (string extra in new[]
                { "errorCode", "http", "waitingFor" })
            {
                string extraValue;
                if (tokens.TryGetValue(extra, out extraValue) &&
                    !string.IsNullOrEmpty(extraValue) &&
                    ev[extra] == null)
                {
                    long extraLong;
                    if (extra == "http" &&
                        long.TryParse(extraValue, out extraLong))
                        ev[extra] = extraLong;
                    else
                        ev[extra] = CleanToken(extraValue, 64);
                }
            }
            string operation = (SafeString(ev["operation"]) ?? "").ToLowerInvariant();
            string status = (SafeString(ev["status"]) ?? "").ToLowerInvariant();
            string severity0 = SafeString(ev["severity"]) ?? "";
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
                bool installImported = ImportInstallEvents();
                bool preManagedImported = ImportPreManagedEvidence();
                // Import failure = source present but not folded in;
                // absent source is not a failure.
                bool importOk =
                    (installImported || !File.Exists(InstallEventsPath)) &&
                    (preManagedImported ||
                     ReadPreManagedEvidence() == null);
                JObject checks = SelfCheck(env);
                bool auditOk = BugMonitorAudit.RunProactiveAudit(env);
                if (checks != null)
                {
                    checks["importOk"] = importOk;
                    checks["auditOk"] = auditOk;
                }
                // Dual-monitor reconciliation/repair: neither store
                // silently loses history the other still holds.
                bool shadowOk = ShadowMonitor.ReconcileAndRepair();
                if (checks != null) checks["shadowOk"] = shadowOk;
                return checks != null && (bool)checks["ok"] &&
                    importOk && auditOk && shadowOk;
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
            JObject selfDoc = ReadDocument(false);
            checks["bugFileValidJson"] = selfDoc != null;
            // Sink loss + floor semantics visible in self-check,
            // not only buried in the exported document.
            checks["loggerSinkFailures"] = Logger.SinkFailureCount;
            checks["loggerSinkFailuresPersisted"] = selfDoc == null
                ? 0 : SafeLong(
                    (selfDoc["loggerSinkFailures"] as JObject) == null
                        ? null
                        : selfDoc["loggerSinkFailures"]["total"], 0);
            checks["mutexUnavailablePersists"] =
                MutexUnavailablePersistCount;
            checks["logWriterAppendFailures"] =
                LogFileWriter.AppendFailureCount;
            checks["logWriterAppendFailuresPersisted"] =
                selfDoc == null ? 0 : SafeLong(
                    (selfDoc["logWriterCounters"] as JObject) == null
                        ? null
                        : selfDoc["logWriterCounters"]
                            ["appendFailures"], 0);
            checks["logWriterSecretBlockedLines"] =
                LogFileWriter.SecretBlockedLineCount;
            checks["logRotationTruncations"] =
                LogFileWriter.RotationTruncationCount;
            checks["logWriterSecretBlockedLinesPersisted"] =
                selfDoc == null ? 0 : SafeLong(
                    (selfDoc["logWriterCounters"] as JObject) == null
                        ? null
                        : selfDoc["logWriterCounters"]
                            ["secretBlockedLines"], 0);
            checks["logRotationTruncationsPersisted"] =
                selfDoc == null ? 0 : SafeLong(
                    (selfDoc["logWriterCounters"] as JObject) == null
                        ? null
                        : selfDoc["logWriterCounters"]
                            ["rotationTruncations"], 0);
            checks["droppedEventsIsFloor"] = selfDoc != null &&
                (SafeBool(selfDoc["droppedEventsIsFloor"]) ||
                 SafeInt(selfDoc["corruptRecoveries"], 0) > 0);
            // Dual-monitor comparison at self-check too (mon0107):
            // disagreement between the independent second recorder
            // and the primary is recorded as a bug, not only found
            // when Ali exports. Reconciled with fix6 ShadowMonitor:
            // both second recorders run; DualMonitor adds the
            // append-only hash-chained stream + comparison.
            try
            {
                JArray usedPrimary;
                JObject freshSelfDoc = null;
                JObject dual = DualMonitor.CompareDualStable(
                    selfDoc == null ? null
                        : selfDoc["events"] as JArray,
                    delegate
                    {
                        freshSelfDoc = ReadDocument(false);
                        return freshSelfDoc == null ? null
                            : freshSelfDoc["events"] as JArray;
                    }, out usedPrimary,
                    BuildEvictionAllowance(selfDoc),
                    delegate
                    {
                        return BuildEvictionAllowance(
                            freshSelfDoc);
                    });
                var comparison = dual["comparison"] as JObject;
                bool disagreement = comparison != null &&
                    SafeBool(comparison["disagreement"]) &&
                    SafeLong(comparison[
                        "transientOnlySecondCount"], 0) == 0 &&
                    SafeLong(comparison[
                        "transientSnapshotCount"], 0) == 0;
                checks["dualMonitorDisagreement"] = disagreement;
                checks["dualMonitor"] = comparison;
                if (disagreement)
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
                        env == null ? Logger.HostName : env.CurrentHost,
                        env == null ? Logger.OfficeVersion
                            : env.OfficeVersionRaw, null, true);
            }
            catch { checks["dualMonitorDisagreement"] = true; }
            // ok must honor the environment: a disabled add-in or missing
            // runtime is NOT a passing self-check.
            // ok must also honor dual-monitor disagreement: it
            // reported ok=true while recording a disagreement bug.
            bool dualOk = checks["dualMonitorDisagreement"] == null ||
                !(bool)checks["dualMonitorDisagreement"];
            checks["ok"] = redactionOk && recorded && flushed && (bool)checks["bugFileValidJson"]
                && dualOk
                && (env == null || env.IsReady);
            if (env != null) checks["environment"] = EnvironmentSnapshot(env);
            return checks;
        }

        internal static long EvictedWarningAllowance(JObject doc,
            out string lastTsUtc)
        {
            var allowance = BuildEvictionAllowance(doc);
            lastTsUtc = allowance.WarningLastTs;
            return allowance.Warning;
        }

        /// <summary>Bounded only-in-second excuses from the
        /// document: per-severity trim ledger, the pre-ledger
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
            if (SafeBool(dual["windowTruncated"]))
                exportIncomplete.Add(new JObject
                {
                    ["section"] = "dualMonitor",
                    ["reason"] = "second_stream_window_truncated"
                });
            if (SafeBool(dual["snapshotTransient"]))
                exportIncomplete.Add(new JObject
                {
                    ["section"] = "dualMonitor",
                    ["reason"] = "dual_snapshot_transient"
                });
            var comparison = dual["comparison"] as JObject;
            if (comparison != null)
            {
                long capped =
                    SafeLong(comparison["onlyInPrimaryIdsOmitted"], 0) +
                    SafeLong(comparison["onlyInSecondOmitted"], 0) +
                    SafeLong(comparison["mismatchesOmitted"], 0);
                if (capped > 0)
                    exportIncomplete.Add(new JObject
                    {
                        ["section"] = "dualMonitor",
                        ["reason"] = "comparison_detail_capped",
                        ["omitted"] = capped
                    });
            }
        }

        /// <summary>Complete sendable JSON report: bug document + installer
        /// events + structured errors + bounded redacted log tails.</summary>
        internal static JObject BuildSendableReport()
        {
            bool flushOk = FlushPending();
            JObject readDoc = ReadDocument(true);
            // ReadDocument(true) may have just recovered a
            // corrupt/future file: that accounting was memory-only
            // until the next persist, so export+close lost it.
            // Stamp it now and re-read the persisted document.
            if (PendingAccountingCount > 0)
            {
                flushOk = FlushPending() && flushOk;
                JObject reread = ReadDocument(false);
                if (reread != null) readDoc = reread;
            }
            // Never present an unreadable existing file as an empty
            // complete monitor: say so, and embed the pending
            // (not-yet-persisted) events themselves, redacted.
            // ReadDocument(true) may have just MOVED a corrupt/
            // future file aside: status computed from existence
            // after the move read "missing" over a full history
            // sitting in a backup outside the export.
            int pendingCorrupt = PendingCorruptRecoveries;
            int pendingFuture = PendingFutureSchema;
            int pendingFutureEvents = PendingFutureSchemaEvents;
            string monitorReadStatus = readDoc != null ? "ok"
                : File.Exists(BugFilePath) ||
                  Directory.Exists(BugFilePath)
                    ? "unreadable_or_future_schema"
                : pendingCorrupt > 0 || pendingFuture > 0
                    ? "recovered_backup_not_included" : "missing";
            JObject doc = readDoc ?? NewDocument();
            if (doc["events"] is JArray)
                doc["summary"] = Summary((JArray)doc["events"], doc);
            // Dual monitor: compare the independent second recorder
            // against the primary document BEFORE building the
            // report. Disagreement is itself recorded as a bug
            // event, then the document is re-read so the export
            // contains that record too, and the dual section is
            // re-compared against the final document.
            var exportIncomplete = new JArray();
            JObject dual;
            // Feature-flag kill switch (default ON): when off, the
            // dual section is omitted and honestly marked, and the
            // primary report still exports complete.
            bool dualExportEnabled = Settings.FeatureFlagGate
                .IsEnabled(Settings.FeatureFlag.DualMonitorExport);
            if (!dualExportEnabled)
            {
                dual = new JObject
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
                dual = DualMonitor.CompareDualStable(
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
                if (doc["events"] is JArray)
                    doc["summary"] = Summary(
                        (JArray)doc["events"], doc);
            }
            catch
            {
                // One dual failure must not kill the whole report.
                dual = new JObject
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
            var dualComparison = dual["comparison"] as JObject;
            if (dualComparison != null &&
                SafeBool(dualComparison["disagreement"]) &&
                SafeLong(dualComparison[
                    "transientOnlySecondCount"], 0) == 0 &&
                SafeLong(dualComparison[
                    "transientSnapshotCount"], 0) == 0)
            {
                RecordStructured("warning", "self_check",
                    DualMonitor.DisagreementOperation, "disagreement",
                    "Dual monitor disagreement: primary and second " +
                    "recorder differ",
                    "onlyInPrimary=" +
                        SafeLong(dualComparison["onlyInPrimaryCount"], 0) +
                    ";onlyInSecond=" +
                        SafeLong(dualComparison["onlyInSecondCount"], 0) +
                    ";mismatches=" +
                        SafeLong(dualComparison["mismatchCount"], 0) +
                    ";chainBreaks=" +
                        SafeLong(dualComparison["hashChainBreaks"], 0) +
                    ";secondDropped=" +
                        SafeLong(dual["droppedThisSession"], 0),
                    0, null, Logger.HostName, Logger.OfficeVersion,
                    null, true);
                FlushPending();
                doc = ReadDocument(true) ?? doc;
                try
                {
                    List<JObject> ignoredOnlySecond;
                    dual = DualMonitor.CompareAndExport(
                        doc["events"] as JArray,
                        BuildEvictionAllowance(doc),
                        out ignoredOnlySecond);
                }
                catch { }
                if (doc["events"] is JArray)
                    doc["summary"] = Summary(
                        (JArray)doc["events"], doc);
            }
            // Dual completeness flags describe the FINAL dual
            // section: computed from the first compare, they went
            // stale both ways after the disagreement re-compare.
            NoteDualIncomplete(exportIncomplete, dual, doc);
            if (PendingBatchCount > 0)
                exportIncomplete.Add(new JObject
                {
                    ["section"] = "monitor",
                    ["reason"] = "pending_persist_batches",
                    ["pendingBatches"] = PendingBatchCount
                });
            JArray pendingEvents = PendingEventsSnapshot(200);
            int pendingEventTotal;
            lock (Gate)
            {
                pendingEventTotal = DeferredInfo.Count;
                foreach (PendingBatch item in Pending)
                    pendingEventTotal += item.Events == null
                        ? 0 : item.Events.Count;
            }
            DateTime generatedUtc = MonotonicUtcNow();
            // Export caps were silent: installEvents/recentErrors/
            // log tails truncated at 500/200 lines with no marker,
            // so a partial export read as complete. Every capped
            // section now reports included vs known-total.
            var exportTruncation = new JObject();
            JArray installEvents = ReadJsonLinesCounted(
                InstallEventsPath, 500, exportTruncation,
                "installEvents");
            // Generation-aware reader (current + .1-.3) with its
            // completeness meta: the export used to read only the
            // current file while RecentErrors' richer scan signal
            // had no production consumer at all. Newest first;
            // reversed below to chronological like other sections.
            JObject recentErrorsMeta;
            var recentErrorLines = Logger.RecentErrors(200,
                out recentErrorsMeta, LogsDir);
            var recentErrors = new JArray();
            for (int i = recentErrorLines.Count - 1; i >= 0; i--)
            {
                try
                {
                    recentErrors.Add(RedactToken(
                        JObject.Parse(recentErrorLines[i])));
                }
                catch
                {
                    recentErrors.Add(new JObject
                    {
                        ["malformedLine"] =
                            CleanText(recentErrorLines[i], 500)
                    });
                }
            }
            exportTruncation["recentStructuredErrors"] =
                recentErrorsMeta;
            JArray runtimeEvents = ReadJsonLinesCounted(
                Path.Combine(LogsDir, "runtime-events.jsonl"), 500,
                exportTruncation, "runtimeEvents");
            var logTails = new JObject();
            var tailTruncation = new JObject();
            foreach (string[] tailSpec in new[]
            {
                new[] { "install", "install-debug.log" },
                new[] { "startup", "startup-debug.log" },
                new[] { "postInstallVerify", "post-install-verify.log" },
                new[] { "vstoDeployment", "vsto-deployment.log" },
                new[] { "registrationMaintenance",
                    "office-registration-maintenance.json" },
                new[] { "maintenanceTask",
                    "office-maintenance-task.json" },
                new[] { "runtimeJourney", "runtime-journey.log" },
                new[] { "ui", "ui-debug.log" },
                new[] { "gateway", "gateway-debug.log" }
            })
                logTails[tailSpec[0]] = ReadLogTailCounted(
                    tailSpec[1], 200, tailTruncation, tailSpec[0]);
            logTails["runtimeEvents"] = runtimeEvents;
            exportTruncation["logTails"] = tailTruncation;
            JArray breadcrumbs = BreadcrumbSnapshot(MaxBreadcrumbs);
            int breadcrumbTotal;
            lock (Gate) breadcrumbTotal = Breadcrumbs.Count;
            exportTruncation["breadcrumbs"] = new JObject
            {
                ["included"] = breadcrumbs.Count,
                ["totalKnown"] = breadcrumbTotal,
                ["truncated"] = breadcrumbs.Count < breadcrumbTotal,
                ["droppedByCapSession"] = DroppedBreadcrumbCount
            };
            // Corrupt/future-schema backups hold history that is
            // NOT in this export; their presence (or a recovery
            // not yet stamped into the document) means the export
            // is not complete, however clean the flush was.
            JObject backupInventory = BackupInventory();
            int backupsPresent =
                (int)backupInventory["corruptCount"] +
                (int)backupInventory["futureSchemaCount"];
            var incompleteReasons = new JArray();
            if (!flushOk) incompleteReasons.Add("flush_failed");
            if (monitorReadStatus ==
                "unreadable_or_future_schema")
                incompleteReasons.Add("monitor_unreadable");
            if (pendingEventTotal > 0)
                incompleteReasons.Add("pending_events");
            if (backupsPresent > 0)
                incompleteReasons.Add("backups_not_included");
            if (pendingCorrupt > 0)
                incompleteReasons.Add("corrupt_recovery_pending");
            if (pendingFuture > 0)
                incompleteReasons.Add(
                    "future_schema_recovery_pending");
            if (PendingOversizedTrimmedEvents > 0)
                incompleteReasons.Add(
                    "oversized_doc_trim_pending");
            if (recentErrorsMeta != null &&
                SafeBool(recentErrorsMeta["truncated"]))
                incompleteReasons.Add(
                    "recent_errors_scan_truncated");
            if (backupsPresent > 0)
                exportIncomplete.Add(new JObject
                {
                    ["section"] = "bugFileBackups",
                    ["reason"] = "backup_contents_not_included",
                    ["backupCount"] = backupsPresent
                });
            foreach (JObject entry in exportIncomplete)
            {
                string reason = SafeString(entry["reason"]);
                if (!string.IsNullOrEmpty(reason) &&
                    !incompleteReasons.Any(r =>
                        SafeString(r) == reason))
                    incompleteReasons.Add(reason);
            }
            JObject logWriterReport = LogWriterCounterReport(doc);
            long knownSecretRedactions;
            lock (Gate)
                knownSecretRedactions = _knownSecretSinkRedactions;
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
                ["monitorReadStatus"] = monitorReadStatus,
                ["flushOk"] = flushOk,
                ["exportComplete"] =
                    incompleteReasons.Count == 0,
                ["exportIncompleteReasons"] = incompleteReasons,
                ["exportIncomplete"] = MergeExportIncomplete(
                    exportTruncation, exportIncomplete),
                ["pendingEvents"] = pendingEvents,
                ["pendingEventsIncluded"] = pendingEvents.Count,
                ["pendingEventsTotal"] = pendingEventTotal,
                ["proactiveAudit"] = BugMonitorAudit.LastReport ?? new JObject
                {
                    ["overall"] = "not_run",
                    ["noteFa"] = "ممیزی پیشگیرانه هنوز در این نشست اجرا نشده است.",
                    ["noteEn"] = "Proactive audit has not run this session yet."
                },
                ["installEvents"] = installEvents,
                ["preManagedEvidence"] = ReadPreManagedEvidence() ??
                    new JObject { ["present"] = false },
                ["performance"] = BugMonitorAudit.PerformanceSnapshot(),
                // Session-only counters sat beside all-time
                // persisted totals with no scope label: after
                // a restart droppedBreadcrumbs=0 contradicted
                // droppedByReason.breadcrumb_cap=5000.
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
                        "suppressedUiRepeats", "droppedLogLines",
                        "breadcrumbs"),
                    ["allTimeCounters"] = new JArray(
                        "droppedEvents", "droppedTotal",
                        "droppedByReason", "dedupedEvents",
                        "monitor", "installEvents",
                        "runtimeDiagnostics")
                },
                ["pendingPersistBatches"] = PendingBatchCount,
                ["droppedPendingBatches"] = DroppedPendingBatchCount,
                ["droppedDeferredInfo"] = DroppedDeferredInfoCount,
                ["droppedBreadcrumbs"] = DroppedBreadcrumbCount,
                ["dedupedEventsSession"] = DedupedEventSessionCount,
                ["suppressedUiRepeats"] =
                    RuntimeDiagnosticJournal.SuppressedUiRepeatsTotal,
                ["droppedEvents"] = SafeInt(doc["droppedEvents"], 0),
                ["droppedEventsIsFloor"] =
                    SafeBool(doc["droppedEventsIsFloor"]) ||
                    SafeBool(doc["corruptEventsLostUnknown"]) ||
                    SafeBool(doc["orphanTmpEventsLostUnknown"]) ||
                    SafeInt(doc["corruptRecoveries"], 0) > 0 ||
                    pendingCorrupt > 0,
                ["droppedEventsUnknownAdditional"] =
                    SafeBool(doc["droppedEventsUnknownAdditional"]) ||
                    SafeBool(doc["corruptEventsLostUnknown"]) ||
                    SafeBool(doc["orphanTmpEventsLostUnknown"]) ||
                    SafeInt(doc["corruptRecoveries"], 0) > 0 ||
                    pendingCorrupt > 0,
                ["corruptEventsLostUnknown"] =
                    SafeBool(doc["corruptEventsLostUnknown"]) ||
                    SafeInt(doc["corruptRecoveries"], 0) > 0 ||
                    pendingCorrupt > 0,
                ["droppedEventsNote"] =
                    SafeString(doc["droppedEventsNote"]) ?? "",
                ["loggerSinkFailures"] = SinkFailureReport(doc),
                ["loggerSinkFailuresSession"] =
                    Logger.SinkFailureSnapshot(),
                ["droppedPendingEvents"] = DroppedPendingEventCount,
                ["knownSecretSinkRedactions"] =
                    knownSecretRedactions,
                ["mutexUnavailablePersists"] =
                    Math.Max(SafeLong(
                        doc["mutexUnavailablePersists"], 0),
                        MutexUnavailablePersistCount),
                // Cumulative persisted + unmerged delta (was
                // session-only: a restart zeroed the evidence);
                // session totals travel alongside.
                ["logWriterCounters"] = logWriterReport,
                ["logWriterAppendFailures"] =
                    logWriterReport["appendFailures"],
                ["logWriterSecretBlockedLines"] =
                    logWriterReport["secretBlockedLines"],
                ["logRotationTruncations"] =
                    logWriterReport["rotationTruncations"],
                ["logWriterAppendFailuresSession"] =
                    logWriterReport["sessionAppendFailures"],
                ["logWriterSecretBlockedLinesSession"] =
                    logWriterReport["sessionSecretBlockedLines"],
                ["logRotationTruncationsSession"] =
                    logWriterReport["sessionRotationTruncations"],
                ["logRotationFailures"] =
                    logWriterReport["rotationFailures"],
                ["logRotationFailuresSession"] =
                    logWriterReport["sessionRotationFailures"],
                ["exportTruncation"] = exportTruncation,
                ["droppedByReason"] = doc["droppedByReason"] != null
                    ? doc["droppedByReason"].DeepClone()
                    : DroppedByReasonSession(),
                ["dedupedEvents"] = SafeInt(doc["dedupedEvents"], 0),
                ["corruptRecoveries"] = SaturatingAddInt(
                    SafeInt(doc["corruptRecoveries"], 0),
                    pendingCorrupt),
                ["corruptBackupsPresent"] =
                    backupInventory["corruptCount"],
                ["futureSchemaBackupsPresent"] =
                    backupInventory["futureSchemaCount"],
                ["monitorBackups"] = backupInventory,
                ["corruptBackupsPruned"] = SaturatingAddInt(
                    SafeInt(doc["corruptBackupsPruned"], 0),
                    PendingCorruptBackupsPruned),
                ["futureSchemaBackupsPruned"] = SaturatingAddInt(
                    SafeInt(doc["futureSchemaBackupsPruned"], 0),
                    PendingFutureBackupsPruned),
                ["corruptRecoveriesPending"] = PendingCorruptRecoveries,
                ["oversizedDocTrimmedEvents"] = SaturatingAddInt(
                    SafeInt(doc["oversizedDocTrimmedEvents"], 0),
                    PendingOversizedTrimmedEvents),
                ["futureSchemaPreserved"] = SaturatingAddInt(
                    SafeInt(doc["futureSchemaPreserved"], 0),
                    pendingFuture),
                ["futureSchemaEventsPreserved"] =
                    SaturatingAddInt(
                        SafeInt(doc["futureSchemaEventsPreserved"], 0),
                        pendingFutureEvents),
                ["futureSchemaRecoveriesPending"] = pendingFuture,
                ["recentStructuredErrors"] = recentErrors,
                ["breadcrumbs"] = breadcrumbs,
                ["corruptBackupsPruned"] = SaturatingAddInt(
                    SafeInt(doc["corruptBackupsPruned"], 0),
                    PendingCorruptBackupsPruned),
                ["orphanTmpCleaned"] = OrphanTmpCleanedCount,
                ["sinkFailures"] = Logger.SinkFailureCount,
                ["knownSecretsEvicted"] =
                    LogRedactor.KnownSecretsEvictedCount,
                ["shadowMonitor"] = ShadowMonitor.ExportSnapshot(),
                ["dualMonitor"] = dual,
                ["monitorReconciliation"] =
                    ShadowMonitor.Reconcile(doc),
                ["logTails"] = logTails
            };
            {
                long droppedTotal = 0;
                foreach (JProperty prop in
                    ((JObject)report["droppedByReason"]).Properties())
                    // critical_evicted is a SUBSET of cap evictions,
                    // not an extra loss: summing it double-counted.
                    if (prop.Name != "critical_evicted")
                        droppedTotal = SaturatingAdd(droppedTotal,
                            Math.Max(0, SafeLong(prop.Value, 0)));
                report["droppedTotal"] =
                    droppedTotal > int.MaxValue
                        ? int.MaxValue : (int)droppedTotal;
                long dedupedTotal = Math.Max(
                    SafeLong(report["dedupedEvents"], 0),
                    SafeLong(((JObject)report["droppedByReason"])
                        ["deduped_repeat"], 0));
                report["dedupedEvents"] =
                    dedupedTotal > int.MaxValue
                        ? int.MaxValue : (int)dedupedTotal;
                // Summary inside the exported monitor doc must
                // carry the same reasons/total, not the stale
                // on-disk copy without session deltas.
                JObject exportedSummary = doc["summary"] as JObject;
                if (exportedSummary != null)
                {
                    exportedSummary["droppedByReason"] =
                        ((JObject)report["droppedByReason"])
                            .DeepClone();
                    exportedSummary["droppedTotal"] =
                        report["droppedTotal"].DeepClone();
                    exportedSummary["dedupedEvents"] =
                        report["dedupedEvents"].DeepClone();
                }
            }
            return (JObject)RedactToken(report);
        }

        private static JArray MergeExportIncomplete(
            JObject truncation, JArray entries)
        {
            var merged = ExportIncompleteEntries(truncation);
            if (entries != null)
                foreach (JToken entry in entries)
                    merged.Add(entry.DeepClone());
            return merged;
        }

        private static JArray ExportIncompleteEntries(JObject truncation)
        {
            var entries = new JArray();
            if (truncation == null) return entries;
            foreach (JProperty prop in truncation.Properties())
            {
                var meta = prop.Value as JObject;
                if (meta != null)
                    entries.Add(new JObject
                    {
                        ["section"] = prop.Name,
                        ["truncated"] = meta["truncated"],
                        ["truncatedLines"] = meta["malformedLines"] ?? 0,
                        ["malformedLines"] = meta["malformedLines"] ?? 0,
                        ["included"] = meta["included"],
                        ["totalKnown"] = meta["totalKnown"]
                    });
                else if (prop.Value is JObject nested)
                    foreach (JProperty sub in nested.Properties())
                    {
                        var subMeta = sub.Value as JObject;
                        if (subMeta == null) continue;
                        entries.Add(new JObject
                        {
                            ["section"] = prop.Name + "." + sub.Name,
                            ["truncated"] = subMeta["truncated"],
                            ["truncatedLines"] = subMeta["malformedLines"] ?? 0,
                            ["malformedLines"] = subMeta["malformedLines"] ?? 0,
                            ["included"] = subMeta["included"],
                            ["totalKnown"] = subMeta["totalKnown"]
                        });
                    }
            }
            // logTails nested meta
            var tails = truncation["logTails"] as JObject;
            if (tails != null)
                foreach (JProperty sub in tails.Properties())
                {
                    var subMeta = sub.Value as JObject;
                    if (subMeta == null) continue;
                    entries.Add(new JObject
                    {
                        ["section"] = "logTails." + sub.Name,
                        ["truncated"] = subMeta["truncated"],
                        ["truncatedLines"] = subMeta["malformedLines"] ?? 0,
                        ["malformedLines"] = subMeta["malformedLines"] ?? 0,
                        ["included"] = subMeta["included"],
                        ["totalKnown"] = subMeta["totalKnown"]
                    });
                }
            return entries;
        }

        private static JArray ExportBreadcrumbs(
            JArray exportIncomplete)
        {
            // 3000 breadcrumbs duplicated monitor events with no
            // byte cap or omission metadata in the sendable file.
            const int exportCap = 500;
            int total;
            lock (Gate) total = Breadcrumbs.Count;
            if (total > exportCap)
                exportIncomplete.Add(new JObject
                {
                    ["section"] = "breadcrumbs",
                    ["reason"] = "breadcrumb_export_cap",
                    ["omitted"] = total - exportCap,
                    ["exported"] = exportCap
                });
            return BreadcrumbSnapshot(exportCap);
        }

        /// <summary>Document droppedByReason plus session deltas not
        /// yet merged by a persist: exporting the stale document
        /// copy undercounted losses since the last write.</summary>
        private static JObject ExportDroppedByReason(JObject doc)
        {
            var result = doc != null && doc["droppedByReason"] is JObject
                ? (JObject)doc["droppedByReason"].DeepClone()
                : new JObject();
            // BumpDropped takes the DOCUMENT and writes into its
            // droppedByReason; passing the reasons object itself
            // nested session deltas under a droppedByReason key
            // inside droppedByReason, invisible to every total.
            var holder = new JObject
                { ["droppedByReason"] = result };
            // Flatten a nested copy left by that bug in an
            // older document instead of carrying it forward.
            if (result["droppedByReason"] is JObject nested)
            {
                foreach (JProperty prop in nested.Properties())
                    BumpDropped(holder, prop.Name,
                        (int)Math.Min(int.MaxValue,
                            Math.Max(0, SafeLong(prop.Value, 0))));
                result.Remove("droppedByReason");
            }
            lock (Gate)
            {
                BumpDropped(holder, "breadcrumb_cap",
                    _droppedBreadcrumbs - _mergedDroppedBreadcrumbs);
                BumpDropped(holder, "deferred_info_cap",
                    _droppedDeferredInfo - _mergedDroppedDeferredInfo);
                BumpDropped(holder, "pending_batch_cap",
                    _droppedPendingEvents -
                        _mergedDroppedPendingEvents);
                BumpDropped(holder, "log_line_dropped",
                    LogFileWriter.DroppedLineCount -
                        _mergedDroppedLogLines);
                BumpDropped(holder, "suppressed_ui_repeats",
                    RuntimeDiagnosticJournal
                        .SuppressedUiRepeatsTotal -
                        _mergedSuppressedUiRepeats);
                BumpDropped(holder, "orphan_terminal",
                    RuntimeDiagnosticJournal
                        .OrphanTerminalCount -
                        _mergedOrphanTerminals);
                BumpDropped(holder, "deduped_repeat",
                    _dedupedEventsSession - _mergedDedupedDelta);
            }
            return result;
        }

        /// <summary>Import the installer's structured events into the bug
        /// document as one deduped snapshot event (bounded, redacted).
        /// Returns true when a new snapshot was persisted or queued.</summary>
        internal static bool ImportInstallEvents()
        {
            try
            {
                var importMeta = new JObject();
                JArray raw = ReadJsonLinesCounted(InstallEventsPath,
                    200, importMeta, "installEvents");
                if (raw.Count == 0) return false;
                var events = new JArray();
                int errors = 0, warnings = 0, nonObject = 0;
                foreach (JToken token in raw)
                {
                    var line = token as JObject;
                    if (line == null) { nonObject++; continue; }
                    // Export-cap marker, not an installer event.
                    if (line["truncatedLines"] != null) continue;
                    if (line["malformedLine"] != null ||
                        line["truncatedLine"] != null)
                    { nonObject++; continue; }
                    // Same closed set: "Error"/"critical"/garbage
                    // installer severities were preserved raw and
                    // missed by the error count, so the import
                    // could read as info over real failures.
                    // PascalCase installer fields (Severity/
                    // Message) were ignored: every event became
                    // a warning with empty message, errors=0.
                    string rawSeverity =
                        (SafeString(line["severity"]) ??
                         SafeString(line["Severity"]) ?? "")
                        .Trim().ToLowerInvariant();
                    string severity = rawSeverity == "info"
                        ? "info" : NormalizeSeverity(rawSeverity);
                    if (severity == "error" || severity == "fatal") errors++;
                    else if (severity == "warning") warnings++;
                    events.Add(new JObject
                    {
                        ["tsUtc"] = CleanText(SafeString(line["tsUtc"]) ??
                            SafeString(line["TsUtc"]), 40),
                        ["tsLocal"] = CleanText(SafeString(line["tsLocal"]) ??
                            SafeString(line["TsLocal"]), 40),
                        ["severity"] = severity,
                        ["category"] = CleanToken(SafeString(line["category"]) ??
                            SafeString(line["Category"]), 32),
                        ["operation"] = CleanToken(SafeString(line["operation"]) ??
                            SafeString(line["Operation"]), 80),
                        ["status"] = CleanToken(SafeString(line["status"]) ??
                            SafeString(line["Status"]), 64),
                        ["summary"] = CleanText(
                            SafeString(line["summary"]) ??
                            SafeString(line["Summary"]) ??
                            SafeString(line["message"]) ??
                            SafeString(line["Message"]), 240),
                        ["durationMs"] = Math.Max(0, SafeLong(
                            line["durationMs"] ?? line["DurationMs"], 0)),
                        ["message"] = CleanText(SafeString(line["message"]) ??
                            SafeString(line["Message"]), 500)
                    });
                }
                if (events.Count == 0) return false;
                // Hash every imported event: count+first+last missed a
                // changed middle event (rotation/rewrite) and kept the
                // stale snapshot forever.
                // Meta in the basis: rotation changing only the
                // omitted/malformed counts kept the stale snapshot
                // (same last-200 events, same fingerprint).
                string basis = events.ToString(Formatting.None) +
                    "|omitted=" + SafeLong(importMeta["omittedLines"], 0) +
                    "|malformed=" + SafeLong(importMeta["malformedLines"], 0) +
                    "|nonObject=" + SafeLong(importMeta["nonObjectLines"], 0) +
                    "/" + nonObject +
                    "|truncated=" + SafeLong(importMeta["truncatedLines"], 0) +
                    "|tail=" + SafeBool(importMeta["tailTruncated"]);
                // Warning-only install history imported as info
                // and vanished from failure counts.
                JObject ev = BuildEvent(
                    errors > 0 || warnings > 0 ? "warning" : "info",
                    "install",
                    "install_events_import",
                    "Imported " + events.Count + " installer events (" + errors +
                    " errors, " + warnings +
                    " warnings, malformed=" +
                    SafeLong(importMeta["installEvents"] == null ? null :
                        importMeta["installEvents"]["malformedLines"], 0) +
                    ") from install-events.jsonl.",
                    null, Logger.HostName, Logger.OfficeVersion, null);
                ev["installEvents"] = events;
                // Import cap (200) was silent: older installer
                // events beyond it simply never appeared.
                ev["installEventsTruncation"] =
                    importMeta["installEvents"];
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
                long evidenceBytes = new FileInfo(path).Length;
                if (evidenceBytes > 256L * 1024)
                    // Present but oversized is not "absent": the
                    // export claimed present=false and import
                    // silently skipped the installer's evidence.
                    // Content hash in the stub: same-size changed
                    // evidence hashed to the same import
                    // fingerprint and was deduped away forever.
                    return new JObject
                    {
                        ["kind"] = "omnix-pre-managed-evidence",
                        ["present"] = true,
                        ["oversized"] = true,
                        ["originalBytes"] = evidenceBytes,
                        ["contentSha256"] = HashFileLocked(path),
                        ["outcome"] = "oversized_evidence"
                    };
                string text;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    text = reader.ReadToEnd();
                JObject parsed = JObject.Parse(text);
                if (SafeString(parsed["kind"]) != "omnix-pre-managed-evidence") return null;
                return (JObject)RedactToken(parsed);
            }
            catch
            {
                // Present but malformed is not absent: export
                // claimed no installer evidence existed.
                try
                {
                    string path = PreManagedEvidencePath;
                    if (!File.Exists(path)) return null;
                    return new JObject
                    {
                        ["kind"] = "omnix-pre-managed-evidence",
                        ["present"] = true,
                        ["malformed"] = true,
                        ["originalBytes"] =
                            new FileInfo(path).Length,
                        ["contentSha256"] = HashFileLocked(path),
                        ["outcome"] = "malformed_evidence"
                    };
                }
                catch { return null; }
            }
        }

        internal static bool ImportPreManagedEvidence()
        {
            try
            {
                JObject evidence = ReadPreManagedEvidence();
                if (evidence == null) return false;
                string outcome = CleanToken(SafeString(evidence["outcome"]), 40);
                string severity = outcome.IndexOf("fail", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    outcome.IndexOf("block", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    outcome.IndexOf("oversized", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    outcome.IndexOf("invalid", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    outcome.IndexOf("malformed", StringComparison.OrdinalIgnoreCase) >= 0
                    ? "warning" : "info";
                JObject ev = BuildEvent(severity, "install", "pre_managed_evidence",
                    "Installer pre-managed evidence: outcome=" + outcome +
                    "; hosts=" + CleanText(evidence["hosts"] == null ? "" :
                        evidence["hosts"].ToString(Formatting.None), 120),
                    null, Logger.HostName, Logger.OfficeVersion, null);
                ev["preManagedEvidence"] = evidence;
                ev["importedUtc"] = FormatUtc(MonotonicUtcNow());
                // Stale evidence (old install) must say so.
                DateTime evidenceUtc;
                string evidenceStamp = SafeString(evidence["generatedUtc"]) ??
                    SafeString(evidence["tsUtc"]);
                ev["evidenceStale"] = evidenceStamp == null ||
                    !DateTime.TryParse(evidenceStamp,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out evidenceUtc) ||
                    MonotonicUtcNow() - evidenceUtc.ToUniversalTime() >
                        TimeSpan.FromDays(30);
                ev["fingerprint"] = FingerprintText("pre_managed_evidence|" +
                    evidence.ToString(Formatting.None));
                return Persist(ev, null);
            }
            catch { return false; }
        }

        /// <summary>Redacted snapshot of recorded-but-unpersisted
        /// events (deferred info + queued retries), newest last,
        /// bounded. Export embeds these so a failed flush does not
        /// silently omit the newest evidence.</summary>
        internal static JArray PendingEventsSnapshot(int max)
        {
            var all = new List<JObject>();
            lock (Gate)
            {
                foreach (JObject ev in DeferredInfo) all.Add(ev);
                foreach (PendingBatch item in Pending)
                    if (item.Events != null) all.AddRange(item.Events);
            }
            var arr = new JArray();
            for (int i = Math.Max(0, all.Count - Math.Max(0, max));
                 i < all.Count; i++)
                arr.Add(RedactToken(all[i].DeepClone()));
            return arr;
        }

        internal static JArray BreadcrumbSnapshot(int max)
        {
            return BreadcrumbSnapshot(max, null);
        }

        // Caller holds Gate. Eligible = own trace + no-trace steps,
        // matching BreadcrumbSnapshot's filter, so breadcrumbsOmitted
        // never counts other traces' steps as omitted from this trail.
        private static int BreadcrumbEligibleCount(string traceId)
        {
            int count = 0;
            foreach (JObject ev in Breadcrumbs)
            {
                string t = SafeString(ev["traceId"]);
                if (traceId == null || t == null || t == "no-trace" ||
                    t == traceId)
                    count++;
            }
            return count;
        }

        /// <summary>Trail for one failure: only its own trace (plus
        /// no-trace lifecycle steps) — unrelated concurrent requests'
        /// steps misattributed the failure's lead-up.</summary>
        internal static JArray BreadcrumbSnapshot(int max, string traceId)
        {
            var arr = new JArray();
            lock (Gate)
            {
                var eligible = new List<JObject>();
                foreach (JObject ev in Breadcrumbs)
                {
                    string t = SafeString(ev["traceId"]);
                    if (traceId == null || t == null || t == "no-trace" ||
                        t == traceId)
                        eligible.Add(ev);
                }
                int skip = Math.Max(0, eligible.Count - Math.Max(0, max));
                int i = 0;
                foreach (JObject ev in eligible)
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
                    copy.Remove("stack");
                    copy.Remove("innerExceptions");
                    copy.Remove("evidence");
                    copy.Remove("preManagedEvidence");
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
            foreach (char ch in basis)
            {
                if (char.IsUpper(ch) && !lastWasSpace)
                { basisSb.Append(' '); lastWasSpace = true; }
                char lower = char.ToLowerInvariant(ch);
                bool word = (lower >= 'a' && lower <= 'z') ||
                    (lower >= '0' && lower <= '9');
                if (word) { basisSb.Append(lower); lastWasSpace = false; }
                else if (!lastWasSpace)
                { basisSb.Append(' '); lastWasSpace = true; }
            }
            if (!lastWasSpace) basisSb.Append(' ');
            string text = basisSb.ToString();
            if (text.Contains(" unhandledexception ") || text.Contains(" unobservedtask ") ||
                text.Contains(" dispatcher unhandled ")) return "unhandled";
            // Canonical categories the journal already emits
            // (uninstall/tool/chat/update) were unreachable
            // here: Uninstaller/DatabaseBuilder/ChatView/
            // UpdateChecker buried in general/install/vsto_load.
            if (text.Contains(" uninstall ") ||
                text.Contains(" uninstaller ") ||
                text.Contains(" uninstalling ")) return "uninstall";
            if (text.Contains(" update ") ||
                text.Contains(" updater ") ||
                text.Contains(" update checker ")) return "update";
            if ((text.Contains(" install ") || text.Contains(" installer ")) || text.Contains(" setup ") || text.Contains(" registration ") ||
                text.Contains(" maintenance ")) return "install";
            if (text.Contains(" undo ") || text.Contains(" redo ") ||
                text.Contains(" change journal ")) return "undo";
            if (text.Contains(" ribbon ") || text.Contains(" get custom ui ") || text.Contains(" getcustomui ") || basis.IndexOf("GetCustomUI", StringComparison.OrdinalIgnoreCase) >= 0) return "ribbon";
            if (text.Contains(" pane ") || text.Contains(" taskpane ") || text.Contains(" workspace ")) return "pane";
            if (text.Contains(" provider ") || text.Contains(" gateway ") || text.Contains(" api ") ||
                text.Contains(" http ")) return "provider";
            if (text.Contains(" export ") || text.Contains(" diagnostics export ")) return "export";
            if (text.Contains(" formula ") || text.Contains(" formulas ") ||
                text.Contains(" insert formula ")) return "formula";
            if (text.Contains(" tool ") || text.Contains(" executor ") || text.Contains(" execution plan ") ||
                text.Contains(" build database ") ||
                text.Contains(" database builder ") ||
                text.Contains(" database build ") ||
                text.Contains(" capability ")) return "tool";
            if (text.Contains(" chat ")) return "chat";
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
                // Journal seq is a separate counter in the same
                // session; seqSpace keeps the two from colliding
                // when bug doc and runtime-events.jsonl are merged.
                ["seqSpace"] = "bug",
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
                ["host"] = CanonicalHost(host, message),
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
                // Flatten AggregateException inners too: following
                // only InnerException recorded one branch and lost
                // the rest of the root causes silently.
                var queue = new Queue<Exception>();
                if (exception.InnerException != null)
                    queue.Enqueue(exception.InnerException);
                var aggregate = exception as AggregateException;
                if (aggregate != null)
                    foreach (Exception child in aggregate.InnerExceptions)
                        if (child != exception.InnerException)
                            queue.Enqueue(child);
                bool innerTruncated = false;
                while (queue.Count > 0)
                {
                    if (inner.Count >= 5) { innerTruncated = true; break; }
                    Exception ex = queue.Dequeue();
                    inner.Add(new JObject
                    {
                        ["errorType"] = CleanText(ex.GetType().FullName, 160),
                        ["hresult"] = ex.HResult,
                        ["hresultHex"] = "0x" + ex.HResult.ToString("X8", CultureInfo.InvariantCulture),
                        ["message"] = CleanText(ex.Message, 500)
                    });
                    var childAggregate = ex as AggregateException;
                    if (childAggregate != null)
                        foreach (Exception child in childAggregate.InnerExceptions)
                            queue.Enqueue(child);
                    else if (ex.InnerException != null)
                        queue.Enqueue(ex.InnerException);
                }
                if (inner.Count > 0) ev["innerExceptions"] = inner;
                if (innerTruncated)
                    ev["innerExceptionsTruncated"] = true;
            }
            ev["fingerprint"] = Fingerprint(ev, exception);
            ev["repeatCount"] = 1;
            return ev;
        }

        // Host is a closed set: "excel"/"Microsoft Excel"/"!!!"
        // split byHost and defeated host-aware dedupe; garbage
        // never fell back to the inferred/logger host.
        private static string CanonicalHost(string host,
            string message)
        {
            foreach (string candidate in new[]
                { host, InferHost(message), Logger.HostName })
            {
                string c = (candidate ?? "").Trim()
                    .ToLowerInvariant()
                    .Replace('-', ' ').Replace('_', ' ');
                // "MS Word"/"word.exe"/"ms-word" split byHost into
                // MSWord/word.exe buckets beside Word.
                if (c.EndsWith(".exe", StringComparison.Ordinal))
                    c = c.Substring(0, c.Length - 4);
                if (c.Contains("excel")) return "Excel";
                if (c.Contains("powerpoint") ||
                    c.Contains("power point") ||
                    c == "powerpnt")
                    return "PowerPoint";
                if (c == "word" || c == "ms word" ||
                    c.StartsWith("word ", StringComparison.Ordinal) ||
                    c.EndsWith(" word", StringComparison.Ordinal) ||
                    c.Contains("microsoft word") ||
                    c.Contains("winword")) return "Word";
            }
            string cleaned = CleanToken(host, 32);
            return cleaned == "unknown" ? "unknown" : cleaned;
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
            {
                // Coalesce identical info repeats in the queue: a
                // ui_log/gateway_log flood filled the 1024 cap and
                // evicted distinct milestones, with no repeatCount
                // anywhere. Identity = fingerprint+operation+status.
                JObject existing = null;
                string fp = SafeString(ev["fingerprint"]);
                if (!string.IsNullOrEmpty(fp))
                    for (int i = DeferredInfo.Count - 1; i >= 0; i--)
                        if (SafeString(DeferredInfo[i]["fingerprint"]) == fp &&
                            SafeString(DeferredInfo[i]["operation"]) ==
                                SafeString(ev["operation"]) &&
                            SafeString(DeferredInfo[i]["status"]) ==
                                SafeString(ev["status"]) &&
                            // Distinct traces are distinct requests:
                            // request_start repeats must not collapse
                            // and lose later traceIds.
                            SafeString(DeferredInfo[i]["traceId"]) ==
                                SafeString(ev["traceId"]))
                        { existing = DeferredInfo[i]; break; }
                if (existing != null)
                {
                    existing["repeatCount"] =
                        SafeInt(existing["repeatCount"], 1) + 1;
                    // A slow repeat coalesced into a fast first
                    // occurrence vanished from every duration
                    // summary; keep the max like append-dedupe.
                    long repeatDuration =
                        SafeLong(ev["durationMs"], 0);
                    if (repeatDuration >
                        SafeLong(existing["maxRepeatDurationMs"], 0))
                        existing["maxRepeatDurationMs"] =
                            repeatDuration;
                    existing["lastSeenUtc"] = ev["tsUtc"];
                    existing["lastSeenLocal"] = ev["tsLocal"];
                    _dedupedEventsSession++;
                }
                else DeferredInfo.Add((JObject)ev.DeepClone());
            }
            while (DeferredInfo.Count > MaxDeferredInfoEvents)
            {
                JObject droppedEv = DeferredInfo[0];
                DeferredInfo.RemoveAt(0);
                // Coalesced repeats each have a dual record.
                long repeats = Math.Max(1L, Math.Min(
                    1000000L,
                    SafeLong(droppedEv["repeatCount"], 1)));
                _droppedDeferredInfo = (int)Math.Min(
                    int.MaxValue,
                    (long)_droppedDeferredInfo + repeats);
                string droppedTs = SafeString(
                    droppedEv["lastSeenUtc"]) ??
                    SafeString(droppedEv["tsUtc"]);
                if (droppedTs != null &&
                    (_lastDroppedDeferredInfoTs == null ||
                     string.CompareOrdinal(droppedTs,
                         _lastDroppedDeferredInfoTs) > 0))
                    _lastDroppedDeferredInfoTs = droppedTs;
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
            _lastDeferredTicks = Stopwatch.GetTimestamp();
            if (_firstDeferredTicks == 0)
                _firstDeferredTicks = _lastDeferredTicks;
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
                        double quietMs = (Stopwatch.GetTimestamp() -
                            _lastDeferredTicks) * 1000.0 /
                            Stopwatch.Frequency;
                        // Max age: info arriving continuously must
                        // not starve the flush (and hit the cap /
                        // lose oldest on crash) forever.
                        double ageMs = _firstDeferredTicks == 0 ? 0 :
                            (Stopwatch.GetTimestamp() -
                             _firstDeferredTicks) * 1000.0 /
                            Stopwatch.Frequency;
                        if (DeferredInfo.Count > 0 &&
                            quietMs < DeferredInfoFlushDelayMs &&
                            ageMs < 30000)
                        {
                            try
                            {
                                _deferredTimer.Change(
                                    (int)(DeferredInfoFlushDelayMs - quietMs) + 1,
                                    Timeout.Infinite);
                            }
                            catch { /* timer disposed: sync flush paths still drain */ }
                            return;
                        }
                    }
                    FlushPending();
                }, null, Timeout.Infinite, Timeout.Infinite);
            try { _deferredTimer.Change(DeferredInfoFlushDelayMs, Timeout.Infinite); }
            catch { /* timer disposed: sync flush paths still drain */ }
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
            _firstDeferredTicks = 0;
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
            // Dual monitor: shadow records the SAME events
            // concurrently (async, bounded, counted) before any
            // deferral/queueing in the primary.
            ShadowMonitor.RecordBatch(batch);
            // Dual monitor second recorder (mon0107): every
            // accepted event, before deferral/dedupe/trim.
            return PersistBatch(batch, environment, queueOnFailure, false);
        }

        private static bool PersistBatch(IList<JObject> batch, JObject environment,
            bool queueOnFailure, bool deferredAfterBatch)
        {
            var ids = new List<string>();
            if (batch != null)
                lock (Gate)
                    foreach (JObject ev in batch)
                    {
                        string id = SafeString(ev["id"]);
                        if (string.IsNullOrEmpty(id)) continue;
                        int n;
                        InFlightIds.TryGetValue(id, out n);
                        InFlightIds[id] = n + 1;
                        ids.Add(id);
                    }
            try
            {
                return PersistBatchCore(batch, environment,
                    queueOnFailure, deferredAfterBatch);
            }
            finally
            {
                if (ids.Count > 0)
                    lock (Gate)
                        foreach (string id in ids)
                        {
                            int n;
                            if (!InFlightIds.TryGetValue(id, out n)
                                || n <= 1)
                                InFlightIds.Remove(id);
                            else InFlightIds[id] = n - 1;
                        }
            }
        }

        private static bool PersistBatchCore(IList<JObject> batch, JObject environment,
            bool queueOnFailure, bool deferredAfterBatch)
        {
            // Empty batch is a no-op ONLY when no recovery
            // accounting is pending: export moving a corrupt/
            // future file aside then flushing an empty batch must
            // still stamp the counters into a fresh document
            // (the early return here preempted that stamp, so
            // the bug file stayed missing after recovery).
            if ((batch == null || batch.Count == 0) &&
                !deferredAfterBatch && PendingAccountingCount == 0)
                return true;
            // Dual monitor: the independent second recorder takes
            // every accepted event NOW, before deferral/dedupe/trim
            // or a failed document rewrite can lose it. Flush
            // retries dedupe by id inside DualMonitor.
            if (batch != null)
                foreach (JObject ev in batch) DualMonitor.Record(ev);
            if (batch == null) return true;
            if (batch.Count == 0 && PendingAccountingCount == 0)
                return true;
            // Empty batch + pending recovery accounting: fall
            // through and stamp the counters into the document,
            // so export+close (or shutdown FlushPending) cannot
            // lose them with the process.
            if (queueOnFailure && IsInfoOnly(batch))
            {
                lock (Gate) return DeferInfoLocked(batch, environment);
            }
            // Ordering barrier (FlushGate): a direct persist used
            // to overtake an in-flight flush, writing newer events
            // first; the flush's older events then landed after
            // them with clamped timestamps. Synchronous persists
            // now serialize with flushes (re-entrant for the
            // flush's own PersistBatch call).
            lock (FlushGate)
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
                    SweepOrphanTmpLocked();
                    try
                    {
                        mutex = new Mutex(false, "Local\\OMNIX-BugMonitor-" + StableHash(LogsDir));
                        try { acquired = mutex.WaitOne(750); }
                        catch (AbandonedMutexException) { acquired = true; }
                    }
                    catch { mutex = null; }
                    // Mutex creation/wait failure must NOT fall
                    // through to an unlocked whole-document
                    // rewrite: two hosts then clobber each
                    // other's batches. Queue/retry like the
                    // timeout path, watermarks restored so the
                    // retry merges counter deltas exactly once.
                    if (!acquired)
                    {
                        if (mutex == null)
                            _mutexUnavailablePersists++;
                        RestoreMergeWatermarksLocked(marks);
                        return queueOnFailure && EnqueuePendingLocked(batch, environment);
                    }

                    // Holding the cross-process mutex, any bug-file
                    // .tmp still present is a crash orphan (a live
                    // writer would hold this mutex): remove + count
                    // it instead of leaving unaccounted evidence.
                    if (acquired) CleanupOrphanTmpLocked();
                    long priorBytes = 0;
                    try
                    {
                        var prior = new FileInfo(BugFilePath);
                        if (prior.Exists) priorBytes = prior.Length;
                    }
                    catch { }
                    JObject doc = ReadDocumentCachedLocked();
                    if (doc == null && (File.Exists(BugFilePath) ||
                        Directory.Exists(BugFilePath)))
                    {
                        // Existing file we could not read (transient
                        // lock/AV/IO, corrupt or future-schema with
                        // recovery not acquired): substituting a
                        // fresh document here OVERWROTE the whole
                        // history. Queue and retry instead; a fresh
                        // document is only for a genuinely absent
                        // file (or one recovery already moved aside).
                        ClearDocCacheLocked();
                        RestoreMergeWatermarksLocked(marks);
                        return queueOnFailure &&
                            EnqueuePendingLocked(batch, environment);
                    }
                    if (doc == null) doc = NewDocument();
                    if (environment != null)
                    {
                        doc["environment"] = environment.DeepClone();
                        string envHost = SafeString(environment["host"]);
                        if (!string.IsNullOrEmpty(envHost))
                        {
                            var byHost = doc["environmentByHost"] as JObject;
                            if (byHost == null)
                            {
                                byHost = new JObject();
                                doc["environmentByHost"] = byHost;
                            }
                            var stamped = (JObject)environment.DeepClone();
                            stamped["sessionId"] = SessionId;
                            stamped["recordedUtc"] =
                                FormatUtc(MonotonicUtcNow());
                            byHost[CleanToken(envHost, 32)] = stamped;
                        }
                    }
                    SanitizeDocumentBloatLocked(doc);
                    if (environment != null) doc["environment"] = environment.DeepClone();
                    var events = doc["events"] as JArray;
                    if (events == null) { events = new JArray(); doc["events"] = events; }
                    int corruptRecoveries = _pendingCorruptRecoveries;
                    int futureSchema = _pendingFutureSchema;
                    int futureSchemaEvents =
                        _pendingFutureSchemaEvents;
                    int orphanTmp = _pendingOrphanTmp;
                    int corruptPruned = _pendingCorruptBackupsPruned;
                    int futurePruned = _pendingFutureBackupsPruned;
                    // byReason alone understated loss: the headline
                    // droppedEvents total must include recoveries.
                    // Honest loss semantics: a corrupt file counts
                    // 1 in droppedEvents, but how many events it
                    // held is UNKNOWN -- the total is a floor, not
                    // an exact count, and must say so wherever it
                    // is shown (doc, summary, sendable report).
                    // Same for orphan .tmp partial writes. A
                    // future-schema file parsed, so its event
                    // count is exact.
                    if (corruptRecoveries > 0)
                    {
                        BumpDropped(doc, "corrupt_file_recovered",
                            corruptRecoveries);
                        doc["corruptRecoveries"] =
                            SafeInt(doc["corruptRecoveries"], 0) +
                            corruptRecoveries;
                        doc["droppedEvents"] = SaturatingAddInt(
                            SafeInt(doc["droppedEvents"], 0),
                            corruptRecoveries);
                        doc["corruptEventsLostUnknown"] = true;
                    }
                    if (futureSchema > 0)
                    {
                        BumpDropped(doc, "future_schema_preserved",
                            Math.Max(futureSchema, futureSchemaEvents));
                        doc["futureSchemaPreserved"] =
                            SafeInt(doc["futureSchemaPreserved"], 0) +
                            futureSchema;
                        doc["futureSchemaEventsPreserved"] =
                            SafeInt(doc["futureSchemaEventsPreserved"], 0) +
                            futureSchemaEvents;
                        doc["droppedEvents"] = SaturatingAddInt(
                            SafeInt(doc["droppedEvents"], 0),
                            Math.Max(futureSchema,
                                futureSchemaEvents));
                    }
                    if (orphanTmp > 0)
                    {
                        BumpDropped(doc, "orphan_tmp_recovered",
                            orphanTmp);
                        doc["droppedEvents"] = SaturatingAddInt(
                            SafeInt(doc["droppedEvents"], 0),
                            orphanTmp);
                        doc["orphanTmpEventsLostUnknown"] = true;
                    }
                    int oversizedTrimmed =
                        _pendingOversizedTrimmedEvents;
                    if (oversizedTrimmed > 0)
                    {
                        BumpDropped(doc, "oversized_doc_trimmed",
                            oversizedTrimmed);
                        doc["oversizedDocTrimmedEvents"] =
                            SaturatingAddInt(SafeInt(
                                doc["oversizedDocTrimmedEvents"], 0),
                                oversizedTrimmed);
                        doc["droppedEvents"] = SaturatingAddInt(
                            SafeInt(doc["droppedEvents"], 0),
                            oversizedTrimmed);
                    }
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

                    // Document chronology under the cross-process
                    // mutex: an event built earlier (deferred info,
                    // another host) must not land after a later
                    // timestamp and make the file read backwards.
                    // Clamped events carry clockSkewMs (negative =
                    // how far behind the document floor they were).
                    // Sort BEFORE the floor clamp: clamping in
                    // arrival order stamped an inverted batch's
                    // earlier seq up to the later event's ts with
                    // a fictitious clockSkewMs.
                    // Append in (session, seq) order, not arrival
                    // order: concurrent builders race to PersistBatch
                    // and arrival order inverted seq on disk.
                    batch = new List<JObject>(batch);
                    ((List<JObject>)batch).Sort(delegate(JObject a, JObject b)
                    {
                        int bySession = string.CompareOrdinal(
                            SafeString(a["sessionId"]) ?? "",
                            SafeString(b["sessionId"]) ?? "");
                        if (bySession != 0) return bySession;
                        long sa = SafeLong(a["seq"], 0);
                        long sb = SafeLong(b["seq"], 0);
                        return sa < sb ? -1 : sa > sb ? 1 : 0;
                    });
                    DateTime floorUtc;
                    bool haveFloor = TryLastEventUtc(events, out floorUtc);
                    // A legacy/poisoned document whose newest event
                    // is far in the future froze every new event
                    // at that future floor (same freeze as the
                    // wall-clock jump, via disk). Cap the floor
                    // at now+slack; the future events themselves
                    // stay as recorded evidence.
                    if (haveFloor)
                    {
                        DateTime cap = MonotonicUtcNow()
                            .AddTicks(ClockSlackTicks);
                        if (floorUtc > cap) floorUtc = cap;
                    }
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
                    foreach (JObject ev in batch)
                    {
                        // Direct-Persist paths (audit, install import,
                        // pre-managed, environment) bypassed
                        // AddStructuredFields: no outcome/critical.
                        if (ev["outcome"] == null ||
                            ev["critical"] == null)
                            AddStructuredFields(ev,
                                SafeString(ev["detail"]));
                    }
                    int dedupedNow = 0;
                    foreach (JObject ev in batch)
                        if (AppendEventLocked(events, ev) == 1) dedupedNow++;
                    if (dedupedNow > 0)
                        _dedupedEventsSession += dedupedNow;
                    if (dedupedNow > 0)
                        BumpDropped(doc, "deduped_repeat", dedupedNow);
                    {
                        int dedupedDelta = Math.Max(dedupedNow,
                            _dedupedEventsSession - _mergedDedupedDelta);
                        if (dedupedDelta > 0)
                            doc["dedupedEvents"] = SaturatingAddInt(
                                Math.Max(0, SafeInt(doc["dedupedEvents"], 0)), dedupedDelta);
                        _mergedDedupedDelta = _dedupedEventsSession;
                    }
                    MergeSessionDroppedLocked(doc);
                    Trim(doc, priorBytes, batch, environment);
                    {
                        long droppedTotal = 0;
                        var reasons = doc["droppedByReason"] as JObject;
                        if (reasons != null)
                            foreach (JProperty prop in reasons.Properties())
                                // critical_evicted is a subset
                                // marker, not additional loss.
                                if (prop.Name != "critical_evicted")
                                    droppedTotal = SaturatingAdd(droppedTotal,
                                        Math.Max(0, SafeLong(prop.Value, 0)));
                        doc["droppedTotal"] = droppedTotal > int.MaxValue
                            ? int.MaxValue : (int)droppedTotal;
                    }
                    doc["summary"] = (JObject)RedactToken(Summary(events, doc));
                    string serialized = doc.ToString(Formatting.Indented);
                    long excess = Encoding.UTF8.GetByteCount(serialized) -
                        MaxDocumentBytes;
                    if (excess > 0 && events.Count > 1)
                    {
                        int count = events.Count;
                        var order = new int[count];
                        var sizes = new long[count];
                        for (int i = 0; i < count; i++)
                        {
                            order[i] = i;
                            var ev = events[i] as JObject;
                            sizes[i] = ev == null ? 4
                                : Encoding.UTF8.GetByteCount(
                                    ev.ToString(Formatting.Indented));
                        }
                        Array.Sort(order, delegate(int a, int b)
                        {
                            int rankA = TrimRank(
                                events[a] as JObject);
                            int rankB = TrimRank(
                                events[b] as JObject);
                            return rankA != rankB
                                ? rankA.CompareTo(rankB)
                                : a.CompareTo(b);
                        });
                        int victims = 0;
                        long removed = 0;
                        while (victims < count && removed <= excess)
                        {
                            removed += sizes[order[victims]];
                            victims++;
                        }
                        var descending = new List<int>();
                        int criticalEvicted = 0;
                        for (int i = 0; i < victims; i++)
                        {
                            descending.Add(order[i]);
                            if (IsCriticalEvent(
                                    events[order[i]] as JObject))
                                criticalEvicted++;
                        }
                        descending.Sort();
                        for (int i = descending.Count - 1;
                             i >= 0; i--)
                            events.RemoveAt(descending[i]);
                        BumpDropped(doc, "byte_cap", victims);
                        if (criticalEvicted > 0)
                            BumpDropped(doc, "critical_evicted",
                                criticalEvicted);
                        doc["droppedEvents"] = SaturatingAddInt(
                            SafeInt(doc["droppedEvents"], 0), victims);
                        doc["summary"] = Summary(events, doc);
                        serialized = doc.ToString(Formatting.Indented);
                    }
                    // Sink layer for the sendable file itself (it
                    // had none, unlike LogFileWriter): a registered
                    // secret surviving every field-level defense is
                    // redacted from the serialized document and
                    // counted, never written in clear.
                    bool sinkRedacted = false;
                    if (LogRedactor.ContainsKnownSecret(serialized))
                    {
                        serialized = LogRedactor.Redact(serialized);
                        sinkRedacted = true;
                    }
                    if (WriteDocumentLocked(serialized))
                    {
                        // Count only redactions actually written:
                        // a failed write + queued retry counted
                        // the same redaction twice.
                        if (sinkRedacted)
                            _knownSecretSinkRedactions++;
                        if (corruptRecoveries > 0)
                            _pendingCorruptRecoveries -= corruptRecoveries;
                        if (futureSchema > 0)
                        {
                            _pendingFutureSchema -= futureSchema;
                            _pendingFutureSchemaEvents -=
                                futureSchemaEvents;
                        }
                        if (orphanTmp > 0)
                            _pendingOrphanTmp -= orphanTmp;
                        if (corruptPruned > 0)
                            _pendingCorruptBackupsPruned -=
                                corruptPruned;
                        if (futurePruned > 0)
                            _pendingFutureBackupsPruned -=
                                futurePruned;
                        if (oversizedTrimmed > 0)
                            _pendingOversizedTrimmedEvents -=
                                oversizedTrimmed;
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

        /// <summary>Caller holds Gate and the cross-process mutex.
        /// Returns 0 appended, 1 deduped repeat, 2 snapshot already
        /// imported (a no-op that must not inflate dedupe counters
        /// on every self-check).</summary>
        private static int AppendEventLocked(JArray events, JObject ev)
        {
            string operation = (string)ev["operation"];
            bool snapshotImport = operation == "install_events_import" ||
                operation == "pre_managed_evidence";
            // Dedupe a repeating failure instead of flooding the file.
            JObject last = null;
            string evSeverity = NormalizeSeverity(
                SafeString(ev["severity"]));
            // Whole document (capped at MaxEvents), newest first:
            // the old last-50 window let a repeat separated by >50
            // milestones append as a brand-new failure, splitting
            // repeatCount/lastSeen across duplicate events.
            string evFp = SafeString(ev["fingerprint"]);
            for (int i = events.Count - 1; i >= 0; i--)
            {
                var candidate = events[i] as JObject;
                if (candidate == null ||
                    string.IsNullOrEmpty(evFp) ||
                    !string.Equals(
                        SafeString(candidate["fingerprint"]), evFp,
                        StringComparison.Ordinal))
                    continue;
                // Info dedupe is per-trace (audit findings excepted:
                // they recur across traces by design): stopping at
                // the last fingerprint match (another trace)
                // inserted a duplicate instead of merging into the
                // earlier same-trace event.
                if (evSeverity == "info" && !snapshotImport &&
                    ev["checkId"] == null &&
                    SafeString(candidate["traceId"]) !=
                        SafeString(ev["traceId"]))
                    continue;
                last = candidate; break;
            }
            if (last != null && snapshotImport)
            {
                // Already imported, but the repeat is real: without
                // repeatCount the dual comparator's dedupe
                // allowance stayed 0 and every export after a
                // second host's self-check disagreed forever.
                // Return 2 still: a self-check re-import must not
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
                // Extend the dedupe window: a second host
                // re-importing hours later left lastSeen at
                // the first import, so the dual comparator
                // called the repeat only-in-second forever.
                string importTs = SafeString(ev["tsUtc"]);
                if (importTs != null &&
                    (SafeString(last["lastSeenUtc"]) == null ||
                     string.CompareOrdinal(importTs,
                         SafeString(last["lastSeenUtc"])) > 0))
                {
                    last["lastSeenUtc"] = importTs;
                    last["lastRepeatUtc"] = importTs;
                }
                return 2;
            }
            bool deduped = false;
            // Info dedupes too (per-trace above): deferred
            // coalesced info batches and audit findings otherwise
            // appended as duplicates on every flush/audit.
            bool dedupeEligible = evSeverity == "error" ||
                evSeverity == "warning" || evSeverity == "fatal" ||
                evSeverity == "info" || ev["checkId"] != null;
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
                // A deferred-coalesced batch's last repeat is in
                // lastSeenUtc, later than its first tsUtc.
                DateTime evLastSeen;
                if (DateTime.TryParse(
                        SafeString(ev["lastSeenUtc"]),
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind,
                        out evLastSeen) &&
                    (!haveEvSeen ||
                     evLastSeen.ToUniversalTime() >
                         evSeen.ToUniversalTime()))
                { evSeen = evLastSeen; haveEvSeen = true; }
                // Pre-clamp occurrence time: PersistBatch clamped
                // tsUtc up to the document floor, so age from the
                // clamped stamp split repeats queued under
                // contention into duplicate events. clockSkewMs
                // (negative) recovers the original occurrence.
                if (haveEvSeen)
                    evSeen = evSeen.ToUniversalTime()
                        .AddMilliseconds(Math.Min(0,
                            SafeLong(ev["clockSkewMs"], 0)));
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
                    // A deferred-coalesced batch carries its whole
                    // repeatCount: adding 1 lost 49 repeats and
                    // dedupedEvents disagreed with repeatCount.
                    long mergedRepeats = (long)Math.Max(0,
                        SafeInt(last["repeatCount"], 1)) +
                        Math.Max(1,
                            SafeInt(ev["repeatCount"], 1));
                    last["repeatCount"] = mergedRepeats >
                        int.MaxValue ? int.MaxValue
                        : (int)mergedRepeats;
                    last["lastRepeatTraceId"] =
                        SafeString(ev["traceId"]);
                    last["lastRepeatSessionId"] =
                        SafeString(ev["sessionId"]);
                    last["lastRepeatSeq"] = SafeLong(ev["seq"], 0);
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
                    last["lastRepeatUtc"] = FormatUtc(
                        haveEvSeen ? evSeen.ToUniversalTime()
                            : seenUtc);
                    // Latest-occurrence evidence: repeatCount and
                    // lastSeen moved, but summary/detail/status/
                    // duration stayed at the FIRST occurrence, so
                    // lastFailure described a stale instance of a
                    // failure that had since changed shape.
                    last["lastSummary"] = SafeString(ev["summary"]);
                    last["lastDetail"] = SafeString(ev["detail"]);
                    last["lastStatus"] = SafeString(ev["status"]);
                    last["lastTraceId"] = SafeString(ev["traceId"]);
                    last["lastHost"] = SafeString(ev["host"]);
                    long evDuration = Math.Max(0,
                        SafeLong(ev["durationMs"], 0));
                    last["lastDurationMs"] = evDuration;
                    last["maxDurationMs"] = Math.Max(evDuration,
                        Math.Max(SafeLong(last["durationMs"], 0),
                            Math.Max(SafeLong(last["maxDurationMs"], 0),
                                SafeLong(ev["maxRepeatDurationMs"], 0))));
                    long evMaxRepeat = Math.Max(evDuration,
                        SafeLong(ev["maxRepeatDurationMs"], 0));
                    if (evMaxRepeat >
                        SafeLong(last["maxRepeatDurationMs"], 0))
                        last["maxRepeatDurationMs"] = evMaxRepeat;
                    // Repeat time: batch first + its repeat sum,
                    // or at least its slowest repeat when no sum
                    // was carried (deferred coalescing).
                    last["repeatDurationMs"] = SaturatingAdd(
                        SafeLong(last["repeatDurationMs"], 0),
                        Math.Max(SaturatingAdd(evDuration,
                            Math.Max(0,
                                SafeLong(ev["repeatDurationMs"], 0))),
                            evMaxRepeat));
                    // Skew proof: clamped repeat's original ts
                    // (tsUtc + negative clockSkewMs) must survive
                    // dedupe or the dual window rejects it.
                    long skewMs = SafeLong(ev["clockSkewMs"], 0);
                    if (skewMs < 0 && haveEvSeen)
                    {
                        DateTime originalUtc =
                            evSeen.ToUniversalTime()
                                .AddMilliseconds(skewMs);
                        DateTime priorOriginal;
                        if (!DateTime.TryParse(
                                SafeString(last[
                                    "earliestRepeatOriginalUtc"]),
                                CultureInfo.InvariantCulture,
                                DateTimeStyles.RoundtripKind,
                                out priorOriginal) ||
                            originalUtc <
                                priorOriginal.ToUniversalTime())
                            last["earliestRepeatOriginalUtc"] =
                                FormatUtc(originalUtc);
                    }
                    deduped = true;
                }
            }
            if (!deduped)
            {
                ev["lastSeenUtc"] = ev["tsUtc"];
                ev["lastSeenLocal"] = ev["tsLocal"];
                var clone = (JObject)ev.DeepClone();
                long evSeq = SafeLong(clone["seq"], 0);
                string evSession = SafeString(clone["sessionId"]);
                int insertAt = events.Count;
                if (evSeq > 0 && !string.IsNullOrEmpty(evSession))
                    for (int i = events.Count - 1; i >= 0; i--)
                    {
                        var other = events[i] as JObject;
                        if (other == null ||
                            SafeString(other["sessionId"]) != evSession)
                            continue;
                        if (SafeLong(other["seq"], 0) > evSeq)
                            insertAt = i;
                        else break;
                    }
                if (insertAt >= events.Count) events.Add(clone);
                else events.Insert(insertAt, clone);
            }
            return deduped ? 1 : 0;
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
            _pendingEventCount += copies.Count;
            while (Pending.Count > MaxPendingBatches ||
                   _pendingEventCount > MaxPendingEvents)
            {
                PendingBatch droppedBatch = Pending.Dequeue();
                _pendingEventCount -= droppedBatch.Events == null
                    ? 0 : droppedBatch.Events.Count;
                _droppedPendingBatches++;
                _droppedPendingEvents += droppedBatch.Events == null
                    ? 0 : droppedBatch.Events.Count;
                if (droppedBatch.Events != null)
                    foreach (JObject droppedEv in
                        droppedBatch.Events)
                    {
                        string sev = NormalizeSeverityAtRest(
                            SafeString(droppedEv["severity"]));
                        if (sev == "fatal") sev = "error";
                        long repeats = Math.Max(1L, Math.Min(
                            1000000L, SafeLong(
                                droppedEv["repeatCount"], 1)));
                        long count;
                        PendingDroppedBySeverity.TryGetValue(
                            sev, out count);
                        PendingDroppedBySeverity[sev] =
                            count + repeats;
                        long evCount;
                        PendingDroppedEventsBySeverity
                            .TryGetValue(sev, out evCount);
                        PendingDroppedEventsBySeverity[sev] =
                            evCount + 1;
                        string ts = SafeString(
                            droppedEv["lastSeenUtc"]) ??
                            SafeString(droppedEv["tsUtc"]);
                        string existing;
                        if (ts != null &&
                            (!PendingDroppedLastTs.TryGetValue(
                                 sev, out existing) ||
                             string.CompareOrdinal(ts,
                                 existing) > 0))
                            PendingDroppedLastTs[sev] = ts;
                    }
            }
            return true;
        }

        private static void RequeueFrontLocked(
            List<PendingBatch> batches)
        {
            var existing = new List<PendingBatch>(Pending);
            Pending.Clear();
            foreach (var b in batches) Pending.Enqueue(b);
            foreach (var b in existing) Pending.Enqueue(b);
            _pendingEventCount = 0;
            foreach (var b in Pending)
                _pendingEventCount += b.Events == null ? 0 : b.Events.Count;
        }

        private static bool FlushPendingDrain()
        {
            var taken = new List<JObject>();
            var takenBatches = new List<PendingBatch>();
            JObject takenEnvironment = null;
            try
            {
                // Drain loop: events recorded WHILE a flush was
                // persisting (deferred info from another thread)
                // used to leave FlushPending returning true with
                // evidence still only in memory -- export/shutdown
                // then claimed completeness over a pending batch.
                // Keep draining (bounded) until the queues are
                // actually empty at the end.
                for (int round = 0; round < 16; round++)
                {
                    taken.Clear();
                    takenBatches.Clear();
                    takenEnvironment = null;
                    lock (Gate)
                    {
                        // Deferred info first (oldest), then queued
                        // retries, all in ONE document rewrite
                        // instead of one per batch. Original batch
                        // boundaries are kept for requeue: merging
                        // them into one mega-batch let a poison
                        // batch block all newer evidence and let
                        // the requeue evict concurrent batches at
                        // the pending cap.
                        var deferred = new List<JObject>();
                        TakeDeferredLocked(deferred,
                            ref takenEnvironment);
                        if (deferred.Count > 0)
                            takenBatches.Add(new PendingBatch
                            {
                                Events = deferred,
                                Environment = takenEnvironment
                            });
                        foreach (PendingBatch item in Pending)
                            takenBatches.Add(item);
                        Pending.Clear();
                        foreach (PendingBatch item in takenBatches)
                        {
                            if (item.Environment != null &&
                                item.Events != null &&
                                item.Events.Count > 0 &&
                                item.Events[0]["environment"] == null)
                                item.Events[0]["environment"] =
                                    item.Environment.DeepClone();
                            if (item.Events != null)
                                taken.AddRange(item.Events);
                            if (item.Environment != null)
                                takenEnvironment = item.Environment;
                        }
                    }
                    if (taken.Count == 0)
                    {
                        // No events queued, but recovery accounting
                        // may exist only in memory (export moved a
                        // corrupt file, then close): persist it
                        // before claiming flushed.
                        if (PendingAccountingCount == 0)
                            return true;
                        return PersistBatch(
                            new List<JObject>(), null, false) &&
                            PendingAccountingCount == 0;
                    }
                    if (!PersistBatch(taken, takenEnvironment, false))
                    {
                        lock (Gate)
                            RequeueFrontLocked(takenBatches);
                        taken.Clear();
                        takenBatches.Clear();
                        return false;
                    }
                    taken.Clear();
                }
                // A producer kept refilling through every round:
                // say so honestly instead of claiming flushed.
                return PendingBatchCount == 0;
            }
            catch
            {
                // Events already taken out of the queues must not be
                // lost with the exception: requeue them for retry.
                try
                {
                    if (takenBatches.Count > 0)
                        lock (Gate)
                            RequeueFrontLocked(takenBatches);
                    else if (taken.Count > 0)
                        lock (Gate)
                            EnqueuePendingLocked(taken, takenEnvironment);
                }
                catch { }
                return false;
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
            string raw = SafeString(ev["severity"]);
            string severity = raw == "info" ? "info"
                : NormalizeSeverity(raw);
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

        /// <summary>Caller holds Gate + mutex. Bound non-event
        /// sections: a valid legacy document with a multi-MB
        /// environment/unknown top-level field made the byte cap
        /// evict EVERY event (including the just-appended
        /// critical one) and still write over cap -- the monitor
        /// then recorded nothing, forever. Oversized sections are
        /// replaced by a counted marker before events are touched.
        /// </summary>
        private static void SanitizeDocumentBloatLocked(JObject doc)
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
                    "oversizedFieldsTruncated", "recoveries",
                    "recoveriesOmittedTotal",
                    "lastRecovery", "droppedTotal",
                    "environmentByHost",
                    "trimEvictedBySeverity"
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
                var byReason = doc["droppedByReason"] as JObject;
                if (byReason != null && byReason.Count > 512)
                {
                    // Fold excess reasons into "other" (counted),
                    // Summary DeepClones this map every persist.
                    var names = new List<string>();
                    foreach (JProperty prop in byReason.Properties())
                        names.Add(prop.Name);
                    long other = SafeLong(byReason["other"], 0);
                    for (int i = 512; i < names.Count; i++)
                    {
                        // critical_evicted is a subset excluded
                        // from droppedTotal by name and
                        // deduped_repeat reconciles dedupedEvents:
                        // folding either into "other" double-
                        // counted / broke reconciliation.
                        if (names[i] == "critical_evicted" ||
                            names[i] == "deduped_repeat")
                            continue;
                        other = SaturatingAdd(other,
                            SafeLong(byReason[names[i]], 0));
                        byReason.Remove(names[i]);
                    }
                    byReason["other"] = other;
                    truncated++;
                }
                if (truncated > 0)
                {
                    doc["oversizedFieldsTruncated"] =
                        SaturatingAddInt(SafeInt(
                            doc["oversizedFieldsTruncated"], 0),
                            truncated);
                    BumpDropped(doc, "oversized_field_truncated",
                        truncated);
                }
            }
            catch { }
        }

        // Trim victim rank: oldest non-critical info first, then
        // non-critical warning, then any non-critical, then
        // critical info; critical error/fatal last.
        private static int TrimRank(JObject ev)
        {
            if (ev == null) return 0;
            // Normalized, like Summary: legacy "Error"/"err"/
            // unknown severities were ranked non-critical and
            // evicted ahead of critical info. Fatal is evicted
            // strictly after critical warning/error.
            string raw = SafeString(ev["severity"]);
            string severity = raw == "info" ? "info"
                : NormalizeSeverity(raw);
            bool critical = IsCriticalEvent(ev) ||
                severity == "error" || severity == "fatal";
            if (!critical && severity == "info") return 0;
            if (!critical && severity == "warning") return 1;
            if (!critical) return 2;
            if (severity == "info") return 3;
            if (severity == "warning") return 4;
            if (severity == "error") return 5;
            return 6; // fatal last
        }

        private static void Trim(JObject doc, long priorBytes,
            IList<JObject> appended, JObject environment)
        {
            var events = doc["events"] as JArray;
            if (events == null) return;
            int dropped = SafeInt(doc["droppedEvents"], 0);
            // Byte-cap estimate fast path: prior file bytes + twice
            // the compact size of everything appended/replaced
            // (indentation headroom) + summary slack. Only a
            // document genuinely near the cap pays exact sizing.
            long estimate = priorBytes + 65536;
            if (appended != null)
                foreach (JObject ev in appended)
                    estimate += 2L * ev.ToString(Formatting.None).Length;
            if (environment != null)
                estimate += 2L * environment.ToString(Formatting.None).Length;
            int eventExcess = Math.Max(0, events.Count - MaxEvents);
            if (eventExcess == 0 && estimate <= MaxDocumentBytes)
            {
                doc["droppedEvents"] = dropped;
                return;
            }
            // One pass over the events: victim order + exact compact
            // sizes computed ONCE. The old loop re-scanned for every
            // victim and re-serialized the whole (up to 32 MB)
            // document after every 10% batch, all under Gate + the
            // cross-process mutex on the caller's thread: a huge
            // valid legacy document took many full serializations
            // and quadratic victim scans to trim once.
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
            // Written form is indented: budget compact event bytes
            // at 85% of the cap, leaving summary/indent headroom.
            // The exact indented check in PersistBatch still binds.
            long budget = MaxDocumentBytes * 85 / 100;
            int victims = eventExcess;
            long removedBytes = 0;
            for (int i = 0; i < victims && i < count; i++)
                removedBytes += sizes[order[i]];
            while (totalEventBytes - removedBytes > budget &&
                   victims < count - 1)
            {
                removedBytes += sizes[order[victims]];
                victims++;
            }
            if (victims > 0)
            {
                var victimSet = new HashSet<int>();
                int criticalEvicted = 0;
                for (int i = 0; i < victims; i++)
                {
                    victimSet.Add(order[i]);
                    if (IsCriticalEvent(events[order[i]] as JObject))
                        criticalEvicted++;
                }
                // Remove descending so indices stay valid; the
                // caller's JArray reference remains the document's.
                var descending = new List<int>(victimSet);
                descending.Sort();
                for (int i = descending.Count - 1; i >= 0; i--)
                    events.RemoveAt(descending[i]);
                BumpDropped(doc,
                    eventExcess > 0 && victims == eventExcess
                        ? "event_cap" : "byte_cap", victims);
                if (criticalEvicted > 0)
                    BumpDropped(doc, "critical_evicted",
                        criticalEvicted);
                dropped = SaturatingAddInt(dropped, victims);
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

        // Bounded total map: distinct foreign categories/phases
        // grew durationByCategory/waitPhaseMs without limit and
        // the summary bloat evicted real events at the byte cap.
        private static void AddBoundedTotal(JObject map,
            string key, long value)
        {
            if (map[key] == null && map.Count >= 512)
                key = "other";
            map[key] = SaturatingAdd(
                SafeLong(map[key], 0), value);
        }


        private static string CanonicalHost(string host)
        {
            // Same closed set as the write path, so events
            // already on disk as MSWord/word.exe/MS Word
            // aggregate into the Word bucket in byHost
            // instead of splitting it three ways.
            string c = (host ?? "").Trim().ToLowerInvariant()
                .Replace(" ", "").Replace("-", "")
                .Replace("_", "");
            if (c.EndsWith(".exe", StringComparison.Ordinal))
                c = c.Substring(0, c.Length - 4);
            if (c == "excel" || c == "msexcel" ||
                c == "microsoftexcel")
                return "Excel";
            if (c == "word" || c == "msword" ||
                c == "microsoftword" || c == "winword")
                return "Word";
            if (c == "powerpoint" || c == "mspowerpoint" ||
                c == "microsoftpowerpoint" || c == "powerpnt")
                return "PowerPoint";
            return (host ?? "").ToLowerInvariant();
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
            long heartbeatDurationMs = 0;
            var slowest = new List<JObject>();
            JObject lastFailure = null;
            string lastFailureEffectiveUtc = null;
            int rootCausesOmitted = 0;
            var rootCauses = new JArray();
            string firstTsUtc = null, lastTsUtc = null;
            DateTime firstTsInstant = default(DateTime),
                lastTsInstant = default(DateTime);
            bool hasFirstTs = false, hasLastTs = false;
            long totalDurationMs = 0;
            int failureCount = 0;
            long failureOccurrences = 0;
            int unknownSeverityEvents = 0;
            int ambiguousCount = 0;
            int successCount = 0;
            int truncatedCount = 0;
            long repeatTotal = 0;
            int malformedEvents = 0;
            var heartbeatByTrace =
                new Dictionary<string, long>();
            // Activity emitted->displayed correlation by activityId:
            // emitted with no display particle = activity the user
            // never saw (or display proof lost); display with no
            // emission = orphan proof. Events are capped, sets are
            // bounded by the document.
            // Activity ids restart per session/host: key by
            // session+host+id or Excel's #5 matched Word's #5.
            var activityEmitted = new HashSet<string>();
            var activityShown = new HashSet<string>();
            var activityNotShown = new HashSet<string>();
            foreach (JToken token in events)
            {
                var ev = token as JObject;
                if (ev == null) { malformedEvents++; continue; }
                string rawSeverity = SafeString(ev["severity"]);
                // Legacy/hand-edited events outside the closed set
                // split bySeverity and escaped failure detection.
                // Normalize (unknown -> warning, the documented
                // rule) and count how many needed it, so the
                // correction itself is visible, not silent.
                string severity;
                if (rawSeverity == "info" || rawSeverity == "warning" ||
                    rawSeverity == "error" || rawSeverity == "fatal")
                    severity = rawSeverity;
                else
                {
                    severity = NormalizeSeverity(rawSeverity);
                    unknownSeverityEvents++;
                }
                // Case-fold aggregation keys: Excel/excel/EXCEL
                // (foreign or older docs) split byHost/byStatus/
                // byCategory/byOperation into phantom buckets
                // whose counts never reconciled with totals.
                string category = (SafeString(ev["category"]) ??
                    "unknown").ToLowerInvariant();
                string operation = (SafeString(ev["operation"]) ??
                    "unknown").ToLowerInvariant();
                string status = (SafeString(ev["status"]) ??
                    "recorded").ToLowerInvariant();
                IncrementBounded(bySeverity, severity, 512, 64);
                IncrementBounded(byCategory, category, 512, 64);
                IncrementBounded(byOperation, operation, 512, 80);
                IncrementBounded(byStatus, status, 512, 64);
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
                        string activityKey =
                            (SafeString(ev["sessionId"]) ?? "") + "|" +
                            (SafeString(ev["host"]) ?? "") + "|" +
                            activityId;
                        if (operation == "activity")
                            activityEmitted.Add(activityKey);
                        else if (status == "shown")
                            activityShown.Add(activityKey);
                        else if (status == "not_shown")
                            activityNotShown.Add(activityKey);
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
                if (string.Equals(operation, "page_setup",
                        StringComparison.OrdinalIgnoreCase))
                {
                    string prop = SafeString(ev["property"]) ??
                        RuntimeDiagnosticJournal.ExtractDetailToken(
                            evDetail, "property") ?? "unknown";
                    IncrementBounded(byPropertyStatus,
                        prop + ":" + status, 512);
                }
                string host = SafeString(ev["host"]);
                if (!string.IsNullOrEmpty(host))
                    IncrementBounded(byHost,
                        CanonicalHost(host), 64);
                string auditCategory = SafeString(ev["auditCategory"]);
                if (!string.IsNullOrEmpty(auditCategory))
                    IncrementBounded(byAuditCategory, auditCategory, 64);
                string outcome = (SafeString(ev["outcome"]) ??
                    RuntimeDiagnosticJournal.OutcomeOf(status, evDetail))
                    .ToLowerInvariant();
                if (outcome == "other" && operation != "imperfection" &&
                    (severity == "error" || severity == "fatal" ||
                     severity == "warning"))
                    outcome = "failure";
                Increment(outcomeCounts, outcome);
                if (outcome == "ambiguous") ambiguousCount++;
                else if (outcome == "success") successCount++;
                if (SafeBool(ev["truncated"]))
                    truncatedCount++;
                repeatTotal = (int)Math.Min(int.MaxValue, (long)repeatTotal + Math.Max(0, SafeInt(ev["repeatCount"], 1) - 1));
                string tsUtc = SafeString(ev["tsUtc"]);
                // Min/max by INSTANT, not ordinal string or array
                // order: foreign documents carry offset timestamps
                // (10:00+03:30 = 06:30Z) whose string sorts after
                // a later 07:00Z, so ordinal min/max reported the
                // offset string as lastTsUtc unnormalized.
                // Last includes lastSeenUtc: a deduped failure
                // repeating Friday left lastTsUtc on Monday,
                // contradicting lastFailure in the same summary.
                DateTime tsInstant = default(DateTime);
                bool hasTs = tsUtc != null &&
                    DateTime.TryParse(tsUtc,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out tsInstant);
                if (hasTs)
                {
                    tsInstant = tsInstant.ToUniversalTime();
                    if (!hasFirstTs || tsInstant < firstTsInstant)
                    {
                        firstTsInstant = tsInstant;
                        hasFirstTs = true;
                        firstTsUtc = FormatUtc(tsInstant);
                    }
                }
                string seenForLast =
                    SafeString(ev["lastSeenUtc"]) ??
                    SafeString(ev["lastRepeatUtc"]);
                DateTime seenInstant = default(DateTime);
                bool hasSeen = seenForLast != null &&
                    DateTime.TryParse(seenForLast,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out seenInstant);
                DateTime effectiveLastInstant = default(DateTime);
                bool hasEffectiveLast = false;
                if (hasSeen)
                {
                    seenInstant = seenInstant.ToUniversalTime();
                    effectiveLastInstant = seenInstant;
                    hasEffectiveLast = true;
                }
                if (hasTs && (!hasEffectiveLast ||
                    tsInstant > effectiveLastInstant))
                {
                    effectiveLastInstant = tsInstant;
                    hasEffectiveLast = true;
                }
                if (hasEffectiveLast &&
                    (!hasLastTs || effectiveLastInstant > lastTsInstant))
                {
                    lastTsInstant = effectiveLastInstant;
                    hasLastTs = true;
                    lastTsUtc = FormatUtc(effectiveLastInstant);
                }
                long duration = CapDurationMs(
                    SafeLong(ev["durationMs"], 0));
                // Deduped repeats really consumed time too: their
                // durations accumulate in repeatDurationMs; the
                // slowest repeat (maxRepeatDurationMs) is real
                // time the user waited and must not hide behind
                // a fast first occurrence.
                long repeatDuration = CapDurationMs(
                    SafeLong(ev["repeatDurationMs"], 0));
                long maxRepeat = CapDurationMs(
                    SafeLong(ev["maxRepeatDurationMs"], 0));
                long slowestDuration = Math.Max(duration,
                    Math.Max(maxRepeat, CapDurationMs(
                        SafeLong(ev["maxDurationMs"], 0))));
                // Heartbeat durations are cumulative phase
                // elapsed; summing them into totals double-
                // counted waits. Sum of per-session/trace/phase
                // maxima instead (finalized below).
                bool isHeartbeat = string.Equals(status,
                    "heartbeat",
                    StringComparison.OrdinalIgnoreCase);
                if (isHeartbeat)
                {
                    string hbPhase =
                        ExtractToken(evDetail, "phase=") ??
                        ExtractToken(evDetail, "waitingFor=") ??
                        "";
                    string hbKey = (SafeString(ev["sessionId"]) ?? "")
                        + "|" + (SafeString(ev["traceId"]) ?? "")
                        + "|" + hbPhase;
                    long hbPrev;
                    heartbeatByTrace.TryGetValue(hbKey, out hbPrev);
                    if (duration > hbPrev)
                        heartbeatByTrace[hbKey] = duration;
                }
                else
                    totalDurationMs = SaturatingAdd(
                        totalDurationMs, Math.Max(
                            SaturatingAdd(duration, repeatDuration),
                            maxRepeat));
                if (slowestDuration > 0 && !isHeartbeat)
                {
                    string catKey = CleanToken(category, 64);
                    AddBoundedTotal(durationByCategory, catKey,
                        SaturatingAdd(duration, repeatDuration));
                    slowest.Add(new JObject
                    {
                        ["operation"] = CleanToken(operation, 80),
                        ["category"] = CleanToken(category, 32),
                        ["status"] = CleanToken(status, 64),
                        ["tool"] = tool == null ? null : CleanToken(tool, 100),
                        ["capability"] = capability == null ? null
                            : CleanToken(capability, 100),
                        ["durationMs"] = slowestDuration,
                        ["tsUtc"] = tsUtc,
                        ["tsLocal"] = SafeLocalString(ev["tsLocal"])
                    });
                }
                // Wait-phase attribution: request_phase diagnostics carry
                // waitingFor=<phase> and the phase elapsed time, so the
                // summary can say where wall-clock time actually went.
                string detail = SafeString(ev["detail"]) ?? SafeString(ev["message"]) ?? "";
                string waitingFor = ExtractToken(detail, "waitingFor=");
                if (waitingFor != null)
                {
                    // Count every phase occurrence: a phase that
                    // elapsed 0 ms (or whose duration was lost) was
                    // invisible, so wait attribution silently
                    // under-reported how often we waited there.
                    string waitKey = CleanToken(waitingFor, 64);
                    AddBoundedTotal(waitPhaseCounts, waitKey,
                        Math.Max(1, SafeInt(ev["repeatCount"], 1)));
                    // Heartbeats carry CUMULATIVE phase elapsed:
                    // summing them counted a 35s wait as
                    // 10+20+30=60s. The exact phase duration
                    // arrives once, as previousElapsedMs on the
                    // transition out of the phase (below).
                    if (!isHeartbeat &&
                        ExtractToken(detail,
                            "previousElapsedMs=") == null)
                    {
                        long waitMs = SaturatingAdd(duration,
                            Math.Max(SafeLong(ev["repeatDurationMs"], 0),
                                SafeLong(ev["maxRepeatDurationMs"], 0)));
                        AddBoundedTotal(waitPhaseMs, waitKey, waitMs);
                    }
                }
                string previousPhase = ExtractToken(detail,
                    "previousPhase=");
                string previousElapsed = ExtractToken(detail,
                    "previousElapsedMs=");
                long previousMs;
                if (previousPhase != null && previousElapsed != null &&
                    long.TryParse(previousElapsed, out previousMs) &&
                    previousMs > 0)
                {
                    // Same 7-day sanity clamp as durationMs: one
                    // foreign huge value poisoned waitPhaseMs.
                    previousMs = Math.Min(
                        7L * 24 * 3600 * 1000, previousMs);
                    string previousWaitKey = CleanToken(
                        OMNIX.Core.Agent.RequestPhaseTracker
                            .WaitingFor(previousPhase), 64);
                    if (previousWaitKey != "none")
                        AddBoundedTotal(waitPhaseMs,
                            previousWaitKey, previousMs);
                }
                // Imperfections are warning-severity by design but
                // are not failures; counting them inflated
                // failureCount and could become lastFailure.
                // outcome=failure/ambiguous counts as failure even
                // at info severity (at-rest/foreign events).
                bool imperfection = operation == "diagnosis" ||
                    (operation == "imperfection" &&
                    severity != "error" && severity != "fatal");
                bool failure = !imperfection &&
                    (severity == "error" || severity == "fatal" ||
                    severity == "warning" ||
                    outcome == "failure" || outcome == "ambiguous" ||
                    RuntimeDiagnosticJournal.IsFailureStatus(status) ||
                    RuntimeDiagnosticJournal.IsFailureEvent(operation, status));
                if (failure)
                {
                    failureCount++;
                    failureOccurrences = SaturatingAdd(
                        failureOccurrences,
                        Math.Max(1, SafeInt(ev["repeatCount"], 1)));
                    var failureObj = new JObject
                    {
                        ["tsUtc"] = tsUtc,
                        ["tsLocal"] = SafeLocalString(ev["tsLocal"]),
                        // Raw token copy: a foreign seq object /
                        // host path / session string landed in
                        // the summary verbatim, unredacted.
                        ["seq"] = SafeLong(ev["seq"], 0),
                        ["sessionId"] = CleanToken(
                            SafeString(ev["sessionId"]), 80),
                        ["traceId"] = CleanToken(
                            SafeString(ev["lastTraceId"]) ??
                            SafeString(ev["traceId"]), 80),
                        ["severity"] = CleanToken(severity, 16),
                        ["category"] = CleanToken(category, 32),
                        ["operation"] = CleanToken(operation, 80),
                        ["status"] = CleanToken(
                            SafeString(ev["lastStatus"]) ?? status, 64),
                        ["summary"] = CleanText(
                            SafeString(ev["lastSummary"]) ??
                            SafeString(ev["summary"]) ?? SafeString(ev["message"]), 240),
                        ["durationMs"] = ev["lastDurationMs"] != null
                            ? Math.Max(0, SafeLong(ev["lastDurationMs"], 0))
                            : duration,
                        ["host"] = CleanToken(
                            SafeString(ev["lastHost"]) ??
                            SafeString(ev["host"]), 32),
                        ["officeVersion"] = CleanText(
                            SafeString(ev["officeVersion"]), 40),
                        ["detail"] = CleanText(
                            SafeString(ev["lastDetail"]) ?? detail, 400),
                        // Repeat evidence belongs in lastFailure
                        // itself, not only in the raw event.
                        ["repeatCount"] =
                            Math.Max(1, SafeInt(ev["repeatCount"], 1)),
                        ["fingerprint"] = CleanToken(
                            SafeString(ev["fingerprint"]), 80),
                        ["lastSeenUtc"] =
                            SafeString(ev["lastSeenUtc"]),
                        ["lastSeenLocal"] =
                            SafeString(ev["lastSeenLocal"]) ??
                            SafeString(ev["tsLocal"]),
                        ["lastRepeatSessionId"] = CleanToken(
                            SafeString(ev["lastRepeatSessionId"]), 80),
                        ["lastRepeatSeq"] =
                            SafeLong(ev["lastRepeatSeq"], 0),
                        ["lastRepeatUtc"] =
                            SafeString(ev["lastRepeatUtc"])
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
                            // Every copied field, not only
                            // evidence: a multi-MB legacy target/
                            // checkKinds object was cloned into
                            // lastFailure AND rootCauses, and the
                            // byte cap then evicted real events
                            // while the summary bloat persisted.
                            if (fieldValue.ToString(
                                    Formatting.None).Length > 4000)
                                fieldValue = new JObject
                                {
                                    ["truncatedField"] = field,
                                    ["truncatedEvidence"] = CleanText(
                                        fieldValue.ToString(Formatting.None),
                                        1000)
                                };
                            // Legacy raw string fields copied into
                            // the persisted summary: a secret-shaped
                            // provider/model/tool value must not
                            // survive there even before export.
                            if (fieldValue.Type == JTokenType.String &&
                                LogRedactor.ContainsSecretShape(
                                    (string)fieldValue))
                                fieldValue = new JValue("redacted");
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
                                entrySeverity == "fatal" ||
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
                    // Stable discriminators + volatile-stripped
                    // detail: elapsed/chars/attempt defeated root
                    // dedupe, while provider/model/tool/host/
                    // severity/errorType/checkId were excluded and
                    // distinct causes collapsed (a Word fatal
                    // vanished into an Excel warning).
                    string stableDetail = Regex.Replace(
                        CleanText(detail, 400),
                        @"\b(elapsedMs|durationMs|chars|previousElapsedMs|journalSeq|attempt|generation|activityId|stepIndex|stepCount|seq|threadId|processId)=[^;\s]+",
                        "");
                    // Host/severity/errorType/checkId discriminate:
                    // an Excel warning and a Word fatal with one
                    // detail collapsed, and the fatal vanished.
                    // causeKey is stored in the summary: raw
                    // provider/model/host values leaked through
                    // it even though the fields were redacted.
                    string causeKey = CleanToken(category, 32) + "|" +
                        CleanToken(operation, 80) + "|" +
                        CleanToken(status, 64) + "|" +
                        CleanToken(tool, 100) + "|" +
                        CleanToken(SafeString(ev["provider"]), 80) +
                        "|" +
                        CleanText(SafeString(ev["model"]), 80) + "|" +
                        CleanToken(SafeString(ev["rootCause"]), 80) +
                        "|" + severity + "|" +
                        CleanToken(SafeString(ev["lastHost"]) ??
                            SafeString(ev["host"]), 32) + "|" +
                        CleanToken(SafeString(ev["errorType"]), 80) +
                        "|" +
                        CleanToken(SafeString(ev["errorCode"]), 40) +
                        "|" + CleanToken(checkId, 80) + "|" +
                        stableDetail;
                    failureObj["causeKey"] = causeKey;
                    for (int i = rootCauses.Count - 1; i >= 0; i--)
                    {
                        var prior = (JObject)rootCauses[i];
                        string priorKey =
                            SafeString(prior["causeKey"]) ??
                            ((string)prior["category"] + "|" +
                            (string)prior["operation"] + "|" +
                            (string)prior["status"] + "|" +
                            ((string)prior["fingerprint"] ?? "") + "|" +
                            (string)prior["causeDetail"]);
                        if (priorKey == causeKey) rootCauses.RemoveAt(i);
                    }
                    // Deduped repeats keep their original tsUtc and
                    // array position; lastSeenUtc is when the failure
                    // actually last happened, so lastFailure must be
                    // chosen by effective time, not array order.
                    string effectiveUtc =
                        SafeString(ev["lastSeenUtc"]) ?? tsUtc;
                    failureObj["lastSeenUtc"] = effectiveUtc;
                    failureObj["causeDetail"] = detail;
                    rootCauses.Add(failureObj.DeepClone());
                    if (lastFailure == null ||
                        string.CompareOrdinal(effectiveUtc ?? "",
                            lastFailureEffectiveUtc ?? "") >= 0)
                    {
                        lastFailure = failureObj;
                        lastFailureEffectiveUtc = effectiveUtc;
                    }
                    // Evict the OLDEST cause by effective ts, not
                    // array order: a newest failure early in a
                    // foreign array was evicted by older ones.
                    while (rootCauses.Count > 20)
                    {
                        int oldest = 0;
                        string oldestTs = null;
                        for (int i = 0; i < rootCauses.Count; i++)
                        {
                            var entry = (JObject)rootCauses[i];
                            string entryTs =
                                SafeString(entry["lastSeenUtc"]) ??
                                SafeString(entry["tsUtc"]) ?? "";
                            if (oldestTs == null ||
                                string.CompareOrdinal(entryTs,
                                    oldestTs) < 0)
                            { oldestTs = entryTs; oldest = i; }
                        }
                        rootCauses.RemoveAt(oldest);
                        rootCausesOmitted++;
                    }
                }
            }
            slowest.Sort(delegate(JObject a, JObject b)
            {
                return SafeLong(b["durationMs"], 0)
                    .CompareTo(SafeLong(a["durationMs"], 0));
            });
            foreach (long hb in heartbeatByTrace.Values)
                heartbeatDurationMs = SaturatingAdd(
                    heartbeatDurationMs, hb);
            var slowestTop = new JArray();
            for (int i = 0; i < slowest.Count && i < 5; i++)
                slowestTop.Add(slowest[i]);
            var summary = new JObject
            {
                ["eventCount"] = events.Count,
                ["failureCount"] = failureCount,
                // Occurrences, not distinct events: a failure
                // deduped 20x is failureCount 1 but happened 20x.
                ["failureOccurrences"] = failureOccurrences,
                ["unknownSeverityEvents"] = unknownSeverityEvents,
                ["ambiguousCount"] = ambiguousCount,
                ["successCount"] = successCount,
                ["outcomeCounts"] = outcomeCounts,
                ["truncatedEvents"] = truncatedCount,
                ["repeatCountTotal"] = repeatTotal,
                ["malformedEvents"] = malformedEvents,
                ["droppedEvents"] = doc == null ? 0
                    : Math.Max(0, SafeInt(doc["droppedEvents"], 0)),
                ["droppedByReason"] = doc != null &&
                    doc["droppedByReason"] is JObject
                    ? doc["droppedByReason"].DeepClone()
                    : new JObject(),
                // Non-object droppedByReason (foreign/hand-edited
                // doc) threw here and killed the whole export.
                ["droppedCriticalEvents"] = doc != null &&
                    doc["droppedByReason"] is JObject
                    ? SafeInt(((JObject)doc["droppedByReason"])
                        ["critical_evicted"], 0)
                    : 0,
                // Floor semantics travel with the count: legacy
                // docs with corrupt recoveries but no flag still
                // report honestly.
                ["droppedEventsIsFloor"] = doc != null &&
                    (SafeBool(doc["droppedEventsIsFloor"]) ||
                     SafeBool(doc["corruptEventsLostUnknown"]) ||
                     SafeBool(doc["orphanTmpEventsLostUnknown"]) ||
                     SafeInt(doc["corruptRecoveries"], 0) > 0),
                ["droppedEventsUnknownAdditional"] = doc != null &&
                    (SafeBool(doc["droppedEventsUnknownAdditional"]) ||
                     SafeBool(doc["corruptEventsLostUnknown"]) ||
                     SafeBool(doc["orphanTmpEventsLostUnknown"]) ||
                     SafeInt(doc["corruptRecoveries"], 0) > 0),
                ["corruptEventsLostUnknown"] = doc != null &&
                    (SafeBool(doc["corruptEventsLostUnknown"]) ||
                     SafeInt(doc["corruptRecoveries"], 0) > 0),
                ["corruptRecoveries"] = doc == null ? 0
                    : SafeInt(doc["corruptRecoveries"], 0),
                ["dedupedEvents"] = doc == null ? 0
                    : Math.Max(0, SafeInt(doc["dedupedEvents"], 0)),
                ["loggerSinkFailures"] = doc == null ? 0
                    : SafeLong(
                        (doc["loggerSinkFailures"] as JObject) == null
                            ? null
                            : doc["loggerSinkFailures"]["total"], 0),
                ["mutexUnavailablePersists"] = doc == null ? 0
                    : SafeLong(doc["mutexUnavailablePersists"], 0),
                ["logWriterAppendFailures"] = doc == null ? 0
                    : SafeLong((doc["logWriterCounters"] as JObject)
                        == null ? null
                        : doc["logWriterCounters"]["appendFailures"],
                        0),
                ["logWriterSecretBlockedLines"] = doc == null ? 0
                    : SafeLong((doc["logWriterCounters"] as JObject)
                        == null ? null
                        : doc["logWriterCounters"]
                            ["secretBlockedLines"], 0),
                ["logRotationTruncations"] = doc == null ? 0
                    : SafeLong((doc["logWriterCounters"] as JObject)
                        == null ? null
                        : doc["logWriterCounters"]
                            ["rotationTruncations"], 0),
                ["logRotationFailures"] = doc == null ? 0
                    : SafeLong((doc["logWriterCounters"] as JObject)
                        == null ? null
                        : doc["logWriterCounters"]
                            ["rotationFailures"], 0),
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
                ["heartbeatDurationMs"] = heartbeatDurationMs,
                ["waitPhaseCounts"] = waitPhaseCounts,
                ["slowestEvents"] = slowestTop,
                ["slowestEventsOmitted"] =
                    Math.Max(0, slowest.Count - slowestTop.Count)
            };
            if (firstTsUtc != null) summary["firstTsUtc"] = firstTsUtc;
            if (lastTsUtc != null) summary["lastTsUtc"] = lastTsUtc;
            foreach (JToken cause in rootCauses)
                ((JObject)cause).Remove("causeDetail");
            if (lastFailure != null)
            {
                lastFailure.Remove("causeDetail");
                summary["lastFailure"] = lastFailure;
            }
            summary["recoveriesOmittedTotal"] = doc == null ? 0
                : Math.Max(0L,
                    SafeLong(doc["recoveriesOmittedTotal"], 0));
            summary["rootCauses"] = rootCauses;
            // Silent caps: omission counts like every other
            // capped summary section.
            summary["rootCausesOmitted"] = rootCausesOmitted;
            summary["slowestOmitted"] =
                Math.Max(0, slowest.Count - slowestTop.Count);
            return summary;
        }

        private static JObject ActivityCorrelation(
            HashSet<string> emitted, HashSet<string> shown,
            HashSet<string> notShown)
        {
            int matchedShown = 0, matchedNotShown = 0;
            foreach (string id in emitted)
            {
                if (shown.Contains(id)) matchedShown++;
                else if (notShown.Contains(id)) matchedNotShown++;
            }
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
                ["privacy"] = "Secrets/API keys redacted before writing and never recorded. Temporary debugging (Settings opt-out, default on): full chat user+model texts and exact user-visible error/refusal texts ARE recorded. No document content, tool arguments, custom endpoints or user-profile paths are intentionally included.",
                ["environment"] = new JObject(),
                ["droppedEvents"] = 0,
                ["droppedEventsIsFloor"] = false,
                ["droppedEventsUnknownAdditional"] = false,
                ["corruptEventsLostUnknown"] = false,
                ["droppedByReason"] = new JObject(),
                ["dedupedEvents"] = 0,
                ["summary"] = new JObject { ["eventCount"] = 0 },
                ["events"] = new JArray()
            };
        }

        private sealed class FutureSchemaException : Exception { }

        /// <summary>Wrong-typed fields in an existing document
        /// (older build, hand edit) must degrade one field, never
        /// poison every later persist: coerce the containers and
        /// counters Summary/Trim cast directly.</summary>
        private static void SanitizeDocument(JObject doc)
        {
            if (!(doc["droppedByReason"] is JObject))
                doc["droppedByReason"] = new JObject();
            if (!(doc["environment"] is JObject))
            {
                // Wrong-typed huge environment (bloat seed) is
                // truncated here, before bloat sanitize can see
                // it: count it, never silently.
                if (doc["environment"] != null &&
                    doc["environment"].ToString(
                        Formatting.None).Length > 256 * 1024)
                {
                    doc["oversizedFieldsTruncated"] =
                        SafeInt(doc["oversizedFieldsTruncated"], 0) + 1;
                    var reasons = doc["droppedByReason"] as JObject;
                    if (reasons != null)
                        reasons["oversized_field_truncated"] =
                            SafeInt(reasons[
                                "oversized_field_truncated"], 0) + 1;
                }
                doc["environment"] = new JObject();
            }
            if (!(doc["summary"] is JObject))
                doc["summary"] = new JObject();
            doc["droppedEvents"] = Math.Max(0,
                SafeInt(doc["droppedEvents"], 0));
            if (doc["oversizedFieldsTruncated"] == null)
                doc["oversizedFieldsTruncated"] = 0;
            doc["dedupedEvents"] = Math.Max(0,
                SafeInt(doc["dedupedEvents"], 0));
            doc["corruptRecoveries"] = Math.Max(0,
                SafeInt(doc["corruptRecoveries"], 0));
            var events = doc["events"] as JArray;
            if (events != null)
                for (int i = events.Count - 1; i >= 0; i--)
                    if (!(events[i] is JObject)) events.RemoveAt(i);
        }

        private static bool _futureSchemaPresent;
        private static int _orphanTmpCleaned;
        internal static int OrphanTmpCleanedCount
        { get { lock (Gate) return _orphanTmpCleaned; } }

        /// <summary>Orphan .tmp files from a crash mid-write were
        /// never accounted or cleaned; sweep stale ones (counted).</summary>
        private static void SweepOrphanTmpLocked()
        {
            try
            {
                string dir = LogsDir;
                if (!Directory.Exists(dir)) return;
                foreach (string tmp in Directory.GetFiles(dir,
                    FileName + ".*.tmp"))
                {
                    try
                    {
                        if (DateTime.UtcNow -
                            File.GetLastWriteTimeUtc(tmp) <
                            TimeSpan.FromMinutes(10)) continue;
                        File.Delete(tmp);
                        _orphanTmpCleaned++;
                    }
                    catch { }
                }
            }
            catch { }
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
                    if (ok) CacheDocLocked(doc);
                    return ok;
                }
                catch { return false; }
            }
        }

        private static JObject ReadDocument(bool recoverCorrupt)
        {
            lock (Gate)
            {
                // Export/recovery bypassed the cross-process mutex:
                // a corrupt-file move could race another host's
                // persist replace. Named mutexes are reentrant on
                // the holding thread, so PersistBatch's nested read
                // (ReadDocumentLocked direct) is unaffected.
                Mutex mutex = null;
                bool acquired = false;
                try
                {
                    try
                    {
                        mutex = new Mutex(false,
                            "Local\\OMNIX-BugMonitor-" +
                            StableHash(LogsDir));
                        try { acquired = mutex.WaitOne(750); }
                        catch (AbandonedMutexException)
                        { acquired = true; }
                    }
                    catch { mutex = null; }
                    if (mutex != null && !acquired && recoverCorrupt)
                        recoverCorrupt = false; // never move unlocked
                    return ReadDocumentLocked(recoverCorrupt);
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

        // Caller holds Gate. Only under the cross-process mutex:
        // a .tmp a live writer owns cannot exist then.
        private static void CleanupOrphanTmpLocked()
        {
            try
            {
                string dir = Path.GetDirectoryName(BugFilePath);
                if (!Directory.Exists(dir)) return;
                foreach (string tmp in Directory.GetFiles(
                    dir, FileName + ".*.tmp"))
                {
                    try { File.Delete(tmp); _pendingOrphanTmp++; }
                    catch { }
                }
            }
            catch { }
        }

        /// <summary>Streaming load of a >32 MB bug document:
        /// keeps every non-event field and the newest MaxEvents
        /// events without materializing the whole file. Throws
        /// JsonException/InvalidDataException on malformed input
        /// so the caller's corrupt classification still applies
        /// to genuinely broken files.</summary>
        private static JObject LoadOversizedDocument(string path,
            out int totalEvents)
        {
            totalEvents = 0;
            var doc = new JObject();
            var kept = new Queue<JObject>();
            using (var stream = new FileStream(path, FileMode.Open,
                       FileAccess.Read,
                       FileShare.ReadWrite | FileShare.Delete))
            using (var textReader = new StreamReader(stream,
                       Encoding.UTF8))
            using (var reader = new JsonTextReader(textReader))
            {
                if (!reader.Read() ||
                    reader.TokenType != JsonToken.StartObject)
                    throw new InvalidDataException(
                        "bug file is not an object");
                while (reader.Read())
                {
                    if (reader.TokenType == JsonToken.EndObject)
                        break;
                    if (reader.TokenType != JsonToken.PropertyName)
                        throw new InvalidDataException(
                            "bug file shape");
                    string name = (string)reader.Value;
                    if (name == "events")
                    {
                        if (!reader.Read() ||
                            reader.TokenType != JsonToken.StartArray)
                            throw new InvalidDataException(
                                "bug file events shape");
                        while (reader.Read() &&
                               reader.TokenType != JsonToken.EndArray)
                        {
                            JToken token = JToken.ReadFrom(reader);
                            totalEvents++;
                            var ev = token as JObject;
                            if (ev == null) continue;
                            kept.Enqueue(ev);
                            while (kept.Count > MaxEvents)
                                kept.Dequeue();
                        }
                    }
                    else
                    {
                        if (!reader.Read())
                            throw new InvalidDataException(
                                "bug file truncated");
                        doc[name] = JToken.ReadFrom(reader);
                    }
                }
            }
            var events = new JArray();
            foreach (JObject ev in kept) events.Add(ev);
            doc["events"] = events;
            return doc;
        }

        private static JObject ReadDocumentLocked(bool recoverCorrupt)
        {
            // Recovery MOVES the file: doing that without the
            // cross-process mutex (export path) could move a
            // document another host was mid-persist on. The named
            // mutex is re-entrant on this thread, so the persist
            // path (already holding it) is unaffected. On timeout
            // we read but never move.
            Mutex recoveryMutex = null;
            bool recoveryAcquired = false;
            if (recoverCorrupt)
            {
                try
                {
                    recoveryMutex = new Mutex(false,
                        "Local\\OMNIX-BugMonitor-" + StableHash(LogsDir));
                    try { recoveryAcquired = recoveryMutex.WaitOne(750); }
                    catch (AbandonedMutexException)
                    { recoveryAcquired = true; }
                }
                catch { recoveryMutex = null; }
            }
            try
            {
                string path = BugFilePath;
                if (!File.Exists(path)) return null;
                var info = new FileInfo(path);
                JObject doc;
                int oversizedTotalEvents = -1;
                if (info.Length > 32L * 1024 * 1024)
                {
                    // A VALID document over 32 MB (legacy/pre-cap/
                    // merged) was thrown away as "corrupt" before
                    // parsing -- including valid future-schema
                    // docs. Stream-salvage instead: schema first,
                    // newest MaxEvents events kept, exact trimmed
                    // count accounted on the next persist. The
                    // persist trim then enforces MaxDocumentBytes.
                    doc = LoadOversizedDocument(path,
                        out oversizedTotalEvents);
                }
                else
                {
                    string text;
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                               FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                        text = reader.ReadToEnd();
                    doc = JObject.Parse(text);
                }
                int schema = SafeInt(doc["schema"], -1);
                // Classify by schema first: a newer build that
                // changed the events shape is still future, not
                // corruption (it was moved to .corrupt-* and
                // exposed to corrupt pruning).
                if (schema > SchemaVersion)
                {
                    // A NEWER build's document is not corruption:
                    // preserve it whole under a future-schema name
                    // (never .corrupt-*, never silently overwritten
                    // by this older build's fresh document).
                    bool preserved = false;
                    if (recoverCorrupt && recoveryAcquired)
                    {
                        string backup = path + ".future-schema-" +
                            schema.ToString(CultureInfo.InvariantCulture) +
                            "-" + DateTime.UtcNow.ToString(
                                "yyyyMMddHHmmss",
                                CultureInfo.InvariantCulture) + "-" +
                            Guid.NewGuid().ToString("N").Substring(0, 8);
                        try
                        {
                            File.Move(path, backup);
                            _pendingFutureSchema++;
                            // Exact count: the future document
                            // parsed, so its events are known --
                            // counting 1 per file understated loss
                            // from THIS document's view.
                            _pendingFutureSchemaEvents +=
                                oversizedTotalEvents >= 0
                                    ? oversizedTotalEvents
                                    : doc["events"] is JArray
                                        ? ((JArray)doc["events"]).Count
                                        : 0;
                            PruneFutureBackups(path);
                        }
                        catch { }
                    }
                    // Preserved whole + counted, monitoring continues
                    // in a fresh document (stronger than refusing
                    // forever). If preservation was impossible, refuse
                    // to overwrite the newer history untouched.
                    _futureSchemaPresent = !preserved;
                    return null;
                }
                if (schema != SchemaVersion || !(doc["events"] is JArray) || (doc["kind"] != null && SafeString(doc["kind"]) != "omnix-bug-monitor"))
                    throw new InvalidDataException("bug file schema mismatch");
                _futureSchemaPresent = false;
                SanitizeDocument(doc);
                if (oversizedTotalEvents >
                    ((JArray)doc["events"]).Count)
                    _pendingOversizedTrimmedEvents +=
                        oversizedTotalEvents -
                        ((JArray)doc["events"]).Count;
                if (oversizedTotalEvents >= 0)
                {
                    var recovery = new JObject
                    {
                        ["reason"] = "oversized_recovered",
                        ["totalEvents"] = oversizedTotalEvents,
                        ["keptEvents"] = ((JArray)doc["events"]).Count
                    };
                    doc["lastRecovery"] = recovery;
                    // The recovery also joins the recoveries
                    // history, capped at 50: cap omission is
                    // counted, never silent (a legacy 200-record
                    // history lost 151 records in one persist
                    // with no trace). Outside droppedByReason/
                    // droppedTotal: the recovery itself is
                    // already accounted above, so counting
                    // evictions there too would double-count.
                    // No new recovery, no cap: a legacy history
                    // alone is not pruned as bloat.
                    var recoveries = doc["recoveries"] as JArray;
                    if (recoveries == null)
                    {
                        recoveries = new JArray();
                        doc["recoveries"] = recoveries;
                    }
                    var last = recoveries.Count > 0
                        ? recoveries[recoveries.Count - 1] as JObject
                        : null;
                    bool alreadyRecorded = last != null &&
                        SafeString(last["reason"]) ==
                            "oversized_recovered" &&
                        SafeLong(last["totalEvents"], -1) ==
                            oversizedTotalEvents &&
                        SafeLong(last["keptEvents"], -1) ==
                            ((JArray)doc["events"]).Count;
                    if (!alreadyRecorded)
                    {
                        recoveries.Add(recovery.DeepClone());
                        int omittedRecoveries = 0;
                        while (recoveries.Count > 50)
                        {
                            recoveries.RemoveAt(0);
                            omittedRecoveries++;
                        }
                        if (omittedRecoveries > 0)
                            doc["recoveriesOmittedTotal"] =
                                SaturatingAdd(
                                    SafeLong(
                                        doc["recoveriesOmittedTotal"],
                                        0),
                                    omittedRecoveries);
                    }
                }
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
                if (recoverCorrupt && recoveryAcquired && corrupt)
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
            finally
            {
                if (recoveryAcquired && recoveryMutex != null)
                { try { recoveryMutex.ReleaseMutex(); } catch { } }
                if (recoveryMutex != null)
                { try { recoveryMutex.Dispose(); } catch { } }
            }
        }

        // Keep only the newest few corrupt backups: each recovery used to
        // add another up-to-8MB file to the logs folder forever.
        private static int PendingCorruptRecoveries
        {
            get { lock (Gate) return _pendingCorruptRecoveries; }
        }

        private static int PendingFutureSchema
        {
            get { lock (Gate) return _pendingFutureSchema; }
        }

        private static int PendingFutureSchemaEvents
        {
            get { lock (Gate) return _pendingFutureSchemaEvents; }
        }

        private static int PendingCorruptBackupsPruned
        {
            get { lock (Gate) return _pendingCorruptBackupsPruned; }
        }

        private static int PendingFutureBackupsPruned
        {
            get { lock (Gate) return _pendingFutureBackupsPruned; }
        }

        private static int PendingOversizedTrimmedEvents
        {
            get { lock (Gate) return _pendingOversizedTrimmedEvents; }
        }

        // Recovery/prune/oversized accounting that exists only in
        // memory until the next persist stamps it into the doc.
        private static int PendingAccountingCount
        {
            get
            {
                lock (Gate)
                    return _pendingCorruptRecoveries +
                        _pendingFutureSchema + _pendingOrphanTmp +
                        _pendingCorruptBackupsPruned +
                        _pendingFutureBackupsPruned +
                        _pendingOversizedTrimmedEvents;
            }
        }

        private static string[] BackupFiles(string pattern)
        {
            try
            {
                string dir = Path.GetDirectoryName(BugFilePath);
                return Directory.Exists(dir)
                    ? Directory.GetFiles(dir, pattern)
                    : new string[0];
            }
            catch { return new string[0]; }
        }

        /// <summary>Metadata (never content) for corrupt and
        /// future-schema backups: history outside the export must
        /// at least be countable and sized in it. Future-schema
        /// backups were not counted anywhere before.</summary>
        private static JObject BackupInventory()
        {
            var entries = new JArray();
            int corrupt = 0, future = 0;
            foreach (string[] spec in new[]
            {
                new[] { "corrupt", FileName + ".corrupt-*" },
                new[] { "future_schema",
                    FileName + ".future-schema-*" }
            })
            {
                string[] files = BackupFiles(spec[1]);
                if (spec[0] == "corrupt") corrupt = files.Length;
                else future = files.Length;
                Array.Sort(files, StringComparer.Ordinal);
                foreach (string file in files)
                {
                    if (entries.Count >= 20) break;
                    try
                    {
                        var info = new FileInfo(file);
                        entries.Add(new JObject
                        {
                            ["kind"] = spec[0],
                            ["bytes"] = info.Length,
                            ["modifiedUtc"] = FormatUtc(
                                info.LastWriteTimeUtc)
                        });
                    }
                    catch { }
                }
            }
            return new JObject
            {
                ["corruptCount"] = corrupt,
                ["futureSchemaCount"] = future,
                ["includedInExport"] = false,
                ["entries"] = entries,
                ["entriesTruncated"] =
                    corrupt + future > entries.Count
            };
        }

        private static void PruneCorruptBackups(string bugFilePath)
        {
            PruneBackups(bugFilePath, ".corrupt-*", true);
        }

        private static void PruneFutureBackups(string bugFilePath)
        {
            PruneBackups(bugFilePath, ".future-schema-*", false);
        }

        // Keep only the newest few backups of each kind, and COUNT
        // every deletion: pruning used to erase the only copy of
        // older history with no trace in the document or export.
        // Future-schema backups were never pruned at all (one more
        // up-to-32MB file per downgrade cycle, forever).
        private static void PruneBackups(string bugFilePath,
            string suffix, bool corrupt)
        {
            try
            {
                string dir = Path.GetDirectoryName(bugFilePath);
                string[] backups = Directory.GetFiles(
                    dir, FileName + suffix);
                if (backups.Length <= 3) return;
                // Oldest by write time, not name: future-schema
                // names embed the schema number before the date,
                // so ordinal sort kept the wrong generations.
                Array.Sort(backups, delegate(string a, string b)
                {
                    try
                    {
                        return File.GetLastWriteTimeUtc(a)
                            .CompareTo(File.GetLastWriteTimeUtc(b));
                    }
                    catch { return string.CompareOrdinal(a, b); }
                });
                for (int i = 0; i < backups.Length - 3; i++)
                {
                    try
                    {
                        File.Delete(backups[i]);
                        lock (Gate)
                        {
                            if (corrupt)
                                _pendingCorruptBackupsPruned++;
                            else
                                _pendingFutureBackupsPruned++;
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static bool TryLastEventUtc(JArray events,
            out DateTime floorUtc)
        {
            floorUtc = DateTime.MinValue;
            if (events == null) return false;
            // Maximum, not last array element: a legacy/imported
            // document can sit out of chronological order, and a
            // deduped event's lastSeenUtc is later than its tsUtc.
            // Flooring on the tail let a new event land BEFORE an
            // earlier maximum and read backwards.
            bool found = false;
            foreach (JToken token in events)
            {
                var ev = token as JObject;
                if (ev == null) continue;
                foreach (string field in
                    new[] { "tsUtc", "lastSeenUtc" })
                {
                    DateTime parsed;
                    if (DateTime.TryParse(SafeString(ev[field]),
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.RoundtripKind, out parsed))
                    {
                        DateTime utc = parsed.ToUniversalTime();
                        if (!found || utc > floorUtc) floorUtc = utc;
                        found = true;
                    }
                }
            }
            return found;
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
                // Creation ticks join length+mtime: another host's
                // atomic replace with identical length inside one
                // mtime tick served the stale cached document and
                // its events were overwritten/lost.
                // Content hash joins the stamp: an in-place
                // rewrite (installer/hand edit) preserves inode,
                // creation time and, with padding, length+mtime —
                // the stale cached doc was served and the new
                // document silently overwritten/lost.
                string fileHash = info.Exists
                    ? HashFileLocked(path) : null;
                if (_cachedDoc != null && _cachedDocPath == path &&
                    info.Exists && info.Length == _cachedDocLength &&
                    info.LastWriteTimeUtc.Ticks == _cachedDocTicks &&
                    info.CreationTimeUtc.Ticks ==
                        _cachedDocCreationTicks &&
                    fileHash != null && fileHash == _cachedDocHash)
                    return _cachedDoc;
                long length = info.Exists ? info.Length : -1;
                long ticks = info.Exists ? info.LastWriteTimeUtc.Ticks : 0;
                long creationTicks = info.Exists
                    ? info.CreationTimeUtc.Ticks : 0;
                JObject doc = ReadDocumentLocked(true);
                if (doc == null) { ClearDocCacheLocked(); return null; }
                _cachedDoc = doc;
                _cachedDocPath = path;
                _cachedDocLength = length;
                _cachedDocTicks = ticks;
                _cachedDocCreationTicks = creationTicks;
                _cachedDocHash = fileHash;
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
                _cachedDocCreationTicks =
                    info.CreationTimeUtc.Ticks;
                _cachedDocHash = _lastWrittenDocPath == path
                    ? _lastWrittenDocHash : HashFileLocked(path);
            }
            catch { ClearDocCacheLocked(); }
        }

        private static void ClearDocCacheLocked()
        {
            _cachedDoc = null;
            _cachedDocPath = null;
            _cachedDocLength = -1;
            _cachedDocTicks = 0;
            _cachedDocCreationTicks = 0;
            _cachedDocHash = null;
        }

        private static string HashFileLocked(string path)
        {
            try
            {
                using (var stream = new FileStream(path,
                    FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                using (SHA256 sha = SHA256.Create())
                    return BitConverter.ToString(
                        sha.ComputeHash(stream))
                        .Replace("-", "").ToLowerInvariant();
            }
            catch { return null; }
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
                        using (SHA256 sha = SHA256.Create())
                            _lastWrittenDocHash = BitConverter
                                .ToString(sha.ComputeHash(bytes))
                                .Replace("-", "").ToLowerInvariant();
                        _lastWrittenDocPath = path;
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
            return ReadJsonLinesCounted(path, max, null, null);
        }

        /// <summary>ReadJsonLines plus honest cap metadata:
        /// included vs total lines seen in the tail window, and
        /// whether older lines exist before that window (count
        /// unknown). Recorded into <paramref name="meta"/>[key].</summary>
        private static JArray ReadJsonLinesCounted(string path,
            int max, JObject meta, string key)
        {
            // Rotations .3/.2/.1 (oldest first) then live file:
            // reading only the live file silently lost rotated
            // evidence from the export. Cap + truncation metadata
            // span all four files, with an explicit marker line.
            var all = new JArray();
            int totalKnown = 0;
            int malformedLines = 0;
            bool windowTruncated = false;
            bool readError = false;
            foreach (string suffix in new[] { ".3", ".2", ".1", "" })
            {
                int partTotal; bool partWindow; int partMalformed;
                bool partError;
                JArray part = ReadJsonLinesFileCounted(path + suffix,
                    max, out partTotal, out partWindow,
                    out partMalformed, out partError);
                foreach (JToken item in part) all.Add(item);
                totalKnown += partTotal;
                malformedLines += partMalformed;
                readError = readError || partError;
                windowTruncated = windowTruncated || partWindow;
            }
            var arr = new JArray();
            int omitted = Math.Max(0, all.Count - max);
            if (omitted > 0)
                arr.Add(new JObject
                {
                    ["truncatedLines"] = omitted,
                    ["note"] = "older lines omitted by export cap"
                });
            for (int i = omitted; i < all.Count; i++) arr.Add(all[i]);
            if (meta != null && key != null)
                meta[key] = TruncationMeta(
                    Math.Min(max, all.Count), totalKnown,
                    windowTruncated, 0, malformedLines, readError);
            return arr;
        }

        private static JArray ReadJsonLinesFileCounted(string path,
            int max, out int totalKnown, out bool windowTruncated,
            out int malformedLines, out bool readError)
        {
            var arr = new JArray();
            totalKnown = 0;
            windowTruncated = false;
            malformedLines = 0;
            readError = false;
            try
            {
                if (!File.Exists(path)) return arr;
                var lines = new List<string>();
                var truncatedFlags = new List<bool>();
                foreach (string suffix in new[] { ".3", ".2", ".1", "" })
                {
                    string genPath = path + suffix;
                    if (!File.Exists(genPath)) continue;
                    using (var stream = new FileStream(genPath, FileMode.Open,
                        FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete))
                    {
                    const long tail = 2L * 1024 * 1024;
                    bool partial = stream.Length > tail;
                    windowTruncated = partial;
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
                }
                totalKnown = lines.Count;
                for (int i = Math.Max(0, lines.Count - max); i < lines.Count; i++)
                {
                    try { arr.Add(RedactToken(JObject.Parse(lines[i]))); }
                    catch
                    {
                        malformedLines++;
                        arr.Add(new JObject { ["malformedLine"] = CleanText(lines[i], 500) });
                    }
                }
            }
            catch { readError = true; }
            return arr;
        }

        private static int RotatedBackupCount(string path)
        {
            int count = 0;
            try
            {
                for (int i = 1; i <= LogRedactor.KeepBackups; i++)
                    if (File.Exists(LogRedactor.BackupName(path, i)))
                        count++;
            }
            catch { }
            return count;
        }

        private static JObject TruncationMeta(int included,
            int totalKnown, bool windowTruncated)
        {
            return TruncationMeta(included, totalKnown,
                windowTruncated, 0, 0, false);
        }

        private static JObject TruncationMeta(int included,
            int totalKnown, bool windowTruncated,
            int rotatedBackups, int malformedLines,
            bool readError = false)
        {
            // Rotated generations (.1-.3) are not read into the
            // export: their existence means older evidence exists
            // outside it, so the section is truncated even when
            // the current file fits whole.
            return new JObject
            {
                ["included"] = included,
                ["totalKnown"] = totalKnown,
                ["truncated"] = included < totalKnown ||
                    windowTruncated || rotatedBackups > 0 || readError,
                ["readError"] = readError,
                ["olderLinesBeforeWindowUnknown"] = windowTruncated,
                ["rotatedBackupsNotIncluded"] = rotatedBackups,
                ["malformedLines"] = malformedLines,
                // Malformed count covers only the included
                // window; older malformed lines are not counted.
                ["malformedLinesScope"] = "included_window"
            };
        }

        private static JArray ReadLogTailCounted(string fileName,
            int maxLines, JObject meta, string key)
        {
            var arr = new JArray();
            int totalKnown = 0;
            bool windowTruncated = false;
            string tailPath = Path.Combine(LogsDir, fileName);
            bool tailReadError = false;
            try
            {
                string path = tailPath;
                var lines = new List<string>();
                foreach (string suffix in new[] { ".3", ".2", ".1" })
                {
                    string rotated = path + suffix;
                    if (!File.Exists(rotated)) continue;
                    try
                    {
                        foreach (string rotatedLine in File.ReadLines(rotated))
                            if (!string.IsNullOrWhiteSpace(rotatedLine))
                                lines.Add(CleanText(rotatedLine, 1000));
                    }
                    catch { tailReadError = true; }
                }
                if (!File.Exists(path))
                {
                    totalKnown = lines.Count;
                    for (int i = Math.Max(0, lines.Count - maxLines); i < lines.Count; i++) arr.Add(lines[i]);
                    if (meta != null && key != null)
                        meta[key] = TruncationMeta(arr.Count, totalKnown, false, 0, 0, tailReadError);
                    return arr;
                }
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                {
                    const long tail = 512L * 1024;
                    bool partial = stream.Length > tail;
                    windowTruncated = partial;
                    if (partial) stream.Seek(-tail, SeekOrigin.End);
                    var truncatedFlags = new List<bool>();
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        {
                            string line; bool first = true;
                            while ((line = reader.ReadLine()) != null)
                            {
                                if (first && partial)
                                { first = false; continue; }
                                first = false;
                                // Exact truncation: a line of
                                // exactly 1000 chars is whole, but
                                // length>=1000 counted it truncated.
                                truncatedFlags.Add(line.Length > 1000);
                                lines.Add(CleanText(line, 1000));
                            }
                        }
                    }
                }
                totalKnown = lines.Count;
                for (int i = Math.Max(0, lines.Count - maxLines); i < lines.Count; i++) arr.Add(lines[i]);
            }
            catch { tailReadError = true; }
            if (meta != null && key != null)
                meta[key] = TruncationMeta(arr.Count, totalKnown,
                    windowTruncated, RotatedBackupCount(tailPath), 0,
                    tailReadError);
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
                        compact.Contains("sessiondata") ||
                        compact.Contains("verificationcode") ||
                        compact.Contains("seedphrase") ||
                        compact.Contains("recoverycode") ||
                        compact.Contains("mnemonic") ||
                        compact.Contains("authkey") ||
                        compact.Contains("masterkey") ||
                        compact.Contains("serviceaccountkey") ||
                        compact.Contains("keyvalue") ||
                        compact.Contains("pwd");
                    bool sensitiveName = strongName ||
                        compact.Contains("cookie") ||
                        compact.Contains("token") ||
                        compact.Contains("signature") ||
                        compact.Contains("assertion") ||
                        compact == "otp" || compact == "pin" ||
                        compact == "jwt" || compact == "sid" ||
                        compact == "csrf" || compact == "xsrf" ||
                        compact == "totp" ||
                        compact.Contains("masterkey") ||
                        compact.Contains("seedphrase") ||
                        compact.Contains("mnemonic") ||
                        compact.Contains("passphrase") ||
                        compact.Contains("csrf") ||
                        compact.Contains("recoverycode") ||
                        compact.Contains("backupcode") ||
                        compact.Contains("licensekey") ||
                        compact.Contains("activationkey") ||
                        compact.Contains("authkey") ||
                        compact.Contains("sshkey") ||
                        compact.Contains("gpgkey") ||
                        compact.Contains("passcode") ||
                        compact.Contains("authcode") ||
                        compact.Contains("verificationcode") ||
                        compact.Contains("onetimecode") ||
                        compact.Contains("resetcode") ||
                        compact.Contains("jwt") ||
                        compact.Contains("signature") ||
                        compact.Contains("dsn") ||
                        compact.Contains("connectionstring") ||
                        compact == "pin" ||
                        compact == "authorization" || compact == "auth" ||
                        compact == "pwd" ||
                        (compact == "sessionid" && !(prop.Value.Type == JTokenType.String && (string)prop.Value == SessionId)) ||
                        compact == "session" || compact == "bearer" ||
                        compact == "sid" || compact == "otp" ||
                        compact == "totp" || compact == "salt" ||
                        compact == "card" ||
                        compact.Contains("cardnumber") ||
                        compact == "phone" ||
                        compact.Contains("phonenumber") ||
                        compact == "iban" || compact == "mac" ||
                        compact.Contains("macaddress") ||
                        compact == "email";
                    // Weak names (token/cookie/auth) keep numeric
                    // diagnostics: waitPhaseMs.provider_first_token
                    // is a millisecond total, and redacting it to a
                    // string broke summary consumers. Strong names
                    // (apiKey/password/...) still redact numerics.
                    // Not bare "key"/"private": ordinary diagnostic
                    // labels; real key fields match shapes above.
                    bool credentialValue =
                        prop.Value.Type != JTokenType.Null &&
                        prop.Value.Type != JTokenType.Boolean &&
                        (strongName ||
                         (prop.Value.Type != JTokenType.Integer &&
                          prop.Value.Type != JTokenType.Float));
                    string propString = prop.Value.Type == JTokenType.String
                        ? (string)prop.Value : null;
                    // Bare "key" is usually a diagnostic label
                    // ("key":"UiLanguage"); redact only long or
                    // secret-shaped values.
                    bool bareKeySecret = compact == "key" &&
                        prop.Value.Type == JTokenType.String &&
                        (propString != null && (propString.Length >= 16 ||
                         LogRedactor.ContainsSecretShape(propString)));
                    bool numericString = propString != null &&
                        propString.Length > 0 &&
                        propString.All(char.IsDigit);
                    // *Count exemption only for numeric values
                    // (incl. digit strings): a non-numeric string
                    // under apiKeyCount is a credential wearing
                    // a count name.
                    bool countValue = compact.EndsWith("count") &&
                        prop.Value.Type == JTokenType.String &&
                        Regex.IsMatch(propString ?? "",
                            @"\A[0-9]{1,18}\z");
                    // Property NAMES can be the secret/host/path.
                    string safeName = CleanText(prop.Name, 200);
                    if (copy[safeName] != null)
                        safeName = safeName + "#" + copy.Count;
                    if (bareKeySecret ||
                        (strongName && prop.Value.Type != JTokenType.Null &&
                            !countValue) ||
                        (sensitiveName && credentialValue &&
                            !numericString && !countValue))
                        copy[safeName] = "<redacted>";
                    else if ((prop.Name == "chatText" ||
                              prop.Name == "userVisibleText") &&
                             prop.Value.Type == JTokenType.String)
                        // Full chat/outcome text (temporary debugging,
                        // already secret-redacted at write time): keep
                        // it whole in the sendable report instead of
                        // the generic 8000-char string cap.
                        copy[safeName] = new JValue(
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
            // Bytes serialize as base64: an unredacted blob
            // channel in foreign/older evidence.
            if (token.Type == JTokenType.Bytes)
                return new JValue("<redacted>");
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
                // Severity/host/capability/errorCode: an Excel
                // warning and a Word fatal with one message merged
                // into the warning, losing the fatal entirely.
                SafeString(ev["severity"]) + "|" +
                SafeString(ev["host"]) + "|" +
                SafeString(ev["capability"]) + "|" +
                SafeString(ev["errorCode"]) + "|" +
                SafeString(ev["tool"]) + "|" +
                SafeString(ev["capability"]) + "|" +
                SafeString(ev["skill"]) + "|" +
                SafeString(ev["provider"]) + "|" +
                SafeString(ev["model"]) + "|" +
                SafeString(ev["rootCause"]) + "|" +
                SafeString(ev["whyNoValidAnswer"]) + "|" +
                // Stable structured identity: same operation/status
                // on a different sheet/property/target is a
                // different bug and merged into the first before.
                // (stage/phase/step are progression, not identity:
                // a repeat at a later stage is still the same bug.)
                SafeString(ev["sheet"]) + "|" +
                SafeString(ev["property"]) + "|" +
                SafeString(ev["target"]) + "|" +
                SafeString(ev["transition"]) + "|" +
                SafeString(ev["checkKind"]) + "|" +
                SafeString(ev["aspect"]) + "|" +
                SafeString(ev["surface"]) + "|" +
                SafeString(ev["errorCode"]) + "|" +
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
            // Word-boundary only: "password" contains "word" and was
            // attributed to Word; "excellent" to Excel.
            string text = " " + (message ?? "") + " ";
            foreach (string host in new[] { "Excel", "Word", "PowerPoint" })
            {
                int at = 0;
                while ((at = text.IndexOf(host, at,
                    StringComparison.OrdinalIgnoreCase)) >= 0)
                {
                    char before = text[at - 1];
                    int end = at + host.Length;
                    char after = end < text.Length ? text[end] : ' ';
                    if (!char.IsLetterOrDigit(before) &&
                        !char.IsLetterOrDigit(after))
                        return host;
                    at = end;
                }
            }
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
            // "no fatal errors" / "fatal: 0" / "isn't fatal" are
            // reassurance, not a fatal (HasFatalWord strips the
            // negations; the scan below still catches
            // fatal_error-style underscore forms).
            if (HasFatalWord(text)) return true;
            string t = System.Text.RegularExpressions.Regex.Replace(
                text ?? "",
                @"(?i)\b(no|not|never|without|isn't|aren't|wasn't|weren't|non[- ]?)\s*fatal\b",
                "");
            t = System.Text.RegularExpressions.Regex.Replace(t,
                @"(?i)\bfatal(\s+errors?)?\s*[:=]\s*(0|none|no|zero)\b", "");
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
                int e = t.IndexOf("error", at, StringComparison.Ordinal);
                if (e >= 0 && (f < 0 || e < f)) f = e;
                if (f < 0) return false;
                string before = t.Substring(0, f).TrimEnd();
                bool negated =
                    before.EndsWith("0", StringComparison.Ordinal) ||
                    before.EndsWith("no", StringComparison.Ordinal) ||
                    before.EndsWith("zero", StringComparison.Ordinal) ||
                    before.EndsWith("without", StringComparison.Ordinal) ||
                    // "never failed" / "not failed" are success
                    // (word-boundary: "cannot" must not negate).
                    before == "never" || before == "not" ||
                    before.EndsWith(" never", StringComparison.Ordinal) ||
                    before.EndsWith(" not", StringComparison.Ordinal);
                // "failed=0" / "failureCount: 0": the zero AFTER
                // the fail word also negates it; a clean summary
                // was stamped warning.
                if (!negated)
                {
                    string after = t.Substring(f + 4);
                    int i = 0;
                    while (i < after.Length &&
                           char.IsLetter(after[i])) i++;
                    while (i < after.Length &&
                           (after[i] == ' ' || after[i] == ':' ||
                            after[i] == '='))
                        i++;
                    if (i < after.Length && after[i] == '0' &&
                        (i + 1 >= after.Length ||
                         !char.IsDigit(after[i + 1])))
                        negated = true;
                }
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
            if (raw.Length > max + 16384) truncated = true;
            // Windowed redact with shrink-extension: shrinkable
            // filler pulled a boundary-straddling secret's clear
            // prefix into the kept region, where the partial
            // matched nothing.
            string redacted = LogRedactor.RemoveChars(
                Logger.RedactWindowed(raw, max,
                    LogRedactor.RedactForExport), '\0');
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
        // One crafted/huge duration must not poison totals and
        // slowest rankings forever: 7 days is beyond any real
        // Office operation this monitor times.
        internal const long MaxDurationMs = 7L * 24 * 3600 * 1000;
        internal static long CapDurationMs(long durationMs)
        {
            if (durationMs < 0) return 0;
            return durationMs > MaxDurationMs
                ? MaxDurationMs : durationMs;
        }

        private static long SaturatingAdd(long a, long b)
        {
            if (b > 0 && a > long.MaxValue - b) return long.MaxValue;
            if (b < 0 && a < long.MinValue - b) return long.MinValue;
            return a + b;
        }

        internal static string NormalizeSeverity(string severity)
        {
            string s = (severity ?? "").Trim().ToLowerInvariant();
            if (s == "info" || s == "warning" || s == "error" ||
                s == "fatal") return s;
            if (s == "warn") return "warning";
            if (s == "err") return "error";
            return "warning";
        }

        // At-rest variant (mon1107 pending-dropped ledger): an
        // unrecognised stored severity stays "unknown" instead
        // of being silently re-bucketed as warning.
        internal static string NormalizeSeverityAtRest(string severity)
        {
            string value = (severity ?? "").Trim().ToLowerInvariant();
            if (value == "warn") return "warning";
            if (value == "err") return "error";
            if (value == "info" || value == "warning" ||
                value == "error" || value == "fatal") return value;
            return "unknown";
        }

        // Type-safe readers for an existing document: valid JSON with
        // wrong-typed fields (older build, hand edit) previously
        // threw inside Summary/Trim on EVERY persist, poisoning the
        // monitor permanently instead of degrading one field.
        internal static string SafeString(JToken token)
        {
            if (token == null) return null;
            if (token.Type == JTokenType.String)
            {
                string value = (string)token;
                // Empty blocks every ?? fallback (outcome=""
                // counted unknown, tool="" hid detail tool).
                return string.IsNullOrEmpty(value) ? null : value;
            }
            // JObject.Parse converts ISO timestamps to Date tokens:
            // a String-only check silently nulled every tsUtc read
            // back from disk (chronology floor, dedupe age, summary).
            if (token.Type == JTokenType.Date)
                return FormatUtc(((DateTime)token).ToUniversalTime());
            return null;
        }

        // tsLocal read back from disk is a Date token: SafeString
        // formats it as UTC "Z", erasing the local offset in
        // every recomputed summary. Local fields keep local form.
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
            // Windowed redact with shrink-extension (same rule as
            // Logger.RedactCapped): shrinkable filler pulled a
            // boundary-straddling secret's clear prefix into the
            // kept region, where the partial matched nothing.
            string text = LogRedactor.RemoveChars(
                Logger.RedactWindowed(raw, max,
                    LogRedactor.RedactForExport), '\0');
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
            if (LogRedactor.ContainsSecretShape(value) ||
                (value != null &&
                 (value.IndexOf("://", StringComparison.Ordinal) >= 0 ||
                  // A path in a token field (foreign host=
                  // a Windows user path): charset
                  // stripping kept the final segment verbatim
                  // in summary host/byHost/causeKey.
                  value.IndexOf('\\') >= 0)))
                return "redacted";
            var sb = new StringBuilder();
            foreach (char ch in (value ?? "").Trim())
            {
                if (sb.Length >= max) break;
                if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '-' || ch == '.' || ch == ':' || ch == '+' || ch == ',' || ch == '$')
                    sb.Append(ch);
            }
            // Shape-check the STRIPPED output too: stripping
            // reassembled split secrets ("s/k-proj-...",
            // zero-width-joined) after the raw check passed.
            if (LogRedactor.ContainsSecretShape(sb.ToString()))
                return "redacted";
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
            return hash.ToString("x8", CultureInfo.InvariantCulture);
        }
}
    }
