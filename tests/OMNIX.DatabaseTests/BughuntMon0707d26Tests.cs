using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Diagnostics;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 07:07. Backlog: raw-deflate
// secret wrapper, base32 wrapper, chunked compressed
// secret, ANSI/tag inside >128-char secret, real DFS
// budget exhaustion reproduction/pin. Fresh: unicode
// identity classes, aggregate malformations, severity/
// category folding, evidence-id exactness, caps
// fail-closed, perf on large input.
internal static class BughuntMon0707d26Tests
{
    private static bool Gone(string text, string needle)
    {
        return !LogRedactor.Redact(text).Contains(needle);
    }

    private static string Base32(byte[] raw, string alphabet)
    {
        var sb = new StringBuilder();
        int buffer = 0, bits = 0;
        foreach (byte b in raw)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                bits -= 5;
                sb.Append(alphabet[(buffer >> bits) & 31]);
            }
        }
        if (bits > 0)
            sb.Append(alphabet[(buffer << (5 - bits)) & 31]);
        while (sb.Length % 8 != 0) sb.Append('=');
        return sb.ToString();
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

    // Per-chunk base64 of raw bytes, concatenated.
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

    private static void FreshDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0707d26-" +
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        BugMonitor.OverrideLogsDir = dir;
        BugMonitor.CurrentTraceId = null;
        Logger.HostName = "Excel";
        Logger.OfficeVersion = "16.0";
    }

    private static JObject Doc()
    {
        BugMonitor.FlushPending();
        return JObject.Parse(
            File.ReadAllText(BugMonitor.BugFilePath));
    }

    private static List<JObject> Events(JObject doc,
        string operation)
    {
        var found = new List<JObject>();
        foreach (JToken token in (JArray)doc["events"])
        {
            var ev = token as JObject;
            if (ev != null && BugMonitor.SafeString(
                    ev["operation"]) == operation)
                found.Add(ev);
        }
        return found;
    }

    public static void Run(Action<bool, string> check)
    {
        string secret = "Zq9X" + "w8Er7Ty6Ui5Op3As4Df";
        LogRedactor.RegisterKnownSecret(secret);
        byte[] secretRaw = Encoding.UTF8.GetBytes(secret);

        // 1. Backlog: raw-DEFLATE (no zlib header) then
        // base64, bare and wrapper forms.
        string rawTok = Convert.ToBase64String(
            RawDeflate(secretRaw));
        check(LogRedactor.ContainsKnownSecret(rawTok) &&
              Gone("note " + rawTok + " end",
                   rawTok.Substring(2, 12)),
            "mon0707d26: raw-deflate+base64 secret");
        string rawWrapTok = Convert.ToBase64String(
            RawDeflate(Encoding.UTF8.GetBytes(
                "user:" + secret)));
        check(LogRedactor.ContainsKnownSecret(rawWrapTok) &&
              Gone("note " + rawWrapTok + " end",
                   rawWrapTok.Substring(4, 12)),
            "mon0707d26: raw-deflate wrapper secret");
        // Guard: raw-deflate of non-secret stays.
        string rawGuard = Convert.ToBase64String(
            RawDeflate(Encoding.UTF8.GetBytes(
                "ordinary log line about quarterly totals")));
        check(!LogRedactor.ContainsKnownSecret(rawGuard),
            "mon0707d26 guard: raw-deflate non-secret kept");

        // 2. Backlog: base32 wrapper (prefix shifts
        // alignment; registered base32 form is not a
        // substring). All alphabets/cases + suffix.
        const string b32Alpha =
            "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        string b32Wrap = Base32(Encoding.UTF8.GetBytes(
            "u:" + secret), b32Alpha);
        check(LogRedactor.ContainsKnownSecret(b32Wrap) &&
              Gone("note " + b32Wrap + " end",
                   b32Wrap.Substring(8, 16)),
            "mon0707d26: base32 wrapper secret");
        check(LogRedactor.ContainsKnownSecret(
                  b32Wrap.ToLowerInvariant()) &&
              Gone("note " + b32Wrap.ToLowerInvariant() +
                   " end",
                   b32Wrap.ToLowerInvariant()
                       .Substring(8, 16)),
            "mon0707d26: base32 lower wrapper secret");
        string b32hWrap = Base32(Encoding.UTF8.GetBytes(
            "usr:" + secret),
            "0123456789ABCDEFGHIJKLMNOPQRSTUV");
        check(LogRedactor.ContainsKnownSecret(b32hWrap) &&
              Gone("note " + b32hWrap + " end",
                   b32hWrap.Substring(8, 16)),
            "mon0707d26: base32hex wrapper secret");
        string crockWrap = Base32(Encoding.UTF8.GetBytes(
            "us:" + secret),
            "0123456789ABCDEFGHJKMNPQRSTVWXYZ");
        check(LogRedactor.ContainsKnownSecret(crockWrap) &&
              Gone("note " + crockWrap + " end",
                   crockWrap.Substring(8, 16)),
            "mon0707d26: crockford wrapper secret");
        // Suffix wrapper needs a secret whose length
        // is not a multiple of 3 (base64) / 5 (base32),
        // else alignment is preserved and the plain
        // form is a prefix.
        LogRedactor.ClearKnownSecretsForTests();
        string secret25 = secret + "7";
        LogRedactor.RegisterKnownSecret(secret25);
        string b32Suffix = Base32(Encoding.UTF8.GetBytes(
            secret25 + ":tail"), b32Alpha);
        check(LogRedactor.ContainsKnownSecret(b32Suffix) &&
              Gone("note " + b32Suffix + " end",
                   b32Suffix.Substring(0, 16)),
            "mon0707d26: base32 suffix-wrapper secret");
        // Fresh sibling: base64 suffix wrapper.
        string b64Suffix = Convert.ToBase64String(
            Encoding.UTF8.GetBytes(secret25 + ":tail"));
        check(LogRedactor.ContainsKnownSecret(b64Suffix) &&
              Gone("note " + b64Suffix + " end",
                   b64Suffix.Substring(0, 16)),
            "mon0707d26 fresh: base64 suffix-wrapper");
        LogRedactor.ClearKnownSecretsForTests();
        LogRedactor.RegisterKnownSecret(secret);
        // Guard: base32 of non-secret stays.
        string b32Guard = Base32(Encoding.UTF8.GetBytes(
            "ordinary quarterly totals line"), b32Alpha);
        check(LogRedactor.Redact(
                  "note " + b32Guard + " end")
                  .Contains(b32Guard.Substring(8, 16)),
            "mon0707d26 guard: base32 non-secret kept");

        // 3. Backlog: chunked compressed secret.
        byte[] zlibBytes = Zlib(Encoding.UTF8.GetBytes(
            "user:" + secret));
        string zlibTok = Convert.ToBase64String(zlibBytes);
        // Separated chunks of the compressed token.
        var sepSb = new StringBuilder();
        for (int i = 0; i < zlibTok.Length; i += 8)
        {
            if (i > 0) sepSb.Append(' ');
            sepSb.Append(zlibTok.Substring(i,
                Math.Min(8, zlibTok.Length - i)));
        }
        check(LogRedactor.ContainsKnownSecret(
                  sepSb.ToString()) &&
              Gone("note " + sepSb + " end",
                   zlibTok.Substring(0, 8)),
            "mon0707d26: zlib token space-chunked");
        // Per-chunk base64 of the compressed bytes.
        string chunkedZlib = ChunkedBytes(zlibBytes,
            new[] { 5, 7, 4 }, true, null);
        check(LogRedactor.ContainsKnownSecret(chunkedZlib) &&
              Gone("note " + chunkedZlib + " end",
                   chunkedZlib.Substring(4, 12)),
            "mon0707d26: per-chunk base64 of zlib secret");
        string chunkedZlibSep = ChunkedBytes(zlibBytes,
            new[] { 5, 7, 4 }, false, " ");
        check(LogRedactor.ContainsKnownSecret(chunkedZlibSep) &&
              Gone("note " + chunkedZlibSep + " end",
                   chunkedZlibSep.Substring(4, 12)),
            "mon0707d26: separated per-chunk zlib secret");
        byte[] gzipBytes = Gzip(secretRaw);
        string chunkedGzip = ChunkedBytes(gzipBytes,
            new[] { 6, 4 }, true, null);
        check(LogRedactor.ContainsKnownSecret(chunkedGzip) &&
              Gone("note " + chunkedGzip + " end",
                   chunkedGzip.Substring(4, 12)),
            "mon0707d26: per-chunk base64 of gzip secret");
        byte[] rawBytes = RawDeflate(secretRaw);
        string chunkedRaw = ChunkedBytes(rawBytes,
            new[] { 5, 7 }, false, " ");
        check(LogRedactor.ContainsKnownSecret(chunkedRaw) &&
              Gone("note " + chunkedRaw + " end",
                   chunkedRaw.Substring(4, 12)),
            "mon0707d26: separated per-chunk raw-deflate");

        // Fresh caps: decompressed output past the
        // 65536 cap (compressible wrapper) leaked.
        string bigPlain = new string('x', 70000) + secret;
        string bigZlibTok = Convert.ToBase64String(
            Zlib(Encoding.UTF8.GetBytes(bigPlain)));
        check(LogRedactor.ContainsKnownSecret(bigZlibTok) &&
              Gone("note " + bigZlibTok + " end",
                   bigZlibTok.Substring(4, 12)),
            "mon0707d26 fresh: zlib output past cap");
        string bigGuardTok = Convert.ToBase64String(
            Zlib(Encoding.UTF8.GetBytes(
                new string('y', 70000) +
                "ordinary totals")));
        check(!LogRedactor.ContainsKnownSecret(
                  bigGuardTok),
            "mon0707d26 guard: big zlib non-secret kept");
        LogRedactor.ClearKnownSecretsForTests();

        // 4. Backlog: ANSI/tag inside a >128-char
        // secret (split pass caps at 128).
        var longSb = new StringBuilder();
        for (int i = 0; i < 14; i++)
            longSb.Append("Zq9Xw8Er7Ty6Ui5Op3");
        string longSecret = longSb.ToString(); // 252
        LogRedactor.RegisterKnownSecret(longSecret);
        string ansiLong = longSecret.Substring(0, 100) +
            "\u001b[01;31m\u001b[K" +
            longSecret.Substring(100);
        check(LogRedactor.ContainsKnownSecret(ansiLong) &&
              Gone("note " + ansiLong + " end",
                   longSecret.Substring(60, 24)),
            "mon0707d26: ANSI inside >128 secret");
        string tagLong = longSecret.Substring(0, 100) +
            "</w:t><w:t>" + longSecret.Substring(100);
        check(LogRedactor.ContainsKnownSecret(tagLong) &&
              Gone("note " + tagLong + " end",
                   longSecret.Substring(60, 24)),
            "mon0707d26: tag inside >128 secret");
        // Tag whose quoted attribute contains '>'.
        string attrLong = longSecret.Substring(0, 100) +
            "<span title=\"a>b\">" +
            longSecret.Substring(100);
        check(LogRedactor.ContainsKnownSecret(attrLong) &&
              Gone("note " + attrLong + " end",
                   longSecret.Substring(60, 24)),
            "mon0707d26 fresh: quoted-> tag in >128 secret");
        // HTML comment interleaved.
        string commentLong = longSecret.Substring(0, 100) +
            "<!-- run 42 -->" +
            longSecret.Substring(100);
        check(LogRedactor.ContainsKnownSecret(commentLong) &&
              Gone("note " + commentLong + " end",
                   longSecret.Substring(60, 24)),
            "mon0707d26 fresh: comment in >128 secret");
        // OSC hyperlink interleaved.
        string oscLong = longSecret.Substring(0, 100) +
            "\u001b]8;;https://example.invalid\u0007" +
            longSecret.Substring(100);
        check(LogRedactor.ContainsKnownSecret(oscLong) &&
              Gone("note " + oscLong + " end",
                   longSecret.Substring(60, 24)),
            "mon0707d26 fresh: OSC link in >128 secret");
        LogRedactor.ClearKnownSecretsForTests();

        // Symbol-heavy >128 secret: stripped alnum
        // core under the long-form floor.
        var symSb = new StringBuilder();
        for (int i = 0; i < 30; i++)
            symSb.Append("!@#$%^&*()Zq9");
        string symSecret = symSb.ToString(); // 390
        LogRedactor.RegisterKnownSecret(symSecret);
        string symAnsi = symSecret.Substring(0, 195) +
            "\u001b[01;31m" + symSecret.Substring(195);
        check(LogRedactor.ContainsKnownSecret(symAnsi) &&
              Gone("note " + symAnsi + " end",
                   symSecret.Substring(150, 30)) &&
              Gone("note " + symAnsi + " end",
                   symSecret.Substring(210, 30)),
            "mon0707d26 fresh: ANSI in symbol-heavy >128");
        LogRedactor.ClearKnownSecretsForTests();

        // 5. Backlog: real DFS budget exhaustion.
        // The work budget is shared across every form
        // in the token's head bucket: with hundreds of
        // registered secrets sharing the head, an
        // alien near-miss token burns the whole budget
        // across forms. The unfinished search must
        // fail CLOSED (redact) in bounded time, never
        // leak or hang. (A single-form near-miss
        // completes and correctly stays unredacted:
        // memoized states make it cheap.)
        for (int i = 0; i < 300; i++)
            LogRedactor.RegisterKnownSecret(
                "UUUU" + new string('U', 100) +
                "Tail" + i.ToString("D4") +
                "Ab3dEf7hJk9mNp2qRs4tUv6wXy8z");
        string alien = "UUUU" + new string('U', 100) +
            "Tail9999Ab3dEf7hJk9mNp2qRs4tUv6wXy8z";
        string alienTok = ChunkedBytes(
            Encoding.UTF8.GetBytes(alien),
            new[] { 1, 2 }, false, null);
        var watch = Stopwatch.StartNew();
        bool alienKnown =
            LogRedactor.ContainsKnownSecret(alienTok);
        watch.Stop();
        check(alienKnown &&
              watch.ElapsedMilliseconds < 30000,
            "mon0707d26: DFS budget exhaustion fail-closed" +
            " " + watch.ElapsedMilliseconds + "ms len=" +
            alienTok.Length);
        LogRedactor.ClearKnownSecretsForTests();

        // Fresh: deep DFS recursion (tiny unequal
        // chunks of a long non-repetitive secret):
        // depth = chunk count; must redact, not crash
        // the host thread stack.
        var deepSb = new StringBuilder();
        var rng = new Random(42);
        const string alpha =
            "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghjkmnpqrstuvwxyz23456789";
        for (int i = 0; i < 6000; i++)
            deepSb.Append(alpha[rng.Next(alpha.Length)]);
        string deep = deepSb.ToString();
        LogRedactor.RegisterKnownSecret(deep);
        string deepTok = ChunkedBytes(
            Encoding.UTF8.GetBytes(deep),
            new[] { 1, 2 }, false, null);
        watch = Stopwatch.StartNew();
        bool deepKnown =
            LogRedactor.ContainsKnownSecret(deepTok);
        watch.Stop();
        check(deepKnown &&
              Gone("paste " + deepTok + " end",
                   deepTok.Substring(0, 24)),
            "mon0707d26 fresh: deep tiny-chunk DFS " +
            watch.ElapsedMilliseconds + "ms len=" +
            deepTok.Length);
        LogRedactor.ClearKnownSecretsForTests();

        // 6. Fresh dual-monitor: unicode identity
        // classes (fullwidth, zero-width, NBSP).
        Func<string, string, string, JArray> finding =
            delegate(string checkId, string category,
                     string severity)
            {
                return new JArray(new JObject
                {
                    ["checkId"] = checkId,
                    ["category"] = category,
                    ["severity"] = severity,
                    ["identity"] = "abc123"
                });
            };
        JObject dualFw = BugMonitorAudit.CompareAuditRuns(
            "p", finding("design.contrast", "design",
                "warning"),
            "c", finding(
                "\uFF44\uFF45\uFF53\uFF49\uFF47\uFF4E" +
                "\uFF0E\uFF43\uFF4F\uFF4E\uFF54\uFF52" +
                "\uFF41\uFF53\uFF54",
                "\uFF44\uFF45\uFF53\uFF49\uFF47\uFF4E",
                "\uFF57\uFF41\uFF52\uFF4E\uFF49\uFF4E" +
                "\uFF47"));
        check((int)dualFw["disagreementCount"] == 0,
            "mon0707d26 dual: fullwidth spelling one" +
            " finding disagreements=" +
            (int)dualFw["disagreementCount"]);
        JObject dualZw = BugMonitorAudit.CompareAuditRuns(
            "p", finding("design.contrast", "design",
                "warning"),
            "c", finding("design.contrast",
                "des\u200dign", "warn\u200cing"));
        check((int)dualZw["disagreementCount"] == 0,
            "mon0707d26 dual: zero-width spelling one" +
            " finding disagreements=" +
            (int)dualZw["disagreementCount"]);
        string idFw = BugMonitor.AuditFindingIdentity(
            new JObject { ["provider"] = "openai" });
        string idFw2 = BugMonitor.AuditFindingIdentity(
            new JObject
            {
                ["provider"] =
                    "\uFF4F\uFF50\uFF45\uFF4E\uFF41\uFF49"
            });
        check(idFw == idFw2,
            "mon0707d26 dual: fullwidth evidence identity");
        string idZw = BugMonitor.AuditFindingIdentity(
            new JObject { ["provider"] = "open\u200dai" });
        check(idFw == idZw,
            "mon0707d26 dual: zero-width evidence identity");

        // 7. Fresh: severity/category folding agree
        // between bug doc and dual monitor.
        FreshDir();
        var fwFinding = new JObject
        {
            ["checkId"] = "design.contrast",
            ["category"] = "design",
            ["severity"] =
                "\uFF57\uFF41\uFF52\uFF4E\uFF49\uFF4E\uFF47",
            ["titleEn"] = "x",
            ["evidence"] = new JObject()
        };
        BugMonitor.RecordAuditFinding(fwFinding,
            "Excel", "16.0");
        var fwEvents = Events(Doc(), "design.contrast");
        check(fwEvents.Count == 1 &&
              (string)fwEvents[0]["severity"] ==
                  "warning" &&
              (string)fwEvents[0]["outcome"] ==
                  "failure",
            "mon0707d26 dual: fullwidth severity in doc");
        FreshDir();
        BugMonitor.RecordAuditFinding(new JObject
        {
            ["checkId"] =
                "capability.missing_description",
            ["category"] = "capab\u200dility",
            ["severity"] = "warning",
            ["titleEn"] = "x",
            ["evidence"] = new JObject
            { ["id"] = "database.build" }
        }, "Excel", "16.0");
        JObject capDoc = Doc();
        check(capDoc["summary"]["byCapability"] != null &&
              BugMonitor.SafeInt(capDoc["summary"]
                  ["byCapability"]["database.build"],
                  0) == 1,
            "mon0707d26 dual: zero-width category counts");
        BugMonitor.OverrideLogsDir = null;

        // 8. Fresh: evidence-id exactness.
        Func<JToken, string> ident = delegate(JToken v)
        {
            return BugMonitor.AuditFindingIdentity(
                new JObject { ["id"] = v });
        };
        check(ident(9007199254740993L) ==
              ident("9007199254740993") &&
              ident(9007199254740993L) !=
              ident(9007199254740992L),
            "mon0707d26 dual: exact big evidence id pin");
        check(ident("1_000") == ident(1000) &&
              ident("0x3E8") == ident(1000),
            "mon0707d26 dual: grouped/radix id pin");
        check(ident(-0.0) == ident(0) &&
              ident("5.") == ident(5),
            "mon0707d26 dual: -0 / trailing-dot id pin");
        check(ident(new JArray(1, 2)) !=
              ident(new JArray(2, 1)),
            "mon0707d26 dual: array order is identity");
        // Big integer beyond long range: string vs
        // JSON number spelling of the same value.
        JObject bigIdObj = JObject.Parse(
            "{\"id\":123456789012345678901234567890}");
        check(BugMonitor.AuditFindingIdentity(bigIdObj) ==
              ident("123456789012345678901234567890"),
            "mon0707d26 dual: beyond-long evidence id");

        // 9. Fresh: aggregate malformations named,
        // never silently equal / crash.
        Func<JObject> aggBase = () => new JObject
        {
            ["findingCount"] = 1,
            ["malformedFindings"] = 0,
            ["groupCount"] = 1,
            ["byCheck"] = new JObject
            { ["design.contrast"] = 1 },
            ["byCheckVersion"] = 2,
            ["bySeverity"] = new JObject
            { ["warning"] = 1 },
            ["digest"] = "aa",
            ["digestVersion"] = 2
        };
        JObject aggFloat = aggBase();
        aggFloat["byCheck"] = new JObject
        { ["design.contrast"] = 1.5 };
        check((int)BugMonitorAudit
                  .CompareAuditAggregates("p", aggFloat,
                      "c", aggBase())
                  ["disagreementCount"] >= 1,
            "mon0707d26 dual: fractional byCheck named");
        JObject aggNeg = aggBase();
        aggNeg["findingCount"] = -1;
        check((int)BugMonitorAudit
                  .CompareAuditAggregates("p", aggNeg,
                      "c", aggBase())
                  ["disagreementCount"] >= 1,
            "mon0707d26 dual: negative findingCount named");
        JObject aggDigestType = aggBase();
        aggDigestType["digest"] = 123;
        JObject aggDigestStr = aggBase();
        aggDigestStr["digest"] = "123";
        check((int)BugMonitorAudit
                  .CompareAuditAggregates("p",
                      aggDigestType, "c", aggDigestStr)
                  ["disagreementCount"] >= 1,
            "mon0707d26 dual: numeric digest malformed");
        JObject aggFullwidth = aggBase();
        aggFullwidth["byCheck"] = new JObject
        {
            ["\uFF44\uFF45\uFF53\uFF49\uFF47\uFF4E" +
             "\uFF0E\uFF43\uFF4F\uFF4E\uFF54\uFF52" +
             "\uFF41\uFF53\uFF54"] = 1
        };
        check((int)BugMonitorAudit
                  .CompareAuditAggregates("p",
                      aggFullwidth, "c", aggBase())
                  ["disagreementCount"] == 0,
            "mon0707d26 dual: fullwidth byCheck key folds");

        // 10. Perf: large ordinary input, many tokens
        // and tags, one registered secret.
        LogRedactor.RegisterKnownSecret(secret);
        var perfSb = new StringBuilder();
        for (int i = 0; i < 4000; i++)
            perfSb.Append(
                "<p>ratio=4.52 status=ok token " +
                "Ab3dEf7hJk9mNp2qRs4tUv6wXy8zA0bC2dE4f" +
                "G6hJ8kL0mN2pQ4rS6tUv8wXy0z done</p>\n");
        watch = Stopwatch.StartNew();
        string perfOut = LogRedactor.Redact(
            perfSb.ToString());
        watch.Stop();
        check(perfOut.Contains("status=ok") &&
              watch.ElapsedMilliseconds < 10000,
            "mon0707d26 perf: large tagged input " +
            watch.ElapsedMilliseconds + "ms len=" +
            perfSb.Length);
        LogRedactor.ClearKnownSecretsForTests();
    }
}
