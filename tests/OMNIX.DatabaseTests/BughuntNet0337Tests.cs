using OMNIX.Core.AiGateway.Http;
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

// ---- Lane-side counterpart (post-freeze net lane, same cycle name,
// different checks): kept whole as BughuntNet0337LaneTests so neither side's
// checks are lost in the merge. ----

// Provider/mode/settings bug-hunt lane (2026-12-25 03:37). Mocked shapes
// only; no live provider calls, no real keys.
public static class BughuntNet0337LaneTests
{
    private static string Source(params string[] parts)
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
            dir = dir.Parent;
        string path = dir != null ? dir.FullName : Directory.GetCurrentDirectory();
        foreach (string part in parts) path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    public static void Run(Action<bool, string> check)
    {
        // Pasted Gemini tuned-model / model-resource URLs reduce to the
        // version base, like the models/<id>:generateContent paste.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://generativelanguage.googleapis.com/v1beta/tunedModels/abc:generateContent",
                  CustomApiMode.Gemini) ==
              "https://generativelanguage.googleapis.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://generativelanguage.googleapis.com/v1beta/tunedModels/abc:streamGenerateContent",
                  CustomApiMode.Gemini) ==
              "https://generativelanguage.googleapis.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://generativelanguage.googleapis.com/v1beta/models/gemini-x",
                  CustomApiMode.Gemini) ==
              "https://generativelanguage.googleapis.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://generativelanguage.googleapis.com/v1beta",
                  CustomApiMode.Gemini) ==
              "https://generativelanguage.googleapis.com/v1beta",
            "net0337 gemini tuned/model paste reduces to base");

        // Anthropic message_delta stop_reason and Ollama done_reason are
        // terminal verdicts even when message_stop/done:true never comes
        // (compatible gateways close right after the verdict); a tool_use
        // verdict must not be discarded as a truncated stream.
        var anthropic = new ProviderStreamTracker();
        Newtonsoft.Json.Linq.JObject chunk;
        anthropic.Observe("{\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"hi\"}}", out chunk);
        anthropic.Observe(
            "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"tool_use\"},\"usage\":{\"output_tokens\":3}}",
            out chunk);
        check(anthropic.IsComplete &&
              anthropic.FinishReason == ProviderProtocol.FinishToolCalls &&
              ProviderProtocol.ShouldAcceptEofWithVerdict(anthropic.FinishReason),
            "net0337 anthropic verdict EOF accepted incl tool calls");
        var ollama = new ProviderStreamTracker();
        ollama.Observe(
            "{\"message\":{\"content\":\"hi\"},\"done_reason\":\"stop\"}", out chunk);
        check(ollama.FinishReason == ProviderProtocol.FinishStop &&
              ProviderProtocol.ShouldAcceptEofWithVerdict(ollama.FinishReason) &&
              !ProviderProtocol.ShouldAcceptEofWithVerdict(null) &&
              !ProviderProtocol.ShouldAcceptEofWithVerdict(
                  ProviderProtocol.FinishError) &&
              !ProviderProtocol.ShouldAcceptEofWithVerdict("weird_reason"),
            "net0337 ollama done_reason verdict EOF accepted, unknown strict");
        check(Source("src", "OMNIX.Core", "AiGateway", "Http",
                  "OpenAiCompatibleClient.cs")
                  .Contains("ShouldAcceptEofWithVerdict") &&
              Source("src", "OMNIX.Core", "AiGateway", "Adapters",
                  "OllamaAdapter.cs").Contains("ShouldAcceptEofWithVerdict"),
            "net0337 client/ollama wire verdict EOF acceptance");

        string gateway = Source("src", "OMNIX.Core", "AiGateway", "AiGateway.cs");
        string privacy = Source("src", "OMNIX.Core", "AiGateway", "PrivacyGate.cs");
        string resilience0 = Source("src", "OMNIX.Core", "AiGateway", "Resilience.cs");

        // Per-class retry budgets: two transient failures must not eat
        // the 429's one short-Retry-After refill retry, and a transient
        // failure must not eat the generic defensive retry.
        // (transient, rateLimit, generic) retries already spent.
        check(ProviderProtocol.RetryBudgetAllows(2, 0, 0, true, false) &&
              !ProviderProtocol.RetryBudgetAllows(0, 1, 0, true, false) &&
              !ProviderProtocol.RetryBudgetAllows(2, 0, 0, false, false) &&
              ProviderProtocol.RetryBudgetAllows(1, 0, 0, false, true) &&
              !ProviderProtocol.RetryBudgetAllows(0, 0, 1, false, true) &&
              !ProviderProtocol.RetryBudgetAllows(2, 1, 0, false, true),
            "net0337 per-class retry budgets with total ceiling");
        check(resilience0.Contains("RetryBudgetAllows"),
            "net0337 resilience wires per-class retry budget");


        // Privacy tightening CloudAllowed -> AskBeforeSending during the
        // retry wait: approval must be re-checked under the CURRENT
        // mode identity, not the identity approved at round start.
        check(ProviderProtocol.RetryResendBlocked(
                  "AskBeforeSending", false, false) &&
              !ProviderProtocol.RetryResendBlocked(
                  "AskBeforeSending", true, false) &&
              !ProviderProtocol.RetryResendBlocked(
                  "AskBeforeSending", false, true) &&
              ProviderProtocol.RetryResendBlocked("LocalOnly", true, true) &&
              !ProviderProtocol.RetryResendBlocked("CloudAllowed", false, false) &&
              gateway.Contains("RetryResendBlocked") &&
              gateway.Contains("modeNowIdentity"),
            "net0337 retry privacy recheck uses current mode identity");

        // Round deadline: retry-wait extensions accumulate; the second
        // wait must not shrink the deadline earned by the first.
        check(ProviderProtocol.RoundDeadlineRemainingMs(
                  180000, 205000, 60000, 600000) == 35000 &&
              ProviderProtocol.RoundDeadlineRemainingMs(
                  180000, 170000, 30000, 20000) == 20000 &&
              gateway.Contains("RoundDeadlineRemainingMs") &&
              gateway.Contains("retryWaitExtensionMs"),
            "net0337 round deadline extensions accumulate");

        // Health circuit is per destination in effect: changing the
        // custom/agentrouter endpoint or Cloudflare account must reset
        // it like an API-key change, or host B inherits host A's cooldown.
        check(gateway.Contains("HasField(\"CustomProvider\")") &&
              gateway.Contains("HasField(\"AgentRouter\")") &&
              gateway.Contains("HasField(\"CloudflareAccountId\")"),
            "net0337 endpoint/account change resets health circuit");

        // Local probes record against the model-keyed health state the
        // gateway actually consults, not model-less state.
        check(privacy.Contains("RecordSuccess(p.Info.Id, LocalModel(p.Info.Id)") &&
              privacy.Contains("RecordFailure(p.Info.Id, LocalModel(p.Info.Id)"),
            "net0337 local probe health is model-keyed");

        // EndpointConfig returns a clone: mutating it must not mutate
        // live settings (destination change bypassing save/rollback).
        var settings = new OmnixSettings();
        var config = settings.EndpointConfig("custom");
        string originalBase = config.BaseUrl;
        config.BaseUrl = "https://evil.example/v1";
        config.Model = "evil-model";
        check(settings.EndpointConfig("custom").BaseUrl == originalBase &&
              settings.EndpointConfig("custom").Model != "evil-model" &&
              settings.EndpointConfig("agentrouter").BaseUrl ==
                  "https://agentrouter.org/v1",
            "net0337 endpoint config clone cannot mutate live settings");
        var edited = settings.EndpointConfig("custom");
        edited.Model = "chosen-model";
        settings.SetEndpointConfig("custom", edited);
        edited.Model = "later-mutation";
        check(settings.EndpointConfig("custom").Model == "chosen-model",
            "net0337 endpoint config explicit write-back persists clone");
        check(Source("src", "OMNIX.Core", "AiGateway", "Adapters",
                  "CompatiblePresetAdapter.cs")
                  .Contains("RequiresApiKey") &&
              Source("src", "OMNIX.Core", "Settings", "SettingsManager.cs")
                  .Contains("priorPlain"),
            "net0337 preset key guard + setapikey rollback wired");

        // Null/empty replies are not health successes: they must not
        // clear the circuit or the failure streak.
        check(!ProviderProtocol.IsUsableReply(null, 0, "stop") &&
              !ProviderProtocol.IsUsableReply("  ", 0, null) &&
              ProviderProtocol.IsUsableReply("hi", 0, "stop") &&
              ProviderProtocol.IsUsableReply(null, 1, "tool_calls") &&
              ProviderProtocol.IsUsableReply(null, 0, "content_filter") &&
              gateway.Contains("IsUsableReply"),
            "net0337 empty reply not recorded as health success");
    }
}
