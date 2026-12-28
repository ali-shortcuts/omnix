using System;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-25 21:37. Backlog: dual-monitor
// disagreement fresh hunt; UTF-7 / base64-of-hex /
// reversed-encoded secret forms. Fresh: label-start escapes
// (%70assword=, \u0070assword=, pass=77ord=), IPA/long-s/
// dotless-i label homoglyphs, dual-compare facets that
// fabricated or hid disagreements (digest case, severity
// alias keys, byCheck punctuation, findingCount scalar,
// blank persisted identity, distribution entry identity),
// evidence identity numeric/date/duplicate-key folding.
internal static class BughuntMon2137d25Tests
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

    // RFC 2152 UTF-7: direct chars stay, shifted runs are
    // '+' + base64(UTF-16BE) without padding + '-'; a literal
    // '+' is "+-".
    private static string Utf7(string s, string directExtra)
    {
        var sb = new StringBuilder();
        int i = 0;
        while (i < s.Length)
        {
            char c = s[i];
            bool direct = (c >= 'A' && c <= 'Z') ||
                (c >= 'a' && c <= 'z') ||
                (c >= '0' && c <= '9') ||
                directExtra.IndexOf(c) >= 0;
            if (direct) { sb.Append(c); i++; continue; }
            if (c == '+') { sb.Append("+-"); i++; continue; }
            int j = i;
            while (j < s.Length)
            {
                char d = s[j];
                bool dDirect = (d >= 'A' && d <= 'Z') ||
                    (d >= 'a' && d <= 'z') ||
                    (d >= '0' && d <= '9') ||
                    directExtra.IndexOf(d) >= 0 || d == '+';
                if (dDirect) break;
                j++;
            }
            sb.Append('+');
            sb.Append(Convert.ToBase64String(
                Encoding.BigEndianUnicode.GetBytes(
                    s.Substring(i, j - i))).TrimEnd('='));
            sb.Append('-');
            i = j;
        }
        return sb.ToString();
    }

    private static string Base32(byte[] bytes)
    {
        const string alphabet =
            "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var sb = new StringBuilder();
        int buffer = 0, bits = 0;
        foreach (byte b in bytes)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                sb.Append(alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        if (bits > 0)
            sb.Append(alphabet[(buffer << (5 - bits)) & 31]);
        while (sb.Length % 8 != 0) sb.Append('=');
        return sb.ToString();
    }

    private static JObject Finding(string checkId,
        string category, string severity, string identity)
    {
        var f = new JObject
        {
            ["checkId"] = checkId,
            ["category"] = category,
            ["severity"] = severity
        };
        if (identity != null) f["identity"] = identity;
        return f;
    }

    private static JObject Aggregates(string digest,
        int findingCount, JObject byCheck, JObject bySeverity)
    {
        return new JObject
        {
            ["findingCount"] = findingCount,
            ["malformedFindings"] = 0,
            ["groupCount"] = 1,
            ["byCheck"] = byCheck,
            ["byCheckVersion"] = 2,
            ["bySeverity"] = bySeverity,
            ["digest"] = digest,
            ["digestVersion"] = 2
        };
    }

    public static void Run(Action<bool, string> check)
    {
        const string v = "plainvalue123";
        LogRedactor.ClearKnownSecretsForTests();

        // 1. Label-start / mid-label escapes the fold missed:
        // percent/entity at label start, \u and \x escapes,
        // quoted-printable =HH inside the label.
        check(Gone("%70assword=" + v, v) &&
              Gone("&#112;assword=" + v, v) &&
              Gone("\\u0070assword=" + v, v),
            "mon2137d: label-start escape redacted");
        check(Gone("pass\\u0077ord=" + v, v) &&
              Gone("pass\\x77ord=" + v, v) &&
              Gone("pass=77ord=" + v, v),
            "mon2137d: backslash/QP label escape redacted");

        // 2. IPA / long-s / dotless-i label homoglyphs.
        check(Gone("pɑssword=" + v, v) &&
              Gone("paſſword=" + v, v) &&
              Gone("apı_key=" + v, v) &&
              Gone("tɔken=" + v, v),
            "mon2137d: IPA/long-s label redacted");

        // 3. Backlog secret forms: UTF-7 (standard direct
        // set, alnum-only direct set, fully shifted),
        // base64-of-hex (both hex cases), reversed-encoded
        // (reversed base64/hex/base32, base64 of reversed).
        const string secret = "ShortKey-123";
        const string special = "P@ss Key!42x";
        LogRedactor.RegisterKnownSecret(secret);
        LogRedactor.RegisterKnownSecret(special);
        string utf7Std = Utf7(special, "'(),-./:? ");
        string utf7Alnum = Utf7(special, "");
        string utf7Full = "+" + Convert.ToBase64String(
            Encoding.BigEndianUnicode.GetBytes(secret))
            .TrimEnd('=') + "-";
        check(Gone("paste " + utf7Std + " end", utf7Std) &&
              Gone("paste " + utf7Alnum + " end", utf7Alnum),
            "mon2137d: UTF-7 secret redacted");
        check(Gone("paste " + utf7Full + " end", utf7Full),
            "mon2137d: fully-shifted UTF-7 secret redacted");
        byte[] raw = Encoding.UTF8.GetBytes(secret);
        var hexSb = new StringBuilder();
        foreach (byte b in raw) hexSb.Append(b.ToString("x2"));
        string hex = hexSb.ToString();
        string b64Hex = Convert.ToBase64String(
            Encoding.UTF8.GetBytes(hex));
        string b64HexUpper = Convert.ToBase64String(
            Encoding.UTF8.GetBytes(hex.ToUpperInvariant()));
        check(Gone("paste " + b64Hex + " end", b64Hex) &&
              Gone("paste " + b64HexUpper + " end",
                  b64HexUpper),
            "mon2137d: base64-of-hex secret redacted");
        string b64 = Convert.ToBase64String(raw);
        string revB64 = Reverse(b64);
        string revHex = Reverse(hex);
        string revB32 = Reverse(Base32(raw));
        string b64Rev = Convert.ToBase64String(
            Encoding.UTF8.GetBytes(Reverse(secret)));
        check(Gone("paste " + revB64 + " end", revB64) &&
              Gone("paste " + revHex + " end", revHex),
            "mon2137d: reversed base64/hex secret redacted");
        check(Gone("paste " + revB32 + " end", revB32) &&
              Gone("paste " + b64Rev + " end", b64Rev),
            "mon2137d: reversed base32 / b64-of-reversed redacted");
        LogRedactor.ClearKnownSecretsForTests();

        // 5. Dual monitor: severity-distribution entry must
        // carry category+identity like every other kind.
        var prevDist = new JArray(
            Finding("design.contrast", "design", "warning",
                "abc123"),
            Finding("design.contrast", "design", "error",
                "abc123"));
        var curDist = new JArray(
            Finding("design.contrast", "design", "info",
                "abc123"),
            Finding("design.contrast", "design", "error",
                "abc123"));
        JObject dist = BugMonitorAudit.CompareAuditRuns(
            "prev", prevDist, "cur", curDist);
        JObject distEntry =
            ((JArray)dist["disagreements"]).Count > 0
            ? (JObject)dist["disagreements"][0] : null;
        check(distEntry != null &&
              (string)distEntry["kind"] ==
                  "severity_distribution_changed" &&
              !string.IsNullOrEmpty(
                  (string)distEntry["category"]) &&
              !string.IsNullOrEmpty(
                  (string)distEntry["identity"]),
            "mon2137d dual: distribution entry identity");

        // 6. Dual monitor: blank persisted identity is
        // malformed, never a collapse bucket for distinct
        // findings of one check.
        var prevBlank = new JArray(
            Finding("design.contrast", "design", "warning", ""),
            Finding("design.contrast", "design", "error", "  "));
        JObject blank = BugMonitorAudit.CompareAuditRuns(
            "prev", prevBlank, "cur", new JArray());
        check((int)blank["previousMalformedFindings"] == 2 &&
              (int)blank["disagreementCount"] >= 1,
            "mon2137d dual: blank identity malformed");

        // 7. Dual aggregates: digest hex case / padding is
        // the same digest, not a disagreement.
        string digest = "0123456789abcdef0123456789abcdef" +
            "0123456789abcdef0123456789abcdef";
        JObject prevAgg = Aggregates(digest.ToUpperInvariant(),
            2, new JObject { ["design.contrast"] = 2 },
            new JObject { ["warning"] = 2 });
        JObject curAgg = Aggregates(" " + digest + " ",
            2, new JObject { ["design.contrast"] = 2 },
            new JObject { ["warning"] = 2 });
        JObject digestCase = BugMonitorAudit
            .CompareAuditAggregates("prev", prevAgg, "cur",
                curAgg);
        check((int)digestCase["disagreementCount"] == 0,
            "mon2137d dual: digest case not disagreement");

        // 8. Dual aggregates: severity alias keys and
        // byCheck punctuation/case fold like the finding
        // compare does.
        JObject prevAlias = Aggregates(digest, 2,
            new JObject { ["Design.Contrast!"] = 2 },
            new JObject { ["warn"] = 2 });
        JObject curAlias = Aggregates(digest, 2,
            new JObject { ["design.contrast"] = 2 },
            new JObject { ["warning"] = 2 });
        JObject alias = BugMonitorAudit.CompareAuditAggregates(
            "prev", prevAlias, "cur", curAlias);
        check((int)alias["disagreementCount"] == 0,
            "mon2137d dual: alias/punct keys fold");

        // 9. Dual aggregates: findingCount scalar change
        // with identical maps/digest is named, never silent.
        JObject prevCount = Aggregates(digest, 5,
            new JObject { ["design.contrast"] = 2 },
            new JObject { ["warning"] = 2 });
        JObject curCount = Aggregates(digest, 9,
            new JObject { ["design.contrast"] = 2 },
            new JObject { ["warning"] = 2 });
        JObject countChange = BugMonitorAudit
            .CompareAuditAggregates("prev", prevCount, "cur",
                curCount);
        check((int)countChange["disagreementCount"] >= 1 &&
              countChange["facetsChanged"].ToString()
                  .Contains("findingCount"),
            "mon2137d dual: findingCount change named");

        // 10. Evidence identity: numeric spelling, date
        // token vs its UTC string, and duplicate folded
        // keys do not split one finding.
        string idInt = BugMonitor.AuditFindingIdentity(
            JObject.Parse("{\"n\":1,\"provider\":\"x\"}"));
        string idFloat = BugMonitor.AuditFindingIdentity(
            JObject.Parse("{\"n\":1.0,\"provider\":\"x\"}"));
        check(idInt == idFloat,
            "mon2137d dual: evidence 1 == 1.0 identity");
        string idDate = BugMonitor.AuditFindingIdentity(
            JObject.Parse(
                "{\"when\":\"2026-12-25T10:00:00Z\"}"));
        string idDateText = BugMonitor.AuditFindingIdentity(
            new JObject
            {
                ["when"] = "2026-12-25T10:00:00.000Z"
            });
        check(idDate == idDateText,
            "mon2137d dual: evidence date identity");
        string idDup = BugMonitor.AuditFindingIdentity(
            JObject.Parse(
                "{\"Provider\":\"x\",\"provider\":\"x\"}"));
        string idSingle = BugMonitor.AuditFindingIdentity(
            JObject.Parse("{\"provider\":\"x\"}"));
        check(idDup == idSingle,
            "mon2137d dual: evidence duplicate key identity");

        // Guards: ordinary percent/backslash prose, counts
        // and Persian text survive.
        check(LogRedactor.Redact("discount 50%25 today")
                  .Contains("50%25") &&
              LogRedactor.Redact("path C:\\Users\\test ok")
                  .Contains("C:") &&
              LogRedactor.Redact("total_tokens=3000")
                  .Contains("3000") &&
              LogRedactor.Redact("می‌خواهم گزارش را ببینم")
                  .Contains("می‌خواهم"),
            "mon2137d guard: prose/counts preserved");
        // 4. Cap: 512 primaries keep raw + new forms (the
        // form cap must cover every registered variant).
        string first = "capfirst-key-0000-0123456789";
        LogRedactor.RegisterKnownSecret(first);
        for (int i = 1; i < LogRedactor.MaxKnownSecrets; i++)
            LogRedactor.RegisterKnownSecret(
                "capwave-" + i.ToString("D4") + "-0123456789");
        string firstRevB64 = Reverse(Convert.ToBase64String(
            Encoding.UTF8.GetBytes(first)));
        string capped = LogRedactor.Redact(
            "paste " + first + " and " + firstRevB64 + " end");
        check(!capped.Contains(first) &&
              !capped.Contains(firstRevB64),
            "mon2137d: 512 primaries keep raw+new forms");
        LogRedactor.ClearKnownSecretsForTests();

        LogRedactor.ClearKnownSecretsForTests();
    }
}
