using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-27 09:07. Backlog:
// (1) Remaining typed particles (properties/click/
//     suppressedRepeats/omitted/clockSkewMs/hresult/
//     activityId/audit+dual counts, bool particles,
//     *Chars/*Truncated/*Capped stamps) present-but-
//     unusable counted nowhere.
// (2) thread vs threadId conflict: summary counted
//     only threadId (journal-spelling-only event read
//     missing, invalid thread ignored, differing pair
//     invisible); DiagnosticReport exported both
//     contradictory identities silently.
// (3) Fractional/signed token OutcomeOf/failedWrites:
//     failedWrites=+3 and verified=0.0/0.5 read clean
//     success; duplicate fractional/overflow
//     failedWrites left structured particle at 0
//     while OutcomeOf said ambiguous (both monitors).
internal static class BughuntMon0907d27Tests
{
    private static string FreshDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0907d27" + tag + "-" +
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
            "probe0907d27", "recorded", "trigger summary",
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

            // 1. Remaining typed-particle integrity.
            string dir1 = FreshDir("a");
            var t1 = Ev(now, 1, "t1");
            t1["threadId"] = 5;
            t1["properties"] = 1.5;
            t1["click"] = "x";
            t1["suppressedRepeats"] = true;
            t1["breadcrumbsOmitted"] = -1;
            t1["innerExceptionsOmitted"] = 2.5;
            t1["clockSkewMs"] = "1.5";
            t1["hresult"] = 1.5;
            t1["activityId"] = 0;
            t1["disagreements"] = -2;
            t1["disagreementsOmitted"] = "y";
            t1["checksRun"] = 3.5;
            t1["checksSkipped"] = false;
            t1["findingCount"] = -1;
            t1["auditErrors"] = "1.5";
            t1["auditWarnings"] = 0.5;
            t1["auditInfos"] = "z";
            t1["dualDisagreements"] = -3;
            t1["verified"] = 0.5;
            t1["explicit"] = "maybe";
            t1["detailChars"] = -4;
            t1["summaryTruncated"] = 1.5;
            t1["waitMsCapped"] = "perhaps";
            var t2 = Ev(now, 2, "t2");
            t2["threadId"] = "6";
            t2["properties"] = 3;
            t2["click"] = 1.0;
            t2["suppressedRepeats"] = "2";
            t2["breadcrumbsOmitted"] = 0;
            t2["innerExceptionsOmitted"] = 1;
            t2["clockSkewMs"] = -250;
            t2["hresult"] = -2147467259L;
            t2["activityId"] = 7;
            t2["disagreements"] = 0;
            t2["disagreementsOmitted"] = 0;
            t2["checksRun"] = 10;
            t2["checksSkipped"] = 1;
            t2["findingCount"] = 2;
            t2["auditErrors"] = 0;
            t2["auditWarnings"] = 1;
            t2["auditInfos"] = 1;
            t2["dualDisagreements"] = 0;
            t2["verified"] = true;
            t2["explicit"] = "1.0";
            t2["detailChars"] = 120;
            t2["summaryTruncated"] = false;
            t2["waitMsCapped"] = true;
            SeedDoc(dir1, new JArray { t1, t2 });
            JObject sum1 = SummaryOf(dir1);
            string[] keys =
            {
                "invalidPropertiesEvents",
                "invalidClickEvents",
                "invalidSuppressedRepeatsEvents",
                "invalidBreadcrumbsOmittedEvents",
                "invalidInnerExceptionsOmittedEvents",
                "invalidClockSkewMsEvents",
                "invalidHresultEvents",
                "invalidActivityIdEvents",
                "invalidDisagreementsEvents",
                "invalidDisagreementsOmittedEvents",
                "invalidChecksRunEvents",
                "invalidChecksSkippedEvents",
                "invalidFindingCountEvents",
                "invalidAuditErrorsEvents",
                "invalidAuditWarningsEvents",
                "invalidAuditInfosEvents",
                "invalidDualDisagreementsEvents",
                "invalidBoolParticleEvents",
                "invalidCharsEvents"
            };
            bool allOne = sum1 != null;
            foreach (string k in keys)
                if (I(sum1, k) != 1) allOne = false;
            check(allOne,
                "mon0907d27: remaining typed particles " +
                "counted invalid, integral/bool forms " +
                "valid");
            JObject integrity1 = IntegrityOf(dir1);
            bool facetOne = integrity1 != null;
            foreach (string k in keys)
                if (I(integrity1, k) != 1) facetOne = false;
            check(facetOne &&
                BugMonitor.SafeBool(
                    integrity1["imperfect"]),
                "mon0907d27: audit facet names " +
                "remaining typed-particle integrity");

