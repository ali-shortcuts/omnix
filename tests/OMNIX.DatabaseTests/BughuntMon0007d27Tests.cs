using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-27 00:07. Backlog: proactive_audit
// journal, legacy bucket-collapsed facet presence,
// snapshot counters vs headline droppedEvents.
internal static class BughuntMon0007d27Tests
{
    private static JObject Aggregate(long findingCount,
        JObject byCheck, long severity, long version)
    {
        return new JObject
        {
            ["findingCount"] = findingCount,
            ["malformedFindings"] = 0,
            ["groupCount"] = 1,
            ["byCheck"] = byCheck,
            ["byCheckVersion"] = version,
            ["bySeverity"] = new JObject
                { ["warning"] = severity },
            ["digest"] = "abc123",
            ["digestVersion"] = 2
        };
    }

    private static bool HasKind(JObject cmp, string kind)
    {
        foreach (JToken d in (JArray)cmp["disagreements"])
            if (BugMonitor.SafeString(d["kind"]) == kind)
                return true;
        return false;
    }

    private static JObject Snapshot(string runId)
    {
        return new JObject
        {
            ["host"] = "Excel",
            ["runId"] = runId,
            ["startedUtc"] = DateTime.UtcNow.ToString("o"),
            ["skippedAreas"] = new JArray(),
            ["findingCount"] = 0,
            ["truncated"] = false,
            ["findings"] = new JArray()
        };
    }

