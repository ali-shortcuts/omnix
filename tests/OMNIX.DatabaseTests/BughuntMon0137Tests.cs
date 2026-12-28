using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor-lane bug hunt 2026-12-24 01:37 Kabul: dual-monitor hash
// chain canonicalization + multi-process/torn-tail/comparator
// blind spots, export session identity, host/category inference,
// pre-managed oversized, recoveries, dropped totals, info dedupe,
// self-check honesty, fingerprint discriminators, log-tail
// generations, installer import meta, lifecycle negation,
// aggregate inners, audit fingerprint volatility, foreign doc,
// activity guard variants, logger inner/line/JSON, journal
// terminal exactly-once.
internal static class BughuntMon0137Tests
{
    private static string FreshDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0137-" + Guid.NewGuid().ToString("N"));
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

    private static JObject ReadDoc(string dir)
    {
        return JObject.Parse(File.ReadAllText(
            Path.Combine(dir, BugMonitor.FileName)));
    }

    private static List<JObject> Events(string dir)
    {
        var list = new List<JObject>();
        foreach (JToken token in (JArray)ReadDoc(dir)["events"])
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
        DualChain(check);
        DualComparatorBlindSpots(check);
        DualTornTail(check);
        ExportIdentity(check);
        HostCategory(check);
        PreManagedOversized(check);
        RecoveriesPrune(check);
        InfoDedupe(check);
        SelfCheckDual(check);
        Fingerprints(check);
        LogTailGenerations(check);
        ImportMeta(check);
        LifecycleNegation(check);
        AggregateInners(check);
        AuditFingerprint(check);
        ForeignDocument(check);
        ActivityGuardVariants(check);
        LoggerParticles(check);
        JournalTerminal(check);
        DroppedTotalByteTrim(check);
        HunterGroups(check);
    }

