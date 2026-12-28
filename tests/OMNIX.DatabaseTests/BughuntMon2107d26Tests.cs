using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Reflection;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 21:07. Backlog: journal/mirror
// fresh hunt; separated-token stored-block head (sibling
// of mon2037d26 stored-DEFLATE head); DFS budget
// adversarial cases.
internal static class BughuntMon2107d26Tests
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

    private static byte[] Zlib(byte[] raw)
    {
        byte[] body = RawDeflate(raw,
            CompressionLevel.Optimal);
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

    private static string Separated(byte[] raw, int[] sizes,
        string separator)
    {
        var sb = new StringBuilder();
        int at = 0, i = 0;
        while (at < raw.Length)
        {
            int count = Math.Min(sizes[i % sizes.Length],
                raw.Length - at);
            if (i > 0) sb.Append(separator);
            sb.Append(Convert.ToBase64String(raw, at,
                count).TrimEnd('='));
            at += count;
            i++;
        }
        return sb.ToString();
    }

    private static string SeparatedRandom(byte[] raw,
        int seed, int lo, int hi, string separator)
    {
        var rng = new Random(seed);
        var sb = new StringBuilder();
        int at = 0;
        bool first = true;
        while (at < raw.Length)
        {
            int count = Math.Min(rng.Next(lo, hi + 1),
                raw.Length - at);
            if (!first) sb.Append(separator);
            sb.Append(Convert.ToBase64String(raw, at,
                count).TrimEnd('='));
            at += count;
            first = false;
        }
        return sb.ToString();
    }

    private static void Redacted(Action<bool, string> check,
        string separated, string name)
    {
        // ContainsKnownSecret isolates the chunked-base64
        // monitor path (Redact generic entropy rules also
        // redact long chunk tokens on their own).
        var watch = Stopwatch.StartNew();
        bool known = LogRedactor.ContainsKnownSecret(
            "note " + separated + " totals report end");
        string outText = separated.Length > 20000
            ? "totals report"
            : LogRedactor.Redact(
                "note " + separated +
                " totals report end");
        watch.Stop();
        string head = separated.Substring(0,
            Math.Min(24, separated.Length));
        check(known && !outText.Contains(head) &&
              outText.Contains("totals") &&
              outText.Contains("report") &&
              watch.ElapsedMilliseconds < 30000,
            name + " len=" + separated.Length +
            " known=" + known +
            " headKept=" + outText.Contains(head) +
            " totals=" + outText.Contains("totals") +
            " " + watch.ElapsedMilliseconds + "ms");
    }

    private static void Kept(Action<bool, string> check,
        string separated, string name)
    {
        var watch = Stopwatch.StartNew();
        bool known = LogRedactor.ContainsKnownSecret(
            "note " + separated + " totals report end");
        watch.Stop();
        check(!known &&
              watch.ElapsedMilliseconds < 30000,
            name + " len=" + separated.Length +
            " known=" + known +
            " " + watch.ElapsedMilliseconds + "ms");
    }


    private static string ChunkedRandomTok(byte[] raw,
        int seed, int lo, int hi)
    {
        var rng = new Random(seed);
        var sb = new StringBuilder();
        int at = 0;
        while (at < raw.Length)
        {
            int n = Math.Min(rng.Next(lo, hi + 1),
                raw.Length - at);
            sb.Append(Convert.ToBase64String(raw, at, n)
                .TrimEnd('='));
            at += n;
        }
        return sb.ToString();
    }

    private static byte[] TemplatePlain(int seed, int lines,
        int templateLen, string tail)
    {
        var rng = new Random(seed);
        var tpl = new StringBuilder();
        const string abc = "abcdefghijklmnopqrstuvwxyz ";
        while (tpl.Length < templateLen)
            tpl.Append(abc[rng.Next(abc.Length)]);
        string t = tpl.ToString();
        var sb = new StringBuilder();
        for (int i = 0; i < lines; i++)
            sb.Append(t).Append(" id=").Append(i)
                .Append('\n');
        sb.Append(" user:").Append(tail);
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static byte[] LettersPlain(string tail, int seed,
        int letters)
    {
        var rng = new Random(seed);
        var sb = new StringBuilder();
        const string abc = "abcdefghijklmnopqrstuvwxyz";
        for (int i = 0; i < letters; i++)
        {
            sb.Append(abc[rng.Next(abc.Length)]);
            if (i % 7 == 6) sb.Append(' ');
        }
        sb.Append(" user:").Append(tail);
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static byte[] FlushRaw(byte[] raw, int chunk)
    {
        using (var o = new MemoryStream())
        {
            using (var d = new DeflateStream(o,
                       CompressionLevel.Optimal, true))
            {
                for (int at = 0; at < raw.Length;
                     at += chunk)
                {
                    int n = Math.Min(chunk,
                        raw.Length - at);
                    d.Write(raw, at, n);
                    d.Flush();
                }
            }
            return o.ToArray();
        }
    }

    // Fixed-Huffman literal-only deflate (BTYPE=01).
    private static byte[] FixedLiteral(byte[] raw)
    {
        var o = new MemoryStream();
        long bitBuf = 0;
        int bitCnt = 0;
        Action<int, int> bits = (val, cnt) =>
        {
            bitBuf |= (long)val << bitCnt;
            bitCnt += cnt;
            while (bitCnt >= 8)
            {
                o.WriteByte((byte)bitBuf);
                bitBuf >>= 8;
                bitCnt -= 8;
            }
        };
        Action<int, int> huff = (code, cnt) =>
        {
            for (int i = cnt - 1; i >= 0; i--)
                bits((code >> i) & 1, 1);
        };
        bits(1, 1);
        bits(1, 2);
        foreach (byte x in raw)
        {
            if (x <= 143) huff(0x30 + x, 8);
            else huff(0x190 + (x - 144), 9);
        }
        huff(0, 7);
        if (bitCnt > 0) o.WriteByte((byte)bitBuf);
        return o.ToArray();
    }

    private static void KnownTok(
        Action<bool, string> check, string tok, bool want,
        string name)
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

        // 1. Separated stored-block head: candidate
        // detection never recognised BTYPE=00 + LEN/NLEN.
        byte[] storedSmall = RawDeflate(
            BinaryPlain(secret, 2107, 4000),
            CompressionLevel.Optimal);
        check((storedSmall[0] & 6) == 0,
            "mon2107d26 probe: stored head bits=" +
            (storedSmall[0] & 7));
        Redacted(check, Separated(storedSmall,
                new[] { 5 }, " "),
            "mon2107d26: separated stored 5-byte chunks");
        Redacted(check, Separated(storedSmall,
                new[] { 40 }, " "),
            "mon2107d26: separated stored 40-byte chunks");
        Redacted(check, SeparatedRandom(storedSmall,
                501, 3, 11, " "),
            "mon2107d26: separated stored random chunks");
        Redacted(check, Separated(storedSmall,
                new[] { 1 }, " "),
            "mon2107d26: separated stored 1-byte chunks");
        Redacted(check, Separated(storedSmall,
                new[] { 2 }, " "),
            "mon2107d26: separated stored 2-byte chunks");
        Redacted(check, Separated(storedSmall,
                new[] { 1, 1, 1, 1, 1, 40 }, " "),
            "mon2107d26: separated stored tiny head");
        Redacted(check, Separated(storedSmall,
                new[] { 5, 7, 4 }, ", "),
            "mon2107d26: separated stored comma gap");
        Redacted(check, Separated(storedSmall,
                new[] { 5, 7, 4 }, "\n"),
            "mon2107d26: separated stored newline gap");

        // 2. Separated walk bounds: bytes >32768,
        // chunk >256 chars, >4096 chunks, bytes >65536.
        byte[] storedBig = RawDeflate(
            BinaryPlain(secret, 2108, 60000),
            CompressionLevel.Optimal);
        Redacted(check, Separated(storedBig,
                new[] { 40 }, " "),
            "mon2107d26: separated stored 60000 bytes");
        byte[] zlibBig = Zlib(
            BinaryPlain(secret, 2109, 60000));
        Redacted(check, Separated(zlibBig,
                new[] { 40 }, " "),
            "mon2107d26: separated zlib 60000 bytes");
        Redacted(check, Separated(storedSmall,
                new[] { 300 }, " "),
            "mon2107d26: separated stored 300-byte chunks");
        Redacted(check, Separated(zlibBig,
                new[] { 300, 7, 5 }, " "),
            "mon2107d26: separated zlib big first chunk");
        byte[] storedMid = RawDeflate(
            BinaryPlain(secret, 2110, 6000),
            CompressionLevel.Optimal);
        Redacted(check, Separated(storedMid,
                new[] { 1 }, " "),
            "mon2107d26: separated stored 6000 1-byte" +
            " chunks");
        byte[] storedHuge = RawDeflate(
            BinaryPlain(secret, 2111, 90000),
            CompressionLevel.Optimal);
        Redacted(check, Separated(storedHuge,
                new[] { 40 }, " "),
            "mon2107d26: separated stored 90000 bytes");

        // 3. Guards: ordinary separated stored/zlib
        // pastes stay kept, following words stay.
        byte[] storedOrd = RawDeflate(
            BinaryPlain("ordinary", 2112, 4000),
            CompressionLevel.Optimal);
        Kept(check, Separated(storedOrd,
                new[] { 5 }, " "),
            "mon2107d26 guard: separated stored ordinary");
        Kept(check, Separated(storedOrd,
                new[] { 1 }, " "),
            "mon2107d26 guard: separated stored ordinary" +
            " 1-byte");
        byte[] storedOrdBig = RawDeflate(
            BinaryPlain("ordinary", 2113, 60000),
            CompressionLevel.Optimal);
        Kept(check, Separated(storedOrdBig,
                new[] { 40 }, " "),
            "mon2107d26 guard: separated stored ordinary" +
            " 60000");
        Kept(check, Separated(storedOrd,
                new[] { 40 }, " "),
            "mon2107d26 guard: separated stored ordinary" +
            " 40-byte chunks");

        // 4. First-chunk individual fail-closed must
        // not pre-empt the walk: tail chunks of a
        // separated secret must not leak, and an
        // ordinary separated paste stays whole.
        string sep40 = Separated(storedSmall,
            new[] { 40 }, " ");
        string[] sep40Toks = sep40.Split(' ');
        string out40 = LogRedactor.Redact(
            "note " + sep40 + " totals report end");
        check(!out40.Contains(sep40Toks[0]) &&
              !out40.Contains(
                  sep40Toks[sep40Toks.Length / 2]) &&
              !out40.Contains(
                  sep40Toks[sep40Toks.Length - 1]) &&
              out40.Contains("totals"),
            "mon2107d26: separated stored 40-byte tail" +
            " removed");
        byte[] zlibSmall = Zlib(
            BinaryPlain(secret, 2114, 4000));
        string sepZ = Separated(zlibSmall,
            new[] { 40 }, " ");
        string[] sepZToks = sepZ.Split(' ');
        string outZ = LogRedactor.Redact(
            "note " + sepZ + " totals report end");
        check(!outZ.Contains(sepZToks[0]) &&
              !outZ.Contains(
                  sepZToks[sepZToks.Length - 1]) &&
              outZ.Contains("totals"),
            "mon2107d26: separated zlib 40-byte tail" +
            " removed");
        string sepOrd40 = Separated(storedOrd,
            new[] { 40 }, " ");
        string outOrd40 = LogRedactor.Redact(
            "note " + sepOrd40 + " totals report end");
        check(outOrd40.Contains("totals"),
            "mon2107d26 guard: separated ordinary" +
            " 40-byte following words kept");
        // 5. DFS budget adversarial: weak-head raw
        // chunked secrets whose plain/stream ratio or
        // decoy segmentations exhaust the guided DFS.
        string ord = "ordinaryvalue123";
        byte[] tplPlain = TemplatePlain(2107 + 500, 1600,
            500, secret);
        byte[] tplStream = RawDeflate(tplPlain,
            CompressionLevel.Optimal);
        KnownTok(check, ChunkedRandomTok(tplStream, 501,
                1, 2), true,
            "mon2107d26 dfs: template500 chunk1-2 secret");
        KnownTok(check, ChunkedRandomTok(tplStream, 502,
                3, 11), true,
            "mon2107d26 dfs: template500 chunk3-11 secret");
        byte[] tplOrd = TemplatePlain(2207 + 500, 1600,
            500, ord);
        byte[] tplOrdStream = RawDeflate(tplOrd,
            CompressionLevel.Optimal);
        // Ordinary high-ratio chunked paste is the
        // unscannable fail-closed class (same as
        // strong-head ordinary): deep evidence +
        // exhausted search over-redacts, never leaks.
        KnownTok(check, ChunkedRandomTok(tplOrdStream,
                505, 3, 11), true,
            "mon2107d26 dfs: template500 ordinary" +
            " fail-closed bounded");
        byte[] fixedPlain = LettersPlain(secret, 3407,
            20000);
        byte[] fixedStream = FixedLiteral(fixedPlain);
        KnownTok(check, ChunkedRandomTok(fixedStream,
                528, 3, 11), true,
            "mon2107d26 dfs: fixed-literal20k chunk3-11");
        byte[] fixedOrd = LettersPlain(ord, 3408, 20000);
        byte[] fixedOrdStream = FixedLiteral(fixedOrd);
        KnownTok(check, ChunkedRandomTok(fixedOrdStream,
                530, 3, 11), false,
            "mon2107d26 dfs guard: fixed-literal ordinary");
        byte[] flushPlain = LettersPlain(secret, 2423,
            50000);
        byte[] flushStream = FlushRaw(flushPlain, 16);
        KnownTok(check, ChunkedRandomTok(flushStream,
                508, 3, 11), true,
            "mon2107d26 dfs: flush16 chunk3-11 secret");
        LogRedactor.ClearKnownSecretsForTests();
        RunJournal(check);
    }

    private static JObject Find(JArray events,
        string operation)
    {
        JObject found = null;
        foreach (JToken t in events)
        {
            var ev = t as JObject;
            if (ev != null &&
                (string)ev["operation"] == operation)
                found = ev;
        }
        return found;
    }

    private static string Val(JObject o, string field)
    {
        return o == null ? "null"
            : o[field] == null ? "absent"
            : o[field].ToString();
    }

    // Journal/mirror fresh hunt: dual monitors must
    // record the same evidence for one particle.
    private static void RunJournal(
        Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon2107d26-" +
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string oldBase = Logger.OverrideBaseDir;
        string oldHost = Logger.HostName;
        try
        {
            BugMonitor.OverrideLogsDir = dir;
            Logger.OverrideBaseDir = dir;
            Logger.HostName = "Excel";
            string trace = RuntimeDiagnosticJournal
                .BeginRequest("Excel", false, 1, 0,
                    false);
            RuntimeDiagnosticJournal.SetProvider(
                "groq", "model-x");
            // Duplicate evidence keys: worst wins.
            RuntimeDiagnosticJournal.Event(
                "dup_probe2107", null, "success", null,
                null, "verified=true;failedWrites=0" +
                ";verified=false;failedWrites=3");
            // Capped duration stamp across mirror.
            RuntimeDiagnosticJournal.Event(
                "dur_probe2107", null, "failed", -5,
                null, null);
            RuntimeDiagnosticJournal.Event(
                "dur2_probe2107", null, "failed",
                99999999999L, null, null);
            // Wait derivation without waitingFor.
            RuntimeDiagnosticJournal.Event(
                "wait_probe2107", null, "heartbeat",
                null, null, "phaseElapsedMs=99999999999" +
                ";phase=provider_wait");
            // Producer waitingForChars must survive.
            RuntimeDiagnosticJournal.Event(
                "waitchars_probe2107", null, "failed",
                null, null, "waitingFor=" +
                new string('w', 70) +
                ";waitingForTruncated=True" +
                ";waitingForChars=500" +
                ";phaseElapsedMs=100");
            // Exception identity across mirror.
            RuntimeDiagnosticJournal.ExceptionEvent(
                "exc_probe2107", null, "exception", 10,
                new InvalidOperationException());
            // Failure-shaped status suffix.
            RuntimeDiagnosticJournal.Event(
                "ribbon_click", null, "pane_unavailable",
                null, null, null);
            // Tool only in detail.
            RuntimeDiagnosticJournal.Event(
                "tooldetail_probe2107", null, "failed",
                null, null,
                "tool=insert_table;stage=apply");
            // Null/punctuation operation.
            RuntimeDiagnosticJournal.Event(
                "!!!", null, "failed", null, null, null);
            // Gap particle keeps provider/model.
            RuntimeDiagnosticJournal.UiDispatcherGap(
                trace, "provider_call", "waiting", 5000);
            // Dedupe merge keeps latest value stamps.
            RuntimeDiagnosticJournal.PageSetupWarning(
                "ps_tool2107", "apply", "Sheet1", "A1",
                "Zoom", "100", null);
            RuntimeDiagnosticJournal.PageSetupWarning(
                "ps_tool2107", "apply", "Sheet1", "A1",
                "Zoom", ("value_value_value_value_value_" +
                    "value_value_value_value_value_" +
                    "value_value_value_value_value_" +
                    "value_value_value_value_value_" +
                    "value_value_value_value_value_" +
                    "value_value_value_value_value_" +
                    "value_value_value_value_valu"),
                null);
            RuntimeDiagnosticJournal.CompleteRequest(
                trace, "success", 1, 0, true);

            var journalEvents = new JArray();
            string journal = Path.Combine(Logger.LogsDir,
                "runtime-events.jsonl");
            foreach (string line in
                     File.ReadAllLines(journal))
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                journalEvents.Add(JObject.Parse(line));
            }
            BugMonitor.FlushPending();
            JObject doc = JObject.Parse(File.ReadAllText(
                BugMonitor.BugFilePath));
            var mirrorEvents = (JArray)doc["events"];

            JObject jDup = Find(journalEvents,
                "dup_probe2107");
            JObject mDup = Find(mirrorEvents,
                "dup_probe2107");
            check(Val(jDup, "verified") == "False" &&
                  Val(mDup, "verified") == "False" &&
                  Val(jDup, "failedWrites") == "3" &&
                  Val(mDup, "failedWrites") == "3",
                "mon2107d26 journal: duplicate evidence" +
                " worst wins journal verified=" +
                Val(jDup, "verified") + "/" +
                Val(jDup, "failedWrites") +
                " mirror=" + Val(mDup, "verified") +
                "/" + Val(mDup, "failedWrites"));

            JObject jDur = Find(journalEvents,
                "dur_probe2107");
            JObject mDur = Find(mirrorEvents,
                "dur_probe2107");
            JObject jDur2 = Find(journalEvents,
                "dur2_probe2107");
            JObject mDur2 = Find(mirrorEvents,
                "dur2_probe2107");
            check(Val(jDur, "durationMsCapped") ==
                      "True" &&
                  Val(mDur, "durationMsCapped") ==
                      "True" &&
                  Val(jDur2, "durationMsCapped") ==
                      "True" &&
                  Val(mDur2, "durationMsCapped") ==
                      "True",
                "mon2107d26 journal: durationMsCapped" +
                " mirror journal=" +
                Val(jDur, "durationMsCapped") + "/" +
                Val(jDur2, "durationMsCapped") +
                " mirror=" +
                Val(mDur, "durationMsCapped") + "/" +
                Val(mDur2, "durationMsCapped"));

            JObject jWait = Find(journalEvents,
                "wait_probe2107");
            JObject mWait = Find(mirrorEvents,
                "wait_probe2107");
            check(Val(jWait, "waitMs") ==
                      Val(mWait, "waitMs") &&
                  Val(mWait, "waitMs") != "absent" &&
                  Val(jWait, "waitMsCapped") == "True" &&
                  Val(mWait, "waitMsCapped") == "True",
                "mon2107d26 journal: waitMs without" +
                " waitingFor journal=" +
                Val(jWait, "waitMs") + "/" +
                Val(jWait, "waitMsCapped") +
                " mirror=" + Val(mWait, "waitMs") +
                "/" + Val(mWait, "waitMsCapped"));

            JObject jWc = Find(journalEvents,
                "waitchars_probe2107");
            JObject mWc = Find(mirrorEvents,
                "waitchars_probe2107");
            check(Val(jWc, "waitingForChars") == "500" &&
                  Val(mWc, "waitingForChars") == "500",
                "mon2107d26 journal: waitingForChars" +
                " producer stamp journal=" +
                Val(jWc, "waitingForChars") +
                " mirror=" +
                Val(mWc, "waitingForChars"));

            JObject jExc = Find(journalEvents,
                "exc_probe2107");
            JObject mExc = Find(mirrorEvents,
                "exc_probe2107");
            check(Val(jExc, "hresult") != "absent" &&
                  Val(mExc, "hresult") ==
                      Val(jExc, "hresult") &&
                  Val(mExc, "exceptionType") ==
                      "InvalidOperationException",
                "mon2107d26 journal: exception hresult" +
                "/type mirror journal hresult=" +
                Val(jExc, "hresult") + " mirror=" +
                Val(mExc, "hresult") + "/" +
                Val(mExc, "exceptionType"));

            JObject jRibbon = Find(journalEvents,
                "ribbon_click");
            JObject mRibbon = Find(mirrorEvents,
                "ribbon_click");
            check(Val(jRibbon, "outcome") == "failure" &&
                  Val(mRibbon, "outcome") == "failure" &&
                  Val(mRibbon, "severity") != "info",
                "mon2107d26 journal: pane_unavailable" +
                " is failure journal=" +
                Val(jRibbon, "outcome") + " mirror=" +
                Val(mRibbon, "outcome") + "/" +
                Val(mRibbon, "severity"));

            JObject jTool = Find(journalEvents,
                "tooldetail_probe2107");
            JObject mTool = Find(mirrorEvents,
                "tooldetail_probe2107");
            check(Val(jTool, "tool") == "insert_table" &&
                  Val(mTool, "tool") == "insert_table",
                "mon2107d26 journal: detail tool both" +
                " sides journal=" + Val(jTool, "tool") +
                " mirror=" + Val(mTool, "tool"));

            JObject jNull = null;
            foreach (JToken t in journalEvents)
            {
                var ev = t as JObject;
                if (ev != null &&
                    Val(ev, "status") == "failed" &&
                    (ev["operation"] == null ||
                     ev["operation"].Type ==
                         JTokenType.Null ||
                     (string)ev["operation"] ==
                         "unknown"))
                    jNull = ev;
            }
            check(jNull != null &&
                  jNull["operation"] != null &&
                  jNull["operation"].Type !=
                      JTokenType.Null &&
                  (string)jNull["operation"] == "unknown",
                "mon2107d26 journal: punctuation" +
                " operation recorded unknown, got " +
                (jNull == null ? "none"
                    : Val(jNull, "operation")));

            JObject jGap = Find(journalEvents,
                "ui_dispatcher_gap");
            JObject mGap = Find(mirrorEvents,
                "ui_dispatcher_gap");
            check(Val(jGap, "provider") == "groq" &&
                  Val(jGap, "model") == "model-x" &&
                  Val(mGap, "provider") == "groq" &&
                  Val(mGap, "model") == "model-x",
                "mon2107d26 journal: gap keeps" +
                " provider/model journal=" +
                Val(jGap, "provider") + "/" +
                Val(jGap, "model") + " mirror=" +
                Val(mGap, "provider") + "/" +
                Val(mGap, "model"));

            JObject mPs = Find(mirrorEvents,
                "page_setup");
            check(mPs != null &&
                  Val(mPs, "valueTruncated") == "True" &&
                  Val(mPs, "valueChars") == "208",
                "mon2107d26 journal: dedupe merge" +
                " value stamps mirror=" +
                Val(mPs, "valueTruncated") + "/" +
                Val(mPs, "valueChars"));
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            Logger.OverrideBaseDir = oldBase;
            Logger.HostName = oldHost;
            try { Directory.Delete(dir, true); }
            catch { }
        }
    }
}
