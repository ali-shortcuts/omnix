using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-27 09:37. Backlog:
// (1) Generic *Omitted/*Count typed particles (and
//     *Persisted/*Queued bool stamps) present-but-
//     unusable counted nowhere; only the named few
//     had integrity classes.
// (2) Export parity: breadcrumbsOmitted was in the
//     Finding whitelist but Clean never produced it;
//     innerExceptionsOmitted/clockSkewMs and generic
//     *Omitted/*Count particles dropped from export.
// (3) Worse-evidence-wins for the outcome particle:
//     outcome=success overrode verified=false /
//     failedWrites>0 / failed status in summary
//     outcomeCounts and in the DiagnosticReport
//     export (no ambiguous/failure finding).
internal static class BughuntMon0937d27Tests
{
    private static string FreshDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0937d27" + tag + "-" +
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
            "probe0937d27", "recorded", "trigger summary",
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

            // 1. Generic suffix-particle integrity.
            string dir1 = FreshDir("a");
            var t1 = Ev(now, 1, "t1");
            t1["omittedFindings"] = 1.5;
            t1["rootCausesOmitted"] = -2;
            t1["disagreementCount"] = "many";
            t1["failureCount"] = true;
            t1["auditPersisted"] = "maybe";
            t1["reportQueued"] = 0.5;
            var t2 = Ev(now, 2, "t2");
            t2["omittedFindings"] = 3;
            t2["rootCausesOmitted"] = "0";
            t2["disagreementCount"] = 2.0;
            t2["failureCount"] = 1;
            t2["auditPersisted"] = true;
            t2["reportQueued"] = "0";
            // Already-named particles must not double
            // count into the generic aggregates.
            var t3 = Ev(now, 3, "t3");
            t3["breadcrumbsOmitted"] = 1.5;
            t3["checkCount"] = 2.5;
            t3["repeatCount"] = 1.5;
            SeedDoc(dir1, new JArray { t1, t2, t3 });
            JObject sum1 = SummaryOf(dir1);
            check(sum1 != null &&
                I(sum1, "invalidOmittedEvents") == 1 &&
                I(sum1, "invalidCountEvents") == 1 &&
                I(sum1, "invalidBoolParticleEvents") == 1,
                "mon0937d27: generic *Omitted/*Count/" +
                "*Persisted/*Queued invalid counted, " +
                "integral forms valid, named particles " +
                "not double-counted");
            JObject integrity1 = IntegrityOf(dir1);
            check(integrity1 != null &&
                I(integrity1, "invalidOmittedEvents") == 1 &&
                I(integrity1, "invalidCountEvents") == 1 &&
                BugMonitor.SafeBool(
                    integrity1["imperfect"]),
                "mon0937d27: audit facet names generic " +
                "suffix-particle integrity");

            // 2. Export parity for omitted/count/skew.
            var d1 = new JObject
            {
                ["event"] = "tool_execute_end",
                ["traceId"] = "0123456789abcdef",
                ["status"] = "failed",
                ["breadcrumbsOmitted"] = 4,
                ["innerExceptionsOmitted"] = "2",
                ["clockSkewMs"] = -250,
                ["omittedFindings"] = 3.0,
                ["disagreementCount"] = 7,
                ["failureCount"] = 1.5
            };
            JObject rep1 = DiagnosticReport.Analyze(
                new List<JObject> { d1 });
            var tl1 = (JObject)rep1["requests"][0]
                ["timeline"][0];
            var find1 = (JObject)rep1["requests"][0]
                ["findings"][0];
            check(BugMonitor.SafeLong(
                    tl1["breadcrumbsOmitted"], -1) == 4 &&
                BugMonitor.SafeLong(
                    tl1["innerExceptionsOmitted"], -1) == 2 &&
                BugMonitor.SafeLong(
                    tl1["clockSkewMs"], 0) == -250 &&
                BugMonitor.SafeLong(
                    tl1["omittedFindings"], -1) == 3 &&
                BugMonitor.SafeLong(
                    tl1["disagreementCount"], -1) == 7 &&
                tl1["failureCount"] == null &&
                BugMonitor.SafeLong(
                    find1["breadcrumbsOmitted"], -1) == 4 &&
                BugMonitor.SafeLong(
                    find1["innerExceptionsOmitted"], -1) == 2 &&
                BugMonitor.SafeLong(
                    find1["clockSkewMs"], 0) == -250 &&
                BugMonitor.SafeLong(
                    find1["omittedFindings"], -1) == 3,
                "mon0937d27: export carries omitted/" +
                "count/clockSkew particles, fractional " +
                "count dropped, finding parity");

