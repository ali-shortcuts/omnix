using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-25 14:37. Backlog from 14:07:
// (1) token-less terminal API remains, (2) byCheck facet
// skipped in one legacy transition compare, (3) redaction
// headroom cap vs ~85M-char secret, (4) droppedEvents
// headline excludes pending/deferred drops.
// Fresh: split secret past the 262144 slice, plural negated
// failure statuses.
internal static class BughuntMon1437Tests
{
    private static string FreshDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1437-" + Guid.NewGuid().ToString("N"));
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
        // 1. Token-less terminal overloads: a duplicate
        // token-less Complete/Abandon after an inner request
        // consumed the enclosing request. No src caller uses
        // them; the API itself must not exist.
        check(typeof(RuntimeDiagnosticJournal).GetMethod(
                  "CompleteRequest",
                  new[] { typeof(string), typeof(int),
                          typeof(int), typeof(bool) }) == null,
            "mon1437: no token-less CompleteRequest overload");
        check(typeof(RuntimeDiagnosticJournal).GetMethod(
                  "AbandonRequest",
                  new[] { typeof(string),
                          typeof(OMNIX.Core.Errors.ErrorCode?) })
                  == null,
            "mon1437: no token-less AbandonRequest overload");

        // Null/empty token is token-less by another name.
        FreshDir();
        string trace1 = RuntimeDiagnosticJournal.BeginRequest(
            "Excel", false, 1, 0, false);
        RuntimeDiagnosticJournal.CompleteRequest(
            null, "success", 0, 0, true);
        RuntimeDiagnosticJournal.AbandonRequest(
            "", "cancelled", null);
        check(RuntimeDiagnosticJournal.CurrentTraceId == trace1,
            "mon1437: null/empty token terminal is a no-op");
        RuntimeDiagnosticJournal.CompleteRequest(
            trace1, "success", 0, 0, true);

