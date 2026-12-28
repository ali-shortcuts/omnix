using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-26 01:37):
// next synonym round (backend/handler suffixes, projects/
// members pastes, task-complete verdicts, failure-category
// keys, describe-only Ask, netlify-password/pscale_tkn_
// masking, lipprint headers, analytics-off merge, elite-model
// switch, 0.000 stream placeholder, form-feed/thin-space
// html). Mocked shapes only.
public static class BughuntNet0137d26Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: "<dialect>-backend/-handler/-cluster/-deployment/
        // -host/-container/-system/-network" and on-vertex-ai
        // compounds fell through to OpenAI.
        check(ProviderProtocol.ParseMode("anthropic-backend") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-handler") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-cluster") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-deployment") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-host") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("google-container") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("claude-on-vertex-ai") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("google-on-vertex") ==
                  CustomApiMode.Gemini,
            "net0137d26 ParseMode: backend/handler/on-vertex-ai mapped");
        check(ProviderProtocol.ParseMode("openai-backend") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("backend") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("handler") ==
                  CustomApiMode.OpenAi,
            "net0137d26 ParseMode: openai-backend unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organization/users",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/fine_tuning/jobs/job_1/events",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/vector_stores/vs_1/files",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/workspaces/ws_1/members",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/organizations/org_1/members",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:generateImage",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:streamGenerateImages",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta",
            "net0137d26 base: projects/members/generateImage stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/projects/proj_1",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/projects/proj_1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/workspaces/ws_1/members",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1/workspaces/ws_1/members" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://proxy.example.com/team/v1",
                  CustomApiMode.OpenAi) ==
                  "https://proxy.example.com/team/v1",
            "net0137d26 base: wrong-mode/proxy unchanged (guard)");

        // G3: task/job/query-complete, output-budget,
        // sexual/extremist/misinformation-blocked,
        // cluster/node-down verdicts; indexing placeholders.
        check(ProviderProtocol.NormalizeFinishReason("task_complete") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("job_complete") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("query_complete") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason(
                  "output_budget_exceeded") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("sexual_blocked") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("extremist_blocked") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason(
                  "misinformation_blocked") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("cluster_down") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("node_down") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("region_unavailable") ==
                  ProviderProtocol.FinishError,
            "net0137d26 finish: task-complete/budget/blocked");
        check(ProviderProtocol.NormalizeFinishReason("indexing") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("reranking") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("classifying") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("extracting") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("banana") ==
                  "banana",
            "net0137d26 finish: indexing placeholder/unknown (guard)");

        // G4: failure_category/error_class/upstream_http_status
        // keys, weekly-quota, card-declined/account-overdue,
        // shard/region-unavailable, token-revoked/login-expired,
        // region/org-access-denied types.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"failure_category\":\"weekly_quota_exceeded\"}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"error_class\":\"credit_card_declined\"}}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"account_overdue\"}}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"shard_unavailable\"}}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"region_unavailable\"}}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"token_revoked\"}}")) == 401 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"login_expired\"}}")) == 401 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"region_not_allowed\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"organization_access_denied\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"upstream_http_status\":429}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"provider_http_status\":503}}")) == 503,
            "net0137d26 embedded: failure-category/overdue classified");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{}}")) == null &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) == 429,
            "net0137d26 embedded: empty/clean unchanged (guard)");

        // G5: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("describe only") == AgentMode.Ask &&
              AgentModePolicy.Parse("summarize only") == AgentMode.Ask &&
              AgentModePolicy.Parse("translate only") == AgentMode.Ask &&
              AgentModePolicy.Parse("answer questions") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط شرح بده") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط ترجمه کن") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط خلاصه کن") == AgentMode.Ask,
            "net0137d26 mode parse: describe/summarize/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("apply") == AgentMode.Plan,
            "net0137d26 mode parse: plan/full/apply unchanged (guard)");

        // G6: credential segment names netlify/vercel/render/
        // railway passwords and key-like pscale_tkn_/pscale_pw_/
        // xkeysib-/ddapp_ segments leaked into labels.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/netlify-password/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vercel-password/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/render-password/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/railway-password/SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/pscale_tkn_SECRET5/v1")
                  .Contains("SECRET5") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/pscale_pw_SECRET6/v1")
                  .Contains("SECRET6") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/xkeysib-SECRET7/v1")
                  .Contains("SECRET7") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/ddapp_SECRET8/v1")
                  .Contains("SECRET8"),
            "net0137d26 label: netlify-password/pscale_tkn_ masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/netlify/v1")
                  .Contains("netlify") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vercel/v1")
                  .Contains("vercel") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/pscale-team/v1")
                  .Contains("pscale-team"),
            "net0137d26 label: benign segments unchanged (guard)");

        // G7: extra-header biometric names lipprint/tongueprint/
        // odorprint/sweatprint and password-reset-link/
        // account-recovery-link/email-confirmation-link/
        // phone-verification-code compounds.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Lipprint") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Tongueprint") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Odorprint") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Sweatprint") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Password-Reset-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Account-Recovery-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Email-Confirmation-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Phone-Verification-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Sms-Verification-Code"),
            "net0137d26 header: lipprint/reset-link blocked");
        check(ProviderProtocol.IsValidExtraHeaderName(
                  "X-Reset-Region") &&
              ProviderProtocol.IsValidExtraHeaderName(
                  "X-Phone-Region") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Trace-Id"),
            "net0137d26 header: reset-region unchanged (guard)");

        // G8: merge synonyms analytics-off/no-analytics/
        // telemetry-disabled privacy, consent/permission-before-
        // cloud, describe/summarize/translate-only Ask, vision
        // image-blocked/screenshot-denied.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"analytics-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"no-analytics\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"telemetry-disabled\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse(
                      "{\"Privacy\":\"consent-before-cloud\"}"))
                  ["Privacy"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse(
                      "{\"Privacy\":\"permission-before-cloud\"}"))
                  ["Privacy"]) == 2,
            "net0137d26 merge: analytics-off/consent wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"describe-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"summarize-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"translate-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"image-blocked\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"images-blocked\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"screenshot-denied\"}"))
                  ["VisionOverride"]) == 2,
            "net0137d26 merge: describe-only Ask, vision blocked");

        // G9: switch-provider advice variants missed
        // (selected model must stay, no switch dialog).
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use an elite model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a cutting-edge model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a next-gen model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a next-generation model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a high-end model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل هوشمندتر استفاده کن"),
            "net0137d26 switch: elite/cutting-edge-model caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Switch to Plan mode") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Elite response received"),
            "net0137d26 switch: plan-mode/waiting clean (guard)");

        // G10: streaming placeholder tool args ("0.000",
        // "\"0.00\"", "'[]'", "\"nil\"", "\"nan\"", "-0.0")
        // counted complete beside a nameless real-args half.
        {
            var halves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_1", Name = "omnix_tool",
                    Arguments = "0.000"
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
                "net0137d26 stream: 0.000 placeholder merges");
            var quotedHalves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = "omnix_tool",
                    Arguments = "\"nil\""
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
                "net0137d26 stream: quoted-nil placeholder merges");
        }

        // G11: form-feed/vertical-tab-slashed, thin/hair/ideo-
        // graphic-space-prefixed and narrow-NBSP-suffixed HTML.
        check(ProviderProtocol.IsHtmlContentType(
                  "text\f/\fhtml; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text\v/\vhtml; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "\u2009text/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "\u200Atext/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "\u3000text/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text/html\u202F; charset=utf-8"),
            "net0137d26 html: form-feed/thin-space detected");
        check(!ProviderProtocol.IsHtmlContentType(
                  "application\f/\fjson; charset=utf-8") &&
              !ProviderProtocol.IsHtmlContentType(
                  "\u2009application/json; charset=utf-8"),
            "net0137d26 html: form-feed json unchanged (guard)");
    }
}
