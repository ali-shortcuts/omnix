using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;

// Integration regression checks for net0337 + net0437 + net0437b
// merged onto the v0.2 final tree (which already pinned the provider
// at request start, dropped secret-shaped pending models, and had a
// stronger privacy approval identity). These pin the UNION behaviour
// so a later lane cannot silently drop either side. Mocked shapes
// only; no live provider, no real keys.
public static class BughuntNetIntegrateTests
{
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

    public static void Run(Action<bool, string> check)
    {
        // 1. Provider pin policy: selection/model changes defer to the
        // next request (never automatic switching); endpoint path or
        // key changes stop before sending; trailing slash and empty
        // ApiType (OpenAI default) are not changes.
        check(ProviderPinPolicy.Decide("groq", "m1", "https://h/v1",
                  "OpenAI", false, "groq", "m1", "https://h/v1/",
                  "") == ProviderPinPolicy.Same,
            "netintegrate: pin same identity (slash/api-type default)");
        check(ProviderPinPolicy.Decide("groq", "m1", "https://h/v1",
                  "OpenAI", false, "gemini", "m2", "https://other/v1",
                  "OpenAI") == ProviderPinPolicy.DeferSelectionChange,
            "netintegrate: provider change defers, never auto-switches");
        check(ProviderPinPolicy.Decide("custom", "m1",
                  "https://h/accounts/a/v1", "OpenAI", false,
                  "custom", "m1", "https://h/accounts/b/v1",
                  "OpenAI") == ProviderPinPolicy.StopEndpointChanged,
            "netintegrate: endpoint path change stops before sending");
        check(ProviderPinPolicy.Decide("groq", "m1", "https://h/v1",
                  "OpenAI", true, "groq", "m1", "https://h/v1",
                  "OpenAI") == ProviderPinPolicy.StopKeyChanged,
            "netintegrate: key change stops before sending");

        // 2. Finish-reason union: literal null/none AND Gemini
        // *_UNSPECIFIED are absence; interruption markers are errors;
        // a non-normalizable candidate does not shadow a real one.
        check(ProviderProtocol.NormalizeFinishReason("null") == null &&
              ProviderProtocol.NormalizeFinishReason(
                  "FINISH_REASON_UNSPECIFIED") == null &&
              ProviderProtocol.NormalizeFinishReason(
                  "BLOCK_REASON_UNSPECIFIED") == null &&
              ProviderProtocol.NormalizeFinishReason("interrupted") ==
                  ProviderProtocol.FinishError,
            "netintegrate: finish absence/error union mapping");
        check(ProviderProtocol.ExtractFinishReason(JObject.Parse(
                  "{\"choices\":[{\"finish_reason\":\"null\"," +
                  "\"delta\":{\"finish_reason\":\"stop\"}}]}")) ==
              ProviderProtocol.FinishStop,
            "netintegrate: null finish does not shadow nested stop");

        // 3. Privacy identity union: pinned endpoint wins over live
        // setting, ApiType binds custom identity, Cloudflare account
        // binds identity.
        var settings = new OmnixSettings
        {
            CloudflareAccountId = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
            CustomProvider = new CustomProviderConfig
            {
                BaseUrl = "https://live.example/v1",
                ApiType = "Anthropic"
            }
        };
        string customId = PrivacyGate.ApprovalIdentity(
            "custom", settings, "https://pinned.example/v1");
        check(customId.IndexOf("pinned.example", StringComparison.Ordinal) >= 0 &&
              customId.IndexOf("live.example", StringComparison.Ordinal) < 0 &&
              customId.IndexOf("Anthropic", StringComparison.Ordinal) >= 0,
            "netintegrate: privacy identity pinned endpoint + api type");
        string cfA = PrivacyGate.ApprovalIdentity(
            "cloudflare", settings, null);
        settings.CloudflareAccountId =
            "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        check(cfA != PrivacyGate.ApprovalIdentity(
                  "cloudflare", settings, null),
            "netintegrate: privacy identity binds cloudflare account");

        // 4. Secret-shaped pending model/from values are dropped on
        // normalize (v0.2 DropSecretModel kept through the merge).
        var pending = new OmnixSettings
        {
            PendingModel = "sk-not-a-model",
            PendingModelFrom = "sk-also-not-a-model"
        };
        pending.ClampLimits();
        check(string.IsNullOrEmpty(pending.PendingModel) &&
              string.IsNullOrEmpty(pending.PendingModelFrom),
            "netintegrate: secret-shaped pending models dropped");

        // 5. Source wiring that pure tests cannot reach: request-start
        // pin + per-round pin policy, full approval identity passed
        // to the gate, accumulator forceNew/hasName both present, and
        // the v0.2 activity header stays "Waiting for model".
        string gateway = Source("src", "OMNIX.Core", "AiGateway",
            "AiGateway.cs");
        check(gateway.Contains("ProviderPinPolicy.Decide(") &&
              gateway.Contains("pinError") &&
              gateway.Contains("ct, approvalIdentity)"),
            "netintegrate: gateway pin-at-start + pin policy + identity");
        string client = Source("src", "OMNIX.Core", "AiGateway",
            "Http", "OpenAiCompatibleClient.cs");
        check(client.Contains("bool forceNew = false") &&
              client.Contains("bool hasName = false") &&
              client.Contains("hasName: !string.IsNullOrEmpty(name)"),
            "netintegrate: accumulator forceNew + hasName union");
        string labels = Source("src", "OMNIX.Core", "Localization",
            "ActivityLabels.cs");
        check(labels.Contains("\"Waiting for model\""),
            "netintegrate: activity header remains Waiting for model");
    }
}
