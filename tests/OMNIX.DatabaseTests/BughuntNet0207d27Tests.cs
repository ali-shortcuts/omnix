using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;

// Providers bug-hunt lane (2026-12-27 02:07): fresh hunt,
// shapes real providers actually send (Cohere/Groq/Bedrock
// usage, Google/Bedrock error types, Replicate/HF catalogs,
// epoch rate-limit resets, SSE BOM).
public static class BughuntNet0207d27Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }
    private static bool Usage(string json, int prompt, int completion)
    {
        int? p, c;
        ProviderProtocol.ExtractUsage(J(json), out p, out c);
        return p == prompt && c == completion;
    }
    private static int? Err(string json)
    {
        return ProviderProtocol.EmbeddedErrorStatus(J(json));
    }

    public static void Run(Action<bool, string> check)
    {
        // G1 usage: Cohere v2 usage.tokens / billed_units,
        // Cohere v1 meta.tokens, Groq x_groq.usage, Bedrock
        // Converse cacheRead/cacheWriteInputTokens (excluded
        // from inputTokens like Anthropic cache fields).
        check(Usage("{\"usage\":{\"billed_units\":{\"input_tokens\":10," +
                    "\"output_tokens\":4},\"tokens\":{\"input_tokens\":12," +
                    "\"output_tokens\":5}}}", 12, 5),
            "net0207d27 usage: cohere usage.tokens read");
        check(Usage("{\"usage\":{\"billed_units\":{\"input_tokens\":10," +
                    "\"output_tokens\":4}}}", 10, 4),
            "net0207d27 usage: cohere billed_units fallback");
        check(Usage("{\"meta\":{\"api_version\":{\"version\":\"1\"}," +
                    "\"billed_units\":{\"input_tokens\":7,\"output_tokens\":2}," +
                    "\"tokens\":{\"input_tokens\":9,\"output_tokens\":3}}}", 9, 3),
            "net0207d27 usage: cohere v1 meta.tokens read");
        check(Usage("{\"x_groq\":{\"id\":\"req_1\",\"usage\":" +
                    "{\"prompt_tokens\":11,\"completion_tokens\":6," +
                    "\"total_tokens\":17}}}", 11, 6),
            "net0207d27 usage: groq x_groq.usage read");
        check(Usage("{\"usage\":{\"inputTokens\":10,\"outputTokens\":5," +
                    "\"cacheReadInputTokens\":7," +
                    "\"cacheWriteInputTokens\":3}}", 20, 5),
            "net0207d27 usage: bedrock cache camelCase added");
        check(Usage("{\"usage\":{\"prompt_tokens\":10,\"completion_tokens\":5," +
                    "\"prompt_tokens_details\":{\"cached_tokens\":8}}}", 10, 5),
            "net0207d27 usage guard: openai cached subset not added");
        check(Usage("{\"usage\":{\"input_tokens\":10,\"output_tokens\":5}," +
                    "\"x_groq\":{\"usage\":{\"prompt_tokens\":99," +
                    "\"completion_tokens\":99}}}", 10, 5),
            "net0207d27 usage guard: top-level beats x_groq");

        // G2 error verdicts: Google RPC status names and
        // Bedrock exception names a gateway relays verbatim.
        check(Err("{\"error\":{\"code\":504,\"status\":\"DEADLINE_EXCEEDED\"}}") == 504,
            "net0207d27 error guard: google code+status");
        check(Err("{\"error\":{\"status\":\"DEADLINE_EXCEEDED\",\"message\":\"x\"}}") == 504,
            "net0207d27 error: google DEADLINE_EXCEEDED verdict");
        check(Err("{\"error\":{\"status\":\"UNAVAILABLE\",\"message\":\"x\"}}") == 503,
            "net0207d27 error: google UNAVAILABLE verdict");
        check(Err("{\"error\":{\"status\":\"ABORTED\",\"message\":\"x\"}}") == 409,
            "net0207d27 error: google ABORTED verdict");
        check(Err("{\"error\":{\"status\":\"ALREADY_EXISTS\",\"message\":\"x\"}}") == 409,
            "net0207d27 error: google ALREADY_EXISTS verdict");
        check(Err("{\"error\":{\"status\":\"OUT_OF_RANGE\",\"message\":\"x\"}}") == 400,
            "net0207d27 error: google OUT_OF_RANGE verdict");
        check(Err("{\"error\":{\"status\":\"DATA_LOSS\",\"message\":\"x\"}}") == 500,
            "net0207d27 error: google DATA_LOSS verdict");
        check(Err("{\"error\":{\"status\":\"FAILED_PRECONDITION\",\"message\":\"x\"}}") == 400,
            "net0207d27 error: google FAILED_PRECONDITION verdict");
        check(Err("{\"error\":{\"type\":\"ModelNotReadyException\"}}") == 503,
            "net0207d27 error: bedrock ModelNotReadyException verdict");
        check(Err("{\"error\":{\"type\":\"ModelStreamErrorException\"}}") == 500,
            "net0207d27 error: bedrock ModelStreamErrorException verdict");
        check(Err("{\"error\":{\"type\":\"InternalServerException\"}}") == 500,
            "net0207d27 error: bedrock InternalServerException verdict");
        check(Err("{\"error\":{\"type\":\"ServiceUnavailableException\"}}") == 503,
            "net0207d27 error guard: bedrock ServiceUnavailableException");

        // G3 catalog: Replicate results[{owner,name}] is
        // owner/name; HF modelId; Bedrock modelSummaries.
        var rep = ProviderProtocol.ParseDataModels(J(
            "{\"results\":[{\"owner\":\"meta\",\"name\":\"llama-3\"}," +
            "{\"owner\":\"openai\",\"name\":\"gpt-x\"}],\"next\":null}"));
        check(rep.Count == 2 && rep[0] == "meta/llama-3",
            "net0207d27 catalog: replicate results owner/name: " +
            string.Join(",", rep));
        var hf = ProviderProtocol.ParseDataModels(J(
            "{\"data\":[{\"modelId\":\"org/model-a\"},{\"id\":\"org/model-b\"}]}"));
        check(hf.Count == 2 && hf[0] == "org/model-a",
            "net0207d27 catalog: hf modelId entry: " + string.Join(",", hf));
        var br = ProviderProtocol.ParseDataModels(J(
            "{\"modelSummaries\":[{\"modelId\":\"anthropic.claude-x\"}," +
            "{\"modelId\":\"amazon.titan-y\"}]}"));
        check(br.Count == 2,
            "net0207d27 catalog: bedrock modelSummaries: " +
            string.Join(",", br));
        var own = ProviderProtocol.ParseDataModels(J(
            "{\"data\":[{\"id\":\"real\",\"owner\":\"o\",\"name\":\"n\"}]}"));
        check(own.Count == 1 && own[0] == "real",
            "net0207d27 catalog guard: id wins over owner/name");
        var cf = ProviderProtocol.ParseDataModels(J(
            "{\"result\":[{\"name\":\"@cf/meta/llama\"}],\"success\":true}"));
        check(cf.Count == 1,
            "net0207d27 catalog guard: cloudflare result name");

        // G4 rate-limit reset: epoch seconds/ms (some
        // gateways send x-ratelimit-reset as epoch, not a
        // delta) and HTTP-date; small plain stays a delta.
        var now = new DateTimeOffset(2026, 12, 27, 2, 0, 0, TimeSpan.Zero);
        long epoch = now.AddSeconds(120).ToUnixTimeSeconds();
        check(ProviderProtocol.ParseRateLimitResetSeconds(
                  epoch.ToString(), now) == 120,
            "net0207d27 reset: epoch seconds read as instant");
        check(ProviderProtocol.ParseRateLimitResetSeconds(
                  (epoch * 1000).ToString(), now) == 120,
            "net0207d27 reset: epoch milliseconds read as instant");
        check(ProviderProtocol.ParseRateLimitResetSeconds("120", now) == 120,
            "net0207d27 reset guard: plain delta stays delta");
        check(ProviderProtocol.ParseRateLimitResetSeconds(
                  "Sun, 27 Dec 2026 02:02:00 GMT", now) == 120,
            "net0207d27 reset: HTTP-date read");
        check(ProviderProtocol.ParseRateLimitResetSeconds(
                  (epoch - 7200).ToString(), now) == 0,
            "net0207d27 reset guard: past epoch is due now");
        check(ProviderProtocol.ParseRateLimitResetSeconds("6m0s", now) == 360,
            "net0207d27 reset guard: go duration");

        // G5 SSE: UTF-8 BOM before first data: line and
        // BOM-only keepalive lines must not lose the chunk.
        var lines = new List<string>(SseLineReader.ReadDataLines(
            new MemoryStream(Encoding.UTF8.GetBytes(
                "\uFEFFdata: {\"choices\":[{\"delta\":{\"content\":\"hi\"}}]}\n\n" +
                "data: [DONE]\n\n")),
            CancellationToken.None));
        check(lines.Count == 2 && lines[0].Contains("hi") &&
              lines[1] == "[DONE]",
            "net0207d27 sse: BOM before first data line: " +
            string.Join("|", lines));

        // G6 finish/tool guards: real verdict spellings.
        check(ProviderProtocol.NormalizeFinishReason("TOOL_CALL") ==
              ProviderProtocol.FinishToolCalls &&
              ProviderProtocol.NormalizeFinishReason("FINISH_REASON_SAFETY") ==
              ProviderProtocol.FinishContentFilter,
            "net0207d27 finish guard: cohere/gemini spellings");
        var calls = ProviderProtocol.ParseOpenAiToolCallParts(J(
            "{\"choices\":[{\"message\":{\"tool_calls\":[{\"id\":\"c1\"," +
            "\"type\":\"function\",\"function\":{\"name\":\"f\"," +
            "\"arguments\":{\"x\":1}}}]}}]}"));
        check(calls.Count == 1 && calls[0].Name == "f" &&
              calls[0].Arguments.Contains("\"x\""),
            "net0207d27 tool guard: mistral object arguments");
    }
}
