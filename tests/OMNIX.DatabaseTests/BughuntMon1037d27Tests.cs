using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-27 10:37. Backlog: remaining
// generic particle families real producers emit
// (AiGateway boundSeconds=/stallSeconds=, checkFailures=,
// historyTurns=/toolCalls=, detailsVisible=/headerShown=/
// writeSucceeded=/providerPending=, nextOffset=/
// queryLength=) were still outside every typed class:
// (1) *Seconds/*Minutes duration-unit particles: no
//     integrity counter, no export, no promotion.
// (2) Plural count nouns *Errors/*Warnings/*Failures/
//     *Rows/*Items/*Records/*Turns/*Calls/*Attempts/
//     *Retries/*Requests likewise (named auditErrors/
//     auditWarnings keep their own counters).
// (3) Bool suffixes *Visible/*Enabled/*Succeeded/
//     *Attempted/*Shown/*Pending/*Available/*Activated/
//     *Collapsed/*Clicked/*Requested/*Offered likewise.
// (4) *Offset/*Length size/position particles likewise.
// Dedupe merge froze all of them at first occurrence.
internal static class BughuntMon1037d27Tests
{
    private static string FreshDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1037d27" + tag + "-" +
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
            "probe1037d27", "recorded", "trigger summary",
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

            // 1+2+4. Duration-unit, plural-count and
            // offset/length integrity.
            string dir1 = FreshDir("a");
            var a1 = Ev(now, 1, "a1");
            a1["boundSeconds"] = 1.5;
            a1["stallMinutes"] = -2;
            a1["checkFailures"] = "many";
            a1["historyTurns"] = true;
            a1["nextOffset"] = 0.5;
            a1["queryLength"] = -1;
            var a2 = Ev(now, 2, "a2");
            a2["boundSeconds"] = 90;
            a2["stallSeconds"] = "75.0";
            a2["checkFailures"] = 2;
            a2["toolCalls"] = "3";
            a2["nextOffset"] = 40;
            a2["queryLength"] = 12.0;
            // Named audit particles keep their own
            // counters, never double-counted generic.
            var a3 = Ev(now, 3, "a3");
            a3["auditErrors"] = 2.5;
            a3["auditWarnings"] = "many";
            SeedDoc(dir1, new JArray { a1, a2, a3 });
            JObject sum1 = SummaryOf(dir1);
            check(sum1 != null &&
                I(sum1, "invalidDurationUnitEvents") == 1 &&
                I(sum1, "invalidPluralCountEvents") == 1 &&
                I(sum1, "invalidOffsetLengthEvents") == 1 &&
                I(sum1, "invalidAuditErrorsEvents") == 1 &&
                I(sum1, "invalidAuditWarningsEvents") == 1,
                "mon1037d27: generic *Seconds/*Minutes, " +
                "plural-count and *Offset/*Length invalid " +
                "counted, integral forms valid, named " +
                "audit particles not double-counted");
            JObject integrity1 = IntegrityOf(dir1);
            check(integrity1 != null &&
                I(integrity1,
                    "invalidDurationUnitEvents") == 1 &&
                I(integrity1,
                    "invalidPluralCountEvents") == 1 &&
                I(integrity1,
                    "invalidOffsetLengthEvents") == 1 &&
                BugMonitor.SafeBool(
                    integrity1["imperfect"]),
                "mon1037d27: audit facet names duration-" +
                "unit/plural-count/offset-length integrity");

