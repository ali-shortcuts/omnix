using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Logging
{
    /// <summary>
    /// Dual monitor (Ali requirement): an INDEPENDENT second recorder
    /// plus automatic comparison. The primary BugMonitor keeps one
    /// capped JSON document; this recorder appends every accepted
    /// event to its own append-only JSONL file
    /// (omnix-bugs-second.jsonl) through its own lock, sequence and
    /// SHA-256 hash chain, at accept time -- before deferral, dedupe,
    /// trim or document rewrite can lose it. At export/self-check the
    /// two streams are compared by event id; any disagreement
    /// (missing on either side, field mismatch, broken hash chain,
    /// dropped second-recorder lines) is recorded as a bug event in
    /// the primary monitor and the sendable export contains BOTH
    /// streams plus the comparison. Recording must never throw.
    ///
    /// Lane D decision: this recorder is an integrity WITNESS,
    /// not a second complete monitor. Each record is identity
    /// only (id/seq/severity/category/operation/status/outcome/
    /// fingerprint/host/trace + hash chain) — no prompt, response,
    /// formula or expected/actual — so it can prove the primary
    /// lost an event but can never reconstruct what happened.
    /// Completeness lives in BugMonitor + its build spool; dual
    /// stays for gap/tamper disagreement, with rotation off
    /// during a build so its own history is not deleted mid-build.
    /// See docs/MONITOR-COMPLETENESS.md.
    /// </summary>
    internal static class DualMonitor
    {
        internal const string FileName = "omnix-bugs-second.jsonl";
        internal const string DisagreementOperation =
            "dual_monitor_disagreement";

        /// <summary>Bounded excuses for only-in-second records:
        /// per-severity trim-ledger counts with their last-eviction
        /// timestamp, the pre-ledger (legacy) trim pool shared by
        /// warning/info, and deferred-info cap drops. Every excuse
        /// is counted and consumed; nothing is excused unbounded
        /// (info was excused forever, hiding real primary loss).</summary>
        internal sealed class EvictionAllowance
        {
            public long Warning;
            public string WarningLastTs;
            public long Info;
            public string InfoLastTs;
            public long Legacy;
            public long DeferredInfo;
            public string DeferredInfoLastTs;
            public long PendingError;
            public string PendingErrorLastTs;
            public long PendingWarning;
            public string PendingWarningLastTs;
            public long PendingInfo;
            public string PendingInfoLastTs;
            public long PendingAny;
            public string PendingAnyLastTs;
            // Trim-evicted error/fatal: ledgered like warning/
            // info but previously never converted to allowance.
            public long TrimError;
            public string TrimErrorLastTs;
            public EvictionAllowance Clone()
            {
                return (EvictionAllowance)MemberwiseClone();
            }
        }

        private static readonly object Gate = new object();
        private static readonly HashSet<string> SeenIds =
            new HashSet<string>(StringComparer.Ordinal);
        private static long _seq;
        private static string _lastHash = "";
        private static bool _chainLoaded;
        private static string _chainPath;
        private static int _recorded;
        private static int _dropped;
        // Drops later recovered by a flush retry of the same id
        // are not disagreement: _dropped alone forced
        // disagreement=true for the whole session even after
        // both streams agreed exactly again.
        private static int _unrecoveredDrops;
        private static readonly HashSet<string> DroppedIds =
            new HashSet<string>(StringComparer.Ordinal);
        // Unrecovered drops whose ids were evicted by the 50k
        // bound: recovery of a cleared id credits this pool,
        // else _unrecoveredDrops stuck >0 (permanent false
        // disagreement) even after both streams agreed again.
        private static int _droppedOverflow;
        // Hashes of evicted dropped ids (bounded): recovery
        // credit must match the actual id, or any ordinary
        // record after an overflow would falsely decrement.
        // 64-bit FNV, not string.GetHashCode: 200k entries in
        // a 32-bit hash space collide several times over, and
        // a colliding ordinary id then stole recovery credit.
        private static readonly HashSet<long> DroppedEvictedHashes =
            new HashSet<long>();
        private static int _seenClears;
        // File length the in-memory chain tail was adopted from.
        // Another host appending (or a rotation) changes it, which
        // forces a tail reload under the cross-process mutex
        // instead of forking the chain from a stale hash/seq.
        private static long _chainFileLength = -1;
        private static bool _tornTail;

        internal static string MutexName()
        {
            return "Local\\OMNIX-DualMonitor-" +
                StableHash(BugMonitor.LogsDir);
        }

        internal static string SecondPath
        {
            get { return Path.Combine(BugMonitor.LogsDir, FileName); }
        }

        internal static int RecordedThisSession
        {
            get { lock (Gate) return _recorded; }
        }

        internal static int DroppedThisSession
        {
            get { lock (Gate) return _dropped; }
        }

        internal static int UnrecoveredDroppedThisSession
        {
            get { lock (Gate) return _unrecoveredDrops; }
        }

        private static long IdHash(string id)
        {
            ulong hash = 14695981039346656037UL;
            foreach (char ch in id ?? "")
            {
                hash ^= ch;
                hash *= 1099511628211UL;
            }
            return (long)hash;
        }

        // Caller holds Gate.
        private static void NoteDropLocked(string id)
        {
            _dropped++;
            // Bounded like SeenIds: a mutex-timeout flood grew
            // this set for the whole session. Evicted ids move
            // to the overflow pool so their later recovery is
            // still credited exactly once.
            if (DroppedIds.Count > 50000)
            {
                foreach (string evicted in DroppedIds)
                {
                    if (DroppedEvictedHashes.Count < 200000)
                        DroppedEvictedHashes.Add(
                            IdHash(evicted));
                    else _droppedOverflow++;
                }
                DroppedIds.Clear();
            }
            if (string.IsNullOrEmpty(id))
                _unrecoveredDrops++;
            else if (DroppedIds.Add(id) &&
                !DroppedEvictedHashes.Remove(IdHash(id)))
                // Re-drop of an evicted id was already counted
                // unrecovered; counting again double-counted it.
                _unrecoveredDrops++;
        }

        /// <summary>Tests point the monitor at a temp folder; the
        /// second recorder follows the same logs dir.</summary>
        internal static void Reset()
        {
            lock (Gate)
            {
                SeenIds.Clear();
                _seq = 0;
                _lastHash = "";
                _chainLoaded = false;
                _chainPath = null;
                _recorded = 0;
                _dropped = 0;
                _unrecoveredDrops = 0;
                DroppedIds.Clear();
                _droppedOverflow = 0;
                DroppedEvictedHashes.Clear();
                _seenClears = 0;
                _chainFileLength = -1;
                _tornTail = false;
            }
        }

        private static string Field(JObject ev, string name)
        {
            JToken token = ev == null ? null : ev[name];
            if (token == null) return "";
            // JObject.Parse converts ISO timestamps to Date tokens
            // whose ToString() is culture-formatted without
            // milliseconds: hashing that at verify time against
            // the ISO string hashed at record time broke EVERY
            // chain link (hashChainBreaks = n-1, permanent false
            // disagreement) and made oldest-ts scoping compare
            // MM/DD/YYYY strings ordinally.
            if (token.Type == JTokenType.Date)
                return BugMonitor.FormatUtc(
                    ((DateTime)token).ToUniversalTime());
            if (token.Type == JTokenType.Integer ||
                token.Type == JTokenType.Float)
                return Convert.ToString(
                    ((JValue)token).Value,
                    CultureInfo.InvariantCulture);
            string text = token.ToString();
            // Date-like values in ANY hashed field (operation/
            // status/id): JObject.Parse converts them to Date
            // tokens at verify time, so record-time hashing
            // must normalize the same way or the chain breaks
            // permanently on a valid stream.
            if (text.Length > 0 &&
                System.Text.RegularExpressions.Regex.IsMatch(text,
                    @"\A\d{4}-\d{2}-\d{2}([T ]\d{2}:\d{2}(:\d{2}(\.\d+)?)?(Z|[+-]\d{2}:?\d{2})?)?\z"))
            {
                // Offset/sub-ms/naive forms hashed raw at
                // record time but normalized at verify time:
                // permanent hashChainBreaks. Naive = UTC.
                DateTime parsed;
                if (DateTime.TryParse(text,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind,
                        out parsed))
                    return BugMonitor.FormatUtc(
                        parsed.Kind == DateTimeKind.Unspecified
                            ? DateTime.SpecifyKind(parsed,
                                DateTimeKind.Utc)
                            : parsed.ToUniversalTime());
            }
            return text;
        }

        private static string StableHash(string value)
        {
            // Alias spellings of one directory (trailing slash,
            // /./, relative, extended-length prefix) must share
            // ONE cross-process mutex: different names let two
            // hosts append/fork concurrently.
            string normalized = value ?? "";
            try
            {
                if (normalized.StartsWith("\\\\?\\",
                        StringComparison.Ordinal))
                    normalized = normalized.Substring(4);
                if (normalized.Length > 0)
                    normalized = Path.GetFullPath(normalized);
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

        private static string HashOf(string prevHash, string canonical)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(
                    (prevHash ?? "") + "|" + canonical));
                var sb = new StringBuilder();
                for (int i = 0; i < hash.Length; i++)
                    sb.Append(hash[i].ToString("x2",
                        CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        private static string Canonical(JObject rec)
        {
            // Length-prefixed fields: pipe-joined canonical was
            // ambiguous (id="a|b",session="c" == id="a",
            // session="b|c"), so a field-boundary shift kept
            // the hash verifying.
            var sb = new StringBuilder();
            foreach (string name in new[]
            {
                "dualSeq", "id", "sessionId", "seq", "tsUtc",
                "severity", "category", "operation", "status",
                "outcome", "fingerprint", "host", "traceId"
            })
            {
                string value = Field(rec, name);
                sb.Append(value.Length).Append(':')
                    .Append(value).Append('|');
            }
            return sb.ToString();
        }

        private static string PipeCanonical(JObject rec)
        {
            // dualSeq is part of the authenticated record: without
            // it, renumbering 4->3 hid a dropped record from the
            // gap detector while the chain still verified.
            return Field(rec, "dualSeq") + "|" +
                Field(rec, "id") + "|" + Field(rec, "sessionId") +
                "|" + Field(rec, "seq") + "|" + Field(rec, "tsUtc") +
                "|" + Field(rec, "severity") + "|" +
                Field(rec, "category") + "|" +
                Field(rec, "operation") + "|" + Field(rec, "status") +
                "|" + Field(rec, "outcome") + "|" +
                Field(rec, "fingerprint") + "|" +
                Field(rec, "host") + "|" + Field(rec, "traceId");
        }

        // Pre-dualSeq-canonical records (written before dualSeq
        // joined the hash) verify against the legacy form only;
        // a new record renumbered after writing fails BOTH forms
        // because its hash was computed with the original dualSeq.
        private static string LegacyCanonical(JObject rec)
        {
            return Field(rec, "id") + "|" + Field(rec, "sessionId") +
                "|" + Field(rec, "seq") + "|" + Field(rec, "tsUtc") +
                "|" + Field(rec, "severity") + "|" +
                Field(rec, "category") + "|" +
                Field(rec, "operation") + "|" + Field(rec, "status") +
                "|" + Field(rec, "outcome") + "|" +
                Field(rec, "fingerprint") + "|" +
                Field(rec, "host") + "|" + Field(rec, "traceId");
        }

        // 2=canonical, 1=pipe, 0=legacy, -1=none. Pipe/legacy
        // acceptance was not era-gated: renumbering a legacy
        // record or shifting a pipe field boundary verified
        // forever, hiding exactly the gap canonical stopped.
        private static int HashForm(JObject rec)
        {
            string hash = Field(rec, "hash");
            string prev = Field(rec, "prevHash");
            if (hash == HashOf(prev, Canonical(rec))) return 2;
            if (hash == HashOf(prev, PipeCanonical(rec))) return 1;
            if (hash == HashOf(prev, LegacyCanonical(rec)))
                return 0;
            return -1;
        }

        private static bool HashVerifies(JObject rec)
        {
            return HashForm(rec) >= 0;
        }

        /// <summary>Caller does NOT hold BugMonitor.Gate ordering
        /// assumptions; this recorder has its own lock and file.
        /// Duplicate ids (flush retries of the same batch) record
        /// once.</summary>
        internal static void Record(JObject ev)
        {
            if (ev == null) return;
            string id = "";
            try
            {
                id = Field(ev, "id");
                if (id.Length == 0) return;
                if (Field(ev, "operation") == DisagreementOperation)
                    return;
                lock (Gate)
                {
                    string path = SecondPath;
                    // Cross-process: seq/hash allocation + append
                    // must be one critical section, or Excel+Word
                    // both fork from the same tail hash with the
                    // same dualSeq. The log writer's own mutex is
                    // taken inside TryAppend, after allocation --
                    // too late. On timeout the record is counted
                    // dropped (visible disagreement), never
                    // appended unlocked into a forked chain.
                    Mutex mutex = null;
                    bool acquired = false;
                    try
                    {
                        try
                        {
                            mutex = new Mutex(false, MutexName());
                            try { acquired = mutex.WaitOne(750); }
                            catch (AbandonedMutexException)
                            { acquired = true; }
                        }
                        catch
                        {
                            // Mutex creation/wait failure must
                            // NOT fall through to an unlocked
                            // append: two hosts then fork the
                            // chain from the same tail. Count
                            // dropped like the timeout path.
                            if (mutex != null)
                                try { mutex.Dispose(); }
                                catch { }
                            NoteDropLocked(id);
                            return;
                        }
                        if (!acquired)
                        { NoteDropLocked(id); return; }
                        long lengthNow = -1;
                        try
                        {
                            var info = new FileInfo(path);
                            if (info.Exists) lengthNow = info.Length;
                        }
                        catch { }
                        // Length alone does not prove the tail
                        // is ours: a same-length replacement
                        // (rotation+append, restore) kept the
                        // stale hash/seq and forked. Verify the
                        // actual tail hash when length matches.
                        bool tailMismatch = _chainLoaded &&
                            _chainPath == path &&
                            lengthNow == _chainFileLength &&
                            lengthNow > 0 &&
                            CurrentTailHash(path) != _lastHash;
                        // Longer replacement (restore/padded
                        // stream ending at a lower seq): growth
                        // was assumed append, so stale seq/Seen
                        // forked the new stream with a permanent
                        // gap and ate retries of vanished ids.
                        // A real append by another host ends at
                        // a HIGHER seq than ours.
                        bool replacedLonger = false;
                        if (_chainLoaded &&
                            _chainPath == path &&
                            lengthNow > _chainFileLength &&
                            _chainFileLength > 0 &&
                            _lastHash.Length > 0)
                        {
                            string tailHash; long tailSeq;
                            CurrentTail(path, out tailHash,
                                out tailSeq);
                            replacedLonger =
                                tailHash.Length > 0 &&
                                tailHash != _lastHash &&
                                tailSeq > 0 &&
                                tailSeq <= _seq;
                        }
                        // Pure rotation by another host shrinks
                        // the current file but the history lives
                        // in .1: clearing SeenIds there made a
                        // flush retry duplicate an already
                        // recorded event. Rotation is proven by
                        // .1's tail hash == our last hash.
                        bool rotated = _chainLoaded &&
                            _chainPath == path &&
                            lengthNow < _chainFileLength &&
                            _lastHash.Length > 0 &&
                            CurrentTailHash(path + ".1") ==
                                _lastHash;
                        if (!_chainLoaded || _chainPath != path ||
                            lengthNow != _chainFileLength ||
                            tailMismatch || replacedLonger)
                        {
                            if (_chainLoaded &&
                                (_chainPath != path || tailMismatch ||
                                 replacedLonger ||
                                 (lengthNow < _chainFileLength &&
                                  !rotated)))
                            {
                                // New/replaced/shrunk stream:
                                // seq/seen from the vanished
                                // history forked this one and
                                // stale SeenIds silently ate
                                // flush retries of lost records.
                                _seq = 0;
                                SeenIds.Clear();
                            }
                            LoadChainTailLocked(path);
                            _chainLoaded = true;
                            _chainPath = path;
                        }
                        if (SeenIds.Contains(id)) return;
                        long evSeq;
                        if (!long.TryParse(Field(ev, "seq"),
                                NumberStyles.Integer,
                                CultureInfo.InvariantCulture,
                                out evSeq))
                            evSeq = 0;
                        if (_seq >= 1000000000000L)
                        {
                            // Adversarial/corrupt tail seq:
                            // ++ wrapped to long.MinValue and
                            // every later record was invalid.
                            NoteDropLocked(id);
                            return;
                        }
                        var rec = new JObject
                        {
                        ["dualSeq"] = ++_seq,
                        ["id"] = id,
                        ["sessionId"] = Field(ev, "sessionId"),
                        ["seq"] = evSeq,
                        ["tsUtc"] = Field(ev, "tsUtc"),
                        ["severity"] = Field(ev, "severity"),
                        ["category"] = Field(ev, "category"),
                        ["operation"] = Field(ev, "operation"),
                        ["status"] = Field(ev, "status"),
                        ["outcome"] = Field(ev, "outcome"),
                        ["fingerprint"] = Field(ev, "fingerprint"),
                        ["host"] = Field(ev, "host"),
                        ["traceId"] = Field(ev, "traceId"),
                        ["prevHash"] = _lastHash,
                        ["hashV"] = 2
                    };
                        rec["hash"] = HashOf(_lastHash, Canonical(rec));
                        // A torn tail (crash mid-append) has no
                        // trailing newline: terminate it first or
                        // this record concatenates onto the partial
                        // line and is malformed/lost too.
                        string line = (_tornTail
                                ? Environment.NewLine : "") +
                            rec.ToString(Formatting.None) +
                            Environment.NewLine;
                        if (line.Length > 200000)
                        {
                            // Writer truncates >262144 chars yet
                            // returns success: counting this
                            // recorded/Seen/hash left a line not
                            // intact in the file. Drop honestly.
                            NoteDropLocked(id);
                            if (_seq == (long)rec["dualSeq"])
                                _seq--;
                            return;
                        }
                        if (BugMonitor.InBuildSession
                            ? LogFileWriter
                                .TryAppendStructuredNoRotate(
                                    path, line)
                            : LogFileWriter
                                .TryAppendStructured(path, line))
                        {
                            _lastHash = (string)rec["hash"];
                            _tornTail = false;
                            _recorded++;
                            try
                            {
                                var after = new FileInfo(path);
                                _chainFileLength = after.Exists
                                    ? after.Length : -1;
                            }
                            catch { _chainFileLength = -1; }
                            if (SeenIds.Count > 50000)
                            {
                                // Bounded memory; a cleared id may
                                // re-record on flush retry and the
                                // comparator counts duplicates
                                // honestly (now as disagreement).
                                SeenIds.Clear();
                                _seenClears++;
                            }
                            SeenIds.Add(id);
                            if (DroppedIds.Remove(id))
                            {
                                if (_unrecoveredDrops > 0)
                                    _unrecoveredDrops--;
                            }
                            else if (DroppedEvictedHashes.Remove(
                                    IdHash(id)) &&
                                _unrecoveredDrops > 0)
                                // Id evicted by the 50k bound
                                // before its retry landed.
                                _unrecoveredDrops--;
                            // Overflow ids are unknown: crediting
                            // ANY ordinary record hid a real
                            // unrecovered drop. It stays counted
                            // until its exact id is proven.
                        }
                        else
                        {
                            NoteDropLocked(id);
                            // Roll the seq back: append failure
                            // under the cross-process mutex means
                            // no other host consumed it, and the
                            // writer rolls back its own partial
                            // bytes. Keeping it consumed left a
                            // permanent dualSeq gap even after a
                            // successful retry recovered the drop.
                            if (_seq == (long)rec["dualSeq"])
                                _seq--;
                            _chainFileLength = -1;
                        }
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
                }
            }
            catch
            {
                lock (Gate) NoteDropLocked(id);
            }
        }

        // Last parseable record's hash in the current file
        // (bounded tail read), or "" when none/unreadable.
        private static string CurrentTailHash(string path)
        {
            string hash; long seq;
            CurrentTail(path, out hash, out seq);
            return hash;
        }

        // Lines in an expanding tail window: a single record
        // line longer than the window (foreign/corrupt fields,
        // >256KB) contained no newline, so the last line was
        // unparseable, tail hash read as "" and every Record
        // cleared SeenIds / forked seq. Expand until the
        // window contains a newline (last line complete) or
        // covers the file (bounded 16MB).
        private static List<string> ReadTailLines(
            FileStream stream)
        {
            return ReadTailLines(stream, 256L * 1024);
        }

        private static List<string> ReadTailLines(
            FileStream stream, long initialTail)
        {
            long tail = initialTail;
            while (true)
            {
                long start = stream.Length > tail
                    ? stream.Length - tail : 0;
                stream.Seek(start, SeekOrigin.Begin);
                var lines = new List<string>();
                using (var reader = new StreamReader(stream,
                    Encoding.UTF8, true, 4096, true))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (line.Trim().Length > 0)
                            lines.Add(line);
                    }
                }
                // ReadLine at EOF without newline also returns
                // a line; completeness needs a newline inside
                // the window before the last line, i.e. at
                // least the partial first segment terminated.
                // >=3 segments: first may be partial and last
                // torn, leaving one complete line between.
                if (start == 0 || lines.Count >= 3 ||
                    tail >= 16L * 1024 * 1024)
                    return lines;
                tail *= 4;
            }
        }

        private static void CurrentTail(string path,
            out string hash, out long seq)
        {
            hash = ""; seq = 0;
            try
            {
                using (var stream = new FileStream(path,
                    FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                {
                    // Per-record tail verification (every journal
                    // event, every gateway round): start with a
                    // 16KB window instead of 256KB -- the expand
                    // loop still grows x4 until the last line is
                    // provably complete, so the verified hash/seq
                    // are identical, but a grown dual log no
                    // longer re-reads a quarter megabyte per
                    // event. LoadChainTailLocked keeps 256KB:
                    // it also seeds SeenIds from the tail.
                    List<string> lines =
                        ReadTailLines(stream, 16L * 1024);
                    string last = lines.Count > 0
                        ? lines[lines.Count - 1] : null;
                    if (last == null) return;
                    JObject rec = JObject.Parse(last);
                    hash = Field(rec, "hash");
                    long parsed;
                    if (long.TryParse(Field(rec, "dualSeq"),
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture,
                            out parsed))
                        seq = parsed;
                }
            }
            catch { hash = ""; seq = 0; }
        }

        /// <summary>Continue the hash chain across sessions: adopt
        /// the last record's hash/seq from the existing file tail.</summary>
        private static void LoadChainTailLocked(string path)
        {
            LoadChainTailLocked(path, true);
        }

        private static void LoadChainTailLocked(string path,
            bool allowBackup)
        {
            _lastHash = "";
            _tornTail = false;
            _chainFileLength = -1;
            try
            {
                // Missing/empty current must still fall through
                // to the backup-segment adoption below: returning
                // here restarted the chain after rotation/deletion.
                if (!File.Exists(path)) throw new FileNotFoundException();
                using (var stream = new FileStream(path, FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                {
                    _chainFileLength = stream.Length;
                    if (stream.Length == 0)
                        throw new InvalidDataException("empty");
                    // Unterminated final line = torn append.
                    stream.Seek(-1, SeekOrigin.End);
                    _tornTail = stream.ReadByte() != '\n';
                    var lines = ReadTailLines(stream);
                    // Scan backwards for the last PARSEABLE record:
                    // parsing only the final line meant one torn
                    // tail reset hash to "" and restarted dualSeq
                    // at 1, forking the chain permanently.
                    // Seed seen ids from the tail: duplicate
                    // protection was process-local, so a restart
                    // retry appended a second copy.
                    foreach (string tailLine in lines)
                    {
                        try
                        {
                            JObject tailRec =
                                JObject.Parse(tailLine);
                            string seenId = Field(tailRec, "id");
                            // Foreign-session ids only: a
                            // same-session id may be a legitimately
                            // new event after a sequence reset
                            // reuses session+seq (mon0137 torn
                            // tail), so seeding it would dedupe
                            // real events away.
                            if (seenId.Length > 0 &&
                                Field(tailRec, "sessionId") !=
                                    BugMonitor.CurrentSessionId &&
                                SeenIds.Count <= 50000)
                                SeenIds.Add(seenId);
                        }
                        catch { }
                    }
                    for (int i = lines.Count - 1; i >= 0; i--)
                    {
                        JObject rec;
                        try { rec = JObject.Parse(lines[i]); }
                        catch { continue; }
                        _lastHash = Field(rec, "hash");
                        long seq;
                        if (long.TryParse(Field(rec, "dualSeq"),
                                NumberStyles.Integer,
                                CultureInfo.InvariantCulture,
                                out seq) && seq > _seq &&
                            seq <= 1000000000000L)
                            _seq = seq;
                        break;
                    }
                }
            }
            catch
            {
                _lastHash = "";
                if (!allowBackup) _chainFileLength = -1;
            }
            // Chain head is the MAX-dualSeq tail across current
            // and backups, not the first hash found: .1 seq5
            // beside .2 seq9 (rotation crash/restore) or a
            // restarted current seq1 beside .1 seq100 both
            // forked dualSeq permanently under first-hash wins.
            if (allowBackup)
            {
                long keepLength = _chainFileLength;
                bool keepTorn = _tornTail;
                string bestHash = _lastHash;
                long bestSeq = _seq;
                foreach (string suffix in new[] { ".1", ".2", ".3" })
                {
                    long seqBefore = _seq;
                    _lastHash = "";
                    LoadChainTailLocked(path + suffix, false);
                    if (_lastHash.Length > 0 &&
                        (_seq > bestSeq ||
                         (bestHash.Length == 0 && _seq == bestSeq)))
                    {
                        bestHash = _lastHash;
                        bestSeq = _seq;
                    }
                    _seq = Math.Max(seqBefore, bestSeq);
                }
                _lastHash = bestHash;
                _seq = bestSeq;
                _chainFileLength = keepLength;
                _tornTail = keepTorn;
            }
        }

        private sealed class SegmentRaw
        {
            public string Suffix;
            public bool Partial;
            public bool Unterminated;
            public bool PartialFirstLineComplete;
            public string HeadTs;
            public bool Unreadable;
            public List<string> Lines = new List<string>();
        }

        // Raw segment read only (caller holds the snapshot mutex):
        // parsing up to 4x4MB JSONL under the mutex blocked the
        // other host's Record past its 750ms wait, so exporting
        // CAUSED the drops it then reported. Parse after release.
        private static List<SegmentRaw> ReadSecondRaw(
            out bool present, out bool windowTruncated,
            out int missingMiddleSegments)
        {
            present = false; windowTruncated = false;
            missingMiddleSegments = 0;
            var segments = new List<SegmentRaw>();
            foreach (string suffix in new[] { ".3", ".2", ".1", "" })
            {
                string path = SecondPath + suffix;
                try
                {
                    if (!File.Exists(path)) continue;
                    present = true;
                    var segment = new SegmentRaw { Suffix = suffix };
                    using (var stream = new FileStream(path,
                        FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete))
                    {
                        if (stream.Length > 0)
                        {
                            stream.Seek(-1, SeekOrigin.End);
                            segment.Unterminated =
                                stream.ReadByte() != '\n';
                        }
                        // Rotation fires past 5MB and one append
                        // adds at most 262144 chars: a 4MB tail
                        // left a ~1MB unread hole in EVERY
                        // rotated segment. Read past the cap so
                        // a normally rotated segment is whole;
                        // holes remain only for foreign files.
                        const long tail = LogRedactor.MaxLogBytes +
                            512L * 1024;
                        segment.Partial = stream.Length > tail;
                        if (segment.Partial)
                        {
                            windowTruncated = true;
                            // Head timestamp bounds the unread
                            // hole: rotation at >5MB vs a 4MB
                            // tail read leaves ~1MB unread in
                            // EVERY rotated segment, and primary
                            // events inside that hole were called
                            // only-in-primary forever.
                            stream.Seek(0, SeekOrigin.Begin);
                            using (var headReader = new StreamReader(
                                stream, Encoding.UTF8, true, 4096,
                                true))
                            {
                                string headLine = headReader.ReadLine();
                                try
                                {
                                    segment.HeadTs = headLine == null
                                        ? null : Field(
                                            JObject.Parse(headLine),
                                            "tsUtc");
                                }
                                catch { segment.HeadTs = null; }
                            }
                            // Seek landing exactly on a line
                            // boundary: first line is complete,
                            // discarding it lost a real record.
                            stream.Seek(-tail - 1, SeekOrigin.End);
                            segment.PartialFirstLineComplete =
                                stream.ReadByte() == '\n';
                        }
                        else stream.Seek(0, SeekOrigin.Begin);
                        using (var reader = new StreamReader(stream,
                            Encoding.UTF8))
                        {
                            string line; bool first = true;
                            while ((line = reader.ReadLine()) != null)
                            {
                                if (first && segment.Partial &&
                                    !segment.PartialFirstLineComplete)
                                { first = false; continue; }
                                first = false;
                                if (line.Trim().Length > 0)
                                    segment.Lines.Add(line);
                            }
                        }
                    }
                    segments.Add(segment);
                }
                catch
                {
                    // A momentary AV/indexer lock synthesized
                    // one fake malformed line (loss count was
                    // fiction: 10 or 10,000 records alike) and
                    // recorded a permanent disagreement.
                    segments.Add(new SegmentRaw
                    {
                        Suffix = suffix,
                        Unreadable = true
                    });
                }
            }
            // A gap in the suffix sequence (.3+.1 without .2,
            // .2+current without .1) is a lost segment:
            // sequential rotation cannot produce it, and the
            // partial-segment suppressions hid it entirely.
            var presentSuffixes = new HashSet<string>(
                StringComparer.Ordinal);
            foreach (SegmentRaw segment in segments)
                presentSuffixes.Add(segment.Suffix);
            string[] order = { ".3", ".2", ".1", "" };
            for (int i = 1; i < order.Length - 1; i++)
            {
                if (presentSuffixes.Contains(order[i])) continue;
                bool older = false, newer = false;
                for (int j = 0; j < i; j++)
                    if (presentSuffixes.Contains(order[j]))
                        older = true;
                for (int j = i + 1; j < order.Length; j++)
                    if (presentSuffixes.Contains(order[j]))
                        newer = true;
                if (older && newer) missingMiddleSegments++;
            }
            return segments;
        }

        private static List<JObject> ParseSecondStream(
            List<SegmentRaw> segments,
            out int malformed, out int chainBreaks,
            out int incompleteTailLines,
            out List<string[]> holes, out long seqGapsInRuns,
            out int unreadableSegments)
        {
            malformed = 0; chainBreaks = 0;
            unreadableSegments = 0;
            foreach (SegmentRaw seg in segments)
                if (seg.Unreadable) unreadableSegments++;
            incompleteTailLines = 0; seqGapsInRuns = 0;
            holes = new List<string[]>();
            var rows = new List<JObject>();
            // Hash->dualSeq across every segment: a record
            // whose prevHash links to a backup-segment tail
            // (max-seq adoption appended into a restarted
            // current) is a healed fork, not a chain break.
            var hashSeq = new Dictionary<string, long>(
                StringComparer.Ordinal);
            foreach (SegmentRaw seg in segments)
                foreach (string rawLine in seg.Lines)
                {
                    try
                    {
                        JObject r = JObject.Parse(rawLine);
                        string h = Field(r, "hash");
                        long q;
                        if (h.Length > 0 &&
                            long.TryParse(Field(r, "dualSeq"),
                                NumberStyles.Integer,
                                CultureInfo.InvariantCulture,
                                out q) && q > 0 &&
                            !hashSeq.ContainsKey(h))
                            hashSeq[h] = q;
                    }
                    catch { }
                }
            string prevSegmentHash = null;
            bool seenCanonicalHash = false;
            long prevSegmentLastSeq = -1;
            string prevSegmentLastTs = null;
            foreach (SegmentRaw segment in segments)
            {
                string prevHash = null;
                string firstTs = null;
                string lastTs = null;
                var segmentSeqs = new HashSet<long>();
                long segmentMinSeq = long.MaxValue;
                long segmentMaxSeq = 0;
                long segmentFirstSeq = -1, segmentLastSeq = -1;
                long prevRecSeq = -1;
                long excusedGap = 0;
                for (int i = 0; i < segment.Lines.Count; i++)
                {
                    JObject rec;
                    try { rec = JObject.Parse(segment.Lines[i]); }
                    catch
                    {
                        // Any segment: rotation moves a torn
                        // tail into .1/.2/.3 unchanged, and the
                        // verdict flipped to permanent
                        // disagreement purely because rotation
                        // had happened. An unterminated final
                        // line is a torn append wherever it sits.
                        string trimmed =
                            segment.Lines[i].Trim();
                        // Healed torn tail: Record terminated
                        // the partial line and appended after
                        // it, so it sits mid-segment with a
                        // trailing newline -- still a torn
                        // append (JSON prefix, no closing
                        // brace), not malformed corruption.
                        bool tornPrefix =
                            trimmed.StartsWith("{") &&
                            !trimmed.EndsWith("}");
                        // Mid-file torn excuse only when the
                        // successor links to the last parseable
                        // predecessor (healed tail); otherwise
                        // corrupt records vanished silently.
                        bool healedTorn = false;
                        if (tornPrefix &&
                            i < segment.Lines.Count - 1)
                        {
                            for (int j = i + 1;
                                j < segment.Lines.Count; j++)
                            {
                                try
                                {
                                    JObject next = JObject.Parse(
                                        segment.Lines[j]);
                                    healedTorn =
                                        Field(next, "prevHash") ==
                                        (prevHash ?? "");
                                    break;
                                }
                                catch { }
                            }
                        }
                        if ((segment.Unterminated &&
                                i == segment.Lines.Count - 1) ||
                            (tornPrefix &&
                             (i == segment.Lines.Count - 1 ||
                              healedTorn)))
                            incompleteTailLines++;
                        else malformed++;
                        continue;
                    }
                    // Chain restart after deletion/truncation:
                    // dualSeq>1 with empty prevHash proves lost
                    // history (a genuine first record is seq 1;
                    // a rotated segment head carries prevHash).
                    long recSeq;
                    bool hasSeq = long.TryParse(
                        Field(rec, "dualSeq"),
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out recSeq);
                    string recPrev = Field(rec, "prevHash");
                    long linkedSeq;
                    bool backupHeal = hasSeq &&
                        recPrev.Length > 0 &&
                        hashSeq.TryGetValue(recPrev,
                            out linkedSeq) &&
                        linkedSeq == recSeq - 1;
                    int hashForm = HashForm(rec);
                    if (hashForm == 2) seenCanonicalHash = true;
                    if (hasSeq && recSeq > 1 &&
                        recPrev.Length == 0)
                        chainBreaks++;
                    else if (hashForm < 0 ||
                        (hashForm < 2 && seenCanonicalHash) ||
                        (rec["hashV"] != null &&
                         Field(rec, "hashV") == "2" &&
                         hashForm != 2))
                        chainBreaks++;
                    else if (prevHash == null &&
                        prevSegmentHash != null &&
                        !segment.Partial &&
                        recPrev != prevSegmentHash &&
                        // Genesis head of a restarted current
                        // beside a backup is not a break.
                        !(hasSeq && recSeq == 1 &&
                          recPrev.Length == 0) &&
                        !backupHeal)
                        chainBreaks++;
                    else if (prevHash != null &&
                        recPrev != prevHash && !backupHeal)
                        chainBreaks++;
                    if (backupHeal && prevRecSeq > 0 &&
                        recSeq > prevRecSeq + 1)
                        excusedGap += recSeq - prevRecSeq - 1;
                    if (hasSeq && recSeq > 0)
                        prevRecSeq = recSeq;
                    prevHash = Field(rec, "hash");
                    string recTs = Field(rec, "tsUtc");
                    if (recTs.Length > 0)
                    {
                        if (firstTs == null) firstTs = recTs;
                        lastTs = recTs;
                    }
                    long ds;
                    if (long.TryParse(Field(rec, "dualSeq"),
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out ds) &&
                        ds > 0)
                    {
                        if (segmentFirstSeq < 0) segmentFirstSeq = ds;
                        segmentLastSeq = ds;
                        segmentSeqs.Add(ds);
                        if (ds < segmentMinSeq) segmentMinSeq = ds;
                        if (ds > segmentMaxSeq) segmentMaxSeq = ds;
                    }
                    rows.Add(rec);
                }
                if (segment.Partial && firstTs != null)
                    // Unknown head ts is bounded below by the
                    // previous segment's last ts, not -infinity:
                    // an unbounded hole scoped out real losses
                    // from earlier fully-read segments.
                    holes.Add(new[]
                    {
                        segment.HeadTs ??
                            prevSegmentLastTs ?? "", firstTs
                    });
                // Gaps INSIDE a contiguous read run are real even
                // when another segment truncated (the old global
                // suppression hid them); a jump INTO a partial
                // segment is explained by its unread head.
                if (segmentSeqs.Count > 0)
                    seqGapsInRuns += Math.Max(0,
                        (segmentMaxSeq - segmentMinSeq
                            + 1) - segmentSeqs.Count -
                        excusedGap);
                if (prevSegmentLastSeq > 0 && segmentFirstSeq > 0 &&
                    !segment.Partial &&
                    segmentFirstSeq > prevSegmentLastSeq + 1)
                    seqGapsInRuns += segmentFirstSeq -
                        prevSegmentLastSeq - 1;
                if (segmentLastSeq > 0)
                    prevSegmentLastSeq = segmentLastSeq;
                if (prevHash != null)
                    prevSegmentHash = prevHash;
                if (lastTs != null)
                    prevSegmentLastTs = lastTs;
            }
            return rows;
        }

        // Ordinal string compare breaks at format boundaries:
        // "...00Z" vs "...00.000Z" vs offset forms of the same
        // instant order differently, scoping/excusing wrongly.
        // Allowance lastTs values arrive raw from the document.
        private static int TsCompare(string a, string b)
        {
            DateTime da, db;
            bool oka = DateTime.TryParse(a,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out da);
            bool okb = DateTime.TryParse(b,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out db);
            if (oka && okb)
            {
                if (da.Kind == DateTimeKind.Unspecified)
                    da = DateTime.SpecifyKind(da,
                        DateTimeKind.Utc);
                if (db.Kind == DateTimeKind.Unspecified)
                    db = DateTime.SpecifyKind(db,
                        DateTimeKind.Utc);
                return da.ToUniversalTime().Ticks.CompareTo(
                    db.ToUniversalTime().Ticks);
            }
            return string.CompareOrdinal(a ?? "", b ?? "");
        }

        private static void DedupeWindow(JObject ev,
            out long startTicks, out long endTicks)
        {
            // Unparseable primary ts = invalid window (start>end),
            // never an unbounded excuse for lost repeats.
            startTicks = long.MaxValue;
            endTicks = long.MinValue;
            DateTime ts;
            if (DateTime.TryParse(Field(ev, "tsUtc"),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out ts))
            {
                startTicks = ts.ToUniversalTime().Ticks -
                    TimeSpan.FromMinutes(2).Ticks;
                endTicks = ts.ToUniversalTime().Ticks +
                    TimeSpan.FromMinutes(10).Ticks;
            }
            // Clock-skewed deduped repeat: its original ts
            // (before floor clamp) widens the window start.
            DateTime origTs;
            if (DateTime.TryParse(
                    Field(ev, "earliestRepeatOriginalUtc"),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out origTs))
                startTicks = Math.Min(startTicks,
                    origTs.ToUniversalTime().Ticks -
                    TimeSpan.FromMinutes(2).Ticks);
            string last = Field(ev, "lastRepeatUtc");
            if (last.Length == 0) last = Field(ev, "lastSeenUtc");
            if (last.Length == 0) last = Field(ev, "tsUtc");
            DateTime lastTs;
            if (DateTime.TryParse(last,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out lastTs))
                endTicks = lastTs.ToUniversalTime().Ticks +
                    TimeSpan.FromMinutes(10).Ticks;
        }

        private static bool ConsumeDedupeWindow(
            List<long[]> windows, string secondTs)
        {
            DateTime ts;
            if (!DateTime.TryParse(secondTs,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out ts))
                return false;
            long ticks = ts.ToUniversalTime().Ticks;
            // Earliest-ending window first: greedy list order let
            // a wide window steal a repeat a narrow window needed,
            // false-disagreeing a valid assignment.
            long[] best = null;
            foreach (long[] window in windows)
            {
                if (window[2] <= 0) continue;
                if (ticks < window[0] || ticks > window[1])
                    continue;
                if (best == null || window[1] < best[1])
                    best = window;
            }
            if (best == null) return false;
            best[2]--;
            return true;
        }

        /// <summary>Compare primary document events against the
        /// second stream. Returns the export section (both streams'
        /// evidence + comparison); disagreement is explicit.</summary>
        /// <summary>Compare, and if the verdict is disagreement,
        /// re-read the primary once and compare again before the
        /// caller records a permanent disagreement event. With
        /// Excel+Word open, the other host can append to the
        /// second stream (dual records BEFORE primary persist)
        /// between the caller's primary read and this comparison;
        /// that in-flight event is not a disagreement. A verdict
        /// that survives a fresh primary read is.</summary>
        internal static JObject CompareDualStable(
            JArray primaryEvents, Func<JArray> rereadPrimary,
            out JArray usedPrimary,
            long evictedWarningAllowance = 0,
            string evictedWarningLastTs = null)
        {
            return CompareDualStable(primaryEvents, rereadPrimary,
                out usedPrimary, new EvictionAllowance
                {
                    Warning = evictedWarningAllowance,
                    WarningLastTs = evictedWarningLastTs
                }, null);
        }

        internal static JObject CompareDualStable(
            JArray primaryEvents, Func<JArray> rereadPrimary,
            out JArray usedPrimary, EvictionAllowance allowance,
            Func<EvictionAllowance> rereadAllowance)
        {
            usedPrimary = primaryEvents;
            List<JObject> onlySecondAll;
            JObject dual = CompareAndExport(primaryEvents,
                allowance, out onlySecondAll);
            var comparison = dual["comparison"] as JObject;
            bool disagreement = comparison != null &&
                comparison["disagreement"] != null &&
                comparison["disagreement"].Type ==
                    JTokenType.Boolean &&
                (bool)comparison["disagreement"];
            if (!disagreement || rereadPrimary == null)
                return dual;
            JArray fresh = null;
            try { fresh = rereadPrimary(); } catch { }
            if (fresh == null)
            {
                // Uncoordinated snapshot + failed re-read: the
                // verdict is inconclusive, not a permanent bug.
                if (IsSnapshotTransient(dual) && comparison != null)
                    comparison["transientSnapshotCount"] = 1;
                return dual;
            }
            // Allowance must describe the SAME document generation
            // as the fresh events: another host may have trimmed
            // warnings and updated the ledger between reads, and
            // the stale allowance false-disagreed them.
            EvictionAllowance freshAllowance = allowance;
            if (rereadAllowance != null)
            {
                try
                {
                    EvictionAllowance provided = rereadAllowance();
                    if (provided != null) freshAllowance = provided;
                }
                catch { }
            }
            JObject second = CompareAndExport(fresh,
                freshAllowance, out onlySecondAll);
            var secondComparison = second["comparison"] as JObject;
            bool stillDisagrees = secondComparison != null &&
                secondComparison["disagreement"] != null &&
                secondComparison["disagreement"].Type ==
                    JTokenType.Boolean &&
                (bool)secondComparison["disagreement"];
            // Either way the fresh snapshot is the truthful one
            // to export; a resolved transient must not leave a
            // permanent disagreement record behind.
            usedPrimary = fresh;
            if (!stillDisagrees)
                second["snapshotTransientResolved"] = true;
            else if (secondComparison != null &&
                IsSnapshotTransient(second))
            {
                // Snapshot mutex timed out/failed: segments were
                // read unlocked while another host could rotate,
                // so a generation may be missing from THIS read.
                // Disagreement stays as evidence, flagged
                // transient so callers record no permanent bug
                // from a torn snapshot.
                secondComparison["transientSnapshotCount"] = 1;
            }
            else if (secondComparison != null &&
                IsTransientOnlySecond(secondComparison,
                    onlySecondAll))
            {
                // Dual records BEFORE primary persist; a queued
                // primary persist (mutex timeout, 5s retry timer)
                // leaves a seconds-old event only-in-second at
                // re-read time. That is in-flight, not a permanent
                // disagreement to record as a bug.
                // Disagreement stays true in the comparison
                // (evidence), flagged transient so callers do
                // not record a permanent bug event for it.
                secondComparison["transientOnlySecondCount"] =
                    secondComparison["onlyInSecondCount"]
                        .DeepClone();
                second["snapshotTransient"] = true;
            }
            return second;
        }

        private static bool IsSnapshotTransient(JObject dual)
        {
            JToken token = dual == null ? null
                : dual["snapshotTransient"];
            return token != null &&
                token.Type == JTokenType.Boolean &&
                (bool)token;
        }

        private static bool IsTransientOnlySecond(
            JObject comparison, List<JObject> onlySecondAll)
        {
            foreach (string field in new[]
            {
                "onlyInPrimaryCount", "mismatchCount",
                "duplicateSecondCount", "duplicatePrimaryCount",
                "duplicateDualSeqCount", "secondWithoutIdCount",
                "primaryWithoutIdCount", "dualSeqGaps",
                "malformedSecondLines", "hashChainBreaks",
                "invalidDualSeqCount", "malformedPrimaryCount",
                "missingMiddleSegmentCount",
                "unrecoveredDroppedThisSession"
            })
            {
                JToken token = comparison[field];
                long value;
                if (token != null && long.TryParse(
                        token.ToString(), out value) && value > 0)
                    return false;
            }
            // Full uncapped list: the 50-item evidence cap made
            // >50 in-flight events unclassifiable as transient.
            long count;
            if (onlySecondAll == null || !long.TryParse(
                    (comparison["onlyInSecondCount"] ??
                        new JValue(0)).ToString(), out count) ||
                count == 0 || count != onlySecondAll.Count)
                return false;
            var onlySecond = new JArray();
            foreach (JObject entry in onlySecondAll)
                onlySecond.Add(entry);
            DateTime now = DateTime.UtcNow;
            foreach (JToken token in onlySecond)
            {
                var entry = token as JObject;
                DateTime ts;
                if (entry == null || !DateTime.TryParse(
                        Field(entry, "tsUtc"),
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out ts))
                    return false;
                // Same-session only-second is in-flight only
                // when THIS event id is actually pending/deferred;
                // an unrelated pending batch excused real loss.
                // Identity proof beats the age gate: a persist
                // retrying for >15s under a mutex/AV lock is
                // still in-flight, not a permanent disagreement.
                bool pendingSameSession =
                    Field(entry, "sessionId") ==
                        BugMonitor.CurrentSessionId &&
                    BugMonitor.IsPendingEventId(
                        Field(entry, "id"));
                if (Field(entry, "sessionId") ==
                        BugMonitor.CurrentSessionId &&
                    !pendingSameSession)
                    return false;
                double ageSeconds = (now -
                    ts.ToUniversalTime()).TotalSeconds;
                // Foreign host persist can retry for minutes
                // under mutex/AV lock (5s retry timer): 15s
                // recorded it as permanent disagreement.
                if (!pendingSameSession &&
                    (ageSeconds < -60 || ageSeconds > 120))
                    return false;
            }
            return true;
        }

        internal static JObject CompareAndExport(
            JArray primaryEvents,
            long evictedWarningAllowance = 0,
            string evictedWarningLastTs = null)
        {
            List<JObject> ignored;
            return CompareAndExport(primaryEvents,
                new EvictionAllowance
                {
                    Warning = evictedWarningAllowance,
                    WarningLastTs = evictedWarningLastTs
                }, out ignored);
        }

        internal static JObject CompareAndExport(
            JArray primaryEvents, EvictionAllowance allowanceIn,
            out List<JObject> onlySecondAll)
        {
            EvictionAllowance allowance = allowanceIn == null
                ? new EvictionAllowance() : allowanceIn.Clone();
            onlySecondAll = new List<JObject>();
            int malformed, chainBreaks, incompleteTail;
            int missingMiddleSegments = 0;
            bool present, windowTruncated;
            // Snapshot coordination: hold the same cross-process
            // mutex Record appends under while reading every
            // segment, so a simultaneous Excel/Word append or
            // rotation cannot tear the snapshot mid-read (records
            // vanishing between .2 and .1 reads, torn tails).
            // Bounded wait: on timeout the read still happens but
            // is flagged snapshotTransient, never presented as a
            // coordinated snapshot.
            bool snapshotTransient = false;
            List<JObject> second;
            List<SegmentRaw> rawSegments = null;
            Mutex snapshotMutex = null;
            bool snapshotAcquired = false;
            try
            {
                try
                {
                    snapshotMutex = new Mutex(false, MutexName());
                    try
                    {
                        snapshotAcquired =
                            snapshotMutex.WaitOne(750);
                    }
                    catch (AbandonedMutexException)
                    { snapshotAcquired = true; }
                }
                catch { snapshotTransient = true; }
                if (!snapshotAcquired) snapshotTransient = true;
                rawSegments = ReadSecondRaw(
                    out present, out windowTruncated,
                    out missingMiddleSegments);
            }
            finally
            {
                if (snapshotAcquired && snapshotMutex != null)
                {
                    try { snapshotMutex.ReleaseMutex(); }
                    catch { }
                }
                if (snapshotMutex != null)
                {
                    try { snapshotMutex.Dispose(); } catch { }
                }
            }
            List<string[]> holes;
            long seqGapsInRuns;
            int unreadableSegments;
            second = ParseSecondStream(rawSegments ??
                new List<SegmentRaw>(),
                out malformed, out chainBreaks, out incompleteTail,
                out holes, out seqGapsInRuns,
                out unreadableSegments);
            // Unreadable segment = torn snapshot, not proven
            // loss: flag transient so no permanent disagreement
            // bug is recorded from a momentary lock.
            if (unreadableSegments > 0)
                snapshotTransient = true;
            // dualSeq continuity: a record dropped after its seq
            // was consumed (or lost to rotation inside the window)
            // leaves a gap no id comparison can see.
            var dualSeqs = new HashSet<long>();
            int duplicateDualSeq = 0, secondWithoutId = 0,
                invalidDualSeq = 0;
            long minDualSeq = long.MaxValue, maxDualSeq = 0;
            foreach (JObject rec in second)
            {
                long ds;
                if (!long.TryParse(Field(rec, "dualSeq"),
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out ds) ||
                    ds <= 0)
                {
                    // Present-but-invalid dualSeq (0/-5/1.5) was
                    // accepted as valid; absent is legacy.
                    if (rec["dualSeq"] != null) invalidDualSeq++;
                    continue;
                }
                if (!dualSeqs.Add(ds)) duplicateDualSeq++;
                if (ds < minDualSeq) minDualSeq = ds;
                if (ds > maxDualSeq) maxDualSeq = ds;
            }
            long dualSeqGaps = seqGapsInRuns;

            var secondById = new Dictionary<string, JObject>(
                StringComparer.Ordinal);
            int duplicateSecond = 0;
            string oldestSecondTs = null;
            foreach (JObject rec in second)
            {
                string id = Field(rec, "id");
                if (id.Length == 0) { secondWithoutId++; continue; }
                if (secondById.ContainsKey(id)) duplicateSecond++;
                else secondById[id] = rec;
                string ts = Field(rec, "tsUtc");
                if (ts.Length > 0 &&
                    (oldestSecondTs == null ||
                     TsCompare(ts, oldestSecondTs) < 0))
                    oldestSecondTs = ts;
            }

            var primaryById = new Dictionary<string, JObject>(
                StringComparer.Ordinal);
            // Deduped-repeat allowance per fingerprint key:
            // sum(repeatCount-1). The unbounded fingerprint
            // excuse hid lost errors behind one primary event.
            // Allowance windows [startTicks,endTicks,remaining]:
            // a lifetime allowance let stale repeats excuse
            // genuinely lost same-fingerprint errors long after
            // the repeat window closed.
            var dedupeAllowance = new Dictionary<string,
                List<long[]>>(StringComparer.Ordinal);
            var retainedFpKeys = new HashSet<string>(
                StringComparer.Ordinal);
            string oldestPrimaryTs = null;
            int primaryCount = 0, duplicatePrimary = 0,
                primaryWithoutId = 0, malformedPrimary = 0,
                excludedDisagreement = 0;
            if (primaryEvents != null)
                foreach (JToken token in primaryEvents)
                {
                    var ev = token as JObject;
                    if (ev == null) { malformedPrimary++; continue; }
                    if (Field(ev, "operation") ==
                        DisagreementOperation)
                    { excludedDisagreement++; continue; }
                    primaryCount++;
                    string id = Field(ev, "id");
                    if (id.Length == 0) primaryWithoutId++;
                    if (id.Length > 0)
                    {
                        if (primaryById.ContainsKey(id))
                            duplicatePrimary++;
                        else primaryById[id] = ev;
                    }
                    // Deduped-repeat identity is fingerprint AND
                    // operation AND status: fingerprint alone let
                    // a lost error hide behind any same-fingerprint
                    // primary event.
                    string fp = Field(ev, "fingerprint");
                    if (fp.Length > 0)
                    {
                        // Host+severity too: an Excel warning's
                        // repeat allowance must not excuse a lost
                        // Word error with the same fingerprint.
                        string key = fp + "|" +
                            Field(ev, "operation") + "|" +
                            Field(ev, "status") + "|" +
                            Field(ev, "host") + "|" +
                            Field(ev, "severity");
                        retainedFpKeys.Add(key);
                        long repeats;
                        if (!long.TryParse(
                                Field(ev, "repeatCount"),
                                NumberStyles.Integer,
                                CultureInfo.InvariantCulture,
                                out repeats) || repeats < 1)
                            repeats = 1;
                        if (repeats > 1)
                        {
                            long startTicks, endTicks;
                            DedupeWindow(ev, out startTicks,
                                out endTicks);
                            List<long[]> windows;
                            if (!dedupeAllowance.TryGetValue(key,
                                    out windows))
                            {
                                windows = new List<long[]>();
                                dedupeAllowance[key] = windows;
                            }
                            windows.Add(new[]
                            {
                                startTicks, endTicks, repeats - 1
                            });
                        }
                    }
                    string evTs = Field(ev, "tsUtc");
                    if (evTs.Length > 0 &&
                        (oldestPrimaryTs == null ||
                         TsCompare(evTs,
                             oldestPrimaryTs) < 0))
                        oldestPrimaryTs = evTs;
                }

            // Boundary-ms budgets: equality is inside the
            // window, scoped only up to boundary records on
            // the other side that are themselves unmatched
            // (rotation/trim at the exact boundary ms). An
            // unconditional <= hid a same-ms loss whenever
            // any record shared the oldest timestamp.
            int boundaryPrimaryBudget = 0;
            int boundarySecondBudget = 0;
            if (oldestSecondTs != null)
                foreach (KeyValuePair<string, JObject> pair
                    in secondById)
                    if (!primaryById.ContainsKey(pair.Key) &&
                        TsCompare(Field(pair.Value, "tsUtc"),
                            oldestSecondTs) == 0)
                        boundaryPrimaryBudget++;
            if (oldestPrimaryTs != null)
                foreach (KeyValuePair<string, JObject> pair
                    in primaryById)
                    if (!secondById.ContainsKey(pair.Key) &&
                        TsCompare(Field(pair.Value, "tsUtc"),
                            oldestPrimaryTs) == 0)
                        boundarySecondBudget++;
            var onlyPrimary = new JArray();
            var onlySecond = new JArray();
            var mismatches = new JArray();
            int onlyPrimaryCount = 0, onlySecondCount = 0,
                onlySecondInfo = 0, dedupedRepeats = 0,
                mismatchCount = 0, scopedOutPrimary = 0,
                scopedOutSecond = 0, scopedOutEvictedSecond = 0;

            foreach (KeyValuePair<string, JObject> pair in primaryById)
            {
                // Primary history older than the second stream's
                // window (rotation) cannot be compared; scope it
                // out and count it, never call it disagreement.
                string ts = Field(pair.Value, "tsUtc");
                // Boundary equality scopes out only when the
                // second window actually rotated/truncated
                // (mon0737): at the exact oldest kept ts a
                // same-ms predecessor may have rotated away,
                // but with an untruncated stream absence at
                // the boundary is real loss (mon0237 dedupe).
                bool secondTruncated = windowTruncated ||
                    (minDualSeq != long.MaxValue &&
                     minDualSeq > 1) || holes.Count > 0 ||
                    missingMiddleSegments > 0;
                if (oldestSecondTs != null && ts.Length > 0 &&
                    !secondById.ContainsKey(pair.Key) &&
                    (TsCompare(ts, oldestSecondTs) < 0 ||
                     (secondTruncated &&
                      TsCompare(ts, oldestSecondTs) == 0 &&
                      boundaryPrimaryBudget > 0)))
                {
                    if (TsCompare(ts, oldestSecondTs) == 0)
                        boundaryPrimaryBudget--;
                    scopedOutPrimary++; continue;
                }
                // Inside a segment's unread head hole: absence
                // from the read window proves nothing.
                if (ts.Length > 0 &&
                    !secondById.ContainsKey(pair.Key))
                {
                    bool inHole = false;
                    foreach (string[] hole in holes)
                        if ((hole[0].Length == 0 ||
                                TsCompare(ts,
                                    hole[0]) >= 0) &&
                            // Inclusive: an unread-head event
                            // at the first read record's exact
                            // millisecond is inside the hole.
                            TsCompare(ts, hole[1]) <= 0)
                        { inHole = true; break; }
                    if (inHole)
                    { scopedOutPrimary++; continue; }
                }
                JObject rec;
                if (!secondById.TryGetValue(pair.Key, out rec))
                {
                    onlyPrimaryCount++;
                    if (onlyPrimary.Count < 50)
                        onlyPrimary.Add(pair.Key);
                    continue;
                }
                bool fieldMismatch = false;
                foreach (string field in new[]
                    { "severity", "operation", "status",
                      "fingerprint", "category", "outcome",
                      "host", "traceId", "sessionId", "seq" })
                {
                    string primaryField = Field(pair.Value, field);
                    string secondField = Field(rec, field);
                    // Second stream passes the log sink redactor:
                    // a hex sessionId reads as secret-shaped and
                    // is stored <redacted>; that is sink policy,
                    // not disagreement. Outcome is stamped by
                    // primary after dual record on some paths.
                    if (secondField == "<redacted>") continue;
                    if (field == "outcome" && secondField.Length == 0)
                        continue;
                    // seq compared as Record coerced it (missing
                    // -> 0, "007" -> 7), not raw strings.
                    bool fieldDiffers;
                    if (field == "seq")
                    {
                        long pSeq, sSeq;
                        if (!long.TryParse(primaryField,
                                NumberStyles.Integer,
                                CultureInfo.InvariantCulture,
                                out pSeq)) pSeq = 0;
                        if (!long.TryParse(secondField,
                                NumberStyles.Integer,
                                CultureInfo.InvariantCulture,
                                out sSeq)) sSeq = 0;
                        fieldDiffers = pSeq != sSeq;
                    }
                    else fieldDiffers =
                        primaryField != secondField;
                    if (fieldDiffers)
                    {
                        fieldMismatch = true;
                        mismatchCount++;
                        if (mismatches.Count < 50)
                            mismatches.Add(new JObject
                            {
                                ["id"] = pair.Key,
                                ["field"] = field,
                                ["primary"] = Field(pair.Value, field),
                                ["second"] = Field(rec, field)
                            });
                        break;
                    }
                }
                // tsUtc too, unless the primary legitimately
                // clamped it to the document floor (clockSkewMs).
                long skew;
                // Excuse only the actual clamp: primary ts is
                // the floor, second ts the original, difference
                // == -skew (skew is negative). Any nonzero skew
                // excused a 10-year gap before.
                bool clamped = false;
                if (long.TryParse(
                        Field(pair.Value, "clockSkewMs"),
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out skew) &&
                    skew < 0)
                {
                    DateTime pTs, sTs;
                    if (DateTime.TryParse(
                            Field(pair.Value, "tsUtc"),
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.RoundtripKind, out pTs) &&
                        DateTime.TryParse(Field(rec, "tsUtc"),
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.RoundtripKind, out sTs))
                    {
                        double diffMs = (pTs.ToUniversalTime() -
                            sTs.ToUniversalTime()).TotalMilliseconds;
                        clamped = Math.Abs(diffMs + skew) <= 1000;
                    }
                }
                // One event, one mismatch count: field+ts
                // double-counted and mismatchesOmitted was
                // neither event- nor field-unit.
                if (!fieldMismatch && !clamped &&
                    Field(pair.Value, "tsUtc") != Field(rec, "tsUtc"))
                {
                    mismatchCount++;
                    if (mismatches.Count < 50)
                        mismatches.Add(new JObject
                        {
                            ["id"] = pair.Key,
                            ["field"] = "tsUtc",
                            ["primary"] = Field(pair.Value, "tsUtc"),
                            ["second"] = Field(rec, "tsUtc")
                        });
                }
            }
            foreach (KeyValuePair<string, JObject> pair in secondById)
            {
                if (primaryById.ContainsKey(pair.Key)) continue;
                // Second record older than the primary's
                // retained window: primary trim (cap) legitimately
                // evicted it; scoping only one way made every
                // export after 5000 lifetime events a permanent
                // false disagreement.
                string secondTs = Field(pair.Value, "tsUtc");
                // Boundary equality scopes out only when the
                // primary actually evicted (allowance), and never
                // for a repeat of a RETAINED event at the oldest
                // retained instant (mon0237 dedupe bound):
                // scoping that out hid unexcused repeats whose
                // ts collided at millisecond resolution.
                bool primaryTrimmed = allowance.Warning > 0 ||
                    allowance.Info > 0 || allowance.Legacy > 0 ||
                    allowance.DeferredInfo > 0;
                string boundaryKey = Field(pair.Value,
                        "fingerprint") + "|" +
                    Field(pair.Value, "operation") + "|" +
                    Field(pair.Value, "status") + "|" +
                    Field(pair.Value, "host") + "|" +
                    Field(pair.Value, "severity");
                bool boundaryRetained =
                    oldestPrimaryTs != null &&
                    TsCompare(secondTs, oldestPrimaryTs) == 0 &&
                    retainedFpKeys.Contains(boundaryKey);
                if (oldestPrimaryTs != null &&
                    secondTs.Length > 0 &&
                    !boundaryRetained &&
                    (TsCompare(secondTs, oldestPrimaryTs) < 0 ||
                     (primaryTrimmed &&
                      TsCompare(secondTs, oldestPrimaryTs) == 0 &&
                      boundarySecondBudget > 0)))
                {
                    if (TsCompare(secondTs,
                            oldestPrimaryTs) == 0)
                        boundarySecondBudget--;
                    scopedOutSecond++; continue;
                }
                // A repeat the primary deduped into repeatCount is
                // present by fingerprint, not lost — bounded by
                // the recorded repeatCount allowance.
                string fp = Field(pair.Value, "fingerprint");
                if (fp.Length > 0)
                {
                    string key = fp + "|" +
                        Field(pair.Value, "operation") + "|" +
                        Field(pair.Value, "status") + "|" +
                        Field(pair.Value, "host") + "|" +
                        Field(pair.Value, "severity");
                    List<long[]> windows;
                    if (dedupeAllowance.TryGetValue(key,
                            out windows) &&
                        ConsumeDedupeWindow(windows, secondTs))
                    {
                        dedupedRepeats++;
                        continue;
                    }
                }
                string severity = Field(pair.Value, "severity");
                // Bounded excuses only. Info was excused
                // unconditionally forever, hiding real primary
                // loss; a ledger count without lastTsUtc was an
                // infinite window. Legacy pool = pre-ledger trim
                // evictions (count-bounded, shared warning/info).
                bool excused = false;
                // Pending-batch cap drops are accounted loss
                // like deferred-info: without an allowance
                // their dual records disagreed forever.
                long pendingCount; string pendingLastTs;
                if (severity == "error" || severity == "fatal")
                {
                    pendingCount = allowance.PendingError;
                    pendingLastTs = allowance.PendingErrorLastTs;
                }
                else if (severity == "warning")
                {
                    pendingCount = allowance.PendingWarning;
                    pendingLastTs =
                        allowance.PendingWarningLastTs;
                }
                else if (severity == "info")
                {
                    pendingCount = allowance.PendingInfo;
                    pendingLastTs = allowance.PendingInfoLastTs;
                }
                else { pendingCount = 0; pendingLastTs = null; }
                if (pendingCount > 0 && pendingLastTs != null &&
                    secondTs.Length > 0 &&
                    TsCompare(secondTs, pendingLastTs) <= 0)
                {
                    if (severity == "error" ||
                        severity == "fatal")
                        allowance.PendingError--;
                    else if (severity == "warning")
                        allowance.PendingWarning--;
                    else allowance.PendingInfo--;
                    excused = true;
                }
                // Most-constrained first: severity-specific
                // pools before the shared PendingAny, else a
                // warning steals the only pool an error can use.
                if (excused)
                {
                    if (severity == "info") onlySecondInfo++;
                    scopedOutEvictedSecond++;
                    continue;
                }
                if (severity == "error" || severity == "fatal")
                {
                    if (allowance.TrimError > 0 &&
                        allowance.TrimErrorLastTs != null &&
                        secondTs.Length > 0 &&
                        TsCompare(secondTs,
                            allowance.TrimErrorLastTs) <= 0)
                    { allowance.TrimError--; excused = true; }
                }
                else if (severity == "info")
                {
                    if (allowance.Info > 0 &&
                        allowance.InfoLastTs != null &&
                        secondTs.Length > 0 &&
                        TsCompare(secondTs,
                            allowance.InfoLastTs) <= 0)
                    { allowance.Info--; excused = true; }
                    else if (allowance.DeferredInfo > 0 &&
                        allowance.DeferredInfoLastTs != null &&
                        secondTs.Length > 0 &&
                        TsCompare(secondTs,
                            allowance.DeferredInfoLastTs) <= 0)
                    // Unbounded deferred excuse hid a NEW info
                    // loss behind old cap drops whose dual
                    // records had rotated out of the window.
                    { allowance.DeferredInfo--; excused = true; }
                    else if (allowance.Legacy > 0)
                    { allowance.Legacy--; excused = true; }
                    if (excused)
                    {
                        onlySecondInfo++;
                        scopedOutEvictedSecond++;
                        continue;
                    }
                }
                else if (severity == "warning")
                {
                    if (allowance.Warning > 0 &&
                        allowance.WarningLastTs != null &&
                        secondTs.Length > 0 &&
                        TsCompare(secondTs,
                            allowance.WarningLastTs) <= 0)
                    { allowance.Warning--; excused = true; }
                    else if (allowance.Legacy > 0)
                    { allowance.Legacy--; excused = true; }
                    if (excused)
                    {
                        scopedOutEvictedSecond++;
                        continue;
                    }
                }
                if (!excused && allowance.PendingAny > 0 &&
                    allowance.PendingAnyLastTs != null &&
                    secondTs.Length > 0 &&
                    TsCompare(secondTs,
                        allowance.PendingAnyLastTs) <= 0)
                { allowance.PendingAny--; excused = true; }
                if (excused)
                {
                    if (severity == "info") onlySecondInfo++;
                    scopedOutEvictedSecond++;
                    continue;
                }
                onlySecondCount++;
                var onlyEntry = new JObject
                {
                    ["id"] = pair.Key,
                    ["severity"] = severity,
                    ["operation"] = Field(pair.Value, "operation"),
                    ["status"] = Field(pair.Value, "status"),
                    ["tsUtc"] = Field(pair.Value, "tsUtc"),
                    ["sessionId"] =
                        Field(pair.Value, "sessionId")
                };
                onlySecondAll.Add(onlyEntry);
                if (onlySecond.Count < 50)
                    onlySecond.Add(onlyEntry);
            }

            int dropped, seenClears, unrecoveredDrops;
            lock (Gate)
            {
                dropped = _dropped;
                seenClears = _seenClears;
                unrecoveredDrops = _unrecoveredDrops;
            }
            // Malformed/duplicate/gap evidence is disagreement,
            // not agreement: these were counted in the export
            // while disagreement stayed false. Seq gaps only
            // count when the window was not tail-truncated
            // (truncation legitimately omits a head range).
            bool disagreement = mismatchCount > 0 ||
                onlyPrimaryCount > 0 || onlySecondCount > 0 ||
                chainBreaks > 0 || unrecoveredDrops > 0 ||
                malformed > 0 || duplicateSecond > 0 ||
                duplicatePrimary > 0 || duplicateDualSeq > 0 ||
                secondWithoutId > 0 || primaryWithoutId > 0 ||
                invalidDualSeq > 0 || malformedPrimary > 0 ||
                dualSeqGaps > 0 || missingMiddleSegments > 0 ||
                (!present && primaryCount > 0);

            var secondTail = new JArray();
            int start = Math.Max(0, second.Count - 500);
            for (int i = start; i < second.Count; i++)
                secondTail.Add(second[i].DeepClone());

            return new JObject
            {
                ["present"] = present,
                ["file"] = FileName,
                ["recordedThisSession"] = RecordedThisSession,
                ["droppedThisSession"] = dropped,
                ["unrecoveredDroppedThisSession"] =
                    unrecoveredDrops,
                ["secondEventsInWindow"] = second.Count,
                ["windowTruncated"] = windowTruncated,
                ["snapshotTransient"] = snapshotTransient,
                ["incompleteTailLines"] = incompleteTail,
                ["seenIdClearsThisSession"] = seenClears,
                ["secondEventsTail"] = secondTail,
                ["secondEventsTailOmitted"] = start,
                ["comparison"] = new JObject
                {
                    ["primaryEvents"] = primaryCount,
                    ["onlyInPrimaryCount"] = onlyPrimaryCount,
                    ["onlyInPrimaryIds"] = onlyPrimary,
                    ["onlyInPrimaryIdsOmitted"] =
                        Math.Max(0, onlyPrimaryCount -
                            onlyPrimary.Count),
                    ["onlyInSecondCount"] = onlySecondCount,
                    ["onlyInSecond"] = onlySecond,
                    ["onlyInSecondOmitted"] =
                        Math.Max(0, onlySecondCount -
                            onlySecond.Count),
                    ["onlyInSecondInfoCount"] = onlySecondInfo,
                    ["dedupedRepeatCount"] = dedupedRepeats,
                    ["mismatchCount"] = mismatchCount,
                    ["mismatches"] = mismatches,
                    ["mismatchesOmitted"] =
                        Math.Max(0, mismatchCount -
                            mismatches.Count),
                    ["scopedOutOlderPrimaryCount"] = scopedOutPrimary,
                    ["scopedOutOlderSecondCount"] = scopedOutSecond,
                    ["scopedOutEvictedSecondCount"] =
                        scopedOutEvictedSecond,
                    ["duplicateSecondCount"] = duplicateSecond,
                    ["duplicatePrimaryCount"] = duplicatePrimary,
                    ["duplicateDualSeqCount"] = duplicateDualSeq,
                    ["invalidDualSeqCount"] = invalidDualSeq,
                    ["malformedPrimaryCount"] = malformedPrimary,
                    ["excludedDisagreementCount"] =
                        excludedDisagreement,
                    ["secondWithoutIdCount"] = secondWithoutId,
                    ["primaryWithoutIdCount"] = primaryWithoutId,
                    ["dualSeqGaps"] = dualSeqGaps,
                    ["malformedSecondLines"] = malformed,
                    ["unreadableSegmentCount"] =
                        unreadableSegments,
                    ["hashChainBreaks"] = chainBreaks,
                    ["missingMiddleSegmentCount"] =
                        missingMiddleSegments,
                    ["unrecoveredDroppedThisSession"] =
                        unrecoveredDrops,
                    ["disagreement"] = disagreement
                }
            };
        }
    }
}
