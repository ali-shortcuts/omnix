using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-27 07:07. Backlog:
// (1) elapsedMs/stepMs/totalMs did not follow the
//     durationMs/waitMs ValidIntegralToken rule:
//     fractional elapsedMs was truncated into
//     lastFailure (SafeLong) and rounded in the
//     diagnostic export, stepMs/totalMs never reached
//     lastFailure, and none of the three invalid
//     classes was counted. Integral string/float
//     forms stay valid; fractional/garbage/bool/
//     negative are invalid, counted, never truncated.
// (2) lastSeenLocal had no integrity counters (the
//     tsLocal classes of mon0637d27): missing (only
//     when its lastSeenUtc twin is present), invalid
//     and mismatched-vs-lastSeenUtc are counted in
//     summary + audit facet; untrusted values are
//     re-derived from UTC, never copied verbatim.
// (3) session/trace identity was silently accepted:
//     missing/blank/wrong-typed sessionId, missing/
//     blank/no-trace traceId, and one traceId reused
//     across different sessions (duplicate trace
//     identity) are counted; repeats inside one
//     session/trace are normal and never counted.
internal static class BughuntMon0707d27Tests
{
    private static string FreshDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0707d27" + tag + "-" +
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
            "probe0707d27", "recorded", "trigger summary",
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

            // 1a. Invalid elapsed/step/total counted;
            // integral string/float forms valid.
            string dir1 = FreshDir("a");
            var e1 = new JArray();
            var a1 = Ev(now, 1, "a1");
            a1["elapsedMs"] = "500";
            a1["stepMs"] = "40";
            a1["totalMs"] = 900.0;
            e1.Add(a1);
            var a2 = Ev(now, 2, "a2");
            a2["elapsedMs"] = 250.0;
            a2["stepMs"] = 41.0;
            e1.Add(a2);
            object[] badElapsed = { 99.5, "99.5", -0.5,
                "abc", true, -5 };
            for (int i = 0; i < badElapsed.Length; i++)
            {
                var ev = Ev(now, 10 + i, "ae" + i);
                ev["elapsedMs"] = JToken.FromObject(
                    badElapsed[i]);
                e1.Add(ev);
            }
            object[] badStep = { 10.5, "x", false, -1 };
            for (int i = 0; i < badStep.Length; i++)
            {
                var ev = Ev(now, 20 + i, "as" + i);
                ev["stepMs"] = JToken.FromObject(
                    badStep[i]);
                e1.Add(ev);
            }
            object[] badTotal = { 900.5, -2 };
            for (int i = 0; i < badTotal.Length; i++)
            {
                var ev = Ev(now, 30 + i, "at" + i);
                ev["totalMs"] = JToken.FromObject(
                    badTotal[i]);
                e1.Add(ev);
            }
            SeedDoc(dir1, e1);
            JObject sum1 = SummaryOf(dir1);
            check(sum1 != null &&
                I(sum1, "invalidElapsedMsEvents") == 6 &&
                I(sum1, "invalidStepMsEvents") == 4 &&
                I(sum1, "invalidTotalMsEvents") == 2,
                "mon0707d27: fractional/garbage/bool/" +
                "negative elapsed/step/total counted");
            JObject integrity1 = IntegrityOf(dir1);
            check(integrity1 != null &&
                I(integrity1, "invalidElapsedMsEvents") >= 6 &&
                I(integrity1, "invalidStepMsEvents") >= 4 &&
                I(integrity1, "invalidTotalMsEvents") >= 2 &&
                BugMonitor.SafeBool(
                    integrity1["imperfect"]),
                "mon0707d27: audit facet names elapsed/" +
                "step/total integrity, imperfect");

