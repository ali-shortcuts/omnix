using System;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-27 04:37. Backlog + fresh hunt:
// (1) Empty/whitespace tsUtc counted invalidTsEvents
//     while absent/null tsUtc counted nowhere, so the
//     same legacy no-timestamp event was imperfect or
//     invisible depending on how it was written.
// (2) errors.jsonl export had no summary counters: the
//     capped array (plus its omitted-marker element)
//     could not be reconciled -- malformed lines inside
//     it were counted nowhere and an absent file read
//     exactly like an empty/unreadable one.
// (3) Breadcrumbs: per-event trail capped at 20 with the
//     skipped count named nowhere, and the export had
//     no breadcrumbs summary to reconcile exported vs
//     dropped vs cap.
internal static class BughuntMon0437d27Tests
{
    private static string FreshDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0437d27" + tag + "-" +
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

    private static JObject SummaryOf(JObject export)
    {
        return ((JObject)export["monitor"])["summary"]
            as JObject;
    }

    public static void Run(Action<bool, string> check)
    {
        string prevDir = BugMonitor.OverrideLogsDir;
        DateTime now = DateTime.UtcNow;
        try
        {
            // 1. Missing/empty tsUtc is one legacy class;
            // garbage and wrong-typed stay invalid.
            string dir1 = FreshDir("a");
            var e1 = new JArray();
            var absent = ValidEvent(now, 1, "absent");
            absent.Remove("tsUtc"); e1.Add(absent);
            var nul = ValidEvent(now, 2, "null");
            nul["tsUtc"] = JValue.CreateNull(); e1.Add(nul);
            var empty = ValidEvent(now, 3, "empty");
            empty["tsUtc"] = ""; e1.Add(empty);
            var spaces = ValidEvent(now, 4, "spaces");
            spaces["tsUtc"] = "   "; e1.Add(spaces);
            var garbage = ValidEvent(now, 5, "garbage");
            garbage["tsUtc"] = "not-a-date"; e1.Add(garbage);
            var numeric = ValidEvent(now, 6, "numeric");
            numeric["tsUtc"] = 12345; e1.Add(numeric);
            e1.Add(ValidEvent(now, 7, "ok"));
            SeedDoc(dir1, new JObject { ["events"] = e1 });
            BugMonitor.OverrideLogsDir = dir1;
            JObject sum1 = SummaryOf(
                BugMonitor.BuildSendableReport());
            check(sum1 != null &&
                BugMonitor.SafeInt(sum1["missingTsEvents"],
                    -1) == 4 &&
                BugMonitor.SafeInt(sum1["invalidTsEvents"],
                    -1) == 2,
                "mon0437d27: empty tsUtc legacy split exact");
            BugMonitorAudit.ResetForTests();
            JObject report1 = BugMonitorAudit.Audit(
                null, null, null, null, null, null);
            var integrity1 = report1["eventIntegrity"]
                as JObject;
            check(integrity1 != null &&
                BugMonitor.SafeInt(
                    integrity1["missingTsEvents"], -1) == 4 &&
                BugMonitor.SafeInt(
                    integrity1["invalidTsEvents"], -1) == 2 &&
                BugMonitor.SafeBool(integrity1["imperfect"]),
                "mon0437d27: audit carries missingTs split");

            // 1b. Legacy missing-ts alone never blocks.
            string dir1b = FreshDir("b");
            var e1b = new JArray();
            var legacy = ValidEvent(now, 1, "legacy");
            legacy["tsUtc"] = ""; e1b.Add(legacy);
            e1b.Add(ValidEvent(now, 2, "ok"));
            SeedDoc(dir1b, new JObject { ["events"] = e1b });
            BugMonitor.OverrideLogsDir = dir1b;
            BugMonitorAudit.ResetForTests();
            JObject report1b = BugMonitorAudit.Audit(
                null, null, null, null, null, null);
            var integrity1b = report1b["eventIntegrity"]
                as JObject;
            check(integrity1b != null &&
                BugMonitor.SafeInt(
                    integrity1b["missingTsEvents"], -1) == 1 &&
                BugMonitor.SafeInt(
                    integrity1b["invalidTsEvents"], -1) == 0 &&
                !BugMonitor.SafeBool(integrity1b["imperfect"]),
                "mon0437d27: missing-ts legacy not imperfect");

            // 2. errors.jsonl summary counters reconcile
            // the capped export exactly.
            string dir2 = FreshDir("c");
            SeedDoc(dir2, new JObject());
            var sb = new StringBuilder();
            for (int i = 0; i < 240; i++)
                sb.Append("{\"severity\":\"error\"," +
                    "\"operation\":\"op" + i + "\"}\n");
            for (int i = 0; i < 10; i++)
                sb.Append("corrupt line " + i + "\n");
            File.WriteAllText(Path.Combine(dir2,
                "errors.jsonl"), sb.ToString());
            BugMonitor.OverrideLogsDir = dir2;
            JObject export2 = BugMonitor.BuildSendableReport();
            var errSum = export2[
                "recentStructuredErrorsSummary"] as JObject;
            var errArr = export2["recentStructuredErrors"]
                as JArray;
            check(errSum != null && errArr != null &&
                BugMonitor.SafeBool(errSum["present"]) &&
                BugMonitor.SafeInt(errSum["linesExported"],
                    -1) == 200 &&
                BugMonitor.SafeInt(
                    errSum["malformedLinesExported"], -1) == 10 &&
                BugMonitor.SafeInt(
                    errSum["omittedEarlierLines"], -1) == 50 &&
                !BugMonitor.SafeBool(errSum["tailTruncated"]) &&
                errArr.Count == 201,
                "mon0437d27: errors.jsonl summary reconciles");

            // 2b. Absent errors.jsonl is named absent,
            // not silently identical to empty.
            string dir2b = FreshDir("d");
            SeedDoc(dir2b, new JObject());
            BugMonitor.OverrideLogsDir = dir2b;
            JObject export2b = BugMonitor.BuildSendableReport();
            var errSum2b = export2b[
                "recentStructuredErrorsSummary"] as JObject;
            check(errSum2b != null &&
                !BugMonitor.SafeBool(errSum2b["present"]) &&
                BugMonitor.SafeInt(errSum2b["linesExported"],
                    -1) == 0 &&
                BugMonitor.SafeInt(
                    errSum2b["malformedLinesExported"], -1) == 0,
                "mon0437d27: absent errors.jsonl named");

            // 3. Per-event breadcrumb cap names its skip;
            // export breadcrumbs summary reconciles.
            string dir3 = FreshDir("e");
            SeedDoc(dir3, new JObject());
            BugMonitor.OverrideLogsDir = dir3;
            for (int i = 0; i < 25; i++)
                BugMonitor.RecordEvent("info", "general",
                    "step_" + i, "step " + i, null, "Excel",
                    "16.0", null, true);
            BugMonitor.RecordEvent("error", "general",
                "final_failure", "boom", null, "Excel",
                "16.0", null, true);
            BugMonitor.FlushPending();
            JObject export3 = BugMonitor.BuildSendableReport();
            JObject failure = null;
            foreach (JToken t in (JArray)
                ((JObject)export3["monitor"])["events"])
            {
                var o = t as JObject;
                if (o != null && BugMonitor.SafeString(
                        o["operation"]) == "final_failure")
                    failure = o;
            }
            var crumbs = failure == null ? null
                : failure["breadcrumbs"] as JArray;
            check(failure != null && crumbs != null &&
                crumbs.Count == 20 &&
                BugMonitor.SafeInt(
                    failure["breadcrumbsOmitted"], -1) == 5,
                "mon0437d27: breadcrumb cap names skipped");
            var crumbSum = export3["breadcrumbsSummary"]
                as JObject;
            var crumbArr = export3["breadcrumbs"] as JArray;
            check(crumbSum != null && crumbArr != null &&
                BugMonitor.SafeInt(crumbSum["exported"],
                    -1) == crumbArr.Count &&
                crumbArr.Count == 26 &&
                BugMonitor.SafeInt(
                    crumbSum["droppedBreadcrumbs"], -1) == 0 &&
                BugMonitor.SafeInt(crumbSum["cap"], -1) ==
                    BugMonitor.MaxBreadcrumbs,
                "mon0437d27: breadcrumbs summary reconciles");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = prevDir;
        }
    }
}
