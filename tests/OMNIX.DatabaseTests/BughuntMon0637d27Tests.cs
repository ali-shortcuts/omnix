using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-27 06:37. Backlog:
// (1) waitMs/phaseElapsedMs/previousElapsedMs did not
//     follow the durationMs ValidIntegralToken rule
//     (mon0607d27): IsValidMsToken used SafeLong, which
//     truncates 99.5 to 99, rounds "99.5" to 100 and
//     reads -0.5 as a measured zero, so fractional ms
//     was invented evidence in waitPhaseMs/lastFailure
//     and counted nowhere. Integral string/float forms
//     stay valid; fractional/garbage/bool/negative are
//     invalid, unknown (never measured), and counted.
// (2) tsLocal was copied verbatim into slowest/
//     lastFailure (CleanText only): malformed or
//     credential-shaped text exported as a timestamp,
//     and a local stamp hours away from tsUtc was
//     silently trusted. Missing/empty is the legacy
//     class; malformed and mismatched-vs-tsUtc are
//     counted in summary + audit facet, and the
//     exported tsLocal is re-derived from tsUtc when
//     the stored one cannot be trusted.
internal static class BughuntMon0637d27Tests
{
    private static string FreshDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0637d27" + tag + "-" +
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
        // Doc summary, not the sendable export: the
        // export redactor rewrites waitPhaseMs values.
        BugMonitor.OverrideLogsDir = dir;
        BugMonitor.RecordStructured("info", "general",
            "probe0637d27", "recorded", "trigger summary",
            null, 0, null, "Excel", "16.0", null, true);
        BugMonitor.FlushPending();
        JObject doc = JObject.Parse(File.ReadAllText(
            BugMonitor.BugFilePath));
        return doc["summary"] as JObject;
    }

    public static void Run(Action<bool, string> check)
    {
        string prevDir = BugMonitor.OverrideLogsDir;
        try
        {
            DateTime now = DateTime.UtcNow;

            // 1a. Integral string/float waitMs valid.
            string dir1 = FreshDir("a");
            var e1 = new JArray();
            var a1 = Ev(now, 1, "a1");
            a1["waitingFor"] = "provider_first_token";
            a1["waitMs"] = "500"; e1.Add(a1);
            var a2 = Ev(now, 2, "a2");
            a2["waitingFor"] = "provider_first_token";
            a2["waitMs"] = 250.0; e1.Add(a2);
            var a3 = Ev(now, 3, "a3");
            a3["waitingFor"] = "provider_first_token";
            a3["waitMs"] = "125.0"; e1.Add(a3);
            SeedDoc(dir1, e1);
            JObject sum1 = SummaryOf(dir1);
            var wait1 = sum1 == null ? null
                : sum1["waitPhaseMs"] as JObject;
            check(sum1 != null && wait1 != null &&
                I(sum1, "invalidWaitMsEvents") == 0 &&
                BugMonitor.SafeLong(
                    wait1["provider_first_token"], -1) == 875,
                "mon0637d27: string/integral-float " +
                "waitMs valid and measured");

            // 1b. Fractional/garbage/bool/negative waitMs
            // is unknown, never truncated/rounded/zero.
            string dir2 = FreshDir("b");
            var e2 = new JArray();
            object[] badWaits = { 99.5, "99.5", -0.5,
                "abc", true, -5 };
            for (int i = 0; i < badWaits.Length; i++)
            {
                var ev = Ev(now, i + 1, "b" + i);
                ev["waitingFor"] = "provider_first_token";
                ev["waitMs"] = JToken.FromObject(
                    badWaits[i]);
                e2.Add(ev);
            }
            SeedDoc(dir2, e2);
            JObject sum2 = SummaryOf(dir2);
            var wait2 = sum2 == null ? null
                : sum2["waitPhaseMs"] as JObject;
            var unknown2 = sum2 == null ? null
                : sum2["waitPhaseUnknown"] as JObject;
            check(sum2 != null &&
                I(sum2, "invalidWaitMsEvents") == 6 &&
                (wait2 == null ||
                 wait2["provider_first_token"] == null) &&
                unknown2 != null &&
                I(unknown2, "provider_first_token") == 6,
                "mon0637d27: fractional/garbage/bool/" +
                "negative waitMs invalid and unknown");

            // 1c. phaseElapsedMs/previousElapsedMs same
            // rule; fractional previous elapsed must not
            // attribute a truncated completed wait.
            string dir3 = FreshDir("c");
            var c1 = Ev(now, 1, "c1");
            c1["operation"] = "request_phase";
            c1["waitingFor"] = "provider_first_token";
            c1["phaseElapsedMs"] = 99.5;
            var c2 = Ev(now, 2, "c2");
            c2["previousPhase"] = "provider_request_sent";
            c2["previousElapsedMs"] = "99.5";
            var c3 = Ev(now, 3, "c3");
            c3["previousPhase"] = "provider_request_sent";
            c3["previousElapsedMs"] = "120";
            SeedDoc(dir3, new JArray { c1, c2, c3 });
            JObject sum3 = SummaryOf(dir3);
            var wait3 = sum3 == null ? null
                : sum3["waitPhaseMs"] as JObject;
            check(sum3 != null && wait3 != null &&
                I(sum3, "invalidPhaseElapsedEvents") == 1 &&
                I(sum3, "invalidPreviousElapsedEvents") == 1 &&
                BugMonitor.SafeLong(
                    wait3["provider_first_token"], -1) == 120,
                "mon0637d27: fractional phase/previous " +
                "elapsed invalid, string previous valid");

            // 1d. Fractional ms not exported truncated in
            // lastFailure.
            string dir4 = FreshDir("d");
            var d1 = Ev(now, 1, "d1");
            d1["severity"] = "error";
            d1["status"] = "failed";
            d1["waitMs"] = 99.5;
            d1["phaseElapsedMs"] = "88.5";
            SeedDoc(dir4, new JArray { d1 });
            JObject sum4 = SummaryOf(dir4);
            var last4 = sum4 == null ? null
                : sum4["lastFailure"] as JObject;
            check(last4 != null &&
                last4["waitMs"] == null &&
                last4["phaseElapsedMs"] == null,
                "mon0637d27: fractional wait/phase ms " +
                "dropped from lastFailure");

            // 2. tsLocal integrity classes.
            string dir5 = FreshDir("e");
            var f1 = Ev(now, 1, "f1");
            var f2 = Ev(now, 2, "f2");
            f2["tsLocal"] = "not-a-time";
            var f3 = Ev(now, 3, "f3");
            f3["tsLocal"] = BugMonitor.FormatLocal(
                now.AddHours(5));
            var f4 = Ev(now, 4, "f4");
            f4.Remove("tsLocal");
            var f5 = Ev(now, 5, "f5");
            f5["tsLocal"] = "  ";
            var f6 = Ev(now, 6, "f6");
            f6["tsLocal"] = 12345;
            SeedDoc(dir5, new JArray
                { f1, f2, f3, f4, f5, f6 });
            JObject sum5 = SummaryOf(dir5);
            check(sum5 != null &&
                I(sum5, "missingTsLocalEvents") == 2 &&
                I(sum5, "invalidTsLocalEvents") == 2 &&
                I(sum5, "mismatchedTsLocalEvents") == 1,
                "mon0637d27: tsLocal missing/invalid/" +
                "mismatched counted");
            BugMonitor.OverrideLogsDir = dir5;
            BugMonitorAudit.ResetForTests();
            JObject report = BugMonitorAudit.Audit(
                null, null, null, null, null, null);
            var integrity = report["eventIntegrity"]
                as JObject;
            check(integrity != null &&
                I(integrity, "invalidTsLocalEvents") == 2 &&
                I(integrity, "mismatchedTsLocalEvents") == 1 &&
                I(integrity, "missingTsLocalEvents") == 2 &&
                BugMonitor.SafeBool(integrity["imperfect"]),
                "mon0637d27: audit facet names tsLocal " +
                "integrity, imperfect");

            // 2b. Untrusted tsLocal never exported: the
            // summary re-derives it from tsUtc.
            string dir6 = FreshDir("f");
            var g1 = Ev(now, 1, "g1");
            g1["severity"] = "error";
            g1["status"] = "failed";
            g1["durationMs"] = 7000;
            g1["tsLocal"] = "sk-not-a-timestamp-secret";
            SeedDoc(dir6, new JArray { g1 });
            JObject sum6 = SummaryOf(dir6);
            var last6 = sum6 == null ? null
                : sum6["lastFailure"] as JObject;
            var slowest6 = sum6 == null ? null
                : sum6["slowestEvents"] as JArray;
            // Instant compare: the doc round-trip may
            // render the offset stamp as a Z stamp.
            DateTimeOffset lastLocalParsed, slowLocalParsed;
            check(last6 != null && slowest6 != null &&
                slowest6.Count == 1 &&
                DateTimeOffset.TryParse(
                    BugMonitor.SafeString(last6["tsLocal"]),
                    out lastLocalParsed) &&
                DateTimeOffset.TryParse(
                    BugMonitor.SafeString(
                        ((JObject)slowest6[0])["tsLocal"]),
                    out slowLocalParsed) &&
                Math.Abs((lastLocalParsed.UtcDateTime -
                    now).TotalMilliseconds) <= 1000 &&
                Math.Abs((slowLocalParsed.UtcDateTime -
                    now).TotalMilliseconds) <= 1000 &&
                sum6.ToString().IndexOf(
                    "sk-not-a-timestamp",
                    StringComparison.Ordinal) < 0,
                "mon0637d27: malformed tsLocal re-derived " +
                "from tsUtc in summary");

            // 2c. Missing tsLocal alone is legacy.
            string dir7 = FreshDir("g");
            var h1 = Ev(now, 1, "h1");
            h1.Remove("tsLocal");
            SeedDoc(dir7, new JArray { h1 });
            BugMonitor.OverrideLogsDir = dir7;
            BugMonitorAudit.ResetForTests();
            JObject report7 = BugMonitorAudit.Audit(
                null, null, null, null, null, null);
            var integrity7 = report7["eventIntegrity"]
                as JObject;
            check(integrity7 != null &&
                I(integrity7, "missingTsLocalEvents") == 1 &&
                I(integrity7, "invalidTsLocalEvents") == 0 &&
                I(integrity7, "mismatchedTsLocalEvents") == 0 &&
                !BugMonitor.SafeBool(
                    integrity7["imperfect"]),
                "mon0637d27: missing tsLocal legacy only");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = prevDir;
        }
    }
}