            // 1b. Valid elapsed/step/total reach
            // lastFailure typed; fractional never
            // truncated/rounded into it.
            string dir2 = FreshDir("b");
            var b1 = Ev(now, 1, "b1");
            b1["severity"] = "error";
            b1["status"] = "failed";
            b1["elapsedMs"] = "500";
            b1["stepMs"] = 40;
            b1["totalMs"] = 900.0;
            SeedDoc(dir2, new JArray { b1 });
            JObject sum2 = SummaryOf(dir2);
            var last2 = sum2 == null ? null
                : sum2["lastFailure"] as JObject;
            check(last2 != null &&
                BugMonitor.SafeLong(
                    last2["elapsedMs"], -1) == 500 &&
                BugMonitor.SafeLong(
                    last2["stepMs"], -1) == 40 &&
                BugMonitor.SafeLong(
                    last2["totalMs"], -1) == 900,
                "mon0707d27: valid elapsed/step/total " +
                "in lastFailure");
            string dir3 = FreshDir("c");
            var c1 = Ev(now, 1, "c1");
            c1["severity"] = "error";
            c1["status"] = "failed";
            c1["elapsedMs"] = 99.5;
            c1["stepMs"] = "10.5";
            c1["totalMs"] = true;
            SeedDoc(dir3, new JArray { c1 });
            JObject sum3 = SummaryOf(dir3);
            var last3 = sum3 == null ? null
                : sum3["lastFailure"] as JObject;
            check(last3 != null &&
                last3["elapsedMs"] == null &&
                last3["stepMs"] == null &&
                last3["totalMs"] == null,
                "mon0707d27: fractional/bool elapsed/" +
                "step/total dropped from lastFailure");

            // 1c. Diagnostic export: fractional elapsed
            // not rounded, step/total not truncated;
            // integral string/float forms kept.
            JObject repBad = DiagnosticReport.Analyze(
                new List<JObject>
                {
                    new JObject
                    {
                        ["event"] = "tool_execute_end",
                        ["traceId"] = "0123456789abcdef",
                        ["tool"] = "insert_formula",
                        ["status"] = "failed",
                        ["elapsedMs"] = 99.5,
                        ["stepMs"] = 10.5,
                        ["totalMs"] = "900.5"
                    }
                });
            var tlBad = (JObject)repBad["requests"][0]
                ["timeline"][0];
            check(tlBad["elapsedMs"] == null &&
                tlBad["stepMs"] == null &&
                tlBad["totalMs"] == null,
                "mon0707d27: fractional elapsed/step/" +
                "total dropped from diagnostic export");
            JObject repOk = DiagnosticReport.Analyze(
                new List<JObject>
                {
                    new JObject
                    {
                        ["event"] = "tool_execute_end",
                        ["traceId"] = "0123456789abcdef",
                        ["tool"] = "insert_formula",
                        ["status"] = "failed",
                        ["elapsedMs"] = "20000",
                        ["stepMs"] = "40",
                        ["totalMs"] = 900.0
                    }
                });
            var tlOk = (JObject)repOk["requests"][0]
                ["timeline"][0];
            check(BugMonitor.SafeLong(
                    tlOk["elapsedMs"], -1) == 20000 &&
                BugMonitor.SafeLong(
                    tlOk["stepMs"], -1) == 40 &&
                BugMonitor.SafeLong(
                    tlOk["totalMs"], -1) == 900,
                "mon0707d27: integral string/float " +
                "elapsed/step/total kept in export");

            // 2. lastSeenLocal integrity classes.
            string dir4 = FreshDir("d");
            var e4 = new JArray();
            string seenUtc = now.ToString("o");
            var f1 = Ev(now, 1, "f1");
            f1["lastSeenUtc"] = seenUtc;
            f1["lastSeenLocal"] =
                BugMonitor.FormatLocal(now);
            e4.Add(f1);
            var f2 = Ev(now, 2, "f2");
            f2["lastSeenUtc"] = seenUtc;
            f2["lastSeenLocal"] = "not-a-time";
            e4.Add(f2);
            var f3 = Ev(now, 3, "f3");
            f3["lastSeenUtc"] = seenUtc;
            f3["lastSeenLocal"] = BugMonitor.FormatLocal(
                now.AddHours(5));
            e4.Add(f3);
            var f4 = Ev(now, 4, "f4");
            f4["lastSeenUtc"] = seenUtc;
            e4.Add(f4);
            var f5 = Ev(now, 5, "f5");
            f5["lastSeenUtc"] = seenUtc;
            f5["lastSeenLocal"] = "  ";
            e4.Add(f5);
            var f6 = Ev(now, 6, "f6");
            f6["lastSeenUtc"] = seenUtc;
            f6["lastSeenLocal"] = 12345;
            e4.Add(f6);
            // No lastSeen pair at all: legacy, not
            // a missing lastSeenLocal.
            e4.Add(Ev(now, 7, "f7"));
            SeedDoc(dir4, e4);
            JObject sum4 = SummaryOf(dir4);
            check(sum4 != null &&
                I(sum4, "missingLastSeenLocalEvents") == 2 &&
                I(sum4, "invalidLastSeenLocalEvents") == 2 &&
                I(sum4,
                    "mismatchedLastSeenLocalEvents") == 1,
                "mon0707d27: lastSeenLocal missing/" +
                "invalid/mismatched counted");
            JObject integrity4 = IntegrityOf(dir4);
            check(integrity4 != null &&
                I(integrity4,
                    "missingLastSeenLocalEvents") == 2 &&
                I(integrity4,
                    "invalidLastSeenLocalEvents") == 2 &&
                I(integrity4,
                    "mismatchedLastSeenLocalEvents") == 1 &&
                BugMonitor.SafeBool(
                    integrity4["imperfect"]),
                "mon0707d27: audit facet names " +
                "lastSeenLocal integrity, imperfect");

