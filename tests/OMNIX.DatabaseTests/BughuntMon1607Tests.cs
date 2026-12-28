using System;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-25 16:07. Backlog: intra-family
// bucket redistribution (partially knowable: value multiset),
// real ~85M secret not allocated (headroom arithmetic already
// proven mon1437; variant expansion would allocate >1GB, so
// still not allocated by design). Fresh: punctuation/wide-gap
// split secrets, hyphen/space/zero-count negated statuses.
internal static class BughuntMon1607Tests
{
    public static void Run(Action<bool, string> check)
    {
        // 1. Legacy bucket family collapsed to total only
        // (mon1507): redistribution preserving the total
        // (5+7 -> 6+6) was invisible, although no legacy
        // interpretation matches it (bucket must be one of
        // the legacy values, the rest real). Compare the
        // sorted value multiset too. A pure swap preserving
        // the multiset stays unknowable from a legacy map.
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
        JObject prev1 = agg(new JObject
        {
            ["other_omitted"] = 5, ["other_omitted_2"] = 7,
            ["a000"] = 1
        }, null);
        JObject cur1 = agg(new JObject
        {
            ["other_omitted"] = 6,
            ["other_omitted_real"] = 6, ["a000"] = 1
        }, new JObject { ["byCheckVersion"] = 2 });
        JObject cmp1 = BugMonitorAudit.CompareAuditAggregates(
            "p", prev1, "c", cur1);
        check(BugMonitor.SafeInt(cmp1["disagreementCount"], -1) >= 1 &&
              cmp1["facetsChanged"].ToString().Contains("byCheck"),
            "mon1607: bucket redistribution 5+7->6+6 detected");
        // Guard: pure swap (bucket/real exchanged, same
        // multiset) is genuinely unknowable from legacy.
        JObject cur1b = agg(new JObject
        {
            ["other_omitted"] = 5,
            ["other_omitted_real"] = 7, ["a000"] = 1
        }, new JObject { ["byCheckVersion"] = 2 });
        check(BugMonitor.SafeInt(BugMonitorAudit
                  .CompareAuditAggregates("p", prev1, "c", cur1b)
                  ["disagreementCount"], -1) == 0,
            "mon1607 guard: bucket swap unknowable, stays clean");
        // Guard: family size change with same total
        // (5+7 -> 12 alone) also detected.
        JObject cur1c = agg(new JObject
        {
            ["other_omitted"] = 12, ["a000"] = 1
        }, new JObject { ["byCheckVersion"] = 2 });
        check(BugMonitor.SafeInt(BugMonitorAudit
                  .CompareAuditAggregates("p", prev1, "c", cur1c)
                  ["disagreementCount"], -1) >= 1,
            "mon1607: bucket family shrink same total detected");

        // 2. Split secret: only whitespace/zero-width/./-/_
        // separators and gaps <=8 were matched. Slash/colon/
        // pipe/comma chunking, JSON-array paste and wide
        // indent (newline + 16 spaces) leaked verbatim, and
        // the fail-closed sink check missed them too.
        LogRedactor.ClearKnownSecretsForTests();
        LogRedactor.RegisterKnownSecret("Ab3dEf7hJk9mNp2q");
        string slash2 = "Ab3d/Ef7h/Jk9m/Np2q";
        string colon2 = "A:b:3:d:E:f:7:h:J:k:9:m:N:p:2:q";
        string pipe2 = "Ab3d|Ef7h|Jk9m|Np2q";
        string json2 = "[\"A\",\"b\",\"3\",\"d\",\"E\",\"f\"," +
            "\"7\",\"h\",\"J\",\"k\",\"9\",\"m\",\"N\",\"p\"," +
            "\"2\",\"q\"]";
        var wide = new StringBuilder();
        foreach (char c in "Ab3dEf7hJk9mNp2q")
        {
            if (wide.Length > 0) wide.Append("\n                ");
            wide.Append(c);
        }
        string wide2 = wide.ToString();
        check(!LogRedactor.Redact("key " + slash2 + " end")
                  .Contains(slash2) &&
              !LogRedactor.Redact("key " + colon2 + " end")
                  .Contains(colon2) &&
              !LogRedactor.Redact("key " + pipe2 + " end")
                  .Contains(pipe2) &&
              !LogRedactor.Redact("key " + json2 + " end")
                  .Contains(json2) &&
              !LogRedactor.Redact("key " + wide2 + " end")
                  .Contains(wide2),
            "mon1607: punctuation/wide-gap split secret redacted");
        check(LogRedactor.ContainsKnownSecret("x " + slash2) &&
              LogRedactor.ContainsKnownSecret("x " + json2) &&
              LogRedactor.ContainsKnownSecret("x " + wide2),
            "mon1607: sink check detects punctuation/wide split");
        // Wide-gap match crossing the 262144 window edge:
        // span is 16 + 15*17 = 271 here, but a 128-char
        // secret at gap 32 spans 4192, past the old 2048
        // overlap; place this one astride the boundary.
        string pad2 = new string('x', 262144 - 100);
        check(!LogRedactor.Redact(pad2 + wide2 + " end")
                  .Contains(wide2),
            "mon1607: wide split secret across window redacted");
        check(LogRedactor.Redact("path a/b/c:d|e ok") ==
              "path a/b/c:d|e ok",
            "mon1607 guard: ordinary punctuation text untouched");
        LogRedactor.ClearKnownSecretsForTests();

        // 3. Negated statuses: hyphen/space forms and
        // zero-count forms read as failures (Fold kept '-'
        // and ' ', reassurance list lacked *_zero/*_0).
        check(!RuntimeDiagnosticJournal.IsFailureStatus("error-free") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("errors free") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("no error") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("not failed") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("errors_zero") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("failures_zero") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("error_count_0") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("errors=0") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("not_an_error") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("not_a_failure"),
            "mon1607: hyphen/space/zero-count negated not failures");
        check(RuntimeDiagnosticJournal.IsFailureStatus(
                  "error-free-then-failed") &&
              RuntimeDiagnosticJournal.IsFailureStatus(
                  "errors_zero_then_failed") &&
              RuntimeDiagnosticJournal.IsFailureStatus("errors=3") &&
              RuntimeDiagnosticJournal.IsFailureStatus("write-failed"),
            "mon1607 guard: real failure tails still failures");
    }
}
