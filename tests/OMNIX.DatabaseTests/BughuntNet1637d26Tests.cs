using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes bug-hunt lane (2026-12-26 16:37): fresh
// siblings/root classes after net1537d26, plus structural
// millisecond-key and wrapper retryDelay drops. Mocked only.
public static class BughuntNet1637d26Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: -monastery/-temple/-shrine/-pagoda suffixes and
        // messages-on-azure root compounds (Claude Messages
        // shape on Azure, not OpenAI chat/completions).
        check(ProviderProtocol.ParseMode("anthropic-monastery") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-temple") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-shrine") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-pagoda") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-monastery") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("google-shrine") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("messages-on-azure") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("azure-messages") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-azure") ==
                  CustomApiMode.Anthropic,
            "net1637d26 ParseMode: monastery/messages-azure mapped");
        check(ProviderProtocol.ParseMode("openai-monastery") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("monastery") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("azure") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("openai-azure") ==
                  CustomApiMode.OpenAi,
            "net1637d26 ParseMode: openai-monastery/azure guard");

        // G2: pasted same-dialect sub-endpoints kept as base.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/retirement-accounts",
                  CustomApiMode.OpenAi) == "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/investment-accounts",
                  CustomApiMode.OpenAi) == "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/brokerage-accounts",
                  CustomApiMode.OpenAi) == "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/trust-accounts",
                  CustomApiMode.OpenAi) == "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/workspaces/ws_1/retirement-accounts",
                  CustomApiMode.Anthropic) == "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organizations/org_1/brokerage-accounts",
                  CustomApiMode.Anthropic) == "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:rankText",
                  CustomApiMode.Gemini) == "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:scoreText",
                  CustomApiMode.Gemini) == "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:gradeText",
                  CustomApiMode.Gemini) == "https://api.example.com/v1beta",
            "net1637d26 base: retirement-accounts/rankText stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/retirement-accounts",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/projects/proj_1/retirement-accounts" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://proxy.example.com/team/v1",
                  CustomApiMode.OpenAi) ==
                  "https://proxy.example.com/team/v1",
            "net1637d26 base: wrong-mode/proxy unchanged (guard)");

        // G3: root suffix verdicts + multiplying placeholders.
        check(ProviderProtocol.NormalizeFinishReason("answer_presented") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("content_expurgated") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("session_quashed") ==
                  ProviderProtocol.FinishError,
            "net1637d26 finish: presented/expurgated/quashed root");
        check(ProviderProtocol.NormalizeFinishReason("multiplying") == null &&
              ProviderProtocol.NormalizeFinishReason("expanding") == null &&
              ProviderProtocol.NormalizeFinishReason("growing") == null &&
              ProviderProtocol.NormalizeFinishReason("augmenting") == null &&
              ProviderProtocol.NormalizeFinishReason("enlarging") == null &&
              ProviderProtocol.NormalizeFinishReason("not_presented") ==
                  "not_presented" &&
              ProviderProtocol.NormalizeFinishReason("not_expurgated") ==
                  "not_expurgated" &&
              ProviderProtocol.NormalizeFinishReason("banana") == "banana",
            "net1637d26 finish: multiplying placeholder/negated guard");

        // G4: any *_review/*_inspection type key, any
        // *_decree_code/*_edict_code numeric key; root type
        // suffixes _jammed/_clogged/_excommunicated/_debarred.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"event_review\":\"queue_jammed\"}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"alert_inspection\":\"account_debarred\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"project_excommunicated\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"pipe_clogged\"}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"relay_decree_code\":429}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"cdn_edict_code\":503}}")) == 503,
            "net1637d26 embedded: any review/decree_code root");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{}}")) == null &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) == 429,
            "net1637d26 embedded: empty/clean unchanged (guard)");

        // G5: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("search only") == AgentMode.Ask &&
              AgentModePolicy.Parse("inquire only") == AgentMode.Ask &&
              AgentModePolicy.Parse("query only") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط تحقیق کن") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط پرس‌وجو کن") == AgentMode.Ask,
            "net1637d26 mode parse: search/inquire/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("apply") == AgentMode.Plan,
            "net1637d26 mode parse: plan/full/apply unchanged (guard)");

        // G6: any "<service>-suite/room/hall/wing-key"
        // segment; udio_/riffusion_ prefixes leaked.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/stripe-suite-key/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-room-key/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-hall-key/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-wing-key/SECRET7/v1")
                  .Contains("SECRET7") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/udio_SECRET4SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/riffusion_SECRET5SECRET5/v1")
                  .Contains("SECRET5"),
            "net1637d26 label: any-service-suite-key masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/keyboard/v1").Contains("keyboard") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/udio/v1").Contains("udio") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/monkey/v1").Contains("monkey"),
            "net1637d26 label: keyboard/udio unchanged (guard)");

        // G7: any "<body>-shoulderbone/-breastbone/-tailbone"
        // biometric header and any "<app>-promo-code/
        // -promo-link" compound.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Leftshoulderbone") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Rightbreastbone") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Fronttailbone") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Signal-Promo-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Discord-Promo-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Slack-Promo-Code"),
            "net1637d26 header: leftshoulderbone/promo-code root blocked");
        check(ProviderProtocol.IsValidExtraHeaderName("X-Region") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Country-Code") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Language-Code"),
            "net1637d26 header: region/country unchanged (guard)");

        // G8: merge synonyms infrared-tracking-off privacy,
        // consent/permission-before-stream, search-only Ask,
        // vision taskbar/dock-blocked.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"infrared-tracking-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"no-thermal-tracking\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"consent-before-stream\"}"))
                  ["Privacy"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"permission-before-stream\"}"))
                  ["Privacy"]) == 2,
            "net1637d26 merge: infrared-tracking-off/consent wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"search-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"inquire-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"query-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"taskbar-blocked\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"dock-blocked\"}"))
                  ["VisionOverride"]) == 2,
            "net1637d26 merge: search-only Ask, vision blocked");

        // G9: switch-provider advice variants missed.
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use an illustrious model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a famed model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a prominent model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل مشهور استفاده کن"),
            "net1637d26 switch: illustrious/famed caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Switch to Plan mode") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Illustrious response received"),
            "net1637d26 switch: plan-mode/waiting clean (guard)");

        // G10: streaming placeholder tool args: any single
        // ModifierSymbol (^) or OtherNumber (fraction) glyph,
        // same root as Other/Math/CurrencySymbol/LetterNumber.
        {
            var halves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_1", Name = "omnix_tool",
                    Arguments = "^"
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
                "net1637d26 stream: modifier-symbol placeholder merges");
            var fracHalves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = "omnix_tool",
                    Arguments = "½"
                },
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = null,
                    Arguments = "{\"tool\":\"write\",\"args\":{}}"
                }
            };
            var mergedFrac =
                ProviderProtocol.MergeUnlinkedToolHalves(fracHalves);
            check(mergedFrac.Count == 1 &&
                  mergedFrac[0].Arguments.Contains("\"write\""),
                "net1637d26 stream: other-number placeholder merges");
        }

        // G11: Unicode LetterNumber/OtherNumber inside type.
        check(ProviderProtocol.IsHtmlContentType(
                  "textⅫ/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text½/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text/Ⅻhtml; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "application/xhtml+xml; charset=utf-8"),
            "net1637d26 html: unicode-letter/othernumber detected");
        check(!ProviderProtocol.IsHtmlContentType(
                  "applicationⅫ/json; charset=utf-8") &&
              !ProviderProtocol.IsHtmlContentType(
                  "text/html5; charset=utf-8"),
            "net1637d26 html: letternumber json unchanged (guard)");

        // G12: caret/percent/dollar-separated retry groups
        // ("1m^30s") are the same explicit wait as comma-
        // separated; body scan must not stop at them.
        check(ProviderProtocol.ParseRetryDelay("1m^30s") == 90 &&
              ProviderProtocol.ParseRetryDelay("1m%30s") == 90 &&
              ProviderProtocol.ParseRetryDelay("1m$30s") == 90 &&
              ProviderProtocol.ParseRetryDelay("1m ^ 30s") == 90 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"1m^30s\"}]}}")
                  == 90 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"1m%30s\"}]}}")
                  == 90 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"1m$30s\"}]}}"))
                  == 90,
            "net1637d26 retry: caret/percent/dollar wait honoured");
        check(ProviderProtocol.ParseRetryDelay("never") == null &&
              ProviderProtocol.ParseRetryDelay("^30s") == null &&
              ProviderProtocol.ParseRetryDelay("1m^") == null &&
              ProviderProtocol.ParseRetryDelay("%30s") == null &&
              ProviderProtocol.ParseRetryDelay("1m$") == null &&
              ProviderProtocol.ParseRetryDelay("30s") == 30 &&
              ProviderProtocol.ParseRetryDelay("1m30s") == 90,
            "net1637d26 retry: invalid/plain unchanged (guard)");

        // G13 (structural): millisecond retry keys in the
        // hyphenated/long spellings the header path already
        // honours ("retry-after-ms", "x-retry-after-ms",
        // "retryAfterMilliseconds") were dropped by the
        // embedded/body paths, and a RetryInfo retryDelay
        // nested under problem/failure wrappers or a choice
        // error was dropped while the same wrappers' numeric
        // retry_after was honoured. Resend ignored the wait.
        check(ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"error\":{\"retry-after-ms\":60000}}")) == 60 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"error\":{\"x-retry-after-ms\":45000}}")) == 45 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"error\":{\"retryAfterMilliseconds\":30000}}")) == 30 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"retry-after-ms\":60000}}") == 60 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"x-retry-after-ms\":\"45000\"}}") == 45 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"problem\":{\"details\":[{\"retryDelay\":\"30s\"}]}}"))
                  == 30 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"failure\":{\"details\":[{\"retryDelay\":\"1m30s\"}]}}"))
                  == 90 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"choices\":[{\"error\":{\"details\":[{\"retryDelay\":\"25s\"}]}}]}"))
                  == 25,
            "net1637d26 retry: ms-key/wrapper retryDelay honoured");
        check(ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"retry_after\":30}}") == 30 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"retry_after_ms\":60000}}") == 60 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"error\":{\"retry_after_ms\":60000}}")) == 60 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"problem\":{}}")) == null &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}"))
                  == null,
            "net1637d26 retry: plain/ms unchanged (guard)");
    }
}
