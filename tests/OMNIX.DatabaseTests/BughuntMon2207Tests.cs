using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-23 22:07 (base f0fbbcd): backlog (no-data
// audit areas, journal seq write order, _lastCompleted after
// abandon, monotonic freeze after future jump, byte rotation
// cadence, RecentErrors meta consumer, recovery accounting
// durability, valid >32MB doc, redaction tails) plus new layer
// (dead omitted-translations finding, missing/unparsed skill
// packs, dead version check, failed=0 lifecycle, scanComplete
// generation hole, rotation failure/audit, export refresh).
internal static class BughuntMon2207Tests
{
    private static string FreshDir()
    {
        string root = Path.Combine(Path.GetTempPath(),
            "omnix-mon2207-" + Guid.NewGuid().ToString("N"));
        string logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(logs);
        Logger.OverrideBaseDir = root;
        BugMonitor.OverrideLogsDir = logs;
        Logger.HostName = "Excel";
        Logger.OfficeVersion = "16.0";
        return logs;
    }

    private static JObject Doc()
    {
        BugMonitor.FlushPending();
        return JObject.Parse(File.ReadAllText(BugMonitor.BugFilePath));
    }

    private static bool Has(List<JObject> findings, string checkId)
    {
        foreach (JObject f in findings)
            if ((string)f["checkId"] == checkId) return true;
        return false;
    }

    private static JObject FindEvent(JObject doc, string operation)
    {
        JObject found = null;
        foreach (JToken token in (JArray)doc["events"])
        {
            var ev = token as JObject;
            if (ev != null && (string)ev["operation"] == operation)
                found = ev;
        }
        return found;
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Monotonic clock: future jump clamped to stopwatch
        // estimate, backwards step advances, sustained divergence
        // re-anchors.
        FreshDir();
        DateTime wall = DateTime.UtcNow;
        long sw = Stopwatch.GetTimestamp();
        DateTime a0 = BugMonitor.ClampMonotonicUtc(wall, sw);
        DateTime a1 = BugMonitor.ClampMonotonicUtc(
            wall.AddHours(2), sw + Stopwatch.Frequency);
        DateTime a2 = BugMonitor.ClampMonotonicUtc(
            wall.AddHours(-2), sw + 2 * Stopwatch.Frequency);
        check(a0 == wall && a1 < wall.AddMinutes(5) &&
              a2 >= a1 && a2 < wall.AddMinutes(5),
            "mon2207: future jump does not freeze monotonic clock");
        BugMonitor.ClampMonotonicUtc(wall.AddHours(2),
            sw + 901 * Stopwatch.Frequency);
        DateTime a3 = BugMonitor.ClampMonotonicUtc(
            wall.AddHours(2),
            sw + 1802 * Stopwatch.Frequency);
        check(a3 == wall.AddHours(2),
            "mon2207: sustained divergence re-anchors clock");

        // 2. Future document floor does not freeze new events.
        string dir2 = FreshDir();
        var seedDoc = new JObject
        {
            ["schema"] = 1,
            ["events"] = new JArray(new JObject
            {
                ["severity"] = "error",
                ["category"] = "tool",
                ["operation"] = "future_seed2207",
                ["status"] = "failed",
                ["summary"] = "seed",
                ["tsUtc"] = "2030-01-01T00:00:00.000Z",
                ["tsLocal"] = "2030-01-01T00:00:00.000+04:30",
                ["lastSeenUtc"] = "2030-01-01T00:00:00.000Z",
                ["repeatCount"] = 1,
                ["durationMs"] = 0,
                ["fingerprint"] = "future-seed-fp"
            })
        };
        File.WriteAllText(Path.Combine(dir2, BugMonitor.FileName),
            seedDoc.ToString());
        BugMonitor.RecordStructured("error", "tool", "after_future2207",
            "failed", "probe", null, 0, null, "Excel", "16.0", "t1",
            true);
        JObject ev2 = FindEvent(Doc(), "after_future2207");
        check(ev2 != null &&
              string.CompareOrdinal((string)ev2["tsUtc"],
                  "2029-01-01") < 0,
            "mon2207: future doc floor capped, new event not frozen");

        // 3. Journal seq order under concurrency (jsonl + journey).
        string dir3 = FreshDir();
        var threads = new List<Thread>();
        for (int t = 0; t < 8; t++)
        {
            int id = t;
            var thread = new Thread(delegate()
            {
                for (int i = 0; i < 40; i++)
                {
                    RuntimeDiagnosticJournal.Event(
                        "probe2207", "tool" + id, "shown", i,
                        null, "i=" + i);
                    if (i % 10 == 0)
                        RuntimeDiagnosticJournal.ChatText(
                            "user", new string('x', 4000), null);
                }
            });
            threads.Add(thread);
            thread.Start();
        }
        foreach (Thread thread in threads) thread.Join();
        bool seqOrdered = true;
        long lastSeq = -1;
        int journalLines = 0;
        foreach (string line in File.ReadAllLines(
                     Path.Combine(dir3, "runtime-events.jsonl")))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            long seq = (long)JObject.Parse(line)["seq"];
            if (seq <= lastSeq) seqOrdered = false;
            lastSeq = seq;
            journalLines++;
        }
        bool journeyOrdered = true;
        lastSeq = -1;
        foreach (string line in File.ReadAllLines(
                     Path.Combine(dir3, "runtime-journey.log")))
        {
            int at = line.IndexOf("seq=", StringComparison.Ordinal);
            if (at < 0) continue;
            int end = line.IndexOf(' ', at);
            long seq = long.Parse(line.Substring(at + 4,
                end - at - 4));
            if (seq <= lastSeq) journeyOrdered = false;
            lastSeq = seq;
        }
        check(seqOrdered && journeyOrdered && journalLines >= 320,
            "mon2207: journal seq strictly increasing in file order");

        // 4. Terminal attribution after abandon (not previous trace).
        string dir4 = FreshDir();
        RuntimeDiagnosticJournal.BeginRequest("Excel", false, 1, 0,
            false);
        string traceA = RuntimeDiagnosticJournal.CurrentTraceId;
        RuntimeDiagnosticJournal.CompleteRequest("success", 0, 0,
            true);
        RuntimeDiagnosticJournal.BeginRequest("Excel", false, 1, 0,
            false);
        string traceB = RuntimeDiagnosticJournal.CurrentTraceId;
        RuntimeDiagnosticJournal.AbandonRequest("cancelled", null);
        RuntimeDiagnosticJournal.ActivityDisplay("shown", null);
        RuntimeDiagnosticJournal.ChatText("model", "hello2207", null);
        string activityTrace = null, chatTrace = null;
        foreach (string line in File.ReadAllLines(
                     Path.Combine(dir4, "runtime-events.jsonl")))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            JObject o = JObject.Parse(line);
            if ((string)o["event"] == "activity_display")
                activityTrace = (string)o["traceId"];
            if ((string)o["event"] == "chat_text")
                chatTrace = (string)o["traceId"];
        }
        check(traceA != traceB && activityTrace == traceB &&
              chatTrace == traceB,
            "mon2207: terminal particles after abandon carry its trace");

        // 5. Audit no-data areas + dead findings.
        FreshDir();
        BugMonitorAudit.ResetForTests();
        JObject audit = BugMonitorAudit.Audit(null,
            new Dictionary<string, string>(),
            new Dictionary<string, string>(), null, null, null);
        var noData = new List<string>();
        foreach (JToken token in (JArray)audit["checksNoData"])
            noData.Add((string)token);
        check(noData.Contains("provider") &&
              noData.Contains("performance_timing") &&
              noData.Contains("localization") &&
              (string)audit["overall"] != "pass",
            "mon2207: no-data audit areas named, no clean pass");
        var fa = new Dictionary<string, string>();
        for (int i = 0; i < 25; i++) fa["k" + i] = "متن " + i;
        var i18n = new List<JObject>();
        BugMonitorAudit.AuditLocalization(fa,
            new Dictionary<string, string>(), i18n);
        bool cappedFound = false;
        foreach (JObject f in i18n)
            if ((string)f["checkId"] ==
                    "i18n.missing_translation_capped" &&
                (int)f["evidence"]["omitted"] == 5)
                cappedFound = true;
        check(cappedFound,
            "mon2207: omitted translations finding reported");
        var nullPacks = new List<JObject>();
        BugMonitorAudit.AuditSkills(
            new List<SkillPack> { null, null }, nullPacks);
        check(Has(nullPacks, "skill.no_packs_loaded"),
            "mon2207: all-null skill packs are no packs");
        var weakPacks = new List<JObject>();
        BugMonitorAudit.AuditSkills(new List<SkillPack>
        {
            new SkillPack
            {
                Id = "weak", Version = "garbage",
                Host = SkillHost.Excel, TitleEn = "Weak",
                TitleFa = "ضعیف", Triggers = new[] { "x" },
                Checks = new[] { "c" }, Examples = new[] { "e" },
                Instructions = new string('y', 300)
            }
        }, weakPacks);
        check(Has(weakPacks, "skill.missing_expected_pack") &&
              Has(weakPacks, "skill.version_unparseable"),
            "mon2207: missing probe pack + garbage version found");

        // 6. Byte-based rotation cadence + audit over-cap.
        string dir6 = FreshDir();
        string logPath = Path.Combine(dir6, "big2207.log");
        using (var stream = new FileStream(logPath, FileMode.Create))
            stream.SetLength(LogRedactor.MaxLogBytes - 1000);
        var bigBuilder = new StringBuilder();
        while (bigBuilder.Length < 65536)
            bigBuilder.Append("abcd efgh ijkl mnop ");
        string bigLine = bigBuilder.ToString() + "\n";
        for (int i = 0; i < 10; i++)
            LogFileWriter.TryAppend(logPath, bigLine);
        check(File.Exists(logPath + ".1") &&
              new FileInfo(logPath).Length <
                  LogRedactor.MaxLogBytes + 1024 * 1024,
            "mon2207: byte cadence rotates big lines near cap");
        string overPath = Path.Combine(dir6, "over2207.log");
        using (var stream = new FileStream(overPath, FileMode.Create))
            stream.SetLength(LogRedactor.MaxLogBytes + 1024);
        var diskFindings = new List<JObject>();
        BugMonitorAudit.AuditDisk(diskFindings);
        check(Has(diskFindings, "disk.log_over_cap"),
            "mon2207: audit finds log over rotation cap");

        // 7. RecentErrors meta consumer + exact totalKnown.
        string dir7 = FreshDir();
        var errors = new StringBuilder();
        for (int i = 0; i < 250; i++)
            errors.Append("{\"n\":").Append(i).Append("}\n");
        File.WriteAllText(Path.Combine(dir7, "errors.jsonl"),
            errors.ToString());
        File.WriteAllText(Path.Combine(dir7, "errors.jsonl.1"),
            "{\"n\":-1}\n{malformed2207\n");
        BugMonitor.RecordStructured("error", "tool", "recent2207",
            "failed", "probe", null, 0, null, "Excel", "16.0", "t1",
            true);
        JObject report7 = BugMonitor.BuildSendableReport();
        JObject meta7 = (JObject)report7["exportTruncation"]
            ["recentStructuredErrors"];
        check(meta7 != null && (int)meta7["included"] == 200 &&
              (int)meta7["totalKnown"] == 250 &&
              (bool)meta7["totalKnownIsFloor"] &&
              ((JArray)report7["recentStructuredErrors"]).Count ==
                  200,
            "mon2207: export consumes RecentErrors meta, exact total");

        // 8. Recovery accounting durable after export alone.
        string dir8 = FreshDir();
        File.WriteAllText(Path.Combine(dir8, BugMonitor.FileName),
            "{not json2207");
        JObject report8 = BugMonitor.BuildSendableReport();
        JObject doc8 = JObject.Parse(File.ReadAllText(
            Path.Combine(dir8, BugMonitor.FileName)));
        check((int)report8["corruptRecoveries"] >= 1 &&
              (int)doc8["corruptRecoveries"] >= 1 &&
              (bool)doc8["droppedEventsIsFloor"] &&
              (int)report8["corruptRecoveriesPending"] == 0,
            "mon2207: recovery accounting persisted by export");

        // 9. Valid oversized doc salvaged, not corrupt-recovered.
        string dir9 = FreshDir();
        var big = new StringBuilder();
        big.Append("{\"schema\":1,\"events\":[");
        string pad = new string('p', 6000);
        for (int i = 0; i < 6000; i++)
        {
            if (i > 0) big.Append(',');
            big.Append("{\"severity\":\"error\",\"category\":\"tool\",")
                .Append("\"operation\":\"seed").Append(i)
                .Append("\",\"status\":\"failed\",\"summary\":\"")
                .Append(pad)
                .Append("\",\"tsUtc\":\"2026-01-01T00:00:00.000Z\",")
                .Append("\"fingerprint\":\"fp").Append(i)
                .Append("\"}");
        }
        big.Append("]}");
        File.WriteAllText(Path.Combine(dir9, BugMonitor.FileName),
            big.ToString());
        BugMonitor.RecordStructured("error", "tool", "salvage2207",
            "failed", "probe", null, 0, null, "Excel", "16.0", "t1",
            true);
        JObject doc9 = Doc();
        check(Directory.GetFiles(dir9,
                  BugMonitor.FileName + ".corrupt-*").Length == 0 &&
              FindEvent(doc9, "seed5999") != null &&
              FindEvent(doc9, "salvage2207") != null &&
              (int)doc9["oversizedDocTrimmedEvents"] >= 1000 &&
              new FileInfo(BugMonitor.BugFilePath).Length <=
                  BugMonitor.MaxDocumentBytes,
            "mon2207: valid >32MB doc stream-salvaged with exact trim");

        // 10. Oversized future-schema doc preserved as future.
        string dir10 = FreshDir();
        var future = new StringBuilder();
        future.Append("{\"schema\":99,\"events\":[");
        for (int i = 0; i < 3; i++)
        {
            if (i > 0) future.Append(',');
            future.Append("{\"operation\":\"f").Append(i)
                .Append("\",\"summary\":\"")
                .Append(new string('q', 12 * 1024 * 1024))
                .Append("\"}");
        }
        future.Append("]}");
        File.WriteAllText(Path.Combine(dir10, BugMonitor.FileName),
            future.ToString());
        BugMonitor.RecordStructured("error", "tool", "future2207",
            "failed", "probe", null, 0, null, "Excel", "16.0", "t1",
            true);
        JObject doc10 = Doc();
        check(Directory.GetFiles(dir10,
                  BugMonitor.FileName + ".future-schema-*").Length ==
                  1 &&
              Directory.GetFiles(dir10,
                  BugMonitor.FileName + ".corrupt-*").Length == 0 &&
              (int)doc10["futureSchemaEventsPreserved"] == 3,
            "mon2207: oversized future doc preserved, exact count");

        // 11. Redaction value tails + bare base64 assignment blob.
        string tails = LogRedactor.RedactForExport(
            "client_secret=Head2207,Tail2207x " +
            "auth=Head2207;Tail2207y " +
            "password=\"Head2207\"Tail2207z " +
            "data=dXNlcjpwYXNzd29yZDIyMDc= " +
            "payload=Ab3dEf6hIjKlMnOpQrStUvWx " +
            "csrftoken=Csrf2207value token=Head2207,error_code=500 status=ok");
        check(tails.IndexOf("Head2207", StringComparison.Ordinal) < 0 &&
              tails.IndexOf("Tail2207", StringComparison.Ordinal) < 0 &&
              tails.IndexOf("dXNlcjpwYXNz", StringComparison.Ordinal) < 0 &&
              tails.IndexOf("Ab3dEf6h", StringComparison.Ordinal) < 0 &&
              tails.IndexOf("Csrf2207", StringComparison.Ordinal) < 0 &&
              tails.Contains("error_code=500") &&
              tails.Contains("status=ok"),
            "mon2207: assignment tails + base64 blob redacted, fields kept");

        // 12. failed=0 lifecycle is not a failure.
        check(!BugMonitor.ContainsRealFailure("failed=0") &&
              !BugMonitor.ContainsRealFailure("failureCount: 0") &&
              !BugMonitor.ContainsRealFailure("failures=0 done") &&
              BugMonitor.ContainsRealFailure("failed=2") &&
              BugMonitor.ContainsRealFailure("pane load failed"),
            "mon2207: zero-count failure suffix negated");
    }
}