    private static void HunterGroups(Action<bool, string> check)
    {
        // Redaction leaks (hunter C1/C2/C3/C5).
        string export = LogRedactor.RedactForExport(
            "\"C:\\Users\\Ali Smith\\Documents\\salary-2026.xlsx\"");
        check(!export.Contains("Smith") &&
                !export.Contains("salary"),
            "mon0137 redact: quoted space path leaks neither surname nor document");
        string local = LogRedactor.Redact(
            "postgres://ali:" + "s3cret!42@10.0.0.5:5432/app");
        check(!local.Contains("s3cret"),
            "mon0137 redact: non-HTTP URI credentials redacted");
        string digest = LogRedactor.Redact(
            "Authorization: Digest username=\"ali\", " +
            "response=\"0123456789abcdef0123456789abcdef\"");
        check(!digest.Contains("0123456789abcdef"),
            "mon0137 redact: Digest response redacted whole");
        check(!LogRedactor.Redact(
                "\"password\":\"my secret phrase")
                .Contains("secret phrase"),
            "mon0137 redact: unterminated quoted password redacted");
        check(!LogRedactor.Redact(
                "'password':'don\\'t tell anyone'")
                .Contains("tell anyone"),
            "mon0137 redact: escaped-quote password redacted whole");
        check(!LogRedactor.Redact("api_key2=AbCd1234EfGh5678")
                .Contains("AbCd1234") &&
              !LogRedactor.Redact("session=AbCd1234EfGh5678")
                .Contains("AbCd1234") &&
              !LogRedactor.Redact("passcode=AbCd1234EfGh5678")
                .Contains("AbCd1234") &&
              !LogRedactor.Redact(
                "123456789:" + "AAEabcDEF1234567890abcDEF1234567890")
                .Contains("AAEabcDEF") &&
              !LogRedactor.Redact(
                "rk" + "_live_51H7exampleAbCd1234EfGh")
                .Contains("51H7example"),
            "mon0137 redact: api_key2/session/passcode/telegram/rk_live caught");
        LogRedactor.RegisterKnownSecret("sk-" + "AbCd1234EfGh5678");
        check(!LogRedactor.Redact("sk&#45;AbCd1234EfGh5678")
                .Contains("AbCd1234") &&
              !LogRedactor.Redact("sk-AbCd1234\n    EfGh5678")
                .Contains("EfGh5678"),
            "mon0137 redact: registered secret html-entity + indented wrap caught");
        LogRedactor.ClearKnownSecretsForTests();

        // MonitorIntelligence (hunter C6).
        check(MonitorIntelligence.Diagnose("tool", "write",
                "success", "verified=false;successfulWrites=0")
                .RootCause == "ambiguous_outcome",
            "mon0137 intelligence: verified=false success is ambiguous");
        check(MonitorIntelligence.Diagnose("formula",
                "insert_formula", "success",
                "verified=true;errorCode=none")
                .RootCause == "verified_success",
            "mon0137 intelligence: errorCode=none success stays success");
        check(MonitorIntelligence.Diagnose("provider",
                "provider_call", "failed", "http=500;length=42")
                .RootCause != "model_text_no_write",
            "mon0137 intelligence: bare length is not finish_length");
        check(MonitorIntelligence.Diagnose("formula",
                "insert_formula", "timeout",
                "provider timeout;sheet=Data")
                .RootCause == "provider_slow_or_silent",
            "mon0137 intelligence: timeout beats formula noun");

        // PageSetup (hunter C9).
        check(!PageSetupValue.Matches(
                "Sheet1!$A$1:$B$2,Sheet1!$D$1:$E$2",
                "Sheet1!$X$1:$Y$2,Sheet1!$D$1:$E$2",
                PageSetupValue.Range, 0),
            "mon0137 pagesetup: multi-area first area compared");
        check(!PageSetupValue.Matches(85, true,
                PageSetupValue.Zoom, 0) &&
              PageSetupValue.Matches(false, false,
                PageSetupValue.Zoom, 0) &&
              PageSetupValue.Matches(85, 85,
                PageSetupValue.Zoom, 0),
            "mon0137 pagesetup: Zoom exact percent, false is fit");

        string dir = FreshDir();
        try
        {
            // Severity/host fingerprint (hunter A2).
            BugMonitor.RecordStructured("warning", "test",
                "sev_probe", "failed", "same particle", null, 0,
                null, "Excel", "16.0", null, true);
            BugMonitor.RecordStructured("fatal", "test",
                "sev_probe", "failed", "same particle", null, 0,
                null, "Word", "16.0", null, true);
            BugMonitor.FlushPending();
            check(ByOperation(dir, "sev_probe").Count == 2,
                "mon0137 fingerprint: severity+host discriminate repeats");

            // Summary nested secret redacted on disk (hunter A8).
            var seeded = ReadDoc(dir);
            ((JArray)seeded["events"]).Add(new JObject
            {
                ["id"] = "seed-secret-1",
                ["seq"] = 999,
                ["sessionId"] = "seed",
                ["traceId"] = "no-trace",
                ["tsUtc"] = "2026-12-24T00:00:00.000Z",
                ["severity"] = "error",
                ["category"] = "seed",
                ["operation"] = "seed_secret",
                ["status"] = "failed",
                ["summary"] = "seeded",
                ["message"] = "seeded",
                ["durationMs"] = 0,
                ["host"] = "Excel",
                ["fingerprint"] = "fp-seed-secret",
                ["repeatCount"] = 1,
                ["evidence"] = new JObject
                {
                    ["apiKey"] = "seeded-secret-value-123"
                }
            });
            File.WriteAllText(Path.Combine(dir, BugMonitor.FileName),
                seeded.ToString());
            BugMonitor.OverrideLogsDir = dir;
            BugMonitor.RecordStructured("error", "test",
                "after_seed", "failed", "after seed", null, 0,
                null, "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            string disk = File.ReadAllText(
                Path.Combine(dir, BugMonitor.FileName));
            var summary = ReadDoc(dir)["summary"] as JObject;
            check(summary != null &&
                    !summary.ToString()
                        .Contains("seeded-secret-value-123"),
                "mon0137 summary: nested evidence secret redacted on disk");

            // Export recomputes stale summary (hunter A5).
            var stale = ReadDoc(dir);
            stale["summary"] = new JObject
            {
                ["eventCount"] = 424242
            };
            File.WriteAllText(Path.Combine(dir, BugMonitor.FileName),
                stale.ToString());
            BugMonitor.OverrideLogsDir = dir;
            JObject report = BugMonitor.BuildSendableReport();
            long exportedCount = (long)report["monitor"]
                ["summary"]["eventCount"];
            check(exportedCount != 424242 && exportedCount > 0,
                "mon0137 export: stale summary recomputed from events");
        }
        finally { Cleanup(dir); }
    }

