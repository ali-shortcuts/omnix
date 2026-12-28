using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Tools;

// Providers/modes bug-hunt lane (2026-12-26 17:07): structural
// root classes only -- same field in a different container/type/
// casing that sibling paths already honour. Mocked only.
public static class BughuntNet1707d26Tests
{
    public static void Run(Action<bool, string> check)
    {
        // G1: RetryInfo retryDelay at the root, under
        // response.error, as a details OBJECT (not array), or
        // numeric seconds: numeric retry_after in those same
        // containers was honoured, the RetryInfo form dropped,
        // so the resend ignored the provider wait.
        check(ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"details\":[{\"retryDelay\":\"30s\"}]}")) == 30 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"response\":{\"error\":{\"details\":[{\"retryDelay\":\"45s\"}]}}}"))
                  == 45 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"error\":{\"details\":{\"retryDelay\":\"50s\"}}}")) == 50 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"error\":{\"details\":[{\"retryDelay\":35}]}}")) == 35 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"25\"}]}}")) == 25,
            "net1707d26 retry: root/response/object/numeric retryDelay");
        check(ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"details\":[]}")) == null &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"error\":{\"details\":[{\"retryDelay\":-5}]}}")) == null &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"never\"}]}}"))
                  == null &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"30s\"}]}}")) == 30,
            "net1707d26 retry: empty/negative/invalid unchanged (guard)");

        // G2: snake_case retry_delay (protobuf JSON accepts
        // both spellings) and choice-level retry fields, in
        // embedded and raw-body paths; body numeric retryDelay.
        check(ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"error\":{\"retry_delay\":\"30s\"}}")) == 30 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"error\":{\"retry_delay\":40}}")) == 40 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"retry_delay\":40}}") == 40 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"retry_delay\":\"1m30s\"}}") == 90 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"details\":[{\"retryDelay\":30}]}}") == 30 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"choices\":[{\"retry_after\":25}]}")) == 25 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"choices\":[{\"details\":[{\"retryDelay\":\"20s\"}]}]}"))
                  == 20,
            "net1707d26 retry: retry_delay/choice-level honoured");
        check(ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"retry_after\":30}}") == 30 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"message\":\"retry later\"}}") == null &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}"))
                  == null,
            "net1707d26 retry: plain/clean unchanged (guard)");

        // G3: Anthropic cache_creation breakdown
        // (ephemeral_5m/1h_input_tokens) without the flat
        // cache_creation_input_tokens total: the cached prefix
        // was under-reported as free. Flat total present must
        // not double-count the breakdown.
        {
            int? prompt, completion;
            ProviderProtocol.ExtractUsage(JObject.Parse(
                "{\"usage\":{\"input_tokens\":100,\"output_tokens\":10," +
                "\"cache_read_input_tokens\":50,\"cache_creation\":{" +
                "\"ephemeral_5m_input_tokens\":30," +
                "\"ephemeral_1h_input_tokens\":20}}}"),
                out prompt, out completion);
            check(prompt == 200 && completion == 10,
                "net1707d26 usage: cache_creation breakdown counted");
            ProviderProtocol.ExtractUsage(JObject.Parse(
                "{\"message\":{\"usage\":{\"input_tokens\":100," +
                "\"cache_creation\":{" +
                "\"ephemeral_5m_input_tokens\":30}}}}"),
                out prompt, out completion);
            check(prompt == 130,
                "net1707d26 usage: message cache breakdown counted");
            ProviderProtocol.ExtractUsage(JObject.Parse(
                "{\"usage\":{\"input_tokens\":100," +
                "\"cache_creation_input_tokens\":50,\"cache_creation\":{" +
                "\"ephemeral_5m_input_tokens\":30," +
                "\"ephemeral_1h_input_tokens\":20}}}"),
                out prompt, out completion);
            check(prompt == 150,
                "net1707d26 usage: flat total not double-counted (guard)");
        }

        // G4: Gemini snake_case part keys (protobuf JSON
        // spelling): function_call was invisible (call dropped,
        // empty turn) and inline_data/file_data payload missed.
        {
            var calls = ProviderProtocol.ParseGeminiFunctionCalls(
                JObject.Parse("{\"candidates\":[{\"content\":{\"parts\":[" +
                    "{\"function_call\":{\"name\":\"omnix_tool\"," +
                    "\"args\":{\"tool\":\"read\",\"args\":{}}}}]}}]}"));
            check(calls.Count == 1 && calls[0].Key == "omnix_tool" &&
                  calls[0].Value.Contains("\"read\""),
                "net1707d26 gemini: snake function_call parsed");
            var thoughtCalls = ProviderProtocol.ParseGeminiFunctionCalls(
                JObject.Parse("{\"candidates\":[{\"content\":{\"parts\":[" +
                    "{\"thought\":true,\"function_call\":" +
                    "{\"name\":\"omnix_tool\",\"args\":{}}}]}}]}"));
            check(thoughtCalls.Count == 0 &&
                  ProviderProtocol.ChunkHasPayload(JObject.Parse(
                      "{\"candidates\":[{\"content\":{\"parts\":[" +
                      "{\"inline_data\":{\"mime_type\":\"image/png\"}}]}}]}")) &&
                  ProviderProtocol.ChunkHasPayload(JObject.Parse(
                      "{\"candidates\":[{\"content\":{\"parts\":[" +
                      "{\"file_data\":{\"file_uri\":\"x\"}}]}}]}")),
                "net1707d26 gemini: thought guard, snake media payload");
        }

        // G5: Anthropic content-array part types are matched
        // case-insensitively everywhere else (content_block
        // type, OpenAI part type); a weak gateway's
        // "Text"/"Tool_Use" read as no payload.
        check(ProviderProtocol.ChunkHasPayload(JObject.Parse(
                  "{\"content\":[{\"type\":\"Text\",\"text\":\"hi\"}]}")) &&
              ProviderProtocol.ChunkHasPayload(JObject.Parse(
                  "{\"content\":[{\"type\":\"Tool_Use\",\"name\":\"t\"}]}")) &&
              ProviderProtocol.ChunkHasPayload(JObject.Parse(
                  "{\"content\":[{\"type\":\"Thinking\"," +
                  "\"thinking\":\"hm\"}]}")),
            "net1707d26 chunk: anthropic part type case-insensitive");
        check(!ProviderProtocol.ChunkHasPayload(JObject.Parse(
                  "{\"content\":[{\"type\":\"Text\",\"text\":\"\"}]}")) &&
              !ProviderProtocol.ChunkHasPayload(JObject.Parse(
                  "{\"content\":[{\"type\":\"Banana\",\"text\":\"hi\"}]}")),
            "net1707d26 chunk: empty/unknown part unchanged (guard)");

        // G6: model catalog containers/types: data as an
        // object map, integral-float id, Gemini methods as a
        // bare string. Each silently emptied Load Models.
        {
            var map = ProviderProtocol.ParseDataModels(JObject.Parse(
                "{\"data\":{\"a\":{\"id\":\"model-a\"}," +
                "\"b\":{\"id\":\"model-b\"}}}"));
            var floatId = ProviderProtocol.ParseDataModels(JObject.Parse(
                "{\"data\":[{\"id\":456.0}]}"));
            var gemini = ProviderProtocol.ParseGeminiModels(JObject.Parse(
                "{\"models\":[{\"name\":\"models/g-1\"," +
                "\"supportedGenerationMethods\":\"generateContent\"}," +
                "{\"name\":\"models/embed-1\"," +
                "\"supportedGenerationMethods\":\"embedContent\"}]}"));
            check(map.Count == 2 && map.Contains("model-a") &&
                  map.Contains("model-b") &&
                  floatId.Count == 1 && floatId[0] == "456" &&
                  gemini.Count == 1 && gemini[0] == "g-1",
                "net1707d26 catalog: map/float-id/string-methods read");
            var plain = ProviderProtocol.ParseDataModels(JObject.Parse(
                "{\"data\":[{\"id\":\"model-a\"},{\"id\":\"model-a\"}]}"));
            check(plain.Count == 1 && plain[0] == "model-a" &&
                  ProviderProtocol.ParseDataModels(JObject.Parse(
                      "{\"data\":[{\"id\":45.5}]}")).Count == 0,
                "net1707d26 catalog: dedupe/fractional unchanged (guard)");
        }

        // G7: punctuation-wrapped exact mode names are the
        // same name: "(Ask)"/"Ask." loosened Ask to Plan
        // (writes with confirmation), "Full access." lost Edit.
        check(AgentModePolicy.Parse("(Ask)") == AgentMode.Ask &&
              AgentModePolicy.Parse("Ask.") == AgentMode.Ask &&
              AgentModePolicy.Parse("[read only]") == AgentMode.Ask &&
              AgentModePolicy.Parse("Full access.") == AgentMode.Edit &&
              AgentModePolicy.Parse("\"Plan\"") == AgentMode.Plan,
            "net1707d26 mode: punctuation-wrapped names exact");
        check(AgentModePolicy.Parse("apply") == AgentMode.Plan &&
              AgentModePolicy.Parse("2") == AgentMode.Plan &&
              AgentModePolicy.Parse("ask plan") == AgentMode.Plan &&
              AgentModePolicy.Parse(null) == AgentMode.Plan,
            "net1707d26 mode: apply/numeric/unknown unchanged (guard)");
    }
}
