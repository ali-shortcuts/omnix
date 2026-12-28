using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-25 17:07):
// adjacent edges of the net1637 fixes. Mocked shapes only;
// no live provider proof.
public static class BughuntNet1707d25Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: "<dialect>-compatible" gateway spellings and
        // bedrock-api/vertex-api fell through to OpenAI, sending
        // /chat/completions + Bearer to a Messages/Gemini shape.
        check(ProviderProtocol.ParseMode("anthropic-compatible") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-compatible") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-compatible") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("bedrock-api") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("vertex-api") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("anthropic-claude") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("bedrock-anthropic") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-google") ==
                  CustomApiMode.Gemini,
            "net1707d25 ParseMode: compatible/api/compound mapped");
        check(ProviderProtocol.ParseMode("openai-compatible") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("azure-openai") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("anything-else") ==
                  CustomApiMode.OpenAi,
            "net1707d25 ParseMode: openai/azure unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base:
        // OpenAI embeddings/moderations/images/audio, legacy
        // Anthropic /complete, Gemini rawPredict/generateAnswer.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/embeddings",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/moderations",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/images/generations",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/audio/transcriptions",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/complete",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/models/g-1:rawPredict",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/models/g-1:streamRawPredict",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:generateAnswer",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta",
            "net1707d25 base: embeddings/complete/rawPredict stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/embeddings",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/embeddings" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/chat/completions",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1",
            "net1707d25 base: wrong-mode/chat unchanged (guard)");

        // G3: raw special-token finish reasons (<|im_end|>,
        // <|eot_id|>, </s>), camelCase verdicts (maxTokens,
        // contentFilter) and max_length/context_limit were
        // unknown labels, not verdicts.
        check(ProviderProtocol.NormalizeFinishReason("<|im_end|>") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("<|endoftext|>") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("<|eot_id|>") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("<end_of_turn>") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("</s>") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("end_of_sentence") ==
                  ProviderProtocol.FinishStop,
            "net1707d25 finish: raw special-token stop verdicts");
        check(ProviderProtocol.NormalizeFinishReason("maxTokens") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("contentFilter") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("toolCalls") ==
                  ProviderProtocol.FinishToolCalls &&
              ProviderProtocol.NormalizeFinishReason("endTurn") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("max_length") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("context_limit") ==
                  ProviderProtocol.FinishLength,
            "net1707d25 finish: camelCase/max_length verdicts");
        check(ProviderProtocol.NormalizeFinishReason("unspecified") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("in_progress") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("banana") ==
                  "banana",
            "net1707d25 finish: placeholder/unknown unchanged (guard)");

        // G4: Azure PascalCase error codes (DeploymentNotFound,
        // InternalServerError, RateLimitReached), camelCase
        // rateLimitExceeded and Groq model_decommissioned /
        // tool_use_failed carried no classification.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"DeploymentNotFound\"}}")) ==
                  404 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"InternalServerError\"}}")) ==
                  500 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"RateLimitReached\"}}")) ==
                  429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"TooManyRequests\"}}")) ==
                  429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"InvalidApiKey\"}}")) ==
                  401 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"AuthenticationFailed\"}}")) ==
                  401 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"ContentFiltered\"}}")) ==
                  400 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"type\":\"rateLimitExceeded\"}}")) ==
                  429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"model_decommissioned\"}}")) ==
                  400 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"tool_use_failed\"}}")) ==
                  400,
            "net1707d25 embedded: azure pascal/groq classified");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"type\":\"success\"}}")) == null &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) ==
                  429,
            "net1707d25 embedded: success/known unchanged (guard)");

        // G5: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("don't modify") == AgentMode.Ask &&
              AgentModePolicy.Parse("do not modify") == AgentMode.Ask &&
              AgentModePolicy.Parse("never modify") == AgentMode.Ask &&
              AgentModePolicy.Parse("do not execute") == AgentMode.Ask &&
              AgentModePolicy.Parse("don't execute") == AgentMode.Ask &&
              AgentModePolicy.Parse("no execution") == AgentMode.Ask &&
              AgentModePolicy.Parse("do not touch") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط بخوان") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط مشاهده") == AgentMode.Ask &&
              AgentModePolicy.Parse("بدون اجرا") == AgentMode.Ask &&
              AgentModePolicy.Parse("تغییر نده") == AgentMode.Ask &&
              AgentModePolicy.Parse("ننویس") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط خواندن") == AgentMode.Ask,
            "net1707d25 mode parse: no-modify/no-execute/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("execute") == AgentMode.Plan,
            "net1707d25 mode parse: plan/full/execute unchanged (guard)");

        // G6: credential segment names mnemonic/seed-phrase/
        // access-code/auth-code/session-key/signing-secret and
        // key-like GOCSPX-/shpat_/sq0csp-/xoxa-/rk_test_/r8_/SG./
        // dapi segments leaked.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/mnemonic/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/seed-phrase/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/access-code/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/auth-code/SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/session-key/SECRET5/v1")
                  .Contains("SECRET5") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/signing-secret/SECRET6/v1")
                  .Contains("SECRET6") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/GOCSPX-SECRET7/v1")
                  .Contains("SECRET7") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/shpat_SECRET8/v1")
                  .Contains("SECRET8") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/sq0csp-SECRET9/v1")
                  .Contains("SECRET9") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/xox" + "a-SECRET10/v1")
                  .Contains("SECRET10") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/rk" + "_test_SECRET11/v1")
                  .Contains("SECRET11") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/r8_SECRET123456/v1")
                  .Contains("SECRET123456") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/SG.SECRET123456/v1")
                  .Contains("SECRET123456") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/dapiSECRET123456/v1")
                  .Contains("SECRET123456"),
            "net1707d25 label: mnemonic/access-code/GOCSPX masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/r8_model/v1")
                  .Contains("r8_model") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/dapiary/v1")
                  .Contains("dapiary") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/monkey/v1")
                  .Contains("monkey"),
            "net1707d25 label: benign segments unchanged (guard)");

        // G7: extra-header credential names passcode/totp/pin/
        // seed/csrf/session-id/access-code rode along as extras.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Passcode") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-TOTP") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Pin") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Seed") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-CSRF") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Session-Id") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Access-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName("access-code") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Verification-Code"),
            "net1707d25 header: passcode/pin/session-id blocked");
        check(ProviderProtocol.IsValidExtraHeaderName("X-Country-Code") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Status-Code") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Pineapple") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Seedling") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Trace-Id"),
            "net1707d25 header: country-code/pineapple unchanged (guard)");

        // G8: merge synonyms never-upload/ask-before-upload
        // privacy, no-write/fa agent mode, do-not-send/opt-out
        // vision loosened.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"never-upload\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"ask-before-upload\"}"))
                  ["Privacy"]) == 2,
            "net1707d25 merge: never/ask-before-upload privacy wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":0}"),
                  JObject.Parse("{\"AgentMode\":\"no-write\"}"),
                  JObject.Parse("{\"AgentMode\":2}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":0}"),
                  JObject.Parse("{\"AgentMode\":\"پرسش\"}"),
                  JObject.Parse("{\"AgentMode\":2}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"do-not-send\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"opt-out\"}"))
                  ["VisionOverride"]) == 2,
            "net1707d25 merge: no-write/fa Ask, vision do-not-send");
    }
}
