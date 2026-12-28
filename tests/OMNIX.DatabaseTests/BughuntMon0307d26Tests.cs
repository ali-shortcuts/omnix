using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 03:07 fresh hunt: spaced
// := assignment label form, on/off evidence boolean
// spellings, Morse known-secret form; guards that the
// mon0307d26 encoded-present split prefilter still
// catches encoded split pastes.
internal static class BughuntMon0307d26Tests
{
    public static void Run(Action<bool, string> check)
    {
        LogRedactor.ClearKnownSecretsForTests();

        // 1. Spaced walrus/Go assignment leaked: the
        // generic separator consumed only ':' of ':='
        // and the value then started at '= ...', too
        // short to match. Unspaced := was covered by
        // accident (value included the '=').
        check(!LogRedactor.Redact(
                  "password := hunter2xyz done")
                  .Contains("hunter2xyz") &&
              !LogRedactor.Redact(
                  "api_key := \"hunter2xyz\"")
                  .Contains("hunter2xyz") &&
              !LogRedactor.Redact(
                  "token := hunter2xyz;")
                  .Contains("hunter2xyz"),
            "mon0307d26: spaced := label redacted");
        check(LogRedactor.Redact(
                  "count := 42 retries := 3")
                  .Contains("count := 42"),
            "mon0307d26 guard: plain := intact");

        // 2. YAML on/off boolean spellings split evidence
        // identity from the typed form, like yes/no did.
        check(BugMonitor.AuditFindingIdentity(
                  new JObject { ["flag"] = true }) ==
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["flag"] = "on" }) &&
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["flag"] = false }) ==
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["flag"] = "Off" }),
            "mon0307d26: evidence on/off identity");
        check(BugMonitor.AuditFindingIdentity(
                  new JObject { ["name"] = "online" }) !=
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["name"] = "on" }) &&
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["flag"] = true }) !=
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["flag"] = "off" }),
            "mon0307d26 guard: distinct evidence distinct");

        // 3. Morse paste of a registered secret leaked
        // verbatim (every other exotic encoding form
        // was registered; Morse was not).
        const string secret = "Zq9X" + "w8Er7Ty6Ui5Op";
        LogRedactor.RegisterKnownSecret(secret);
        string morse =
            "--.. --.- ----. -..- .-- ---.. . .-. " +
            "--... - -.-- -.... ..- .. ..... --- .--.";
        check(!LogRedactor.Redact("paste " + morse)
                  .Contains("--.. --.-") &&
              LogRedactor.ContainsKnownSecret(morse),
            "mon0307d26: Morse secret redacted");
        string morseSlash = morse.Replace(" ", "/");
        check(!LogRedactor.Redact("paste " + morseSlash)
                  .Contains("--../--.-"),
            "mon0307d26: Morse slash secret redacted");

        // 4. Guards: encoded split pastes still caught
        // after the encoded-present prefilter (entity,
        // quoted-printable, percent, CSS, U+, named
        // entity forms of one character, rest literal).
        check(!LogRedactor.Redact(
                  "x Z&#113;9Xw8Er7Ty6Ui5Op y")
                  .Contains("9Xw8Er7"),
            "mon0307d26 guard: entity split redacted");
        check(!LogRedactor.Redact(
                  "x Z=719Xw8Er7Ty6Ui5Op y")
                  .Contains("9Xw8Er7"),
            "mon0307d26 guard: QP split redacted");
        check(!LogRedactor.Redact(
                  "x Z%719Xw8Er7Ty6Ui5Op y")
                  .Contains("9Xw8Er7"),
            "mon0307d26 guard: percent split redacted");
        check(!LogRedactor.Redact(
                  "x Z\\71 9Xw8Er7Ty6Ui5Op y")
                  .Contains("9Xw8Er7"),
            "mon0307d26 guard: CSS split redacted");
        check(!LogRedactor.Redact(
                  "x ZU+00719Xw8Er7Ty6Ui5Op y")
                  .Contains("9Xw8Er7"),
            "mon0307d26 guard: U+ split redacted");
        LogRedactor.ClearKnownSecretsForTests();
        LogRedactor.RegisterKnownSecret(
            "ab-cd9Xw8Er7Ty6Ui5");
        check(!LogRedactor.Redact(
                  "x ab&hyphen;cd9Xw8Er7Ty6Ui5 y")
                  .Contains("cd9Xw8Er7"),
            "mon0307d26 guard: named split redacted");
        LogRedactor.ClearKnownSecretsForTests();
    }
}
