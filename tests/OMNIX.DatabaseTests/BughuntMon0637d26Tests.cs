using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Diagnostics;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 06:37. Backlog: dual
// BugMonitor/BugMonitorAudit disagreement hunt;
// base64 token >16384 and first-chunk <2 bytes
// uncovered; DFS budget fail-open on crafted
// near-miss/repetitive token. Fresh: ANSI/markup
// interleaved, base64 wrapper blob, case-folded,
// Persian/Arabic-digit and zlib+base64 secrets.
internal static class BughuntMon0637d26Tests
{
    private static bool Gone(string text, string needle)
    {
        return !LogRedactor.Redact(text).Contains(needle);
    }

    // Concatenated per-chunk base64, chunk byte sizes
    // cycling through sizes, alphabet alternating
    // standard/URL-safe per chunk.
    private static string Chunked(string secret, int[] sizes,
        bool padded)
    {
        byte[] raw = Encoding.UTF8.GetBytes(secret);
        var sb = new StringBuilder();
        int at = 0, i = 0;
        while (at < raw.Length)
        {
            int count = Math.Min(sizes[i % sizes.Length],
                raw.Length - at);
            string part = Convert.ToBase64String(raw, at,
                count);
            if (!padded) part = part.TrimEnd('=');
            if (i % 2 == 1)
                part = part.Replace('+', '-')
                    .Replace('/', '_');
            sb.Append(part);
            at += count;
            i++;
        }
        return sb.ToString();
    }

    private static void FreshDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0637d26-" +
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
        // 1. Backlog: mixed-alphabet padded unequal
        // chunks, token >16384 chars. First chunk is
        // large so the first-'=' segment candidate is
        // not 4; the rest are tiny padded chunks.
        var bigSb = new StringBuilder();
        for (int i = 0; i < 494; i++)
            bigSb.Append("~~??>>Ab3dEf7hJk");
        string big = bigSb.ToString(); // 7904 bytes
        LogRedactor.RegisterKnownSecret(big);
        byte[] bigRaw = Encoding.UTF8.GetBytes(big);
        var tokSb = new StringBuilder();
        tokSb.Append(Convert.ToBase64String(bigRaw, 0,
            101));
        int at = 101, ci = 0;
        int[] cyc = { 1, 2, 4 };
        while (at < bigRaw.Length)
        {
            int count = Math.Min(cyc[ci % 3],
                bigRaw.Length - at);
            string part = Convert.ToBase64String(
                bigRaw, at, count);
            if (ci % 2 == 1)
                part = part.Replace('+', '-')
                    .Replace('/', '_');
            tokSb.Append(part);
            at += count;
            ci++;
        }
        string bigTok = tokSb.ToString();
        var watch = Stopwatch.StartNew();
        bool bigKnown =
            LogRedactor.ContainsKnownSecret(bigTok);
        watch.Stop();
        check(bigTok.Length > 16384 && bigKnown &&
              Gone("paste " + bigTok + " end",
                   bigTok.Substring(0, 24)),
            "mon0637d26: mixed padded unequal >16384 len=" +
            bigTok.Length + " " +
            watch.ElapsedMilliseconds + "ms");
        LogRedactor.ClearKnownSecretsForTests();

