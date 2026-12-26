using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Provider/agent/settings particle hunt (net0337, 2026-12-24 03:37):
// model-initiated mode/privacy loosening defer, per-request provider
// pin vs per-round re-resolve, queued-save resurrecting old key/privacy.
// Mocked shapes only; no live provider, no real keys.
public static class BughuntNet0337Tests
{
    private sealed class FakeProtector : ISettingsProtector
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

    private static string RepoRoot()
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            if (File.Exists(Path.Combine(cwd, "src", "OMNIX.Core",
                    "AiGateway", "AiGateway.cs")))
                return cwd;
            cwd = Path.GetDirectoryName(cwd);
        }
        return Directory.GetCurrentDirectory();
    }

    private static string Source(params string[] parts)
    {
        string path = RepoRoot();
        foreach (string part in parts) path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    private static ModelSelfAccess.Change ParseApply(
        OmnixSettings settings, string json)
    {
        string error;
        var change = ModelSelfAccess.Parse(json, settings, "Excel", out error);
        if (change != null) ModelSelfAccess.Apply(change, settings, null);
        return change;
    }

    public static void Run(Action<bool, string> check)
    {
        // ---- Model loosening defers; tightening is immediate ----
        {
            var s = OmnixSettings.CreateDefaults(); // Plan
            s.Privacy = PrivacyMode.LocalOnly;
            var change = ParseApply(s,
                "{\"changes\":{\"agentMode\":\"Full access\"," +
                "\"privacy\":\"CloudAllowed\"}}");
            check(change != null && s.AgentMode == AgentMode.Plan &&
                  s.Privacy == PrivacyMode.LocalOnly &&
                  s.PendingAgentMode == "Edit" &&
                  s.PendingPrivacy == "CloudAllowed",
                "net0337: model mode/privacy loosening deferred, not live");
            check(change.LinesEn.Exists(l => l.Contains("(next request)")),
                "net0337: confirmation preview labels loosening next-request");
            check(ModelSelfAccess.ApplyPending(s) &&
                  s.AgentMode == AgentMode.Edit &&
                  s.Privacy == PrivacyMode.CloudAllowed &&
                  s.PendingAgentMode == null && s.PendingPrivacy == null,
                "net0337: deferred loosening applies at next request start");
        }
        {
            // User changed mode/privacy meanwhile: pending must not win.
            var s = OmnixSettings.CreateDefaults();
            s.Privacy = PrivacyMode.AskBeforeSending;
            ParseApply(s, "{\"changes\":{\"agentMode\":\"Full access\"," +
                          "\"privacy\":\"CloudAllowed\"}}");
            s.AgentMode = AgentMode.Ask;              // user tightened
            s.Privacy = PrivacyMode.LocalOnly;        // user tightened
            ModelSelfAccess.ApplyPending(s);
            check(s.AgentMode == AgentMode.Ask &&
                  s.Privacy == PrivacyMode.LocalOnly &&
                  s.PendingAgentMode == null && s.PendingPrivacy == null,
                "net0337: pending loosening dropped after user tightening");
        }
        {
            var s = OmnixSettings.CreateDefaults();
            s.AgentMode = AgentMode.Edit;
            s.Privacy = PrivacyMode.CloudAllowed;
            s.PendingAgentMode = "Edit"; s.PendingAgentModeFrom = "Plan";
            ParseApply(s, "{\"changes\":{\"agentMode\":\"Ask\"," +
                          "\"privacy\":\"LocalOnly\"}}");
            check(s.AgentMode == AgentMode.Ask &&
                  s.Privacy == PrivacyMode.LocalOnly &&
                  s.PendingAgentMode == null,
                "net0337: model tightening immediate, clears pending");
            // Hand-edited numeric pending privacy never loosens.
            s.PendingPrivacy = "1"; s.PendingPrivacyFrom = "LocalOnly";
            ModelSelfAccess.ApplyPending(s);
            check(s.Privacy == PrivacyMode.LocalOnly &&
                  s.PendingPrivacy == null,
                "net0337: numeric pending privacy dropped, no loosening");
            check(ModelSelfAccess.PrivacyLooseness(PrivacyMode.LocalOnly) <
                  ModelSelfAccess.PrivacyLooseness(PrivacyMode.AskBeforeSending) &&
                  ModelSelfAccess.PrivacyLooseness(PrivacyMode.AskBeforeSending) <
                  ModelSelfAccess.PrivacyLooseness(PrivacyMode.CloudAllowed),
                "net0337: privacy looseness order LocalOnly<Ask<Cloud");
        }

        // ---- Provider pin policy ----
        {
            check(ProviderPinPolicy.Decide("groq", "m1", null, null, false,
                      "groq", "m1", null, null) == ProviderPinPolicy.Same &&
                  ProviderPinPolicy.Decide("groq", "m1", null, null, false,
                      "gemini", "m2", null, null) ==
                      ProviderPinPolicy.DeferSelectionChange &&
                  ProviderPinPolicy.Decide("groq", "m1", null, null, false,
                      "groq", "m2", null, null) ==
                      ProviderPinPolicy.DeferSelectionChange,
                "net0337: pin same / selection change defers");
            check(ProviderPinPolicy.Decide("custom", "m", "https://a.example/v1",
                      "OpenAI", false, "custom", "m",
                      "https://b.example/v1", "OpenAI") ==
                      ProviderPinPolicy.StopEndpointChanged &&
                  ProviderPinPolicy.Decide("custom", "m", "https://a.example/v1",
                      "OpenAI", false, "custom", "m",
                      "https://a.example/v1/", "OpenAI") ==
                      ProviderPinPolicy.Same &&
                  ProviderPinPolicy.Decide("custom", "m", "https://a.example/v1",
                      "OpenAI", false, "custom", "m",
                      "https://a.example/v1", "Anthropic") ==
                      ProviderPinPolicy.StopEndpointChanged &&
                  ProviderPinPolicy.Decide("cloudflare", "m",
                      "https://api.cloudflare.com/client/v4/accounts/aaa/ai/v1",
                      null, false, "cloudflare", "m",
                      "https://api.cloudflare.com/client/v4/accounts/bbb/ai/v1",
                      "OpenAI") == ProviderPinPolicy.StopEndpointChanged &&
                  ProviderPinPolicy.Decide("custom", "m", "https://a.example/v1",
                      null, false, "custom", "m",
                      "https://a.example/v1", "OpenAI") ==
                      ProviderPinPolicy.Same,
                "net0337: pin endpoint host/protocol stops, path slash same");
            check(ProviderPinPolicy.Decide("groq", "m1", null, null, true,
                      "groq", "m1", null, null) ==
                      ProviderPinPolicy.StopKeyChanged &&
                  ProviderPinPolicy.Decide("groq", "m1", null, null, true,
                      "gemini", "m2", null, null) ==
                      ProviderPinPolicy.StopKeyChanged,
                "net0337: pin key change stops even if selection moved");
            string gateway = Source("src", "OMNIX.Core", "AiGateway",
                "AiGateway.cs");
            check(gateway.Contains("ProviderPinPolicy.Decide") &&
                  gateway.Contains("deferred_selection_change") &&
                  gateway.Contains("provider_resolve") &&
                  gateway.Contains("pending_apply_failed"),
                "net0337: gateway pin + resolve-failure particles wired");
            string executor = Source("src", "OMNIX.Core", "Tools",
                "ToolExecutor.cs");
            check(executor.Contains("loosening_deferred") &&
                  executor.Contains("parse_error") &&
                  executor.Contains("confirmation_unavailable"),
                "net0337: settings-change failure particles wired");
        }

        // ---- Queued-save / merge resurrection ----
        {
            var merged = SettingsMerge.MergeKeys(
                new Dictionary<string, string> { { "groq", "old" } },
                new Dictionary<string, string> { { "groq", "rotated-queued" } },
                new Dictionary<string, string>()); // remote cleared
            check(!merged.ContainsKey("groq"),
                "net0337: remote key clear beats queued rotation");
            var added = SettingsMerge.MergeKeys(
                new Dictionary<string, string>(),
                new Dictionary<string, string> { { "groq", "new" } },
                new Dictionary<string, string>());
            check(added["groq"] == "new",
                "net0337: key addition with empty base still kept");
        }
        {
            // Pure overlay: live tightening after snapshot reaches disk
            // result; live loosening is not written early.
            var snapshot = JObject.Parse(
                "{\"Privacy\":1,\"AgentMode\":2,\"VisionOverride\":1}");
            var live = JObject.Parse(
                "{\"Privacy\":0,\"AgentMode\":1,\"VisionOverride\":1}");
            var merged = JObject.Parse(
                "{\"Privacy\":1,\"AgentMode\":2,\"VisionOverride\":1}");
            var overlaid = SettingsMerge.ApplyLiveSafetyOverlay(
                snapshot, live, merged);
            check((int)merged["Privacy"] == 0 &&
                  (int)merged["AgentMode"] == 1 && overlaid.Count == 2,
                "net0337: overlay writes live privacy/mode tightening");
            var liveLoose = JObject.Parse("{\"Privacy\":1}");
            var mergedTight = JObject.Parse("{\"Privacy\":0}");
            SettingsMerge.ApplyLiveSafetyOverlay(
                JObject.Parse("{\"Privacy\":2}"), liveLoose, mergedTight);
            check((int)mergedTight["Privacy"] == 0,
                "net0337: overlay never writes post-snapshot loosening");
        }
        {
            // End-to-end queued flush: snapshot loosened, live tightened
            // + key cleared after snapshot, flush must not resurrect.
            string dir = Path.Combine(Path.GetTempPath(),
                "omnix-net0337-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "settings.dat");
            using (var host = new SettingsManager(path, false,
                       new FakeProtector()))
            {
                host.Settings.Privacy = PrivacyMode.CloudAllowed;
                host.Settings.AgentMode = AgentMode.Edit;
                host.SetApiKey("groq", "sk-queued-old");
                host.Settings.UiLanguage = "fa";
                host.QueueSave(); // snapshot: cloud + Full + key
                host.Settings.Privacy = PrivacyMode.LocalOnly;
                host.Settings.AgentMode = AgentMode.Ask;
                host.FlushPendingSave();
                check(host.Settings.Privacy == PrivacyMode.LocalOnly &&
                      host.Settings.AgentMode == AgentMode.Ask,
                    "net0337: queued flush keeps live tightening in memory");
            }
            using (var fresh = new SettingsManager(path, false,
                       new FakeProtector()))
            {
                check(fresh.Settings.Privacy == PrivacyMode.LocalOnly &&
                      fresh.Settings.AgentMode == AgentMode.Ask &&
                      fresh.Settings.UiLanguage == "fa",
                    "net0337: queued flush disk has tightening, not snapshot");
            }
            string manager = Source("src", "OMNIX.Core", "Settings",
                "SettingsManager.cs");
            check(manager.Contains("queuedKeyDeletions") &&
                  manager.Contains("settings_queue_overlay") &&
                  manager.Contains("refused_corrupt") &&
                  manager.Contains("refused_newer_schema") &&
                  manager.Contains("skipped_lock_held"),
                "net0337: queued key-deletion overlay + save particles wired");
        }
    }
}
