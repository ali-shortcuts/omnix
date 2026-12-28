using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-25 14:37):
// backlog (Bedrock ParseMode, detail-object embedded error,
// pure scalar array marker) + fresh hunt. Mocked shapes only.
public static class BughuntNet1437Tests
{
    private static List<string> Sse(string text)
    {
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(text)))
            return SseLineReader.ReadDataLines(stream,
                CancellationToken.None).ToList();
    }

    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1 backlog: Bedrock (Claude on AWS, Anthropic Messages
        // shape) fell through to OpenAI /chat/completions.
        check(ProviderProtocol.ParseMode("bedrock") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("aws-bedrock") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("amazon-bedrock") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("bedrock-claude") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("ClaudeBedrock") ==
                  CustomApiMode.Anthropic,
            "net1437 ParseMode: Bedrock mapped to Anthropic");
        check(ProviderProtocol.ParseMode("azure-openai") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("vertex") ==
                  CustomApiMode.Gemini,
            "net1437 ParseMode: azure/vertex unchanged (guard)");

        // G2 backlog: detail-object embedded errors (FastAPI /
        // gateway shape) carried no verdict or classification.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"detail\":{\"code\":429,\"message\":\"slow\"}}")) ==
                  429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"detail\":{\"type\":\"payment_required\"}}")) ==
                  402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"detail\":{\"status\":503}}}")) == 503 &&
              ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"detail\":{\"code\":429}}")),
            "net1437 embedded: detail-object errors classified");
        check(!ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"detail\":\"ok\",\"choices\":[{\"delta\":{}}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"detail\":{\"note\":\"hi\"}}")) == null,
            "net1437 embedded: benign detail not an error (guard)");

        // G3 backlog: a malformed pure-scalar array yielded its
        // raw text instead of the [] malformed marker mixed
        // arrays get, so the verdict depended on element type.
        check(Sse("[1 2]\n").Contains("[]") &&
              Sse("[1,,2]\n").Contains("[]") &&
              Sse("[,1]\n").Contains("[]") &&
              Sse("[1,]\n").Contains("[]") &&
              Sse("[true false]\n").Contains("[]"),
            "net1437 sse array: malformed pure scalar marker");
        check(Sse("[1 2").Contains("[]") &&
              Sse("[\"a\" \"b\"]\n").Contains("[]"),
            "net1437 sse array: scalar EOF/string adjacency marker");
        var cleanScalar = Sse("[1,2]\n");
        check(cleanScalar.Count == 1 &&
              cleanScalar[0] == "[1,2]",
            "net1437 sse array: clean scalar raw kept (guard)");

        // G4 fresh: Bedrock stopReason verdicts guardrail /
        // content_filtered were unknown labels, not filter.
        check(ProviderProtocol.NormalizeFinishReason(
                  "guardrail_intervened") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason(
                  "content_filtered") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("max_token") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason(
                  "safety_blocked") ==
                  ProviderProtocol.FinishContentFilter,
            "net1437 finish: guardrail/content_filtered/max_token");

        // G5 fresh: Bedrock/AWS exception type names lost
        // their 429/403/504/503 classification.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"type\":\"ThrottlingException\"}}")) ==
                  429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"type\":\"AccessDeniedException\"}}")) ==
                  403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"type\":\"ModelTimeoutException\"}}")) ==
                  504 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"type\":\"ServiceUnavailableException\"}}")) ==
                  503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"type\":\"ValidationException\"}}")) ==
                  400,
            "net1437 embedded: AWS exception types classified");

        // G6 fresh: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("no editing") == AgentMode.Ask &&
              AgentModePolicy.Parse("explain only") == AgentMode.Ask &&
              AgentModePolicy.Parse("discuss only") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط پرسش") == AgentMode.Ask &&
              AgentModePolicy.Parse("بدون ویرایش") == AgentMode.Ask,
            "net1437 mode parse: no-editing/explain/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit,
            "net1437 mode parse: plan/full unchanged (guard)");

        // G7 fresh: credential segment names session-token /
        // x-auth-token / api-secret / signing-key leaked the
        // next path segment into labels.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/session-token/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/x-auth-token/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/api-secret/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/signing-key/SECRET4/v1")
                  .Contains("SECRET4"),
            "net1437 label: session/x-auth/api-secret/signing <redacted>");

        // G8 fresh: merge synonyms Private/OnDevice privacy,
        // ViewOnly agent mode, Vision Off/Disabled loosened.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"private\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"on-device\"}"))
                  ["Privacy"]) == 0,
            "net1437 merge: private/on-device privacy wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":0}"),
                  JObject.Parse("{\"AgentMode\":\"view-only\"}"),
                  JObject.Parse("{\"AgentMode\":2}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"off\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse("{\"VisionOverride\":\"disabled\"}"))
                  ["VisionOverride"]) == 2,
            "net1437 merge: view-only Ask, vision off/disabled");
    }
}