            // 3. Bool suffix integrity (aggregate).
            string dir2 = FreshDir("b");
            var b1 = Ev(now, 1, "b1");
            b1["detailsVisible"] = "maybe";
            b1["writeSucceeded"] = 0.5;
            b1["providerPending"] = "yes";
            var b2 = Ev(now, 2, "b2");
            b2["detailsVisible"] = true;
            b2["headerShown"] = "false";
            b2["writeAttempted"] = 1;
            b2["tabActivated"] = 0;
            SeedDoc(dir2, new JArray { b1, b2 });
            JObject sum2 = SummaryOf(dir2);
            check(sum2 != null &&
                I(sum2, "invalidBoolParticleEvents") == 1,
                "mon1037d27: generic bool suffixes " +
                "(*Visible/*Succeeded/*Pending) invalid " +
                "counted in bool aggregate, typed forms " +
                "valid");
            JObject integrity2 = IntegrityOf(dir2);
            check(integrity2 != null &&
                I(integrity2,
                    "invalidBoolParticleEvents") == 1 &&
                BugMonitor.SafeBool(
                    integrity2["imperfect"]),
                "mon1037d27: audit facet bool aggregate " +
                "covers generic bool suffixes");

            // 1b+2b+3b+4b. Export parity.
            var d1 = new JObject
            {
                ["event"] = "tool_execute_end",
                ["traceId"] = "0123456789abcdef",
                ["status"] = "failed",
                ["boundSeconds"] = 90,
                ["stallSeconds"] = "75.0",
                ["gapSeconds"] = 1.5,
                ["checkFailures"] = 2,
                ["historyTurns"] = "4",
                ["lostRows"] = -3,
                ["detailsVisible"] = true,
                ["headerShown"] = "false",
                ["writeSucceeded"] = "maybe",
                ["nextOffset"] = 40,
                ["queryLength"] = 12.0,
                ["badOffset"] = 0.5
            };
            JObject rep1 = DiagnosticReport.Analyze(
                new List<JObject> { d1 });
            var tl1 = (JObject)rep1["requests"][0]
                ["timeline"][0];
            var find1 = (JObject)rep1["requests"][0]
                ["findings"][0];
            check(BugMonitor.SafeLong(
                    tl1["boundSeconds"], -1) == 90 &&
                BugMonitor.SafeLong(
                    tl1["stallSeconds"], -1) == 75 &&
                tl1["gapSeconds"] == null &&
                BugMonitor.SafeLong(
                    tl1["checkFailures"], -1) == 2 &&
                BugMonitor.SafeLong(
                    tl1["historyTurns"], -1) == 4 &&
                tl1["lostRows"] == null &&
                BugMonitor.SafeBool(
                    tl1["detailsVisible"]) &&
                tl1["headerShown"] != null &&
                !BugMonitor.SafeBool(tl1["headerShown"]) &&
                tl1["writeSucceeded"] == null &&
                BugMonitor.SafeLong(
                    tl1["nextOffset"], -1) == 40 &&
                BugMonitor.SafeLong(
                    tl1["queryLength"], -1) == 12 &&
                tl1["badOffset"] == null &&
                BugMonitor.SafeLong(
                    find1["boundSeconds"], -1) == 90 &&
                BugMonitor.SafeLong(
                    find1["checkFailures"], -1) == 2 &&
                BugMonitor.SafeBool(
                    find1["detailsVisible"]) &&
                BugMonitor.SafeLong(
                    find1["nextOffset"], -1) == 40,
                "mon1037d27: export carries duration-unit/" +
                "plural-count/bool-suffix/offset-length, " +
                "fractional/negative/garbage dropped, " +
                "finding parity");

            // 5. Detail-token promotion on both monitors.
            string detail3 =
                "boundSeconds=90 stallSeconds=75 " +
                "checkFailures=2 historyTurns=4 " +
                "detailsVisible=true headerShown=false " +
                "writeSucceeded=true nextOffset=40 " +
                "queryLength=12 gapSeconds=1.5 " +
                "providerPending=maybe";
            var journal3 = new JObject();
            RuntimeDiagnosticJournal.AddStructuredFields(
                journal3, null, detail3);
            check(BugMonitor.SafeLong(
                    journal3["boundSeconds"], -1) == 90 &&
                journal3["boundSeconds"].Type ==
                    JTokenType.Integer &&
                BugMonitor.SafeLong(
                    journal3["checkFailures"], -1) == 2 &&
                BugMonitor.SafeLong(
                    journal3["historyTurns"], -1) == 4 &&
                BugMonitor.SafeBool(
                    journal3["detailsVisible"]) &&
                journal3["headerShown"] != null &&
                !BugMonitor.SafeBool(
                    journal3["headerShown"]) &&
                BugMonitor.SafeBool(
                    journal3["writeSucceeded"]) &&
                BugMonitor.SafeLong(
                    journal3["nextOffset"], -1) == 40 &&
                BugMonitor.SafeLong(
                    journal3["queryLength"], -1) == 12 &&
                BugMonitor.SafeString(
                    journal3["gapSeconds"]) == "1.5" &&
                BugMonitor.SafeString(
                    journal3["providerPending"]) == "maybe",
                "mon1037d27: journal promotes duration-" +
                "unit/plural/bool/offset detail tokens " +
                "typed, fractional/garbage stays visible");

