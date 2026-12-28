using System;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-27 05:07. Backlog (04:37) + fresh:
// (1) installEvents / logTails.runtimeEvents capped
//     arrays had no summary counters to reconcile them
//     (errors.jsonl got them in mon0437d27, these did
//     not), so their malformed/omitted lines were
//     counted nowhere.
// (2) errors.jsonl unreadable (directory in its place,
//     locked, IO error) exported exactly like absent
//     or empty: present=false/0 lines, the failure to
//     read the evidence invisible.
// (3) Malformed lines among the cap-omitted earlier
//     lines were counted nowhere: a file whose first
//     lines were all corrupt exported malformed=0 and
//     looked clean. Blank (torn-write) lines likewise
//     vanished uncounted.
// (4) Text logTails: absent/empty/unreadable all the
//     same empty array, the omitted-marker string
//     indistinguishable from a real line in counts,
//     and >1000-char truncations counted nowhere.
internal static class BughuntMon0507d27Tests
{
    private static string FreshDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0507d27" + tag + "-" +
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void SeedDoc(string dir)
    {
        var doc = new JObject
        {
            ["schema"] = 1,
            ["kind"] = "omnix-bug-monitor",
            ["events"] = new JArray()
        };
        File.WriteAllText(Path.Combine(dir,
            BugMonitor.FileName), doc.ToString());
    }

    private static int I(JObject o, string k)
    {
        return o == null ? -999
            : BugMonitor.SafeInt(o[k], -999);
    }

    private static bool B(JObject o, string k)
    {
        return o != null && BugMonitor.SafeBool(o[k]);
    }

