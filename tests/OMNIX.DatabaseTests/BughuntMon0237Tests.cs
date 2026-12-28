using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor-lane bug hunt 2026-12-24 02:37 Kabul: diagnostic export
// whitelist drift, intelligence substring/zero-count misdiagnosis,
// guard switch-text variants, lifecycle count-after-word severity,
// doc-cache in-place collision, pre-managed same-size evidence,
// export droppedTotal reconciliation, dedupe repeat durations,
// heartbeat session key + wait-phase clamp.
internal static class BughuntMon0237Tests
{
    private static string FreshDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0237-" + Guid.NewGuid().ToString("N"));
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

    private static List<JObject> Events(string dir)
    {
        var doc = JObject.Parse(File.ReadAllText(
            Path.Combine(dir, BugMonitor.FileName)));
        var list = new List<JObject>();
        foreach (JToken token in (JArray)doc["events"])
        {
            var ev = token as JObject;
            if (ev != null) list.Add(ev);
        }
        return list;
    }

    private static List<JObject> ByOperation(string dir, string op)
    {
        return Events(dir).FindAll(
            e => (string)e["operation"] == op);
    }

    public static void Run(Action<bool, string> check)
    {
        DiagnosticWhitelist(check);
        IntelligenceParticles(check);
        GuardSwitchVariants(check);
        LifecycleCounts(check);
        DocCacheCollision(check);
        PreManagedSameSize(check);
        ExportDroppedTotal(check);
        DedupeRepeatDuration(check);
        HeartbeatAndWaitClamp(check);
        PreManagedMalformed(check);
        DeferredRepeatDuration(check);
        DualBlindSpots(check);
        HunterDual(check);
        HunterJournalLogger(check);
        SinkMarkerSurviving(check);
    }

    private static void DiagnosticWhitelist(Action<bool, string> check)
    {
        var input = new List<JObject>();
        foreach (string status in new[]
        {
            "header_suffix_after_waiting",
            "header_forbidden_waiting_text",
            "header_not_waiting_only"
        })
            input.Add(new JObject
            {
                ["event"] = "activity_header",
                ["traceId"] = "0123456789abcdef",
                ["status"] = status
            });
        JObject report = DiagnosticReport.Analyze(input);
        var kept = new List<string>();
        foreach (JToken req in (JArray)report["requests"])
            foreach (JToken ev in (JArray)req["timeline"])
                kept.Add((string)ev["status"]);
        check(kept.Count == 3 && kept.TrueForAll(s => s != null) &&
                (long)report["strippedStatusFields"] == 0,
            "mon0237 diagnostic: all header guard statuses exported");
    }

    private static void IntelligenceParticles(Action<bool, string> check)
    {
        check(MonitorIntelligence.Diagnose("formula", "insert_formula",
                "success", "errorCode=0 verified=true").RootCause ==
                "verified_success",
            "mon0237 intelligence: errorCode=0 success stays success");
        check(MonitorIntelligence.Diagnose("provider", "round",
                "success", "timeoutMs=30000 first_token_ms=120")
                .RootCause == "verified_success",
            "mon0237 intelligence: timeout budget is not a timeout");
        check(MonitorIntelligence.Diagnose("tool", "call", "failed",
                "tool not_whitelisted").RootCause !=
                "ui_contrast_or_bidi",
            "mon0237 intelligence: whitelist is not white/contrast");
        check(MonitorIntelligence.Diagnose("tool", "write", "success",
                "failedWrites=2 successfulWrites=1").RootCause !=
                "verified_success",
            "mon0237 intelligence: failedWrites>0 is not verified success");
    }

