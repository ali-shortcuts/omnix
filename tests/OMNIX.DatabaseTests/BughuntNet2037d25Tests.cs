using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-25 20:37):
// adjacent edges of the net2007d25 fixes plus deadline bounds.
// Mocked shapes only; no live provider proof.
public static class BughuntNet2037d25Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: "<dialect>-relay/-mirror/-edge/-hub" spellings
        // fell through to OpenAI.
        check(ProviderProtocol.ParseMode("anthropic-relay") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-mirror") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-edge") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-hub") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-relay") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("google-mirror") ==
                  CustomApiMode.Gemini,
            "net2037d25 ParseMode: relay/mirror/edge/hub mapped");
        check(ProviderProtocol.ParseMode("openai-relay") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("relay") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("hub") ==
                  CustomApiMode.OpenAi,
            "net2037d25 ParseMode: openai-relay/relay unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base:
        // OpenAI responses/compact + realtime/calls +
        // realtime/transcription_sessions, Anthropic batch
        // cancel, Gemini streamGenerateText / generateSpeech.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/responses/compact",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/realtime/calls",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/realtime/transcription_sessions",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/messages/batches/batch_1/cancel",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:streamGenerateText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:generateSpeech",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta",
            "net2037d25 base: compact/calls/batch-cancel stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/responses/compact",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/responses/compact" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/messages/batches/batch_1/cancel",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1/messages/batches/batch_1/cancel" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://proxy.example.com/team/v1",
                  CustomApiMode.OpenAi) ==
                  "https://proxy.example.com/team/v1",
            "net2037d25 base: wrong-mode/proxy unchanged (guard)");

        // G3: reply/message-complete, output/response-capped,
        // abuse/copyright-blocked and gateway-unavailable/
        // service-down verdicts were unknown labels; loading/
        // drafting/composing/searching placeholders terminal.
        check(ProviderProtocol.NormalizeFinishReason("reply_complete") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("message_complete") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("output_capped") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("response_capped") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("abuse_blocked") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("copyright_blocked") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("gateway_unavailable") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("service_down") ==
                  ProviderProtocol.FinishError,
            "net2037d25 finish: reply-complete/capped/blocked verdicts");
        check(ProviderProtocol.NormalizeFinishReason("loading") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("drafting") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("composing") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("searching") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("banana") ==
                  "banana",
            "net2037d25 finish: loading placeholder/unknown (guard)");

        // G4: degradation/maintenance wrappers, failure_type/
        // error_status_code keys, and weekly-limit, credits-
        // depleted/plan-required, resource-unavailable types.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"degradation\":{\"code\":503}}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"maintenance\":{\"code\":\"weekly_limit_exceeded\"}}")) == 429 &&
              ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"degradation\":{\"code\":503}}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"failure_type\":\"credits_depleted\"}}")) ==
                  402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"plan_required\"}}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"resource_unavailable\"}}")) ==
                  503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"error_status_code\":429}}")) == 429,
            "net2037d25 embedded: degradation/weekly-limit classified");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"degradation\":{}}")) == null &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) == 429,
            "net2037d25 embedded: empty degradation/clean (guard)");

        // G5: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("only answer") == AgentMode.Ask &&
              AgentModePolicy.Parse("just respond") == AgentMode.Ask &&
              AgentModePolicy.Parse("respond only") == AgentMode.Ask &&
              AgentModePolicy.Parse("no interference") == AgentMode.Ask &&
              AgentModePolicy.Parse("دخالت نکن") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط راهنمایی") == AgentMode.Ask &&
              AgentModePolicy.Parse("هیچ تغییری ایجاد نکن") ==
                  AgentMode.Ask,
            "net2037d25 mode parse: only-answer/respond/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("apply") == AgentMode.Plan,
            "net2037d25 mode parse: plan/full/apply unchanged (guard)");

        // G6: credential segment names github/bitbucket/docker/
        // kubernetes passwords and key-like sb_secret_/glrt-/
        // gldt-/EAA segments leaked into destination labels.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/github-password/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/bitbucket-password/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/docker-password/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/kubernetes-password/SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/sb_secret_SECRET5/v1")
                  .Contains("SECRET5") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/glrt-SECRET6/v1")
                  .Contains("SECRET6") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/gldt-SECRET7/v1")
                  .Contains("SECRET7") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/EAASECRET8XYZ12/v1")
                  .Contains("SECRET8"),
            "net2037d25 label: github-password/sb_secret_ masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/github/v1")
                  .Contains("github") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/docker/v1")
                  .Contains("docker") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/team/v1")
                  .Contains("team"),
            "net2037d25 label: benign segments unchanged (guard)");

        // G7: extra-header credential names iris/faceid/
        // palmprint segments and verify-link/signin-link/
        // signup-code/onboarding-code compounds rode along.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Iris") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Faceid") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Palmprint") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Verify-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Signin-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Signup-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Onboarding-Code"),
            "net2037d25 header: iris/verify-link blocked");
        check(ProviderProtocol.IsValidExtraHeaderName(
                  "X-Verify-Region") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Signup-Region") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Trace-Id"),
            "net2037d25 header: verify-region unchanged (guard)");

        // G8: merge synonyms cloud-sync-off/sync-off/fa privacy,
        // approve-before-sync, only-answer Ask, vision
        // capture-off/fa loosened.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"cloud-sync-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"sync-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"ابر خاموش\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"approve-before-sync\"}"))
                  ["Privacy"]) == 2,
            "net2037d25 merge: cloud-sync-off/approve-sync wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"only-answer\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"just-respond\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"capture-off\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"عکس نفرستید\"}"))
                  ["VisionOverride"]) == 2,
            "net2037d25 merge: only-answer Ask, vision capture-off");

        // G9: switch-provider advice variants the activity
        // guard missed (selected model must stay).
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a newer model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try an upgraded model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a flagship model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a paid model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل جدیدتر استفاده کن") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل پیشرفته‌تر استفاده کن"),
            "net2037d25 switch: newer/upgraded/paid-model caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Switch to Plan mode") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Newer response received"),
            "net2037d25 switch: plan-mode/waiting clean (guard)");

        // G10: streaming placeholder tool args (JSON string
        // "null" / "true" from weak gateways) counted as a
        // complete call beside a nameless real-args half,
        // dropping the real arguments.
        {
            var halves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_1", Name = "omnix_tool",
                    Arguments = "\"null\""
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
                "net2037d25 stream: quoted-null placeholder merges args");
            var trueHalves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = "omnix_tool",
                    Arguments = "true"
                },
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = null,
                    Arguments = "{\"tool\":\"write\",\"args\":{}}"
                }
            };
            var mergedTrue =
                ProviderProtocol.MergeUnlinkedToolHalves(trueHalves);
            check(mergedTrue.Count == 1 &&
                  mergedTrue[0].Arguments.Contains("\"write\""),
                "net2037d25 stream: true placeholder merges real args");
        }

        // G11: deadline bounds: +Infinity budget beside a
        // +Infinity task bound (or huge finite values) gave an
        // unbounded/overflowing remaining that crashes
        // CancelAfter(TimeSpan.FromMilliseconds(...)). A
        // single-quoted HTML media type was missed.
        check(!double.IsInfinity(ProviderProtocol.RoundDeadlineRemainingMs(
                  double.PositiveInfinity, 1000, 0,
                  double.PositiveInfinity)) &&
              ProviderProtocol.RoundDeadlineRemainingMs(
                  double.PositiveInfinity, 1000, 0,
                  double.PositiveInfinity) >= 1 &&
              ProviderProtocol.RoundDeadlineRemainingMs(
                  double.PositiveInfinity, 1000, 0,
                  double.PositiveInfinity) <= 600000 &&
              ProviderProtocol.RoundDeadlineRemainingMs(
                  1e18, 0, 0, 1e18) <= 600000,
            "net2037d25 timeout: unbounded deadline capped");
        check(ProviderProtocol.IsHtmlContentType(
                  "'text/html'; charset=utf-8") &&
              !ProviderProtocol.IsHtmlContentType(
                  "'application/json'; charset=utf-8") &&
              ProviderProtocol.RoundDeadlineRemainingMs(
                  60000, 1000, 5000, 90000) == 64000,
            "net2037d25 timeout: single-quoted html/normal (guard)");
    }
}
