using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-23 17:37 (base aa10339): fresh bugs in the Bug
// Record Monitor itself, beyond the beb0f1e lane fixes still pending
// integration. Each check pins one root-cause fix.
internal static class BughuntMon1737Tests
{
    private static string FreshDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1737-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        BugMonitor.OverrideLogsDir = dir;
        Logger.HostName = "Excel";
        Logger.OfficeVersion = "16.0";
        return dir;
    }

    private static JObject Doc()
    {
        BugMonitor.FlushPending();
        return JObject.Parse(File.ReadAllText(BugMonitor.BugFilePath));
    }

    private static JObject FindEvent(JObject doc, string operation)
    {
        JObject found = null;
        foreach (JToken token in (JArray)doc["events"])
        {
            var ev = token as JObject;
            if (ev != null && (string)ev["operation"] == operation)
                found = ev;
        }
        return found;
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Rich JSON lines 20k-64k were sliced at the 20k log cap.
        string payload = "";
        for (int i = 0; i < 6000; i++) payload += "word ";
        string json = "{\"chatText\":\"" + payload + "\"}";
        string capped = Logger.RedactCapped(json,
            Logger.MaxJsonLineChars);
        bool parseable = false;
        try { parseable = JObject.Parse(capped)["chatText"] != null; }
        catch { }
        check(json.Length > 20000 && capped.Length > 20000 &&
              parseable,
            "mon1737: rich JSON line not sliced at 20k log cap");
        check(Logger.RedactCapped(json).Length <= 20020,
            "mon1737: plain log lines keep the 20k cap");

        // 2. DiagnosticReport dropped tsUtc parsed as a Date token.
        var parsedLine = JObject.Parse(
            "{\"event\":\"request_start\",\"traceId\":\"0123456789abcdef\"," +
            "\"status\":\"start\",\"tsUtc\":\"2026-12-23T10:00:00.000Z\"}");
        JObject report = DiagnosticReport.Analyze(
            new List<JObject> { parsedLine });
        check(report["requests"][0]["timeline"][0]["tsUtc"] != null,
            "mon1737: diagnostic export keeps Date-token tsUtc");

        // 3. Stage without end is flagged even with a terminal event.
        string trace = "0123456789abcdef";
        JObject stageReport = DiagnosticReport.Analyze(new List<JObject>
        {
            new JObject { ["event"] = "request_start",
                ["traceId"] = trace, ["status"] = "start" },
            new JObject { ["event"] = "tool_execute_start",
                ["traceId"] = trace, ["status"] = "start",
                ["tool"] = "build_database" },
            new JObject { ["event"] = "request_complete",
                ["traceId"] = trace, ["status"] = "success" }
        });
        check(stageReport.ToString().Contains("stage_without_end_event"),
            "mon1737: stage without end flagged despite terminal event");

        // 4. Finding cap is counted, not silent.
        var many = new List<JObject>();
        for (int i = 0; i < 300; i++)
            many.Add(new JObject { ["event"] = "provider_response",
                ["traceId"] = trace, ["status"] = "error" });
        JObject manyReport = DiagnosticReport.Analyze(many);
        check(((JArray)manyReport["requests"][0]["findings"]).Count == 256 &&
              (int)manyReport["requests"][0]["omittedFindings"] == 44,
            "mon1737: omitted findings counted past the 256 cap");

        // 5. Specific diagnostic codes are reachable.
        JObject specific = DiagnosticReport.Analyze(new List<JObject>
        {
            new JObject { ["event"] = "write_verification",
                ["traceId"] = trace, ["status"] = "incomplete" },
            new JObject { ["event"] = "page_setup",
                ["traceId"] = trace, ["status"] = "apply_failed" }
        });
        check((int)specific["summary"]["result_not_verified"] == 1 &&
              (int)specific["summary"]["page_setup_warning_continued"] == 1,
            "mon1737: result_not_verified/page_setup codes reachable");

        // 6. Negated fatal/failed phrasing is not fatal/warning.
        check(!BugMonitor.ContainsFatal("non-fatal glitch recovered") &&
              BugMonitor.ContainsFatal("FATAL: add-in died") &&
              !BugMonitor.ContainsRealFailure("Self-check passed: 0 failed") &&
              BugMonitor.ContainsRealFailure("pane load failed"),
            "mon1737: non-fatal/0-failed not fatal or failure");
        FreshDir();
        BugMonitor.RecordLifecycle("startup",
            "Self-check passed: 0 failed, non-fatal warnings only",
            "Excel", "16.0");
        BugMonitor.RecordError("provider_call",
            "non-fatal provider glitch recovered",
            new InvalidOperationException("boom"), "Excel", "16.0");
        JObject doc6 = Doc();
        JObject life = FindEvent(doc6, "startup");
        JObject err = FindEvent(doc6, "provider_call");
        check(life != null && (string)life["severity"] == "info" &&
              err != null && (string)err["severity"] == "error",
            "mon1737: lifecycle/error severity honors negation");

        // 7. Diagnosis: success + sheet/length detail is not an error;
        //    a bare length= count is not finish_length.
        check(MonitorIntelligence.Diagnose("request",
                "request_complete", "success",
                "sheet=Data;length=123;pane=shown").RootCause ==
                "verified_success" &&
              MonitorIntelligence.Diagnose("provider", "round",
                "failed", "length=123").RootCause !=
                "model_text_no_write" &&
              MonitorIntelligence.Diagnose("provider", "round",
                "length", "").RootCause == "model_text_no_write",
            "mon1737: diagnosis not fooled by sheet/length substrings");

        // 8. Negated/recovered/imperfection statuses are not failures.
        check(!RuntimeDiagnosticJournal.IsFailureStatus("error_free") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("no_error") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("nonempty") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("failover_recovered") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("observed") &&
              RuntimeDiagnosticJournal.IsFailureStatus("apply_failed"),
            "mon1737: negated statuses are not failure statuses");

        // 9. Imperfection alone: no failureCount, no lastFailure.
        FreshDir();
        RuntimeDiagnosticJournal.Imperfection("contrast", "chat",
            "dark", "light", null);
        JObject doc9 = Doc();
        check((int)doc9["summary"]["failureCount"] == 0 &&
              doc9["summary"]["lastFailure"] == null,
            "mon1737: imperfection is not counted as a failure");

        // 10. lastFailure follows lastSeenUtc (deduped repeat), and
        //     root-cause omission past 20 is counted.
        string dir10 = FreshDir();
        var seeded = new JArray();
        seeded.Add(new JObject
        {
            ["severity"] = "error", ["category"] = "provider",
            ["operation"] = "provider_call", ["status"] = "timeout",
            ["summary"] = "first failure, repeated later",
            ["tsUtc"] = "2026-12-23T10:00:00.000Z",
            ["lastSeenUtc"] = "2026-12-23T10:09:00.000Z",
            ["repeatCount"] = 5
        });
        seeded.Add(new JObject
        {
            ["severity"] = "error", ["category"] = "tool",
            ["operation"] = "tool_execute_end", ["status"] = "failed",
            ["summary"] = "second failure",
            ["tsUtc"] = "2026-12-23T10:05:00.000Z",
            ["lastSeenUtc"] = "2026-12-23T10:05:00.000Z",
            ["repeatCount"] = 1
        });
        for (int i = 0; i < 25; i++)
            seeded.Add(new JObject
            {
                ["severity"] = "warning", ["category"] = "tool",
                ["operation"] = "op_" + i, ["status"] = "failed",
                ["summary"] = "cause " + i,
                ["detail"] = "detail=" + i,
                ["tsUtc"] = "2026-12-23T09:00:00.000Z",
                ["lastSeenUtc"] = "2026-12-23T09:00:00.000Z"
            });
        var seedDoc = new JObject
        {
            ["schema"] = 1, ["kind"] = "omnix-bug-monitor",
            ["events"] = seeded, ["droppedEvents"] = 0,
            ["droppedByReason"] = new JObject(), ["dedupedEvents"] = 0
        };
        File.WriteAllText(Path.Combine(dir10, BugMonitor.FileName),
            seedDoc.ToString());
        BugMonitor.RecordLifecycle("startup", "startup ok",
            "Excel", "16.0");
        JObject doc10 = Doc();
        check((string)doc10["summary"]["lastFailure"]["operation"] ==
                "provider_call" &&
              ((JArray)doc10["summary"]["rootCauses"]).Count == 20 &&
              (int)doc10["summary"]["rootCausesOmitted"] > 0,
            "mon1737: lastFailure by lastSeenUtc, root causes omitted counted");

        // 11. Cookie redaction keeps following JSON fields; a real
        //     Cookie header still redacts whole.
        string cookieJson = LogRedactor.Redact(
            "{\"cookie\": \"session=abc123secret; theme=dark\", " +
            "\"status\":\"failed\",\"operation\":\"provider_call\"}");
        check(!cookieJson.Contains("abc123secret") &&
              cookieJson.Contains("\"status\":\"failed\"") &&
              cookieJson.Contains("provider_call"),
            "mon1737: cookie redaction keeps following JSON fields");
        string cookieHeader = LogRedactor.Redact(
            "Cookie: session=abc123secret; theme=dark");
        check(!cookieHeader.Contains("abc123secret") &&
              !cookieHeader.Contains("theme=dark"),
            "mon1737: cookie header still redacted whole");

        // 12. Quoted app-data paths and MyOMNIX segment handling.
        check(OmnixDataPaths.ResolveAppData(null,
                "\"C:\\Users\\Ali\\AppData\\Local\"",
                null, "Local", null) ==
                "C:\\Users\\Ali\\AppData\\Local" &&
              OmnixDataPaths.ResolveAppData(null, null, null, "Local",
                "C:\\Data\\MyOMNIX") == "C:\\Data\\MyOMNIX" &&
              OmnixDataPaths.ResolveAppData(null, null, null, "Local",
                "C:\\Data\\OMNIX") == "C:\\Data",
            "mon1737: quoted paths unquoted, OMNIX segment exact");

        // 13. Update particles have their own category.
        check(RuntimeDiagnosticJournal.CategoryOf("update_check") ==
                "update" &&
              BugMonitor.InferCategory("update",
                "update download failed", null) == "update",
            "mon1737: update failures categorized as update");

        // 14. Structured error truncation never splits a surrogate.
        string msg = "";
        for (int i = 0; i < 166; i++) msg += "ab ";
        msg += "x\U0001F600tail";
        string line = LogRedactor.StructuredError("Excel", "16.0",
            "provider_call", "System.Exception", 0, msg, "");
        bool loneSurrogate = false;
        foreach (char c in line)
            if (char.IsHighSurrogate(c)) loneSurrogate = true;
        check(!loneSurrogate && JObject.Parse(line) != null,
            "mon1737: structured error cut keeps surrogates paired");

        // 15. Chat text that redaction shrinks still flags truncated.
        FreshDir();
        RuntimeDiagnosticJournal.ChatText("user",
            new string('a', 33000), null);
        JObject doc15 = Doc();
        JObject chat = FindEvent(doc15, "chat_text");
        check(chat != null && (bool)chat["truncated"] &&
              (int)chat["originalChars"] == 33000,
            "mon1737: shrunk-by-redaction chat text flags truncated");
    }
}
