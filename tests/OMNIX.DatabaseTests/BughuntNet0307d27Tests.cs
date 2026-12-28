using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;

// Providers bug-hunt lane (2026-12-27 03:07): fresh hunt skipped
// last cycle. Real provider shapes: Bedrock __type errors,
// llama.cpp timings usage, Azure/Vertex/Cohere catalogs, SSE
// multi-line/CR edges, Go/ISO retry delays, settings dock
// migration case, Cohere/Bedrock content nests.
public static class BughuntNet0307d27Tests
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
    private static List<string> Sse(string raw)
    {
        return new List<string>(SseLineReader.ReadDataLines(
            new MemoryStream(Encoding.UTF8.GetBytes(raw)),
            CancellationToken.None));
    }

    public static void Run(Action<bool, string> check)
    {
        // G1 error: Bedrock/AWS JSON errors carry the verdict in
        // a top-level __type, often namespaced with '#'.
        check(Err("{\"__type\":\"ThrottlingException\",\"message\":\"slow\"}") == 429,
            "net0307d27 error: bedrock __type ThrottlingException");
        check(Err("{\"__type\":\"com.amazonaws.bedrock#ValidationException\"," +
                  "\"message\":\"bad\"}") == 400,
            "net0307d27 error: bedrock namespaced __type Validation");
        check(Err("{\"__type\":\"AccessDeniedException\",\"message\":\"no\"}") == 403,
            "net0307d27 error: bedrock __type AccessDenied");
        check(Err("{\"__type\":\"ServiceUnavailableException\"}") == 503,
            "net0307d27 error: bedrock __type ServiceUnavailable");
        check(Err("{\"__type\":\"ModelTimeoutException\"}") == 504,
            "net0307d27 error: bedrock __type ModelTimeout");
        check(Err("{\"__type\":\"InternalServerException\"}") == 500,
            "net0307d27 error: bedrock __type InternalServer");
        check(Err("{\"__type\":\"ResourceNotFoundException\"}") == 404,
            "net0307d27 error: bedrock __type ResourceNotFound");
        check(Err("{\"message\":\"hello\",\"__type\":\"Message\"}") == null,
            "net0307d27 error guard: benign __type is no error");
        check(Err("{\"error\":{\"code\":429},\"__type\":\"ValidationException\"}") == 429,
            "net0307d27 error guard: explicit error code wins");

        // G2 usage: llama.cpp timings (prompt_n/predicted_n) is
        // the only spend when usage is absent; DeepSeek cache
        // hit/miss are subsets of prompt_tokens, never added.
        check(Usage("{\"timings\":{\"prompt_n\":40,\"predicted_n\":9," +
                    "\"prompt_ms\":12.0}}", 40, 9),
            "net0307d27 usage: llamacpp timings prompt/predicted");
        check(Usage("{\"usage\":{\"prompt_tokens\":50,\"completion_tokens\":5}," +
                    "\"timings\":{\"prompt_n\":40,\"predicted_n\":9}}", 50, 5),
            "net0307d27 usage guard: usage beats timings");
        check(Usage("{\"usage\":{\"prompt_tokens\":100,\"completion_tokens\":5," +
                    "\"prompt_cache_hit_tokens\":80," +
                    "\"prompt_cache_miss_tokens\":20}}", 100, 5),
            "net0307d27 usage guard: deepseek cache subsets not added");

        // G3 catalog: Azure value[] deployments (name is the
        // callable deployment id), Vertex models[].name path,
        // Cohere models[].name.
        var az = ProviderProtocol.ParseDataModels(J(
            "{\"value\":[{\"name\":\"my-gpt4o\",\"properties\":" +
            "{\"model\":{\"name\":\"gpt-4o\",\"format\":\"OpenAI\"}}}]}"));
        check(az.Count == 1 && az[0] == "my-gpt4o",
            "net0307d27 catalog: azure value deployment name: " +
            string.Join(",", az));
        var vx = ProviderProtocol.ParseGeminiModels(J(
            "{\"models\":[{\"name\":\"publishers/google/models/gemini-2.0-flash\"," +
            "\"displayName\":\"Gemini\"}]}"));
        check(vx.Count == 1 && vx[0] == "gemini-2.0-flash",
            "net0307d27 catalog: vertex publishers path stripped: " +
            string.Join(",", vx));
        var co = ProviderProtocol.ParseDataModels(J(
            "{\"models\":[{\"name\":\"command-r-plus\",\"endpoints\":[\"chat\"]}," +
            "{\"name\":\"embed-v3\",\"endpoints\":[\"embed\"]}]}"));
        check(co.Count == 2 && co[0] == "command-r-plus",
            "net0307d27 catalog: cohere models name: " +
            string.Join(",", co));

        // G4 SSE edges: multi-line data joins with \n per spec,
        // data: without space, CR-only endings, comment lines.
        var multi = Sse("data: {\"a\":\ndata: 1}\n\n");
        check(multi.Count == 1 && multi[0].Replace("\n", "") == "{\"a\":1}",
            "net0307d27 sse: multi-line data joined: " +
            string.Join("|", multi));
        var nospace = Sse("data:{\"a\":1}\n\n");
        check(nospace.Count == 1 && nospace[0] == "{\"a\":1}",
            "net0307d27 sse: data without space");
        var cr = Sse("data: {\"a\":1}\r\rdata: [DONE]\r\r");
        check(cr.Count == 2 && cr[1] == "[DONE]",
            "net0307d27 sse: CR-only line endings: " +
            string.Join("|", cr));
        var comment = Sse(": OPENROUTER PROCESSING\n\ndata: {\"a\":1}\n\n");
        check(comment.Count == 1,
            "net0307d27 sse guard: comment keepalive skipped");

        // G5 retry delay spellings gateways send.
        check(ProviderProtocol.ParseRetryDelay("1m30s") == 90,
            "net0307d27 retry: go 1m30s");
        check(ProviderProtocol.ParseRetryDelay("2h45m") == 3600,
            "net0307d27 retry guard: go 2h45m capped at 1h");
        check(ProviderProtocol.ParseRetryDelay("PT1M30S") == 90,
            "net0307d27 retry: iso PT1M30S");
        check(ProviderProtocol.ParseRetryDelay("500ms") == 1,
            "net0307d27 retry: 500ms rounds up");
        check(ProviderProtocol.ParseRetryDelay("1.5s") == 2,
            "net0307d27 retry guard: 1.5s rounds up");

        // G6 settings migration: dock choice survives case /
        // whitespace variants instead of resetting to Right.
        var s1 = new OmnixSettings { TaskPaneDock = "left" };
        s1.ClampLimits();
        check(s1.TaskPaneDock == "Left",
            "net0307d27 settings: dock left preserved: " + s1.TaskPaneDock);
        var s2 = new OmnixSettings { TaskPaneDock = " FLOATING " };
        s2.ClampLimits();
        check(s2.TaskPaneDock == "Floating",
            "net0307d27 settings: dock floating preserved: " + s2.TaskPaneDock);
        var s3 = new OmnixSettings { TaskPaneDock = "Middle" };
        s3.ClampLimits();
        check(s3.TaskPaneDock == "Right",
            "net0307d27 settings guard: unknown dock falls to Right");

        // G7 content nests: Cohere message.content[] text blocks,
        // Bedrock output.message.content[] text blocks.
        check(ProviderProtocol.ExtractOpenAiContent(J(
                  "{\"message\":{\"role\":\"assistant\",\"content\":" +
                  "[{\"type\":\"text\",\"text\":\"cohere hi\"}]}}")
                  ["message"]["content"]) == "cohere hi",
            "net0307d27 content guard: cohere text blocks");
        var bedrock = ProviderProtocol.ExtractOpenAiContent(
            J("{\"output\":{\"message\":{\"role\":\"assistant\",\"content\":" +
              "[{\"text\":\"bedrock hi\"}]}}}")["output"]);
        check(bedrock == "bedrock hi",
            "net0307d27 content: bedrock output.message text: " + bedrock);
    }
}
