using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Logging;

// Monitor-lane bug hunt 2026-12-24 03:37 Kabul: dual snapshot
// coordination under simultaneous hosts, repeatCount accounting,
// outcome=failure visibility, dedupe identity/age, tsLocal offset,
// root-cause discrimination, bounded summary maps, intelligence
// ambiguity/negation, diagnostic failure findings + trace cap,
// guard switch variants, audit capability/skill-version,
// page-setup tolerance, redaction grammar/JSON/export, journal
// terminal claim/outcome guards, log writer rollback/rotation.
internal static class BughuntMon0337Tests
{
    private static string FreshDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0337-" + Guid.NewGuid().ToString("N"));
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

    private static JObject SummaryOf(string dir)
    {
        var doc = JObject.Parse(File.ReadAllText(
            Path.Combine(dir, BugMonitor.FileName)));
        return doc["summary"] as JObject;
    }

    public static void Run(Action<bool, string> check)
    {
        DualSnapshot(check);
        DualRepeatAndAudit(check);
        OutcomeFailure(check);
        DedupeIdentity(check);
        SummaryParticles(check);
        Intelligence(check);
        Diagnostic(check);
        GuardAuditParticles(check);
        Redaction(check);
        Journal(check);
        LogWriter(check);
        KnownSecretGroup(check);
    }

    private static void DualSnapshot(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            BugMonitor.RecordStructured("error", "test",
                "dual_stable_probe", "failed", "stable",
                null, 0, null, "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            var events = Events(dir);
            // Primary snapshot taken BEFORE the other host's
            // event landed; fresh re-read contains it: the
            // transient must resolve, not record disagreement.
            JArray used;
            JObject dual = DualMonitor.CompareDualStable(
                new JArray(),
                delegate
                {
                    var arr = new JArray();
                    foreach (JObject ev in events)
                        arr.Add(ev.DeepClone());
                    return arr;
                }, out used);
            var comparison = dual["comparison"] as JObject;
            check(comparison != null &&
                    !(bool)comparison["disagreement"] &&
                    dual["snapshotTransientResolved"] != null &&
                    used != null && used.Count == events.Count,
                "mon0337 dual: in-flight other-host event resolves on re-read");

            // Persistent disagreement survives the re-read.
            dual = DualMonitor.CompareDualStable(
                new JArray(),
                delegate { return new JArray(); }, out used);
            comparison = dual["comparison"] as JObject;
            check(comparison != null &&
                    (bool)comparison["disagreement"],
                "mon0337 dual: persistent disagreement stays");

            // dualSeq renumbering breaks the hash chain now.
            string second = Path.Combine(dir,
                DualMonitor.FileName);
            string[] lines = File.ReadAllLines(second);
            var rec = JObject.Parse(lines[lines.Length - 1]);
            rec["dualSeq"] = 999;
            lines[lines.Length - 1] = rec.ToString(
                Newtonsoft.Json.Formatting.None);
            File.WriteAllLines(second, lines);
            dual = DualMonitor.CompareAndExport(
                JArray.FromObject(events));
            comparison = dual["comparison"] as JObject;
            check(comparison != null &&
                    (long)comparison["hashChainBreaks"] >= 1,
                "mon0337 dual: renumbered dualSeq breaks chain");

            // Torn tail in a ROTATED segment is still a torn
            // append (mon0707): rotation alone must not flip it
            // to permanent malformed disagreement.
            File.WriteAllText(second + ".1",
                "{\"dualSeq\":1,\"id\":\"tornrotated00001\"");
            dual = DualMonitor.CompareAndExport(
                JArray.FromObject(events));
            comparison = dual["comparison"] as JObject;
            check(comparison != null &&
                    (long)dual["incompleteTailLines"] >= 1,
                "mon0337 dual: torn rotated tail is incomplete");
            File.Delete(second + ".1");

            // Snapshot under another holder of the dual mutex is
            // flagged transient, never presented as coordinated.
            var held = new ManualResetEventSlim(false);
            var release = new ManualResetEventSlim(false);
            var holder = new Thread((ThreadStart)delegate
            {
                using (var mutex = new Mutex(false,
                    DualMonitor.MutexName()))
                {
                    mutex.WaitOne();
                    held.Set();
                    release.Wait(10000);
                    mutex.ReleaseMutex();
                }
            });
            holder.Start();
            held.Wait(5000);
            try
            {
                dual = DualMonitor.CompareAndExport(
                    JArray.FromObject(events));
                check(dual["snapshotTransient"] != null &&
                        (bool)dual["snapshotTransient"],
                    "mon0337 dual: contended snapshot flagged transient");
            }
            finally
            {
                release.Set();
                holder.Join(5000);
            }
        }
        finally { Cleanup(dir); }
    }

