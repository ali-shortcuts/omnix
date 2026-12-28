using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 01:07. Backlog: findingCount
// suppression vs malformed-always, fresh dual-monitor
// hunt, perf cost ~88 forms at 512 cap. Fresh: unknown
// severity / punctuation checkId masquerade, bySeverity
// punctuation keys, malformed digest, evidence scalar
// spellings, named-entity secret chars.
internal static class BughuntMon0107d26Tests
{
    private static JObject Finding(string checkId,
        string category, string severity, string identity)
    {
        var f = new JObject
        {
            ["checkId"] = checkId,
            ["category"] = category,
            ["severity"] = severity,
            ["evidence"] = new JObject { ["pair"] = "a" }
        };
        if (identity != null) f["identity"] = identity;
        return f;
    }

    private static JObject Aggregate(long findingCount,
        long malformed, long groupCount, JObject byCheck)
    {
        return new JObject
        {
            ["findingCount"] = findingCount,
            ["malformedFindings"] = malformed,
            ["groupCount"] = groupCount,
            ["byCheck"] = byCheck,
            ["byCheckVersion"] = 2,
            ["bySeverity"] = new JObject
                { ["warning"] = findingCount },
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

    public static void Run(Action<bool, string> check)
    {
        LogRedactor.ClearKnownSecretsForTests();

        // 1. Backlog: malformed-only change suppressed a
        // simultaneous findingCount change (malformed is
        // excluded from the total, so it cannot explain
        // it); facetsChanged named it, count/entry dropped.
        JObject prev1 = Aggregate(5, 0, 1,
            new JObject { ["a"] = 5 });
        JObject cur1 = Aggregate(9, 3, 1,
            new JObject { ["a"] = 5 });
        cur1["bySeverity"] =
            new JObject { ["warning"] = 5 };
        JObject cmp1 = BugMonitorAudit
            .CompareAuditAggregates("p", prev1, "c", cur1);
        check(Count(cmp1) == 2 &&
              HasKind(cmp1, "malformed_findings_changed") &&
              HasKind(cmp1,
                  "aggregate_finding_count_changed"),
            "mon0107d26: findingCount beside malformed counted");

        // 2. Malformed scalar (findingCount/groupCount) is
        // data quality, independent like malformedFindings:
        // a byCheck change must not suppress it.
        JObject prev2 = Aggregate(1, 0, 1,
            new JObject { ["a"] = 1 });
        prev2["findingCount"] = "1.4";
        JObject cur2 = Aggregate(2, 0, 1,
            new JObject { ["a"] = 2 });
        JObject cmp2 = BugMonitorAudit
            .CompareAuditAggregates("p", prev2, "c", cur2);
        check(HasKind(cmp2,
                  "aggregate_finding_count_changed") &&
              Count(cmp2) == 2,
            "mon0107d26: malformed findingCount always counted");
        JObject prev3 = Aggregate(1, 0, 1,
            new JObject { ["a"] = 1 });
        prev3["groupCount"] = true;
        JObject cmp3 = BugMonitorAudit
            .CompareAuditAggregates("p", prev3, "c", cur2);
        check(HasKind(cmp3,
                  "aggregate_group_count_changed") &&
              Count(cmp3) == 2,
            "mon0107d26: malformed groupCount always counted");

        // Guard: a whole findingCount change explained by
        // byCheck stays one facet, not double-counted.
        JObject cmpGuard = BugMonitorAudit
            .CompareAuditAggregates("p",
                Aggregate(1, 0, 1,
                    new JObject { ["a"] = 1 }),
                "c", cur2);
        check(Count(cmpGuard) == 1,
            "mon0107d26 guard: explained total one facet");

        // 3. Fresh dual: unknown severity masqueraded as
        // warning (NormalizeSeverity fallback), merging
        // garbage with a real warning; bySeverity kept it
        // apart, so the two monitors disagreed silently.
        var prevSev = new JArray(Finding(
            "design.x", "design", "bogus", null));
        var curSev = new JArray(Finding(
            "design.x", "design", "warning", null));
        JObject cmpSev = BugMonitorAudit.CompareAuditRuns(
            "p", prevSev, "c", curSev);
        check(BugMonitor.SafeInt(
                  cmpSev["previousMalformedFindings"],
                  -1) == 1 && Count(cmpSev) >= 1,
            "mon0107d26: unknown severity malformed");
        // Known aliases still fold, not malformed.
        var prevAlias = new JArray(Finding(
            "design.x", "design", "warn", null));
        check(Count(BugMonitorAudit.CompareAuditRuns(
                  "p", prevAlias, "c", curSev)) == 0,
            "mon0107d26 guard: warn alias folds");

        // 4. Fresh dual: punctuation-only checkId cleaned
        // to "unknown", merging !!! / ??? / a real
        // unknown check into one group (category had the
        // mon2307d fix, checkId did not).
        var prevPunct = new JArray(Finding(
            "!!!", "design", "warning", null));
        var curUnknown = new JArray(Finding(
            "unknown", "design", "warning", null));
        JObject cmpPunct = BugMonitorAudit
            .CompareAuditRuns("p", prevPunct, "c",
                curUnknown);
        check(BugMonitor.SafeInt(
                  cmpPunct["previousMalformedFindings"],
                  -1) == 1,
            "mon0107d26: punctuation checkId malformed");

        // 5. Fresh dual aggregate: bySeverity keys with
        // punctuation ("warning!") fabricated a facet
        // change; byCheck punctuation already folded.
        JObject prev5 = Aggregate(2, 0, 1,
            new JObject { ["a"] = 2 });
        prev5["bySeverity"] =
            new JObject { ["warning!"] = 2 };
        JObject cur5 = Aggregate(2, 0, 1,
            new JObject { ["a"] = 2 });
        check(Count(BugMonitorAudit
                  .CompareAuditAggregates(
                      "p", prev5, "c", cur5)) == 0,
            "mon0107d26: bySeverity punctuation folds");

        // 6. Fresh dual aggregate: a present but
        // non-string digest silently disabled the digest
        // facet (SafeString null = legacy absent), while
        // a blank string disagreed. Malformed vs valid
        // is a disagreement; malformed vs malformed and
        // absent (legacy) vs valid are not.
        JObject prev6 = Aggregate(1, 0, 1,
            new JObject { ["a"] = 1 });
        prev6["digest"] = 12345;
        JObject cur6 = Aggregate(1, 0, 1,
            new JObject { ["a"] = 1 });
        JObject cmp6 = BugMonitorAudit
            .CompareAuditAggregates("p", prev6, "c", cur6);
        check(Count(cmp6) >= 1 &&
              HasKind(cmp6, "aggregate_digest_changed"),
            "mon0107d26: malformed digest named");
        JObject cur6b = Aggregate(1, 0, 1,
            new JObject { ["a"] = 1 });
        cur6b["digest"] = true;
        check(Count(BugMonitorAudit
                  .CompareAuditAggregates(
                      "p", prev6, "c", cur6b)) == 0,
            "mon0107d26 guard: malformed digest pair clean");
        JObject prev6c = Aggregate(1, 0, 1,
            new JObject { ["a"] = 1 });
        prev6c.Remove("digest");
        check(Count(BugMonitorAudit
                  .CompareAuditAggregates(
                      "p", prev6c, "c", cur6)) == 0,
            "mon0107d26 guard: legacy absent digest clean");

        // 7. Evidence identity scalar spellings: numeric
        // string vs number, bool string vs bool, and an
        // offset timestamp string vs its UTC form split
        // one finding (mon2137d fixed number/Date-token
        // spellings, not string spellings).
        string idNum = BugMonitor.AuditFindingIdentity(
            new JObject { ["ratio"] = 1 });
        check(idNum == BugMonitor.AuditFindingIdentity(
                  new JObject { ["ratio"] = "1.0" }) &&
              idNum == BugMonitor.AuditFindingIdentity(
                  new JObject { ["ratio"] = " 1 " }),
            "mon0107d26: evidence numeric string identity");
        check(BugMonitor.AuditFindingIdentity(
                  new JObject { ["flag"] = true }) ==
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["flag"] = " True " }),
            "mon0107d26: evidence bool string identity");
        check(BugMonitor.AuditFindingIdentity(
                  new JObject
                  {
                      ["at"] =
                          "2026-12-26T05:37:00+04:30"
                  }) ==
              BugMonitor.AuditFindingIdentity(
                  new JObject
                  {
                      ["at"] = "2026-12-26T01:07:00Z"
                  }),
            "mon0107d26: evidence offset date identity");
        // Key spelling: provider_name / providerName /
        // provider-name are one evidence key.
        check(BugMonitor.AuditFindingIdentity(
                  new JObject
                      { ["provider_name"] = "x" }) ==
              BugMonitor.AuditFindingIdentity(
                  new JObject
                      { ["providerName"] = "x" }) &&
              BugMonitor.AuditFindingIdentity(
                  new JObject
                      { ["provider_name"] = "x" }) ==
              BugMonitor.AuditFindingIdentity(
                  new JObject
                      { ["provider-name"] = "x" }),
            "mon0107d26: evidence key spelling identity");
        // Guards: distinct values stay distinct.
        check(BugMonitor.AuditFindingIdentity(
                  new JObject { ["ratio"] = 1 }) !=
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["ratio"] = 2 }) &&
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["name"] = "alpha" }) !=
              BugMonitor.AuditFindingIdentity(
                  new JObject { ["name"] = "beta" }),
            "mon0107d26 guard: distinct evidence distinct");

        // 8. Named-entity secret characters: the split
        // pattern knew named entities as separators but
        // not as the secret character itself (&sol; for
        // /, &amp; for &, &hyphen; for - leaked).
        const string secret = "sk-l" + "ive/AB&CD-EF_123456";
        LogRedactor.RegisterKnownSecret(secret);
        string named = "sk-live&sol;AB&amp;CD&hyphen;EF_123456";
        check(!LogRedactor.Redact("paste " + named)
                  .Contains("sk-live") &&
              !LogRedactor.Redact("paste " + named)
                  .Contains("EF_123456") &&
              !LogRedactor.RedactForExport("paste " + named)
                  .Contains("AB&amp;CD"),
            "mon0107d26: named-entity secret redacted");
        check(LogRedactor.ContainsKnownSecret(named),
            "mon0107d26: named-entity secret detected");
        LogRedactor.ClearKnownSecretsForTests();

        // 9. Perf/cap guard: 512 primaries (~88 forms
        // each) all still redact, oldest included, and a
        // short clean summary survives intact.
        for (int i = 0; i < 512; i++)
            LogRedactor.RegisterKnownSecret(
                "key-" + i.ToString("D4") +
                "-abcdefghij0123456789");
        check(!LogRedactor.Redact(
                  "old key-0000-abcdefghij0123456789 end")
                  .Contains("key-0000") &&
              !LogRedactor.Redact(
                  "new key-0511-abcdefghij0123456789 end")
                  .Contains("key-0511"),
            "mon0107d26: 512 primaries all redact");
        check(LogRedactor.Redact(
                  "audit done checks=42 findings=0")
                  .Contains("checks=42"),
            "mon0107d26 guard: clean summary intact at cap");
        LogRedactor.ClearKnownSecretsForTests();
    }
}