        // 2. Legacy byCheck transition: skipping the whole
        // facet hid a real non-bucket check change when
        // digest/severity/groupCount were unchanged. Only
        // the bucket family is incomparable.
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
            ["other_omitted"] = 7, ["other_omitted_real"] = 5,
            ["a000"] = 1
        }, new JObject { ["byCheckVersion"] = 2 });
        check(BugMonitor.SafeInt(BugMonitorAudit
                  .CompareAuditAggregates("p", prev2, "c", cur2)
                  ["disagreementCount"], -1) == 0,
            "mon1437 guard: legacy bucket rename alone is clean");
        JObject cur2b = (JObject)cur2.DeepClone();
        ((JObject)cur2b["byCheck"])["a000"] = 2;
        JObject cmp2 = BugMonitorAudit.CompareAuditAggregates(
            "p", prev2, "c", cur2b);
        check(BugMonitor.SafeInt(cmp2["disagreementCount"], -1) >= 1 &&
              cmp2["facetsChanged"].ToString().Contains("byCheck"),
            "mon1437: legacy transition still compares non-bucket byCheck");

        // 3. Headroom cap: 268435456 capped the window, so a
        // registered secret past ~85M chars (encoded form
        // longer) straddling the cut leaked its kept prefix.
        // Headroom must scale to saturation, never cap below
        // 3x the longest form. Pure function: allocating an
        // 85M-char secret plus 6x variants in a test is not
        // viable, so the computation itself is the contract.
        MethodInfo headroom = typeof(LogRedactor).GetMethod(
            "HeadroomForLength",
            BindingFlags.NonPublic | BindingFlags.Static);
        check(headroom != null &&
              (int)headroom.Invoke(null,
                  new object[] { 100000000 }) > 268435456,
            "mon1437: headroom scales past old 256M cap");
        check(headroom != null &&
              (int)headroom.Invoke(null,
                  new object[] { int.MaxValue }) == int.MaxValue &&
              (int)headroom.Invoke(null,
                  new object[] { 0 }) == 16384,
            "mon1437 guard: headroom saturates, floor kept");

        // 4. droppedEvents headline excluded pending/deferred
        // cap drops (only trim evictions counted), so the
        // headline contradicted droppedByReason beside it.
        FreshDir();
        for (int i = 0; i < 1030; i++)
            BugMonitor.RecordStructured("info", "general",
                "deferred_headline_" + i, "recorded", "probe",
                null, 0, null, "Excel", "16.0", null, true);
        JObject doc4 = Doc();
        int deferred4 = BugMonitor.SafeInt(
            ((JObject)doc4["droppedByReason"])
                ["deferred_info_cap"], -1);
        // mon1507: headline also includes breadcrumb/
        // suppressed drops merged from this session.
        var reasons4 = (JObject)doc4["droppedByReason"];
        int headline4 = BugMonitor.SafeInt(doc4["summary"]
            ["droppedEvents"], -1);
        int expected4 =
            BugMonitor.SafeInt(doc4["droppedEvents"], 0) +
            deferred4 +
            Math.Max(0, BugMonitor.SafeInt(
                reasons4["pending_batch_cap"], 0)) +
            Math.Max(0, BugMonitor.SafeInt(
                reasons4["breadcrumb_cap"], 0)) +
            Math.Max(0, BugMonitor.SafeInt(
                reasons4["suppressed_ui_repeats"], 0));
        if (deferred4 != 6 || headline4 != expected4)
            Console.WriteLine("  detail mon1437 deferred=" +
                deferred4 + " summary=" + headline4 +
                " expected=" + expected4 + " reasons=" +
                reasons4.ToString(
                    Newtonsoft.Json.Formatting.None));
        check(deferred4 == 6 && headline4 == expected4,
            "mon1437: summary headline includes deferred drops");
        JObject report4 = BugMonitor.BuildSendableReport();
        check(BugMonitor.SafeInt(report4["droppedEvents"], -1) ==
              BugMonitor.SafeInt(doc4["summary"]
                  ["droppedEvents"], -2),
            "mon1437: export headline matches summary headline");
        FreshDir();
        MethodInfo enqueue4 = typeof(BugMonitor).GetMethod(
            "EnqueuePendingLocked",
            BindingFlags.NonPublic | BindingFlags.Static);
        var mega4 = new List<JObject>();
        for (int i = 0; i < 5100; i++)
            mega4.Add(new JObject
            {
                ["operation"] = "mega_headline_" + i,
                ["severity"] = "info", ["status"] = "recorded"
            });
        enqueue4.Invoke(null, new object[] { mega4, null });
        JObject doc4b = Doc();
        int pending4 = BugMonitor.SafeInt(
            ((JObject)doc4b["droppedByReason"])
                ["pending_batch_cap"], -1);
        var reasons4b = (JObject)doc4b["droppedByReason"];
        check(pending4 == 100 &&
              BugMonitor.SafeInt(doc4b["summary"]
                  ["droppedEvents"], -1) ==
                  BugMonitor.SafeInt(doc4b["droppedEvents"], 0) +
                  pending4 +
                  Math.Max(0, BugMonitor.SafeInt(
                      reasons4b["deferred_info_cap"], 0)) +
                  Math.Max(0, BugMonitor.SafeInt(
                      reasons4b["breadcrumb_cap"], 0)) +
                  Math.Max(0, BugMonitor.SafeInt(
                      reasons4b["suppressed_ui_repeats"], 0)),
            "mon1437: summary headline includes pending drops");

        // 5. Fresh: split-secret pass ran only on the first
        // 262144 chars; a whitespace-split secret in the tail
        // of a huge window leaked verbatim.
        LogRedactor.ClearKnownSecretsForTests();
        LogRedactor.RegisterKnownSecret("Ab3dEf7hJk9mNp2q");
        string split5 = "A b 3 d E f 7 h J k 9 m N p 2 q";
        string big5 = new string('x', 300000) + " " + split5;
        check(!LogRedactor.Redact(big5).Contains(split5),
            "mon1437: split secret redacted past 262144 slice");
        string cross5 = new string('x', 262130) + " " + split5 +
            " " + new string('y', 1000);
        check(!LogRedactor.Redact(cross5).Contains(split5),
            "mon1437: split secret crossing slice boundary redacted");
        LogRedactor.ClearKnownSecretsForTests();

        // 6. Fresh: plural negated statuses read as failures
        // (substring error/fail), inflating failure counts.
        check(!RuntimeDiagnosticJournal.IsFailureStatus("no_errors") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("zero_failures") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("without_errors") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("errors_none") &&
              RuntimeDiagnosticJournal.IsFailureStatus("errors_occurred") &&
              RuntimeDiagnosticJournal.IsFailureStatus("no_errors_then_failed"),
            "mon1437: plural negated statuses are not failures");
    }
}
