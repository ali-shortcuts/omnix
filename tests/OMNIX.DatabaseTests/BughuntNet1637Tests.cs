using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-25 16:37):
// adjacent edges of the net1607 fixes. Mocked shapes only;
// no live provider proof.
public static class BughuntNet1637Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: compound dialect spellings anthropic-messages-api /
        // claude-messages-api / vertex-ai-gemini /
        // aws-bedrock-claude fell through to OpenAI.
        check(ProviderProtocol.ParseMode("anthropic-messages-api") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-messages-api") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("aws-bedrock-claude") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("vertex-ai-gemini") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("gemini-vertex-ai") ==
                  CustomApiMode.Gemini,
            "net1637 ParseMode: compound dialect spellings mapped");
        check(ProviderProtocol.ParseMode("openai-compatible") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("anthropic") ==
                  CustomApiMode.Anthropic,
            "net1637 ParseMode: openai/anthropic unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base:
        // OpenAI /responses and legacy /completions, Anthropic
        // /messages/batches, Gemini :predict verb.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/responses",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/completions",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/messages/batches",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:predict",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta",
            "net1637 base: responses/completions/batches/predict stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/chat/completions",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/responses",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/responses",
            "net1637 base: chat suffix/wrong-mode unchanged (guard)");

        // G3: Bedrock malformed_model_output/malformed_tool_use
        // and template end markers end_of_turn/im_end were
        // unknown labels, not verdicts.
        check(ProviderProtocol.NormalizeFinishReason(
                  "malformed_model_output") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason(
                  "malformed_tool_use") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("end_of_turn") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("im_end") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("max_new_tokens") ==
                  ProviderProtocol.FinishLength,
            "net1637 finish: bedrock malformed/template-end verdicts");
        check(ProviderProtocol.NormalizeFinishReason("stop") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("unspecified") ==
                  null,
            "net1637 finish: stop/unspecified unchanged (guard)");

        // G4: OpenAI rate_limit_exceeded, AWS InternalServer/
        // ResourceNotFound/Conflict/ServiceQuotaExceeded/
        // ModelError exceptions and Google CANCELLED carried
        // no classification.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) ==
                  429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"type\":\"InternalServerException\"}}")) ==
                  500 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"type\":\"ResourceNotFoundException\"}}")) ==
                  404 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"type\":\"ConflictException\"}}")) ==
                  409 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"type\":\"ServiceQuotaExceededException\"}}")) ==
                  429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"type\":\"ModelErrorException\"}}")) ==
                  500 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"status\":\"CANCELLED\"}}")) == 499,
            "net1637 embedded: openai/aws/google-cancelled classified");

        // G5: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("do not write") == AgentMode.Ask &&
              AgentModePolicy.Parse("don't write") == AgentMode.Ask &&
              AgentModePolicy.Parse("never write") == AgentMode.Ask &&
              AgentModePolicy.Parse("no modifications") ==
                  AgentMode.Ask &&
              AgentModePolicy.Parse("read-only mode") == AgentMode.Ask &&
              AgentModePolicy.Parse("chat-only mode") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط توضیح") == AgentMode.Ask &&
              AgentModePolicy.Parse("بدون نوشتن") == AgentMode.Ask,
            "net1637 mode parse: no-write/read-only-mode/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit,
            "net1637 mode parse: plan/full unchanged (guard)");

        // G6: credential segment names passcode/totp/recovery-key/
        // backup-code/verification-code/security-key and key-like
        // npm_/whsec_/rk_live_/xapp-/pypi- segments leaked.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/passcode/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/totp/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/recovery-key/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/backup-code/SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/verification-code/SECRET5/v1")
                  .Contains("SECRET5") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/security-key/SECRET6/v1")
                  .Contains("SECRET6") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/npm" + "_SECRET7/v1")
                  .Contains("SECRET7") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/whsec" + "_SECRET8/v1")
                  .Contains("SECRET8") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/rk" + "_live_SECRET9/v1")
                  .Contains("SECRET9") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/xapp" + "-SECRET10/v1")
                  .Contains("SECRET10") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/pypi-SECRET11/v1")
                  .Contains("SECRET11"),
            "net1637 label: passcode/totp/recovery/npm/whsec masked");

        // G7: extra-header credential segment names signature/
        // jwt/otp/pwd/passphrase/bearer rode along as extras.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Signature") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-JWT") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-OTP") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Pwd") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Passphrase") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Bearer"),
            "net1637 header: signature/jwt/otp/pwd segments blocked");
        check(ProviderProtocol.IsValidExtraHeaderName("X-Author") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Monkey") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Trace-Id"),
            "net1637 header: author/monkey/trace unchanged (guard)");

        // G8: merge synonyms never-send/confirm-first privacy,
        // never-edit/read-only-mode agent mode, forbidden vision
        // loosened.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"never-send\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"confirm-first\"}"))
                  ["Privacy"]) == 2,
            "net1637 merge: never-send/confirm-first privacy wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":0}"),
                  JObject.Parse("{\"AgentMode\":\"never-edit\"}"),
                  JObject.Parse("{\"AgentMode\":2}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":0}"),
                  JObject.Parse("{\"AgentMode\":\"read-only-mode\"}"),
                  JObject.Parse("{\"AgentMode\":2}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"forbidden\"}"))
                  ["VisionOverride"]) == 2,
            "net1637 merge: never-edit/read-only Ask, vision forbidden");
    }
}
