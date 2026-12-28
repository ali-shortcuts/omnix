using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes bug-hunt lane (2026-12-26 15:07): fresh
// siblings/root classes after net1437d26. Mocked shapes only.
public static class BughuntNet1507d26Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: -cloister/-loggia/-portico/-colonnade suffixes and
        // messages-*-bedrock / vertex-*-vertex-ai root compounds.
        check(ProviderProtocol.ParseMode("anthropic-cloister") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-loggia") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-portico") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-colonnade") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-cloister") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("google-loggia") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("messages-across-bedrock") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("vertex-across-vertex-ai") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("messages-beyond-bedrock") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("vertex-beyond-vertex-ai") ==
                  CustomApiMode.Gemini,
            "net1507d26 ParseMode: cloister/messages-bedrock mapped");
        check(ProviderProtocol.ParseMode("openai-cloister") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("cloister") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("loggia") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("openai-across-bedrock") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("openai-across-vertex-ai") ==
                  CustomApiMode.OpenAi,
            "net1507d26 ParseMode: openai-cloister unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/checking-accounts",
                  CustomApiMode.OpenAi) == "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/mortgage-accounts",
                  CustomApiMode.OpenAi) == "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/payment-cards",
                  CustomApiMode.OpenAi) == "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/gift-cards",
                  CustomApiMode.OpenAi) == "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/workspaces/ws_1/checking-accounts",
                  CustomApiMode.Anthropic) == "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organizations/org_1/payment-cards",
                  CustomApiMode.Anthropic) == "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:bookmarkText",
                  CustomApiMode.Gemini) == "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:tagText",
                  CustomApiMode.Gemini) == "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:labelText",
                  CustomApiMode.Gemini) == "https://api.example.com/v1beta",
            "net1507d26 base: checking-accounts/bookmarkText stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/checking-accounts",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/projects/proj_1/checking-accounts" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://proxy.example.com/team/v1",
                  CustomApiMode.OpenAi) ==
                  "https://proxy.example.com/team/v1",
            "net1507d26 base: wrong-mode/proxy unchanged (guard)");

        // G3: root suffix verdicts + escalating placeholders.
        check(ProviderProtocol.NormalizeFinishReason("answer_dispatched") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("content_confiscated") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("passage_forfeited") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("session_annulled") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("session_repealed") ==
                  ProviderProtocol.FinishError,
            "net1507d26 finish: dispatched/confiscated/annulled root");
        check(ProviderProtocol.NormalizeFinishReason("escalating") == null &&
              ProviderProtocol.NormalizeFinishReason("mounting") == null &&
              ProviderProtocol.NormalizeFinishReason("intensifying") == null &&
              ProviderProtocol.NormalizeFinishReason("worsening") == null &&
              ProviderProtocol.NormalizeFinishReason("deepening") == null &&
              ProviderProtocol.NormalizeFinishReason("not_dispatched") ==
                  "not_dispatched" &&
              ProviderProtocol.NormalizeFinishReason("not_confiscated") ==
                  "not_confiscated" &&
              ProviderProtocol.NormalizeFinishReason("banana") == "banana",
            "net1507d26 finish: escalating placeholder/negated (guard)");

        // G4: any *_assessment/*_appraisal type key, any
        // *_determination_code/*_resolution_code numeric key;
        // root type suffixes _inundated/_deluged/_evicted/_expelled.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"event_assessment\":\"hourly_inundated\"}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"alert_appraisal\":\"account_evicted\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"project_expelled\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"queue_deluged\"}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"relay_determination_code\":429}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"cdn_resolution_code\":503}}")) == 503,
            "net1507d26 embedded: any assessment/determination_code root");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{}}")) == null &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) == 429,
            "net1507d26 embedded: empty/clean unchanged (guard)");

        // G5: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("probe only") == AgentMode.Ask &&
              AgentModePolicy.Parse("survey only") == AgentMode.Ask &&
              AgentModePolicy.Parse("scan only") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط پویش کن") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط کاوش کن") == AgentMode.Ask,
            "net1507d26 mode parse: probe/survey/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("apply") == AgentMode.Plan,
            "net1507d26 mode parse: plan/full/apply unchanged (guard)");

        // G6: any "<service>-office/desk/region/zone-key"
        // segment; pixverse_/viggle_ prefixes leaked.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/stripe-office-key/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-desk-key/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-region-key/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-zone-key/SECRET7/v1")
                  .Contains("SECRET7") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/pixverse_SECRET4SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/viggle_SECRET5SECRET5/v1")
                  .Contains("SECRET5"),
            "net1507d26 label: any-service-office-key masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/keyboard/v1").Contains("keyboard") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/pixverse/v1").Contains("pixverse") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/monkey/v1").Contains("monkey"),
            "net1507d26 label: keyboard/pixverse unchanged (guard)");

        // G7: any "<body>-jawbone/-hipbone/-kneebone"
        // biometric header and any "<app>-welcome-code/
        // -welcome-link" compound.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Leftjawbone") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Righthipbone") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Frontkneebone") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Signal-Welcome-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Discord-Welcome-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Slack-Welcome-Code"),
            "net1507d26 header: leftjawbone/welcome-code root blocked");
        check(ProviderProtocol.IsValidExtraHeaderName("X-Region") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Country-Code") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Language-Code"),
            "net1507d26 header: region/country unchanged (guard)");

        // G8: merge synonyms radar-tracking-off privacy,
        // consent/permission-before-post, probe-only Ask,
        // vision menubar/toolbar-blocked.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"radar-tracking-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"no-radar-tracking\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"consent-before-post\"}"))
                  ["Privacy"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"permission-before-post\"}"))
                  ["Privacy"]) == 2,
            "net1507d26 merge: radar-tracking-off/consent wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"probe-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"survey-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"scan-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"menubar-blocked\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"toolbar-blocked\"}"))
                  ["VisionOverride"]) == 2,
            "net1507d26 merge: probe-only Ask, vision blocked");

        // G9: switch-provider advice variants missed.
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a distinguished model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try an esteemed model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a notable model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل نامدار استفاده کن"),
            "net1507d26 switch: distinguished/notable caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Switch to Plan mode") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Notable response received"),
            "net1507d26 switch: plan-mode/waiting clean (guard)");

        // G10: streaming placeholder tool args: any Unicode
        // initial/final punctuation pair and any single
        // MathSymbol (forall).
        {
            var halves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_1", Name = "omnix_tool",
                    Arguments = "‛null’"
                },
                new ProviderProtocol.ToolCallParts
                {
                    Id = null, Name = null,
                    Arguments = "{\"tool\":\"read\",\"args\":{}}"
                }
            };
            var merged = ProviderProtocol.MergeUnlinkedToolHalves(halves);
            check(merged.Count == 1 && merged[0].Name == "omnix_tool" &&
                  merged[0].Arguments.Contains("\"read\""),
                "net1507d26 stream: initial/final-punct placeholder merges");
            var mathHalves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = "omnix_tool",
                    Arguments = "∀"
                },
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = null,
                    Arguments = "{\"tool\":\"write\",\"args\":{}}"
                }
            };
            var mergedMath =
                ProviderProtocol.MergeUnlinkedToolHalves(mathHalves);
            check(mergedMath.Count == 1 &&
                  mergedMath[0].Arguments.Contains("\"write\""),
                "net1507d26 stream: math-symbol placeholder merges");
        }

        // G11: Unicode MathSymbol (Sm) inside HTML type;
        // the '+' of xhtml+xml is Sm too and must survive.
        check(ProviderProtocol.IsHtmlContentType(
                  "text∀/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text∈/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text/√html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "application/xhtml+xml; charset=utf-8"),
            "net1507d26 html: unicode-mathsymbol detected");
        check(!ProviderProtocol.IsHtmlContentType(
                  "application∀/json; charset=utf-8") &&
              !ProviderProtocol.IsHtmlContentType(
                  "text/html5; charset=utf-8"),
            "net1507d26 html: mathsymbol json unchanged (guard)");

        // G12 (structural): ampersand/underscore/tilde-separated
        // retry groups ("1m&30s") are the same explicit wait as
        // comma-separated; body scan must not stop at them.
        check(ProviderProtocol.ParseRetryDelay("1m&30s") == 90 &&
              ProviderProtocol.ParseRetryDelay("1m_30s") == 90 &&
              ProviderProtocol.ParseRetryDelay("1m~30s") == 90 &&
              ProviderProtocol.ParseRetryDelay("1m & 30s") == 90 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"1m&30s\"}]}}")
                  == 90 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"1m_30s\"}]}}")
                  == 90 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"1m~30s\"}]}}"))
                  == 90,
            "net1507d26 retry: ampersand/underscore/tilde wait honoured");
        check(ProviderProtocol.ParseRetryDelay("never") == null &&
              ProviderProtocol.ParseRetryDelay("&30s") == null &&
              ProviderProtocol.ParseRetryDelay("1m&") == null &&
              ProviderProtocol.ParseRetryDelay("_30s") == null &&
              ProviderProtocol.ParseRetryDelay("1m~") == null &&
              ProviderProtocol.ParseRetryDelay("30s") == 30 &&
              ProviderProtocol.ParseRetryDelay("1m30s") == 90,
            "net1507d26 retry: invalid/plain unchanged (guard)");
    }
}
