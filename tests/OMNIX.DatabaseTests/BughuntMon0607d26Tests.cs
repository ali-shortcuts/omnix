using System;
using System.Diagnostics;
using System.Text;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 06:07. Backlog: mixed
// std/URL-safe base64 3+ unequal chunks and >2048
// forms; astral/BMP byte-wise UTF-8 encodings in
// >128 secrets; single-byte overmatch; adversarial
// chain-passing perf; dual detector agreement
// (ContainsKnownSecret vs Redact).
internal static class BughuntMon0607d26Tests
{
    private static bool Gone(string text, string needle)
    {
        return !LogRedactor.Redact(text).Contains(needle);
    }

    private static string Chunk(string secret, int at,
        int count, bool urlSafe)
    {
        byte[] raw = Encoding.UTF8.GetBytes(secret);
        string part = Convert.ToBase64String(raw, at,
            Math.Min(count, raw.Length - at)).TrimEnd('=');
        if (urlSafe)
            part = part.Replace('+', '-').Replace('/', '_');
        return part;
    }

    private static string MixedChunks(string secret,
        int[] sizes)
    {
        var sb = new StringBuilder();
        int at = 0;
        for (int i = 0; i < sizes.Length; i++)
        {
            int count = i == sizes.Length - 1
                ? secret.Length - at : sizes[i];
            sb.Append(Chunk(secret, at, count, i % 2 == 1));
            at += count;
        }
        return sb.ToString();
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Mixed alphabet, 3 and 4 unequal chunks.
        string mix = "";
        for (int i = 0; i < 10; i++)
            mix += "~~??>>Ab3dEf7hJk";
        LogRedactor.RegisterKnownSecret(mix);
        string three = MixedChunks(mix,
            new[] { 34, 51, 0 });
        string four = MixedChunks(mix,
            new[] { 17, 34, 51, 0 });
        check(three.IndexOfAny(new[] { '+', '/' }) >= 0 &&
              (three.Contains("-") || three.Contains("_")) &&
              LogRedactor.ContainsKnownSecret(three) &&
              Gone("paste " + three + " end",
                   three.Substring(0, 16)),
            "mon0607d26: mixed 3 unequal chunks");
        check(LogRedactor.ContainsKnownSecret(four) &&
              Gone("paste " + four + " end",
                   four.Substring(0, 16)),
            "mon0607d26: mixed 4 unequal chunks");
        LogRedactor.ClearKnownSecretsForTests();

        // 2. Mixed alphabet >2048 encoded chars,
        // 2 and 3 unequal chunks.
        var bigSb = new StringBuilder();
        for (int i = 0; i < 110; i++)
            bigSb.Append("~~??>>Ab3dEf7hJk");
        string big = bigSb.ToString(); // 1760 bytes
        LogRedactor.RegisterKnownSecret(big);
        string bigTwo = MixedChunks(big,
            new[] { 1000, 0 });
        string bigThree = MixedChunks(big,
            new[] { 701, 503, 0 });
        check(bigTwo.Length > 2048 &&
              LogRedactor.ContainsKnownSecret(bigTwo) &&
              Gone("paste " + bigTwo + " end",
                   bigTwo.Substring(0, 24)),
            "mon0607d26: mixed >2048 two chunks len=" +
            bigTwo.Length);
        check(bigThree.Length > 2048 &&
              LogRedactor.ContainsKnownSecret(bigThree) &&
              Gone("paste " + bigThree + " end",
                   bigThree.Substring(0, 24)),
            "mon0607d26: mixed >2048 three chunks");
        LogRedactor.ClearKnownSecretsForTests();

        // 3. Byte-wise UTF-8 of astral/BMP chars inside
        // a >128-char secret: percent, \\x, quoted-
        // printable, octal, mixed introducers.
        var longSb = new StringBuilder();
        for (int i = 0; i < 10; i++)
            longSb.Append("Zq9Xw8Er7Ty6Ui5Op");
        string head = longSb.ToString();
        string tail = "Ab3dEf7hJk9mNp2qRs";
        string astral = head + "\U0001F600" + tail;
        LogRedactor.RegisterKnownSecret(astral);
        string[] byteForms =
        {
            head + "%F0%9F%98%80" + tail,
            head + "\\xF0\\x9F\\x98\\x80" + tail,
            head + "=F0=9F=98=80" + tail,
            head + "\\360\\237\\230\\200" + tail,
            head + "%F0\\x9F=98\\200" + tail,
        };
        for (int i = 0; i < byteForms.Length; i++)
            check(LogRedactor.ContainsKnownSecret(
                      byteForms[i]) &&
                  Gone("key " + byteForms[i] + " end",
                       byteForms[i].Substring(0, 20)),
                "mon0607d26: astral byte-wise >128 form " +
                i);
        LogRedactor.ClearKnownSecretsForTests();
        string bmp = head + "é" + tail;
        LogRedactor.RegisterKnownSecret(bmp);
        string bmpPct = head + "%C3%A9" + tail;
        string bmpOct = head + "\\303\\251" + tail;
        check(LogRedactor.ContainsKnownSecret(bmpPct) &&
              Gone("key " + bmpPct + " end",
                   bmpPct.Substring(0, 20)),
            "mon0607d26: BMP byte-wise percent >128");
        check(Gone("key " + bmpOct + " end",
                   bmpOct.Substring(0, 20)),
            "mon0607d26: BMP byte-wise octal >128");
        LogRedactor.ClearKnownSecretsForTests();

        // 4. Short secret: full byte-wise form caught,
        // truncated single byte must NOT overmatch
        // (record/redaction precision).
        string shortSecret = "Ab3d" + "Ef7h\U0001F600Jk9mNp2q";
        LogRedactor.RegisterKnownSecret(shortSecret);
        check(Gone("key Ab3dEf7h%F0%9F%98%80Jk9mNp2q end",
                   "Ab3dEf7h"),
            "mon0607d26: astral byte-wise short");
        check(LogRedactor.Redact(
                  "key Ab3dEf7h%F0Jk9mNp2q end %9F %98 %80")
                  .Contains("Ab3dEf7h"),
            "mon0607d26 guard: truncated byte no overmatch");
        LogRedactor.ClearKnownSecretsForTests();

        // 5. Adversarial chain-passing perf: encoded
        // b/c blocks pass the chain gap checks, d only
        // before them, so naive chain search explodes
        // combinatorially although no match exists.
        var secretSb = new StringBuilder();
        for (int i = 0; i < 8; i++) secretSb.Append("abcd");
        LogRedactor.RegisterKnownSecret(
            secretSb.ToString());
        var adv = new StringBuilder();
        for (int i = 0; i < 40000; i++)
            adv.Append("&#100;");
        for (int r = 0; r < 200; r++)
        {
            adv.Append('a');
            for (int i = 0; i < 200; i++)
                adv.Append("&#98;");
            for (int i = 0; i < 200; i++)
                adv.Append("&#99;");
        }
        string advText = adv.ToString();
        var watch = Stopwatch.StartNew();
        string cleaned = LogRedactor.Redact(advText);
        watch.Stop();
        check(cleaned.Length > 0 &&
              watch.ElapsedMilliseconds < 5000,
            "mon0607d26: adversarial chain perf " +
            watch.ElapsedMilliseconds + "ms len=" +
            advText.Length);
        // Coverage guard: real split form still caught.
        check(Gone("key a b c d a b c d a b c d a b c d " +
                   "a b c d a b c d a b c d a b c d end",
                   "a b c d"),
            "mon0607d26 guard: split abcd still caught");
        LogRedactor.ClearKnownSecretsForTests();
    }
}
