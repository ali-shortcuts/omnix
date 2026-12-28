using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;

// Providers/modes bug-hunt lane (2026-12-26 18:07): backlog
// streaming/finish-reason wrappers, MergeKeys spaced keys,
// DeepEqual 1 vs 1.0; then same structural parity for chunk
// payload, usage containers and Gemini tool-call args.
public static class BughuntNet1807d26Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }

    public static void Run(Action<bool, string> check)
    {
        // G1 (backlog): finish-reason wrappers. Error/content
        // paths already honour choices/candidates as a single
        // object and response/data nesting; ExtractFinishReason
        // read only choices[0]/candidates[0] at top level, so a
        // length/safety verdict in those wrappers was invisible
        // and truncated text passed as a complete answer. The
        // verdict as an object/array, and snake prompt_feedback,
        // are the same field in another container.
        check(ProviderProtocol.ExtractFinishReason(J(
                  "{\"choices\":{\"finish_reason\":\"length\"}}"))
                  == ProviderProtocol.FinishLength &&
              ProviderProtocol.ExtractFinishReason(J(
                  "{\"candidates\":{\"finishReason\":\"SAFETY\"}}"))
                  == ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.ExtractFinishReason(J(
                  "{\"response\":{\"choices\":[{\"finish_reason\":" +
                  "\"tool_calls\"}]}}"))
                  == ProviderProtocol.FinishToolCalls &&
              ProviderProtocol.ExtractFinishReason(J(
                  "{\"data\":{\"candidates\":[{\"finishReason\":" +
                  "\"STOP\"}]}}")) == ProviderProtocol.FinishStop &&
              ProviderProtocol.ExtractFinishReason(J(
                  "{\"output\":[{\"finish_reason\":\"length\"}]}"))
                  == ProviderProtocol.FinishLength &&
              ProviderProtocol.ExtractFinishReason(J(
                  "{\"choices\":[{\"finish_reason\":" +
                  "{\"reason\":\"length\"}}]}"))
                  == ProviderProtocol.FinishLength &&
              ProviderProtocol.ExtractFinishReason(J(
                  "{\"finish_reason\":[\"stop\"]}"))
                  == ProviderProtocol.FinishStop &&
              ProviderProtocol.ExtractFinishReason(J(
                  "{\"prompt_feedback\":{\"block_reason\":" +
                  "\"SAFETY\"}}"))
                  == ProviderProtocol.FinishContentFilter,
            "net1807d26 finish: wrapper containers honoured");
        check(ProviderProtocol.ExtractFinishReason(J(
                  "{\"choices\":{\"delta\":{\"content\":\"hi\"}}}"))
                  == null &&
              ProviderProtocol.ExtractFinishReason(J(
                  "{\"choices\":[{\"finish_reason\":" +
                  "\"in_progress\"}]}")) == null &&
              ProviderProtocol.ExtractFinishReason(J(
                  "{\"prompt_feedback\":{\"block_reason\":" +
                  "\"BLOCK_REASON_UNSPECIFIED\"}}")) == null,
            "net1807d26 finish: clean/in-progress unchanged (guard)");

        // G2 (backlog): MergeKeys spaced keys. A provider name
        // or key value pasted with surrounding whitespace is
        // the same entry; untrimmed, the spaced name read as a
        // different provider (stored key lost / deletion of
        // the real one missed) and a whitespace-only value
        // read as a present key instead of a deletion.
        {
            var merged = SettingsMerge.MergeKeys(
                new Dictionary<string, string> { { "gemini", "k1" } },
                new Dictionary<string, string>
                    { { " gemini ", " k2 " } },
                new Dictionary<string, string> { { "gemini", "k1" } });
            var deleted = SettingsMerge.MergeKeys(
                new Dictionary<string, string> { { "gemini", "k1" } },
                new Dictionary<string, string>
                    { { "gemini", "   " } },
                new Dictionary<string, string> { { "gemini", "k3" } });
            check(merged.Count == 1 &&
                  merged.ContainsKey("gemini") &&
                  merged["gemini"] == "k2" &&
                  deleted.Count == 0 &&
                  SettingsMerge.KeysEqual(
                      new Dictionary<string, string>
                          { { " gemini ", "k1" } },
                      new Dictionary<string, string>
                          { { "gemini", "k1" } }),
                "net1807d26 keys: spaced name/value trimmed, ws deletes");
            var guard = SettingsMerge.MergeKeys(
                new Dictionary<string, string> { { "gemini", "k1" } },
                new Dictionary<string, string> { { "Gemini", "k2" } },
                new Dictionary<string, string> { { "gemini", "k1" } });
            check(guard.Count == 1 && guard["gemini"] == "k2",
                "net1807d26 keys: case-insensitive unchanged (guard)");
        }

        // G3 (backlog): DeepEqual 1 vs 1.0. A hand-edited or
        // reserialised settings file writes the same number as
        // a float; JToken.DeepEquals calls it changed, so an
        // untouched local value beat the other host's real
        // change and a remote deletion was not honoured.
        {
            JObject m1 = SettingsMerge.MergeSettings(
                J("{\"Cfg\":{\"n\":1}}"), J("{\"Cfg\":{\"n\":1.0}}"),
                J("{\"Cfg\":{\"n\":2}}"));
            JObject m2 = SettingsMerge.MergeSettings(
                J("{\"Cfg\":{\"n\":1}}"), J("{\"Cfg\":{\"n\":1.0}}"),
                J("{\"Cfg\":{}}"));
            check((int)m1["Cfg"]["n"] == 2 &&
                  (m2["Cfg"] as JObject)["n"] == null &&
                  SettingsMerge.DiffFields(
                      J("{\"n\":1,\"a\":[1,2.0]}"),
                      J("{\"n\":1.0,\"a\":[1.0,2]}")).Count == 0,
                "net1807d26 merge: 1 equals 1.0 (nested/array)");
            check(SettingsMerge.DiffFields(
                      J("{\"n\":1}"), J("{\"n\":1.5}")).Count == 1 &&
                  SettingsMerge.DiffFields(
                      J("{\"n\":1}"), J("{\"n\":\"1\"}")).Count == 1 &&
                  SettingsMerge.DiffFields(
                      J("{\"n\":1}"), J("{\"n\":true}")).Count == 1,
                "net1807d26 merge: 1 vs 1.5/\"1\"/true differ (guard)");
        }

        // G4: chunk payload wrappers (streaming parity with
        // G1). choices as object, response/data nesting,
        // Responses output content, and tool_calls as a single
        // object read as no payload, so post-terminal splices
        // passed and media/tool-only replies read as empty.
        check(ProviderProtocol.ChunkHasPayload(J(
                  "{\"choices\":{\"delta\":{\"content\":\"hi\"}}}")) &&
              ProviderProtocol.ChunkHasPayload(J(
                  "{\"response\":{\"choices\":[{\"delta\":" +
                  "{\"content\":\"hi\"}}]}}")) &&
              ProviderProtocol.ChunkHasPayload(J(
                  "{\"data\":{\"choices\":[{\"message\":" +
                  "{\"content\":\"hi\"}}]}}")) &&
              ProviderProtocol.ChunkHasPayload(J(
                  "{\"output\":[{\"content\":[{\"type\":" +
                  "\"output_text\",\"text\":\"hi\"}]}]}")) &&
              ProviderProtocol.ChunkHasPayload(J(
                  "{\"choices\":[{\"delta\":{\"tool_calls\":" +
                  "{\"function\":{\"name\":\"f\"}}}}]}")),
            "net1807d26 payload: wrapper containers honoured");
        check(!ProviderProtocol.ChunkHasPayload(J(
                  "{\"choices\":{\"delta\":{}}}")) &&
              !ProviderProtocol.ChunkHasPayload(J(
                  "{\"output\":[{\"content\":[]}]}")) &&
              !ProviderProtocol.ChunkHasPayload(J(
                  "{\"usage\":{\"prompt_tokens\":5}}")),
            "net1807d26 payload: empty/usage unchanged (guard)");

        // G5: usage containers. The same usage object nested
        // under data/result/message (prompt_tokens spelling),
        // as a one-item array, or Gemini metadata under
        // response, read as zero spend.
        {
            int? prompt, completion;
            ProviderProtocol.ExtractUsage(J(
                "{\"data\":{\"usage\":{\"prompt_tokens\":100," +
                "\"completion_tokens\":10}}}"),
                out prompt, out completion);
            bool a = prompt == 100 && completion == 10;
            ProviderProtocol.ExtractUsage(J(
                "{\"message\":{\"usage\":{\"prompt_tokens\":90," +
                "\"completion_tokens\":9}}}"),
                out prompt, out completion);
            bool b = prompt == 90 && completion == 9;
            ProviderProtocol.ExtractUsage(J(
                "{\"usage\":[{\"prompt_tokens\":80," +
                "\"completion_tokens\":8}]}"),
                out prompt, out completion);
            bool c = prompt == 80 && completion == 8;
            ProviderProtocol.ExtractUsage(J(
                "{\"response\":{\"usageMetadata\":{" +
                "\"promptTokenCount\":70," +
                "\"candidatesTokenCount\":7}}}"),
                out prompt, out completion);
            bool d = prompt == 70 && completion == 7;
            check(a && b && c && d,
                "net1807d26 usage: data/message/array/response read");
        }

        // G6: Gemini tool-call argument containers. Args under
        // arguments/parameters/input (the names sibling
        // dialects use) or the call as a bare part read as an
        // empty-args call; a thought part stays excluded.
        {
            var calls = ProviderProtocol.ParseGeminiFunctionCalls(J(
                "{\"candidates\":[{\"content\":{\"parts\":[" +
                "{\"functionCall\":{\"name\":\"f\"," +
                "\"arguments\":{\"x\":1}}}]}}]}"));
            var calls2 = ProviderProtocol.ParseGeminiFunctionCalls(J(
                "{\"candidates\":[{\"content\":{\"parts\":[" +
                "{\"function_call\":{\"name\":\"g\"," +
                "\"input\":{\"y\":2}}}]}}]}"));
            check(calls.Count == 1 && calls[0].Key == "f" &&
                  calls[0].Value.Contains("\"x\":1") &&
                  calls2.Count == 1 && calls2[0].Key == "g" &&
                  calls2[0].Value.Contains("\"y\":2"),
                "net1807d26 gemini: arguments/input args honoured");
            var thought = ProviderProtocol.ParseGeminiFunctionCalls(J(
                "{\"candidates\":[{\"content\":{\"parts\":[" +
                "{\"thought\":true,\"functionCall\":{\"name\":\"f\"," +
                "\"args\":{}}}]}}]}"));
            check(thought.Count == 0,
                "net1807d26 gemini: thought call excluded (guard)");
        }
    }
}