            string dir3 = FreshDir("c");
            BugMonitor.OverrideLogsDir = dir3;
            BugMonitor.RecordStructured("error",
                "general", "generic_probe1037", "failed",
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
                    "generic_probe1037")
                    ev3 = (JObject)t;
            check(ev3 != null &&
                BugMonitor.SafeLong(
                    ev3["boundSeconds"], -1) == 90 &&
                ev3["boundSeconds"].Type ==
                    JTokenType.Integer &&
                BugMonitor.SafeLong(
                    ev3["checkFailures"], -1) == 2 &&
                BugMonitor.SafeBool(
                    ev3["detailsVisible"]) &&
                BugMonitor.SafeLong(
                    ev3["nextOffset"], -1) == 40 &&
                BugMonitor.SafeString(
                    ev3["gapSeconds"]) == "1.5",
                "mon1037d27: mirror promotes duration-" +
                "unit/plural/bool/offset detail tokens " +
                "typed like journal");

            // 6. Dedupe merge: latest usable repeat wins;
            // fractional/garbage repeat keeps evidence.
            string dir4 = FreshDir("d");
            BugMonitor.OverrideLogsDir = dir4;
            BugMonitor.RecordStructured("error",
                "general", "merge_probe1037", "failed",
                "merge probe failed",
                "boundSeconds=90 checkFailures=1 " +
                "detailsVisible=true nextOffset=10",
                0, null, "Excel", "16.0",
                "0123456789abcdef", true);
            BugMonitor.RecordStructured("error",
                "general", "merge_probe1037", "failed",
                "merge probe failed",
                "boundSeconds=30 checkFailures=5 " +
                "detailsVisible=false nextOffset=99",
                0, null, "Excel", "16.0",
                "0123456789abcdef", true);
            BugMonitor.RecordStructured("error",
                "general", "merge_probe1037", "failed",
                "merge probe failed",
                "boundSeconds=1.5 checkFailures=many " +
                "detailsVisible=maybe nextOffset=0.5",
                0, null, "Excel", "16.0",
                "0123456789abcdef", true);
            BugMonitor.FlushPending();
            JObject doc4 = JObject.Parse(File.ReadAllText(
                BugMonitor.BugFilePath));
            JObject ev4 = null;
            foreach (JToken t in (JArray)doc4["events"])
                if (BugMonitor.SafeString(
                        ((JObject)t)["operation"]) ==
                    "merge_probe1037")
                    ev4 = (JObject)t;
            check(ev4 != null &&
                I(ev4, "repeatCount") == 3 &&
                BugMonitor.SafeLong(
                    ev4["boundSeconds"], -1) == 30 &&
                BugMonitor.SafeLong(
                    ev4["checkFailures"], -1) == 5 &&
                ev4["detailsVisible"] != null &&
                !BugMonitor.SafeBool(
                    ev4["detailsVisible"]) &&
                BugMonitor.SafeLong(
                    ev4["nextOffset"], -1) == 99,
                "mon1037d27: dedupe merge new generic " +
                "families latest usable wins, fractional/" +
                "garbage repeat keeps measured evidence");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = prevDir;
        }
    }
}
