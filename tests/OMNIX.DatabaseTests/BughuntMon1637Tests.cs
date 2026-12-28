using System;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-25 16:37. Backlog: huge (~85M-char)
// registered secret expanded into >1GB of encoded variants
// and inflated every redaction window to int.MaxValue.
// Fresh adjacent edges: slash/leading-zero/none negated
// statuses, entity/percent-separated split secrets, and
// non-integer float bucket counts in the legacy compare.
internal static class BughuntMon1637Tests
{
    public static void Run(Action<bool, string> check)
    {
        // 1. Backlog: registering a huge secret must be
        // bounded. A 2M-char secret's variants alone retain
        // >70MB (two 12M-char \u escapes, hex, base64) and
        // its headroom (~36M) makes every bounded sink
        // redact megabytes; at 85M chars that is >1GB.
        // Bounded anchors (prefixes of the raw/encoded
        // forms) plus token-run extension must keep the
        // same sinks safe without the allocation.
        LogRedactor.ClearKnownSecretsForTests();
        var hugeSb = new StringBuilder(2000000);
        var rng = new Random(1637);
        const string alphabet =
            "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
        for (int i = 0; i < 2000000; i++)
            hugeSb.Append(alphabet[rng.Next(alphabet.Length)]);
        string huge = hugeSb.ToString();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        long before = GC.GetTotalMemory(false);
        LogRedactor.RegisterKnownSecret(huge);
        long retained = GC.GetTotalMemory(false) - before;
        check(retained < 16L * 1024 * 1024,
            "mon1637: huge secret registration bounded retained=" +
            retained);
        check(LogRedactor.KnownSecretHeadroom <= 262144,
            "mon1637: huge secret headroom bounded=" +
            LogRedactor.KnownSecretHeadroom);
        // Raw occurrence: prefix anchor match must extend
        // over the whole token, not leave the tail in clear.
        string rawText = "key " + huge.Substring(0, 100000) +
            "\nend";
        string rawOut = LogRedactor.Redact(rawText);
        check(!rawOut.Contains(huge.Substring(50000, 1000)) &&
              rawOut.Contains("<redacted-key>") &&
              rawOut.EndsWith("\nend"),
            "mon1637: huge secret raw token fully redacted");
        check(LogRedactor.ContainsKnownSecret(rawText),
            "mon1637: sink check detects huge secret token");
        // Encoded occurrences: base64/hex prefixes of the
        // huge secret are anchors too, extension eats rest.
        string b64 = Convert.ToBase64String(
            Encoding.UTF8.GetBytes(huge.Substring(0, 60000)));
        string b64Out = LogRedactor.Redact("k " + b64 + "\nend");
        check(!b64Out.Contains(b64.Substring(40000, 1000)) &&
              b64Out.EndsWith("\nend"),
            "mon1637: huge secret base64 token fully redacted");
        var hexSb = new StringBuilder();
        foreach (byte b in Encoding.UTF8.GetBytes(
                     huge.Substring(0, 30000)))
            hexSb.Append(b.ToString("x2"));
        string hex = hexSb.ToString();
        string hexOut = LogRedactor.Redact("k " + hex + "\nend");
        check(!hexOut.Contains(hex.Substring(30000, 1000)) &&
              hexOut.EndsWith("\nend"),
            "mon1637: huge secret hex token fully redacted");
        // Guard: ordinary long token without the anchor is
        // not eaten by extension (pattern rules may still
        // redact it as opaque; the tail word must survive).
        check(LogRedactor.Redact("note " +
                  new string('q', 5000) + " tail")
                  .EndsWith(" tail"),
            "mon1637 guard: non-anchor token tail survives");
        LogRedactor.ClearKnownSecretsForTests();
        huge = null;
        hugeSb = null;

        // 2. Negated statuses, adjacent forms: slash
        // separator (Fold collapsed -/space/:/= but not /),
        // leading zero count, singular *_none, and negated
        // head with a benign suffix (not_failed_yet).
        check(!RuntimeDiagnosticJournal.IsFailureStatus("error/free") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("no/error") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("errors/none") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("0_errors") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("0 failures") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("error_none") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("failure: none") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("not_failed_yet") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("not_an_error_found") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("never_failed_before"),
            "mon1637: slash/zero/none negated not failures");
        check(RuntimeDiagnosticJournal.IsFailureStatus(
                  "0_errors_then_failed") &&
              RuntimeDiagnosticJournal.IsFailureStatus(
                  "error_none_then_failed") &&
              RuntimeDiagnosticJournal.IsFailureStatus(
                  "not_failed_yet_then_failed") &&
              RuntimeDiagnosticJournal.IsFailureStatus(
                  "write/failed") &&
              RuntimeDiagnosticJournal.IsFailureStatus("3_errors"),
            "mon1637 guard: real failure tails still failures");

        // 3. Split secret with alphanumeric-bearing
        // separators: HTML entities, percent-encoding and
        // literal \u escapes between characters defeated
        // the [^A-Za-z0-9] gap (digits/letters inside the
        // separator), leaking the secret verbatim.
        LogRedactor.ClearKnownSecretsForTests();
        LogRedactor.RegisterKnownSecret("Ab3dEf7hJk9mNp2q");
        string entity = "A&#98;3&#100;E&#102;7&#104;J&#107;9" +
            "&#109;N&#112;2&#113;";
        string percent = "A%62%33%64%45%66%37%68%4A%6B%39" +
            "%6D%4E%70%32%71";
        string unicode = "A\\u0062\\u0033\\u0064\\u0045" +
            "\\u0066\\u0037\\u0068\\u004a\\u006b\\u0039" +
            "\\u006d\\u004e\\u0070\\u0032\\u0071";
        check(!LogRedactor.Redact("key " + entity + " end")
                  .Contains(entity) &&
              !LogRedactor.Redact("key " + percent + " end")
                  .Contains(percent) &&
              !LogRedactor.Redact("key " + unicode + " end")
                  .Contains(unicode),
            "mon1637: entity/percent/unicode split secret redacted");
        check(LogRedactor.ContainsKnownSecret("x " + entity) &&
              LogRedactor.ContainsKnownSecret("x " + percent),
            "mon1637: sink check detects entity/percent split");
        check(LogRedactor.Redact("a &#98; b %62 c") ==
              "a &#98; b %62 c",
            "mon1637 guard: ordinary entity text untouched");
        LogRedactor.ClearKnownSecretsForTests();

        // 4. Legacy bucket family: non-integer float counts
        // were rounded by SafeLong (5.4 -> 5) while the
        // string form "5.4" counted malformed, so a real
        // change 5.4 -> 5 compared clean. Floats that are
        // not whole counts are malformed, like strings.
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
        JObject prev4 = agg(new JObject
        {
            ["other_omitted"] = 5.4, ["a000"] = 1
        }, null);
        JObject cur4 = agg(new JObject
        {
            ["other_omitted"] = 5, ["a000"] = 1
        }, new JObject { ["byCheckVersion"] = 2 });
        check(BugMonitor.SafeInt(BugMonitorAudit
                  .CompareAuditAggregates("p", prev4, "c", cur4)
                  ["disagreementCount"], -1) >= 1,
            "mon1637: float bucket 5.4 vs 5 detected");
        // Guard: whole float 5.0 equals integer 5 (same
        // count, different JSON number spelling).
        JObject prev4b = agg(new JObject
        {
            ["other_omitted"] = 5.0, ["a000"] = 1
        }, null);
        check(BugMonitor.SafeInt(BugMonitorAudit
                  .CompareAuditAggregates("p", prev4b, "c", cur4)
                  ["disagreementCount"], -1) == 0,
            "mon1637 guard: whole float bucket equals integer");
    }
}
