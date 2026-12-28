using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 07:37. Backlog: per-chunk
// compressed concatenated no-padding uneven chunks;
// separated-compressed span eating the next word;
// >4MB fail-closed pin; FormKC compatibility variants
// merging distinct identity. Fresh: URL-safe chunked
// compressed, circled byCheck key, perf guard.
internal static class BughuntMon0737d26Tests
{
    private static bool Gone(string text, string needle)
    {
        return !LogRedactor.Redact(text).Contains(needle);
    }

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

    public static void Run(Action<bool, string> check)
    {
        string secret = "Zq9X" + "w8Er7Ty6Ui5Op3As4Df";
        LogRedactor.RegisterKnownSecret(secret);
        byte[] secretRaw = Encoding.UTF8.GetBytes(secret);
        byte[] zlibWrap = Zlib(Encoding.UTF8.GetBytes(
            "user:" + secret));
        byte[] gzipRaw = Gzip(secretRaw);
        byte[] rawRaw = RawDeflate(secretRaw);

        // 1. Backlog: per-chunk compressed, concatenated,
        // no padding, uneven chunk sizes.
        string cz = ChunkedBytes(zlibWrap,
            new[] { 5, 7, 4 }, false, null);
        check(LogRedactor.ContainsKnownSecret(cz) &&
              Gone("note " + cz + " end",
                   cz.Substring(4, 12)),
            "mon0737d26: concat no-pad uneven zlib chunks");
        string cg = ChunkedBytes(gzipRaw,
            new[] { 6, 4, 5 }, false, null);
        check(LogRedactor.ContainsKnownSecret(cg) &&
              Gone("note " + cg + " end",
                   cg.Substring(4, 12)),
            "mon0737d26: concat no-pad uneven gzip chunks");
        string cr = ChunkedBytes(rawRaw,
            new[] { 5, 7 }, false, null);
        check(LogRedactor.ContainsKnownSecret(cr) &&
              Gone("note " + cr + " end",
                   cr.Substring(4, 12)),
            "mon0737d26: concat no-pad uneven raw chunks");
        string ct = ChunkedBytes(zlibWrap,
            new[] { 2, 3 }, false, null);
        check(LogRedactor.ContainsKnownSecret(ct) &&
              Gone("note " + ct + " end",
                   ct.Substring(4, 12)),
            "mon0737d26: concat no-pad tiny zlib chunks");
        // Fresh sibling: URL-safe alphabet.
        string cu = cz.Replace('+', '-').Replace('/', '_');
        check(LogRedactor.ContainsKnownSecret(cu) &&
              Gone("note " + cu + " end",
                   cu.Substring(4, 12)),
            "mon0737d26 fresh: url-safe uneven zlib chunks");
        // Guards: same shapes, non-secret payload.
        string gz = ChunkedBytes(Zlib(Encoding.UTF8
                .GetBytes("ordinary quarterly totals line")),
            new[] { 5, 7, 4 }, false, null);
        check(!LogRedactor.ContainsKnownSecret(gz),
            "mon0737d26 guard: uneven zlib non-secret known");
        string gg = ChunkedBytes(Gzip(Encoding.UTF8
                .GetBytes("ordinary quarterly totals line")),
            new[] { 6, 4, 5 }, false, null);
        check(!LogRedactor.ContainsKnownSecret(gg),
            "mon0737d26 guard: uneven gzip non-secret kept");

        // 2. Backlog: separated-compressed span must not
        // eat following ordinary words.
        string sz = ChunkedBytes(zlibWrap,
            new[] { 5, 7, 4 }, false, " ");
        string szOut = LogRedactor.Redact(
            "note " + sz + " totals report end");
        check(!szOut.Contains(sz.Substring(0, 8)) &&
              szOut.Contains("totals") &&
              szOut.Contains("report"),
            "mon0737d26: separated zlib keeps next words" +
            " out=" + szOut);
        string sg = ChunkedBytes(gzipRaw,
            new[] { 6, 4 }, true, " ");
        string sgOut = LogRedactor.Redact(
            "note " + sg + " totals report end");
        check(!sgOut.Contains(sg.Substring(0, 8)) &&
              sgOut.Contains("totals") &&
              sgOut.Contains("report"),
            "mon0737d26: separated gzip keeps next words" +
            " out=" + sgOut);
        string sr = ChunkedBytes(rawRaw,
            new[] { 5, 7 }, false, " ");
        string srOut = LogRedactor.Redact(
            "note " + sr + " totals report end");
        check(!srOut.Contains(sr.Substring(0, 8)) &&
              srOut.Contains("totals") &&
              srOut.Contains("report"),
            "mon0737d26: separated raw keeps next words" +
            " out=" + srOut);

        // 3. Backlog pin, updated mon1407d26: output
        // past the 4MB cap is streaming-scanned, so a
        // very compressible ordinary paste is kept
        // (fail-closed was the backlog flaw), in
        // bounded time.
        var watch = Stopwatch.StartNew();
        string hugeTok = Convert.ToBase64String(Zlib(
            Encoding.UTF8.GetBytes(
                new string('y', 4200000) + "ordinary")));
        bool hugeKnown =
            LogRedactor.ContainsKnownSecret(hugeTok);
        watch.Stop();
        check(!hugeKnown &&
              watch.ElapsedMilliseconds < 10000,
            "mon0737d26 pin: >4MB ordinary kept " +
            watch.ElapsedMilliseconds + "ms");

        // 4. Backlog: FormKC compatibility variants must
        // not merge distinct identity (circled/superscript/
        // roman/fraction are different symbols/numbers),
        // while width/presentation letter variants merge.
        Func<JToken, string> ident = delegate(JToken v)
        {
            return BugMonitor.AuditFindingIdentity(
                new JObject { ["id"] = v });
        };
        check(ident("\u2460") != ident("1"),
            "mon0737d26 dual: circled one is not 1");
        check(ident("x\u00b2") != ident("x2"),
            "mon0737d26 dual: superscript two is not 2");
        check(ident("\u2163") != ident("IV"),
            "mon0737d26 dual: roman numeral is not IV");
        check(ident("\u00bd") != ident("1\u20442"),
            "mon0737d26 dual: fraction is not 1/2");
        check(ident("\u24c8") != ident("(s)"),
            "mon0737d26 dual: parenthesized is not (s)");
        check(ident("\ufb01le") == ident("file"),
            "mon0737d26 dual pin: ligature fi merges");
        check(ident("\uff4f\uff50\uff45\uff4e\uff41\uff49") ==
              ident("openai"),
            "mon0737d26 dual pin: fullwidth merges");
        check(ident("\U0001d400") == ident("A"),
            "mon0737d26 dual: math-bold A merges");
        check(ident("\u00b5") == ident("\u03bc"),
            "mon0737d26 dual pin: micro sign merges");
        // Dual compare: circled checkId is a different
        // finding from the plain-digit spelling.
        Func<string, JArray> finding = delegate(string id)
        {
            return new JArray(new JObject
            {
                ["checkId"] = id,
                ["category"] = "design",
                ["severity"] = "warning",
                ["identity"] = "abc123"
            });
        };
        JObject dualCircled = BugMonitorAudit
            .CompareAuditRuns("p",
                finding("design.contrast1"), "c",
                finding("design.contrast\u2460"));
        check((int)dualCircled["disagreementCount"] >= 1,
            "mon0737d26 dual: circled checkId disagrees" +
            " disagreements=" +
            (int)dualCircled["disagreementCount"]);
        // Fresh: circled byCheck key is not the plain key.
        var aggBase = new JObject
        {
            ["findingCount"] = 1,
            ["malformedFindings"] = 0,
            ["groupCount"] = 1,
            ["byCheck"] = new JObject
            { ["design.contrast1"] = 1 },
            ["byCheckVersion"] = 2,
            ["bySeverity"] = new JObject
            { ["warning"] = 1 },
            ["digest"] = "aa",
            ["digestVersion"] = 2
        };
        var aggCircled = (JObject)aggBase.DeepClone();
        aggCircled["byCheck"] = new JObject
        { ["design.contrast\u2460"] = 1 };
        check((int)BugMonitorAudit
                  .CompareAuditAggregates("p", aggCircled,
                      "c", aggBase)
                  ["disagreementCount"] >= 1,
            "mon0737d26 fresh: circled byCheck key distinct");

        // 5. Fresh perf guard: many ordinary long tokens
        // (deflate-head shaped) stay cheap and untouched.
        var perfSb = new StringBuilder();
        for (int i = 0; i < 2000; i++)
            perfSb.Append(
                "token Ab3dEf7hJk9mNp2qRs4tUv6wXy8zA0bC2d" +
                "E4fG6hJ8kL0mN2pQ4rS6tUv8wXy0z status=ok\n");
        watch = Stopwatch.StartNew();
        string perfOut = LogRedactor.Redact(
            perfSb.ToString());
        watch.Stop();
        check(perfOut.Contains("status=ok") &&
              watch.ElapsedMilliseconds < 10000,
            "mon0737d26 perf: ordinary tokens " +
            watch.ElapsedMilliseconds + "ms len=" +
            perfSb.Length);
        LogRedactor.ClearKnownSecretsForTests();
    }
}
