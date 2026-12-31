using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-23 21:07 (base 2c8cafb): backlog (huge
// valid doc trim, corrupt/future backup export, audit honesty,
// encoded assignments, LogFileWriter counters session-only,
// RecentErrors truncation signal, FlushPending race) plus new
// layer (non-event bloat evicting all events, legacy-severity
// trim rank, summary field bloat, saturating counters, export
// recovery status, future-schema shape classification).
internal static class BughuntMon2107Tests
{
    private static string FreshDir()
    {
        string root = Path.Combine(Path.GetTempPath(),
            "omnix-mon2107-" + Guid.NewGuid().ToString("N"));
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

    private static JObject SeedEvent(string severity,
        string operation, string summary)
    {
        return new JObject
        {
            ["severity"] = severity,
            ["category"] = "tool",
            ["operation"] = operation,
            ["status"] = "failed",
            ["summary"] = summary,
            ["tsUtc"] = "2026-01-01T00:00:00.000Z",
            ["tsLocal"] = "2026-01-01T00:00:00.000+04:30",
            ["lastSeenUtc"] = "2026-01-01T00:00:00.000Z",
            ["repeatCount"] = 1,
            ["durationMs"] = 0,
            ["fingerprint"] = operation + "-fp"
        };
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. LogFileWriter counters persist cumulative, merge once.
        // Drain any unmerged session delta from earlier groups in
        // this process into a throwaway doc first: under parallel
        // shards a late async append failure otherwise merges
        // here and the exact-2 assertion flakes.
        FreshDir();
        BugMonitor.RecordStructured("info", "tool", "drain2107",
            "shown", "drain", null, 0, null, "Excel", "16.0", "t1",
            true);
        BugMonitor.FlushPending();
        string dir1 = FreshDir();
        string blocker = Path.Combine(Path.GetTempPath(),
            "omnix-mon2107-blocker-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(blocker, "not a directory");
        try
        {
            Logger.OverrideBaseDir = blocker;
            Logger.Write("ui-debug", "dropped one");
            Logger.Write("ui-debug", "dropped two");
        }
        finally
        {
            Logger.OverrideBaseDir = Path.GetDirectoryName(dir1);
        }
        BugMonitor.RecordStructured("error", "tool", "writer2107",
            "failed", "probe", null, 0, null, "Excel", "16.0", "t1",
            true);
        JObject doc1 = Doc();
        JObject report1 = BugMonitor.BuildSendableReport();
        check((long)doc1["logWriterCounters"]["appendFailures"] == 2 &&
              (long)doc1["summary"]["logWriterAppendFailures"] == 2 &&
              (long)report1["logWriterAppendFailures"] == 2 &&
              (long)report1["logWriterAppendFailuresSession"] ==
                  LogFileWriter.AppendFailureCount,
            "mon2107: log-writer counters persisted cumulative in doc+summary+report [" +
            doc1["logWriterCounters"]["appendFailures"] + "/" +
            doc1["summary"]["logWriterAppendFailures"] + "/" +
            report1["logWriterAppendFailures"] + " session=" +
            LogFileWriter.AppendFailureCount + "]");
        BugMonitor.RecordStructured("error", "tool", "writer2107b",
            "failed", "probe", null, 0, null, "Excel", "16.0", "t1",
            true);
        JObject doc1b = Doc();
        check((long)doc1b["logWriterCounters"]["appendFailures"] == 2,
            "mon2107: log-writer delta merged exactly once");

        // 2. RecentErrors truncation signal.
        string dir2 = FreshDir();
        File.WriteAllText(Path.Combine(dir2, "errors.jsonl"),
            "{\"n\":5}\n{\"n\":4}\n{malformed2107\n{\"n\":3}\n");
        File.WriteAllText(Path.Combine(dir2, "errors.jsonl.1"),
            "{\"n\":2}\n{\"n\":1}\n");
        JObject meta2;
        List<string> recent2 = Logger.RecentErrors(2, out meta2);
        check(recent2.Count == 2 &&
              (bool)meta2["truncated"] &&
              (bool)meta2["possiblyMore"] &&
              (int)meta2["generationsNotScanned"] >= 1,
            "mon2107: RecentErrors cap signalled truncated+possiblyMore");
        JObject meta2b;
        List<string> recent2b = Logger.RecentErrors(10, out meta2b);
        check(recent2b.Count == 5 &&
              (int)meta2b["malformedSkipped"] == 1 &&
              !(bool)meta2b["truncated"],
            "mon2107: RecentErrors complete read not truncated, malformed counted");
        JObject meta2c;
        Logger.RecentErrors(5000, out meta2c);
        check((bool)meta2c["maxCapped"] &&
              (int)meta2c["requestedMax"] == 5000,
            "mon2107: RecentErrors max cap signalled");

        // 3. Audit honesty: skipped areas named, no clean pass,
        //    persist/summary results reported, session run cached.
        FreshDir();
        BugMonitorAudit.ResetForTests();
        JObject audit = BugMonitorAudit.Audit(
            null, null, null, null, null, null);
        var skipped = new List<string>();
        foreach (JToken token in (JArray)audit["checksSkipped"])
            skipped.Add((string)token);
        check(skipped.Contains("localization") &&
              skipped.Contains("capability") &&
              skipped.Contains("settings") &&
              (string)audit["overall"] != "pass" &&
              audit["checksFailed"] != null &&
              (bool)audit["findingsPersisted"] &&
              (bool)audit["summaryEventRecorded"],
            "mon2107: audit skipped checks named, overall not clean pass");
        check(BugMonitorAudit.RunProactiveAudit(null) &&
              BugMonitorAudit.RunProactiveAudit(null) &&
              BugMonitorAudit.LastReport != null,
            "mon2107: proactive audit runs once, second call honest cached");

        // 4. Encoded assignments redacted, diagnostics kept.
        string encoded = LogRedactor.RedactForExport(
            "api_key%3DSECRET2107a api_key%3ASECRET2107b " +
            "api_key\\u003dSECRET2107c " +
            "api_key&quot;:&quot;SECRET2107d&quot; " +
            "\\\"api_key\\\":\\\"SECRET2107e\\\" " +
            "api_key&#61;SECRET2107f tokenCount=123");
        check(encoded.IndexOf("SECRET2107",
                  StringComparison.Ordinal) < 0 &&
              encoded.Contains("tokenCount=123"),
            "mon2107: encoded assignments redacted, diagnostics kept");

        // 5. Huge valid doc trims in one pass to cap, newest
        //    critical kept, evictions counted.
        FreshDir();
        var bulk = new JArray();
        string bigSummary = new string('x', 100000);
        for (int i = 0; i < 200; i++)
            bulk.Add(SeedEvent("info", "bulk2107_" + i, bigSummary));
        File.WriteAllText(BugMonitor.BugFilePath, new JObject
        {
            ["schema"] = 1,
            ["droppedEvents"] = 0,
            ["events"] = bulk
        }.ToString());
        long trimBefore = BugMonitor.TrimSerializationCount;
        BugMonitor.RecordStructured("error", "tool", "after_huge2107",
            "failed", "probe", null, 0, null, "Excel", "16.0", "t1",
            true);
        JObject doc5 = Doc();
        check(new FileInfo(BugMonitor.BugFilePath).Length <=
                  BugMonitor.MaxDocumentBytes &&
              FindEvent(doc5, "after_huge2107") != null &&
              (int)doc5["droppedEvents"] > 0 &&
              BugMonitor.TrimSerializationCount - trimBefore <= 2,
            "mon2107: huge valid doc trimmed to cap in one pass, critical kept");

        // 6. Non-event bloat must not evict every event.
        FreshDir();
        File.WriteAllText(BugMonitor.BugFilePath, new JObject
        {
            ["schema"] = 1,
            ["droppedEvents"] = 0,
            ["environment"] = new string('y', 20 * 1024 * 1024),
            ["events"] = new JArray
            {
                SeedEvent("error", "seed2107", "seed")
            }
        }.ToString());
        BugMonitor.RecordStructured("error", "tool", "after_bloat2107",
            "failed", "probe", null, 0, null, "Excel", "16.0", "t1",
            true);
        JObject doc6 = Doc();
        check(new FileInfo(BugMonitor.BugFilePath).Length <=
                  BugMonitor.MaxDocumentBytes &&
              FindEvent(doc6, "after_bloat2107") != null &&
              FindEvent(doc6, "seed2107") != null &&
              (int)doc6["oversizedFieldsTruncated"] >= 1,
            "mon2107: non-event bloat truncated counted, events kept");

        // 7. Future-schema backup export honesty + shape change.
        FreshDir();
        var futureEvents = new JArray();
        for (int i = 0; i < 7; i++)
            futureEvents.Add(SeedEvent("error", "future2107_" + i,
                "future"));
        File.WriteAllText(BugMonitor.BugFilePath, new JObject
        {
            ["schema"] = 2,
            ["events"] = futureEvents
        }.ToString());
        JObject report7 = BugMonitor.BuildSendableReport();
        var reasons7 = new List<string>();
        foreach (JToken token in
            (JArray)report7["exportIncompleteReasons"])
            reasons7.Add((string)token);
        // Recovery accounting is stamped during export (mon2207):
        // no longer pending, monitor doc readable, but the backup
        // itself is still outside the export.
        check(!(bool)report7["exportComplete"] &&
              reasons7.Contains("backups_not_included") &&
              !reasons7.Contains("future_schema_recovery_pending") &&
              (int)report7["futureSchemaBackupsPresent"] == 1 &&
              (int)report7["futureSchemaEventsPreserved"] == 7 &&
              (int)report7["futureSchemaRecoveriesPending"] == 0 &&
              (string)report7["monitorReadStatus"] == "ok",
            "mon2107: future backup export incomplete, recovery stamped");
        FreshDir();
        File.WriteAllText(BugMonitor.BugFilePath,
            "{\"schema\":2,\"events\":{\"shape\":\"changed\"}}");
        JObject report7b = BugMonitor.BuildSendableReport();
        check((int)report7b["futureSchemaBackupsPresent"] == 1 &&
              (int)report7b["corruptBackupsPresent"] == 0,
            "mon2107: future schema with changed shape not corrupt");

        // 8. Corrupt backup pruning counted, newest kept.
        string dir8 = FreshDir();
        for (int i = 0; i < 5; i++)
        {
            string backup = Path.Combine(dir8,
                "omnix-bugs.json.corrupt-2026010100000" + i +
                "-old" + i);
            File.WriteAllText(backup, "old");
            File.SetLastWriteTimeUtc(backup,
                new DateTime(2026, 1, 1).AddDays(i));
        }
        File.WriteAllText(BugMonitor.BugFilePath, "{corrupt2107 [[[");
        BugMonitor.RecordStructured("error", "tool", "after_prune2107",
            "failed", "probe", null, 0, null, "Excel", "16.0", "t1",
            true);
        JObject doc8 = Doc();
        JObject report8 = BugMonitor.BuildSendableReport();
        check((int)report8["corruptBackupsPresent"] == 3 &&
              (int)doc8["corruptBackupsPruned"] == 3 &&
              !(bool)report8["exportComplete"],
            "mon2107: corrupt backups pruned to 3, deletions counted");

        // 9. FlushPending drains concurrent producers honestly.
        FreshDir();
        var producer = new Thread(delegate()
        {
            for (int i = 0; i < 50; i++)
                BugMonitor.RecordStructured("info", "tool",
                    "flush2107_" + i, "shown", "probe", null, 0,
                    null, "Excel", "16.0", "t1", true);
        });
        producer.Start();
        // FlushPending holds Gate across persist; spinning it
        // without yielding starves the producer of Gate on a
        // slow runner (Monitor reacquisition is unfair) and
        // livelocks the shard until the job timeout. Yield
        // between flushes and bound the wait.
        var flushDeadline = DateTime.UtcNow.AddSeconds(60);
        while (producer.IsAlive &&
               DateTime.UtcNow < flushDeadline)
        {
            BugMonitor.FlushPending();
            Thread.Sleep(5);
        }
        bool producerDone = producer.Join(60000);
        bool flushed9 = BugMonitor.FlushPending();
        JObject doc9 = Doc();
        int flushCount = 0;
        foreach (JToken token in (JArray)doc9["events"])
            if (((string)token["operation"] ?? "")
                .StartsWith("flush2107_"))
                flushCount++;
        check(producerDone && flushed9 &&
              BugMonitor.PendingBatchCount == 0 &&
              flushCount == 50,
            "mon2107: flush drains concurrent info, none lost");

        // 10. Legacy-severity trim rank: fatal/"Error"/critical
        //     warning survive, oldest info evicted.
        FreshDir();
        var ranked = new JArray
        {
            SeedEvent("fatal", "fatal2107", "fatal"),
            SeedEvent("Error", "err2107", "err"),
            SeedEvent("info", "info2107", "info")
        };
        var warnCrit = SeedEvent("warning", "warncrit2107", "warn");
        warnCrit["critical"] = true;
        ranked.Add(warnCrit);
        for (int i = 0; i < 4998; i++)
            ranked.Add(SeedEvent("info", "filler2107_" + i, "f"));
        File.WriteAllText(BugMonitor.BugFilePath, new JObject
        {
            ["schema"] = 1,
            ["droppedEvents"] = 0,
            ["events"] = ranked
        }.ToString());
        BugMonitor.RecordStructured("error", "tool", "trigger2107",
            "failed", "probe", null, 0, null, "Excel", "16.0", "t1",
            true);
        JObject doc10 = Doc();
        check(FindEvent(doc10, "fatal2107") != null &&
              FindEvent(doc10, "err2107") != null &&
              FindEvent(doc10, "warncrit2107") != null &&
              FindEvent(doc10, "info2107") == null &&
              ((JArray)doc10["events"]).Count ==
                  BugMonitor.MaxEvents,
            "mon2107: trim rank normalized severity, fatal last");

        // 11. Saturating persisted counters near int.MaxValue.
        FreshDir();
        var satEvents = new JArray();
        for (int i = 0; i < 5001; i++)
            satEvents.Add(SeedEvent("info", "sat2107_" + i, "s"));
        File.WriteAllText(BugMonitor.BugFilePath, new JObject
        {
            ["schema"] = 1,
            ["droppedEvents"] = int.MaxValue - 1,
            ["droppedByReason"] = new JObject
            {
                ["event_cap"] = int.MaxValue - 1
            },
            ["events"] = satEvents
        }.ToString());
        BugMonitor.RecordStructured("error", "tool", "sat_trigger2107",
            "failed", "probe", null, 0, null, "Excel", "16.0", "t1",
            true);
        JObject doc11 = Doc();
        check((int)doc11["droppedEvents"] == int.MaxValue &&
              (int)doc11["droppedByReason"]["event_cap"] ==
                  int.MaxValue,
            "mon2107: dropped counters saturate, never wrap negative");

        // 12. Summary copied-field bloat bounded.
        FreshDir();
        var bloated = SeedEvent("error", "bloated2107", "boom");
        bloated["target"] = new string('z', 1024 * 1024);
        File.WriteAllText(BugMonitor.BugFilePath, new JObject
        {
            ["schema"] = 1,
            ["droppedEvents"] = 0,
            ["events"] = new JArray { bloated }
        }.ToString());
        BugMonitor.RecordStructured("info", "tool", "after_bloated2107",
            "shown", "probe", null, 0, null, "Excel", "16.0", "t1",
            true);
        JObject doc12 = Doc();
        JObject lastFailure = (JObject)doc12["summary"]["lastFailure"];
        check(lastFailure != null &&
              lastFailure["target"] is JObject &&
              (string)lastFailure["target"]["truncatedField"] ==
                  "target",
            "mon2107: summary copied fields bounded, not cloned whole");

        // 13. Encoded name / XML / plural / bearer%20 forms.
        string forms = LogRedactor.RedactForExport(
            "api%5Fkey=SECRET2107g <password>SECRET2107h</password> " +
            "api_keys=SECRET2107i secretValue=SECRET2107j " +
            "bearer%20SECRET2107k master_key=SECRET2107l " +
            "sid=SECRET2107m tokenCount=123 secretary=Ali");
        check(forms.IndexOf("SECRET2107",
                  StringComparison.Ordinal) < 0 &&
              forms.Contains("tokenCount=123") &&
              forms.Contains("secretary=Ali"),
            "mon2107: encoded-name/XML/plural/bearer forms redacted");

        // 14. Registered secret transformed forms redacted.
        LogRedactor.ClearKnownSecretsForTests();
        string known = "KnownSecret2107xyz";
        LogRedactor.RegisterKnownSecret(known);
        string b64 = Convert.ToBase64String(
            System.Text.Encoding.UTF8.GetBytes(known));
        string hex = "";
        foreach (byte b in System.Text.Encoding.UTF8.GetBytes(known))
            hex += b.ToString("x2");
        string transformed = LogRedactor.RedactForExport(
            "a=" + b64 + " b=" + hex);
        LogRedactor.ClearKnownSecretsForTests();
        check(transformed.IndexOf(b64, StringComparison.Ordinal) < 0 &&
              transformed.IndexOf(hex, StringComparison.Ordinal) < 0,
            "mon2107: known secret base64/hex forms redacted");

        // 15. Audit findings dropped before persist not success.
        FreshDir();
        int dropped15;
        bool ok15 = BugMonitor.RecordAuditFindings(
            new List<JObject> { null }, "Excel", "16.0",
            out dropped15);
        check(!ok15 && dropped15 == 1,
            "mon2107: all-dropped audit findings return false counted");

        // 16. RecentErrors missing generation + scanComplete.
        string dir16 = FreshDir();
        File.WriteAllText(Path.Combine(dir16, "errors.jsonl.1"),
            "{\"n\":1}\n");
        JObject meta16;
        List<string> recent16 = Logger.RecentErrors(10, out meta16);
        check(recent16.Count == 1 &&
              (int)meta16["missingGenerations"] == 1 &&
              !(bool)meta16["scanComplete"] &&
              (bool)meta16["truncated"],
            "mon2107: RecentErrors missing generation flagged");
    }
}
