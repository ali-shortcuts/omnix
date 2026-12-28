using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-26 06:37):
// root-class round (depot/harbor suffixes, refunds pastes,
// _archived/_quarantined/_terminated verdicts, any
// *_reason_code and *_channel/*_transport error keys,
// forecast-only Ask, any <service>-consumer-key masking,
// any *eyelid header, location-tracking-off merge,
// most-recommended switch, single-angle stream placeholder,
// Unicode-EnclosingMark html, compound retry durations).
// Mocked shapes only.
public static class BughuntNet0637d26Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: "<dialect>-depot/-harbor/-terminal/-kiosk/-booth"
        // and alongside-bedrock / alongside-vertex-ai compounds
        // fell through to OpenAI.
        check(ProviderProtocol.ParseMode("anthropic-depot") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-harbor") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-terminal") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-kiosk") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-booth") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("google-depot") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("claude-alongside-bedrock") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-alongside-vertex-ai") ==
                  CustomApiMode.Gemini,
            "net0637d26 ParseMode: depot/harbor mapped");
        check(ProviderProtocol.ParseMode("openai-depot") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("depot") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("harbor") ==
                  CustomApiMode.OpenAi,
            "net0637d26 ParseMode: openai-depot unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/refunds",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/receipts",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/statements",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/charges",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/workspaces/ws_1/refunds",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organizations/org_1/receipts",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:paraphraseText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:humanizeText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:simplifyText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:elaborateText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta",
            "net0637d26 base: refunds/receipts/paraphrase stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/refunds",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/projects/proj_1/refunds" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://proxy.example.com/team/v1",
                  CustomApiMode.OpenAi) ==
                  "https://proxy.example.com/team/v1",
            "net0637d26 base: wrong-mode/proxy unchanged (guard)");

        // G3: root suffix verdicts <x>_archived/_retired stop,
        // <x>_quarantined/_suppressed content-filter,
        // <x>_terminated error; bootstrapping placeholders.
        check(ProviderProtocol.NormalizeFinishReason("dialog_archived") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("workflow_retired") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("violence_quarantined") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("profanity_suppressed") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("session_terminated") ==
                  ProviderProtocol.FinishError,
            "net0637d26 finish: archived/quarantined/terminated root");
        check(ProviderProtocol.NormalizeFinishReason("bootstrapping") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("seeding") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("compacting") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("draining") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("throttling") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("not_archived") ==
                  "not_archived" &&
              ProviderProtocol.NormalizeFinishReason("not_quarantined") ==
                  "not_quarantined" &&
              ProviderProtocol.NormalizeFinishReason("banana") ==
                  "banana",
            "net0637d26 finish: bootstrapping placeholder/negated (guard)");

        // G4: any *_reason_code/*_detail_code numeric key and
        // any *_channel/*_transport type key; root type suffixes
        // _exhausted/_frozen/_deactivated.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"event_channel\":\"hourly_exhausted\"}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"alert_transport\":\"account_frozen\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"project_deactivated\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"relay_reason_code\":429}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"cdn_detail_code\":503}}")) == 503,
            "net0637d26 embedded: any reason-code/channel key root");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{}}")) == null &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) == 429,
            "net0637d26 embedded: empty/clean unchanged (guard)");

        // G5: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("forecast only") == AgentMode.Ask &&
              AgentModePolicy.Parse("predict only") == AgentMode.Ask &&
              AgentModePolicy.Parse("critique only") == AgentMode.Ask &&
              AgentModePolicy.Parse("assess only") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط پیش‌بینی کن") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط نقد کن") == AgentMode.Ask,
            "net0637d26 mode parse: forecast/critique/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("apply") == AgentMode.Plan,
            "net0637d26 mode parse: plan/full/apply unchanged (guard)");

        // G6: any "<service>-consumer-key/-server-key/
        // -webhook-key/-client-key" segment carries its
        // value; hailuo_/minimax_/suno_ key shapes leaked.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/stripe-consumer-key/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-server-key/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-webhook-key/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-client-key/SECRET7/v1")
                  .Contains("SECRET7") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/hailuo_SECRET4SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/minimax_SECRET5SECRET5/v1")
                  .Contains("SECRET5") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/suno_SECRET6SECRET6/v1")
                  .Contains("SECRET6"),
            "net0637d26 label: any-service-consumer-key masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/keyboard/v1")
                  .Contains("keyboard") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/minimax/v1")
                  .Contains("minimax") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/monkey/v1")
                  .Contains("monkey"),
            "net0637d26 label: keyboard/minimax unchanged (guard)");

        // G7: any "<body>-eyelid/-eyebrow/-eyelash" biometric
        // header and any "<app>-recovery-link/-recovery-code/
        // -reset-code" compound.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Lefteyelid") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Righteyebrow") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Eyeeyelash") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Signal-Recovery-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Discord-Recovery-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Slack-Reset-Code"),
            "net0637d26 header: lefteyelid/recovery-link root blocked");
        check(ProviderProtocol.IsValidExtraHeaderName("X-Region") &&
              ProviderProtocol.IsValidExtraHeaderName(
                  "X-Country-Code") &&
              ProviderProtocol.IsValidExtraHeaderName(
                  "X-Language-Code"),
            "net0637d26 header: region/country unchanged (guard)");

        // G8: merge synonyms location-tracking-off/
        // no-location-tracking/beacon-tracking-off privacy,
        // consent/permission-before-send,
        // forecast/critique/assess-only Ask,
        // vision panel/tab-blocked.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"location-tracking-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"no-location-tracking\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"beacon-tracking-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse(
                      "{\"Privacy\":\"consent-before-send\"}"))
                  ["Privacy"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse(
                      "{\"Privacy\":\"permission-before-send\"}"))
                  ["Privacy"]) == 2,
            "net0637d26 merge: location-tracking-off/consent wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"forecast-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"critique-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"assess-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"panel-blocked\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"tab-blocked\"}"))
                  ["VisionOverride"]) == 2,
            "net0637d26 merge: forecast-only Ask, vision blocked");

        // G9: switch-provider advice variants missed
        // (selected model must stay, no switch dialog).
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a most-recommended model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a highest-scoring model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use the best-value model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a top-performing model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل توصیه‌شده‌تر استفاده کن"),
            "net0637d26 switch: most-recommended/best-value caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Switch to Plan mode") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Most-recommended response received"),
            "net0637d26 switch: plan-mode/waiting clean (guard)");

        // G10: streaming placeholder tool args (single-angle
        // quoted null, black square) counted complete beside
        // a nameless real-args half.
        {
            var halves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_1", Name = "omnix_tool",
                    Arguments = "\u3008null\u3009"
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
                "net0637d26 stream: single-angle placeholder merges");
            var squareHalves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = "omnix_tool",
                    Arguments = "\u25A0"
                },
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = null,
                    Arguments = "{\"tool\":\"write\",\"args\":{}}"
                }
            };
            var mergedSquare =
                ProviderProtocol.MergeUnlinkedToolHalves(squareHalves);
            check(mergedSquare.Count == 1 &&
                  mergedSquare[0].Arguments.Contains("\"write\""),
                "net0637d26 stream: black-square placeholder merges");
        }

        // G11: Unicode EnclosingMark (Me) characters inside
        // the HTML media type.
        check(ProviderProtocol.IsHtmlContentType(
                  "text\u20DD/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text\u20E3/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text/\u20DEhtml; charset=utf-8"),
            "net0637d26 html: unicode-enclosingmark detected");
        check(!ProviderProtocol.IsHtmlContentType(
                  "application\u20DD/json; charset=utf-8") &&
              !ProviderProtocol.IsHtmlContentType(
                  "text/html5; charset=utf-8"),
            "net0637d26 html: enclosingmark json unchanged (guard)");

        // G12 (structural): compound retry durations from
        // gateways ("1m30s", "2m", "1h", "500ms") parsed as
        // no wait at all, so the retry resent immediately
        // against an explicit provider wait.
        check(ProviderProtocol.ParseRetryDelay("1m30s") == 90 &&
              ProviderProtocol.ParseRetryDelay("2m") == 120 &&
              ProviderProtocol.ParseRetryDelay("1h") == 3600 &&
              ProviderProtocol.ParseRetryDelay("500ms") == 1 &&
              ProviderProtocol.ParseRetryDelay("1m30.5s") == 91 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"1m30s\"}]}}")
                  == 90 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"2m\"}]}}"))
                  == 120,
            "net0637d26 retry: compound duration wait honoured");
        check(ProviderProtocol.ParseRetryDelay("never") == null &&
              ProviderProtocol.ParseRetryDelay("-5s") == null &&
              ProviderProtocol.ParseRetryDelay("1m30x") == null &&
              ProviderProtocol.ParseRetryDelay("m30s") == null &&
              ProviderProtocol.ParseRetryDelay("30s") == 30 &&
              ProviderProtocol.ParseRetryDelay("2.5s") == 3,
            "net0637d26 retry: invalid/plain unchanged (guard)");
    }
}
