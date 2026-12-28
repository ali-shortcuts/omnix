using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-27 07:37. Backlog:
// (1) DiagnosticReport.Clean still rounded fractional
//     seq/durationMs/thread/processId (and hresult)
//     into invented evidence; only elapsedMs had the
//     integral rule. Integral string/float forms stay
//     valid, fractional/garbage/bool drop, integral
//     negative durationMs stays capped+stamped.
// (2) Dedupe copied phaseElapsedMs verbatim: a
//     fractional/garbage repeat overwrote the measured
//     cumulative wait, an over-cap repeat stayed
//     uncapped and phaseElapsedMsCapped never
//     propagated. Same truncation class in the
//     waitMs/previousElapsedMs/durationMs merges.
// (3) Session reuse across processes was invisible:
//     one sessionId carried by two processIds (a
//     per-process identity reused/copied) counted
//     nowhere, and processId itself had no
//     missing/invalid integrity classes.
internal static class BughuntMon0737d27Tests
{
    private static string FreshDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0737d27" + tag + "-" +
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
            "probe0737d27", "recorded", "trigger summary",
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

    private static JObject TimelineOf(JObject raw)
    {
        JObject rep = DiagnosticReport.Analyze(
            new List<JObject> { raw });
        return (JObject)rep["requests"][0]["timeline"][0];
    }

    private static JObject DiagEv()
    {
        return new JObject
        {
            ["event"] = "tool_execute_end",
            ["traceId"] = "0123456789abcdef",
            ["tool"] = "insert_formula",
            ["status"] = "failed"
        };
    }

