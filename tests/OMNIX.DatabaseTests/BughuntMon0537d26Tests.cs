using System;
using System.Diagnostics;
using System.Text;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 05:37. Backlog SERIOUS:
// split-pass perf at 512-primary cap (50-line ~4KB
// audit 133,182ms), entity astral >128-char secret,
// huge chunks, mixed std/URL-safe base64.
internal static class BughuntMon0537d26Tests
{
    private static bool Gone(string text, string needle)
    {
        return !LogRedactor.Redact(text).Contains(needle);
    }

    private static string Chunked(string secret, int chunk,
        string separator, bool padded, bool urlSafe)
    {
        byte[] raw = Encoding.UTF8.GetBytes(secret);
        var sb = new StringBuilder();
        for (int at = 0; at < raw.Length; at += chunk)
        {
            if (sb.Length > 0) sb.Append(separator);
            string part = Convert.ToBase64String(raw, at,
                Math.Min(chunk, raw.Length - at));
            if (!padded) part = part.TrimEnd('=');
            if (urlSafe)
                part = part.Replace('+', '-')
                           .Replace('/', '_');
            sb.Append(part);
        }
        return sb.ToString();
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Backlog: entity-encoded astral char inside
        // a >128-char secret (split pass caps at 128,
        // wrapped pass needs token alphabet).
        LogRedactor.ClearKnownSecretsForTests();
        var longSb = new StringBuilder();
        for (int i = 0; i < 10; i++)
            longSb.Append("Zq9Xw8Er7Ty6Ui5Op");
        string longAstral = longSb + "\U0001F600" +
            "Ab3dEf7hJk9mNp2qRs";
        LogRedactor.RegisterKnownSecret(longAstral);
        string entityForm = longSb + "&#128512;" +
            "Ab3dEf7hJk9mNp2qRs";
        string braceForm = longSb + "\\u{1F600}" +
            "Ab3dEf7hJk9mNp2qRs";
        string splitLong = longSb + " \U0001F600 " +
            "Ab3dEf7hJk9mNp2qRs";
        check(Gone("key " + entityForm + " end",
                   entityForm.Substring(0, 20)) &&
              LogRedactor.ContainsKnownSecret(entityForm),
            "mon0537d26: entity astral >128 secret");
        check(Gone("key " + braceForm + " end",
                   braceForm.Substring(0, 20)),
            "mon0537d26: brace astral >128 secret");
        check(Gone("key " + splitLong + " end",
                   splitLong.Substring(0, 20)),
            "mon0537d26: separator-split >128 secret");
        check(LogRedactor.Redact(
                  "emoji &#128512; and \\u{1F600} here")
                  .Contains("&#128512;"),
            "mon0537d26 guard: lone entity intact");
        LogRedactor.ClearKnownSecretsForTests();

        // 2. Backlog: huge chunks. Concatenated chunked
        // base64 with encoded segment > 2732 chars.
        var hugeSb = new StringBuilder();
        for (int i = 0; i < 220; i++)
            hugeSb.Append("Zq9Xw8Er7Ty6Ui5Op");
        string hugeSecret = hugeSb.ToString(); // 3740
        LogRedactor.RegisterKnownSecret(hugeSecret);
        string hugeChunk = Chunked(hugeSecret, 3001, "",
            false, false);
        string hugeChunkPad = Chunked(hugeSecret, 3001,
            "", true, false);
        string hugeSep = Chunked(hugeSecret, 3001, "\n",
            false, false);
        check(LogRedactor.ContainsKnownSecret(hugeChunk) &&
              Gone("paste " + hugeChunk + " end",
                   hugeChunk.Substring(0, 24)),
            "mon0537d26: huge chunk 3001 unpadded concat");
        check(LogRedactor.ContainsKnownSecret(
                  hugeChunkPad) &&
              Gone("paste " + hugeChunkPad + " end",
                   hugeChunkPad.Substring(0, 24)),
            "mon0537d26: huge chunk 3001 padded concat");
        check(Gone("paste\n" + hugeSep + "\nend",
                   hugeSep.Substring(0, 24)),
            "mon0537d26: huge chunk separated");
        LogRedactor.ClearKnownSecretsForTests();

        // 3. Backlog: mixed standard + URL-safe base64
        // in one paste (chunk alphabets differ, and
        // mixed within a single chunk).
        string mixSecret = "";
        for (int i = 0; i < 6; i++)
            mixSecret += "~~??>>Ab3dEf7hJk";
        LogRedactor.RegisterKnownSecret(mixSecret);
        byte[] raw = Encoding.UTF8.GetBytes(mixSecret);
        string stdChunk = Convert.ToBase64String(raw, 0, 34)
            .TrimEnd('=');
        string urlChunk = Convert.ToBase64String(raw, 34,
                raw.Length - 34)
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        string mixedChunks = stdChunk + urlChunk;
        string wholeStd = Convert.ToBase64String(raw)
            .TrimEnd('=');
        // Flip only some +/ to -_ inside one token.
        var flip = new StringBuilder(wholeStd);
        bool flipped = false;
        for (int i = 0; i < flip.Length; i++)
        {
            if (flip[i] == '+') { flip[i] = '-'; flipped = true; }
            else if (flip[i] == '/') { flip[i] = '_'; flipped = true; }
        }
        check(stdChunk.IndexOfAny(new[] { '+', '/' }) >= 0 &&
              (urlChunk.Contains("-") ||
               urlChunk.Contains("_")) &&
              LogRedactor.ContainsKnownSecret(
                  mixedChunks) &&
              Gone("paste " + mixedChunks + " end",
                   mixedChunks.Substring(0, 16)),
            "mon0537d26: mixed std/urlsafe chunks");
        check(flipped &&
              Gone("paste " + flip + " end",
                   flip.ToString().Substring(0, 16)) &&
              LogRedactor.ContainsKnownSecret(
                  flip.ToString()),
            "mon0537d26: mixed alphabet single token");
        // Equal chunks, alphabet alternating per chunk.
        var alt = new StringBuilder();
        for (int at = 0, chunkNo = 0; at < raw.Length;
             at += 11, chunkNo++)
        {
            string part = Convert.ToBase64String(raw, at,
                Math.Min(11, raw.Length - at)).TrimEnd('=');
            if (chunkNo % 2 == 1)
                part = part.Replace('+', '-')
                           .Replace('/', '_');
            alt.Append(part);
        }
        check(Gone("paste " + alt + " end",
                   alt.ToString().Substring(0, 16)) &&
              LogRedactor.ContainsKnownSecret(
                  alt.ToString()),
            "mon0537d26: mixed alphabet equal chunks");
        LogRedactor.ClearKnownSecretsForTests();

        // 4. SERIOUS backlog: split-pass perf at cap.
        string first = "capfirst-key-0000-0123456789abcd";
        LogRedactor.RegisterKnownSecret(first);
        for (int i = 1; i < LogRedactor.MaxKnownSecrets; i++)
            LogRedactor.RegisterKnownSecret(
                "capwave-" + i.ToString("D4") + "-0123456789");
        var audit = new StringBuilder();
        for (int i = 0; i < 50; i++)
            audit.Append("ratio=4.52 status=ok count=")
                 .Append(i)
                 .Append(" host=excel operation=save " +
                         "duration=12ms result=success\n");
        string auditText = audit.ToString();
        var watch = Stopwatch.StartNew();
        string cleaned = LogRedactor.Redact(auditText);
        watch.Stop();
        check(cleaned.Contains("status=ok") &&
              watch.ElapsedMilliseconds < 5000,
            "mon0537d26: 50-line audit at cap perf " +
            watch.ElapsedMilliseconds + "ms len=" +
            auditText.Length);
        // Coverage guard at cap: split + entity forms of
        // a registered primary still caught, fast.
        string splitFirst = string.Join(" ",
            first.ToCharArray());
        string entityFirst = "&#99;apfirst-key-0000-" +
            "0123456789abcd";
        watch = Stopwatch.StartNew();
        bool splitGone = Gone("key " + splitFirst + " end",
            splitFirst.Substring(0, 15));
        bool entityGone = Gone("key " + entityFirst + " end",
            entityFirst.Substring(0, 15));
        watch.Stop();
        check(splitGone && entityGone &&
              watch.ElapsedMilliseconds < 5000,
            "mon0537d26: split/entity at cap caught " +
            watch.ElapsedMilliseconds + "ms");
        LogRedactor.ClearKnownSecretsForTests();
    }

}
