using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-26 05:07):
// root-class round (studio/lab suffixes, billing pastes,
// _ended/_censored/_timed_out verdicts, any *_status_code
// and *_kind/*_reason error keys, counsel-only Ask,
// any <service>-credential/-passphrase masking, any *vein
// header, session-replay-off merge, award-winning switch,
// guillemet stream placeholder, Unicode-Control html).
// Also pins the stale net1807d25 guard root cause: /v1/files
// IS an OpenAI sub-endpoint and strips in OpenAI mode.
// Mocked shapes only.
public static class BughuntNet0507d26Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: "<dialect>-studio/-lab/-center/-workspace/
        // -office/-gallery" and inside/within-bedrock /
        // inside-vertex-ai compounds fell through to OpenAI.
        check(ProviderProtocol.ParseMode("anthropic-studio") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-lab") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-center") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-workspace") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-office") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("google-gallery") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("claude-inside-bedrock") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-within-vertex-ai") ==
                  CustomApiMode.Gemini,
            "net0507d26 ParseMode: studio/lab mapped");
        check(ProviderProtocol.ParseMode("openai-studio") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("studio") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("lab") ==
                  CustomApiMode.OpenAi,
            "net0507d26 ParseMode: openai-studio unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base;
        // /v1/files strips in OpenAI mode too (stale guard).
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/billing",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/invoices",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/webhooks",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/subscriptions",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/workspaces/ws_1/billing",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organizations/org_1/invoices",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/files",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:summarizeDocument",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:translateDocument",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:classifyDocument",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:extractKeywords",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta",
            "net0507d26 base: billing/invoices/files stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/billing",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/projects/proj_1/billing" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/skills",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1/skills" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://proxy.example.com/team/v1",
                  CustomApiMode.OpenAi) ==
                  "https://proxy.example.com/team/v1",
            "net0507d26 base: wrong-mode/proxy unchanged (guard)");

        // G3: root suffix verdicts <x>_ended/_concluded stop,
        // <x>_censored content-filter, <x>_timed_out/_timeout
        // error; syncing/updating placeholders.
        check(ProviderProtocol.NormalizeFinishReason("dialog_ended") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("workflow_concluded") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("violence_censored") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("request_timed_out") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("gateway_timeout") ==
                  ProviderProtocol.FinishError,
            "net0507d26 finish: ended/censored/timed_out root");
        check(ProviderProtocol.NormalizeFinishReason("syncing") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("updating") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("migrating") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("backfilling") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("polling") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("not_ended") ==
                  "not_ended" &&
              ProviderProtocol.NormalizeFinishReason("not_censored") ==
                  "not_censored" &&
              ProviderProtocol.NormalizeFinishReason("banana") ==
                  "banana",
            "net0507d26 finish: syncing placeholder/negated (guard)");

        // G4: any *_status_code numeric key and any
        // *_kind/*_reason type key; root type suffixes
        // _rate_limited/_forbidden/_unauthorized/
        // _payment_required/_not_found.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"event_kind\":\"hourly_rate_limited\"}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"alert_reason\":\"card_payment_required\"}}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"project_forbidden\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"session_unauthorized\"}}")) == 401 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"route_not_found\"}}")) == 404 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"relay_status_code\":429}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"cdn_status_code\":503}}")) == 503,
            "net0507d26 embedded: any status-code/kind key root");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{}}")) == null &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) == 429,
            "net0507d26 embedded: empty/clean unchanged (guard)");

        // G5: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("counsel only") == AgentMode.Ask &&
              AgentModePolicy.Parse("instruct only") == AgentMode.Ask &&
              AgentModePolicy.Parse("lecture only") == AgentMode.Ask &&
              AgentModePolicy.Parse("narrate only") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط نصیحت کن") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط سخنرانی کن") == AgentMode.Ask,
            "net0507d26 mode parse: counsel/lecture/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("apply") == AgentMode.Plan,
            "net0507d26 mode parse: plan/full/apply unchanged (guard)");

        // G6: any "<service>-credential/-passphrase/
        // -private-key" segment carries its value;
        // fal_/exa_/voy_ key shapes leaked.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/stripe-credential/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-passphrase/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vendor-private-key/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/fal_SECRET4SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/exa_SECRET5SECRET5/v1")
                  .Contains("SECRET5") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/voy_SECRET6SECRET6/v1")
                  .Contains("SECRET6"),
            "net0507d26 label: any-service-credential masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/credentials-guide/v1")
                  .Contains("credentials-guide") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/falcon/v1")
                  .Contains("falcon") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/monkey/v1")
                  .Contains("monkey"),
            "net0507d26 label: credentials-guide/falcon unchanged (guard)");

        // G7: any "<body>-vein" biometric header and any
        // "<app>-login/-signup-code/-link" compound.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Wristvein") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Neckvein") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Templevein") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Signal-Login-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Discord-Signup-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Slack-Login-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Github-Signup-Link"),
            "net0507d26 header: wristvein/login-code root blocked");
        check(ProviderProtocol.IsValidExtraHeaderName("X-Region") &&
              ProviderProtocol.IsValidExtraHeaderName(
                  "X-Country-Code") &&
              ProviderProtocol.IsValidExtraHeaderName(
                  "X-Language-Code"),
            "net0507d26 header: region/country unchanged (guard)");

        // G8: merge synonyms session-replay-off/
        // no-session-replay/heatmaps-off privacy,
        // consent/permission-before-download,
        // counsel/instruct/lecture-only Ask,
        // vision thumbnail/preview-blocked.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"session-replay-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"no-session-replay\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"heatmaps-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse(
                      "{\"Privacy\":\"consent-before-download\"}"))
                  ["Privacy"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse(
                      "{\"Privacy\":\"permission-before-download\"}"))
                  ["Privacy"]) == 2,
            "net0507d26 merge: session-replay-off/consent wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"counsel-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"instruct-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"lecture-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"thumbnail-blocked\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"preview-blocked\"}"))
                  ["VisionOverride"]) == 2,
            "net0507d26 merge: counsel-only Ask, vision blocked");

        // G9: switch-provider advice variants missed
        // (selected model must stay, no switch dialog).
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use an award-winning model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try an industry-standard model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a market-leading model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try the category-leading model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل محبوب‌تر استفاده کن"),
            "net0507d26 switch: award-winning/market-leading caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Switch to Plan mode") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Award-winning response received"),
            "net0507d26 switch: plan-mode/waiting clean (guard)");

        // G10: streaming placeholder tool args ("«null»",
        // em-dash) counted complete beside a nameless
        // real-args half.
        {
            var halves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_1", Name = "omnix_tool",
                    Arguments = "«null»"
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
                "net0507d26 stream: guillemet placeholder merges");
            var dashHalves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = "omnix_tool",
                    Arguments = "—"
                },
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = null,
                    Arguments = "{\"tool\":\"write\",\"args\":{}}"
                }
            };
            var mergedDash =
                ProviderProtocol.MergeUnlinkedToolHalves(dashHalves);
            check(mergedDash.Count == 1 &&
                  mergedDash[0].Arguments.Contains("\"write\""),
                "net0507d26 stream: em-dash placeholder merges");
        }

        // G11: Unicode Control (Cc) characters inside the
        // HTML media type (DEL, NUL, ESC, BEL).
        check(ProviderProtocol.IsHtmlContentType(
                  "text\u007F/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text\u0000/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text/\u001Bhtml; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text\u0007/html; charset=utf-8"),
            "net0507d26 html: unicode-control chars detected");
        check(!ProviderProtocol.IsHtmlContentType(
                  "application\u007F/json; charset=utf-8") &&
              !ProviderProtocol.IsHtmlContentType(
                  "text/html5; charset=utf-8"),
            "net0507d26 html: control json unchanged (guard)");
    }
}
