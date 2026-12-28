using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor-lane bug hunt 2026-12-24 07:37 Kabul.
internal static class BughuntMon0737Tests
{
    private static string FreshDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0737-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        BugMonitor.OverrideLogsDir = dir;
        Logger.HostName = "Excel";
        Logger.OfficeVersion = "16.0";
        BugMonitorAudit.ResetForTests();
        DualMonitor.Reset();
        SetLoggerBase(dir);
        return dir;
    }

    private static void Cleanup(string dir)
    {
        BugMonitor.OverrideLogsDir = null;
        BugMonitorAudit.ResetForTests();
        DualMonitor.Reset();
        SetLoggerBase(null);
        try { Directory.Delete(dir, true); } catch { }
    }

    private static void SetLoggerBase(string dir)
    {
        // HEAD Logger.LogsDir keys off the override flag, not
        // the raw _baseDir field the lane set by reflection.
        Logger.OverrideBaseDir = dir;
    }

    private static JObject DualEv(string id, string ts)
    {
        return new JObject
        {
            ["id"] = id, ["sessionId"] = "0123456789abcdef",
            ["seq"] = 1, ["tsUtc"] = ts, ["severity"] = "error",
            ["category"] = "test", ["operation"] = "probe_op",
            ["status"] = "failed", ["outcome"] = "failure",
            ["fingerprint"] = "fp-" + id, ["host"] = "Excel",
            ["traceId"] = "no-trace"
        };
    }

    private static string SecondPath(string dir, string suffix)
    {
        return Path.Combine(dir,
            "omnix-bugs-second.jsonl" + suffix);
    }

    private static List<JObject> ReadSecond(string dir)
    {
        var rows = new List<JObject>();
        string path = SecondPath(dir, "");
        if (!File.Exists(path)) return rows;
        foreach (string line in File.ReadAllLines(path))
            if (line.Trim().Length > 0)
                rows.Add(JObject.Parse(line));
        return rows;
    }

    private static string ChainLine(string id, long dualSeq,
        string hash, string prevHash, string ts)
    {
        var rec = DualEv(id, ts);
        rec["dualSeq"] = dualSeq;
        rec["hash"] = hash;
        rec["prevHash"] = prevHash;
        return rec.ToString(Newtonsoft.Json.Formatting.None);
    }

    public static void Run(Action<bool, string> check)
    {
        DualMissingMiddle(check);
        DualSameLengthAndTruncation(check);
        DualBackupMaxSeq(check);
        DualBoundaryScope(check);
        RedactorRegistryAndVariants(check);
        MutexAlias(check);
        JournalLastCompletedKeyed(check);
        JournalPendingTerminal(check);
        LateHunters(check);
    }

    // Late hunter batch: rich shrink drop, sink-marker seq,
    // name aliases, multi-word idempotence, export PII,
    // split-secret window cap.
    private static void LateHunters(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            // Over-cap chat text that redacts below cap was
            // dropped whole by Substring(maxChars) throwing.
            var sb = new StringBuilder();
            sb.Append("mail ali.hekmati@example.com ");
            while (sb.Length < 33000)
                sb.Append("https://example.com/very/long/path ");
            RuntimeDiagnosticJournal.ChatText("user",
                sb.ToString(), null);
            BugMonitor.FlushPending();
            string eventsPath = Path.Combine(dir, "logs",
                "runtime-events.jsonl");
            bool chatSeen = File.Exists(eventsPath) &&
                File.ReadAllText(eventsPath)
                    .Contains("chat_text");
            check(chatSeen,
                "mon0737b journal: shrinkable rich text recorded");

            // Sink marker: fresh seq, dated, references original.
            RuntimeDiagnosticJournal.NoteSinkFailure(
                "probe_event", 424242, true, false, true,
                "Excel", "abcdef0123456789");
            bool markerOk = false;
            foreach (string line in
                File.ReadAllLines(eventsPath))
            {
                if (!line.Contains("journal_sink_failure"))
                    continue;
                var o = JObject.Parse(line);
                markerOk = (long)o["seq"] != 424242 &&
                    o["tsUtc"] != null &&
                    ((string)o["detail"])
                        .Contains("journalSeq=424242");
            }
            check(markerOk,
                "mon0737b journal: sink marker fresh seq dated");
        }
        finally { Cleanup(dir); }

        foreach (string sample in new[]
        {
            "passphrase=correct horse battery staple",
            "totp=123456", "backup_code=AbCd1234EfGh",
            "mfa_code=123456",
            "recovery_phrase=correct horse battery"
        })
            check(!LogRedactor.Redact(sample)
                    .Contains("correct") &&
                  !LogRedactor.Redact(sample)
                    .Contains("123456") &&
                  !LogRedactor.Redact(sample)
                    .Contains("AbCd1234"),
                "mon0737b redact: name alias " + sample);
        string mw = LogRedactor.Redact(
            "password=hunter2 retry=3 host=Excel");
        check(mw.Contains("retry=3") && mw.Contains("Excel") &&
              !mw.Contains("hunter2"),
            "mon0737b redact: multiword keeps diagnostics");
        string mw2 = LogRedactor.Redact(
            "password=correct horse battery; retry=3");
        check(!mw2.Contains("horse") && mw2.Contains("retry=3"),
            "mon0737b redact: multiword phrase whole");
        string pii = LogRedactor.RedactForExport(
            "call +93 700 123 456 card 4111 1111 1111 1111 " +
            "mac AA:BB:CC:DD:EE:FF " +
            "sid S-1-5-21-3623811015-3361044348-30300820-1013 " +
            "date 2026-12-24");
        check(!pii.Contains("700 123") &&
              !pii.Contains("4111") &&
              !pii.Contains("AA:BB") &&
              !pii.Contains("S-1-5-21") &&
              pii.Contains("2026-12-24"),
            "mon0737b redact: export phone/card/mac/sid");
        LogRedactor.ClearKnownSecretsForTests();
        try
        {
            LogRedactor.RegisterKnownSecret(
                "AbCd1234EfGh5678");
            string capped = Logger.RedactCapped(
                "AbCd 1234 EfGh 5678 cookie: " +
                new string('a', 400000) + "}", 20000);
            check(!capped.Contains("AbCd 1234"),
                "mon0737b redact: split secret past window cap");
        }
        finally { LogRedactor.ClearKnownSecretsForTests(); }
    }

    // .3 present, .2 deleted, .1 partial (>5.5MB tail read): the
    // seq/hash continuity checks are suppressed for partial
    // segments and the hole excuses the missing range, so a
    // whole lost segment compared clean.
    private static void DualMissingMiddle(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            string ts = "2026-12-22T00:00:00.000Z";
            File.WriteAllText(SecondPath(dir, ".3"),
                ChainLine("m-1", 1, "h1", "", ts) + "\n");
            // .2 missing; .1 over the 5.5MB tail-read window
            // (mon1107 segment tail = MaxLogBytes+512KB).
            var sb = new StringBuilder();
            string filler = ChainLine("m-filler", 50, "hf", "hp",
                "2026-12-22T01:00:00.000Z") + "\n";
            while (sb.Length <= 6 * 1024 * 1024 + 1024)
                sb.Append(filler);
            File.WriteAllText(SecondPath(dir, ".1"), sb.ToString());
            File.WriteAllText(SecondPath(dir, ""), "");
            JObject dual = DualMonitor.CompareAndExport(new JArray());
            JObject cmp = (JObject)dual["comparison"];
            check(BugMonitor.SafeLong(
                      cmp["missingMiddleSegmentCount"], -1) == 1,
                "mon0737 dual: missing middle segment counted");
            check((bool)cmp["disagreement"],
                "mon0737 dual: missing middle segment disagrees");
        }
        finally { Cleanup(dir); }
    }

    // Same-length replacement: length-only change detection kept
    // the stale tail hash/seq and forked. Truncation: stale
    // SeenIds silently ate the flush retry of a lost record.
    private static void DualSameLengthAndTruncation(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            string ts = "2026-12-22T00:00:00.000Z";
            DualMonitor.Record(DualEv("s-1", ts));
            string path = SecondPath(dir, "");
            long len = new FileInfo(path).Length;
            string replacement = ChainLine("s-other", 7,
                "hreplacement", "hprev", ts) + "\n";
            // Pad with a JSON string field to identical length.
            var pad = JObject.Parse(replacement);
            pad["pad"] = "";
            replacement = pad.ToString(
                Newtonsoft.Json.Formatting.None) + "\n";
            int need = (int)(len - replacement.Length);
            pad["pad"] = new string('x', Math.Max(0, need));
            replacement = pad.ToString(
                Newtonsoft.Json.Formatting.None) + "\n";
            check(replacement.Length == len,
                "mon0737 dual: same-length fixture exact");
            File.WriteAllText(path, replacement);
            DualMonitor.Record(DualEv("s-2", ts));
            List<JObject> rows = ReadSecond(dir);
            JObject last = rows[rows.Count - 1];
            check((string)last["id"] == "s-2" &&
                  (long)last["dualSeq"] == 8 &&
                  (string)last["prevHash"] == "hreplacement",
                "mon0737 dual: same-length replacement tail adopted");

            // Truncate to empty: retry of the lost record must
            // re-record, not vanish into stale SeenIds.
            File.WriteAllText(path, "");
            DualMonitor.Record(DualEv("s-2", ts));
            rows = ReadSecond(dir);
            check(rows.Count == 1 &&
                  (string)rows[0]["id"] == "s-2",
                "mon0737 dual: truncated stream retry re-records");
            DualMonitor.Record(DualEv("s-2", ts));
            check(ReadSecond(dir).Count == 1,
                "mon0737 dual: retry still deduped once present");
        }
        finally { Cleanup(dir); }
    }

    // Backup adoption took the first hash (.1 seq5) over a
    // higher tail in .2 (seq9), and ignored backups entirely
    // when a restarted current (seq1) existed beside .1 seq100:
    // both fork dualSeq permanently.
    private static void DualBackupMaxSeq(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            string ts = "2026-12-22T00:00:00.000Z";
            File.WriteAllText(SecondPath(dir, ".1"),
                ChainLine("b-5", 5, "h5", "h4", ts) + "\n");
            File.WriteAllText(SecondPath(dir, ".2"),
                ChainLine("b-9", 9, "h9", "h8", ts) + "\n");
            DualMonitor.Record(DualEv("b-new", ts));
            List<JObject> rows = ReadSecond(dir);
            check(rows.Count == 1 &&
                  (long)rows[0]["dualSeq"] == 10 &&
                  (string)rows[0]["prevHash"] == "h9",
                "mon0737 dual: max-seq backup tail adopted");

            DualMonitor.Reset();
            File.WriteAllText(SecondPath(dir, ""),
                ChainLine("b-1", 1, "h1", "", ts) + "\n");
            File.WriteAllText(SecondPath(dir, ".1"),
                ChainLine("b-100", 100, "h100", "h99", ts) + "\n");
            try { File.Delete(SecondPath(dir, ".2")); } catch { }
            DualMonitor.Record(DualEv("b-new2", ts));
            rows = ReadSecond(dir);
            JObject last = rows[rows.Count - 1];
            check((long)last["dualSeq"] == 101 &&
                  (string)last["prevHash"] == "h100",
                "mon0737 dual: restarted current heals to backup");
        }
        finally { Cleanup(dir); }
    }

    // Boundary millisecond (mon1107 revision): equality is
    // inside the window, scoped only up to unmatched
    // boundary records on the other side. Here the boundary
    // second record IS in primary, so a same-ms primary-only
    // event is a real loss, not scoped out.
    private static void DualBoundaryScope(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            string ts = "2026-12-22T00:00:00.000Z";
            var kept = DualEv("k-1", ts);
            kept["dualSeq"] = 2;
            File.WriteAllText(SecondPath(dir, ""),
                kept.ToString(Newtonsoft.Json.Formatting.None) +
                "\n");
            var boundary = DualEv("k-0", ts);
            JObject dual = DualMonitor.CompareAndExport(
                new JArray { boundary, kept.DeepClone() });
            JObject cmp = (JObject)dual["comparison"];
            check(BugMonitor.SafeLong(
                      cmp["onlyInPrimaryCount"], -1) == 1,
                "mon0737 dual: boundary-ts primary counted");
            // One ms later is inside the window: still counted.
            var inside = DualEv("k-2",
                "2026-12-22T00:00:00.001Z");
            dual = DualMonitor.CompareAndExport(
                new JArray { inside, kept.DeepClone() });
            cmp = (JObject)dual["comparison"];
            check(BugMonitor.SafeLong(
                      cmp["onlyInPrimaryCount"], -1) == 1,
                "mon0737 dual: inside-window primary still counted");
        }
        finally { Cleanup(dir); }
    }

    private static void RedactorRegistryAndVariants(
        Action<bool, string> check)
    {
        LogRedactor.ClearKnownSecretsForTests();
        try
        {
            // Variant collision: secret B equals base64(A).
            // B was never added to its own group (Add failed),
            // so evicting A removed B from the registry while
            // B was still registered/current.
            string a = "AlphaSecret-12345678";
            string b = Convert.ToBase64String(
                Encoding.UTF8.GetBytes(a));
            LogRedactor.RegisterKnownSecret(a);
            LogRedactor.RegisterKnownSecret(b);
            // Fill past the 512 base-secret cap to evict A
            // (B refreshed later so it survives).
            for (int i = 0; i < 511; i++)
                LogRedactor.RegisterKnownSecret(
                    "filler-secret-" + i + "-abcdefgh");
            LogRedactor.RegisterKnownSecret(b);
            for (int i = 511; i < 1022; i++)
                LogRedactor.RegisterKnownSecret(
                    "filler-secret-" + i + "-abcdefgh");
            check(!LogRedactor.Redact("x " + b + " y")
                    .Contains(b),
                "mon0737 redact: collided variant survives eviction");

            // UTF-16 encodings (PowerShell -EncodedCommand,
            // Windows config dumps) of a known secret.
            LogRedactor.ClearKnownSecretsForTests();
            string secret = "Utf1" + "6Secret-87654321";
            LogRedactor.RegisterKnownSecret(secret);
            string b64Le = Convert.ToBase64String(
                Encoding.Unicode.GetBytes(secret));
            string b64Be = Convert.ToBase64String(
                Encoding.BigEndianUnicode.GetBytes(secret));
            check(!LogRedactor.Redact("x " + b64Le + " y")
                    .Contains(b64Le) &&
                  LogRedactor.Redact("x " + b64Le + " y")
                    .Contains("<redacted-key>"),
                "mon0737 redact: UTF-16LE base64 variant");
            check(!LogRedactor.Redact("x " + b64Be + " y")
                    .Contains(b64Be),
                "mon0737 redact: UTF-16BE base64 variant");

            // Base64 alignment: secret embedded at offset 1/2
            // in a larger base64 blob encodes differently.
            string blobSecret = "Alig" + "nSecret-13579ace";
            LogRedactor.RegisterKnownSecret(blobSecret);
            foreach (string prefix in new[] { "Z", "ZZ" })
            {
                string blob = Convert.ToBase64String(
                    Encoding.UTF8.GetBytes(prefix + blobSecret +
                        "tail"));
                string redacted = LogRedactor.Redact(
                    "x " + blob + " y");
                // The deterministic core must be gone: decode
                // attempt of what remains cannot contain the
                // secret's middle.
                check(!redacted.Contains(blob) &&
                      redacted.Contains("<redacted-key>"),
                    "mon0737 redact: base64 alignment offset " +
                    prefix.Length);
            }

            // Split paste of a >128-char secret was skipped by
            // the split-pattern cap.
            var longSecret = new StringBuilder();
            for (int i = 0; i < 20; i++)
                longSecret.Append("AbCd1234Ef");
            string ls = longSecret.ToString();
            LogRedactor.RegisterKnownSecret(ls);
            var splitSb = new StringBuilder();
            for (int i = 0; i < ls.Length; i += 10)
            {
                if (splitSb.Length > 0) splitSb.Append(' ');
                splitSb.Append(ls.Substring(i,
                    Math.Min(10, ls.Length - i)));
            }
            check(LogRedactor.Redact(splitSb.ToString())
                    .Contains("<redacted-key>"),
                "mon0737 redact: split long secret");
        }
        finally { LogRedactor.ClearKnownSecretsForTests(); }
    }

    // Same directory via alias spellings (trailing slash, /./)
    // produced different cross-process mutex names, so two
    // hosts could append/fork concurrently.
    private static void MutexAlias(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            string plain = DualMonitor.MutexName();
            BugMonitor.OverrideLogsDir = dir + "/";
            string slash = DualMonitor.MutexName();
            BugMonitor.OverrideLogsDir = dir + "/./";
            string dot = DualMonitor.MutexName();
            BugMonitor.OverrideLogsDir = dir;
            check(plain == slash && plain == dot,
                "mon0737 mutex: alias spellings share one mutex");
        }
        finally { Cleanup(dir); }
    }

    // _lastCompleted was one unkeyed global: a terminal
    // particle from flow A attached to whichever request (B)
    // completed most recently.
    private static void JournalLastCompletedKeyed(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            string traceA = null, traceB = null;
            using (var doneA = new ManualResetEventSlim(false))
            using (var doneB = new ManualResetEventSlim(false))
            {
                Task flowA = Task.Run(() =>
                {
                    RuntimeDiagnosticJournal.BeginRequest(
                        "Excel", false, 5, 0, false);
                    traceA =
                        RuntimeDiagnosticJournal.CurrentTraceId;
                    RuntimeDiagnosticJournal.CompleteRequest(
                        "success", 1, 0, true);
                    doneA.Set();
                    doneB.Wait();
                    // Terminal particle in flow A after B also
                    // completed: must stay on A.
                    RuntimeDiagnosticJournal.Event(
                        "request_phase", null, "done",
                        null, null, "particle=flowA");
                });
                Task flowB = Task.Run(() =>
                {
                    doneA.Wait();
                    RuntimeDiagnosticJournal.BeginRequest(
                        "Word", false, 5, 0, false);
                    traceB =
                        RuntimeDiagnosticJournal.CurrentTraceId;
                    RuntimeDiagnosticJournal.CompleteRequest(
                        "success", 1, 0, true);
                    doneB.Set();
                });
                Task.WaitAll(flowA, flowB);
            }
            BugMonitor.FlushPending();
            string eventsPath = Path.Combine(dir, "logs",
                "runtime-events.jsonl");
            string particleTrace = null;
            if (File.Exists(eventsPath))
                foreach (string line in
                    File.ReadAllLines(eventsPath))
                {
                    if (!line.Contains("particle=flowA")) continue;
                    var o = JObject.Parse(line);
                    particleTrace = (string)o["traceId"];
                }
            check(traceA != null && traceB != null &&
                  traceA != traceB,
                "mon0737 journal: two traces distinct");
            check(particleTrace == traceA,
                "mon0737 journal: terminal particle keyed to " +
                "its own flow (got " + particleTrace + ")");
        }
        finally { Cleanup(dir); }
    }

    // All sinks fail during supersede-abandon: claim released
    // but BeginRequest overwrote the trace, losing the
    // terminal forever. It must retry once sinks recover.
    private static void JournalPendingTerminal(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        string blocker = Path.Combine(Path.GetTempPath(),
            "omnix-mon0737-blocker-" +
            Guid.NewGuid().ToString("N"));
        try
        {
            RuntimeDiagnosticJournal.BeginRequest(
                "Excel", false, 5, 0, false);
            string trace =
                RuntimeDiagnosticJournal.CurrentTraceId;
            // Replace the logs dir with a regular file (same
            // path, so pending queues survive): every sink
            // fails.
            Directory.Move(dir, blocker);
            File.WriteAllText(dir, "x");
            RuntimeDiagnosticJournal.BeginRequest(
                "Excel", false, 5, 0, false);
            string trace2 =
                RuntimeDiagnosticJournal.CurrentTraceId;
            // Sinks recover; next begin must flush the pending
            // terminal for the first trace.
            File.Delete(dir);
            Directory.Move(blocker, dir);
            RuntimeDiagnosticJournal.BeginRequest(
                "Excel", false, 5, 0, false);
            RuntimeDiagnosticJournal.CompleteRequest(
                "success", 1, 0, true);
            BugMonitor.FlushPending();
            string eventsPath = Path.Combine(dir, "logs",
                "runtime-events.jsonl");
            bool abortSeen = false;
            string bugPath = Path.Combine(dir,
                BugMonitor.FileName);
            if (File.Exists(bugPath))
            {
                var doc = JObject.Parse(
                    File.ReadAllText(bugPath));
                foreach (JObject ev in (JArray)doc["events"])
                    if ((string)ev["operation"] ==
                            "request_abort" &&
                        (string)ev["traceId"] == trace)
                        abortSeen = true;
            }
            if (File.Exists(eventsPath))
                foreach (string line in
                    File.ReadAllLines(eventsPath))
                {
                    var o = JObject.Parse(line);
                    if ((string)o["event"] == "request_abort" &&
                        (string)o["traceId"] == trace)
                        abortSeen = true;
                }
            check(trace != trace2 && abortSeen,
                "mon0737 journal: sink-fail terminal not lost");
        }
        finally
        {
            Cleanup(dir);
            try { File.Delete(blocker); } catch { }
        }
    }
}