            // 2b. Untrusted lastSeenLocal re-derived
            // from its UTC twin in lastFailure.
            string dir5 = FreshDir("e");
            var g1 = Ev(now, 1, "g1");
            g1["severity"] = "error";
            g1["status"] = "failed";
            g1["lastSeenUtc"] = seenUtc;
            g1["lastSeenLocal"] = "garbage-local-stamp";
            SeedDoc(dir5, new JArray { g1 });
            JObject sum5 = SummaryOf(dir5);
            var last5 = sum5 == null ? null
                : sum5["lastFailure"] as JObject;
            DateTimeOffset lastLocalParsed;
            check(last5 != null &&
                DateTimeOffset.TryParse(
                    BugMonitor.SafeString(
                        last5["lastSeenLocal"]),
                    out lastLocalParsed) &&
                Math.Abs((lastLocalParsed.UtcDateTime -
                    now).TotalMilliseconds) <= 1000 &&
                sum5.ToString().IndexOf(
                    "garbage-local-stamp",
                    StringComparison.Ordinal) < 0,
                "mon0707d27: malformed lastSeenLocal " +
                "re-derived from lastSeenUtc");

            // 3. Session/trace identity classes.
            string dir6 = FreshDir("f");
            var e6 = new JArray();
            var s1 = Ev(now, 1, "s1");
            s1["sessionId"] = "sess-a";
            s1["traceId"] = "trace-1";
            e6.Add(s1);
            var s2 = Ev(now, 2, "s2");
            s2["sessionId"] = "sess-a";
            s2["traceId"] = "trace-1";
            e6.Add(s2);
            var s3 = Ev(now, 3, "s3");
            s3["sessionId"] = "sess-b";
            s3["traceId"] = "trace-1";
            e6.Add(s3);
            var s4 = Ev(now, 4, "s4");
            s4.Remove("sessionId");
            s4["traceId"] = "trace-2";
            e6.Add(s4);
            var s5 = Ev(now, 5, "s5");
            s5["sessionId"] = "  ";
            s5["traceId"] = "";
            e6.Add(s5);
            var s6 = Ev(now, 6, "s6");
            s6["sessionId"] = 12345;
            s6["traceId"] = "no-trace";
            e6.Add(s6);
            var s7 = Ev(now, 7, "s7");
            s7["sessionId"] = "sess-c";
            s7.Remove("traceId");
            e6.Add(s7);
            SeedDoc(dir6, e6);
            JObject integrity6 = IntegrityOf(dir6);
            check(integrity6 != null &&
                I(integrity6, "missingSessionEvents") == 3 &&
                I(integrity6, "missingTraceEvents") == 3 &&
                I(integrity6,
                    "crossSessionTraceEvents") == 1 &&
                BugMonitor.SafeBool(
                    integrity6["imperfect"]),
                "mon0707d27: missing session/trace and " +
                "cross-session trace counted");

            // 3b. Missing session/trace alone is the
            // legacy class, never imperfect by itself.
            string dir7 = FreshDir("g");
            var h1 = Ev(now, 1, "h1");
            h1.Remove("sessionId");
            h1.Remove("traceId");
            SeedDoc(dir7, new JArray { h1 });
            JObject integrity7 = IntegrityOf(dir7);
            check(integrity7 != null &&
                I(integrity7, "missingSessionEvents") == 1 &&
                I(integrity7, "missingTraceEvents") == 1 &&
                I(integrity7,
                    "crossSessionTraceEvents") == 0 &&
                !BugMonitor.SafeBool(
                    integrity7["imperfect"]),
                "mon0707d27: missing session/trace " +
                "legacy only");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = prevDir;
        }
    }
}
