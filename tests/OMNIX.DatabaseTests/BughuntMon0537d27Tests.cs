using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-27 05:37. Fresh hunt:
// (1) activityCorrelation silently dropped activity /
//     activity_display events with missing, zero,
//     negative or garbage activityId and display events
//     with a status other than shown/not_shown, and
//     set-collapsed duplicate emissions/displays: the
//     correlation counts could not reconcile with the
//     activity events actually in the document.
// (2) lastSeenUtc (the dedupe effective time) had no
//     integrity class at all: invalid / future /
//     before-tsUtc values were counted nowhere, so a
//     future lastSeenUtc driving lastTsUtc (chronology
//     floor, mon2037a) was named nowhere.
// (3) repeatCount present but zero/negative/garbage/
//     fractional silently read as 1, so
//     failureOccurrences/repeatCountTotal understated
//     with the corruption named nowhere.
internal static class BughuntMon0537d27Tests
{
    private static string FreshDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0537d27" + tag + "-" +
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
        string op, string status, string severity)
    {
        return new JObject
        {
            ["seq"] = seq,
            ["tsUtc"] = now.ToString("o"),
            ["sessionId"] = "sess-a",
            ["severity"] = severity,
            ["category"] = "general",
            ["operation"] = op,
            ["status"] = status,
            ["host"] = "Excel",
            ["summary"] = "ev " + op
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
        JObject export = BugMonitor.BuildSendableReport();
        var monitor = export["monitor"] as JObject;
        return monitor == null ? null
            : monitor["summary"] as JObject;
    }

    public static void Run(Action<bool, string> check)
    {
        string prevDir = BugMonitor.OverrideLogsDir;
        DateTime now = DateTime.UtcNow;
        try
        {
            // 1. Activity correlation reconciles.
            string dir1 = FreshDir("a");
            var e1 = new JArray();
            long seq = 0;
            var emit1 = Ev(now, ++seq, "activity",
                "emitted", "info");
            emit1["activityId"] = 7;
            e1.Add(emit1);
            var emitDup = Ev(now, ++seq, "activity",
                "emitted", "info");
            emitDup["activityId"] = 7;
            e1.Add(emitDup);
            var emitMissing = Ev(now, ++seq, "activity",
                "emitted", "info");
            e1.Add(emitMissing);
            var emitNeg = Ev(now, ++seq, "activity",
                "emitted", "info");
            emitNeg["activityId"] = -3;
            e1.Add(emitNeg);
            var emitGarbage = Ev(now, ++seq, "activity",
                "emitted", "info");
            emitGarbage["activityId"] = "abc";
            e1.Add(emitGarbage);
            var shown = Ev(now, ++seq, "activity_display",
                "shown", "info");
            shown["activityId"] = 7;
            e1.Add(shown);
            var shownDup = Ev(now, ++seq,
                "activity_display", "shown", "info");
            shownDup["activityId"] = 7;
            e1.Add(shownDup);
            var weird = Ev(now, ++seq, "activity_display",
                "maybe", "info");
            weird["activityId"] = 9;
            e1.Add(weird);
            var shownNoId = Ev(now, ++seq,
                "activity_display", "shown", "info");
            e1.Add(shownNoId);
            SeedDoc(dir1, e1);
            JObject sum1 = SummaryOf(dir1);
            var corr = sum1 == null ? null
                : sum1["activityCorrelation"] as JObject;
            check(corr != null &&
                I(corr, "emittedEvents") == 5 &&
                I(corr, "displayEvents") == 4 &&
                I(corr, "emitted") == 1 &&
                I(corr, "shown") == 1 &&
                I(corr, "missingActivityIdEvents") == 2 &&
                I(corr, "invalidActivityIdEvents") == 2 &&
                I(corr, "unknownDisplayStatusEvents") == 1 &&
                I(corr, "duplicateEmittedEvents") == 1 &&
                I(corr, "duplicateDisplayEvents") == 1,
                "mon0537d27: activity correlation reconciles");

            // 2. lastSeenUtc integrity + future times do
            // not poison first/last.
            string dir2 = FreshDir("b");
            var e2 = new JArray();
            var ok = Ev(now, 1, "save", "failed", "error");
            ok["lastSeenUtc"] =
                now.AddMinutes(5).ToString("o");
            e2.Add(ok);
            var badSeen = Ev(now, 2, "save", "failed",
                "error");
            badSeen["lastSeenUtc"] = "not-a-time";
            e2.Add(badSeen);
            var futureSeen = Ev(now, 3, "save", "failed",
                "error");
            futureSeen["lastSeenUtc"] =
                now.AddDays(30).ToString("o");
            e2.Add(futureSeen);
            var earlySeen = Ev(now, 4, "save", "failed",
                "error");
            earlySeen["lastSeenUtc"] =
                now.AddHours(-2).ToString("o");
            e2.Add(earlySeen);
            var futureTs = Ev(now.AddDays(30), 5, "save",
                "failed", "error");
            e2.Add(futureTs);
            SeedDoc(dir2, e2);
            JObject sum2 = SummaryOf(dir2);
            DateTime lastParsed;
            bool lastOk = sum2 != null &&
                DateTime.TryParse(
                    BugMonitor.SafeString(sum2["lastTsUtc"]),
                    out lastParsed) &&
                lastParsed > now.AddDays(29);
            check(sum2 != null &&
                I(sum2, "invalidLastSeenEvents") == 1 &&
                I(sum2, "futureLastSeenEvents") == 1 &&
                I(sum2, "lastSeenBeforeTsEvents") == 1 &&
                I(sum2, "futureTsEvents") == 1 && lastOk,
                "mon0537d27: lastSeen integrity counters");

            // Audit facet names the new imperfections.
            BugMonitorAudit.ResetForTests();
            JObject report = BugMonitorAudit.Audit(
                null, null, null, null, null, null);
            var integrity = report["eventIntegrity"]
                as JObject;
            check(integrity != null &&
                I(integrity, "invalidLastSeenEvents") == 1 &&
                I(integrity, "futureLastSeenEvents") == 1 &&
                I(integrity, "lastSeenBeforeTsEvents") == 1 &&
                BugMonitor.SafeBool(integrity["imperfect"]) &&
                BugMonitor.SafeString(report["overall"]) !=
                    "pass",
                "mon0537d27: audit lastSeen facet blocks pass");

            // 3. repeatCount integrity.
            string dir3 = FreshDir("c");
            var e3 = new JArray();
            var rOk = Ev(now, 1, "save", "failed", "error");
            rOk["repeatCount"] = 4;
            e3.Add(rOk);
            var rZero = Ev(now, 2, "save", "failed",
                "error");
            rZero["repeatCount"] = 0;
            e3.Add(rZero);
            var rNeg = Ev(now, 3, "save", "failed",
                "error");
            rNeg["repeatCount"] = -5;
            e3.Add(rNeg);
            var rGarbage = Ev(now, 4, "save", "failed",
                "error");
            rGarbage["repeatCount"] = "many";
            e3.Add(rGarbage);
            var rFrac = Ev(now, 5, "save", "failed",
                "error");
            rFrac["repeatCount"] = 2.5;
            e3.Add(rFrac);
            var rAbsent = Ev(now, 6, "save", "failed",
                "error");
            e3.Add(rAbsent);
            var rString = Ev(now, 7, "save", "failed",
                "error");
            rString["repeatCount"] = "3";
            e3.Add(rString);
            SeedDoc(dir3, e3);
            JObject sum3 = SummaryOf(dir3);
            check(sum3 != null &&
                I(sum3, "invalidRepeatCountEvents") == 4 &&
                I(sum3, "failureCount") == 7 &&
                I(sum3, "failureOccurrences") ==
                    4 + 1 + 1 + 1 + 1 + 1 + 3 &&
                I(sum3, "repeatCountTotal") == 3 + 2,
                "mon0537d27: repeatCount integrity counters");
            BugMonitorAudit.ResetForTests();
            JObject report3 = BugMonitorAudit.Audit(
                null, null, null, null, null, null);
            var integrity3 = report3["eventIntegrity"]
                as JObject;
            check(integrity3 != null &&
                I(integrity3, "invalidRepeatCountEvents") ==
                    4 &&
                BugMonitor.SafeBool(
                    integrity3["imperfect"]),
                "mon0537d27: audit repeatCount facet");

            // Guard: clean doc stays clean.
            string dir4 = FreshDir("d");
            var e4 = new JArray();
            var clean = Ev(now, 1, "activity", "emitted",
                "info");
            clean["activityId"] = 1;
            clean["repeatCount"] = 1;
            e4.Add(clean);
            var cleanShown = Ev(now, 2,
                "activity_display", "shown", "info");
            cleanShown["activityId"] = 1;
            e4.Add(cleanShown);
            SeedDoc(dir4, e4);
            JObject sum4 = SummaryOf(dir4);
            var corr4 = sum4 == null ? null
                : sum4["activityCorrelation"] as JObject;
            check(sum4 != null && corr4 != null &&
                I(sum4, "invalidLastSeenEvents") == 0 &&
                I(sum4, "futureLastSeenEvents") == 0 &&
                I(sum4, "lastSeenBeforeTsEvents") == 0 &&
                I(sum4, "invalidRepeatCountEvents") == 0 &&
                I(corr4, "missingActivityIdEvents") == 0 &&
                I(corr4, "invalidActivityIdEvents") == 0 &&
                I(corr4, "unknownDisplayStatusEvents") == 0 &&
                I(corr4, "matchedShown") == 1,
                "mon0537d27 guard: clean doc clean");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = prevDir;
            // Do not leak audit/trace state into the
            // next suite in the monitor shard.
            BugMonitorAudit.ResetForTests();
        }
    }
}
