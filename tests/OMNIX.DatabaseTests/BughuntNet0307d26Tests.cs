using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-26 03:07):
// next synonym round (environment/namespace suffixes,
// project-users/org-invites pastes, request-complete verdicts,
// fault-class keys, clarify-only Ask, flyio-password/nfp_
// masking, knuckleprint headers, metrics-off merge,
// professional-model switch, 0.0000 stream placeholder,
// en/em-space html). Mocked shapes only.
public static class BughuntNet0307d26Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: "<dialect>-environment/-namespace/-tenant/-region/
        // -zone/-domain/-application/-interface" and in-bedrock /
        // on-vertex-ai compounds fell through to OpenAI.
        check(ProviderProtocol.ParseMode("anthropic-environment") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-namespace") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-tenant") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-region") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-zone") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("google-domain") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("claude-in-bedrock") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-on-vertex-ai") ==
                  CustomApiMode.Gemini,
            "net0307d26 ParseMode: environment/namespace mapped");
        check(ProviderProtocol.ParseMode("openai-environment") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("environment") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("namespace") ==
                  CustomApiMode.OpenAi,
            "net0307d26 ParseMode: openai-environment unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/users",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/service_accounts",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/api_keys",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/invites",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/groups",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/workspaces/ws_1/invites",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organizations/org_1/invites",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:generateCode",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:transcribeAudio",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta",
            "net0307d26 base: project-users/invites stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/users",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/projects/proj_1/users" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/workspaces/ws_1/invites",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1/workspaces/ws_1/invites" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://proxy.example.com/team/v1",
                  CustomApiMode.OpenAi) ==
                  "https://proxy.example.com/team/v1",
            "net0307d26 base: wrong-mode/proxy unchanged (guard)");

        // G3: request/prompt/completion-complete, response-
        // budget, profanity/graphic/weapons-blocked,
        // datacenter/zone/shard-down verdicts; tokenizing
        // placeholders.
        check(ProviderProtocol.NormalizeFinishReason("request_complete") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("prompt_complete") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("completion_complete") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason(
                  "response_budget_exceeded") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("profanity_blocked") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("graphic_blocked") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("weapons_blocked") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("datacenter_down") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("zone_down") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("shard_down") ==
                  ProviderProtocol.FinishError,
            "net0307d26 finish: request-complete/budget/blocked");
        check(ProviderProtocol.NormalizeFinishReason("tokenizing") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("chunking") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("embedding") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("downloading") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("banana") ==
                  "banana",
            "net0307d26 finish: tokenizing placeholder/unknown (guard)");

        // G4: fault_class/problem_category/gateway_http_status
        // keys, annual-quota, payment-declined/card-expired/
        // invoice-overdue, zone/datacenter-unavailable,
        // credential-revoked, workspace-access-denied types.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"fault_class\":\"annual_quota_exceeded\"}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"problem_category\":\"payment_declined\"}}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"card_expired\"}}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"invoice_overdue\"}}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"zone_unavailable\"}}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"datacenter_unavailable\"}}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"credential_revoked\"}}")) == 401 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"refresh_token_expired\"}}")) == 401 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"workspace_access_denied\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"project_access_denied\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"gateway_http_status\":429}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"backend_http_status\":503}}")) == 503,
            "net0307d26 embedded: fault-class/declined classified");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{}}")) == null &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) == 429,
            "net0307d26 embedded: empty/clean unchanged (guard)");

        // G5: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("clarify only") == AgentMode.Ask &&
              AgentModePolicy.Parse("define only") == AgentMode.Ask &&
              AgentModePolicy.Parse("teach only") == AgentMode.Ask &&
              AgentModePolicy.Parse("tutor only") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط روشن کن") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط تعریف کن") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط آموزش بده") == AgentMode.Ask,
            "net0307d26 mode parse: clarify/define/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("apply") == AgentMode.Plan,
            "net0307d26 mode parse: plan/full/apply unchanged (guard)");

        // G6: credential segment names flyio/digitalocean/
        // linode/vultr passwords and key-like nfp_/lsv2_/phx_/
        // sntrys_ segments leaked into labels.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/flyio-password/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/digitalocean-password/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/linode-password/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vultr-password/SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/nfp_SECRET5/v1")
                  .Contains("SECRET5") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/lsv2_SECRET6/v1")
                  .Contains("SECRET6") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/phx_SECRET7/v1")
                  .Contains("SECRET7") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/sntrys_SECRET8/v1")
                  .Contains("SECRET8"),
            "net0307d26 label: flyio-password/nfp_ masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/flyio/v1")
                  .Contains("flyio") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/linode/v1")
                  .Contains("linode") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/nfp-team/v1")
                  .Contains("nfp-team"),
            "net0307d26 label: benign segments unchanged (guard)");

        // G7: extra-header biometric names knuckleprint/
        // noseprint/chinprint and whatsapp/telegram/
        // authenticator-app/voice-verification-code compounds.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Knuckleprint") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Noseprint") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Chinprint") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Whatsapp-Verification-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Telegram-Verification-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Authenticator-App-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Voice-Verification-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Face-Verification-Code"),
            "net0307d26 header: knuckleprint/whatsapp-code blocked");
        check(ProviderProtocol.IsValidExtraHeaderName(
                  "X-Whatsapp-Region") &&
              ProviderProtocol.IsValidExtraHeaderName(
                  "X-Voice-Region") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Trace-Id"),
            "net0307d26 header: whatsapp-region unchanged (guard)");

        // G8: merge synonyms metrics-off/no-metrics/
        // diagnostics-off privacy, consent-before-sync/
        // permission-before-sync, clarify/define/teach-only
        // Ask, vision photo/camera/screen-blocked.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"metrics-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"no-metrics\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"diagnostics-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse(
                      "{\"Privacy\":\"consent-before-sync\"}"))
                  ["Privacy"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse(
                      "{\"Privacy\":\"permission-before-sync\"}"))
                  ["Privacy"]) == 2,
            "net0307d26 merge: metrics-off/consent wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"clarify-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"define-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"teach-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"photo-blocked\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"camera-blocked\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"screen-blocked\"}"))
                  ["VisionOverride"]) == 2,
            "net0307d26 merge: clarify-only Ask, vision blocked");

        // G9: switch-provider advice variants missed
        // (selected model must stay, no switch dialog).
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a professional model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try an enterprise model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a commercial model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try an ultimate model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a supreme model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل تخصصی‌تر استفاده کن"),
            "net0307d26 switch: professional/enterprise caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Switch to Plan mode") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Professional response received"),
            "net0307d26 switch: plan-mode/waiting clean (guard)");

        // G10: streaming placeholder tool args ("0.0000",
        // "\"0.000\"", "'null'", "'undefined'", "\"-0\"",
        // "-0.00") counted complete beside a nameless
        // real-args half.
        {
            var halves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_1", Name = "omnix_tool",
                    Arguments = "0.0000"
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
                "net0307d26 stream: 0.0000 placeholder merges");
            var quotedHalves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = "omnix_tool",
                    Arguments = "'null'"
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
                "net0307d26 stream: single-quoted-null merges");
        }

        // G11: en/em/figure/punctuation/medium-math/ogham/
        // line-separator space variants around HTML.
        check(ProviderProtocol.IsHtmlContentType(
                  "text\u2002/\u2002html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text\u2003/\u2003html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "\u2007text/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "\u2008text/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "\u205Ftext/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text/html\u1680; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text/html\u2028; charset=utf-8"),
            "net0307d26 html: en/em-space detected");
        check(!ProviderProtocol.IsHtmlContentType(
                  "application\u2002/\u2002json; charset=utf-8") &&
              !ProviderProtocol.IsHtmlContentType(
                  "\u2003application/json; charset=utf-8"),
            "net0307d26 html: en-space json unchanged (guard)");
    }
}
