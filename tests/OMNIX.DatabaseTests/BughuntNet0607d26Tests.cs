using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-26 06:07):
// root-class round (bazaar/showroom suffixes, payments
// pastes, _wrapped/_scrubbed/_invalidated verdicts, any
// *_fault_code and *_origin/*_source error keys, pitch-only
// Ask, any <service>-master-key masking, any *cornea header,
// fingerprinting-off merge, most-popular switch, double-angle
// stream placeholder, Unicode-NonSpacingMark html).
// Mocked shapes only.
public static class BughuntNet0607d26Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: "<dialect>-bazaar/-showroom/-expo/-fair/-mall"
        // and behind-bedrock / behind-vertex-ai compounds
        // fell through to OpenAI.
        check(ProviderProtocol.ParseMode("anthropic-bazaar") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-showroom") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-expo") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-fair") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-mall") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("google-bazaar") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("claude-behind-bedrock") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-behind-vertex-ai") ==
                  CustomApiMode.Gemini,
            "net0607d26 ParseMode: bazaar/showroom mapped");
        check(ProviderProtocol.ParseMode("openai-bazaar") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("bazaar") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("showroom") ==
                  CustomApiMode.OpenAi,
            "net0607d26 ParseMode: openai-bazaar unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/payments",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/taxes",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/discounts",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/coupons",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/workspaces/ws_1/payments",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organizations/org_1/taxes",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:correctText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:formatText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:polishText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:condenseText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta",
            "net0607d26 base: payments/taxes/correct stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/payments",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/projects/proj_1/payments" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://proxy.example.com/team/v1",
                  CustomApiMode.OpenAi) ==
                  "https://proxy.example.com/team/v1",
            "net0607d26 base: wrong-mode/proxy unchanged (guard)");

        // G3: root suffix verdicts <x>_wrapped/_settled stop,
        // <x>_scrubbed/_sanitized content-filter,
        // <x>_invalidated error; deploying placeholders.
        check(ProviderProtocol.NormalizeFinishReason("dialog_wrapped") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("workflow_settled") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("violence_scrubbed") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("profanity_sanitized") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("session_invalidated") ==
                  ProviderProtocol.FinishError,
            "net0607d26 finish: wrapped/scrubbed/invalidated root");
        check(ProviderProtocol.NormalizeFinishReason("deploying") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("restarting") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("queuing") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("scheduling") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("allocating") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("not_wrapped") ==
                  "not_wrapped" &&
              ProviderProtocol.NormalizeFinishReason("not_scrubbed") ==
                  "not_scrubbed" &&
              ProviderProtocol.NormalizeFinishReason("banana") ==
                  "banana",
            "net0607d26 finish: deploying placeholder/negated (guard)");

        // G4: any *_fault_code/*_cause_code numeric key and
        // any *_origin/*_source type key; root type suffixes
        // _depleted/_locked/_disabled.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"event_origin\":\"hourly_depleted\"}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"alert_source\":\"account_locked\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"project_disabled\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"relay_fault_code\":429}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"cdn_cause_code\":503}}")) == 503,
            "net0607d26 embedded: any fault-code/origin key root");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{}}")) == null &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) == 429,
            "net0607d26 embedded: empty/clean unchanged (guard)");

        // G5: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("pitch only") == AgentMode.Ask &&
              AgentModePolicy.Parse("report only") == AgentMode.Ask &&
              AgentModePolicy.Parse("announce only") == AgentMode.Ask &&
              AgentModePolicy.Parse("broadcast only") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط گزارش بده") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط اعلام کن") == AgentMode.Ask,
            "net0607d26 mode parse: pitch/report/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("apply") == AgentMode.Plan,
            "net0607d26 mode parse: plan/full/apply unchanged (guard)");

        // G6: any "<service>-master-key/-session-key/
        // -encryption-key/-signing-key" segment carries its
        // value; pika_/runway_/kling_ key shapes leaked.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/stripe-master-key/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-session-key/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-encryption-key/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-signing-key/SECRET7/v1")
                  .Contains("SECRET7") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/pika_SECRET4SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/runway_SECRET5SECRET5/v1")
                  .Contains("SECRET5") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/kling_SECRET6SECRET6/v1")
                  .Contains("SECRET6"),
            "net0607d26 label: any-service-master-key masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/keyboard/v1")
                  .Contains("keyboard") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/pikachu/v1")
                  .Contains("pikachu") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/monkey/v1")
                  .Contains("monkey"),
            "net0607d26 label: keyboard/pikachu unchanged (guard)");

        // G7: any "<body>-cornea/-sclera/-lens" biometric
        // header and any "<app>-invite-link/-invite-code/
        // -onboarding-link" compound.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Leftcornea") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Rightsclera") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Eyelens") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Signal-Invite-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Discord-Invite-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Slack-Onboarding-Link"),
            "net0607d26 header: leftcornea/invite-link root blocked");
        check(ProviderProtocol.IsValidExtraHeaderName("X-Region") &&
              ProviderProtocol.IsValidExtraHeaderName(
                  "X-Country-Code") &&
              ProviderProtocol.IsValidExtraHeaderName(
                  "X-Language-Code"),
            "net0607d26 header: region/country unchanged (guard)");

        // G8: merge synonyms fingerprinting-off/
        // no-fingerprinting/ad-tracking-off privacy,
        // consent/permission-before-publish,
        // pitch/report/announce-only Ask,
        // vision frame/window-blocked.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"fingerprinting-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"no-fingerprinting\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"ad-tracking-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse(
                      "{\"Privacy\":\"consent-before-publish\"}"))
                  ["Privacy"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse(
                      "{\"Privacy\":\"permission-before-publish\"}"))
                  ["Privacy"]) == 2,
            "net0607d26 merge: fingerprinting-off/consent wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"pitch-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"report-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"announce-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"frame-blocked\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"window-blocked\"}"))
                  ["VisionOverride"]) == 2,
            "net0607d26 merge: pitch-only Ask, vision blocked");

        // G9: switch-provider advice variants missed
        // (selected model must stay, no switch dialog).
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a most-popular model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a widely-used model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use the fastest-growing model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a best-reviewed model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل پرطرفدارتر استفاده کن"),
            "net0607d26 switch: most-popular/widely-used caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Switch to Plan mode") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Most-popular response received"),
            "net0607d26 switch: plan-mode/waiting clean (guard)");

        // G10: streaming placeholder tool args (double-angle
        // quoted null, white bullet) counted complete beside
        // a nameless real-args half.
        {
            var halves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_1", Name = "omnix_tool",
                    Arguments = "\u300Anull\u300B"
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
                "net0607d26 stream: double-angle placeholder merges");
            var bulletHalves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = "omnix_tool",
                    Arguments = "\u25E6"
                },
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = null,
                    Arguments = "{\"tool\":\"write\",\"args\":{}}"
                }
            };
            var mergedBullet =
                ProviderProtocol.MergeUnlinkedToolHalves(bulletHalves);
            check(mergedBullet.Count == 1 &&
                  mergedBullet[0].Arguments.Contains("\"write\""),
                "net0607d26 stream: white-bullet placeholder merges");
        }

        // G11: Unicode NonSpacingMark (Mn) characters inside
        // the HTML media type.
        check(ProviderProtocol.IsHtmlContentType(
                  "text\u0301/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text\u0300/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text/\u0302html; charset=utf-8"),
            "net0607d26 html: unicode-nonspacingmark detected");
        check(!ProviderProtocol.IsHtmlContentType(
                  "application\u0301/json; charset=utf-8") &&
              !ProviderProtocol.IsHtmlContentType(
                  "text/html5; charset=utf-8"),
            "net0607d26 html: nonspacingmark json unchanged (guard)");
    }
}
