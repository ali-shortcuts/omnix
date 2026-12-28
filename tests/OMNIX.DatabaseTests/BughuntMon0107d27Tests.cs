using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-27 01:07. Backlog: session export
// counters vs persisted droppedByReason, AboutView export
// parity with proactive_audit particles, legacy collapsed
// family presence naming. Fresh: absent-map comparability,
// unchanged-malformed arithmetic, family prefix scope.
internal static class BughuntMon0107d27Tests
{
    private static JObject Aggregate(long findingCount,
        JToken byCheck, JObject bySeverity, long version)
    {
        var agg = new JObject
        {
            ["findingCount"] = findingCount,
            ["malformedFindings"] = 0,
            ["groupCount"] = 1,
            ["byCheckVersion"] = version,
            ["digest"] = "abc123",
            ["digestVersion"] = 2
        };
        if (byCheck != null) agg["byCheck"] = byCheck;
        if (bySeverity != null) agg["bySeverity"] = bySeverity;
        return agg;
    }

    private static int KindCount(JObject cmp, string kind)
    {
        int n = 0;
        foreach (JToken d in (JArray)cmp["disagreements"])
            if (BugMonitor.SafeString(d["kind"]) == kind) n++;
        return n;
    }

    private static JObject Sev(long warning)
    {
        return new JObject { ["warning"] = warning };
    }

