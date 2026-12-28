using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-26 07:37):
// backlog round (plaza/courtyard suffixes, transfers/
// disputes pastes, *_outcome/*_route error keys,
// review/verify-only Ask, tenant/project-key masking,
// temple/forehead headers, bluetooth-tracking-off merge,
// angle-bracket/triangle stream placeholders,
// Unicode-ModifierLetter html, mm:ss/ISO8601 retry
// durations) plus fresh siblings in each root class.
// Mocked shapes only.
public static class BughuntNet0737d26Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: "<dialect>-plaza/-courtyard/-piazza/-balcony/
        // -veranda" and near-bedrock / near-vertex-ai
        // compounds fell through to OpenAI.
        check(ProviderProtocol.ParseMode("anthropic-plaza") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-courtyard") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-piazza") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-balcony") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-veranda") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("google-plaza") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("claude-near-bedrock") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-near-vertex-ai") ==
                  CustomApiMode.Gemini,
            "net0737d26 ParseMode: plaza/courtyard mapped");
        check(ProviderProtocol.ParseMode("openai-plaza") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("plaza") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("courtyard") ==
                  CustomApiMode.OpenAi,
            "net0737d26 ParseMode: openai-plaza unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/transfers",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/disputes",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/debits",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/withdrawals",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/workspaces/ws_1/transfers",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organizations/org_1/disputes",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:adjustText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:reviseText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:toneText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:voiceText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta",
            "net0737d26 base: transfers/disputes/adjust stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/transfers",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/projects/proj_1/transfers" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://proxy.example.com/team/v1",
                  CustomApiMode.OpenAi) ==
                  "https://proxy.example.com/team/v1",
            "net0737d26 base: wrong-mode/proxy unchanged (guard)");

        // G3: root suffix verdicts <x>_published/_released
        // stop, <x>_withheld/_removed content-filter,
        // <x>_aborted error; fanning placeholders.
        check(ProviderProtocol.NormalizeFinishReason("answer_published") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("draft_released") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("content_withheld") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("passage_removed") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("session_aborted") ==
                  ProviderProtocol.FinishError,
            "net0737d26 finish: published/withheld/aborted root");
        check(ProviderProtocol.NormalizeFinishReason("fanning") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("sharding") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("rebalancing") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("prefetching") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("coalescing") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("not_published") ==
                  "not_published" &&
              ProviderProtocol.NormalizeFinishReason("not_withheld") ==
                  "not_withheld" &&
              ProviderProtocol.NormalizeFinishReason("banana") ==
                  "banana",
            "net0737d26 finish: fanning placeholder/negated (guard)");

        // G4: any *_outcome/*_route type key and any
        // *_response_code/*_return_code numeric key; root
        // type suffixes _congested/_barred/_excluded.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"event_outcome\":\"hourly_congested\"}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"alert_route\":\"account_barred\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"project_excluded\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"relay_response_code\":429}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"cdn_return_code\":503}}")) == 503,
            "net0737d26 embedded: any outcome/route key root");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{}}")) == null &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) == 429,
            "net0737d26 embedded: empty/clean unchanged (guard)");

        // G5: more Ask synonyms loosened to Plan (review
        // only was Ask in Tools but not merge; verify/
        // inspect/check only nowhere).
        check(AgentModePolicy.Parse("review only") == AgentMode.Ask &&
              AgentModePolicy.Parse("verify only") == AgentMode.Ask &&
              AgentModePolicy.Parse("inspect only") == AgentMode.Ask &&
              AgentModePolicy.Parse("check only") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط بررسی کن") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط وارسی کن") == AgentMode.Ask,
            "net0737d26 mode parse: review/verify/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("apply") == AgentMode.Plan,
            "net0737d26 mode parse: plan/full/apply unchanged (guard)");

        // G6: any "<service>-tenant-key/-project-key/
        // -workspace-key/-org-key" segment carries its
        // value; heygen_/synthesia_/elevenlabs_/descript_
        // leaked.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/stripe-tenant-key/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-project-key/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-workspace-key/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-org-key/SECRET7/v1")
                  .Contains("SECRET7") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/heygen_SECRET4SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/synthesia_SECRET5SECRET5/v1")
                  .Contains("SECRET5") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/elevenlabs_SECRET6SECRET6/v1")
                  .Contains("SECRET6") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/descript_SECRET8SECRET8/v1")
                  .Contains("SECRET8"),
            "net0737d26 label: any-service-tenant-key masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/keyboard/v1")
                  .Contains("keyboard") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/heygen/v1")
                  .Contains("heygen") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/monkey/v1")
                  .Contains("monkey"),
            "net0737d26 label: keyboard/heygen unchanged (guard)");

        // G7: any "<body>-temple/-forehead/-hairline"
        // biometric header and any "<app>-enrollment-code/
        // -invitation-link/-invitation-code" compound.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Lefttemple") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Frontforehead") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Fronthairline") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Signal-Enrollment-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Discord-Invitation-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Slack-Invitation-Code"),
            "net0737d26 header: lefttemple/enrollment-code root blocked");
        check(ProviderProtocol.IsValidExtraHeaderName("X-Region") &&
              ProviderProtocol.IsValidExtraHeaderName(
                  "X-Country-Code") &&
              ProviderProtocol.IsValidExtraHeaderName(
                  "X-Language-Code"),
            "net0737d26 header: region/country unchanged (guard)");

        // G8: merge synonyms bluetooth-tracking-off/
        // no-bluetooth-tracking/nfc-tracking-off privacy,
        // consent/permission-before-repost,
        // review/verify/inspect-only Ask,
        // vision modal/overlay-blocked.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"bluetooth-tracking-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"no-bluetooth-tracking\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"nfc-tracking-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse(
                      "{\"Privacy\":\"consent-before-repost\"}"))
                  ["Privacy"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse(
                      "{\"Privacy\":\"permission-before-repost\"}"))
                  ["Privacy"]) == 2,
            "net0737d26 merge: bluetooth-tracking-off/consent wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"review-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"verify-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"inspect-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"modal-blocked\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"overlay-blocked\"}"))
                  ["VisionOverride"]) == 2,
            "net0737d26 merge: review-only Ask, vision blocked");

        // G9: switch-provider advice variants missed
        // (selected model must stay, no switch dialog).
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a most-capable model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a best-equipped model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use the top-choice model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a first-choice model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل دقیق‌تر استفاده کن"),
            "net0737d26 switch: most-capable/top-choice caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Switch to Plan mode") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Most-capable response received"),
            "net0737d26 switch: plan-mode/waiting clean (guard)");

        // G10: streaming placeholder tool args (white
        // lenticular bracket quoted null, black up
        // triangle) counted complete beside a nameless
        // real-args half.
        {
            var halves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_1", Name = "omnix_tool",
                    Arguments = "\u3016null\u3017"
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
                "net0737d26 stream: white-lenticular placeholder merges");
            var triangleHalves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = "omnix_tool",
                    Arguments = "\u25B2"
                },
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = null,
                    Arguments = "{\"tool\":\"write\",\"args\":{}}"
                }
            };
            var mergedTriangle =
                ProviderProtocol.MergeUnlinkedToolHalves(triangleHalves);
            check(mergedTriangle.Count == 1 &&
                  mergedTriangle[0].Arguments.Contains("\"write\""),
                "net0737d26 stream: black-triangle placeholder merges");
        }

        // G11: Unicode ModifierLetter (Lm) characters
        // inside the HTML media type.
        check(ProviderProtocol.IsHtmlContentType(
                  "text\u02B0/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text\u02E0/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text/\u1D2Chtml; charset=utf-8"),
            "net0737d26 html: unicode-modifierletter detected");
        check(!ProviderProtocol.IsHtmlContentType(
                  "application\u02B0/json; charset=utf-8") &&
              !ProviderProtocol.IsHtmlContentType(
                  "text/html5; charset=utf-8"),
            "net0737d26 html: modifierletter json unchanged (guard)");

        // G12 (structural): clock (mm:ss / hh:mm:ss) and
        // ISO8601 duration ("PT1M30S") retry waits from
        // gateways parsed as no wait at all, so the retry
        // resent immediately against an explicit provider
        // wait; the body scan also stopped at the colon.
        check(ProviderProtocol.ParseRetryDelay("1:30") == 90 &&
              ProviderProtocol.ParseRetryDelay("0:45") == 45 &&
              ProviderProtocol.ParseRetryDelay("2:00") == 120 &&
              ProviderProtocol.ParseRetryDelay("1:02:03") == 3600 &&
              ProviderProtocol.ParseRetryDelay("PT1M30S") == 90 &&
              ProviderProtocol.ParseRetryDelay("PT90S") == 90 &&
              ProviderProtocol.ParseRetryDelay("PT2H") == 3600 &&
              ProviderProtocol.ParseRetryDelay("P1DT2H") == 3600 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"1:30\"}]}}")
                  == 90 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"PT1M30S\"}]}}")
                  == 90 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"error\":{\"details\":[{\"retryDelay\":\"PT45S\"}]}}"))
                  == 45,
            "net0737d26 retry: mm:ss/ISO8601 duration wait honoured");
        check(ProviderProtocol.ParseRetryDelay("never") == null &&
              ProviderProtocol.ParseRetryDelay("-1:30") == null &&
              ProviderProtocol.ParseRetryDelay("1:99") == null &&
              ProviderProtocol.ParseRetryDelay("1:2:3:4") == null &&
              ProviderProtocol.ParseRetryDelay("PT") == null &&
              ProviderProtocol.ParseRetryDelay("PT1X") == null &&
              ProviderProtocol.ParseRetryDelay("30s") == 30 &&
              ProviderProtocol.ParseRetryDelay("1m30s") == 90,
            "net0737d26 retry: invalid/plain unchanged (guard)");
    }
}
