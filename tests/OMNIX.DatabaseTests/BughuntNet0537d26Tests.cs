using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-26 05:37):
// root-class round (arena/marketplace suffixes, credits
// pastes, _closed/_redacted/_revoked verdicts, any
// *_error_code and *_fault/*_cause error keys, brief-only
// Ask, any <service>-access-key masking, any *iris header,
// usage-metrics-off merge, best-selling switch, curly-quote
// stream placeholder, Unicode-PrivateUse html).
// Mocked shapes only.
public static class BughuntNet0537d26Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: "<dialect>-arena/-marketplace/-arcade/
        // -pavilion/-storefront" and under-bedrock /
        // under-vertex-ai compounds fell through to OpenAI.
        check(ProviderProtocol.ParseMode("anthropic-arena") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-marketplace") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-arcade") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-pavilion") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-storefront") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("google-arena") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("claude-under-bedrock") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-under-vertex-ai") ==
                  CustomApiMode.Gemini,
            "net0537d26 ParseMode: arena/marketplace mapped");
        check(ProviderProtocol.ParseMode("openai-arena") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("arena") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("marketplace") ==
                  CustomApiMode.OpenAi,
            "net0537d26 ParseMode: openai-arena unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/credits",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/balance",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/alerts",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/spending",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/workspaces/ws_1/credits",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organizations/org_1/balance",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:rewriteText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:proofreadText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:expandText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:shortenText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta",
            "net0537d26 base: credits/balance/rewrite stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/credits",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/projects/proj_1/credits" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://proxy.example.com/team/v1",
                  CustomApiMode.OpenAi) ==
                  "https://proxy.example.com/team/v1",
            "net0537d26 base: wrong-mode/proxy unchanged (guard)");

        // G3: root suffix verdicts <x>_closed/_sealed stop,
        // <x>_redacted/_masked content-filter, <x>_revoked
        // error; booting/spinning placeholders.
        check(ProviderProtocol.NormalizeFinishReason("dialog_closed") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("workflow_sealed") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("violence_redacted") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("profanity_masked") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("session_revoked") ==
                  ProviderProtocol.FinishError,
            "net0537d26 finish: closed/redacted/revoked root");
        check(ProviderProtocol.NormalizeFinishReason("booting") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("spinning") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("launching") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("scaling") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("warming") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("not_closed") ==
                  "not_closed" &&
              ProviderProtocol.NormalizeFinishReason("not_redacted") ==
                  "not_redacted" &&
              ProviderProtocol.NormalizeFinishReason("banana") ==
                  "banana",
            "net0537d26 finish: booting placeholder/negated (guard)");

        // G4: any *_error_code numeric key and any
        // *_fault/*_cause type key; root type suffixes
        // _throttled/_suspended/_banned.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"event_fault\":\"hourly_throttled\"}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"alert_cause\":\"account_suspended\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"project_banned\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"relay_error_code\":429}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"cdn_error_code\":503}}")) == 503,
            "net0537d26 embedded: any error-code/fault key root");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{}}")) == null &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) == 429,
            "net0537d26 embedded: empty/clean unchanged (guard)");

        // G5: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("brief only") == AgentMode.Ask &&
              AgentModePolicy.Parse("recap only") == AgentMode.Ask &&
              AgentModePolicy.Parse("outline only") == AgentMode.Ask &&
              AgentModePolicy.Parse("present only") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط ارائه بده") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط جمع‌بندی کن") == AgentMode.Ask,
            "net0537d26 mode parse: brief/recap/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("apply") == AgentMode.Plan,
            "net0537d26 mode parse: plan/full/apply unchanged (guard)");

        // G6: any "<service>-access-key/-secret-key/
        // -auth-key" segment carries its value;
        // bfl_/luma_/hedra_ key shapes leaked.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/stripe-access-key/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-secret-key/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-auth-key/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/bfl_SECRET4SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/luma_SECRET5SECRET5/v1")
                  .Contains("SECRET5") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/hedra_SECRET6SECRET6/v1")
                  .Contains("SECRET6"),
            "net0537d26 label: any-service-access-key masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/keyboard/v1")
                  .Contains("keyboard") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/luminary/v1")
                  .Contains("luminary") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/monkey/v1")
                  .Contains("monkey"),
            "net0537d26 label: keyboard/luminary unchanged (guard)");

        // G7: any "<body>-iris/-retina" biometric header
        // and any "<app>-magic-link/-otp-code" compound.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Leftiris") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Rightretina") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Eyepupil") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Signal-Magic-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Discord-Otp-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Slack-Magic-Code"),
            "net0537d26 header: leftiris/magic-link root blocked");
        check(ProviderProtocol.IsValidExtraHeaderName("X-Region") &&
              ProviderProtocol.IsValidExtraHeaderName(
                  "X-Country-Code") &&
              ProviderProtocol.IsValidExtraHeaderName(
                  "X-Language-Code"),
            "net0537d26 header: region/country unchanged (guard)");

        // G8: merge synonyms usage-metrics-off/
        // no-diagnostics/product-metrics-off privacy,
        // consent/permission-before-share,
        // brief/recap/outline-only Ask,
        // vision viewport/canvas-blocked.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"usage-metrics-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"no-diagnostics\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"product-metrics-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse(
                      "{\"Privacy\":\"consent-before-share\"}"))
                  ["Privacy"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse(
                      "{\"Privacy\":\"permission-before-share\"}"))
                  ["Privacy"]) == 2,
            "net0537d26 merge: usage-metrics-off/consent wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"brief-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"recap-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"outline-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"viewport-blocked\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"canvas-blocked\"}"))
                  ["VisionOverride"]) == 2,
            "net0537d26 merge: brief-only Ask, vision blocked");

        // G9: switch-provider advice variants missed
        // (selected model must stay, no switch dialog).
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a best-selling model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a top-selling model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use the most-trusted model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a highest-performing model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل پرفروش‌تر استفاده کن"),
            "net0537d26 switch: best-selling/top-selling caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Switch to Plan mode") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Best-selling response received"),
            "net0537d26 switch: plan-mode/waiting clean (guard)");

        // G10: streaming placeholder tool args (curly-quoted
        // null, bullet) counted complete beside a nameless
        // real-args half.
        {
            var halves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_1", Name = "omnix_tool",
                    Arguments = "\u2018null\u2019"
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
                "net0537d26 stream: curly-quote placeholder merges");
            var bulletHalves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = "omnix_tool",
                    Arguments = "\u2022"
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
                "net0537d26 stream: bullet placeholder merges");
        }

        // G11: Unicode PrivateUse (Co) characters inside
        // the HTML media type.
        check(ProviderProtocol.IsHtmlContentType(
                  "text\uE000/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text\uF8FF/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text/\uE001html; charset=utf-8"),
            "net0537d26 html: unicode-privateuse chars detected");
        check(!ProviderProtocol.IsHtmlContentType(
                  "application\uE000/json; charset=utf-8") &&
              !ProviderProtocol.IsHtmlContentType(
                  "text/html5; charset=utf-8"),
            "net0537d26 html: privateuse json unchanged (guard)");
    }
}
