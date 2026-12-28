using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-26 14:07):
// backlog round (conservatory/orangery suffixes,
// tax-documents/beneficiaries pastes, *_verdict/*_path
// error keys, account/team-key masking,
// cellular-tracking-off merge, double-bracket/star stream
// placeholders, comma/trailing-dot/P1W retry durations)
// plus fresh siblings in each root class.
// Mocked shapes only.
public static class BughuntNet1407d26Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: "<dialect>-conservatory/-orangery/-greenhouse/
        // -solarium/-gazebo" and around-bedrock /
        // around-vertex-ai compounds fell through to OpenAI.
        check(ProviderProtocol.ParseMode("anthropic-conservatory") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-orangery") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-greenhouse") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-solarium") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-gazebo") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("google-conservatory") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("claude-around-bedrock") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-around-vertex-ai") ==
                  CustomApiMode.Gemini,
            "net1407d26 ParseMode: conservatory/orangery mapped");
        check(ProviderProtocol.ParseMode("openai-conservatory") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("conservatory") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("orangery") ==
                  CustomApiMode.OpenAi,
            "net1407d26 ParseMode: openai-conservatory unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/tax-documents",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/beneficiaries",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/deposits",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/loans",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/workspaces/ws_1/tax-documents",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organizations/org_1/beneficiaries",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:captionText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:dubText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:editText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:narrateText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta",
            "net1407d26 base: tax-documents/beneficiaries/caption stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/tax-documents",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/projects/proj_1/tax-documents" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://proxy.example.com/team/v1",
                  CustomApiMode.OpenAi) ==
                  "https://proxy.example.com/team/v1",
            "net1407d26 base: wrong-mode/proxy unchanged (guard)");

        // G3: root suffix verdicts <x>_issued/_disclosed
        // stop, <x>_sequestered/_impounded content-filter,
        // <x>_voided error; crowding placeholders.
        check(ProviderProtocol.NormalizeFinishReason("answer_issued") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("draft_disclosed") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("content_sequestered") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("passage_impounded") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("session_voided") ==
                  ProviderProtocol.FinishError,
            "net1407d26 finish: issued/sequestered/voided root");
        check(ProviderProtocol.NormalizeFinishReason("crowding") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("clogging") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("jamming") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("surging") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("spiking") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("not_issued") ==
                  "not_issued" &&
              ProviderProtocol.NormalizeFinishReason("not_sequestered") ==
                  "not_sequestered" &&
              ProviderProtocol.NormalizeFinishReason("banana") ==
                  "banana",
            "net1407d26 finish: crowding placeholder/negated (guard)");

        // G4: any *_verdict/*_path type key and any
        // *_judgment_code/*_finding_code numeric key; root
        // type suffixes _crowded/_ostracized/_banished.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"event_verdict\":\"hourly_crowded\"}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"alert_path\":\"account_ostracized\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"project_banished\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"relay_judgment_code\":429}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"cdn_finding_code\":503}}")) == 503,
            "net1407d26 embedded: any verdict/path key root");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{}}")) == null &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) == 429,
            "net1407d26 embedded: empty/clean unchanged (guard)");

        // G5: more Ask synonyms loosened to Plan (validate/
        // confirm/attest/certify only nowhere).
        check(AgentModePolicy.Parse("validate only") == AgentMode.Ask &&
              AgentModePolicy.Parse("confirm only") == AgentMode.Ask &&
              AgentModePolicy.Parse("attest only") == AgentMode.Ask &&
              AgentModePolicy.Parse("certify only") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط اعتبارسنجی کن") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط تأیید کن") == AgentMode.Ask,
            "net1407d26 mode parse: validate/confirm/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("apply") == AgentMode.Plan,
            "net1407d26 mode parse: plan/full/apply unchanged (guard)");

        // G6: any "<service>-account-key/-team-key/
        // -group-key/-department-key" segment carries its
        // value; murf_/playht_/resemble_/wellsaid_ leaked.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/stripe-account-key/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-team-key/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-group-key/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-department-key/SECRET7/v1")
                  .Contains("SECRET7") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/murf_SECRET4SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/playht_SECRET5SECRET5/v1")
                  .Contains("SECRET5") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/resemble_SECRET6SECRET6/v1")
                  .Contains("SECRET6") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/wellsaid_SECRET8SECRET8/v1")
                  .Contains("SECRET8"),
            "net1407d26 label: any-service-account-key masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/keyboard/v1")
                  .Contains("keyboard") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/murf/v1")
                  .Contains("murf") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/monkey/v1")
                  .Contains("monkey"),
            "net1407d26 label: keyboard/murf unchanged (guard)");

        // G7: any "<body>-nostril/-earlobe/-chinstrap"
        // biometric header and any "<app>-join-code/
        // -join-link/-guest-code" compound.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Leftnostril") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Rightearlobe") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Frontchinstrap") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Signal-Join-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Discord-Join-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Slack-Guest-Code"),
            "net1407d26 header: leftnostril/join-code root blocked");
        check(ProviderProtocol.IsValidExtraHeaderName("X-Region") &&
              ProviderProtocol.IsValidExtraHeaderName(
                  "X-Country-Code") &&
              ProviderProtocol.IsValidExtraHeaderName(
                  "X-Language-Code"),
            "net1407d26 header: region/country unchanged (guard)");

        // G8: merge synonyms cellular-tracking-off/
        // no-cellular-tracking/mobile-tracking-off privacy,
        // consent/permission-before-quote,
        // validate/confirm/attest-only Ask,
        // vision banner/toast-blocked.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"cellular-tracking-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"no-cellular-tracking\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"mobile-tracking-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse(
                      "{\"Privacy\":\"consent-before-quote\"}"))
                  ["Privacy"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse(
                      "{\"Privacy\":\"permission-before-quote\"}"))
                  ["Privacy"]) == 2,
            "net1407d26 merge: cellular-tracking-off/consent wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"validate-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"confirm-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"attest-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"banner-blocked\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"toast-blocked\"}"))
                  ["VisionOverride"]) == 2,
            "net1407d26 merge: validate-only Ask, vision blocked");

        // G9: switch-provider advice variants missed
        // (selected model must stay, no switch dialog).
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a top-pick model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a best-pick model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use the editors-choice model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a preferred model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل منتخب استفاده کن"),
            "net1407d26 switch: top-pick/preferred caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Switch to Plan mode") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Preferred response received"),
            "net1407d26 switch: plan-mode/waiting clean (guard)");

        // G10: streaming placeholder tool args (double
        // bracket quoted null, black star) counted complete
        // beside a nameless real-args half.
        {
            var halves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_1", Name = "omnix_tool",
                    Arguments = "\u301Anull\u301B"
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
                "net1407d26 stream: double-bracket placeholder merges");
            var starHalves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = "omnix_tool",
                    Arguments = "\u2605"
                },
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = null,
                    Arguments = "{\"tool\":\"write\",\"args\":{}}"
                }
            };
            var mergedStar =
                ProviderProtocol.MergeUnlinkedToolHalves(starHalves);
            check(mergedStar.Count == 1 &&
                  mergedStar[0].Arguments.Contains("\"write\""),
                "net1407d26 stream: black-star placeholder merges");
        }

        // G11: Unicode ModifierSymbol (Sk) characters
        // inside the HTML media type.
        check(ProviderProtocol.IsHtmlContentType(
                  "text\u02C2/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text\u02C3/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text/\u02C4html; charset=utf-8"),
            "net1407d26 html: unicode-modifiersymbol detected");
        check(!ProviderProtocol.IsHtmlContentType(
                  "application\u02C2/json; charset=utf-8") &&
              !ProviderProtocol.IsHtmlContentType(
                  "text/html5; charset=utf-8"),
            "net1407d26 html: modifiersymbol json unchanged (guard)");

        // G12 (structural): comma/semicolon-separated
        // ("1m,30s"), sentence-final ("90s.") and ISO8601
        // week ("P1W") retry waits from gateways parsed as
        // no wait at all, so the retry resent immediately
        // against an explicit provider wait; the body scan
        // also stopped at the comma.
        check(ProviderProtocol.ParseRetryDelay("1m,30s") == 90 &&
              ProviderProtocol.ParseRetryDelay("1m; 30s") == 90 &&
              ProviderProtocol.ParseRetryDelay("90s.") == 90 &&
              ProviderProtocol.ParseRetryDelay("1m30s.") == 90 &&
              ProviderProtocol.ParseRetryDelay("PT45S.") == 45 &&
              ProviderProtocol.ParseRetryDelay("P1W") == 3600 &&
              ProviderProtocol.ParseRetryDelay("P2W") == 3600 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"1m,30s\"}]}}")
                  == 90 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"90s.\"}]}}")
                  == 90 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"P1W\"}]}}"))
                  == 3600,
            "net1407d26 retry: comma/trailing-dot/P1W wait honoured");
        check(ProviderProtocol.ParseRetryDelay("never") == null &&
              ProviderProtocol.ParseRetryDelay(",30s") == null &&
              ProviderProtocol.ParseRetryDelay("1m,") == null &&
              ProviderProtocol.ParseRetryDelay("90.") == null &&
              ProviderProtocol.ParseRetryDelay("P1X") == null &&
              ProviderProtocol.ParseRetryDelay("P") == null &&
              ProviderProtocol.ParseRetryDelay("30s") == 30 &&
              ProviderProtocol.ParseRetryDelay("1m30s") == 90,
            "net1407d26 retry: invalid/plain unchanged (guard)");
    }
}
