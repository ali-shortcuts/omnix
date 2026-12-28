using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;
using OMNIX.Core.Ui;

// Monitor lane 2026-12-25 13:37. Backlog from 12:37 (numeric
// bucket fold verified deliberate, pinned in mon0907) + fresh
// hunt: secret reconstruction, sibling-name last-wins, dual
// disagreement past the 900-char detail cut, reassurance
// timeouts, overflow write counts, terminal-before-start.
internal static class BughuntMon1337Tests
{
    private static string FreshDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1337-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        BugMonitor.OverrideLogsDir = dir;
        BugMonitor.CurrentTraceId = null;
        Logger.HostName = "Excel";
        Logger.OfficeVersion = "16.0";
        return dir;
    }

    private static JObject Doc()
    {
        BugMonitor.FlushPending();
        return JObject.Parse(File.ReadAllText(BugMonitor.BugFilePath));
    }

    private static List<JObject> Events(JObject doc, string operation)
    {
        var found = new List<JObject>();
        foreach (JToken token in (JArray)doc["events"])
        {
            var ev = token as JObject;
            if (ev != null &&
                BugMonitor.SafeString(ev["operation"]) == operation)
                found.Add(ev);
        }
        return found;
    }

    // Replace the stored events with legacy-shaped ones, then
    // record a trigger so the summary regenerates over them.
    private static JObject LegacySummary(JArray legacyEvents)
    {
        FreshDir();
        BugMonitor.RecordEvent("info", "general", "seed_probe",
            "seed", null, "Excel", "16.0", null, true);
        BugMonitor.FlushPending();
        JObject doc = JObject.Parse(
            File.ReadAllText(BugMonitor.BugFilePath));
        doc["events"] = legacyEvents;
        File.WriteAllText(BugMonitor.BugFilePath, doc.ToString());
        BugMonitor.RecordEvent("info", "general", "regen_probe",
            "regen", null, "Excel", "16.0", null, true);
        return (JObject)Doc()["summary"];
    }

    private static JObject LegacyPhase(string id, string sessionId,
        long durationMs, string detail)
    {
        var ev = new JObject
        {
            ["id"] = id, ["seq"] = 1, ["traceId"] = "no-trace",
            ["tsUtc"] = "2026-12-25T00:00:00.000Z",
            ["severity"] = "info", ["category"] = "provider",
            ["operation"] = "request_phase",
            ["status"] = "heartbeat", ["summary"] = "phase",
            ["durationMs"] = durationMs, ["host"] = "Excel",
            ["detail"] = detail, ["repeatCount"] = 1
        };
        if (sessionId != null) ev["sessionId"] = sessionId;
        return ev;
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. p95 low-sample: nearest-rank p95 is the maximum for
        // n<20, so one outlier in 3 samples fired "usually slow".
        FreshDir();
        BugMonitorAudit.ResetForTests();
        BugMonitorAudit.RecordTiming("pane_open", 10, "Excel");
        BugMonitorAudit.RecordTiming("pane_open", 10, "Excel");
        BugMonitorAudit.RecordTiming("pane_open", 10000, "Excel");
        var findings1 = new List<JObject>();
        BugMonitorAudit.AuditTimingStats(findings1);
        check(findings1.Count == 0,
            "mon1337: single outlier is not p95 usually-slow");
        BugMonitorAudit.ResetForTests();
        BugMonitorAudit.RecordTiming("pane_open", 10, "Excel");
        BugMonitorAudit.RecordTiming("pane_open", 300, "Excel");
        BugMonitorAudit.RecordTiming("pane_open", 300, "Excel");
        var findings1b = new List<JObject>();
        BugMonitorAudit.AuditTimingStats(findings1b);
        check(findings1b.Count == 1,
            "mon1337 guard: repeated slow samples still p95 finding");
        BugMonitorAudit.ResetForTests();

        // 2. Duplicate journal terminal: after the first terminal
        // restored Current=null, a second Complete/Abandon emitted
        // a no-trace terminal into both monitors.
        string dir2 = FreshDir();
        string loggerDir2 = Path.Combine(Path.GetTempPath(),
            "omnix-mon1337-logger-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(loggerDir2, "logs"));
        string oldBase = Logger.OverrideBaseDir;
        try
        {
            Logger.OverrideBaseDir = loggerDir2;
            RuntimeDiagnosticJournal.BeginRequest(
                "Excel", false, 10, 0, false);
            RuntimeDiagnosticJournal.CompleteRequest(
                RuntimeDiagnosticJournal.CurrentTraceId, "success", 0, 0, true);
            RuntimeDiagnosticJournal.CompleteRequest(
                RuntimeDiagnosticJournal.CurrentTraceId, "success", 0, 0, true);
            RuntimeDiagnosticJournal.AbandonRequest(
                RuntimeDiagnosticJournal.CurrentTraceId, "cancelled", null);
            string journal2 = File.ReadAllText(Path.Combine(
                loggerDir2, "logs", "runtime-events.jsonl"));
            int terminals = 0;
            foreach (string line in journal2.Split('\n'))
                if (line.Contains("\"event\":\"request_complete\"") ||
                    line.Contains("\"event\":\"request_abort\""))
                    terminals++;
            check(terminals == 1,
                "mon1337: duplicate terminal emits nothing");
            JObject doc2 = Doc();
            check(Events(doc2, "request_complete").Count +
                  Events(doc2, "request_abort").Count == 1,
                "mon1337: bug doc holds exactly one terminal");

            // 3. why/truncated detail particles never promoted:
            // distinct why merged, truncatedEvents read 0, export
            // dropped both even when structured.
            FreshDir();
            RuntimeDiagnosticJournal.Event("request_phase", null,
                "no_valid_answer", 100, null,
                "provider=groq;why=provider_error");
            RuntimeDiagnosticJournal.Event("request_phase", null,
                "no_valid_answer", 100, null,
                "provider=groq;why=empty_reply");
            RuntimeDiagnosticJournal.Event("test_models", null,
                "completed", 50, null,
                "provider=groq;truncated=True");
            JObject doc3 = Doc();
            List<JObject> nva = Events(doc3, "request_phase");
            bool whyKept = nva.Count == 2;
            foreach (JObject e in nva)
                if (string.IsNullOrEmpty(
                        BugMonitor.SafeString(
                            e["whyNoValidAnswer"])))
                    whyKept = false;
            check(whyKept,
                "mon1337: why particle structured, distinct why distinct");
            check(BugMonitor.SafeInt(
                      doc3["summary"]["truncatedEvents"], -1) == 1,
                "mon1337: detail truncated=True counts in summary");
            var analyzed3 = DiagnosticReport.Analyze(new[]
            {
                new JObject
                {
                    ["event"] = "request_phase",
                    ["traceId"] = "0123456789abcdef",
                    ["status"] = "no_valid_answer",
                    ["whyNoValidAnswer"] = "provider_error",
                    ["truncated"] = true, ["originalChars"] = 5000,
                    ["recordedChars"] = 900
                }
            });
            string timeline3 = analyzed3.ToString();
            check(timeline3.Contains("provider_error") &&
                  timeline3.Contains("\"truncated\": true"),
                "mon1337: export keeps why/truncated particles");

            // 4. errorCode not critical: provider_timeout with
            // TIMEOUT was warning/outcome=failure but critical=
            // false in journal, bug doc and summary.
            FreshDir();
            RuntimeDiagnosticJournal.Event("provider_timeout", null,
                "first_token_90s", 90000,
                OMNIX.Core.Errors.ErrorCode.TIMEOUT, "provider=groq");
            JObject doc4 = Doc();
            List<JObject> timeouts = Events(doc4, "provider_timeout");
            check(timeouts.Count == 1 &&
                  BugMonitor.SafeBool(timeouts[0]["critical"]) &&
                  BugMonitor.SafeString(
                      timeouts[0]["errorCode"]) == "TIMEOUT",
                "mon1337: errorCode event is critical with structured code");
            check(BugMonitor.SafeInt(
                      doc4["summary"]["criticalEvents"], -1) >= 1,
                "mon1337: summary counts errorCode event critical");

            // 5. Sheet double-decode in Collect: Clean ran in
            // Collect and again in Analyze, so a real sheet named
            // _enc_Sales_s2026 displayed as "Sales 2026".
            string loggerDir5 = Path.Combine(Path.GetTempPath(),
                "omnix-mon1337-collect-" +
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(
                Path.Combine(loggerDir5, "logs"));
            File.WriteAllText(Path.Combine(loggerDir5, "logs",
                "runtime-events.jsonl"),
                "{\"event\":\"page_setup\",\"traceId\":" +
                "\"0123456789abcdef\",\"status\":\"apply_failed\"," +
                "\"sheet\":\"_enc___enc__Sales__s2026\"}\n" +
                "{\"event\":\"page_setup\",\"traceId\":" +
                "\"0123456789abcdef\",\"status\":\"apply_failed\"," +
                "\"sheet\":\"_enc_Sales_s2026\"}\n");
            Logger.OverrideBaseDir = loggerDir5;
            string collect5 = DiagnosticReport.Collect().ToString();
            check(collect5.Contains("_enc_Sales_s2026") &&
                  collect5.Contains("Sales 2026"),
                "mon1337: Collect decodes sheet exactly once");
            try { Directory.Delete(loggerDir5, true); } catch { }

            // 6. Cloudflare @cf/ model: '@' stripped/dropped by
            // every monitor token charset.
            FreshDir();
            RuntimeDiagnosticJournal.BeginRequest(
                "Excel", false, 10, 0, false);
            RuntimeDiagnosticJournal.SetProvider(
                "cloudflare", "@cf/openai/gpt-oss-120b");
            RuntimeDiagnosticJournal.CompleteRequest(
                RuntimeDiagnosticJournal.CurrentTraceId, "success", 0, 0, true);
            RuntimeDiagnosticJournal.Event("request_phase", null,
                "no_valid_answer", 10, null,
                "model=@cf/openai/gpt-oss-120b;why=empty_reply");
            JObject doc6 = Doc();
            bool modelKept = false;
            foreach (JToken t in (JArray)doc6["events"])
            {
                var e = t as JObject;
                if (e != null && BugMonitor.SafeString(e["model"]) ==
                        "@cf/openai/gpt-oss-120b")
                    modelKept = true;
            }
            check(modelKept,
                "mon1337: @cf/ model survives journal and bug doc");
            check(SettingsInput.SafeMonitorToken(
                      "@cf/openai/gpt-oss-120b") ==
                  "@cf/openai/gpt-oss-120b",
                "mon1337: SafeMonitorToken keeps @cf/ model");
            check(SettingsInput.SafeMonitorToken(
                      "user@example.com") == "<invalid>",
                "mon1337 guard: email-shaped token still invalid");
        }
        finally
        {
            Logger.OverrideBaseDir = oldBase;
            try { Directory.Delete(loggerDir2, true); } catch { }
        }

        // 7. Switch-provider guard wording gaps.
        string[] forbidden =
        {
            "Switch your provider?", "Switch the model",
            "Change your provider", "Provider switch required",
            "Switch to provider B", "switch: provider",
            "switch/provider", "Switch providers",
            "مدل را تغییر دهید", "تعويض مدل",
            "ارائه‌دهندهٔ دیگری"
        };
        bool allForbidden = true;
        foreach (string text in forbidden)
            if (!ActivityMonitorGuard.IsForbiddenSwitchText(text))
                allForbidden = false;
        check(allForbidden,
            "mon1337: switch guard catches reworded dialog text");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "The selected model stays and works") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Model settings saved"),
            "mon1337 guard: benign model text not forbidden");

        // 8. Dispatcher-gap category: ui_ prefix shadowed the
        // performance clause.
        check(RuntimeDiagnosticJournal.CategoryOf(
                  "ui_dispatcher_gap") == "performance" &&
              RuntimeDiagnosticJournal.CategoryOf(
                  "ui_click") == "ui",
            "mon1337: dispatcher gap is performance category");

        // 9. Legacy detail-only heartbeat triple-count.
        var legacy9 = new JArray
        {
            LegacyPhase("s1-1", "aaaaaaaaaaaaaaaa", 10000,
                "phase=provider_request_sent;phaseElapsedMs=10000;" +
                "waitingFor=provider_first_token"),
            LegacyPhase("s1-2", "aaaaaaaaaaaaaaaa", 20000,
                "phase=provider_request_sent;phaseElapsedMs=20000;" +
                "waitingFor=provider_first_token"),
            LegacyPhase("s1-3", "aaaaaaaaaaaaaaaa", 30000,
                "phase=provider_request_sent;phaseElapsedMs=30000;" +
                "waitingFor=provider_first_token"),
            LegacyPhase("s1-4", "aaaaaaaaaaaaaaaa", 0,
                "phase=first_token;previousPhase=" +
                "provider_request_sent;previousElapsedMs=30000;" +
                "waitingFor=provider_stream")
        };
        JObject sum9 = LegacySummary(legacy9);
        check(BugMonitor.SafeLong(
                  ((JObject)sum9["waitPhaseMs"])
                      ["provider_first_token"], -1) == 30000,
            "mon1337: legacy detail heartbeat wait counted once");
        check(BugMonitor.SafeLong(sum9["totalDurationMs"], -1)
                == 30000,
            "mon1337: legacy detail heartbeat duration delta");

        // 10. no_valid_answer group not closing: exiting a
        // waitingFor=none phase never closed its duration group.
        var legacy10 = new JArray
        {
            LegacyPhase("s2-1", "bbbbbbbbbbbbbbbb", 20000,
                "phase=no_valid_answer;phaseElapsedMs=20000;" +
                "waitingFor=none"),
            LegacyPhase("s2-2", "bbbbbbbbbbbbbbbb", 0,
                "phase=provider_request_sent;" +
                "previousPhase=no_valid_answer;" +
                "previousElapsedMs=25000;" +
                "waitingFor=provider_first_token"),
            LegacyPhase("s2-3", "bbbbbbbbbbbbbbbb", 30000,
                "phase=no_valid_answer;phaseElapsedMs=30000;" +
                "waitingFor=none")
        };
        // Structured phase/wait particles, as new writes carry.
        foreach (JToken t in legacy10)
        {
            var e = (JObject)t;
            string detail = (string)e["detail"];
            e["phase"] = RuntimeDiagnosticJournal
                .ExtractDetailToken(detail, "phase");
            long elapsed;
            if (long.TryParse(RuntimeDiagnosticJournal
                    .ExtractDetailToken(detail, "phaseElapsedMs"),
                    out elapsed))
                e["phaseElapsedMs"] = elapsed;
        }
        JObject sum10 = LegacySummary(legacy10);
        check(BugMonitor.SafeLong(sum10["totalDurationMs"], -1)
                == 50000,
            "mon1337: no_valid_answer exit closes duration group");

        // 11. Session-less heartbeat merge: no sessionId and
        // no-trace degenerated to one shared cumulative group.
        // Identity is recoverable from the id prefix.
        var legacy11 = new JArray
        {
            LegacyPhase("aaaa1111aaaa1111-1", null, 10000,
                "phase=provider_request_sent;phaseElapsedMs=10000;" +
                "waitingFor=provider_first_token"),
            LegacyPhase("bbbb2222bbbb2222-1", null, 20000,
                "phase=provider_request_sent;phaseElapsedMs=20000;" +
                "waitingFor=provider_first_token"),
            LegacyPhase("aaaa1111aaaa1111-2", null, 30000,
                "phase=provider_request_sent;phaseElapsedMs=30000;" +
                "waitingFor=provider_first_token"),
            LegacyPhase("bbbb2222bbbb2222-2", null, 40000,
                "phase=provider_request_sent;phaseElapsedMs=40000;" +
                "waitingFor=provider_first_token")
        };
        foreach (JToken t in legacy11)
        {
            var e = (JObject)t;
            e["phase"] = "provider_request_sent";
            e["phaseElapsedMs"] = e["durationMs"].DeepClone();
            e["waitingFor"] = "provider_first_token";
            e["waitMs"] = e["durationMs"].DeepClone();
        }
        JObject sum11 = LegacySummary(legacy11);
        check(BugMonitor.SafeLong(
                  ((JObject)sum11["waitPhaseMs"])
                      ["provider_first_token"], -1) == 70000,
            "mon1337: session-less waits keep id-prefix identity");

        // 12. SafeToken truncation merge: ids differing only past
        // the cap merged into one stats/token identity.
        FreshDir();
        BugMonitorAudit.ResetForTests();
        string providerA = new string('p', 48) + "alpha";
        string providerB = new string('p', 48) + "beta";
        BugMonitorAudit.RecordProviderSample(
            providerA, 10, true, 200, "Excel");
        BugMonitorAudit.RecordProviderSample(
            providerB, 10, false, 500, "Excel");
        JObject snapshot12 = BugMonitorAudit
            .PerformanceSnapshot();
        check(snapshot12 != null &&
              ((JObject)snapshot12["providers"]).Count == 2,
            "mon1337: long provider ids do not merge in stats");
        BugMonitorAudit.ResetForTests();
        check(BugMonitor.CleanToken(
                  new string('a', 80) + "x", 80) !=
              BugMonitor.CleanToken(
                  new string('a', 80) + "y", 80),
            "mon1337: CleanToken truncation keeps identity apart");
        check(BugMonitor.CleanToken("groq", 80) == "groq",
            "mon1337 guard: short clean token unchanged");

        // 13. Audit numeric-bucket identity: bucket name depended
        // on which real other_omitted* checks existed.
        var findings13 = new JArray();
        for (int i = 0; i < 254; i++)
            findings13.Add(new JObject
            {
                ["checkId"] = "a" + i.ToString("000"),
                ["category"] = "c", ["severity"] = "info",
                ["evidence"] = new JObject()
            });
        for (int i = 0; i < 5; i++)
            findings13.Add(new JObject
            {
                ["checkId"] = "other_omitted",
                ["category"] = "c", ["severity"] = "info",
                ["evidence"] = new JObject()
            });
        findings13.Add(new JObject
        {
            ["checkId"] = "yyy", ["category"] = "c",
            ["severity"] = "info", ["evidence"] = new JObject()
        });
        for (int i = 0; i < 7; i++)
            findings13.Add(new JObject
            {
                ["checkId"] = "zzz", ["category"] = "c",
                ["severity"] = "info", ["evidence"] = new JObject()
            });
        JObject byCheck13 = (JObject)BugMonitorAudit
            .AuditAggregates(findings13)["byCheck"];
        check(BugMonitor.SafeInt(byCheck13["other_omitted"], -1)
                == 7 &&
              BugMonitor.SafeInt(
                  byCheck13["other_omitted_real"], -1) == 5 &&
              byCheck13["other_omitted_2"] == null,
            "mon1337: audit bucket always other_omitted, real escaped");

        // 14. Registered secret reconstructed after redaction:
        // invisible joiners stripped AFTER the known-secret pass
        // reassembled the key verbatim.
        LogRedactor.ClearKnownSecretsForTests();
        string key14 = "Ab3dEf7hJk9mNp2qRs5tUv8wXy1zA4c6";
        LogRedactor.RegisterKnownSecret(key14);
        var joined = new StringBuilder();
        foreach (char c in key14)
        {
            if (joined.Length > 0) joined.Append('\u2060');
            joined.Append(c);
        }
        string redacted14 = LogRedactor.RedactForExport(
            "note " + joined + " end");
        check(!redacted14.Contains(key14),
            "mon1337: word-joiner split secret not reconstructed");
        var joined3 = new StringBuilder();
        foreach (char c in key14)
        {
            if (joined3.Length > 0) joined3.Append("\u200b\u200b\u200b");
            joined3.Append(c);
        }
        check(!LogRedactor.RedactForExport(joined3.ToString())
                .Contains(key14),
            "mon1337: triple-ZWSP split secret not reconstructed");
        LogRedactor.ClearKnownSecretsForTests();

        // 15. JSON sibling name/value last-wins.
        string json15 = LogRedactor.RedactJsonText(
            "{\"name\":\"api_key\",\"key\":\"theme\"," +
            "\"value\":\"plainsecret123\"}", true);
        check(!json15.Contains("plainsecret123"),
            "mon1337: any secret sibling name redacts value");
        FreshDir();
        BugMonitor.RecordAuditFinding(new JObject
        {
            ["checkId"] = "probe.sibling", ["severity"] = "warning",
            ["category"] = "security", ["titleEn"] = "probe",
            ["evidence"] = new JObject
            {
                ["name"] = "api_key", ["key"] = "theme",
                ["value"] = "plainsecret123"
            }
        }, "Excel", "16.0");
        string report15 = BugMonitor.BuildSendableReport()
            .ToString();
        check(!report15.Contains("plainsecret123"),
            "mon1337: bug-doc export sibling value redacted");

        // 16. Structured fields past char 900: journal had them,
        // bug doc (dual monitor) did not, disagreement unrecorded.
        FreshDir();
        RuntimeDiagnosticJournal.Event("request_phase", null,
            "heartbeat", 5000, null,
            "pad=" + new string('x', 950) +
            ";rootCause=disk_full;waitingFor=provider_first_token" +
            ";phaseElapsedMs=5000;phase=provider_request_sent");
        JObject doc16 = Doc();
        List<JObject> phases16 = Events(doc16, "request_phase");
        check(phases16.Count == 1 &&
              BugMonitor.SafeString(
                  phases16[0]["rootCause"]) == "disk_full" &&
              BugMonitor.SafeBool(
                  phases16[0]["detailTruncated"]),
            "mon1337: structured fields past 900 reach bug doc");

        // 17. Reassurance substrings masked real timeouts.
        check(RuntimeDiagnosticJournal.IsFailureStatus(
                  "failover_timeout") &&
              RuntimeDiagnosticJournal.IsFailureStatus(
                  "error_free_timeout") &&
              RuntimeDiagnosticJournal.IsFailureStatus(
                  "no_error_timeout") &&
              RuntimeDiagnosticJournal.IsFailureStatus(
                  "not_incomplete_timeout"),
            "mon1337: reassurance prefix does not mask timeout");
        check(!RuntimeDiagnosticJournal.IsFailureStatus(
                  "failover_recovered") &&
              !RuntimeDiagnosticJournal.IsFailureStatus(
                  "error_free"),
            "mon1337 guard: recovered/error_free stay non-failure");

        // 18. Overflow/fractional failedWrites and verified=false.
        // read as verified success.
        check(RuntimeDiagnosticJournal.OutcomeOf("success",
                  "verified=true;failedWrites=" +
                  "99999999999999999999999") == "ambiguous" &&
              RuntimeDiagnosticJournal.OutcomeOf("success",
                  "verified=true;failedWrites=3.0") ==
                  "ambiguous" &&
              RuntimeDiagnosticJournal.OutcomeOf("success",
                  "verified=false.") == "ambiguous" &&
              RuntimeDiagnosticJournal.OutcomeOf("success",
                  "verified=0;failedWrites=0") == "ambiguous",
            "mon1337: malformed write evidence never success");
        check(RuntimeDiagnosticJournal.OutcomeOf("success",
                  "verified=true;failedWrites=0") == "success",
            "mon1337 guard: clean verified success stays success");

        // 19. Diagnostic export: a terminal before the start
        // closed a request that had not begun.
        var analyzed19 = DiagnosticReport.Analyze(new[]
        {
            new JObject
            {
                ["event"] = "request_complete",
                ["traceId"] = "0123456789abcdef",
                ["status"] = "completed",
                ["tsUtc"] = "2026-12-25T00:00:00.000Z"
            },
            new JObject
            {
                ["event"] = "request_start",
                ["traceId"] = "0123456789abcdef",
                ["status"] = "start",
                ["tsUtc"] = "2026-12-25T00:01:00.000Z"
            }
        });
        check(BugMonitor.SafeInt(analyzed19["summary"]
                  ["request_without_terminal_event"], -1) == 1,
            "mon1337: terminal before start leaves start unmatched");
        var analyzed19b = DiagnosticReport.Analyze(new[]
        {
            new JObject
            {
                ["event"] = "request_start",
                ["traceId"] = "0123456789abcdef",
                ["status"] = "start",
                ["tsUtc"] = "2026-12-25T00:00:00.000Z"
            },
            new JObject
            {
                ["event"] = "request_complete",
                ["traceId"] = "0123456789abcdef",
                ["status"] = "completed",
                ["tsUtc"] = "2026-12-25T00:01:00.000Z"
            },
            new JObject
            {
                ["event"] = "request_start",
                ["traceId"] = "0123456789abcdef",
                ["status"] = "start",
                ["tsUtc"] = "2026-12-25T00:02:00.000Z"
            }
        });
        check(BugMonitor.SafeInt(analyzed19b["summary"]
                  ["request_without_terminal_event"], -1) == 1,
            "mon1337: second start after terminal unmatched");
    }
}
