using System;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-25 21:07. Backlog: dual-monitor
// disagreement fresh hunt; UTF-7, base64-of-hex and
// reversed-encoded secret forms. Fresh: xxencode and
// decimal/0x byte-list forms, deeper leet labels
// (p455w0rd / pa$$word / s3cr3t / ap1_key), negative
// aggregate map counts, findingCount facet,
// severity_distribution_changed identity fields.
internal static class BughuntMon2107d25Tests
{
    private static bool Gone(string text, string secret)
    {
        return !LogRedactor.Redact(text).Contains(secret) &&
               !LogRedactor.RedactForExport(text).Contains(secret);
    }

    private static string Rev(string s)
    {
        char[] c = s.ToCharArray();
        Array.Reverse(c);
        return new string(c);
    }

    private static string Xxencode(byte[] bytes)
    {
        const string alphabet =
            "+-0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ" +
            "abcdefghijklmnopqrstuvwxyz";
        var sb = new StringBuilder();
        sb.Append(alphabet[bytes.Length]);
        for (int i = 0; i < bytes.Length; i += 3)
        {
            int count = Math.Min(3, bytes.Length - i);
            uint value = 0;
            for (int j = 0; j < 3; j++)
                value = (value << 8) |
                    (uint)(j < count ? bytes[i + j] : 0);
            for (int j = 3; j >= 0; j--)
                sb.Append(alphabet[(int)(value >> (j * 6)) & 63]);
        }
        return sb.ToString();
    }

