using System;
using System.Text;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 04:37. Backlog: mon1737d
// octal/U/brace/entity/css split fail (encoded-present
// prefilter narrower than EncodedCharPattern), chunked
// base64 chunk sizes other than 4/8/16/32, wrapped
// base64 in <4-char chunks. Fresh: leading-zero
// entity/CSS/U+ encoded forms (same root class).
internal static class BughuntMon0437d26Tests
{
    private static bool Gone(string text, string needle)
    {
        return !LogRedactor.Redact(text).Contains(needle);
    }

    private static string Chunked(string secret, int chunk,
        string separator)
    {
        byte[] raw = Encoding.UTF8.GetBytes(secret);
        var sb = new StringBuilder();
        for (int at = 0; at < raw.Length; at += chunk)
        {
            if (sb.Length > 0) sb.Append(separator);
            sb.Append(Convert.ToBase64String(raw, at,
                Math.Min(chunk, raw.Length - at)));
        }
        return sb.ToString();
    }

    private static string Wrap(string text, int chunk)
    {
        var sb = new StringBuilder();
        for (int at = 0; at < text.Length; at += chunk)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(text, at,
                Math.Min(chunk, text.Length - at));
        }
        return sb.ToString();
    }

    public static void Run(Action<bool, string> check)
    {
        LogRedactor.ClearKnownSecretsForTests();
        const string secret = "Ab3d" + "Ef7hJk9mNp2q";
        LogRedactor.RegisterKnownSecret(secret);

        // 1. Backlog root: \U 8-digit split. The
        // encoded-present prefilter read only the first
        // 4 hex digits (all zero), so every absent secret
        // character looked unencoded and the split pass
        // was filtered out although the pattern matches.
        var bigU = new StringBuilder();
        foreach (char c in secret)
            bigU.Append("\\U").Append(((int)c).ToString("x8"));
        check(Gone("key " + bigU + " end", bigU.ToString()) &&
              LogRedactor.ContainsKnownSecret("x " + bigU),
            "mon0437d26: backslash-U 8-digit split redacted");

        // 2. Fresh, same root class: leading-zero encoded
        // forms. &#00065; / &#x00041; are valid entities
        // the pattern did not know; CSS \00000041 and
        // U+0000000041 the pattern knew (0*hex) but the
        // prefilter's fixed digit window read only zeros.
        var decEnt = new StringBuilder();
        var hexEnt = new StringBuilder();
        var css = new StringBuilder();
        var uplus = new StringBuilder();
        foreach (char c in secret)
        {
            decEnt.Append("&#000").Append((int)c).Append(';');
            hexEnt.Append("&#x000")
                .Append(((int)c).ToString("x")).Append(';');
            css.Append("\\000000")
                .Append(((int)c).ToString("x")).Append(' ');
            uplus.Append("U+00000000")
                .Append(((int)c).ToString("x")).Append(' ');
        }
        check(Gone("key " + decEnt + " end", "&#00065") &&
              Gone("key " + hexEnt + " end", "&#x00041") &&
              Gone("key " + css + "end", "\\00000041") &&
              Gone("key " + uplus + "end", "U+0000000041"),
            "mon0437d26: leading-zero entity/css/U+ split");
        check(LogRedactor.ContainsKnownSecret("x " + decEnt) &&
              LogRedactor.ContainsKnownSecret("x " + css),
            "mon0437d26: sink detects leading-zero split");
        check(LogRedactor.Redact(
                  "a &#00065; b \\00000041 c U+0000000041 d")
                  .Contains("&#00065"),
            "mon0437d26 guard: lone encoded chars untouched");
        // Encoded separators between literal characters:
        // the split gap knew %u/\u/entities but not U+
        // notation, and its CSS alternative capped at 6
        // hex digits so a leading-zero CSS separator
        // stopped the gap inside the escape.
        var uSep = new StringBuilder();
        var cssSep = new StringBuilder();
        foreach (char c in secret)
        {
            if (uSep.Length > 0) uSep.Append("U+0020 ");
            uSep.Append(c);
            if (cssSep.Length > 0) cssSep.Append("\\00000020 ");
            cssSep.Append(c);
        }
        check(Gone("key " + uSep + " end", uSep.ToString()) &&
              Gone("key " + cssSep + " end", cssSep.ToString()),
            "mon0437d26: U+/leading-zero CSS separators");
        LogRedactor.ClearKnownSecretsForTests();

        // 3. Backlog: per-chunk padded base64 at chunk
        // sizes other than 4/8/16/32 leaked verbatim
        // (only those four sizes were registered).
        string longSecret = "";
        for (int i = 0; i < 4; i++)
            longSecret += "Zq9Xw8Er7Ty6Ui5Op";
        LogRedactor.RegisterKnownSecret(longSecret);
        bool chunksOk = true;
        foreach (int chunk in new[]
                 { 1, 2, 5, 7, 10, 14, 20, 28, 40, 56, 64 })
        {
            string form = Chunked(longSecret, chunk, "");
            if (!Gone("paste " + form + " end",
                      form.Substring(0, 12)))
                chunksOk = false;
        }
        check(chunksOk,
            "mon0437d26: chunked b64 other sizes redacted");
        string spaced5 = Chunked(longSecret, 5, "\n");
        check(Gone("paste\n" + spaced5 + "\nend",
                   spaced5.Substring(0, 8)) &&
              LogRedactor.ContainsKnownSecret(spaced5),
            "mon0437d26: chunked b64 size5 separated");
        LogRedactor.ClearKnownSecretsForTests();

        // 4. Backlog: wrapped long base64 in 1/2/3-char
        // chunks. The wrapped walk anchored on the first
        // 4 characters contiguous, so sub-4 chunks never
        // anchored although the plain/wrapped form is
        // registered.
        string hugeSecret = longSecret + longSecret;
        LogRedactor.RegisterKnownSecret(hugeSecret);
        string b64 = Convert.ToBase64String(
            Encoding.UTF8.GetBytes(hugeSecret));
        check(Gone("paste " + Wrap(b64, 3) + " end",
                   b64.Substring(0, 3)) &&
              Gone("paste " + Wrap(b64, 2) + " end",
                   b64.Substring(0, 2) + " " +
                   b64.Substring(2, 2)) &&
              Gone("paste " + Wrap(b64, 1) + " end",
                   "W n E 5 W H c 4") &&
              LogRedactor.ContainsKnownSecret(Wrap(b64, 2)),
            "mon0437d26: wrapped b64 1/2/3-char chunks");
        check(LogRedactor.Redact(
                  "the quick brown fox jumps over")
                  .Contains("quick brown"),
            "mon0437d26 guard: spaced prose intact");
        LogRedactor.ClearKnownSecretsForTests();

        // 5. Cap: 512 primaries keep raw + chunked forms
        // (form cap must cover the added chunk sizes or
        // the oldest primaries evict whole again).
        string first = "capfirst-key-0000-0123456789";
        LogRedactor.RegisterKnownSecret(first);
        for (int i = 1; i < LogRedactor.MaxKnownSecrets; i++)
            LogRedactor.RegisterKnownSecret(
                "capwave-" + i.ToString("D4") + "-0123456789");
        string firstChunk5 = Chunked(first, 5, "");
        string capped = LogRedactor.Redact(
            "paste " + first + " and " + firstChunk5 + " end");
        check(!capped.Contains(first) &&
              !capped.Contains(firstChunk5),
            "mon0437d26: 512 primaries keep raw+chunked");
        LogRedactor.ClearKnownSecretsForTests();
    }
}
