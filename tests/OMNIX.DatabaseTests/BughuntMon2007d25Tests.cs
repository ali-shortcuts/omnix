using System;
using System.Text;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-25 20:07. Fresh adjacent gaps after
// mon1937d: format/filler label splits and combining marks
// outside the enumerated blocks, entity/percent-encoded
// labels, named-entity split separators, and registered
// secret encodings (Z85, base62, uuencode, BOM-prefixed
// base64, reversed, ROT13).
internal static class BughuntMon2007d25Tests
{
    private static bool Gone(string text, string secret)
    {
        return !LogRedactor.Redact(text).Contains(secret) &&
               !LogRedactor.RedactForExport(text).Contains(secret);
    }

    private static string Z85(byte[] bytes)
    {
        const string alphabet =
            "0123456789abcdefghijklmnopqrstuvwxyz" +
            "ABCDEFGHIJKLMNOPQRSTUVWXYZ.-:+=^!/*?&<>()[]{}@%$#";
        var sb = new StringBuilder();
        for (int i = 0; i < bytes.Length; i += 4)
        {
            int count = Math.Min(4, bytes.Length - i);
            uint value = 0;
            for (int j = 0; j < 4; j++)
                value = (value << 8) |
                    (uint)(j < count ? bytes[i + j] : 0);
            var chars = new char[5];
            for (int j = 4; j >= 0; j--)
            {
                chars[j] = alphabet[(int)(value % 85)];
                value /= 85;
            }
            sb.Append(chars, 0, count + 1);
        }
        return sb.ToString();
    }

    private static string Base62(byte[] bytes, string alphabet)
    {
        int zeros = 0;
        while (zeros < bytes.Length && bytes[zeros] == 0) zeros++;
        var digits = new System.Collections.Generic.List<int>();
        for (int i = zeros; i < bytes.Length; i++)
        {
            int carry = bytes[i];
            for (int j = 0; j < digits.Count; j++)
            {
                carry += digits[j] << 8;
                digits[j] = carry % 62;
                carry /= 62;
            }
            while (carry > 0)
            {
                digits.Add(carry % 62);
                carry /= 62;
            }
        }
        var sb = new StringBuilder();
        sb.Append(alphabet[0], zeros);
        for (int i = digits.Count - 1; i >= 0; i--)
            sb.Append(alphabet[digits[i]]);
        return sb.ToString();
    }

    private static string Uuencode(byte[] bytes)
    {
        var sb = new StringBuilder();
        sb.Append((char)(32 + bytes.Length));
        for (int i = 0; i < bytes.Length; i += 3)
        {
            int count = Math.Min(3, bytes.Length - i);
            uint value = 0;
            for (int j = 0; j < 3; j++)
                value = (value << 8) |
                    (uint)(j < count ? bytes[i + j] : 0);
            for (int j = 3; j >= 0; j--)
            {
                int six = (int)(value >> (j * 6)) & 63;
                sb.Append(six == 0 ? '`' : (char)(32 + six));
            }
        }
        return sb.ToString();
    }

