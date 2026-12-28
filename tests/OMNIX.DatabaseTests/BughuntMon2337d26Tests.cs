using System;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 23:37. Backlog: dualMonitor
// disagreement in export/DiagnosticReport, superseded-
// audit drop counter, malformed-map facets vs findingCount.
internal static class BughuntMon2337d26Tests
{
    private static JObject Aggregate(long findingCount,
        JObject byCheck, long severity)
    {
        return new JObject
        {
            ["findingCount"] = findingCount,
            ["malformedFindings"] = 0,
            ["groupCount"] = 1,
            ["byCheck"] = byCheck,
            ["byCheckVersion"] = 2,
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
            "omnix-mon2337d26-" +
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string prevDir = BugMonitor.OverrideLogsDir;
        try
        {
            BugMonitor.OverrideLogsDir = dir;

            // 1. Diagnostic export surfaces the dual
            // disagreement with its particles, counted in
            // summary under its own code.
            JObject diag = DiagnosticReport.Analyze(
                new[]
                {
                    new JObject
                    {
                        ["event"] =
                            "dual_monitor_disagreement",
                        ["traceId"] = "no-trace",
                        ["status"] = "disagreement",
                        ["category"] = "audit",
                        ["host"] = "Excel",
                        ["disagreements"] = 3,
                        ["disagreementsOmitted"] = 1,
                        ["disagreementKinds"] =
                            "appeared:1+disappeared:2",
                        ["facetsChanged"] =
                            "byCheck+findingCount",
                        ["previousRunId"] = "prev-mon2337",
                        ["auditRunId"] = "run-mon2337"
                    }
                });
            check(BugMonitor.SafeInt(
                      diag["retainedEvents"], 0) == 1 &&
                  BugMonitor.SafeInt(diag["summary"]
                      ["dual_monitor_disagreement"], 0) == 1 &&
                  diag.ToString().Contains("appeared:1") &&
                  diag.ToString().Contains("prev-mon2337"),
                "mon2337d26: disagreement in diagnostic export");

            // 1b. Audit disagreement reaches the journal
            // (export feed) and structured particles land
            // in the bug document, kinds past the first
            // included.
            JObject report1 = BugMonitorAudit.Audit(
                null, null, null, null, null, null);
            var seed = new JObject
            {
                ["host"] = report1["host"].DeepClone(),
                ["runId"] = "prev-mon2337",
                ["startedUtc"] =
                    DateTime.UtcNow.ToString("o"),
                ["skippedAreas"] =
                    report1["skippedAreas"].DeepClone(),
                ["findingCount"] = 1,
                ["truncated"] = false,
                ["findings"] = new JArray
                {
                    new JObject
                    {
                        ["checkId"] = "ghost.check",
                        ["category"] = "cat",
                        ["severity"] = "warning",
                        ["identity"] = "ghost-id"
                    }
                }
            };
            check(BugMonitor.PersistAuditSnapshot(seed),
                "mon2337d26: seed snapshot persisted");
            typeof(BugMonitorAudit).GetField("_lastReport",
                    BindingFlags.NonPublic |
                    BindingFlags.Static)
                .SetValue(null, null);
            JObject report2 = BugMonitorAudit.Audit(
                null, null, null, null, null, null);
            check(BugMonitor.SafeInt(report2["dualMonitor"]
                      ["disagreementCount"], 0) > 0,
                "mon2337d26: disagreement produced");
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
                    int from = Math.Max(0, lines.Length - 30);
                    journalTail = string.Join("\n", lines,
                        from, lines.Length - from);
                }
            }
            catch { }
            check(journalTail.Contains(
                      "dual_monitor_disagreement") &&
                  journalTail.Contains("prev-mon2337") &&
                  journalTail.Contains("disagreementKinds"),
                "mon2337d26: disagreement reaches journal");
            JObject doc = JObject.Parse(File.ReadAllText(
                Path.Combine(dir, BugMonitor.FileName)));
            bool structured = false;
            foreach (JToken t in (JArray)doc["events"])
            {
                var ev = t as JObject;
                if (ev == null ||
                    BugMonitor.SafeString(ev["operation"]) !=
                        "dual_monitor_disagreement")
                    continue;
                structured =
                    BugMonitor.SafeInt(
                        ev["disagreements"], 0) > 0 &&
                    BugMonitor.SafeString(
                        ev["previousRunId"]) ==
                        "prev-mon2337" &&
                    (BugMonitor.SafeString(
                        ev["disagreementKinds"]) ?? "")
                        .Contains("disappeared");
            }
            check(structured,
                "mon2337d26: disagreement particles structured");

            // 2. Superseded queued audit snapshots are
            // counted (overwrite + landed supersede), and
            // surfaced in session reasons + export.
            BugMonitor.OverrideLogsDir = dir;
            BugMonitor.SimulateMutexFailureForTests = true;
            check(!BugMonitor.PersistAuditSnapshot(
                      Snapshot("run-a-mon2337")),
                "mon2337d26: first snapshot queued");
            check(!BugMonitor.PersistAuditSnapshot(
                      Snapshot("run-b-mon2337")),
                "mon2337d26: second snapshot queued");
            check(BugMonitor.SupersededAuditSnapshotCount == 1,
                "mon2337d26: queued overwrite counted, got " +
                BugMonitor.SupersededAuditSnapshotCount);
            BugMonitor.SimulateMutexFailureForTests = false;
            check(BugMonitor.PersistAuditSnapshot(
                      Snapshot("run-c-mon2337")),
                "mon2337d26: third snapshot landed");
            check(BugMonitor.SupersededAuditSnapshotCount == 2,
                "mon2337d26: landed supersede counted, got " +
                BugMonitor.SupersededAuditSnapshotCount);
            JObject session =
                BugMonitor.DroppedByReasonSession();
            check(BugMonitor.SafeInt(session[
                      "audit_snapshot_superseded"], 0) == 2,
                "mon2337d26: superseded in session reasons");
            JObject export = BugMonitor.BuildSendableReport();
            check(BugMonitor.SafeInt(export[
                      "supersededAuditSnapshots"], 0) == 2 &&
                  BugMonitor.SafeInt(export["droppedByReason"]
                      ["audit_snapshot_superseded"], 0) == 2,
                "mon2337d26: superseded in export");

            // 3. Malformed-map facet (malformed -> 0, valid
            // delta 0) cannot explain a findingCount delta.
            JObject cmp1 = BugMonitorAudit
                .CompareAuditAggregates("p",
                    Aggregate(5, new JObject
                    {
                        ["a"] = "x", ["b"] = 5
                    }, 5),
                    "c",
                    Aggregate(9, new JObject
                    {
                        ["a"] = 0, ["b"] = 5
                    }, 5));
            check(HasKind(cmp1,
                      "aggregate_check_changed") &&
                  HasKind(cmp1,
                      "aggregate_finding_count_changed"),
                "mon2337d26: malformed facet does not explain total");

            // 3b. A +1 check facet beside a +95 total does
            // not explain it either.
            JObject cmp2 = BugMonitorAudit
                .CompareAuditAggregates("p",
                    Aggregate(5, new JObject { ["a"] = 5 }, 5),
                    "c",
                    Aggregate(100, new JObject { ["a"] = 6 }, 5));
            check(HasKind(cmp2,
                      "aggregate_finding_count_changed"),
                "mon2337d26: magnitude-mismatched facet keeps total");

            // Guard: arithmetic-explained total stays one
            // facet (no double count).
            JObject cmp3 = BugMonitorAudit
                .CompareAuditAggregates("p",
                    Aggregate(5, new JObject { ["a"] = 5 }, 5),
                    "c",
                    Aggregate(9, new JObject { ["a"] = 9 }, 9));
            check(!HasKind(cmp3,
                      "aggregate_finding_count_changed"),
                "mon2337d26: explained total not double-counted");
        }
        finally
        {
            BugMonitor.SimulateMutexFailureForTests = false;
            BugMonitor.OverrideLogsDir = prevDir;
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
