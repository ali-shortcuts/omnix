using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes bug-hunt lane (2026-12-26 14:37): fresh
// siblings/root classes after net1407d26. Mocked shapes only.
public static class BughuntNet1437d26Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: -pergola/-rotunda/-cupola/-belvedere suffixes and
        // any-preposition bedrock/vertex compounds.
        check(ProviderProtocol.ParseMode("anthropic-pergola") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-rotunda") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-cupola") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-belvedere") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-pergola") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("google-rotunda") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("claude-across-bedrock") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-across-vertex-ai") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("anthropic-beyond-bedrock") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("google-beyond-vertex-ai") ==
                  CustomApiMode.Gemini,
            "net1437d26 ParseMode: pergola/across-bedrock mapped");
        check(ProviderProtocol.ParseMode("openai-pergola") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("pergola") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("rotunda") ==
                  CustomApiMode.OpenAi,
            "net1437d26 ParseMode: openai-pergola unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/credit-cards",
                  CustomApiMode.OpenAi) == "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/debit-cards",
                  CustomApiMode.OpenAi) == "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/bank-accounts",
                  CustomApiMode.OpenAi) == "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/savings-accounts",
                  CustomApiMode.OpenAi) == "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/workspaces/ws_1/credit-cards",
                  CustomApiMode.Anthropic) == "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organizations/org_1/bank-accounts",
                  CustomApiMode.Anthropic) == "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:annotateText",
                  CustomApiMode.Gemini) == "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:highlightText",
                  CustomApiMode.Gemini) == "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:underlineText",
                  CustomApiMode.Gemini) == "https://api.example.com/v1beta",
            "net1437d26 base: credit-cards/annotateText stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/credit-cards",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/projects/proj_1/credit-cards" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://proxy.example.com/team/v1",
                  CustomApiMode.OpenAi) ==
                  "https://proxy.example.com/team/v1",
            "net1437d26 base: wrong-mode/proxy unchanged (guard)");

        // G3: root suffix verdicts + swelling placeholders.
        check(ProviderProtocol.NormalizeFinishReason("answer_relayed") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("draft_transmitted") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("content_seized") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("passage_detained") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("session_rescinded") ==
                  ProviderProtocol.FinishError,
            "net1437d26 finish: relayed/seized/rescinded root");
        check(ProviderProtocol.NormalizeFinishReason("swelling") == null &&
              ProviderProtocol.NormalizeFinishReason("bulging") == null &&
              ProviderProtocol.NormalizeFinishReason("ballooning") == null &&
              ProviderProtocol.NormalizeFinishReason("mushrooming") == null &&
              ProviderProtocol.NormalizeFinishReason("snowballing") == null &&
              ProviderProtocol.NormalizeFinishReason("not_relayed") ==
                  "not_relayed" &&
              ProviderProtocol.NormalizeFinishReason("not_seized") ==
                  "not_seized" &&
              ProviderProtocol.NormalizeFinishReason("banana") == "banana",
            "net1437d26 finish: swelling placeholder/negated (guard)");

        // G4: any *_disposition type key, any
        // *_ruling_code/*_decision_code numeric key; root
        // type suffixes _swamped/_exiled/_deported.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"event_disposition\":\"hourly_swamped\"}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"alert_disposition\":\"account_exiled\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"project_deported\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"relay_ruling_code\":429}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"cdn_decision_code\":503}}")) == 503,
            "net1437d26 embedded: any disposition/ruling_code root");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{}}")) == null &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) == 429,
            "net1437d26 embedded: empty/clean unchanged (guard)");

        // G5: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("examine only") == AgentMode.Ask &&
              AgentModePolicy.Parse("scrutinize only") == AgentMode.Ask &&
              AgentModePolicy.Parse("peruse only") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط موشکافی کن") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط مطالعه کن") == AgentMode.Ask,
            "net1437d26 mode parse: examine/scrutinize/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("apply") == AgentMode.Plan,
            "net1437d26 mode parse: plan/full/apply unchanged (guard)");

        // G6: any "<service>-branch/division/unit/section-key"
        // segment; haiper_/vidu_ prefixes leaked.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/stripe-branch-key/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-division-key/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-unit-key/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-section-key/SECRET7/v1")
                  .Contains("SECRET7") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/haiper_SECRET4SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vidu_SECRET5SECRET5/v1")
                  .Contains("SECRET5"),
            "net1437d26 label: any-service-branch-key masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/keyboard/v1").Contains("keyboard") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/haiper/v1").Contains("haiper") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/monkey/v1").Contains("monkey"),
            "net1437d26 label: keyboard/haiper unchanged (guard)");

        // G7: any "<body>-wristbone/-shinbone/-collarbone"
        // biometric header and any "<app>-access-link/
        // -entry-code/-entry-link" compound.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Leftwristbone") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Rightshinbone") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Frontcollarbone") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Signal-Access-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Discord-Entry-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Slack-Entry-Link"),
            "net1437d26 header: leftwristbone/access-link root blocked");
        check(ProviderProtocol.IsValidExtraHeaderName("X-Region") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Country-Code") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Language-Code"),
            "net1437d26 header: region/country unchanged (guard)");

        // G8: merge synonyms satellite-tracking-off privacy,
        // consent/permission-before-share, examine-only Ask,
        // vision snackbar/ribbon-blocked.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"satellite-tracking-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"no-satellite-tracking\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"consent-before-share\"}"))
                  ["Privacy"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"permission-before-share\"}"))
                  ["Privacy"]) == 2,
            "net1437d26 merge: satellite-tracking-off/consent wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"examine-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"scrutinize-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"peruse-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"snackbar-blocked\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"ribbon-blocked\"}"))
                  ["VisionOverride"]) == 2,
            "net1437d26 merge: examine-only Ask, vision blocked");

        // G9: switch-provider advice variants missed.
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a celebrated model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try an acclaimed model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a superior model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل برجسته استفاده کن"),
            "net1437d26 switch: celebrated/superior caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Switch to Plan mode") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Superior response received"),
            "net1437d26 switch: plan-mode/waiting clean (guard)");

        // G10: streaming placeholder tool args: any Unicode
        // open/close punctuation pair (mathematical white
        // square bracket) and any single OtherSymbol (heart).
        {
            var halves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_1", Name = "omnix_tool",
                    Arguments = "⟦null⟧"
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
                "net1437d26 stream: white-square-bracket placeholder merges");
            var heartHalves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = "omnix_tool",
                    Arguments = "♥"
                },
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = null,
                    Arguments = "{\"tool\":\"write\",\"args\":{}}"
                }
            };
            var mergedHeart =
                ProviderProtocol.MergeUnlinkedToolHalves(heartHalves);
            check(mergedHeart.Count == 1 &&
                  mergedHeart[0].Arguments.Contains("\"write\""),
                "net1437d26 stream: heart-symbol placeholder merges");
        }

        // G11: Unicode CurrencySymbol (Sc) inside HTML type.
        check(ProviderProtocol.IsHtmlContentType(
                  "text¤/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text€/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text/¥html; charset=utf-8"),
            "net1437d26 html: unicode-currencysymbol detected");
        check(!ProviderProtocol.IsHtmlContentType(
                  "application¤/json; charset=utf-8") &&
              !ProviderProtocol.IsHtmlContentType(
                  "text/html5; charset=utf-8"),
            "net1437d26 html: currencysymbol json unchanged (guard)");

        // G12 (structural): pipe/slash/plus-separated retry
        // groups ("1m|30s") are the same explicit wait as
        // comma-separated; body scan must not stop at them.
        check(ProviderProtocol.ParseRetryDelay("1m|30s") == 90 &&
              ProviderProtocol.ParseRetryDelay("1m/30s") == 90 &&
              ProviderProtocol.ParseRetryDelay("1m+30s") == 90 &&
              ProviderProtocol.ParseRetryDelay("1m | 30s") == 90 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"1m|30s\"}]}}")
                  == 90 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"1m+30s\"}]}}")
                  == 90 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"1m/30s\"}]}}"))
                  == 90,
            "net1437d26 retry: pipe/slash/plus wait honoured");
        check(ProviderProtocol.ParseRetryDelay("never") == null &&
              ProviderProtocol.ParseRetryDelay("|30s") == null &&
              ProviderProtocol.ParseRetryDelay("1m|") == null &&
              ProviderProtocol.ParseRetryDelay("/30s") == null &&
              ProviderProtocol.ParseRetryDelay("1m+") == null &&
              ProviderProtocol.ParseRetryDelay("30s") == 30 &&
              ProviderProtocol.ParseRetryDelay("1m30s") == 90,
            "net1437d26 retry: invalid/plain unchanged (guard)");
    }
}
