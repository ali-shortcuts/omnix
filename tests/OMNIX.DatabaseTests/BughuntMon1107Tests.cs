using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Localization;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;

// Bug-hunt lane B 2026-12-23 11:07 (monitor + settings + activity):
// per-tool terminal phases blanked the Waiting header mid-request,
// unknown gateway phases collapsed to context_read (burst total reset),
// fa activity lines leaked English, SavedModels multi-select lost the
// other host's additions in merge, MonitorFullChatText opt-out could
// be loosened by a stale host, a rotated/deleted API key could be
// resurrected by the Settings page, and distinct tool/provider
// failures deduped into one monitor event.
internal static class BughuntMon1107Tests
{
    public static void Run(Action<bool, string> check)
    {
        // --- RequestPhaseTracker: real gateway phases stay themselves
        check(RequestPhaseTracker.NormalizePhase("alignment_guard") ==
                  "alignment_guard" &&
              RequestPhaseTracker.NormalizePhase("execution_plan") ==
                  "execution_plan" &&
              RequestPhaseTracker.NormalizePhase("intent_route") ==
                  "intent_route",
            "mon1107: alignment/execution-plan/intent phases not context_read");
        long now = 1000000;
        var tracker = new RequestPhaseTracker(() => now);
        now += 3600000; // pane idle an hour before the first request
        string diag = tracker.Transition("context_read");
        check(diag.Contains("previousElapsedMs=0"),
            "mon1107: first transition does not report pane-idle time");
        tracker.Transition("alignment_guard");
        check(tracker.Phase == "alignment_guard" &&
              tracker.Diagnostic().Contains("waitingFor=alignment_guard"),
            "mon1107: alignment guard phase + waitingFor preserved");

        // --- ActivityLabels: fa lines never leak these English labels
        string faRepair = ActivityLabels.Localize(
            "repairing tool call · write_to_cell", "fa");
        string faRead = ActivityLabels.Localize(
            "reading model reply · tool=write_to_cell", "fa");
        string faAlign = ActivityLabels.Localize(
            "alignment · execute now, no more listing", "fa");
        string faPlan = ActivityLabels.Localize(
            "plan required · submit_execution_plan", "fa");
        check(!faRepair.Contains("repairing") &&
              !faRead.Contains("reading model") &&
              !faAlign.Contains("execute now") &&
              !faPlan.Contains("plan required") &&
              faPlan.Contains("submit_execution_plan"),
            "mon1107: fa activity labels localized, tool id exact");
        check(ActivityLabels.Localize(
                  "repairing tool call · write_to_cell", "en")
                  .Contains("repairing tool call"),
            "mon1107: en activity label unchanged");
        check(LanguageTag.IsPersian("dari-AF") &&
              LanguageTag.IsPersian("farsi_IR") &&
              LanguageTag.IsPersian("persian-IR") &&
              !LanguageTag.IsPersian("darien"),
            "mon1107: dari/farsi/persian region tags are Persian");

        // --- SettingsMerge: SavedModels multi-select union across hosts
        var baseState = JObject.Parse(
            "{\"SavedModels\":{\"groq\":[\"a\"]},\"MonitorFullChatText\":null}");
        var current = JObject.Parse(
            "{\"SavedModels\":{\"groq\":[\"a\",\"b\"]},\"MonitorFullChatText\":true}");
        var remote = JObject.Parse(
            "{\"SavedModels\":{\"groq\":[\"a\",\"c\"]},\"MonitorFullChatText\":false}");
        JObject merged = SettingsMerge.MergeSettings(
            baseState, current, remote);
        var models = (JArray)merged["SavedModels"]["groq"];
        check(models.Count == 3 &&
              models.ToString().Contains("\"b\"") &&
              models.ToString().Contains("\"c\""),
            "mon1107: SavedModels additions from both hosts survive merge");
        check(merged["MonitorFullChatText"] != null &&
              merged["MonitorFullChatText"].Type ==
                  Newtonsoft.Json.Linq.JTokenType.Boolean &&
              !(bool)merged["MonitorFullChatText"],
            "mon1107: full-chat opt-out wins a both-changed merge");
        // A model unkept on one host stays unkept even if the other
        // host added a different one meanwhile.
        var base2 = JObject.Parse(
            "{\"SavedModels\":{\"groq\":[\"a\",\"b\"]}}");
        var current2 = JObject.Parse(
            "{\"SavedModels\":{\"groq\":[\"a\"]}}");
        var remote2 = JObject.Parse(
            "{\"SavedModels\":{\"groq\":[\"a\",\"b\",\"c\"]}}");
        JObject merged2 = SettingsMerge.MergeSettings(
            base2, current2, remote2);
        var models2 = (JArray)merged2["SavedModels"]["groq"];
        check(models2.Count == 2 &&
              !models2.ToString().Contains("\"b\"") &&
              models2.ToString().Contains("\"c\""),
            "mon1107: SavedModels unkeep honoured, remote addition kept");

        // --- BugMonitor fingerprint: distinct tool/provider failures
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1107-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            BugMonitor.OverrideLogsDir = dir;
            string path = BugMonitor.BugFilePath;
            BugMonitor.RecordStructured("warning", "tool", "probe1107",
                "failed", "probe summary",
                "tool=write_to_cell;provider=groq;model=m1", 0, null,
                "Excel", "16.0", "t1", true);
            BugMonitor.RecordStructured("warning", "tool", "probe1107",
                "failed", "probe summary",
                "tool=insert_formula;provider=groq;model=m1", 0, null,
                "Excel", "16.0", "t1", true);
            BugMonitor.RecordStructured("warning", "tool", "probe1107",
                "failed", "probe summary",
                "tool=write_to_cell;provider=nvidia;model=m2", 0, null,
                "Excel", "16.0", "t1", true);
            BugMonitor.RecordStructured("warning", "tool", "probe1107",
                "failed", "probe summary",
                "tool=write_to_cell;provider=groq;model=m1", 0, null,
                "Excel", "16.0", "t1", true);
            // Round-18 coalescing: the repeat warning
            // defers instead of rewriting the document;
            // flush before reading, as export does.
            BugMonitor.FlushPending();
            int probe = 0, probeRepeat = 0;
            foreach (JObject ev in
                (JArray)JObject.Parse(File.ReadAllText(path))["events"])
                if ((string)ev["operation"] == "probe1107")
                {
                    probe++;
                    probeRepeat = Math.Max(probeRepeat,
                        (int?)ev["repeatCount"] ?? 1);
                }
            check(probe == 3 && probeRepeat >= 2,
                "mon1107: fingerprint separates tool/provider, dedupes repeat");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            try { Directory.Delete(dir, true); } catch { }
        }

