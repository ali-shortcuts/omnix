using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Logging;

// Monitor-lane bug hunt 2026-12-24 04:37 Kabul: dual segment holes /
// severity-trim allowance / dedupe window / recovered drops /
// transient only-second, intelligence fallthrough, guard fa/en,
// gateway_exception, deterministic-build severity, PageSetup
// rounding, multi-area ranges, diagnostic whitelist, audit latch /
// capability counts / missing skill pack, redaction families,
// export bare host/home paths, JSON sensitive names, RecentErrors
// structured, shrink-window bound, rollback other-process lines,
// summary foreign droppedByReason, fatal negation, import meta
// fingerprint, backup prune accounting, recordedChars honesty.
internal static class BughuntMon0437Tests
{
    private static string FreshDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0437-" + Guid.NewGuid().ToString("N"));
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
        IntelligenceGuard(check);
        JournalDiagnostic(check);
        AuditParticles(check);
        RedactionLogger(check);
        CoreMonitor(check);
    }

    private static void Dual(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            // Severity-trim allowance: old critical retained, newer
            // warning legitimately evicted -> scoped out, not lost.
            var oldError = Ev("s-1", "2026-12-20T00:00:00.000Z",
                "error", "fp-old");
            var evictedWarning = Ev("s-2",
                "2026-12-21T00:00:00.000Z", "warning", "fp-warn");
            WriteSecond(dir, "", oldError, evictedWarning);
            var primary = new JArray { oldError.DeepClone() };
            JObject dual = DualMonitor.CompareAndExport(primary,
                1, "2026-12-21T00:00:00.000Z");
            var cmp = dual["comparison"] as JObject;
            check(cmp != null &&
                    (long)cmp["onlyInSecondCount"] == 0 &&
                    (long)cmp["scopedOutEvictedSecondCount"] == 1,
                "mon0437 dual: severity-trim evicted warning scoped out");
            // Allowance does not excuse a warning newer than the
            // last eviction.
            var newerWarning = Ev("s-3",
                "2026-12-22T00:00:00.000Z", "warning", "fp-warn2");
            WriteSecond(dir, "", oldError, newerWarning);
            dual = DualMonitor.CompareAndExport(primary,
                1, "2026-12-21T00:00:00.000Z");
            cmp = dual["comparison"] as JObject;
            check(cmp != null &&
                    (long)cmp["onlyInSecondCount"] == 1,
                "mon0437 dual: post-eviction lost warning still disagrees");

            // Dedupe allowance window: repeats long closed do not
            // excuse a later lost same-fingerprint error.
            var repeated = Ev("s-10", "2026-12-20T00:00:00.000Z",
                "error", "fp-repeat");
            repeated["repeatCount"] = 3;
            repeated["lastRepeatUtc"] = "2026-12-20T00:05:00.000Z";
            repeated["lastSeenUtc"] = "2026-12-20T00:05:00.000Z";
            var lostLater = Ev("s-11", "2026-12-23T00:00:00.000Z",
                "error", "fp-repeat");
            var repeatInWindow = Ev("s-12",
                "2026-12-20T00:03:00.000Z", "error", "fp-repeat");
            WriteSecond(dir, "", repeated, repeatInWindow, lostLater);
            dual = DualMonitor.CompareAndExport(
                new JArray { repeated.DeepClone() });
            cmp = dual["comparison"] as JObject;
            check(cmp != null &&
                    (long)cmp["dedupedRepeatCount"] == 1 &&
                    (long)cmp["onlyInSecondCount"] == 1,
                "mon0437 dual: dedupe allowance bounded to repeat window");

            // Segment hole: .1 over 4MB tail, primary event in the
            // unread head is scoped out, not only-in-primary.
            string dir2 = FreshDir();
            try
            {
                var head = Ev("h-1", "2026-12-20T00:00:00.000Z",
                    "error", "fp-head");
                var inHole = Ev("h-2", "2026-12-20T01:00:00.000Z",
                    "error", "fp-hole");
                var tail = Ev("h-3", "2026-12-20T02:00:00.000Z",
                    "error", "fp-tail");
                string filler = new string('x', 1024);
                using (var writer = new StreamWriter(Path.Combine(
                    dir2, "omnix-bugs-second.jsonl.1")))
                {
                    writer.WriteLine(head.ToString(
                        Newtonsoft.Json.Formatting.None));
                    writer.WriteLine(inHole.ToString(
                        Newtonsoft.Json.Formatting.None));
                    // >5.5MB of malformed filler pushes head+hole
                    // out of the tail window (mon1107: rotated
                    // segments up to MaxLogBytes+512KB read whole);
                    // tail record at end.
                    for (int i = 0; i < 5900; i++)
                        writer.WriteLine(filler);
                    writer.WriteLine(tail.ToString(
                        Newtonsoft.Json.Formatting.None));
                }
                var primaryHole = new JArray
                {
                    inHole.DeepClone(), tail.DeepClone()
                };
                dual = DualMonitor.CompareAndExport(primaryHole);
                cmp = dual["comparison"] as JObject;
                check(cmp != null &&
                        (long)cmp["onlyInPrimaryCount"] == 0 &&
                        (long)cmp["scopedOutOlderPrimaryCount"] >= 1,
                    "mon0437 dual: unread segment head hole scoped out");
            }
            finally { Cleanup(dir2); }

            // Recovered drop: mutex held -> dropped; retry records
            // -> no session-long disagreement from the drop alone.
            string dir3 = FreshDir();
            try
            {
                var ev = Ev("r-1",
                    DateTime.UtcNow.ToString(
                        "yyyy-MM-ddTHH:mm:ss.fffZ"), "error", "fp-r");
                // Hold the mutex from ANOTHER thread (Mutex is
                // reentrant for the owning thread).
                var held = new System.Threading.ManualResetEventSlim();
                var release = new System.Threading.ManualResetEventSlim();
                var holder = new System.Threading.Thread((System.Threading.ThreadStart)delegate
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
                DualMonitor.Record(ev);
                release.Set();
                holder.Join(5000);
                check(DualMonitor.DroppedThisSession == 1 &&
                        DualMonitor.UnrecoveredDroppedThisSession == 1,
                    "mon0437 dual: mutex-timeout drop counted unrecovered");
                DualMonitor.Record(ev);
                check(DualMonitor.UnrecoveredDroppedThisSession == 0,
                    "mon0437 dual: recovered drop no longer unrecovered");
                dual = DualMonitor.CompareAndExport(
                    new JArray { ev.DeepClone() });
                cmp = dual["comparison"] as JObject;
                check(cmp != null && !(bool)cmp["disagreement"],
                    "mon0437 dual: recovered drop is not disagreement");
            }
            finally { Cleanup(dir3); }

            // Transient only-second: recent event, primary re-read
            // still empty -> flagged transient for caller.
            string dir4 = FreshDir();
            try
            {
                var ev = Ev("t-1",
                    DateTime.UtcNow.ToString(
                        "yyyy-MM-ddTHH:mm:ss.fffZ"), "error", "fp-t");
                DualMonitor.Record(ev);
                JArray used;
                dual = DualMonitor.CompareDualStable(new JArray(),
                    delegate { return new JArray(); }, out used);
                cmp = dual["comparison"] as JObject;
                check(cmp != null &&
                        (long)cmp["transientOnlySecondCount"] == 1 &&
                        (bool)dual["snapshotTransient"],
                    "mon0437 dual: recent only-second flagged transient");
            }
            finally { Cleanup(dir4); }
        }
        finally { Cleanup(dir); }
    }

    private static void IntelligenceGuard(Action<bool, string> check)
    {
        check(MonitorIntelligence.Diagnose("tool", "write",
                "success", "outcome=failure").RootCause !=
                "verified_success",
            "mon0437 intelligence: outcome=failure beats success status");
        check(MonitorIntelligence.Diagnose("tool", "write",
                "failed", "outcome=success").RootCause !=
                "verified_success",
            "mon0437 intelligence: outcome=success cannot override failed");
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                "یک مدل دیگر انتخاب کنید") &&
            ActivityMonitorGuard.IsForbiddenSwitchText(
                "ارائه‌دهنده دیگر انتخاب کنید") &&
            ActivityMonitorGuard.IsForbiddenSwitchText(
                "switch to a better model") &&
            ActivityMonitorGuard.IsForbiddenSwitchText(
                "pick a new model") &&
            ActivityMonitorGuard.IsForbiddenSwitchText(
                "use a new model"),
            "mon0437 guard: fa دیگر+verb and en better/pick/use forms");
    }

    private static void JournalDiagnostic(Action<bool, string> check)
    {
        check(RuntimeDiagnosticJournal.OutcomeOf(
                "gateway_exception", null) == "failure" &&
            RuntimeDiagnosticJournal.IsFailureStatus(
                "gateway_exception") &&
            RuntimeDiagnosticJournal.IsTerminalFailure(
                "request_abort", "gateway_exception"),
            "mon0437 journal: gateway_exception is terminal failure");

        var events = new List<JObject>
        {
            new JObject
            {
                ["event"] = "request_start",
                ["traceId"] = "0123456789abcdef",
                ["status"] = "start"
            },
            new JObject
            {
                ["event"] = "request_abort",
                ["traceId"] = "0123456789abcdef",
                ["status"] = "gateway_exception",
                ["outcome"] = "failure"
            },
            new JObject
            {
                ["event"] = "ui_click",
                ["traceId"] = "0123456789abcdef",
                ["status"] = "recorded",
                ["click"] = 7,
                ["suppressedRepeats"] = 3
            },
            new JObject
            {
                ["event"] = "chat_text",
                ["traceId"] = "0123456789abcdef",
                ["status"] = "user"
            },
            new JObject
            {
                ["event"] = "page_setup",
                ["traceId"] = "0123456789abcdef",
                ["status"] = "readback_mismatch",
                ["properties"] = 4,
                ["continued"] = true,
                ["expected"] = "A1:B2,C3:D4",
                ["observed"] = "A1:B2,C3:D5"
            }
        };
        JObject report = DiagnosticReport.Analyze(events);
        string text = report.ToString();
        check(text.Contains("gateway_exception") &&
                text.Contains("recorded_failure") &&
                text.Contains("\"click\": 7") &&
                text.Contains("\"suppressedRepeats\": 3") &&
                text.Contains("\"status\": \"user\"") &&
                text.Contains("A1:B2,C3:D4") &&
                text.Contains("\"continued\": true"),
            "mon0437 diagnostic: gateway/click/chat-role/multi-area kept");

        // Multi-area structured extraction keeps both areas.
        var tokens = RuntimeDiagnosticJournal.ParseDetailTokens(
            "expected=A1:B2,C3:D4;observed=A1:B2");
        string expected;
        check(tokens.TryGetValue("expected", out expected) &&
                expected == "A1:B2,C3:D4",
            "mon0437 journal: multi-area range token whole");

        // Deterministic build success recorded at info severity.
        string dir = FreshDir();
        try
        {
            RuntimeDiagnosticJournal.UserVisibleOutcome(
                "deterministic_build", "built ok", null, null);
            BugMonitor.FlushPending();
            var doc = JObject.Parse(File.ReadAllText(Path.Combine(
                dir, BugMonitor.FileName)));
            bool foundInfo = false;
            foreach (JToken token in (JArray)doc["events"])
            {
                var ev = token as JObject;
                if (ev != null &&
                    (string)ev["operation"] ==
                        "user_visible_outcome" &&
                    (string)ev["status"] == "deterministic_build")
                    foundInfo = (string)ev["severity"] == "info" &&
                        (string)ev["outcome"] == "success";
            }
            check(foundInfo,
                "mon0437 journal: deterministic build success is info");
        }
        finally { Cleanup(dir); }
    }

    private static void AuditParticles(Action<bool, string> check)
    {
        check(!PageSetupValue.Matches(2, 1.6, PageSetupValue.Int, 0) &&
                !PageSetupValue.Matches(true, 0.6,
                    PageSetupValue.Bool, 0) &&
                !PageSetupValue.Matches(86, 85.6,
                    PageSetupValue.Zoom, 0) &&
                PageSetupValue.Matches(2, 2.0,
                    PageSetupValue.Int, 0),
            "mon0437 particles: fractional read-back not verified");

        var rows = new List<string[]>();
        for (int i = 0; i < 160; i++)
            rows.Add(new[]
            {
                "Excel", "cat.act" + i, "cat", "desc", "args"
            });
        rows.Add(new[] { "Excel", "cat.short", "cat" });
        JObject counts = BugMonitorAudit.CapabilityCounts(rows);
        check((int)counts["Excel"] == 160 &&
                (int)counts["malformedRows"] == 1,
            "mon0437 audit: capability counts match findings definition");

        var findings = new List<JObject>();
        BugMonitorAudit.AuditSkills(
            new List<SkillPack> { null }, findings);
        bool noPacks = false;
        foreach (JObject f in findings)
            if ((string)f["checkId"] == "skill.no_packs_loaded")
                noPacks = true;
        check(noPacks,
            "mon0437 audit: all-null skill packs is no-packs");

        findings = new List<JObject>();
        var pack = new SkillPack
        {
            Id = "excel-database",
            Version = "0.2",
            Host = SkillHost.Excel,
            TitleFa = "دیتابیس",
            TitleEn = "Database",
            Triggers = new[] { "database", "دیتابیس" },
            Checks = new[] { "check" },
            Examples = new[] { "build a shop database" },
            Instructions = new string('x', 300)
        };
        BugMonitorAudit.AuditSkills(
            new List<SkillPack> { pack }, findings);
        bool missing = false;
        foreach (JObject f in findings)
            if ((string)f["checkId"] ==
                    "skill.missing_expected_pack" &&
                f["evidence"] != null &&
                f["evidence"].ToString().Contains("afghan-business"))
                missing = true;
        check(missing,
            "mon0437 audit: missing expected skill pack flagged");
    }

    private static void RedactionLogger(Action<bool, string> check)
    {
        LogRedactor.ClearKnownSecretsForTests();
        try
        {
            LogRedactor.RegisterKnownSecret("AbCd1234EfGh5678");
            string redacted = LogRedactor.Redact(
                "AbCd1234EfGh5678 ABCD1234EFGH5678 abcd1234efgh5678");
            check(!redacted.Contains("ABCD1234EFGH5678") &&
                    !redacted.Contains("abcd1234efgh5678"),
                "mon0437 redact: case-flipped known secret with exact present");
        }
        finally { LogRedactor.ClearKnownSecretsForTests(); }

        string families = LogRedactor.Redact(
            "consumer_key=AbCd1234EfGh5678 license_key=AbCd1234EfGh5678 " +
            "app_key=AbCd1234EfGh5678 webhook_key=AbCd1234EfGh5678 " +
            "bearerToken=AbCd1234EfGh5678 idToken=AbCd1234EfGh5678 " +
            "auth_code=AbCd1234EfGh5678 " +
            "whsec" + "_AbCd1234EfGh5678IjKlMnOpQrStUv");
        check(!families.Contains("AbCd1234EfGh5678") &&
                !families.Contains("whsec_"),
            "mon0437 redact: *_key/camel-token/auth_code/whsec families");

        string export = LogRedactor.RedactForExport(
            "cannot resolve my-provider.example.com:8443; " +
            "~/Documents/salary-2026.xlsx; " +
            "%USERPROFILE%\\Documents\\salary-2026.xlsx");
        check(!export.Contains("example.com") &&
                !export.Contains("salary-2026"),
            "mon0437 redact: export bare host:port and home paths");

        string status = LogRedactor.Redact(
            "provider_streaming_tool_argument_validation_failed " +
            "0123456789abcdef0123456789abcdef01234567");
        check(status.Contains(
                "provider_streaming_tool_argument_validation_failed") &&
            status.Contains(
                "0123456789abcdef0123456789abcdef01234567"),
            "mon0437 redact: snake status and git SHA survive");

        // JSON sensitive names through the runtime sink.
        long seqNum = 710000000L + (DateTime.UtcNow.Ticks % 90000000L);
        string json = "{\"seq\":" + seqNum +
            ",\"event\":\"probe\",\"inputTokens\":1234," +
            "\"tokenUsage\":99,\"shipping\":\"DHL\"," +
            "\"author\":\"Ali\",\"sessionDurationMs\":42," +
            "\"apiKeyCount\":\"AbCd1234EfGh5678\"," +
            "\"apiKeyCountNum\":3}";
        Logger.RuntimeEventJson(json);
        string found = null;
        foreach (string line in File.ReadAllLines(Path.Combine(
            Logger.LogsDir, "runtime-events.jsonl")))
            if (line.Contains(seqNum.ToString())) found = line;
        check(found != null && found.Contains("1234") &&
                found.Contains("DHL") && found.Contains("Ali") &&
                !found.Contains("AbCd1234EfGh5678"),
            "mon0437 logger: usage diagnostics kept, count-string redacted");

        // RecentErrors structured: seeded older-build line stays
        // valid JSON with stack/host, password gone.
        string marker = "mon0437probe" +
            Guid.NewGuid().ToString("N").Substring(0, 8);
        Directory.CreateDirectory(Logger.LogsDir);
        File.AppendAllText(Path.Combine(Logger.LogsDir,
            "errors.jsonl"),
            "{\"message\":\"password: hunter2 correct horse\"," +
            "\"stack\":\"at Foo.Bar() " + marker + "\"," +
            "\"host\":\"Excel\"}" + Environment.NewLine);
        string recent = null;
        foreach (string line in Logger.RecentErrors(200))
            if (line.Contains(marker)) recent = line;
        bool recentOk = false;
        if (recent != null)
        {
            try
            {
                var parsed = JObject.Parse(recent);
                recentOk = (string)parsed["host"] == "Excel" &&
                    ((string)parsed["stack"]).Contains("Foo.Bar") &&
                    !recent.Contains("hunter2");
            }
            catch { }
        }
        check(recentOk,
            "mon0437 logger: RecentErrors structured, valid JSON kept");

        // Shrink-window bounded: cookie + 5MB filler returns fast
        // (bounded window) and capped.
        string big = "cookie: " + new string('a', 5 * 1024 * 1024);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        string capped = Logger.RedactCapped(big, 20000);
        watch.Stop();
        check(capped.Length <= 20020 && watch.ElapsedMilliseconds < 10000,
            "mon0437 logger: shrink-window extension bounded");

        // Rollback must not delete another process's line.
        string dir = FreshDir();
        try
        {
            string path = Path.Combine(dir, "writer.log");
            File.WriteAllText(path, "seed\n");
            int attempts = 0;
            bool ok = LogFileWriter.TryAppend(path, "our-line\n",
                delegate(string p, string t)
                {
                    attempts++;
                    if (attempts == 1)
                    {
                        File.AppendAllText(p, "other-process-line\n");
                        throw new IOException("disk full");
                    }
                    return false;
                });
            string content = File.ReadAllText(path);
            check(!ok && content.Contains("other-process-line"),
                "mon0437 writer: rollback keeps other process line");
        }
        finally { Cleanup(dir); }
    }

    private static void CoreMonitor(Action<bool, string> check)
    {
        check(!BugMonitor.HasFatalWord("startup: no fatal errors") &&
                !BugMonitor.HasFatalWord("fatal: 0") &&
                !BugMonitor.HasFatalWord("this isn't fatal") &&
                BugMonitor.HasFatalWord("fatal crash in pane"),
            "mon0437 monitor: fatal negation not fatal severity");

        string dir = FreshDir();
        try
        {
            // Foreign droppedByReason non-object must not kill export.
            File.WriteAllText(Path.Combine(dir, BugMonitor.FileName),
                "{\"schema\":1,\"kind\":\"omnix-bug-monitor\"," +
                "\"droppedByReason\":\"bogus\",\"events\":[]}");
            JObject report = null;
            bool threw = false;
            try { report = BugMonitor.BuildSendableReport(); }
            catch { threw = true; }
            check(!threw && report != null,
                "mon0437 monitor: foreign droppedByReason export survives");

            // recordedChars honesty for unknown text field.
            BugMonitor.RecordRich("warning", "test", "rich_probe",
                "failed", "summary", null, "Excel", "16.0", null,
                "mysteryField", "hello text", 10, false,
                null, null, null, null);
            BugMonitor.FlushPending();
            var doc = JObject.Parse(File.ReadAllText(Path.Combine(
                dir, BugMonitor.FileName)));
            bool honest = false;
            foreach (JToken token in (JArray)doc["events"])
            {
                var ev = token as JObject;
                if (ev != null &&
                    (string)ev["operation"] == "rich_probe")
                    honest = (long)ev["recordedChars"] == 0 &&
                        ev["textFieldDropped"] != null;
            }
            check(honest,
                "mon0437 monitor: unknown rich field recordedChars=0");

            // Install import meta change re-imports (fingerprint).
            string dir2 = FreshDir();
            try
            {
                string installPath = Path.Combine(dir2,
                    BugMonitor.InstallEventsFileName);
                File.WriteAllText(installPath,
                    "{\"severity\":\"info\",\"operation\":\"setup\"," +
                    "\"summary\":\"ok\"}\n");
                BugMonitor.ImportInstallEvents();
                BugMonitor.FlushPending();
                // Same event, but a malformed line appears: meta
                // changed, snapshot must refresh not dedupe away.
                File.AppendAllText(installPath, "not json\n");
                BugMonitor.ImportInstallEvents();
                BugMonitor.FlushPending();
                var doc2 = JObject.Parse(File.ReadAllText(
                    Path.Combine(dir2, BugMonitor.FileName)));
                int imports = 0;
                bool sawMalformed = false;
                foreach (JToken token in (JArray)doc2["events"])
                {
                    var ev = token as JObject;
                    if (ev != null && (string)ev["operation"] ==
                            "install_events_import")
                    {
                        imports++;
                        if (((string)ev["summary"] ?? "")
                                .Contains("malformed=1"))
                            sawMalformed = true;
                    }
                }
                check(imports >= 1 && sawMalformed,
                    "mon0437 monitor: install import meta refreshes snapshot");
            }
            finally { Cleanup(dir2); }
        }
        finally { Cleanup(dir); }
    }
}
