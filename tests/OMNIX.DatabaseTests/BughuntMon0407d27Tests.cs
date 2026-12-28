using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-27 04:07. Fresh hunt:
// (1) install-events import counted malformed/non-object
//     lines as blank "unknown" installer events, so a
//     corrupt installer file read "Imported N events
//     (0 errors)" with the corruption nowhere named.
// (2) Object events with garbage core fields (seq as
//     string/negative/float/>2^53, duplicate seq in one
//     session, out-of-order seq, unparseable/future
//     tsUtc, negative/over-cap/non-numeric durationMs)
//     counted as fully valid: malformedEvents only
//     counts non-object tokens and the audit had no
//     sequence check at all.
internal static class BughuntMon0407d27Tests
{
    private static string FreshDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0407d27" + tag + "-" +
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void SeedDoc(string dir, JObject doc)
    {
        doc["schema"] = 1;
        doc["kind"] = "omnix-bug-monitor";
        if (doc["events"] == null) doc["events"] = new JArray();
        File.WriteAllText(Path.Combine(dir,
            BugMonitor.FileName), doc.ToString());
    }

    private static JObject DiskDoc(string dir)
    {
        return JObject.Parse(File.ReadAllText(
            Path.Combine(dir, BugMonitor.FileName)));
    }

    private static JObject ValidEvent(DateTime now, long seq,
        string op)
    {
        return new JObject
        {
            ["seq"] = seq,
            ["tsUtc"] = now.ToString("o"),
            ["sessionId"] = "sess-a",
            ["severity"] = "error",
            ["category"] = "general",
            ["operation"] = op,
            ["status"] = "failed",
            ["host"] = "Excel",
            ["summary"] = "boom " + op
        };
    }

    private static int CountOp(JObject doc, string op)
    {
        int n = 0;
        foreach (JToken t in (JArray)doc["events"])
        {
            var o = t as JObject;
            if (o != null &&
                BugMonitor.SafeString(o["operation"]) == op)
                n++;
        }
        return n;
    }

    private static JObject LastOp(JObject doc, string op)
    {
        JObject found = null;
        foreach (JToken t in (JArray)doc["events"])
        {
            var o = t as JObject;
            if (o != null &&
                BugMonitor.SafeString(o["operation"]) == op)
                found = o;
        }
        return found;
    }