    public static void Run(Action<bool, string> check)
    {
        string prevDir = BugMonitor.OverrideLogsDir;
        try
        {
            // 1+3. install/runtime summaries reconcile,
            // omitted malformed + blank lines named.
            string dir1 = FreshDir("a");
            SeedDoc(dir1);
            var inst = new StringBuilder();
            for (int i = 0; i < 10; i++)
                inst.Append("corrupt install ").Append(i)
                    .Append('\n');
            for (int i = 0; i < 510; i++)
                inst.Append("{\"severity\":\"info\"," +
                    "\"operation\":\"op").Append(i)
                    .Append("\"}\n");
            File.WriteAllText(Path.Combine(dir1,
                BugMonitor.InstallEventsFileName),
                inst.ToString());
            var rt = new StringBuilder();
            for (int i = 0; i < 5; i++)
                rt.Append("corrupt runtime ").Append(i)
                    .Append('\n');
            rt.Append("\n   \n\n");
            for (int i = 0; i < 505; i++)
                rt.Append("{\"operation\":\"rt").Append(i)
                    .Append("\"}\n");
            File.WriteAllText(Path.Combine(dir1,
                "runtime-events.jsonl"), rt.ToString());
            // errors: 60 malformed then 180 valid, cap
            // 200 -> omitted 40, all malformed.
            var err = new StringBuilder();
            for (int i = 0; i < 60; i++)
                err.Append("corrupt error ").Append(i)
                    .Append('\n');
            for (int i = 0; i < 180; i++)
                err.Append("{\"severity\":\"error\"," +
                    "\"operation\":\"e").Append(i)
                    .Append("\"}\n");
            File.WriteAllText(Path.Combine(dir1,
                "errors.jsonl"), err.ToString());
            BugMonitor.OverrideLogsDir = dir1;
            JObject export1 = BugMonitor.BuildSendableReport();
            var instSum = export1["installEventsSummary"]
                as JObject;
            var instArr = export1["installEvents"] as JArray;
            check(instSum != null && instArr != null &&
                B(instSum, "present") &&
                !B(instSum, "unreadable") &&
                I(instSum, "linesExported") == 500 &&
                I(instSum, "malformedLinesExported") == 0 &&
                I(instSum, "omittedEarlierLines") == 20 &&
                I(instSum, "omittedMalformedLines") == 10 &&
                I(instSum, "blankLinesSkipped") == 0 &&
                !B(instSum, "tailTruncated") &&
                instArr.Count == 501 &&
                I(instArr[0] as JObject,
                    "omittedMalformedLines") == 10,
                "mon0507d27: installEvents summary reconciles");
            var tails1 = export1["logTails"] as JObject;
            var rtSum = tails1 == null ? null
                : tails1["runtimeEventsSummary"] as JObject;
            var rtArr = tails1 == null ? null
                : tails1["runtimeEvents"] as JArray;
            check(rtSum != null && rtArr != null &&
                B(rtSum, "present") &&
                !B(rtSum, "unreadable") &&
                I(rtSum, "linesExported") == 500 &&
                I(rtSum, "malformedLinesExported") == 0 &&
                I(rtSum, "omittedEarlierLines") == 10 &&
                I(rtSum, "omittedMalformedLines") == 5 &&
                I(rtSum, "blankLinesSkipped") == 3 &&
                rtArr.Count == 501,
                "mon0507d27: runtimeEvents summary reconciles");
            var errSum = export1[
                "recentStructuredErrorsSummary"] as JObject;
            check(errSum != null &&
                I(errSum, "linesExported") == 200 &&
                I(errSum, "malformedLinesExported") == 20 &&
                I(errSum, "omittedEarlierLines") == 40 &&
                I(errSum, "omittedMalformedLines") == 40,
                "mon0507d27: omitted malformed counted");

            // 2. Unreadable != empty != absent, for
            // errors.jsonl, install-events and a text
            // tail (directory in the file's place).
            string dir2 = FreshDir("b");
            SeedDoc(dir2);
            Directory.CreateDirectory(Path.Combine(dir2,
                "errors.jsonl"));
            Directory.CreateDirectory(Path.Combine(dir2,
                BugMonitor.InstallEventsFileName));
            Directory.CreateDirectory(Path.Combine(dir2,
                "ui-debug.log"));
            File.WriteAllText(Path.Combine(dir2,
                "startup-debug.log"), "");
            BugMonitor.OverrideLogsDir = dir2;
            JObject export2 = BugMonitor.BuildSendableReport();
            var errSum2 = export2[
                "recentStructuredErrorsSummary"] as JObject;
            var instSum2 = export2["installEventsSummary"]
                as JObject;
            check(errSum2 != null &&
                B(errSum2, "present") &&
                B(errSum2, "unreadable") &&
                I(errSum2, "linesExported") == 0 &&
                instSum2 != null &&
                B(instSum2, "present") &&
                B(instSum2, "unreadable") &&
                I(instSum2, "linesExported") == 0,
                "mon0507d27: unreadable jsonl named");
            var tailSum2 = export2["logTailsSummary"]
                as JObject;
            var uiSum2 = tailSum2 == null ? null
                : tailSum2["ui"] as JObject;
            var startSum2 = tailSum2 == null ? null
                : tailSum2["startup"] as JObject;
            var gwSum2 = tailSum2 == null ? null
                : tailSum2["gateway"] as JObject;
            check(uiSum2 != null &&
                B(uiSum2, "present") &&
                B(uiSum2, "unreadable") &&
                I(uiSum2, "linesExported") == 0 &&
                startSum2 != null &&
                B(startSum2, "present") &&
                !B(startSum2, "unreadable") &&
                I(startSum2, "linesExported") == 0 &&
                gwSum2 != null &&
                !B(gwSum2, "present") &&
                !B(gwSum2, "unreadable") &&
                I(gwSum2, "linesExported") == 0,
                "mon0507d27: tail unreadable/empty/absent split");

            // 4. Text tail summary reconciles marker,
            // omitted and truncated lines exactly.
            string dir3 = FreshDir("c");
            SeedDoc(dir3);
            var log = new StringBuilder();
            for (int i = 0; i < 250; i++)
            {
                if (i == 0 || i == 1 || i == 100 ||
                    i == 150 || i == 249)
                    log.Append(new string('x', 1500));
                else
                    log.Append("line ").Append(i);
                log.Append('\n');
            }
            File.WriteAllText(Path.Combine(dir3,
                "install-debug.log"), log.ToString());
            BugMonitor.OverrideLogsDir = dir3;
            JObject export3 = BugMonitor.BuildSendableReport();
            var tailSum3 = export3["logTailsSummary"]
                as JObject;
            var instTailSum = tailSum3 == null ? null
                : tailSum3["install"] as JObject;
            var tails3 = export3["logTails"] as JObject;
            var instTail = tails3 == null ? null
                : tails3["install"] as JArray;
            check(instTailSum != null && instTail != null &&
                B(instTailSum, "present") &&
                !B(instTailSum, "unreadable") &&
                I(instTailSum, "linesExported") == 200 &&
                I(instTailSum, "omittedEarlierLines") == 50 &&
                !B(instTailSum, "tailTruncated") &&
                I(instTailSum, "truncatedLinesExported") == 3 &&
                I(instTailSum, "omittedTruncatedLines") == 2 &&
                instTail.Count == 201,
                "mon0507d27: log tail summary reconciles");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = prevDir;
        }
    }
}
