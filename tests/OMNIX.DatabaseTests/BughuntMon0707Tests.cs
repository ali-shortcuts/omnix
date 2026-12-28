using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor-lane bug hunt 2026-12-24 07:07 Kabul.
internal static class BughuntMon0707Tests
{
    private static string FreshDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0707-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        BugMonitor.OverrideLogsDir = dir;
        Logger.HostName = "Excel";
        Logger.OfficeVersion = "16.0";
        BugMonitorAudit.ResetForTests();
        return dir;
    }

    private static void Cleanup(string dir)
    {
        BugMonitor.OverrideLogsDir = null;
        BugMonitorAudit.ResetForTests();
        try { Directory.Delete(dir, true); } catch { }
    }

    private static JObject ReadDoc(string dir)
    {
        string path = Path.Combine(dir, BugMonitor.FileName);
        return File.Exists(path)
            ? JObject.Parse(File.ReadAllText(path)) : null;
    }

    public static void Run(Action<bool, string> check)
    {
        RecoveriesCap(check);
        IntelligenceZeroNegations(check);
        DiagnosticBareHost(check);
        JournalForkAndOrphan(check);
        DualRedactor(check);
    }

    // The recoveries history is capped at 50 by silently removing
    // the oldest records: after 55 corrupt-recovery cycles the file
    // shows 50 recoveries and nothing anywhere says 5 were omitted,
    // unlike every other cap (events/breadcrumbs/pending) which
    // counts its drops. The omission total must be recorded.
    private static void RecoveriesCap(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            // Legacy doc: 60 recoveries, padded past 32MB so the
            // oversized_recovered pending recovery merges and the
            // 50 cap trims 11 records in one persist.
            var recoveries = new JArray();
            for (int i = 0; i < 60; i++)
                recoveries.Add(new JObject
                {
                    ["reason"] = "corrupt_recovery",
                    ["originalBytes"] = 100 + i
                });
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
                ["environment"] = new string('x', 33 * 1024 * 1024),
                ["recoveries"] = recoveries,
                ["events"] = new JArray()
            };
            File.WriteAllText(Path.Combine(dir, BugMonitor.FileName),
                doc.ToString());
            BugMonitor.RecordStructured("error", "test",
                "recoveries_cap", "failed", "cap probe",
                null, 0, null, "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            JObject after = ReadDoc(dir);
            var kept = after == null ? null
                : after["recoveries"] as JArray;
            check(kept != null && kept.Count == 50,
                "mon0707 recoveries: history capped at 50");
            long omitted = after == null ||
                    after["recoveriesOmittedTotal"] == null
                ? -1 : (long)after["recoveriesOmittedTotal"];
            check(omitted == 11,
                "mon0707 recoveries: cap omission count recorded (got " +
                omitted + ")");
            var summary = after == null ? null
                : after["summary"] as JObject;
            check(summary != null &&
                    summary["recoveriesOmittedTotal"] != null &&
                    (long)summary["recoveriesOmittedTotal"] == 11,
                "mon0707 recoveries: omission count in summary");
        }
        finally { Cleanup(dir); }
    }

    // Numeric-zero negations: mismatch=0 / ambiguous=0 /
    // uncertain=0 / partial=0 / incomplete=0 / unverified=0 were
    // not stripped (only =false/none/no and a failure-count list
    // missing mismatch), so a verified success carrying them
    // diagnosed ambiguous_outcome / recorded_failure.
    private static void IntelligenceZeroNegations(
        Action<bool, string> check)
    {
        foreach (string detail in new[]
        {
            "readback mismatch=0 verified",
            "ambiguous=0 uncertain=0 partial=0",
            "incomplete=0 unverified=0",
            "mismatches=0 ambiguous=00"
        })
        {
            var d = MonitorIntelligence.Diagnose("database", "apply",
                "success", detail);
            check(d.RootCause == "verified_success",
                "mon0707 intelligence: zero negation '" + detail +
                "' is verified_success (got " + d.RootCause + ")");
        }
        // Nonzero still ambiguous/failure (no over-stripping).
        check(MonitorIntelligence.Diagnose("database", "apply",
                "success", "ambiguous=1").RootCause ==
                "ambiguous_outcome",
            "mon0707 intelligence: ambiguous=1 stays ambiguous");
        check(MonitorIntelligence.Diagnose("database", "apply",
                "success", "mismatch=2").RootCause !=
                "verified_success",
            "mon0707 intelligence: mismatch=2 not verified_success");
    }

    // Diagnostic export particles: a bare hostname (no scheme, no
    // slash) in target/stage passed the charset whitelist verbatim,
    // leaking the endpoint host the export promises never to carry.
    private static void DiagnosticBareHost(Action<bool, string> check)
    {
        var rows = new List<JObject>
        {
            new JObject
            {
                ["event"] = "provider_call_start",
                ["traceId"] = "0123456789abcdef",
                ["target"] = "api.example-provider.com",
                ["stage"] = "internal.corp.local",
                ["sheet"] = "Sheet1",
                ["property"] = "fitToPagesWide"
            },
            new JObject
            {
                ["event"] = "database_stage",
                ["traceId"] = "0123456789abcdef",
                ["stage"] = "2/5",
                ["sheet"] = "Data"
            }
        };
        JObject report = DiagnosticReport.Analyze(rows);
        string text = report.ToString();
        check(!text.Contains("api.example-provider.com") &&
                !text.Contains("internal.corp.local"),
            "mon0707 diagnostic: bare hostnames not exported");
        check(text.Contains("Sheet1") && text.Contains("2/5"),
            "mon0707 diagnostic: sheet/stage fraction still exported");
    }

    // Forked AsyncLocal branch of a completed trace: SetProvider
    // mutated the closed state and events attached after
    // request_complete. Orphan terminals were counted in the
    // journal but surfaced nowhere in the bug file.
    private static void JournalForkAndOrphan(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            RuntimeDiagnosticJournal.BeginRequest(
                "Excel", false, 10, 0, false);
            string trace = RuntimeDiagnosticJournal.CurrentTraceId;
            RuntimeDiagnosticJournal.SetProvider("custom", "model-a");
            using (var go = new ManualResetEventSlim(false))
            {
                Task branch = Task.Run(() =>
                {
                    go.Wait();
                    RuntimeDiagnosticJournal.SetProvider(
                        "custom", "model-b-late");
                    RuntimeDiagnosticJournal.Event(
                        "tool_execute_start", "cell_value",
                        "start", null, null, null);
                });
                RuntimeDiagnosticJournal.CompleteRequest(
                    "success", 1, 0, true);
                go.Set();
                branch.Wait();
            }
            // Orphan terminal: no open trace in this flow.
            RuntimeDiagnosticJournal.CompleteRequest(
                "success", 1, 0, true);
            BugMonitor.RecordStructured("error", "test",
                "orphan_probe", "failed", "orphan probe",
                null, 0, null, "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            JObject doc = ReadDoc(dir);
            bool lateProvider = false, lateTool = false;
            bool terminalSeen = false;
            foreach (JObject ev in (JArray)doc["events"])
            {
                string text = ev.ToString();
                if (text.Contains("model-b-late")) lateProvider = true;
                if ((string)ev["operation"] ==
                        "tool_execute_start" &&
                    (string)ev["traceId"] == trace)
                    lateTool = true;
                if ((string)ev["operation"] ==
                        "request_complete" &&
                    (string)ev["traceId"] == trace)
                    terminalSeen = true;
            }
            check(terminalSeen,
                "mon0707 journal: terminal recorded for trace");
            check(!lateProvider,
                "mon0707 journal: fork SetProvider after terminal " +
                "does not mutate closed trace");
            check(!lateTool,
                "mon0707 journal: fork event after terminal not " +
                "attached to closed trace");
            var byReason = doc["droppedByReason"] as JObject;
            check(byReason != null &&
                    byReason["orphan_terminal"] != null &&
                    (long)byReason["orphan_terminal"] >= 1,
                "mon0707 journal: orphan terminal count in bug file");
        }
        finally { Cleanup(dir); }
    }

    private static JObject DualEv(string id, string ts)
    {
        return new JObject
        {
            ["id"] = id, ["sessionId"] = "0123456789abcdef",
            ["seq"] = 1, ["tsUtc"] = ts, ["severity"] = "error",
            ["category"] = "test", ["operation"] = "probe_op",
            ["status"] = "failed", ["outcome"] = "failure",
            ["fingerprint"] = "fp-" + id, ["host"] = "Excel",
            ["traceId"] = "no-trace"
        };
    }

    private static void DualRedactor(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            // Torn tail in a ROTATED segment: same torn append,
            // verdict must not flip to permanent disagreement
            // just because rotation moved it to .1.
            var rec = DualEv("d-1", "2026-12-22T00:00:00.000Z");
            File.WriteAllText(Path.Combine(dir,
                "omnix-bugs-second.jsonl.1"),
                rec.ToString(Newtonsoft.Json.Formatting.None) +
                "\n{\"id\":\"d-2\",\"tsUtc\":\"2026-");
            File.WriteAllText(Path.Combine(dir,
                "omnix-bugs-second.jsonl"), "");
            JObject dual = DualMonitor.CompareAndExport(
                new JArray { rec.DeepClone() });
            JObject cmp = (JObject)dual["comparison"];
            check(BugMonitor.SafeLong(
                      cmp["malformedSecondLines"], -1) == 0 &&
                  BugMonitor.SafeLong(
                      dual["incompleteTailLines"], -1) == 1,
                "mon0707 dual: rotated torn tail is incomplete, " +
                "not malformed");

            // Transient only-second must not mask invalid
            // dualSeq / malformed primary evidence.
            var badSeq = DualEv("d-3", "2026-12-22T00:00:00.000Z");
            badSeq["dualSeq"] = 0;
            var inflight = DualEv("d-4",
                DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"));
            File.WriteAllLines(Path.Combine(dir,
                "omnix-bugs-second.jsonl"), new[]
                {
                    badSeq.ToString(
                        Newtonsoft.Json.Formatting.None),
                    inflight.ToString(
                        Newtonsoft.Json.Formatting.None)
                });
            try { File.Delete(Path.Combine(dir,
                "omnix-bugs-second.jsonl.1")); } catch { }
            dual = DualMonitor.CompareAndExport(
                new JArray { badSeq.DeepClone() });
            cmp = (JObject)dual["comparison"];
            check(cmp["transientOnlySecondCount"] == null &&
                  (bool)cmp["disagreement"],
                "mon0707 dual: transient does not mask invalid seq");
        }
        finally { Cleanup(dir); }

        // Export: email/userinfo before bare-host patterns.
        string mail = LogRedactor.RedactForExport(
            "mail ali.hekmati@example.com end");
        check(!mail.Contains("ali.hekmati"),
            "mon0707 redact: email local part not exported");
        string login = LogRedactor.RedactForExport(
            "login ali:hunter2secret@example.com/v1");
        check(!login.Contains("hunter2secret") &&
                !login.Contains("ali:"),
            "mon0707 redact: userinfo password not exported");
        // Bearer token with colon/percent: whole token eaten.
        string bearer = LogRedactor.Redact(
            "Bearer 123456789:" + "AAEAbCd1234EfGh5678IjKlMnOpQrStUvWx");
        check(!bearer.Contains("AAEAbCd1234"),
            "mon0707 redact: bearer colon token whole");
        string bearerPct = LogRedactor.Redact(
            "Bearer AbCd1234%2FEfGh5678IjKlMnOp");
        check(!bearerPct.Contains("EfGh5678IjKl"),
            "mon0707 redact: bearer percent token whole");

        // Known-secret variants: partial encoding, hex entity,
        // uppercase unicode escape, split+case+RTL mark,
        // dash grouping, whitespace substitution.
        LogRedactor.ClearKnownSecretsForTests();
        try
        {
            LogRedactor.RegisterKnownSecret("sk-AbCd_EfGh12345678");
            foreach (string sample in new[]
            {
                "x sk%2DAbCd_EfGh12345678 y",
                "x sk&#x2D;AbCd_EfGh12345678 y",
                "x sk\\u002DAbCd\\u005FEfGh12345678 y"
            })
                check(!LogRedactor.Redact(sample)
                        .Contains("AbCd_EfGh"),
                    "mon0707 redact: encoded variant " + sample);
            LogRedactor.RegisterKnownSecret("AbCd1234EfGh5678");
            foreach (string sample in new[]
            {
                "ABCD1234\nEFGH5678",
                "AbCd-1234-EfGh-5678",
                "AbCd1234\u200EEfGh5678"
            })
                check(!LogRedactor.Redact(sample)
                        .Contains("EfGh5678") &&
                      !LogRedactor.Redact(sample)
                        .Contains("EFGH5678"),
                    "mon0707 redact: split variant");
            LogRedactor.RegisterKnownSecret(
                "my secret phrase 42");
            check(!LogRedactor.Redact(
                    "my\tsecret\nphrase  42")
                    .Contains("secret"),
                "mon0707 redact: whitespace-substituted secret");
            LogRedactor.RegisterKnownSecret("AbCd1234");
            check(!LogRedactor.Redact("ABCD1234")
                    .Contains("ABCD1234"),
                "mon0707 redact: short digit secret case-flip");
        }
        finally { LogRedactor.ClearKnownSecretsForTests(); }
        // Aggregate overflow bucket collided with a real
        // check literally named "other_omitted" (mon1337:
        // bucket identity stable, real check escapes to _real).
        var findings9 = new JArray();
        for (int i = 0; i < 254; i++)
            findings9.Add(new JObject
            {
                ["checkId"] = "a" + i.ToString("000"),
                ["category"] = "c", ["severity"] = "info",
                ["evidence"] = new JObject()
            });
        for (int i = 0; i < 5; i++)
            findings9.Add(new JObject
            {
                ["checkId"] = "other_omitted",
                ["category"] = "c", ["severity"] = "info",
                ["evidence"] = new JObject()
            });
        findings9.Add(new JObject
        {
            ["checkId"] = "yyy", ["category"] = "c",
            ["severity"] = "info",
            ["evidence"] = new JObject()
        });
        for (int i = 0; i < 7; i++)
            findings9.Add(new JObject
            {
                ["checkId"] = "zzz", ["category"] = "c",
                ["severity"] = "info",
                ["evidence"] = new JObject()
            });
        JObject byCheck9 = (JObject)BugMonitorAudit
            .AuditAggregates(findings9)["byCheck"];
        check(BugMonitor.SafeInt(byCheck9["other_omitted"], -1)
                == 7 &&
              BugMonitor.SafeInt(
                  byCheck9["other_omitted_real"], -1) == 5,
            "mon0707: aggregate bucket keeps real other_omitted");

    }
}
