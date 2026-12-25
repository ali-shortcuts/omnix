using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor-lane bug hunt 2026-12-24 12:07 Kabul.
internal static class BughuntMon1207Tests
{
    public static void Run(Action<bool, string> check)
    {
        DiagnoseUnverifiedProse(check);
        DiagnoseNegatedZeroForms(check);
        GuardLabelAndStamp(check);
        GuardSwitchText(check);
        ReportCleanForms(check);
        ReportDanglingDistinct(check);
        RedactorLeaks(check);
        CollectRichTsPhase(check);
        StatusDriftAndLoggerCap(check);
        DualAllowances(check);
    }

    private static void DiagnoseUnverifiedProse(Action<bool, string> check)
    {
        // "not verified" / pending verification on a success status
        // diagnosed verified_success: only unverified/verified=false
        // were ambiguity markers.
        check(MonitorIntelligence.Diagnose("database", "apply",
                "success", "writes done; not verified yet")
                .RootCause == "ambiguous_outcome",
            "mon1207 diag: not verified is ambiguous");
        check(MonitorIntelligence.Diagnose("database", "apply",
                "success", "verification pending; readback pending")
                .RootCause == "ambiguous_outcome",
            "mon1207 diag: verification pending is ambiguous");
        check(MonitorIntelligence.Diagnose("database", "apply",
                "success", "awaiting readback")
                .RootCause == "ambiguous_outcome",
            "mon1207 diag: awaiting readback is ambiguous");
    }

    private static void DiagnoseNegatedZeroForms(Action<bool, string> check)
    {
        // mismatch-free / error_free / colon-none / word-zero forms
        // turned clean successes into recorded_failure.
        check(MonitorIntelligence.Diagnose("tool", "write",
                "success", "mismatch-free error_free failure_free")
                .RootCause == "verified_success",
            "mon1207 diag: -free/_free forms are clean");
        check(MonitorIntelligence.Diagnose("tool", "write",
                "success", "failures: zero; errors: none; failed: none")
                .RootCause == "verified_success",
            "mon1207 diag: colon zero/none counts are clean");
        check(MonitorIntelligence.Diagnose("tool", "write",
                "success", "errorless run, timeouts: 0")
                .RootCause == "verified_success",
            "mon1207 diag: errorless is clean");
    }

    private static void GuardLabelAndStamp(Action<bool, string> check)
    {
        // Case-only difference in the English waiting label was a
        // false header violation particle.
        check(ActivityMonitorGuard.HeaderViolation(
                "waiting for model", "Waiting for model", "Stopping")
                == "",
            "mon1207 guard: header case-insensitive");
        // Bidi mark prefix / fullwidth digits+colon rendered by
        // some locales failed the full-stamp shape check.
        check(ActivityMonitorGuard.IsFullTimeStamp("\u200e16:37:05"),
            "mon1207 guard: stamp with bidi mark");
        check(ActivityMonitorGuard.IsFullTimeStamp(
                "\uff11\uff16\uff1a\uff13\uff17\uff1a\uff10\uff15"),
            "mon1207 guard: fullwidth stamp");
        check(!ActivityMonitorGuard.IsFullTimeStamp("\u200e16:37"),
            "mon1207 guard: bidi hour-minute still rejected");
    }

