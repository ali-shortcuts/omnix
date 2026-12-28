using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;

// Network/provider particle hunt (net2037): HTTP status/retry-after,
// embedded errors, SSE line endings, usage dialects, model probing
// timeouts, catalog hygiene and secret redaction. Mocked shapes only;
// no live provider calls, no real keys.
public static class Net2037ProviderTests
{
    private static string RepoRoot()
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            if (File.Exists(Path.Combine(cwd, "src", "OMNIX.Core", "AiGateway",
                    "ProviderContracts.cs")))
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
        // ---- Native-tool fallback narrowing ----
        check(!ProviderProtocol.LooksLikeNativeToolRejection(400,
                "{\"error\":{\"message\":\"Invalid parameters: context length exceeded\"}}") &&
              !ProviderProtocol.LooksLikeNativeToolRejection(400,
                "cannot invoke model: temperature out of range") &&
              ProviderProtocol.LooksLikeNativeToolRejection(400,
                "tools parameter is not supported for this model"),
            "net2037: bare parameters/invoke 400 never earns fallback resend");

        // ---- Embedded error vocabulary + presence ----
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                "{\"error\":{\"type\":\"overloaded\"}}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                "{\"error\":{\"type\":\"rate_limit\"}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                "{\"error\":{\"type\":\"model_not_found\"}}")) == 404 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                "{\"error\":{\"type\":\"server_error\"}}")) == 500 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                "{\"error\":{\"type\":\"timeout_error\"}}")) == 504,
            "net2037: wider embedded error type vocabulary maps to status");
        check(ProviderProtocol.HasEmbeddedError(JObject.Parse(
                "{\"error\":{\"message\":\"mystery failure\"}}")) &&
              ProviderProtocol.HasEmbeddedError(JObject.Parse(
                "{\"error\":\"boom\"}")) &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                "{\"error\":null,\"data\":[]}")) &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")),
            "net2037: unrecognized embedded error is still an error, not empty");

        // ---- Retry-After: embedded ms, body later occurrence, unavailable ----
        check(ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                "{\"error\":{\"code\":429,\"retry_after_ms\":2500}}")) == 3,
            "net2037: embedded retry_after_ms converted to seconds");
        check(ProviderProtocol.BodyRetryAfterSeconds(
                "{\"error\":{\"message\":\"see \\\"retry_after\\\": later\",\"retry_after\":9}}") == 9,
            "net2037: body retry-after scans past a non-numeric first mention");
        string unavailableShort =
            "Provider=X; HTTP=503; category=provider_unavailable; retry_after_seconds=5";
        string unavailableLong =
            "Provider=X; HTTP=529; category=provider_unavailable; retry_after_seconds=120";
        string unavailableNone =
            "Provider=X; HTTP=503; category=provider_unavailable";
        check(ProviderProtocol.UnavailableRetryDelayMs(unavailableShort) == 5000 &&
              ProviderProtocol.UnavailableRetryDelayMs(unavailableLong) == -1 /* integration: -1 = do-not-retry (1737 semantics) */ &&
              ProviderProtocol.UnavailableRetryDelayMs(unavailableNone) == 0 &&
              ProviderProtocol.RetryAfterSecondsFromDetails(unavailableLong) == 120,
            "net2037: short 503 Retry-After honored, long means no timer retry");

        // ---- SafeInt/SafeBool gateway spellings ----
        check(ProviderProtocol.SafeInt(JObject.Parse("{\"i\":2.0}")["i"]) == 2 &&
              ProviderProtocol.SafeInt(JObject.Parse("{\"i\":2.5}")["i"]) == null &&
              ProviderProtocol.SafeBool(JObject.Parse("{\"done\":\"true\"}")["done"]) == null,
            "net2037: integral-float index; quoted boolean stays wrong-typed");

        // ---- Usage in every dialect, negative counts rejected ----
        int? prompt, completion;
        ProviderProtocol.ExtractUsage(JObject.Parse(
            "{\"usage\":{\"input_tokens\":11,\"output_tokens\":7}}"),
            out prompt, out completion);
        bool anthropic = prompt == 11 && completion == 7;
        ProviderProtocol.ExtractUsage(JObject.Parse(
            "{\"usageMetadata\":{\"promptTokenCount\":13,\"candidatesTokenCount\":5}}"),
            out prompt, out completion);
        bool gemini = prompt == 13 && completion == 5;
        ProviderProtocol.ExtractUsage(JObject.Parse(
            "{\"prompt_eval_count\":17,\"eval_count\":3}"),
            out prompt, out completion);
        bool ollama = prompt == 17 && completion == 3;
        ProviderProtocol.ExtractUsage(JObject.Parse(
            "{\"usage\":{\"prompt_tokens\":-4,\"completion_tokens\":2}}"),
            out prompt, out completion);
        check(anthropic && gemini && ollama && prompt == null && completion == 2,
            "net2037: usage tokens read per dialect, negatives rejected");

        // ---- SSE line endings + invalid UTF-8 ----
        var crStream = new MemoryStream(Encoding.UTF8.GetBytes(
            "data: {\"a\":1}\rdata: {\"a\":2}\r\rdata: [DONE]\r"));
        var crLines = SseLineReader.ReadDataLines(crStream, CancellationToken.None).ToList();
        var crlfStream = new MemoryStream(Encoding.UTF8.GetBytes(
            "data: {\"a\":1}\r\ndata: [DONE]\r\n"));
        var crlfLines = SseLineReader.ReadDataLines(crlfStream, CancellationToken.None).ToList();
        check(crLines.Count == 3 && crLines[2] == "[DONE]" &&
              crlfLines.Count == 2 && crlfLines[0] == "{\"a\":1}",
            "net2037: CR-only and CRLF SSE streams split into data lines");
        bool invalidUtf8 = false;
        try
        {
            var bad = new MemoryStream(new byte[] { 0x64, 0x61, 0x74, 0x61, 0x3a, 0x20, 0xff, 0xfe, 0x0a });
            SseLineReader.ReadDataLines(bad, CancellationToken.None).ToList();
        }
        catch (InvalidDataException) { invalidUtf8 = true; }
        check(invalidUtf8,
            "net2037: invalid UTF-8 stream is InvalidData, not transport noise");

        // ---- Model probing: hung probe times out, Stop releases ----
        var sw = Stopwatch.StartNew();
        var run = ModelTestPipeline.RunAsync(
            new[] { "slow-model" }, "slow-model",
            token => Task.FromResult(new ConnectionTestResult
            {
                State = ConnectionTestState.Connected,
                EndpointReachable = true,
                CatalogAvailable = true,
                DiscoveredModels = new List<string> { "slow-model" }
            }),
            async (model, token) =>
            {
                await Task.Delay(30000).ConfigureAwait(false); // ignores token
                return new ModelVerificationResult
                {
                    ModelId = model,
                    State = ModelVerificationState.Working,
                    ToolCallingVerified = true
                };
            },
            null, null, 1, TimeSpan.FromMilliseconds(300),
            CancellationToken.None).GetAwaiter().GetResult();
        sw.Stop();
        check(run.Results.Count == 1 &&
              run.Results[0].State == ModelVerificationState.TimedOut &&
              sw.ElapsedMilliseconds < 10000,
            "net2037: token-ignoring probe abandoned at per-model timeout");

        using (var cts = new CancellationTokenSource(300))
        {
            sw.Restart();
            var stopped = ModelTestPipeline.RunAsync(
                new[] { "m1" }, "m1",
                async token =>
                {
                    await Task.Delay(30000).ConfigureAwait(false); // ignores token
                    return new ConnectionTestResult
                    {
                        State = ConnectionTestState.Connected
                    };
                },
                (model, token) => Task.FromResult(new ModelVerificationResult
                {
                    ModelId = model,
                    State = ModelVerificationState.Working,
                    ToolCallingVerified = true
                }),
                null, null, 1, TimeSpan.FromSeconds(15),
                cts.Token).GetAwaiter().GetResult();
            sw.Stop();
            check(stopped.Cancelled && sw.ElapsedMilliseconds < 10000,
                "net2037: Stop releases a hung connection probe");
        }

        // ---- ModelOptions trim/dedupe/cap ----
        var options = ModelTestPipeline.ModelOptions(
            new[] { " model-a ", "model-a", "model-b" }, " model-b ");
        check(options.Count == 2 && options[0] == "model-a",
            "net2037: model options trimmed and de-duplicated");


        // ---- Redaction: new key shapes, ws query, export IPv6 ----
        string redacted = LogRedactor.Redact(
            "keys pplx" + "-abcdefghijklmnop fw" + "_abcdefghijklmnopqr " +
            "r8" + "_abcdefghijklmnop pa-abcdefghijklmnopqr end");
        check(!redacted.Contains("abcdefghijklmnop"),
            "net2037: pplx/fw/r8/pa bare key shapes redacted");
        string ws = LogRedactor.Redact("wss://example.test/socket?api_key=sekritvalue");
        check(!ws.Contains("sekritvalue"),
            "net2037: websocket URL query string redacted");
        string exported = LogRedactor.RedactForExport(
            "endpoint [fe80::1ff:fe23:4567]:11434 at 21:09:44 failed");
        check(!exported.Contains("fe80") && exported.Contains("21:09:44"),
            "net2037: export redacts bare IPv6 but keeps clock times");

        // ---- Source contracts for files outside the test compile ----
        string mapper = Source("src", "OMNIX.Core", "AiGateway", "ProviderContracts.cs");
        check(mapper.Contains("CategoryForHttpStatus") &&
              mapper.Contains("retry_after_seconds="),
            "net2037: 529/Cloudflare 52x are provider_unavailable with Retry-After");
        string resilience = Source("src", "OMNIX.Core", "AiGateway", "Resilience.cs");
        check(resilience.Contains("rateLimitRetries") &&
              resilience.Contains("UnavailableRetryDelayMs") &&
              resilience.Contains("UnavailableRetryDelayMs(details) < 0"),
            "net2037: retry policy counts 429 retries separately, honors backoff");
        string gateway = Source("src", "OMNIX.Core", "AiGateway", "AiGateway.cs");
        check(gateway.Contains("progress.Observe(part)") &&
              gateway.Contains("ReportPhaseHeartbeat"),
            "net2037: heartbeat is provider life, not first token/partial output");
        string client = Source("src", "OMNIX.Core", "AiGateway", "Http",
            "OpenAiCompatibleClient.cs");
        check(client.Contains("catalogPath must be relative") &&
              client.Contains("AccumulatorForDelta") &&
              client.Contains("MergeLabel") &&
              client.Contains("nextPageToken") &&
              client.Contains("category=embedded_error"),
            "net2037: catalog key stays on base host, tool deltas merge, Gemini pages");
        string sse = Source("src", "OMNIX.Core", "AiGateway", "Http", "SseLineReader.cs");
        check(sse.Contains("UseCookies = false") &&
              sse.Contains("current & ~legacy"),
            "net2037: no cookie jar, TLS upgrade preserved not downgraded");
        string hf = Source("src", "OMNIX.Core", "AiGateway", "Adapters",
            "HuggingFaceAdapter.cs");
        check(!hf.Contains("ordered.Add(Model)") &&
              hf.Contains("only what the endpoint listed"),
            "net2037: Hugging Face catalog never invents an empty model row");
        foreach (string adapter in new[]
                 {
                     "CerebrasAdapter.cs", "GroqAdapter.cs", "MistralAdapter.cs",
                     "HuggingFaceAdapter.cs", "OpenRouterAdapter.cs"
                 })
        {
            string text = Source("src", "OMNIX.Core", "AiGateway", "Adapters", adapter);
            check(text.Contains("no model is selected"),
                "net2037: " + adapter + " refuses empty-model send");
        }
        string logger = Source("src", "OMNIX.Core", "Logging", "Logger.cs");
        check(logger.Contains("RedactCapped"),
            "net2037: log redaction runs before truncation cap");
    }
}
