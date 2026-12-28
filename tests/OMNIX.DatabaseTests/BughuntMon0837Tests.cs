using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor-lane bug hunt 2026-12-24 08:37 Kabul.
internal static class BughuntMon0837Tests
{
    private static string FreshDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0837-" + Guid.NewGuid().ToString("N"));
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
        // HEAD harness: OverrideBaseDir also sets the
        // overridden flag the raw _baseDir field bypassed.
        Logger.OverrideBaseDir = dir;
    }

    private static List<JObject> ReadEvents(string dir)
    {
        var rows = new List<JObject>();
        string path = Path.Combine(dir, "logs",
            "runtime-events.jsonl");
        if (!File.Exists(path)) return rows;
        foreach (string line in File.ReadAllLines(path))
        {
            if (line.Trim().Length == 0) continue;
            try { rows.Add(JObject.Parse(line)); }
            catch { rows.Add(new JObject
                { ["event"] = "__malformed__" }); }
        }
        return rows;
    }

    public static void Run(Action<bool, string> check)
    {
        JournalConcurrentPendingRetry(check);
        JournalPendingEvictionCounted(check);
        JournalSameHostAmbiguity(check);
        JournalHugeTokenAndDetail(check);
        RedactorExportLocalPhone(check);
        RedactorLongSecretVariants(check);
        TornTailAppend(check);
        DualHealAndReplacement(check);
        RedactorHunterBatch(check);
        CountsHunterBatch(check);
    }

    // Reflection helpers: the all-sinks-fail queue is only
    // reachable when BugMonitor's 1000-batch pending queue is
    // also full, so drive Queue/RetryPendingTerminal directly.
    private static object MakeTraceState(string traceId)
    {
        var type = typeof(RuntimeDiagnosticJournal)
            .GetNestedType("TraceState",
                System.Reflection.BindingFlags.NonPublic);
        object state = Activator.CreateInstance(type);
        type.GetField("TraceId").SetValue(state, traceId);
        type.GetField("Host").SetValue(state, "Excel");
        object claim = type.GetField("TerminalClaim")
            .GetValue(state);
        claim.GetType().GetField("Value").SetValue(claim, 1);
        return state;
    }

    private static void QueuePending(object state)
    {
        typeof(RuntimeDiagnosticJournal)
            .GetMethod("QueuePendingTerminal",
                System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Static)
            .Invoke(null, new object[]
            {
                state, "request_abort", "failed", 5L,
                null, "outcome=failure"
            });
    }

    private static void RetryPending()
    {
        typeof(RuntimeDiagnosticJournal)
            .GetMethod("RetryPendingTerminals",
                System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Static)
            .Invoke(null, null);
    }

    // Parallel retries of one queued terminal: exactly one
    // terminal line for the trace may land.
    private static void JournalConcurrentPendingRetry(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            string trace = "mon0837pendingtrace01";
            QueuePending(MakeTraceState(trace));
            var tasks = new Task[8];
            for (int i = 0; i < tasks.Length; i++)
                tasks[i] = Task.Run(() => RetryPending());
            Task.WaitAll(tasks);
            BugMonitor.FlushPending();
            int terminals = 0;
            foreach (JObject o in ReadEvents(dir))
                if ((string)o["event"] == "request_abort" &&
                    (string)o["traceId"] == trace)
                    terminals++;
            check(terminals == 1,
                "mon0837 journal: concurrent pending retry " +
                "exactly once (got " + terminals + ")");
        }
        finally { Cleanup(dir); }
    }

    // 17 queued terminals overflow the 16-cap: the evicted
    // oldest must be counted (orphan delta), never silent,
    // and the surviving 16 land on retry.
    private static void JournalPendingEvictionCounted(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            int orphansBefore =
                RuntimeDiagnosticJournal.OrphanTerminalCount;
            for (int i = 0; i < 17; i++)
                QueuePending(MakeTraceState(
                    "mon0837evict" + i.ToString("D2")));
            int delta =
                RuntimeDiagnosticJournal.OrphanTerminalCount -
                orphansBefore;
            check(delta >= 1,
                "mon0837 journal: pending eviction counted " +
                "(delta " + delta + ")");
            RetryPending();
            BugMonitor.FlushPending();
            int aborts = 0;
            foreach (JObject o in ReadEvents(dir))
                if ((string)o["event"] == "request_abort" &&
                    ((string)o["traceId"] ?? "")
                        .StartsWith("mon0837evict"))
                    aborts++;
            check(aborts == 16,
                "mon0837 journal: 16 pending terminals land " +
                "after recovery (got " + aborts + ")");
        }
        finally { Cleanup(dir); }
    }

    // Two same-host completions inside the window: a third
    // flow's terminal particle must not guess the newest.
    private static void JournalSameHostAmbiguity(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            for (int i = 0; i < 2; i++)
                Task.Run(() =>
                {
                    RuntimeDiagnosticJournal.BeginRequest(
                        "Excel", false, 5, 0, false);
                    RuntimeDiagnosticJournal.CompleteRequest(
                        "success", 1, 0, true);
                }).Wait();
            string particleTrace = null;
            Task.Run(() =>
            {
                // Fresh flow: no own last-completed.
                var field = typeof(RuntimeDiagnosticJournal)
                    .GetField("_lastCompleted",
                        System.Reflection.BindingFlags
                            .NonPublic |
                        System.Reflection.BindingFlags.Static);
                object asyncLocal = field.GetValue(null);
                asyncLocal.GetType()
                    .GetProperty("Value")
                    .SetValue(asyncLocal, null);
                RuntimeDiagnosticJournal.Event(
                    "request_phase", null, "done",
                    null, null, "particle=thirdflow");
            }).Wait();
            BugMonitor.FlushPending();
            foreach (JObject o in ReadEvents(dir))
                if (((string)o["detail"] ?? "")
                        .Contains("particle=thirdflow"))
                    particleTrace = (string)o["traceId"];
            check(particleTrace == "no-trace",
                "mon0837 journal: same-host ambiguity not " +
                "guessed (got " + particleTrace + ")");
        }
        finally { Cleanup(dir); }
    }

    // Multi-MB tool name / detail must be window-capped
    // before redaction scans under the sink gate.
    private static void JournalHugeTokenAndDetail(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            RuntimeDiagnosticJournal.BeginRequest(
                "Excel", false, 5, 0, false);
            string hugeTool = "tool_" +
                new string('a', 2000000);
            string hugeDetail = "capability=probe; " +
                new string('b', 2000000);
            var watch = System.Diagnostics.Stopwatch
                .StartNew();
            RuntimeDiagnosticJournal.Event(
                "tool_call", hugeTool, "done",
                5, null, hugeDetail);
            watch.Stop();
            RuntimeDiagnosticJournal.CompleteRequest(
                "success", 1, 0, true);
            BugMonitor.FlushPending();
            bool capped = false;
            foreach (JObject o in ReadEvents(dir))
                if ((string)o["event"] == "tool_call")
                    capped =
                        ((string)o["tool"] ?? "").Length <= 100 &&
                        ((string)o["detail"] ?? "").Length <= 900;
            check(capped && watch.ElapsedMilliseconds < 10000,
                "mon0837 journal: huge token/detail capped " +
                "fast (" + watch.ElapsedMilliseconds + "ms)");
        }
        finally { Cleanup(dir); }
    }

    // Export PII: Afghan local-format phone and Persian-digit
    // phone/card must not survive.
    private static void RedactorExportLocalPhone(
        Action<bool, string> check)
    {
        string local = LogRedactor.RedactForExport(
            "call 0700 123 456 or 0799-876-5432 end");
        check(!local.Contains("0700") &&
              !local.Contains("0799"),
            "mon0837 redact: export local phone (" +
            local + ")");
        string fa = LogRedactor.RedactForExport(
            "تماس ۰۷۰۰۱۲۳۴۵۶ کارت ۴۱۱۱ ۱۱۱۱ ۱۱۱۱ ۱۱۱۱");
        check(!fa.Contains("۰۷۰۰") && !fa.Contains("۴۱۱۱"),
            "mon0837 redact: export persian-digit phone/card");
        string keep = LogRedactor.RedactForExport(
            "date 2026-12-24 count 1234567 seq 42");
        check(keep.Contains("2026-12-24") &&
              keep.Contains("1234567"),
            "mon0837 redact: export keeps date/counts");
    }

    // Registered secret longer than 512 chars (JWT-style key):
    // base64/hex encodings must still be redacted.
    private static void RedactorLongSecretVariants(
        Action<bool, string> check)
    {
        LogRedactor.ClearKnownSecretsForTests();
        try
        {
            var sb = new StringBuilder();
            for (int i = 0; i < 40; i++)
                sb.Append("AbCd1234EfGh5678");
            string secret = sb.ToString(); // 640 chars
            LogRedactor.RegisterKnownSecret(secret);
            string b64 = Convert.ToBase64String(
                Encoding.UTF8.GetBytes(secret));
            string hex = BitConverter.ToString(
                Encoding.UTF8.GetBytes(secret))
                .Replace("-", "").ToLowerInvariant();
            check(!LogRedactor.Redact("x " + b64 + " y")
                    .Contains(b64.Substring(0, 60)),
                "mon0837 redact: long secret base64");
            check(!LogRedactor.Redact("x " + hex + " y")
                    .Contains(hex.Substring(0, 60)),
                "mon0837 redact: long secret hex");
        }
        finally { LogRedactor.ClearKnownSecretsForTests(); }
    }

    // Crash-torn final line (no newline): the next append
    // must not glue onto it and destroy both records.
    private static void TornTailAppend(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            string logs = Path.Combine(dir, "logs");
            Directory.CreateDirectory(logs);
            string path = Path.Combine(logs,
                "runtime-events.jsonl");
            File.WriteAllText(path,
                "{\"seq\":1,\"event\":\"requ");
            RuntimeDiagnosticJournal.BeginRequest(
                "Excel", false, 5, 0, false);
            RuntimeDiagnosticJournal.CompleteRequest(
                "success", 1, 0, true);
            BugMonitor.FlushPending();
            int malformed = 0, starts = 0;
            foreach (JObject o in ReadEvents(dir))
            {
                if ((string)o["event"] == "__malformed__")
                    malformed++;
                if ((string)o["event"] == "request_start")
                    starts++;
            }
            check(starts == 1 && malformed <= 1,
                "mon0837 journal: torn tail not glued " +
                "(starts " + starts + ", malformed " +
                malformed + ")");
        }
        finally { Cleanup(dir); }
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

    private static void DualHealAndReplacement(
        Action<bool, string> check)
    {
        string ts = "2026-12-22T00:00:00.000Z";
        // Backup heal: current seq1 beside .1 seq3, adoption
        // appends seq4/prevHash=h3 into current; comparison
        // must not permanently disagree.
        string dir = FreshDir();
        try
        {
            DualMonitor.Record(DualEv("a", ts));
            string second = Path.Combine(dir,
                "omnix-bugs-second.jsonl");
            string seq1Copy = File.ReadAllText(second);
            DualMonitor.Record(DualEv("b", ts));
            DualMonitor.Record(DualEv("c", ts));
            File.Move(second, second + ".1");
            File.WriteAllText(second, seq1Copy);
            DualMonitor.Reset();
            DualMonitor.Record(DualEv("d", ts));
            var primary = new JArray
            {
                DualEv("a", ts), DualEv("b", ts),
                DualEv("c", ts), DualEv("d", ts)
            };
            JObject dual = DualMonitor.CompareAndExport(
                primary, 0, null);
            var cmp = (JObject)dual["comparison"];
            check((long)cmp["dualSeqGaps"] == 0 &&
                  (long)cmp["hashChainBreaks"] == 0,
                "mon0837 dual: backup heal compares clean " +
                "(gaps " + cmp["dualSeqGaps"] + " breaks " +
                cmp["hashChainBreaks"] + ")");
            // Healed torn tail mid-segment is incomplete,
            // not malformed.
            File.AppendAllText(second,
                "{\"dualSeq\":5,\"id\":\"torn\"");
            DualMonitor.Reset();
            DualMonitor.Record(DualEv("e", ts));
            primary.Add(DualEv("e", ts));
            dual = DualMonitor.CompareAndExport(primary, 0, null);
            cmp = (JObject)dual["comparison"];
            check((long)cmp["malformedSecondLines"] == 0 &&
                  (long)dual["incompleteTailLines"] >= 1,
                "mon0837 dual: healed torn tail incomplete " +
                "(malformed " + cmp["malformedSecondLines"] +
                ")");
            // Offset ts hashes consistently.
            DualMonitor.Record(DualEv("f",
                "2026-12-22T04:30:00.000+04:30"));
            primary.Add(DualEv("f",
                "2026-12-22T04:30:00.000+04:30"));
            dual = DualMonitor.CompareAndExport(primary, 0, null);
            cmp = (JObject)dual["comparison"];
            check((long)cmp["hashChainBreaks"] == 0,
                "mon0837 dual: offset ts chain verifies");
        }
        finally { Cleanup(dir); }

        // Longer replacement stream ending at lower seq:
        // stale seq/Seen must reset, next record adopts tail.
        dir = FreshDir();
        try
        {
            for (int i = 0; i < 5; i++)
                DualMonitor.Record(DualEv("old" + i, ts));
            string second = Path.Combine(dir,
                "omnix-bugs-second.jsonl");
            var replacement = new StringBuilder();
            var line = DualEv("x", ts);
            line["dualSeq"] = 2;
            line["hash"] = "hrepl";
            line["prevHash"] = "h1";
            string one = line.ToString(
                Newtonsoft.Json.Formatting.None);
            // Pad longer than the 5-record stream.
            line["fingerprint"] = new string('p', 4000);
            replacement.AppendLine(line.ToString(
                Newtonsoft.Json.Formatting.None));
            File.WriteAllText(second, replacement.ToString());
            DualMonitor.Record(DualEv("new1", ts));
            string[] lines = File.ReadAllLines(second);
            var last = JObject.Parse(lines[lines.Length - 1]);
            check((long)last["dualSeq"] == 3 &&
                  (string)last["prevHash"] == "hrepl",
                "mon0837 dual: longer replacement adopted " +
                "(seq " + last["dualSeq"] + ")");
        }
        finally { Cleanup(dir); }
    }

    private static void RedactorHunterBatch(
        Action<bool, string> check)
    {
        LogRedactor.ClearKnownSecretsForTests();
        try
        {
            LogRedactor.RegisterKnownSecret(
                "AbCd1234EfGh5678IjKl9012MnOp3456");
            check(!LogRedactor.Redact(
                    "AbCd1234:EfGh5678:IjKl9012:MnOp3456")
                    .Contains("EfGh5678") &&
                  !LogRedactor.Redact(
                    "AbCd1234.EfGh5678_IjKl9012,MnOp3456")
                    .Contains("EfGh5678"),
                "mon0837 redact: chunked known secret");
            string fullPct = "";
            foreach (char c in "AbCd1234EfGh5678")
                fullPct += "%" + ((int)c).ToString("X2");
            LogRedactor.RegisterKnownSecret(
                "AbCd1234EfGh5678");
            check(!LogRedactor.Redact("x " + fullPct + " y")
                    .Contains("%41%62"),
                "mon0837 redact: full percent secret");
            check(!LogRedactor.Redact(
                    "sk=2DAbCd1234EfGh5678")
                    .Contains("AbCd1234") ||
                  !LogRedactor.Redact(
                    "x sk-" + "AbCd1234EfGh5678 y")
                    .Contains("AbCd1234"),
                "mon0837 redact: quoted-printable secret");
        }
        finally { LogRedactor.ClearKnownSecretsForTests(); }

        foreach (string sample in new[]
        {
            "pass=Hunter2Secret99",
            "session_cookie=AbCd1234EfGh5678",
            "api_tokens=AbCd1234EfGh5678",
            "code_verifier=AbCd1234EfGh5678IjKl9012",
            "salt=AbCd1234EfGh5678",
            "api%5Fkey=AbCd1234EfGh5678",
            "api_key%253DAbCd1234EfGh5678",
            "Basic dXNlcjpwYXNz",
            "eyJhbGc=.eyJzdWI=.c2ln"
        })
            check(!LogRedactor.Redact(sample)
                    .Contains("AbCd1234") &&
                  !LogRedactor.Redact(sample)
                    .Contains("Hunter2") &&
                  !LogRedactor.Redact(sample)
                    .Contains("dXNlcjpwYXNz") &&
                  !LogRedactor.Redact(sample)
                    .Contains("eyJzdWI"),
                "mon0837 redact: " + sample.Split('=')[0]);

        string pii = LogRedactor.RedactForExport(
            "iban DE89 3704 0044 0532 0130 00 " +
            "mac AA-BB-CC-DD-EE-FF card 4111.1111.1111.1111 " +
            "phone +98 (912) 345 6789 mail ali@localhost " +
            "ts 2026-12-24T09:02:55.123+04:30 file LogRedactor.cs");
        check(!pii.Contains("DE89") && !pii.Contains("AA-BB") &&
              !pii.Contains("4111") && !pii.Contains("912") &&
              !pii.Contains("ali@") &&
              pii.Contains("T09:02:55") &&
              pii.Contains("LogRedactor.cs"),
            "mon0837 redact: export iban/mac/card/phone/" +
            "email, keeps ts/file (" + pii + ")");
        string path = LogRedactor.RedactForExport(
            @"C:\\Users\\Ali Smith\\Documents\\salary.xlsx and $env:USERPROFILE\Documents\salary.xlsx");
        check(!path.Contains("Ali Smith") &&
              !path.Contains("salary"),
            "mon0837 redact: export escaped/env paths");
    }

    private static void CountsHunterBatch(
        Action<bool, string> check)
    {
        // Intelligence zero-count negations.
        var diag = MonitorIntelligence.Diagnose(
            "tool", "op", "success", "mismatchCount=0");
        check(diag != null &&
              diag.RootCause == "verified_success",
            "mon0837 intelligence: mismatchCount=0 success");
        diag = MonitorIntelligence.Diagnose(
            "tool", "op", "success", "ambiguousCount=0");
        check(diag != null &&
              diag.RootCause == "verified_success",
            "mon0837 intelligence: ambiguousCount=0 success");
        diag = MonitorIntelligence.Diagnose(
            "tool", "op", "success", "failed: 0");
        check(diag != null &&
              diag.RootCause == "verified_success",
            "mon0837 intelligence: failed colon zero");

        // Capability counts reserved host.
        var rows = new List<string[]>
        {
            new[] { "total", "cap1", "a", "b", "c" },
            new[] { "Excel", "cap2", "a", "b", "c" }
        };
        JObject counts = BugMonitorAudit.CapabilityCounts(rows);
        check((int)counts["total"] == 2 &&
              (int)counts["host:total"] == 1 &&
              (int)counts["Excel"] == 1,
            "mon0837 audit: capability host total reserved");
    }
}