    public static void Run(Action<bool, string> check)
    {
        const string v = "plainvalue123";
        LogRedactor.ClearKnownSecretsForTests();

        // 1. Deeper leet labels: 5 for s, $ for s, 1 for i.
        check(Gone("p455w0rd=" + v, v) &&
              Gone("pa55word=" + v, v) &&
              Gone("pa$$word=" + v, v),
            "mon2107d: leet 5/$ password label redacted");
        check(Gone("s3cr3t=" + v, v) &&
              Gone("$ecret=" + v, v) &&
              Gone("ap1_key=" + v, v) &&
              Gone("t0k3n=" + v, v),
            "mon2107d: leet secret/key/token label redacted");

        // 2. Backlog transforms of a registered secret:
        // UTF-7 shifted form, base64-of-hex (both hex
        // cases), reversed-encoded (base64/hex/base32/
        // percent reversed whole).
        const string secret = "ShortKey-123";
        LogRedactor.RegisterKnownSecret(secret);
        byte[] raw = Encoding.UTF8.GetBytes(secret);
        string utf7 = "+" + Convert.ToBase64String(
            Encoding.BigEndianUnicode.GetBytes(secret))
            .TrimEnd('=') + "-";
        check(Gone("paste " + utf7 + " end", utf7) &&
              Gone("paste " + utf7.TrimEnd('-') + " end",
                  utf7.TrimEnd('-')),
            "mon2107d: UTF-7 secret redacted");
        var hexSb = new StringBuilder();
        foreach (byte b in raw) hexSb.Append(b.ToString("x2"));
        string hex = hexSb.ToString();
        string b64Hex = Convert.ToBase64String(
            Encoding.UTF8.GetBytes(hex));
        string b64HexUpper = Convert.ToBase64String(
            Encoding.UTF8.GetBytes(hex.ToUpperInvariant()));
        check(Gone("paste " + b64Hex + " end", b64Hex) &&
              Gone("paste " + b64HexUpper + " end", b64HexUpper),
            "mon2107d: base64-of-hex secret redacted");
        string b64 = Convert.ToBase64String(raw);
        check(Gone("paste " + Rev(b64) + " end", Rev(b64)) &&
              Gone("paste " + Rev(hex) + " end", Rev(hex)),
            "mon2107d: reversed base64/hex secret redacted");
        const string special = "P@ss Key!42x";
        LogRedactor.RegisterKnownSecret(special);
        string pct = Uri.EscapeDataString(special);
        check(Gone("paste " + Rev(pct) + " end", Rev(pct)),
            "mon2107d: reversed percent secret redacted");

        // 3. Fresh: xxencode (uuencode sibling) and
        // decimal / 0x byte-list pastes (C/JS/Python
        // byte arrays).
        string xx = Xxencode(raw);
        check(Gone("paste " + xx + " end", xx) &&
              Gone("paste " + xx.Substring(1) + " end",
                  xx.Substring(1)),
            "mon2107d: xxencode secret redacted");
        var dec = new StringBuilder();
        var decSp = new StringBuilder();
        var hexList = new StringBuilder();
        foreach (byte b in raw)
        {
            if (dec.Length > 0) dec.Append(',');
            dec.Append((int)b);
            if (decSp.Length > 0) decSp.Append(", ");
            decSp.Append((int)b);
            if (hexList.Length > 0) hexList.Append(", ");
            hexList.Append("0x").Append(b.ToString("x2"));
        }
        check(Gone("bytes [" + dec + "]", dec.ToString()) &&
              Gone("bytes [" + decSp + "]", decSp.ToString()),
            "mon2107d: decimal byte-list secret redacted");
        check(Gone("bytes [" + hexList + "]",
                  hexList.ToString()),
            "mon2107d: 0x byte-list secret redacted");
        LogRedactor.ClearKnownSecretsForTests();

        // 4. Cap: 512 primaries keep raw + new forms (the
        // form cap must grow with forms/secret or the
        // oldest primaries evict whole again).
        string first = "capfirst-key-0000-0123456789";
        LogRedactor.RegisterKnownSecret(first);
        for (int i = 1; i < LogRedactor.MaxKnownSecrets; i++)
            LogRedactor.RegisterKnownSecret(
                "capwave-" + i.ToString("D4") + "-0123456789");
        string firstUtf7 = "+" + Convert.ToBase64String(
            Encoding.BigEndianUnicode.GetBytes(first))
            .TrimEnd('=') + "-";
        string capped = LogRedactor.Redact(
            "paste " + first + " and " + firstUtf7 + " end");
        check(!capped.Contains(first) &&
              !capped.Contains(firstUtf7),
            "mon2107d: 512 primaries keep raw+UTF-7 forms");
        LogRedactor.ClearKnownSecretsForTests();

        // 5. Dual-monitor aggregates: findingCount was
        // not a compared facet, so identical maps/digest
        // with a different total read clean while the
        // same object reported different previous/current
        // findings.
        JObject aggA = JObject.Parse(
            "{\"findingCount\":3,\"groupCount\":1," +
            "\"malformedFindings\":0,\"byCheckVersion\":2," +
            "\"digestVersion\":2,\"digest\":\"abc\"," +
            "\"byCheck\":{\"a.b\":3}," +
            "\"bySeverity\":{\"error\":3}}");
        JObject aggB = (JObject)aggA.DeepClone();
        aggB["findingCount"] = 5;
        JObject cmp1 = BugMonitorAudit.CompareAuditAggregates(
            "r1", aggA, "r2", aggB);
        check((int)cmp1["disagreementCount"] == 1 &&
              cmp1["facetsChanged"].ToString()
                  .Contains("findingCount"),
            "mon2107d: findingCount facet disagreement");
        JObject aggC = (JObject)aggA.DeepClone();
        aggC["findingCount"] = 3.4;
        JObject cmp1b = BugMonitorAudit.CompareAuditAggregates(
            "r1", aggA, "r2", aggC);
        check((int)cmp1b["disagreementCount"] == 1,
            "mon2107d: malformed findingCount disagreement");

        // 6. Negative map counts are malformed, not real
        // values: -5 vs -5 compared clean, and -5 vs 0
        // read as a plain count change.
        JObject aggNeg = (JObject)aggA.DeepClone();
        aggNeg["byCheck"] = JObject.Parse("{\"a.b\":-5}");
        aggNeg["bySeverity"] = JObject.Parse("{\"error\":-5}");
        JObject aggNeg2 = (JObject)aggNeg.DeepClone();
        aggNeg2["byCheck"] = JObject.Parse("{\"a.b\":-7}");
        aggNeg2["bySeverity"] = JObject.Parse("{\"error\":-7}");
        JObject aggZero = (JObject)aggA.DeepClone();
        aggZero["byCheck"] = JObject.Parse("{\"a.b\":0}");
        aggZero["bySeverity"] = JObject.Parse("{\"error\":0}");
        JObject cmpNegSame =
            BugMonitorAudit.CompareAuditAggregates(
                "r1", aggNeg, "r2", aggNeg2);
        JObject cmpNegZero =
            BugMonitorAudit.CompareAuditAggregates(
                "r1", aggNeg, "r2", aggZero);
        check((int)cmpNegSame["disagreementCount"] == 0 &&
              (int)cmpNegZero["disagreementCount"] >= 1,
            "mon2107d: negative map counts malformed");

        // 7. severity_distribution_changed entries lacked
        // category/identity (every other kind carries
        // them), so two such disagreements of one check
        // were indistinguishable and sort-tied.
        JArray prev = JArray.Parse(
            "[{\"checkId\":\"a.b\",\"category\":\"cat\"," +
            "\"identity\":\"h1\",\"severity\":\"error\"}," +
            "{\"checkId\":\"a.b\",\"category\":\"cat\"," +
            "\"identity\":\"h1\",\"severity\":\"info\"}]");
        JArray cur = JArray.Parse(
            "[{\"checkId\":\"a.b\",\"category\":\"cat\"," +
            "\"identity\":\"h1\",\"severity\":\"error\"}," +
            "{\"checkId\":\"a.b\",\"category\":\"cat\"," +
            "\"identity\":\"h1\",\"severity\":\"warning\"}]");
        JObject cmp2 = BugMonitorAudit.CompareAuditRuns(
            "r1", prev, "r2", cur);
        JObject entry = ((JArray)cmp2["disagreements"]).Count > 0
            ? (JObject)cmp2["disagreements"][0] : null;
        check(entry != null &&
              (string)entry["kind"] ==
                  "severity_distribution_changed" &&
              (string)entry["category"] == "cat" &&
              ((string)entry["identity"] ?? "")
                  .Contains("h1"),
            "mon2107d: distribution entry carries identity");

        // Guards: counts and ordinary prose survive.
        check(LogRedactor.Redact("total_tokens=3000")
                  .Contains("3000") &&
              LogRedactor.Redact("bytes [1, 2, 3] ok")
                  .Contains("[1, 2, 3]") &&
              LogRedactor.Redact("می‌خواهم گزارش را ببینم")
                  .Contains("می‌خواهم"),
            "mon2107d guard: counts/prose preserved");
        LogRedactor.ClearKnownSecretsForTests();
    }
}
