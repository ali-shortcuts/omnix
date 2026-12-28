using System;
using System.Text;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-25 19:37. Backlog: monitor-subset
// OOM (split-pattern compiled-regex cache unbounded up to
// the 512*40 known-secret cap). Fresh: more invisible /
// combining label splits, base58 / ascii85 / base45
// registered-secret encodings.
internal static class BughuntMon1937d25Tests
{
    private static bool Gone(string text, string secret)
    {
        return !LogRedactor.Redact(text).Contains(secret) &&
               !LogRedactor.RedactForExport(text).Contains(secret);
    }

    private static string Base58(byte[] bytes)
    {
        const string alphabet =
            "123456789ABCDEFGHJKLMNPQRSTUVWXYZ" +
            "abcdefghijkmnopqrstuvwxyz";
        int zeros = 0;
        while (zeros < bytes.Length && bytes[zeros] == 0) zeros++;
        var digits = new System.Collections.Generic.List<int>();
        for (int i = zeros; i < bytes.Length; i++)
        {
            int carry = bytes[i];
            for (int j = 0; j < digits.Count; j++)
            {
                carry += digits[j] << 8;
                digits[j] = carry % 58;
                carry /= 58;
            }
            while (carry > 0)
            {
                digits.Add(carry % 58);
                carry /= 58;
            }
        }
        var sb = new StringBuilder();
        sb.Append('1', zeros);
        for (int i = digits.Count - 1; i >= 0; i--)
            sb.Append(alphabet[digits[i]]);
        return sb.ToString();
    }

    private static string Ascii85(byte[] bytes)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < bytes.Length; i += 4)
        {
            int count = Math.Min(4, bytes.Length - i);
            uint value = 0;
            for (int j = 0; j < 4; j++)
                value = (value << 8) |
                    (uint)(j < count ? bytes[i + j] : 0);
            if (count == 4 && value == 0)
            {
                sb.Append('z');
                continue;
            }
            var chars = new char[5];
            for (int j = 4; j >= 0; j--)
            {
                chars[j] = (char)('!' + value % 85);
                value /= 85;
            }
            sb.Append(chars, 0, count + 1);
        }
        return sb.ToString();
    }

    private static string Base45(byte[] bytes)
    {
        const string alphabet =
            "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:";
        var sb = new StringBuilder();
        for (int i = 0; i + 1 < bytes.Length; i += 2)
        {
            int value = bytes[i] * 256 + bytes[i + 1];
            sb.Append(alphabet[value % 45]);
            sb.Append(alphabet[value / 45 % 45]);
            sb.Append(alphabet[value / 2025]);
        }
        if (bytes.Length % 2 == 1)
        {
            int value = bytes[bytes.Length - 1];
            sb.Append(alphabet[value % 45]);
            sb.Append(alphabet[value / 45]);
        }
        return sb.ToString();
    }

    public static void Run(Action<bool, string> check)
    {
        const string v = "plainvalue123";

        // 1. Backlog OOM root: every Redact compiled and
        // cached a Regex for EVERY registered form <=128
        // chars (~40 variants per secret, cap 512*40), so
        // a long session / the monitor subset retained
        // thousands of compiled regexes. Cache must stay
        // bounded and split redaction must still work for
        // a secret whose pattern was evicted.
        LogRedactor.ClearKnownSecretsForTests();
        for (int i = 0; i < 60; i++)
            LogRedactor.RegisterKnownSecret(
                "KeyNumber" + i + "-abcdefgh");
        LogRedactor.Redact("ordinary line with no secret");
        check(LogRedactor.KnownSplitPatternCountForTests <= 512,
            "mon1937d: split-pattern cache bounded (count=" +
            LogRedactor.KnownSplitPatternCountForTests + ")");
        check(Gone("paste Key Number0-abcdefgh end",
                   "Key Number0-abcdefgh") &&
              Gone("paste KeyNumber59-abcdefgh end",
                   "KeyNumber59-abcdefgh"),
            "mon1937d: split/exact redaction survives eviction");
        LogRedactor.ClearKnownSecretsForTests();

        // 2. Invisible splits not yet dropped between ASCII
        // label letters: soft hyphen, word joiner,
        // invisible operators, BOM/ZWNBSP.
        check(Gone("pass\u00ADword=" + v, v) &&
              Gone("pass\u2060word=" + v, v),
            "mon1937d: soft-hyphen/word-joiner label redacted");
        check(Gone("pass\u2061word=" + v, v) &&
              Gone("pass\u2063word=" + v, v) &&
              Gone("pass\uFEFFword=" + v, v),
            "mon1937d: invisible-operator/BOM label redacted");

        // 3. Combining marks outside U+0300..036F after an
        // ASCII label letter: enclosing circle/keycap,
        // combining diacritical supplement / extended.
        check(Gone("p\u20D4a\u20D4s\u20D4s\u20D4word=" + v, v) &&
              Gone("pass\u20E3word=" + v, v),
            "mon1937d: enclosing/keycap label redacted");
        check(Gone("pass\u1AB0word=" + v, v) &&
              Gone("pass\u1DC4word=" + v, v) &&
              Gone("pass\u20D0word=" + v, v),
            "mon1937d: combining supplement label redacted");

        // 4. Registered-secret encodings not yet registered:
        // base58 (crypto/tool pastes), ascii85, base45.
        const string secret = "ShortKey-123";
        LogRedactor.RegisterKnownSecret(secret);
        byte[] raw = Encoding.UTF8.GetBytes(secret);
        string b58 = Base58(raw);
        check(Gone("paste " + b58 + " end", b58),
            "mon1937d: base58 registered secret redacted");
        string a85 = Ascii85(raw);
        check(Gone("paste " + a85 + " end", a85),
            "mon1937d: ascii85 registered secret redacted");
        string b45 = Base45(raw);
        check(Gone("paste " + b45 + " end", b45),
            "mon1937d: base45 registered secret redacted");

        // Guards: Persian prose (incl. ZWNJ), ordinary
        // hyphenated / soft-hyphen prose, counts survive.
        check(LogRedactor.Redact("می‌خواهم گزارش را ببینم")
                  .Contains("می‌خواهم") &&
              LogRedactor.Redact("well-known password policy")
                  .Contains("well-known") &&
              LogRedactor.Redact("total_tokens=3000")
                  .Contains("3000"),
            "mon1937d guard: Persian/prose/count preserved");
        LogRedactor.ClearKnownSecretsForTests();
    }
}