    private static void DualChain(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            for (int i = 0; i < 3; i++)
                BugMonitor.RecordStructured("error", "test",
                    "dual_chain_" + i, "failed",
                    "dual chain failure " + i, null, 0, null,
                    "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            JObject report = BugMonitor.BuildSendableReport();
            var comparison = report["dualMonitor"]["comparison"]
                as JObject;
            check(comparison != null &&
                    (long)comparison["hashChainBreaks"] == 0,
                "mon0137 dual: hash chain verifies across records (Date-token canonical)");
            check(comparison != null &&
                    !(bool)comparison["disagreement"],
                "mon0137 dual: agreeing streams report no disagreement");
            check((string)report["monitor"]["events"][0]["sessionId"] ==
                    BugMonitor.CurrentSessionId,
                "mon0137 export: monitor sessionId preserved, not redacted");
        }
        finally { Cleanup(dir); }
    }

    private static void DualComparatorBlindSpots(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            BugMonitor.RecordStructured("error", "test",
                "dual_blind", "failed", "blind spot failure",
                null, 0, null, "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            string second = Path.Combine(dir, DualMonitor.FileName);
            // Malformed line + duplicate record: counted before,
            // but disagreement stayed false.
            string firstLine = File.ReadAllLines(second)[0];
            File.AppendAllText(second,
                "not-json{{{" + Environment.NewLine +
                firstLine + Environment.NewLine);
            JObject report = BugMonitor.BuildSendableReport();
            var comparison = report["dualMonitor"]["comparison"]
                as JObject;
            check(comparison != null &&
                    (long)comparison["malformedSecondLines"] >= 1 &&
                    (long)comparison["duplicateSecondCount"] >= 1 &&
                    (bool)comparison["disagreement"],
                "mon0137 dual: malformed+duplicate second lines are disagreement");
            check(report["dualMonitor"]["windowTruncated"] != null &&
                    report["dualMonitor"]["seenIdClearsThisSession"] != null,
                "mon0137 dual: window/seen-clear evidence exported");
        }
        finally { Cleanup(dir); }
    }

    private static void DualTornTail(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            BugMonitor.RecordStructured("error", "test",
                "dual_torn_a", "failed", "torn a", null, 0, null,
                "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            string second = Path.Combine(dir, DualMonitor.FileName);
            // Crash mid-append: partial line, no newline. Reset
            // simulates a fresh process adopting the tail.
            File.AppendAllText(second, "{\"dualSeq\":99,\"id\":\"par");
            BugMonitor.OverrideLogsDir = dir;
            BugMonitor.RecordStructured("error", "test",
                "dual_torn_b", "failed", "torn b", null, 0, null,
                "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            string[] lines = File.ReadAllLines(second);
            bool lastParses = false;
            long lastSeq = 0;
            try
            {
                var last = JObject.Parse(lines[lines.Length - 1]);
                lastParses = (string)last["operation"] ==
                    "dual_torn_b";
                lastSeq = (long)last["dualSeq"];
            }
            catch { }
            check(lastParses && lastSeq == 2,
                "mon0137 dual: torn tail terminated, seq continues from last parseable");
            JObject report = BugMonitor.BuildSendableReport();
            var comparison = report["dualMonitor"]["comparison"]
                as JObject;
            check(comparison != null &&
                    (long)comparison["hashChainBreaks"] == 0,
                "mon0137 dual: chain intact after torn-tail recovery");
        }
        finally { Cleanup(dir); }
    }

    private static void ExportIdentity(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            // Foreign session id shape stays redacted; count-shaped
            // token fields survive as diagnostics.
            File.WriteAllText(Path.Combine(dir,
                BugMonitor.PreManagedEvidenceFileName),
                "{\"kind\":\"omnix-pre-managed-evidence\"," +
                "\"outcome\":\"ok\",\"sessionId\":\"web-session-secret-value\"," +
                "\"tokenCount\":\"12345\"}");
            JObject report = BugMonitor.BuildSendableReport();
            var evidence = report["preManagedEvidence"] as JObject;
            check(evidence != null &&
                    (string)evidence["sessionId"] == "<redacted>" &&
                    (string)evidence["tokenCount"] == "12345",
                "mon0137 export: foreign sessionId redacted, tokenCount kept");
        }
        finally { Cleanup(dir); }
    }