    private static void DualRepeatAndAudit(
        Action<bool, string> check)
    {
        // Snapshot-import repeat increments repeatCount so the
        // dual dedupe allowance excuses the second host's id.
        string dir = FreshDir();
        try
        {
            for (int i = 0; i < 2; i++)
                BugMonitor.RecordStructured("warning", "install",
                    "install_events_import", "recorded",
                    "install events imported", null, 0, null,
                    i == 0 ? "Excel" : "Word", "16.0", null, true);
            BugMonitor.FlushPending();
            var imports = Events(dir).FindAll(e =>
                (string)e["operation"] ==
                    "install_events_import");
            // Fingerprints differ by host, so both may persist;
            // same-host repeat is the snapshot dedupe case:
            BugMonitor.RecordStructured("warning", "install",
                "install_events_import", "recorded",
                "install events imported", null, 0, null,
                "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            imports = Events(dir).FindAll(e =>
                (string)e["operation"] ==
                    "install_events_import" &&
                (string)e["host"] == "Excel");
            check(imports.Count == 1 &&
                    (long)imports[0]["repeatCount"] >= 2,
                "mon0337 dual: snapshot repeat increments repeatCount");
            JObject report = BugMonitor.BuildSendableReport();
            var comparison = report["dualMonitor"]["comparison"]
                as JObject;
            check(comparison != null &&
                    (long)comparison["onlyInSecondCount"] == 0,
                "mon0337 dual: snapshot repeat excused by allowance");
        }
        finally { Cleanup(dir); }

        // Audit finding: Word error must not dedupe into Excel
        // warning with same checkId+evidence.
        dir = FreshDir();
        try
        {
            foreach (string[] pair in new[]
            {
                new[] { "Excel", "warning" },
                new[] { "Word", "error" }
            })
            {
                var finding = new JObject
                {
                    ["checkId"] = "dual_host_probe",
                    ["severity"] = pair[1],
                    ["category"] = "performance",
                    ["titleEn"] = "probe",
                    ["evidence"] = new JObject
                    {
                        ["elapsedMs"] = 3000,
                        ["host"] = pair[0]
                    }
                };
                BugMonitor.RecordAuditFinding(finding,
                    pair[0], "16.0");
            }
            BugMonitor.FlushPending();
            var events = Events(dir).FindAll(e =>
                (string)e["checkId"] == "dual_host_probe");
            check(events.Count == 2,
                "mon0337 audit: Word error not deduped into Excel warning");
        }
        finally { Cleanup(dir); }

        // Deferred coalesced repeats append-deduped into an
        // existing event keep full repeatCount + max duration.
        dir = FreshDir();
        try
        {
            BugMonitor.RecordStructured("info", "test",
                "deferred_append_probe", "recorded", "probe",
                null, 100, null, "Excel", "16.0",
                "abcdef0123456789", true);
            BugMonitor.FlushPending();
            for (int i = 0; i < 50; i++)
                BugMonitor.RecordStructured("info", "test",
                    "deferred_append_probe", "recorded", "probe",
                    null, i == 25 ? 35000 : 100, null,
                    "Excel", "16.0", "abcdef0123456789", true);
            BugMonitor.FlushPending();
            var events = Events(dir).FindAll(e =>
                (string)e["operation"] ==
                    "deferred_append_probe");
            check(events.Count == 1 &&
                    (long)events[0]["repeatCount"] == 51 &&
                    (long)events[0]["maxRepeatDurationMs"] == 35000,
                "mon0337 dedupe: deferred batch repeatCount+max duration kept");
        }
        finally { Cleanup(dir); }
    }

