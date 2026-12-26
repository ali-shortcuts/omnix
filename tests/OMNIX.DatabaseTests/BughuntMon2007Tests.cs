using System;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-23 20:07 (base eb9f6d9): 19:37 backlog
// (sink-failure counter, corrupt-file floor semantics, unknown
// severity) plus new gaps (dedupe latest-occurrence evidence,
// failure occurrences, wait-phase counts, silent export caps).
// Each check simulates reality first, then compares the monitor
// record against it (monitor cycle rule).
internal static class BughuntMon2007Tests
{
    private static string FreshDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon2007-" + Guid.NewGuid().ToString("N"));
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
        // 1. Sink failures are counted and surfaced, no recursion:
        //    point Logger under a regular file so every append
        //    really fails, then compare counters to reality (2
        //    dropped lines) and to the sendable report.
        FreshDir();
        string blocker = Path.Combine(Path.GetTempPath(),
            "omnix-mon2007-blocker-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(blocker, "not a directory");
        long sinkBefore = Logger.SinkFailureCount;
        long appendBefore = LogFileWriter.AppendFailureCount;
        try
        {
            Logger.OverrideBaseDir = blocker;
            Logger.Write("ui-debug", "dropped line one");
            Logger.RuntimeEventJson("{\"dropped\":true}");
        }
        finally { Logger.OverrideBaseDir = null; }
        JObject sink = Logger.SinkFailureSnapshot();
        check(Logger.SinkFailureCount - sinkBefore == 2 &&
              LogFileWriter.AppendFailureCount - appendBefore == 2 &&
              (long)sink["byStream"]["ui-debug"] >= 1 &&
              (long)sink["byStream"]["runtime-events"] >= 1 &&
              (string)sink["lastReason"] == "append_failed" &&
              ((string)sink["lastUtc"]).Length > 0,
            "mon2007: dropped log lines counted per stream with last failure");
        BugMonitor.RecordStructured("error", "tool", "sink_probe2007",
            "failed", "probe", null, 0, null, "Excel", "16.0", "t1",
            true);
        JObject report1 = BugMonitor.BuildSendableReport();
        // 20:37: report total is cumulative persisted (this fresh
        // document merged exactly the 2 new failures); the session
        // total travels alongside it.
        check((long)report1["loggerSinkFailures"]["total"] == 2 &&
              (long)report1["loggerSinkFailures"]["sessionTotal"] ==
                  Logger.SinkFailureCount &&
              // 21:07: cumulative persisted (2 merged into this
              // fresh document); session total alongside.
              (long)report1["logWriterAppendFailures"] == 2 &&
              (long)report1["logWriterAppendFailuresSession"] ==
                  LogFileWriter.AppendFailureCount &&
              report1["logWriterSecretBlockedLines"] != null &&
              report1["logRotationTruncations"] != null,
            "mon2007: sink counters surfaced in sendable report");

        // 2. Corrupt file: droppedEvents is an explicit floor.
        FreshDir();
        File.WriteAllText(BugMonitor.BugFilePath,
            "{corrupt [[[ many events were here 2007");
        BugMonitor.RecordStructured("error", "tool", "after_corrupt2007",
            "failed", "probe", null, 0, null, "Excel", "16.0", "t1",
            true);
        JObject doc2 = Doc();
        JObject report2 = BugMonitor.BuildSendableReport();
        check((int)doc2["corruptRecoveries"] == 1 &&
              (bool)doc2["droppedEventsIsFloor"] &&
              (bool)doc2["droppedEventsUnknownAdditional"] &&
              (bool)doc2["corruptEventsLostUnknown"] &&
              ((string)doc2["droppedEventsNote"]).Contains("floor") &&
              (bool)doc2["summary"]["droppedEventsIsFloor"] &&
              (bool)doc2["summary"]["corruptEventsLostUnknown"] &&
              (bool)report2["droppedEventsIsFloor"] &&
              (bool)report2["corruptEventsLostUnknown"],
            "mon2007: corrupt loss is explicit floor in doc/summary/report");

        // 3. Future schema: exact preserved event count, not 1/file.
        FreshDir();
        File.WriteAllText(BugMonitor.BugFilePath,
            "{\"schema\":99,\"events\":[{\"operation\":\"a\"}," +
            "{\"operation\":\"b\"},{\"operation\":\"c\"}]}");
        BugMonitor.RecordStructured("error", "tool", "after_future2007",
            "failed", "probe", null, 0, null, "Excel", "16.0", "t1",
            true);
        JObject doc3 = Doc();
        check((int)doc3["futureSchemaPreserved"] == 1 &&
              (int)doc3["futureSchemaEventsPreserved"] == 3 &&
              (int)doc3["droppedEvents"] >= 3 &&
              !(bool)doc3["droppedEventsIsFloor"],
            "mon2007: future-schema exact event count, not floor");

        // 4. Unknown severity: audit finding + install import +
        //    legacy summary all become warning, never silent info.
        FreshDir();
        BugMonitor.RecordAuditFinding(new JObject
        {
            ["checkId"] = "sev_probe2007",
            ["severity"] = "Critical",
            ["category"] = "probe",
            ["titleEn"] = "severity probe"
        }, "Excel", "16.0");
        BugMonitor.RecordAuditFinding(new JObject
        {
            ["checkId"] = "sev_info2007",
            ["severity"] = "info",
            ["category"] = "probe",
            ["titleEn"] = "info stays info"
        }, "Excel", "16.0");
        JObject doc4 = Doc();
        JObject auditEv = FindEvent(doc4, "sev_probe2007");
        JObject infoEv = FindEvent(doc4, "sev_info2007");
        check(auditEv != null && (string)auditEv["severity"] == "warning" &&
              (string)auditEv["outcome"] == "failure" &&
              infoEv != null && (string)infoEv["severity"] == "info",
            "mon2007: audit unknown severity warning, explicit info kept");

        string dir5 = FreshDir();
        File.WriteAllText(Path.Combine(dir5, "install-events.jsonl"),
            "{\"severity\":\"Error\",\"category\":\"install\"," +
            "\"operation\":\"setup\",\"status\":\"failed\"," +
            "\"summary\":\"setup failed\"}\n" +
            "{\"severity\":\"bogus\",\"category\":\"install\"," +
            "\"operation\":\"setup2\",\"status\":\"odd\"," +
            "\"summary\":\"odd severity\"}\n");
        check(BugMonitor.ImportInstallEvents(),
            "mon2007: install import recorded");
        JObject doc5 = Doc();
        JObject importEv = FindEvent(doc5, "install_events_import");
        var nested = importEv == null ? null
            : importEv["installEvents"] as JArray;
        check(importEv != null &&
              (string)importEv["severity"] == "warning" &&
              nested != null && nested.Count == 2 &&
              (string)nested[0]["severity"] == "error" &&
              (string)nested[1]["severity"] == "warning" &&
              ((string)importEv["summary"]).Contains("1 errors, 1 warnings"),
            "mon2007: install severities normalized + counted");

        // Legacy doc with unknown severity: summary normalizes and
        // counts the correction.
        FreshDir();
        var seeded = new JObject
        {
            ["schema"] = 1,
            ["droppedEvents"] = 0,
            ["events"] = new JArray
            {
                new JObject
                {
                    ["severity"] = "critical",
                    ["category"] = "tool",
                    ["operation"] = "legacy_sev2007",
                    ["status"] = "recorded",
                    ["summary"] = "legacy",
                    ["tsUtc"] = "2026-01-01T00:00:00.000Z",
                    ["repeatCount"] = 1, ["durationMs"] = 0
                }
            }
        };
        File.WriteAllText(BugMonitor.BugFilePath, seeded.ToString());
        BugMonitor.RecordStructured("info", "tool", "trigger2007",
            "shown", "trigger", null, 0, null, "Excel", "16.0", "t1",
            true);
        JObject doc6 = Doc();
        check((int)doc6["summary"]["unknownSeverityEvents"] == 1 &&
              (int)doc6["summary"]["bySeverity"]["warning"] >= 1 &&
              doc6["summary"]["bySeverity"]["critical"] == null &&
              (int)doc6["summary"]["failureCount"] >= 1,
            "mon2007: legacy unknown severity normalized + counted");

        // 5. Dedupe latest occurrence: same failure twice, second
        //    with different detail/duration. Monitor must match
        //    reality: 1 event, 2 occurrences, latest detail and
        //    duration in lastFailure, total duration summed.
        FreshDir();
        BugMonitor.RecordStructured("error", "tool", "repeat2007",
            "failed", "same failure", "attempt=1; root=first", 100,
            null, "Excel", "16.0", "trace-a", true);
        BugMonitor.RecordStructured("error", "tool", "repeat2007",
            "failed", "same failure", "attempt=2; root=second", 900,
            null, "Excel", "16.0", "trace-b", true);
        JObject doc7 = Doc();
        JObject lf = (JObject)doc7["summary"]["lastFailure"];
        check((int)doc7["summary"]["failureCount"] == 1 &&
              (long)doc7["summary"]["failureOccurrences"] == 2 &&
              (int)lf["repeatCount"] == 2 &&
              ((string)lf["detail"]).Contains("root=second") &&
              (long)lf["durationMs"] == 900 &&
              (string)lf["traceId"] == "trace-b" &&
              (long)doc7["summary"]["totalDurationMs"] == 1000 &&
              (long)doc7["summary"]["slowestEvents"][0]["durationMs"] == 900,
            "mon2007: dedupe keeps latest evidence + occurrences + durations");

        // 6. Wait phases: zero-duration phase still counted.
        FreshDir();
        BugMonitor.RecordStructured("info", "provider", "request_phase",
            "waiting", "phase", "waitingFor=model", 0, null,
            "Excel", "16.0", "t1", true);
        BugMonitor.RecordStructured("info", "provider", "request_phase",
            "waiting", "phase", "waitingFor=model", 50, null,
            "Excel", "16.0", "t1", true);
        BugMonitor.FlushPending();
        JObject doc8 = Doc();
        check((long)doc8["summary"]["waitPhaseCounts"]["model"] == 2 &&
              (long)doc8["summary"]["waitPhaseMs"]["model"] == 50,
            "mon2007: wait phase counted even at 0 ms");

        // 7. Export caps are explicit, not silent.
        string dir9 = FreshDir();
        var install = new StringBuilder();
        for (int i = 0; i < 600; i++)
            install.Append("{\"severity\":\"info\",\"n\":")
                .Append(i).Append("}\n");
        File.WriteAllText(Path.Combine(dir9, "install-events.jsonl"),
            install.ToString());
        var errors = new StringBuilder();
        for (int i = 0; i < 250; i++)
            errors.Append("{\"n\":").Append(i).Append("}\n");
        File.WriteAllText(Path.Combine(dir9, "errors.jsonl"),
            errors.ToString());
        var ui = new StringBuilder();
        for (int i = 0; i < 300; i++)
            ui.Append("ui line ").Append(i).Append("\n");
        File.WriteAllText(Path.Combine(dir9, "ui-debug.log"),
            ui.ToString());
        BugMonitor.RecordStructured("error", "tool", "export_probe2007",
            "failed", "probe", null, 0, null, "Excel", "16.0", "t1",
            true);
        JObject report9 = BugMonitor.BuildSendableReport();
        JObject trunc = (JObject)report9["exportTruncation"];
        check(((JArray)report9["installEvents"]).Count == 500 &&
              (int)trunc["installEvents"]["included"] == 500 &&
              (int)trunc["installEvents"]["totalKnown"] == 600 &&
              (bool)trunc["installEvents"]["truncated"] &&
              (int)trunc["recentStructuredErrors"]["totalKnown"] == 250 &&
              (bool)trunc["recentStructuredErrors"]["truncated"] &&
              (int)trunc["logTails"]["ui"]["totalKnown"] == 300 &&
              (bool)trunc["logTails"]["ui"]["truncated"] &&
              trunc["breadcrumbs"] != null,
            "mon2007: export truncation explicit per section");

        // 8. Install-import cap + breadcrumb trail cap explicit.
        string dir10 = FreshDir();
        var many = new StringBuilder();
        for (int i = 0; i < 250; i++)
            many.Append("{\"severity\":\"info\",\"n\":")
                .Append(i).Append("}\n");
        File.WriteAllText(Path.Combine(dir10, "install-events.jsonl"),
            many.ToString());
        BugMonitor.ImportInstallEvents();
        for (int i = 0; i < 30; i++)
            BugMonitor.RecordStructured("info", "tool",
                "crumb2007_" + i, "shown", "milestone", null, 0,
                null, "Excel", "16.0", "t1", true);
        BugMonitor.FlushPending();
        BugMonitor.RecordStructured("error", "tool", "crumb_fail2007",
            "failed", "probe", null, 0, null, "Excel", "16.0", "t1",
            true);
        JObject doc10 = Doc();
        JObject import10 = FindEvent(doc10, "install_events_import");
        JObject fail10 = FindEvent(doc10, "crumb_fail2007");
        check(import10 != null &&
              (int)import10["installEventsTruncation"]["totalKnown"] == 250 &&
              (bool)import10["installEventsTruncation"]["truncated"] &&
              fail10 != null &&
              ((JArray)fail10["breadcrumbs"]).Count == 20 &&
              (int)fail10["breadcrumbsOmitted"] >= 10,
            "mon2007: import + breadcrumb caps explicit");
    }
}
