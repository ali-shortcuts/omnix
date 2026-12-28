using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 14:07. Backlog: raw separated
// compressed tiny tail chunk; uneven chunked >32768 chars
// and binary/symbol-heavy wrapper; weak raw header budget
// exhaustion fail-open; very compressible ordinary paste
// fail-closed. Fresh: separated tiny first chunks,
// modifier-letter identity merge.
internal static class BughuntMon1407d26Tests
{
    private static byte[] RawDeflate(byte[] raw)
    {
        using (var output = new MemoryStream())
        {
            using (var deflate = new DeflateStream(output,
                       CompressionMode.Compress, true))
                deflate.Write(raw, 0, raw.Length);
            return output.ToArray();
        }
    }

    private static byte[] Zlib(byte[] raw)
    {
        byte[] body = RawDeflate(raw);
        long a = 1, b = 0;
        foreach (byte x in raw)
        {
            a = (a + x) % 65521;
            b = (b + a) % 65521;
        }
        long adler = (b << 16) | a;
        var all = new byte[body.Length + 6];
        all[0] = 0x78; all[1] = 0x9C;
        Array.Copy(body, 0, all, 2, body.Length);
        all[all.Length - 4] = (byte)(adler >> 24);
        all[all.Length - 3] = (byte)(adler >> 16);
        all[all.Length - 2] = (byte)(adler >> 8);
        all[all.Length - 1] = (byte)adler;
        return all;
    }

    private static byte[] Gzip(byte[] raw)
    {
        using (var output = new MemoryStream())
        {
            using (var gz = new GZipStream(output,
                       CompressionMode.Compress, true))
                gz.Write(raw, 0, raw.Length);
            return output.ToArray();
        }
    }

    private static string ChunkedBytes(byte[] raw,
        int[] sizes, bool padded, string separator)
    {
        var sb = new StringBuilder();
        int at = 0, i = 0;
        while (at < raw.Length)
        {
            int count = Math.Min(sizes[i % sizes.Length],
                raw.Length - at);
            if (i > 0 && separator != null)
                sb.Append(separator);
            string part = Convert.ToBase64String(raw, at,
                count);
            if (!padded) part = part.TrimEnd('=');
            sb.Append(part);
            at += count;
            i++;
        }
        return sb.ToString();
    }

    // Chunks of chunkBytes, final chunk exactly tailBytes.
    private static string ChunkedTail(byte[] raw,
        int chunkBytes, int tailBytes, string separator)
    {
        var sb = new StringBuilder();
        int at = 0;
        bool first = true;
        while (raw.Length - at > tailBytes)
        {
            int count = Math.Min(chunkBytes,
                raw.Length - at - tailBytes);
            if (!first) sb.Append(separator);
            sb.Append(Convert.ToBase64String(raw, at,
                count).TrimEnd('='));
            at += count;
            first = false;
        }
        sb.Append(separator);
        sb.Append(Convert.ToBase64String(raw, at,
            raw.Length - at).TrimEnd('='));
        return sb.ToString();
    }

    private static string TailToken(string separated)
    {
        int sp = separated.LastIndexOf(' ');
        return separated.Substring(sp + 1);
    }