            // 2. thread/threadId conflict classes.
            string dir2 = FreshDir("b");
            var c1 = Ev(now, 1, "c1");
            c1["thread"] = 9; // journal spelling only
            var c2 = Ev(now, 2, "c2");
            c2["thread"] = 9;
            c2["threadId"] = 11; // conflict
            var c3 = Ev(now, 3, "c3");
            c3["thread"] = 7.5; // invalid alias
            c3["threadId"] = 7;
            var c4 = Ev(now, 4, "c4"); // neither: missing
            var c5 = Ev(now, 5, "c5");
            c5["thread"] = "12";
            c5["threadId"] = 12.0; // same identity
            SeedDoc(dir2,
                new JArray { c1, c2, c3, c4, c5 });
            JObject sum2 = SummaryOf(dir2);
            check(sum2 != null &&
                I(sum2, "missingThreadIdEvents") == 1 &&
                I(sum2, "invalidThreadIdEvents") == 1 &&
                I(sum2,
                    "conflictingThreadIdEvents") == 1,
                "mon0907d27: thread alias satisfies " +
                "identity, invalid/conflicting pair " +
                "counted, only neither missing");
            JObject integrity2 = IntegrityOf(dir2);
            check(integrity2 != null &&
                I(integrity2,
                    "conflictingThreadIdEvents") == 1 &&
                BugMonitor.SafeBool(
                    integrity2["imperfect"]),
                "mon0907d27: audit facet names thread " +
                "conflict as imperfect");

            var d1 = new JObject
            {
                ["event"] = "tool_execute_end",
                ["traceId"] = "0123456789abcdef",
                ["status"] = "failed",
                ["thread"] = 9,
                ["threadId"] = 11
            };
            JObject rep1 = DiagnosticReport.Analyze(
                new List<JObject> { d1 });
            var tl1 = (JObject)rep1["requests"][0]
                ["timeline"][0];
            var find1 = (JObject)rep1["requests"][0]
                ["findings"][0];
            check(BugMonitor.SafeLong(
                    tl1["thread"], -1) == 11 &&
                BugMonitor.SafeLong(
                    tl1["threadId"], -1) == 11 &&
                BugMonitor.SafeBool(
                    tl1["threadConflict"]) &&
                BugMonitor.SafeBool(
                    find1["threadConflict"]),
                "mon0907d27: export canonicalises " +
                "conflicting thread pair, flags it");
            var d2 = new JObject
            {
                ["event"] = "tool_execute_end",
                ["traceId"] = "0123456789abcdef",
                ["status"] = "failed",
                ["thread"] = "12",
                ["threadId"] = 12.0
            };
            JObject rep2 = DiagnosticReport.Analyze(
                new List<JObject> { d2 });
            var tl2 = (JObject)rep2["requests"][0]
                ["timeline"][0];
            check(BugMonitor.SafeLong(
                    tl2["thread"], -1) == 12 &&
                tl2["threadConflict"] == null,
                "mon0907d27 guard: agreeing thread " +
                "forms export unflagged");

