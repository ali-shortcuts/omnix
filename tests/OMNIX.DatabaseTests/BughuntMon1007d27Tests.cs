using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-27 10:07. Backlog:
// (1) Generic *Ms typed particles (latencyMs,
//     queueMs, ...) present-but-unusable counted
//     nowhere and dropped from the export; only the
//     named ms fields had integrity classes.
// (2) Generic *Events/*Bytes/*Index/*Writes count
//     particles likewise: no integrity class, no
//     export/finding parity.
// (3) Generic suffix detail tokens (latencyMs=,
//     omittedFindings=, droppedEvents=, ...) were
//     promoted by neither monitor, so the typed
//     particle never existed outside free text.
// (4) Dedupe merge froze generic suffix particles
//     at the first occurrence; a worse repeat was
//     invisible.
internal static class BughuntMon1007d27Tests
{
    private static string FreshDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1007d27" + tag + "-" +
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void SeedDoc(string dir, JArray events)
    {
        var doc = new JObject
        {
            ["schema"] = 1,
            ["kind"] = "omnix-bug-monitor",
            ["events"] = events
        };
        File.WriteAllText(Path.Combine(dir,
            BugMonitor.FileName), doc.ToString());
    }

    private static JObject Ev(DateTime now, long seq,
        string id)
    {
        return new JObject
        {
            ["id"] = id,
            ["seq"] = seq,
            ["tsUtc"] = now.ToString("o"),
            ["tsLocal"] = BugMonitor.FormatLocal(now),
            ["sessionId"] = "sess-a",
            ["traceId"] = "trace-a",
            ["severity"] = "info",
            ["category"] = "general",
            ["operation"] = "probe",
            ["status"] = "recorded",
            ["host"] = "Excel",
            ["summary"] = "ev " + id,
            ["threadId"] = 5,
            ["processId"] = 42
        };
    }

    private static int I(JObject o, string k)
    {
        return o == null ? -999
            : BugMonitor.SafeInt(o[k], -999);
    }

    private static JObject SummaryOf(string dir)
    {
        BugMonitor.OverrideLogsDir = dir;
        BugMonitor.RecordStructured("info", "general",
            "probe1007d27", "recorded", "trigger summary",
            null, 0, null, "Excel", "16.0", null, true);
        BugMonitor.FlushPending();
        JObject doc = JObject.Parse(File.ReadAllText(
            BugMonitor.BugFilePath));
        return doc["summary"] as JObject;
    }

    private static JObject IntegrityOf(string dir)
    {
        BugMonitor.OverrideLogsDir = dir;
        BugMonitorAudit.ResetForTests();
        JObject report = BugMonitorAudit.Audit(
            null, null, null, null, null, null);
        return report["eventIntegrity"] as JObject;
    }

