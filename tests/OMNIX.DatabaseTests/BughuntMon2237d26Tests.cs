using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 22:37. Backlog: dual-audit facet
// suppression, disagreement detail persistence across
// restart, session drop counters. Fresh: digest entry
// counts, appeared/disappeared schema, digestVersion facet.
internal static class BughuntMon2237d26Tests
{
    private static JObject Aggregate(long findingCount,
        JObject byCheck)
    {
        return new JObject
        {
            ["findingCount"] = findingCount,
            ["malformedFindings"] = 0,
            ["groupCount"] = 1,
            ["byCheck"] = byCheck,
            ["byCheckVersion"] = 2,
            ["bySeverity"] = new JObject
                { ["warning"] = 5 },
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

    private static JObject Entry(JObject cmp, string kind)
    {
        foreach (JToken d in (JArray)cmp["disagreements"])
            if (BugMonitor.SafeString(d["kind"]) == kind)
                return (JObject)d;
        return null;
    }

    private static int Count(JObject cmp)
    {
        return BugMonitor.SafeInt(
            cmp["disagreementCount"], -1);
    }

    public static void Run(Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon2237d26-" +
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string prevDir = BugMonitor.OverrideLogsDir;
        try
        {
            BugMonitor.OverrideLogsDir = dir;

            // 1. Facet suppression: a data-quality-only entry
            // (malformed byCheckVersion) cannot explain a
            // findingCount delta; the total change was
            // suppressed because onlyMalformedEntry was false.
            JObject prev1 = Aggregate(5,
                new JObject { ["a"] = 5 });
            prev1["byCheckVersion"] = "x";
            JObject cur1 = Aggregate(9,
                new JObject { ["a"] = 5 });
            JObject cmp1 = BugMonitorAudit
                .CompareAuditAggregates("p", prev1, "c", cur1);
            check(Count(cmp1) == 2 &&
                  HasKind(cmp1,
                      "aggregate_bycheck_version_changed") &&
                  HasKind(cmp1,
                      "aggregate_finding_count_changed"),
                "mon2237d26: findingCount beside version-malformed counted");

            // 1b. Same for a malformed digest entry.
            JObject prev1b = Aggregate(5,
                new JObject { ["a"] = 5 });
            prev1b["digest"] = 123;
            JObject cmp1b = BugMonitorAudit
                .CompareAuditAggregates("p", prev1b, "c", cur1);
            check(HasKind(cmp1b,
                      "aggregate_finding_count_changed"),
                "mon2237d26: findingCount beside digest-malformed counted");

            // Guard: byCheck-explained total stays one facet.
            JObject curGuard = Aggregate(9,
                new JObject { ["a"] = 9 });
            curGuard["bySeverity"] =
                new JObject { ["warning"] = 9 };
            JObject cmpGuard = BugMonitorAudit
                .CompareAuditAggregates("p",
                    Aggregate(5, new JObject { ["a"] = 5 }),
                    "c", curGuard);
            check(!HasKind(cmpGuard,
                      "aggregate_finding_count_changed"),
                "mon2237d26: explained findingCount not double-counted");

            // 2. Digest entry counts: malformed findingCount
            // 2.6 rounded to a real 3 via SafeInt.
            JObject prev2 = Aggregate(5,
                new JObject { ["a"] = 5 });
            prev2["digest"] = 123;
            prev2["findingCount"] = 2.6;
            JObject cmp2 = BugMonitorAudit
                .CompareAuditAggregates("p", prev2, "c",
                    Aggregate(5, new JObject { ["a"] = 5 }));
            JObject digestEntry = Entry(cmp2,
                "aggregate_digest_changed");
            check(digestEntry != null &&
                  BugMonitor.SafeLong(
                      digestEntry["previousCount"], 0) == -2,
                "mon2237d26: digest entry malformed count sentinel");

            // 3. digestVersion malformed change named in
            // facetsChanged, not folded into "digest" only.
            JObject prev3 = Aggregate(5,
                new JObject { ["a"] = 5 });
            prev3["digestVersion"] = "x";
            JObject cmp3 = BugMonitorAudit
                .CompareAuditAggregates("p", prev3, "c",
                    Aggregate(5, new JObject { ["a"] = 5 }));
            check(cmp3["facetsChanged"].ToString()
                      .Contains("digestVersion"),
                "mon2237d26: digestVersion facet named");

            // 4. Appeared/disappeared entries carry the same
            // count/distribution schema as changed entries.
            var finding = new JObject
            {
                ["checkId"] = "a.b",
                ["category"] = "cat",
                ["severity"] = "warning",
                ["identity"] = "id1"
            };
            JObject appeared = BugMonitorAudit.CompareAuditRuns(
                "p", new JArray(), "c",
                new JArray { finding });
            JObject appEntry = Entry(appeared, "appeared");
            check(appEntry != null &&
                  BugMonitor.SafeBool(appEntry["countChanged"]) &&
                  BugMonitor.SafeBool(
                      appEntry["severityDistributionChanged"]) &&
                  appEntry["previousSeverityDistribution"] != null &&
                  appEntry["currentSeverityDistribution"] != null,
                "mon2237d26: appeared entry full schema");
            JObject disappeared = BugMonitorAudit
                .CompareAuditRuns("p",
                    new JArray { (JObject)finding.DeepClone() },
                    "c", new JArray());
            JObject disEntry = Entry(disappeared, "disappeared");
            check(disEntry != null &&
                  BugMonitor.SafeBool(disEntry["countChanged"]) &&
                  disEntry["previousSeverityDistribution"] != null &&
                  disEntry["currentSeverityDistribution"] != null,
                "mon2237d26: disappeared entry full schema");

            // 5. Session drop counter: front-requeue cap
            // counted EVERY queued event as dropped (the
            // mutated keep variable), not just the tail batch.
            MethodInfo front = typeof(BugMonitor).GetMethod(
                "EnqueuePendingFrontLocked",
                BindingFlags.NonPublic | BindingFlags.Static);
            for (int i = 0; i < 1001; i++)
            {
                var batch = new List<JObject>
                {
                    new JObject
                    {
                        ["severity"] = "info",
                        ["critical"] = false,
                        ["operation"] = "op" + i
                    }
                };
                front.Invoke(null,
                    new object[] { batch, null });
            }
            check(BugMonitor.DroppedPendingBatchCount == 1,
                "mon2237d26: front-requeue drop counts tail only, got " +
                BugMonitor.DroppedPendingBatchCount);
            BugMonitor.OverrideLogsDir = dir;

            // 6. Suppressed UI repeats saturate, never wrap
            // negative (merge delta then went backwards).
            Type journal = typeof(RuntimeDiagnosticJournal);
            BindingFlags priv = BindingFlags.NonPublic |
                BindingFlags.Static;
            journal.GetField("_suppressedUiRepeatsTotal", priv)
                .SetValue(null, int.MaxValue);
            journal.GetField("_suppressedUiRepeats", priv)
                .SetValue(null, int.MaxValue);
            journal.GetField("_lastUiAction", priv)
                .SetValue(null, "show_mon2237|");
            journal.GetField("_lastUiTicks", priv)
                .SetValue(null, Stopwatch.GetTimestamp());
            RuntimeDiagnosticJournal.Ui("show_mon2237");
            check(RuntimeDiagnosticJournal
                      .SuppressedUiRepeatsTotal == int.MaxValue,
                "mon2237d26: suppressed repeats saturate");
            journal.GetField("_suppressedUiRepeatsTotal", priv)
                .SetValue(null, 0);
            journal.GetField("_suppressedUiRepeats", priv)
                .SetValue(null, 0);
            journal.GetField("_lastUiAction", priv)
                .SetValue(null, null);

            // 6b. Breadcrumb/deferred saturating increments
            // overflowed before Math.Min at MaxValue.
            FieldInfo droppedCrumbs = typeof(BugMonitor)
                .GetField("_droppedBreadcrumbs", priv);
            droppedCrumbs.SetValue(null, int.MaxValue);
            FieldInfo crumbs = typeof(BugMonitor).GetField(
                "Breadcrumbs", priv);
            var crumbQueue = (System.Collections.ICollection)
                crumbs.GetValue(null);
            MethodInfo enqueueCrumb = typeof(BugMonitor)
                .GetMethod("EnqueueBreadcrumbLocked", priv);
            // Fill past cap only if queue is near it; the
            // counter must never wrap negative either way.
            for (int i = 0; i < BugMonitor.MaxBreadcrumbs + 5; i++)
                enqueueCrumb.Invoke(null, new object[]
                {
                    new JObject { ["operation"] = "x" }
                });
            check(BugMonitor.DroppedBreadcrumbCount == int.MaxValue,
                "mon2237d26: breadcrumb counter never wraps");
            droppedCrumbs.SetValue(null, 0);
            BugMonitor.OverrideLogsDir = dir;

            // 7. Disagreement detail persists across restart:
            // snapshot dualMonitor + event detail kinds, not
            // just a count in memory.
            JObject report1 = BugMonitorAudit.Audit(
                null, null, null, null, null, null);
            var seed = new JObject
            {
                ["host"] = report1["host"].DeepClone(),
                ["runId"] = "prev-mon2237",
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
                "mon2237d26: seed snapshot persisted");
            typeof(BugMonitorAudit).GetField("_lastReport",
                    BindingFlags.NonPublic |
                    BindingFlags.Static)
                .SetValue(null, null);
            JObject report2 = BugMonitorAudit.Audit(
                null, null, null, null, null, null);
            check(Count((JObject)report2["dualMonitor"]) > 0,
                "mon2237d26: disagreement produced");
            BugMonitor.FlushPending();
            string docText = File.ReadAllText(Path.Combine(
                dir, BugMonitor.FileName));
            JObject doc = JObject.Parse(docText);
            JObject snap = doc["lastAuditSnapshot"] as JObject;
            JObject snapDual = snap == null ? null
                : snap["dualMonitor"] as JObject;
            check(snapDual != null &&
                  Count(snapDual) > 0 &&
                  snapDual["disagreements"] is JArray &&
                  ((JArray)snapDual["disagreements"]).Count > 0 &&
                  snapDual.ToString().Contains("ghost.check"),
                "mon2237d26: disagreement detail in persisted snapshot");
            bool detailNamed = false;
            foreach (JToken t in (JArray)doc["events"])
            {
                var ev = t as JObject;
                if (ev == null) continue;
                string detail =
                    BugMonitor.SafeString(ev["detail"]) ?? "";
                if (detail.Contains("disagreementKinds=") &&
                    detail.Contains("disappeared"))
                    detailNamed = true;
            }
            check(detailNamed,
                "mon2237d26: disagreement kinds in persisted event detail");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = prevDir;
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
