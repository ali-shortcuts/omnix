using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-27 08:37. Backlog:
// (1) checkCount/successfulWrites/failedWrites/
//     generation/lines/rejections present-but-unusable
//     counted nowhere (step particles already were).
// (2) DiagnosticReport read only "thread", never the
//     threadId spelling BugMonitor writes; thread=0 /
//     processId=0 exported as identity; Finding
//     carried neither spelling.
// (3) Detail-token promotion (journal + mirror):
//     integral-float tokens (checkCount=3.0,
//     explicit=1.0, verified=0) promoted as strings,
//     not the typed particles every consumer expects.
// (4) Counts >2^53: exact integer/string forms were
//     dropped by the 2^53-1 cap, while a float form
//     past 2^53 must never be invented as exact.
internal static class BughuntMon0837d27Tests
{
    private static string FreshDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0837d27" + tag + "-" +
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
            ["summary"] = "ev " + id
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
            "probe0837d27", "recorded", "trigger summary",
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

            // 1. Health-count integrity classes.
            string dir1 = FreshDir("a");
            var h1 = Ev(now, 1, "h1");
            h1["checkCount"] = 3.5;
            h1["successfulWrites"] = "x";
            h1["failedWrites"] = true;
            h1["generation"] = -1;
            h1["lines"] = 2.5;
            h1["rejections"] = "1.5";
            var h2 = Ev(now, 2, "h2");
            h2["checkCount"] = "3";
            h2["successfulWrites"] = 5.0;
            h2["failedWrites"] = 0;
            h2["generation"] = 2;
            h2["lines"] = "10";
            h2["rejections"] = 1.0;
            SeedDoc(dir1, new JArray { h1, h2 });
            JObject sum1 = SummaryOf(dir1);
            check(sum1 != null &&
                I(sum1, "invalidCheckCountEvents") == 1 &&
                I(sum1,
                    "invalidSuccessfulWritesEvents") == 1 &&
                I(sum1, "invalidFailedWritesEvents") == 1 &&
                I(sum1, "invalidGenerationEvents") == 1 &&
                I(sum1, "invalidLinesEvents") == 1 &&
                I(sum1, "invalidRejectionsEvents") == 1,
                "mon0837d27: fractional/garbage/bool/" +
                "negative health counts counted, " +
                "integral forms valid");
            JObject integrity1 = IntegrityOf(dir1);
            check(integrity1 != null &&
                I(integrity1,
                    "invalidCheckCountEvents") == 1 &&
                I(integrity1,
                    "invalidSuccessfulWritesEvents") == 1 &&
                I(integrity1,
                    "invalidFailedWritesEvents") == 1 &&
                I(integrity1,
                    "invalidGenerationEvents") == 1 &&
                I(integrity1, "invalidLinesEvents") == 1 &&
                I(integrity1,
                    "invalidRejectionsEvents") == 1 &&
                BugMonitor.SafeBool(
                    integrity1["imperfect"]),
                "mon0837d27: audit facet names health-" +
                "count integrity, imperfect");

            // 2. threadId alias + positive identity +
            // Finding carries thread identity.
            var d1 = new JObject
            {
                ["event"] = "tool_execute_end",
                ["traceId"] = "0123456789abcdef",
                ["tool"] = "insert_formula",
                ["status"] = "failed",
                ["threadId"] = 11,
                ["processId"] = 42
            };
            JObject rep1 = DiagnosticReport.Analyze(
                new List<JObject> { d1 });
            var tl1 = (JObject)rep1["requests"][0]
                ["timeline"][0];
            var find1 = (JObject)rep1["requests"][0]
                ["findings"][0];
            check(BugMonitor.SafeLong(
                    tl1["thread"], -1) == 11 &&
                BugMonitor.SafeLong(
                    tl1["threadId"], -1) == 11 &&
                BugMonitor.SafeLong(
                    find1["thread"], -1) == 11 &&
                BugMonitor.SafeLong(
                    find1["threadId"], -1) == 11 &&
                BugMonitor.SafeLong(
                    find1["processId"], -1) == 42,
                "mon0837d27: threadId alias exported as " +
                "thread+threadId, finding carries it");
            var d2 = new JObject
            {
                ["event"] = "tool_execute_end",
                ["traceId"] = "0123456789abcdef",
                ["status"] = "failed",
                ["thread"] = 0,
                ["threadId"] = 7.5,
                ["processId"] = 0
            };
            JObject rep2 = DiagnosticReport.Analyze(
                new List<JObject> { d2 });
            var tl2 = (JObject)rep2["requests"][0]
                ["timeline"][0];
            check(tl2["thread"] == null &&
                tl2["threadId"] == null &&
                tl2["processId"] == null,
                "mon0837d27: thread/processId zero or " +
                "fractional never exported as identity");
            var d3 = new JObject
            {
                ["event"] = "tool_execute_end",
                ["traceId"] = "0123456789abcdef",
                ["status"] = "failed",
                ["thread"] = "13"
            };
            JObject rep3 = DiagnosticReport.Analyze(
                new List<JObject> { d3 });
            var tl3 = (JObject)rep3["requests"][0]
                ["timeline"][0];
            check(BugMonitor.SafeLong(
                    tl3["thread"], -1) == 13 &&
                BugMonitor.SafeLong(
                    tl3["threadId"], -1) == 13,
                "mon0837d27: legacy thread spelling " +
                "exported under both names");