    private static void OutcomeFailure(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            BugMonitor.RecordStructured("info", "tool",
                "outcome_failure_probe", "completed", "done",
                "outcome=failure", 0, null, "Excel", "16.0",
                null, true);
            BugMonitor.FlushPending();
            var events = Events(dir).FindAll(e =>
                (string)e["operation"] ==
                    "outcome_failure_probe");
            JObject summary = SummaryOf(dir);
            check(events.Count == 1 &&
                    (string)events[0]["severity"] == "warning" &&
                    summary != null &&
                    (long)summary["failureCount"] >= 1 &&
                    summary["lastFailure"] != null &&
                    ((JArray)summary["rootCauses"]).Count >= 1,
                "mon0337 outcome: info outcome=failure counts as failure");
        }
        finally { Cleanup(dir); }

        // Critical + host canonicalization, case variants.
        dir = FreshDir();
        try
        {
            BugMonitor.RecordStructured("info", "Provider",
                "DATABASE_BUILD", "FAILED", "build failed",
                null, 0, null, "microsoft excel", "16.0",
                null, true);
            BugMonitor.RecordStructured("info", "provider",
                "host_garbage_probe", "recorded",
                "Excel sheet probe", null, 0, null, "!!!",
                "16.0", null, true);
            BugMonitor.FlushPending();
            var events = Events(dir);
            var db = events.Find(e =>
                (string)e["operation"] == "DATABASE_BUILD");
            var garbage = events.Find(e =>
                (string)e["operation"] == "host_garbage_probe");
            check(db != null && (bool)db["critical"] &&
                    (string)db["host"] == "Excel" &&
                    garbage != null &&
                    (string)garbage["host"] == "Excel",
                "mon0337 normalize: critical case-insensitive, host canonical+fallback");
        }
        finally { Cleanup(dir); }
    }

    private static void DedupeIdentity(Action<bool, string> check)
    {
        // Info A/trace1, A/trace2, A/trace1 merges into trace1.
        string dir = FreshDir();
        try
        {
            foreach (string trace in new[]
            {
                "aaaaaaaaaaaaaaaa", "bbbbbbbbbbbbbbbb",
                "aaaaaaaaaaaaaaaa"
            })
            {
                BugMonitor.RecordStructured("info", "test",
                    "trace_dedupe_probe", "recorded", "probe",
                    null, 0, null, "Excel", "16.0", trace, true);
                BugMonitor.FlushPending();
            }
            var events = Events(dir).FindAll(e =>
                (string)e["operation"] == "trace_dedupe_probe");
            var trace1 = events.Find(e =>
                (string)e["traceId"] == "aaaaaaaaaaaaaaaa");
            check(events.Count == 2 && trace1 != null &&
                    (long)trace1["repeatCount"] == 2 &&
                    trace1["lastRepeatSessionId"] != null &&
                    trace1["lastRepeatSeq"] != null,
                "mon0337 dedupe: info scan finds same-trace candidate, last-repeat identity kept");
        }
        finally { Cleanup(dir); }
    }

    private static void SummaryParticles(
        Action<bool, string> check)
    {
        // tsLocal offset survives disk round-trip in export.
        string dir = FreshDir();
        try
        {
            BugMonitor.RecordStructured("error", "test",
                "tslocal_probe", "failed", "probe", null, 10,
                null, "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            JObject report = BugMonitor.BuildSendableReport();
            var summary = report["monitor"]["summary"] as JObject;
            var last = summary == null ? null
                : summary["lastFailure"] as JObject;
            string tsLocal = last == null ? null
                : (string)last["tsLocal"];
            check(tsLocal != null &&
                    !tsLocal.EndsWith("Z") &&
                    (tsLocal.Contains("+") ||
                     tsLocal.LastIndexOf('-') > 10),
                "mon0337 summary: tsLocal keeps offset after round-trip");
        }
        finally { Cleanup(dir); }

        // Root causes discriminate host/severity; attempt
        // variants merge.
        dir = FreshDir();
        try
        {
            var doc = new JObject
            {
                ["schema"] = 1,
                ["kind"] = "omnix-bug-monitor",
                ["events"] = new JArray()
            };
            var events = (JArray)doc["events"];
            int seq = 0;
            foreach (string[] pair in new[]
            {
                new[] { "Excel", "warning", "attempt=1" },
                new[] { "Word", "fatal", "attempt=1" },
                new[] { "Excel", "warning", "attempt=2" }
            })
            {
                seq++;
                events.Add(new JObject
                {
                    ["id"] = "rootcauseprobe" + seq,
                    ["seq"] = seq,
                    ["sessionId"] = "0123456789abcdef",
                    ["traceId"] = "no-trace",
                    ["tsUtc"] = "2026-12-24T00:00:0" + seq +
                        ".000Z",
                    ["tsLocal"] = "2026-12-24T04:30:0" + seq +
                        ".000+04:30",
                    ["severity"] = pair[1],
                    ["category"] = "tool",
                    ["operation"] = "root_cause_probe",
                    ["status"] = "failed",
                    ["summary"] = "probe",
                    ["detail"] = pair[2],
                    ["host"] = pair[0],
                    ["durationMs"] = 5,
                    ["repeatCount"] = 1
                });
            }
            BugMonitor.FlushPending();
            File.WriteAllText(Path.Combine(dir,
                BugMonitor.FileName), doc.ToString());
            BugMonitor.OverrideLogsDir = dir;
            JObject report = BugMonitor.BuildSendableReport();
            var summary = report["monitor"]["summary"] as JObject;
            var causes = summary == null ? null
                : summary["rootCauses"] as JArray;
            int probeCauses = 0;
            if (causes != null)
                foreach (JToken cause in causes)
                    if ((string)cause["operation"] ==
                        "root_cause_probe") probeCauses++;
            check(probeCauses == 2,
                "mon0337 summary: root causes split host/severity, merge attempt variants");
        }
        finally { Cleanup(dir); }
    }

    private static void Intelligence(Action<bool, string> check)
    {
        check(MonitorIntelligence.Diagnose("tool", "write",
                "success", "ambiguous=true").RootCause ==
                "ambiguous_outcome" &&
            MonitorIntelligence.Diagnose("tool", "write",
                "success", "uncertain=true").RootCause ==
                "ambiguous_outcome" &&
            MonitorIntelligence.Diagnose("tool", "write",
                "success", "partial=true").RootCause ==
                "ambiguous_outcome" &&
            MonitorIntelligence.Diagnose("tool", "write",
                "success", "exceptionCount=2").RootCause ==
                "ambiguous_outcome",
            "mon0337 intelligence: ambiguous markers not verified success");
        check(MonitorIntelligence.Diagnose("formula",
                "insert_formula", "success",
                "failed=false;verified=true").RootCause ==
                "verified_success" &&
            MonitorIntelligence.Diagnose("formula",
                "insert_formula", "success",
                "failure=0;error=false;mismatch=false")
                .RootCause == "verified_success" &&
            MonitorIntelligence.Diagnose("tool", "write",
                "success",
                "ambiguous=false;exceptionCount=0")
                .RootCause == "verified_success",
            "mon0337 intelligence: negated/zero flags stay success");
    }

    private static void Diagnostic(Action<bool, string> check)
    {
        var input = new List<JObject>();
        foreach (string[] pair in new[]
        {
            new[] { "provider_call_end", "timeout", "failure" },
            new[] { "provider_call_end", "provider_error",
                "failure" },
            new[] { "activity_header",
                "header_empty_while_waiting", null },
            new[] { "activity_chronology", "out_of_order",
                null },
            new[] { "stop_latency", "ok", null },
            new[] { "provider_call_end", "success", null }
        })
        {
            var ev = new JObject
            {
                ["event"] = pair[0],
                ["traceId"] = "0123456789abcdef",
                ["status"] = pair[1]
            };
            if (pair[2] != null) ev["outcome"] = pair[2];
            if (pair[1] == "success")
                ev["errorCode"] = "None";
            input.Add(ev);
        }
        JObject report = DiagnosticReport.Analyze(input);
        var summary = report["summary"] as JObject;
        check(summary != null &&
                (long)summary["recorded_failure"] == 4 &&
                (long)report["strippedStatusFields"] == 0,
            "mon0337 diagnostic: outcome/status failures found, out_of_order+ok kept, errorCode None not failure");

        // Trace cap keeps latest-active group (no-trace newest).
        var many = new List<JObject>();
        many.Add(new JObject
        {
            ["event"] = "request_start",
            ["traceId"] = "no-trace", ["status"] = "start"
        });
        for (int i = 0; i < 1000; i++)
            many.Add(new JObject
            {
                ["event"] = "request_start",
                ["traceId"] = i.ToString("x16"),
                ["status"] = "start"
            });
        many.Add(new JObject
        {
            ["event"] = "provider_call_end",
            ["traceId"] = "no-trace", ["status"] = "timeout",
            ["outcome"] = "failure"
        });
        report = DiagnosticReport.Analyze(many);
        summary = report["summary"] as JObject;
        check(summary != null &&
                (long)summary["recorded_failure"] >= 1 &&
                (long)report["retainedEvents"] ==
                    (long)report["timelineEvents"] +
                    (long)report["omittedEvents"],
            "mon0337 diagnostic: trace cap keeps newest group, counts reconcile");
    }

    private static void GuardAuditParticles(
        Action<bool, string> check)
    {
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                "مدل را تغییر دهید") &&
            ActivityMonitorGuard.IsForbiddenSwitchText(
                "ارائه‌دهنده را تغییر دهید") &&
            ActivityMonitorGuard.IsForbiddenSwitchText(
                "Please switch to a new model.") &&
            ActivityMonitorGuard.IsForbiddenSwitchText(
                "Select a new provider in Settings.") &&
            ActivityMonitorGuard.IsForbiddenSwitchText(
                "switch/provider") &&
            !ActivityMonitorGuard.IsForbiddenSwitchText(
                "Waiting for model") &&
            !ActivityMonitorGuard.IsForbiddenSwitchText(
                "Model settings"),
            "mon0337 guard: fa object-first + en switch variants, negatives clean");

        check(!PageSetupValue.Matches(612, 618,
                PageSetupValue.Double, 0) &&
            !PageSetupValue.Matches(960, 969,
                PageSetupValue.Double, 0) &&
            PageSetupValue.Matches(72, 72.005,
                PageSetupValue.Double, 0),
            "mon0337 particles: page-setup tolerance absolute");

        var rows = new List<string[]>();
        for (int i = 0; i < 161; i++)
            rows.Add(new[]
            {
                "Excel", "excel.probe", "cat", "desc", "args"
            });
        rows.Add(null);
        rows.Add(new[] { "Word" });
        var findings = new List<JObject>();
        BugMonitorAudit.AuditCapabilities(rows, findings);
        bool shrinkExcel = false, malformed = false;
        foreach (JObject finding in findings)
        {
            string code = (string)finding["checkId"] ??
                (string)finding["code"] ?? "";
            string text = finding.ToString();
            if (text.Contains("capability.surface_shrunk") &&
                text.Contains("Excel")) shrinkExcel = true;
            if (text.Contains("capability.malformed_rows"))
                malformed = true;
        }
        JObject counts = BugMonitorAudit.CapabilityCounts(rows);
        check(shrinkExcel && malformed &&
                (long)counts["Excel"] == 1 &&
                (long)counts["malformedRows"] == 2 &&
                (long)counts["total"] == 163,
            "mon0337 audit: capability duplicates/malformed counted, totals reconcile");

        foreach (string version in new[]
            { "banana", "1.2.3", "-1.-2", "v0.4" })
        {
            var pack = new SkillPack
            {
                Id = "probe-skill",
                Version = version,
                TitleFa = "نمونه",
                TitleEn = "Probe",
                Triggers = new[] { "probe" },
                Checks = new[] { "check" },
                Examples = new[] { "example" },
                Instructions = new string('x', 300)
            };
            var skillFindings = new List<JObject>();
            BugMonitorAudit.AuditSkills(
                new List<SkillPack> { pack }, skillFindings);
            bool flagged = false;
            foreach (JObject finding in skillFindings)
                if (finding.ToString().Contains(
                    "skill.version_unparseable"))
                    flagged = true;
            check(flagged == (version != "v0.4"),
                "mon0337 audit: skill version " + version +
                    (version == "v0.4" ? " passes" : " flagged"));
        }
    }

    private static void Redaction(Action<bool, string> check)
    {
        // Isolated logs dir: writing runtime-events into the
        // real user logs polluted them and history (a forged
        // line from an earlier run) failed this test forever.
        string dir = FreshDir();
        try
        {
        string secret = "AbCd" + "1234EfGh5678";
        string[] leaks =
        {
            "seed_phrase = alpha bravo charlie delta echo",
            "password = correct horse battery staple",
            "api_key == " + secret,
            "api_key := " + secret,
            "api_key: >\n  " + secret,
            "api_key = /*x*/ " + secret,
            "PHPSESSID=" + secret,
            "JSESSIONID=" + secret,
            "otp=123456",
            "pin=1234",
            "Basic dXNlcjpwYXNzd29yZA==",
            "Digest username=\"ali\", response=\"0123456789abcdef\""
        };
        bool clean = true;
        foreach (string leak in leaks)
        {
            string redacted = LogRedactor.Redact(leak);
            if (redacted.Contains(secret) ||
                redacted.Contains("bravo") ||
                redacted.Contains("horse") ||
                redacted.Contains("123456") ||
                redacted.Contains("dXNlcjpwYXNzd29yZA") ||
                redacted.Contains("0123456789abcdef"))
                clean = false;
        }
        check(clean &&
                LogRedactor.Redact("token generation guide")
                    .Contains("generation"),
            "mon0337 redact: assignment grammar variants, prose intact");

        string export = LogRedactor.RedactForExport(
            "/Users/ali/Documents/salary-2026.xlsx " +
            "/home/ali/projects/secret-plan.docx " +
            "\\\\fileserver\\finance\\salary-2026.xlsx " +
            "api.internal.example/v1/chat " +
            "https:api.internal.example/v1/chat " +
            "https%3A%2F%2Fapi.internal.example%2Fv1%2Fchat " +
            "<//api.internal.example/v1/chat> " +
            "2001:0db8:85a3:0000:0000:8a2e:0370:7334");
        check(!export.Contains("salary") &&
                !export.Contains("secret-plan") &&
                !export.Contains("internal.example") &&
                !export.Contains("2001:0db8"),
            "mon0337 redact: export paths/hosts/full IPv6 removed");

        // Structured JSON redaction through the runtime sink.
        long seqNum = 700000000L +
            (DateTime.UtcNow.Ticks % 90000000L);
        string json = "{\"seq\":" + seqNum +
            ",\"event\":\"probe\",\"passwd\":\"" + secret +
            "\",\"api_key\":123456789012,\"credentials\":" +
            "{\"value\":\"" + secret + "\"},\"" + secret +
            "\":\"x\",\"detail\":\"after\"}";
        Logger.RuntimeEventJson(json);
        string found = null;
        foreach (string line in File.ReadAllLines(Path.Combine(
            Logger.LogsDir, "runtime-events.jsonl")))
            if (line.Contains(seqNum.ToString())) found = line;
        check(found != null && !found.Contains(secret) &&
                !found.Contains("123456789012") &&
                found.Contains("after"),
            "mon0337 redact: JSON keys/numbers/nested/names redacted");

        // Invalid JSON cannot forge a second physical line.
        string marker = "forgeprobe" +
            Guid.NewGuid().ToString("N").Substring(0, 8);
        Logger.RuntimeEventJson(marker +
            "\n{\"seq\":1,\"event\":\"request_complete\"," +
            "\"status\":\"success\"}");
        int physical = 0;
        bool forged = false;
        foreach (string line in File.ReadAllLines(Path.Combine(
            Logger.LogsDir, "runtime-events.jsonl")))
        {
            if (line.Contains(marker))
            {
                physical++;
                try
                {
                    var parsed = JObject.Parse(line);
                    if ((string)parsed["event"] !=
                        "invalid_json_line") forged = true;
                }
                catch { forged = true; }
            }
            // No global forged-shape scan: Logger.LogsDir is
            // shared across processes/lanes, and another lane's
            // identical probe line in the same file false-failed
            // this check forever. The marker line itself must be
            // the single invalid_json_line record.
        }
        check(physical == 1 && !forged,
            "mon0337 logger: invalid JSON single-line marker, no forge");

        // Oversize marker identity from top-level, not chat text.
        var big = new JObject
        {
            ["chatText"] = "\"seq\":999999,\"event\":" +
                "\"request_complete\" " + new string('x', 70000),
            ["seq"] = seqNum + 1,
            ["event"] = "chat_text",
            ["traceId"] = "abcdef0123456789"
        };
        Logger.RuntimeEventJson(big.ToString(
            Newtonsoft.Json.Formatting.None));
        found = null;
        foreach (string line in File.ReadAllLines(Path.Combine(
            Logger.LogsDir, "runtime-events.jsonl")))
            if (line.Contains((seqNum + 1).ToString()))
                found = line;
        bool markerOk = false;
        try
        {
            var parsed = JObject.Parse(found ?? "");
            markerOk = (bool)parsed["truncated"] &&
                (long)parsed["seq"] == seqNum + 1 &&
                (string)parsed["event"] == "chat_text";
        }
        catch { }
        check(markerOk,
            "mon0337 logger: truncated marker identity top-level only");

        // StructuredError shrink-straddle.
        string known = "Zx9Qw8Er7Ty6Ui5Op4As3Df6Gh9Jk2Lz";
        LogRedactor.RegisterKnownSecret(known);
        try
        {
            var sb = new StringBuilder();
            for (int i = 0; i < 20; i++)
                sb.Append("password=")
                    .Append(new string('A', 833)).Append(' ');
            sb.Append(known);
            string line = LogRedactor.StructuredError(
                "Excel", "16.0", "probe", "ProbeError", 0,
                sb.ToString(), "");
            check(!line.Contains(known.Substring(0, 16)),
                "mon0337 redact: structured-error shrink-straddle clean");
        }
        finally { LogRedactor.ClearKnownSecretsForTests(); }
        }
        finally { Cleanup(dir); }
    }

    private static void Journal(Action<bool, string> check)
    {
        check(RuntimeDiagnosticJournal.OutcomeOf("success",
                "reason=provider said outcome=ambiguous") ==
                "success" &&
            RuntimeDiagnosticJournal.OutcomeOf("success",
                "outcome=ambiguous") == "ambiguous" &&
            !RuntimeDiagnosticJournal.FailureReason(
                "provider said outcome=ambiguous; verified=true")
                .Contains("outcome="),
            "mon0337 journal: outcome token boundary, reason cannot forge");

        check(RuntimeDiagnosticJournal.IsTerminalFailure(
                "request_complete", "FAILED") &&
            RuntimeDiagnosticJournal.IsFailureEvent(
                "PROVIDER_CALL_END", "ERROR"),
            "mon0337 journal: terminal/failure classification case-insensitive");

        // CompleteRequest guards + branched exactly-once.
        string dir = FreshDir();
        try
        {
            RuntimeDiagnosticJournal.BeginRequest(
                "Excel", true, 10, 1, false);
            RuntimeDiagnosticJournal.CompleteRequest(
                "done", 0, 0, true);
            BugMonitor.FlushPending();
            var completes = Events(dir).FindAll(e =>
                (string)e["operation"] == "request_complete");
            check(completes.Count >= 1 &&
                    (string)completes[completes.Count - 1]
                        ["outcome"] == "failure",
                "mon0337 journal: done+mutation+0 writes is failure");

            RuntimeDiagnosticJournal.BeginRequest(
                "Excel", false, 10, 1, false);
            var branch1 = System.Threading.Tasks.Task.Run(
                delegate
                {
                    RuntimeDiagnosticJournal.CompleteRequest(
                        "success", 1, 0, true);
                });
            var branch2 = System.Threading.Tasks.Task.Run(
                delegate
                {
                    RuntimeDiagnosticJournal.CompleteRequest(
                        "success", 1, 0, true);
                });
            // AsyncLocal: branches spawned here do not inherit
            // the trace set above on this thread in all hosts;
            // complete on this thread too and assert exactly
            // one NEW terminal for the trace overall.
            System.Threading.Tasks.Task.WaitAll(
                branch1, branch2);
            RuntimeDiagnosticJournal.CompleteRequest(
                "success", 1, 0, true);
            BugMonitor.FlushPending();
            completes = Events(dir).FindAll(e =>
                (string)e["operation"] == "request_complete");
            check(completes.Count == 2,
                "mon0337 journal: exactly one terminal per trace");
        }
        finally { Cleanup(dir); }
    }

    private static void LogWriter(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            // Partial write then throw: rollback, one copy only.
            string path = Path.Combine(dir, "partial.log");
            File.WriteAllText(path, "seed\n");
            int attempts = 0;
            bool ok = LogFileWriter.TryAppend(path, "full-line\n",
                delegate(string p, string text)
                {
                    attempts++;
                    if (attempts == 1)
                    {
                        File.AppendAllText(p, "full-");
                        throw new IOException("disk full");
                    }
                    File.AppendAllText(p, text);
                    return true;
                });
            check(ok && File.ReadAllText(path) ==
                    "seed\nfull-line\n",
                "mon0337 writer: partial-write rollback, no torn duplicate");

            // Rotation truncate fallback counts destroyed lines.
            string rotate = Path.Combine(dir, "rotate.log");
            var sb = new StringBuilder();
            while (sb.Length <= LogRedactor.MaxLogBytes)
                sb.Append("0123456789abcdef\n");
            File.WriteAllText(rotate, sb.ToString());
            Directory.CreateDirectory(rotate + ".1");
            int droppedBefore = LogFileWriter.DroppedLineCount;
            LogFileWriter.RotateIfNeeded(rotate);
            // v0.2 keeps a one-line truncation marker as the
            // first line of the new generation (not empty).
            string rotateText = File.ReadAllText(rotate);
            check((rotateText.Length == 0 ||
                    rotateText.Contains("omnixRotationTruncated")) &&
                    !rotateText.Contains("0123456789abcdef") &&
                    LogFileWriter.DroppedLineCount >
                        droppedBefore,
                "mon0337 writer: rotation destruction counted as dropped");
        }
        finally { Cleanup(dir); }
    }
    private static void KnownSecretGroup(Action<bool, string> check)
    {
        // Cap counts base secrets: encoded variants must not evict
        // the re-registered in-use key under rotation pressure.
        LogRedactor.ClearKnownSecretsForTests();
        try
        {
            string current = "current-key-0123456789abcdef";
            LogRedactor.RegisterKnownSecret(current);
            for (int i = 0;
                 i < LogRedactor.MaxKnownSecrets + 100; i++)
                LogRedactor.RegisterKnownSecret(
                    "rotated-key-" + i.ToString("D4") +
                    "-0123456789");
            LogRedactor.RegisterKnownSecret(current);
            for (int i = 0;
                 i < LogRedactor.MaxKnownSecrets - 10; i++)
                LogRedactor.RegisterKnownSecret(
                    "second-wave-" + i.ToString("D4") +
                    "-0123456789");
            check(!LogRedactor.Redact("paste " + current + " end")
                    .Contains(current),
                "mon0337 redact: known-secret cap counts base secrets, variants do not evict current key");
        }
        finally { LogRedactor.ClearKnownSecretsForTests(); }
    }
}
