using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;

// Providers bug-hunt lane (2026-12-26 21:37): backlog --
// {value} in catalog model name/Gemini methods/error type,
// surrogate-pair cut in CumulativeSuffix, hosted/server
// tool type in streaming path; fresh -- {value} thought
// flag/reasoning, {value}-wrapped usage container.
public static class BughuntNet2137d26Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }

    public static void Run(Action<bool, string> check)
    {
        // G1 (backlog): {value}-wrapped catalog model
        // name/id and Gemini methods are the same catalog;
        // SafeString-only reading emptied Load Models or
        // filtered callable Gemini models out.
        var data = ProviderProtocol.ParseDataModels(J(
            "{\"data\":[{\"id\":{\"value\":\"gpt-x\"}}," +
            "{\"name\":{\"value\":\"claude-y\"}}," +
            "{\"id\":{\"value\":456}}," +
            "{\"value\":\"bare-z\"}]}"));
        check(data.Count == 4 && data[0] == "gpt-x" &&
              data[1] == "claude-y" && data[2] == "456" &&
              data[3] == "bare-z",
            "net2137d26 catalog: {value} id/name/entry read");
        var gemini = ProviderProtocol.ParseGeminiModels(J(
            "{\"models\":[" +
            "{\"name\":{\"value\":\"models/g1\"}," +
            "\"supportedGenerationMethods\":" +
            "[{\"value\":\"generateContent\"}]}," +
            "{\"name\":\"models/g2\"," +
            "\"supportedGenerationMethods\":" +
            "{\"value\":[\"streamGenerateContent\"]}}," +
            "{\"name\":\"models/g3\"," +
            "\"supportedGenerationMethods\":" +
            "{\"value\":\"generateContent\"}}," +
            "{\"name\":\"models/embed\"," +
            "\"supportedGenerationMethods\":" +
            "[{\"value\":\"embedContent\"}]}]}"));
        check(gemini.Count == 3 && gemini[0] == "g1" &&
              gemini[1] == "g2" && gemini[2] == "g3",
            "net2137d26 catalog: gemini {value} name/methods read");
        check(ProviderProtocol.ParseDataModels(J(
                  "{\"data\":[{\"id\":{\"value\":true}}," +
                  "{\"name\":{\"other\":\"x\"}}]}")).Count == 0 &&
              ProviderProtocol.ParseGeminiModels(J(
                  "{\"models\":[{\"name\":{\"value\":42}," +
                  "\"supportedGenerationMethods\":" +
                  "[\"generateContent\"]}]}")).Count == 0,
            "net2137d26 catalog: non-string {value} kept out (guard)");

        // G2 (backlog): {value}-wrapped error type/code/
        // status is the same verdict; SafeString-only
        // reading lost the 429/402 classification.
        check(ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":{\"type\":" +
                  "{\"value\":\"rate_limit_exceeded\"}}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":{\"code\":" +
                  "{\"value\":\"insufficient_quota\"}}}")) != null &&
              ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":{\"status\":" +
                  "{\"value\":\"RESOURCE_EXHAUSTED\"}}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":{\"code\":{\"value\":402}}}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":{\"value\":" +
                  "\"rate_limit_exceeded\"}}")) == 429,
            "net2137d26 error: {value} type/code/status read");
        check(ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":{\"type\":{\"value\":\"mystery_thing\"}," +
                  "\"message\":\"hi\"}}")) == null &&
              ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":{\"code\":{\"value\":200}}}")) == null,
            "net2137d26 error: unknown/sub-400 {value} kept (guard)");

        // G3 (backlog): CumulativeSuffix surrogate-pair
        // cut. The streamed prefix ends on a high
        // surrogate (escaped or literal) while the
        // cumulative resend carries the pair in the other
        // encoding; the suffix must complete the pair in
        // the accumulated encoding, and a snapshot ending
        // on a high surrogate is nothing new.
        check(ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"\\ud83d",
                  "{ \"a\": \"\U0001F600x\", \"b\": 1 }") ==
                  "\\ude00x\", \"b\": 1 }" &&
              ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"\ud83d",
                  "{ \"a\": \"\\ud83d\\ude00x\" }") ==
                  "\ude00x\" }" &&
              ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"\\ud83",
                  "{ \"a\": \"\U0001F600x\" }") ==
                  "d\\ude00x\" }",
            "net2137d26 cumulative: surrogate cut completed");
        check(ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"\U0001F600x\"}",
                  "{ \"a\": \"\ud83d") == "" &&
              ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"\U0001F600x\"}",
                  "{ \"a\": \"\\ud83d") == "" &&
              ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"\ud83d",
                  "{ \"a\": \"\U0001F600x\" }") ==
                  "\ude00x\" }",
            "net2137d26 cumulative: snapshot high surrogate empty");
        check(ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"Ax\"}",
                  "{ \"a\": \"\ud83d") == null &&
              ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"\ud83d",
                  "{ \"a\": \"x\" }") == null &&
              ProviderProtocol.CumulativeSuffix(
                  "{\"a\":\"\\ud83d",
                  "{ \"a\": \"\\ud83d\\ude00x\" }") ==
                  "\\ude00x\" }",
            "net2137d26 cumulative: divergent surrogate kept (guard)");

        // G4 (backlog): hosted/server tool type in the
        // streaming path is provider-side, never a local
        // call (shared verdict with the non-streaming
        // parser; the client delta/trailer paths use it).
        check(ProviderProtocol.IsHostedToolType(
                  JToken.Parse("\"web_search_call\"")) &&
              ProviderProtocol.IsHostedToolType(J(
                  "{\"value\":\"server_tool_use\"}")) &&
              ProviderProtocol.IsHostedToolType(
                  JToken.Parse("\"web_search\"")) &&
              ProviderProtocol.IsHostedToolType(
                  JToken.Parse("\"code_interpreter\"")) &&
              ProviderProtocol.IsHostedToolType(
                  JToken.Parse("\"mcp_call\"")),
            "net2137d26 hosted: streaming types excluded");
        check(!ProviderProtocol.IsHostedToolType(
                  JToken.Parse("\"function\"")) &&
              !ProviderProtocol.IsHostedToolType(
                  JToken.Parse("\"function_call\"")) &&
              !ProviderProtocol.IsHostedToolType(
                  JToken.Parse("\"tool_call\"")) &&
              !ProviderProtocol.IsHostedToolType(
                  JToken.Parse("\"custom_tool_call\"")) &&
              !ProviderProtocol.IsHostedToolType(
                  JToken.Parse("\"shell_call\"")) &&
              !ProviderProtocol.IsHostedToolType(null) &&
              !ProviderProtocol.IsHostedToolType(
                  JToken.Parse("\"\"")),
            "net2137d26 hosted: client types kept (guard)");
        var custom = ProviderProtocol.ParseOpenAiToolCallParts(J(
            "{\"choices\":[{\"message\":{\"tool_calls\":[{" +
            "\"type\":\"custom_tool_call\",\"name\":" +
            "\"omnix_tool\",\"input\":\"{\\\"tool\\\":\\\"z\\\"}\"}]}}]}"));
        check(custom.Count == 1 && custom[0].Name == "omnix_tool",
            "net2137d26 hosted: custom_tool_call kept (guard)");

        // G5 (fresh): {value}-wrapped thought flag and
        // reasoning text: the flag leaked reasoning as
        // assistant text and let a thought functionCall
        // execute; the wrapped reasoning read as no
        // payload.
        check(ProviderProtocol.ParseGeminiText(J(
                  "{\"candidates\":[{\"content\":{\"parts\":[" +
                  "{\"text\":\"secret\",\"thought\":" +
                  "{\"value\":true}}," +
                  "{\"text\":\"hi\"}]}}]}")) == "hi" &&
              ProviderProtocol.ParseGeminiFunctionCalls(J(
                  "{\"candidates\":[{\"content\":{\"parts\":[" +
                  "{\"thought\":{\"value\":\"true\"}," +
                  "\"functionCall\":{\"name\":\"omnix_tool\"," +
                  "\"args\":{}}}]}}]}")).Count == 0 &&
              ProviderProtocol.ExtractReasoningText(J(
                  "{\"reasoning_content\":" +
                  "{\"value\":\"ponder\"}}")) == "ponder",
            "net2137d26 wrapped: thought flag/reasoning read");
        check(ProviderProtocol.ParseGeminiText(J(
                  "{\"candidates\":[{\"content\":{\"parts\":[" +
                  "{\"text\":\"hi\",\"thought\":" +
                  "{\"value\":false}}]}}]}")) == "hi" &&
              ProviderProtocol.ExtractReasoningText(J(
                  "{\"reasoning_content\":{\"value\":true}}")) ==
                  null,
            "net2137d26 wrapped: false/bool kept (guard)");

        // G6 (fresh): usage container wrapped as
        // {value:{...}} is the same spend; path-only
        // reading reported it as zero.
        int? p, c, p2, c2;
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"value\":{\"prompt_tokens\":100," +
            "\"completion_tokens\":25}}}"), out p, out c);
        ProviderProtocol.ExtractUsage(J(
            "{\"usageMetadata\":{\"value\":" +
            "{\"promptTokenCount\":90," +
            "\"candidatesTokenCount\":20," +
            "\"thoughtsTokenCount\":5}}}"), out p2, out c2);
        check(p == 100 && c == 25 && p2 == 90 && c2 == 25,
            "net2137d26 usage: {value} container read");
        int? p3, c3;
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"value\":\"100\"}}"), out p3, out c3);
        check(p3 == null && c3 == null,
            "net2137d26 usage: scalar {value} kept null (guard)");
    }
}
