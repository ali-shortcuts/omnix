using System;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-25 15:07. Backlog from 14:37:
// (1) breadcrumb/suppressed-ui drops not in droppedEvents
// headline, (2) bucket family still stripped in legacy
// byCheck compare. Fresh: plural/_free/count-zero negated
// statuses, separator-split (./-/_) known secrets.
internal static class BughuntMon1507Tests
{
    private static string FreshDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1507-" + Guid.NewGuid().ToString("N"));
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

    public static void Run(Action<bool, string> check)
    {
        // 1. Headline excluded breadcrumb_cap and
        // suppressed_ui_repeats, so it contradicted
        // droppedByReason beside it (pending/deferred were
        // added mon1437; these two remained). critical_evicted
        // is a subset of trim and deduped_repeat has its own
        // dedupedEvents headline: neither may double-count.
        FreshDir();
        MethodInfo enqueueCrumb = typeof(BugMonitor).GetMethod(
            "EnqueueBreadcrumbLocked",
            BindingFlags.NonPublic | BindingFlags.Static);
        // Caller holds Gate in production; reflection call is
        // single-threaded here.
        for (int i = 0; i < BugMonitor.MaxBreadcrumbs + 5; i++)
            enqueueCrumb.Invoke(null, new object[]
            {
                new JObject
                {
                    ["operation"] = "crumb_headline_" + i,
                    ["severity"] = "info", ["status"] = "recorded"
                }
            });
        for (int i = 0; i < 4; i++)
            RuntimeDiagnosticJournal.Ui("show_mon1507_headline");
        BugMonitor.RecordStructured("info", "general",
            "headline_probe", "recorded", "probe",
            null, 0, null, "Excel", "16.0", null, true);
        JObject doc1 = Doc();
        var reasons1 = (JObject)doc1["droppedByReason"];
        int crumb1 = BugMonitor.SafeInt(
            reasons1["breadcrumb_cap"], -1);
        int suppressed1 = BugMonitor.SafeInt(
            reasons1["suppressed_ui_repeats"], -1);
        int expected1 = BugMonitor.SafeInt(doc1["droppedEvents"], 0) +
            Math.Max(0, BugMonitor.SafeInt(
                reasons1["pending_batch_cap"], 0)) +
            Math.Max(0, BugMonitor.SafeInt(
                reasons1["deferred_info_cap"], 0)) +
            Math.Max(0, crumb1) + Math.Max(0, suppressed1);
        // >=5: the Ui/probe events enqueue breadcrumbs too,
        // evicting further copies from the full queue.
        check(crumb1 >= 5 && suppressed1 >= 1 &&
              BugMonitor.SafeInt(doc1["summary"]
                  ["droppedEvents"], -1) == expected1,
            "mon1507: headline includes breadcrumb+suppressed drops");
        JObject report1 = BugMonitor.BuildSendableReport();
        check(BugMonitor.SafeInt(report1["droppedEvents"], -1) ==
              expected1,
            "mon1507: export headline includes breadcrumb+suppressed");

        // 2. Legacy bucket family was stripped whole, hiding
        // a real change in the family total. The total is
        // invariant under the legacy->v2 renaming (real
        // other_omitted + bucket other_omitted_2 becomes
        // bucket other_omitted + other_omitted_real), so
        // collapse to the total and compare that; only the
        // redistribution inside the family is unknowable.
        Func<JObject, JObject, JObject> agg =
            delegate(JObject byCheck, JObject extra)
            {
                var a = new JObject
                {
                    ["findingCount"] = 13,
                    ["malformedFindings"] = 0,
                    ["groupCount"] = 4,
                    ["byCheck"] = byCheck,
                    ["bySeverity"] = new JObject
                        { ["info"] = 13 },
                    ["digest"] = "same",
                    ["digestVersion"] = 2
                };
                if (extra != null)
                    foreach (JProperty p in extra.Properties())
                        a[p.Name] = p.Value.DeepClone();
                return a;
            };
        JObject prev2 = agg(new JObject
        {
            ["other_omitted"] = 5, ["other_omitted_2"] = 7,
            ["a000"] = 1
        }, null);
        JObject cur2 = agg(new JObject
        {
            ["other_omitted"] = 9, ["other_omitted_real"] = 5,
            ["a000"] = 1
        }, new JObject { ["byCheckVersion"] = 2 });
        JObject cmp2 = BugMonitorAudit.CompareAuditAggregates(
            "p", prev2, "c", cur2);
        check(BugMonitor.SafeInt(cmp2["disagreementCount"], -1) >= 1 &&
              cmp2["facetsChanged"].ToString().Contains("byCheck"),
            "mon1507: legacy bucket-family total change detected");
        JObject cur2b = agg(new JObject
        {
            ["other_omitted"] = 7, ["other_omitted_real"] = 5,
            ["a000"] = 1
        }, new JObject { ["byCheckVersion"] = 2 });
        check(BugMonitor.SafeInt(BugMonitorAudit
                  .CompareAuditAggregates("p", prev2, "c", cur2b)
                  ["disagreementCount"], -1) == 0,
            "mon1507 guard: legacy bucket rename alone still clean");
        // Malformed family entries must not vanish in the
        // collapse either.
        JObject prev2c = agg(new JObject
        {
            ["other_omitted"] = "x", ["other_omitted_2"] = 7,
            ["a000"] = 1
        }, null);
        JObject cmp2c = BugMonitorAudit.CompareAuditAggregates(
            "p", prev2c, "c", cur2b);
        check(BugMonitor.SafeInt(cmp2c["disagreementCount"], -1) >= 1,
            "mon1507: malformed legacy bucket entry not hidden");

        // 3. Fresh: plural/_free/count-zero negated statuses
        // still read as failures (substring error/fail).
        check(!RuntimeDiagnosticJournal.IsFailureStatus("errors_free") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("failures_free") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("free_of_errors") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("free_of_failures") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("error_count_zero") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("failure_count_zero") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("not_failures") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("never_errors"),
            "mon1507: plural negated statuses are not failures");
        check(RuntimeDiagnosticJournal.IsFailureStatus(
                  "errors_free_then_failed") &&
              RuntimeDiagnosticJournal.IsFailureStatus(
                  "error_count_zero_then_failed") &&
              RuntimeDiagnosticJournal.IsFailureStatus("errors_found"),
            "mon1507 guard: real failure tails still failures");

        // 4. Fresh: known secret split by ./-/_ separators
        // (chunked paste) defeated the whitespace-only split
        // pattern and leaked verbatim; the fail-closed sink
        // check missed it too.
        LogRedactor.ClearKnownSecretsForTests();
        LogRedactor.RegisterKnownSecret("Ab3dEf7hJk9mNp2q");
        string dotted4 = "Ab3d.Ef7h.Jk9m.Np2q";
        string dashed4 = "A-b-3-d-E-f-7-h-J-k-9-m-N-p-2-q";
        string under4 = "Ab3d_Ef7h_Jk9m_Np2q";
        check(!LogRedactor.Redact("key " + dotted4 + " end")
                  .Contains(dotted4) &&
              !LogRedactor.Redact("key " + dashed4 + " end")
                  .Contains(dashed4) &&
              !LogRedactor.Redact("key " + under4 + " end")
                  .Contains(under4),
            "mon1507: separator-split secret redacted");
        check(LogRedactor.ContainsKnownSecret("x " + dotted4) &&
              LogRedactor.ContainsKnownSecret("x " + dashed4),
            "mon1507: sink check detects separator-split secret");
        check(LogRedactor.Redact("version 1.2.3 build ok") ==
              "version 1.2.3 build ok",
            "mon1507 guard: ordinary dotted text untouched");
        LogRedactor.ClearKnownSecretsForTests();
    }
}
