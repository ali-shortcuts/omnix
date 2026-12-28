using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-26 04:07):
// next synonym round (product/solution suffixes, project-roles
// pastes, dialog-complete verdicts, issue-class keys,
// interpret-only Ask, hetzner-password/phc_ masking,
// foreheadprint headers, crash-reports-off merge,
// top-of-the-line switch, [null] stream placeholder,
// zero-width-joiner html). Mocked shapes only.
public static class BughuntNet0407d26Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: "<dialect>-product/-solution/-offering/-suite/
        // -package/-toolkit/-framework/-library" and via-bedrock /
        // via-vertex-ai compounds fell through to OpenAI.
        check(ProviderProtocol.ParseMode("anthropic-product") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-solution") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-offering") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-suite") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-package") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("google-toolkit") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("claude-via-bedrock") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-via-vertex-ai") ==
                  CustomApiMode.Gemini,
            "net0407d26 ParseMode: product/solution mapped");
        check(ProviderProtocol.ParseMode("openai-product") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("product") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("solution") ==
                  CustomApiMode.OpenAi,
            "net0407d26 ParseMode: openai-product unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/roles",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/roles",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/permissions",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/members",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/workspaces/ws_1/roles",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organizations/org_1/permissions",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:translateText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:detectLanguage",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:generateSummary",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta",
            "net0407d26 base: project-roles/permissions stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1/roles",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/projects/proj_1/roles" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/workspaces/ws_1/roles",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1/workspaces/ws_1/roles" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://proxy.example.com/team/v1",
                  CustomApiMode.OpenAi) ==
                  "https://proxy.example.com/team/v1",
            "net0407d26 base: wrong-mode/proxy unchanged (guard)");

        // G3: dialog/workflow/pipeline-complete, prompt/input/
        // context-budget, gambling/alcohol/tobacco-blocked,
        // replica/instance/container-down verdicts; validating
        // placeholders.
        check(ProviderProtocol.NormalizeFinishReason("dialog_complete") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("workflow_complete") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("pipeline_complete") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason(
                  "prompt_budget_exceeded") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason(
                  "input_budget_exceeded") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("gambling_blocked") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("alcohol_blocked") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("tobacco_blocked") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("replica_down") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("instance_down") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("container_down") ==
                  ProviderProtocol.FinishError,
            "net0407d26 finish: dialog-complete/budget/blocked");
        check(ProviderProtocol.NormalizeFinishReason("validating") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("verifying") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("authenticating") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("authorizing") ==
                  null &&
              // "incomplete" is the OpenAI Responses truncation
              // verdict (length), not an unknown label.
              ProviderProtocol.NormalizeFinishReason("incomplete") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("countdown") ==
                  "countdown" &&
              ProviderProtocol.NormalizeFinishReason("banana") ==
                  "banana",
            "net0407d26 finish: validating placeholder/unknown (guard)");

        // G4: issue_class/incident_category/proxy_http_status
        // keys, quarterly-quota, card-declined/subscription-
        // expired, instance/container-unavailable,
        // access-token-expired, tenant/team-access-denied types.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"issue_class\":\"quarterly_quota_exceeded\"}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"incident_category\":\"card_declined\"}}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"subscription_expired\"}}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"billing_overdue\"}}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"instance_unavailable\"}}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"container_unavailable\"}}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"access_token_expired\"}}")) == 401 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"api_key_disabled\"}}")) == 401 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"tenant_access_denied\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"team_access_denied\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"proxy_http_status\":429}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"edge_http_status\":503}}")) == 503,
            "net0407d26 embedded: issue-class/declined classified");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{}}")) == null &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) == 429,
            "net0407d26 embedded: empty/clean unchanged (guard)");

        // G5: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("interpret only") == AgentMode.Ask &&
              AgentModePolicy.Parse("paraphrase only") == AgentMode.Ask &&
              AgentModePolicy.Parse("illustrate only") == AgentMode.Ask &&
              AgentModePolicy.Parse("mentor only") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط تفسیر کن") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط مثال بزن") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط بازنویسی کن") == AgentMode.Ask,
            "net0407d26 mode parse: interpret/paraphrase/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("apply") == AgentMode.Plan,
            "net0407d26 mode parse: plan/full/apply unchanged (guard)");

        // G6: credential segment names hetzner/ovh/scaleway/
        // upcloud passwords and key-like phc_/sdk-/ser./mob-
        // segments leaked into labels.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/hetzner-password/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/ovh-password/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/scaleway-password/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/upcloud-password/SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/phc_SECRET5/v1")
                  .Contains("SECRET5") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/sdk-SECRET6SECRET6/v1")
                  .Contains("SECRET6") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/ser.SECRET7SECRET7/v1")
                  .Contains("SECRET7") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/mob-SECRET8SECRET8/v1")
                  .Contains("SECRET8"),
            "net0407d26 label: hetzner-password/phc_ masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/hetzner/v1")
                  .Contains("hetzner") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/phc-team/v1")
                  .Contains("phc-team") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/sdk-team/v1")
                  .Contains("sdk-team"),
            "net0407d26 label: benign segments unchanged (guard)");

        // G7: extra-header biometric names foreheadprint/
        // cheekprint/jawprint/shoulderprint and signal/discord/
        // slack/github-verification-code compounds.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Foreheadprint") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Cheekprint") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Jawprint") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Shoulderprint") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Signal-Verification-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Discord-Verification-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Slack-Verification-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Github-Verification-Code"),
            "net0407d26 header: foreheadprint/signal-code blocked");
        check(ProviderProtocol.IsValidExtraHeaderName(
                  "X-Signal-Region") &&
              ProviderProtocol.IsValidExtraHeaderName(
                  "X-Country-Code") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Blueprint"),
            "net0407d26 header: signal-region/blueprint unchanged (guard)");

        // G8: merge synonyms crash-reports-off/no-crash-reports/
        // usage-tracking-off privacy, consent-before-sharing/
        // permission-before-sharing, interpret/paraphrase/
        // mentor-only Ask, vision picture/webcam/display-blocked.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"crash-reports-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"no-crash-reports\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"usage-tracking-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse(
                      "{\"Privacy\":\"consent-before-sharing\"}"))
                  ["Privacy"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse(
                      "{\"Privacy\":\"permission-before-sharing\"}"))
                  ["Privacy"]) == 2,
            "net0407d26 merge: crash-reports-off/consent wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"interpret-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"paraphrase-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"mentor-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"picture-blocked\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"webcam-blocked\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"display-blocked\"}"))
                  ["VisionOverride"]) == 2,
            "net0407d26 merge: interpret-only Ask, vision blocked");

        // G9: switch-provider advice variants missed
        // (selected model must stay, no switch dialog).
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a top-of-the-line model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a world-class model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a best-in-class model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try an industry-leading model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a flagship-tier model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل داناتر استفاده کن"),
            "net0407d26 switch: top-of-the-line/world-class caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Switch to Plan mode") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "World-class response received"),
            "net0407d26 switch: plan-mode/waiting clean (guard)");

        // G10: streaming placeholder tool args ("[null]",
        // "(0.00)", "Infinity", "pending") counted complete
        // beside a nameless real-args half.
        {
            var halves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_1", Name = "omnix_tool",
                    Arguments = "[null]"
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
                "net0407d26 stream: [null] placeholder merges");
            var quotedHalves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = "omnix_tool",
                    Arguments = "Infinity"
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
                "net0407d26 stream: Infinity placeholder merges");
        }

        // G11: zero-width joiner/non-joiner, soft-hyphen and
        // word-joiner inside the HTML media type.
        check(ProviderProtocol.IsHtmlContentType(
                  "text\u200D/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text/\u200Dhtml; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text\u200C/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text\u00AD/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text\u2060/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text/\uFEFFhtml; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text\u180E/html; charset=utf-8"),
            "net0407d26 html: zero-width-joiner detected");
        check(!ProviderProtocol.IsHtmlContentType(
                  "application\u200D/json; charset=utf-8") &&
              !ProviderProtocol.IsHtmlContentType(
                  "text/html5; charset=utf-8"),
            "net0407d26 html: joiner json unchanged (guard)");
    }
}
