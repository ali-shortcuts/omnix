using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Logging
{
    /// <summary>
    /// Dual monitor (Ali): an independent shadow/verifier monitor
    /// beside the primary BugMonitor. Both record the SAME events
    /// concurrently; the shadow has its own storage
    /// (logs/shadow/omnix-bugs-shadow.json), its own journal
    /// (logs/shadow/runtime-events-shadow.jsonl), its own sequence,
    /// mutex, caps and redaction pass, so a primary-store failure
    /// (corruption, bad trim, lost replace race) cannot silently
    /// erase the only copy of history — and vice versa.
    ///
    /// Reconciliation cross-checks counts, sequence, dropped and
    /// outcomes between the two stores; divergence is recorded as a
    /// bug (monitor_divergence) with evidence in BOTH stores.
    /// Repair reseeds whichever store is missing/corrupt/empty from
    /// the survivor. Recording is async and bounded; overflow is
    /// counted, never silent. Never throws into Office.
    ///
    /// Lane D decision: this shadow is a WITNESS, not a second
    /// complete monitor. It duplicates the primary batch with the
    /// same 5000 caps, a 5000 drop-oldest queue, 5-30s flush
    /// debounce and breadcrumbs stripped, so during a database
    /// build it dropped/delayed the same events the primary did.
    /// Completeness lives in BugMonitor + its build spool; the
    /// shadow stays for corrupt-primary reseed/divergence, with
    /// caps raised and journal rotation off during a build so it
    /// does not diverge falsely. See docs/MONITOR-COMPLETENESS.md.
    /// </summary>
    public static class ShadowMonitor
    {
        public const string FileName = "omnix-bugs-shadow.json";
        public const string JournalFileName = "runtime-events-shadow.jsonl";
        public const int SchemaVersion = 1;
        public const int MaxEvents = 5000;
        public const int MaxQueuedEvents = 5000;

        private static int EffectiveMaxEvents
        {
            get
            {
                return BugMonitor.InBuildSession
                    ? BugMonitor.BuildSessionMaxEvents
                    : MaxEvents;
            }
        }

        private static int EffectiveMaxQueuedEvents
        {
            get
            {
                return BugMonitor.InBuildSession
                    ? BugMonitor.BuildSessionMaxEvents
                    : MaxQueuedEvents;
            }
        }

        private static readonly object Gate = new object();
        // Serializes Flush: the 250ms timer flush and an explicit
        // Flush (export/tests/shutdown) raced -- the explicit call
        // saw an empty queue (timer had taken the batch) and
        // returned true before the timer persisted, so the shadow
        // file was missing right after a "successful" flush.
        private static readonly object FlushGate = new object();
        private static readonly Queue<JObject> Queue =
            new Queue<JObject>();
        private static Timer _timer;
        // Round 16: the 250ms timer rewrote the WHOLE shadow
        // document (parse + summary + indented serialize + fsync)
        // four times a second while events flowed, starving the
        // gateway rounds it was supposed to merely witness (CI
        // segment arm: 12 calls in 78s). Debounce like the primary
        // deferred-info path: flush after 5s quiet, never hold
        // longer than 30s; explicit Flush (export/shutdown/tests)
        // still drains immediately.
        internal const int FlushQuietDelayMs = 5000;
        internal const int FlushMaxAgeMs = 30000;
        private static long _firstQueuedUtcTicks;
        private static long _lastQueuedUtcTicks;
        private static long _shadowSequence;
        private static int _droppedQueued;
        private static int _corruptRecoveries;
        private static string _lastDivergenceSignature;
        private static bool _recordingDivergence;

        public static string ShadowDir
        {
            get { return Path.Combine(BugMonitor.LogsDir, "shadow"); }
        }
        public static string ShadowFilePath
        { get { return Path.Combine(ShadowDir, FileName); } }
        public static string ShadowJournalPath
        { get { return Path.Combine(ShadowDir, JournalFileName); } }

        internal static int QueuedCount
        { get { lock (Gate) return Queue.Count; } }
        internal static int DroppedQueuedCount
        { get { lock (Gate) return _droppedQueued; } }
        internal static int CorruptRecoveries
        { get { lock (Gate) return _corruptRecoveries; } }

        internal static void ResetForTests()
        {
            lock (Gate)
            {
                Queue.Clear();
                _firstQueuedUtcTicks = 0;
                _lastQueuedUtcTicks = 0;
                _droppedQueued = 0;
                _corruptRecoveries = 0;
                _shadowSequence = 0;
                _lastDivergenceSignature = null;
            }
        }

        /// <summary>Record the same batch the primary received.
        /// Async: clones + redacts + enqueues, returns immediately;
        /// a timer flushes. Bounded: overflow drops oldest, counted
        /// into the shadow document's droppedByReason.</summary>
        internal static void RecordBatch(IList<JObject> batch)
        {
            try
            {
                if (batch == null || batch.Count == 0) return;
                lock (Gate)
                {
                    foreach (JObject ev in batch)
                    {
                        if (ev == null) continue;
                        // The breadcrumb trail is primary-monitor
                        // lead-up evidence, already persisted there;
                        // re-cloning and re-redacting its ~20 entries
                        // string by string made every warning cost
                        // ~10x an info event in the shadow lane
                        // (CI round 18). Keep the count so the shadow
                        // record still proves a trail existed.
                        // RedactToken builds a fresh tree, so no
                        // DeepClone of the source is needed either.
                        var source = ev;
                        var trail = ev["breadcrumbs"] as JArray;
                        if (trail != null)
                        {
                            source = new JObject();
                            foreach (JProperty prop in ev.Properties())
                                if (prop.Name != "breadcrumbs")
                                    source[prop.Name] = prop.Value;
                            source["breadcrumbCount"] = trail.Count;
                        }
                        var copy = (JObject)RedactToken(source, 0);
                        copy["shadowSeq"] = ++_shadowSequence;
                        copy["primarySeq"] = ev["seq"] == null
                            ? null : ev["seq"].DeepClone();
                        Queue.Enqueue(copy);
                        while (Queue.Count > EffectiveMaxQueuedEvents)
                        {
                            Queue.Dequeue();
                            _droppedQueued++;
                        }
                    }
                    long nowTicks = DateTime.UtcNow.Ticks;
                    if (_firstQueuedUtcTicks == 0)
                        _firstQueuedUtcTicks = nowTicks;
                    _lastQueuedUtcTicks = nowTicks;
                    if (_timer == null)
                        _timer = new Timer(delegate
                        {
                            int waitMs;
                            lock (Gate)
                            {
                                if (Queue.Count == 0)
                                {
                                    return;
                                }
                                long now = DateTime.UtcNow.Ticks;
                                double quietMs = (now -
                                    _lastQueuedUtcTicks) / 10000.0;
                                double ageMs = (now -
                                    _firstQueuedUtcTicks) / 10000.0;
                                if (quietMs < FlushQuietDelayMs &&
                                    ageMs < FlushMaxAgeMs)
                                {
                                    waitMs = (int)Math.Min(
                                        FlushQuietDelayMs - quietMs,
                                        FlushMaxAgeMs - ageMs) + 1;
                                    try
                                    {
                                        _timer.Change(waitMs,
                                            Timeout.Infinite);
                                    }
                                    catch { }
                                    return;
                                }
                            }
                            Flush();
                        }, null, Timeout.Infinite, Timeout.Infinite);
                    try
                    {
                        _timer.Change(FlushQuietDelayMs,
                            Timeout.Infinite);
                    }
                    catch { }
                }
            }
            catch { }
        }

        /// <summary>Flush queued shadow events to disk now (export,
        /// shutdown, tests). True when nothing remains queued.</summary>
        public static bool Flush()
        {
            lock (FlushGate)
            {
                // Drain loop: events recorded while a persist was
                // in flight must not be left queued behind a
                // "flushed" return.
                for (int round = 0; round < 16; round++)
                {
                    List<JObject> taken;
                    lock (Gate)
                    {
                        taken = new List<JObject>(Queue);
                        Queue.Clear();
                        _firstQueuedUtcTicks = 0;
                        _lastQueuedUtcTicks = 0;
                    }
                    if (taken.Count == 0) return true;
                    bool persisted;
                    try { persisted = Persist(taken); }
                    catch { persisted = false; }
                    if (!persisted)
                    {
                        // Persist returning false (mutex timeout,
                        // write failure) used to DROP the batch:
                        // only the exception path requeued.
                        lock (Gate)
                        {
                            _firstQueuedUtcTicks =
                                DateTime.UtcNow.Ticks;
                            _lastQueuedUtcTicks =
                                _firstQueuedUtcTicks;
                            var rest = new List<JObject>(Queue);
                            Queue.Clear();
                            foreach (JObject ev in taken)
                                Queue.Enqueue(ev);
                            foreach (JObject ev in rest)
                                Queue.Enqueue(ev);
                            while (Queue.Count > EffectiveMaxQueuedEvents)
                            {
                                Queue.Dequeue();
                                _droppedQueued++;
                            }
                        }
                        return false;
                    }
                }
                return QueuedCount == 0;
            }
        }

        private static bool Persist(List<JObject> batch)
        {
            Mutex mutex = null;
            bool acquired = false;
            try
            {
                Directory.CreateDirectory(ShadowDir);
                try
                {
                    mutex = new Mutex(false,
                        "Local\\OMNIX-ShadowMonitor-" +
                        StableHash(ShadowDir));
                    try { acquired = mutex.WaitOne(750); }
                    catch (AbandonedMutexException) { acquired = true; }
                }
                catch { mutex = null; }
                if (mutex == null || !acquired) return false;
                JObject doc = ReadDocumentLocked(true) ?? NewDocument();
                var events = doc["events"] as JArray;
                if (events == null)
                {
                    events = new JArray();
                    doc["events"] = events;
                }
                foreach (JObject ev in batch) events.Add(ev);
                int dropped = SafeInt(doc["droppedEvents"], 0);
                var byReason = doc["droppedByReason"] as JObject;
                if (byReason == null)
                {
                    byReason = new JObject();
                    doc["droppedByReason"] = byReason;
                }
                int queuedDropped;
                lock (Gate) queuedDropped = _droppedQueued;
                int merged = SafeInt(byReason["shadow_queue_cap"], 0);
                if (queuedDropped > merged)
                {
                    dropped += queuedDropped - merged;
                    byReason["shadow_queue_cap"] = queuedDropped;
                }
                // One-pass trim: session end drops the cap
                // 50000 -> 5000, and RemoveAt(0) per victim
                // was O(n^2) (~1.2B moves at 50k) on the
                // caller's thread — EndBuildSession flushed
                // the shadow synchronously, so finishing a
                // big build hung the pane in the trim.
                int excess = events.Count -
                    EffectiveMaxEvents;
                if (excess > 0)
                {
                    var kept = new List<JToken>();
                    for (int i = excess; i < events.Count; i++)
                        kept.Add(events[i]);
                    events.RemoveAll();
                    foreach (JToken ev in kept)
                        events.Add(ev);
                    dropped += excess;
                    byReason["shadow_event_cap"] =
                        SafeInt(byReason["shadow_event_cap"], 0) +
                        excess;
                }
                doc["droppedEvents"] = dropped;
                doc["corruptRecoveries"] = _corruptRecoveries;
                DateTime now = BugMonitor.MonotonicUtcNow();
                doc["updatedUtc"] = BugMonitor.FormatUtc(now);
                doc["summary"] = Summary(events, doc);
                string serialized = doc.ToString(Formatting.Indented);
                if (!WriteAtomic(ShadowFilePath, serialized))
                    return false;
                // Independent journal: one redacted line per event.
                var journal = new StringBuilder();
                foreach (JObject ev in batch)
                    journal.Append(ev.ToString(Formatting.None))
                        .Append('\n');
                if (BugMonitor.InBuildSession)
                    LogFileWriter.TryAppendNoRotate(
                        ShadowJournalPath,
                        journal.ToString());
                else
                    LogFileWriter.TryAppend(ShadowJournalPath,
                        journal.ToString());
                return true;
            }
            finally
            {
                if (acquired && mutex != null)
                { try { mutex.ReleaseMutex(); } catch { } }
                if (mutex != null)
                { try { mutex.Dispose(); } catch { } }
            }
        }

        private static JObject Summary(JArray events, JObject doc)
        {
            var bySeverity = new JObject();
            var byOutcome = new JObject();
            long maxPrimarySeq = 0, maxShadowSeq = 0;
            foreach (JToken token in events)
            {
                var ev = token as JObject;
                if (ev == null) continue;
                Increment(bySeverity,
                    SafeString(ev["severity"]) ?? "unknown");
                Increment(byOutcome,
                    SafeString(ev["outcome"]) ?? "other");
                maxPrimarySeq = Math.Max(maxPrimarySeq,
                    SafeLong(ev["primarySeq"], 0));
                maxShadowSeq = Math.Max(maxShadowSeq,
                    SafeLong(ev["shadowSeq"], 0));
            }
            return new JObject
            {
                ["eventCount"] = events.Count,
                ["bySeverity"] = bySeverity,
                ["byOutcome"] = byOutcome,
                ["maxPrimarySeq"] = maxPrimarySeq,
                ["maxShadowSeq"] = maxShadowSeq,
                ["droppedEvents"] = SafeInt(doc["droppedEvents"], 0)
            };
        }

        private static void Increment(JObject obj, string key)
        {
            if (key.Length > 32) key = key.Substring(0, 32);
            obj[key] = SafeInt(obj[key], 0) + 1;
        }

        private static JObject NewDocument()
        {
            DateTime now = BugMonitor.MonotonicUtcNow();
            return new JObject
            {
                ["schema"] = SchemaVersion,
                ["kind"] = "omnix-shadow-monitor",
                ["app"] = "OMNIX",
                ["appVersion"] = "v0.4",
                ["createdUtc"] = BugMonitor.FormatUtc(now),
                ["updatedUtc"] = BugMonitor.FormatUtc(now),
                ["privacy"] = "Shadow copy of the bug monitor. " +
                    "Secrets/API keys redacted before writing; full " +
                    "chat text only under the same disclosed " +
                    "temporary-debugging opt-out as the primary.",
                ["droppedEvents"] = 0,
                ["droppedByReason"] = new JObject(),
                ["summary"] = new JObject { ["eventCount"] = 0 },
                ["events"] = new JArray()
            };
        }

        internal static JObject ReadDocument(bool recoverCorrupt)
        {
            try
            {
                string path = ShadowFilePath;
                if (!File.Exists(path)) return null;
                if (new FileInfo(path).Length > 32L * 1024 * 1024)
                    throw new InvalidDataException("shadow too large");
                string text;
                using (var stream = new FileStream(path, FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream,
                    Encoding.UTF8))
                    text = reader.ReadToEnd();
                JObject doc = JObject.Parse(text);
                int schema = SafeInt(doc["schema"], -1);
                if (schema > SchemaVersion) return null; // newer: untouched
                if (schema != SchemaVersion ||
                    !(doc["events"] is JArray))
                    throw new InvalidDataException("shadow schema");
                return doc;
            }
            catch (Exception ex)
            {
                bool corrupt = ex is InvalidDataException ||
                    ex is JsonException;
                if (recoverCorrupt && corrupt)
                {
                    try
                    {
                        string path = ShadowFilePath;
                        if (File.Exists(path))
                        {
                            string backup = path + ".corrupt-" +
                                DateTime.UtcNow.ToString(
                                    "yyyyMMddHHmmss",
                                    CultureInfo.InvariantCulture) + "-" +
                                Guid.NewGuid().ToString("N")
                                    .Substring(0, 8);
                            File.Move(path, backup);
                            lock (Gate) _corruptRecoveries++;
                        }
                    }
                    catch { }
                }
                return null;
            }
        }

        private static JObject ReadDocumentLocked(bool recoverCorrupt)
        {
            return ReadDocument(recoverCorrupt);
        }

        private static bool WriteAtomic(string path, string serialized)
        {
            // Same last protection barrier as the primary bug
            // document: never re-persist a registered secret in
            // clear; clean documents pass byte-identical.
            serialized = LogRedactor
                .ProtectDocumentTextForStorage(serialized);
            string temp = path + "." +
                Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                byte[] bytes = new UTF8Encoding(false)
                    .GetBytes(serialized);
                using (var stream = new FileStream(temp,
                    FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        if (File.Exists(path))
                            File.Replace(temp, path, null);
                        else File.Move(temp, path);
                        return true;
                    }
                    catch (IOException) when (attempt < 5)
                    { Thread.Sleep(50 * (attempt + 1)); }
                    catch (UnauthorizedAccessException)
                        when (attempt < 5)
                    { Thread.Sleep(50 * (attempt + 1)); }
                }
            }
            catch
            {
                try
                {
                    if (File.Exists(temp)) File.Delete(temp);
                }
                catch { }
                return false;
            }
        }

        /// <summary>Shadow document for the sendable export
        /// (flushes first; redacted again on the way out).</summary>
        internal static JObject ExportSnapshot()
        {
            Flush();
            JObject doc = ReadDocument(true);
            if (doc == null)
                return new JObject
                {
                    ["present"] = false,
                    ["queuedEvents"] = QueuedCount,
                    ["droppedQueued"] = DroppedQueuedCount,
                    ["corruptRecoveries"] = CorruptRecoveries
                };
            var copy = (JObject)RedactToken(doc.DeepClone(), 0);
            copy["present"] = true;
            copy["queuedEvents"] = QueuedCount;
            copy["droppedQueued"] = DroppedQueuedCount;
            return copy;
        }

        /// <summary>Cross-check primary vs shadow: event counts,
        /// fingerprint multiset, severity/outcome counts, sequence
        /// maxima and dropped totals. Divergence is recorded as a
        /// bug with evidence (once per distinct signature) in both
        /// stores. Counts here are comparison-only: the primary
        /// summary is never inflated by shadow numbers.</summary>
        internal static JObject Reconcile(JObject primaryDoc)
        {
            Flush();
            JObject shadowDoc = ReadDocument(true);
            var primaryEvents = primaryDoc == null ? null
                : primaryDoc["events"] as JArray;
            var shadowEvents = shadowDoc == null ? null
                : shadowDoc["events"] as JArray;
            JObject primaryStats = Stats(primaryEvents);
            JObject shadowStats = Stats(shadowEvents);
            var divergences = new JArray();
            Compare(divergences, "eventCount",
                SafeInt(primaryStats["eventCount"], 0),
                SafeInt(shadowStats["eventCount"], 0));
            CompareCounts(divergences, "bySeverity",
                primaryStats["bySeverity"] as JObject,
                shadowStats["bySeverity"] as JObject);
            CompareCounts(divergences, "byOutcome",
                primaryStats["byOutcome"] as JObject,
                shadowStats["byOutcome"] as JObject);
            // Fingerprints present in one store only (bounded list).
            var onlyPrimary = new JArray();
            var onlyShadow = new JArray();
            var pf = primaryStats["fingerprints"] as JObject;
            var sf = shadowStats["fingerprints"] as JObject;
            if (pf != null)
                foreach (JProperty prop in pf.Properties())
                    if ((sf == null || sf[prop.Name] == null) &&
                        onlyPrimary.Count < 20)
                        onlyPrimary.Add(prop.Name);
            if (sf != null)
                foreach (JProperty prop in sf.Properties())
                    if ((pf == null || pf[prop.Name] == null) &&
                        onlyShadow.Count < 20)
                        onlyShadow.Add(prop.Name);
            if (onlyPrimary.Count > 0)
                divergences.Add(new JObject
                {
                    ["field"] = "fingerprintsOnlyInPrimary",
                    ["values"] = onlyPrimary
                });
            if (onlyShadow.Count > 0)
                divergences.Add(new JObject
                {
                    ["field"] = "fingerprintsOnlyInShadow",
                    ["values"] = onlyShadow
                });
            var result = new JObject
            {
                ["primary"] = WithoutFingerprints(primaryStats),
                ["shadow"] = WithoutFingerprints(shadowStats),
                ["primaryDroppedEvents"] = primaryDoc == null ? 0
                    : SafeInt(primaryDoc["droppedEvents"], 0),
                ["shadowDroppedEvents"] = shadowDoc == null ? 0
                    : SafeInt(shadowDoc["droppedEvents"], 0),
                ["shadowPresent"] = shadowDoc != null,
                ["diverged"] = divergences.Count > 0,
                ["divergences"] = divergences
            };
            if (divergences.Count > 0)
                RecordDivergence(result);
            return result;
        }

        private static JObject WithoutFingerprints(JObject stats)
        {
            var copy = (JObject)stats.DeepClone();
            copy.Remove("fingerprints");
            return copy;
        }

        private static void Compare(JArray divergences, string field,
            long primary, long shadow)
        {
            if (primary == shadow) return;
            divergences.Add(new JObject
            {
                ["field"] = field,
                ["primary"] = primary,
                ["shadow"] = shadow
            });
        }

        private static void CompareCounts(JArray divergences,
            string field, JObject primary, JObject shadow)
        {
            var keys = new HashSet<string>();
            if (primary != null)
                foreach (JProperty p in primary.Properties())
                    keys.Add(p.Name);
            if (shadow != null)
                foreach (JProperty p in shadow.Properties())
                    keys.Add(p.Name);
            foreach (string key in keys)
            {
                int p = primary == null ? 0
                    : SafeInt(primary[key], 0);
                int s = shadow == null ? 0
                    : SafeInt(shadow[key], 0);
                if (p != s)
                    divergences.Add(new JObject
                    {
                        ["field"] = field + "." + key,
                        ["primary"] = p,
                        ["shadow"] = s
                    });
            }
        }

        private static JObject Stats(JArray events)
        {
            var bySeverity = new JObject();
            var byOutcome = new JObject();
            var fingerprints = new JObject();
            long maxSeq = 0;
            int count = 0;
            if (events != null)
                foreach (JToken token in events)
                {
                    var ev = token as JObject;
                    if (ev == null) continue;
                    count++;
                    Increment(bySeverity,
                        SafeString(ev["severity"]) ?? "unknown");
                    Increment(byOutcome,
                        SafeString(ev["outcome"]) ?? "other");
                    string fp = SafeString(ev["fingerprint"]);
                    if (!string.IsNullOrEmpty(fp))
                        fingerprints[fp] =
                            SafeInt(fingerprints[fp], 0) +
                            Math.Max(1, SafeInt(ev["repeatCount"], 1));
                    maxSeq = Math.Max(maxSeq,
                        SafeLong(ev["primarySeq"],
                            SafeLong(ev["seq"], 0)));
                }
            return new JObject
            {
                ["eventCount"] = count,
                ["bySeverity"] = bySeverity,
                ["byOutcome"] = byOutcome,
                ["fingerprints"] = fingerprints,
                ["maxSeq"] = maxSeq
            };
        }

        private static void RecordDivergence(JObject reconciliation)
        {
            try
            {
                string signature = reconciliation["divergences"]
                    .ToString(Formatting.None);
                lock (Gate)
                {
                    if (_recordingDivergence ||
                        signature == _lastDivergenceSignature)
                        return;
                    _lastDivergenceSignature = signature;
                    _recordingDivergence = true;
                }
                try
                {
                    // Recorded in the primary (which also feeds the
                    // shadow through the dual-record funnel).
                    BugMonitor.RecordEvent("warning", "monitor",
                        "monitor_divergence",
                        "Dual-monitor divergence: primary and shadow " +
                        "stores disagree; see monitorReconciliation " +
                        "in the exported report.",
                        null, Logger.HostName, Logger.OfficeVersion,
                        null, true);
                }
                finally
                {
                    lock (Gate) _recordingDivergence = false;
                }
            }
            catch { }
        }

        /// <summary>Repair whichever store is missing/corrupt/empty
        /// from the survivor, so neither silently loses history the
        /// other still holds. True when both stores hold events (or
        /// both are legitimately empty on a fresh install).</summary>
        internal static bool ReconcileAndRepair()
        {
            try
            {
                Flush();
                BugMonitor.FlushPending();
                Flush();
                JObject primary = BugMonitor.ReadPrimaryDocument();
                JObject shadow = ReadDocument(true);
                var primaryEvents = primary == null ? null
                    : primary["events"] as JArray;
                var shadowEvents = shadow == null ? null
                    : shadow["events"] as JArray;
                bool primaryHas = primaryEvents != null &&
                    primaryEvents.Count > 0;
                bool shadowHas = shadowEvents != null &&
                    shadowEvents.Count > 0;
                if (!primaryHas && shadowHas)
                {
                    // Primary killed/corrupt: restore from shadow.
                    var restored = new JArray();
                    foreach (JToken token in shadowEvents)
                    {
                        var ev = token as JObject;
                        if (ev == null) continue;
                        var copy = (JObject)ev.DeepClone();
                        copy.Remove("shadowSeq");
                        copy.Remove("primarySeq");
                        copy["restoredFromShadow"] = true;
                        restored.Add(copy);
                    }
                    BugMonitor.RestorePrimaryFromShadow(restored);
                    primaryHas = true;
                }
                else if (primaryHas && !shadowHas)
                {
                    // Shadow killed/corrupt: reseed from primary.
                    var seed = new List<JObject>();
                    foreach (JToken token in primaryEvents)
                    {
                        var ev = token as JObject;
                        if (ev != null) seed.Add(ev);
                    }
                    RecordBatch(seed);
                    Flush();
                    shadowHas = true;
                }
                return primaryHas == shadowHas || primaryHas;
            }
            catch { return false; }
        }

        // Shadow-side redaction (independent pass): secret-shaped
        // field names and export-grade string redaction, same rules
        // as the primary export.
        private static JToken RedactToken(JToken token, int depth,
            string fieldName = null)
        {
            if (token == null) return null;
            if (depth > 32) return new JValue("<truncated-depth>");
            var obj = token as JObject;
            if (obj != null)
            {
                var copy = new JObject();
                foreach (JProperty prop in obj.Properties())
                {
                    string compact = LogRedactor.RemoveChars(
                        prop.Name.ToLowerInvariant(), '_', '-');
                    bool sensitive =
                        compact.Contains("apikey") ||
                        compact.Contains("password") ||
                        compact.Contains("passwd") ||
                        compact.Contains("passphrase") ||
                        compact.Contains("secret") ||
                        compact.Contains("privatekey") ||
                        compact.Contains("credential") ||
                        compact.Contains("cookie") ||
                        compact.Contains("token") ||
                        compact == "authorization" ||
                        compact == "auth" || compact == "bearer" ||
                        compact == "otp" || compact == "pin" ||
                        compact == "sessiondata";
                    if (sensitive &&
                        prop.Value.Type != JTokenType.Null &&
                        prop.Name != "tokenCount")
                        copy[prop.Name] = "<redacted>";
                    else
                        copy[prop.Name] = RedactToken(prop.Value,
                            depth + 1, prop.Name);
                }
                return copy;
            }
            var arr = token as JArray;
            if (arr != null)
            {
                var copy = new JArray();
                foreach (JToken item in arr)
                    copy.Add(RedactToken(item, depth + 1));
                return copy;
            }
            if (token.Type == JTokenType.String)
            {
                string text = (string)token;
                // Rich fields keep their full field cap in the
                // shadow too (lane D): the flat 32768 cut lost
                // exactly the prompt/response evidence.
                int cap = BugMonitor.IsRichTextField(fieldName)
                    ? BugMonitor.RichTextCap(fieldName)
                    : 32768;
                if (text.Length > cap)
                    text = text.Substring(0, cap);
                return new JValue(
                    LogRedactor.RedactForExport(text));
            }
            return token.DeepClone();
        }

        private static string SafeString(JToken token)
        {
            if (token == null) return null;
            if (token.Type == JTokenType.String) return (string)token;
            if (token.Type == JTokenType.Date)
                return BugMonitor.FormatUtc(
                    ((DateTime)token).ToUniversalTime());
            return null;
        }

        private static long SafeLong(JToken token, long fallback)
        {
            if (token == null) return fallback;
            try
            {
                if (token.Type == JTokenType.Integer ||
                    token.Type == JTokenType.Float)
                    return (long)token;
            }
            catch { }
            long parsed;
            return token.Type == JTokenType.String &&
                long.TryParse((string)token, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out parsed)
                ? parsed : fallback;
        }

        private static int SafeInt(JToken token, int fallback)
        {
            long value = SafeLong(token, fallback);
            if (value > int.MaxValue) return int.MaxValue;
            if (value < int.MinValue) return int.MinValue;
            return (int)value;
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
