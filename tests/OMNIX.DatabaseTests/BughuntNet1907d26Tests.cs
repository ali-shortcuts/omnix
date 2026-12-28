using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;

// Providers/modes/settings bug-hunt lane (2026-12-26 19:07):
// fresh surfaces -- Gemini candidate container variants,
// usage camelCase/grouped counts, double-encoded tool
// arguments, endpoint query-param dedupe + model verb paste.
// (Catalog/content/reasoning/endpoint-query done 18:37.)
public static class BughuntNet1907d26Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }

    public static void Run(Action<bool, string> check)
    {
        // G1: Gemini candidate containers. content as a bare
        // part array, parts directly on the candidate, parts
        // as a bare string, and part text as {value}/nested
        // array are the same answer; reading only
        // content.parts[] with bare-string text dropped it
        // as an empty turn. A functionCall array is the same
        // call(s) without the single-object wrapper.
        check(ProviderProtocol.ParseGeminiText(J(
                  "{\"candidates\":[{\"content\":[" +
                  "{\"text\":\"a\"},{\"text\":{\"value\":\"b\"}}," +
                  "{\"text\":[\"c\",{\"text\":\"d\"}]}]}]}"))
                  == "abcd" &&
              ProviderProtocol.ParseGeminiText(J(
                  "{\"candidates\":[{\"parts\":[" +
                  "{\"thought\":true,\"text\":\"plan\"}," +
                  "{\"text\":\"e\"}]}]}")) == "e" &&
              ProviderProtocol.ParseGeminiText(J(
                  "{\"candidates\":[{\"content\":" +
                  "{\"parts\":\"f\"}}]}")) == "f" &&
              ProviderProtocol.ParseGeminiThoughtText(J(
                  "{\"candidates\":[{\"parts\":[" +
                  "{\"thought\":true,\"text\":{\"value\":\"plan\"}}," +
                  "{\"text\":\"e\"}]}]}")) == "plan",
            "net1907d26 gemini: candidate container variants");
        var calls = ProviderProtocol.ParseGeminiFunctionCalls(J(
            "{\"candidates\":[{\"parts\":[{\"functionCall\":[" +
            "{\"name\":\"omnix_tool\",\"args\":{\"tool\":\"x\"}}]}]}]}"));
        check(calls.Count == 1 && calls[0].Key == "omnix_tool" &&
              calls[0].Value.Contains("\"x\"") &&
              ProviderProtocol.ChunkHasPayload(J(
                  "{\"candidates\":[{\"parts\":[" +
                  "{\"inlineData\":{\"mimeType\":\"image/png\"," +
                  "\"data\":\"AA==\"}}]}]}")),
            "net1907d26 gemini: functionCall array + media payload");
        check(ProviderProtocol.ParseGeminiText(J(
                  "{\"candidates\":[{\"content\":{\"parts\":[" +
                  "{\"thought\":true,\"text\":\"secret\"}," +
                  "{\"inlineData\":{\"data\":\"AA==\"}}]}}]}"))
                  == "" &&
              ProviderProtocol.ParseGeminiFunctionCalls(J(
                  "{\"candidates\":[{\"parts\":[" +
                  "{\"thought\":true,\"functionCall\":" +
                  "[{\"name\":\"omnix_tool\",\"args\":{}}]}]}]}"))
                  .Count == 0,
            "net1907d26 gemini: thought/media not text/call (guard)");

        // G2: usage dialects. camelCase promptTokens/
        // completionTokens/inputTokens/outputTokens (JS
        // gateways) and grouped/integral string counts
        // ("1,000", "+250", "300.0") are the same spend;
        // reading only snake_case plain integers reported
        // the turn as zero tokens.
        int? p, c;
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"promptTokens\":\"1,000\"," +
            "\"completionTokens\":\"+250\"}}"), out p, out c);
        int? p2, c2;
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"inputTokens\":\"300.0\"," +
            "\"outputTokens\":40}}"), out p2, out c2);
        check(p == 1000 && c == 250 && p2 == 300 && c2 == 40,
            "net1907d26 usage: camelCase + grouped string counts");
        int? p3, c3;
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"promptTokens\":\"1,5\"," +
            "\"completionTokens\":\"12.5\"}}"), out p3, out c3);
        check(p3 == null && c3 == null,
            "net1907d26 usage: ambiguous/fractional dropped (guard)");

        // G3: double-encoded tool arguments. A gateway that
        // JSON-encodes the already-encoded arguments string
        // sends "\"{\\\"tool\\\":...}\""; passing it through
        // verbatim failed object parsing and diverted a
        // valid call into the repair path. Unwrap only when
        // the inner value is an object/array document.
        check(ProviderProtocol.ToolArgumentsJson(
                  new JValue("\"{\\\"tool\\\":\\\"x\\\"}\"")) ==
                  "{\"tool\":\"x\"}" &&
              ProviderProtocol.ToolArgumentsJson(
                  new JValue("\uFEFF{\"tool\":\"y\"}")) ==
                  "{\"tool\":\"y\"}",
            "net1907d26 tool args: double-encoded unwrapped");
        check(ProviderProtocol.ToolArgumentsJson(
                  new JValue("{\"tool\":\"x\"}")) ==
                  "{\"tool\":\"x\"}" &&
              ProviderProtocol.ToolArgumentsJson(
                  new JValue("\"hello\"")) == "\"hello\"" &&
              ProviderProtocol.ToolArgumentsJson(new JValue(42))
                  == null,
            "net1907d26 tool args: plain/quoted/scalar kept (guard)");

        // G4: endpoint pastes. A base query already carrying
        // alt=... duplicated the parameter once alt=sse was
        // merged (servers honouring the first value never
        // streamed); a model id pasted with its verb
        // ("g1:generateContent") or a leading slash escaped
        // into a guaranteed 404.
        check(ProviderProtocol.ChatEndpoint(CustomApiMode.Gemini,
                  "https://h.test/v1beta?key=x&alt=json",
                  "/models/g1:generateContent", true) ==
                  "https://h.test/v1beta/models/g1" +
                  ":streamGenerateContent?key=x&alt=sse" &&
              ProviderProtocol.ChatEndpoint(CustomApiMode.Gemini,
                  "https://h.test/v1beta?alt=sse",
                  "g1:streamGenerateContent", true) ==
                  "https://h.test/v1beta/models/g1" +
                  ":streamGenerateContent?alt=sse",
            "net1907d26 endpoint: alt deduped, model verb stripped");
        check(ProviderProtocol.ChatEndpoint(CustomApiMode.Gemini,
                  "https://h.test/v1beta?key=x", "models/g1", true) ==
                  "https://h.test/v1beta/models/g1" +
                  ":streamGenerateContent?key=x&alt=sse" &&
              ProviderProtocol.ChatEndpoint(CustomApiMode.OpenAi,
                  "https://h.test/v1?api-version=2024-02-01",
                  "m", true) ==
                  "https://h.test/v1/chat/completions" +
                  "?api-version=2024-02-01",
            "net1907d26 endpoint: plain query/model unchanged (guard)");
    }
}
