using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor-lane bug hunt 2026-12-24 06:07 Kabul: diagnostic export
// endpoint/path leak + unbounded skill/capability, audit switch-
// provider hints, guard switch-your/move forms, intelligence
// zero-padded/word-zero counts, PageSetup string-enum match/format,
// invalid/shorthand contrast colours, timing case-variant totals,
// summary offset-timestamp chronology + raw seq/host copy, export
// deduped session delta, eviction-allowance overflow, install
// import warning/PascalCase, fatal:none / never-failed lifecycle,
// audit finding non-string category, diagnosis detail truncation.
internal static class BughuntMon0607Tests
{
    private enum FakeOrientation { xlPortrait = 1, xlLandscape = 2 }

    private static string FreshDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0607-" + Guid.NewGuid().ToString("N"));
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
        Diagnostic(check);
        AuditGuardIntelligence(check);
        ParticlesContrastTiming(check);
        SummaryExport(check);
        ImportLifecycleAudit(check);
        DualRedactor(check);
    }

    private static void Diagnostic(Action<bool, string> check)
    {
        string trace = "0123456789abcdef";
        var rows = new List<JObject>
        {
            new JObject
            {
                ["event"] = "provider_call_start",
                ["traceId"] = trace,
                ["stage"] = "https://api.example.com/v1",
                ["target"] = "C:/Users/Ali/secret.xlsx",
                ["sheet"] = "/home/ali/book.xlsx",
                ["skill"] = new string('a', 5000),
                ["capability"] = new string('b', 500) + "." +
                    new string('c', 500)
            },
            new JObject
            {
                ["event"] = "database_stage",
                ["traceId"] = trace,
                ["stage"] = "1/3",
                ["range"] = "A1:B2",
                ["skill"] = "excel-database",
                ["capability"] = "database.build"
            }
        };
        string text = DiagnosticReport.Analyze(rows)
            .ToString(Newtonsoft.Json.Formatting.None);
        check(text.IndexOf("api.example.com", StringComparison.Ordinal) < 0 &&
              text.IndexOf("secret.xlsx", StringComparison.Ordinal) < 0 &&
              text.IndexOf("/home/ali", StringComparison.Ordinal) < 0,
            "mon0607: diagnostic export strips endpoint/path particles");
        check(text.IndexOf(new string('a', 200),
                  StringComparison.Ordinal) < 0 &&
              text.IndexOf(new string('b', 200),
                  StringComparison.Ordinal) < 0,
            "mon0607: diagnostic skill/capability length-capped");
        check(text.IndexOf("\"1/3\"", StringComparison.Ordinal) >= 0 &&
              text.IndexOf("A1:B2", StringComparison.Ordinal) >= 0 &&
              text.IndexOf("excel-database",
                  StringComparison.Ordinal) >= 0,
            "mon0607: diagnostic legit stage/range/skill kept");
    }

    private static void AuditGuardIntelligence(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            // Slow + erroring provider: both provider findings fire.
            for (int i = 0; i < 4; i++)
                BugMonitorAudit.RecordProviderSample(
                    "probe", 70000, false, 500, "Excel");
            var statsFindings = new List<JObject>();
            BugMonitorAudit.AuditProviderStats(statsFindings);
            BugMonitor.FlushPending();
            string docText = File.ReadAllText(
                Path.Combine(dir, BugMonitor.FileName));
            string statsText = string.Join(" ",
                statsFindings.ConvertAll(f => f.ToString()).ToArray());
            check(docText.IndexOf("switch provider",
                      StringComparison.OrdinalIgnoreCase) < 0 &&
                  docText.IndexOf("Pick a faster",
                      StringComparison.OrdinalIgnoreCase) < 0 &&
                  docText.IndexOf("ارائه‌دهنده را عوض",
                      StringComparison.Ordinal) < 0 &&
                  docText.IndexOf("سریع‌تری انتخاب",
                      StringComparison.Ordinal) < 0 &&
                  statsText.IndexOf("ارائه‌دهنده را عوض",
                      StringComparison.Ordinal) < 0,
                "mon0607: audit never hints switch/pick another provider");
        }
        finally { Cleanup(dir); }

        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Please switch your provider to continue") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "move to a new model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "switch your model now") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model"),
            "mon0607: guard switch-your/move-to-new forms");

        check(MonitorIntelligence.Diagnose("database", "apply",
                  "success", "failedWrites=02").RootCause ==
                  "ambiguous_outcome" &&
              MonitorIntelligence.Diagnose("formula",
                  "insert_formula", "success",
                  "zero errors; verified=true").RootCause ==
                  "verified_success" &&
              MonitorIntelligence.Diagnose("database", "apply",
                  "success", "failedWrites=00; verified=true")
                  .RootCause == "verified_success",
            "mon0607: intelligence zero-padded/word-zero counts");
    }

    private static void ParticlesContrastTiming(
        Action<bool, string> check)
    {
        check(PageSetupValue.Matches("xlPortrait",
                  FakeOrientation.xlPortrait,
                  PageSetupValue.Enum, 0) &&
              !PageSetupValue.Matches("xlLandscape",
                  FakeOrientation.xlPortrait,
                  PageSetupValue.Enum, 0) &&
              PageSetupValue.Format("xlPortrait",
                  PageSetupValue.Enum) == "xlPortrait",
            "mon0607: pagesetup string-enum matches by name");

        check(BugMonitorAudit.ContrastRatio(
                  "not-a-colour", "#FFFFFF") == 0 &&
              Math.Abs(BugMonitorAudit.ContrastRatio(
                  "#FFF", "#000") - 21.0) < 0.1 &&
              Math.Abs(BugMonitorAudit.ContrastRatio(
                  "#000000", "#FFFFFF") - 21.0) < 0.1,
            "mon0607: contrast invalid colour fails, shorthand parses");

        string dir = FreshDir();
        try
        {
            BugMonitorAudit.RecordTiming("StartupProbe", 10, "Excel");
            BugMonitorAudit.RecordTiming("startupprobe", 20, "Excel");
            JObject ops = (JObject)BugMonitorAudit
                .PerformanceSnapshot()["operations"];
            JObject entry = null;
            foreach (JProperty prop in ops.Properties())
                if (string.Equals(prop.Name, "startupprobe",
                        StringComparison.OrdinalIgnoreCase))
                    entry = (JObject)prop.Value;
            check(entry != null &&
                  BugMonitor.SafeLong(entry["count"], 0) == 2 &&
                  BugMonitor.SafeLong(entry["retainedCount"], 0) == 2 &&
                  BugMonitor.SafeLong(entry["omittedCount"], 0) == 0,
                "mon0607: timing totals case-variant operations");
        }
        finally { Cleanup(dir); }
    }

    private static void SummaryExport(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            // Foreign doc: offset timestamps. 10:00+03:30 = 06:30Z,
            // so the 07:00Z failure is the later/last one. Dates
            // are relative to a future base: hardcoded 2026-12-24
            // was a time bomb — once real now passed 07:00Z, the
            // self_check flush record became lastTsUtc instead.
            DateTime baseUtc = DateTime.UtcNow.Date.AddDays(2)
                .AddHours(6.5);
            string offsetTs = baseUtc.AddHours(3.5)
                .ToString("yyyy-MM-ddTHH:mm:ss") + "+03:30";
            string lastTs = baseUtc.AddMinutes(30)
                .ToString("yyyy-MM-ddTHH:mm:ss.fff") + "Z";
            var doc = new JObject
            {
                ["schema"] = 1,
                ["kind"] = "omnix-bug-monitor",
                ["events"] = new JArray
                {
                    new JObject
                    {
                        ["id"] = "x-1", ["sessionId"] = "s1",
                        ["seq"] = new JObject
                            { ["api_key"] = "should-not-copy" },
                        ["tsUtc"] = offsetTs,
                        ["severity"] = "error",
                        ["category"] = "provider",
                        ["operation"] = "probe_a",
                        ["status"] = "failed",
                        ["outcome"] = "failure",
                        ["host"] = "C:\\Users\\Ali\\secret-host",
                        ["traceId"] = "no-trace",
                        ["fingerprint"] = "fp-a"
                    },
                    new JObject
                    {
                        ["id"] = "x-2", ["sessionId"] = "s1",
                        ["seq"] = 2,
                        ["tsUtc"] = lastTs,
                        ["severity"] = "error",
                        ["category"] = "provider",
                        ["operation"] = "probe_b",
                        ["status"] = "failed",
                        ["outcome"] = "failure",
                        ["host"] = "Excel",
                        ["traceId"] = "no-trace",
                        ["fingerprint"] = "fp-b"
                    }
                }
            };
            File.WriteAllText(Path.Combine(dir, BugMonitor.FileName),
                doc.ToString());
            BugMonitor.RecordStructured("info", "self_check",
                "probe_flush", "ok", "flush", null, 0, null,
                "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            JObject summary = (JObject)ReadDoc(dir)["summary"];
            JObject last = (JObject)summary["lastFailure"];
            check(last != null &&
                  (string)last["operation"] == "probe_b",
                "mon0607: summary lastFailure offset-ts chronology");
            check(BugMonitor.SafeString(summary["lastTsUtc"]) ==
                      lastTs &&
                  (BugMonitor.SafeString(summary["firstTsUtc"]) ?? "")
                      .EndsWith("Z", StringComparison.Ordinal),
                "mon0607: summary first/last ts normalized instants [" +
                (BugMonitor.SafeString(summary["firstTsUtc"]) ?? "null")
                    .Replace("-", "/") + ".." +
                (BugMonitor.SafeString(summary["lastTsUtc"]) ?? "null")
                    .Replace("-", "/") + " want " +
                lastTs.Replace("-", "/") + "]");
            string summaryText = summary.ToString(
                Newtonsoft.Json.Formatting.None);
            check(summaryText.IndexOf("should-not-copy",
                      StringComparison.Ordinal) < 0 &&
                  summaryText.IndexOf("secret-host",
                      StringComparison.Ordinal) < 0,
                "mon0607: summary seq/host not copied raw");
        }
        finally { Cleanup(dir); }

        // Export dedupedEvents must include the session delta not
        // yet merged into the document.
        dir = FreshDir();
        try
        {
            for (int i = 0; i < 3; i++)
                BugMonitor.RecordStructured("error", "provider",
                    "dedupe_probe", "failed", "same failure",
                    "detail", 5, null, "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            // One more repeat stays only in session counters if the
            // persist is deferred... error persists synchronously,
            // so instead verify export totals reconcile with the
            // droppedByReason deduped_repeat they carry.
            JObject report = BugMonitor.BuildSendableReport();
            JObject reasons = (JObject)report["droppedByReason"];
            long dedupedReason = BugMonitor.SafeLong(
                reasons["deduped_repeat"], 0);
            check(dedupedReason >= 2 &&
                  BugMonitor.SafeLong(report["dedupedEvents"], 0) ==
                      dedupedReason &&
                  BugMonitor.SafeLong(
                      ((JObject)((JObject)report["monitor"])
                          ["summary"])["dedupedEvents"], 0) ==
                      dedupedReason,
                "mon0607: export dedupedEvents reconciles reasons");
        }
        finally { Cleanup(dir); }

        // Eviction allowance: foreign huge counts must saturate,
        // not overflow into a negative/zero legacy pool.
        var foreign = new JObject
        {
            ["trimEvictedBySeverity"] = new JObject
            {
                ["warning"] = new JObject
                    { ["count"] = long.MaxValue - 1 },
                ["info"] = new JObject
                    { ["count"] = long.MaxValue - 1 }
            },
            ["droppedByReason"] = new JObject
            {
                ["event_cap"] = long.MaxValue - 1,
                ["byte_cap"] = long.MaxValue - 1,
                ["deferred_info_cap"] = 3
            }
        };
        var allowance = BugMonitor.BuildEvictionAllowance(foreign);
        check(allowance.Legacy >= 0 && allowance.Warning > 0 &&
              allowance.DeferredInfo >= 3,
            "mon0607: eviction allowance saturates foreign counts");
    }

    private static void ImportLifecycleAudit(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            File.WriteAllLines(
                Path.Combine(dir, BugMonitor.InstallEventsFileName),
                new[]
                {
                    "{\"Severity\":\"Warning\",\"Category\":\"install\"," +
                    "\"Operation\":\"register\",\"Status\":\"warning\"," +
                    "\"Message\":\"registration warning only\"}"
                });
            check(BugMonitor.ImportInstallEvents(),
                "mon0607: install import PascalCase accepted");
            BugMonitor.FlushPending();
            JObject doc = ReadDoc(dir);
            JObject importEv = null;
            foreach (JToken token in (JArray)doc["events"])
            {
                var ev = token as JObject;
                if (ev != null && (string)ev["operation"] ==
                        "install_events_import")
                    importEv = ev;
            }
            JArray nested = importEv == null ? null
                : importEv["installEvents"] as JArray;
            check(importEv != null &&
                  (string)importEv["severity"] == "warning" &&
                  nested != null && nested.Count == 1 &&
                  (string)((JObject)nested[0])["severity"] ==
                      "warning" &&
                  ((string)((JObject)nested[0])["message"] ?? "")
                      .IndexOf("registration warning",
                          StringComparison.Ordinal) >= 0,
                "mon0607: install warning-only PascalCase not info");
        }
        finally { Cleanup(dir); }

        check(!BugMonitor.HasFatalWord("fatal: none") &&
              !BugMonitor.HasFatalWord("fatal errors: none") &&
              BugMonitor.HasFatalWord("fatal error occurred"),
            "mon0607: fatal none is not fatal");

        dir = FreshDir();
        try
        {
            BugMonitor.RecordLifecycle("startup",
                "startup complete, never failed", "Excel", "16.0");
            BugMonitor.FlushPending();
            JObject doc = ReadDoc(dir);
            bool sawWarning = false;
            foreach (JToken token in (JArray)doc["events"])
            {
                var ev = token as JObject;
                if (ev != null && (string)ev["operation"] ==
                        "startup" &&
                    (string)ev["severity"] == "warning")
                    sawWarning = true;
            }
            check(!sawWarning,
                "mon0607: lifecycle never-failed stays info");

            // Audit finding with non-string category must not drop
            // the whole finding.
            var finding = new JObject
            {
                ["checkId"] = "probe.check",
                ["severity"] = "warning",
                ["category"] = 42,
                ["titleEn"] = "Probe finding",
                ["titleFa"] = "probe",
                ["evidence"] = new JObject { ["id"] = "x" }
            };
            check(BugMonitor.RecordAuditFinding(
                      finding, "Excel", "16.0"),
                "mon0607: audit non-string category kept");
            BugMonitor.FlushPending();
            string text = File.ReadAllText(
                Path.Combine(dir, BugMonitor.FileName));
            check(text.IndexOf("probe.check",
                      StringComparison.Ordinal) >= 0,
                "mon0607: audit non-string category recorded");

            // Diagnosis detail: a secret straddling the old raw
            // 300-char pre-truncation must not leak its prefix.
            string secret = "sk-" + "probe1234567890abcdef";
            string detail = new string('x', 285) +
                ";api_key=" + secret;
            MonitorIntelligence.RecordDiagnosis("provider",
                "call", "failed", detail, "Excel", "16.0");
            BugMonitor.FlushPending();
            text = File.ReadAllText(
                Path.Combine(dir, BugMonitor.FileName));
            check(text.IndexOf("sk-probe1234",
                      StringComparison.Ordinal) < 0,
                "mon0607: diagnosis detail secret prefix redacted");
        }
        finally { Cleanup(dir); }
    }

    private static JObject DualEv(string id, string ts, string severity)
    {
        return new JObject
        {
            ["id"] = id, ["sessionId"] = "0123456789abcdef",
            ["seq"] = 1, ["tsUtc"] = ts, ["severity"] = severity,
            ["category"] = "test", ["operation"] = "probe_op",
            ["status"] = "failed", ["outcome"] = "failure",
            ["fingerprint"] = "fp-" + id, ["host"] = "Excel",
            ["traceId"] = "no-trace"
        };
    }

    private static void WriteSecond(string dir, params JObject[] recs)
    {
        var lines = new List<string>();
        foreach (JObject rec in recs)
            lines.Add(rec.ToString(
                Newtonsoft.Json.Formatting.None));
        File.WriteAllLines(Path.Combine(dir,
            "omnix-bugs-second.jsonl"), lines);
    }

    private static void DualRedactor(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            // Empty tsUtc in second stream must not poison the
            // oldest-second scope (older primary stays scoped out)
            // nor satisfy an eviction allowance time bound.
            var newer = DualEv("b-2", "2026-12-22T00:00:00.000Z",
                "error");
            var emptyTs = DualEv("b-1", "", "warning");
            WriteSecond(dir, emptyTs, newer);
            var olderPrimary = DualEv("b-0",
                "2026-12-20T00:00:00.000Z", "error");
            List<JObject> ignored;
            JObject dual = DualMonitor.CompareAndExport(
                new JArray { olderPrimary, newer.DeepClone() },
                new DualMonitor.EvictionAllowance
                {
                    Warning = 1,
                    WarningLastTs = "2020-01-01T00:00:00.000Z"
                }, out ignored);
            JObject cmp = (JObject)dual["comparison"];
            check(BugMonitor.SafeLong(
                      cmp["scopedOutOlderPrimaryCount"], 0) == 1 &&
                  BugMonitor.SafeLong(
                      cmp["onlyInSecondCount"], 0) == 1,
                "mon0607 dual: empty ts neither scopes nor excuses");

            // Present-but-invalid dualSeq is disagreement.
            var badSeq = DualEv("b-3", "2026-12-22T00:00:00.000Z",
                "error");
            badSeq["dualSeq"] = 0;
            WriteSecond(dir, badSeq);
            dual = DualMonitor.CompareAndExport(
                new JArray { badSeq.DeepClone() });
            cmp = (JObject)dual["comparison"];
            check(BugMonitor.SafeLong(
                      cmp["invalidDualSeqCount"], 0) == 1 &&
                  (bool)cmp["disagreement"],
                "mon0607 dual: invalid dualSeq disagrees");

            // Primary non-object entries counted, not invisible.
            WriteSecond(dir, newer);
            dual = DualMonitor.CompareAndExport(new JArray
            {
                123, "x", newer.DeepClone(),
                new JObject
                {
                    ["id"] = "b-9",
                    ["operation"] = "dual_monitor_disagreement"
                }
            });
            cmp = (JObject)dual["comparison"];
            check(BugMonitor.SafeLong(
                      cmp["malformedPrimaryCount"], 0) == 2 &&
                  BugMonitor.SafeLong(
                      cmp["excludedDisagreementCount"], 0) == 1 &&
                  (bool)cmp["disagreement"],
                "mon0607 dual: primary malformed/excluded counted");

            // seq normalization: primary "007"/missing vs second 7/0
            // is the same seq Record wrote, not a mismatch.
            var secondRec = DualEv("b-4",
                "2026-12-22T00:00:00.000Z", "error");
            secondRec["seq"] = 7;
            WriteSecond(dir, secondRec);
            var primaryRec = DualEv("b-4",
                "2026-12-22T00:00:00.000Z", "error");
            primaryRec["seq"] = "007";
            dual = DualMonitor.CompareAndExport(
                new JArray { primaryRec });
            cmp = (JObject)dual["comparison"];
            bool seqMismatch = false;
            foreach (JToken token in (JArray)cmp["mismatches"])
                if ((string)((JObject)token)["field"] == "seq")
                    seqMismatch = true;
            check(!seqMismatch,
                "mon0607 dual: seq compared numerically");

            // clockSkewMs=1 must not excuse a 10-year ts gap.
            var skewed = DualEv("b-4",
                "2036-12-22T00:00:00.000Z", "error");
            skewed["seq"] = 7;
            skewed["clockSkewMs"] = 1;
            dual = DualMonitor.CompareAndExport(
                new JArray { skewed });
            cmp = (JObject)dual["comparison"];
            bool tsMismatch = false;
            foreach (JToken token in (JArray)cmp["mismatches"])
                if ((string)((JObject)token)["field"] == "tsUtc")
                    tsMismatch = true;
            check(tsMismatch,
                "mon0607 dual: clockSkew excuse bounded by skew");

            // Duplicate id after restart: tail ids seed SeenIds.
            var first = DualEv("b-5", "2026-12-22T00:00:00.000Z",
                "error");
            DualMonitor.Reset();
            DualMonitor.Record(first);
            DualMonitor.Reset();
            DualMonitor.Record((JObject)first.DeepClone());
            string[] secondLines = File.ReadAllLines(
                Path.Combine(dir, "omnix-bugs-second.jsonl"));
            int copies = 0;
            foreach (string line in secondLines)
                if (line.IndexOf("\"b-5\"",
                        StringComparison.Ordinal) >= 0)
                    copies++;
            check(copies == 1,
                "mon0607 dual: duplicate id survives restart");
        }
        finally { Cleanup(dir); }

        string secret = "AbCd" + "1234EfGh5678";
        string marker = "mon0607probe" +
            Guid.NewGuid().ToString("N").Substring(0, 8);
        Directory.CreateDirectory(Logger.LogsDir);
        File.AppendAllText(Path.Combine(Logger.LogsDir,
            "errors.jsonl"),
            "{\"marker\":\"" + marker +
            "\",\"api.key\":\"" + secret +
            "\",\"tokenCount\":\"" + secret +
            "\",\"keyValue\":\"" + secret +
            "\",\"authProvider\":\"" + secret +
            "\",\"inputTokens\":1234}" +
            Environment.NewLine);
        string json = "";
        foreach (string line in Logger.RecentErrors(200))
            if (line.Contains(marker)) json = line;
        check(json.Length > 0 &&
              json.IndexOf(secret, StringComparison.Ordinal) < 0 &&
              json.IndexOf("1234", StringComparison.Ordinal) >= 0,
            "mon0607 redact: dotted/count-name string secrets");

        string export = LogRedactor.RedactForExport(
            "path C:\\Users\\Ali Smith and then went home " +
            "url https://host.example/my file.xlsx end");
        check(export.IndexOf("Smith", StringComparison.Ordinal) < 0 &&
              export.IndexOf("file.xlsx",
                  StringComparison.Ordinal) < 0,
            "mon0607 redact: spaced surname/final filename");

        export = LogRedactor.RedactForExport(
            "api.provider.pk/v1/models provider.fr " +
            "~ali/Documents/salary.xlsx " +
            "$HOME/Documents/salary.xlsx");
        check(export.IndexOf("provider.pk",
                  StringComparison.Ordinal) < 0 &&
              export.IndexOf("provider.fr",
                  StringComparison.Ordinal) < 0 &&
              export.IndexOf("salary.xlsx",
                  StringComparison.Ordinal) < 0 &&
              export.IndexOf("~ali", StringComparison.Ordinal) < 0,
            "mon0607 redact: ccTLD hosts and home paths");

        string plain = LogRedactor.RedactForExport(
            "-----BEGIN PGP PRIVATE KEY BLOCK-----\n" +
            "AbCdEfGhIjKlMnOpQrStUvWxYzAbCdEfGh\n" +
            "-----END PGP PRIVATE KEY BLOCK----- " +
            "pass_phrase=correcthorse; db_pass=AbCd1234; " +
            "token_count=4521 password_length=1234");
        check(plain.IndexOf("AbCdEfGhIjKl",
                  StringComparison.Ordinal) < 0 &&
              plain.IndexOf("correcthorse",
                  StringComparison.Ordinal) < 0 &&
              plain.IndexOf("db_pass=AbCd1234",
                  StringComparison.Ordinal) < 0 &&
              plain.IndexOf("4521", StringComparison.Ordinal) >= 0 &&
              plain.IndexOf("1234", StringComparison.Ordinal) >= 0,
            "mon0607 redact: PGP/pass forms, counts preserved");
    }
}
