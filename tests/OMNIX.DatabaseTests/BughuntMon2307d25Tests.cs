using System;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-25 23:07. Backlog from 20:37:
// dual-monitor disagreement fresh hunt, UTF-7 /
// base64-of-hex / reversed-encoded secret forms.
// Fresh: IPA/Greek-lunate label homoglyphs, wider leet
// labels, forms-per-secret vs cap re-check at the new
// form count.
internal static class BughuntMon2307d25Tests
{
    private static bool Gone(string text, string secret)
    {
        return !LogRedactor.Redact(text).Contains(secret) &&
               !LogRedactor.RedactForExport(text).Contains(secret);
    }

    private static string Reverse(string s)
    {
        char[] chars = s.ToCharArray();
        Array.Reverse(chars);
        return new string(chars);
    }

    private static string Hex(byte[] bytes, bool upper)
    {
        var sb = new StringBuilder(bytes.Length * 2);
        foreach (byte b in bytes)
            sb.Append(b.ToString(upper ? "X2" : "x2"));
        return sb.ToString();
    }

    // RFC 2152 UTF-7. strict: only set-D chars stay direct
    // (optional set-O chars shift too); optionalDirect:
    // set-O chars stay direct. '+' is always "+-".
    private static string Utf7(string s, bool optionalDirect)
    {
        const string direct =
            "ABCDEFGHIJKLMNOPQRSTUVWXYZ" +
            "abcdefghijklmnopqrstuvwxyz0123456789'(),-./:? ";
        const string optional = "!\"#$%&*;<>@[\\]^_`{|}";
        var sb = new StringBuilder();
        var run = new StringBuilder();
        Action flush = delegate
        {
            if (run.Length == 0) return;
            string b64 = Convert.ToBase64String(
                Encoding.BigEndianUnicode.GetBytes(
                    run.ToString()));
            sb.Append('+').Append(b64.TrimEnd('=')).Append('-');
            run.Length = 0;
        };
        foreach (char c in s)
        {
            if (c == '+') { flush(); sb.Append("+-"); }
            else if (direct.IndexOf(c) >= 0 ||
                     (optionalDirect &&
                      optional.IndexOf(c) >= 0))
            { flush(); sb.Append(c); }
            else run.Append(c);
        }
        flush();
        return sb.ToString();
    }

    private static string Utf7Whole(string s)
    {
        return "+" + Convert.ToBase64String(
            Encoding.BigEndianUnicode.GetBytes(s))
            .TrimEnd('=') + "-";
    }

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

