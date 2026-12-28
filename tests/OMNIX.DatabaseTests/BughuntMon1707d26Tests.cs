using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 17:07. Backlog: raw-deflate
// weak-head chunked >1048576 skipped pattern verdict;
// StampTruncation raw-length basis wrong when redaction
// lengthens/shrinks; inner-exception 500 cap silent;
// audit title/hint 300 caps silent; journal side missing
// the new truncation/cap particles (dual disagreement).
internal static class BughuntMon1707d26Tests
{
    private static JObject Doc()
    {
        BugMonitor.FlushPending();
        return JObject.Parse(
            File.ReadAllText(BugMonitor.BugFilePath));
    }

    private static JObject Find(JObject doc, string operation)
    {
        JObject found = null;
        foreach (JToken t in (JArray)doc["events"])
        {
            var ev = t as JObject;
            if (ev != null &&
                (string)ev["operation"] == operation)
                found = ev;
        }
        return found;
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

    public static void Run(Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1707d26-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            BugMonitor.OverrideLogsDir = dir;
            Logger.HostName = "Excel";
            Logger.OfficeVersion = "16.0";

            // 1. Stamp basis: redaction LENGTHENS past the
            // cap (raw 239 <= 240, redacted > 240, stored
            // cut) but no stamp; redaction SHRINKS under
            // the cap (stored complete) but stamp claimed
            // truncation.
            string lengthen = new string('x', 230) +
                " a@b.co";
            BugMonitor.RecordStructured("warning", "agent",
                "stamp_len1707", "failed", lengthen, null,
                0, null, "Excel", "16.0", "trace1707", true);
            string shrink = new string('y', 200) +
                " password=" + new string('z', 90);
            BugMonitor.RecordStructured("warning", "agent",
                "stamp_shrink1707", "failed", shrink, null,
                0, null, "Excel", "16.0", "trace1707", true);
            JObject doc = Doc();
            JObject lenEv = Find(doc, "stamp_len1707");
            check(lenEv != null &&
                  ((string)lenEv["summary"]).EndsWith("…") &&
                  BugMonitor.SafeBool(
                      lenEv["summaryTruncated"]) &&
                  BugMonitor.SafeInt(
                      lenEv["summaryChars"], 0) > 240,
                "mon1707d26: lengthened redaction cut stamped" +
                " chars=" + (lenEv == null ? "null"
                    : (lenEv["summaryChars"] ?? "absent")
                        .ToString()) +
                " redactedLen=" + LogRedactor.RedactForExport(lengthen).Length + " summaryLen=" + (lenEv == null ? -1
                    : ((string)lenEv["summary"]).Length) +
                " tail=" + (lenEv == null ? ""
                    : ((string)lenEv["summary"]).Substring(
                        Math.Max(0,
                            ((string)lenEv["summary"])
                                .Length - 30))));
            JObject shrinkEv = Find(doc, "stamp_shrink1707");
            check(shrinkEv != null &&
                  !((string)shrinkEv["summary"])
                      .EndsWith("…") &&
                  BugMonitor.SafeBool(
                      shrinkEv["summaryTruncated"]) &&
                  BugMonitor.SafeInt(
                      shrinkEv["summaryChars"], 0) == 300,
                "mon1707d26: shrunk summary stamped with" +
                " original chars, no false ellipsis");

            // 2. Inner-exception message 500 cap silent.
            var innerEx = new InvalidOperationException(
                new string('i', 900));
            var outerEx = new Exception("outer1707",
                innerEx);
            BugMonitor.RecordError("inner_op1707",
                "Inner failure", outerEx, "Excel", "16.0");
            doc = Doc();
            JObject innerEv = Find(doc, "inner_op1707");
            JArray inners = innerEv == null ? null
                : innerEv["innerExceptions"] as JArray;
            JObject inner0 = inners != null &&
                inners.Count > 0
                ? inners[0] as JObject : null;
            check(inner0 != null &&
                  BugMonitor.SafeBool(
                      inner0["messageTruncated"]) &&
                  BugMonitor.SafeInt(
                      inner0["messageChars"], 0) == 900,
                "mon1707d26: inner message truncation stamped");

            // 3. Audit title/hint 300 caps silent.
            BugMonitor.RecordAuditFinding(new JObject
            {
                ["checkId"] = "cap_check1707",
                ["category"] = "pane",
                ["severity"] = "warning",
                ["titleFa"] = new string('ف', 400),
                ["titleEn"] = new string('t', 400),
                ["fixHintFa"] = new string('ر', 400),
                ["fixHintEn"] = new string('h', 400),
                ["evidence"] = new JObject
                {
                    ["id"] = "cap1707"
                }
            }, "Excel", "16.0");
            doc = Doc();
            JObject auditEv = Find(doc, "cap_check1707");
            check(auditEv != null &&
                  BugMonitor.SafeBool(
                      auditEv["titleFaTruncated"]) &&
                  BugMonitor.SafeInt(
                      auditEv["titleEnChars"], 0) == 400 &&
                  BugMonitor.SafeBool(
                      auditEv["fixHintFaTruncated"]) &&
                  BugMonitor.SafeBool(
                      auditEv["fixHintEnTruncated"]),
                "mon1707d26: audit title/hint truncation" +
                " stamped");

            // 4. Journal side: rich evidence/detail caps
            // and duration/wait caps missing in journal
            // while BugMonitor stamps them (dual split).
            string journal = Path.Combine(Logger.LogsDir,
                "runtime-events.jsonl");
            long before = File.Exists(journal)
                ? new FileInfo(journal).Length : 0;
            RuntimeDiagnosticJournal.UserVisibleOutcome(
                "error", "visible1707", "provider_error",
                string.Concat(System.Linq.Enumerable.Repeat("word ", 400)));
            RuntimeDiagnosticJournal.Event(
                "wait_probe1707", null, "waiting",
                30L * 24 * 60 * 60 * 1000 + 5000, null,
                "waitingFor=provider;phaseElapsedMs=" +
                (30L * 24 * 60 * 60 * 1000 + 7000) +
                ";previousPhase=send;previousElapsedMs=-9");
            string tail = "";
            using (var fs = new FileStream(journal,
                       FileMode.Open, FileAccess.Read,
                       FileShare.ReadWrite))
            {
                fs.Seek(Math.Max(0, fs.Length - 2097152),
                    SeekOrigin.Begin);
                using (var reader = new StreamReader(fs))
                    tail = reader.ReadToEnd();
            }
            check(tail.Contains(
                      "\"evidenceTruncated\":true") &&
                  tail.Contains("\"evidenceChars\":2000") &&
                  tail.Contains(
                      "\"detailTruncated\":true"),
                "mon1707d26: journal rich truncation" +
                " particles emitted evT=" +
                tail.Contains("\"evidenceTruncated\"") +
                " evC=" + tail.Contains(
                    "\"evidenceChars\"") +
                " detT=" + tail.Contains(
                    "\"detailTruncated\"") +
                " marker=" + tail.Contains("visible1707"));
            check(tail.Contains(
                      "\"durationMsCapped\":true") &&
                  tail.Contains("\"waitMsCapped\":true") &&
                  tail.Contains(
                      "\"previousElapsedMsCapped\":true"),
                "mon1707d26: journal duration/wait cap" +
                " particles agree with bug monitor");

            // 5. Raw weak-head periodic chunked secret
            // past 1048576: pattern verdict was skipped
            // (fail-open false). Strong-head ordinary
            // periodic past the cap: pattern explains it,
            // must stay kept (was fail-closed true).
            string secret = "Zq9X" + "w8Er7Ty6Ui5Op3As4Df";
            LogRedactor.RegisterKnownSecret(secret);
            string rawHuge = Chunked(RawDeflate(
                Encoding.UTF8.GetBytes(BigPlain(secret,
                    1707, 1400000))),
                new[] { 5, 7, 4, 6, 3 });
            check(rawHuge.Length > 1048576,
                "mon1707d26: raw huge fixture len=" +
                rawHuge.Length);
            var watch = Stopwatch.StartNew();
            bool rawKnown =
                LogRedactor.ContainsKnownSecret(rawHuge);
            watch.Stop();
            check(rawKnown &&
                  watch.ElapsedMilliseconds < 60000,
                "mon1707d26: raw periodic chunked" +
                " >1048576 secret known=" + rawKnown +
                " " + watch.ElapsedMilliseconds + "ms");
            string ordHuge = Chunked(Zlib(
                Encoding.UTF8.GetBytes(BigPlain(
                    "ordinary", 1708, 1400000))),
                new[] { 5, 7, 4, 6, 3 });
            watch = Stopwatch.StartNew();
            bool ordKnown =
                LogRedactor.ContainsKnownSecret(ordHuge);
            watch.Stop();
            check(!ordKnown &&
                  watch.ElapsedMilliseconds < 60000,
                "mon1707d26 guard: strong periodic" +
                " ordinary >1048576 explained kept" +
                " known=" + ordKnown + " " +
                watch.ElapsedMilliseconds + "ms");
            LogRedactor.ClearKnownSecretsForTests();
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
