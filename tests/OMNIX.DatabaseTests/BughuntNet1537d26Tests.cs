using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes bug-hunt lane (2026-12-26 15:37): fresh
// siblings/root classes after net1507d26, plus two structural
// retry-wait drops. Mocked shapes only.
public static class BughuntNet1537d26Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: -basilica/-cathedral/-chapel/-abbey suffixes and
        // messages-on-vertex-ai root compounds (Claude Messages
        // shape on Vertex, not Gemini generateContent).
        check(ProviderProtocol.ParseMode("anthropic-basilica") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-cathedral") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-chapel") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-abbey") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-basilica") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("google-chapel") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("messages-on-vertex-ai") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("vertex-messages") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-vertex") ==
                  CustomApiMode.Anthropic,
            "net1537d26 ParseMode: basilica/messages-vertex mapped");
        check(ProviderProtocol.ParseMode("openai-basilica") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("basilica") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("gemini-on-vertex-ai") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("openai-on-vertex-ai") ==
                  CustomApiMode.OpenAi,
            "net1537d26 ParseMode: openai-basilica unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/credit-accounts",
                  CustomApiMode.OpenAi) == "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/debit-accounts",
                  CustomApiMode.OpenAi) == "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/loan-accounts",
                  CustomApiMode.OpenAi) == "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/deposit-accounts",
                  CustomApiMode.OpenAi) == "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/workspaces/ws_1/credit-accounts",
                  CustomApiMode.Anthropic) == "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organizations/org_1/loan-accounts",
                  CustomApiMode.Anthropic) == "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:sortText",
                  CustomApiMode.Gemini) == "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:filterText",
                  CustomApiMode.Gemini) == "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:searchText",
                  CustomApiMode.Gemini) == "https://api.example.com/v1beta",
            "net1537d26 base: credit-accounts/sortText stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/credit-accounts",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/projects/proj_1/credit-accounts" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://proxy.example.com/team/v1",
                  CustomApiMode.OpenAi) ==
                  "https://proxy.example.com/team/v1",
            "net1537d26 base: wrong-mode/proxy unchanged (guard)");

        // G3: root suffix verdicts + burgeoning placeholders.
        check(ProviderProtocol.NormalizeFinishReason("answer_conveyed") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("content_garnished") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("session_nullified") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("session_overturned") ==
                  ProviderProtocol.FinishError,
            "net1537d26 finish: conveyed/garnished/nullified root");
        check(ProviderProtocol.NormalizeFinishReason("burgeoning") == null &&
              ProviderProtocol.NormalizeFinishReason("proliferating") == null &&
              ProviderProtocol.NormalizeFinishReason("amplifying") == null &&
              ProviderProtocol.NormalizeFinishReason("spiraling") == null &&
              ProviderProtocol.NormalizeFinishReason("compounding") == null &&
              ProviderProtocol.NormalizeFinishReason("not_conveyed") ==
                  "not_conveyed" &&
              ProviderProtocol.NormalizeFinishReason("not_garnished") ==
                  "not_garnished" &&
              ProviderProtocol.NormalizeFinishReason("banana") == "banana",
            "net1537d26 finish: burgeoning placeholder/negated (guard)");

        // G4: any *_evaluation/*_judgement type key, any
        // *_verdict_code/*_sentence_code numeric key; root
        // type suffixes _flooded/_overwhelmed/_shunned/_spurned.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"event_evaluation\":\"hourly_flooded\"}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"alert_judgement\":\"account_shunned\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"project_spurned\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"queue_overwhelmed\"}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"relay_verdict_code\":429}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"cdn_sentence_code\":503}}")) == 503,
            "net1537d26 embedded: any evaluation/verdict_code root");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{}}")) == null &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) == 429,
            "net1537d26 embedded: empty/clean unchanged (guard)");

        // G5: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("explore only") == AgentMode.Ask &&
              AgentModePolicy.Parse("research only") == AgentMode.Ask &&
              AgentModePolicy.Parse("browse only") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط جستجو کن") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط مرور کن") == AgentMode.Ask,
            "net1537d26 mode parse: explore/research/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("apply") == AgentMode.Plan,
            "net1537d26 mode parse: plan/full/apply unchanged (guard)");

        // G6: any "<service>-floor/level/tower/block-key"
        // segment; morph_/sora_ prefixes leaked.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/stripe-floor-key/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-level-key/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-tower-key/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-block-key/SECRET7/v1")
                  .Contains("SECRET7") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/morph_SECRET4SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/sora_SECRET5SECRET5/v1")
                  .Contains("SECRET5"),
            "net1537d26 label: any-service-floor-key masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/keyboard/v1").Contains("keyboard") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/morph/v1").Contains("morph") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/monkey/v1").Contains("monkey"),
            "net1537d26 label: keyboard/morph unchanged (guard)");

        // G7: any "<body>-anklebone/-elbowbone/-thighbone"
        // biometric header and any "<app>-referral-code/
        // -referral-link" compound.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Leftanklebone") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Rightelbowbone") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Frontthighbone") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Signal-Referral-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Discord-Referral-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Slack-Referral-Code"),
            "net1537d26 header: leftanklebone/referral-code root blocked");
        check(ProviderProtocol.IsValidExtraHeaderName("X-Region") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Country-Code") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Language-Code"),
            "net1537d26 header: region/country unchanged (guard)");

        // G8: merge synonyms sonar-tracking-off privacy,
        // consent/permission-before-broadcast, explore-only
        // Ask, vision sidebar/statusbar-blocked.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"sonar-tracking-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"no-sonar-tracking\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"consent-before-broadcast\"}"))
                  ["Privacy"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"permission-before-broadcast\"}"))
                  ["Privacy"]) == 2,
            "net1537d26 merge: sonar-tracking-off/consent wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"explore-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"research-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"browse-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"sidebar-blocked\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"statusbar-blocked\"}"))
                  ["VisionOverride"]) == 2,
            "net1537d26 merge: explore-only Ask, vision blocked");

        // G9: switch-provider advice variants missed.
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a renowned model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a prestigious model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use an eminent model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل سرشناس استفاده کن"),
            "net1537d26 switch: renowned/prestigious caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Switch to Plan mode") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Renowned response received"),
            "net1537d26 switch: plan-mode/waiting clean (guard)");

        // G10: streaming placeholder tool args: any single
        // CurrencySymbol ($) or LetterNumber (roman numeral)
        // glyph, same root as Other/MathSymbol.
        {
            var halves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_1", Name = "omnix_tool",
                    Arguments = "$"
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
                "net1537d26 stream: currency-symbol placeholder merges");
            var romanHalves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = "omnix_tool",
                    Arguments = "Ⅻ"
                },
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = null,
                    Arguments = "{\"tool\":\"write\",\"args\":{}}"
                }
            };
            var mergedRoman =
                ProviderProtocol.MergeUnlinkedToolHalves(romanHalves);
            check(mergedRoman.Count == 1 &&
                  mergedRoman[0].Arguments.Contains("\"write\""),
                "net1537d26 stream: letter-number placeholder merges");
        }

        // G11: Unicode OtherSymbol (So) inside HTML type.
        check(ProviderProtocol.IsHtmlContentType(
                  "text★/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text♥/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text/☀html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "application/xhtml+xml; charset=utf-8"),
            "net1537d26 html: unicode-othersymbol detected");
        check(!ProviderProtocol.IsHtmlContentType(
                  "application★/json; charset=utf-8") &&
              !ProviderProtocol.IsHtmlContentType(
                  "text/html5; charset=utf-8"),
            "net1537d26 html: othersymbol json unchanged (guard)");

        // G12: hash/at/star-separated retry groups ("1m#30s")
        // are the same explicit wait as comma-separated; body
        // scan must not stop at them.
        check(ProviderProtocol.ParseRetryDelay("1m#30s") == 90 &&
              ProviderProtocol.ParseRetryDelay("1m@30s") == 90 &&
              ProviderProtocol.ParseRetryDelay("1m*30s") == 90 &&
              ProviderProtocol.ParseRetryDelay("1m # 30s") == 90 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"1m#30s\"}]}}")
                  == 90 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"1m@30s\"}]}}")
                  == 90 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"1m*30s\"}]}}"))
                  == 90,
            "net1537d26 retry: hash/at/star wait honoured");
        check(ProviderProtocol.ParseRetryDelay("never") == null &&
              ProviderProtocol.ParseRetryDelay("#30s") == null &&
              ProviderProtocol.ParseRetryDelay("1m#") == null &&
              ProviderProtocol.ParseRetryDelay("@30s") == null &&
              ProviderProtocol.ParseRetryDelay("1m*") == null &&
              ProviderProtocol.ParseRetryDelay("30s") == 30 &&
              ProviderProtocol.ParseRetryDelay("1m30s") == 90,
            "net1537d26 retry: invalid/plain unchanged (guard)");

        // G13 (structural): a quoted compound duration in
        // retry_after ("1m30s" / "2 minutes") was read by the
        // body scan as its leading number only (1s / 2s) and
        // resent against the provider wait; the embedded path
        // already parsed it whole. Same for a retry wait
        // nested under fault/detail wrappers, which the
        // status path recognises but the retry path dropped.
        check(ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"retry_after\":\"1m30s\"}}") == 90 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"retry_after\":\"2 minutes\"}}") == 120 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"retryAfter\":\"1m#30s\"}}") == 90 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"fault\":{\"retry_after\":45}}")) == 45 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"detail\":{\"retry_after\":\"1m30s\"}}")) == 90 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"exception\":{\"details\":[{\"retryDelay\":\"30s\"}]}}"))
                  == 30,
            "net1537d26 retry: quoted compound/fault wait honoured");
        check(ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"retry_after\":30}}") == 30 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"retry_after\":\"30\"}}") == 30 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"retry_after_ms\":60000}}") == 60 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"retry_after\":\"1e2\"}}") == 100 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"fault\":{}}")) == null &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}"))
                  == null,
            "net1537d26 retry: plain/ms/exponent unchanged (guard)");
    }
}