    private static void HostCategory(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            Logger.HostName = "";
            BugMonitor.RecordError("ToolExecutor",
                "password keyword excellent failure",
                new InvalidOperationException("boom"), "", "");
            BugMonitor.FlushPending();
            var events = Events(dir);
            JObject ev = events.Find(
                e => (string)e["operation"] == "ToolExecutor");
            check(ev != null && (string)ev["category"] == "tool",
                "mon0137 category: camelCase ToolExecutor is tool, not general");
            check(ev != null && (string)ev["host"] != "Word" &&
                    (string)ev["host"] != "Excel",
                "mon0137 host: password/excellent do not stamp Word/Excel");
            Logger.HostName = "Excel";
        }
        finally { Cleanup(dir); }
    }

    private static void PreManagedOversized(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            File.WriteAllText(Path.Combine(dir,
                BugMonitor.PreManagedEvidenceFileName),
                new string('x', 300 * 1024));
            JObject evidence = BugMonitor.ReadPreManagedEvidence();
            check(evidence != null &&
                    (bool)evidence["present"] &&
                    (bool)evidence["oversized"],
                "mon0137 pre-managed: oversized is present+oversized, not absent");
            check(BugMonitor.ImportPreManagedEvidence(),
                "mon0137 pre-managed: oversized import records evidence");
            BugMonitor.FlushPending();
            var imported = ByOperation(dir, "pre_managed_evidence");
            check(imported.Count == 1 &&
                    (string)imported[0]["severity"] == "warning",
                "mon0137 pre-managed: oversized import is a warning particle");
        }
        finally { Cleanup(dir); }
    }

    private static void RecoveriesPrune(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            var recoveries = new JArray();
            for (int i = 0; i < 200; i++)
                recoveries.Add(new JObject
                {
                    ["reason"] = "corrupt_recovery",
                    ["backupFile"] = new string('b', 400) + i,
                    ["originalBytes"] = 123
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
                ["recoveries"] = recoveries,
                ["events"] = new JArray()
            };
            File.WriteAllText(Path.Combine(dir, BugMonitor.FileName),
                doc.ToString());
            BugMonitor.RecordStructured("error", "test",
                "recoveries_prune", "failed", "prune probe",
                null, 0, null, "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            JObject after = ReadDoc(dir);
            check(after["recoveries"] is JArray &&
                    ((JArray)after["recoveries"]).Count == 200,
                "mon0137 recoveries: known field not pruned as oversized bloat");
        }
        finally { Cleanup(dir); }
    }

    private static void InfoDedupe(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            for (int i = 0; i < 50; i++)
                BugMonitor.RecordStructured("info", "ui", "ui_log",
                    "recorded", "same milestone", null, 0, null,
                    "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            var events = ByOperation(dir, "ui_log");
            check(events.Count == 1 &&
                    (long)events[0]["repeatCount"] == 50,
                "mon0137 info dedupe: 50 identical info coalesce with repeatCount");
            JObject doc = ReadDoc(dir);
            check((long)doc["dedupedEvents"] >= 49,
                "mon0137 info dedupe: dedupedEvents counts coalesced repeats");
        }
        finally { Cleanup(dir); }
    }

    private static void SelfCheckDual(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            BugMonitor.RecordStructured("error", "test",
                "selfcheck_dual", "failed", "selfcheck probe",
                null, 0, null, "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            File.AppendAllText(
                Path.Combine(dir, DualMonitor.FileName),
                "garbage{{{" + Environment.NewLine);
            JObject checks = BugMonitor.SelfCheck(null);
            check((bool)checks["dualMonitorDisagreement"] &&
                    !(bool)checks["ok"],
                "mon0137 self-check: dual disagreement makes ok=false");
        }
        finally { Cleanup(dir); }
    }

    private static void Fingerprints(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            BugMonitor.RecordRich("error", "provider", "rich_probe",
                "failed", "same summary", null, "Excel", "16.0",
                null, "chatText", "hello", 5, false,
                "prov", "model-a", null, null);
            BugMonitor.RecordRich("error", "provider", "rich_probe",
                "failed", "same summary", null, "Excel", "16.0",
                null, "chatText", "hello", 5, false,
                "prov", "model-b", null, null);
            BugMonitor.RecordRich("error", "provider", "rich_unknown",
                "failed", "unknown field", null, "Excel", "16.0",
                null, "mysteryField", "hello", 5, false,
                "prov", "model-a", null, null);
            BugMonitor.RecordError("probe", "same failure",
                new InvalidOperationException("first cause"),
                "Excel", "16.0");
            BugMonitor.RecordError("probe", "same failure",
                new InvalidOperationException("second cause"),
                "Excel", "16.0");
            BugMonitor.FlushPending();
            check(ByOperation(dir, "rich_probe").Count == 2,
                "mon0137 fingerprint: model discriminates rich repeats");
            var unknown = ByOperation(dir, "rich_unknown");
            check(unknown.Count == 1 &&
                    (string)unknown[0]["textFieldDropped"] ==
                        "mysteryField",
                "mon0137 rich: unknown textField drop is marked");
            check(ByOperation(dir, "probe").Count == 2,
                "mon0137 fingerprint: exception message discriminates repeats");
        }
        finally { Cleanup(dir); }
    }

    private static void LogTailGenerations(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "ui-debug.log.2"),
                "rotated-ui-marker-0137" + Environment.NewLine);
            File.WriteAllText(Path.Combine(dir, "ui-debug.log"),
                new string('a', 1000) + Environment.NewLine);
            JObject report = BugMonitor.BuildSendableReport();
            string tail = report["logTails"]["ui"].ToString();
            check(tail.Contains("rotated-ui-marker-0137"),
                "mon0137 export: log tail includes rotated generations");
            bool falseTruncated = false;
            foreach (JToken item in (JArray)report["exportIncomplete"])
            {
                var entry = item as JObject;
                if (entry != null &&
                    (string)entry["section"] == "logTails.ui" &&
                    (long)(entry["truncatedLines"] ?? 0) > 0)
                    falseTruncated = true;
            }
            check(!falseTruncated,
                "mon0137 export: exactly-1000-char line not counted truncated");
        }
        finally { Cleanup(dir); }
    }

    private static void ImportMeta(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            File.WriteAllLines(
                Path.Combine(dir, BugMonitor.InstallEventsFileName),
                new[]
                {
                    "{\"severity\":\"error\",\"category\":\"install\"," +
                    "\"operation\":\"setup\",\"status\":\"failed\"," +
                    "\"summary\":\"setup failed\"}",
                    "not json at all"
                });
            check(BugMonitor.ImportInstallEvents(),
                "mon0137 import: installer events import");
            BugMonitor.FlushPending();
            var imported = ByOperation(dir, "install_events_import");
            check(imported.Count == 1 &&
                    ((string)imported[0]["summary"])
                        .Contains("malformed=1"),
                "mon0137 import: malformed installer lines counted in summary");
        }
        finally { Cleanup(dir); }
    }

    private static void LifecycleNegation(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            BugMonitor.RecordLifecycle("startup",
                "startup complete 0 failed non-fatal warnings",
                "Excel", "16.0");
            BugMonitor.FlushPending();
            var events = ByOperation(dir, "startup");
            check(events.Count >= 1 &&
                    (string)events[0]["severity"] == "info",
                "mon0137 lifecycle: 0 failed / non-fatal is info");
        }
        finally { Cleanup(dir); }
    }

    private static void AggregateInners(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            var aggregate = new AggregateException("outer",
                new InvalidOperationException("inner-one"),
                new ArgumentException("inner-two"));
            BugMonitor.RecordError("aggregate_probe", "agg failed",
                aggregate, "Excel", "16.0");
            BugMonitor.FlushPending();
            var events = ByOperation(dir, "aggregate_probe");
            var inners = events.Count == 1
                ? events[0]["innerExceptions"] as JArray : null;
            check(inners != null && inners.Count == 2,
                "mon0137 aggregate: all inner exceptions recorded");
        }
        finally { Cleanup(dir); }
    }

    private static void AuditFingerprint(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            for (int i = 0; i < 2; i++)
            {
                var finding = new JObject
                {
                    ["checkId"] = "slow_pane_open",
                    ["severity"] = "warning",
                    ["category"] = "performance",
                    ["titleEn"] = "Pane open slow",
                    ["evidence"] = new JObject
                    {
                        ["elapsedMs"] = 3000 + i * 500,
                        ["host"] = "Excel"
                    }
                };
                BugMonitor.RecordAuditFinding(finding,
                    "Excel", "16.0");
            }
            BugMonitor.FlushPending();
            var events = Events(dir).FindAll(
                e => (string)e["checkId"] == "slow_pane_open");
            check(events.Count == 1 &&
                    (long)events[0]["repeatCount"] == 2,
                "mon0137 audit: volatile elapsedMs does not defeat dedupe");
        }
        finally { Cleanup(dir); }
    }

    private static void ForeignDocument(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, BugMonitor.FileName),
                "{\"schema\":1,\"kind\":\"someone-elses-file\"," +
                "\"events\":[]}");
            BugMonitor.RecordStructured("error", "test",
                "foreign_doc", "failed", "foreign probe", null, 0,
                null, "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            bool backup = Directory.GetFiles(dir,
                BugMonitor.FileName + ".corrupt-*").Length > 0;
            check(backup &&
                    ByOperation(dir, "foreign_doc").Count == 1 &&
                    (string)ReadDoc(dir)["kind"] ==
                        "omnix-bug-monitor",
                "mon0137 doc: foreign kind quarantined, not adopted");
        }
        finally { Cleanup(dir); }
    }

    private static void ActivityGuardVariants(
        Action<bool, string> check)
    {
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                "switch  to another model?") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                "use a different provider") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                "مدل دیگری را امتحان کنید") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                "Waiting for model"),
            "mon0137 guard: switch variants fa+en caught");
        check(ActivityMonitorGuard.IsFullTimeStamp("۱۶:۳۷:۰۵") &&
              !ActivityMonitorGuard.IsFullTimeStamp("۱۶"),
            "mon0137 guard: Persian-digit HH:mm:ss legal, hour-only not");
        check(ActivityMonitorGuard.HeaderViolation(
                "Waiting for model", "Waiting for model",
                "Stopping", false) == "header_stale_while_idle",
            "mon0137 guard: stale waiting header while idle caught");
        check(ActivityMonitorGuard.HeaderViolation(
                "\u200fWaiting for model", "Waiting for model",
                "Stopping", true) == "",
            "mon0137 guard: bidi mark in header not a false violation");
    }

    private static void LoggerParticles(Action<bool, string> check)
    {
        string stream = "mon0137-" +
            Guid.NewGuid().ToString("N").Substring(0, 8);
        try
        {
            Logger.Write(stream, "first line\n2026-01-01 forged");
            string path = Path.Combine(Logger.LogsDir,
                stream + ".log");
            string[] lines = File.ReadAllLines(path);
            check(lines.Length == 1 &&
                    lines[0].Contains("\\n2026-01-01 forged"),
                "mon0137 logger: embedded newline cannot forge log lines");
            try { File.Delete(path); } catch { }

            var sb = new StringBuilder();
            sb.Append("{\"seq\":987654321,\"event\":\"rich_probe\",")
                .Append("\"traceId\":\"abcdef0123456789\",\"text\":\"");
            for (int i = 0; i < 3000; i++)
                sb.Append("mail user").Append(i)
                    .Append("@example.com ");
            sb.Append("\"}");
            Logger.RuntimeEventJson(sb.ToString());
            string eventsPath = Path.Combine(Logger.LogsDir,
                "runtime-events.jsonl");
            string marker = null;
            foreach (string line in File.ReadAllLines(eventsPath))
                if (line.Contains("987654321")) marker = line;
            bool parses = false;
            try
            {
                var parsed = JObject.Parse(marker ?? "");
                parses = (bool)parsed["truncated"] &&
                    (string)parsed["event"] == "rich_probe";
            }
            catch { }
            check(parses,
                "mon0137 logger: redaction-expanded JSON becomes valid identity marker");
        }
        catch (Exception ex)
        {
            check(false, "mon0137 logger particles threw: " +
                ex.GetType().Name);
        }
    }

    private static void JournalTerminal(Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            RuntimeDiagnosticJournal.BeginRequest(
                "Excel", false, 10, 0, false);
            RuntimeDiagnosticJournal.CompleteRequest(
                "success", 0, 0, true);
            RuntimeDiagnosticJournal.CompleteRequest(
                "success", 0, 0, true);
            RuntimeDiagnosticJournal.BeginRequest(
                "Excel", false, 10, 0, false);
            RuntimeDiagnosticJournal.BeginRequest(
                "Excel", false, 10, 0, false);
            RuntimeDiagnosticJournal.AbandonRequest(
                "cancelled", null);
            BugMonitor.FlushPending();
            check(ByOperation(dir, "request_complete").Count == 1,
                "mon0137 journal: duplicate terminal suppressed exactly-once");
            var aborts = ByOperation(dir, "request_abort");
            check(aborts.Exists(e =>
                    (string)e["status"] ==
                        "superseded_by_new_request"),
                "mon0137 journal: overwritten open trace gets abandon terminal");
            var starts = ByOperation(dir, "request_start");
            check(starts.Count == 3,
                "mon0137 journal: request starts recorded");
            var completes = ByOperation(dir, "request_complete");
            // Merge resolution: cross-reference is the
            // structured journalSeq field (detail token
            // broke journal/mirror detail equality,
            // mon2137d26); either form carries it.
            check(completes.Count == 1 &&
                    (((string)completes[0]["detail"] ?? "")
                        .Contains("journalSeq=") ||
                     completes[0]["journalSeq"] != null),
                "mon0137 journal: bug event carries journalSeq cross-reference");
        }
        finally { Cleanup(dir); }
    }

    private static void DroppedTotalByteTrim(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            var events = new JArray();
            string filler = new string('f', 9000);
            for (int i = 0; i < 2000; i++)
                events.Add(new JObject
                {
                    ["id"] = "seed-" + i,
                    ["seq"] = i + 1,
                    ["sessionId"] = "seed",
                    ["traceId"] = "no-trace",
                    ["tsUtc"] = "2026-12-24T00:00:00.000Z",
                    ["tsLocal"] = "2026-12-24T00:00:00.000Z",
                    ["severity"] = "info",
                    ["category"] = "seed",
                    ["operation"] = "seed_op",
                    ["status"] = "recorded",
                    ["summary"] = filler,
                    ["message"] = filler,
                    ["durationMs"] = 0,
                    ["host"] = "Excel",
                    ["officeVersion"] = "16.0",
                    ["fingerprint"] = "fp-" + i,
                    ["repeatCount"] = 1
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
                ["events"] = events
            };
            File.WriteAllText(Path.Combine(dir, BugMonitor.FileName),
                doc.ToString());
            BugMonitor.RecordStructured("error", "test",
                "byte_trim_probe", "failed", "byte trim probe",
                null, 0, null, "Excel", "16.0", null, true);
            BugMonitor.FlushPending();
            JObject after = ReadDoc(dir);
            long reasonSum = 0;
            foreach (JProperty prop in
                ((JObject)after["droppedByReason"]).Properties())
                reasonSum += (long)prop.Value;
            check(reasonSum > 0 &&
                    (long)after["droppedTotal"] == reasonSum,
                "mon0137 dropped: droppedTotal reconciles after byte-cap trim");
        }
        finally { Cleanup(dir); }
    }
}