    public static void Run(Action<bool, string> check)
    {
        const string v = "plainvalue123";
        LogRedactor.ClearKnownSecretsForTests();

        // 1. IPA / lunate-sigma label homoglyphs: the
        // keyword never appears in ASCII.
        check(Gone("pɑssword=" + v, v) &&
              Gone("sɛcret=" + v, v) &&
              Gone("səcret=" + v, v),
            "mon2307d: IPA a/e label redacted");
        check(Gone("tɔken=" + v, v) &&
              Gone("api_kɛy=" + v, v) &&
              Gone("ϲlient_seϲret=" + v, v),
            "mon2307d: IPA o / lunate c label redacted");

        // 2. Wider leetspeak labels.
        check(Gone("$ecret=" + v, v) &&
              Gone("s3cr3t=" + v, v) &&
              Gone("tok3n=" + v, v),
            "mon2307d: leet secret/token label redacted");
        check(Gone("p@55word=" + v, v) &&
              Gone("p@55w0rd=" + v, v),
            "mon2307d: leet p@55word label redacted");

        // 3. Backlog: UTF-7 forms of a registered secret
        // (strict shift, optional-direct, whole-shifted),
        // incl. a non-ASCII secret.
        const string secret = "P@ss+Key!42x";
        LogRedactor.RegisterKnownSecret(secret);
        string utf7Strict = Utf7(secret, false);
        string utf7Optional = Utf7(secret, true);
        string utf7Whole = Utf7Whole(secret);
        check(Gone("paste " + utf7Strict + " end", utf7Strict),
            "mon2307d: UTF-7 strict secret redacted");
        check(Gone("paste " + utf7Optional + " end",
                utf7Optional),
            "mon2307d: UTF-7 optional-direct secret redacted");
        check(Gone("paste " + utf7Whole + " end", utf7Whole),
            "mon2307d: UTF-7 whole-shifted secret redacted");
        const string faSecret = "کلید-12345678";
        LogRedactor.RegisterKnownSecret(faSecret);
        string faUtf7 = Utf7(faSecret, false);
        check(Gone("paste " + faUtf7 + " end", faUtf7) &&
              Gone("paste " + Utf7Whole(faSecret) + " end",
                  Utf7Whole(faSecret)),
            "mon2307d: UTF-7 non-ASCII secret redacted");

        // 4. Backlog: base64-of-hex and hex-of-base64.
        byte[] raw = Encoding.UTF8.GetBytes(secret);
        string hexLo = Hex(raw, false);
        string hexUp = Hex(raw, true);
        string b64HexLo = Convert.ToBase64String(
            Encoding.UTF8.GetBytes(hexLo));
        string b64HexUp = Convert.ToBase64String(
            Encoding.UTF8.GetBytes(hexUp));
        check(Gone("paste " + b64HexLo + " end", b64HexLo) &&
              Gone("paste " + b64HexLo.TrimEnd('=') + " end",
                  b64HexLo.TrimEnd('=')),
            "mon2307d: base64-of-hex-lower secret redacted");
        check(Gone("paste " + b64HexUp + " end", b64HexUp),
            "mon2307d: base64-of-hex-upper secret redacted");
        string b64 = Convert.ToBase64String(raw);
        string hexB64 = Hex(Encoding.UTF8.GetBytes(b64),
            false);
        check(Gone("paste " + hexB64 + " end", hexB64) &&
              Gone("paste " + hexB64.ToUpperInvariant() +
                      " end", hexB64.ToUpperInvariant()),
            "mon2307d: hex-of-base64 secret redacted");

        // 5. Backlog: reversed-encoded forms (reverse of
        // the encoding, encoding of the reversed secret).
        string revB64 = Reverse(b64);
        check(Gone("paste " + revB64 + " end", revB64) &&
              Gone("paste " + Reverse(b64.TrimEnd('=')) +
                      " end", Reverse(b64.TrimEnd('='))),
            "mon2307d: reversed-base64 secret redacted");
        check(Gone("paste " + Reverse(hexLo) + " end",
                Reverse(hexLo)) &&
              Gone("paste " + Reverse(hexUp) + " end",
                  Reverse(hexUp)),
            "mon2307d: reversed-hex secret redacted");
        byte[] revRaw = (byte[])raw.Clone();
        Array.Reverse(revRaw);
        string b64Rev = Convert.ToBase64String(revRaw);
        check(Gone("paste " + b64Rev + " end", b64Rev) &&
              Gone("paste " + Hex(revRaw, false) + " end",
                  Hex(revRaw, false)) &&
              Gone("paste " + Hex(revRaw, true) + " end",
                  Hex(revRaw, true)),
            "mon2307d: encoded-reversed secret redacted");
        LogRedactor.ClearKnownSecretsForTests();

        // 6. Cap re-check at the new form count: 512
        // primaries with special chars (percent/UTF-7
        // forms exist too) must ALL stay registered.
        string first = "capfirst@key-0000-0123456789";
        LogRedactor.RegisterKnownSecret(first);
        for (int i = 1; i < LogRedactor.MaxKnownSecrets; i++)
            LogRedactor.RegisterKnownSecret(
                "capwave@" + i.ToString("D4") + "-0123456789");
        string firstUtf7 = Utf7Whole(first);
        string capped = LogRedactor.Redact(
            "paste " + first + " and " + firstUtf7 + " end");
        check(!capped.Contains(first) &&
              !capped.Contains(firstUtf7),
            "mon2307d: 512 primaries keep raw+UTF-7 forms");
        LogRedactor.ClearKnownSecretsForTests();

        // 7. Dual fresh hunt: severity_distribution_changed
        // was the one disagreement kind without
        // category/identity (byte-identical entries, sort
        // tie arbitrary -- mon1237 class, missed branch).
        var prevDist = new JArray(
            Finding("design.x", "design", "warning", null),
            Finding("design.x", "design", "error", null));
        var curDist = new JArray(
            Finding("design.x", "design", "error", null),
            Finding("design.x", "design", "error", null));
        JObject cmpDist = BugMonitorAudit.CompareAuditRuns(
            "p", prevDist, "c", curDist);
        var disDist = (JArray)cmpDist["disagreements"];
        check(disDist.Count == 1 &&
              BugMonitor.SafeString(disDist[0]["kind"]) ==
                  "severity_distribution_changed" &&
              BugMonitor.SafeString(disDist[0]["category"]) ==
                  "design" &&
              (BugMonitor.SafeString(
                  disDist[0]["identity"]) ?? "")
                  .Contains("design.x"),
            "mon2307d: distribution entry carries identity");

        // 8. Dual: empty/whitespace persisted identity.
        // mon0007d26 salvage decision: mon2137d semantics
        // win over this lane's evidence-fallback idea --
        // a blank persisted identity is malformed data
        // counted apart, never a collapse bucket and
        // never silently recomputed from absent evidence
        // (which would merge distinct same-check
        // findings). Both lanes agreed it must not read
        // as a real identity "".
        var prevEmpty = new JArray(Finding(
            "design.x", "design", "warning", ""));
        var curEmpty = new JArray(Finding(
            "design.x", "design", "warning", null));
        var prevSpace = new JArray(Finding(
            "design.x", "design", "warning", "   "));
        JObject cmpEmpty = BugMonitorAudit
            .CompareAuditRuns("p", prevEmpty, "c", curEmpty);
        JObject cmpSpace = BugMonitorAudit
            .CompareAuditRuns("p", prevSpace, "c", curEmpty);
        check(BugMonitor.SafeInt(
                  cmpEmpty["previousMalformedFindings"],
                  -1) == 1 &&
              BugMonitor.SafeInt(
                  cmpSpace["previousMalformedFindings"],
                  -1) == 1,
            "mon2307d: empty identity malformed (2137 rule)");

        // 9. Dual: punctuation-only category cleaned to
        // "unknown" against an empty category -- same
        // no-category finding fabricated a disagreement.
        var prevCat = new JArray(Finding(
            "design.x", "!!!", "warning", null));
        var curCat = new JArray(Finding(
            "design.x", "", "warning", null));
        check(BugMonitor.SafeInt(BugMonitorAudit
                  .CompareAuditRuns("p", prevCat, "c",
                      curCat)["disagreementCount"], -1) == 0,
            "mon2307d: punctuation category is no category");

        // 10. Dual: a credential-shaped persisted identity
        // was echoed verbatim into disagreement entries
        // (checkId/category were cleaned, identity not).
        var prevId = new JArray(Finding("design.x",
            "design", "warning", "sk-" + "1234567890abcdef"));
        var curId = new JArray(Finding("design.x",
            "design", "warning", "otherhash"));
        JObject cmpId = BugMonitorAudit.CompareAuditRuns(
            "p", prevId, "c", curId);
        check(!cmpId.ToString()
                .Contains("sk-" + "1234567890abcdef"),
            "mon2307d: identity credential not echoed");

        // 11. Dual aggregate: malformed-count change was
        // suppressed whenever another disagreement existed
        // (facetsChanged named it, count/entry dropped it;
        // CompareAuditRuns counts it always). Malformed is
        // independent of byCheck, not a facet of it.
        JObject aggPrev = Aggregate(1, 0, 1,
            new JObject { ["a"] = 1 });
        JObject aggCur = Aggregate(2, 3, 1,
            new JObject { ["a"] = 2 });
        JObject cmpAgg = BugMonitorAudit
            .CompareAuditAggregates("p", aggPrev, "c", aggCur);
        bool malformedListed = false;
        foreach (JToken d in (JArray)cmpAgg["disagreements"])
            if (BugMonitor.SafeString(d["kind"]) ==
                    "malformed_findings_changed")
                malformedListed = true;
        check(BugMonitor.SafeInt(
                  cmpAgg["disagreementCount"], -1) == 2 &&
              malformedListed,
            "mon2307d: aggregate malformed counted always");

        // 12. Dual aggregate: findingCount-only change
        // (inconsistent persisted aggregate) compared
        // clean; a malformed findingCount likewise.
        JObject aggPrevFc = Aggregate(5, 0, 1,
            new JObject { ["a"] = 5 });
        JObject aggCurFc = Aggregate(9, 0, 1,
            new JObject { ["a"] = 5 });
        aggCurFc["bySeverity"] =
            new JObject { ["warning"] = 5 };
        JObject cmpFc = BugMonitorAudit
            .CompareAuditAggregates("p", aggPrevFc, "c",
                aggCurFc);
        check(BugMonitor.SafeInt(
                  cmpFc["disagreementCount"], -1) >= 1 &&
              cmpFc["facetsChanged"].ToString()
                  .Contains("findingCount"),
            "mon2307d: findingCount-only change named");
        JObject aggBadFc = Aggregate(5, 0, 1,
            new JObject { ["a"] = 5 });
        aggBadFc["findingCount"] = "5.4";
        JObject cmpBadFc = BugMonitorAudit
            .CompareAuditAggregates("p", aggBadFc, "c",
                aggPrevFc);
        check(BugMonitor.SafeInt(
                  cmpBadFc["disagreementCount"], -1) >= 1,
            "mon2307d: malformed findingCount named");

        // Guards: counts, price, Persian prose survive.
        check(LogRedactor.Redact("total_tokens=3000")
                  .Contains("3000") &&
              LogRedactor.Redact("price $5 total")
                  .Contains("$5") &&
              LogRedactor.Redact("می‌خواهم گزارش را ببینم")
                  .Contains("می‌خواهم"),
            "mon2307d guard: counts/prose preserved");
        LogRedactor.ClearKnownSecretsForTests();
    }
}
