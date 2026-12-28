using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 20:37. Backlog: prefix-witness
// >2048 adversarial (weak-head fail-open variants beyond
// the mon2007d26 fix), heap-search cost <=32768,
// journal/mirror fresh hunt.
internal static class BughuntMon2037d26Tests
{
    private static byte[] RawDeflate(byte[] raw,
        CompressionLevel level)
    {
        using (var output = new MemoryStream())
        {
            using (var deflate = new DeflateStream(output,
                       level, true))
                deflate.Write(raw, 0, raw.Length);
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

    private static byte[] BigPlain(string tail, int seed,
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
        return Encoding.UTF8.GetBytes(
            sb.ToString() + " user:" + tail);
    }

    // Incompressible binary plain with the secret text
    // embedded: deflate chooses stored blocks.
    private static byte[] BinaryPlain(string tail, int seed,
        int count)
    {
        var rng = new Random(seed);
        var plain = new byte[count];
        rng.NextBytes(plain);
        byte[] marker = Encoding.UTF8.GetBytes(
            " user:" + tail + " ");
        Array.Copy(marker, 0, plain,
            count - marker.Length - 16, marker.Length);
        return plain;
    }

    // Many-symbol skewed plain: long dynamic-Huffman
    // header before any plain emerges.
    private static byte[] WidePlain(string tail, int seed,
        int count)
    {
        var rng = new Random(seed);
        var plain = new byte[count];
        for (int i = 0; i < count; i++)
        {
            double u = rng.NextDouble();
            int sym = (int)(Math.Pow(u, 2.2) * 220);
            plain[i] = (byte)(sym + 16);
        }
        byte[] marker = Encoding.UTF8.GetBytes(
            " user:" + tail + " ");
        Array.Copy(marker, 0, plain,
            count - marker.Length - 16, marker.Length);
        return plain;
    }

    private static void Known(Action<bool, string> check,
        string tok, bool want, string name)
    {
        var watch = Stopwatch.StartNew();
        bool known = LogRedactor.ContainsKnownSecret(tok);
        watch.Stop();
        check(known == want &&
              watch.ElapsedMilliseconds < 30000,
            name + " len=" + tok.Length + " known=" +
            known + " want=" + want + " " +
            watch.ElapsedMilliseconds + "ms");
    }

    public static void Run(Action<bool, string> check)
    {
        string secret = "Zq9X" + "w8Er7Ty6Ui5Op3As4Df";
        LogRedactor.RegisterKnownSecret(secret);

        // 1. Stored-block raw deflate (BTYPE=00 head is
        // not a "deflate head"): whole / periodic /
        // non-periodic, small and >32768.
        byte[] storedBig = RawDeflate(
            BinaryPlain(secret, 2037, 60000),
            CompressionLevel.Optimal);
        check((storedBig[0] & 7) == 0 ||
              (storedBig[0] & 7) == 1,
            "mon2037d26 probe: stored head bits=" +
            (storedBig[0] & 7));
        Known(check, Convert.ToBase64String(storedBig)
                .TrimEnd('='), true,
            "mon2037d26: whole stored raw >32768 secret");
        Known(check, ChunkedRandom(storedBig, 401, 3, 11),
            true,
            "mon2037d26: non-periodic stored >32768");
        Known(check, Chunked(storedBig,
                new[] { 5, 7, 4, 6, 3 }), true,
            "mon2037d26: period5 stored >32768");
        byte[] storedSmall = RawDeflate(
            BinaryPlain(secret, 2038, 4000),
            CompressionLevel.Optimal);
        Known(check, Convert.ToBase64String(storedSmall)
                .TrimEnd('='), true,
            "mon2037d26: whole stored raw small secret");
        Known(check, ChunkedRandom(storedSmall, 402, 1, 9),
            true,
            "mon2037d26: non-periodic stored small");
        // NoCompression level forces stored blocks even
        // for text plain.
        byte[] storedText = RawDeflate(
            BigPlain(secret, 2039, 60000),
            CompressionLevel.NoCompression);
        Known(check, ChunkedRandom(storedText, 403, 3, 11),
            true,
            "mon2037d26: non-periodic stored text >32768");
        Known(check, Convert.ToBase64String(storedText)
                .TrimEnd('='), true,
            "mon2037d26: whole stored text >32768");

        // 2. First chunk 1-2 bytes: head gate decodes
        // 3/4 chars across the boundary.
        byte[] bigRaw = RawDeflate(
            BigPlain(secret, 2040, 60000),
            CompressionLevel.Optimal);
        Known(check, Chunked(bigRaw,
                new[] { 1, 7, 4, 6, 3, 2, 7, 4, 5, 6 }),
            true,
            "mon2037d26: first-chunk-1 period10 >32768");
        Known(check, ChunkedRandom(bigRaw, 404, 1, 2),
            true,
            "mon2037d26: chunk sizes 1-2 >32768");
        Known(check, ChunkedRandom(bigRaw, 405, 1, 3),
            true,
            "mon2037d26: chunk sizes 1-3 >32768");

        // 3. Wide-alphabet plain (long dynamic header)
        // and binary plain, non-periodic >32768.
        byte[] wideRaw = RawDeflate(
            WidePlain(secret, 2041, 90000),
            CompressionLevel.Optimal);
        Known(check, ChunkedRandom(wideRaw, 406, 3, 11),
            true,
            "mon2037d26: wide plain non-periodic >32768");
        Known(check, ChunkedRandom(wideRaw, 407, 1, 40),
            true,
            "mon2037d26: wide plain wide chunks >32768");

        // 4. Heap cost <=32768: adversarial ordinary
        // token just under the cap, weak head, and a
        // secret token just under the cap non-periodic.
        var rng = new Random(2042);
        var rawOrd = new byte[24000];
        rng.NextBytes(rawOrd);
        rawOrd[0] = 0xEC;
        Known(check, Convert.ToBase64String(rawOrd)
                .TrimEnd('='), false,
            "mon2037d26 guard: weak-head ordinary" +
            " <=32768 kept fast");
        byte[] midRaw = RawDeflate(
            BigPlain(secret, 2043, 42000),
            CompressionLevel.Optimal);
        Known(check, ChunkedRandom(midRaw, 408, 1, 2),
            true,
            "mon2037d26: chunk sizes 1-2 <=32768");

        // 5. Guards: ordinary stored / wide pastes stay
        // kept (whole and periodic explained; the
        // non-periodic >32768 stored ordinary is the
        // fail-closed class, not asserted kept).
        byte[] storedOrd = RawDeflate(
            BinaryPlain("ordinary", 2044, 60000),
            CompressionLevel.Optimal);
        Known(check, Convert.ToBase64String(storedOrd)
                .TrimEnd('='), false,
            "mon2037d26 guard: whole stored ordinary" +
            " >32768 kept");
        Known(check, Chunked(storedOrd,
                new[] { 5, 7, 4, 6, 3 }), false,
            "mon2037d26 guard: period5 stored ordinary" +
            " >32768 kept");
        byte[] storedOrdSmall = RawDeflate(
            BinaryPlain("ordinary", 2045, 4000),
            CompressionLevel.Optimal);
        // Non-periodic stored ordinary small is the
        // strong-head unexplained fail-closed class
        // (previously kept only because unscanned);
        // whole/periodic above stay explained/kept.
        Known(check, ChunkedRandom(storedOrdSmall, 409,
                1, 9), true,
            "mon2037d26: non-periodic stored ordinary" +
            " small fail-closed bounded");
        byte[] wideOrd = RawDeflate(
            WidePlain("ordinary", 2046, 90000),
            CompressionLevel.Optimal);
        Known(check, Convert.ToBase64String(wideOrd)
                .TrimEnd('='), false,
            "mon2037d26 guard: whole wide ordinary kept");
        LogRedactor.ClearKnownSecretsForTests();
    }
}
