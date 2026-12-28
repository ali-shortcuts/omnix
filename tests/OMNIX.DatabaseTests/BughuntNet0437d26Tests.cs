using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-26 04:37):
// root-class round (stack/console suffixes, quotas pastes,
// _finished/_blocked/_unavailable verdicts, any *_http_status
// and *_class/*_category error keys, demonstrate-only Ask,
// any <service>-secret/-token/-api-key masking, any *print
// header, error-reports-off merge, first-class switch,
// <null>/... stream placeholder, Unicode-Format html).
// Mocked shapes only.
public static class BughuntNet0437d26Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: "<dialect>-stack/-console/-dashboard/-portal/
        // -playground/-workbench" and through-bedrock /
        // through-vertex-ai compounds fell through to OpenAI.
        check(ProviderProtocol.ParseMode("anthropic-stack") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-console") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-dashboard") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-portal") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-playground") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("google-workbench") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("claude-through-bedrock") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-through-vertex-ai") ==
                  CustomApiMode.Gemini,
            "net0437d26 ParseMode: stack/console mapped");
        check(ProviderProtocol.ParseMode("openai-stack") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("stack") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("console") ==
                  CustomApiMode.OpenAi,
            "net0437d26 ParseMode: openai-stack unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/quotas",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/rate_limits",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/audit_logs",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/usage",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/workspaces/ws_1/quotas",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organizations/org_1/rate_limits",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:classifyText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:extractEntities",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:analyzeSentiment",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:generateOutline",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta",
            "net0437d26 base: quotas/rate_limits stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/quotas",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/projects/proj_1/quotas" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/workspaces/ws_1/quotas",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1/workspaces/ws_1/quotas" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://proxy.example.com/team/v1",
                  CustomApiMode.OpenAi) ==
                  "https://proxy.example.com/team/v1",
            "net0437d26 base: wrong-mode/proxy unchanged (guard)");

        // G3: root suffix verdicts <x>_finished/_done stop,
        // <x>_blocked content-filter, <x>_unavailable/_overloaded
        // error; checking/refreshing placeholders.
        check(ProviderProtocol.NormalizeFinishReason("dialog_finished") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("workflow_done") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("violence_blocked") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("profanity_blocked") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("worker_unavailable") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("engine_overloaded") ==
                  ProviderProtocol.FinishError,
            "net0437d26 finish: finished/blocked/unavailable root");
        check(ProviderProtocol.NormalizeFinishReason("checking") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("refreshing") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("retrying") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("reconnecting") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("handshaking") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("not_finished") ==
                  "not_finished" &&
              ProviderProtocol.NormalizeFinishReason("not_done") ==
                  "not_done" &&
              ProviderProtocol.NormalizeFinishReason("not_blocked") ==
                  "not_blocked" &&
              ProviderProtocol.NormalizeFinishReason("banana") ==
                  "banana",
            "net0437d26 finish: checking placeholder/negated (guard)");

        // G4: any *_http_status numeric key and any
        // *_class/*_category type key; root type suffixes
        // _quota_exceeded/_unavailable/_access_denied/
        // _token_expired/_declined/_overdue.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"event_class\":\"hourly_quota_exceeded\"}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"alert_category\":\"payment_declined\"}}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"notice_class\":\"invoice_overdue\"}}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"worker_unavailable\"}}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"refresh_token_expired\"}}")) == 401 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"project_access_denied\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"relay_http_status\":429}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"cdn_http_status\":503}}")) == 503,
            "net0437d26 embedded: any http-status/class key root");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{}}")) == null &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) == 429,
            "net0437d26 embedded: empty/clean unchanged (guard)");

        // G5: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("demonstrate only") == AgentMode.Ask &&
              AgentModePolicy.Parse("exemplify only") == AgentMode.Ask &&
              AgentModePolicy.Parse("coach only") == AgentMode.Ask &&
              AgentModePolicy.Parse("guide only") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط نمونه بده") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط مربی باش") == AgentMode.Ask,
            "net0437d26 mode parse: demonstrate/coach/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("apply") == AgentMode.Plan,
            "net0437d26 mode parse: plan/full/apply unchanged (guard)");

        // G6: any "<service>-secret/-token/-api-key" segment
        // carries its value; csk_/gsk-/xai_ key shapes leaked.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/stripe-secret/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-token/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-api-key/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/csk_SECRET4SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/gsk-" + "SECRET5SECRET5/v1")
                  .Contains("SECRET5") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/xai_SECRET6SECRET6/v1")
                  .Contains("SECRET6"),
            "net0437d26 label: any-service-secret/token masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/secretary/v1")
                  .Contains("secretary") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/tokenize/v1")
                  .Contains("tokenize") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/monkey/v1")
                  .Contains("monkey"),
            "net0437d26 label: secretary/tokenize unchanged (guard)");

        // G7: any "<body>-print" biometric header and any
        // "<app>-confirmation/-activation-code/-link" compound.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Elbowprint") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Kneeprint") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Ankleprint") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Wristprint") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Signal-Confirmation-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Discord-Activation-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Slack-Confirmation-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Github-Activation-Link"),
            "net0437d26 header: elbowprint/confirmation root blocked");
        check(ProviderProtocol.IsValidExtraHeaderName("X-Blueprint") &&
              ProviderProtocol.IsValidExtraHeaderName(
                  "X-Sprint-Region") &&
              ProviderProtocol.IsValidExtraHeaderName(
                  "X-Country-Code"),
            "net0437d26 header: blueprint/sprint unchanged (guard)");

        // G8: merge synonyms error-reports-off/no-error-reports/
        // behavior-tracking-off privacy, consent/permission-
        // before-export, demonstrate/coach/guide-only Ask,
        // vision snapshot/monitor-blocked.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"error-reports-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"no-error-reports\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"behavior-tracking-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse(
                      "{\"Privacy\":\"consent-before-export\"}"))
                  ["Privacy"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse(
                      "{\"Privacy\":\"permission-before-export\"}"))
                  ["Privacy"]) == 2,
            "net0437d26 merge: error-reports-off/consent wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"demonstrate-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"coach-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"guide-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"snapshot-blocked\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"monitor-blocked\"}"))
                  ["VisionOverride"]) == 2,
            "net0437d26 merge: demonstrate-only Ask, vision blocked");

        // G9: switch-provider advice variants missed
        // (selected model must stay, no switch dialog).
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a first-class model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a top-rated model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a gold-standard model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try the highest-rated model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل باهوش‌تر استفاده کن"),
            "net0437d26 switch: first-class/top-rated caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Switch to Plan mode") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "First-class response received"),
            "net0437d26 switch: plan-mode/waiting clean (guard)");

        // G10: streaming placeholder tool args ("<null>",
        // "[[null]]", "...", ellipsis) counted complete
        // beside a nameless real-args half.
        {
            var halves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_1", Name = "omnix_tool",
                    Arguments = "<null>"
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
                "net0437d26 stream: <null> placeholder merges");
            var quotedHalves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = "omnix_tool",
                    Arguments = "..."
                },
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = null,
                    Arguments = "{\"tool\":\"write\",\"args\":{}}"
                }
            };
            var mergedQuoted =
                ProviderProtocol.MergeUnlinkedToolHalves(quotedHalves);
            check(mergedQuoted.Count == 1 &&
                  mergedQuoted[0].Arguments.Contains("\"write\""),
                "net0437d26 stream: ... placeholder merges");
        }

        // G11: Unicode Format (Cf) characters inside the
        // HTML media type (Arabic letter mark, LRM/RLM,
        // bidi embedding/isolate controls).
        check(ProviderProtocol.IsHtmlContentType(
                  "text\u061C/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text\u200E/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text/\u200Fhtml; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text\u202E/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text\u2066/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text/\u2069html; charset=utf-8"),
            "net0437d26 html: unicode-format chars detected");
        check(!ProviderProtocol.IsHtmlContentType(
                  "application\u200E/json; charset=utf-8") &&
              !ProviderProtocol.IsHtmlContentType(
                  "text/html5; charset=utf-8"),
            "net0437d26 html: format json unchanged (guard)");
    }
}