            // 3a. Summary: outcome=success must not
            // override worse structured/detail evidence.
            string dir3 = FreshDir("c");
            var o1 = Ev(now, 1, "o1");
            o1["status"] = "success";
            o1["outcome"] = "success";
            o1["verified"] = false;
            var o2 = Ev(now, 2, "o2");
            o2["status"] = "success";
            o2["outcome"] = "success";
            o2["failedWrites"] = 3;
            var o3 = Ev(now, 3, "o3");
            o3["status"] = "failed";
            o3["outcome"] = "success";
            var o4 = Ev(now, 4, "o4");
            o4["status"] = "success";
            o4["outcome"] = "success";
            o4["verified"] = true;
            o4["failedWrites"] = 0;
            var o5 = Ev(now, 5, "o5");
            o5["status"] = "recorded";
            o5["outcome"] = "bogus_outcome";
            SeedDoc(dir3,
                new JArray { o1, o2, o3, o4, o5 });
            JObject sum3 = SummaryOf(dir3);
            var oc3 = sum3 == null ? null
                : sum3["outcomeCounts"] as JObject;
            check(oc3 != null &&
                I(oc3, "success") == 1 &&
                I(oc3, "ambiguous") == 2 &&
                I(oc3, "failure") == 1 &&
                oc3["bogus_outcome"] == null &&
                I(sum3, "successCount") == 1 &&
                I(sum3, "ambiguousCount") == 2,
                "mon0937d27: summary outcome particle " +
                "never overrides worse evidence, " +
                "garbage outcome derived not bucketed");

            // 3b. Export: same rule in Clean/findings.
            var e1 = new JObject
            {
                ["event"] = "tool_execute_end",
                ["traceId"] = "0123456789abcdef",
                ["status"] = "success",
                ["outcome"] = "success",
                ["verified"] = false
            };
            JObject repE1 = DiagnosticReport.Analyze(
                new List<JObject> { e1 });
            var tlE1 = (JObject)repE1["requests"][0]
                ["timeline"][0];
            var findsE1 = (JArray)repE1["requests"][0]
                ["findings"];
            check(BugMonitor.SafeString(
                    tlE1["outcome"]) == "ambiguous" &&
                findsE1.Count == 1 &&
                BugMonitor.SafeString(
                    ((JObject)findsE1[0])["code"]) ==
                    "ambiguous_outcome",
                "mon0937d27: export outcome=success + " +
                "verified=false is ambiguous finding");
            var e2 = new JObject
            {
                ["event"] = "tool_execute_end",
                ["traceId"] = "0123456789abcdef",
                ["status"] = "failed",
                ["outcome"] = "success",
                ["failedWrites"] = "0.5"
            };
            JObject repE2 = DiagnosticReport.Analyze(
                new List<JObject> { e2 });
            var tlE2 = (JObject)repE2["requests"][0]
                ["timeline"][0];
            check(BugMonitor.SafeString(
                    tlE2["outcome"]) == "failure",
                "mon0937d27: export outcome=success + " +
                "failed status is failure");
            var e3 = new JObject
            {
                ["event"] = "tool_execute_end",
                ["traceId"] = "0123456789abcdef",
                ["status"] = "success",
                ["outcome"] = "success",
                ["verified"] = true,
                ["failedWrites"] = 0
            };
            JObject repE3 = DiagnosticReport.Analyze(
                new List<JObject> { e3 });
            var tlE3 = (JObject)repE3["requests"][0]
                ["timeline"][0];
            check(BugMonitor.SafeString(
                    tlE3["outcome"]) == "success" &&
                ((JArray)repE3["requests"][0]
                    ["findings"]).Count == 0,
                "mon0937d27 guard: clean verified " +
                "success stays success, no finding");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = prevDir;
        }
    }
}
