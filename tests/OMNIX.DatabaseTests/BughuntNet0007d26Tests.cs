using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-26 00:07):
// salvaged unique backlog variants from the cancelled
// net2107d25/net2307d25 cycles (connector/plugin/upstream,
// realtime/translations, organizations/workspaces,
// streamGenerateAudio, chat/turn-complete, exhausted/cap,
// interruption/advisory, azure/jenkins passwords, gait/dna
// headers, upload-off/offline-first, capable/latest switch,
// BOM html) plus fresh adjacent variants. Mocked shapes
// only; no live provider proof.
public static class BughuntNet0007d26Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: "<dialect>-connector/-plugin/-upstream/
        // -extension/-integration/-module" fell through.
        check(ProviderProtocol.ParseMode("anthropic-connector") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-plugin") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-upstream") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-extension") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-integration") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("google-module") ==
                  CustomApiMode.Gemini,
            "net0007d26 ParseMode: connector/plugin/upstream mapped");
        check(ProviderProtocol.ParseMode("openai-connector") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("connector") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("upstream") ==
                  CustomApiMode.OpenAi,
            "net0007d26 ParseMode: openai-connector unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/realtime/translations",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/containers/ctr_1/files",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/uploads/upl_1/parts",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organizations",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/workspaces/ws_1",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:streamGenerateAudio",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:generateMusic",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta",
            "net0007d26 base: translations/organizations stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/realtime/translations",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/realtime/translations" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organizations",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1/organizations" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://proxy.example.com/team/v1",
                  CustomApiMode.OpenAi) ==
                  "https://proxy.example.com/team/v1",
            "net0007d26 base: wrong-mode/proxy unchanged (guard)");

        // G3: chat/conversation/turn-complete, exhausted/cap,
        // spam/hate-blocked, backend/host-unavailable verdicts;
        // buffering/fetching/analyzing placeholders terminal.
        check(ProviderProtocol.NormalizeFinishReason("chat_complete") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason(
                  "conversation_complete") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("turn_completed") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("output_exhausted") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("length_limit") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("token_cap") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("spam_blocked") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("hate_blocked") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason(
                  "backend_unavailable") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("host_unavailable") ==
                  ProviderProtocol.FinishError,
            "net0007d26 finish: chat-complete/exhausted/blocked verdicts");
        check(ProviderProtocol.NormalizeFinishReason("buffering") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("fetching") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("analyzing") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("evaluating") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("planning") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("banana") ==
                  "banana",
            "net0007d26 finish: buffering placeholder/unknown (guard)");

        // G4: interruption/advisory wrappers, error_http_status/
        // failure_status_code/error_kind keys, minute-limit,
        // wallet-depleted, model-busy/server-at-capacity types.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"interruption\":{\"code\":\"minute_limit_exceeded\"}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"advisory\":{\"code\":503}}")) == 503 &&
              ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"interruption\":{\"code\":503}}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"error_kind\":\"wallet_depleted\"}}")) ==
                  402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"model_busy\"}}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"server_at_capacity\"}}")) ==
                  503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"error_http_status\":429}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"failure_status_code\":402}}")) == 402,
            "net0007d26 embedded: interruption/minute-limit classified");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"interruption\":{}}")) == null &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) == 429,
            "net0007d26 embedded: empty interruption/clean (guard)");

        // G5: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("advise only") == AgentMode.Ask &&
              AgentModePolicy.Parse("guidance only") == AgentMode.Ask &&
              AgentModePolicy.Parse("no meddling") == AgentMode.Ask &&
              AgentModePolicy.Parse("reply only") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط مشاوره") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط نظر بده") == AgentMode.Ask &&
              AgentModePolicy.Parse("دخالت نکنید") == AgentMode.Ask,
            "net0007d26 mode parse: advise/guidance/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("apply") == AgentMode.Plan,
            "net0007d26 mode parse: plan/full/apply unchanged (guard)");

        // G6: credential segment names azure/aws/jenkins/npm
        // passwords and key-like HRKU-/dp.st./EAAC segments
        // leaked into destination labels.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/azure-password/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/aws-password/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/jenkins-password/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/npm-password/SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/HRKU-SECRET5/v1")
                  .Contains("SECRET5") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/dp.st.SECRET6/v1")
                  .Contains("SECRET6") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/EAACSECRET7XYZ12/v1")
                  .Contains("SECRET7") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/openai-password/SECRET8/v1")
                  .Contains("SECRET8"),
            "net0007d26 label: azure-password/HRKU- masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/azure/v1")
                  .Contains("azure") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/jenkins/v1")
                  .Contains("jenkins") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/team/v1")
                  .Contains("team"),
            "net0007d26 label: benign segments unchanged (guard)");

        // G7: extra-header credential names gait/keystroke/
        // dna/genome and activation/pairing/enrollment-link,
        // passwordless-code compounds rode along.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Gait") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Keystroke") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Dna") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Genome") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Activation-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Pairing-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Enrollment-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Passwordless-Code"),
            "net0007d26 header: gait/activation-link blocked");
        check(ProviderProtocol.IsValidExtraHeaderName(
                  "X-Activation-Region") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Pairing-Region") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Trace-Id"),
            "net0007d26 header: activation-region unchanged (guard)");

        // G8: merge synonyms upload-off/sharing-off/offline-
        // first/cloud-blocked/fa privacy, confirm-before-
        // upload, advise-only Ask, vision screenshot-blocked.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"upload-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"offline-first\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"cloud-blocked\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"آپلود خاموش\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse(
                      "{\"Privacy\":\"confirm-before-upload\"}"))
                  ["Privacy"]) == 2,
            "net0007d26 merge: upload-off/offline-first wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"advise-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"guidance-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"screenshot-blocked\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"screen-capture-off\"}"))
                  ["VisionOverride"]) == 2,
            "net0007d26 merge: advise-only Ask, vision blocked");

        // G9: switch-provider advice variants missed
        // (selected model must stay, no switch dialog).
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a more capable model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a leading model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use the latest model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a flagship provider") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل توانمندتر استفاده کن") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل پیشرفته استفاده کن"),
            "net0007d26 switch: capable/latest/leading-model caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Switch to Plan mode") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Latest response received"),
            "net0007d26 switch: plan-mode/waiting clean (guard)");

        // G10: streaming placeholder tool args (JSON string
        // "[]"/"{}" and bare 0.0 from weak gateways) counted
        // as complete beside a nameless real-args half.
        {
            var halves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_1", Name = "omnix_tool",
                    Arguments = "\"[]\""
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
                "net0007d26 stream: quoted-array placeholder merges");
            var zeroHalves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = "omnix_tool",
                    Arguments = "0.0"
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
                "net0007d26 stream: 0.0 placeholder merges real args");
        }

        // G11: BOM/ZWSP/NBSP-prefixed and space-slashed HTML
        // media types missed; deadline cap unchanged.
        check(ProviderProtocol.IsHtmlContentType(
                  "\uFEFFtext/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "\u200Btext/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "\u00A0text/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text / html; charset=utf-8") &&
              ProviderProtocol.RoundDeadlineRemainingMs(
                  60000, 1000, double.PositiveInfinity,
                  double.PositiveInfinity) <= 600000,
            "net0007d26 html: BOM/ZWSP/spaced detected, capped");
        check(!ProviderProtocol.IsHtmlContentType(
                  "\uFEFFapplication/json; charset=utf-8") &&
              ProviderProtocol.RoundDeadlineRemainingMs(
                  60000, 1000, 5000, 90000) == 64000,
            "net0007d26 html: BOM json/normal deadline (guard)");
    }
}
