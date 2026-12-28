using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;

// Providers/modes/settings bug-hunt lane (2026-12-26 18:37):
// fresh surfaces -- catalog entry containers, OpenAI content
// part variants, reasoning field aliases, endpoint query
// handling. (Finish-reason/usage/chunk/Gemini-args done 18:07.)
public static class BughuntNet1837d26Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }

    public static void Run(Action<bool, string> check)
    {
        // G1: catalog containers. A bare numeric entry is the
        // same id ModelIdText reads inside an object; a single
        // {id,name} object under data is one entry, not its
        // property values. Gemini: models as single object /
        // object-map, spaced or comma-joined method names,
        // snake supported_generation_methods -- each dropped
        // callable models from Load Models.
        var data = ProviderProtocol.ParseDataModels(J(
            "{\"data\":[456,457.0,\"x\"]}"));
        var solo = ProviderProtocol.ParseDataModels(J(
            "{\"data\":{\"id\":\"solo\",\"name\":\"Solo Name\"}}"));
        check(data.Count == 3 && data[0] == "456" &&
              data[1] == "457" && data[2] == "x" &&
              solo.Count == 1 && solo[0] == "solo",
            "net1837d26 catalog: bare numeric + single-object data");
        var gem = ProviderProtocol.ParseGeminiModels(J(
            "{\"models\":{\"name\":\"models/g1\"," +
            "\"supportedGenerationMethods\":[\" generateContent \"]}}"));
        var gemMap = ProviderProtocol.ParseGeminiModels(J(
            "{\"models\":{\"a\":{\"name\":\"models/g2\"," +
            "\"supported_generation_methods\":\"embedContent," +
            "streamGenerateContent\"}}}"));
        check(gem.Count == 1 && gem[0] == "g1" &&
              gemMap.Count == 1 && gemMap[0] == "g2",
            "net1837d26 catalog: Gemini single/map + method forms");
        var guard = ProviderProtocol.ParseDataModels(J(
            "{\"data\":[1.5,true,null,\"\"]}"));
        var gemGuard = ProviderProtocol.ParseGeminiModels(J(
            "{\"models\":[{\"name\":\"models/e1\"," +
            "\"supportedGenerationMethods\":[\"embedContent\"]}]}"));
        check(guard.Count == 0 && gemGuard.Count == 0,
            "net1837d26 catalog: fractional/embed-only dropped (guard)");

        // G2: OpenAI content parts. A spaced part type, text
        // carried in "content"/"value", or text as a nested
        // part array is the same assistant text; reading only
        // exact type + bare "text" dropped the answer.
        check(ProviderProtocol.ExtractOpenAiContent(JArray.Parse(
                  "[{\"type\":\" text \",\"text\":\"a\"}," +
                  "{\"type\":\"output_text\",\"content\":\"b\"}," +
                  "{\"type\":\"text\",\"value\":\"c\"}," +
                  "{\"type\":\"text\",\"text\":[\"d\"," +
                  "{\"type\":\"text\",\"text\":\"e\"}]}]"))
                  == "abcde",
            "net1837d26 content: spaced type/content/value/nested");
        check(ProviderProtocol.ExtractOpenAiContent(JArray.Parse(
                  "[{\"type\":\"thinking\",\"content\":\"secret\"}," +
                  "{\"type\":\"image_url\",\"content\":\"x\"}," +
                  "{\"type\":\"text\",\"text\":\"hi\"}]")) == "hi",
            "net1837d26 content: thinking/image parts excluded (guard)");

        // G3: reasoning aliases. camelCase reasoningContent /
        // thinkingContent / reasoningText / reasoningDetails
        // are the same reasoning fields; a reasoning-only chunk
        // in that spelling read as no payload / dead provider.
        check(ProviderProtocol.ExtractReasoningText(J(
                  "{\"reasoningContent\":\"r1\"}")) == "r1" &&
              ProviderProtocol.ExtractReasoningText(J(
                  "{\"thinkingContent\":\"r2\"}")) == "r2" &&
              ProviderProtocol.ExtractReasoningText(J(
                  "{\"reasoningText\":\"r3\"}")) == "r3" &&
              ProviderProtocol.ExtractReasoningText(J(
                  "{\"reasoningDetails\":[{\"text\":\"r4\"}]}"))
                  == "r4",
            "net1837d26 reasoning: camelCase aliases honoured");
        check(ProviderProtocol.ExtractReasoningText(J(
                  "{\"reasoningContent\":[{\"type\":" +
                  "\"reasoning.encrypted\",\"text\":\"blob\"}]}"))
                  == null &&
              ProviderProtocol.ExtractReasoningText(J(
                  "{\"content\":\"hi\"}")) == null,
            "net1837d26 reasoning: encrypted/content excluded (guard)");

        // G4: endpoint query/fragment. An Azure-style base
        // carrying ?api-version=... (or a pasted fragment) had
        // the path appended after it -- guaranteed 404. The
        // query belongs after the appended path; Gemini's
        // alt=sse merges into it. A repeated models/ prefix
        // (catalog id re-pasted) is the same model.
        check(ProviderProtocol.ChatEndpoint(CustomApiMode.OpenAi,
                  "https://h.test/v1?api-version=2024-02-01",
                  "m", true) ==
                  "https://h.test/v1/chat/completions" +
                  "?api-version=2024-02-01" &&
              ProviderProtocol.ModelsEndpoint(CustomApiMode.OpenAi,
                  "https://h.test/v1#frag") ==
                  "https://h.test/v1/models" &&
              ProviderProtocol.ChatEndpoint(CustomApiMode.Gemini,
                  "https://h.test/v1beta?key=x",
                  "models/models/g1", true) ==
                  "https://h.test/v1beta/models/g1" +
                  ":streamGenerateContent?key=x&alt=sse",
            "net1837d26 endpoint: query kept, fragment dropped");
        check(ProviderProtocol.ChatEndpoint(CustomApiMode.OpenAi,
                  "https://h.test/v1/", "m", true) ==
                  "https://h.test/v1/chat/completions" &&
              ProviderProtocol.ChatEndpoint(CustomApiMode.Gemini,
                  "https://h.test/v1beta", "models/g1", true) ==
                  "https://h.test/v1beta/models/g1" +
                  ":streamGenerateContent?alt=sse",
            "net1837d26 endpoint: plain bases unchanged (guard)");
    }
}
