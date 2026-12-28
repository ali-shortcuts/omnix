using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Security;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Lane-3 provider/security audit (v0.2): embedded 402/429 errors inside
// HTTP-200/stream bodies, body Retry-After, proxy bypass for loopback/LAN
// vs public cloud, SSRF zone-id/reserved/site-local, typed-schema object
// properties, log redaction for cookies/AQ keys, DPAPI key-storage trim.
// Mocked shapes only; no live provider calls.
public static class LaneProviderTests
{
    private sealed class FakeProtector : ISettingsProtector
    {
        public byte[] Protect(byte[] plain)
        {
            var result = new byte[plain.Length + 1];
            result[0] = 0xA5;
            for (int i = 0; i < plain.Length; i++) result[i + 1] = (byte)(plain[i] ^ 0x5A);
            return result;
        }
        public byte[] Unprotect(byte[] protectedBytes)
        {
            var result = new byte[protectedBytes.Length - 1];
            for (int i = 0; i < result.Length; i++) result[i] = (byte)(protectedBytes[i + 1] ^ 0x5A);
            return result;
        }
    }

    public static void Run(Action<bool, string> check)
    {
        // ---- Embedded error status (200 body / stream chunk) ----
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                "{\"error\":{\"code\":429,\"message\":\"slow down\"}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                "{\"error\":{\"code\":\"402\",\"message\":\"no credit\"}}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                "{\"error\":{\"code\":503}}")) == 503,
            "lane: embedded numeric/string error codes keep 402/429/503");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                "{\"type\":\"error\",\"error\":{\"type\":\"overloaded_error\"}}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                "{\"error\":{\"type\":\"rate_limit_error\"}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                "{\"error\":{\"type\":\"insufficient_credits\"}}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                "{\"error\":{\"status\":\"RESOURCE_EXHAUSTED\",\"code\":429}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                "{\"error\":{\"status\":\"PERMISSION_DENIED\"}}")) == 403,
            "lane: Anthropic/Gemini embedded error types map to status");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                "{\"choices\":[{\"finish_reason\":\"error\",\"error\":{\"code\":429}}]}")) == 429,
            "lane: OpenRouter choices[0].error embedded status read");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")) == null &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                "{\"error\":\"model not found\"}")) == null &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                "{\"error\":{\"code\":200}}")) == null &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                "{\"error\":{\"code\":99999}}")) == null &&
              ProviderProtocol.EmbeddedErrorStatus(null) == null,
            "lane: no/invalid embedded error stays null (no invented status)");

        // Stream tracker surfaces the embedded status for the mapper.
        var tracker = new ProviderStreamTracker();
        JObject chunk;
        var ev = tracker.Observe(
            "{\"error\":{\"code\":402,\"message\":\"empty\"}}", out chunk);
        check(ev == ProviderStreamEvent.Error && tracker.LastErrorStatus == 402,
            "lane: stream error chunk carries embedded 402 to caller");
        var tracker2 = new ProviderStreamTracker();
        tracker2.Observe("{\"error\":\"boom\"}", out chunk);
        check(tracker2.LastErrorStatus == null,
            "lane: plain-text stream error has no invented status");

        // ---- Retry-After embedded / in body ----
        check(ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                "{\"error\":{\"code\":429,\"retry_after_seconds\":12}}")) == 12 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                "{\"error\":{\"code\":429,\"retry_after\":2.2}}")) == 3 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                "{\"error\":{\"code\":429,\"retry_after_seconds\":99999}}")) == 3600 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                "{\"error\":{\"code\":429}}")) == null,
            "lane: embedded retry-after parsed, ceiled and capped");
        check(ProviderProtocol.BodyRetryAfterSeconds(
                "{\"error\":{\"message\":\"x\",\"retry_after_seconds\":45}}") == 45 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                "{\"retry_after\": \"7\"}") == 7 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                "{\"error\":{\"message\":\"retry later\"}}") == null &&
              ProviderProtocol.BodyRetryAfterSeconds(
                "{\"retry_after_ms\":5000}") == 5 &&
              ProviderProtocol.BodyRetryAfterSeconds(null) == null,
            "lane: body retry-after extracted without copying body");
        // End-to-end policy: body retry-after feeds the existing decisions.
        int? bodyRetry = ProviderProtocol.BodyRetryAfterSeconds(
            "{\"error\":{\"retry_after_seconds\":120}}");
        string details = "Provider=X; HTTP=429; category=rate_limit_or_quota" +
            "; retry_after_seconds=" + bodyRetry.Value;
        check(ProviderProtocol.ImmediateCooldownSeconds(details) == 120 &&
              ProviderProtocol.RateLimitRetryDelayMs(details) == 0,
            "lane: long body retry-after opens cooldown, never auto-retries");

        // ---- Proxy bypass: loopback/private-LAN vs public cloud ----
        check(HttpClientFactory.ShouldBypassProxy("http://localhost:11434") &&
              HttpClientFactory.ShouldBypassProxy("http://127.0.0.1:1234/v1") &&
              HttpClientFactory.ShouldBypassProxy("http://[::1]:8080/v1") &&
              HttpClientFactory.ShouldBypassProxy("http://192.168.1.50:8080/v1") &&
              HttpClientFactory.ShouldBypassProxy("http://10.0.0.5/v1") &&
              HttpClientFactory.ShouldBypassProxy("http://mybox.local:8080/v1") &&
              HttpClientFactory.ShouldBypassProxy("http://ollama-box:11434"),
            "lane: loopback/private-LAN endpoints bypass system proxy");
        check(!HttpClientFactory.ShouldBypassProxy("https://ai-gateway.kilo.ai/api/v1") &&
              !HttpClientFactory.ShouldBypassProxy("https://integrate.api.nvidia.com/v1") &&
              !HttpClientFactory.ShouldBypassProxy("https://api.cloudflare.com/client/v4") &&
              !HttpClientFactory.ShouldBypassProxy("https://generativelanguage.googleapis.com/v1beta") &&
              !HttpClientFactory.ShouldBypassProxy(null) &&
              !HttpClientFactory.ShouldBypassProxy("not a url"),
            "lane: public cloud endpoints keep system proxy");

        // ---- SSRF: zone id, reserved, site-local ----
        check(EndpointPolicy.IsMetadataHost("fe80::1%eth0") &&
              EndpointPolicy.IsMetadataHost("fe80::1%25eth0"),
            "lane: IPv6 zone id cannot hide link-local target");
        Uri uri; EndpointClass cls; EndpointError err;
        check(!EndpointPolicy.TryValidateCustomEndpoint(
                "http://[fe80::1%25eth0]/v1", out uri, out cls, out err) &&
              err == EndpointError.MetadataBlocked,
            "lane: zoned link-local endpoint blocked at validation");
        check(EndpointPolicy.IsMetadataHost("255.255.255.255") &&
              EndpointPolicy.IsMetadataHost("240.0.0.1") &&
              EndpointPolicy.IsMetadataHost("192.0.0.170") &&
              EndpointPolicy.IsMetadataHost("::ffff:255.255.255.255"),
            "lane: reserved/broadcast/special-purpose IPv4 blocked");
        check(EndpointPolicy.Classify("fec0::1") == EndpointClass.PrivateLan &&
              EndpointPolicy.TryValidateCustomEndpoint(
                "http://[fec0::1]/v1", out uri, out cls, out err) &&
              cls == EndpointClass.PrivateLan,
            "lane: site-local IPv6 classifies PrivateLan, not Public");

        // ---- Typed schemas: object schemas carry properties ----
        var openAi = ToolSchemas.BuildOpenAiTools();
        var buildDb = openAi.OfType<JObject>().First(t =>
            (string)t.SelectToken("function.name") == "build_database");
        check(buildDb.SelectToken("function.parameters.properties.spec.properties") is JObject &&
              buildDb.SelectToken("function.parameters.properties.spec.additionalProperties") != null,
            "lane: OpenAI object arg schema carries properties member");
        var plan = openAi.OfType<JObject>().First(t =>
            (string)t.SelectToken("function.name") == "submit_execution_plan");
        check(plan.SelectToken("function.parameters.properties.steps.items.properties") is JObject,
            "lane: OpenAI array-of-object items carry properties member");
        var gemini = ToolSchemas.BuildGeminiTools();
        var gBuildDb = gemini.OfType<JObject>().First(t =>
            (string)t["name"] == "build_database");
        var gPlan = gemini.OfType<JObject>().First(t =>
            (string)t["name"] == "submit_execution_plan");
        var gTable = gemini.OfType<JObject>().First(t =>
            (string)t["name"] == "create_data_table");
        check(gBuildDb.SelectToken("parameters.properties.spec.properties") is JObject &&
              gPlan.SelectToken("parameters.properties.steps.items.properties") is JObject &&
              gTable.ToString().IndexOf("\"OBJECT\"", StringComparison.Ordinal) >= 0,
            "lane: Gemini object schemas carry properties member");

        // ---- Transport redaction: cookies + AQ keys ----
        string cookie = LogRedactor.Redact("Cookie: session=abc123secret; theme=dark");
        check(cookie.IndexOf("abc123secret", StringComparison.Ordinal) < 0 &&
              cookie.IndexOf("<redacted>", StringComparison.Ordinal) >= 0,
            "lane: Cookie header redacted from logs");
        string setCookie = LogRedactor.Redact("Set-Cookie: sid=xyzsecretvalue; HttpOnly");
        check(setCookie.IndexOf("xyzsecretvalue", StringComparison.Ordinal) < 0,
            "lane: Set-Cookie header redacted from logs");
        string aq = LogRedactor.Redact("key AQ" + ".Ab8RN6ExampleKeyValue1234567890 end");
        check(aq.IndexOf("Ab8RN6ExampleKeyValue", StringComparison.Ordinal) < 0,
            "lane: AQ-form Google API key redacted from logs");
        string auth = LogRedactor.Redact("Authorization: Bearer abcdefgh12345678");
        check(auth.IndexOf("abcdefgh12345678", StringComparison.Ordinal) < 0,
            "lane: Authorization still redacted after pattern insertion");

        // ---- DPAPI key storage: trim + id cap, never plaintext ----
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-lane-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "settings.dat");
        using (var host = new SettingsManager(path, false, new FakeProtector()))
        {
            host.SetApiKey(" kilo ", "  sk-lane-test-key  ");
            check(host.GetApiKey("kilo") == "sk-lane-test-key",
                "lane: stored API key trimmed, provider id trimmed");
            check(!File.ReadAllText(path).Contains("sk-lane-test-key"),
                "lane: API key never plaintext on disk");
            host.SetApiKey(new string('x', 65), "sk-should-not-store");
            check(host.GetApiKey(new string('x', 65)) == null,
                "lane: overlong provider id not stored (would vanish on reload)");
            host.SetApiKey("kilo", "   ");
            check(host.GetApiKey("kilo") == null && !host.HasApiKey("kilo"),
                "lane: whitespace-only key clears stored key");
        }
        using (var host2 = new SettingsManager(path, false, new FakeProtector()))
        {
            check(host2.GetApiKey("kilo") == null,
                "lane: cleared key stays cleared after reload");
        }
    }
}