            // 3. Detail-token promotion typed, both
            // monitors. Journal directly; mirror via a
            // recorded event's structured particles.
            var jo = new JObject();
            RuntimeDiagnosticJournal.AddStructuredFields(
                jo, null,
                "checkCount=3.0 successfulWrites=5.0 " +
                "generation=2.0 explicit=1.0 " +
                "verified=0 lines=10.0");
            check(jo["checkCount"] != null &&
                jo["checkCount"].Type ==
                    JTokenType.Integer &&
                BugMonitor.SafeLong(
                    jo["checkCount"], -1) == 3 &&
                jo["successfulWrites"] != null &&
                jo["successfulWrites"].Type ==
                    JTokenType.Integer &&
                jo["generation"] != null &&
                jo["generation"].Type ==
                    JTokenType.Integer &&
                jo["lines"] != null &&
                jo["lines"].Type == JTokenType.Integer &&
                jo["explicit"] != null &&
                jo["explicit"].Type ==
                    JTokenType.Boolean &&
                BugMonitor.SafeBool(jo["explicit"]) &&
                jo["verified"] != null &&
                jo["verified"].Type ==
                    JTokenType.Boolean &&
                !BugMonitor.SafeBool(jo["verified"]),
                "mon0837d27: journal promotes integral-" +
                "float/bool detail tokens typed");
            string dir3 = FreshDir("c");
            BugMonitor.OverrideLogsDir = dir3;
            BugMonitor.RecordStructured("error",
                "general", "promo_probe0837", "failed",
                "promo probe failed",
                "checkCount=3.0 successfulWrites=5.0 " +
                "explicit=1.0 verified=0",
                0, null, "Excel", "16.0",
                "0123456789abcdef", true);
            BugMonitor.FlushPending();
            JObject doc3 = JObject.Parse(File.ReadAllText(
                BugMonitor.BugFilePath));
            JObject ev3 = null;
            foreach (JToken t in (JArray)doc3["events"])
                if (BugMonitor.SafeString(
                        ((JObject)t)["operation"]) ==
                    "promo_probe0837")
                    ev3 = (JObject)t;
            check(ev3 != null &&
                ev3["checkCount"] != null &&
                ev3["checkCount"].Type ==
                    JTokenType.Integer &&
                ev3["successfulWrites"] != null &&
                ev3["successfulWrites"].Type ==
                    JTokenType.Integer &&
                ev3["explicit"] != null &&
                ev3["explicit"].Type ==
                    JTokenType.Boolean &&
                ev3["verified"] != null &&
                ev3["verified"].Type ==
                    JTokenType.Boolean,
                "mon0837d27: mirror promotes integral-" +
                "float/bool detail tokens typed");

            // 4. >2^53 exact counts kept, float form
            // past 2^53 never invented.
            long big = 9007199254740993L; // 2^53 + 1
            var d4 = new JObject
            {
                ["event"] = "tool_execute_end",
                ["traceId"] = "0123456789abcdef",
                ["status"] = "failed",
                ["checkCount"] = big,
                ["successfulWrites"] =
                    "9007199254740995",
                ["failedWrites"] = 9007199254740992.0,
                ["detailChars"] = big
            };
            JObject rep4 = DiagnosticReport.Analyze(
                new List<JObject> { d4 });
            var tl4 = (JObject)rep4["requests"][0]
                ["timeline"][0];
            check(BugMonitor.SafeLong(
                    tl4["checkCount"], -1) == big &&
                BugMonitor.SafeLong(
                    tl4["successfulWrites"], -1) ==
                    9007199254740995L &&
                tl4["failedWrites"] == null &&
                BugMonitor.SafeLong(
                    tl4["detailChars"], -1) == big,
                "mon0837d27: exact >2^53 counts kept, " +
                "float past 2^53 dropped not rounded");
            long parsedBig;
            check(BugMonitor.TryIntegralField(
                    "checkCount", big, out parsedBig) &&
                parsedBig == big &&
                !BugMonitor.TryIntegralField(
                    "checkCount", 9007199254740992.0,
                    out parsedBig) &&
                !BugMonitor.TryIntegralField(
                    "threadId", big, out parsedBig),
                "mon0837d27: integral rule exact past " +
                "2^53 for counts, identity still capped");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = prevDir;
        }
    }
}
