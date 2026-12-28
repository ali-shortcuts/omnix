using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-25 21:37):
// adjacent edges of the net2037d25 fixes. Mocked shapes only;
// no live provider proof.
public static class BughuntNet2137d25Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: "<dialect>-node/-server/-worker/-instance"
        // spellings fell through to OpenAI.
        check(ProviderProtocol.ParseMode("anthropic-node") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-server") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-worker") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-instance") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-node") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("google-server") ==
                  CustomApiMode.Gemini,
            "net2137d25 ParseMode: node/server/worker/instance mapped");
        check(ProviderProtocol.ParseMode("openai-node") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("node") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("server") ==
                  CustomApiMode.OpenAi,
            "net2137d25 ParseMode: openai-node/node unchanged (guard)");

        // G2: pasted same-dialect resource URLs kept as base:
        // OpenAI responses/batches/vector_stores/assistants
        // resource ids and responses input_items, Anthropic
        // files/skills/agents/sessions resource ids and file
        // content, Gemini generateAudio/streamGenerateSpeech.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/responses/resp_1",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/responses/resp_1/input_items",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/batches/batch_1",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/vector_stores/vs_1",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/assistants/asst_1",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/files/file_1",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/files/file_1/content",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/skills/skill_1",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/agents/agent_1",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:generateAudio",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:streamGenerateSpeech",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta",
            "net2137d25 base: resource-id pastes stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/responses/resp_1",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/responses/resp_1" &&
              // net0107d26: OpenAI /files/<id> is same-dialect
              // and now strips; organizations stays wrong-mode.
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organizations/org_1",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1/organizations/org_1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://proxy.example.com/team/v1",
                  CustomApiMode.OpenAi) ==
                  "https://proxy.example.com/team/v1",
            "net2137d25 base: wrong-mode/proxy unchanged (guard)");

        // G3: generation-done/output/text-complete, token/
        // context-capped, harm/unsafe-blocked and upstream/
        // provider-down verdicts were unknown labels;
        // formulating placeholder terminal.
        check(ProviderProtocol.NormalizeFinishReason("generation_done") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("output_complete") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("text_complete") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("token_capped") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("context_capped") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("harm_blocked") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("unsafe_blocked") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("upstream_down") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("provider_down") ==
                  ProviderProtocol.FinishError,
            "net2137d25 finish: done/capped/blocked/down verdicts");
        check(ProviderProtocol.NormalizeFinishReason("formulating") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("banana") ==
                  "banana",
            "net2137d25 finish: formulating placeholder/unknown (guard)");

        // G4: disruption/slowdown wrappers, failure_code/
        // fault_type keys, and hourly-limit, balance-depleted/
        // upgrade-required, node-unavailable types.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"disruption\":{\"code\":503}}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"slowdown\":{\"code\":\"hourly_limit_exceeded\"}}")) == 429 &&
              ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"disruption\":{\"code\":503}}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"fault_type\":\"balance_depleted\"}}")) ==
                  402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"upgrade_required\"}}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"node_unavailable\"}}")) ==
                  503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"failure_code\":429}}")) == 429,
            "net2137d25 embedded: disruption/hourly-limit classified");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"disruption\":{}}")) == null &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) == 429,
            "net2137d25 embedded: empty disruption/clean (guard)");

        // G5: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("just talk") == AgentMode.Ask &&
              AgentModePolicy.Parse("only talk") == AgentMode.Ask &&
              AgentModePolicy.Parse("no intervention") == AgentMode.Ask &&
              AgentModePolicy.Parse("answer without changes") ==
                  AgentMode.Ask &&
              AgentModePolicy.Parse("فقط صحبت کن") == AgentMode.Ask &&
              AgentModePolicy.Parse("بدون دخالت") == AgentMode.Ask &&
              AgentModePolicy.Parse("هیچ دخالتی نکن") ==
                  AgentMode.Ask,
            "net2137d25 mode parse: just-talk/no-intervention/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("apply") == AgentMode.Plan,
            "net2137d25 mode parse: plan/full/apply unchanged (guard)");

        // G6: credential segment names mariadb/couchdb/
        // influxdb/neo4j passwords and key-like
        // sb_publishable_/glcbt-/glagent-/IGQVJ segments
        // leaked into destination labels.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/mariadb-password/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/couchdb-password/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/influxdb-password/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/neo4j-password/SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/sb_publishable_SECRET5/v1")
                  .Contains("SECRET5") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/glcbt-SECRET6/v1")
                  .Contains("SECRET6") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/glagent-SECRET7/v1")
                  .Contains("SECRET7") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/IGQVJSECRET8XYZ12/v1")
                  .Contains("SECRET8"),
            "net2137d25 label: mariadb-password/sb_publishable_ masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/mariadb/v1")
                  .Contains("mariadb") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/neo4j/v1")
                  .Contains("neo4j") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/team/v1")
                  .Contains("team"),
            "net2137d25 label: benign segments unchanged (guard)");

        // G7: extra-header credential names faceprint/
        // palmvein/fingervein/voiceid segments and welcome/
        // claim code/link compounds rode along.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Faceprint") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Palmvein") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Fingervein") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Voiceid") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Welcome-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Welcome-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Claim-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Claim-Link"),
            "net2137d25 header: faceprint/welcome-code blocked");
        check(ProviderProtocol.IsValidExtraHeaderName(
                  "X-Welcome-Region") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Claim-Region") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Trace-Id"),
            "net2137d25 header: welcome-region unchanged (guard)");

        // G8: merge synonyms internet-off/network-off/fa
        // privacy, approve-before-upload, just-talk Ask,
        // vision no-capture/fa loosened.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"internet-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"network-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"اینترنت خاموش\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"approve-before-upload\"}"))
                  ["Privacy"]) == 2,
            "net2137d25 merge: internet-off/approve-upload wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"just-talk\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"only-talk\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"no-capture\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"تصویر نفرستید\"}"))
                  ["VisionOverride"]) == 2,
            "net2137d25 merge: just-talk Ask, vision no-capture");

        // G9: switch-provider advice variants the activity
        // guard missed (selected model must stay).
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use an advanced model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a top model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use the best model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a pro model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل حرفه‌ای استفاده کن") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل برتر استفاده کن"),
            "net2137d25 switch: advanced/top/best/pro-model caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Switch to Plan mode") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Best response received"),
            "net2137d25 switch: plan-mode/waiting clean (guard)");

        // G10: streaming placeholder tool args (JSON string
        // "true" / "false" / numeric 0 from weak gateways)
        // counted as a complete call beside a nameless
        // real-args half, dropping the real arguments.
        {
            var halves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_1", Name = "omnix_tool",
                    Arguments = "\"true\""
                },
                new ProviderProtocol.ToolCallParts
                {
                    Id = null, Name = null,
                    Arguments = "{\"tool\":\"read\",\"args\":{}}"
                }
            };
            var merged = ProviderProtocol.MergeUnlinkedToolHalves(halves);
            check(merged.Count == 1 &&
                  merged[0].Name == "omnix_tool" &&
                  merged[0].Arguments.Contains("\"read\""),
                "net2137d25 stream: quoted-true placeholder merges args");
            var zeroHalves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = "omnix_tool",
                    Arguments = "0"
                },
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = null,
                    Arguments = "{\"tool\":\"write\",\"args\":{}}"
                }
            };
            var mergedZero =
                ProviderProtocol.MergeUnlinkedToolHalves(zeroHalves);
            check(mergedZero.Count == 1 &&
                  mergedZero[0].Arguments.Contains("\"write\""),
                "net2137d25 stream: zero placeholder merges real args");
        }

        // G11: backtick-quoted and space-padded quoted HTML
        // media types were missed (login/captive page read
        // as a provider answer).
        check(ProviderProtocol.IsHtmlContentType(
                  "`text/html`; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "\" text/html \"; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "' text/html '; charset=utf-8"),
            "net2137d25 html: backtick/space-padded quoted detected");
        check(!ProviderProtocol.IsHtmlContentType(
                  "`application/json`; charset=utf-8") &&
              ProviderProtocol.RoundDeadlineRemainingMs(
                  60000, 1000, 5000, 90000) == 64000 &&
              ProviderProtocol.RoundDeadlineRemainingMs(
                  60000, double.PositiveInfinity, 0, 90000) == 1,
            "net2137d25 html: json/normal deadline (guard)");
    }
}
