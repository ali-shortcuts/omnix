using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-25 17:07. Fresh adjacent edges:
// general (non-bucket) aggregate map float/string counts,
// \x and quoted-printable split secrets, dotted/pipe/
// unicode-separator machine tokens, and conflicting
// duplicate / bracketed detail evidence tokens.
internal static class BughuntMon1707d25Tests
{
    public static void Run(Action<bool, string> check)
    {
        // 1. mon1637 fixed float counts only inside the
        // legacy bucket-family collapse; the general map
        // compare (byCheck non-bucket, bySeverity) still
        // rounded 5.4 -> 5 via SafeLong, so a real change
        // compared clean. String "5.0" was malformed while
        // float 5.0 was numeric, fabricating the reverse.
        Func<JObject, JObject, JObject> agg =
            delegate(JObject byCheck, JObject bySeverity)
            {
                return new JObject
                {
                    ["findingCount"] = 13,
                    ["malformedFindings"] = 0,
                    ["groupCount"] = 4,
                    ["byCheck"] = byCheck,
                    ["byCheckVersion"] = 2,
                    ["bySeverity"] = bySeverity,
                    ["digest"] = "same",
                    ["digestVersion"] = 2
                };
            };
        JObject sev = new JObject { ["info"] = 13 };
        check(BugMonitor.SafeInt(BugMonitorAudit
                  .CompareAuditAggregates("p",
                      agg(new JObject { ["a000"] = 5.4 }, sev),
                      "c",
                      agg(new JObject { ["a000"] = 5 }, sev))
                  ["disagreementCount"], -1) >= 1,
            "mon1707: general byCheck float 5.4 vs 5 detected");
        check(BugMonitor.SafeInt(BugMonitorAudit
                  .CompareAuditAggregates("p",
                      agg(new JObject { ["a000"] = 5 },
                          new JObject { ["info"] = 12.6 }),
                      "c",
                      agg(new JObject { ["a000"] = 5 }, sev))
                  ["disagreementCount"], -1) >= 1,
            "mon1707: bySeverity float 12.6 vs 13 detected");
        check(BugMonitor.SafeInt(BugMonitorAudit
                  .CompareAuditAggregates("p",
                      agg(new JObject { ["a000"] = "5.0" }, sev),
                      "c",
                      agg(new JObject { ["a000"] = 5 }, sev))
                  ["disagreementCount"], -1) == 0,
            "mon1707 guard: string 5.0 equals integer 5");
        check(BugMonitor.SafeInt(BugMonitorAudit
                  .CompareAuditAggregates("p",
                      agg(new JObject { ["a000"] = "5.4" }, sev),
                      "c",
                      agg(new JObject { ["a000"] = 5 }, sev))
                  ["disagreementCount"], -1) >= 1,
            "mon1707: string 5.4 vs 5 detected");

        // 2. Split secret in \xHH (JS/Python hex escape) and
        // quoted-printable =HH form: EncodedCharPattern
        // knew entity/percent/\u only, so both leaked.
        LogRedactor.ClearKnownSecretsForTests();
        LogRedactor.RegisterKnownSecret("Ab3dEf7hJk9mNp2q");
        string hexEsc = "\\x41\\x62\\x33\\x64\\x45\\x66\\x37" +
            "\\x68\\x4a\\x6b\\x39\\x6d\\x4e\\x70\\x32\\x71";
        string qp = "=41=62=33=64=45=66=37=68=4A=6B=39" +
            "=6D=4E=70=32=71";
        check(!LogRedactor.Redact("key " + hexEsc + " end")
                  .Contains(hexEsc) &&
              !LogRedactor.Redact("key " + qp + " end")
                  .Contains(qp),
            "mon1707: hex-escape/quoted-printable split redacted");
        check(LogRedactor.ContainsKnownSecret("x " + hexEsc) &&
              LogRedactor.ContainsKnownSecret("x " + qp),
            "mon1707: sink check detects hex/qp split");
        check(LogRedactor.Redact("a \\x41 b =41 c") ==
              "a \\x41 b =41 c",
            "mon1707 guard: ordinary escape text untouched");
        LogRedactor.ClearKnownSecretsForTests();

        // 3. Dotted / pipe / unicode-separator machine
        // tokens: Fold collapsed -/space/:/=// but not '.',
        // '|', NBSP or non-breaking hyphen, so reassurance
        // forms read as failures, dotted successes were not
        // successes and dotted events fell to general.
        check(!RuntimeDiagnosticJournal.IsFailureStatus(
                  "error.free") &&
              !RuntimeDiagnosticJournal.IsFailureStatus(
                  "error|free") &&
              !RuntimeDiagnosticJournal.IsFailureStatus(
                  "no\u00A0error") &&
              !RuntimeDiagnosticJournal.IsFailureStatus(
                  "error\u2011free") &&
              !RuntimeDiagnosticJournal.IsFailureStatus(
                  "errors.none") &&
              !RuntimeDiagnosticJournal.IsFailureStatus(
                  "not.failed"),
            "mon1707: dotted/pipe/unicode negated not failures");
        check(RuntimeDiagnosticJournal.IsFailureStatus(
                  "write.failed") &&
              RuntimeDiagnosticJournal.IsFailureStatus(
                  "error|then|failed") &&
              RuntimeDiagnosticJournal.IsSuccessStatus(
                  "completed.verified") &&
              RuntimeDiagnosticJournal.CategoryOf(
                  "provider.call") == "provider" &&
              RuntimeDiagnosticJournal.CategoryOf(
                  "database.stage") == "stage",
            "mon1707 guard: dotted failure/success/category");

        // 4. Conflicting duplicate evidence tokens: first
        // value won everywhere, so verified=true followed
        // by verified=false (or outcome=success then
        // outcome=failure) counted a clean success; a
        // bracketed token was not a token at all.
        check(RuntimeDiagnosticJournal.OutcomeOf("completed",
                  "verified=true; verified=false") ==
                  "ambiguous" &&
              RuntimeDiagnosticJournal.OutcomeOf("completed",
                  "outcome=success; outcome=failure") ==
                  "failure" &&
              RuntimeDiagnosticJournal.OutcomeOf("completed",
                  "failedWrites=0; failedWrites=3") ==
                  "ambiguous" &&
              RuntimeDiagnosticJournal.OutcomeOf("completed",
                  "errorCode=None; errorCode=TIMEOUT") ==
                  "failure" &&
              RuntimeDiagnosticJournal.OutcomeOf("completed",
                  "(verified=false)") == "ambiguous",
            "mon1707: conflicting/bracketed evidence not success");
        var structured = new JObject();
        RuntimeDiagnosticJournal.AddStructuredFields(
            structured, null,
            "verified=true; verified=false; " +
            "failedWrites=0; failedWrites=3");
        check(structured["verified"] != null &&
              !(bool)structured["verified"] &&
              BugMonitor.SafeInt(
                  structured["failedWrites"], -1) == 3,
            "mon1707: structured fields worst evidence wins");
        check(RuntimeDiagnosticJournal.OutcomeOf("completed",
                  "verified=true; verified=true") ==
                  "success",
            "mon1707 guard: agreeing duplicates stay success");
    }
}
