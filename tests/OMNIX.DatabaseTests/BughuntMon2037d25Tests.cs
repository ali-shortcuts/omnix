using System;
using System.Text;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-25 20:37. Backlog from 20:07:
// ROT47 / double-encoding / base36 secret forms and the
// forms-per-secret vs 512-primary cap eviction review
// (~51 forms/secret against a 512*40 form cap evicted the
// oldest ~110 primaries whole). Fresh: Atbash, %uXXXX and
// U+XXXX per-char forms, subscript/Armenian/Coptic label
// homoglyphs, leetspeak labels.
internal static class BughuntMon2037d25Tests
{
    private static bool Gone(string text, string secret)
    {
        return !LogRedactor.Redact(text).Contains(secret) &&
               !LogRedactor.RedactForExport(text).Contains(secret);
    }

    private static string Rot47(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s)
            sb.Append(c >= '!' && c <= '~'
                ? (char)('!' + (c - '!' + 47) % 94) : c);
        return sb.ToString();
    }

    private static string Atbash(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s)
        {
            if (c >= 'a' && c <= 'z')
                sb.Append((char)('z' - (c - 'a')));
            else if (c >= 'A' && c <= 'Z')
                sb.Append((char)('Z' - (c - 'A')));
            else if (c >= '0' && c <= '9')
                sb.Append((char)('9' - (c - '0')));
            else sb.Append(c);
        }
        return sb.ToString();
    }

    private static string BaseRadix(byte[] bytes, string alphabet)
    {
        int radix = alphabet.Length;
        int zeros = 0;
        while (zeros < bytes.Length && bytes[zeros] == 0) zeros++;
        var digits = new System.Collections.Generic.List<int>();
        for (int i = zeros; i < bytes.Length; i++)
        {
            int carry = bytes[i];
            for (int j = 0; j < digits.Count; j++)
            {
                carry += digits[j] << 8;
                digits[j] = carry % radix;
                carry /= radix;
            }
            while (carry > 0)
            {
                digits.Add(carry % radix);
                carry /= radix;
            }
        }
        var sb = new StringBuilder();
        sb.Append(alphabet[0], zeros);
        for (int i = digits.Count - 1; i >= 0; i--)
            sb.Append(alphabet[digits[i]]);
        return sb.ToString();
    }

    public static void Run(Action<bool, string> check)
    {
        const string v = "plainvalue123";
        LogRedactor.ClearKnownSecretsForTests();

        // 1. Subscript / Armenian / Coptic label homoglyphs:
        // the keyword never appears in ASCII.
        check(Gone("ₚₐₛₛwₒᵣd=" + v, v),
            "mon2037d: subscript label redacted");
        check(Gone("passwօrd=" + v, v) &&
              Gone("ⲣassword=" + v, v) &&
              Gone("passwⲟrd=" + v, v),
            "mon2037d: Armenian/Coptic label redacted");

        // 2. Leetspeak labels.
        check(Gone("p4ssw0rd=" + v, v) &&
              Gone("passw0rd=" + v, v) &&
              Gone("p@ssword=" + v, v),
            "mon2037d: leet password label redacted");
        check(Gone("api_k3y=" + v, v) &&
              Gone("s3cret=" + v, v) &&
              Gone("t0ken=" + v, v),
            "mon2037d: leet key/secret/token label redacted");

        // 3. Registered-secret transforms not yet covered:
        // ROT47, Atbash, base36 (both cases).
        const string secret = "ShortKey-123";
        LogRedactor.RegisterKnownSecret(secret);
        string rot47 = Rot47(secret);
        check(Gone("paste " + rot47 + " end", rot47),
            "mon2037d: ROT47 registered secret redacted");
        string atbash = Atbash(secret);
        check(Gone("paste " + atbash + " end", atbash),
            "mon2037d: Atbash registered secret redacted");
        byte[] raw = Encoding.UTF8.GetBytes(secret);
        string b36a = BaseRadix(raw,
            "0123456789abcdefghijklmnopqrstuvwxyz");
        string b36b = BaseRadix(raw,
            "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ");
        check(Gone("paste " + b36a + " end", b36a) &&
              Gone("paste " + b36b + " end", b36b),
            "mon2037d: base36 registered secret redacted");

        // 4. Double encoding: base64 of base64, percent of
        // percent (proxy/log double-encode pastes).
        string b64 = Convert.ToBase64String(raw);
        string doubleB64 = Convert.ToBase64String(
            Encoding.UTF8.GetBytes(b64));
        check(Gone("paste " + doubleB64 + " end", doubleB64),
            "mon2037d: double-base64 secret redacted");
        const string special = "P@ss Key!42x";
        LogRedactor.RegisterKnownSecret(special);
        string pct = Uri.EscapeDataString(special);
        string doublePct = Uri.EscapeDataString(pct);
        check(Gone("paste " + doublePct + " end", doublePct),
            "mon2037d: double-percent secret redacted");

        // 5. Per-char %uXXXX (legacy IIS/JS) and U+XXXX
        // notation forms of a registered secret.
        var pctU = new StringBuilder();
        var uPlus = new StringBuilder();
        foreach (char c in secret)
        {
            pctU.Append("%u").Append(((int)c).ToString("x4"));
            if (uPlus.Length > 0) uPlus.Append(' ');
            uPlus.Append("U+").Append(((int)c).ToString("X4"));
        }
        check(Gone("paste " + pctU + " end", pctU.ToString()),
            "mon2037d: %uXXXX secret redacted");
        check(Gone("paste " + uPlus + " end", uPlus.ToString()),
            "mon2037d: U+XXXX secret redacted");
        LogRedactor.ClearKnownSecretsForTests();

        // 6. Cap review: 512 primaries (the documented cap)
        // must ALL stay registered with their encoded
        // forms; the 512*40 form cap evicted the oldest
        // primaries whole once forms/secret passed 40.
        string first = "capfirst-key-0000-0123456789";
        LogRedactor.RegisterKnownSecret(first);
        for (int i = 1; i < LogRedactor.MaxKnownSecrets; i++)
            LogRedactor.RegisterKnownSecret(
                "capwave-" + i.ToString("D4") + "-0123456789");
        string firstRot47 = Rot47(first);
        string capped = LogRedactor.Redact(
            "paste " + first + " and " + firstRot47 + " end");
        check(!capped.Contains(first) &&
              !capped.Contains(firstRot47),
            "mon2037d: 512 primaries keep raw+encoded forms");
        LogRedactor.ClearKnownSecretsForTests();

        // Guards: counts, chemistry subscript digits,
        // Persian prose and ordinary percent text survive.
        check(LogRedactor.Redact("total_tokens=3000")
                  .Contains("3000") &&
              LogRedactor.Redact("token_count=42")
                  .Contains("42") &&
              LogRedactor.Redact("H₂O level normal")
                  .Contains("H₂O") &&
              LogRedactor.Redact("می‌خواهم گزارش را ببینم")
                  .Contains("می‌خواهم"),
            "mon2037d guard: counts/prose preserved");
        LogRedactor.ClearKnownSecretsForTests();
    }
}
