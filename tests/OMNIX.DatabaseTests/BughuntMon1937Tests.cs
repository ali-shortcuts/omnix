using System;
using System.IO;
using System.Threading;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-23 19:37 (base a086dab): candidates re-verified
// on this head; each check pins one root-cause fix (or an already-fixed
// candidate so it cannot regress silently).
internal static class BughuntMon1937Tests
{
    private static string FreshDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1937-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        BugMonitor.OverrideLogsDir = dir;
        Logger.HostName = "Excel";
        Logger.OfficeVersion = "16.0";
        return dir;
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

    public static void Run(Action<bool, string> check)
    {
        // 1. Negation substrings must not hide or invent failures.
        check(RuntimeDiagnosticJournal.IsFailureStatus("failover_failed") &&
              RuntimeDiagnosticJournal.IsFailureStatus("no_error_but_failed") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("not_empty") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("failover_recovered") &&
              !RuntimeDiagnosticJournal.IsFailureStatus("error_free"),
            "mon1937: failover_failed/no_error_but_failed fail, not_empty does not");

        // 2. Already fixed on a086dab, pinned: explicit outcome=failure
        //    and deterministic_build success survive OutcomeOf.
        check(RuntimeDiagnosticJournal.OutcomeOf("request_complete",
                  "outcome=failure") == "failure" &&
              RuntimeDiagnosticJournal.OutcomeOf("deterministic_build",
                  null) == "success",
            "mon1937: outcome=failure kept, deterministic_build is success");

        // 3. Future schema: preserved whole, counted, never corrupt.
        string dir3 = FreshDir();
        File.WriteAllText(BugMonitor.BugFilePath,
            "{\"schema\":99,\"events\":[{\"operation\":\"future_ev\"}]}");
        BugMonitor.RecordStructured("error", "tool", "after_future1937",
            "failed", "probe", null, 0, null, "Excel", "16.0", "t1", true);
        JObject doc3 = Doc();
        check(Directory.GetFiles(dir3, "*.future-schema-99-*").Length == 1 &&
              Directory.GetFiles(dir3, "*.corrupt-*").Length == 0 &&
              (int)doc3["futureSchemaPreserved"] == 1 &&
              (int)doc3["droppedEvents"] >= 1 &&
              FindEvent(doc3, "after_future1937") != null,
            "mon1937: future schema preserved + counted, not corruption");

        // 4. Orphan .tmp from a crashed write: removed and counted in
        //    the headline droppedEvents total, not silently left.
        string dir4 = FreshDir();
        File.WriteAllText(Path.Combine(dir4,
            BugMonitor.FileName + ".deadbeef.tmp"), "partial");
        BugMonitor.RecordStructured("error", "tool", "after_orphan1937",
            "failed", "probe", null, 0, null, "Excel", "16.0", "t1", true);
        JObject doc4 = Doc();
        check(Directory.GetFiles(dir4, "*.tmp").Length == 0 &&
              (int)doc4["droppedByReason"]["orphan_tmp_recovered"] == 1 &&
              (int)doc4["droppedEvents"] >= 1,
            "mon1937: orphan tmp recovered and counted honestly");

        // 5. Corrupt recovery also lands in droppedEvents total.
        FreshDir();
        File.WriteAllText(BugMonitor.BugFilePath, "{not json [[[1937");
        BugMonitor.RecordStructured("error", "tool", "after_corrupt1937",
            "failed", "probe", null, 0, null, "Excel", "16.0", "t1", true);
        JObject doc5 = Doc();
        check((int)doc5["corruptRecoveries"] == 1 &&
              (int)doc5["droppedEvents"] >= 1,
            "mon1937: corrupt recovery counted in droppedEvents total");

        // 6. Dedupe beyond the old last-50 window.
        FreshDir();
        BugMonitor.RecordStructured("error", "tool", "repeat1937",
            "failed", "same failure", null, 0, null, "Excel", "16.0",
            "t1", true);
        for (int i = 0; i < 60; i++)
            BugMonitor.RecordStructured("info", "tool",
                "filler1937_" + i, "shown", "milestone " + i, null, 0,
                null, "Excel", "16.0", "t1", true);
        BugMonitor.FlushPending();
        BugMonitor.RecordStructured("error", "tool", "repeat1937",
            "failed", "same failure", null, 0, null, "Excel", "16.0",
            "t1", true);
        JObject doc6 = Doc();
        int repeatEvents = 0;
        foreach (JToken token in (JArray)doc6["events"])
            if ((string)((JObject)token)["operation"] == "repeat1937")
                repeatEvents++;
        JObject repeatEv = FindEvent(doc6, "repeat1937");
        check(repeatEvents == 1 && repeatEv != null &&
              (int)repeatEv["repeatCount"] == 2 &&
              (int)doc6["summary"]["lastFailure"]["repeatCount"] == 2,
            "mon1937: dedupe past 50 events, repeatCount in lastFailure");

        // 7. Summary first/last are min/max, not array positions.
        FreshDir();
        var seeded = new JObject
        {
            ["schema"] = 1,
            ["droppedEvents"] = 0,
            ["events"] = new JArray
            {
                new JObject
                {
                    ["severity"] = "error", ["category"] = "tool",
                    ["operation"] = "seeded_fail1937",
                    ["status"] = "failed", ["summary"] = "seeded",
                    ["tsUtc"] = "2026-01-02T00:00:00.000Z",
                    ["lastSeenUtc"] = "2027-01-01T00:00:00.000Z",
                    ["repeatCount"] = 7, ["durationMs"] = 5
                },
                new JObject
                {
                    ["severity"] = "info", ["category"] = "tool",
                    ["operation"] = "seeded_info1937",
                    ["status"] = "shown", ["summary"] = "seeded",
                    ["tsUtc"] = "2026-01-01T00:00:00.000Z",
                    ["durationMs"] = 0
                }
            }
        };
        File.WriteAllText(BugMonitor.BugFilePath, seeded.ToString());
        BugMonitor.RecordStructured("info", "tool", "trigger1937",
            "shown", "trigger", null, 0, null, "Excel", "16.0", "t1",
            true);
        JObject doc7 = Doc();
        // Token may parse back as Date (settings-dependent):
        // compare the ISO serialization, not a cast.
        check(Newtonsoft.Json.JsonConvert.SerializeObject(
                  doc7["summary"]["firstTsUtc"])
                  .Contains("2026-01-01T00:00:00") &&
              Newtonsoft.Json.JsonConvert.SerializeObject(
                  doc7["summary"]["lastTsUtc"])
                  .Contains("2027-01-01T00:00:00") &&
              (int)doc7["summary"]["lastFailure"]["repeatCount"] == 7,
            "mon1937: summary span is min/max incl. lastSeenUtc [" +
              ("" + doc7["summary"]["firstTsUtc"]).Replace("-", "/") + ".." +
              ("" + doc7["summary"]["lastTsUtc"]).Replace("-", "/") + " lf=" +
              (doc7["summary"]["lastFailure"] == null ? "null"
                  : doc7["summary"]["lastFailure"]["operation"] +
                    "/" + doc7["summary"]["lastFailure"]["repeatCount"]) +
              "]");

        // 8. Journal lines carry severity + seqSpace; bug events too.
        FreshDir();
        string marker = "mon1937" + Guid.NewGuid().ToString("N")
            .Substring(0, 8);
        RuntimeDiagnosticJournal.BeginRequest("Excel", true, 10, 0, false);
        RuntimeDiagnosticJournal.Event("provider_round", null,
            "failed", 12, null, "probe=" + marker);
        Thread.Sleep(20);
        RuntimeDiagnosticJournal.UserVisibleOutcome(
            "deterministic_build", marker + " built", null, null);
        RuntimeDiagnosticJournal.CompleteRequest("success", 1, 0, true);
        string journalPath = Path.Combine(Logger.LogsDir,
            "runtime-events.jsonl");
        string journal = File.Exists(journalPath)
            ? File.ReadAllText(journalPath) : "";
        int at = journal.LastIndexOf(marker, StringComparison.Ordinal);
        string tail = at >= 0
            ? journal.Substring(Math.Max(0, at - 2000)) : "";
        JObject doc8 = Doc();
        JObject rich = FindEvent(doc8, "user_visible_outcome");
        check(tail.Contains("\"severity\":\"warning\"") &&
              tail.Contains("\"seqSpace\":\"journal\"") &&
              rich != null && (string)rich["seqSpace"] == "bug" &&
              (string)rich["severity"] == "info" &&
              (string)rich["outcome"] == "success" &&
              (long)rich["durationMs"] >= 10,
            "mon1937: journal severity/seqSpace, deterministic duration");

        // 9. Short/bare secret assignments redact in export form.
        string redacted = LogRedactor.RedactForExport(
            "key=ab12 passphrase=hunter2x otp=123456 pin=9876 " +
            "sessionData=xyz99 password=abc verification_code=555111 " +
            "passcode=2468");
        check(!redacted.Contains("ab12") &&
              !redacted.Contains("hunter2x") &&
              !redacted.Contains("123456") &&
              !redacted.Contains("9876") &&
              !redacted.Contains("xyz99") &&
              !redacted.Contains("password=abc") &&
              !redacted.Contains("555111") &&
              !redacted.Contains("2468"),
            "mon1937: short/bare key/passphrase/otp/pin/code redacted");
    }
}