    public static void Run(Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0107d27-" +
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string prevDir = BugMonitor.OverrideLogsDir;
        try
        {
            BugMonitor.OverrideLogsDir = dir;

            // 1. findingsQueued + skippedAreas survive the
            // diagnostic export (queued != dropped; which
            // areas skipped, not only how many).
            JObject diag = DiagnosticReport.Analyze(new[]
            {
                new JObject
                {
                    ["event"] = "proactive_audit",
                    ["traceId"] = "no-trace",
                    ["status"] = "incomplete",
                    ["overall"] = "incomplete",
                    ["checksRun"] = 10,
                    ["checksSkipped"] = 2,
                    ["skippedAreas"] =
                        "localization+settings",
                    ["findingCount"] = 0,
                    ["findingsPersisted"] = false,
                    ["findingsQueued"] = true,
                    ["snapshotPersisted"] = true,
                    ["auditRunId"] = "run-mon0107d27"
                }
            });
            string diagText = diag.ToString();
            check(diagText.Contains("findingsQueued") &&
                  diagText.Contains("localization+settings"),
                "mon0107d27: queued/skipped in diagnostic export");

            // 1b. A real audit run journals + persists them.
            JObject report = BugMonitorAudit.Audit(
                null, null, null, null, null, null);
            BugMonitor.FlushPending();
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
                structured = ev["findingsQueued"] != null &&
                    BugMonitor.SafeString(
                        ev["skippedAreas"]) != null &&
                    BugMonitor.SafeString(ev["skippedAreas"])
                        .Contains("localization");
            }
            check(structured &&
                  report["findingsQueued"] != null,
                "mon0107d27: queued/skipped structured in doc");

            // 2. Session breakdown beside merged reasons:
            // session counters reconcile with
            // droppedByReasonSession, merged >= session.
            JObject export = BugMonitor.BuildSendableReport();
            var merged = (JObject)export["droppedByReason"];
            var session =
                export["droppedByReasonSession"] as JObject;
            check(session != null &&
                  BugMonitor.SafeInt(
                      session["breadcrumb_cap"], -1) ==
                      BugMonitor.SafeInt(
                          export["droppedBreadcrumbs"], -2) &&
                  BugMonitor.SafeInt(
                      session["deferred_info_cap"], -1) ==
                      BugMonitor.SafeInt(
                          export["droppedDeferredInfo"], -2) &&
                  BugMonitor.SafeInt(
                      session["pending_batch_cap"], -1) ==
                      BugMonitor.SafeInt(
                          export["droppedPendingBatches"], -2) &&
                  BugMonitor.SafeInt(
                      session["suppressed_ui_repeats"], -1) ==
                      BugMonitor.SafeInt(
                          export["suppressedUiRepeats"], -2) &&
                  BugMonitor.SafeInt(
                      merged["breadcrumb_cap"], 0) >=
                      BugMonitor.SafeInt(
                          session["breadcrumb_cap"], 0),
                "mon0107d27: session reasons reconcile counters");

            // 2b. AboutView refresh syncs every session
            // counter (source parity; WPF not in harness).
            string about = null;
            string root = Directory.GetCurrentDirectory();
            for (int i = 0; i < 6 && about == null; i++)
            {
                string candidate = Path.Combine(root,
                    "src", "OMNIX.Core", "Ui", "Views",
                    "AboutView.xaml.cs");
                if (File.Exists(candidate))
                    about = File.ReadAllText(candidate);
                root = Path.GetDirectoryName(root);
                if (root == null) break;
            }
            check(about != null &&
                  about.Contains("droppedByReasonSession") &&
                  about.Contains("droppedDeferredInfo") &&
                  about.Contains("droppedBreadcrumbs") &&
                  about.Contains("dedupedEventsSession") &&
                  about.Contains("suppressedUiRepeats"),
                "mon0107d27: AboutView syncs session counters");

            // 3. Legacy family presence/change is ONE
            // disagreement named other_omitted_family.
            JObject cmp1 = BugMonitorAudit
                .CompareAuditAggregates("p",
                    Aggregate(5, new JObject
                        { ["other_omitted"] = 5 }, Sev(5), 1),
                    "c",
                    Aggregate(0, new JObject(), Sev(0), 2));
            check(KindCount(cmp1,
                      "aggregate_check_changed") == 1 &&
                  cmp1.ToString().Contains(
                      "other_omitted_family") &&
                  !cmp1.ToString().Contains("family_total") &&
                  !cmp1.ToString().Contains("family_v"),
                "mon0107d27: family presence counted once");

            // 3b. Redistribution preserving total still one.
            JObject cmp2 = BugMonitorAudit
                .CompareAuditAggregates("p",
                    Aggregate(12, new JObject
                    {
                        ["other_omitted"] = 5,
                        ["other_omitted_2"] = 7
                    }, Sev(12), 1),
                    "c",
                    Aggregate(12, new JObject
                    {
                        ["other_omitted"] = 6,
                        ["other_omitted_real"] = 6
                    }, Sev(12), 2));
            check(KindCount(cmp2,
                      "aggregate_check_changed") == 1,
                "mon0107d27: family redistribution counted once");

            // 3c. other_omitted_foo is a real check: swap
            // to other_omitted_bar is knowable, not collapsed.
            JObject cmp3 = BugMonitorAudit
                .CompareAuditAggregates("p",
                    Aggregate(5, new JObject
                        { ["other_omitted_foo"] = 5 },
                        Sev(5), 1),
                    "c",
                    Aggregate(5, new JObject
                        { ["other_omitted_bar"] = 5 },
                        Sev(5), 2));
            check(KindCount(cmp3,
                      "aggregate_check_changed") >= 1,
                "mon0107d27: non-family other_omitted_* compared");

            // 4. Absent byCheck/bySeverity is incomparable,
            // never an empty map with fabricated facets.
            JObject cmp4 = BugMonitorAudit
                .CompareAuditAggregates("p",
                    Aggregate(5, null, null, 1),
                    "c",
                    Aggregate(5, new JObject
                        { ["a"] = 5 }, Sev(5), 2));
            check(!BugMonitor.SafeBool(
                      cmp4["byCheckCompared"]) &&
                  !BugMonitor.SafeBool(
                      cmp4["bySeverityCompared"]) &&
                  KindCount(cmp4,
                      "aggregate_check_changed") == 0 &&
                  KindCount(cmp4,
                      "aggregate_severity_changed") == 0,
                "mon0107d27: absent maps incomparable");

            // 5. Unchanged malformed key does not bar
            // arithmetic explanation of the total.
            JObject cmp5 = BugMonitorAudit
                .CompareAuditAggregates("p",
                    Aggregate(5, new JObject
                    {
                        ["a"] = "x", ["b"] = 5
                    }, Sev(5), 1),
                    "c",
                    Aggregate(9, new JObject
                    {
                        ["a"] = "x", ["b"] = 9
                    }, Sev(5), 2));
            check(KindCount(cmp5,
                      "aggregate_finding_count_changed") == 0,
                "mon0107d27: unchanged malformed explains total");

            // 5b. Malformed-presence change still bars it.
            JObject cmp6 = BugMonitorAudit
                .CompareAuditAggregates("p",
                    Aggregate(5, new JObject
                    {
                        ["a"] = "x", ["b"] = 5
                    }, Sev(5), 1),
                    "c",
                    Aggregate(9, new JObject
                        { ["b"] = 9 }, Sev(5), 2));
            check(KindCount(cmp6,
                      "aggregate_finding_count_changed") == 1,
                "mon0107d27: changed malformed bars explanation");

            // 5c. Unchanged malformed family entry likewise.
            JObject cmp7 = BugMonitorAudit
                .CompareAuditAggregates("p",
                    Aggregate(5, new JObject
                    {
                        ["other_omitted"] = "x", ["a"] = 5
                    }, Sev(5), 1),
                    "c",
                    Aggregate(9, new JObject
                    {
                        ["other_omitted"] = "x", ["a"] = 9
                    }, Sev(5), 2));
            check(KindCount(cmp7,
                      "aggregate_finding_count_changed") == 0 &&
                  KindCount(cmp7,
                      "aggregate_check_changed") == 1,
                "mon0107d27: unchanged malformed family explains");

            // 6. Map-changed counts are raw map counts, not
            // collapsed synthetic-key counts.
            JObject cmp8 = BugMonitorAudit
                .CompareAuditAggregates("p",
                    Aggregate(12, new JObject
                    {
                        ["other_omitted"] = 5,
                        ["other_omitted_2"] = 7
                    }, Sev(12), 1),
                    "c",
                    Aggregate(12, "bogus", Sev(12), 2));
            bool rawCount = false;
            foreach (JToken d in (JArray)cmp8["disagreements"])
                if (BugMonitor.SafeString(d["kind"]) ==
                        "aggregate_bycheck_map_changed")
                    rawCount = BugMonitor.SafeInt(
                            d["previousCount"], -9) == 2 &&
                        BugMonitor.SafeInt(
                            d["currentCount"], -9) == -2;
            check(rawCount,
                "mon0107d27: map-changed raw counts");

            // 7. Snapshot persist merges session dropped
            // counters into the document it writes (file
            // reasons == file summary == export), including
            // the supersede its own landing causes.
            string dir2 = Path.Combine(Path.GetTempPath(),
                "omnix-mon0107d27b-" +
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir2);
            try
            {
                BugMonitor.OverrideLogsDir = dir2;
                Func<string, JObject> snap = runId =>
                    new JObject
                    {
                        ["host"] = "Excel",
                        ["runId"] = runId,
                        ["startedUtc"] =
                            DateTime.UtcNow.ToString("o"),
                        ["skippedAreas"] = new JArray(),
                        ["findingCount"] = 0,
                        ["truncated"] = false,
                        ["findings"] = new JArray()
                    };
                BugMonitor.SimulateMutexFailureForTests = true;
                BugMonitor.PersistAuditSnapshot(snap("run-a"));
                BugMonitor.PersistAuditSnapshot(snap("run-b"));
                BugMonitor.SimulateMutexFailureForTests = false;
                BugMonitor.PersistAuditSnapshot(snap("run-c"));
                JObject fileDoc = JObject.Parse(
                    File.ReadAllText(Path.Combine(dir2,
                        BugMonitor.FileName)));
                check(BugMonitor.SafeInt(fileDoc
                          ["droppedByReason"]
                          ["audit_snapshot_superseded"],
                          -1) == 2 &&
                      BugMonitor.SafeInt(fileDoc["summary"]
                          ["droppedByReason"]
                          ["audit_snapshot_superseded"],
                          -1) == 2,
                    "mon0107d27: snapshot write merges counters");
                JObject export2 =
                    BugMonitor.BuildSendableReport();
                check(BugMonitor.SafeInt(export2
                          ["droppedPendingEvents"], -1) ==
                      BugMonitor.SafeInt(export2
                          ["droppedPendingBatches"], -2) &&
                      BugMonitor.SafeInt(export2
                          ["droppedEvents"], -1) ==
                      BugMonitor.SafeInt(export2["monitor"]
                          ["summary"]["droppedEvents"], -2),
                    "mon0107d27: pending-events alias, one snapshot");
            }
            finally
            {
                BugMonitor.SimulateMutexFailureForTests = false;
                try { Directory.Delete(dir2, true); }
                catch { }
            }

            // 8. Trim counter saturates at int.MaxValue
            // instead of wrapping negative.
            string dir3 = Path.Combine(Path.GetTempPath(),
                "omnix-mon0107d27c-" +
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir3);
            try
            {
                var seedEvents = new JArray();
                for (int i = 0;
                     i < BugMonitor.MaxEvents + 1; i++)
                    seedEvents.Add(new JObject
                    {
                        ["severity"] = "info",
                        ["category"] = "general",
                        ["operation"] = "seed" + i,
                        ["status"] = "recorded",
                        ["tsUtc"] =
                            DateTime.UtcNow.ToString("o")
                    });
                File.WriteAllText(Path.Combine(dir3,
                    BugMonitor.FileName), new JObject
                {
                    ["schema"] = 1,
                    ["kind"] = "omnix-bug-monitor",
                    ["app"] = "OMNIX",
                    ["appVersion"] = "v0.2",
                    ["droppedEvents"] = int.MaxValue,
                    ["droppedByReason"] = new JObject(),
                    ["dedupedEvents"] = 0,
                    ["events"] = seedEvents
                }.ToString());
                BugMonitor.OverrideLogsDir = dir3;
                BugMonitor.RecordStructured("warning",
                    "general", "probe_saturate0107",
                    "recorded", "probe", null, 0, null,
                    "Excel", "16.0", null, true);
                BugMonitor.FlushPending();
                JObject satDoc = JObject.Parse(
                    File.ReadAllText(Path.Combine(dir3,
                        BugMonitor.FileName)));
                check(BugMonitor.SafeInt(
                          satDoc["droppedEvents"], -1) ==
                      int.MaxValue,
                    "mon0107d27: trim counter saturates");
            }
            finally
            {
                try { Directory.Delete(dir3, true); }
                catch { }
            }
        }
        finally
        {
            BugMonitor.OverrideLogsDir = prevDir;
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