        // 2. Backlog: first chunks <2 bytes (1-byte
        // chunks, 2 chars unpadded) in an unequal
        // mixed-alphabet sequence: the head-prefix
        // computation only tried one/two chunks, so
        // no 4-byte head was ever formed.
        var mixSb = new StringBuilder();
        for (int i = 0; i < 12; i++)
            mixSb.Append("~~??>>Ab3dEf7hJk");
        string mix = mixSb.ToString();
        LogRedactor.RegisterKnownSecret(mix);
        string tiny = Chunked(mix, new[] { 1, 1, 2 },
            false);
        check(LogRedactor.ContainsKnownSecret(tiny) &&
              Gone("paste " + tiny + " end",
                   tiny.Substring(0, 16)),
            "mon0637d26: tiny first chunks mixed unequal");
        // Padded variant: 1,1,2-byte padded chunks
        // after a large first chunk (segment != 4).
        byte[] mixRaw = Encoding.UTF8.GetBytes(mix);
        var padSb = new StringBuilder();
        padSb.Append(Convert.ToBase64String(mixRaw, 0,
            50));
        at = 50; ci = 0;
        int[] cyc2 = { 1, 1, 2 };
        while (at < mixRaw.Length)
        {
            int count = Math.Min(cyc2[ci % 3],
                mixRaw.Length - at);
            string part = Convert.ToBase64String(
                mixRaw, at, count);
            if (ci % 2 == 1)
                part = part.Replace('+', '-')
                    .Replace('/', '_');
            padSb.Append(part);
            at += count;
            ci++;
        }
        string tinyPad = padSb.ToString();
        check(LogRedactor.ContainsKnownSecret(tinyPad) &&
              Gone("paste " + tinyPad + " end",
                   tinyPad.Substring(0, 16)),
            "mon0637d26: tiny padded chunks after big first");
        LogRedactor.ClearKnownSecretsForTests();

        // 3. Backlog: DFS budget fail-open. Repetitive
        // secret 'U'*N: every chunk length decodes to
        // 'U's (sextet 21 = 010101), so the segmentation
        // search faces a combinatorial state space; the
        // true segmentation (2-byte chunks + one padded
        // chunk) must still be caught, not leaked when
        // the work budget runs out.
        // Non-repetitive tail so no exact/wrapped
        // form partially matches: only the chunked
        // segmentation search can catch this.
        var repSecretSb = new StringBuilder();
        repSecretSb.Append(new string('U', 6000));
        for (int i = 0; i < 20; i++)
            repSecretSb.Append("Ab3dEf7hJk9mNp2qRs4t");
        string rep = repSecretSb.ToString();
        LogRedactor.RegisterKnownSecret(rep);
        byte[] repRaw = Encoding.UTF8.GetBytes(rep);
        var repSb = new StringBuilder();
        // 2-byte chunks through the repetitive head,
        // one padded 1-byte chunk, then 2-byte chunks
        // to the end (true segmentation).
        int rat = 0;
        while (rat < 2400)
        {
            repSb.Append(Convert.ToBase64String(
                repRaw, rat, 2).TrimEnd('='));
            rat += 2;
        }
        repSb.Append(Convert.ToBase64String(
            repRaw, rat, 1)); // "VV==" interior padding
        rat += 1;
        while (rat < repRaw.Length)
        {
            int count = Math.Min(2, repRaw.Length - rat);
            repSb.Append(Convert.ToBase64String(
                repRaw, rat, count).TrimEnd('='));
            rat += count;
        }
        string repTok = repSb.ToString();
        watch = Stopwatch.StartNew();
        bool repKnown =
            LogRedactor.ContainsKnownSecret(repTok);
        watch.Stop();
        check(repKnown &&
              Gone("paste " + repTok + " end", "VVVVVVVV"),
            "mon0637d26: repetitive DFS budget fail-closed " +
            watch.ElapsedMilliseconds + "ms len=" +
            repTok.Length);
        // Same secret, chunked base64 of its \uXXXX
        // escape form: target ~38k bytes, segmentation
        // state space far beyond the work budget.
        var escSb = new StringBuilder();
        foreach (char c in rep)
            escSb.Append("\\u").Append(
                ((int)c).ToString("x4"));
        string escTok = Chunked(escSb.ToString(),
            new[] { 2, 2, 3 }, false);
        watch = Stopwatch.StartNew();
        bool escKnown =
            LogRedactor.ContainsKnownSecret(escTok);
        watch.Stop();
        check(escKnown &&
              Gone("paste " + escTok + " end",
                   escTok.Substring(0, 24)),
            "mon0637d26: escape-form chunked budget " +
            watch.ElapsedMilliseconds + "ms len=" +
            escTok.Length);
        LogRedactor.ClearKnownSecretsForTests();