    public static void Run(Action<bool, string> check)
    {
        string prevDir = BugMonitor.OverrideLogsDir;
        try
        {
            DateTime now = DateTime.UtcNow;

            // 1a. Fractional seq/duration/thread/
            // process/hresult dropped, never rounded.
            JObject bad = DiagEv();
            bad["seq"] = 1.5;
            bad["durationMs"] = "99.5";
            bad["thread"] = 3.7;
            bad["processId"] = "42.5";
            bad["hresult"] = -2147467259.5;
            JObject tlBad = TimelineOf(bad);
            check(tlBad["seq"] == null &&
                tlBad["durationMs"] == null &&
                tlBad["thread"] == null &&
                tlBad["processId"] == null &&
                tlBad["hresult"] == null,
                "mon0737d27: fractional seq/duration/" +
                "thread/process/hresult dropped from " +
                "diagnostic export");

            // 1b. Integral string/float forms kept;
            // garbage/bool dropped; integral negative
            // duration capped+stamped, fractional
            // negative dropped unstamped.
            JObject ok = DiagEv();
            ok["seq"] = "7";
            ok["durationMs"] = 250.0;
            ok["thread"] = "3";
            ok["processId"] = 42.0;
            ok["hresult"] = "-2147467259";
            JObject tlOk = TimelineOf(ok);
            check(BugMonitor.SafeLong(tlOk["seq"], -1) == 7 &&
                BugMonitor.SafeLong(
                    tlOk["durationMs"], -1) == 250 &&
                BugMonitor.SafeLong(
                    tlOk["thread"], -1) == 3 &&
                BugMonitor.SafeLong(
                    tlOk["processId"], -1) == 42 &&
                BugMonitor.SafeLong(
                    tlOk["hresult"], 0) == -2147467259L,
                "mon0737d27: integral string/float seq/" +
                "duration/thread/process/hresult kept");
            JObject neg = DiagEv();
            neg["durationMs"] = -5;
            JObject tlNeg = TimelineOf(neg);
            check(BugMonitor.SafeLong(
                    tlNeg["durationMs"], -1) == 0 &&
                BugMonitor.SafeBool(
                    tlNeg["durationMsCapped"]),
                "mon0737d27: integral negative duration " +
                "capped+stamped in export");
            JObject negFrac = DiagEv();
            negFrac["durationMs"] = -0.5;
            negFrac["seq"] = true;
            negFrac["processId"] = "abc";
            JObject tlNegFrac = TimelineOf(negFrac);
            check(tlNegFrac["durationMs"] == null &&
                tlNegFrac["durationMsCapped"] == null &&
                tlNegFrac["seq"] == null &&
                tlNegFrac["processId"] == null,
                "mon0737d27: fractional negative/bool/" +
                "garbage dropped unstamped in export");

            // 2a. Dedupe: fractional/garbage
            // phaseElapsedMs repeat keeps the measured
            // value; over-cap repeat caps + stamps.
            string dir2 = FreshDir("b");
            BugMonitor.OverrideLogsDir = dir2;
            BugMonitor.RecordStructured("error",
                "general", "wait_probe0737", "failed",
                "wait probe failed",
                "waitingFor=model phaseElapsedMs=5000",
                0, null, "Excel", "16.0",
                "0123456789abcdef", true);
            BugMonitor.RecordStructured("error",
                "general", "wait_probe0737", "failed",
                "wait probe failed",
                "waitingFor=model phaseElapsedMs=99.5",
                0, null, "Excel", "16.0",
                "0123456789abcdef", true);
            BugMonitor.RecordStructured("error",
                "general", "wait_probe0737", "failed",
                "wait probe failed",
                "waitingFor=model phaseElapsedMs=abc",
                0, null, "Excel", "16.0",
                "0123456789abcdef", true);
            BugMonitor.FlushPending();
            JObject doc2 = JObject.Parse(File.ReadAllText(
                BugMonitor.BugFilePath));
            JObject ev2 = null;
            foreach (JToken t in (JArray)doc2["events"])
                if (BugMonitor.SafeString(
                        ((JObject)t)["operation"]) ==
                    "wait_probe0737")
                    ev2 = (JObject)t;
            check(ev2 != null &&
                I(ev2, "repeatCount") == 3 &&
                BugMonitor.SafeLong(
                    ev2["phaseElapsedMs"], -1) == 5000 &&
                BugMonitor.SafeLong(
                    ev2["waitMs"], -1) == 5000,
                "mon0737d27: fractional/garbage dedupe " +
                "repeat keeps measured phaseElapsedMs");
            BugMonitor.RecordStructured("error",
                "general", "wait_probe0737", "failed",
                "wait probe failed",
                "waitingFor=model " +
                "phaseElapsedMs=99999999999",
                0, null, "Excel", "16.0",
                "0123456789abcdef", true);
            BugMonitor.FlushPending();
            doc2 = JObject.Parse(File.ReadAllText(
                BugMonitor.BugFilePath));
            ev2 = null;
            foreach (JToken t in (JArray)doc2["events"])
                if (BugMonitor.SafeString(
                        ((JObject)t)["operation"]) ==
                    "wait_probe0737")
                    ev2 = (JObject)t;
            check(ev2 != null &&
                BugMonitor.SafeLong(
                    ev2["phaseElapsedMs"], -1) ==
                    BugMonitor.MaxDurationMs &&
                BugMonitor.SafeBool(
                    ev2["phaseElapsedMsCapped"]),
                "mon0737d27: over-cap dedupe repeat " +
                "phaseElapsedMs capped+stamped");

            // 2b. Fractional waitMs/previousElapsedMs
            // repeats do not truncate into the totals.
            string dir3 = FreshDir("c");
            BugMonitor.OverrideLogsDir = dir3;
            BugMonitor.RecordStructured("error",
                "general", "wait2_probe0737", "failed",
                "wait2 probe failed",
                "waitMs=1000 previousElapsedMs=2000",
                0, null, "Excel", "16.0",
                "0123456789abcdef", true);
            BugMonitor.RecordStructured("error",
                "general", "wait2_probe0737", "failed",
                "wait2 probe failed",
                "waitMs=99.5 previousElapsedMs=10.5",
                0, null, "Excel", "16.0",
                "0123456789abcdef", true);
            BugMonitor.FlushPending();
            JObject doc3 = JObject.Parse(File.ReadAllText(
                BugMonitor.BugFilePath));
            JObject ev3 = null;
            foreach (JToken t in (JArray)doc3["events"])
                if (BugMonitor.SafeString(
                        ((JObject)t)["operation"]) ==
                    "wait2_probe0737")
                    ev3 = (JObject)t;
            check(ev3 != null &&
                I(ev3, "repeatCount") == 2 &&
                BugMonitor.SafeLong(
                    ev3["waitMs"], -1) == 1000 &&
                BugMonitor.SafeLong(
                    ev3["previousElapsedMs"], -1) == 2000,
                "mon0737d27: fractional wait/previous " +
                "dedupe repeat not truncated into totals");

            // 3. Session reuse across processes +
            // processId integrity classes.
            string dir4 = FreshDir("d");
            var e4 = new JArray();
            var p1 = Ev(now, 1, "p1");
            p1["processId"] = 111;
            e4.Add(p1);
            var p2 = Ev(now, 2, "p2");
            p2["processId"] = 222;
            e4.Add(p2);
            var p3 = Ev(now, 3, "p3");
            p3["processId"] = 111;
            e4.Add(p3);
            var p4 = Ev(now, 4, "p4");
            p4["sessionId"] = "sess-b";
            p4["processId"] = 222;
            e4.Add(p4);
            var p5 = Ev(now, 5, "p5");
            p5["sessionId"] = "sess-c";
            e4.Add(p5);
            var p6 = Ev(now, 6, "p6");
            p6["sessionId"] = "sess-c";
            p6["processId"] = 333;
            e4.Add(p6);
            var p7 = Ev(now, 7, "p7");
            p7["sessionId"] = "sess-d";
            p7["processId"] = "444";
            e4.Add(p7);
            var p8 = Ev(now, 8, "p8");
            p8["sessionId"] = "sess-d";
            p8["processId"] = 444.0;
            e4.Add(p8);
            var p9 = Ev(now, 9, "p9");
            p9["sessionId"] = "sess-e";
            p9["processId"] = "abc";
            e4.Add(p9);
            var p10 = Ev(now, 10, "p10");
            p10["sessionId"] = "sess-e";
            p10["processId"] = 555;
            e4.Add(p10);
            var p11 = Ev(now, 11, "p11");
            p11["sessionId"] = "sess-f";
            p11["processId"] = 0;
            e4.Add(p11);
            var p12 = Ev(now, 12, "p12");
            p12["sessionId"] = "sess-g";
            p12["processId"] = 12.5;
            e4.Add(p12);
            SeedDoc(dir4, e4);
            JObject sum4 = SummaryOf(dir4);
            check(sum4 != null &&
                I(sum4, "crossProcessSessionEvents") == 1 &&
                I(sum4, "missingProcessIdEvents") == 1 &&
                I(sum4, "invalidProcessIdEvents") == 3,
                "mon0737d27: cross-process session reuse " +
                "and processId classes counted");
            JObject integrity4 = IntegrityOf(dir4);
            check(integrity4 != null &&
                I(integrity4,
                    "crossProcessSessionEvents") == 1 &&
                I(integrity4,
                    "missingProcessIdEvents") == 1 &&
                I(integrity4,
                    "invalidProcessIdEvents") == 3 &&
                BugMonitor.SafeBool(
                    integrity4["imperfect"]),
                "mon0737d27: audit facet names session/" +
                "process integrity, imperfect");

            // 3b. Missing processId alone is legacy,
            // never imperfect by itself.
            string dir5 = FreshDir("e");
            var q1 = Ev(now, 1, "q1");
            SeedDoc(dir5, new JArray { q1 });
            JObject integrity5 = IntegrityOf(dir5);
            check(integrity5 != null &&
                I(integrity5,
                    "missingProcessIdEvents") == 1 &&
                I(integrity5,
                    "invalidProcessIdEvents") == 0 &&
                I(integrity5,
                    "crossProcessSessionEvents") == 0 &&
                !BugMonitor.SafeBool(
                    integrity5["imperfect"]),
                "mon0737d27: missing processId legacy " +
                "only");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = prevDir;
        }
    }
}