    public static void Run(Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0007d27-" +
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string prevDir = BugMonitor.OverrideLogsDir;
        try
        {
            BugMonitor.OverrideLogsDir = dir;

            // 1. Diagnostic export keeps the proactive-audit
            // run summary particles, not only per-finding
            // check_passed/failed particles.
            JObject diag = DiagnosticReport.Analyze(
                new[]
                {
                    new JObject
                    {
                        ["event"] = "proactive_audit",
                        ["traceId"] = "no-trace",
                        ["status"] = "warn",
                        ["category"] = "audit",
                        ["host"] = "Excel",
                        ["overall"] = "warn",
                        ["checksRun"] = 42,
                        ["checksSkipped"] = 2,
                        ["findingCount"] = 7,
                        ["auditErrors"] = 1,
                        ["auditWarnings"] = 3,
                        ["auditInfos"] = 3,
                        ["dualDisagreements"] = 1,
                        ["findingsPersisted"] = true,
                        ["snapshotPersisted"] = false,
                        ["auditRunId"] = "run-mon0007d27"
                    }
                });
            string diagText = diag.ToString();
            check(BugMonitor.SafeInt(
                      diag["retainedEvents"], 0) == 1 &&
                  BugMonitor.SafeInt(diag["summary"]
                      ["proactive_audit"], 0) == 1 &&
                  diagText.Contains("checksRun") &&
                  diagText.Contains("42") &&
                  diagText.Contains("run-mon0007d27") &&
                  diagText.Contains("snapshotPersisted"),
                "mon0007d27: audit summary in diagnostic export");

            // 1b. A real audit run reaches the journal with
            // its summary particles and lands structured in
            // the bug document (status/duration/counts).
            JObject report = BugMonitorAudit.Audit(
                null, null, null, null, null, null);
            BugMonitor.FlushPending();
            string journalPath = Path.Combine(
                Logger.LogsDir, "runtime-events.jsonl");
            string journalTail = "";
            try
            {
                if (File.Exists(journalPath))
                {
                    string[] lines =
                        File.ReadAllLines(journalPath);
                    int from = Math.Max(0, lines.Length - 80);
                    journalTail = string.Join("\n", lines,
                        from, lines.Length - from);
                }
            }
            catch { }
            string runId =
                BugMonitor.SafeString(report["runId"]);
            check(journalTail.Contains("proactive_audit") &&
                  journalTail.Contains("checksRun") &&
                  journalTail.Contains("overall") &&
                  runId != null &&
                  journalTail.Contains(runId),
                "mon0007d27: audit summary reaches journal");
            JObject doc = JObject.Parse(File.ReadAllText(
                Path.Combine(dir, BugMonitor.FileName)));
            bool structured = false;
            foreach (JToken t in (JArray)doc["events"])
            {
                var ev = t as JObject;
                if (ev == null ||
                    BugMonitor.SafeString(ev["operation"]) !=
                        "proactive_audit")
                    continue;
                structured =
                    BugMonitor.SafeString(ev["overall"]) ==
                        BugMonitor.SafeString(
                            report["overall"]) &&
                    BugMonitor.SafeInt(ev["checksRun"], -1) ==
                        BugMonitor.SafeInt(
                            report["checksRun"], -2) &&
                    BugMonitor.SafeInt(
                        ev["findingCount"], -1) ==
                        BugMonitor.SafeInt(
                            report["findingCount"], -2) &&
                    ev["findingsPersisted"] != null &&
                    ev["snapshotPersisted"] != null &&
                    BugMonitor.SafeString(ev["status"]) ==
                        BugMonitor.SafeString(
                            report["overall"]);
            }
            check(structured,
                "mon0007d27: audit summary particles structured");

            // 2. Legacy bucket-collapsed facet presence must
            // not explain a magnitude-mismatched total:
            // family 5 -> 6 is +1, not +95.
            JObject cmp1 = BugMonitorAudit
                .CompareAuditAggregates("p",
                    Aggregate(5, new JObject
                    {
                        ["other_omitted"] = 5
                    }, 5, 1),
                    "c",
                    Aggregate(100, new JObject
                    {
                        ["other_omitted"] = 6
                    }, 6, 2));
            check(HasKind(cmp1,
                      "aggregate_check_changed") &&
                  HasKind(cmp1,
                      "aggregate_finding_count_changed"),
                "mon0007d27: collapsed facet does not explain total");

            // 2b. A malformed bucket-family entry hidden as a
            // valid malformed-count facet cannot explain a
            // total change either.
            JObject cmp2 = BugMonitorAudit
                .CompareAuditAggregates("p",
                    Aggregate(5, new JObject
                    {
                        ["other_omitted"] = "x",
                        ["a"] = 5
                    }, 5, 1),
                    "c",
                    Aggregate(6, new JObject
                    {
                        ["other_omitted"] = 0,
                        ["a"] = 5
                    }, 5, 2));
            check(HasKind(cmp2,
                      "aggregate_finding_count_changed"),
                "mon0007d27: malformed family keeps total");

            // Guard: arithmetic-explained collapsed total
            // stays one facet (family 5 -> 9, total 5 -> 9).
            JObject cmp3 = BugMonitorAudit
                .CompareAuditAggregates("p",
                    Aggregate(5, new JObject
                    {
                        ["other_omitted"] = 5
                    }, 5, 1),
                    "c",
                    Aggregate(9, new JObject
                    {
                        ["other_omitted"] = 9
                    }, 9, 2));
            check(!HasKind(cmp3,
                      "aggregate_finding_count_changed"),
                "mon0007d27: explained collapsed total not doubled");

            // 3. Snapshot supersede/drop counters are part
            // of headline droppedEvents, consistent with
            // droppedByReason beside it (summary + export).
            BugMonitor.SimulateMutexFailureForTests = true;
            BugMonitor.PersistAuditSnapshot(
                Snapshot("run-a-mon0007d27"));
            BugMonitor.PersistAuditSnapshot(
                Snapshot("run-b-mon0007d27"));
            BugMonitor.SimulateMutexFailureForTests = false;
            BugMonitor.PersistAuditSnapshot(
                Snapshot("run-c-mon0007d27"));
            BugMonitor.FlushPending();
            JObject export = BugMonitor.BuildSendableReport();
            var reasons = (JObject)export["droppedByReason"];
            long reasonSum = 0;
            foreach (string reason in new[]
            {
                "pending_batch_cap", "deferred_info_cap",
                "breadcrumb_cap", "suppressed_ui_repeats",
                "audit_snapshot_superseded",
                "audit_snapshot_dropped"
            })
                reasonSum += Math.Max(0,
                    BugMonitor.SafeInt(reasons[reason], 0));
            long expected = Math.Max(0, BugMonitor.SafeInt(
                export["monitor"]["droppedEvents"], 0)) +
                reasonSum;
            check(BugMonitor.SafeInt(reasons[
                      "audit_snapshot_superseded"], 0) >= 2 &&
                  BugMonitor.SafeInt(
                      export["droppedEvents"], -1) == expected,
                "mon0007d27: headline includes snapshot counters, " +
                "headline=" + export["droppedEvents"] +
                " expected=" + expected);
            check(BugMonitor.SafeInt(export["monitor"]
                      ["summary"]["droppedEvents"], -1) ==
                  BugMonitor.SafeInt(
                      export["droppedEvents"], -2),
                "mon0007d27: summary headline matches export");
        }
        finally
        {
            BugMonitor.SimulateMutexFailureForTests = false;
            BugMonitor.OverrideLogsDir = prevDir;
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