        // --- Monitor: secret-shaped token fields, severity upgrade,
        // critical from birth, breadcrumbs exclude self, wrong types
        string dir2 = Path.Combine(Path.GetTempPath(),
            "omnix-mon1107-tests2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir2);
        try
        {
            BugMonitor.OverrideLogsDir = dir2;
            string path2 = BugMonitor.BugFilePath;
            string canary = "sk-" + "canary123456789";
            BugMonitor.RecordStructured("warning", "tool", "probe1107b",
                "failed", "probe summary",
                "tool=" + canary + ";provider=" + canary, 0, null,
                "Excel", "16.0", "t1", true);
            string fileText = File.ReadAllText(path2);
            check(!fileText.Contains(canary),
                "mon1107: secret-shaped tool/provider tokens redacted");
            BugMonitor.RecordStructured("warning", "tool", "probe1107c",
                "failed", "same failure", "tool=write_to_cell", 0, null,
                "Excel", "16.0", "t1", true);
            BugMonitor.RecordStructured("fatal", "tool", "probe1107c",
                "failed", "same failure", "tool=write_to_cell", 0, null,
                "Excel", "16.0", "t1", true);
            JObject upgraded = null;
            foreach (JObject ev in
                (JArray)JObject.Parse(File.ReadAllText(path2))["events"])
                if ((string)ev["operation"] == "probe1107c") upgraded = ev;
            check(upgraded != null &&
                  (string)upgraded["severity"] == "fatal" &&
                  (bool)upgraded["critical"] &&
                  upgraded["buildStamp"] != null,
                "mon1107: repeat upgrades severity, critical, buildStamp");
            var crumbs = upgraded["breadcrumbs"] as JArray;
            bool selfInCrumbs = false;
            if (crumbs != null)
                foreach (JObject crumb in crumbs)
                    if ((string)crumb["id"] == (string)upgraded["id"])
                        selfInCrumbs = true;
            check(!selfInCrumbs,
                "mon1107: breadcrumbs are prior steps, never self");
            // Wrong-typed existing fields must not poison persist.
            File.WriteAllText(path2,
                "{\"schema\":1,\"kind\":\"omnix-bug-monitor\"," +
                "\"droppedByReason\":{\"byte_cap\":{}}," +
                "\"events\":[{\"severity\":{},\"category\":\"tool\"," +
                "\"operation\":\"old_op\",\"status\":\"failed\"," +
                "\"fingerprint\":{},\"activityId\":{},\"detail\":{}}," +
                "{\"severity\":\"info\",\"category\":\"ui\"," +
                "\"operation\":\"activity\",\"status\":\"shown\"," +
                "\"activityId\":{},\"detail\":{}}]}");
            BugMonitor.OverrideLogsDir = dir2;
            check(BugMonitor.RecordStructured("error", "ui",
                    "after_poison1107", "failed", "still records", null,
                    0, null, "Excel", "16.0", "t1", true) &&
                  File.ReadAllText(path2).Contains("after_poison1107"),
                "mon1107: wrong-typed fingerprint/activity fields heal");
            // Export redaction: bare endpoint + spaced drive path.
            string exported = LogRedactor.RedactForExport(
                "POST api.internal.corp:8443/v1/chat?k=canary failed " +
                "C:\\Users\\Ali\\My Documents\\SecretPlan.xlsx");
            check(!exported.Contains("api.internal"),
                "mon1107 diag: bare endpoint redacted [" + exported + "]");
            check(!exported.Contains("SecretPlan") &&
                  !exported.Contains("My Documents"),
                "mon1107 diag: spaced path redacted [" + exported + "]");
            check(!exported.Contains("api.internal") &&
                  !exported.Contains("SecretPlan") &&
                  !exported.Contains("My Documents"),
                "mon1107: bare endpoint and spaced path redacted");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            try { Directory.Delete(dir2, true); } catch { }
        }

        // --- Settings: black default for missing Theme, key accept
        var partial = Newtonsoft.Json.JsonConvert
            .DeserializeObject<OmnixSettings>("{\"SchemaVersion\":6}");
        check(partial != null && partial.Theme == ThemeMode.Dark,
            "mon1107: missing Theme defaults Dark (black)");
        var explicitSystem = Newtonsoft.Json.JsonConvert
            .DeserializeObject<OmnixSettings>(
                "{\"SchemaVersion\":6,\"Theme\":0}");
        check(explicitSystem != null &&
              explicitSystem.Theme == ThemeMode.System,
            "mon1107: explicit System theme preserved");
        check(!SettingsManager.IsApiKeyAcceptable(
                  new string('k', SettingsManager.MaxApiKeyChars + 1)) &&
              SettingsManager.IsApiKeyAcceptable("") &&
              SettingsManager.IsApiKeyAcceptable("gsk-real-key-123"),
            "mon1107: rejected key paste is detectable before save");

        // --- Preserved undecryptable key: remote deletion wins,
        // explicit clear deletes it
        string dir3 = Path.Combine(Path.GetTempPath(),
            "omnix-mon1107-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir3);
        try
        {
            string settingsPath = Path.Combine(dir3, "settings.dat");
            using (var host = new SettingsManager(settingsPath, false,
                       new Mon1107Protector()))
                host.SetApiKey("groq", "gsk-real-key-1234567890");
            // Word loads with failing unprotect (preserved ciphertext),
            // Excel deletes the key, Word routine-saves: no resurrection.
            using (var word = new SettingsManager(settingsPath, false,
                       new Mon1107FailingProtector()))
            using (var excel = new SettingsManager(settingsPath, false,
                       new Mon1107Protector()))
            {
                excel.SetApiKey("groq", "");
                word.Settings.UiLanguage = "fa";
                word.Save();
            }
            using (var fresh = new SettingsManager(settingsPath, false,
                       new Mon1107Protector()))
                check(fresh.GetApiKey("groq") == null,
                    "mon1107: preserved key does not resurrect after delete");
            // Explicit clear of a preserved key deletes ciphertext.
            using (var host = new SettingsManager(settingsPath, false,
                       new Mon1107Protector()))
                host.SetApiKey("groq", "gsk-real-key-1234567890");
            using (var word = new SettingsManager(settingsPath, false,
                       new Mon1107FailingProtector()))
                word.SetApiKey("groq", "");
            using (var fresh = new SettingsManager(settingsPath, false,
                       new Mon1107Protector()))
                check(fresh.GetApiKey("groq") == null,
                    "mon1107: explicit clear deletes preserved key");
        }
        finally
        {
            try { Directory.Delete(dir3, true); } catch { }
        }

        // --- Source wiring for the WPF-only surfaces
        string root = FindRoot();
        string chat = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs"));
        check(!chat.Contains(
                  "IsTerminalExecutionPhase(_lastOperationPhase)\n                ? \"\"") &&
              !chat.Contains("ExecutionText") &&
              chat.Contains("ExecutionElapsed.Text"),
            "mon1107: busy chat seconds only through per-tool terminal");
        string settings = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs"));
        check(settings.Contains("_apiKeyDirty") &&
              !settings.Contains("bool keyDirty = providerBefore != null"),
            "mon1107: API-key dirty tracked by edit, not post-reload compare");
        // --- Monitor round 2: wrong-typed audit/install/summary
        // fields, schema heal, token over-redaction, long-id summary
        string dir4 = Path.Combine(Path.GetTempPath(),
            "omnix-mon1107-tests4-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir4);
        try
        {
            BugMonitor.OverrideLogsDir = dir4;
            string path4 = BugMonitor.BugFilePath;
            // schema as string heals instead of corrupt-discard.
            File.WriteAllText(path4,
                "{\"schema\":\"1\",\"kind\":\"omnix-bug-monitor\"," +
                "\"events\":[{\"severity\":\"error\",\"category\":\"tool\"," +
                "\"operation\":\"kept_op\",\"status\":\"failed\"," +
                "\"installEvents\":[{\"severity\":{},\"message\":{}}]}]}");
            BugMonitor.OverrideLogsDir = dir4;
            check(BugMonitor.RecordStructured("error", "tool",
                    "after_schema1107", "failed", "still records", null,
                    0, null, "Excel", "16.0", "t1", true) &&
                  File.ReadAllText(path4).Contains("kept_op") &&
                  File.ReadAllText(path4).Contains("after_schema1107"),
                "mon1107: string schema + wrong-typed installEvents heal");
            // Wrong-typed audit finding fields do not lose the finding.
            var finding = JObject.Parse(
                "{\"checkId\":\"probe_check\",\"severity\":{},\"category\":{},\"titleEn\":{},\"evidence\":{\"elapsedMs\":\"250\"}}");
            check(BugMonitor.RecordAuditFinding(finding, "Excel", "16.0") && BugMonitor.FlushPending() &&
                  File.ReadAllText(path4).Contains("probe_check"),
                "mon1107: wrong-typed audit finding still recorded");
            // Operation ids containing secret keywords are ids.
            BugMonitor.RecordStructured("warning", "settings",
                "password_reset", "failed", "probe", null, 0, null,
                "Excel", "16.0", "t1", true);
            string text4 = File.ReadAllText(path4);
            check(text4.Contains("password_reset"),
                "mon1107: password_reset operation not redacted as secret");
            // Long hyphenated skill id survives; summary keeps it whole.
            string longSkill =
                "afghanistan-government-attendance-payroll-registry-skill";
            BugMonitor.RecordStructured("warning", "tool", "skill_probe",
                "failed", "probe", "skill=" + longSkill, 0, null,
                "Excel", "16.0", "t1", true);
            JObject doc4 = JObject.Parse(File.ReadAllText(path4));
            check(doc4["summary"]["bySkill"][longSkill] != null,
                "mon1107: long skill id whole in summary, not redacted");
            // Deeply nested evidence cannot stack-overflow the monitor.
            var deep = new JObject();
            JObject cursor = deep;
            for (int i = 0; i < 200; i++)
            {
                var next = new JObject();
                cursor["n"] = next;
                cursor = next;
            }
            var deepFinding = new JObject
            {
                ["checkId"] = "deep_check",
                ["severity"] = "warning",
                ["category"] = "tool",
                ["titleEn"] = "deep",
                ["evidence"] = deep
            };
            check(BugMonitor.RecordAuditFinding(deepFinding, "Excel", "16.0") &&
                  File.ReadAllText(path4).Contains("truncated-depth"),
                "mon1107: deep evidence depth-capped, no crash");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            try { Directory.Delete(dir4, true); } catch { }
        }

        // Bare-endpoint redaction must stay linear on dotted tokens.
        var dotted = new System.Text.StringBuilder();
        for (int i = 0; i < 25600; i++) dotted.Append("a.");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        LogRedactor.RedactForExport(dotted.ToString());
        watch.Stop();
        check(watch.ElapsedMilliseconds < 5000,
            "mon1107: bare-endpoint redaction linear on dotted token");

        string executor = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Tools/ToolExecutor.cs"));
        check(executor.Contains("_activityBurstStartedMs") &&
              !executor.Contains("_activityBurstStartedUtc"),
            "mon1107: activity step/total on monotonic clock");
        // --- Fresh particles (16:37 verification cycle)
        check(executor.Contains("ts / freq * 1000"),
            "mon1107: activity clock divide-first, no overflow");
        string dir5 = Path.Combine(Path.GetTempPath(),
            "omnix-mon1107-tests5-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir5);
        try
        {
            BugMonitor.OverrideLogsDir = dir5;
            string path5 = BugMonitor.BugFilePath;
            // Legacy fatal without critical flag must survive trim
            // ahead of critical info at the event cap.
            var seed = new System.Text.StringBuilder();
            seed.Append("{\"schema\":1,\"kind\":\"omnix-bug-monitor\",\"events\":[");
            seed.Append("{\"severity\":\"fatal\",\"category\":\"tool\",\"operation\":\"legacy_fatal\",\"status\":\"failed\"}");
            for (int i = 0; i < BugMonitor.MaxEvents - 1; i++)
                seed.Append(",{\"severity\":\"info\",\"critical\":true,\"category\":\"ui\",\"operation\":\"crit_info\",\"status\":\"shown\"}");
            seed.Append("]}");
            File.WriteAllText(path5, seed.ToString());
            BugMonitor.OverrideLogsDir = dir5;
            BugMonitor.RecordStructured("error", "tool", "cap_probe",
                "failed", "probe", null, 0, null, "Excel", "16.0",
                "t1", true);
            string text5 = File.ReadAllText(path5);
            check(text5.Contains("legacy_fatal") &&
                  text5.Contains("cap_probe") &&
                  text5.Contains("event_cap"),
                "mon1107: legacy fatal survives cap, eviction counted");
            // Corrupt file: recovery stamped, export admits backup.
            File.WriteAllText(path5, "{not json [[[");
            BugMonitor.OverrideLogsDir = dir5;
            BugMonitor.RecordStructured("error", "tool",
                "after_corrupt1107", "failed", "probe", null, 0, null,
                "Excel", "16.0", "t1", true);
            string text5b = File.ReadAllText(path5);
            JObject report = BugMonitor.BuildSendableReport();
            check(text5b.Contains("corrupt_file_recovered") &&
                  text5b.Contains("after_corrupt1107") &&
                  (int)report["corruptBackupsPresent"] >= 1 &&
                  (int)report["corruptRecoveries"] >= 1,
                "mon1107: corrupt recovery counted in file and export");
            File.WriteAllText(BugMonitor.PreManagedEvidencePath,
                "{\"kind\":\"omnix-pre-managed-evidence\",\"outcome\":\"ok\"," +
                "\"sessionId\":\"sessionCanary1107\",\"apiKey\":12345678}");
            var ev5 = BugMonitor.ReadPreManagedEvidence();
            check(ev5 != null &&
                  !ev5.ToString().Contains("sessionCanary1107") &&
                  !ev5.ToString().Contains("12345678"),
                "mon1107: sessionId and numeric apiKey evidence redacted");

        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            try { Directory.Delete(dir5, true); } catch { }
        }
    }

    private sealed class Mon1107Protector : ISettingsProtector
    {
        public byte[] Protect(byte[] plain)
        {
            var result = new byte[plain.Length + 1];
            result[0] = 0xA5;
            for (int i = 0; i < plain.Length; i++)
                result[i + 1] = (byte)(plain[i] ^ 0x5A);
            return result;
        }
        public byte[] Unprotect(byte[] protectedBytes)
        {
            if (protectedBytes.Length == 0 || protectedBytes[0] != 0xA5)
                throw new InvalidOperationException("fake DPAPI failure");
            var result = new byte[protectedBytes.Length - 1];
            for (int i = 0; i < result.Length; i++)
                result[i] = (byte)(protectedBytes[i + 1] ^ 0x5A);
            return result;
        }
    }

    private sealed class Mon1107FailingProtector : ISettingsProtector
    {
        private readonly Mon1107Protector _inner = new Mon1107Protector();
        public byte[] Protect(byte[] plain) { return _inner.Protect(plain); }
        public byte[] Unprotect(byte[] protectedBytes)
        {
            throw new InvalidOperationException("fake DPAPI failure");
        }
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName,
                    "src/OMNIX.Core/Logging/BugMonitor.cs")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}