    private static string Rot13(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s)
        {
            if (c >= 'a' && c <= 'z')
                sb.Append((char)('a' + (c - 'a' + 13) % 26));
            else if (c >= 'A' && c <= 'Z')
                sb.Append((char)('A' + (c - 'A' + 13) % 26));
            else sb.Append(c);
        }
        return sb.ToString();
    }

    public static void Run(Action<bool, string> check)
    {
        const string v = "plainvalue123";
        LogRedactor.ClearKnownSecretsForTests();

        // 1. Format/filler characters splitting an ASCII
        // label: CGJ, deprecated format controls,
        // interlinear annotation anchors, Khmer inherent,
        // Hangul fillers, braille blank, variation
        // selector supplement.
        check(Gone("pass\u034Fword=" + v, v) &&
              Gone("pass\u206Aword=" + v, v) &&
              Gone("pass\u206Fword=" + v, v),
            "mon2007d: CGJ/deprecated-format label redacted");
        check(Gone("pass\uFFF9word=" + v, v) &&
              Gone("pass\u17B4word=" + v, v) &&
              Gone("pass\u115Fword=" + v, v),
            "mon2007d: annotation/Khmer/Hangul-filler label");
        check(Gone("pass\u3164word=" + v, v) &&
              Gone("pass\uFFA0word=" + v, v) &&
              Gone("pass\u2800word=" + v, v) &&
              Gone("pass\U000E0100word=" + v, v),
            "mon2007d: filler/braille/VS-supplement label");

        // 2. Combining marks outside the enumerated
        // blocks after an ASCII label letter: Cyrillic,
        // Hebrew, Arabic, Thai, Devanagari, Syriac, Lao.
        check(Gone("pass\u0487word=" + v, v) &&
              Gone("pass\u05B0word=" + v, v) &&
              Gone("pass\u064Bword=" + v, v),
            "mon2007d: Cyrillic/Hebrew/Arabic mark label");
        check(Gone("pass\u0E31word=" + v, v) &&
              Gone("pass\u0902word=" + v, v) &&
              Gone("pass\u0730word=" + v, v) &&
              Gone("pass\u0EB1word=" + v, v),
            "mon2007d: Thai/Devanagari/Syriac/Lao mark label");

        // 3. Entity/percent-encoded label letters and
        // separators: the keyword itself never appears
        // in ASCII, so no label pattern can fire.
        check(Gone("pass&#119;ord=" + v, v) &&
              Gone("pass&#x77;ord=" + v, v) &&
              Gone("password&#61;" + v, v),
            "mon2007d: numeric-entity label redacted");
        check(Gone("pass%77ord=" + v, v) &&
              Gone("password%3D" + v, v) &&
              Gone("pass&Tab;word=" + v, v) &&
              Gone("password&colon; " + v, v),
            "mon2007d: percent/named-entity label redacted");

        // 4. Registered secret split by named entities:
        // the gap class consumed & but stopped at the
        // entity name's alphanumerics.
        const string secret = "ShortKey-123";
        LogRedactor.RegisterKnownSecret(secret);
        check(Gone("paste Short&Tab;Key-123 end",
                   "Short&Tab;Key-123") &&
              Gone("paste Short&nbsp;Key-123 end",
                   "Short&nbsp;Key-123") &&
              Gone("paste Short&NewLine;Key-123 end",
                   "Short&NewLine;Key-123") &&
              Gone("paste Short&sol;Key-123 end",
                   "Short&sol;Key-123"),
            "mon2007d: named-entity split secret redacted");

        // 5. Registered-secret encodings not yet
        // registered: Z85, base62 (both alphabet
        // orders), uuencode, BOM-prefixed base64
        // (UTF-16LE/UTF-8), reversed, ROT13.
        byte[] raw = Encoding.UTF8.GetBytes(secret);
        string z85 = Z85(raw);
        check(Gone("paste " + z85 + " end", z85),
            "mon2007d: Z85 registered secret redacted");
        string b62a = Base62(raw,
            "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ" +
            "abcdefghijklmnopqrstuvwxyz");
        string b62b = Base62(raw,
            "0123456789abcdefghijklmnopqrstuvwxyz" +
            "ABCDEFGHIJKLMNOPQRSTUVWXYZ");
        check(Gone("paste " + b62a + " end", b62a) &&
              Gone("paste " + b62b + " end", b62b),
            "mon2007d: base62 registered secret redacted");
        string uu = Uuencode(raw);
        check(Gone("paste " + uu + " end", uu),
            "mon2007d: uuencode registered secret redacted");
        byte[] u16bom = new byte[2 + secret.Length * 2];
        u16bom[0] = 0xFF; u16bom[1] = 0xFE;
        Encoding.Unicode.GetBytes(secret)
            .CopyTo(u16bom, 2);
        string u16b = Convert.ToBase64String(u16bom);
        byte[] u8bom = new byte[3 + raw.Length];
        u8bom[0] = 0xEF; u8bom[1] = 0xBB; u8bom[2] = 0xBF;
        raw.CopyTo(u8bom, 3);
        string u8b = Convert.ToBase64String(u8bom);
        check(Gone("paste " + u16b + " end", u16b) &&
              Gone("paste " + u8b + " end", u8b),
            "mon2007d: BOM base64 registered secret redacted");
        char[] rev = secret.ToCharArray();
        Array.Reverse(rev);
        string reversed = new string(rev);
        string rot = Rot13(secret);
        check(Gone("paste " + reversed + " end", reversed) &&
              Gone("paste " + rot + " end", rot),
            "mon2007d: reversed/ROT13 secret redacted");

        // Guards: diacritics on non-ASCII prose, Persian
        // ZWNJ, ordinary percent text and counts survive.
        check(LogRedactor.Redact("سَلَام دنیا")
                  .Contains("سَلَام") &&
              LogRedactor.Redact("می‌خواهم گزارش را ببینم")
                  .Contains("می‌خواهم") &&
              LogRedactor.Redact("discount 50%25 today")
                  .Contains("50%25") &&
              LogRedactor.Redact("total_tokens=3000")
                  .Contains("3000"),
            "mon2007d guard: prose/percent/count preserved");
        LogRedactor.ClearKnownSecretsForTests();
    }
}
