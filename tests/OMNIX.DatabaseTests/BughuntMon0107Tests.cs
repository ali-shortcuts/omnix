using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Diagnostics;
using OMNIX.Core.Logging;

// Monitor-lane bug hunt 2026-12-24 01:07 Kabul: close the 00:07 backlog
// (seq order under concurrency, >32MB valid doc, registered-secret
// variants, RecentErrors rotation/meta, dropped log lines, terminal
// classification, info debounce flood) and add the dual-monitor slice.
internal static class BughuntMon0107Tests
{
    private static string FreshDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0107-" + Guid.NewGuid().ToString("N"));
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

    private static JObject SeedEvent(string severity, string operation,
        string sessionId, long seq)
    {
        return new JObject
        {
            ["id"] = sessionId + "-" + seq,
            ["seq"] = seq,
            ["sessionId"] = sessionId,
            ["traceId"] = "no-trace",
            ["tsUtc"] = "2026-12-24T00:00:00.000Z",
            ["tsLocal"] = "2026-12-24T00:00:00.000Z",
            ["severity"] = severity,
            ["category"] = "seed",
            ["operation"] = operation,
            ["status"] = "recorded",
            ["summary"] = operation,
            ["message"] = operation,
            ["durationMs"] = 0,
            ["host"] = "Excel",
            ["officeVersion"] = "16.0",
            ["fingerprint"] = "fp-" + operation,
            ["repeatCount"] = 1
        };
    }

    private static void SeedDoc(string dir, JArray events)
    {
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
        File.WriteAllText(Path.Combine(dir, BugMonitor.FileName),
            doc.ToString());
    }

    private static JObject ReadDoc(string dir)
    {
        return JObject.Parse(File.ReadAllText(
            Path.Combine(dir, BugMonitor.FileName)));
    }

    public static void Run(Action<bool, string> check)
    {
        SeqInsertion(check);
        OversizedValidRecovery(check);
        SecretVariants(check);
        RotatedErrorsExport(check);
        TerminalClassification(check);
        InfoFloodBreadcrumbs(check);
        StructuredTokenRedaction(check);
        EnvironmentClassify(check);
        JournalCaseSeverity(check);
        MonitorIntelligenceNegation(check);
        DualMonitorSlice(check);
        DroppedLogLines(check);
        TryAbandon(check);
    }

    // Dual monitor: independent second recorder + comparison +
    // disagreement recorded as bug + export contains both.
    private static void DualMonitorSlice(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            BugMonitor.RecordStructured("error", "test", "dual_probe",
                "failed", "dual probe failure", null, 0, null,
                "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            string second = Path.Combine(dir, DualMonitor.FileName);
            check(File.Exists(second) &&
                    File.ReadAllText(second).Contains("dual_probe"),
                "mon0107 dual: second recorder wrote independently");
            JObject report = BugMonitor.BuildSendableReport();
            var dual = report["dualMonitor"] as JObject;
            check(dual != null && (bool)dual["present"] &&
                    dual["secondEventsTail"] != null &&
                    dual["comparison"] != null,
                "mon0107 dual: export contains second stream + comparison");
            check(dual != null &&
                    !(bool)dual["comparison"]["disagreement"],
                "mon0107 dual: agreeing recorders, no disagreement");

            // Tamper: drop the primary event, keep the second.
            JObject doc = ReadDoc(dir);
            var events = (JArray)doc["events"];
            for (int i = events.Count - 1; i >= 0; i--)
                if ((string)events[i]["operation"] == "dual_probe")
                    events.RemoveAt(i);
            File.WriteAllText(Path.Combine(dir, BugMonitor.FileName),
                doc.ToString());
            BugMonitor.OverrideLogsDir = dir; // clear caches, keep files
            report = BugMonitor.BuildSendableReport();
            dual = report["dualMonitor"] as JObject;
            check(dual != null &&
                    (bool)dual["comparison"]["disagreement"] &&
                    (long)dual["comparison"]["onlyInSecondCount"] >= 1,
                "mon0107 dual: missing primary event = disagreement");
            string disk = File.ReadAllText(
                Path.Combine(dir, BugMonitor.FileName));
            check(disk.Contains("dual_monitor_disagreement"),
                "mon0107 dual: disagreement recorded as bug event");
        }
        finally { Cleanup(dir); }
    }

