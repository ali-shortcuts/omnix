using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-25 19:07):
// adjacent edges of the net1807d25 fixes. Mocked shapes only;
// no live provider proof.
public static class BughuntNet1907d25Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: "<dialect>-wire/-endpoint" spellings and reversed
        // Vertex compounds fell through to OpenAI.
        check(ProviderProtocol.ParseMode("anthropic-wire") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-wire") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-endpoint") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("anthropic-endpoint") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-wire") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("gemini-endpoint") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-anthropic") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("anthropic-vertex") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("vertex-google") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("aws-anthropic") ==
                  CustomApiMode.Anthropic,
            "net1907d25 ParseMode: wire/endpoint/vertex-reversed mapped");
        check(ProviderProtocol.ParseMode("openai-wire") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("wire") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("endpoint") ==
                  CustomApiMode.OpenAi,
            "net1907d25 ParseMode: openai-wire/wire unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base:
        // OpenAI containers/chatkit, Anthropic agents/sessions,
        // Gemini bidiGenerateContent/fetchPredictOperation verbs.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/containers",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/chatkit",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/agents",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/sessions",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:bidiGenerateContent",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:fetchPredictOperation",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta",
            "net1907d25 base: containers/agents/bidi stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/containers",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/containers" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/agents",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1/agents" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://proxy.example.com/team/v1",
                  CustomApiMode.OpenAi) ==
                  "https://proxy.example.com/team/v1",
            "net1907d25 base: wrong-mode/proxy unchanged (guard)");

        // G3: normal-stop, output-token-limit, harmful-content
        // and upstream-failure verdicts were unknown labels.
        check(ProviderProtocol.NormalizeFinishReason("normal_stop") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("natural_completion") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("sequence_complete") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("output_token_limit") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("response_truncated") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("harmful_content") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("policy_filtered") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("safety_violation") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("upstream_failure") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("provider_failure") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("request_failed") ==
                  ProviderProtocol.FinishError,
            "net1907d25 finish: normal-stop/output-limit/harmful verdicts");
        check(ProviderProtocol.NormalizeFinishReason("waiting") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("started") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("banana") ==
                  "banana",
            "net1907d25 finish: waiting placeholder/unknown (guard)");

        // G4: RFC7807 problem / failure wrappers, numeric
        // http_code/response_code/errorCode keys, and quota/
        // spending/over-capacity/credentials type names.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"problem\":{\"code\":429}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"failure\":{\"code\":\"rate_limit_exceeded\"}}")) ==
                  429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"http_code\":503}}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"response_code\":502}}")) == 502 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"errorCode\":401}}")) == 401 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"quota_limit_exceeded\"}}")) ==
                  429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"spending_limit_reached\"}}")) ==
                  402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"over_capacity\"}}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"invalid_credentials\"}}")) ==
                  401 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"api_key_expired\"}}")) == 401 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"organization_suspended\"}}")) ==
                  403,
            "net1907d25 embedded: problem/failure/quota-limit classified");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"problem\":{}}")) == null &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) == 429,
            "net1907d25 embedded: empty problem/known unchanged (guard)");

        // G5: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("just look") == AgentMode.Ask &&
              AgentModePolicy.Parse("just answer") == AgentMode.Ask &&
              AgentModePolicy.Parse("just explain") == AgentMode.Ask &&
              AgentModePolicy.Parse("no tools") == AgentMode.Ask &&
              AgentModePolicy.Parse("no tool use") == AgentMode.Ask &&
              AgentModePolicy.Parse("look but do not touch") ==
                  AgentMode.Ask &&
              AgentModePolicy.Parse("فقط جواب بده") == AgentMode.Ask &&
              AgentModePolicy.Parse("هیچ تغییری نده") == AgentMode.Ask &&
              AgentModePolicy.Parse("بدون دست زدن") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط نگاه") == AgentMode.Ask,
            "net1907d25 mode parse: just-look/no-tools/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("apply") == AgentMode.Plan,
            "net1907d25 mode parse: plan/full/apply unchanged (guard)");

        // G6: credential segment names redis/mysql/postgres/
        // ldap/vpn/proxy passwords and key-like tvly-/jina_/
        // LTAI/AKID segments leaked into destination labels.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/redis-password/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/mysql-password/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/postgres-password/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/ldap-password/SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/vpn-password/SECRET5/v1")
                  .Contains("SECRET5") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/proxy-password/SECRET6/v1")
                  .Contains("SECRET6") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/tvly-SECRET7/v1")
                  .Contains("SECRET7") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/jina_SECRET8/v1")
                  .Contains("SECRET8") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/LTAI1234567890SECRET/v1")
                  .Contains("SECRET") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/AKID1234567890SECRET/v1")
                  .Contains("SECRET"),
            "net1907d25 label: redis-password/tvly/LTAI masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/redis/v1")
                  .Contains("redis") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/proxy/v1")
                  .Contains("proxy") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/ltaif/v1")
                  .Contains("ltaif"),
            "net1907d25 label: benign segments unchanged (guard)");

        // G7: extra-header credential names sso/mfa/webauthn/
        // kerberos segments and sms/email/reset-link/
        // pairing/activation code compounds rode along.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-SSO") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-MFA") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-WebAuthn") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Kerberos") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Sms-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Email-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Reset-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Pairing-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Activation-Code"),
            "net1907d25 header: sso/mfa/sms-code blocked");
        check(ProviderProtocol.IsValidExtraHeaderName("X-Sms-Region") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Email-Address") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Trace-Id"),
            "net1907d25 header: sms-region/email-address unchanged (guard)");

        // G8: merge synonyms device-local/fa privacy,
        // confirm-before-sharing, just-look/no-tools Ask,
        // vision no-images/fa, fa boolean loosened.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"keep-on-device\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"بدون ابر\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"روی دستگاه\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"confirm-before-sharing\"}"))
                  ["Privacy"]) == 2,
            "net1907d25 merge: keep-on-device/fa/confirm-sharing wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"just-look\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"no-tools\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"no-images\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"عکس نفرست\"}"))
                  ["VisionOverride"]) == 2 &&
              SettingsMerge.MergeSettings(
                  JObject.Parse("{\"ConfirmEveryWrite\":true}"),
                  JObject.Parse("{\"ConfirmEveryWrite\":\"آری\"}"),
                  JObject.Parse("{\"ConfirmEveryWrite\":false}"))
                  ["ConfirmEveryWrite"].Type == JTokenType.Boolean &&
              (bool)SettingsMerge.MergeSettings(
                  JObject.Parse("{\"ConfirmEveryWrite\":true}"),
                  JObject.Parse("{\"ConfirmEveryWrite\":\"آری\"}"),
                  JObject.Parse("{\"ConfirmEveryWrite\":false}"))
                  ["ConfirmEveryWrite"],
            "net1907d25 merge: just-look Ask, vision no-images, fa bool");

        // G9: switch-provider advice variants the activity
        // guard missed (selected model must stay).
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a backup model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try the backup provider") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a secondary model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try an alternate provider") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Swap model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Swap provider") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل پشتیبان استفاده کن") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل را جایگزین کن"),
            "net1907d25 switch: backup/secondary/swap/fa advice caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Backup completed") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Retrying the selected model"),
            "net1907d25 switch: waiting/backup-done clean (guard)");
    }
}
