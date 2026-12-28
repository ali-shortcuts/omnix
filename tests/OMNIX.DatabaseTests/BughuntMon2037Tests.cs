using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-23 20:37 (base 5f7c384): backlog
// (AddStructuredFields second-layer redaction, sink counters
// session-only, RecentErrors shape) plus new layer (transient-read
// history overwrite, export completeness, mutex-unavailable,
// fingerprint identity, audit volatile dedupe, snapshot counter
// inflation, duration/overflow caps, clock floor, rotated-export
// honesty, partial-append JSONL corruption).
internal static class BughuntMon2037Tests
{
    private static string FreshDir()
    {
        string root = Path.Combine(Path.GetTempPath(),
            "omnix-mon2037-" + Guid.NewGuid().ToString("N"));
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

    private static int CountEvents(JObject doc, string operation)
    {
        int count = 0;
        foreach (JToken token in (JArray)doc["events"])
        {
            var ev = token as JObject;
            if (ev != null && (string)ev["operation"] == operation)
                count++;
        }
        return count;
    }

    public static void Run(Action<bool, string> check)
    {
        const string opaque40 =
            "Ab3dEf6hIjKlMnOpQrStUvWxYz0123456789ABCD";
        string fakeKey = "sk-" + "proj2037abcdefghij1234567890";
        string fakeYa = "ya29." + "a0AfH6SM2037abcdefghij1234567890";

        // 1. Journal second-layer redaction: key pasted as model /
        //    in detail tokens never reaches jsonl, journey or bug
        //    doc; a real model id survives.
        string dir1 = FreshDir();
        RuntimeDiagnosticJournal.BeginRequest("Excel", false, 10, 1,
            false);
        RuntimeDiagnosticJournal.SetProvider("custom", fakeKey);
        RuntimeDiagnosticJournal.Event("provider_call_end", fakeKey,
            "failed", 5, null,
            "model=" + fakeYa + "; tool=" + fakeKey +
            "; stage=provider:" + opaque40);
        RuntimeDiagnosticJournal.CompleteRequest("failed", 0, 1, false);
        BugMonitor.FlushPending();
        string jsonl = File.ReadAllText(
            Path.Combine(dir1, "runtime-events.jsonl"));
        string journey = File.ReadAllText(
            Path.Combine(dir1, "runtime-journey.log"));
        string bugText = File.ReadAllText(BugMonitor.BugFilePath);
        check(jsonl.IndexOf(fakeKey, StringComparison.Ordinal) < 0 &&
              jsonl.IndexOf(fakeYa, StringComparison.Ordinal) < 0 &&
              jsonl.IndexOf(opaque40, StringComparison.Ordinal) < 0 &&
              journey.IndexOf(fakeKey, StringComparison.Ordinal) < 0 &&
              bugText.IndexOf(fakeKey, StringComparison.Ordinal) < 0 &&
              bugText.IndexOf(fakeYa, StringComparison.Ordinal) < 0 &&
              jsonl.Contains("redacted"),
            "mon2037: journal structured fields redact secret-shaped tokens");
        BugMonitor.RecordRich("info", "chat", "chat_text", "user",
            "chat", null, "Excel", "16.0", "t1", "chatText", "hello",
            5, false, "cloudflare",
            "@cf/meta/llama-3.1-8b-instruct", null, null);
        JObject doc1 = Doc();
        JObject rich = FindEvent(doc1, "chat_text");
        check(rich != null &&
              (string)rich["model"] ==
                  "@cf/meta/llama-3.1-8b-instruct",
            "mon2037: legitimate structured model id preserved");
        BugMonitor.RecordRich("warning", "chat", "user_visible_outcome",
            "error", "outcome", null, "Excel", "16.0", "t1",
            "userVisibleText", "failed", 6, false, "custom", fakeKey,
            "provider_error", null);
        JObject doc1b = Doc();
        JObject richBad = FindEvent(doc1b, "user_visible_outcome");
        check(richBad != null && (string)richBad["model"] == "redacted",
            "mon2037: rich model key redacted, not CleanText-kept");

        // 2. Sink counters persist cumulatively, merge once.
        string dir2 = FreshDir();
        string blocker = Path.Combine(Path.GetTempPath(),
            "omnix-mon2037-blocker-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(blocker, "not a directory");
        try
        {
            Logger.OverrideBaseDir = blocker;
            Logger.Write("ui-debug", "dropped one");
            Logger.Write("ui-debug", "dropped two");
        }
        finally { Logger.OverrideBaseDir = Path.GetDirectoryName(dir2); }
        BugMonitor.RecordStructured("error", "tool", "sink2037",
            "failed", "probe", null, 0, null, "Excel", "16.0", "t1",
            true);
        JObject doc2 = Doc();
        check((long)doc2["loggerSinkFailures"]["total"] == 2 &&
              (long)doc2["loggerSinkFailures"]["byStream"]["ui-debug"] == 2 &&
              (long)doc2["summary"]["loggerSinkFailures"] == 2,
            "mon2037: sink failures persisted cumulative in doc+summary");
        BugMonitor.RecordStructured("error", "tool", "sink2037b",
            "failed", "probe", null, 0, null, "Excel", "16.0", "t1",
            true);
        JObject doc2b = Doc();
        JObject report2 = BugMonitor.BuildSendableReport();
        check((long)doc2b["loggerSinkFailures"]["total"] == 2 &&
              (long)report2["loggerSinkFailures"]["total"] == 2 &&
              (long)report2["loggerSinkFailures"]["sessionTotal"] ==
                  Logger.SinkFailureCount,
            "mon2037: sink delta merged exactly once, report honest");

        // 3. RecentErrors across rotation, malformed skipped.
        string dir3 = FreshDir();
        File.WriteAllText(Path.Combine(dir3, "errors.jsonl"),
            "{\"n\":3,\"operation\":\"newest\"}\n{\"n\":99,\"trunc");
        File.WriteAllText(Path.Combine(dir3, "errors.jsonl.1"),
            "{\"n\":1}\n{\"n\":2}\n");
        List<string> recent = Logger.RecentErrors(10);
        bool allParse = recent.Count == 3;
        foreach (string line in recent)
        {
            try { JObject.Parse(line); }
            catch { allParse = false; }
        }
        check(allParse && recent[0].Contains("\"n\":3") &&
              recent[2].Contains("\"n\":1") &&
              Logger.RecentErrors(0).Count == 0 &&
              Logger.RecentErrors(2).Count == 2,
            "mon2037: RecentErrors newest-first across rotation, partial skipped");

        // 4. Transient read failure must not overwrite history;
        //    export says incomplete and embeds pending events.
        string dir4 = FreshDir();
        BugMonitor.RecordStructured("error", "tool", "seed2037",
            "failed", "seed", null, 0, null, "Excel", "16.0", "t1",
            true);
        BugMonitor.FlushPending();
        string original = File.ReadAllText(BugMonitor.BugFilePath);
        // Unreadable existing path: a directory where the bug file
        // belongs (FileShare.None is not enforced same-process on
        // Linux; a locked file is the Windows equivalent).
        File.Delete(BugMonitor.BugFilePath);
        Directory.CreateDirectory(BugMonitor.BugFilePath);
        string markerPath = Path.Combine(BugMonitor.BugFilePath, "marker");
        File.WriteAllText(markerPath, "history");
        BugMonitor.RecordStructured("error", "tool", "queued2037",
            "failed", "queued", null, 0, null, "Excel", "16.0",
            "t1", true);
        JObject report4 = BugMonitor.BuildSendableReport();
        bool pendingEmbedded = false;
        foreach (JToken token in (JArray)report4["pendingEvents"])
            if ((string)token["operation"] == "queued2037")
                pendingEmbedded = true;
        check(BugMonitor.PendingBatchCount >= 1 &&
              !(bool)report4["flushOk"] &&
              !(bool)report4["exportComplete"] &&
              (string)report4["monitorReadStatus"] ==
                  "unreadable_or_future_schema" &&
              pendingEmbedded,
            "mon2037: export incomplete + pending embedded on unreadable doc [pending=" +
            BugMonitor.PendingBatchCount + " flushOk=" +
            report4["flushOk"] + " complete=" +
            report4["exportComplete"] + " status=" +
            report4["monitorReadStatus"] + " embedded=" +
            pendingEmbedded + "]");
        check(File.Exists(markerPath) &&
              File.ReadAllText(markerPath) == "history",
            "mon2037: transient read failure did not overwrite history");
        Directory.Delete(BugMonitor.BugFilePath, true);
        File.WriteAllText(BugMonitor.BugFilePath, original);
        JObject doc4 = Doc();
        check(FindEvent(doc4, "seed2037") != null &&
              FindEvent(doc4, "queued2037") != null,
            "mon2037: queued event persisted after unlock, seed kept");

        // 5. Fingerprint identity: property separates failures.
        FreshDir();
        BugMonitor.RecordStructured("warning", "stage", "page_setup",
            "apply_failed", "setup", "tool=build; property=MarginTop",
            0, null, "Excel", "16.0", "t1", true);
        BugMonitor.RecordStructured("warning", "stage", "page_setup",
            "apply_failed", "setup", "tool=build; property=MarginBottom",
            0, null, "Excel", "16.0", "t1", true);
        JObject doc5 = Doc();
        check(CountEvents(doc5, "page_setup") == 2 &&
              doc5["summary"]["byProperty"]["MarginTop"] != null &&
              doc5["summary"]["byProperty"]["MarginBottom"] != null,
            "mon2037: distinct property failures do not dedupe together");

        // 6. Audit volatile evidence dedupes; snapshot import does
        //    not inflate dedupe counters.
        string dir6 = FreshDir();
        for (int i = 0; i < 2; i++)
            BugMonitor.RecordAuditFinding(new JObject
            {
                ["checkId"] = "slow2037",
                ["severity"] = "warning",
                ["category"] = "performance",
                ["titleEn"] = "slow operation",
                ["evidence"] = new JObject
                {
                    ["operation"] = "pane_open",
                    ["elapsedMs"] = i == 0 ? 5000 : 9000
                }
            }, "Excel", "16.0");
        JObject doc6 = Doc();
        JObject auditEv = FindEvent(doc6, "slow2037");
        check(CountEvents(doc6, "slow2037") == 1 &&
              auditEv != null && (int)auditEv["repeatCount"] == 2,
            "mon2037: audit finding dedupes across volatile elapsedMs");
        File.WriteAllText(Path.Combine(dir6, "install-events.jsonl"),
            "{\"severity\":\"info\",\"operation\":\"setup\"}\n");
        BugMonitor.ImportInstallEvents();
        JObject doc6b = Doc();
        int dedupedBefore = (int)doc6b["dedupedEvents"];
        BugMonitor.ImportInstallEvents();
        JObject doc6c = Doc();
        check((int)doc6c["dedupedEvents"] == dedupedBefore &&
              CountEvents(doc6c, "install_events_import") == 1,
            "mon2037: snapshot re-import does not inflate dedupe counters");

        // 7. Duration cap + overflow-safe summary.
        FreshDir();
        BugMonitor.RecordStructured("error", "tool", "huge2037",
            "failed", "probe", null, long.MaxValue, null, "Excel",
            "16.0", "t1", true);
        JObject doc7 = Doc();
        JObject huge = FindEvent(doc7, "huge2037");
        check(huge != null &&
              (long)huge["durationMs"] == BugMonitor.MaxDurationMs &&
              (long)doc7["summary"]["totalDurationMs"] ==
                  BugMonitor.MaxDurationMs,
            "mon2037: duration capped at record and in totals");
        string dir7 = FreshDir();
        var seeded = new JObject
        {
            ["schema"] = 1,
            ["droppedEvents"] = 0,
            ["events"] = new JArray
            {
                new JObject
                {
                    ["severity"] = "error", ["category"] = "tool",
                    ["operation"] = "crafted2037", ["status"] = "failed",
                    ["summary"] = "crafted",
                    ["tsUtc"] = "2026-01-01T00:00:00.000Z",
                    ["repeatCount"] = int.MaxValue,
                    ["durationMs"] = long.MaxValue
                }
            }
        };
        File.WriteAllText(BugMonitor.BugFilePath, seeded.ToString());
        BugMonitor.RecordStructured("info", "tool", "trigger2037",
            "shown", "trigger", null, 0, null, "Excel", "16.0", "t1",
            true);
        JObject doc7b = Doc();
        check((long)doc7b["summary"]["failureOccurrences"] >=
                  int.MaxValue &&
              (int)doc7b["summary"]["repeatCountTotal"] >= 0 &&
              (long)doc7b["summary"]["totalDurationMs"] >= 0,
            "mon2037: crafted repeat/duration cannot overflow summary");

        // 8. Clock floor is the document maximum, not the tail.
        FreshDir();
        DateTime future = DateTime.UtcNow.AddHours(2);
        string futureText = future.ToString(
            "yyyy-MM-ddTHH:mm:ss.fffZ");
        var skewed = new JObject
        {
            ["schema"] = 1,
            ["droppedEvents"] = 0,
            ["events"] = new JArray
            {
                new JObject
                {
                    ["severity"] = "info", ["category"] = "tool",
                    ["operation"] = "future2037", ["status"] = "shown",
                    ["summary"] = "future", ["tsUtc"] = futureText,
                    ["repeatCount"] = 1, ["durationMs"] = 0
                },
                new JObject
                {
                    ["severity"] = "info", ["category"] = "tool",
                    ["operation"] = "past2037", ["status"] = "shown",
                    ["summary"] = "past",
                    ["tsUtc"] = "2026-01-01T00:00:00.000Z",
                    ["repeatCount"] = 1, ["durationMs"] = 0
                }
            }
        };
        File.WriteAllText(BugMonitor.BugFilePath, skewed.ToString());
        BugMonitor.RecordStructured("error", "tool", "after_skew2037",
            "failed", "probe", null, 0, null, "Excel", "16.0", "t1",
            true);
        JObject doc8 = Doc();
        JObject afterSkew = FindEvent(doc8, "after_skew2037");
        // Future floor is capped (mon2207): the new event is
        // clamped only to now+slack with skew recorded, never
        // frozen at the +2h document maximum.
        check(afterSkew != null &&
              ((DateTime)afterSkew["tsUtc"]).ToUniversalTime() <
                  future.AddMinutes(-30) &&
              afterSkew["clockSkewMs"] != null &&
              (long)afterSkew["clockSkewMs"] < 0,
            "mon2037: future doc floor capped, skew recorded");

        // 9. Rotated/malformed export honesty + oversize JSON marker
        //    identity + invalid-append and partial-append accounting.
        string dir9 = FreshDir();
        File.WriteAllText(Path.Combine(dir9, "errors.jsonl"),
            "{\"n\":1}\n");
        File.WriteAllText(Path.Combine(dir9, "errors.jsonl.1"),
            "{\"n\":0}\n");
        File.WriteAllText(Path.Combine(dir9, "runtime-events.jsonl"),
            "{\"seq\":1}\n{malformed2037\n");
        BugMonitor.RecordStructured("error", "tool", "export2037",
            "failed", "probe", null, 0, null, "Excel", "16.0", "t1",
            true);
        JObject report9 = BugMonitor.BuildSendableReport();
        JObject trunc = (JObject)report9["exportTruncation"];
        // Rotated generations are now INCLUDED via RecentErrors
        // (mon2207), with scan meta instead of a not-included count.
        check(!(bool)trunc["recentStructuredErrors"]["truncated"] &&
              (int)trunc["recentStructuredErrors"]
                  ["generationsScanned"] == 2 &&
              (int)trunc["recentStructuredErrors"]["totalKnown"] == 2 &&
              ((JArray)report9["recentStructuredErrors"]).Count == 2 &&
              (int)trunc["runtimeEvents"]["malformedLines"] == 1,
            "mon2037: rotated errors included + malformed explicit");

        var big = new JObject
        {
            ["seq"] = 4242, ["event"] = "chat_text",
            ["status"] = "user",
            ["chatText"] = new string('x', 70000)
        };
        Logger.RuntimeEventJson(big.ToString(
            Newtonsoft.Json.Formatting.None));
        string[] runtimeLines = File.ReadAllLines(
            Path.Combine(dir9, "runtime-events.jsonl"));
        JObject marker = JObject.Parse(
            runtimeLines[runtimeLines.Length - 1]);
        check((bool)marker["truncated"] &&
              (long)marker["seq"] == 4242 &&
              (string)marker["event"] == "chat_text" &&
              (int)marker["originalChars"] > 65536,
            "mon2037: oversize JSON marker valid + keeps identity");

        long appendBefore = LogFileWriter.AppendFailureCount;
        bool invalidOk = LogFileWriter.TryAppend(null, "x");
        check(!invalidOk &&
              LogFileWriter.AppendFailureCount - appendBefore == 1,
            "mon2037: invalid append counted, not silent");

        string partialPath = Path.Combine(dir9, "partial2037.jsonl");
        int attempts = 0;
        bool appended = LogFileWriter.TryAppend(partialPath,
            "{\"seq\":7,\"event\":\"probe2037\"}\n",
            delegate(string path, string text)
            {
                attempts++;
                if (attempts == 1)
                {
                    File.AppendAllText(path, text.Substring(0, 10));
                    throw new IOException("simulated disk full");
                }
                File.AppendAllText(path, text);
                return true;
            });
        string[] partialLines = File.ReadAllLines(partialPath);
        bool lastParses = false;
        try
        {
            lastParses = (long)JObject.Parse(
                partialLines[partialLines.Length - 1])["seq"] == 7;
        }
        catch { }
        check(appended && partialLines.Length == 1 && lastParses,
            "mon2037: partial append retry does not merge corrupt line");

        // 10. Redaction bypasses: split-secret reassembly, bare
        //     lower-hex key, token: assignment, camelCase and
        //     missing assignment names, Bearer colon tail, glpat.
        string dir10 = FreshDir();
        string hexKey = "0123456789abcdef0123456789abcdef" +
            "0123456789abcdef0123456789abcdef";
        BugMonitor.RecordStructured("warning", "tool", "split2037",
            "failed", "probe",
            "tool=s/k-proj2037abcdefghij123456; model=" + hexKey +
            "; reason=token:AbCdEfGh12345678" +
            "; target=https://custom-provider.example.com/v1",
            0, null, "Excel", "16.0", "t1", true);
        string bug10 = File.ReadAllText(BugMonitor.BugFilePath);
        check(bug10.IndexOf("sk-proj2037", StringComparison.Ordinal) < 0 &&
              bug10.IndexOf(hexKey, StringComparison.Ordinal) < 0 &&
              bug10.IndexOf("AbCdEfGh12345678",
                  StringComparison.Ordinal) < 0 &&
              bug10.IndexOf("custom-provider.example.com",
                  StringComparison.Ordinal) < 0,
            "mon2037: split/hex/token:/URL structured values redacted");
        string freeText = LogRedactor.RedactForExport(
            "myApiKey=AbCd1234efgh userPassword=hunter2secret " +
            "session=AbCd1234efgh Bearer 123456:AAE-AbCdEfGh123456 " +
            "glpat" + "-AbCdEfGh1234567890 tokenCount=123");
        check(freeText.IndexOf("AbCd1234efgh",
                  StringComparison.Ordinal) < 0 &&
              freeText.IndexOf("hunter2secret",
                  StringComparison.Ordinal) < 0 &&
              freeText.IndexOf("AAE-AbCdEfGh123456",
                  StringComparison.Ordinal) < 0 &&
              freeText.IndexOf("glpat-AbCd",
                  StringComparison.Ordinal) < 0 &&
              freeText.Contains("tokenCount=123"),
            "mon2037: camel/missing-name/Bearer/glpat redacted, diagnostics kept");
    }
}
