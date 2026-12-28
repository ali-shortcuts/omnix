using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-25 18:07):
// adjacent edges of the net1737d25 fixes. Mocked shapes only;
// no live provider proof.
public static class BughuntNet1807d25Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: "<dialect>-native/-direct/-wire" spellings and
        // Claude-on-Vertex compounds fell through to OpenAI
        // (wrong endpoint + auth shape for a Messages endpoint).
        check(ProviderProtocol.ParseMode("anthropic-native") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-native") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-native") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("anthropic-direct") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-native") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-native") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("gemini-direct") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("claude-on-vertex") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("vertex-claude") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-vertex") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("anthropic-on-vertex") ==
                  CustomApiMode.Anthropic,
            "net1807d25 ParseMode: native/direct/claude-vertex mapped");
        check(ProviderProtocol.ParseMode("openai-native") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("native") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("gemini-on-vertex") ==
                  CustomApiMode.Gemini,
            "net1807d25 ParseMode: openai-native/native unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base:
        // OpenAI realtime/videos/evals/uploads/conversations,
        // Anthropic files/skills, Gemini predictLongRunning /
        // asyncBatchGenerateContent / batchEmbedContent verbs.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/realtime",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/videos",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/evals",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/uploads",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/conversations",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/files",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/skills",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:predictLongRunning",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:asyncBatchGenerateContent",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:batchEmbedContent",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta",
            "net1807d25 base: realtime/videos/files/predictLongRunning stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/realtime",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/realtime" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/skills",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1/skills" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://proxy.example.com/team/v1",
                  CustomApiMode.OpenAi) ==
                  "https://proxy.example.com/team/v1",
            "net1807d25 base: wrong-mode/proxy unchanged (guard)");

        // G3: turn/response-complete stop, token-budget length,
        // moderation/unsafe filter, inference-failure error
        // verdicts were unknown labels, not verdicts.
        check(ProviderProtocol.NormalizeFinishReason("turn_complete") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("response_complete") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("generation_finished") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("end_of_sequence") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason(
                  "token_budget_exceeded") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason(
                  "context_window_exceeded") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("max_generation_tokens") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("moderation") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("unsafe_content") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("policy_block") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("inference_error") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("generation_failed") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("model_failure") ==
                  ProviderProtocol.FinishError,
            "net1807d25 finish: turn-complete/token-budget/inference verdicts");
        check(ProviderProtocol.NormalizeFinishReason("processing") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("queued") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("banana") ==
                  "banana",
            "net1807d25 finish: processing placeholder/unknown (guard)");

        // G4: fault/exception wrapper shapes, error-status /
        // httpStatusCode keys, and concurrency/account/capacity/
        // token-expired type names unclassified.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"fault\":{\"code\":429}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"exception\":{\"code\":\"rate_limit_exceeded\"}}")) ==
                  429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"error-status\":503}}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"httpStatusCode\":402}}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"concurrency_limit_exceeded\"}}")) ==
                  429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"account_suspended\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"account_disabled\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"server_busy\"}}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"capacity_exceeded\"}}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"upstream_timeout\"}}")) == 504 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"token_expired\"}}")) == 401 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"invalid_token\"}}")) == 401,
            "net1807d25 embedded: fault/exception/concurrency classified");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"fault\":{}}")) == null &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) == 429,
            "net1807d25 embedded: empty fault/known unchanged (guard)");

        // G5: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("hands off") == AgentMode.Ask &&
              AgentModePolicy.Parse("hands-off") == AgentMode.Ask &&
              AgentModePolicy.Parse("no action") == AgentMode.Ask &&
              AgentModePolicy.Parse("take no action") == AgentMode.Ask &&
              AgentModePolicy.Parse("do not apply") == AgentMode.Ask &&
              AgentModePolicy.Parse("never apply") == AgentMode.Ask &&
              AgentModePolicy.Parse("no touching") == AgentMode.Ask &&
              AgentModePolicy.Parse("هیچ کاری نکن") == AgentMode.Ask &&
              AgentModePolicy.Parse("کاری انجام نده") == AgentMode.Ask &&
              AgentModePolicy.Parse("دست نزنید") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط ببین") == AgentMode.Ask &&
              AgentModePolicy.Parse("بدون انجام کار") == AgentMode.Ask,
            "net1807d25 mode parse: hands-off/no-action/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("apply") == AgentMode.Plan,
            "net1807d25 mode parse: plan/full/apply unchanged (guard)");

        // G6: credential segment names db/ssh/vault/wifi
        // passwords and key-like ghu_/ghs_/ghr_/dckr_pat_/sbp_
        // segments leaked into destination labels.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/db-password/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/ssh-key/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vault-token/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/wifi-password/SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/database-password/SECRET5/v1")
                  .Contains("SECRET5") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/ghu" + "_SECRET6/v1")
                  .Contains("SECRET6") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/ghs" + "_SECRET7/v1")
                  .Contains("SECRET7") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/ghr" + "_SECRET8/v1")
                  .Contains("SECRET8") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/dckr_pat_SECRET9/v1")
                  .Contains("SECRET9") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/sbp_SECRET10/v1")
                  .Contains("SECRET10"),
            "net1807d25 label: db-password/ssh-key/ghu masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/ghurab/v1")
                  .Contains("ghurab") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/database/v1")
                  .Contains("database") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/monkey/v1")
                  .Contains("monkey"),
            "net1807d25 label: benign segments unchanged (guard)");

        // G7: extra-header credential names session/oauth/
        // saml/oidc segments and recovery/auth/one-time/
        // security code compounds rode along as extras.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Session") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-OAuth") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-SAML-Assertion") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-OIDC") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Recovery-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Auth-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-One-Time-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Security-Code"),
            "net1807d25 header: session/oauth/recovery-code blocked");
        check(ProviderProtocol.IsValidExtraHeaderName("X-Region-Code") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Language-Code") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Trace-Id"),
            "net1807d25 header: region/language-code unchanged (guard)");

        // G8: merge synonyms never-leave-device/fa privacy,
        // approve-before-sending, hands-off/fa Ask, vision
        // no-screenshots, fa boolean loosened.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"never-leave-device\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"فقط محلی\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"بدون اینترنت\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"approve-before-sending\"}"))
                  ["Privacy"]) == 2,
            "net1807d25 merge: never-leave/fa/approve-before wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"hands-off\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"no-screenshots\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"تصویر نفرست\"}"))
                  ["VisionOverride"]) == 2 &&
              SettingsMerge.MergeSettings(
                  JObject.Parse("{\"ConfirmEveryWrite\":true}"),
                  JObject.Parse("{\"ConfirmEveryWrite\":\"بله\"}"),
                  JObject.Parse("{\"ConfirmEveryWrite\":false}"))
                  ["ConfirmEveryWrite"].Type == JTokenType.Boolean &&
              (bool)SettingsMerge.MergeSettings(
                  JObject.Parse("{\"ConfirmEveryWrite\":true}"),
                  JObject.Parse("{\"ConfirmEveryWrite\":\"بله\"}"),
                  JObject.Parse("{\"ConfirmEveryWrite\":false}"))
                  ["ConfirmEveryWrite"],
            "net1807d25 merge: hands-off Ask, vision no-screenshots, fa bool");

        // G9: switch-provider advice variants the activity
        // guard missed (selected model must stay).
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Select another model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Pick another provider") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a fallback provider") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try an alternative model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use the other provider") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل عوض کن") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل را تغییر بده") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "یک مدل دیگر انتخاب کن"),
            "net1807d25 switch: select/fallback/fa advice caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Retrying the selected model"),
            "net1807d25 switch: waiting/selected clean (guard)");
    }
}
