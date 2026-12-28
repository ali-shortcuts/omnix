using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;

// Providers bug-hunt lane (2026-12-26 20:37): fresh structural
// hunt -- usage total derivation, non-streaming tool-call
// containers (OpenAI/Anthropic), Gemini bare/padded function
// calls, numeric scalar content, CumulativeSuffix escape
// resends, Gemini model URL/quoted paste.
public static class BughuntNet2037d26Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }

    public static void Run(Action<bool, string> check)
    {
        // G1: usage total derivation. A gateway reporting
        // total + only one side (prompt or completion) is
        // the same spend; reading only the explicit side
        // reported the other side as zero.
        int? p, c, p2, c2, p3, c3;
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"prompt_tokens\":100," +
            "\"total_tokens\":130}}"), out p, out c);
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"completionTokens\":30," +
            "\"totalTokens\":130}}"), out p2, out c2);
        ProviderProtocol.ExtractUsage(J(
            "{\"usageMetadata\":{" +
            "\"candidatesTokenCount\":25," +
            "\"thoughtsTokenCount\":5," +
            "\"totalTokenCount\":130}}"), out p3, out c3);
        check(p == 100 && c == 30 && p2 == 100 && c2 == 30 &&
              p3 == 100 && c3 == 30,
            "net2037d26 usage: missing side derived from total");
        int? p4, c4, p5, c5, p6, c6;
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"total_tokens\":130}}"),
            out p4, out c4);
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"prompt_tokens\":200," +
            "\"total_tokens\":130}}"), out p5, out c5);
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"prompt_tokens\":100," +
            "\"completion_tokens\":25," +
            "\"total_tokens\":999}}"), out p6, out c6);
        check(p4 == null && c4 == null && p5 == 200 &&
              c5 == null && p6 == 100 && c6 == 25,
            "net2037d26 usage: total-only/inconsistent/both kept (guard)");

        // G2: OpenAI non-streaming tool-call containers.
        // tool_calls as a single object, camelCase
        // toolCalls, an entry without the function wrapper
        // (or function as a bare name), args under
        // input/args, and the Ollama root-message shape are
        // the same call; array+function.arguments-only
        // reading dropped it as an empty turn.
        var oa1 = ProviderProtocol.ParseOpenAiToolCallParts(J(
            "{\"choices\":[{\"message\":{\"tool_calls\":" +
            "{\"id\":\"c1\",\"function\":\"omnix_tool\"," +
            "\"arguments\":{\"tool\":\"x\"}}}}]}"));
        var oa2 = ProviderProtocol.ParseOpenAiToolCallParts(J(
            "{\"message\":{\"toolCalls\":[{\"id\":\"c2\"," +
            "\"name\":\"omnix_tool\"," +
            "\"args\":{\"tool\":\"y\"}}]}}"));
        var oa3 = ProviderProtocol.ParseOpenAiToolCallParts(J(
            "{\"choices\":{\"delta\":{\"tool_calls\":[{" +
            "\"function\":{\"name\":\"omnix_tool\"," +
            "\"input\":{\"tool\":\"z\"}}}]}}}"));
        check(oa1.Count == 1 && oa1[0].Id == "c1" &&
              oa1[0].Name == "omnix_tool" &&
              oa1[0].Arguments.Contains("\"x\"") &&
              oa2.Count == 1 && oa2[0].Name == "omnix_tool" &&
              oa2[0].Arguments.Contains("\"y\"") &&
              oa3.Count == 1 &&
              oa3[0].Arguments.Contains("\"z\""),
            "net2037d26 openai calls: containers read");
        var oaLegacy = ProviderProtocol
            .ParseOpenAiToolCallParts(J(
                "{\"choices\":[{\"message\":{\"tool_calls\":[]," +
                "\"function_call\":{\"name\":\"omnix_tool\"," +
                "\"arguments\":\"{\\\"tool\\\":\\\"w\\\"}\"}}}]" +
                "}"));
        var oaScalar = ProviderProtocol
            .ParseOpenAiToolCallParts(J(
                "{\"choices\":[{\"message\":{\"tool_calls\":[{" +
                "\"function\":{\"name\":\"omnix_tool\"," +
                "\"arguments\":42}}]}}]}"));
        check(oaLegacy.Count == 1 &&
              oaLegacy[0].Arguments.Contains("\"w\"") &&
              oaScalar.Count == 1 &&
              oaScalar[0].Arguments ==
                  "__MALFORMED_NATIVE_TOOL_ARGUMENTS__",
            "net2037d26 openai calls: legacy/scalar kept (guard)");

        // G3: Anthropic tool_use containers. Content as a
        // single block, separator/spaced type spelling, and
        // input under arguments/args are the same call.
        var an1 = ProviderProtocol
            .ParseAnthropicToolCallParts(J(
                "{\"content\":{\"type\":\" tool-use \"," +
                "\"id\":\"t1\",\"name\":\"omnix_tool\"," +
                "\"arguments\":{\"tool\":\"x\"}}}"));
        var an2 = ProviderProtocol
            .ParseAnthropicToolCallParts(J(
                "{\"content\":[{\"type\":\"text\"," +
                "\"text\":\"hi\"},{\"type\":\"tool_use\"," +
                "\"name\":\"omnix_tool\"," +
                "\"args\":{\"tool\":\"y\"}}]}"));
        check(an1.Count == 1 && an1[0].Id == "t1" &&
              an1[0].Arguments.Contains("\"x\"") &&
              an2.Count == 1 &&
              an2[0].Arguments.Contains("\"y\""),
            "net2037d26 anthropic calls: containers read");
        var anGuard = ProviderProtocol
            .ParseAnthropicToolCallParts(J(
                "{\"content\":[{\"type\":\"server_tool_use\"," +
                "\"name\":\"web_search\",\"input\":{}}," +
                "{\"type\":\"text\",\"text\":\"hi\"}]}"));
        check(anGuard.Count == 0,
            "net2037d26 anthropic calls: server/text excluded (guard)");

        // G4: Gemini functionCall padded name + bare part.
        // A padded name failed the executor whitelist; a
        // part carrying name/args without the functionCall
        // wrapper (or the name as {value}) was dropped as
        // an empty turn.
        var calls = ProviderProtocol.ParseGeminiFunctionCalls(J(
            "{\"candidates\":[{\"content\":{\"parts\":[" +
            "{\"functionCall\":{\"name\":\" omnix_tool \"," +
            "\"args\":{\"tool\":\"x\"}}}," +
            "{\"name\":\"omnix_tool\"," +
            "\"args\":{\"tool\":\"y\"}}," +
            "{\"functionCall\":{\"name\":{\"value\":" +
            "\"omnix_tool\"},\"args\":{\"tool\":\"z\"}}}" +
            "]}}]}"));
        check(calls.Count == 3 &&
              calls[0].Key == "omnix_tool" &&
              calls[1].Key == "omnix_tool" &&
              calls[1].Value.Contains("\"y\"") &&
              calls[2].Key == "omnix_tool",
            "net2037d26 gemini: padded/bare/wrapped call name read");
        var guarded = ProviderProtocol.ParseGeminiFunctionCalls(J(
            "{\"candidates\":[{\"content\":{\"parts\":[" +
            "{\"text\":\"hi\",\"name\":\"omnix_tool\"," +
            "\"args\":{\"tool\":\"x\"}}," +
            "{\"thought\":true,\"name\":\"omnix_tool\"," +
            "\"args\":{\"tool\":\"x\"}}]}}]}"));
        check(guarded.Count == 0,
            "net2037d26 gemini: text/thought part not a call (guard)");

        // G5: numeric scalar content. A weak gateway
        // emitting the answer (or a text part) as a JSON
        // number dropped the whole reply as empty.
        check(ProviderProtocol.ExtractOpenAiContent(
                  J("{\"v\":42}")["v"]) == "42" &&
              ProviderProtocol.ExtractOpenAiContent(
                  JArray.Parse(
                      "[{\"type\":\"text\",\"text\":1.5}," +
                      "{\"type\":\"output_text\",\"text\":7}]"))
                  == "1.57" &&
              ProviderProtocol.ParseGeminiText(J(
                  "{\"candidates\":[{\"content\":{\"parts\":[" +
                  "{\"text\":42}]}}]}")) == "42" &&
              ProviderProtocol.ChunkHasPayload(J(
                  "{\"choices\":[{\"delta\":{\"content\":42}}]}")),
            "net2037d26 content: numeric scalar text read");
        check(ProviderProtocol.ExtractOpenAiContent(
                  J("{\"v\":true}")["v"]) == null &&
              ProviderProtocol.ExtractOpenAiContent(
                  J("{\"v\":null}")["v"]) == null &&
              ProviderProtocol.ExtractOpenAiContent(
                  JArray.Parse(
                      "[{\"type\":\"image_url\",\"text\":42}]"))
                  == null,
            "net2037d26 content: bool/null/non-text kept (guard)");

        // G6: CumulativeSuffix escape-equivalent resend. A
        // cumulative gateway re-serialising with \uXXXX /
        // \/ escapes (or the reverse) resends the same
        // string; char-prefix matching missed it and the
        // resend was appended, corrupting the arguments.
        check(ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"café\"",
                  "{\"a\":\"caf\\u00e9\",\"b\":1}") ==
                  ",\"b\":1}" &&
              ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"x/y\"",
                  "{\"a\":\"x\\/y\",\"b\":2}") ==
                  ",\"b\":2}" &&
              ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"l1" + "\n" + "l2\"",
                  "{\"a\":\"l1\\nl2\",\"b\":3}") ==
                  ",\"b\":3}",
            "net2037d26 cumulative: escape-equivalent resend suffix");
        check(ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"café\"",
                  "{\"a\":\"caf\\u00e8\",\"b\":1}") == null &&
              ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"x\"",
                  "{\"a\":\"\\u0079\",\"b\":1}") == null,
            "net2037d26 cumulative: different escaped char kept (guard)");

        // G7: Gemini model pasted as full URL or quoted.
        // Copying the model from a request URL or JSON
        // ("https://.../v1beta/models/g1:generateContent",
        // "\"g1\"") escaped the punctuation into a 404.
        check(ProviderProtocol.ChatEndpoint(
                  CustomApiMode.Gemini,
                  "https://h.test/v1beta",
                  "https://generativelanguage.googleapis.com" +
                  "/v1beta/models/g1:generateContent?key=x",
                  false) ==
                  "https://h.test/v1beta/models/g1" +
                  ":generateContent" &&
              ProviderProtocol.ChatEndpoint(
                  CustomApiMode.Gemini,
                  "https://h.test/v1beta", "\"g1\"", true) ==
                  "https://h.test/v1beta/models/g1" +
                  ":streamGenerateContent?alt=sse" &&
              ProviderProtocol.ChatEndpoint(
                  CustomApiMode.Gemini,
                  "https://h.test/v1beta",
                  "`tunedModels/t1`", false) ==
                  "https://h.test/v1beta/tunedModels/t1" +
                  ":generateContent",
            "net2037d26 endpoint: model URL/quoted paste read");
        check(ProviderProtocol.ChatEndpoint(
                  CustomApiMode.Gemini,
                  "https://h.test/v1beta", "g1", false) ==
                  "https://h.test/v1beta/models/g1" +
                  ":generateContent",
            "net2037d26 endpoint: plain model unchanged (guard)");
    }
}