    public static void Run(Action<bool, string> check)
    {
        string secret = "Zq9X" + "w8Er7Ty6Ui5Op3As4Df";
        LogRedactor.RegisterKnownSecret(secret);
        byte[] secretRaw = Encoding.UTF8.GetBytes(secret);
        byte[] zlibWrap = Zlib(Encoding.UTF8.GetBytes(
            "user:" + secret));
        byte[] gzipRaw = Gzip(secretRaw);
        byte[] rawRaw = RawDeflate(secretRaw);

        // 1. Backlog: separated compressed, tiny final
        // chunk (1 byte = 2 chars) must not be left
        // behind, and following words must stay.
        string[] names = { "raw", "zlib", "gzip" };
        byte[][] streams = { rawRaw, zlibWrap, gzipRaw };
        for (int k = 0; k < streams.Length; k++)
        {
            string sep = ChunkedTail(streams[k], 5, 1, " ");
            string tail = TailToken(sep);
            string outText = LogRedactor.Redact(
                "note " + sep + " totals report end");
            check(!outText.Contains(" " + tail + " ") &&
                  outText.Contains("totals") &&
                  outText.Contains("report"),
                "mon1407d26: separated " + names[k] +
                " tiny tail removed tail=" + tail +
                " out=" + outText);
            string sep2 = ChunkedTail(streams[k], 6, 2, " ");
            string tail2 = TailToken(sep2);
            string out2 = LogRedactor.Redact(
                "note " + sep2 + " totals report end");
            check(!out2.Contains(" " + tail2 + " ") &&
                  out2.Contains("totals"),
                "mon1407d26: separated " + names[k] +
                " 2-byte tail removed tail=" + tail2 +
                " out=" + out2);
        }

        // 2. Fresh sibling: separated tiny chunks from
        // the start (2-4 char chunks).
        string tinySep = ChunkedBytes(zlibWrap,
            new[] { 2 }, false, " ");
        string tinyOut = LogRedactor.Redact(
            "note " + tinySep + " totals report end");
        check(!tinyOut.Contains(
                  tinySep.Substring(0, 11)) &&
              tinyOut.Contains("totals"),
            "mon1407d26 fresh: separated 3-char zlib" +
            " chunks out=" + tinyOut);
        string tinySepR = ChunkedBytes(rawRaw,
            new[] { 3 }, false, " ");
        string tinyOutR = LogRedactor.Redact(
            "note " + tinySepR + " totals report end");
        check(!tinyOutR.Contains(
                  tinySepR.Substring(0, 14)) &&
              tinyOutR.Contains("totals"),
            "mon1407d26 fresh: separated 4-char raw" +
            " chunks out=" + tinyOutR);
        string tinySep1 = ChunkedBytes(zlibWrap,
            new[] { 1 }, false, " ");
        string tinyOut1 = LogRedactor.Redact(
            "note " + tinySep1 + " totals report end");
        check(!tinyOut1.Contains(
                  tinySep1.Substring(0, 14)) &&
              tinyOut1.Contains("totals"),
            "mon1407d26 fresh: separated 2-char zlib" +
            " chunks out=" + tinyOut1);

        // 3. Backlog: uneven chunked compressed token
        // longer than 32768 chars (large wrapper).
        var rng = new Random(1407);
        var bigSb = new StringBuilder();
        const string letters =
            "abcdefghijklmnopqrstuvwxyz";
        for (int i = 0; i < 60000; i++)
        {
            bigSb.Append(letters[rng.Next(letters.Length)]);
            if (i % 7 == 6) bigSb.Append(' ');
        }
        string bigPlain = bigSb.ToString() +
            " user:" + secret;
        byte[] bigZlib = Zlib(Encoding.UTF8.GetBytes(
            bigPlain));
        string bigTok = ChunkedBytes(bigZlib,
            new[] { 5, 7, 4 }, false, null);
        var watch = Stopwatch.StartNew();
        bool bigKnown =
            LogRedactor.ContainsKnownSecret(bigTok);
        watch.Stop();
        check(bigTok.Length > 32768 && bigKnown &&
              watch.ElapsedMilliseconds < 10000,
            "mon1407d26: uneven zlib >32768 chars len=" +
            bigTok.Length + " known=" + bigKnown + " " +
            watch.ElapsedMilliseconds + "ms");
        string bigOrdTok = ChunkedBytes(Zlib(
                Encoding.UTF8.GetBytes(
                    bigSb.ToString() + " ordinary")),
            new[] { 5, 7, 4 }, false, null);
        watch = Stopwatch.StartNew();
        bool bigOrdKnown =
            LogRedactor.ContainsKnownSecret(bigOrdTok);
        watch.Stop();
        check(!bigOrdKnown &&
              watch.ElapsedMilliseconds < 10000,
            "mon1407d26 guard: uneven zlib >32768" +
            " ordinary kept len=" + bigOrdTok.Length +
            " " + watch.ElapsedMilliseconds + "ms");

        // 4. Backlog: binary / symbol-heavy wrapper
        // inside uneven chunked compression.
        var binPlain = new MemoryStream();
        for (int i = 0; i < 120; i++)
            binPlain.WriteByte((byte)(i % 32));
        byte[] secretBytes = Encoding.UTF8.GetBytes(
            secret);
        binPlain.Write(secretBytes, 0,
            secretBytes.Length);
        for (int i = 0; i < 60; i++)
            binPlain.WriteByte((byte)(i % 16));
        string binTok = ChunkedBytes(
            Zlib(binPlain.ToArray()),
            new[] { 5, 7, 4 }, false, null);
        check(LogRedactor.ContainsKnownSecret(binTok),
            "mon1407d26: uneven zlib binary wrapper");
        string symPlain = new string('!', 40) +
            new string('#', 40) + new string('$', 40) +
            secret + new string('%', 40) +
            new string('^', 40);
        string symTok = ChunkedBytes(Zlib(
                Encoding.UTF8.GetBytes(symPlain)),
            new[] { 5, 7, 4 }, false, null);
        check(LogRedactor.ContainsKnownSecret(symTok),
            "mon1407d26: uneven zlib symbol wrapper");
        string symOrdTok = ChunkedBytes(Zlib(
                Encoding.UTF8.GetBytes(
                    new string('!', 40) +
                    new string('#', 40) +
                    "ordinary totals")),
            new[] { 5, 7, 4 }, false, null);
        check(!LogRedactor.ContainsKnownSecret(symOrdTok),
            "mon1407d26 guard: symbol ordinary kept");

        // 5. Backlog: weak raw header, budget
        // exhaustion must not fail open. Repetitive
        // wrapper creates many plausible segmentations.
        var repSb = new StringBuilder();
        for (int i = 0; i < 400; i++)
            repSb.Append("abcd efgh ijkl mnop ");
        string repPlain = repSb.ToString() + secret;
        string repTok = ChunkedBytes(RawDeflate(
                Encoding.UTF8.GetBytes(repPlain)),
            new[] { 5, 7, 4 }, false, null);
        watch = Stopwatch.StartNew();
        bool repKnown =
            LogRedactor.ContainsKnownSecret(repTok);
        watch.Stop();
        check(repKnown &&
              watch.ElapsedMilliseconds < 10000,
            "mon1407d26: raw repetitive uneven len=" +
            repTok.Length + " known=" + repKnown + " " +
            watch.ElapsedMilliseconds + "ms");
        var repSb2 = new StringBuilder();
        for (int i = 0; i < 2000; i++)
            repSb2.Append("the quick brown fox ");
        string repTok2 = ChunkedBytes(RawDeflate(
                Encoding.UTF8.GetBytes(
                    repSb2.ToString() + secret)),
            new[] { 5, 7, 4 }, false, null);
        watch = Stopwatch.StartNew();
        bool repKnown2 =
            LogRedactor.ContainsKnownSecret(repTok2);
        watch.Stop();
        check(repKnown2 &&
              watch.ElapsedMilliseconds < 10000,
            "mon1407d26: raw long repetitive uneven" +
            " len=" + repTok2.Length + " known=" +
            repKnown2 + " " +
            watch.ElapsedMilliseconds + "ms");

        // 6. Backlog: very compressible ordinary paste
        // past the 4MB scan cap must be kept; a secret
        // after a compressible prefix past the cap must
        // still be caught (streaming scan, not cap).
        string hugeOrd = Convert.ToBase64String(Zlib(
            Encoding.UTF8.GetBytes(
                new string('y', 4200000) + "ordinary")));
        watch = Stopwatch.StartNew();
        bool hugeOrdKnown =
            LogRedactor.ContainsKnownSecret(hugeOrd);
        watch.Stop();
        check(!hugeOrdKnown &&
              watch.ElapsedMilliseconds < 10000,
            "mon1407d26: >4MB compressible ordinary" +
            " kept known=" + hugeOrdKnown + " " +
            watch.ElapsedMilliseconds + "ms");
        string hugeSecret = Convert.ToBase64String(Zlib(
            Encoding.UTF8.GetBytes(
                new string('y', 4200000) + secret)));
        watch = Stopwatch.StartNew();
        bool hugeSecretKnown =
            LogRedactor.ContainsKnownSecret(hugeSecret);
        watch.Stop();
        check(hugeSecretKnown &&
              watch.ElapsedMilliseconds < 10000,
            "mon1407d26: secret past 4MB compressible" +
            " prefix known=" + hugeSecretKnown + " " +
            watch.ElapsedMilliseconds + "ms");

        // 7. Fresh: modifier-letter / ordinal identity
        // variants are distinct symbols, not plain
        // letters (same class as superscript digits).
        Func<JToken, string> ident = delegate(JToken v)
        {
            return BugMonitor.AuditFindingIdentity(
                new JObject { ["id"] = v });
        };
        check(ident("x\u02b0") != ident("xh"),
            "mon1407d26 fresh dual: modifier h is not h");
        check(ident("x\u02e3") != ident("xx"),
            "mon1407d26 fresh dual: modifier x is not x");
        check(ident("\u00aa") != ident("a"),
            "mon1407d26 fresh dual: feminine ordinal" +
            " is not a");
        check(ident("\u00ba") != ident("o"),
            "mon1407d26 fresh dual: masculine ordinal" +
            " is not o");
        check(ident("\u212a") == ident("K"),
            "mon1407d26 fresh dual pin: kelvin merges");
        LogRedactor.ClearKnownSecretsForTests();
    }
}
