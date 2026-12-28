using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-25 17:37):
// adjacent edges of the net1707d25 fixes. Mocked shapes only;
// no live provider proof.
public static class BughuntNet1737d25Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: "<dialect>-protocol/-format/-sdk" spellings and
        // claude-on-bedrock / gemini-on-vertex compounds fell
        // through to OpenAI (wrong endpoint + auth shape).
        check(ProviderProtocol.ParseMode("anthropic-protocol") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-format") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-format") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("bedrock-sdk") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-protocol") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-sdk") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("claude-on-bedrock") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("anthropic-on-bedrock") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-on-aws") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-on-vertex") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("google-cloud-vertex") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("aistudio-gemini") ==
                  CustomApiMode.Gemini,
            "net1737d25 ParseMode: protocol/format/sdk/on-* mapped");
        check(ProviderProtocol.ParseMode("openai-protocol") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("chat-completions") ==
                  CustomApiMode.OpenAi,
            "net1737d25 ParseMode: openai-protocol unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base:
        // OpenAI batches/fine_tuning/vector_stores/assistants/
        // threads, Anthropic batch-id, Gemini batchGenerate/
        // embedText verbs, /models/<id> resource (non-Gemini).
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/batches",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/fine_tuning/jobs",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/vector_stores",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/assistants",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/threads",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/messages/batches/batch_1",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:batchGenerateContent",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:embedText",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/models/gpt-x",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/models/claude-x",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1",
            "net1737d25 base: batches/assistants/models-id stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/batches",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/batches" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://proxy.example.com/team/v1",
                  CustomApiMode.OpenAi) ==
                  "https://proxy.example.com/team/v1",
            "net1737d25 base: wrong-mode/proxy unchanged (guard)");

        // G3: stop_token/end_of_text/natural_stop, output-limit
        // length, policy/safety-block filter, upstream/provider
        // error verdicts were unknown labels, not verdicts.
        check(ProviderProtocol.NormalizeFinishReason("stop_token") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("<|end_of_text|>") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("natural_stop") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason(
                  "generation_complete") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("max_context_length") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("context_exceeded") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("output_limit") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("policy_violation") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("safety_block") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("upstream_error") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("provider_error") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("stream_error") ==
                  ProviderProtocol.FinishError,
            "net1737d25 finish: stop-token/output-limit/upstream verdicts");
        check(ProviderProtocol.NormalizeFinishReason("streaming") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("generating") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("banana") ==
                  "banana",
            "net1737d25 finish: streaming placeholder/unknown (guard)");

        // G4: error_code/errorType/reason/statusCode key shapes
        // and BadRequest/ResourceNotFound/PayloadTooLarge/
        // UnprocessableEntity/Conflict type names unclassified.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"error_code\":\"rate_limit_exceeded\"}}")) ==
                  429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"errorType\":\"authentication_error\"}}")) ==
                  401 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"reason\":\"QUOTA_EXCEEDED\"}}")) ==
                  429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"statusCode\":503}}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"httpStatus\":402}}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"BadRequest\"}}")) == 400 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"ResourceNotFound\"}}")) == 404 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"PayloadTooLarge\"}}")) == 413 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"UnprocessableEntity\"}}")) == 422 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"Conflict\"}}")) == 409 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"NotImplemented\"}}")) == 501,
            "net1737d25 embedded: error_code/reason/bad-request classified");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"reason\":\"success\"}}")) == null &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) == 429,
            "net1737d25 embedded: success/known unchanged (guard)");

        // G5: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("never alter") == AgentMode.Ask &&
              AgentModePolicy.Parse("do not alter") == AgentMode.Ask &&
              AgentModePolicy.Parse("no alteration") == AgentMode.Ask &&
              AgentModePolicy.Parse("never run") == AgentMode.Ask &&
              AgentModePolicy.Parse("do not run") == AgentMode.Ask &&
              AgentModePolicy.Parse("observe only") == AgentMode.Ask &&
              AgentModePolicy.Parse("inspect only") == AgentMode.Ask &&
              AgentModePolicy.Parse("دست نزن") == AgentMode.Ask &&
              AgentModePolicy.Parse("اجرا نکن") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط جواب") == AgentMode.Ask &&
              AgentModePolicy.Parse("بدون دستکاری") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط نگاه کن") == AgentMode.Ask,
            "net1737d25 mode parse: no-alter/no-run/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("run") == AgentMode.Plan,
            "net1737d25 mode parse: plan/full/run unchanged (guard)");

        // G6: credential segment names recovery-phrase/
        // client-key/app-secret/master-password and key-like
        // nvapi-/csk-/pk_live_/doo_v1_/xoxe-/re_ segments leaked.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/recovery-phrase/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/client-key/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/app-secret/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/master-password/SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/consumer-secret/SECRET5/v1")
                  .Contains("SECRET5") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/nvapi-SECRET6/v1")
                  .Contains("SECRET6") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/csk-SECRET7/v1")
                  .Contains("SECRET7") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/pk" + "_live_SECRET8/v1")
                  .Contains("SECRET8") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/doo_v1_SECRET9/v1")
                  .Contains("SECRET9") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/xoxe-SECRET10/v1")
                  .Contains("SECRET10") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/re_SECRET123456/v1")
                  .Contains("SECRET123456"),
            "net1737d25 label: recovery-phrase/nvapi/csk masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/re_model/v1")
                  .Contains("re_model") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/nvapiary/v1")
                  .Contains("nvapiary") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/monkey/v1")
                  .Contains("monkey"),
            "net1737d25 label: benign segments unchanged (guard)");

        // G7: extra-header credential names passkey/wallet/
        // biometric and login/reset/invite/magic-link code
        // compounds rode along as extras.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Passkey") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Wallet") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Biometric") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Login-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Reset-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Invite-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Magic-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName("login-code"),
            "net1737d25 header: passkey/wallet/login-code blocked");
        check(ProviderProtocol.IsValidExtraHeaderName("X-Country-Code") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Login-Page") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Magic-Number") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Trace-Id"),
            "net1737d25 header: country-code/login-page unchanged (guard)");

        // G8: merge synonyms local-first/no-egress privacy,
        // ask-before-cloud, observe-only/fa Ask, vision
        // never-share/local-only loosened.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"local-first\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"no-egress\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"ask-before-cloud\"}"))
                  ["Privacy"]) == 2,
            "net1737d25 merge: local-first/no-egress/ask-cloud wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":0}"),
                  JObject.Parse("{\"AgentMode\":\"observe-only\"}"),
                  JObject.Parse("{\"AgentMode\":2}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":0}"),
                  JObject.Parse("{\"AgentMode\":\"دست نزن\"}"),
                  JObject.Parse("{\"AgentMode\":2}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"never-share\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"local-only\"}"))
                  ["VisionOverride"]) == 2,
            "net1737d25 merge: observe/fa Ask, vision never-share");

        // G9: switch-provider advice variants the activity
        // guard missed (selected model must stay).
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a different model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a different provider") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Please change provider") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Change model and retry") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Switching provider may help") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل را عوض کن") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "ارائه‌دهنده را تغییر بده"),
            "net1737d25 switch: different/change/fa advice caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "The selected model stays"),
            "net1737d25 switch: waiting/selected clean (guard)");
    }
}