    public static void Run(Action<bool, string> check)
    {
        string prevDir = BugMonitor.OverrideLogsDir;
        DateTime now = DateTime.UtcNow;
        try
        {
            // 1. Malformed install lines are named and
            // counted, never imported as blank events.
            string dir1 = FreshDir("a");
            SeedDoc(dir1, new JObject());
            string installPath = Path.Combine(dir1,
                "install-events.jsonl");
            File.WriteAllText(installPath,
                "{\"severity\":\"info\",\"operation\":\"step1\"}\n" +
                "not json at all\n" +
                "{\"severity\":\"error\",\"operation\":\"step2\"}\n" +
                "[1,2]\n\"str\"\n\n" +
                "{\"severity\":\"info\",\"operation\":\"step3\"}\n");
            BugMonitor.OverrideLogsDir = dir1;
            bool imported1 = BugMonitor.ImportInstallEvents();
            BugMonitor.FlushPending();
            JObject snap1 = LastOp(DiskDoc(dir1),
                "install_events_import");
            var importedEvents1 = snap1 == null ? null
                : snap1["installEvents"] as JArray;
            check(imported1 && snap1 != null &&
                importedEvents1 != null &&
                importedEvents1.Count == 3 &&
                BugMonitor.SafeInt(
                    snap1["installEventsMalformed"], -1) == 3 &&
                BugMonitor.SafeString(snap1["severity"]) ==
                    "error" &&
                (BugMonitor.SafeString(snap1["summary"]) ?? "")
                    .Contains("3 malformed"),
                "mon0407d27: install malformed named+counted, " +
                "not blank events");
            // Changing only a malformed line is new
            // evidence: re-import must not dedupe it away.
            File.WriteAllText(installPath,
                "{\"severity\":\"info\",\"operation\":\"step1\"}\n" +
                "different corruption\n" +
                "{\"severity\":\"error\",\"operation\":\"step2\"}\n" +
                "[1,2]\n\"str\"\n\n" +
                "{\"severity\":\"info\",\"operation\":\"step3\"}\n");
            BugMonitor.ImportInstallEvents();
            BugMonitor.FlushPending();
            check(CountOp(DiskDoc(dir1),
                    "install_events_import") == 2,
                "mon0407d27: malformed-line change re-imports");

            // 2. An all-malformed installer file is itself
            // a warning snapshot, not silence.
            string dir2 = FreshDir("b");
            SeedDoc(dir2, new JObject());
            File.WriteAllText(Path.Combine(dir2,
                "install-events.jsonl"),
                "garbage one\n{\"unclosed\":\n");
            BugMonitor.OverrideLogsDir = dir2;
            bool imported2 = BugMonitor.ImportInstallEvents();
            BugMonitor.FlushPending();
            JObject snap2 = LastOp(DiskDoc(dir2),
                "install_events_import");
            check(imported2 && snap2 != null &&
                BugMonitor.SafeInt(
                    snap2["installEventsMalformed"], -1) == 2 &&
                BugMonitor.SafeString(snap2["severity"]) ==
                    "warning" &&
                (snap2["installEvents"] as JArray) != null &&
                ((JArray)snap2["installEvents"]).Count == 0,
                "mon0407d27: all-malformed install file " +
                "records warning snapshot");

            // 3. Core-field integrity counters in summary.
            string dir3 = FreshDir("c");
            var e3 = new JArray();
            e3.Add(ValidEvent(now, 5, "a"));
            e3.Add(ValidEvent(now, 5, "b-dupseq"));
            e3.Add(ValidEvent(now, 3, "c-ooo"));
            // mon0607d27: numeric-string seq is a usable
            // legacy form (like repeatCount), not invalid.
            var d = ValidEvent(now, 0, "d"); d["seq"] = "7";
            e3.Add(d);
            var f = ValidEvent(now, 0, "f"); f["seq"] = -3;
            e3.Add(f);
            var g = ValidEvent(now, 0, "g"); g["seq"] = 1.5;
            e3.Add(g);
            var h = ValidEvent(now, 0, "h");
            h["seq"] = 9007199254740993L; e3.Add(h);
            var noseq = ValidEvent(now, 0, "noseq");
            noseq.Remove("seq"); e3.Add(noseq);
            var badts = ValidEvent(now, 9, "badts");
            badts["tsUtc"] = "not-a-date";
            badts["durationMs"] = "abc";
            e3.Add(badts);
            var future = ValidEvent(now.AddDays(30), 10,
                "future");
            future["durationMs"] = 999999999999L;
            e3.Add(future);
            var negdur = ValidEvent(now, 11, "negdur");
            negdur["durationMs"] = -500;
            e3.Add(negdur);
            SeedDoc(dir3, new JObject { ["events"] = e3 });
            BugMonitor.OverrideLogsDir = dir3;
            JObject export3 = BugMonitor.BuildSendableReport();
            var sum3 = ((JObject)export3["monitor"])["summary"]
                as JObject;
            check(sum3 != null &&
                BugMonitor.SafeInt(sum3["invalidSeqEvents"],
                    -1) == 3 &&
                BugMonitor.SafeInt(sum3["duplicateSeqEvents"],
                    -1) == 1 &&
                BugMonitor.SafeInt(
                    sum3["outOfOrderSeqEvents"], -1) == 1 &&
                BugMonitor.SafeInt(sum3["missingSeqEvents"],
                    -1) == 1,
                "mon0407d27: seq integrity counters exact");
            check(sum3 != null &&
                BugMonitor.SafeInt(sum3["invalidTsEvents"],
                    -1) == 1 &&
                BugMonitor.SafeInt(sum3["futureTsEvents"],
                    -1) == 1 &&
                BugMonitor.SafeInt(
                    sum3["invalidDurationEvents"], -1) == 3,
                "mon0407d27: ts/duration integrity counters");

            // 4. Audit names event-integrity imperfection
            // and never reads pass over it.
            BugMonitorAudit.ResetForTests();
            JObject report = BugMonitorAudit.Audit(
                null, null, null, null, null, null);
            var integrity = report["eventIntegrity"]
                as JObject;
            check(integrity != null &&
                BugMonitor.SafeInt(
                    integrity["invalidSeqEvents"], -1) == 3 &&
                BugMonitor.SafeInt(
                    integrity["duplicateSeqEvents"], -1) == 1 &&
                BugMonitor.SafeBool(
                    integrity["imperfect"]) &&
                BugMonitor.SafeString(report["overall"]) !=
                    "pass",
                "mon0407d27: audit event-integrity facet " +
                "blocks pass");

            // 5. Clean document: counters zero, audit
            // integrity not imperfect (missing-seq legacy
            // alone does not block).
            string dir5 = FreshDir("e");
            var e5 = new JArray
            {
                ValidEvent(now, 1, "ok1"),
                ValidEvent(now, 2, "ok2")
            };
            var legacy = ValidEvent(now, 0, "legacy");
            legacy.Remove("seq");
            e5.Add(legacy);
            SeedDoc(dir5, new JObject { ["events"] = e5 });
            BugMonitor.OverrideLogsDir = dir5;
            JObject export5 = BugMonitor.BuildSendableReport();
            var sum5 = ((JObject)export5["monitor"])["summary"]
                as JObject;
            BugMonitorAudit.ResetForTests();
            JObject report5 = BugMonitorAudit.Audit(
                null, null, null, null, null, null);
            var integrity5 = report5["eventIntegrity"]
                as JObject;
            check(sum5 != null &&
                BugMonitor.SafeInt(sum5["invalidSeqEvents"],
                    -1) == 0 &&
                BugMonitor.SafeInt(sum5["duplicateSeqEvents"],
                    -1) == 0 &&
                BugMonitor.SafeInt(
                    sum5["outOfOrderSeqEvents"], -1) == 0 &&
                BugMonitor.SafeInt(sum5["missingSeqEvents"],
                    -1) == 1 &&
                integrity5 != null &&
                !BugMonitor.SafeBool(integrity5["imperfect"]),
                "mon0407d27: clean+legacy doc integrity ok");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = prevDir;
        }
    }
}
