using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor-lane bug hunt 2026-12-24 05:07 Kabul: snapshot-transient
// permanent disagreement, chain restart false agreement, unbounded
// only-second info excuse, old-doc eviction allowance zero, ledger
// without lastTs infinite window, stale allowance on re-read,
// recovered append-failure dualSeq gap, segment-hole unbounded
// lower bound, transient >50 cap + pending identity, dedupe greedy
// window + unparseable ts, primary mutex fail-open, chain-tail
// .2/.3 fallback, spaced-path redaction leaks/prose eating,
// runtime-events truncation marker identity, sticky log mutex flag,
// intelligence prose negations, guard fa new-model forms.
internal static class BughuntMon0507Tests
{
    private static string FreshDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0507-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        BugMonitor.OverrideLogsDir = dir;
        Logger.HostName = "Excel";
        Logger.OfficeVersion = "16.0";
        return dir;
    }

    private static void Cleanup(string dir)
    {
        BugMonitor.OverrideLogsDir = null;
        try { Directory.Delete(dir, true); } catch { }
    }

    private static JObject Ev(string id, string ts, string severity,
        string fingerprint)
    {
        return new JObject
        {
            ["id"] = id,
            ["sessionId"] = "0123456789abcdef",
            ["seq"] = 1,
            ["tsUtc"] = ts,
            ["severity"] = severity,
            ["category"] = "test",
            ["operation"] = "probe_op",
            ["status"] = "failed",
            ["outcome"] = "failure",
            ["fingerprint"] = fingerprint,
            ["host"] = "Excel",
            ["traceId"] = "no-trace"
        };
    }

    private static void WriteSecond(string dir, string suffix,
        params JObject[] records)
    {
        var lines = new List<string>();
        foreach (JObject rec in records)
            lines.Add(rec.ToString(Newtonsoft.Json.Formatting.None));
        File.WriteAllLines(Path.Combine(dir,
            "omnix-bugs-second.jsonl" + suffix), lines);
    }

    public static void Run(Action<bool, string> check)
    {
        Dual(check);
        RedactionLogger(check);
        IntelligenceGuard(check);
        LateHunters(check);
    }

    private static void Dual(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            var oldError = Ev("a-1", "2026-12-20T00:00:00.000Z",
                "error", "fp-old");
            // Unbounded info excuse: lost info with no ledger
            // must disagree now.
            var lostInfo = Ev("a-2", "2026-12-21T00:00:00.000Z",
                "info", "fp-info");
            WriteSecond(dir, "", oldError, lostInfo);
            var primary = new JArray { oldError.DeepClone() };
            JObject dual = DualMonitor.CompareAndExport(primary);
            var cmp = dual["comparison"] as JObject;
            check(cmp != null && (bool)cmp["disagreement"] &&
                    (long)cmp["onlyInSecondCount"] == 1,
                "mon0507 dual: lost info without allowance disagrees");
            // Bounded info ledger excuses exactly one.
            List<JObject> ignored;
            dual = DualMonitor.CompareAndExport(primary,
                new DualMonitor.EvictionAllowance
                {
                    Info = 1,
                    InfoLastTs = "2026-12-21T00:00:00.000Z"
                }, out ignored);
            cmp = dual["comparison"] as JObject;
            check(cmp != null &&
                    (long)cmp["onlyInSecondCount"] == 0 &&
                    (long)cmp["onlyInSecondInfoCount"] == 1,
                "mon0507 dual: info ledger allowance excuses one");
            // Ledger count without lastTs is not infinite window.
            var lostWarning = Ev("a-3",
                "2026-12-22T00:00:00.000Z", "warning", "fp-w");
            WriteSecond(dir, "", oldError, lostWarning);
            dual = DualMonitor.CompareAndExport(primary, 1, null);
            cmp = dual["comparison"] as JObject;
            check(cmp != null &&
                    (long)cmp["onlyInSecondCount"] == 1,
                "mon0507 dual: warning ledger without lastTs no excuse");
            // Legacy pool excuses pre-ledger evicted warning once.
            dual = DualMonitor.CompareAndExport(primary,
                new DualMonitor.EvictionAllowance { Legacy = 1 },
                out ignored);
            cmp = dual["comparison"] as JObject;
            check(cmp != null &&
                    (long)cmp["onlyInSecondCount"] == 0 &&
                    (long)cmp["scopedOutEvictedSecondCount"] == 1,
                "mon0507 dual: legacy trim pool excuses old-doc warning");
            // Old-doc allowance builder: event_cap without ledger.
            var oldDoc = new JObject
            {
                ["droppedByReason"] = new JObject
                {
                    ["event_cap"] = 3,
                    ["byte_cap"] = 1,
                    ["deferred_info_cap"] = 2
                }
            };
            var allowance = BugMonitor.BuildEvictionAllowance(oldDoc);
            check(allowance.Legacy == 4 &&
                    allowance.DeferredInfo >= 2,
                "mon0507 dual: old-doc allowance from droppedByReason");
            var ledgerDoc = new JObject
            {
                ["droppedByReason"] = new JObject
                {
                    ["event_cap"] = 5
                },
                ["trimEvictedBySeverity"] = new JObject
                {
                    ["warning"] = new JObject
                    {
                        ["count"] = 2,
                        ["lastTsUtc"] = "2026-12-21T00:00:00.000Z"
                    },
                    ["info"] = new JObject { ["count"] = 1 }
                }
            };
            allowance = BugMonitor.BuildEvictionAllowance(ledgerDoc);
            check(allowance.Warning == 2 && allowance.Info == 1 &&
                    allowance.Legacy == 2,
                "mon0507 dual: legacy pool subtracts ledger total");

            // Chain restart: dualSeq>1 with empty prevHash.
            var restarted = Ev("a-9", "2026-12-21T00:00:00.000Z",
                "error", "fp-r");
            restarted["dualSeq"] = 101;
            restarted["prevHash"] = "";
            restarted["hash"] = "deadbeef";
            WriteSecond(dir, "", restarted);
            dual = DualMonitor.CompareAndExport(
                new JArray { restarted.DeepClone() });
            cmp = dual["comparison"] as JObject;
            check(cmp != null && (bool)cmp["disagreement"] &&
                    (long)cmp["hashChainBreaks"] >= 1,
                "mon0507 dual: chain restart seq>1 empty prevHash breaks");

            // Dedupe greedy: wide window must not steal narrow's.
            var wide = Ev("d-1", "2026-12-20T00:00:00.000Z",
                "error", "fp-dup");
            wide["repeatCount"] = 2;
            wide["lastRepeatUtc"] = "2026-12-20T00:10:00.000Z";
            var narrow = Ev("d-2", "2026-12-20T00:04:00.000Z",
                "error", "fp-dup");
            narrow["repeatCount"] = 2;
            narrow["lastRepeatUtc"] = "2026-12-20T00:05:00.000Z";
            var repeatNarrow = Ev("d-3",
                "2026-12-20T00:04:30.000Z", "error", "fp-dup");
            var repeatWide = Ev("d-4",
                "2026-12-20T00:09:00.000Z", "error", "fp-dup");
            WriteSecond(dir, "", wide, narrow, repeatNarrow,
                repeatWide);
            dual = DualMonitor.CompareAndExport(
                new JArray { wide.DeepClone(), narrow.DeepClone() });
            cmp = dual["comparison"] as JObject;
            check(cmp != null &&
                    (long)cmp["dedupedRepeatCount"] == 2 &&
                    (long)cmp["onlyInSecondCount"] == 0,
                "mon0507 dual: dedupe earliest-ending window wins");
            // Unparseable second ts consumes no allowance.
            var badTs = Ev("d-5", "not-a-time", "error", "fp-dup");
            WriteSecond(dir, "", wide, badTs);
            dual = DualMonitor.CompareAndExport(
                new JArray { wide.DeepClone() });
            cmp = dual["comparison"] as JObject;
            check(cmp != null &&
                    (long)cmp["dedupedRepeatCount"] == 0 &&
                    (long)cmp["onlyInSecondCount"] == 1,
                "mon0507 dual: unparseable ts dedupe no excuse");

            // Stale allowance on re-read: provider supplies fresh.
            WriteSecond(dir, "", oldError, lostWarning);
            JArray used;
            dual = DualMonitor.CompareDualStable(primary,
                delegate { return primary; }, out used,
                new DualMonitor.EvictionAllowance(),
                delegate
                {
                    return new DualMonitor.EvictionAllowance
                    {
                        Warning = 1,
                        WarningLastTs =
                            "2026-12-22T00:00:00.000Z"
                    };
                });
            cmp = dual["comparison"] as JObject;
            check(cmp != null &&
                    (long)cmp["onlyInSecondCount"] == 0,
                "mon0507 dual: re-read uses fresh allowance");
        }
        finally { Cleanup(dir); }

        // Transient >50 in-flight only-second.
        string dir2 = FreshDir();
        try
        {
            string now = DateTime.UtcNow.ToString(
                "yyyy-MM-ddTHH:mm:ss.fffZ");
            for (int i = 0; i < 51; i++)
                DualMonitor.Record(Ev("t-" + i, now, "error",
                    "fp-t" + i));
            JArray used;
            JObject dual = DualMonitor.CompareDualStable(
                new JArray(), delegate { return new JArray(); },
                out used);
            var cmp = dual["comparison"] as JObject;
            check(cmp != null &&
                    (long)cmp["transientOnlySecondCount"] == 51,
                "mon0507 dual: transient classification beyond 50 cap");
        }
        finally { Cleanup(dir2); }

        // Snapshot mutex held: torn snapshot flagged transient,
        // not permanent disagreement for the caller.
        string dir3 = FreshDir();
        try
        {
            var ev = Ev("s-1", "2026-12-20T00:00:00.000Z",
                "error", "fp-s");
            WriteSecond(dir3, "", ev);
            var held = new System.Threading.ManualResetEventSlim();
            var release = new System.Threading.ManualResetEventSlim();
            var holder = new System.Threading.Thread(
                (System.Threading.ThreadStart)delegate
                {
                    using (var mutex = new System.Threading.Mutex(
                        false, DualMonitor.MutexName()))
                    {
                        mutex.WaitOne();
                        held.Set();
                        release.Wait(10000);
                        mutex.ReleaseMutex();
                    }
                });
            holder.Start();
            held.Wait(5000);
            JArray used;
            JObject dual = DualMonitor.CompareDualStable(
                new JArray(), delegate { return new JArray(); },
                out used);
            release.Set();
            holder.Join(5000);
            var cmp = dual["comparison"] as JObject;
            check(cmp != null && (bool)dual["snapshotTransient"] &&
                    cmp["transientSnapshotCount"] != null &&
                    (long)cmp["transientSnapshotCount"] == 1,
                "mon0507 dual: snapshot mutex timeout transient verdict");
        }
        finally { Cleanup(dir3); }

        // Chain-tail fallback to .2 when current+.1 missing.
        string dir4 = FreshDir();
        try
        {
            var tail = Ev("c-1", "2026-12-20T00:00:00.000Z",
                "error", "fp-c");
            DualMonitor.Record(tail);
            string second = Path.Combine(dir4,
                "omnix-bugs-second.jsonl");
            string line = File.ReadAllText(second).Trim();
            File.Delete(second);
            File.WriteAllText(second + ".2", line + "\n");
            DualMonitor.Reset();
            var next = Ev("c-2", "2026-12-20T00:01:00.000Z",
                "error", "fp-c2");
            DualMonitor.Record(next);
            string appended = File.ReadAllText(second);
            var rec = JObject.Parse(appended.Trim());
            check((long)rec["dualSeq"] == 2 &&
                    ((string)rec["prevHash"]).Length > 0,
                "mon0507 dual: chain tail adopted from .2 segment :: " +
                    appended);
        }
        finally { Cleanup(dir4); }
    }

    private static void RedactionLogger(Action<bool, string> check)
    {
        string home = LogRedactor.RedactForExport(
            "open ~/My Documents/salary report.xlsx failed badly");
        check(home.IndexOf("salary", StringComparison.Ordinal) < 0 &&
                home.IndexOf("Documents",
                    StringComparison.Ordinal) < 0 &&
                home.IndexOf("failed badly",
                    StringComparison.Ordinal) >= 0,
            "mon0507 redact: spaced home path redacted, prose kept");
        string env = LogRedactor.RedactForExport(
            "at %USERPROFILE%\\My Documents\\salary.xlsx today");
        check(env.IndexOf("salary", StringComparison.Ordinal) < 0 &&
                env.IndexOf("today", StringComparison.Ordinal) >= 0,
            "mon0507 redact: spaced env-var path redacted");
        string posix = LogRedactor.RedactForExport(
            "at /home/ali/My Documents/salary.xlsx today");
        check(posix.IndexOf("salary", StringComparison.Ordinal) < 0 &&
                posix.IndexOf("today", StringComparison.Ordinal) >= 0,
            "mon0507 redact: spaced posix path redacted");
        string unc = LogRedactor.RedactForExport(
            "at \\\\server\\My Share\\salary.xlsx today");
        check(unc.IndexOf("salary", StringComparison.Ordinal) < 0 &&
                unc.IndexOf("today", StringComparison.Ordinal) >= 0,
            "mon0507 redact: spaced UNC path redacted");
        string drive = LogRedactor.RedactForExport(
            "C:\\Docs\\file.xlsx failed badly today");
        check(drive.IndexOf("file.xlsx",
                    StringComparison.Ordinal) < 0 &&
                drive.IndexOf("failed badly today",
                    StringComparison.Ordinal) >= 0,
            "mon0507 redact: drive path does not eat prose");

        // Runtime-events truncation marker carries identity.
        string dir = FreshDir();
        try
        {
            var big = new JObject
            {
                ["seq"] = 424242,
                ["event"] = "request_complete",
                ["traceId"] = "0123456789abcdef",
                ["sessionId"] = "0123456789abcdef",
                ["host"] = "Excel",
                ["status"] = "success",
                ["tsUtc"] = "2026-12-24T00:00:00.000Z",
                ["text"] = new string('x', 70000)
            };
            bool wrote = Logger.RuntimeEventJson(
                big.ToString(Newtonsoft.Json.Formatting.None));
            check(wrote, "mon0507 logger: runtime event written");
            string[] lines = File.ReadAllLines(Path.Combine(
                Logger.LogsDir, "runtime-events.jsonl"));
            JObject marker = null;
            foreach (string l in lines)
            {
                try
                {
                    var parsed = JObject.Parse(l);
                    if (parsed["seq"] != null &&
                        parsed["seq"].Type ==
                            Newtonsoft.Json.Linq.JTokenType.Integer &&
                        (long)parsed["seq"] == 424242 &&
                        parsed["truncated"] != null)
                        marker = parsed;
                }
                catch { }
            }
            check(marker != null,
                "mon0507 logger: truncated marker present");
            check(marker["truncated"] != null &&
                    (long)marker["seq"] == 424242 &&
                    (string)marker["host"] == "Excel" &&
                    (string)marker["status"] == "success" &&
                    (string)marker["sessionId"] ==
                        "0123456789abcdef" &&
                    marker["tsUtc"] != null,
                "mon0507 logger: truncated marker keeps identity");
            JObject report = DiagnosticReport.Collect();
            check(report["truncatedEventMarkers"] != null &&
                    (long)report["truncatedEventMarkers"] >= 1,
                "mon0507 diagnostic: truncated markers counted apart");
        }
        finally { Cleanup(dir); }
    }

    private static void IntelligenceGuard(Action<bool, string> check)
    {
        check(MonitorIntelligence.Diagnose("tool", "write",
                "success", "not ambiguous, no error, 0 errors")
                .RootCause == "verified_success",
            "mon0507 intelligence: prose negations not failure");
        check(MonitorIntelligence.Diagnose("tool", "write",
                "success", "error-free verified").RootCause ==
                "verified_success",
            "mon0507 intelligence: error-free not failure");
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                "یک مدل جدیدی انتخاب کنید") &&
            ActivityMonitorGuard.IsForbiddenSwitchText(
                "ارائه‌دهنده جدید انتخاب کنید"),
            "mon0507 guard: fa new-model forms forbidden");
        check(ActivityMonitorGuard.HeaderViolation(
                "هنوز منتظر ارائه‌دهنده…", "در انتظار مدل",
                "در حال توقف", true) ==
                "header_forbidden_waiting_text",
            "mon0507 guard: fa still-waiting header forbidden");
    }

    private static void LateHunters(Action<bool, string> check)
    {
        string lower = LogRedactor.Redact(
            "key a1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6e7f8a9b0c1d2e3f4 end");
        check(lower.IndexOf("a1b2c3d4",
                    StringComparison.Ordinal) < 0 &&
                LogRedactor.Redact(
                    "provider_streaming_tool_argument_validation_failed")
                    .Contains("provider_streaming"),
            "mon0507 redact: lowercase opaque secret, snake kept");
        string user = LogRedactor.Redact(
            @"C:\Users\Ali Smith Jones\Documents\salary.xlsx");
        check(user.IndexOf("Smith", StringComparison.Ordinal) < 0 &&
                user.IndexOf("Jones", StringComparison.Ordinal) < 0,
            "mon0507 redact: three-word username local");
        string camel = LogRedactor.Redact(
            "myApiKey=AbCd1234EfGh5678 userPassword=ZxYw9876VuTs5432");
        check(camel.IndexOf("AbCd1234", StringComparison.Ordinal) < 0 &&
                camel.IndexOf("ZxYw9876", StringComparison.Ordinal) < 0,
            "mon0507 redact: camel compound assignments");
        string quoted = LogRedactor.Redact(
            "Cookie: \"AbCd1234EfGh5678\" " +
            "consumer_key=\"correct horse battery\"");
        check(quoted.IndexOf("AbCd1234", StringComparison.Ordinal) < 0 &&
                quoted.IndexOf("horse", StringComparison.Ordinal) < 0,
            "mon0507 redact: quoted header and spaced secondary");
        string host = LogRedactor.RedactForExport(
            "cannot resolve example.com api.provider.xyz:8443/v1 " +
            "myserver:11434/v1");
        check(host.IndexOf("example.com",
                    StringComparison.Ordinal) < 0 &&
                host.IndexOf("provider.xyz",
                    StringComparison.Ordinal) < 0 &&
                host.IndexOf("myserver",
                    StringComparison.Ordinal) < 0,
            "mon0507 redact: bare/intranet/xyz hosts export");
        string url = LogRedactor.RedactForExport(
            "https://api.example.com/My Documents/salary.xlsx end");
        check(url.IndexOf("salary", StringComparison.Ordinal) < 0 &&
                url.IndexOf("Documents",
                    StringComparison.Ordinal) < 0,
            "mon0507 redact: spaced URL tail export");
        check(MonitorIntelligence.Diagnose("tool", "write",
                "success", "errorCount=00; whitespace normalized")
                .RootCause == "verified_success",
            "mon0507 intelligence: zero 00 and whitespace");
        check(MonitorIntelligence.Diagnose("tool", "execute",
                "failed", "tool_call received; sheet missing; BadIndex")
                .RootCause == "office_target_missing",
            "mon0507 intelligence: office target beats tool_call");
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                "change your provider") &&
            ActivityMonitorGuard.IsForbiddenSwitchText(
                "تعویض ارائه‌دهنده") &&
            !ActivityMonitorGuard.IsForbiddenSwitchText(
                "exchange model data"),
            "mon0507 guard: your-provider/fa-exchange forms");
        check(RuntimeDiagnosticJournal.IsSuccessStatus("complete") &&
            RuntimeDiagnosticJournal.IsSuccessStatus("imported") &&
            !RuntimeDiagnosticJournal.IsFailureStatus("error_free"),
            "mon0507 journal: terminal statuses and error_free");
        // Diagnostic whitelist drift events retained.
        var rows = new List<JObject>();
        foreach (string evName in new[]
            { "knowledge_update", "settings_pending_save",
              "ribbon_open_settings" })
            rows.Add(new JObject
            {
                ["event"] = evName,
                ["traceId"] = "0123456789abcdef",
                ["status"] = "complete"
            });
        JObject diag = DiagnosticReport.Analyze(rows);
        check((long)diag["ignoredEvents"] == 0 &&
                (long)diag["strippedStatusFields"] == 0,
            "mon0507 diagnostic: drifted events/status retained");
        // Audit timing totals + localization omitted.
        string dir = FreshDir();
        try
        {
            for (int i = 0; i < 205; i++)
                BugMonitorAudit.RecordTiming("probe_op", 1, "Excel");
            JObject snap = BugMonitorAudit.PerformanceSnapshot();
            var op = snap["operations"]["probe_op"] as JObject;
            check(op != null && (long)op["count"] >= 205 &&
                    (long)op["retainedCount"] == 200 &&
                    (long)op["omittedCount"] >= 5,
                "mon0507 audit: timing total/retained/omitted");
        }
        finally { Cleanup(dir); }
    }
}
