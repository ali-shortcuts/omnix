using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-27 06:07. Fresh hunt:
// (1) durationMs string/integral-float ("500", 250.0,
//     "125.0") was measured into totals/slowest by
//     SafeLong yet counted invalidDurationEvents, while
//     repeatCount (mon0537d27) accepts exactly those
//     legacy numeric forms: the integrity counter
//     contradicted the readers. Fractional/garbage/bool
//     stay invalid.
// (2) Same split for seq: "7"/8.0 read as real seq in
//     lastFailure but counted invalid and skipped the
//     duplicate/out-of-order checks, so duplicate
//     string seqs were invisible.
// (3) Empty/whitespace category/operation/status split
//     from the missing-field defaults into "" buckets
//     (byCategory/byOperation/byStatus), and an empty
//     operation escaped every operation-keyed rule.
// (4) Duplicate event id (one particle stored twice,
//     double-counted everywhere) and missing/empty id
//     were counted nowhere; summary + audit facet now
//     name them (missing = legacy, duplicate blocks).
internal static class BughuntMon0607d27Tests
{
    private static string FreshDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0607d27" + tag + "-" +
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
            ["sessionId"] = "sess-a",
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
        JObject export = BugMonitor.BuildSendableReport();
        var monitor = export["monitor"] as JObject;
        return monitor == null ? null
            : monitor["summary"] as JObject;
    }

    public static void Run(Action<bool, string> check)
    {
        string prevDir = BugMonitor.OverrideLogsDir;
        try
        {
            DateTime now = DateTime.UtcNow;

            // 1. durationMs legacy numeric forms.
            string dir1 = FreshDir("a");
            var e1 = new JArray();
            var a1 = Ev(now, 1, "a1");
            a1["durationMs"] = "500"; e1.Add(a1);
            var a2 = Ev(now, 2, "a2");
            a2["durationMs"] = 250.0; e1.Add(a2);
            var a3 = Ev(now, 3, "a3");
            a3["durationMs"] = "125.0"; e1.Add(a3);
            SeedDoc(dir1, e1);
            JObject sum1 = SummaryOf(dir1);
            check(sum1 != null &&
                I(sum1, "invalidDurationEvents") == 0 &&
                BugMonitor.SafeLong(
                    sum1["totalDurationMs"], -1) == 875,
                "mon0607d27: string/integral-float " +
                "durationMs valid and measured");
            string dir1b = FreshDir("b");
            var e1b = new JArray();
            var b1 = Ev(now, 1, "b1");
            b1["durationMs"] = 99.5; e1b.Add(b1);
            var b2 = Ev(now, 2, "b2");
            b2["durationMs"] = "abc"; e1b.Add(b2);
            var b3 = Ev(now, 3, "b3");
            b3["durationMs"] = true; e1b.Add(b3);
            var b4 = Ev(now, 4, "b4");
            b4["durationMs"] = -5; e1b.Add(b4);
            SeedDoc(dir1b, e1b);
            JObject sum1b = SummaryOf(dir1b);
            check(sum1b != null &&
                I(sum1b, "invalidDurationEvents") == 4,
                "mon0607d27: fractional/garbage/bool/" +
                "negative durationMs invalid");

            // 2. seq legacy numeric forms participate.
            string dir2 = FreshDir("c");
            var e2 = new JArray();
            e2.Add(Ev(now, 5, "c1"));
            var c2 = Ev(now, 0, "c2"); c2["seq"] = "5";
            e2.Add(c2);
            var c3 = Ev(now, 0, "c3"); c3["seq"] = 3.0;
            e2.Add(c3);
            var c4 = Ev(now, 0, "c4"); c4["seq"] = "9";
            e2.Add(c4);
            var c5 = Ev(now, 0, "c5"); c5["seq"] = 1.5;
            e2.Add(c5);
            var c6 = Ev(now, 0, "c6"); c6["seq"] = "xyz";
            e2.Add(c6);
            SeedDoc(dir2, e2);
            JObject sum2 = SummaryOf(dir2);
            check(sum2 != null &&
                I(sum2, "invalidSeqEvents") == 2 &&
                I(sum2, "duplicateSeqEvents") == 1 &&
                I(sum2, "outOfOrderSeqEvents") == 1 &&
                I(sum2, "missingSeqEvents") == 0,
                "mon0607d27: string/integral-float seq " +
                "valid, dup/order checked");

            // 3. Empty category/operation/status = missing.
            string dir3 = FreshDir("d");
            var d1 = Ev(now, 1, "d1");
            d1["category"] = " ";
            d1["operation"] = "";
            d1["status"] = "  ";
            var d2 = Ev(now, 2, "d2");
            d2.Remove("category");
            d2.Remove("operation");
            d2.Remove("status");
            SeedDoc(dir3, new JArray { d1, d2 });
            JObject sum3 = SummaryOf(dir3);
            var byCat = sum3 == null ? null
                : sum3["byCategory"] as JObject;
            var byOp = sum3 == null ? null
                : sum3["byOperation"] as JObject;
            var byStatus = sum3 == null ? null
                : sum3["byStatus"] as JObject;
            check(byCat != null && byOp != null &&
                byStatus != null &&
                I(byCat, "unknown") == 2 &&
                byCat[""] == null &&
                I(byOp, "unknown") == 2 &&
                byOp[""] == null &&
                I(byStatus, "recorded") == 2 &&
                byStatus[""] == null,
                "mon0607d27: empty category/operation/" +
                "status read as missing defaults");

            // 4. Duplicate/missing event id.
            string dir4 = FreshDir("e");
            var e4 = new JArray
            {
                Ev(now, 1, "dup-id"),
                Ev(now, 2, "dup-id"),
                Ev(now, 3, "solo-id")
            };
            var f4 = Ev(now, 4, "f4"); f4.Remove("id");
            e4.Add(f4);
            var f5 = Ev(now, 5, "f5"); f5["id"] = "";
            e4.Add(f5);
            var f6 = Ev(now, 6, "f6"); f6["id"] = "  ";
            e4.Add(f6);
            SeedDoc(dir4, e4);
            JObject sum4 = SummaryOf(dir4);
            check(sum4 != null &&
                I(sum4, "duplicateIdEvents") == 1 &&
                I(sum4, "missingIdEvents") == 3,
                "mon0607d27: duplicate/missing id counted");
            BugMonitor.OverrideLogsDir = dir4;
            BugMonitorAudit.ResetForTests();
            JObject report = BugMonitorAudit.Audit(
                null, null, null, null, null, null);
            var integrity = report["eventIntegrity"]
                as JObject;
            check(integrity != null &&
                I(integrity, "duplicateIdEvents") == 1 &&
                I(integrity, "missingIdEvents") == 3 &&
                BugMonitor.SafeBool(integrity["imperfect"]),
                "mon0607d27: audit facet names duplicate " +
                "id, imperfect");
            // Missing id alone is legacy, never imperfect.
            string dir5 = FreshDir("f");
            var g1 = Ev(now, 1, "g1"); g1.Remove("id");
            SeedDoc(dir5, new JArray { g1 });
            BugMonitor.OverrideLogsDir = dir5;
            BugMonitorAudit.ResetForTests();
            JObject report5 = BugMonitorAudit.Audit(
                null, null, null, null, null, null);
            var integrity5 = report5["eventIntegrity"]
                as JObject;
            check(integrity5 != null &&
                I(integrity5, "missingIdEvents") == 1 &&
                I(integrity5, "duplicateIdEvents") == 0 &&
                !BugMonitor.SafeBool(
                    integrity5["imperfect"]),
                "mon0607d27: missing id legacy only");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = prevDir;
        }
    }
}
