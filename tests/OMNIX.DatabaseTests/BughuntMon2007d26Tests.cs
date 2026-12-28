using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 20:07. Backlog: weak-head
// (raw DEFLATE) fail-open past 32768 chars -- non-periodic
// / period>8 chunked raw secrets leaked because only a
// strong zlib/gzip head failed closed; and first-search
// speed on a long weak-head ordinary token (full pattern
// enumeration before any verdict).
internal static class BughuntMon2007d26Tests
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

    private static string Chunked(byte[] raw, int[] sizes)
    {
        var sb = new StringBuilder();
        int at = 0, i = 0;
        while (at < raw.Length)
        {
            int count = Math.Min(sizes[i % sizes.Length],
                raw.Length - at);
            sb.Append(Convert.ToBase64String(raw, at,
                count).TrimEnd('='));
            at += count;
            i++;
        }
        return sb.ToString();
    }

    private static string ChunkedRandom(byte[] raw,
        int seed, int lo, int hi)
    {
        var rng = new Random(seed);
        var sb = new StringBuilder();
        int at = 0;
        while (at < raw.Length)
        {
            int count = Math.Min(rng.Next(lo, hi + 1),
                raw.Length - at);
            sb.Append(Convert.ToBase64String(raw, at,
                count).TrimEnd('='));
            at += count;
        }
        return sb.ToString();
    }

    private static string BigPlain(string tail, int seed,
        int letters)
    {
        var rng = new Random(seed);
        var sb = new StringBuilder();
        const string abc =
            "abcdefghijklmnopqrstuvwxyz";
        for (int i = 0; i < letters; i++)
        {
            sb.Append(abc[rng.Next(abc.Length)]);
            if (i % 7 == 6) sb.Append(' ');
        }
        return sb.ToString() + " user:" + tail;
    }

    private static void Known(Action<bool, string> check,
        string tok, bool want, string name)
    {
        var watch = Stopwatch.StartNew();
        bool known = LogRedactor.ContainsKnownSecret(tok);
        watch.Stop();
        check(known == want &&
              watch.ElapsedMilliseconds < 60000,
            name + " len=" + tok.Length + " known=" +
            known + " want=" + want + " " +
            watch.ElapsedMilliseconds + "ms");
    }

    public static void Run(Action<bool, string> check)
    {
        string secret = "Zq9X" + "w8Er7Ty6Ui5Op3As4Df";
        LogRedactor.RegisterKnownSecret(secret);
        byte[] bigRaw = RawDeflate(Encoding.UTF8.GetBytes(
            BigPlain(secret, 2007, 60000)));

        // 1. Weak-head non-periodic / period>8 chunked
        // raw secret >32768: was fail-open (leaked).
        Known(check, ChunkedRandom(bigRaw, 301, 3, 11),
            true, "mon2007d26: non-periodic raw >32768");
        Known(check, Chunked(bigRaw,
                new[] { 5, 7, 4, 6, 3, 2, 7, 4, 5 }),
            true, "mon2007d26: period9 raw >32768");
        Known(check, ChunkedRandom(bigRaw, 302, 1, 40),
            true,
            "mon2007d26: non-periodic wide raw >32768");

        // 2. Guards: ordinary long token whose head is
        // merely weak (random base64, first bytes a
        // deflate head) stays kept and the first search
        // is fast; periodic raw ordinary stays kept.
        var rng = new Random(2008);
        var rawOrd = new byte[40000];
        rng.NextBytes(rawOrd);
        rawOrd[0] = 0xEC; // deflate head bits
        string ordTok = Convert.ToBase64String(rawOrd)
            .TrimEnd('=');
        var watch = Stopwatch.StartNew();
        bool ordKnown =
            LogRedactor.ContainsKnownSecret(ordTok);
        watch.Stop();
        check(!ordKnown &&
              watch.ElapsedMilliseconds < 10000,
            "mon2007d26 guard: weak-head ordinary" +
            " >32768 kept fast len=" + ordTok.Length +
            " known=" + ordKnown + " " +
            watch.ElapsedMilliseconds + "ms");
        Known(check, Chunked(RawDeflate(Encoding.UTF8
                .GetBytes(BigPlain("ordinary", 2009,
                    60000))),
                new[] { 5, 7, 4, 6, 3 }), false,
            "mon2007d26 guard: period5 raw ordinary" +
            " >32768 kept");
        // Whole-token raw readings stay exact: secret
        // known, ordinary explained and kept (the
        // prefix verdict must not over-redact it).
        Known(check, Convert.ToBase64String(bigRaw)
                .TrimEnd('='), true,
            "mon2007d26: whole raw >32768 secret");
        Known(check, Convert.ToBase64String(RawDeflate(
                Encoding.UTF8.GetBytes(BigPlain(
                    "ordinary", 2010, 60000))))
                .TrimEnd('='), false,
            "mon2007d26 guard: whole raw ordinary" +
            " >32768 kept");
        LogRedactor.ClearKnownSecretsForTests();
    }
}