    private static void GuardSwitchText(Action<bool, string> check)
    {
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                "Please swap the model and try again"),
            "mon1207 guard: swap the model forbidden");
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                "Choose a working model to continue"),
            "mon1207 guard: choose a working model forbidden");
        // Ezafe hamza form: ارائه‌دهندهٔ دیگری
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                "\u0627\u0631\u0627\u0626\u0647\u200c\u062f\u0647\u0646\u062f\u0647\u0654 " +
                "\u062f\u06cc\u06af\u0631\u06cc \u0627\u0646\u062a\u062e\u0627\u0628 \u06a9\u0646\u06cc\u062f"),
            "mon1207 guard: fa ezafe another provider forbidden");
    }

    private static JObject Ev(string ev, string status)
    {
        return new JObject
        {
            ["event"] = ev,
            ["traceId"] = "0123456789abcdef",
            ["status"] = status,
            ["host"] = "Excel",
        };
    }

    private static void ReportCleanForms(Action<bool, string> check)
    {
        // Float elapsedMs (JSON 20000.0 from some writers) was
        // dropped silently: no long-stage finding, no duration.
        var slow = Ev("provider_round", "success");
        slow["elapsedMs"] = 20000.0;
        var report = DiagnosticReport.Analyze(new[] { slow });
        var req = (JObject)((JArray)report["requests"])[0];
        check(((JArray)req["findings"]).OfType<JObject>()
                .Any(f => (string)f["code"] == "long_stage_observed"),
            "mon1207 report: float elapsedMs long stage");
        check((long?)((JObject)((JArray)req["timeline"])[0])
                ["elapsedMs"] == 20000,
            "mon1207 report: float elapsedMs retained");

        // Whitespace-padded event/status and spaced host name
        // were dropped/stripped, merging host groups.
        var padded = Ev(" request_start ", " failed ");
        padded["host"] = "Power Point";
        var report2 = DiagnosticReport.Analyze(new[] { padded });
        check((int)report2["retainedEvents"] == 1 &&
              (int)report2["strippedStatusFields"] == 0,
            "mon1207 report: padded event/status retained");
        var reqs2 = (JArray)report2["requests"];
        var req2 = reqs2.Count > 0 ? (JObject)reqs2[0] : new JObject();
        check((string)req2["host"] == "PowerPoint",
            "mon1207 report: spaced host canonicalized");
    }

    private static void ReportDanglingDistinct(Action<bool, string> check)
    {
        // Two dangling starts of the same stage produced two
        // findings both carrying the SECOND start's timestamp:
        // the first start's exact time was lost.
        var a = Ev("tool_execute_start", "start");
        a["tool"] = "write_cells";
        a["tsUtc"] = "2026-12-24T08:00:00.0000000Z";
        var b = Ev("tool_execute_start", "start");
        b["tool"] = "write_cells";
        b["tsUtc"] = "2026-12-24T08:05:00.0000000Z";
        var report = DiagnosticReport.Analyze(new[] { a, b });
        var req = (JObject)((JArray)report["requests"])[0];
        var dangling = ((JArray)req["findings"]).OfType<JObject>()
            .Where(f => (string)f["code"] == "stage_without_end_event")
            .Select(f => (string)f["tsUtc"]).ToList();
        check(dangling.Count == 2 &&
              dangling.Any(t => t != null && t.Contains("08:00:00")) &&
              dangling.Any(t => t != null && t.Contains("08:05:00")),
            "mon1207 report: dangling starts keep own timestamps");
    }

    private static void RedactorLeaks(Action<bool, string> check)
    {
        const string v = "AbCd1234EfGh5678";
        check(!LogRedactor.Redact("SERVICE_ACCOUNT_KEY=" + v).Contains(v),
            "mon1207 redact: multi-segment *_KEY");
        check(!LogRedactor.Redact("ENCRYPTION_KEY_ID=" + v).Contains(v),
            "mon1207 redact: *_KEY_ID");
        check(!LogRedactor.Redact(
                "\u0631\u0645\u0632 \u0639\u0628\u0648\u0631 " +
                "\u0645\u0646 " + v + " \u0627\u0633\u062a").Contains(v),
            "mon1207 redact: fa ramz-e obur");
        check(!LogRedactor.Redact(
                "\u067e\u0633\u0648\u0631\u062f \u0645\u0646: " + v)
                .Contains(v),
            "mon1207 redact: fa password colon");
        string dop = "dop_v1_" + new string('a', 32) + new string('1', 32);
        check(!LogRedactor.Redact("x " + dop + " y").Contains(dop),
            "mon1207 redact: DigitalOcean dop_v1");
        check(!LogRedactor.Redact("x glpat-" + v + "IjKl y")
                .Contains("glpat-" + v),
            "mon1207 redact: GitLab glpat");
        string shp = "shpat_" + new string('b', 32);
        check(!LogRedactor.Redact("x " + shp + " y").Contains(shp),
            "mon1207 redact: Shopify shpat");
        check(!LogRedactor.Redact("password\u061c=" + v).Contains(v),
            "mon1207 redact: U+061C splits keyword");
        check(!LogRedactor.Redact(
                "{\"api\\u005fkey\":\"" + v + "\"}").Contains(v),
            "mon1207 redact: encoded JSON key name");
        check(!LogRedactor.Redact("api_key => \"" + v + "\"").Contains(v),
            "mon1207 redact: double-quoted arrow value");
        check(!LogRedactor.RedactForExport(
                "curl -u ali:S3cr3tPass9 https://api.example.com/v1")
                .Contains("S3cr3tPass9"),
            "mon1207 redact: curl -u basic auth export");
        check(!LogRedactor.Redact(
                "curl --user ali:S3cr3tPass9 https://api.example.com/v1")
                .Contains("S3cr3tPass9"),
            "mon1207 redact: curl --user basic auth");
    }

    private static string FreshDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1207-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        BugMonitor.OverrideLogsDir = dir;
        Logger.HostName = "Excel";
        Logger.OfficeVersion = "16.0";
        BugMonitorAudit.ResetForTests();
        DualMonitor.Reset();
        typeof(Logger).GetField("_baseDir",
            System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Static)
            .SetValue(null, dir);
        return dir;
    }

    private static void Cleanup(string dir)
    {
        BugMonitor.OverrideLogsDir = null;
        BugMonitorAudit.ResetForTests();
        DualMonitor.Reset();
        typeof(Logger).GetField("_baseDir",
            System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Static)
            .SetValue(null, null);
        try { Directory.Delete(dir, true); } catch { }
    }

    private static List<JObject> Timeline(JObject report)
    {
        return ((JArray)report["requests"]).OfType<JObject>()
            .SelectMany(r => ((JArray)r["timeline"]).OfType<JObject>())
            .ToList();
    }

    private static void CollectRichTsPhase(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            RuntimeDiagnosticJournal.ChatText("user",
                new string('a', 40000), null);
            RuntimeDiagnosticJournal.Event("request_phase", null,
                "streaming", null, null,
                "phase=streaming;previousPhase=provider_request_sent;" +
                "previousElapsedMs=35000;waitingFor=provider_stream");
            var report = DiagnosticReport.Collect();
            var rows = Timeline(report);
            var chat = rows.FirstOrDefault(
                r => (string)r["event"] == "chat_text");
            check(chat != null &&
                  (int)report["truncatedEventMarkers"] == 0,
                "mon1207 collect: truncated rich event kept");
            check(chat != null && chat["tsUtc"] != null,
                "mon1207 collect: tsUtc survives Collect");
            check(chat != null &&
                  (bool?)chat["truncated"] == true &&
                  (long?)chat["originalChars"] == 40000,
                "mon1207 collect: truncation fields exported");
            var phase = rows.FirstOrDefault(
                r => (string)r["event"] == "request_phase");
            check(phase != null &&
                  (long?)phase["previousElapsedMs"] == 35000 &&
                  (string)phase["waitingFor"] == "provider_stream" &&
                  (string)phase["previousPhase"] ==
                      "provider_request_sent",
                "mon1207 collect: wait phase duration exported");
        }
        finally { Cleanup(dir); }
    }

    private static void StatusDriftAndLoggerCap(Action<bool, string> check)
    {
        var click = Ev("ui_click", "on_send");
        var chat = Ev("chat_text", "model");
        var report = DiagnosticReport.Analyze(new[] { click, chat });
        var rows = Timeline(report);
        check(rows.Any(r => (string)r["status"] == "on_send") &&
              rows.Any(r => (string)r["status"] == "model") &&
              (int)report["strippedStatusFields"] == 0,
            "mon1207 report: ui action + model role kept");
        string capped = Logger.RedactCapped(
            "cookie: " + new string('x', 300000) + ";rootCause=tail",
            20000);
        check(capped.Contains("[truncated]"),
            "mon1207 logger: shrink truncation marked");
    }

    private static JObject DualEv(string id, string ts, string sev)
    {
        return new JObject
        {
            ["id"] = id, ["sessionId"] = "0123456789abcdef",
            ["seq"] = 1, ["tsUtc"] = ts, ["severity"] = sev,
            ["category"] = "test", ["operation"] = "probe_op",
            ["status"] = "failed", ["outcome"] = "failure",
            ["fingerprint"] = "fp-" + id, ["host"] = "Excel",
            ["traceId"] = "no-trace"
        };
    }

    private static void DualAllowances(Action<bool, string> check)
    {
        const string t1 = "2026-12-24T08:00:00.000Z";
        const string t2 = "2026-12-24T09:00:00.000Z";
        // Greedy pool consumption: warning must use its trim pool,
        // leaving PendingAny for the error.
        string dir = FreshDir();
        try
        {
            DualMonitor.Record(DualEv("w1", t1, "warning"));
            DualMonitor.Record(DualEv("e1", t1, "error"));
            List<JObject> ignored;
            var cmp = DualMonitor.CompareAndExport(new JArray(),
                new DualMonitor.EvictionAllowance
                {
                    PendingAny = 1, PendingAnyLastTs = t1,
                    Warning = 1, WarningLastTs = t1
                }, out ignored);
            check((long)cmp["comparison"]["onlyInSecondCount"] == 0,
                "mon1207 dual: allowance pools most-constrained first");
        }
        finally { Cleanup(dir); }

        // Trim-evicted error ledgered but never excused.
        dir = FreshDir();
        try
        {
            DualMonitor.Record(DualEv("a1", t1, "error"));
            DualMonitor.Record(DualEv("b1", t2, "error"));
            var doc = new JObject
            {
                ["trimEvictedBySeverity"] = new JObject
                {
                    ["error"] = new JObject
                    {
                        ["count"] = 1, ["events"] = 1,
                        ["lastTsUtc"] = t2
                    }
                },
                ["droppedByReason"] = new JObject
                { ["event_cap"] = 1 }
            };
            var allowance = (DualMonitor.EvictionAllowance)
                typeof(BugMonitor).GetMethod("BuildEvictionAllowance",
                    System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.Static)
                    .Invoke(null, new object[] { doc });
            List<JObject> ignored;
            var primary = new JArray { DualEv("a1", t1, "error") };
            var cmp = DualMonitor.CompareAndExport(primary,
                allowance, out ignored);
            check((long)cmp["comparison"]["onlyInSecondCount"] == 0,
                "mon1207 dual: trim-evicted error excused");
        }
        finally { Cleanup(dir); }

        // Clock-skewed deduped repeat: earliest original ts widens
        // the dedupe window.
        dir = FreshDir();
        try
        {
            DualMonitor.Record(DualEv("old1",
                "2026-12-24T10:00:00.000Z", "error"));
            var retained = DualEv("r1",
                "2026-12-24T11:55:00.000Z", "error");
            DualMonitor.Record(retained);
            var repeat = DualEv("r2",
                "2026-12-24T11:00:00.000Z", "error");
            repeat["fingerprint"] = "fp-r1";
            DualMonitor.Record(repeat);
            var primRetained = DualEv("r1",
                "2026-12-24T11:55:00.000Z", "error");
            primRetained["repeatCount"] = 2;
            primRetained["lastSeenUtc"] = "2026-12-24T12:00:00.000Z";
            primRetained["lastRepeatUtc"] =
                "2026-12-24T12:00:00.000Z";
            primRetained["earliestRepeatOriginalUtc"] =
                "2026-12-24T11:00:00.000Z";
            var primary = new JArray
            {
                DualEv("old1", "2026-12-24T10:00:00.000Z", "error"),
                primRetained
            };
            List<JObject> ignored;
            var cmp = DualMonitor.CompareAndExport(primary,
                new DualMonitor.EvictionAllowance(), out ignored);
            check((long)cmp["comparison"]["onlyInSecondCount"] == 0,
                "mon1207 dual: skewed deduped repeat excused");
        }
        finally { Cleanup(dir); }
    }
}
