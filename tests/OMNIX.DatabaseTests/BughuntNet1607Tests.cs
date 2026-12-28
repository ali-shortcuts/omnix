using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-25 16:07):
// fresh hunt. Mocked shapes only; no live provider proof.
public static class BughuntNet1607Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: dialect spellings anthropic-api/claude-api/aws-claude
        // and gemini-api fell through to OpenAI /chat/completions.
        check(ProviderProtocol.ParseMode("anthropic-api") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-api") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("aws-claude") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("amazon-claude") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-api") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("google-gemini-api") ==
                  CustomApiMode.Gemini,
            "net1607 ParseMode: *-api/aws-claude dialects mapped");
        check(ProviderProtocol.ParseMode("azure-openai") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("openai") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("bedrock") ==
                  CustomApiMode.Anthropic,
            "net1607 ParseMode: azure/openai/bedrock unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base, so
        // ChatEndpoint appended after them (guaranteed 404):
        // Anthropic /messages/count_tokens, Gemini :countTokens /
        // :embedContent verbs.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/messages/count_tokens",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:countTokens",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:embedContent",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta",
            "net1607 base: count_tokens/countTokens/embedContent stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/messages",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/chat/completions",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1",
            "net1607 base: plain suffixes unchanged (guard)");

        // G3: finish verdicts DeepSeek insufficient_system_resource,
        // TGI eos_token, vLLM abort, and FINISH_REASON_* enum names
        // were unknown labels, not verdicts.
        check(ProviderProtocol.NormalizeFinishReason(
                  "insufficient_system_resource") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("eos_token") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("abort") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason(
                  "FINISH_REASON_STOP") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason(
                  "FINISH_REASON_MAX_TOKENS") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason(
                  "finish_reason_content_filter") ==
                  ProviderProtocol.FinishContentFilter,
            "net1607 finish: deepseek/tgi/vllm/enum-name verdicts");
        check(ProviderProtocol.NormalizeFinishReason("stop") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason(
                  "FINISH_REASON_UNSPECIFIED") == null,
            "net1607 finish: stop/unspecified unchanged (guard)");

        // G4: HTTP reason-phrase and capacity error types carried
        // no classification.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"type\":\"unauthorized\"}}")) == 401 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"type\":\"forbidden\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"type\":\"internal_server_error\"}}")) ==
                  500 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"type\":\"bad_gateway\"}}")) == 502 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"type\":\"model_unavailable\"}}")) ==
                  503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"type\":\"usage_limit_reached\"}}")) ==
                  429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"type\":\"ModelNotReadyException\"}}")) ==
                  503,
            "net1607 embedded: reason-phrase/capacity types classified");

        // G5: more Ask synonyms loosened to Plan (writes with
        // confirmation).
        check(AgentModePolicy.Parse("never edit") == AgentMode.Ask &&
              AgentModePolicy.Parse("no writing") == AgentMode.Ask &&
              AgentModePolicy.Parse("do not change") == AgentMode.Ask &&
              AgentModePolicy.Parse("don't change") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط پاسخ") == AgentMode.Ask &&
              AgentModePolicy.Parse("بدون تغییر") == AgentMode.Ask,
            "net1607 mode parse: never-edit/no-writing/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit,
            "net1607 mode parse: plan/full unchanged (guard)");

        // G6: credential segment names pwd/passphrase/master-key/
        // shared-secret/encryption-key/jwt and key-like ya29./
        // dop_v1_ segments leaked into destination labels.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/pwd/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/passphrase/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/master-key/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/shared-secret/SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/encryption-key/SECRET5/v1")
                  .Contains("SECRET5") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/jwt/SECRET6/v1")
                  .Contains("SECRET6") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/ya29" + ".SECRET7/v1")
                  .Contains("SECRET7") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/dop_v1_SECRET8/v1")
                  .Contains("SECRET8"),
            "net1607 label: pwd/passphrase/master/shared/jwt/ya29 masked");

        // G7: merge synonyms air-gapped privacy, chat agent mode,
        // blocked vision, ask-each-time privacy loosened.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"air-gapped\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"ask-each-time\"}"))
                  ["Privacy"]) == 2,
            "net1607 merge: air-gapped/ask-each-time privacy wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":0}"),
                  JObject.Parse("{\"AgentMode\":\"chat\"}"),
                  JObject.Parse("{\"AgentMode\":2}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"blocked\"}"))
                  ["VisionOverride"]) == 2,
            "net1607 merge: chat Ask, vision blocked");
    }
}
