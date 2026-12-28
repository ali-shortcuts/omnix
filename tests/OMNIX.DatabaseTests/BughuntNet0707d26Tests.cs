using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-26 07:07):
// root-class round (wharf/lounge suffixes, payouts pastes,
// _finalized/_flagged/_crashed verdicts, any
// *_result_code and *_medium/*_via error keys,
// evaluate-only Ask, any <service>-device-key masking,
// any *jawline header, gps-tracking-off merge,
// highest-quality switch, lenticular-bracket stream
// placeholder, Unicode-SpacingCombiningMark html,
// long-form/space retry durations).
// Mocked shapes only.
public static class BughuntNet0707d26Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: "<dialect>-wharf/-lounge/-marina/-atrium/-terrace"
        // and beside-bedrock / beside-vertex-ai compounds
        // fell through to OpenAI.
        check(ProviderProtocol.ParseMode("anthropic-wharf") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-lounge") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-marina") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-atrium") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-terrace") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("google-wharf") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("claude-beside-bedrock") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-beside-vertex-ai") ==
                  CustomApiMode.Gemini,
            "net0707d26 ParseMode: wharf/lounge mapped");
        check(ProviderProtocol.ParseMode("openai-wharf") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("wharf") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("lounge") ==
                  CustomApiMode.OpenAi,
            "net0707d26 ParseMode: openai-wharf unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/payouts",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/settlements",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/wallets",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/topups",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/workspaces/ws_1/payouts",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organizations/org_1/settlements",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:rewordText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:formalizeText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:clarifyText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:restyleText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta",
            "net0707d26 base: payouts/settlements/reword stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/payouts",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/projects/proj_1/payouts" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://proxy.example.com/team/v1",
                  CustomApiMode.OpenAi) ==
                  "https://proxy.example.com/team/v1",
            "net0707d26 base: wrong-mode/proxy unchanged (guard)");

        // G3: root suffix verdicts <x>_finalized/_delivered stop,
        // <x>_flagged/_intercepted content-filter,
        // <x>_crashed error; dispatching placeholders.
        check(ProviderProtocol.NormalizeFinishReason("dialog_finalized") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("workflow_delivered") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("violence_flagged") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("profanity_intercepted") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("session_crashed") ==
                  ProviderProtocol.FinishError,
            "net0707d26 finish: finalized/flagged/crashed root");
        check(ProviderProtocol.NormalizeFinishReason("dispatching") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("orchestrating") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("hydrating") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("reconciling") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("backpressuring") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("not_finalized") ==
                  "not_finalized" &&
              ProviderProtocol.NormalizeFinishReason("not_flagged") ==
                  "not_flagged" &&
              ProviderProtocol.NormalizeFinishReason("banana") ==
                  "banana",
            "net0707d26 finish: dispatching placeholder/negated (guard)");

        // G4: any *_result_code/*_outcome_code numeric key and
        // any *_medium/*_via type key; root type suffixes
        // _saturated/_blacklisted/_restricted.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"event_medium\":\"hourly_saturated\"}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"alert_via\":\"account_blacklisted\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"project_restricted\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"relay_result_code\":429}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"cdn_outcome_code\":503}}")) == 503,
            "net0707d26 embedded: any result-code/medium key root");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{}}")) == null &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) == 429,
            "net0707d26 embedded: empty/clean unchanged (guard)");

        // G5: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("evaluate only") == AgentMode.Ask &&
              AgentModePolicy.Parse("appraise only") == AgentMode.Ask &&
              AgentModePolicy.Parse("audit only") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط ارزیابی کن") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط ممیزی کن") == AgentMode.Ask,
            "net0707d26 mode parse: evaluate/audit/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("apply") == AgentMode.Plan,
            "net0707d26 mode parse: plan/full/apply unchanged (guard)");

        // G6: any "<service>-device-key/-license-key/
        // -product-key/-activation-key" segment carries its
        // value; ideogram_/recraft_/krea_/leonardo_ leaked.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/stripe-device-key/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-license-key/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-product-key/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-activation-key/SECRET7/v1")
                  .Contains("SECRET7") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/ideogram_SECRET4SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/recraft_SECRET5SECRET5/v1")
                  .Contains("SECRET5") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/krea_SECRET6SECRET6/v1")
                  .Contains("SECRET6") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/leonardo_SECRET8SECRET8/v1")
                  .Contains("SECRET8"),
            "net0707d26 label: any-service-device-key masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/keyboard/v1")
                  .Contains("keyboard") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/krea/v1")
                  .Contains("krea") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/monkey/v1")
                  .Contains("monkey"),
            "net0707d26 label: keyboard/krea unchanged (guard)");

        // G7: any "<body>-jawline/-cheekbone/-neckline"
        // biometric header and any "<app>-registration-code/
        // -registration-link/-enrollment-link" compound.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Leftjawline") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Rightcheekbone") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Frontneckline") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Signal-Registration-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Discord-Registration-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Slack-Enrollment-Link"),
            "net0707d26 header: leftjawline/registration-code root blocked");
        check(ProviderProtocol.IsValidExtraHeaderName("X-Region") &&
              ProviderProtocol.IsValidExtraHeaderName(
                  "X-Country-Code") &&
              ProviderProtocol.IsValidExtraHeaderName(
                  "X-Language-Code"),
            "net0707d26 header: region/country unchanged (guard)");

        // G8: merge synonyms gps-tracking-off/
        // no-gps-tracking/wifi-tracking-off privacy,
        // consent/permission-before-forward,
        // evaluate/appraise/audit-only Ask,
        // vision dialog/popup-blocked.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"gps-tracking-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"no-gps-tracking\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"wifi-tracking-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse(
                      "{\"Privacy\":\"consent-before-forward\"}"))
                  ["Privacy"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse(
                      "{\"Privacy\":\"permission-before-forward\"}"))
                  ["Privacy"]) == 2,
            "net0707d26 merge: gps-tracking-off/consent wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"evaluate-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"appraise-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"audit-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"dialog-blocked\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"popup-blocked\"}"))
                  ["VisionOverride"]) == 2,
            "net0707d26 merge: evaluate-only Ask, vision blocked");

        // G9: switch-provider advice variants missed
        // (selected model must stay, no switch dialog).
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a highest-quality model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a top-ranked model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use the most-intelligent model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a highest-accuracy model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل باکیفیت‌تر استفاده کن"),
            "net0707d26 switch: highest-quality/top-ranked caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Switch to Plan mode") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Highest-quality response received"),
            "net0707d26 switch: plan-mode/waiting clean (guard)");

        // G10: streaming placeholder tool args (lenticular
        // bracket quoted null, black diamond) counted
        // complete beside a nameless real-args half.
        {
            var halves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_1", Name = "omnix_tool",
                    Arguments = "\u3010null\u3011"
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
                "net0707d26 stream: lenticular placeholder merges");
            var diamondHalves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = "omnix_tool",
                    Arguments = "\u25C6"
                },
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = null,
                    Arguments = "{\"tool\":\"write\",\"args\":{}}"
                }
            };
            var mergedDiamond =
                ProviderProtocol.MergeUnlinkedToolHalves(diamondHalves);
            check(mergedDiamond.Count == 1 &&
                  mergedDiamond[0].Arguments.Contains("\"write\""),
                "net0707d26 stream: black-diamond placeholder merges");
        }

        // G11: Unicode SpacingCombiningMark (Mc) characters
        // inside the HTML media type.
        check(ProviderProtocol.IsHtmlContentType(
                  "text\u093E/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text\u0903/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text/\u09BEhtml; charset=utf-8"),
            "net0707d26 html: unicode-spacingmark detected");
        check(!ProviderProtocol.IsHtmlContentType(
                  "application\u093E/json; charset=utf-8") &&
              !ProviderProtocol.IsHtmlContentType(
                  "text/html5; charset=utf-8"),
            "net0707d26 html: spacingmark json unchanged (guard)");

        // G12 (structural): long-form and space-separated
        // retry durations from gateways ("90 seconds",
        // "2 minutes", "1m 30s") parsed as no wait at all,
        // so the retry resent immediately against an
        // explicit provider wait.
        check(ProviderProtocol.ParseRetryDelay("90 seconds") == 90 &&
              ProviderProtocol.ParseRetryDelay("2 minutes") == 120 &&
              ProviderProtocol.ParseRetryDelay("1 hour") == 3600 &&
              ProviderProtocol.ParseRetryDelay("500 milliseconds") == 1 &&
              ProviderProtocol.ParseRetryDelay("1m 30s") == 90 &&
              ProviderProtocol.ParseRetryDelay("1 minute 30 seconds") == 90 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"2 minutes\"}]}}")
                  == 120 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"90 seconds\"}]}}"))
                  == 90,
            "net0707d26 retry: long-form duration wait honoured");
        check(ProviderProtocol.ParseRetryDelay("never") == null &&
              ProviderProtocol.ParseRetryDelay("-5 seconds") == null &&
              ProviderProtocol.ParseRetryDelay("90 secondz") == null &&
              ProviderProtocol.ParseRetryDelay("seconds") == null &&
              ProviderProtocol.ParseRetryDelay("1 fortnight") == null &&
              ProviderProtocol.ParseRetryDelay("30s") == 30 &&
              ProviderProtocol.ParseRetryDelay("1m30s") == 90,
            "net0707d26 retry: invalid/plain unchanged (guard)");
    }
}
