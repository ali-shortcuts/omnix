using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Diagnostics;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

internal static class BugMonitorAuditTests
{
    private static bool Has(List<JObject> findings, string checkId)
    {
        foreach (JObject f in findings)
            if ((string)f["checkId"] == checkId) return true;
        return false;
    }

    public static void Run(Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-audit-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            BugMonitor.OverrideLogsDir = dir;
            BugMonitorAudit.ResetForTests();
            Logger.HostName = "Excel";
            Logger.OfficeVersion = "16.0";

            // Contrast math: black/white is 21:1, identical colours 1:1.
            check(Math.Abs(BugMonitorAudit.ContrastRatio("#000000", "#FFFFFF") - 21.0) < 0.1,
                "audit: contrast black/white 21:1");
            check(Math.Abs(BugMonitorAudit.ContrastRatio("#0F4C5C", "#0F4C5C") - 1.0) < 0.01,
                "audit: contrast identical 1:1");

            // Design audit on shipped palette: no error-severity colour bug.
            var design = new List<JObject>();
            BugMonitorAudit.AuditDesign(design);
            bool designError = false;
            foreach (JObject f in design)
                if ((string)f["severity"] == "error") designError = true;
            check(!designError, "audit: shipped palette has no contrast error");

            // Broken environment: disabled add-in, old Office, missing runtime.
            var badEnv = new EnvironmentInfo
            {
                CurrentHost = "Excel", OfficeVersionRaw = "14.0", OfficePlatform = "x86",
                WindowsBuild = 9600, ExcelInstalled = true, WordInstalled = true,
                DotNet48OrLater = false, VstoRuntimePresent = false
            };
            badEnv.AddinLoadBehavior["Excel"] = 0;
            var envFindings = new List<JObject>();
            BugMonitorAudit.AuditEnvironment(badEnv, envFindings);
            check(Has(envFindings, "registry.addin_disabled"), "audit: disabled add-in found");
            check(Has(envFindings, "registry.loadbehavior_missing"), "audit: missing host registration found");
            check(Has(envFindings, "env.office_too_old"), "audit: old Office found");
            check(Has(envFindings, "env.windows_too_old"), "audit: old Windows found");
            check(Has(envFindings, "env.dotnet48_missing"), "audit: missing .NET found");
            check(Has(envFindings, "env.vsto_runtime_missing"), "audit: missing VSTO found");
            bool hintsBilingual = true;
            foreach (JObject f in envFindings)
                if (string.IsNullOrEmpty((string)f["fixHintFa"]) ||
                    string.IsNullOrEmpty((string)f["fixHintEn"]) ||
                    f["evidence"] == null) hintsBilingual = false;
            check(hintsBilingual, "audit: every finding has evidence + fa/en fix hints");

            // Localization: missing, placeholder mismatch, untranslated.
            var fa = new Dictionary<string, string>
            {
                { "a", "سلام {0}" }, { "b", "This is not translated at all" },
                { "c", "فقط فارسی" }
            };
            var en = new Dictionary<string, string>
            {
                { "a", "Hello {0} {1}" }, { "b", "This is not translated at all" }
            };
            var i18n = new List<JObject>();
            BugMonitorAudit.AuditLocalization(fa, en, i18n);
            check(Has(i18n, "i18n.missing_translation"), "audit: missing translation found");
            check(Has(i18n, "i18n.placeholder_mismatch"), "audit: placeholder mismatch found");
            check(Has(i18n, "i18n.possibly_untranslated"), "audit: untranslated string found");

            // Capabilities: duplicate, incomplete, shrunk surface.
            var caps = new List<string[]>
            {
                new[] { "Excel", "range.clear", "Range", "Clear", "sheet,address" },
                new[] { "Excel", "range.clear", "Range", "Clear", "sheet,address" },
                new[] { "Word", "bad id", "", "", "" }
            };
            var capFindings = new List<JObject>();
            BugMonitorAudit.AuditCapabilities(caps, capFindings);
            check(Has(capFindings, "capability.duplicate_id"), "audit: duplicate capability found");
            check(Has(capFindings, "capability.incomplete_descriptor"), "audit: incomplete capability found");
            check(Has(capFindings, "capability.surface_shrunk"), "audit: shrunk capability surface found");

            // Settings: corrupt agent mode, http endpoint with credentials.
            var settings = new OmnixSettings
            {
                UiLanguage = "xx",
                AgentMode = (AgentMode)99,
                ExecutionStepDelayMs = 99999,
                SelectedProviderId = "",
                CustomProvider = new CustomProviderConfig
                {
                    BaseUrl = "http://user:" + "pass@example.com/v1", Model = "m"
                }
            };
            var setFindings = new List<JObject>();
            BugMonitorAudit.AuditSettings(settings, setFindings);
            check(Has(setFindings, "settings.invalid_agent_mode"), "audit: corrupt agent mode found");
            check(Has(setFindings, "settings.endpoint_not_https"), "audit: non-https endpoint found");
            check(Has(setFindings, "settings.endpoint_embedded_credentials"),
                "audit: embedded credentials found");
            string setText = new JArray(setFindings.ToArray()).ToString();
            check(setText.IndexOf("pass@", StringComparison.Ordinal) < 0 &&
                  setText.IndexOf("example.com", StringComparison.Ordinal) < 0,
                "audit: settings evidence never leaks endpoint/credentials");

            // Skills: incomplete pack + routing probe on bundled packs.
            var weak = new List<SkillPack>
            {
                new SkillPack
                {
                    Id = "weak", Version = "1.0", Host = SkillHost.Excel,
                    TitleEn = "Weak", TitleFa = "", Triggers = new string[0],
                    Checks = new string[0], Examples = new string[0],
                    Instructions = "short"
                }
            };
            var skillFindings = new List<JObject>();
            BugMonitorAudit.AuditSkills(weak, skillFindings);
            check(Has(skillFindings, "skill.no_triggers"), "audit: skill without triggers found");
            check(Has(skillFindings, "skill.no_examples"), "audit: skill without examples found");
            check(Has(skillFindings, "skill.no_checks"), "audit: skill without checks found");
            check(Has(skillFindings, "skill.missing_title"), "audit: skill missing fa title found");

            // Table/formula detail: forbidden term, duplicate, risky formula.
            var tableFindings = new List<JObject>();
            BugMonitorAudit.AuditTable(
                new List<string> { "اسم", "اسم", "بنزین فروشی", "" },
                new List<string> { "=WEBSERVICE(\"https://x\")", "SUM(A1:A2)", "=INDIRECT(A1)" },
                tableFindings);
            check(Has(tableFindings, "table.duplicate_header"), "audit: duplicate header found");
            check(Has(tableFindings, "table.forbidden_dari_term"), "audit: forbidden Dari term found");
            check(Has(tableFindings, "table.empty_header"), "audit: empty header found");
            check(Has(tableFindings, "formula.risky_function"), "audit: risky formula found");
            check(Has(tableFindings, "formula.missing_equals"), "audit: formula without = found");
            check(Has(tableFindings, "formula.rejected_by_safety"), "audit: unsafe formula rejected");

            // Slow operation + slow/failing provider recorded immediately.
            BugMonitorAudit.RecordTiming("pane_open", 2500, "Excel");
            BugMonitorAudit.RecordProviderSample("test-provider", 65000, false, 500, "Excel");
            BugMonitorAudit.RecordProviderSample("test-provider", 100, false, 500, "Excel");
            BugMonitorAudit.RecordProviderSample("test-provider", 100, false, 500, "Excel");
            BugMonitorAudit.RecordProviderSample("test-provider", 100, true, 200, "Excel");

            JObject perf = BugMonitorAudit.PerformanceSnapshot();
            check((int)perf["operations"]["pane_open"]["count"] >= 1 &&
                  (long)perf["operations"]["pane_open"]["maxMs"] >= 2500,
                "audit: timing aggregates in performance snapshot");
            check((int)perf["providers"]["test-provider"]["count"] == 4 &&
                  (int)perf["providers"]["test-provider"]["errors"] == 3,
                "audit: provider aggregates in performance snapshot");

            // Full audit persists findings + summary into omnix-bugs.json.
            var goodEnv = new EnvironmentInfo
            {
                CurrentHost = "Excel", OfficeVersionRaw = "16.0.1", OfficePlatform = "x64",
                WindowsBuild = 22631, ExcelInstalled = true, WordInstalled = true,
                PowerPointInstalled = true, DotNet48OrLater = true, VstoRuntimePresent = true
            };
            goodEnv.AddinLoadBehavior["Excel"] = 3;
            goodEnv.AddinLoadBehavior["Word"] = 3;
            goodEnv.AddinLoadBehavior["PowerPoint"] = 3;
            JObject report = BugMonitorAudit.Audit(goodEnv, fa, en, caps, settings, weak);
            check((int)report["checksRun"] >= 8, "audit: full audit ran many check areas");
            check((int)report["findingCount"] > 0, "audit: full audit found planted defects");
            check((string)report["appVersion"] == "v0.4", "audit: version stays v0.4");

            string text = File.ReadAllText(BugMonitor.BugFilePath);
            JObject doc = JObject.Parse(text);
            var events = (JArray)doc["events"];
            bool slow = false, providerSlow = false, errorRate = false, auditEvent = false;
            foreach (JToken token in events)
            {
                var ev = token as JObject;
                if (ev == null) continue;
                string checkId = (string)ev["checkId"];
                if (checkId == "perf.slow_operation") slow = true;
                if (checkId == "provider.slow_response") providerSlow = true;
                if (checkId == "provider.high_error_rate") errorRate = true;
                if ((string)ev["operation"] == "proactive_audit") auditEvent = true;
            }
            check(slow, "audit: slow operation persisted");
            check(providerSlow, "audit: slow provider persisted");
            check(errorRate, "audit: provider error rate persisted");
            check(auditEvent, "audit: audit summary event persisted");
            check(doc["summary"]["byCheck"] != null, "audit: summary counts by check");
            check(text.IndexOf("pass@", StringComparison.Ordinal) < 0,
                "audit: bug file contains no credentials");

            // Dedupe: same finding twice -> repeatCount, not two events.
            var dup = new List<JObject>();
            BugMonitorAudit.Add(dup, "warning", "design", "design.test_dup",
                "تست", "Test", BugMonitorAudit.Evidence("pair", "x"), "اصلاح", "Fix");
            BugMonitor.RecordAuditFinding(dup[0], "Excel", "16.0");
            BugMonitor.RecordAuditFinding(dup[0], "Excel", "16.0");
            JObject doc2 = JObject.Parse(File.ReadAllText(BugMonitor.BugFilePath));
            int dupEvents = 0; int repeats = 0;
            foreach (JToken token in (JArray)doc2["events"])
            {
                var ev = token as JObject;
                if (ev != null && (string)ev["checkId"] == "design.test_dup")
                { dupEvents++; repeats = (int?)ev["repeatCount"] ?? 1; }
            }
            check(dupEvents == 1 && repeats == 2, "audit: identical finding deduped with repeatCount");

            // Sendable report carries the proactive audit.
            JObject sendable = BugMonitor.BuildSendableReport();
            check(sendable["proactiveAudit"] != null &&
                  (string)sendable["proactiveAudit"]["kind"] == "omnix-proactive-audit",
                "audit: sendable report includes proactive audit");

            // Host-safe entry point (bool only, once per session).
            BugMonitorAudit.ResetForTests();
            check(BugMonitorAudit.RunProactiveAudit(goodEnv),
                "audit: host-safe RunProactiveAudit");
            check(BugMonitorAudit.RunProactiveAudit(goodEnv),
                "audit: second run is a no-op success");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            BugMonitorAudit.ResetForTests();
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