            // 3. Fractional/signed write-evidence tokens.
            check(RuntimeDiagnosticJournal.OutcomeOf(
                    "success",
                    "verified=true;failedWrites=+3") ==
                    "ambiguous" &&
                RuntimeDiagnosticJournal.OutcomeOf(
                    "success", "verified=0.0") ==
                    "ambiguous" &&
                RuntimeDiagnosticJournal.OutcomeOf(
                    "success", "verified=0.5") ==
                    "ambiguous" &&
                RuntimeDiagnosticJournal.OutcomeOf(
                    "success", "verified=+0") ==
                    "ambiguous" &&
                RuntimeDiagnosticJournal.OutcomeOf(
                    "success",
                    "verified=true;failedWrites=0.0") ==
                    "ambiguous" &&
                RuntimeDiagnosticJournal.OutcomeOf(
                    "success",
                    "verified=true;failedWrites=many") ==
                    "ambiguous",
                "mon0907d27: signed/fractional/garbage " +
                "write evidence never clean success");
            check(RuntimeDiagnosticJournal.OutcomeOf(
                    "success",
                    "verified=1.0;failedWrites=+0") ==
                    "success" &&
                RuntimeDiagnosticJournal.OutcomeOf(
                    "success",
                    "verified=yes;failedWrites=0") ==
                    "success",
                "mon0907d27 guard: integral true/zero " +
                "evidence stays success");
            check(MonitorIntelligence.Diagnose(
                    "general", "probe", "success",
                    "verified=true;failedWrites=+3")
                    .RootCause == "ambiguous_outcome" &&
                MonitorIntelligence.Diagnose(
                    "general", "probe", "success",
                    "verified=0.5").RootCause ==
                    "ambiguous_outcome",
                "mon0907d27: Diagnose agrees with " +
                "OutcomeOf on signed/fractional tokens");

            // Duplicate evidence: structured particle
            // must not stay at the clean first value.
            var jo = new JObject();
            RuntimeDiagnosticJournal.AddStructuredFields(
                jo, null,
                "verified=true;verified=0.0;" +
                "failedWrites=0;failedWrites=3.0");
            check(jo["verified"] != null &&
                jo["verified"].Type ==
                    JTokenType.Boolean &&
                !BugMonitor.SafeBool(jo["verified"]) &&
                BugMonitor.SafeLong(
                    jo["failedWrites"], -1) == 3,
                "mon0907d27: journal duplicate " +
                "fractional evidence wins structured");
            var jo2 = new JObject();
            RuntimeDiagnosticJournal.AddStructuredFields(
                jo2, null,
                "failedWrites=0;failedWrites=0.5");
            check(jo2["failedWrites"] != null &&
                BugMonitor.SafeString(
                    jo2["failedWrites"]) == "0.5",
                "mon0907d27: journal fractional " +
                "failedWrites stays visible, not 0");
            string dir3 = FreshDir("c");
            BugMonitor.OverrideLogsDir = dir3;
            BugMonitor.RecordStructured("error",
                "general", "dup_probe0907", "failed",
                "dup probe failed",
                "verified=true;verified=0.5;" +
                "failedWrites=0;" +
                "failedWrites=99999999999999999999999",
                0, null, "Excel", "16.0",
                "0123456789abcdef", true);
            BugMonitor.FlushPending();
            JObject doc3 = JObject.Parse(File.ReadAllText(
                BugMonitor.BugFilePath));
            JObject ev3 = null;
            foreach (JToken t in (JArray)doc3["events"])
                if (BugMonitor.SafeString(
                        ((JObject)t)["operation"]) ==
                    "dup_probe0907")
                    ev3 = (JObject)t;
            check(ev3 != null &&
                ev3["verified"] != null &&
                ev3["verified"].Type ==
                    JTokenType.Boolean &&
                !BugMonitor.SafeBool(ev3["verified"]) &&
                ev3["failedWrites"] != null &&
                BugMonitor.SafeString(
                    ev3["failedWrites"]) ==
                    "99999999999999999999999",
                "mon0907d27: mirror duplicate " +
                "fractional/overflow evidence wins");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = prevDir;
        }
    }
}
