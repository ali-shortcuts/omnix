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

        // ---- Exact payload-shape pins per dialect ----
        // Builder/validator drift guard: the WPF startup harness once
        // pinned the pre-raise Anthropic default (4096) after the NET
        // lane raised it to 16384, so CI failed on a correct payload.
        // These pins are exact on purpose -- a deliberate cap/shape
        // change must update builder, harness and pins together.
        var pinRequest = new ChatRequest
        {
            SystemPrompt = "Office context",
            UserTurn = new ChatTurn { Role = ChatRole.User, Text = "Hello" }
        };
        var anthropicClient = new OpenAiCompatibleClient(
            "https://payload-pin.invalid/v1", "Fixture", null, true);
        anthropicClient.SetModel("payload-pin-model");
        var anthropicPayload = JObject.Parse(
            anthropicClient.BuildPayload(pinRequest, false));
        var anthropicMessages = (JArray)anthropicPayload["messages"];
        check((string)anthropicPayload["model"] == "payload-pin-model" &&
              !(bool)anthropicPayload["stream"] &&
              (int)anthropicPayload["max_tokens"] == 16384 &&
              (int)anthropicPayload["max_tokens"] ==
                  ProviderProtocol.AnthropicDefaultMaxTokens &&
              (string)anthropicPayload["system"] == "Office context" &&
              anthropicMessages.Count == 1 &&
              (string)anthropicMessages[0]["role"] == "user" &&
              (string)anthropicMessages[0]["content"] == "Hello" &&
              anthropicPayload["tools"] == null &&
              anthropicPayload["tool_choice"] == null &&
              anthropicPayload["max_completion_tokens"] == null,
            "coverage-a: anthropic payload exact default shape (max_tokens 16384, top-level system)");
        var anthropicCapped = JObject.Parse(anthropicClient.BuildPayload(
            new ChatRequest
            {
                SystemPrompt = "Office context",
                UserTurn = pinRequest.UserTurn,
                MaxOutputTokens = 100
            }, false));
        var anthropicClamped = JObject.Parse(anthropicClient.BuildPayload(
            new ChatRequest
            {
                SystemPrompt = "Office context",
                UserTurn = pinRequest.UserTurn,
                MaxOutputTokens = 999999
            }, false));
        check((int)anthropicCapped["max_tokens"] == 100 &&
              (int)anthropicClamped["max_tokens"] == 65536,
            "coverage-a: anthropic explicit cap wins and clamps to 65536");
        var anthropicNative = JObject.Parse(anthropicClient.BuildPayload(
            new ChatRequest
            {
                SystemPrompt = "Office context",
                UserTurn = new ChatTurn { Role = ChatRole.User, Text = "Create" },
                UseNativeTools = true
            }, false));
        var anthropicTools = (JArray)anthropicNative["tools"];
        var anthropicToolChoice = (JObject)anthropicNative["tool_choice"];
        check(anthropicTools.Count > 0 &&
              anthropicTools.OfType<JObject>().Any(t =>
                  (string)t["name"] == "write_to_cell" &&
                  t["input_schema"] is JObject && t["function"] == null) &&
              (string)anthropicToolChoice["type"] == "auto" &&
              (bool)anthropicToolChoice["disable_parallel_tool_use"] &&
              anthropicNative["parallel_tool_calls"] == null &&
              (int)anthropicNative["max_tokens"] == 16384,
            "coverage-a: anthropic native tools input_schema + disable_parallel_tool_use");
        var openAiClient = new OpenAiCompatibleClient(
            "https://payload-pin.invalid/v1", "Fixture");
        openAiClient.SetModel("payload-pin-model");
        var openAiPayload = JObject.Parse(
            openAiClient.BuildPayload(pinRequest, false));
        var openAiMessages = (JArray)openAiPayload["messages"];
        check(openAiMessages.Count == 2 &&
              (string)openAiMessages[0]["role"] == "system" &&
              (string)openAiMessages[0]["content"] == "Office context" &&
              (string)openAiMessages[1]["role"] == "user" &&
              openAiPayload["system"] == null &&
              openAiPayload["max_tokens"] == null &&
              openAiPayload["max_completion_tokens"] == null &&
              openAiPayload["tools"] == null,
            "coverage-a: openai/custom payload exact default shape (system role, no cap)");
        var openAiNative = JObject.Parse(openAiClient.BuildPayload(
            new ChatRequest
            {
                UserTurn = new ChatTurn { Role = ChatRole.User, Text = "Create" },
                UseNativeTools = true,
                MaxOutputTokens = 777
            }, false));
        var openAiTools = (JArray)openAiNative["tools"];
        check(openAiTools.Count > 0 &&
              openAiTools.OfType<JObject>().Any(t =>
                  (string)t["type"] == "function" &&
                  (string)((JObject)t["function"])["name"] == "write_to_cell" &&
                  ((JObject)t["function"])["parameters"] is JObject) &&
              (string)openAiNative["tool_choice"] == "auto" &&
              !(bool)openAiNative["parallel_tool_calls"] &&
              (int)openAiNative["max_tokens"] == 777 &&
              openAiNative["max_completion_tokens"] == null,
            "coverage-a: openai native function tools + parallel off + exact cap");
        var nvidiaClient = new OpenAiCompatibleClient(
            "https://integrate.api.nvidia.com/v1", "NVIDIA");
        nvidiaClient.SetModel("payload-pin-model");
        var nvidiaDefault = JObject.Parse(
            nvidiaClient.BuildPayload(pinRequest, false));
        var nvidiaRaised = JObject.Parse(nvidiaClient.BuildPayload(
            new ChatRequest
            {
                UserTurn = pinRequest.UserTurn,
                MaxOutputTokens = 999999
            }, false));
        var nvidiaTightened = JObject.Parse(nvidiaClient.BuildPayload(
            new ChatRequest
            {
                UserTurn = pinRequest.UserTurn,
                MaxOutputTokens = 512
            }, false));
        check((int)nvidiaDefault["max_tokens"] == 2048 &&
              (int)nvidiaRaised["max_tokens"] == 2048 &&
              (int)nvidiaTightened["max_tokens"] == 512 &&
              nvidiaDefault["max_completion_tokens"] == null,
            "coverage-a: nvidia payload cap pinned at 2048, only tightens");
        var cloudflareClient = new OpenAiCompatibleClient(
            "https://api.cloudflare.com/client/v4/accounts/" +
            "0123456789abcdef0123456789abcdef/ai/v1", "Cloudflare");
        cloudflareClient.SetModel("@cf/payload-pin");
        var cloudflarePayload = JObject.Parse(cloudflareClient.BuildPayload(
            new ChatRequest
            {
                SystemPrompt = "Office context",
                UserTurn = new ChatTurn { Role = ChatRole.User, Text = "Create" },
                UseNativeTools = true
            }, false));
        var cloudflareMessages = (JArray)cloudflarePayload["messages"];
        var cloudflareTools = (JArray)cloudflarePayload["tools"];
        check((string)cloudflarePayload["model"] == "@cf/payload-pin" &&
              (string)cloudflareMessages[0]["role"] == "system" &&
              cloudflarePayload["max_tokens"] == null &&
              cloudflarePayload["system"] == null &&
              cloudflareTools.OfType<JObject>().Any(t =>
                  (string)t["type"] == "function"),
            "coverage-a: cloudflare payload is openai shape, no default cap");
        var geminiAdapter = new GeminiAdapter();
        var geminiPayload = JObject.Parse(geminiAdapter.BuildPayload(
            new ChatRequest
            {
                SystemPrompt = "Office context",
                UserTurn = new ChatTurn { Role = ChatRole.User, Text = "Create" },
                UseNativeTools = true,
                MaxOutputTokens = 321
            }, false));
        var geminiModeClient = new OpenAiCompatibleClient(
            "https://payload-pin.invalid/v1beta", "Custom",
            null, false, null, false, CustomApiMode.Gemini);
        geminiModeClient.SetModel("payload-pin-model");
        var geminiModePayload = JObject.Parse(
            geminiModeClient.BuildPayload(pinRequest, false));
        check(geminiPayload["contents"] is JArray &&
              (string)((JObject)geminiPayload["systemInstruction"])
                  ["parts"][0]["text"] == "Office context" &&
              geminiPayload["messages"] == null &&
              geminiPayload["model"] == null &&
              (int)((JObject)geminiPayload["generationConfig"])
                  ["maxOutputTokens"] == 321 &&
              ((JArray)geminiPayload["tools"])[0]
                  ["functionDeclarations"] is JArray &&
              (string)((JObject)((JObject)geminiPayload["toolConfig"])
                  ["functionCallingConfig"])["mode"] == "AUTO" &&
              geminiModePayload["contents"] is JArray &&
              geminiModePayload["messages"] == null &&
              geminiModePayload["generationConfig"] == null &&
              (string)((JObject)geminiModePayload["systemInstruction"])
                  ["parts"][0]["text"] == "Office context",
            "coverage-a: gemini adapter + custom-mode payload exact shape");
        var ollamaAdapter = new OllamaAdapter();
        ollamaAdapter.Configure(
            new ProviderCredentials { Model = "payload-pin-model" });
        var ollamaPayload = JObject.Parse(
            ollamaAdapter.BuildPayload(pinRequest));
        var ollamaCapped = JObject.Parse(ollamaAdapter.BuildPayload(
            new ChatRequest
            {
                UserTurn = pinRequest.UserTurn,
                MaxOutputTokens = 222
            }));
        var ollamaMessages = (JArray)ollamaPayload["messages"];
        check((string)ollamaPayload["model"] == "payload-pin-model" &&
              (bool)ollamaPayload["stream"] &&
              (string)ollamaMessages[0]["role"] == "system" &&
              ollamaPayload["options"] == null &&
              (int)((JObject)ollamaCapped["options"])["num_predict"] == 222,
            "coverage-a: ollama payload exact shape, num_predict only when capped");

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
