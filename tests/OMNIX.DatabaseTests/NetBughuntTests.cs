using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;

// Network/provider bug-hunt lane (2026-12-22 night): SSE multi-line data
// and CR line endings (W3C event-stream), tracker terminal variants,
// reasoning-field variants, object-form tool arguments, catalog shapes,
// Retry-After on provider_unavailable, native-tool rejection narrowing.
// Mocked shapes only; no live provider calls. Wiring that lives in files
// not compiled into this test assembly is source-contract checked.
public static class NetBughuntTests
{
    private static List<string> Data(string sse)
    {
        return SseLineReader.ReadDataLines(
            new MemoryStream(Encoding.UTF8.GetBytes(sse)),
            CancellationToken.None).ToList();
    }

    private static string Source(string relative)
    {
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 8 && dir != null; i++)
        {
            string candidate = Path.Combine(dir, relative);
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
            dir = Path.GetDirectoryName(dir);
        }
        dir = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && dir != null; i++)
        {
            string candidate = Path.Combine(dir, relative);
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
            dir = Path.GetDirectoryName(dir);
        }
        return "";
    }

    public static void Run(Action<bool, string> check)
    {
        // ---- SSE framing ----
        var multi = Data("data: {\"choices\":[{\"delta\":\n" +
                         "data: {\"content\":\"hi\"}}]}\n\ndata: [DONE]\n\n");
        check(multi.Count == 2 && multi[0].Contains("\"content\":\"hi\"") &&
              multi[1] == "[DONE]",
            "net: SSE multi-line data event joined, not split into malformed fragments");
        var consecutive = Data("data: {\"a\":1}\ndata: {\"b\":2}\ndata: [DONE]\n");
        check(consecutive.Count == 3 && consecutive[0] == "{\"a\":1}",
            "net: weak gateway consecutive complete data lines stay separate events");
        var cr = Data("data: {\"a\":1}\r\rdata: [DONE]\r\r");
        check(cr.Count == 2 && cr[1] == "[DONE]",
            "net: SSE CR-only line endings parsed");
        var nd = SseLineReader.ReadNdjsonLines(new MemoryStream(
                Encoding.UTF8.GetBytes("{\"a\":1}\r{\"done\":true}\r")),
            CancellationToken.None).ToList();
        check(nd.Count == 2, "net: NDJSON CR line endings parsed");
        var splitString = Data("data: {\"t\":\"a}b\n" +
                               "data: c\"}\n\ndata: [DONE]\n");
        check(splitString.Count == 2 && splitString[0].Contains("a}b"),
            "net: SSE split inside JSON string with brace still accumulates");

        // ---- Tracker terminal variants ----
        JObject chunk;
        var lower = new ProviderStreamTracker();
        check(lower.Observe("[done]", out chunk) == ProviderStreamEvent.Terminal &&
              lower.IsComplete,
            "net: tracker accepts lowercase [done] as terminal");
        var deltaFinish = new ProviderStreamTracker();
        check(deltaFinish.Observe(
                "{\"choices\":[{\"delta\":{\"content\":\"x\",\"finish_reason\":\"length\"}}]}",
                out chunk) == ProviderStreamEvent.Terminal &&
              deltaFinish.FinishReason == "length",
            "net: tracker finish_reason nested in delta is terminal + length");

        // ---- Reasoning variants ----
        check(ProviderProtocol.ExtractReasoningText(JObject.Parse(
                "{\"reasoning_content\":\"a\"}")) == "a" &&
              ProviderProtocol.ExtractReasoningText(JObject.Parse(
                "{\"reasoning\":\"b\"}")) == "b" &&
              ProviderProtocol.ExtractReasoningText(JObject.Parse(
                "{\"thinking\":\"c\"}")) == "c" &&
              ProviderProtocol.ExtractReasoningText(JObject.Parse(
                "{\"thinking_content\":\"d\"}")) == "d" &&
              ProviderProtocol.ExtractReasoningText(JObject.Parse(
                "{\"reasoning_details\":[{\"type\":\"reasoning.text\",\"text\":\"e\"}]}")) == "e" &&
              ProviderProtocol.ExtractReasoningText(JObject.Parse(
                "{\"content\":\"visible\"}")) == null,
            "net: reasoning/thinking field variants extracted, content is not reasoning");

        // ---- Object-form tool arguments ----
        check(ProviderProtocol.ToolArgumentsJson(
                JObject.Parse("{\"x\":1}")) == "{\"x\":1}" &&
              ProviderProtocol.ToolArgumentsJson(new JValue("{\"x\":2}")) == "{\"x\":2}" &&
              ProviderProtocol.ToolArgumentsJson(null) == null &&
              ProviderProtocol.ToolArgumentsJson(new JValue(42)) == null,
            "net: tool arguments object form kept, scalar/absent rejected");

        // ---- Catalog shapes ----
        var models = ProviderProtocol.ParseDataModels(JObject.Parse(
            "{\"models\":[{\"id\":\"m1\"},{\"name\":\"m2\"},\"m3\"]}"));
        check(models.Count == 3 && models[2] == "m3",
            "net: catalog {models:[id/name/string]} shapes read");
        var models2 = ProviderProtocol.ParseDataModels(JObject.Parse(
            "{\"data\":[\"m1\",{\"id\":\" m2 \"},{\"id\":\"m1\"}]}"));
        check(models2.Count == 2 && models2[1] == "m2",
            "net: catalog string entries, ids trimmed and deduped");

        // ---- Native-tool rejection narrowing ----
        check(!ProviderProtocol.LooksLikeNativeToolRejection(400,
                "{\"error\":{\"message\":\"Invalid parameters: temperature out of range\"}}") &&
              !ProviderProtocol.LooksLikeNativeToolRejection(400,
                "{\"error\":{\"message\":\"cannot invoke model: overloaded\"}}") &&
              ProviderProtocol.LooksLikeNativeToolRejection(400,
                "tools are not supported for this model"),
            "net: bare parameters/invoke 400 does not earn text-protocol resend");

        // ---- Retry-After on provider_unavailable ----
        check(ProviderProtocol.ServerRetryDelayMs(
                "Provider=X; HTTP=503; category=provider_unavailable; retry_after_seconds=5; provider_response_body=REDACTED") == 5000 &&
              ProviderProtocol.ServerRetryDelayMs(
                "Provider=X; HTTP=529; category=provider_unavailable; retry_after_seconds=120; provider_response_body=REDACTED") == -1 &&
              ProviderProtocol.ServerRetryDelayMs(
                "Provider=X; HTTP=503; category=provider_unavailable; provider_response_body=REDACTED") == 0 &&
              ProviderProtocol.ServerRetryDelayMs(
                "Provider=X; HTTP=400; category=request_rejected; retry_after_seconds=5") == 0,
            "net: 503/529 Retry-After honored, long value vetoes retry");

        // ---- Base URL double slash ----
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                "https://example.com//v1/", CustomApiMode.OpenAi) ==
              "https://example.com/v1",
            "net: pasted double-slash base URL collapsed");

        // ---- Wiring source contracts (files outside this assembly) ----
        string mapper = Source("src/OMNIX.Core/AiGateway/ProviderContracts.cs");
        check(mapper.Contains("CategoryForHttpStatus") &&
              mapper.Contains("redirect_not_followed"),
            "net: HTTP 529 maps to provider_unavailable, 3xx named redirect");
        string resilience = Source("src/OMNIX.Core/AiGateway/Resilience.cs");
        check(resilience.Contains("ServerRetryDelayMs"),
            "net: RetryPolicy honors server Retry-After / long-value veto");
        string client = Source("src/OMNIX.Core/AiGateway/Http/OpenAiCompatibleClient.cs");
        check(client.Contains("never picks one automatically") &&
              client.Contains("ToolArgumentsJson") &&
              client.Contains("deadline.CancelAfter(TimeSpan.FromSeconds(60))") &&
              client.Contains("IsNvidia ? NvidiaMaxTokens"),
            "net: client empty-model guard, object args, catalog deadline, NVIDIA cap");
        // Regression (v0.2 CI round 3): OpenAI streaming tool_calls
        // deltas decoded arguments but never appended them, so native
        // streamed calls materialized argument-less. All three
        // streaming dialects (Anthropic, OpenAI, legacy) must append.
        int appends = client.Split(new[]{"AppendToolArguments(acc,"},
            StringSplitOptions.None).Length - 1;
        // net0737: Anthropic deltas append via AnthropicInput
        // seed/delta arbitration instead of AppendToolArguments.
        if (client.Contains("AnthropicInput.AppendDelta(partial)"))
            appends++;
        check(appends >= 3,
            "net: streamed tool arguments appended in every dialect");
        string ollama = Source("src/OMNIX.Core/AiGateway/Adapters/OllamaAdapter.cs");
        string gemini = Source("src/OMNIX.Core/AiGateway/Adapters/GeminiAdapter.cs");
        check(ollama.Contains("onDelta(null)") &&
              gemini.Contains("onDelta(null)"),
            "net: Ollama/Gemini thinking chunks heartbeat the gateway watchdog");
        string hf = Source("src/OMNIX.Core/AiGateway/Adapters/HuggingFaceAdapter.cs");
        check(!hf.Contains("ordered.Add(Model)") &&
              hf.Contains("Take(MaxModels)"),
            "net: Hugging Face catalog never invents empty model, cap respected");
    }
}