        // 4. Backlog: unpadded mixed tiny chunks of a
        // multibyte secret: token >16384 chars AND
        // decoded form >8192 bytes (both caps leaked).
        var mbSb = new StringBuilder();
        for (int i = 0; i < 2000; i++)
            mbSb.Append("éé~?");
        string mb = mbSb.ToString(); // 8000 chars,
        // 12000 UTF-8 bytes
        LogRedactor.RegisterKnownSecret(mb);
        string mbTok = Chunked(mb, new[] { 1, 1, 2 },
            false);
        watch = Stopwatch.StartNew();
        bool mbKnown =
            LogRedactor.ContainsKnownSecret(mbTok);
        watch.Stop();
        string mbRed = LogRedactor.Redact(
            "paste " + mbTok + " end");
        check(mbTok.Length > 16384 &&
              mbKnown &&
              mbRed.Length < 100 &&
              Gone("paste " + mbTok + " end",
                   mbTok.Substring(0, 24)),
            "mon0637d26: multibyte unpadded >16384 len=" +
            mbTok.Length + " " +
            watch.ElapsedMilliseconds + "ms");
        // Separated variant: same chunks space-joined
        // (separated walk capped at 8192 bytes/chunks).
        var sepSb = new StringBuilder();
        byte[] mbRaw = Encoding.UTF8.GetBytes(mb);
        at = 0; ci = 0;
        while (at < mbRaw.Length)
        {
            int count = Math.Min(cyc2[ci % 3],
                mbRaw.Length - at);
            if (ci > 0) sepSb.Append(' ');
            sepSb.Append(Convert.ToBase64String(
                mbRaw, at, count).TrimEnd('='));
            at += count;
            ci++;
        }
        string sepTok = sepSb.ToString();
        check(Gone("paste " + sepTok + " end",
                   sepTok.Substring(0, 24)),
            "mon0637d26: multibyte separated tiny chunks");
        LogRedactor.ClearKnownSecretsForTests();

        // 4b. Backlog dual-monitor disagreement:
        // Unicode composed vs decomposed spelling of
        // the same check/category/evidence is one
        // finding, not appeared+disappeared.
        var prevFindings = new JArray(new JObject
        {
            ["checkId"] = "design.caf\u00e9",
            ["category"] = "caf\u00e9",
            ["severity"] = "warning",
            ["identity"] = "abc123"
        });
        var curFindings = new JArray(new JObject
        {
            ["checkId"] = "design.cafe\u0301",
            ["category"] = "cafe\u0301",
            ["severity"] = "warning",
            ["identity"] = "abc123"
        });
        JObject dual = BugMonitorAudit.CompareAuditRuns(
            "prev", prevFindings, "cur", curFindings);
        check((int)dual["disagreementCount"] == 0,
            "mon0637d26 dual: unicode spelling one finding" +
            " disagreements=" +
            (int)dual["disagreementCount"]);
        string idComposed = BugMonitor
            .AuditFindingIdentity(new JObject
            {
                ["provider"] = "caf\u00e9",
                ["caf\u00e9"] = "x"
            });
        string idDecomposed = BugMonitor
            .AuditFindingIdentity(new JObject
            {
                ["provider"] = "cafe\u0301",
                ["cafe\u0301"] = "x"
            });
        check(idComposed == idDecomposed,
            "mon0637d26 dual: evidence unicode identity");
        // Aggregates facet: byCheck key spelling.
        JObject aggPrev = BugMonitorAudit.AuditAggregates(
            prevFindings);
        JObject aggCur = BugMonitorAudit.AuditAggregates(
            curFindings);
        JObject aggDual = BugMonitorAudit
            .CompareAuditAggregates("prev", aggPrev,
                "cur", aggCur);
        check((int)aggDual["disagreementCount"] == 0,
            "mon0637d26 dual: aggregates unicode spelling" +
            " disagreements=" +
            (int)aggDual["disagreementCount"]);

