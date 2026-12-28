using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 14:37. Backlog from mon1407d26:
// non-periodic uneven >32768 / period>4, streaming cap
// 64MB fail-closed beyond, mixed tiny+big separated,
// raw repeated search 0.3-1.8s.
internal static class BughuntMon1437d26Tests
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

    private static string Chunked(byte[] raw, int[] sizes,
        string separator)
    {
        var sb = new StringBuilder();
        int at = 0, i = 0;
        while (at < raw.Length)
        {
            int count = Math.Min(sizes[i % sizes.Length],
                raw.Length - at);
            if (i > 0 && separator != null)
                sb.Append(separator);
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

    private static string BigPlain(string secret, int seed)
    {
        var rng = new Random(seed);
        var sb = new StringBuilder();
        const string letters =
            "abcdefghijklmnopqrstuvwxyz";
        for (int i = 0; i < 60000; i++)
        {
            sb.Append(letters[rng.Next(letters.Length)]);
            if (i % 7 == 6) sb.Append(' ');
        }
        return sb.ToString() + " user:" + secret;
    }

    public static void Run(Action<bool, string> check)
    {
        string secret = "Zq9X" + "w8Er7Ty6Ui5Op3As4Df";
        LogRedactor.RegisterKnownSecret(secret);
        byte[] zlibWrap = Zlib(Encoding.UTF8.GetBytes(
            "user:" + secret));
        byte[] rawWrap = RawDeflate(
            Encoding.UTF8.GetBytes(secret));

        // 1. Period 5/6/8 uneven chunked >32768 chars.
        string bigPlain = BigPlain(secret, 1437);
        byte[] bigZlib = Zlib(
            Encoding.UTF8.GetBytes(bigPlain));
        int[][] periods =
        {
            new[] { 5, 7, 4, 6, 3 },
            new[] { 5, 7, 4, 6, 3, 8 },
            new[] { 5, 7, 4, 6, 3, 2, 7 },
            new[] { 5, 6, 4, 3, 2, 6, 5, 4 },
        };
        foreach (int[] sizes in periods)
        {
            string tok = Chunked(bigZlib, sizes, null);
            var watch = Stopwatch.StartNew();
            bool known =
                LogRedactor.ContainsKnownSecret(tok);
            watch.Stop();
            check(tok.Length > 32768 && known &&
                  watch.ElapsedMilliseconds < 10000,
                "mon1437d26: period " + sizes.Length +
                " uneven zlib >32768 len=" + tok.Length +
                " known=" + known + " " +
                watch.ElapsedMilliseconds + "ms");
        }
        // Ordinary guard, period 5.
        string ordTok = Chunked(Zlib(Encoding.UTF8
                .GetBytes(BigPlain("ordinary", 1438))),
            new[] { 5, 7, 4, 6, 3 }, null);
        var w2 = Stopwatch.StartNew();
        bool ordKnown =
            LogRedactor.ContainsKnownSecret(ordTok);
        w2.Stop();
        check(!ordKnown &&
              w2.ElapsedMilliseconds < 10000,
            "mon1437d26 guard: period5 ordinary kept " +
            w2.ElapsedMilliseconds + "ms");

        // 2. Non-periodic uneven >32768: mon1507d26
        // fails this unscannable strong-head shape
        // CLOSED (secret and ordinary alike); the
        // old ordinary-kept guard pinned the leak.
        string npOrd = ChunkedRandom(Zlib(Encoding.UTF8
                .GetBytes(BigPlain("ordinary", 1439))),
            100, 3, 11);
        var w4 = Stopwatch.StartNew();
        bool npOrdKnown =
            LogRedactor.ContainsKnownSecret(npOrd);
        w4.Stop();
        check(npOrdKnown &&
              w4.ElapsedMilliseconds < 10000,
            "mon1437d26: non-periodic ordinary" +
            " fail-closed mon1507d26 " +
            w4.ElapsedMilliseconds + "ms");

        // 3. Mixed tiny+big separated chunks.
        int[][] mixes =
        {
            new[] { 1, 24, 2, 30 },
            new[] { 30, 1 },
            new[] { 1, 1, 40 },
            new[] { 40, 2, 2 },
        };
        foreach (int[] sizes in mixes)
        {
            string sep = Chunked(zlibWrap, sizes, " ");
            string outText = LogRedactor.Redact(
                "note " + sep + " totals report end");
            check(!outText.Contains(
                      sep.Split(' ')[0] + " ") &&
                  !outText.Contains(
                      sep.Substring(0, 12)) &&
                  outText.Contains("totals") &&
                  outText.Contains("report"),
                "mon1437d26: mixed tiny+big separated" +
                " zlib sizes=" +
                string.Join(",", sizes) + " out=" +
                outText);
        }
        string sepRaw = Chunked(rawWrap,
            new[] { 1, 24, 2, 30 }, " ");
        string outRaw = LogRedactor.Redact(
            "note " + sepRaw + " totals report end");
        check(!outRaw.Contains(
                  sepRaw.Split(' ')[0] + " ") &&
              !outRaw.Contains(sepRaw.Substring(0, 12)) &&
              outRaw.Contains("totals"),
            "mon1437d26: mixed tiny+big separated raw" +
            " out=" + outRaw);

        // 4. Streaming cap: plain past 64MB must fail
        // closed even when ordinary (unscannable), and
        // a secret past the cap likewise.
        string overOrd = Convert.ToBase64String(Zlib(
            Encoding.UTF8.GetBytes(
                new string('y', 68000000) + "ordinary")));
        var w5 = Stopwatch.StartNew();
        bool overKnown =
            LogRedactor.ContainsKnownSecret(overOrd);
        w5.Stop();
        check(overKnown &&
              w5.ElapsedMilliseconds < 15000,
            "mon1437d26: >64MB compressible ordinary" +
            " fail-closed len=" + overOrd.Length +
            " known=" + overKnown + " " +
            w5.ElapsedMilliseconds + "ms");

        // 5. Raw repeated search: same ordinary raw
        // token re-checked must not redo the full
        // search every time.
        var repSb = new StringBuilder();
        for (int i = 0; i < 400; i++)
            repSb.Append("abcd efgh ijkl mnop ");
        string repOrdTok = Chunked(RawDeflate(
                Encoding.UTF8.GetBytes(
                    repSb.ToString() + "ordinary")),
            new[] { 5, 7, 4 }, null);
        var w6 = Stopwatch.StartNew();
        bool first =
            LogRedactor.ContainsKnownSecret(repOrdTok);
        w6.Stop();
        long firstMs = w6.ElapsedMilliseconds;
        w6 = Stopwatch.StartNew();
        bool second =
            LogRedactor.ContainsKnownSecret(repOrdTok);
        w6.Stop();
        check(first == second &&
              w6.ElapsedMilliseconds < 200,
            "mon1437d26: raw repeated search cached" +
            " verdict=" + first + " first=" + firstMs +
            "ms second=" + w6.ElapsedMilliseconds +
            "ms");
        // Cache must not go stale: registering a new
        // secret inside a checked token flips it.
        string invTok = Chunked(Zlib(Encoding.UTF8
                .GetBytes(BigPlain("Kx7Qm2Zp9Lw4", 1440))),
            new[] { 5, 7, 4, 6, 3, 8 }, null);
        bool before =
            LogRedactor.ContainsKnownSecret(invTok);
        LogRedactor.RegisterKnownSecret("Kx7Qm2Zp9Lw4");
        bool after =
            LogRedactor.ContainsKnownSecret(invTok);
        check(!before && after,
            "mon1437d26: verdict cache invalidates on" +
            " register before=" + before + " after=" +
            after);
        LogRedactor.ClearKnownSecretsForTests();
    }
}
