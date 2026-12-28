using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-25 20:07):
// adjacent edges of the net1937d25 fixes plus deadline bounds.
// Mocked shapes only; no live provider proof.
public static class BughuntNet2007d25Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: "<dialect>-cloud/-hosted/-router/-bridge/-adapter/
        // -client" spellings fell through to OpenAI.
        check(ProviderProtocol.ParseMode("anthropic-cloud") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-router") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-adapter") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-hosted") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-bridge") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("google-client") ==
                  CustomApiMode.Gemini,
            "net2007d25 ParseMode: cloud/router/bridge/client mapped");
        check(ProviderProtocol.ParseMode("openai-router") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("router") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("cloud") ==
                  CustomApiMode.OpenAi,
            "net2007d25 ParseMode: openai-router/router unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base:
        // OpenAI realtime/sessions + realtime/client_secrets +
        // responses/input_tokens, Anthropic batch results,
        // Gemini generateImages / streamGenerateAnswer verbs.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/realtime/sessions",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/realtime/client_secrets",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/responses/input_tokens",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/messages/batches/batch_1/results",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:generateImages",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:streamGenerateAnswer",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta",
            "net2007d25 base: realtime/input_tokens/batch-results stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/realtime/client_secrets",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/realtime/client_secrets" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/messages/batches/batch_1/results",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1/messages/batches/batch_1/results" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://proxy.example.com/team/v1",
                  CustomApiMode.OpenAi) ==
                  "https://proxy.example.com/team/v1",
            "net2007d25 base: wrong-mode/proxy unchanged (guard)");

        // G3: normal-completion/answer-complete, output-truncated,
        // policy-blocked/safety-filtered and upstream-unavailable
        // verdicts were unknown labels; preparing/thinking/
        // reasoning/working placeholders were terminal.
        check(ProviderProtocol.NormalizeFinishReason("normal_completion") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("answer_complete") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("output_truncated") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("max_output_reached") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("policy_blocked") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("safety_filtered") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("upstream_unavailable") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("provider_unavailable") ==
                  ProviderProtocol.FinishError,
            "net2007d25 finish: normal-completion/truncated/blocked verdicts");
        check(ProviderProtocol.NormalizeFinishReason("preparing") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("thinking") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("reasoning") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("working") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("banana") ==
                  "banana",
            "net2007d25 finish: preparing placeholder/unknown (guard)");

        // G4: incident/outage wrappers, error_name key, and
        // daily/monthly-limit, trial/subscription, endpoint
        // type names carried no verdict.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"incident\":{\"code\":503}}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"outage\":{\"code\":\"daily_limit_exceeded\"}}")) == 429 &&
              ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"incident\":{\"code\":503}}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"error_name\":\"monthly_quota_exceeded\"}}")) ==
                  429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"trial_expired\"}}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"subscription_required\"}}")) ==
                  402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"endpoint_not_found\"}}")) == 404 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"response_status_code\":429}}")) == 429,
            "net2007d25 embedded: incident/outage/daily-limit classified");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"incident\":{}}")) == null &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) == 429,
            "net2007d25 embedded: empty incident/clean unchanged (guard)");

        // G5: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("talk only") == AgentMode.Ask &&
              AgentModePolicy.Parse("converse only") == AgentMode.Ask &&
              AgentModePolicy.Parse("no operations") == AgentMode.Ask &&
              AgentModePolicy.Parse("leave it alone") == AgentMode.Ask &&
              AgentModePolicy.Parse("answer me only") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط حرف بزن") == AgentMode.Ask &&
              AgentModePolicy.Parse("هیچ عملی انجام نده") ==
                  AgentMode.Ask &&
              AgentModePolicy.Parse("فقط پاسخگو باش") == AgentMode.Ask,
            "net2007d25 mode parse: talk-only/no-operations/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("apply") == AgentMode.Plan,
            "net2007d25 mode parse: plan/full/apply unchanged (guard)");

        // G6: credential segment names sqlserver/windows/linux/
        // gitlab passwords and key-like sk_live_/sq0idp-/glsoat-
        // segments leaked into destination labels.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/sqlserver-password/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/windows-password/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/linux-password/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/gitlab-password/SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/sk" + "_live_SECRET5/v1")
                  .Contains("SECRET5") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/sk" + "_test_SECRET6/v1")
                  .Contains("SECRET6") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/sq0idp-SECRET7/v1")
                  .Contains("SECRET7") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/glsoat-SECRET8/v1")
                  .Contains("SECRET8"),
            "net2007d25 label: sqlserver-password/sk_live_ masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/sqlserver/v1")
                  .Contains("sqlserver") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/windows/v1")
                  .Contains("windows") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/team/v1")
                  .Contains("team"),
            "net2007d25 label: benign segments unchanged (guard)");

        // G7: extra-header credential names keycard/voiceprint/
        // retina segments and verify-code/auth-link/recovery-link/
        // setup-code compounds rode along.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Keycard") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Voiceprint") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Retina") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Verify-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Auth-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Recovery-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Setup-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Enrollment-Code"),
            "net2007d25 header: keycard/verify-code blocked");
        check(ProviderProtocol.IsValidExtraHeaderName(
                  "X-Verify-Region") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Setup-Region") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Trace-Id"),
            "net2007d25 header: verify-region unchanged (guard)");

        // G8: merge synonyms no-cloud-sync/sync-disabled/fa
        // privacy, ask-before-sync, talk-only Ask, vision
        // screen-off/fa loosened.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"no-cloud-sync\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"sync-disabled\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"همگام‌سازی خاموش\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"ask-before-sync\"}"))
                  ["Privacy"]) == 2,
            "net2007d25 merge: no-cloud-sync/ask-sync wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"talk-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"no-operations\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"screen-off\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"صفحه نفرست\"}"))
                  ["VisionOverride"]) == 2,
            "net2007d25 merge: talk-only Ask, vision screen-off");

        // G9: switch-provider advice variants the activity
        // guard missed (selected model must stay).
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a better model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a smarter model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a larger model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a premium provider") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a free model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل بهتر استفاده کن") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل قوی‌تر استفاده کن"),
            "net2007d25 switch: better/smarter/free-model caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Switch to Plan mode") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Better response received"),
            "net2007d25 switch: plan-mode/waiting clean (guard)");

        // G10: streaming placeholder tool args (JSON empty
        // string / "false" / "empty" from weak gateways) counted
        // as a complete call beside a nameless real-args half,
        // dropping the real arguments.
        {
            var halves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_1", Name = "omnix_tool",
                    Arguments = "\"\""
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
                "net2007d25 stream: empty-string placeholder merges args");
            var falseHalves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = "omnix_tool",
                    Arguments = "false"
                },
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = null,
                    Arguments = "{\"tool\":\"write\",\"args\":{}}"
                }
            };
            var mergedFalse =
                ProviderProtocol.MergeUnlinkedToolHalves(falseHalves);
            check(mergedFalse.Count == 1 &&
                  mergedFalse[0].Arguments.Contains("\"write\""),
                "net2007d25 stream: false placeholder merges real args");
        }

        // G11: deadline bounds: +Infinity elapsed beside an
        // unbounded budget produced NaN remaining, and negative
        // elapsed (clock skew) stretched remaining past the
        // budget itself. A quoted HTML media type was missed.
        check(!double.IsNaN(ProviderProtocol.RoundDeadlineRemainingMs(
                  double.PositiveInfinity,
                  double.PositiveInfinity, 0, 60000)) &&
              ProviderProtocol.RoundDeadlineRemainingMs(
                  double.PositiveInfinity,
                  double.PositiveInfinity, 0, 60000) >= 1 &&
              ProviderProtocol.RoundDeadlineRemainingMs(
                  60000, -5000, 0, 90000) == 60000 &&
              ProviderProtocol.RoundDeadlineRemainingMs(
                  60000, 1000, -5000, 90000) <= 60000,
            "net2007d25 timeout: Infinity/negative deadline bounded");
        check(ProviderProtocol.IsHtmlContentType(
                  "\"text/html\"; charset=utf-8") &&
              !ProviderProtocol.IsHtmlContentType(
                  "\"application/json\"; charset=utf-8") &&
              ProviderProtocol.RoundDeadlineRemainingMs(
                  60000, 1000, 5000, 90000) == 64000,
            "net2007d25 timeout: quoted html/normal deadline (guard)");
    }
}
