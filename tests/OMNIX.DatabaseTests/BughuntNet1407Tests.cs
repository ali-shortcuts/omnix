using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-25 14:07):
// backlog (SSE nested-array/scalar comma grammar, privacy merge
// synonyms, ParseMode Vertex, nested reasoning_details content,
// event: error with [DONE]) + fresh hunt. Mocked shapes only.
public static class BughuntNet1407Tests
{
    private static List<string> Sse(string text)
    {
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(text)))
            return SseLineReader.ReadDataLines(stream,
                CancellationToken.None).ToList();
    }

    private static bool HasError(string text)
    {
        try
        {
            return ProviderProtocol.HasEmbeddedError(
                JObject.Parse(text));
        }
        catch { return false; }
    }

    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1 backlog: comma grammar inside nested arrays and
        // around scalar elements of a chunk array.
        check(Sse("[{\"a\":1},[1 2]]\n").Contains("[]") &&
              Sse("[[1,,2],{\"a\":1}]\n").Contains("[]") &&
              Sse("[1 2,{\"a\":1}]\n").Contains("[]") &&
              Sse("[{\"a\":1},1 2]\n").Contains("[]"),
            "net1407 sse array: nested/scalar missing comma malformed");
        check(Sse("[true false,{\"a\":1}]\n").Contains("[]") &&
              Sse("[{\"a\":1},[1,2] {\"b\":2}]\n").Contains("[]") &&
              Sse("[{\"a\":1} [1,2]]\n").Contains("[]") &&
              Sse("[{\"a\":1},\"x\" \"y\"]\n").Contains("[]"),
            "net1407 sse array: scalar/nested adjacency malformed");
        var cleanNested = Sse("[{\"a\":[1,2]},{\"b\":\"x,y\"}]\n");
        check(cleanNested.Count == 2 && !cleanNested.Contains("[]"),
            "net1407 sse array: nested commas in object clean (guard)");

        // G2 backlog: privacy merge synonyms local/offline/ask
        // failed to parse and local-wins loosened the other host.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"local\"}"))["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"offline\"}"))["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"ask\"}"))["Privacy"]) == 2,
            "net1407 merge: local/offline/ask privacy wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":\"cloud\"}"),
                  JObject.Parse("{\"Privacy\":2}"))["Privacy"]) == 2,
            "net1407 merge: cloud synonym does not loosen Ask (guard)");

        // G3 backlog: ParseMode Vertex (Google Vertex AI Gemini
        // shape) fell through to OpenAI /chat/completions.
        check(ProviderProtocol.ParseMode("vertex") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-ai") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("google-vertex") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("VertexAI") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("googleai") ==
                  CustomApiMode.Gemini,
            "net1407 ParseMode: Vertex/googleai mapped to Gemini");
        check(ProviderProtocol.ParseMode("openai") ==
                  CustomApiMode.OpenAi,
            "net1407 ParseMode: openai unchanged (guard)");

        // G4 backlog: nested reasoning_details content (string,
        // part array, nested array, object form) was invisible.
        check(ProviderProtocol.ExtractReasoningText(JObject.Parse(
                  "{\"reasoning_details\":[{\"type\":\"reasoning.text\"," +
                  "\"content\":\"deep \"}]}")) == "deep " &&
              ProviderProtocol.ExtractReasoningText(JObject.Parse(
                  "{\"reasoning_details\":[{\"content\":[" +
                  "{\"type\":\"text\",\"text\":\"more\"}]}]}")) ==
                  "more" &&
              ProviderProtocol.ExtractReasoningText(JObject.Parse(
                  "{\"reasoning_details\":[[{\"text\":\"nest\"}]]}")) ==
                  "nest" &&
              ProviderProtocol.ExtractReasoningText(JObject.Parse(
                  "{\"reasoning\":{\"content\":\"obj\"}}")) == "obj",
            "net1407 reasoning: nested content forms read");
        check(ProviderProtocol.ExtractReasoningText(JObject.Parse(
                  "{\"reasoning_details\":[{\"type\":" +
                  "\"reasoning.encrypted\",\"content\":\"SECRET\"}]}")) ==
                  null,
            "net1407 reasoning: encrypted content excluded (guard)");

        // G5 backlog: event: error with [DONE] at EOF (no blank
        // separator) and an unclosed array under event: error
        // lost the failure verdict entirely.
        var doneError = Sse("event: error\ndata: [DONE]\n\n");
        check(doneError.Count == 1 &&
              ProviderProtocol.HasEmbeddedError(
                  JObject.Parse(doneError[0])),
            "net1407 sse: event error + [DONE] is an error frame");
        var eofError = Sse("data: [DONE]\nevent: error\n");
        check(eofError.Count == 2 &&
              ProviderProtocol.HasEmbeddedError(
                  JObject.Parse(eofError[1])),
            "net1407 sse: event error at EOF after [DONE] kept");
        var bareEof = Sse("event: error\n");
        check(bareEof.Count == 1 &&
              ProviderProtocol.HasEmbeddedError(
                  JObject.Parse(bareEof[0])),
            "net1407 sse: bare event error at EOF kept");
        var arrayEof = Sse(
            "event: error\ndata: [{\"message\":\"boom\"");
        check(arrayEof.Count == 1 && HasError(arrayEof[0]),
            "net1407 sse: unclosed array under event error wrapped");

        // G6 fresh: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("view only") == AgentMode.Ask &&
              AgentModePolicy.Parse("no changes") == AgentMode.Ask &&
              AgentModePolicy.Parse("do not edit") == AgentMode.Ask &&
              AgentModePolicy.Parse("qa") == AgentMode.Ask &&
              AgentModePolicy.Parse("chat") == AgentMode.Ask,
            "net1407 mode parse: view/no-changes/qa/chat stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit,
            "net1407 mode parse: plan/full unchanged (guard)");

        // G7 fresh: boolean safety synonyms (yes/no/on/off) and
        // VisionOverride never/always/automatic in merge.
        var mergedConfirm = SettingsMerge.MergeSettings(
            JObject.Parse("{\"ConfirmEveryWrite\":false}"),
            JObject.Parse("{\"ConfirmEveryWrite\":false,\"x\":1}"),
            JObject.Parse("{\"ConfirmEveryWrite\":\"yes\"}"));
        // Remote-only change wins by three-way rule; the
        // both-changed form is the real loosening case:
        var mergedConfirm2 = SettingsMerge.MergeSettings(
            JObject.Parse("{\"ConfirmEveryWrite\":true}"),
            JObject.Parse("{\"ConfirmEveryWrite\":false}"),
            JObject.Parse("{\"ConfirmEveryWrite\":\"yes\"}"));
        var mergedMonitor = SettingsMerge.MergeSettings(
            JObject.Parse("{\"MonitorFullChatText\":true}"),
            JObject.Parse("{\"MonitorFullChatText\":true,\"x\":1}"),
            JObject.Parse("{\"MonitorFullChatText\":\"off\"}"));
        var mergedMonitor2 = SettingsMerge.MergeSettings(
            JObject.Parse("{\"MonitorFullChatText\":false}"),
            JObject.Parse("{\"MonitorFullChatText\":true}"),
            JObject.Parse("{\"MonitorFullChatText\":\"off\"}"));
        check(mergedConfirm["ConfirmEveryWrite"] != null &&
              mergedConfirm2["ConfirmEveryWrite"].Type ==
                  JTokenType.Boolean &&
              (bool)mergedConfirm2["ConfirmEveryWrite"] &&
              mergedMonitor["MonitorFullChatText"] != null &&
              mergedMonitor2["MonitorFullChatText"].Type ==
                  JTokenType.Boolean &&
              !(bool)mergedMonitor2["MonitorFullChatText"],
            "net1407 merge: yes/off boolean synonyms restrictive");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"never\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":2}"),
                  JObject.Parse("{\"VisionOverride\":\"always\"}"),
                  JObject.Parse("{\"VisionOverride\":0}"))
                  ["VisionOverride"]) == 0,
            "net1407 merge: vision never/automatic synonyms");

        // G8 fresh: credential segment names x-api-key /
        // authorization / bearer / access-key leaked the next
        // path segment into labels and persisted settings.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/x-api-key/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/authorization/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/bearer/SECRET3/v1")
                  .Contains("SECRET3"),
            "net1407 label: x-api-key/authorization/bearer masked");
        var settings = OmnixSettings.CreateDefaults();
        settings.CustomProvider.BaseUrl =
            "https://host.example/access-key/SECRET4/v1";
        settings.ClampLimits();
        check(!settings.CustomProvider.BaseUrl.Contains("SECRET4"),
            "net1407 settings: access-key path secret cut");

        // G9 fresh: error type separator/synonym spellings lost
        // their 402/429/503 classification.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"type\":\"rate-limit-exceeded\"}}")) ==
                  429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"type\":\"payment required\"}}")) ==
                  402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"type\":\"credit_exhausted\"}}")) ==
                  402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"type\":\"service-overloaded\"}}")) ==
                  503,
            "net1407 embedded: type separators/synonyms classified");

        // G10 fresh: nested/response/choice[1] embedded errors
        // carried no verdict at all.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"error\":{\"code\":402}}}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"type\":\"response.failed\",\"response\":" +
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}}")) ==
                  429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"choices\":[{\"delta\":{}}," +
                  "{\"error\":{\"code\":429}}]}")) == 429 &&
              ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"choices\":[{\"delta\":{}}," +
                  "{\"error\":{\"message\":\"x\"}}]}")),
            "net1407 embedded: nested/response/choice1 errors read");

        // G11 fresh: finish-reason variants and camel/snake/
        // nested spellings of the finish field itself.
        check(ProviderProtocol.NormalizeFinishReason("tool_call") ==
                  ProviderProtocol.FinishToolCalls &&
              ProviderProtocol.NormalizeFinishReason("truncated") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("error_limit") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("blocked") ==
                  ProviderProtocol.FinishContentFilter,
            "net1407 finish: tool_call/truncated/error_limit/blocked");
        check(ProviderProtocol.ExtractFinishReason(JObject.Parse(
                  "{\"choices\":[{\"finishReason\":\"length\"}]}")) ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.ExtractFinishReason(JObject.Parse(
                  "{\"candidates\":[{\"finish_reason\":\"SAFETY\"}]}")) ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.ExtractFinishReason(JObject.Parse(
                  "{\"message\":{\"stop_reason\":\"max_tokens\"}}")) ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.ExtractFinishReason(JObject.Parse(
                  "{\"finish_reason\":\"stop\"}")) ==
                  ProviderProtocol.FinishStop,
            "net1407 finish: camel/snake/nested fields read");

        // G12 fresh: Responses-API delta, Gemini executableCode
        // and Anthropic server_tool_use chunks were not payload.
        check(ProviderProtocol.ChunkHasPayload(JObject.Parse(
                  "{\"type\":\"response.output_text.delta\"," +
                  "\"delta\":\"hi\"}")) &&
              ProviderProtocol.ChunkHasPayload(JObject.Parse(
                  "{\"candidates\":[{\"content\":{\"parts\":[" +
                  "{\"executableCode\":{\"code\":\"print(1)\"}}]}}]}")) &&
              ProviderProtocol.ChunkHasPayload(JObject.Parse(
                  "{\"content\":[{\"type\":\"server_tool_use\"," +
                  "\"name\":\"web_search\"}]}")),
            "net1407 chunk payload: responses/code/server-tool counts");
        check(!ProviderProtocol.ChunkHasPayload(JObject.Parse(
                  "{\"type\":\"response.created\",\"delta\":\"\"}")),
            "net1407 chunk payload: empty delta unchanged (guard)");

        // G13 fresh: Gemini thought flag as 1/"yes" leaked
        // reasoning into assistant text.
        var thoughtNumeric = JObject.Parse(
            "{\"candidates\":[{\"content\":{\"parts\":[" +
            "{\"text\":\"secret thought\",\"thought\":1}," +
            "{\"text\":\"answer\"}]}}]}");
        var thoughtYes = JObject.Parse(
            "{\"candidates\":[{\"content\":{\"parts\":[" +
            "{\"text\":\"secret thought\",\"thought\":\"yes\"}," +
            "{\"text\":\"answer\"}]}}]}");
        check(ProviderProtocol.ParseGeminiText(thoughtNumeric) ==
                  "answer" &&
              ProviderProtocol.ParseGeminiText(thoughtYes) == "answer" &&
              ProviderProtocol.ParseGeminiThoughtText(thoughtNumeric) ==
                  "secret thought",
            "net1407 gemini: thought 1/yes is reasoning, not text");

        // G14 fresh: event label separator variants
        // (fatal-error, stream-failure) were not error events.
        var fatal = Sse(
            "event: fatal-error\ndata: {\"message\":\"boom\"}\n\n");
        var streamFailure = Sse(
            "event: stream-failure\ndata: {\"message\":\"boom\"}\n\n");
        check(fatal.Count == 1 &&
              ProviderProtocol.HasEmbeddedError(JObject.Parse(fatal[0])) &&
              streamFailure.Count == 1 &&
              ProviderProtocol.HasEmbeddedError(
                  JObject.Parse(streamFailure[0])),
            "net1407 sse: fatal-error/stream-failure are errors");
    }
}
