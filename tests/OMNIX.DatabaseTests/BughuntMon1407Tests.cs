using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-25 14:07. Backlog from 13:37: status
// classification after 80/64 truncation, debounce/pending
// dropped counting, redaction headroom vs very long secret,
// PageSetup numeric overflow, truncated-particle dedupe
// refresh, legacy bucket mapping, nested duplicate terminal.
// Fresh: bare numeric token= leak, legacy groupCount,
// sessionId refresh on dedupe merge.
internal static class BughuntMon1407Tests
{
    private static string FreshDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1407-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        BugMonitor.OverrideLogsDir = dir;
        BugMonitor.CurrentTraceId = null;
        BugMonitor.SimulateMutexFailureForTests = false;
        Logger.HostName = "Excel";
        Logger.OfficeVersion = "16.0";
        return dir;
    }

    private static JObject Doc()
    {
        BugMonitor.FlushPending();
        return JObject.Parse(File.ReadAllText(BugMonitor.BugFilePath));
    }

    private static List<JObject> Events(JObject doc, string operation)
    {
        var found = new List<JObject>();
        foreach (JToken token in (JArray)doc["events"])
        {
            var ev = token as JObject;
            if (ev != null &&
                BugMonitor.SafeString(ev["operation"]) == operation)
                found.Add(ev);
        }
        return found;
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Status classification after truncation: a long
        // status whose failure tail sat past the 64/80 cut was
        // stored as prefix+hash, so outcome/severity/summary
        // read it as neither failure nor critical.
        string longFailed = new string('x', 70) + "_failed";
        check(RuntimeDiagnosticJournal.IsFailureStatus(
                  BugMonitor.CleanToken(longFailed, 64)),
            "mon1407: truncated status keeps failure tail");
        check(!RuntimeDiagnosticJournal.IsFailureStatus(
                  BugMonitor.CleanToken(
                      new string('y', 70) + "_error_free", 64)),
            "mon1407 guard: truncated error_free stays non-failure");
        FreshDir();
        BugMonitor.RecordStructured("info", "provider",
            "long_status_probe", longFailed, "probe", null, 0,
            null, "Excel", "16.0", null, true);
        JObject doc1 = Doc();
        List<JObject> ev1 = Events(doc1, "long_status_probe");
        check(ev1.Count == 1 &&
              BugMonitor.SafeString(ev1[0]["outcome"]) == "failure" &&
              BugMonitor.SafeBool(ev1[0]["critical"]),
            "mon1407: long failed status outcome/critical at write");
        check(BugMonitor.SafeInt(
                  doc1["summary"]["failureCount"], -1) >= 1,
            "mon1407: summary counts long failed status");
        // Failure word in the MIDDLE, tail innocuous: only
        // classification on the original status can see it.
        FreshDir();
        BugMonitor.RecordStructured("info", "provider",
            "mid_status_probe",
            new string('z', 60) + "_failed_" + new string('w', 40),
            "probe", null, 0, null, "Excel", "16.0", null, true);
        List<JObject> ev1b = Events(Doc(), "mid_status_probe");
        check(ev1b.Count == 1 &&
              BugMonitor.SafeString(ev1b[0]["outcome"]) == "failure",
            "mon1407: mid-status failure word classified pre-cut");

        // 2. Pending-batch cap counted BATCHES, not events: a
        // drained deferred batch of 6 events dropped as "1"
        // in droppedByReason (an event-count breakdown).
        // EnqueuePendingLocked is private; reflection is the
        // only way to fill 1000 batches deterministically
        // (public persists drain-merge into one batch).
        FreshDir();
        MethodInfo enqueue = typeof(BugMonitor).GetMethod(
            "EnqueuePendingLocked",
            BindingFlags.NonPublic | BindingFlags.Static);
        lock (typeof(BugMonitor)) { }
        var firstBatch = new List<JObject>();
        for (int i = 0; i < 6; i++)
            firstBatch.Add(new JObject
            {
                ["operation"] = "pending_first_" + i,
                ["severity"] = "warning", ["status"] = "failed"
            });
        // Gate is private; EnqueuePendingLocked requires it.
        // The test thread is the only writer here, and the
        // pending timer retry only flushes (mutex healthy,
        // doc write of these minimal events is harmless).
        enqueue.Invoke(null, new object[] { firstBatch, null });
        for (int i = 0; i < 1000; i++)
            enqueue.Invoke(null, new object[]
            {
                new List<JObject>
                {
                    new JObject
                    {
                        ["operation"] = "pending_probe_" + i,
                        ["severity"] = "warning",
                        ["status"] = "failed"
                    }
                },
                null
            });
        check(BugMonitor.DroppedPendingBatchCount == 6,
            "mon1407: pending cap counts dropped events not batches");
        JObject doc2 = Doc();
        check(BugMonitor.SafeInt(
                  ((JObject)doc2["droppedByReason"])
                      ["pending_batch_cap"], -1) == 6,
            "mon1407: droppedByReason pending events persisted");
        // Deferred-info cap already counts events (guard).
        FreshDir();
        for (int i = 0; i < 1030; i++)
            BugMonitor.RecordStructured("info", "general",
                "deferred_cap_" + i, "recorded", "probe", null, 0,
                null, "Excel", "16.0", null, true);
        check(BugMonitor.DroppedDeferredInfoCount == 6,
            "mon1407 guard: deferred cap counts dropped events");
        BugMonitor.FlushPending();

        // 3. Redaction headroom vs very long registered secret:
        // CleanText/RedactRichText used a fixed 16384 window, so
        // a 20000-char secret straddling the kept region leaked
        // its kept prefix (Logger/journal already scale).
        LogRedactor.ClearKnownSecretsForTests();
        var secretSb = new StringBuilder();
        for (int i = 0; i < 2000; i++) secretSb.Append("Ab3d Ef7h ");
        string longSecret = secretSb.ToString();
        LogRedactor.RegisterKnownSecret(longSecret);
        FreshDir();
        BugMonitor.RecordStructured("warning", "provider",
            "headroom_probe", "failed",
            new string('p', 199) + " " + longSecret + " tail", null, 0,
            null, "Excel", "16.0", null, true);
        string doc3Text = Doc().ToString();
        check(!doc3Text.Contains("Ab3d Ef7h Ab3d"),
            "mon1407: long secret prefix not kept by CleanText");
        FreshDir();
        BugMonitor.RecordRich("warning", "provider",
            "headroom_rich", "failed", "probe", null, "Excel",
            "16.0", null, "chatText",
            new string('q', 31899) + " " + longSecret + " tail",
            52000, false, "groq", "m", null, null);
        string doc3bText = Doc().ToString();
        check(!doc3bText.Contains("Ab3d Ef7h Ab3d"),
            "mon1407: long secret prefix not kept by rich text");
        LogRedactor.ClearKnownSecretsForTests();

        // 4. PageSetup numeric overflow: (double)long.MaxValue
        // is 2^63, so the bound check passed and the cast
        // wrapped to long.MinValue; decimal lost precision
        // through double past 2^53.
        check(!PageSetupValue.Matches(long.MinValue,
                  9223372036854775808.0, PageSetupValue.Int, 0) &&
              PageSetupValue.Format(9223372036854775808.0,
                  PageSetupValue.Int) == "unknown",
            "mon1407: 2^63 double is not a long particle");
        check(PageSetupValue.Matches(9007199254740993L,
                  9007199254740993m, PageSetupValue.Int, 0) &&
              !PageSetupValue.Matches(9007199254740992L,
                  9007199254740993m, PageSetupValue.Int, 0),
            "mon1407: decimal int identity exact past 2^53");
        check(PageSetupValue.Matches(long.MinValue,
                  -9223372036854775808.0, PageSetupValue.Int, 0) &&
              PageSetupValue.Matches(2, 2.0, PageSetupValue.Int, 0) &&
              PageSetupValue.Matches(long.MaxValue,
                  (decimal)long.MaxValue, PageSetupValue.Int, 0),
            "mon1407 guard: in-range integral values still match");

        // 5. Truncated particles on dedupe merge: repeat's
        // truncated=True never refreshed the merged event;
        // stale detailTruncated survived a short repeat detail.
        FreshDir();
        RuntimeDiagnosticJournal.Event("test_models", null,
            "failed", 50, null, "provider=groq;truncated=False");
        RuntimeDiagnosticJournal.Event("test_models", null,
            "failed", 50, null,
            "provider=groq;truncated=True;originalChars=5000;" +
            "recordedChars=900");
        JObject doc5 = Doc();
        List<JObject> ev5 = Events(doc5, "test_models");
        check(ev5.Count == 1 &&
              BugMonitor.SafeBool(ev5[0]["truncated"]) &&
              BugMonitor.SafeInt(
                  doc5["summary"]["truncatedEvents"], -1) == 1,
            "mon1407: truncated repeat refreshes merged particle");
        FreshDir();
        RuntimeDiagnosticJournal.Event("detail_probe", null,
            "failed", 50, null,
            "provider=groq;pad=" + new string('x', 950));
        RuntimeDiagnosticJournal.Event("detail_probe", null,
            "failed", 50, null, "provider=groq");
        List<JObject> ev5b = Events(Doc(), "detail_probe");
        check(ev5b.Count == 1 &&
              !BugMonitor.SafeBool(ev5b[0]["detailTruncated"]),
            "mon1407: short repeat clears stale detailTruncated");

        // 6. Legacy bucket mapping: a pre-mon1337 persisted
        // aggregate (real other_omitted unescaped, bucket
        // other_omitted_2) fabricated disagreements against
        // the current naming for identical findings.
        var findings6 = new JArray();
        for (int i = 0; i < 254; i++)
            findings6.Add(new JObject
            {
                ["checkId"] = "a" + i.ToString("000"),
                ["category"] = "c", ["severity"] = "info",
                ["evidence"] = new JObject()
            });
        for (int i = 0; i < 5; i++)
            findings6.Add(new JObject
            {
                ["checkId"] = "other_omitted",
                ["category"] = "c", ["severity"] = "info",
                ["evidence"] = new JObject()
            });
        findings6.Add(new JObject
        {
            ["checkId"] = "yyy", ["category"] = "c",
            ["severity"] = "info", ["evidence"] = new JObject()
        });
        for (int i = 0; i < 7; i++)
            findings6.Add(new JObject
            {
                ["checkId"] = "zzz", ["category"] = "c",
                ["severity"] = "info", ["evidence"] = new JObject()
            });
        JObject cur6 = BugMonitorAudit.AuditAggregates(findings6);
        JObject prev6 = (JObject)cur6.DeepClone();
        prev6.Remove("byCheckVersion");
        var legacyByCheck = (JObject)((JObject)cur6["byCheck"])
            .DeepClone();
        legacyByCheck.Remove("other_omitted");
        legacyByCheck.Remove("other_omitted_real");
        legacyByCheck["other_omitted"] = 5;
        legacyByCheck["other_omitted_2"] = 7;
        prev6["byCheck"] = legacyByCheck;
        check(BugMonitor.SafeInt(BugMonitorAudit
                  .CompareAuditAggregates("prev", prev6, "cur", cur6)
                  ["disagreementCount"], -1) == 0,
            "mon1407: legacy bucket naming fabricates no disagreement");
        // Guard: a real change against the legacy snapshot
        // still disagrees (digest/severity facets compare).
        var findings6b = (JArray)findings6.DeepClone();
        findings6b.Add(new JObject
        {
            ["checkId"] = "a000", ["category"] = "c",
            ["severity"] = "error", ["evidence"] = new JObject()
        });
        check(BugMonitor.SafeInt(BugMonitorAudit
                  .CompareAuditAggregates("prev", prev6, "cur",
                      BugMonitorAudit.AuditAggregates(findings6b))
                  ["disagreementCount"], -1) >= 1,
            "mon1407 guard: real change vs legacy still disagrees");
        // Fresh: legacy aggregate without groupCount defaulted
        // to 0 and fabricated a group-count disagreement.
        JObject prev6c = (JObject)cur6.DeepClone();
        prev6c.Remove("groupCount");
        check(BugMonitor.SafeInt(BugMonitorAudit
                  .CompareAuditAggregates("prev", prev6c, "cur", cur6)
                  ["disagreementCount"], -1) == 0,
            "mon1407: legacy missing groupCount fabricates nothing");

        // 7. Nested duplicate terminal without trace token: a
        // duplicate inner Complete consumed the outer request.
        string dir7 = FreshDir();
        string loggerDir7 = Path.Combine(Path.GetTempPath(),
            "omnix-mon1407-logger-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(loggerDir7, "logs"));
        string oldBase = Logger.OverrideBaseDir;
        try
        {
            Logger.OverrideBaseDir = loggerDir7;
            RuntimeDiagnosticJournal.BeginRequest(
                "Excel", false, 1, 0, false);
            string outer = RuntimeDiagnosticJournal.CurrentTraceId;
            RuntimeDiagnosticJournal.BeginRequest(
                "Excel", false, 1, 0, false);
            string inner = RuntimeDiagnosticJournal.CurrentTraceId;
            RuntimeDiagnosticJournal.CompleteRequest(
                inner, "success", 0, 0, true);
            RuntimeDiagnosticJournal.CompleteRequest(
                inner, "success", 0, 0, true);
            RuntimeDiagnosticJournal.AbandonRequest(
                inner, "cancelled", null);
            check(RuntimeDiagnosticJournal.CurrentTraceId == outer,
                "mon1407: duplicate inner terminal spares outer");
            RuntimeDiagnosticJournal.CompleteRequest(
                outer, "success", 0, 0, true);
            string journal7 = File.ReadAllText(Path.Combine(
                loggerDir7, "logs", "runtime-events.jsonl"));
            int terminals7 = 0;
            foreach (string line in journal7.Split('\n'))
                if (line.Contains("\"event\":\"request_complete\"") ||
                    line.Contains("\"event\":\"request_abort\""))
                    terminals7++;
            check(terminals7 == 2 &&
                  RuntimeDiagnosticJournal.CurrentTraceId == "no-trace",
                "mon1407 guard: legit outer terminal still lands");
        }
        finally
        {
            Logger.OverrideBaseDir = oldBase;
            try { Directory.Delete(loggerDir7, true); } catch { }
        }

        // 8. Fresh: bare token=<digits> was protected as a
        // count assignment, leaking numeric credentials; real
        // counts (tokens=, total_tokens=) stay readable.
        string redacted8 = LogRedactor.RedactForExport(
            "token=123456789 tokens=3000 total_tokens=4096");
        check(!redacted8.Contains("123456789") &&
              redacted8.Contains("tokens=3000") &&
              redacted8.Contains("total_tokens=4096"),
            "mon1407: bare numeric token redacted, counts kept");
        string json8 = LogRedactor.RedactJsonText(
            "{\"token\":123456789,\"tokens\":3000}", true);
        check(!json8.Contains("123456789") &&
              json8.Contains("3000"),
            "mon1407: JSON bare numeric token redacted, count kept");

        // 9. Fresh: dedupe merge kept stale/absent sessionId
        // beside the refreshed traceId.
        FreshDir();
        BugMonitor.RecordStructured("warning", "provider",
            "session_probe", "failed", "probe", "provider=groq",
            0, null, "Excel", "16.0", null, true);
        BugMonitor.FlushPending();
        JObject doc9 = JObject.Parse(
            File.ReadAllText(BugMonitor.BugFilePath));
        foreach (JToken t in (JArray)doc9["events"])
        {
            var e = t as JObject;
            if (e != null && BugMonitor.SafeString(
                    e["operation"]) == "session_probe")
                e.Remove("sessionId");
        }
        File.WriteAllText(BugMonitor.BugFilePath, doc9.ToString());
        BugMonitor.RecordStructured("warning", "provider",
            "session_probe", "failed", "probe", "provider=groq",
            0, null, "Excel", "16.0", null, true);
        List<JObject> ev9 = Events(Doc(), "session_probe");
        check(ev9.Count == 1 &&
              BugMonitor.SafeInt(ev9[0]["repeatCount"], -1) == 2 &&
              BugMonitor.SafeString(ev9[0]["sessionId"]) ==
                  BugMonitor.CurrentSessionId,
            "mon1407: merged repeat refreshes sessionId");
        // 10. Fresh: negated failure statuses counted failures
        // (failureTail ran before negation).
        check(!RuntimeDiagnosticJournal.IsFailureStatus("no_failure") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("without_error") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("zero_error") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("no_timeout") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("not_cancelled") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("not_failed"),
            "mon1407: negated failure statuses are not failures");
        check(RuntimeDiagnosticJournal.IsFailureStatus("no_error_timeout") &&
              RuntimeDiagnosticJournal.IsFailureStatus("error_free_timeout") &&
              RuntimeDiagnosticJournal.IsFailureStatus("failover_failed"),
            "mon1407 guard: real failure tails stay failures");

        // 11. Fresh: AKIA decoy first match hid a second key
        // in diagnostic export.
        var analyzed11 = DiagnosticReport.Analyze(new[]
        {
            new JObject
            {
                ["event"] = "request_start",
                ["traceId"] = "0123456789abcdef",
                ["status"] = "start",
                ["stage"] = "akia_short_akia1234567890abcdef"
            }
        });
        check(!analyzed11.ToString().ToLowerInvariant()
                .Contains("akia1234567890abcdef"),
            "mon1407: second AKIA key after decoy not exported");

        // 12. Fresh: next user chat text inherited previous
        // completed request trace/provider.
        string dir12 = FreshDir();
        string loggerDir12 = Path.Combine(Path.GetTempPath(),
            "omnix-mon1407-chat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(loggerDir12, "logs"));
        string oldBase12 = Logger.OverrideBaseDir;
        try
        {
            Logger.OverrideBaseDir = loggerDir12;
            RuntimeDiagnosticJournal.BeginRequest(
                "Excel", false, 1, 0, false);
            string trace12 = RuntimeDiagnosticJournal.CurrentTraceId;
            RuntimeDiagnosticJournal.SetProvider("groq", "m1");
            RuntimeDiagnosticJournal.CompleteRequest(
                trace12, "success", 0, 0, true);
            RuntimeDiagnosticJournal.ChatText("user", "next prompt", null);
            JObject doc12 = Doc();
            List<JObject> chats12 = Events(doc12, "chat_text");
            check(chats12.Count == 1 &&
                  BugMonitor.SafeString(chats12[0]["traceId"]) ==
                      "no-trace",
                "mon1407: next chat text not attributed to prior trace");
            RuntimeDiagnosticJournal.UserVisibleOutcome(
                "error", "visible error", "provider_error", null);
            List<JObject> outcomes12 = Events(Doc(),
                "user_visible_outcome");
            check(outcomes12.Count == 1 &&
                  BugMonitor.SafeString(outcomes12[0]["traceId"]) ==
                      trace12,
                "mon1407 guard: terminal outcome joins completed trace");
        }
        finally
        {
            Logger.OverrideBaseDir = oldBase12;
            try { Directory.Delete(loggerDir12, true); } catch { }
        }

        // 13. Fresh: explicit rootCause 65-100 chars ignored,
        // diagnosed verified_success.
        var diag13 = MonitorIntelligence.Diagnose("provider", "call",
            "completed_verified",
            "rootCause=" + new string('a', 65));
        check(diag13.RootCause == new string('a', 65) &&
              diag13.Severity == "warning",
            "mon1407: 65-char explicit root cause diagnosed");

        // 14. Fresh: switch verb three words after noun missed.
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Provider is unavailable; please switch now") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Model is weak; switch it"),
            "mon1407: switch verb after noun caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model"),
            "mon1407 guard: waiting for model not forbidden");

        // 15. Fresh: plural lifecycle failures recorded info.
        check(BugMonitor.ContainsLifecycleFailure(
                  "3 errors occurred during startup") &&
              BugMonitor.ContainsLifecycleFailure(
                  "timeouts on load") &&
              !BugMonitor.ContainsLifecycleFailure("no errors") &&
              !BugMonitor.ContainsLifecycleFailure("0 errors"),
            "mon1407: plural lifecycle failures are failures");

        // 16. Fresh: capability host named total overwritten
        // by aggregate total.
        JObject counts16 = BugMonitorAudit.CapabilityCounts(
            new List<string[]>
            {
                new[] { "total", "a.b", "c", "d", "e" },
                new[] { "Excel", "a.c", "c", "d", "e" }
            });
        check(BugMonitor.SafeInt(counts16["total"], -1) == 2 &&
              BugMonitor.SafeInt(counts16["total_host"], -1) == 1 &&
              BugMonitor.SafeInt(counts16["Excel"], -1) == 1,
            "mon1407: host total kept apart from aggregate");

        // 17. Debounce starvation: flush decision must cap
        // total deferral age, not only quiet time.
        DateTime t0 = new DateTime(2026, 12, 25, 0, 0, 0,
            DateTimeKind.Utc);
        check(BugMonitor.DeferredFlushDue(t0,
                  t0.AddSeconds(10), t0.AddSeconds(10)) &&
              !BugMonitor.DeferredFlushDue(t0,
                  t0.AddMilliseconds(500), t0.AddMilliseconds(500)) &&
              BugMonitor.DeferredFlushDue(t0, t0,
                  t0.AddMilliseconds(1200)),
            "mon1407: deferred flush caps total age");

        // 18. Pending mega-batch: total pending events capped
        // (coalescing made one unbounded batch under sustained
        // mutex failure), drops counted per event.
        FreshDir();
        MethodInfo enqueue18 = typeof(BugMonitor).GetMethod(
            "EnqueuePendingLocked",
            BindingFlags.NonPublic | BindingFlags.Static);
        var mega = new List<JObject>();
        for (int i = 0; i < 5100; i++)
            mega.Add(new JObject
            {
                ["operation"] = "mega_probe_" + i,
                ["severity"] = "info", ["status"] = "recorded"
            });
        enqueue18.Invoke(null, new object[] { mega, null });
        check(BugMonitor.DroppedPendingBatchCount == 100 &&
              BugMonitor.PendingEventCount == 5000,
            "mon1407: pending events capped, drops counted");
        FreshDir();

        // 19. Split-secret pass skipped on huge windows.
        LogRedactor.ClearKnownSecretsForTests();
        LogRedactor.RegisterKnownSecret("Ab3dEf7hJk9mNp2q");
        string split19 = "A b 3 d E f 7 h J k 9 m N p 2 q";
        string big19 = split19 + " " + new string('x', 300000);
        check(!LogRedactor.Redact(big19).Contains(split19),
            "mon1407: split secret redacted in huge window");
        LogRedactor.ClearKnownSecretsForTests();
    }
}
