using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Adapters;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Errors;
using OMNIX.Core.Storage;

// Coverage lane A contract tests: every provider adapter + gateway
// support files now compile into the harness (AiGateway 25/26; only
// AiGateway.cs itself stays out because it pulls Office Interop via
// OfficeCapabilityRegistry). Fakes only, no network: registry invariants,
// Configure/SupportsVisionNow safety, request payload building, HTTP
// error mapping + redaction, retry policy, health circuit, privacy gate.
public static class AdapterContractTests
{
    public static void Run(Action<bool, string> check)
    {
        // ---- Registry: every adapter present, sane Info, no preselection ----
        var registry = new ProviderRegistry();
        check(registry.All.Count >= 18, "coverage-a: registry lists all adapters (" + registry.All.Count + ")");
        var ids = registry.All.Select(p => p.Info.Id).ToList();
        check(ids.All(id => !string.IsNullOrWhiteSpace(id)) &&
              ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() == ids.Count,
            "coverage-a: adapter ids non-empty and unique");
        check(registry.All.All(p => !string.IsNullOrWhiteSpace(p.Info.DisplayName)),
            "coverage-a: every adapter has a display name");
        check(registry.All.All(p => string.IsNullOrEmpty(p.Info.DefaultModel)),
            "coverage-a: no preselected/default model on any adapter");
        check(registry.Get("groq") is GroqAdapter && registry.Get("GROQ") is GroqAdapter &&
              registry.Get("gemini") is GeminiAdapter && registry.Get("ollama") is OllamaAdapter &&
              registry.Get("nope") == null && registry.Get(null) == null && registry.Get("") == null,
            "coverage-a: registry Get case-insensitive, unknown/null safe");
        check(registry.All.Count(p => p.Info.Kind == ProviderKind.Local) >= 2 &&
              registry.All.Any(p => p.Info.Kind == ProviderKind.Cloud),
            "coverage-a: local and cloud adapters both present");

        // ---- Configure + SupportsVisionNow never throw on null/empty ----
        int configureOk = 0;
        foreach (var adapter in registry.All)
        {
            try
            {
                adapter.Configure(null);
                adapter.Configure(new ProviderCredentials { Model = "test-model", ApiKey = "k" });
                bool vision = adapter.SupportsVisionNow();
                configureOk++;
            }
            catch (OmnixException)
            {
                // Cloudflare/Custom validate endpoint/account in Configure:
                // a typed, key-safe failure is the contract, not a crash.
                configureOk++;
            }
        }
        check(configureOk == registry.All.Count,
            "coverage-a: Configure(null/creds)+SupportsVisionNow safe on all adapters");
        bool presetThrew = false;
        try { new CompatiblePresetAdapter(null); }
        catch (ArgumentNullException) { presetThrew = true; }
        check(presetThrew, "coverage-a: CompatiblePresetAdapter(null) rejected");

        // ---- Local availability flags ----
        registry.SetLocalAvailability("ollama", true);
        check(registry.IsLocalAvailable("ollama") && !registry.IsLocalAvailable("lmstudio") &&
              !registry.IsLocalAvailable("unknown"),
            "coverage-a: local availability set/get, unknown false");

        // ---- Request building (payload) with fake request, no network ----
        var client = new OpenAiCompatibleClient("https://example.invalid/v1", "Fake");
        client.SetModel("fake-model");
        var request = new ChatRequest
        {
            SystemPrompt = "sys",
            History = new List<ChatTurn>
            {
                new ChatTurn { Role = ChatRole.User, Text = "hello" },
                new ChatTurn { Role = ChatRole.Assistant, Text = "hi" },
                new ChatTurn { Role = ChatRole.User, Text = "   " }
            },
            UserTurn = new ChatTurn { Role = ChatRole.User, Text = "build a shop database" },
            MaxOutputTokens = 999999
        };
        var payload = JObject.Parse(client.BuildPayload(request, true));
        check((string)payload["model"] == "fake-model" && (bool)payload["stream"],
            "coverage-a: payload carries model + stream flag");
        var messages = (JArray)payload["messages"];
        check(messages.Count == 4 &&
              (string)messages[0]["role"] == "system" &&
              (string)messages[3]["content"] == "build a shop database",
            "coverage-a: payload messages system+history+user, empty turn dropped");
        check(payload["max_tokens"] != null && (int)payload["max_tokens"] <= 65536,
            "coverage-a: payload max_tokens clamped");
        var toolPayload = JObject.Parse(client.BuildPayload(new ChatRequest
        {
            UserTurn = new ChatTurn { Role = ChatRole.User, Text = "x" },
            UseNativeTools = true
        }, false));
        check(toolPayload["tools"] is JArray && ((JArray)toolPayload["tools"]).Count > 0,
            "coverage-a: native-tools payload carries tool schemas");

        // ---- Retry-After header parsing ----
        using (var resp = new HttpResponseMessage())
        {
            check(OpenAiCompatibleClient.RetryAfterSeconds(resp) == null,
                "coverage-a: Retry-After absent = null");
            resp.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(5));
            check(OpenAiCompatibleClient.RetryAfterSeconds(resp) == 5,
                "coverage-a: Retry-After delta seconds parsed");
            resp.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromHours(5));
            check(OpenAiCompatibleClient.RetryAfterSeconds(resp) == 3600,
                "coverage-a: Retry-After capped at 3600");
        }

        // ---- HTTP error mapping + body redaction ----
        var secretBody = "{\"error\":{\"message\":\"key sk-secret123 document text\"}}";
        var cases = new Dictionary<int, ErrorCode>
        {
            { 401, ErrorCode.AUTH_ERROR }, { 403, ErrorCode.AUTH_ERROR },
            { 404, ErrorCode.MODEL_ERROR }, { 408, ErrorCode.TIMEOUT },
            { 402, ErrorCode.PROVIDER_ERROR }, { 429, ErrorCode.PROVIDER_ERROR }
        };
        bool mappingOk = true;
        foreach (var kv in cases)
        {
            var ex = HttpStatusMapper.Map(kv.Key, secretBody, "FakeProvider");
            if (ex.Code != kv.Value) mappingOk = false;
            if ((ex.TechnicalDetails ?? "").IndexOf("sk-secret123", StringComparison.Ordinal) >= 0) mappingOk = false;
            if ((ex.TechnicalDetails ?? "").IndexOf("REDACTED", StringComparison.Ordinal) < 0) mappingOk = false;
        }
        check(mappingOk, "coverage-a: HttpStatusMapper codes + body never leaked");
        var rate = HttpStatusMapper.Map(429, "{}", "Fake", 7);
        check(rate.TechnicalDetails.IndexOf("retry_after_seconds=7", StringComparison.Ordinal) >= 0,
            "coverage-a: 429 keeps Retry-After seconds");
        var redirect = HttpStatusMapper.Map(302, "{}", "Fake");
        check(redirect.TechnicalDetails.IndexOf("redirect_not_followed", StringComparison.Ordinal) >= 0,
            "coverage-a: redirect named, never followed");

        // ---- Retry policy with fakes ----
        check(!RetryPolicy.IsRetryable(null) &&
              RetryPolicy.IsRetryable(OmnixException.Network("transport_phase=pre_send")) &&
              !RetryPolicy.IsRetryable(OmnixException.Network("x")) &&
              !RetryPolicy.IsRetryable(OmnixException.Timeout("x")) &&
              !RetryPolicy.IsRetryable(OmnixException.Auth("x")),
            "coverage-a: retryable = network only among deterministic codes");
        int attempts = 0;
        string result = RetryPolicy.ExecuteWithRetryAsync<string>(ct =>
        {
            attempts++;
            if (attempts < 3) throw OmnixException.Network("transport_phase=pre_send; flaky");
            return Task.FromResult("ok");
        }, CancellationToken.None).GetAwaiter().GetResult();
        check(result == "ok" && attempts == 3, "coverage-a: retry succeeds on 3rd attempt");
        int authAttempts = 0;
        bool authThrew = false;
        try
        {
            RetryPolicy.ExecuteWithRetryAsync<string>(ct =>
            {
                authAttempts++;
                throw OmnixException.Auth("bad key");
            }, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (OmnixException) { authThrew = true; }
        check(authThrew && authAttempts == 1, "coverage-a: auth failure never resent");
        int vetoAttempts = 0;
        try
        {
            RetryPolicy.ExecuteWithRetryAsync<string>(ct =>
            {
                vetoAttempts++;
                throw OmnixException.Network("transport_phase=pre_send; flaky");
            }, CancellationToken.None, () => false).GetAwaiter().GetResult();
        }
        catch (OmnixException) { }
        check(vetoAttempts == 1, "coverage-a: allowRetry veto stops resend after partial output");

        // ---- Health tracker circuit ----
        var health = new ProviderHealthTracker();
        health.RecordSuccess("groq", "m", 100);
        check(!health.IsCircuitOpen("groq", "m") && health.GetRoutingPenalty("groq", "m") <= 1500 &&
              health.GetSnapshot("groq", "m").SuccessCount == 1,
            "coverage-a: health success = closed circuit, latency-only penalty");
        for (int i = 0; i < 10; i++)
            health.RecordFailure("groq", "m", OmnixException.Network("down"));
        check(health.IsCircuitOpen("groq", "m") || health.GetRoutingPenalty("groq", "m") > 0,
            "coverage-a: repeated availability failures open circuit / penalize");
        check(ProviderHealthTracker.IsAvailabilityFailure(ErrorCode.NETWORK_ERROR) &&
              !ProviderHealthTracker.IsAvailabilityFailure(ErrorCode.AUTH_ERROR),
            "coverage-a: availability failure classification");

        // ---- Privacy gate: local always allowed, null fail-closed ----
        var gate = new PrivacyGate();
        bool localOk = true;
        try
        {
            gate.EnsureAllowedAsync(registry.Get("ollama")).GetAwaiter().GetResult();
        }
        catch { localOk = false; }
        bool nullBlocked = false;
        try
        {
            gate.EnsureAllowedAsync(null).GetAwaiter().GetResult();
        }
        catch (OmnixException) { nullBlocked = true; }
        check(localOk && nullBlocked,
            "coverage-a: privacy gate allows local, null fail-closed");
        gate.ResetSession();
        check(true, "coverage-a: privacy gate session reset safe");
    }
}
