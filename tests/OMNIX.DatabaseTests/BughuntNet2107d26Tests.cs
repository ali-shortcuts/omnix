using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;

// Providers bug-hunt lane (2026-12-26 21:07): backlog --
// CumulativeSuffix mid-escape cut, thoughts-only usage
// derivation; fresh -- {value}-wrapped type/name/id scalars,
// numeric reasoning/payload scalars, hosted-tool entries in
// OpenAI tool_calls.
public static class BughuntNet2107d26Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }

    public static void Run(Action<bool, string> check)
    {
        // G1: CumulativeSuffix mid-escape cut. The streamed
        // prefix can end inside an escape ("\u00", lone "\")
        // while the cumulative resend re-serialises pretty /
        // escape-equivalent; decoded-unit matching missed it
        // and appending the resend corrupted the arguments.
        // The suffix must complete the cut escape.
        check(ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"x\\u00",
                  "{ \"a\": \"xAy\", \"b\": 1 }") ==
                  "41y\", \"b\": 1 }" &&
              ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"x\\",
                  "{\"a\":\"x\ny\",\"b\":1}") ==
                  "ny\",\"b\":1}" &&
              ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"x\\u0",
                  "{ \"a\" : \"x\\u0041y\" }") ==
                  "041y\" }",
            "net2107d26 cumulative: mid-escape cut completed");
        // Earlier snapshot ending mid-escape is nothing new.
        check(ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"xAy\",\"b\":1}",
                  "{ \"a\": \"x\\u00") == "" &&
              ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"xAy\",\"b\":1}",
                  "{ \"a\": \"x\\") == "" &&
              ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"x\\u00",
                  "{ \"a\": \"x\\u0") == "",
            "net2107d26 cumulative: snapshot mid-escape is empty");
        check(ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"x\\u01",
                  "{ \"a\": \"xAy\" }") == null &&
              ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"x\\u00",
                  "{ \"a\": \"x\" }") == null &&
              ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"x\\",
                  "{\"a\":\"x\"}") == null &&
              ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"xAy\"}",
                  "{ \"a\": \"x\\u01") == null,
            "net2107d26 cumulative: incompatible cut kept (guard)");

        // G2: thoughts-only usage derivation. A side built
        // from one component only (thoughts without
        // candidates, prompt without toolUse, input without
        // cache) is a lower bound; when total + the exact
        // other side prove more, the missing component is
        // derived instead of reporting the partial sum.
        int? p, c, p2, c2, p3, c3, p4, c4;
        ProviderProtocol.ExtractUsage(J(
            "{\"usageMetadata\":{\"promptTokenCount\":100," +
            "\"thoughtsTokenCount\":5,\"totalTokenCount\":130}}"),
            out p, out c);
        ProviderProtocol.ExtractUsage(J(
            "{\"usageMetadata\":{\"promptTokenCount\":100," +
            "\"candidatesTokenCount\":25," +
            "\"totalTokenCount\":130}}"), out p2, out c2);
        ProviderProtocol.ExtractUsage(J(
            "{\"usageMetadata\":{\"promptTokenCount\":90," +
            "\"candidatesTokenCount\":25," +
            "\"thoughtsTokenCount\":5,\"totalTokenCount\":130}}"),
            out p3, out c3);
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"input_tokens\":90," +
            "\"output_tokens\":30,\"total_tokens\":130}}"),
            out p4, out c4);
        check(p == 100 && c == 30 && p2 == 100 && c2 == 30 &&
              p3 == 100 && c3 == 30 && p4 == 100 && c4 == 30,
            "net2107d26 usage: partial side derived from total");
        int? p5, c5, p6, c6, p7, c7;
        // Both sides partial, no primary prompt anchor
        // (toolUse-only + thoughts-only): cannot be split.
        ProviderProtocol.ExtractUsage(J(
            "{\"usageMetadata\":" +
            "{\"toolUsePromptTokenCount\":10," +
            "\"thoughtsTokenCount\":5,\"totalTokenCount\":130}}"),
            out p5, out c5);
        // Both sides exact: inconsistent total never rewrites.
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"prompt_tokens\":100," +
            "\"completion_tokens\":25,\"total_tokens\":999}}"),
            out p6, out c6);
        // Thoughts-only, no total: partial sum stands.
        ProviderProtocol.ExtractUsage(J(
            "{\"usageMetadata\":{\"thoughtsTokenCount\":5}}"),
            out p7, out c7);
        check(p5 == 10 && c5 == 5 && p6 == 100 && c6 == 25 &&
              p7 == null && c7 == 5,
            "net2107d26 usage: ambiguous/exact/no-total kept (guard)");

        // G3: {value}-wrapped type/name/id scalars are the
        // same fields (usage counts and Gemini call names
        // already unwrap); verbatim reading leaked reasoning
        // as assistant text and dropped real tool calls.
        check(ProviderProtocol.ExtractOpenAiContent(
                  JArray.Parse(
                      "[{\"type\":{\"value\":\"reasoning\"}," +
                      "\"text\":\"secret\"}," +
                      "{\"type\":{\"value\":\"text\"}," +
                      "\"text\":\"hi\"}]")) == "hi" &&
              ProviderProtocol.ExtractReasoningText(J(
                  "{\"content\":[{\"type\":" +
                  "{\"value\":\"thinking\"}," +
                  "\"thinking\":\"ponder\"}]}")) == "ponder",
            "net2107d26 wrapped: content/reasoning type read");
        var oa = ProviderProtocol.ParseOpenAiToolCallParts(J(
            "{\"choices\":[{\"message\":{\"tool_calls\":[{" +
            "\"id\":{\"value\":\"c1\"},\"function\":{\"name\":" +
            "{\"value\":\"omnix_tool\"},\"arguments\":" +
            "{\"tool\":\"x\"}}}]}}]}"));
        var an = ProviderProtocol.ParseAnthropicToolCallParts(J(
            "{\"content\":[{\"type\":{\"value\":\"tool_use\"}," +
            "\"id\":{\"value\":\"t1\"},\"name\":" +
            "{\"value\":\"omnix_tool\"},\"input\":" +
            "{\"tool\":\"y\"}}]}"));
        check(oa.Count == 1 && oa[0].Id == "c1" &&
              oa[0].Name == "omnix_tool" &&
              an.Count == 1 && an[0].Id == "t1" &&
              an[0].Name == "omnix_tool",
            "net2107d26 wrapped: tool call type/name/id read");
        var anGuard = ProviderProtocol
            .ParseAnthropicToolCallParts(J(
                "{\"content\":[{\"type\":" +
                "{\"value\":\"server_tool_use\"},\"name\":" +
                "\"web_search\",\"input\":{}}]}"));
        check(anGuard.Count == 0 &&
              ProviderProtocol.ChunkHasPayload(J(
                  "{\"content_block\":{\"type\":" +
                  "{\"value\":\"tool_use\"}}}")),
            "net2107d26 wrapped: server excluded, payload seen (guard)");

        // G4: numeric scalar reasoning / payload text, the
        // sibling of numeric content: a reasoning-only or
        // refusal-only chunk carrying 42 read as no payload.
        check(ProviderProtocol.ExtractReasoningText(J(
                  "{\"reasoning_content\":42}")) == "42" &&
              ProviderProtocol.ChunkHasPayload(J(
                  "{\"choices\":[{\"delta\":" +
                  "{\"refusal\":42}}]}")) &&
              ProviderProtocol.ChunkHasPayload(J(
                  "{\"type\":\"response.output_text.delta\"," +
                  "\"delta\":42}")) &&
              ProviderProtocol.ChunkHasPayload(J(
                  "{\"content\":[{\"type\":\"thinking\"," +
                  "\"thinking\":42}]}")),
            "net2107d26 numeric: reasoning/refusal payload read");
        check(ProviderProtocol.ExtractReasoningText(J(
                  "{\"reasoning_content\":true}")) == null &&
              !ProviderProtocol.ChunkHasPayload(J(
                  "{\"choices\":[{\"delta\":" +
                  "{\"refusal\":true}}]}")),
            "net2107d26 numeric: bool kept non-payload (guard)");

        // G5: hosted/server tool entries inside OpenAI
        // tool_calls are provider-side, never client calls
        // (sibling of the Anthropic server_tool_use guard),
        // even when they carry the wrapper name.
        var hosted = ProviderProtocol.ParseOpenAiToolCallParts(J(
            "{\"choices\":[{\"message\":{\"tool_calls\":[" +
            "{\"type\":\"web_search_call\",\"name\":" +
            "\"omnix_tool\",\"arguments\":{\"tool\":\"x\"}}," +
            "{\"type\":\"function\",\"function\":{\"name\":" +
            "\"omnix_tool\",\"arguments\":{\"tool\":\"y\"}}}" +
            "]}}]}"));
        check(hosted.Count == 1 &&
              hosted[0].Arguments.Contains("\"y\""),
            "net2107d26 openai calls: hosted entry excluded");
        var fnCall = ProviderProtocol.ParseOpenAiToolCallParts(J(
            "{\"choices\":[{\"message\":{\"tool_calls\":[{" +
            "\"type\":\"function_call\",\"name\":\"omnix_tool\"," +
            "\"arguments\":{\"tool\":\"z\"}}]}}]}"));
        check(fnCall.Count == 1 &&
              fnCall[0].Arguments.Contains("\"z\""),
            "net2107d26 openai calls: function_call kept (guard)");
    }
}
