using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-27 08:07. Backlog:
// (1) threadId had no integrity classes at all and
//     lastFailure dropped thread/process identity
//     while a fractional seq was truncated into it.
// (2) activityId fractional truncated/rounded in
//     correlation (7.5 emitted matched shown 7, the
//     detail token activityId=8.5 matched 8).
// (3) stepIndex/stepCount/attempt fractional values
//     were truncated into lastFailure, overwrote the
//     measured dedupe evidence verbatim and were
//     counted nowhere.
// (4) DiagnosticReport counts rounded near-integral
//     fractions (epsilon), *Chars dropped integral
//     float/string forms counts kept, activityId=0
//     exported, and fractional bool particles
//     (verified=0.5) truncated to a boolean.
internal static class BughuntMon0807d27Tests
{
    private static string FreshDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0807d27" + tag + "-" +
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
            "probe0807d27", "recorded", "trigger summary",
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

    public static void Run(Action<bool, string> check)
    {
        string prevDir = BugMonitor.OverrideLogsDir;
        try
        {
            DateTime now = DateTime.UtcNow;

            // 1. threadId integrity classes.
            string dir1 = FreshDir("a");
            var e1 = new JArray();
            e1.Add(Ev(now, 1, "t1"));
            var t2 = Ev(now, 2, "t2"); t2["threadId"] = 5;
            e1.Add(t2);
            var t3 = Ev(now, 3, "t3");
            t3["threadId"] = "6"; e1.Add(t3);
            var t4 = Ev(now, 4, "t4");
            t4["threadId"] = 7.0; e1.Add(t4);
            var t5 = Ev(now, 5, "t5");
            t5["threadId"] = 8.5; e1.Add(t5);
            var t6 = Ev(now, 6, "t6");
            t6["threadId"] = "abc"; e1.Add(t6);
            var t7 = Ev(now, 7, "t7");
            t7["threadId"] = true; e1.Add(t7);
            var t8 = Ev(now, 8, "t8");
            t8["threadId"] = 0; e1.Add(t8);
            var t9 = Ev(now, 9, "t9");
            t9["threadId"] = -3; e1.Add(t9);
            SeedDoc(dir1, e1);
            JObject sum1 = SummaryOf(dir1);
            check(sum1 != null &&
                I(sum1, "missingThreadIdEvents") == 1 &&
                I(sum1, "invalidThreadIdEvents") == 5,
                "mon0807d27: threadId missing/invalid " +
                "counted, integral forms valid");
            JObject integrity1 = IntegrityOf(dir1);
            check(integrity1 != null &&
                I(integrity1, "missingThreadIdEvents") == 1 &&
                I(integrity1, "invalidThreadIdEvents") == 5 &&
                BugMonitor.SafeBool(
                    integrity1["imperfect"]),
                "mon0807d27: audit facet names threadId " +
                "integrity, imperfect");

            // 1b. Missing threadId alone is legacy.
            string dir1b = FreshDir("b");
            SeedDoc(dir1b, new JArray { Ev(now, 1, "q1") });
            JObject integrity1b = IntegrityOf(dir1b);
            check(integrity1b != null &&
                I(integrity1b, "missingThreadIdEvents") == 1 &&
                I(integrity1b, "invalidThreadIdEvents") == 0 &&
                !BugMonitor.SafeBool(
                    integrity1b["imperfect"]),
                "mon0807d27: missing threadId legacy only");

            // 2. activityId fractional never correlates.
            string dir2 = FreshDir("c");
            var e2 = new JArray();
            var a1 = Ev(now, 1, "a1");
            a1["operation"] = "activity";
            a1["activityId"] = 7.5; e2.Add(a1);
            var a2 = Ev(now, 2, "a2");
            a2["operation"] = "activity";
            a2["detail"] = "activityId=8.5"; e2.Add(a2);
            var a3 = Ev(now, 3, "a3");
            a3["operation"] = "activity";
            a3["activityId"] = "9"; e2.Add(a3);
            var a4 = Ev(now, 4, "a4");
            a4["operation"] = "activity_display";
            a4["status"] = "shown";
            a4["activityId"] = 9; e2.Add(a4);
            var a5 = Ev(now, 5, "a5");
            a5["operation"] = "activity_display";
            a5["status"] = "shown";
            a5["activityId"] = 7; e2.Add(a5);
            var a6 = Ev(now, 6, "a6");
            a6["operation"] = "activity";
            a6["activityId"] = true; e2.Add(a6);
            SeedDoc(dir2, e2);
            JObject sum2 = SummaryOf(dir2);
            var corr = sum2 == null ? null
                : sum2["activityCorrelation"] as JObject;
            check(corr != null &&
                I(corr, "invalidActivityIdEvents") == 3 &&
                I(corr, "missingActivityIdEvents") == 0 &&
                I(corr, "emitted") == 1 &&
                I(corr, "shown") == 2 &&
                I(corr, "matchedShown") == 1 &&
                I(corr, "displayWithoutEmission") == 1,
                "mon0807d27: fractional/bool activityId " +
                "invalid, never truncated into correlation");

            // 3. stepIndex/stepCount/attempt integrity.
            string dir3 = FreshDir("d");
            var s1 = Ev(now, 1, "s1");
            s1["stepIndex"] = 1.5;
            s1["stepCount"] = "x";
            s1["attempt"] = true;
            var s2 = Ev(now, 2, "s2");
            s2["stepIndex"] = "2";
            s2["stepCount"] = 5.0;
            s2["attempt"] = 1;
            var s3 = Ev(now, 3, "s3");
            s3["stepIndex"] = -1;
            SeedDoc(dir3, new JArray { s1, s2, s3 });
            JObject sum3 = SummaryOf(dir3);
            check(sum3 != null &&
                I(sum3, "invalidStepIndexEvents") == 2 &&
                I(sum3, "invalidStepCountEvents") == 1 &&
                I(sum3, "invalidAttemptEvents") == 1,
                "mon0807d27: fractional/garbage/bool/" +
                "negative step particles counted");
            JObject integrity3 = IntegrityOf(dir3);
            check(integrity3 != null &&
                I(integrity3, "invalidStepIndexEvents") == 2 &&
                I(integrity3, "invalidStepCountEvents") == 1 &&
                I(integrity3, "invalidAttemptEvents") == 1 &&
                BugMonitor.SafeBool(
                    integrity3["imperfect"]),
                "mon0807d27: audit facet names step " +
                "integrity, imperfect");

            // 3b. lastFailure: fractional typed fields
            // dropped (never truncated), thread/process
            // identity carried only when integral.
            string dir4 = FreshDir("e");
            var f1 = Ev(now, 1, "f1");
            f1["severity"] = "error";
            f1["status"] = "failed";
            f1["seq"] = 1.5;
            f1["threadId"] = 3.5;
            f1["processId"] = "42.5";
            f1["activityId"] = 7.5;
            f1["stepIndex"] = 2.5;
            f1["stepCount"] = "5.5";
            f1["attempt"] = true;
            f1["checkCount"] = 4.5;
            f1["successfulWrites"] = 10.5;
            f1["failedWrites"] = "1.5";
            f1["hresult"] = -2147467259.5;
            f1["detailChars"] = 99.5;
            f1["verified"] = 0.5;
            SeedDoc(dir4, new JArray { f1 });
            JObject sum4 = SummaryOf(dir4);
            var lf4 = sum4 == null ? null
                : sum4["lastFailure"] as JObject;
            check(lf4 != null &&
                (lf4["seq"] == null ||
                 lf4["seq"].Type == JTokenType.Null) &&
                lf4["threadId"] == null &&
                lf4["processId"] == null &&
                lf4["activityId"] == null &&
                lf4["stepIndex"] == null &&
                lf4["stepCount"] == null &&
                lf4["attempt"] == null &&
                lf4["checkCount"] == null &&
                lf4["successfulWrites"] == null &&
                lf4["failedWrites"] == null &&
                lf4["hresult"] == null &&
                lf4["detailChars"] == null &&
                lf4["verified"] == null,
                "mon0807d27: fractional typed fields " +
                "dropped from lastFailure, not truncated");

            string dir5 = FreshDir("f");
            var f2 = Ev(now, 1, "f2");
            f2["severity"] = "error";
            f2["status"] = "failed";
            f2["seq"] = "9";
            f2["threadId"] = "11";
            f2["processId"] = 12.0;
            f2["activityId"] = 7.0;
            f2["stepIndex"] = "2";
            f2["stepCount"] = 5.0;
            f2["attempt"] = "1";
            f2["verified"] = "1.0";
            SeedDoc(dir5, new JArray { f2 });
            JObject sum5 = SummaryOf(dir5);
            var lf5 = sum5 == null ? null
                : sum5["lastFailure"] as JObject;
            check(lf5 != null &&
                BugMonitor.SafeLong(lf5["seq"], -1) == 9 &&
                BugMonitor.SafeLong(
                    lf5["threadId"], -1) == 11 &&
                BugMonitor.SafeLong(
                    lf5["processId"], -1) == 12 &&
                BugMonitor.SafeLong(
                    lf5["activityId"], -1) == 7 &&
                BugMonitor.SafeLong(
                    lf5["stepIndex"], -1) == 2 &&
                BugMonitor.SafeLong(
                    lf5["stepCount"], -1) == 5 &&
                BugMonitor.SafeLong(
                    lf5["attempt"], -1) == 1 &&
                BugMonitor.SafeBool(lf5["verified"]),
                "mon0807d27: integral string/float typed " +
                "fields kept in lastFailure with " +
                "thread/process identity");

            // 3c. Dedupe: fractional repeat keeps the
            // measured step/activity/write evidence.
            string dir6 = FreshDir("g");
            BugMonitor.OverrideLogsDir = dir6;
            BugMonitor.RecordStructured("error",
                "general", "step_probe0807", "failed",
                "step probe failed",
                "stepIndex=2 stepCount=5 attempt=1 " +
                "activityId=7 checkCount=3 " +
                "successfulWrites=10 failedWrites=1",
                0, null, "Excel", "16.0",
                "0123456789abcdef", true);
            BugMonitor.RecordStructured("error",
                "general", "step_probe0807", "failed",
                "step probe failed",
                "stepIndex=2.5 stepCount=5.5 attempt=1.5 " +
                "activityId=7.5 checkCount=3.5 " +
                "successfulWrites=5.5 failedWrites=9.5",
                0, null, "Excel", "16.0",
                "0123456789abcdef", true);
            BugMonitor.FlushPending();
            JObject doc6 = JObject.Parse(File.ReadAllText(
                BugMonitor.BugFilePath));
            JObject ev6 = null;
            foreach (JToken t in (JArray)doc6["events"])
                if (BugMonitor.SafeString(
                        ((JObject)t)["operation"]) ==
                    "step_probe0807")
                    ev6 = (JObject)t;
            check(ev6 != null &&
                I(ev6, "repeatCount") == 2 &&
                BugMonitor.SafeLong(
                    ev6["stepIndex"], -1) == 2 &&
                BugMonitor.SafeLong(
                    ev6["stepCount"], -1) == 5 &&
                BugMonitor.SafeLong(
                    ev6["attempt"], -1) == 1 &&
                BugMonitor.SafeLong(
                    ev6["activityId"], -1) == 7 &&
                BugMonitor.SafeLong(
                    ev6["checkCount"], -1) == 3 &&
                BugMonitor.SafeLong(
                    ev6["successfulWrites"], -1) == 10 &&
                BugMonitor.SafeLong(
                    ev6["failedWrites"], -1) == 1,
                "mon0807d27: fractional dedupe repeat " +
                "keeps measured step/activity/write " +
                "evidence");

            // 4. DiagnosticReport bool/string counts.
            var d1 = new JObject
            {
                ["event"] = "tool_execute_end",
                ["traceId"] = "0123456789abcdef",
                ["tool"] = "insert_formula",
                ["status"] = "failed",
                ["successfulWrites"] = true,
                ["failedWrites"] = "2.5",
                ["activityId"] = 0,
                ["stepIndex"] = 1.9999999,
                ["stepCount"] = "3.0",
                ["attempt"] = 2.0,
                ["checkCount"] = "4",
                ["detailChars"] = 5.0,
                ["originalChars"] = "6.0",
                ["recordedChars"] = true,
                ["verified"] = 0.5,
                ["explicit"] = "1.0",
                ["critical"] = 1.5
            };
            JObject tl1 = TimelineOf(d1);
            check(tl1["successfulWrites"] == null &&
                tl1["failedWrites"] == null &&
                tl1["activityId"] == null &&
                tl1["stepIndex"] == null &&
                BugMonitor.SafeLong(
                    tl1["stepCount"], -1) == 3 &&
                BugMonitor.SafeLong(
                    tl1["attempt"], -1) == 2 &&
                BugMonitor.SafeLong(
                    tl1["checkCount"], -1) == 4 &&
                BugMonitor.SafeLong(
                    tl1["detailChars"], -1) == 5 &&
                BugMonitor.SafeLong(
                    tl1["originalChars"], -1) == 6 &&
                tl1["recordedChars"] == null &&
                tl1["verified"] == null &&
                BugMonitor.SafeBool(tl1["explicit"]) &&
                tl1["critical"] == null,
                "mon0807d27: export counts exact integral " +
                "(bool/fractional/epsilon dropped, " +
                "integral string/float kept, fractional " +
                "bool dropped)");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = prevDir;
        }
    }
}
