using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 15:07. Backlog from mon1437d26:
// non-periodic uneven chunked secrets >32768 still leak,
// period >8 / sizes above pattern caps leak, token length
// above the 1048576 cap is skipped entirely. A strong
// zlib/gzip head that no reading explains (whole-token
// exact trailer, period 1-8 pattern) is unscannable:
// fail CLOSED, never silently cap. Explained ordinary
// pastes and benign prose stay kept.
internal static class BughuntMon1507d26Tests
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
        byte[] bigZlib = Zlib(Encoding.UTF8.GetBytes(
            BigPlain(secret, 1507, 60000)));
        byte[] bigGzip = Gzip(Encoding.UTF8.GetBytes(
            BigPlain(secret, 1508, 60000)));

        // 1. Non-periodic uneven >32768 (zlib + gzip).
        Known(check, ChunkedRandom(bigZlib, 201, 3, 11),
            true, "mon1507d26: non-periodic zlib >32768");
        Known(check, ChunkedRandom(bigGzip, 202, 3, 11),
            true, "mon1507d26: non-periodic gzip >32768");
        Known(check, ChunkedRandom(bigZlib, 203, 1, 40),
            true,
            "mon1507d26: non-periodic wide zlib >32768");

        // 2. Period >8.
        Known(check, Chunked(bigZlib,
                new[] { 5, 7, 4, 6, 3, 2, 7, 4, 5 }),
            true, "mon1507d26: period9 zlib >32768");
        Known(check, Chunked(bigZlib, new[]
                { 5, 7, 4, 6, 3, 2, 7, 4, 5, 6, 3, 8 }),
            true, "mon1507d26: period12 zlib >32768");
        Known(check, Chunked(bigZlib, new[]
                { 4, 5, 6, 3, 7, 2, 5, 4,
                  6, 3, 5, 7, 4, 2, 6, 5 }),
            true, "mon1507d26: period16 zlib >32768");

        // 3. Sizes above pattern caps (period2 cap 64,
        // period5 cap 12).
        Known(check, Chunked(bigZlib,
                new[] { 100, 97 }), true,
            "mon1507d26: period2 sizes>cap zlib >32768");
        Known(check, Chunked(bigZlib,
                new[] { 20, 22, 19, 21, 23 }), true,
            "mon1507d26: period5 sizes>cap zlib >32768");

        // 4. Token above the 1048576 cap: whole-token
        // secret, chunked secret, whole ordinary kept.
        byte[] hugeZlib = Zlib(Encoding.UTF8.GetBytes(
            BigPlain(secret, 1509, 1400000)));
        string hugeWhole =
            Convert.ToBase64String(hugeZlib)
                .TrimEnd('=');
        check(hugeWhole.Length > 1048576,
            "mon1507d26: huge fixture len=" +
            hugeWhole.Length);
        Known(check, hugeWhole, true,
            "mon1507d26: whole zlib >1048576 secret");
        Known(check, ChunkedRandom(hugeZlib, 204, 3, 11),
            true,
            "mon1507d26: non-periodic zlib >1048576");
        string hugeOrd = Convert.ToBase64String(Zlib(
            Encoding.UTF8.GetBytes(
                BigPlain("ordinary", 1510, 1400000))))
            .TrimEnd('=');
        Known(check, hugeOrd, false,
            "mon1507d26 guard: whole ordinary" +
            " >1048576 kept");

        string hugeRaw = Convert.ToBase64String(
            RawDeflate(Encoding.UTF8.GetBytes(
                BigPlain(secret, 1514, 1400000))))
            .TrimEnd('=');
        Known(check, hugeRaw, true,
            "mon1507d26: whole raw >1048576 secret");
        string hugeRawOrd = Convert.ToBase64String(
            RawDeflate(Encoding.UTF8.GetBytes(
                BigPlain("ordinary", 1515, 1400000))))
            .TrimEnd('=');
        Known(check, hugeRawOrd, false,
            "mon1507d26 guard: whole raw ordinary" +
            " >1048576 kept");

        // Chunked past the 131072 SegmentedChunkMatch
        // cap (uneven verdict never ran there).
        Known(check, ChunkedRandom(Zlib(Encoding.UTF8
                .GetBytes(BigPlain(secret, 1516,
                    300000))), 206, 3, 11), true,
            "mon1507d26: non-periodic zlib >131072");

        // 5. Benign counterexamples pinned: explained
        // ordinary pastes and prose stay kept; an
        // unexplained strong-head ordinary paste is
        // the documented fail-closed cost (same class
        // as the >64MB plain verdict).
        string ordWhole = Convert.ToBase64String(Zlib(
            Encoding.UTF8.GetBytes(
                BigPlain("ordinary", 1511, 60000))))
            .TrimEnd('=');
        Known(check, ordWhole, false,
            "mon1507d26 guard: whole ordinary >32768" +
            " kept");
        Known(check, Chunked(Zlib(Encoding.UTF8
                .GetBytes(BigPlain("ordinary", 1512,
                    60000))),
                new[] { 5, 7, 4, 6, 3 }), false,
            "mon1507d26 guard: period5 ordinary kept");
        Known(check, ChunkedRandom(Zlib(Encoding.UTF8
                .GetBytes(BigPlain("ordinary", 1513,
                    60000))), 205, 3, 11), true,
            "mon1507d26: non-periodic ordinary" +
            " fail-closed (unscannable shape)");
        var prose = new StringBuilder();
        for (int i = 0; i < 4000; i++)
            prose.Append("the quick brown fox jumps " +
                "over the lazy dog near the river ");
        string proseOut = LogRedactor.Redact(
            prose.ToString());
        check(proseOut.Contains("quick brown fox") &&
              proseOut.Length > 100000,
            "mon1507d26 guard: long benign prose kept" +
            " len=" + proseOut.Length);
        Known(check, new string('A', 40000), false,
            "mon1507d26 guard: long non-head token kept");
        LogRedactor.ClearKnownSecretsForTests();
    }
}
