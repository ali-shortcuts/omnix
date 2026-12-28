using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-25 17:37. Fresh adjacent edges:
// camelCase/PascalCase machine tokens, quoted/spaced/JSON
// evidence values, octal/\U/\u{}/no-semicolon-entity/CSS
// split secrets, scalar aggregate whole counts.
internal static class BughuntMon1737d25Tests
{
    public static void Run(Action<bool, string> check)
    {
        // 1. CamelCase tokens: Fold collapsed every
        // separator class but not case boundaries, so
        // errorFree/noError/notFailed read as failures,
        // completedVerified was not a success and
        // providerCall fell to general.
        check(!RuntimeDiagnosticJournal.IsFailureStatus(
                  "errorFree") &&
              !RuntimeDiagnosticJournal.IsFailureStatus(
                  "noError") &&
              !RuntimeDiagnosticJournal.IsFailureStatus(
                  "notFailed") &&
              !RuntimeDiagnosticJournal.IsFailureStatus(
                  "zeroErrors") &&
              !RuntimeDiagnosticJournal.IsFailureStatus(
                  "ErrorFree"),
            "mon1737d: camelCase negated not failures");
        check(RuntimeDiagnosticJournal.IsFailureStatus(
                  "writeFailed") &&
              RuntimeDiagnosticJournal.IsFailureStatus(
                  "providerTimeout") &&
              RuntimeDiagnosticJournal.IsSuccessStatus(
                  "completedVerified") &&
              RuntimeDiagnosticJournal.CategoryOf(
                  "providerCall") == "provider" &&
              RuntimeDiagnosticJournal.CategoryOf(
                  "databaseStage") == "stage",
            "mon1737d guard: camelCase failure/success/category");

        // 2. Quoted / spaced / JSON evidence values: the
        // value charset stopped at the quote and the marker
        // required key=value verbatim, so verified="false",
        // verified = false and {"verified":false} all read
        // as clean success.
        check(RuntimeDiagnosticJournal.OutcomeOf("completed",
                  "verified=\"false\"") == "ambiguous" &&
              RuntimeDiagnosticJournal.OutcomeOf("completed",
                  "verified='false'") == "ambiguous" &&
              RuntimeDiagnosticJournal.OutcomeOf("completed",
                  "verified = false") == "ambiguous" &&
              RuntimeDiagnosticJournal.OutcomeOf("completed",
                  "{\"verified\":false}") == "ambiguous" &&
              RuntimeDiagnosticJournal.OutcomeOf("completed",
                  "outcome=\"failure\"") == "failure" &&
              RuntimeDiagnosticJournal.OutcomeOf("completed",
                  "errorCode=\"TIMEOUT\"") == "failure" &&
              RuntimeDiagnosticJournal.OutcomeOf("completed",
                  "failedWrites=\"3\"") == "ambiguous",
            "mon1737d: quoted/spaced/JSON evidence not success");
        var structured = new JObject();
        RuntimeDiagnosticJournal.AddStructuredFields(
            structured, null,
            "verified=\"true\"; verified=\"false\"; " +
            "failedWrites=\"0\"; failedWrites=\"3\"");
        check(structured["verified"] != null &&
              !(bool)structured["verified"] &&
              BugMonitor.SafeInt(
                  structured["failedWrites"], -1) == 3,
            "mon1737d: structured quoted worst evidence wins");
        check(RuntimeDiagnosticJournal.OutcomeOf("completed",
                  "verified=\"true\"") == "success" &&
              RuntimeDiagnosticJournal.OutcomeOf("completed",
                  "{\"verified\":true}") == "success",
            "mon1737d guard: quoted true stays success");

        // 3. Split secret in octal escape, \U 8-digit,
        // \u{...} code-point, semicolon-less entity and
        // CSS escape form: EncodedCharPattern knew none.
        LogRedactor.ClearKnownSecretsForTests();
        LogRedactor.RegisterKnownSecret("Ab3dEf7hJk9mNp2q");
        string octal = "\\101\\142\\063\\144\\105\\146\\067" +
            "\\150\\112\\153\\071\\155\\116\\160\\062\\161";
        string bigU = "\\U00000041\\U00000062\\U00000033" +
            "\\U00000064\\U00000045\\U00000066\\U00000037" +
            "\\U00000068\\U0000004A\\U0000006B\\U00000039" +
            "\\U0000006D\\U0000004E\\U00000070\\U00000032" +
            "\\U00000071";
        string braceU = "\\u{41}\\u{62}\\u{33}\\u{64}" +
            "\\u{45}\\u{66}\\u{37}\\u{68}\\u{4A}\\u{6B}" +
            "\\u{39}\\u{6D}\\u{4E}\\u{70}\\u{32}\\u{71}";
        string noSemi = "&#65 &#98 &#51 &#100 &#69 &#102 " +
            "&#55 &#104 &#74 &#107 &#57 &#109 &#78 &#112 " +
            "&#50 &#113";
        string css = "\\41 \\62 \\33 \\64 \\45 \\66 \\37 " +
            "\\68 \\4A \\6B \\39 \\6D \\4E \\70 \\32 \\71 ";
        check(!LogRedactor.Redact("key " + octal + " end")
                  .Contains(octal) &&
              !LogRedactor.Redact("key " + bigU + " end")
                  .Contains(bigU) &&
              !LogRedactor.Redact("key " + braceU + " end")
                  .Contains(braceU) &&
              !LogRedactor.Redact("key " + noSemi + " end")
                  .Contains("&#65") &&
              !LogRedactor.Redact("key " + css + "end")
                  .Contains(css),
            "mon1737d: octal/U/brace/entity/css split redacted");
        check(LogRedactor.ContainsKnownSecret("x " + octal) &&
              LogRedactor.ContainsKnownSecret("x " + braceU),
            "mon1737d: sink check detects octal/brace split");
        check(LogRedactor.Redact("a \\101 b &#65 c \\41 d") ==
              "a \\101 b &#65 c \\41 d",
            "mon1737d guard: ordinary escape text untouched");
        LogRedactor.ClearKnownSecretsForTests();

        // 4. Scalar aggregate counts: mon1707 fixed the
        // maps, but groupCount/malformedFindings still went
        // through SafeInt, so 4.4 rounded to 4 (clean) and
        // "4.0"/true fell to the -1 sentinel (not compared,
        // silently clean).
        Func<JToken, JToken, JObject> agg =
            delegate(JToken groups, JToken malformed)
            {
                return new JObject
                {
                    ["findingCount"] = 13,
                    ["malformedFindings"] = malformed,
                    ["groupCount"] = groups,
                    ["byCheck"] = new JObject { ["a000"] = 5 },
                    ["byCheckVersion"] = 2,
                    ["bySeverity"] =
                        new JObject { ["info"] = 13 },
                    ["digest"] = "same",
                    ["digestVersion"] = 2
                };
            };
        check(BugMonitor.SafeInt(BugMonitorAudit
                  .CompareAuditAggregates("p",
                      agg(4.4, 0), "c", agg(4, 0))
                  ["disagreementCount"], -1) >= 1,
            "mon1737d: groupCount float 4.4 vs 4 detected");
        check(BugMonitor.SafeInt(BugMonitorAudit
                  .CompareAuditAggregates("p",
                      agg(4, 0.6), "c", agg(4, 1))
                  ["disagreementCount"], -1) >= 1,
            "mon1737d: malformedFindings 0.6 vs 1 detected");
        check(BugMonitor.SafeInt(BugMonitorAudit
                  .CompareAuditAggregates("p",
                      agg("4.0", 0), "c", agg(4, 0))
                  ["disagreementCount"], -1) == 0,
            "mon1737d guard: groupCount string 4.0 equals 4");
        check(BugMonitor.SafeInt(BugMonitorAudit
                  .CompareAuditAggregates("p",
                      agg(true, 0), "c", agg(1, 0))
                  ["disagreementCount"], -1) >= 1,
            "mon1737d: groupCount bool vs 1 detected");
    }
}
