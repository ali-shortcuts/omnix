using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;

// Providers/modes/settings bug-hunt lane (2026-12-26 19:37):
// backlog -- CumulativeSuffix pretty-print resends,
// BuildGeminiToolDeclaration trim/enum, root candidate
// without wrapper; fresh -- reasoning/refusal content
// parts, usage containers, Gemini model query paste.
// (Candidate containers/usage camelCase done 19:07.)
public static class BughuntNet1937d26Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }

    public static void Run(Action<bool, string> check)
    {
        // G1 (backlog): CumulativeSuffix pretty-print. A
        // cumulative gateway that re-serialises the arguments
        // pretty (or compacts a pretty accumulation) resends
        // the same JSON with different whitespace outside
        // strings; ordinal-prefix matching missed it and the
        // resend was appended, corrupting the arguments.
        check(ProviderProtocol.CumulativeSuffix(
                  "{\"tool\":\"read\"",
                  "{\n  \"tool\": \"read\",\n  \"args\": {}\n}") ==
                  ",\n  \"args\": {}\n}" &&
              ProviderProtocol.CumulativeSuffix(
                  "{\n  \"a\": 1", "{\"a\":1,\"b\":2}") ==
                  ",\"b\":2}" &&
              ProviderProtocol.CumulativeSuffix(
                  "{\"a\":1}", "{\n  \"a\": 1\n}") == "",
            "net1937d26 cumulative: pretty-print resend suffix");
        check(ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"x y\"}",
                  "{\"a\":\"x  y\",\"b\":2}") == null &&
              ProviderProtocol.CumulativeSuffix(
                  "Hello world", "Hello  world!") == null &&
              ProviderProtocol.CumulativeSuffix(
                  "{\"a\":1}", "{\n  \"a\": 2,\n  \"b\": 3\n}")
                  == null,
            "net1937d26 cumulative: string/text/divergent kept (guard)");

        // G2 (backlog): BuildGeminiToolDeclaration trim/enum.
        // A padded tool name entered the whitelist enum
        // verbatim (and deduped apart from its trimmed twin),
        // so the model could only return a name the executor
        // whitelist rejects; an all-blank list emitted an
        // empty enum, which the schema dialect rejects.
        var declaration = ProviderProtocol
            .BuildGeminiToolDeclaration(new[]
                { " build_database ", "build_database",
                  "\tcreate_data_table\n", " ", null });
        var enumValues = declaration.SelectToken(
            "functionDeclarations[0].parameters.properties" +
            ".tool.enum") as JArray;
        check(enumValues != null && enumValues.Count == 2 &&
              (string)enumValues[0] == "build_database" &&
              (string)enumValues[1] == "create_data_table",
            "net1937d26 declaration: names trimmed + deduped");
        var emptyTool = ProviderProtocol
            .BuildGeminiToolDeclaration(new[] { " ", "" })
            .SelectToken("functionDeclarations[0].parameters" +
                         ".properties.tool") as JObject;
        var nullTool = ProviderProtocol
            .BuildGeminiToolDeclaration(null)
            .SelectToken("functionDeclarations[0].parameters" +
                         ".properties.tool") as JObject;
        check(emptyTool != null && emptyTool["enum"] == null &&
              nullTool != null && nullTool["enum"] == null &&
              enumValues != null,
            "net1937d26 declaration: empty enum omitted (guard)");

        // G3 (backlog): root candidate without wrapper. The
        // candidate object itself at the root (content/parts
        // on the root), or under a singular "candidate" key,
        // is the same answer; requiring candidates[] dropped
        // it as an empty turn (and its finish verdict).
        var rootCalls = ProviderProtocol
            .ParseGeminiFunctionCalls(J(
                "{\"candidate\":{\"content\":{\"parts\":[" +
                "{\"functionCall\":{\"name\":\"omnix_tool\"," +
                "\"args\":{\"tool\":\"x\"}}}]}}}"));
        check(ProviderProtocol.ParseGeminiText(J(
                  "{\"content\":{\"parts\":[" +
                  "{\"text\":\"a\"}," +
                  "{\"thought\":true,\"text\":\"plan\"}," +
                  "{\"text\":\"b\"}]}}")) == "ab" &&
              ProviderProtocol.ParseGeminiThoughtText(J(
                  "{\"content\":{\"parts\":[" +
                  "{\"thought\":true,\"text\":\"plan\"}," +
                  "{\"text\":\"b\"}]}}")) == "plan" &&
              ProviderProtocol.ParseGeminiText(J(
                  "{\"parts\":[{\"text\":\"c\"}]}")) == "c" &&
              ProviderProtocol.ParseGeminiText(J(
                  "{\"content\":\"d\"}")) == "d" &&
              rootCalls.Count == 1 &&
              rootCalls[0].Key == "omnix_tool" &&
              ProviderProtocol.ExtractFinishReason(J(
                  "{\"candidate\":{\"finishReason\":" +
                  "\"MAX_TOKENS\"}}")) == "length" &&
              ProviderProtocol.ChunkHasPayload(J(
                  "{\"parts\":[{\"inlineData\":" +
                  "{\"mimeType\":\"image/png\"," +
                  "\"data\":\"AA==\"}}]}")),
            "net1937d26 gemini: root/singular candidate read");
        check(ProviderProtocol.ParseGeminiText(J(
                  "{\"candidates\":[],\"content\":{\"parts\":" +
                  "[{\"text\":\"x\"}]}}")) == "" &&
              ProviderProtocol.ParseGeminiText(J(
                  "{\"error\":{\"message\":\"boom\"}," +
                  "\"text\":\"y\"}")) == "" &&
              ProviderProtocol.ParseGeminiText(J(
                  "{\"content\":[{\"type\":\"Banana\"," +
                  "\"text\":\"hi\"}]}")) == "" &&
              !ProviderProtocol.ChunkHasPayload(J(
                  "{\"content\":[{\"type\":\"Banana\"," +
                  "\"text\":\"hi\"}]}")),
            "net1937d26 gemini: empty/error/typed root not candidate (guard)");

        // G4: reasoning/refusal content parts. Thinking
        // carried as a typed content part (not a reasoning_*
        // field) was invisible, so a reasoning-only delta
        // read as no payload; a refusal carried as a part
        // array was dropped; separator spellings of the
        // part type ("output-text") are the same part.
        check(ProviderProtocol.ExtractReasoningText(J(
                  "{\"content\":[" +
                  "{\"type\":\"thinking\"," +
                  "\"thinking\":\"plan\"}," +
                  "{\"type\":\"text\",\"text\":\"hi\"}]}"))
                  == "plan" &&
              ProviderProtocol.ExtractReasoningText(J(
                  "{\"content\":{\"type\":\" reasoning-text \"," +
                  "\"text\":\"r\"}}")) == "r" &&
              ProviderProtocol.ChunkHasPayload(J(
                  "{\"choices\":[{\"delta\":{\"content\":[" +
                  "{\"type\":\"thinking\"," +
                  "\"thinking\":\"p\"}]}}]}")) &&
              ProviderProtocol.ExtractOpenAiContent(
                  JArray.Parse(
                      "[{\"type\":\"output-text\"," +
                      "\"text\":\"a\"}," +
                      "{\"type\":\"refusal\",\"refusal\":" +
                      "[\"no\",{\"text\":\"pe\"}]}]")) == "anope",
            "net1937d26 parts: reasoning/refusal containers read");
        check(ProviderProtocol.ExtractReasoningText(J(
                  "{\"content\":[{\"type\":\"text\"," +
                  "\"text\":\"hi\"}]}")) == null &&
              ProviderProtocol.ExtractReasoningText(J(
                  "{\"content\":[{\"type\":" +
                  "\"redacted_thinking\"," +
                  "\"thinking\":\"secret\"}]}")) == null &&
              ProviderProtocol.ExtractOpenAiContent(
                  JArray.Parse(
                      "[{\"type\":\"thinking\"," +
                      "\"text\":\"secret\"}]")) == null,
            "net1937d26 parts: text/redacted not reasoning (guard)");

        // G5: usage containers. usageMetadata as a one-item
        // array (the usage array form already unwraps) and
        // counts wrapped as {value}/{count} are the same
        // spend; reading only the bare object/number
        // reported the turn as zero tokens.
        int? p, c;
        ProviderProtocol.ExtractUsage(J(
            "{\"usageMetadata\":[{" +
            "\"promptTokenCount\":100," +
            "\"candidatesTokenCount\":20," +
            "\"thoughtsTokenCount\":5}]}"), out p, out c);
        int? p2, c2;
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"prompt_tokens\":{\"value\":50}," +
            "\"completion_tokens\":{\"count\":\"30\"}}}"),
            out p2, out c2);
        int? p3, c3;
        ProviderProtocol.ExtractUsage(J(
            "{\"usage_metadata\":[{" +
            "\"prompt_token_count\":7," +
            "\"candidates_token_count\":3}]}"),
            out p3, out c3);
        check(p == 100 && c == 25 && p2 == 50 && c2 == 30 &&
              p3 == 7 && c3 == 3,
            "net1937d26 usage: metadata array + wrapped counts");
        int? p4, c4;
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"prompt_tokens\":" +
            "{\"value\":\"12.5\"}," +
            "\"completion_tokens\":{\"value\":-3}}}"),
            out p4, out c4);
        check(p4 == null && c4 == null,
            "net1937d26 usage: fractional/negative wrapped dropped (guard)");

        // G6: Gemini model paste with query/fragment/slash.
        // A model id copied from a request URL
        // ("g1:generateContent?key=...", "models/g1/?alt=sse")
        // escaped the punctuation into a guaranteed 404.
        check(ProviderProtocol.ChatEndpoint(
                  CustomApiMode.Gemini,
                  "https://h.test/v1beta",
                  "models/g1/?alt=sse", true) ==
                  "https://h.test/v1beta/models/g1" +
                  ":streamGenerateContent?alt=sse" &&
              ProviderProtocol.ChatEndpoint(
                  CustomApiMode.Gemini,
                  "https://h.test/v1beta",
                  "g1:generateContent?key=x#frag", false) ==
                  "https://h.test/v1beta/models/g1" +
                  ":generateContent" &&
              ProviderProtocol.ChatEndpoint(
                  CustomApiMode.Gemini,
                  "https://h.test/v1beta",
                  "tunedModels/t1/", false) ==
                  "https://h.test/v1beta/tunedModels/t1" +
                  ":generateContent",
            "net1937d26 endpoint: model query/fragment stripped");
        check(ProviderProtocol.ChatEndpoint(
                  CustomApiMode.Gemini,
                  "https://h.test/v1beta", "g1", false) ==
                  "https://h.test/v1beta/models/g1" +
                  ":generateContent" &&
              ProviderProtocol.ChatEndpoint(
                  CustomApiMode.OpenAi,
                  "https://h.test/v1", "m", true) ==
                  "https://h.test/v1/chat/completions",
            "net1937d26 endpoint: plain model unchanged (guard)");
    }
}
