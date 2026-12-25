using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor-lane bug hunt 2026-12-24 09:37 Kabul.
internal static class BughuntMon0937Tests
{
    private static string FreshDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0937-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        BugMonitor.OverrideLogsDir = dir;
        Logger.HostName = "Excel";
        Logger.OfficeVersion = "16.0";
        BugMonitorAudit.ResetForTests();
        DualMonitor.Reset();
        Logger.OverrideBaseDir = dir;
        return dir;
    }

    private static void Cleanup(string dir)
    {
        BugMonitor.OverrideLogsDir = null;
        BugMonitorAudit.ResetForTests();
        DualMonitor.Reset();
        Logger.OverrideBaseDir = null;
        try { Directory.Delete(dir, true); } catch { }
    }

    public static void Run(Action<bool, string> check)
    {
        RedactorSkeleton(check);
        RedactorJwtSplit(check);
        RedactorSplitGaps(check);
        RedactorIbanPhone(check);
        RedactorOverRedaction(check);
        RedactorUnregister(check);
        CountsCaseAggregation(check);
        DualTransientAgeGate(check);
        DualUnreadableSegment(check);
        JournalStaleFlow(check);
        CountsExportBatch(check);
    }

    private static void CountsExportBatch(Action<bool, string> check)
    {
        // DiagnosticReport case variants must canonicalize,
        // not silently strip/merge hosts.
        string trace = "0123456789ABCDEF";
        var rows = new List<JObject>
        {
            new JObject { ["event"] = "request_start",
                ["traceId"] = trace,
                ["sessionId"] = "AAAAAAAAAAAAAAAA",
                ["host"] = "excel", ["status"] = "Start" },
            new JObject { ["event"] = "tool_execute_end",
                ["traceId"] = trace,
                ["sessionId"] = "AAAAAAAAAAAAAAAA",
                ["host"] = "excel", ["status"] = "Failed",
                ["provider"] = "Gemini", ["mode"] = "Agent",
                ["category"] = "Provider" },
            new JObject { ["event"] = "request_start",
                ["traceId"] = trace,
                ["sessionId"] = "AAAAAAAAAAAAAAAA",
                ["host"] = "word", ["status"] = "start" },
        };
        JObject report = DiagnosticReport.Analyze(rows);
        var requests = (JArray)report["requests"];
        bool excelHost = false, wordHost = false,
            failureFinding = false;
        foreach (JObject r in requests)
        {
            if ((string)r["host"] == "Excel") excelHost = true;
            if ((string)r["host"] == "Word") wordHost = true;
            foreach (JObject f in (JArray)r["findings"])
                if ((string)f["code"] == "recorded_failure")
                    failureFinding = true;
        }
        check(requests.Count == 2 && excelHost && wordHost,
            "mon0937 diag: case-variant hosts not merged (" +
            requests.Count + ")");
        check(failureFinding,
            "mon0937 diag: Failed status keeps failure finding");
        var summary = (JObject)report["summary"];
        check(summary["totalGroups"] != null &&
              (int)summary["totalGroups"] == 2 &&
              (int)summary["omittedGroups"] == 0 &&
              summary["distinctTraces"] != null,
            "mon0937 diag: group reconciliation fields");
        // CapabilityCounts host case aggregation.
        var counts = BugMonitorAudit.CapabilityCounts(
            new List<string[]>
            {
                new[] { "Excel", "a", "x", "y", "z" },
                new[] { "excel", "b", "x", "y", "z" },
            });
        check(counts["Excel"] != null &&
              (int)counts["Excel"] == 2 &&
              counts["excel"] == null,
            "mon0937 counts: capability host case (" +
            counts + ")");
        // Export scope label.
        string dir = FreshDir();
        try
        {
            JObject sendable = BugMonitor.BuildSendableReport();
            var scope = sendable["exportScope"] as JObject;
            check(scope != null &&
                  (string)scope["currentSessionId"] ==
                      BugMonitor.CurrentSessionId &&
                  scope["sessionCounters"] != null &&
                  scope["allTimeCounters"] != null,
                "mon0937 export: session scope labelled");
        }
        finally { Cleanup(dir); }
    }

    private static void RedactorSkeleton(Action<bool, string> check)
    {
        LogRedactor.ClearKnownSecretsForTests();
        try
        {
            LogRedactor.RegisterKnownSecret(
                "AbCd1234EfGh5678IjKl9012");
            check(!LogRedactor.RedactForExport(
                    "x \u0410bCd1234EfGh5678IjKl9012 y")
                    .Contains("bCd1234"),
                "mon0937 redactor: homoglyph registered secret");
            check(!LogRedactor.Redact(
                    "\u0430pi_key=AbCd1234EfGh5678")
                    .Contains("AbCd1234"),
                "mon0937 redactor: homoglyph keyword");
            check(!LogRedactor.Redact(
                    "s\u0301k-AbCd1234EfGh5678IjKl")
                    .Contains("AbCd1234"),
                "mon0937 redactor: combining-mark key");
            check(!LogRedactor.RedactForExport(
                    "\uFF53\uFF4B\uFF0D\uFF21\uFF42\uFF23\uFF44" +
                    "\uFF11\uFF12\uFF13\uFF14\uFF25\uFF46\uFF27" +
                    "\uFF48\uFF15\uFF16\uFF17\uFF18")
                    .Contains("\uFF21\uFF42"),
                "mon0937 redactor: fullwidth key");
            check(!LogRedactor.RedactForExport(
                    "\uFF41\uFF50\uFF49\uFF3F\uFF4B\uFF45\uFF59" +
                    "\uFF1D\uFF21\uFF42\uFF23\uFF44\uFF11\uFF12" +
                    "\uFF13\uFF14\uFF25\uFF46\uFF27\uFF48")
                    .Contains("\uFF21\uFF42"),
                "mon0937 redactor: fullwidth keyword");
            string fwMail = LogRedactor.RedactForExport(
                "\uFF41\uFF4C\uFF49\uFF20example.com");
            check(!fwMail.Contains("example") &&
                  !fwMail.Contains("\uFF41\uFF4C\uFF49"),
                "mon0937 redactor: fullwidth email");
            check(!LogRedactor.RedactForExport(
                    "\uFF10\uFF17\uFF10\uFF10\uFF11\uFF12\uFF13" +
                    "\uFF14\uFF15\uFF16")
                    .Contains("\uFF17\uFF10\uFF10"),
                "mon0937 redactor: fullwidth phone");
        }
        finally { LogRedactor.ClearKnownSecretsForTests(); }
    }

    private static void RedactorJwtSplit(Action<bool, string> check)
    {
        string jwt = "eyJhbGciOiJIUzI1NiJ9.\n" +
            "eyJzdWIiOiIxIn0.\n" +
            "SflKxwRJSMeKKF2QT4fwpMeJf36POk6yJV";
        check(!LogRedactor.Redact(jwt).Contains("eyJzdWI"),
            "mon0937 redactor: JWT newline segments");
        string wrapped = "eyJhbGciOiJIUzI1\nNiJ9." +
            "eyJzdWIiOiIxIn0.SflKxwRJSMeKKF2QT4fwpMeJf36POk6yJV";
        check(!LogRedactor.Redact(wrapped).Contains("eyJzdWI"),
            "mon0937 redactor: JWT mid-segment wrap");
        string jwe = "eyJhbGciOiJSU0EtT0FFUCJ9.abc123." +
            "def456.ghi789.jkl012";
        check(!LogRedactor.Redact(jwe).Contains("ghi789"),
            "mon0937 redactor: JWE extra segments");
    }

    private static void RedactorSplitGaps(Action<bool, string> check)
    {
        LogRedactor.ClearKnownSecretsForTests();
        try
        {
            LogRedactor.RegisterKnownSecret(
                "AbCd1234EfGh5678IjKl9012");
            check(!LogRedactor.Redact(
                    "AbCd|1234|EfGh|5678|IjKl|9012")
                    .Contains("EfGh"),
                "mon0937 redactor: pipe-split secret");
            check(!LogRedactor.Redact(
                    "> AbCd1234\n> EfGh5678\n> IjKl9012")
                    .Contains("EfGh"),
                "mon0937 redactor: quote-split secret");
            check(!LogRedactor.Redact(
                    "AbCd1234         EfGh5678IjKl9012")
                    .Contains("EfGh"),
                "mon0937 redactor: wide-gap split secret");
        }
        finally { LogRedactor.ClearKnownSecretsForTests(); }
    }

    private static void RedactorIbanPhone(Action<bool, string> check)
    {
        check(!LogRedactor.RedactForExport(
                "de89 3704 0044 0532 0130 00").Contains("3704"),
            "mon0937 redactor: lowercase IBAN");
        check(!LogRedactor.RedactForExport(
                "DE89-3704-0044-0532-0130-00").Contains("3704"),
            "mon0937 redactor: hyphenated IBAN");
        check(!LogRedactor.RedactForExport(
                "call 415-555-0132 now").Contains("555-0132"),
            "mon0937 redactor: bare NANP phone");
        check(!LogRedactor.RedactForExport(
                "call (415) 555-0132 now").Contains("555-0132"),
            "mon0937 redactor: parenthesised phone");
        check(LogRedactor.RedactForExport(
                "on 2026-12-24 done").Contains("2026-12-24"),
            "mon0937 redactor: date survives phone rule");
    }

    private static void RedactorOverRedaction(
        Action<bool, string> check)
    {
        string kept = LogRedactor.Redact(
            "tokens=4521 auth=oauth2 accessTokenCount=4521");
        check(kept.Contains("tokens=4521") &&
              kept.Contains("auth=oauth2") &&
              kept.Contains("accessTokenCount=4521"),
            "mon0937 redactor: counts/auth scheme survive (" +
            kept + ")");
        check(!LogRedactor.Redact("tokens=AbCd1234EfGh")
                .Contains("AbCd1234"),
            "mon0937 redactor: tokens secret still redacted");
    }

    private static void RedactorUnregister(Action<bool, string> check)
    {
        LogRedactor.ClearKnownSecretsForTests();
        try
        {
            LogRedactor.RegisterKnownSecret("AbCd1234EfGh5678");
            check(!LogRedactor.Redact("x AbCd1234EfGh5678 y")
                    .Contains("AbCd1234"),
                "mon0937 redactor: registered redacted");
            LogRedactor.UnregisterKnownSecret(
                "AbCd1234EfGh5678");
            check(LogRedactor.Redact("x AbCd1234EfGh5678 y")
                    .Contains("AbCd1234"),
                "mon0937 redactor: unregistered no longer redacted");
            // Variant forms go with the group.
            LogRedactor.RegisterKnownSecret("AbCd1234EfGh5678");
            string b64 = Convert.ToBase64String(
                System.Text.Encoding.UTF8.GetBytes(
                    "AbCd1234EfGh5678"));
            LogRedactor.UnregisterKnownSecret(
                "AbCd1234EfGh5678");
            check(LogRedactor.Redact("x " + b64 + " y")
                    .Contains(b64),
                "mon0937 redactor: unregister drops variants");
        }
        finally { LogRedactor.ClearKnownSecretsForTests(); }
    }

    private static JObject SummaryOf(params JObject[] events)
    {
        var arr = new JArray();
        foreach (JObject e in events) arr.Add(e);
        return (JObject)typeof(BugMonitor).GetMethod("Summary",
            System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Static)
            .Invoke(null, new object[] { arr, new JObject() });
    }

    private static JObject Ev(string host, string status,
        string category, string operation)
    {
        return new JObject
        {
            ["severity"] = "error", ["host"] = host,
            ["status"] = status, ["category"] = category,
            ["operation"] = operation,
            ["tsUtc"] = "2026-12-24T00:00:00.000Z",
            ["summary"] = "probe", ["durationMs"] = 5
        };
    }

    private static void CountsCaseAggregation(
        Action<bool, string> check)
    {
        JObject s = SummaryOf(
            Ev("Excel", "failed", "tool", "probe_op"),
            Ev("excel", "Failed", "Tool", "Probe_Op"),
            Ev("EXCEL", "FAILED", "TOOL", "PROBE_OP"));
        check(s["byHost"] != null &&
              ((JObject)s["byHost"]).Count == 1 &&
              (int)((JObject)s["byHost"]).First.First == 3,
            "mon0937 counts: byHost case aggregation (" +
            s["byHost"] + ")");
        check(((JObject)s["byStatus"]).Count == 1 &&
              (int)((JObject)s["byStatus"]).First.First == 3,
            "mon0937 counts: byStatus case aggregation (" +
            s["byStatus"] + ")");
        check(((JObject)s["byCategory"]).Count == 1 &&
              ((JObject)s["byOperation"]).Count == 1,
            "mon0937 counts: byCategory/byOperation case");
    }

    private static JObject DualEv(string id, string session,
        string ts)
    {
        return new JObject
        {
            ["id"] = id, ["sessionId"] = session, ["seq"] = 1,
            ["tsUtc"] = ts, ["severity"] = "error",
            ["category"] = "test", ["operation"] = "probe_op",
            ["status"] = "failed", ["outcome"] = "failure",
            ["fingerprint"] = "fp-" + id, ["host"] = "Excel",
            ["traceId"] = "no-trace"
        };
    }

    private static void DualTransientAgeGate(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            string old = DateTime.UtcNow.AddSeconds(-120)
                .ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
            string id = "mon0937pending1";
            DualMonitor.Record(DualEv(id,
                BugMonitor.CurrentSessionId, old));
            var deferred = (List<JObject>)typeof(BugMonitor)
                .GetField("DeferredInfo",
                    System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.Static)
                .GetValue(null);
            lock (deferred)
                deferred.Add(new JObject { ["id"] = id });
            try
            {
                JArray used;
                JObject dual = DualMonitor.CompareDualStable(
                    new JArray(),
                    delegate { return new JArray(); },
                    out used);
                var cmp = dual["comparison"] as JObject;
                check(cmp != null &&
                      cmp["transientOnlySecondCount"] != null &&
                      (long)cmp["transientOnlySecondCount"] == 1,
                    "mon0937 dual: pending identity beats age gate");
            }
            finally
            {
                lock (deferred)
                    deferred.RemoveAll(
                        e => (string)e["id"] == id);
            }
        }
        finally { Cleanup(dir); }
    }

    private static void DualUnreadableSegment(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            string ts = "2026-12-24T00:00:00.000Z";
            DualMonitor.Record(DualEv("u1",
                "0123456789abcdef", ts));
            string second = Path.Combine(dir,
                "omnix-bugs-second.jsonl");
            File.Move(second, second + ".1");
            using (var hold = new FileStream(second + ".1",
                FileMode.Open, FileAccess.ReadWrite,
                FileShare.None))
            {
                JArray used;
                JObject dual = DualMonitor.CompareDualStable(
                    new JArray(),
                    delegate { return new JArray(); },
                    out used);
                var cmp = dual["comparison"] as JObject;
                check(cmp != null &&
                      cmp["unreadableSegmentCount"] != null &&
                      (long)cmp["unreadableSegmentCount"] == 1 &&
                      (long)cmp["malformedSecondLines"] == 0,
                    "mon0937 dual: unreadable segment counted " +
                    "separately, not malformed (" + cmp + ")");
                check(dual["snapshotTransient"] != null &&
                      (bool)dual["snapshotTransient"],
                    "mon0937 dual: unreadable snapshot transient");
            }
        }
        finally { Cleanup(dir); }
    }

    private static void JournalStaleFlow(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            // Request A completes normally.
            RuntimeDiagnosticJournal.BeginRequest(
                "Excel", true, 10, 0, false);
            string traceA = BugMonitor.CurrentTraceId;
            RuntimeDiagnosticJournal.CompleteRequest(
                "success", 1, 0, true);
            // Request B: force every sink to fail by making the
            // logs dir a file, then complete -> queued pending.
            RuntimeDiagnosticJournal.BeginRequest(
                "Excel", true, 10, 0, false);
            string traceB = BugMonitor.CurrentTraceId;
            string logs = Path.Combine(dir, "logs");
            string moved = Path.Combine(dir, "logs-moved");
            bool movedOk = false;
            try
            {
                if (Directory.Exists(logs))
                {
                    Directory.Move(logs, moved);
                    movedOk = true;
                }
                File.WriteAllText(logs, "blocked");
                RuntimeDiagnosticJournal.CompleteRequest(
                    "success", 1, 0, true);
            }
            finally
            {
                try { File.Delete(logs); } catch { }
                if (movedOk)
                    try { Directory.Move(moved, logs); }
                    catch { }
            }
            // Terminal particle after B must carry B's trace,
            // not A's (stale last-completed).
            RuntimeDiagnosticJournal.Event("request_phase",
                null, "heartbeat", 5, null,
                "phase=provider;waitingFor=provider");
            BugMonitor.FlushPending();
            string foundTrace = null;
            string path = Path.Combine(logs,
                "runtime-events.jsonl");
            if (File.Exists(path))
                foreach (string line in File.ReadAllLines(path))
                {
                    JObject o;
                    try { o = JObject.Parse(line); }
                    catch { continue; }
                    if ((string)o["event"] == "request_phase")
                        foundTrace = (string)o["traceId"];
                }
            check(foundTrace == traceB,
                "mon0937 journal: queued terminal particles " +
                "keep own trace (got " + foundTrace +
                ", want " + traceB + ", A=" + traceA + ")");
        }
        finally { Cleanup(dir); }
    }
}