        // 4c. Dual-monitor disagreement candidates:
        // severity punctuation, >2^53 evidence ids,
        // wrong-typed aggregate maps, audit critical
        // flag, capability category case.
        FreshDir();
        var warnFinding = new JObject
        {
            ["checkId"] = "design.contrast",
            ["category"] = "design",
            ["severity"] = "warn-ing",
            ["titleEn"] = "x",
            ["evidence"] = new JObject()
        };
        JObject cmpWarn = BugMonitorAudit
            .CompareAuditRuns("p", new JArray(), "c",
                new JArray(warnFinding));
        BugMonitor.RecordAuditFinding(warnFinding,
            "Excel", "16.0");
        var warnEvents = Events(Doc(), "design.contrast");
        check(warnEvents.Count == 1 &&
              (string)cmpWarn["disagreements"][0]
                  ["currentSeverity"] == "warning" &&
              (string)warnEvents[0]["severity"] ==
                  "warning" &&
              (string)warnEvents[0]["outcome"] ==
                  "failure",
            "mon0637d26 dual: warn-ing severity agrees");
        string idA = BugMonitor.AuditFindingIdentity(
            new JObject { ["id"] = 9007199254740992L });
        string idB = BugMonitor.AuditFindingIdentity(
            new JObject { ["id"] = 9007199254740993L });
        string idC = BugMonitor.AuditFindingIdentity(
            new JObject
            { ["id"] = "9007199254740993" });
        check(idA != idB && idB == idC,
            "mon0637d26 dual: >2^53 evidence ids distinct");
        Func<JObject> aggBase = () => new JObject
        {
            ["findingCount"] = 0,
            ["malformedFindings"] = 0,
            ["groupCount"] = 0,
            ["byCheck"] = new JObject(),
            ["byCheckVersion"] = 2,
            ["bySeverity"] = new JObject(),
            ["digest"] = "aa",
            ["digestVersion"] = 2
        };
        JObject aggBad = aggBase();
        aggBad["byCheck"] = "bogus";
        JObject aggCmp = BugMonitorAudit
            .CompareAuditAggregates("p", aggBad, "c",
                aggBase());
        check((int)aggCmp["disagreementCount"] == 1,
            "mon0637d26 dual: malformed byCheck map named" +
            " disagreements=" +
            (int)aggCmp["disagreementCount"]);
        JObject aggBadSev = aggBase();
        aggBadSev["bySeverity"] = 42;
        JObject aggCmpSev = BugMonitorAudit
            .CompareAuditAggregates("p", aggBadSev, "c",
                aggBase());
        check((int)aggCmpSev["disagreementCount"] == 1,
            "mon0637d26 dual: malformed bySeverity named");
        FreshDir();
        BugMonitor.RecordAuditFinding(new JObject
        {
            ["checkId"] = "design.contrast",
            ["category"] = "design",
            ["severity"] = "warning",
            ["titleEn"] = "x",
            ["evidence"] = new JObject()
        }, "Excel", "16.0");
        var critEvents = Events(Doc(), "design.contrast");
        check(critEvents.Count == 1 &&
              RuntimeDiagnosticJournal.IsCriticalEvent(
                  "proactive_audit", "check_failed",
                  null) &&
              BugMonitor.SafeBool(
                  critEvents[0]["critical"]),
            "mon0637d26 dual: audit warning critical both");
        FreshDir();
        BugMonitor.RecordAuditFinding(new JObject
        {
            ["checkId"] =
                "capability.missing_description",
            ["category"] = " Capability ",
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
            "mon0637d26 dual: Capability category counts");
        BugMonitor.OverrideLogsDir = null;

        // 5. Fresh hunt: new shapes for a registered
        // secret pasted bare.
        string fresh = "Zq9Xw8Er7Ty6Ui5Op3";
        LogRedactor.RegisterKnownSecret(fresh);
        // ANSI colour runs interleaved (grep --color).
        check(Gone("note Zq9Xw8\u001b[01;31m\u001b[K" +
                   "Er7Ty6Ui5Op3 end", "Zq9Xw8"),
            "mon0637d26 fresh: ANSI-interleaved secret");
        // OOXML/HTML markup run split.
        check(Gone("note Zq9Xw8</w:t><w:t>Er7Ty6Ui5Op3 end",
                   "Zq9Xw8"),
            "mon0637d26 fresh: markup-run-split secret");
        // Base64 of a wrapper containing the secret
        // (Basic-auth / docker auth blob).
        string blob = Convert.ToBase64String(
            Encoding.UTF8.GetBytes("user:" + fresh));
        check(Gone("note " + blob + " end",
                   blob.Substring(4, 12)),
            "mon0637d26 fresh: base64 wrapper blob");
        // Case-folded raw secret (URL host lowercase).
        check(Gone("note " + fresh.ToLowerInvariant() +
                   " end", fresh.ToLowerInvariant()),
            "mon0637d26 fresh: lowercased secret");
        check(Gone("note " + fresh.ToUpperInvariant() +
                   " end", fresh.ToUpperInvariant()),
            "mon0637d26 fresh: uppercased secret");
        // Persian-digit substitution (fa keyboard).
        check(Gone("note Zq\u06F9Xw\u06F8Er\u06F7Ty" +
                   "\u06F6Ui\u06F5Op\u06F3 end", "Zq"),
            "mon0637d26 fresh: Persian-digit secret");
        // Arabic-Indic digits.
        check(Gone("note Zq\u0669Xw\u0668Er\u0667Ty" +
                   "\u0666Ui\u0665Op\u0663 end", "Zq"),
            "mon0637d26 fresh: Arabic-digit secret");
        // zlib-compressed then base64 (Python zlib).
        check(Gone("note eJyLKrSMKLdwLTIPqTQLzTT1LzAGADlWBeI=" +
                   " end", "eJyLKrSM"),
            "mon0637d26 fresh: zlib+base64 secret");
        // Fresh guards (secret still registered):
        // Persian prose digits, ordinary markup and a
        // zlib blob of non-secret text stay readable.
        string fa = LogRedactor.Redact(
            "گزارش سال \u06F1\u06F4\u06F0\u06F5 آماده است");
        check(fa.Contains("\u06F1\u06F4\u06F0\u06F5"),
            "mon0637d26 guard: Persian prose digits kept");
        string html = LogRedactor.Redact(
            "<p>hello <b>world</b> again</p>");
        check(html.Contains("hello") &&
              html.Contains("world"),
            "mon0637d26 guard: ordinary markup kept");
        check(LogRedactor.Redact(
                  "note eJzLSM3JyVcozy/KSVHIQLABaecI2Q==" +
                  " end").Contains("eJzLSM3J"),
            "mon0637d26 guard: zlib non-secret kept");
        LogRedactor.ClearKnownSecretsForTests();

        // Guards: ordinary mixed-alphabet base64-ish
        // prose whose decoded head matches no form
        // stays untouched, fast.
        var proseSb = new StringBuilder();
        for (int i = 0; i < 500; i++)
            proseSb.Append("the quick brown fox jumps ");
        string prose = proseSb.ToString();
        watch = Stopwatch.StartNew();
        string cleaned = LogRedactor.Redact(
            "note " + prose + " end");
        watch.Stop();
        check(cleaned.Contains(prose.Substring(0, 32)) &&
              watch.ElapsedMilliseconds < 5000,
            "mon0637d26 guard: ordinary token preserved " +
            watch.ElapsedMilliseconds + "ms");
        // Perf guard for the removed alphabet gate:
        // many long tokens, head search per token.
        LogRedactor.RegisterKnownSecret(
            "Zq9Xw8Er7Ty6Ui5Op3As4Df6Gh8Jk0Lz2Xc4Vb6Nm");
        var manySb = new StringBuilder();
        for (int i = 0; i < 2000; i++)
            manySb.Append(
                "Ab3dEf7hJk9mNp2qRs4tUv6wXy8zA0bC2dE4fG6h" +
                "J8kL0mN2pQ4rS6tUv8wXy0z ");
        watch = Stopwatch.StartNew();
        string manyClean = LogRedactor.Redact(
            manySb.ToString());
        watch.Stop();
        check(manyClean.Length > 0 &&
              watch.ElapsedMilliseconds < 5000,
            "mon0637d26 guard: many-token perf " +
            watch.ElapsedMilliseconds + "ms len=" +
            manySb.Length);
        LogRedactor.ClearKnownSecretsForTests();
    }
}