    private static void DroppedLogLines(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            int before = LogFileWriter.DroppedLineCount;
            bool ok = LogFileWriter.TryAppend(
                Path.Combine(dir, "probe.log"), "line\n",
                (path, text) => { throw new IOException("disk full"); });
            check(!ok && LogFileWriter.DroppedLineCount > before,
                "mon0107 drops: failed append counted, not silent");
            BugMonitor.RecordStructured("error", "test", "after_drop",
                "failed", "after drop", null, 0, null,
                "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            JObject doc = ReadDoc(dir);
            check(doc["droppedByReason"] != null &&
                    doc["droppedByReason"]["log_line_dropped"] != null,
                "mon0107 drops: merged into droppedByReason");
            check(doc["droppedTotal"] != null &&
                    (long)doc["droppedTotal"] >=
                        (long)doc["droppedByReason"]["log_line_dropped"],
                "mon0107 drops: droppedTotal reconciles reasons");
        }
        finally { Cleanup(dir); }
    }

    private static void TryAbandon(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            check(!RuntimeDiagnosticJournal.TryAbandonIfOpen(
                    "gateway_exception", null),
                "mon0107 abandon: no open trace, no terminal");
            RuntimeDiagnosticJournal.BeginRequest("Excel", false, 1, 0,
                false);
            check(RuntimeDiagnosticJournal.TryAbandonIfOpen(
                    "gateway_exception",
                    new InvalidOperationException("secret-ish")),
                "mon0107 abandon: open trace closed exactly once");
            check(!RuntimeDiagnosticJournal.TryAbandonIfOpen(
                    "gateway_exception", null),
                "mon0107 abandon: second call is a no-op");
            BugMonitor.FlushPending();
            string disk = File.ReadAllText(
                Path.Combine(dir, BugMonitor.FileName));
            check(disk.Contains("request_abort") &&
                    disk.Contains("InvalidOperationException") &&
                    !disk.Contains("secret-ish"),
                "mon0107 abandon: type recorded, message not");
        }
        finally { Cleanup(dir); }
    }

    // A same-session event that arrives after a higher seq already
    // landed (concurrent build/persist race) must be inserted in seq
    // order, not appended after it.
    private static void SeqInsertion(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            SeedDoc(dir, new JArray
            {
                SeedEvent("error", "seed_high",
                    BugMonitor.CurrentSessionId, 100000)
            });
            BugMonitor.RecordStructured("error", "test", "late_low_seq",
                "failed", "late low seq failure", null, 0, null,
                "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            var events = (JArray)ReadDoc(dir)["events"];
            long prev = -1; bool ordered = true;
            foreach (JToken t in events)
            {
                long seq = (long)t["seq"];
                if (seq < prev) ordered = false;
                prev = seq;
            }
            check(events.Count == 2 && ordered,
                "mon0107 seq: same-session disk order strictly by seq");
        }
        finally { Cleanup(dir); }
    }

    // A valid document over the 32MB read cap must be recovered
    // (trimmed), not quarantined away with its whole history.
    private static void OversizedValidRecovery(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            var events = new JArray();
            string pad = new string('x', 6000);
            for (int i = 0; i < 6000; i++)
            {
                var ev = SeedEvent("info", "seed_big_" + i, "seed", i + 1);
                ev["message"] = pad + i;
                ev["fingerprint"] = "fp-big-" + i;
                events.Add(ev);
            }
            SeedDoc(dir, events);
            long size = new FileInfo(
                Path.Combine(dir, BugMonitor.FileName)).Length;
            check(size > 32L * 1024 * 1024,
                "mon0107 oversized: seed really over 32MB");
            BugMonitor.RecordStructured("error", "test",
                "after_oversized", "failed", "after oversized", null, 0,
                null, "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            JObject doc = ReadDoc(dir);
            var kept = (JArray)doc["events"];
            bool historyKept = false;
            foreach (JToken t in kept)
                if (((string)t["operation"] ?? "").StartsWith("seed_big_"))
                    historyKept = true;
            check(historyKept,
                "mon0107 oversized: valid history recovered, not quarantined");
            check(doc["lastRecovery"] != null &&
                (string)doc["lastRecovery"]["reason"] ==
                    "oversized_recovered",
                "mon0107 oversized: recovery accounted as recovered");
            check(Directory.GetFiles(dir,
                BugMonitor.FileName + ".corrupt-*").Length == 0,
                "mon0107 oversized: no corrupt quarantine for valid doc");
        }
        finally { Cleanup(dir); }
    }

    private static void SecretVariants(Action<bool, string> check)
    {
        LogRedactor.ClearKnownSecretsForTests();
        try
        {
            string secret = "Ab3d" + "Ef6hJk9mNp2qRs";
            LogRedactor.RegisterKnownSecret(secret);
            string b64 = Convert.ToBase64String(
                Encoding.UTF8.GetBytes(secret));
            string b64Url = b64.Replace('+', '-').Replace('/', '_')
                .TrimEnd('=');
            var hex = new StringBuilder();
            foreach (byte b in Encoding.UTF8.GetBytes(secret))
                hex.Append(b.ToString("x2"));
            string zw = string.Join("\u200b",
                secret.ToCharArray());
            check(!LogRedactor.Redact("x " + b64 + " y").Contains(b64),
                "mon0107 secret: base64 variant redacted");
            check(!LogRedactor.RedactForExport("x " + b64Url + " y")
                    .Contains(b64Url),
                "mon0107 secret: base64url variant redacted");
            check(!LogRedactor.Redact("x " + hex + " y")
                    .Contains(hex.ToString()),
                "mon0107 secret: hex variant redacted");
            check(!LogRedactor.Redact("x " + zw + " y").Contains(secret[0] + "\u200b" + secret[1]),
                "mon0107 secret: zero-width split redacted");
            check(!LogRedactor.Redact("x " + secret.ToUpperInvariant() + " y")
                    .Contains(secret.ToUpperInvariant()),
                "mon0107 secret: case-flipped long secret redacted");

            string spaced = "my secret phrase 42";
            LogRedactor.RegisterKnownSecret(spaced);
            check(!LogRedactor.Redact("x my+secret+phrase+42 y")
                    .Contains("my+secret"),
                "mon0107 secret: form-encoded variant redacted");

            string slashy = "ab/cd\"ef\\gh1234";
            LogRedactor.RegisterKnownSecret(slashy);
            string jsonEscaped = "ab\\/cd\\\"ef\\\\gh1234";
            check(!LogRedactor.Redact("x " + jsonEscaped + " y")
                    .Contains("cd\\\"ef"),
                "mon0107 secret: JSON-escaped variant redacted");
        }
        finally { LogRedactor.ClearKnownSecretsForTests(); }
    }

    // Rotated errors.jsonl.1 must reach the sendable export, with
    // malformed/partial/truncation metadata.
    private static void RotatedErrorsExport(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            File.WriteAllLines(Path.Combine(dir, "errors.jsonl.1"),
                new[]
                {
                    "{\"operation\":\"rotated_old_error\",\"severity\":\"error\"}",
                    "not json at all"
                });
            File.WriteAllLines(Path.Combine(dir, "errors.jsonl"),
                new[]
                {
                    "{\"operation\":\"current_error\",\"severity\":\"error\"}"
                });
            JObject report = BugMonitor.BuildSendableReport();
            string recent = report["recentStructuredErrors"].ToString();
            check(recent.Contains("rotated_old_error"),
                "mon0107 errors: rotated .1 included in export");
            check(recent.Contains("current_error"),
                "mon0107 errors: current included in export");
            string incomplete = report["exportIncomplete"].ToString();
            check(incomplete.Contains("recentStructuredErrors") &&
                    incomplete.Contains("malformedLines"),
                "mon0107 errors: malformed lines counted in meta");
        }
        finally { Cleanup(dir); }
    }

    private static JObject TraceEvent(string name, string status)
    {
        return new JObject
        {
            ["event"] = name,
            ["traceId"] = "0123456789abcdef",
            ["status"] = status,
            ["tsUtc"] = "2026-12-24T00:00:00.000Z"
        };
    }

    private static bool HasFinding(JObject report, string code)
    {
        foreach (JToken req in (JArray)report["requests"])
            foreach (JToken f in (JArray)req["findings"])
                if ((string)f["code"] == code) return true;
        return false;
    }

    private static void TerminalClassification(Action<bool, string> check)
    {
        // Dangling stage inside a TERMINAL trace is still a finding.
        var report = DiagnosticReport.Analyze(new[]
        {
            TraceEvent("request_start", "start"),
            TraceEvent("tool_execute_start", "start"),
            TraceEvent("request_complete", "success")
        });
        check(HasFinding(report, "stage_without_end_event"),
            "mon0107 terminal: dangling stage in terminal trace reported");

        // preflight_start is closed by preflight_complete, not _end.
        report = DiagnosticReport.Analyze(new[]
        {
            TraceEvent("request_start", "start"),
            TraceEvent("preflight_start", "start"),
            TraceEvent("preflight_complete", "success"),
            TraceEvent("request_complete", "success")
        });
        check(!HasFinding(report, "stage_without_end_event"),
            "mon0107 terminal: preflight_complete closes preflight_start");

        // Specific classification beats generic ambiguous/failure.
        report = DiagnosticReport.Analyze(new[]
        {
            TraceEvent("request_start", "start"),
            TraceEvent("write_verification", "incomplete"),
            TraceEvent("request_complete", "success")
        });
        check(HasFinding(report, "result_not_verified"),
            "mon0107 terminal: write_verification incomplete specific");

        report = DiagnosticReport.Analyze(new[]
        {
            TraceEvent("request_start", "start"),
            TraceEvent("page_setup", "apply_failed"),
            TraceEvent("request_complete", "success")
        });
        check(HasFinding(report, "page_setup_warning_continued"),
            "mon0107 terminal: page_setup apply_failed specific");

        // Reused traceId: second unfinished request not masked by
        // the first request's terminal.
        report = DiagnosticReport.Analyze(new[]
        {
            TraceEvent("request_start", "start"),
            TraceEvent("request_complete", "success"),
            TraceEvent("request_start", "start")
        });
        check(HasFinding(report, "request_without_terminal_event"),
            "mon0107 terminal: reused trace second request unmasked");

        // Unknown status stripped by whitelist is counted.
        report = DiagnosticReport.Analyze(new[]
        {
            TraceEvent("request_start", "start"),
            TraceEvent("provider_call_end", "totally_unknown_status"),
            TraceEvent("request_complete", "success")
        });
        check(report["strippedStatusFields"] != null &&
                (long)report["strippedStatusFields"] >= 1,
            "mon0107 terminal: stripped unknown status counted");
    }

    // Info flood must not evict error breadcrumbs.
    private static void InfoFloodBreadcrumbs(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            BugMonitor.RecordStructured("error", "test",
                "precious_error", "failed", "precious", null, 0, null,
                "Excel", "16.0", null, true);
            for (int i = 0; i < BugMonitor.MaxBreadcrumbs + 200; i++)
                BugMonitor.RecordStructured("info", "test",
                    "info_flood_" + i, "recorded", "flood", null, 0,
                    null, "Excel", "16.0", null, false);
            string crumbs = BugMonitor.BreadcrumbSnapshot(
                BugMonitor.MaxBreadcrumbs).ToString();
            check(crumbs.Contains("precious_error"),
                "mon0107 info flood: error breadcrumb survives");
            check(BugMonitor.DroppedBreadcrumbCount > 0,
                "mon0107 info flood: breadcrumb drops counted");
        }
        finally { Cleanup(dir); }
    }

    // Structured detail tokens must not smuggle a secret into the
    // on-disk document via model/tool fields or summary keys.
    private static void StructuredTokenRedaction(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        LogRedactor.ClearKnownSecretsForTests();
        try
        {
            string secret = "Zx9Q" + "w8Er7Ty6Ui5Op4";
            LogRedactor.RegisterKnownSecret(secret);
            BugMonitor.RecordStructured("error", "provider",
                "provider_call", "failed", "call failed",
                "model=" + secret + ";tool=" + secret, 0, null,
                "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            string disk = File.ReadAllText(
                Path.Combine(dir, BugMonitor.FileName));
            check(!disk.Contains(secret),
                "mon0107 structured: secret token absent from disk doc");
        }
        finally
        {
            LogRedactor.ClearKnownSecretsForTests();
            Cleanup(dir);
        }
    }

    private static void EnvironmentClassify(Action<bool, string> check)
    {
        check(OfficeCompatibility.Classify(16, 0,
                "Visio2021Retail,ProPlus2019Retail") ==
                OfficeRelease.Office2019,
            "mon0107 c2r: Visio year does not upgrade suite");
        check(OfficeCompatibility.Classify(0, 0,
                "ProPlus2021Retail") == OfficeRelease.Office2021,
            "mon0107 c2r: product ids without version still classify");
        check(OfficeCompatibility.Classify(16, 0,
                "Project2024Retail,O365ProPlusRetail") ==
                OfficeRelease.Microsoft365,
            "mon0107 c2r: O365 suite wins over Project year");
    }

    private static void JournalCaseSeverity(Action<bool, string> check)
    {
        check(RuntimeDiagnosticJournal.IsFailureStatus("Failed"),
            "mon0107 journal: Failed is failure regardless of case");
        check(RuntimeDiagnosticJournal.IsFailureStatus("ERROR"),
            "mon0107 journal: ERROR is failure regardless of case");
    }

    private static void MonitorIntelligenceNegation(
        Action<bool, string> check)
    {
        var d = MonitorIntelligence.Diagnose("formula", "insert_formula",
            "success", "errorCount=0;failedWrites=0;verified=true");
        check(d.RootCause == "verified_success",
            "mon0107 intelligence: errorCount=0 success not formula_error");
    }
}
