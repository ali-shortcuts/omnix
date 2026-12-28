using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers bug-hunt lane (2026-12-26 22:37): backlog --
// {value}-wrapped particles in streaming tool-call
// index/id accumulators; Ask/Plan/Full structural
// shapes. Fresh -- {value} containers in non-streaming
// tool-call parts, streaming client navigation,
// settings merge/load + model settings-change shapes.
public static class BughuntNet2237d26Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }
    private static int IntOf(JToken t)
    { return t != null && t.Type == JTokenType.Integer ? (int)t : -999; }
    private static bool BoolOf(JToken t)
    { return t != null && t.Type == JTokenType.Boolean && (bool)t; }
    private static string Source(params string[] parts)
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
            dir = dir.Parent;
        string path = dir != null ? dir.FullName : Directory.GetCurrentDirectory();
        foreach (string part in parts) path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: SafeInt/SafeBool read {value} wrappers: a
        // wrapped streaming tool index read null, so
        // parallel calls merged into the most-recent
        // accumulator; wrapped done/thought/has_more
        // read as absent. String forms stay strict.
        check(ProviderProtocol.SafeInt(
                  J("{\"index\":{\"value\":2}}")["index"]) == 2 &&
              ProviderProtocol.SafeInt(
                  J("{\"index\":{\"value\":{\"value\":-1}}}")["index"]) == -1 &&
              ProviderProtocol.SafeInt(
                  J("{\"index\":{\"value\":\"2\"}}")["index"]) == null &&
              ProviderProtocol.SafeBool(
                  J("{\"done\":{\"value\":true}}")["done"]) == true &&
              ProviderProtocol.SafeBool(
                  J("{\"done\":{\"value\":\"true\"}}")["done"]) == null &&
              ProviderProtocol.SafeTokenCount(
                  J("{\"n\":{\"value\":42}}")["n"]) == 42,
            "net2237d26 safe scalars: {value} index/done/count read, string stays null");

        // G2: non-streaming OpenAI tool calls under
        // {value} containers at every level (choices,
        // message, tool_calls, entry, function) and
        // sole-{value} arguments (string or object):
        // previously dropped or decoded as an empty
        // name call with {"value":...} arguments.
        var openAi = ProviderProtocol.ParseOpenAiToolCallParts(J(
            "{\"choices\":{\"value\":[{\"message\":{\"value\":{\"tool_calls\":{\"value\":[{\"value\":{\"id\":{\"value\":\"c1\"},\"type\":{\"value\":\"function\"},\"function\":{\"value\":{\"name\":{\"value\":\"omnix_tool\"},\"arguments\":{\"value\":\"{\\\"tool\\\":\\\"read_range\\\",\\\"args\\\":{}}\"}}}}}]}}}}]}}"));
        check(openAi.Count == 1 && openAi[0].Id == "c1" &&
              openAi[0].Name == "omnix_tool" &&
              openAi[0].Arguments.Contains("read_range") &&
              !openAi[0].Arguments.Contains("\"value\""),
            "net2237d26 openai parts: {value} containers + arguments read");
        var legacy = ProviderProtocol.ParseOpenAiToolCallParts(J(
            "{\"choices\":[{\"delta\":{\"value\":{\"function_call\":" +
            "{\"value\":{\"name\":\"omnix_tool\",\"arguments\":" +
            "{\"value\":{\"tool\":\"read_range\",\"args\":{}}}}}}}}]}"));
        check(legacy.Count == 1 && legacy[0].Name == "omnix_tool" &&
              legacy[0].Arguments.Contains("read_range"),
            "net2237d26 openai parts: {value} delta/legacy/object-args read");
        check(ProviderProtocol.ToolArgumentsJson(
                  J("{\"a\":{\"value\":5,\"other\":1}}")["a"]) ==
              "{\"value\":5,\"other\":1}",
            "net2237d26 arguments: multi-key value arg untouched");

        // G3: Anthropic tool_use under {value} message /
        // content / block / input containers.
        var anthropic = ProviderProtocol.ParseAnthropicToolCallParts(J(
            "{\"message\":{\"value\":{\"content\":{\"value\":[" +
            "{\"value\":{\"type\":{\"value\":\"tool_use\"},\"id\":\"t1\"," +
            "\"name\":\"omnix_tool\",\"input\":{\"value\":" +
            "{\"tool\":\"read_range\",\"args\":{}}}}}]}}}}"));
        check(anthropic.Count == 1 && anthropic[0].Id == "t1" &&
              anthropic[0].Name == "omnix_tool" &&
              anthropic[0].Arguments.Contains("read_range"),
            "net2237d26 anthropic parts: {value} containers read");

        // G4: streaming client navigation must not use
        // bare SelectToken paths that die on a {value}
        // intermediate, and streamed text/thinking/
        // partial_json/model/refusal scalars unwrap.
        string client = Source("src", "OMNIX.Core",
            "AiGateway", "Http", "OpenAiCompatibleClient.cs");
        check(!client.Contains("choices[0].delta.tool_calls") &&
              !client.Contains("choices[0].message.tool_calls") &&
              !client.Contains("content_block.id") &&
              client.Contains("ValueObject") &&
              client.Contains("ScalarText(chunk[\"model\"])") &&
              client.Contains("ScalarText(partialToken)"),
            "net2237d26 streaming: {value}-safe navigation + scalars");

        // G5: Ask/Plan/Full structural shapes in the
        // settings merge: wrapped/array/name forms must
        // normalize to the enum int (a verbatim wrapped
        // clone crashed ToObject and loosened Ask to
        // the Plan default), both-changed races read
        // the wrapped side, and the local explicit
        // mode choice still wins.
        var merged = SettingsMerge.MergeSettings(
            J("{\"AgentMode\":0,\"Privacy\":1}"),
            J("{\"AgentMode\":0,\"Privacy\":1}"),
            J("{\"AgentMode\":{\"value\":\"Ask\"}," +
              "\"Privacy\":[\"LocalOnly\"]}"));
        check(IntOf(merged["AgentMode"]) == (int)AgentMode.Ask &&
              IntOf(merged["Privacy"]) == 0,
            "net2237d26 merge: {value}/array safety shapes normalize");
        var race = SettingsMerge.MergeSettings(
            J("{\"AgentMode\":0,\"Privacy\":1,\"ConfirmEveryWrite\":false}"),
            J("{\"AgentMode\":{\"value\":\"Full access\"}," +
              "\"Privacy\":{\"value\":\"CloudAllowed\"}," +
              "\"ConfirmEveryWrite\":{\"value\":false}}"),
            J("{\"AgentMode\":\"Ask\",\"Privacy\":\"LocalOnly\"," +
              "\"ConfirmEveryWrite\":true}"));
        check(IntOf(race["AgentMode"]) == (int)AgentMode.Edit &&
              IntOf(race["Privacy"]) == 0 &&
              BoolOf(race["ConfirmEveryWrite"]) == true,
            "net2237d26 merge: wrapped race sides read, restrictive wins");

        // G6: mode name structural strings + model
        // settings-change shapes: JSON-wrapped mode
        // strings fell through to Plan (loosening Ask);
        // {value}/array/{name} agentMode values and a
        // {value} changes container were rejected.
        check(AgentModePolicy.Parse("{\"value\":\"Ask\"}") ==
                  AgentMode.Ask &&
              AgentModePolicy.Parse("[\"Full access\"]") ==
                  AgentMode.Edit &&
              AgentModePolicy.Parse("{\"mode\":\"پرسش\"}") ==
                  AgentMode.Ask,
            "net2237d26 mode parse: structural wrappers read");
        string error;
        var change = ModelSelfAccess.Parse(
            "{\"changes\":{\"value\":{\"agentMode\":" +
            "{\"value\":\"Ask\"}}}}",
            OmnixSettings.CreateDefaults(), "Excel", out error);
        var change2 = ModelSelfAccess.Parse(
            "{\"agentMode\":[\"Full access\"]," +
            "\"teachingMode\":{\"value\":true}}",
            OmnixSettings.CreateDefaults(), "Excel", out error);
        check(change != null && change.AgentMode == "Ask" &&
              change2 != null && change2.AgentMode == "Full access" &&
              change2.TeachingMode == true,
            "net2237d26 model settings: structural agentMode read");
    }
}