    public static void Run(Action<bool, string> check)
    {
        string prevDir = BugMonitor.OverrideLogsDir;
        try
        {
            DateTime now = DateTime.UtcNow;

            // 1. Generic *Ms integrity.
            string dir1 = FreshDir("a");
            var m1 = Ev(now, 1, "m1");
            m1["latencyMs"] = 1.5;
            m1["queueMs"] = -3;
            var m2 = Ev(now, 2, "m2");
            m2["latencyMs"] = "120";
            m2["queueMs"] = 40.0;
            m2["retryMs"] = "99999999999999999999";
            // Named ms fields keep their own counters,
            // never double-counted into the generic one.
            var m3 = Ev(now, 3, "m3");
            m3["durationMs"] = 2.5;
            m3["waitMs"] = "many";
            m3["clockSkewMs"] = -250;
            SeedDoc(dir1, new JArray { m1, m2, m3 });
            JObject sum1 = SummaryOf(dir1);
            check(sum1 != null &&
                I(sum1, "invalidMsEvents") == 1 &&
                I(sum1, "invalidDurationEvents") == 1 &&
                I(sum1, "invalidWaitMsEvents") == 1,
                "mon1007d27: generic *Ms invalid counted, " +
                "integral/overflow forms valid, named ms " +
                "not double-counted");
            JObject integrity1 = IntegrityOf(dir1);
            check(integrity1 != null &&
                I(integrity1, "invalidMsEvents") == 1 &&
                BugMonitor.SafeBool(
                    integrity1["imperfect"]),
                "mon1007d27: audit facet names generic " +
                "*Ms integrity");

            // 1b. Export parity for generic *Ms.
            var d1 = new JObject
            {
                ["event"] = "tool_execute_end",
                ["traceId"] = "0123456789abcdef",
                ["status"] = "failed",
                ["latencyMs"] = 120,
                ["queueMs"] = "40.0",
                ["retryMs"] = 9999999999L,
                ["gapMs"] = 1.5,
                ["stallMs"] = -5
            };
            JObject rep1 = DiagnosticReport.Analyze(
                new List<JObject> { d1 });
            var tl1 = (JObject)rep1["requests"][0]
                ["timeline"][0];
            var find1 = (JObject)rep1["requests"][0]
                ["findings"][0];
            check(BugMonitor.SafeLong(
                    tl1["latencyMs"], -1) == 120 &&
                BugMonitor.SafeLong(
                    tl1["queueMs"], -1) == 40 &&
                BugMonitor.SafeLong(
                    tl1["retryMs"], -1) ==
                    BugMonitor.MaxDurationMs &&
                BugMonitor.SafeBool(
                    tl1["retryMsCapped"]) &&
                tl1["gapMs"] == null &&
                tl1["stallMs"] == null &&
                BugMonitor.SafeLong(
                    find1["latencyMs"], -1) == 120 &&
                BugMonitor.SafeBool(
                    find1["retryMsCapped"]),
                "mon1007d27: export carries generic *Ms, " +
                "over-cap clamped+stamped, fractional/" +
                "negative dropped, finding parity");

            // 2. Generic *Events/*Bytes/*Index/*Writes.
            string dir2 = FreshDir("b");
            var c1 = Ev(now, 1, "c1");
            c1["droppedEvents"] = 1.5;
            c1["payloadBytes"] = -1;
            c1["rowIndex"] = "many";
            c1["pendingWrites"] = true;
            var c2 = Ev(now, 2, "c2");
            c2["droppedEvents"] = 4;
            c2["payloadBytes"] = "99.0";
            c2["rowIndex"] = 7;
            c2["pendingWrites"] = 1;
            // Named particles keep their own counters.
            var c3 = Ev(now, 3, "c3");
            c3["failedWrites"] = 2.5;
            c3["stepIndex"] = 1.5;
            SeedDoc(dir2, new JArray { c1, c2, c3 });
            JObject sum2 = SummaryOf(dir2);
            check(sum2 != null &&
                I(sum2, "invalidEventParticleEvents") == 1 &&
                I(sum2, "invalidBytesEvents") == 1 &&
                I(sum2, "invalidIndexEvents") == 1 &&
                I(sum2, "invalidWritesEvents") == 1 &&
                I(sum2, "invalidFailedWritesEvents") == 1 &&
                I(sum2, "invalidStepIndexEvents") == 1,
                "mon1007d27: generic *Events/*Bytes/" +
                "*Index/*Writes invalid counted, named " +
                "particles not double-counted");
            JObject integrity2 = IntegrityOf(dir2);
            check(integrity2 != null &&
                I(integrity2,
                    "invalidEventParticleEvents") == 1 &&
                I(integrity2, "invalidBytesEvents") == 1 &&
                I(integrity2, "invalidIndexEvents") == 1 &&
                I(integrity2, "invalidWritesEvents") == 1,
                "mon1007d27: audit facet names generic " +
                "count-particle integrity");

            // 2b. Export parity.
            var d2 = new JObject
            {
                ["event"] = "tool_execute_end",
                ["traceId"] = "0123456789abcdef",
                ["status"] = "failed",
                ["evictedEvents"] = 4,
                ["payloadBytes"] = "99",
                ["rowIndex"] = 7.0,
                ["pendingWrites"] = 1,
                ["lostEvents"] = 1.5
            };
            JObject rep2 = DiagnosticReport.Analyze(
                new List<JObject> { d2 });
            var tl2 = (JObject)rep2["requests"][0]
                ["timeline"][0];
            var find2 = (JObject)rep2["requests"][0]
                ["findings"][0];
            check(BugMonitor.SafeLong(
                    tl2["evictedEvents"], -1) == 4 &&
                BugMonitor.SafeLong(
                    tl2["payloadBytes"], -1) == 99 &&
                BugMonitor.SafeLong(
                    tl2["rowIndex"], -1) == 7 &&
                BugMonitor.SafeLong(
                    tl2["pendingWrites"], -1) == 1 &&
                tl2["lostEvents"] == null &&
                BugMonitor.SafeLong(
                    find2["evictedEvents"], -1) == 4 &&
                BugMonitor.SafeLong(
                    find2["payloadBytes"], -1) == 99,
                "mon1007d27: export carries generic " +
                "*Events/*Bytes/*Index/*Writes, " +
                "fractional dropped, finding parity");

            // 3. Generic suffix detail-token promotion
            // on both monitors.
            string detail3 =
                "latencyMs=120 omittedFindings=3 " +
                "disagreementCount=2 droppedEvents=4 " +
                "payloadBytes=99 rowIndex=7 " +
                "pendingWrites=1 auditPersisted=true " +
                "queueMs=2.5 reportQueued=maybe";
            var journal3 = new JObject();
            RuntimeDiagnosticJournal.AddStructuredFields(
                journal3, null, detail3);
            check(BugMonitor.SafeLong(
                    journal3["latencyMs"], -1) == 120 &&
                journal3["latencyMs"].Type ==
                    JTokenType.Integer &&
                BugMonitor.SafeLong(
                    journal3["omittedFindings"], -1) == 3 &&
                BugMonitor.SafeLong(
                    journal3["disagreementCount"], -1) == 2 &&
                BugMonitor.SafeLong(
                    journal3["droppedEvents"], -1) == 4 &&
                BugMonitor.SafeLong(
                    journal3["payloadBytes"], -1) == 99 &&
                BugMonitor.SafeLong(
                    journal3["rowIndex"], -1) == 7 &&
                BugMonitor.SafeLong(
                    journal3["pendingWrites"], -1) == 1 &&
                BugMonitor.SafeBool(
                    journal3["auditPersisted"]) &&
                BugMonitor.SafeString(
                    journal3["queueMs"]) == "2.5" &&
                BugMonitor.SafeString(
                    journal3["reportQueued"]) == "maybe",
                "mon1007d27: journal promotes generic " +
                "suffix detail tokens typed, fractional/" +
                "garbage stays visible");

            string dir3 = FreshDir("c");
            BugMonitor.OverrideLogsDir = dir3;
            BugMonitor.RecordStructured("error",
                "general", "generic_probe1007", "failed",
                "generic probe failed", detail3,
                0, null, "Excel", "16.0",
                "0123456789abcdef", true);
            BugMonitor.FlushPending();
            JObject doc3 = JObject.Parse(File.ReadAllText(
                BugMonitor.BugFilePath));
            JObject ev3 = null;
            foreach (JToken t in (JArray)doc3["events"])
                if (BugMonitor.SafeString(
                        ((JObject)t)["operation"]) ==
                    "generic_probe1007")
                    ev3 = (JObject)t;
            check(ev3 != null &&
                BugMonitor.SafeLong(
                    ev3["latencyMs"], -1) == 120 &&
                ev3["latencyMs"].Type ==
                    JTokenType.Integer &&
                BugMonitor.SafeLong(
                    ev3["omittedFindings"], -1) == 3 &&
                BugMonitor.SafeLong(
                    ev3["droppedEvents"], -1) == 4 &&
                BugMonitor.SafeBool(
                    ev3["auditPersisted"]) &&
                BugMonitor.SafeString(
                    ev3["queueMs"]) == "2.5",
                "mon1007d27: mirror promotes generic " +
                "suffix detail tokens typed like journal");

            // 4. Dedupe merge: generic suffix particles
            // follow the latest usable repeat; a
            // fractional repeat keeps measured evidence.
            string dir4 = FreshDir("d");
            BugMonitor.OverrideLogsDir = dir4;
            BugMonitor.RecordStructured("error",
                "general", "merge_probe1007", "failed",
                "merge probe failed",
                "omittedFindings=3 latencyMs=100 " +
                "droppedEvents=1",
                0, null, "Excel", "16.0",
                "0123456789abcdef", true);
            BugMonitor.RecordStructured("error",
                "general", "merge_probe1007", "failed",
                "merge probe failed",
                "omittedFindings=9 latencyMs=250 " +
                "droppedEvents=6",
                0, null, "Excel", "16.0",
                "0123456789abcdef", true);
            BugMonitor.RecordStructured("error",
                "general", "merge_probe1007", "failed",
                "merge probe failed",
                "omittedFindings=1.5 latencyMs=many " +
                "droppedEvents=0.5",
                0, null, "Excel", "16.0",
                "0123456789abcdef", true);
            BugMonitor.FlushPending();
            JObject doc4 = JObject.Parse(File.ReadAllText(
                BugMonitor.BugFilePath));
            JObject ev4 = null;
            foreach (JToken t in (JArray)doc4["events"])
                if (BugMonitor.SafeString(
                        ((JObject)t)["operation"]) ==
                    "merge_probe1007")
                    ev4 = (JObject)t;
            check(ev4 != null &&
                I(ev4, "repeatCount") == 3 &&
                BugMonitor.SafeLong(
                    ev4["omittedFindings"], -1) == 9 &&
                BugMonitor.SafeLong(
                    ev4["latencyMs"], -1) == 250 &&
                BugMonitor.SafeLong(
                    ev4["droppedEvents"], -1) == 6,
                "mon1007d27: dedupe merge generic suffix " +
                "particles latest usable wins, fractional " +
                "repeat keeps measured evidence");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = prevDir;
        }
    }
}