    private static void GuardSwitchVariants(Action<bool, string> check)
    {
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                "مدل را عوض کن") &&
            ActivityMonitorGuard.IsForbiddenSwitchText(
                "تغییر مدل لازم است") &&
            ActivityMonitorGuard.IsForbiddenSwitchText(
                "ارائه‌دهنده جایگزین انتخاب کنید") &&
            ActivityMonitorGuard.IsForbiddenSwitchText(
                "switching provider now"),
            "mon0237 guard: switch variants fa+en caught");
    }

    private static void LifecycleCounts(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            BugMonitor.RecordLifecycle("startup_zero",
                "startup complete failed: 0 errors: 0",
                "Excel", "16.0");
            BugMonitor.RecordLifecycle("startup_errs",
                "startup complete errors: 2",
                "Excel", "16.0");
            BugMonitor.FlushPending();
            var zero = ByOperation(dir, "startup_zero");
            var errs = ByOperation(dir, "startup_errs");
            check(zero.Count >= 1 &&
                    (string)zero[0]["severity"] == "info" &&
                  errs.Count >= 1 &&
                    (string)errs[0]["severity"] == "warning",
                "mon0237 lifecycle: count-after-word severity exact");
        }
        finally { Cleanup(dir); }
    }

    private static void DocCacheCollision(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            BugMonitor.RecordLifecycle("cache_probe_a",
                "first", "Excel", "16.0");
            BugMonitor.FlushPending();
            string path = Path.Combine(dir, BugMonitor.FileName);
            DateTime mtime = File.GetLastWriteTimeUtc(path);
            string text = File.ReadAllText(path);
            string replaced = text.Replace(
                "cache_probe_a", "cache_probe_b");
            check(replaced.Length == text.Length &&
                    replaced != text,
                "mon0237 cache: same-length replacement prepared");
            // In-place rewrite: same inode/creation, same length,
            // restored mtime — only content differs.
            File.WriteAllText(path, replaced);
            File.SetLastWriteTimeUtc(path, mtime);
            BugMonitor.RecordLifecycle("cache_probe_c",
                "second", "Excel", "16.0");
            BugMonitor.FlushPending();
            check(ByOperation(dir, "cache_probe_b").Count >= 1 &&
                    ByOperation(dir, "cache_probe_a").Count == 0 &&
                    ByOperation(dir, "cache_probe_c").Count >= 1,
                "mon0237 cache: in-place same-stamp replacement adopted");
        }
        finally { Cleanup(dir); }
    }

    private static void PreManagedSameSize(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            string path = Path.Combine(dir,
                BugMonitor.PreManagedEvidenceFileName);
            string fail = "{\"outcome\":\"fail\",\"pad\":\"" +
                new string('x', 300 * 1024) + "\"}";
            string ok = "{\"outcome\":\"okay\",\"pad\":\"" +
                new string('y', 300 * 1024) + "\"}";
            check(fail.Length == ok.Length,
                "mon0237 pre-managed: same-size evidences prepared");
            File.WriteAllText(path, fail);
            BugMonitor.ImportPreManagedEvidence();
            BugMonitor.FlushPending();
            File.WriteAllText(path, ok);
            BugMonitor.ImportPreManagedEvidence();
            BugMonitor.FlushPending();
            check(ByOperation(dir, "pre_managed_evidence").Count == 2,
                "mon0237 pre-managed: same-size changed evidence imported");
        }
        finally { Cleanup(dir); }
    }

    private static void ExportDroppedTotal(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            var doc = new JObject
            {
                ["schema"] = 1,
                ["kind"] = "omnix-bug-monitor",
                ["app"] = "OMNIX",
                ["appVersion"] = "v0.2",
                ["droppedEvents"] = 7,
                ["droppedByReason"] = new JObject
                    { ["event_cap"] = 7 },
                // Old-schema doc: no droppedTotal field at all.
                ["dedupedEvents"] = 0,
                ["summary"] = new JObject(),
                ["events"] = new JArray()
            };
            File.WriteAllText(
                Path.Combine(dir, BugMonitor.FileName),
                doc.ToString());
            JObject report = BugMonitor.BuildSendableReport();
            long reasons = 0;
            foreach (JProperty prop in
                ((JObject)report["droppedByReason"]).Properties())
                reasons += (long)prop.Value;
            check(reasons >= 7 &&
                    (long)report["droppedTotal"] == reasons,
                "mon0237 export: droppedTotal reconciles with reasons");
            JObject summary = (JObject)((JObject)report["monitor"])
                ["summary"];
            long summaryReasons = 0;
            if (summary != null &&
                summary["droppedByReason"] is JObject sr)
                foreach (JProperty prop in sr.Properties())
                    summaryReasons += (long)prop.Value;
            check(summaryReasons == reasons,
                "mon0237 export: summary reasons match top-level");
        }
        finally { Cleanup(dir); }
    }

    private static void DedupeRepeatDuration(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            for (int i = 0; i < 2; i++)
                BugMonitor.RecordStructured("warning", "provider",
                    "slow_repeat_probe", "timeout",
                    "provider slow", "phase=wait",
                    i == 0 ? 100 : 35000, null,
                    "Excel", "16.0", "0123456789abcdef", true);
            BugMonitor.FlushPending();
            var doc = JObject.Parse(File.ReadAllText(
                Path.Combine(dir, BugMonitor.FileName)));
            JObject summary = (JObject)doc["summary"];
            long slowest = 0;
            foreach (JToken s in (JArray)summary["slowestEvents"])
                slowest = Math.Max(slowest, (long)s["durationMs"]);
            check(slowest >= 35000 &&
                    (long)summary["totalDurationMs"] >= 35000,
                "mon0237 dedupe: repeat duration reaches summary");
        }
        finally { Cleanup(dir); }
    }

    private static void HeartbeatAndWaitClamp(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            var events = new JArray
            {
                new JObject
                {
                    ["severity"] = "info", ["category"] = "request",
                    ["operation"] = "request_phase",
                    ["status"] = "heartbeat", ["traceId"] = "no-trace",
                    ["sessionId"] = "aaaaaaaaaaaaaaaa",
                    ["durationMs"] = 30000,
                    ["tsUtc"] = "2026-12-24T00:00:00.000Z",
                    ["detail"] = "waitingFor=model"
                },
                new JObject
                {
                    ["severity"] = "info", ["category"] = "request",
                    ["operation"] = "request_phase",
                    ["status"] = "heartbeat", ["traceId"] = "no-trace",
                    ["sessionId"] = "bbbbbbbbbbbbbbbb",
                    ["durationMs"] = 20000,
                    ["tsUtc"] = "2026-12-24T00:01:00.000Z",
                    ["detail"] = "waitingFor=model"
                },
                new JObject
                {
                    ["severity"] = "info", ["category"] = "request",
                    ["operation"] = "request_phase",
                    ["status"] = "transition", ["traceId"] = "no-trace",
                    ["sessionId"] = "aaaaaaaaaaaaaaaa",
                    ["durationMs"] = 10,
                    ["tsUtc"] = "2026-12-24T00:02:00.000Z",
                    ["detail"] = "previousPhase=provider_request_sent;" +
                        "previousElapsedMs=999999999999"
                }
            };
            var doc = new JObject
            {
                ["schema"] = 1,
                ["kind"] = "omnix-bug-monitor",
                ["app"] = "OMNIX",
                ["appVersion"] = "v0.2",
                ["droppedEvents"] = 0,
                ["droppedByReason"] = new JObject(),
                ["dedupedEvents"] = 0,
                ["summary"] = new JObject(),
                ["events"] = events
            };
            File.WriteAllText(
                Path.Combine(dir, BugMonitor.FileName),
                doc.ToString());
            BugMonitor.RecordLifecycle("summary_probe",
                "recompute", "Excel", "16.0");
            BugMonitor.FlushPending();
            var after = JObject.Parse(File.ReadAllText(
                Path.Combine(dir, BugMonitor.FileName)));
            JObject summary = (JObject)after["summary"];
            check((long)summary["heartbeatDurationMs"] == 50000,
                "mon0237 summary: heartbeat key includes session");
            long wait = 0;
            foreach (JProperty prop in
                ((JObject)summary["waitPhaseMs"]).Properties())
                wait += (long)prop.Value;
            check(wait <= 7L * 24 * 3600 * 1000,
                "mon0237 summary: previousElapsedMs clamped");
        }
        finally { Cleanup(dir); }
    }

    private static void PreManagedMalformed(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            File.WriteAllText(Path.Combine(dir,
                BugMonitor.PreManagedEvidenceFileName),
                "{not json at all");
            JObject evidence = BugMonitor.ReadPreManagedEvidence();
            check(evidence != null &&
                    (bool)evidence["present"] &&
                    (string)evidence["outcome"] ==
                        "malformed_evidence",
                "mon0237 pre-managed: malformed is present, not absent");
        }
        finally { Cleanup(dir); }
    }

    private static void DeferredRepeatDuration(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            for (int i = 0; i < 2; i++)
                BugMonitor.RecordStructured("info", "provider",
                    "slow_info_probe", "recorded",
                    "provider info", "phase=wait",
                    i == 0 ? 100 : 35000, null,
                    "Excel", "16.0", "0123456789abcdef", true);
            BugMonitor.FlushPending();
            var events = ByOperation(dir, "slow_info_probe");
            check(events.Count == 1 &&
                    (long)events[0]["maxRepeatDurationMs"] == 35000,
                "mon0237 deferred: coalesced repeat keeps max duration");
        }
        finally { Cleanup(dir); }
    }

    private static void DualBlindSpots(Action<bool, string> check)
    {
        // Duplicate dualSeq (forked chain) with distinct ids.
        string dir = FreshDir();
        try
        {
            for (int i = 0; i < 2; i++)
                BugMonitor.RecordStructured("error", "test",
                    "dual_dupseq_" + i, "failed", "dup seq " + i,
                    null, 0, null, "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            string second = Path.Combine(dir, DualMonitor.FileName);
            string[] lines = File.ReadAllLines(second);
            var rec = JObject.Parse(lines[1]);
            rec["dualSeq"] = 1;
            lines[1] = rec.ToString(Newtonsoft.Json.Formatting.None);
            File.WriteAllLines(second, lines);
            JObject report = BugMonitor.BuildSendableReport();
            var comparison = report["dualMonitor"]["comparison"]
                as JObject;
            check(comparison != null &&
                    (bool)comparison["disagreement"],
                "mon0237 dual: duplicate dualSeq is disagreement");
        }
        finally { Cleanup(dir); }

        // Single second record with tampered hash.
        dir = FreshDir();
        try
        {
            BugMonitor.RecordStructured("error", "test",
                "dual_tamper", "failed", "tamper",
                null, 0, null, "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            string second = Path.Combine(dir, DualMonitor.FileName);
            string[] lines = File.ReadAllLines(second);
            var rec = JObject.Parse(lines[0]);
            rec["hash"] = new string('0', 64);
            lines[0] = rec.ToString(Newtonsoft.Json.Formatting.None);
            File.WriteAllLines(second, lines);
            JObject report = BugMonitor.BuildSendableReport();
            var comparison = report["dualMonitor"]["comparison"]
                as JObject;
            check(comparison != null &&
                    (long)comparison["hashChainBreaks"] >= 1 &&
                    (bool)comparison["disagreement"],
                "mon0237 dual: first-record hash verified");
        }
        finally { Cleanup(dir); }

        // Primary event without id can never be in second stream.
        dir = FreshDir();
        try
        {
            BugMonitor.RecordStructured("error", "test",
                "dual_noid_real", "failed", "real",
                null, 0, null, "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            string path = Path.Combine(dir, BugMonitor.FileName);
            var doc = JObject.Parse(File.ReadAllText(path));
            ((JArray)doc["events"]).Add(new JObject
            {
                ["severity"] = "error", ["category"] = "test",
                ["operation"] = "dual_noid_ghost",
                ["status"] = "failed",
                ["tsUtc"] = DateTime.UtcNow.ToString(
                    "yyyy-MM-ddTHH:mm:ss.fffZ")
            });
            File.WriteAllText(path, doc.ToString());
            JObject report = BugMonitor.BuildSendableReport();
            var comparison = report["dualMonitor"]["comparison"]
                as JObject;
            check(comparison != null &&
                    (bool)comparison["disagreement"],
                "mon0237 dual: primary event without id is disagreement");
        }
        finally { Cleanup(dir); }
    }

    private static void HunterDual(Action<bool, string> check)
    {
        // Second record older than primary retained window
        // (primary trimmed): scoped out, not permanent
        // disagreement.
        string dir = FreshDir();
        try
        {
            BugMonitor.RecordStructured("error", "test",
                "dual_trim_new", "failed", "newer",
                null, 0, null, "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            string second = Path.Combine(dir, DualMonitor.FileName);
            string line = File.ReadAllLines(second)[0];
            var old = JObject.Parse(line);
            old["id"] = "oldtrimmed0000001";
            old["tsUtc"] = "2020-01-01T00:00:00.000Z";
            old["operation"] = "dual_trim_old";
            // Prepend: chain prevHash of existing line will
            // break, so instead append and accept chain break
            // is separate; assert onlyInSecond scoping via
            // comparison counters.
            File.AppendAllText(second,
                old.ToString(Newtonsoft.Json.Formatting.None) +
                Environment.NewLine);
            JObject report = BugMonitor.BuildSendableReport();
            var comparison = report["dualMonitor"]["comparison"]
                as JObject;
            check(comparison != null &&
                    (long)comparison["onlyInSecondCount"] == 0 &&
                    comparison["scopedOutOlderSecondCount"] != null &&
                    (long)comparison["scopedOutOlderSecondCount"] >= 1,
                "mon0237 dual: trimmed primary scopes out older second");
        }
        finally { Cleanup(dir); }

        // Deduped-repeat excuse bounded by repeatCount-1.
        dir = FreshDir();
        try
        {
            BugMonitor.RecordStructured("error", "test",
                "dual_dedupe_bound", "failed", "bound",
                null, 0, null, "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            string second = Path.Combine(dir, DualMonitor.FileName);
            string line = File.ReadAllLines(second)[0];
            var sb = new StringBuilder();
            for (int i = 0; i < 3; i++)
            {
                var extra = JObject.Parse(line);
                extra["id"] = "lostrepeat000000" + i;
                sb.Append(extra.ToString(
                    Newtonsoft.Json.Formatting.None))
                    .Append(Environment.NewLine);
            }
            File.AppendAllText(second, sb.ToString());
            JObject report = BugMonitor.BuildSendableReport();
            var comparison = report["dualMonitor"]["comparison"]
                as JObject;
            check(comparison != null &&
                    (long)comparison["onlyInSecondCount"] >= 3 &&
                    (bool)comparison["disagreement"],
                "mon0237 dual: dedupe excuse bounded by repeatCount");
        }
        finally { Cleanup(dir); }

        // Dual tail cap reaches exportIncomplete.
        dir = FreshDir();
        try
        {
            BugMonitor.RecordStructured("error", "test",
                "dual_cap_probe", "failed", "cap",
                null, 0, null, "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            string second = Path.Combine(dir, DualMonitor.FileName);
            string line = File.ReadAllLines(second)[0];
            var sb = new StringBuilder();
            for (int i = 0; i < 600; i++)
            {
                var extra = JObject.Parse(line);
                extra["id"] = "capprobe" + i.ToString("D8");
                sb.Append(extra.ToString(
                    Newtonsoft.Json.Formatting.None))
                    .Append(Environment.NewLine);
            }
            File.AppendAllText(second, sb.ToString());
            JObject report = BugMonitor.BuildSendableReport();
            bool noted = false;
            foreach (JToken item in (JArray)report["exportIncomplete"])
                if ((string)item["section"] == "dualMonitor" &&
                    (string)item["reason"] ==
                        "second_stream_tail_omitted")
                    noted = true;
            check(noted,
                "mon0237 dual: tail cap noted in exportIncomplete");
        }
        finally { Cleanup(dir); }
    }

    private static void HunterJournalLogger(Action<bool, string> check)
    {
        // Shipped fa switch wording caught by guard.
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                "(مدل پاسخ خالی داد — دوباره تلاش کنید یا مدل را در تنظیمات عوض کنید)") &&
            ActivityMonitorGuard.IsForbiddenSwitchText(
                "دوباره تلاش کنید. اگر ادامه یافت، ارائه‌دهنده/مدل را در تنظیمات تغییر دهید."),
            "mon0237 guard: shipped fa switch strings caught");

        // Redaction-shrink straddle leak.
        LogRedactor.ClearKnownSecretsForTests();
        try
        {
            string secret =
                "corr" + "ect horse battery staple 42";
            LogRedactor.RegisterKnownSecret(secret);
            var sb = new StringBuilder();
            while (sb.Length < 36300)
                sb.Append(secret).Append(' ');
            // Secret straddling the 36384 window boundary.
            while (sb.Length < 36359) sb.Append('a');
            sb.Append(' ');
            sb.Append(secret);
            string capped = Logger.RedactCapped(sb.ToString());
            check(!capped.Contains("horse battery"),
                "mon0237 logger: shrink-straddle secret prefix not leaked");
        }
        finally { LogRedactor.ClearKnownSecretsForTests(); }

        // Digest already-redacted inside JSON must not eat tail.
        string seq = "98765" + Guid.NewGuid().ToString("N")
            .Substring(0, 6);
        // numeric seq only: use fixed unique-ish value
        long seqNum = 900000000L +
            (DateTime.UtcNow.Ticks % 90000000L);
        var ev = new JObject
        {
            ["seq"] = seqNum,
            ["event"] = "chat_text",
            ["traceId"] = "abcdef0123456789",
            ["chatText"] =
                "Authorization: Digest <redacted> done",
            ["detail"] = "after"
        };
        Logger.RuntimeEventJson(
            ev.ToString(Newtonsoft.Json.Formatting.None));
        string eventsPath = Path.Combine(Logger.LogsDir,
            "runtime-events.jsonl");
        string found = null;
        foreach (string line in File.ReadAllLines(eventsPath))
            if (line.Contains(seqNum.ToString())) found = line;
        bool ok = false;
        try
        {
            var parsed = JObject.Parse(found ?? "");
            ok = (string)parsed["traceId"] ==
                    "abcdef0123456789" &&
                (string)parsed["detail"] == "after";
        }
        catch { }
        check(ok,
            "mon0237 logger: digest in JSON keeps tail fields");
    }

    private static void SinkMarkerSurviving(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            long seq = 800000000L +
                (DateTime.UtcNow.Ticks % 90000000L);
            RuntimeDiagnosticJournal.NoteSinkFailure(
                "probe_event", seq, true, false, true,
                "Excel", "abcdef0123456789");
            string journey = File.ReadAllText(Path.Combine(
                Logger.LogsDir, "runtime-journey.log"));
            string events = File.ReadAllText(Path.Combine(
                Logger.LogsDir, "runtime-events.jsonl"));
            check(journey.Contains("journal_sink_failure") &&
                    journey.Contains(seq.ToString()) &&
                    events.Contains("journal_sink_failure") &&
                    events.Contains(seq.ToString()),
                "mon0237 journal: sink marker in surviving sinks");
        }
        finally { Cleanup(dir); }
    }
}
