using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;

// Providers/modes bug-hunt lane (2026-12-26 17:37): structural
// root classes only -- backlog EmbeddedErrorStatus array/choice
// wrappers + SettingsMerge type mismatches, then same field in a
// different container/type that sibling paths already honour.
public static class BughuntNet1737d26Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }

    public static void Run(Action<bool, string> check)
    {
        // G1 (backlog): bare scalar error verdict. The object
        // form {"error":{"type":"rate_limit_exceeded"}} maps to
        // 429, but the bare string/number form some gateways
        // emit carried no verdict, so the failure was treated
        // as an unclassified empty turn.
        check(ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":\"rate_limit_exceeded\"}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":429}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":\"429\"}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"errors\":[\"overloaded_error\"]}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"choices\":[{\"error\":\"rate_limit_exceeded\"}]}"))
                  == 429,
            "net1737d26 error: bare string/number verdict honoured");
        check(ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":\"something odd happened\"}")) == null &&
              ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":200}")) == null &&
              ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":false}")) == null &&
              ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":{\"type\":\"rate_limit_exceeded\"}}"))
                  == 429,
            "net1737d26 error: unknown/200/false unchanged (guard)");

        // G2 (backlog): choice-array wrappers. choices as a
        // single object, Gemini candidates[].error, Responses
        // output[].error, and choice-level fault/detail wrappers
        // (recognised at top level) carried no verdict; their
        // retry wait was dropped the same way.
        check(ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"choices\":{\"error\":{\"code\":429}}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"candidates\":[{\"error\":{\"code\":503}}]}"))
                  == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"output\":[{\"error\":{\"code\":402}}]}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"choices\":[{\"fault\":{\"code\":429}}]}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"choices\":[{\"detail\":{\"code\":503}}]}"))
                  == 503 &&
              ProviderProtocol.HasEmbeddedError(J(
                  "{\"candidates\":[{\"error\":{\"code\":503}}]}")) &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(J(
                  "{\"candidates\":[{\"error\":{\"retry_after\":25}}]}"))
                  == 25,
            "net1737d26 error: choices-object/candidates/output wrappers");
        check(ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"candidates\":[{\"content\":{\"parts\":[" +
                  "{\"text\":\"hi\"}]}}]}")) == null &&
              !ProviderProtocol.HasEmbeddedError(J(
                  "{\"output\":[{\"content\":[{\"text\":\"hi\"}]}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}"))
                  == null,
            "net1737d26 error: clean candidates/output unchanged (guard)");

        // G3: nested error containers. details[]/details-object
        // carrying the code, cause/inner_error nesting, response
        // as an array, and error as an array of arrays: the
        // inner object carries the same verdict the direct
        // error object does.
        check(ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":{\"details\":[{\"code\":429}]}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":{\"details\":{\"code\":503}}}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":{\"cause\":{\"code\":402}}}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":{\"inner_error\":" +
                  "{\"type\":\"rate_limit_exceeded\"}}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"response\":[{\"error\":{\"code\":429}}]}"))
                  == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":[[{\"code\":503}]]}")) == 503,
            "net1737d26 error: details/cause/inner/response-array nesting");
        check(ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":{\"details\":[{\"message\":\"x\"}]}}"))
                  == null &&
              ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":{\"code\":429,\"details\":" +
                  "[{\"code\":503}]}}")) == 429,
            "net1737d26 error: message-only details/direct wins (guard)");

        // G4 (backlog): SettingsMerge type mismatch, container
        // kind changed since base. Base scalar/array with both
        // sides now objects fell to whole-object local-wins and
        // silently dropped the other host's keys; a legacy
        // single-string SavedModels (or one side still a bare
        // string) likewise dropped the other host's models.
        {
            JObject merged = SettingsMerge.MergeSettings(
                J("{\"Cfg\":\"legacy\"}"),
                J("{\"Cfg\":{\"a\":1}}"),
                J("{\"Cfg\":{\"b\":2}}"));
            JObject cfg = merged["Cfg"] as JObject;
            check(cfg != null && cfg["a"] != null &&
                  (int)cfg["a"] == 1 && cfg["b"] != null &&
                  (int)cfg["b"] == 2,
                "net1737d26 merge: base scalar, both objects merge per key");
            JObject merged2 = SettingsMerge.MergeSettings(
                J("{\"SavedModels\":\"m1\"}"),
                J("{\"SavedModels\":[\"m1\",\"m2\"]}"),
                J("{\"SavedModels\":[\"m1\",\"m3\"]}"));
            string saved = merged2["SavedModels"].ToString();
            check(saved.Contains("m2") && saved.Contains("m3"),
                "net1737d26 merge: legacy string SavedModels set-merges");
            JObject merged3 = SettingsMerge.MergeSettings(
                J("{\"SavedModels\":[\"m1\"]}"),
                J("{\"SavedModels\":\"m2\"}"),
                J("{\"SavedModels\":[\"m1\",\"m3\"]}"));
            string saved3 = merged3["SavedModels"].ToString();
            check(saved3.Contains("m2") && saved3.Contains("m3"),
                "net1737d26 merge: one-side string SavedModels set-merges");
        }

        // G5 (backlog): SettingsMerge safety field null on one
        // side. Null means the field default (MonitorFullChatText
        // already parses it that way); the other safety fields
        // failed to parse null, fell back to local-wins, and a
        // local null loosened the other host's restrictive
        // LocalOnly / prefer-local / tightened cap.
        {
            JObject m1 = SettingsMerge.MergeSettings(
                J("{\"Privacy\":1}"), J("{\"Privacy\":null}"),
                J("{\"Privacy\":0}"));
            JObject m2 = SettingsMerge.MergeSettings(
                J("{\"PreferLocalWhenAvailable\":false}"),
                J("{\"PreferLocalWhenAvailable\":null}"),
                J("{\"PreferLocalWhenAvailable\":true}"));
            JObject m3 = SettingsMerge.MergeSettings(
                J("{\"ContextMaxChars\":6000}"),
                J("{\"ContextMaxChars\":null}"),
                J("{\"ContextMaxChars\":500}"));
            JObject m4 = SettingsMerge.MergeSettings(
                J("{\"VisionOverride\":1}"),
                J("{\"VisionOverride\":null}"),
                J("{\"VisionOverride\":2}"));
            check(m1["Privacy"].Type == JTokenType.Integer &&
                  (int)m1["Privacy"] == 0 &&
                  m2["PreferLocalWhenAvailable"].Type ==
                      JTokenType.Boolean &&
                  (bool)m2["PreferLocalWhenAvailable"] &&
                  m3["ContextMaxChars"].Type == JTokenType.Integer &&
                  (int)m3["ContextMaxChars"] == 500 &&
                  m4["VisionOverride"].Type == JTokenType.Integer &&
                  (int)m4["VisionOverride"] == 2,
                "net1737d26 merge: null safety side keeps restrictive");
            JObject g1 = SettingsMerge.MergeSettings(
                J("{\"Privacy\":1}"), J("{\"Privacy\":0}"),
                J("{\"Privacy\":1}"));
            check((int)g1["Privacy"] == 0,
                "net1737d26 merge: plain local change unchanged (guard)");
        }

        // G6: usage containers/types. Responses-API completed
        // event nests usage under response.usage; Gemini
        // protobuf-JSON snake usage_metadata.*_token_count;
        // string-serialised counts. All read as zero spend.
        {
            int? prompt, completion;
            ProviderProtocol.ExtractUsage(J(
                "{\"response\":{\"usage\":{\"input_tokens\":100," +
                "\"output_tokens\":10}}}"),
                out prompt, out completion);
            bool a = prompt == 100 && completion == 10;
            ProviderProtocol.ExtractUsage(J(
                "{\"usage_metadata\":{\"prompt_token_count\":80," +
                "\"candidates_token_count\":7," +
                "\"thoughts_token_count\":3}}"),
                out prompt, out completion);
            bool b = prompt == 80 && completion == 10;
            ProviderProtocol.ExtractUsage(J(
                "{\"usage\":{\"prompt_tokens\":\"100\"," +
                "\"completion_tokens\":\"10\"}}"),
                out prompt, out completion);
            bool c = prompt == 100 && completion == 10;
            ProviderProtocol.ExtractUsage(J(
                "{\"usage\":{\"prompt_tokens\":\"-5\"," +
                "\"completion_tokens\":\"1.5\"}}"),
                out prompt, out completion);
            bool d = prompt == null && completion == null;
            check(a && b && c && d,
                "net1737d26 usage: response/snake/string counts read");
        }

        // G7: content container shapes. OpenAI content as a
        // single part object (not array) or part text as
        // {"value":...} (Assistants shape); Gemini candidates
        // as object / parts as single object / content as bare
        // string. All dropped the whole answer as empty.
        check(ProviderProtocol.ExtractOpenAiContent(J(
                  "{\"type\":\"text\",\"text\":\"hi\"}")) == "hi" &&
              ProviderProtocol.ExtractOpenAiContent(JArray.Parse(
                  "[{\"type\":\"text\",\"text\":{\"value\":\"yo\"}}]"))
                  == "yo" &&
              ProviderProtocol.ParseGeminiText(J(
                  "{\"candidates\":{\"content\":{\"parts\":[" +
                  "{\"text\":\"a\"}]}}}")) == "a" &&
              ProviderProtocol.ParseGeminiText(J(
                  "{\"candidates\":[{\"content\":{\"parts\":" +
                  "{\"text\":\"b\"}}}]}")) == "b" &&
              ProviderProtocol.ParseGeminiText(J(
                  "{\"candidates\":[{\"content\":\"c\"}]}")) == "c",
            "net1737d26 content: single-object/value/string containers");
        check(ProviderProtocol.ExtractOpenAiContent(JArray.Parse(
                  "[{\"type\":\"reasoning\",\"text\":\"secret\"}]"))
                  == null &&
              ProviderProtocol.ParseGeminiText(J(
                  "{\"candidates\":[{\"content\":{\"parts\":[" +
                  "{\"text\":\"t\",\"thought\":true}]}}]}")) == "",
            "net1737d26 content: reasoning/thought still excluded (guard)");
    }
}
