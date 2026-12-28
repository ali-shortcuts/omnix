using System;
using System.Diagnostics;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 01:37. Backlog: timed perf at
// cap under load, digestVersion/byCheckVersion malformed
// handling, fresh label/form hunt. Fresh: severity
// punctuation fold vs bySeverity, evidence date/bool/
// number spellings, Crockford/RFC1924/binary/octal
// known-secret forms.
internal static class BughuntMon0137d26Tests
{
    private static JObject Aggregate()
    {
        return new JObject
        {
            ["findingCount"] = 2,
            ["malformedFindings"] = 0,
            ["groupCount"] = 1,
            ["byCheck"] = new JObject { ["a"] = 2 },
            ["byCheckVersion"] = 2,
            ["bySeverity"] = new JObject
                { ["warning"] = 2 },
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

    private static int Count(JObject cmp)
    {
        return BugMonitor.SafeInt(
            cmp["disagreementCount"], -1);
    }

    private static JObject Finding(string severity)
    {
        return new JObject
        {
            ["checkId"] = "design.x",
            ["category"] = "design",
            ["severity"] = severity,
            ["evidence"] = new JObject { ["pair"] = "a" }
        };
    }

    public static void Run(Action<bool, string> check)
    {
        LogRedactor.ClearKnownSecretsForTests();

        // 1. Backlog: digestVersion went through SafeInt,
        // which ROUNDS 2.4 to 2 (comparable, clean) and
        // defaults "bogus"/true to legacy 1 (silently
        // incomparable). A present malformed version vs
        // a valid one is data-quality disagreement, like
        // the mon0107d26 malformed digest; malformed vs
        // malformed and absent (legacy) vs valid are not.
        JObject prevD = Aggregate();
        prevD["digestVersion"] = 2.4;
        JObject cmpD = BugMonitorAudit
            .CompareAuditAggregates(
                "p", prevD, "c", Aggregate());
        check(Count(cmpD) == 1 &&
              HasKind(cmpD, "aggregate_digest_changed") &&
              cmpD["facetsChanged"].ToString()
                  .Contains("digest"),
            "mon0137d26: rounded digestVersion malformed");
        JObject prevD2 = Aggregate();
        prevD2["digestVersion"] = "bogus";
        check(Count(BugMonitorAudit
                  .CompareAuditAggregates(
                      "p", prevD2, "c", Aggregate())) == 1,
            "mon0137d26: bogus digestVersion named");
        JObject curD2 = Aggregate();
        curD2["digestVersion"] = true;
        check(Count(BugMonitorAudit
                  .CompareAuditAggregates(
                      "p", prevD2, "c", curD2)) == 0,
            "mon0137d26 guard: malformed digestVersion pair");
        JObject prevD3 = Aggregate();
        prevD3.Remove("digestVersion");
        prevD3["digest"] = "different";
        check(Count(BugMonitorAudit
                  .CompareAuditAggregates(
                      "p", prevD3, "c", Aggregate())) == 0,
            "mon0137d26 guard: legacy digestVersion clean");
        // Whole spellings of the version still compare.
        JObject prevD4 = Aggregate();
        prevD4["digestVersion"] = "2";
        prevD4["digest"] = "different";
        check(HasKind(BugMonitorAudit
                  .CompareAuditAggregates(
                      "p", prevD4, "c", Aggregate()),
                  "aggregate_digest_changed"),
            "mon0137d26 guard: string digestVersion compares");
        JObject prevD5 = Aggregate();
        prevD5["digestVersion"] = -2;
        check(Count(BugMonitorAudit
                  .CompareAuditAggregates(
                      "p", prevD5, "c", Aggregate())) == 1,
            "mon0137d26: negative digestVersion malformed");

        // 2. Backlog: byCheckVersion likewise: 1.6 rounded
        // to 2 (legacy bucket collapse skipped, naming
        // fabricated/erased changes) and true defaulted
        // to legacy 1 silently. Malformed vs valid is
        // named; the bucket family still collapses so a
        // pure naming difference adds no check facet.
        JObject prevB = Aggregate();
        prevB["byCheckVersion"] = 1.6;
        prevB["byCheck"] = new JObject
            { ["a"] = 1, ["other_omitted"] = 1 };
        JObject curB = Aggregate();
        curB["byCheck"] = new JObject
            { ["a"] = 1, ["other_omitted"] = 1 };
        JObject cmpB = BugMonitorAudit
            .CompareAuditAggregates("p", prevB, "c", curB);
        check(Count(cmpB) == 1 &&
              HasKind(cmpB,
                  "aggregate_bycheck_version_changed") &&
              cmpB["facetsChanged"].ToString()
                  .Contains("byCheckVersion"),
            "mon0137d26: rounded byCheckVersion malformed");
        JObject prevB2 = Aggregate();
        prevB2["byCheckVersion"] = true;
        check(Count(BugMonitorAudit
                  .CompareAuditAggregates(
                      "p", prevB2, "c", Aggregate())) == 1,
            "mon0137d26: bool byCheckVersion named");
        JObject curB2 = Aggregate();
        curB2["byCheckVersion"] = "x";
        check(Count(BugMonitorAudit
                  .CompareAuditAggregates(
                      "p", prevB2, "c", curB2)) == 0,
            "mon0137d26 guard: malformed byCheckVersion pair");
        JObject prevB3 = Aggregate();
        prevB3.Remove("byCheckVersion");
        prevB3["byCheck"] = new JObject
            { ["a"] = 1, ["other_omitted"] = 1 };
        check(Count(BugMonitorAudit
                  .CompareAuditAggregates(
                      "p", prevB3, "c", curB)) == 0,
            "mon0137d26 guard: legacy byCheckVersion clean");

        // 3. Fresh dual: bySeverity keys fold punctuation
        // (mon0107d26) but a finding severity "warning!"
        // was malformed, so the two monitors disagreed
        // on the same spelling. Punctuation/case spelling
        // of a KNOWN severity folds; unknown stays
        // malformed.
        JObject cmpSev = BugMonitorAudit.CompareAuditRuns(
            "p", new JArray(Finding("warning!")),
            "c", new JArray(Finding("warning")));
        check(Count(cmpSev) == 0 &&
              BugMonitor.SafeInt(
                  cmpSev["previousMalformedFindings"],
                  -1) == 0,
            "mon0137d26: severity punctuation folds");
        JObject cmpSev2 = BugMonitorAudit.CompareAuditRuns(
            "p", new JArray(Finding("bogus!")),
            "c", new JArray(Finding("warning")));
        check(BugMonitor.SafeInt(
                  cmpSev2["previousMalformedFindings"],
                  -1) == 1,
            "mon0137d26 guard: unknown severity malformed");

        // 4. Fresh evidence spellings: lowercase t/z and
        // space-separated timestamps, hour-only offset,
        // yes/no booleans and .5 / 5. numbers split one
        // finding from its typed/canonical form.
        string idDate = BugMonitor.AuditFindingIdentity(
            new JObject
                { ["at"] = "2026-12-26T01:37:00Z" });
        check(idDate == BugMonitor.AuditFindingIdentity(
                  new JObject
                  {
                      ["at"] = "2026-12-26t01:37:00z"
                  }) &&
              idDate == BugMonitor.AuditFindingIdentity(
                  new JObject
                  {
                      ["at"] = "2026-12-26 01:37:00Z"
                  }) &&
              idDate == BugMonitor.AuditFindingIdentity(
                  new JObject
                  {
                      ["at"] =
                          "2026-12-26T05:37:00+04"
                  }),
            "mon0137d26: evidence date spellings identity");
        check(BugMonitor.AuditFindingIdentity(
                  new JObject { ["flag"] = true }) ==
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["flag"] = "yes" }) &&
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["flag"] = false }) ==
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["flag"] = "No" }),
            "mon0137d26: evidence yes/no identity");
        check(BugMonitor.AuditFindingIdentity(
                  new JObject { ["ratio"] = 0.5 }) ==
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["ratio"] = ".5" }) &&
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["ratio"] = 5 }) ==
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["ratio"] = "5." }),
            "mon0137d26: evidence .5/5. identity");
        check(BugMonitor.AuditFindingIdentity(
                  new JObject { ["flag"] = true }) !=
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["flag"] = "no" }) &&
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["name"] = "yesterday" }) !=
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["name"] = "yes" }),
            "mon0137d26 guard: distinct evidence distinct");

        // 5. Fresh label/form hunt: pass_word/pass-word,
        // pass_code and *_code OTP labels (totp/mfa/cvv),
        // Persian label + colon, "password is:" prose and
        // PHP/Ruby => plus arrow assignments leaked.
        check(!LogRedactor.Redact(
                  "pass_word=hunter2xyz pass-word=hunter2xyz")
                  .Contains("hunter2xyz"),
            "mon0137d26: pass_word label redacted");
        check(!LogRedactor.Redact(
                  "pass_code=482913 totp_code=482913 " +
                  "mfa_code=482913 cvv_code=123")
                  .Contains("482913") &&
              !LogRedactor.Redact("cvv_code=123")
                  .Contains("123"),
            "mon0137d26: pass/totp/mfa/cvv code redacted");
        check(!LogRedactor.Redact(
                  "رمز عبور: hunter2xyz")
                  .Contains("hunter2xyz") &&
              !LogRedactor.Redact(
                  "کلید API: hunter2xyz")
                  .Contains("hunter2xyz"),
            "mon0137d26: Persian label colon redacted");
        check(!LogRedactor.Redact(
                  "my password is: hunter2xyz ok")
                  .Contains("hunter2xyz") &&
              !LogRedactor.Redact(
                  "api key is: hunter2xyz ok")
                  .Contains("hunter2xyz"),
            "mon0137d26: label is-colon redacted");
        check(!LogRedactor.Redact(
                  "'password' => 'hunter2xyz', " +
                  "\"api_key\" => \"hunter2xyz\"")
                  .Contains("hunter2xyz") &&
              !LogRedactor.Redact(
                  "password -> hunter2xyz done")
                  .Contains("hunter2xyz"),
            "mon0137d26: arrow assignment redacted");
        check(LogRedactor.Redact(
                  "pass_word_count=5 token_count=42 " +
                  "password policy is: strict and long")
                  .Contains("pass_word_count=5") &&
              LogRedactor.Redact(
                  "password policy is: strict and long")
                  .Contains("strict"),
            "mon0137d26 guard: label prose intact");

        // 6. Fresh known-secret encodings: Crockford
        // base32, RFC 1924 base85 and binary/octal byte
        // lists leaked verbatim.
        const string secret = "sk-l" + "ive-AB12CD34EF56";
        LogRedactor.RegisterKnownSecret(secret);
        string crock = "EDNJTV39ESJJTGA264S46H1K6H2MCD9P";
        check(!LogRedactor.Redact("paste " + crock)
                  .Contains("EDNJTV39") &&
              !LogRedactor.Redact(
                  "paste " + crock.ToLowerInvariant())
                  .Contains("ednjtv39") &&
              LogRedactor.ContainsKnownSecret(crock),
            "mon0137d26: Crockford base32 redacted");
        string b85 = "b89VZX?A5TK|(PyLqsz)MMgC?";
        check(!LogRedactor.Redact("paste " + b85)
                  .Contains("b89VZX") &&
              LogRedactor.ContainsKnownSecret(b85),
            "mon0137d26: RFC1924 base85 redacted");
        string binary =
            "01110011 01101011 00101101 01101100 " +
            "01101001 01110110 01100101 00101101 " +
            "01000001 01000010 00110001 00110010 " +
            "01000011 01000100 00110011 00110100 " +
            "01000101 01000110 00110101 00110110";
        check(!LogRedactor.Redact("paste " + binary)
                  .Contains("01110011 01101011") &&
              LogRedactor.ContainsKnownSecret(binary),
            "mon0137d26: binary byte list redacted");
        string octal =
            "163 153 055 154 151 166 145 055 101 102 " +
            "061 062 103 104 063 064 105 106 065 066";
        check(!LogRedactor.Redact("paste " + octal)
                  .Contains("163 153 055") &&
              LogRedactor.ContainsKnownSecret(octal),
            "mon0137d26: octal byte list redacted");
        LogRedactor.ClearKnownSecretsForTests();

        // 7. Backlog timed perf at cap under load: 512
        // primaries (all forms), long clean audit text
        // plus short summaries, oldest/newest still
        // redact. Bound is a regression ceiling with
        // headroom over the measured base, printed for
        // the cycle report.
        for (int i = 0; i < 512; i++)
            LogRedactor.RegisterKnownSecret(
                "key-" + i.ToString("D4") +
                "-abcdefghij0123456789");
        var load = new System.Text.StringBuilder();
        for (int i = 0; i < 60; i++)
            load.Append(
                "audit check design.contrast ratio=4.52 " +
                "status=ok durationMs=123 " +
                "provider=example model=test-1 ");
        string loadText = load.ToString();
        Console.WriteLine("mon0137d26 perf start");
        LogRedactor.Redact(loadText);
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 10; i++)
            LogRedactor.Redact(loadText);
        for (int i = 0; i < 10; i++)
            LogRedactor.Redact(
                "audit done checks=42 findings=0");
        sw.Stop();
        Console.WriteLine(
            "mon0137d26 timing cap512 load10+short10: " +
            sw.ElapsedMilliseconds + "ms");
        check(sw.ElapsedMilliseconds < 30000,
            "mon0137d26: cap perf under load bounded");
        check(!LogRedactor.Redact(
                  "old key-0000-abcdefghij0123456789 end")
                  .Contains("key-0000") &&
              !LogRedactor.Redact(
                  "new key-0511-abcdefghij0123456789 end")
                  .Contains("key-0511") &&
              LogRedactor.Redact(loadText)
                  .Contains("checks") == false &&
              LogRedactor.Redact(loadText)
                  .Contains("ratio=4.52"),
            "mon0137d26: cap correctness under load");
        LogRedactor.ClearKnownSecretsForTests();
    }
}
