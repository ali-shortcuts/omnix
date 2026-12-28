using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-25 19:37):
// adjacent edges of the net1907d25 fixes plus streaming/timeout
// bounds. Mocked shapes only; no live provider proof.
public static class BughuntNet1937d25Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: "<dialect>-gateway/-proxy/-service/-platform"
        // spellings fell through to OpenAI.
        check(ProviderProtocol.ParseMode("anthropic-gateway") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-proxy") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-service") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-gateway") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("google-platform") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-service") ==
                  CustomApiMode.Gemini,
            "net1937d25 ParseMode: gateway/proxy/service/platform mapped");
        check(ProviderProtocol.ParseMode("openai-gateway") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("gateway") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("proxy") ==
                  CustomApiMode.OpenAi,
            "net1937d25 ParseMode: openai-gateway/gateway unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base:
        // OpenAI images/variations + fine_tuning/checkpoints,
        // Anthropic environments/vaults, Gemini generateVideos /
        // countMessageTokens verbs.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/images/variations",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/fine_tuning/checkpoints",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/environments",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/vaults",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:generateVideos",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:countMessageTokens",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta",
            "net1937d25 base: variations/environments/generateVideos stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/environments",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1/environments" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/images/variations",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/images/variations" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://proxy.example.com/team/v1",
                  CustomApiMode.OpenAi) ==
                  "https://proxy.example.com/team/v1",
            "net1937d25 base: wrong-mode/proxy unchanged (guard)");

        // G3: success/done, output-limit-exceeded, content-blocked
        // and gateway-error verdicts were unknown labels;
        // initializing/connecting placeholders were terminal.
        check(ProviderProtocol.NormalizeFinishReason("success") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("succeeded") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("done") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("finished") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("output_limit_exceeded") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("max_tokens_reached") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("token_limit_exceeded") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("content_blocked") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("disallowed_content") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("gateway_error") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("generation_error") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("inference_failed") ==
                  ProviderProtocol.FinishError,
            "net1937d25 finish: success/output-exceeded/blocked verdicts");
        check(ProviderProtocol.NormalizeFinishReason("initializing") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("connecting") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("awaiting") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("banana") ==
                  "banana",
            "net1937d25 finish: initializing placeholder/unknown (guard)");

        // G4: issue/alert wrappers, numeric http_status_code /
        // error_code keys, and rate-limit-hit / credit-limit /
        // capacity-unavailable / auth-expired type names.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"issue\":{\"code\":429}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"alert\":{\"code\":\"rate_limit_hit\"}}")) == 429 &&
              ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"issue\":{\"code\":429}}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"http_status_code\":503}}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"error_code\":402}}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"token_quota_exceeded\"}}")) ==
                  429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"credit_limit_reached\"}}")) ==
                  402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"capacity_unavailable\"}}")) ==
                  503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"auth_expired\"}}")) == 401 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"key_revoked\"}}")) == 401 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"account_banned\"}}")) == 403,
            "net1937d25 embedded: issue/alert/rate-limit-hit classified");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"issue\":{}}")) == null &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) == 429,
            "net1937d25 embedded: empty issue/clean unchanged (guard)");

        // G5: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("questions only") == AgentMode.Ask &&
              AgentModePolicy.Parse("answer questions only") ==
                  AgentMode.Ask &&
              AgentModePolicy.Parse("no actions") == AgentMode.Ask &&
              AgentModePolicy.Parse("do nothing") == AgentMode.Ask &&
              AgentModePolicy.Parse("only chat") == AgentMode.Ask &&
              AgentModePolicy.Parse("just chat") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط چت") == AgentMode.Ask &&
              AgentModePolicy.Parse("هیچ کاری انجام نده") ==
                  AgentMode.Ask &&
              AgentModePolicy.Parse("فقط توضیح بده") == AgentMode.Ask &&
              AgentModePolicy.Parse("دستکاری نکن") == AgentMode.Ask,
            "net1937d25 mode parse: questions-only/do-nothing/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("apply") == AgentMode.Plan,
            "net1937d25 mode parse: plan/full/apply unchanged (guard)");

        // G6: credential segment names mongodb/oracle/ftp/mail/
        // service passwords and key-like fw_/lin_api_/ntn_/vck_
        // segments leaked into destination labels.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/mongodb-password/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/oracle-password/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/ftp-password/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/mail-password/SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/service-password/SECRET5/v1")
                  .Contains("SECRET5") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/fw_SECRET6/v1")
                  .Contains("SECRET6") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/lin_api_SECRET7/v1")
                  .Contains("SECRET7") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/ntn_SECRET8/v1")
                  .Contains("SECRET8") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vck_SECRET9/v1")
                  .Contains("SECRET9"),
            "net1937d25 label: mongodb-password/fw_/lin_api_ masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/mongodb/v1")
                  .Contains("mongodb") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/service/v1")
                  .Contains("service") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/fw/v1")
                  .Contains("fw"),
            "net1937d25 label: benign segments unchanged (guard)");

        // G7: extra-header credential names fingerprint/
        // smartcard/certificate segments and confirmation-code/
        // invite-link/login-link/magic-code compounds rode along.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Fingerprint") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Smartcard") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Certificate") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Confirmation-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Invite-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Login-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Magic-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Signin-Code"),
            "net1937d25 header: fingerprint/confirmation-code blocked");
        check(ProviderProtocol.IsValidExtraHeaderName(
                  "X-Confirmation-Region") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Invite-Count") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Trace-Id"),
            "net1937d25 header: confirmation-region unchanged (guard)");

        // G8: merge synonyms device-local/no-sync/fa privacy,
        // ask-before-sharing, just-chat/questions-only Ask,
        // vision screenshots-off/fa, fa boolean loosened.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"device-local\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"no-sync\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"همگام‌سازی نکن\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"ask-before-sharing\"}"))
                  ["Privacy"]) == 2,
            "net1937d25 merge: device-local/no-sync/ask-sharing wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"just-chat\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"questions-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"screenshots-off\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"اسکرین‌شات نفرست\"}"))
                  ["VisionOverride"]) == 2 &&
              (bool)SettingsMerge.MergeSettings(
                  JObject.Parse("{\"ConfirmEveryWrite\":true}"),
                  JObject.Parse("{\"ConfirmEveryWrite\":\"درست\"}"),
                  JObject.Parse("{\"ConfirmEveryWrite\":false}"))
                  ["ConfirmEveryWrite"],
            "net1937d25 merge: just-chat Ask, vision off, fa bool");

        // G9: switch-provider advice variants the activity
        // guard missed (selected model must stay).
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Switch to a free model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Switch to another one") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a cheaper model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a faster model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a stronger model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a cheaper provider") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل ارزان‌تر استفاده کن") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل سریع‌تر استفاده کن"),
            "net1937d25 switch: cheaper/faster/switch-to-free caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Switch to Plan mode") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Faster response received"),
            "net1937d25 switch: plan-mode/waiting clean (guard)");

        // G10: streaming placeholder tool args ("undefined"/
        // "None"/"nil" from weak gateways) counted as a complete
        // call beside a nameless real-args half, dropping the
        // real arguments.
        {
            var halves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_1", Name = "omnix_tool",
                    Arguments = "undefined"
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
                "net1937d25 stream: undefined placeholder merges real args");
            var noneHalves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = "omnix_tool",
                    Arguments = "None"
                },
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = null,
                    Arguments = "{\"tool\":\"write\",\"args\":{}}"
                }
            };
            var mergedNone =
                ProviderProtocol.MergeUnlinkedToolHalves(noneHalves);
            check(mergedNone.Count == 1 &&
                  mergedNone[0].Arguments.Contains("\"write\""),
                "net1937d25 stream: None placeholder merges real args");
        }

        // G11: timeout/first-token bounds: NaN/Infinity deadline
        // inputs produced a NaN remaining (instant cancel or
        // never), and an HTML login page with a charset
        // parameter was not detected as HTML.
        check(ProviderProtocol.RoundDeadlineRemainingMs(
                  double.NaN, 0, 0, 60000) >= 1 &&
              !double.IsNaN(ProviderProtocol.RoundDeadlineRemainingMs(
                  double.NaN, 0, 0, 60000)) &&
              ProviderProtocol.RoundDeadlineRemainingMs(
                  60000, double.NaN, 0, 60000) >= 1 &&
              !double.IsNaN(ProviderProtocol.RoundDeadlineRemainingMs(
                  60000, double.NaN, 0, 60000)) &&
              ProviderProtocol.RoundDeadlineRemainingMs(
                  double.PositiveInfinity, 0, 0, 60000) == 60000 &&
              ProviderProtocol.RoundDeadlineRemainingMs(
                  60000, 1000, 0, double.NaN) >= 1 &&
              !double.IsNaN(ProviderProtocol.RoundDeadlineRemainingMs(
                  60000, 1000, 0, double.NaN)),
            "net1937d25 timeout: NaN/Infinity deadline bounded");
        check(ProviderProtocol.IsHtmlContentType(
                  "text/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "application/xhtml+xml; charset=utf-8") &&
              !ProviderProtocol.IsHtmlContentType(
                  "application/json; charset=utf-8") &&
              ProviderProtocol.RoundDeadlineRemainingMs(
                  60000, 1000, 5000, 90000) == 64000,
            "net1937d25 timeout: html charset/normal deadline (guard)");
    }
}
