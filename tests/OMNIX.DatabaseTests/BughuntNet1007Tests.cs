using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-25 10:07):
// 09:37 backlog (8 stale ps1 preflight needles) + fresh hunt.
public static class BughuntNet1007Tests
{
    private static string Source(params string[] parts)
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
            dir = dir.Parent;
        string path = dir != null ? dir.FullName : Directory.GetCurrentDirectory();
        foreach (string part in parts) path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    public static void Run(Action<bool, string> check)
    {
        // G1 backlog: 8 stale preflight needles. Behaviour still
        // exists in evolved form (privacy before send with pinned
        // baseUrl; selected-stays PreferLocal, no health-ranked
        // substitution; loopback circuit check; category compare),
        // so the needles move to the current text, not the code.
        string adaptive = Source("build", "adaptive-provider-contract-gates.ps1");
        string contract = Source("build", "contract-gates.ps1");
        string hardening = Source("build", "runtime-hardening-contract-gates.ps1");
        check(!adaptive.Contains("EnsureAllowedAsync(provider)'") &&
              adaptive.Contains("EnsureAllowedAsync(provider,") &&
              !hardening.Contains("EnsureAllowedAsync(provider)'") &&
              hardening.Contains("EnsureAllowedAsync(provider,"),
            "net1007 needles: privacy-before-send needle current (source)");
        check(!adaptive.Contains("GetRoutingPenalty(x.Info.Id") &&
              !hardening.Contains("GetRoutingPenalty(x.Info.Id") &&
              adaptive.Contains("PreferLocalWhenAvailable must never substitute") &&
              hardening.Contains("PreferLocalWhenAvailable must never substitute"),
            "net1007 needles: no-substitution needle replaces routing rank (source)");
        check(!adaptive.Contains("IsCircuitOpen(provider.Info.Id, LocalModel") &&
              !hardening.Contains("IsCircuitOpen(provider.Info.Id, LocalModel") &&
              adaptive.Contains("_health.IsCircuitOpen(ProviderHealthTracker.HostKey(id, cp.BaseUrl))") &&
              hardening.Contains("_health.IsCircuitOpen(ProviderHealthTracker.HostKey(id, cp.BaseUrl))"),
            "net1007 needles: loopback circuit needle current (source)");
        check(!contract.Contains("'ResolveAvailableLocal'") &&
              contract.Contains("PreferLocalWhenAvailable must never substitute"),
            "net1007 needles: ResolveAvailableLocal needle retired (source)");
        check(!hardening.Contains("'category=provider_unavailable'") &&
              hardening.Contains("category == \"provider_unavailable\""),
            "net1007 needles: resilience category needle current (source)");

        // G2: ChunkHasPayload missed legacy message.function_call
        // (client parses it as a real call) and array message
        // content, so both spliced in after a terminal marker.
        check(ProviderProtocol.ChunkHasPayload(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"function_call\":" +
                  "{\"name\":\"write\",\"arguments\":\"{}\"}}}] }")),
            "net1007 chunk payload: legacy message function_call counts");
        check(ProviderProtocol.ChunkHasPayload(JObject.Parse(
                  "{\"message\":{\"content\":[{\"type\":\"text\"," +
                  "\"text\":\"extra\"}]}}")),
            "net1007 chunk payload: array message content counts");
        check(!ProviderProtocol.ChunkHasPayload(JObject.Parse(
                  "{\"choices\":[],\"usage\":{\"prompt_tokens\":3}}")),
            "net1007 chunk payload: usage trailer still not payload (guard)");

        // G3: Anthropic message_delta stop_reason / Ollama
        // done_reason were verdicts for ExtractFinishReason but
        // not terminal for the tracker: payload after them (with
        // message_stop/done:true missing) spliced a second answer.
        JObject chunk;
        var tracker = new ProviderStreamTracker();
        tracker.Observe("{\"type\":\"content_block_delta\"," +
            "\"delta\":{\"type\":\"text_delta\",\"text\":\"hi\"}}", out chunk);
        tracker.Observe("{\"type\":\"message_delta\",\"delta\":" +
            "{\"stop_reason\":\"end_turn\"}}", out chunk);
        check(tracker.Observe("{\"type\":\"content_block_delta\"," +
                  "\"delta\":{\"type\":\"text_delta\",\"text\":\"extra\"}}",
                  out chunk) == ProviderStreamEvent.Malformed,
            "net1007 tracker: payload after anthropic stop_reason rejected");
        var tracker2 = new ProviderStreamTracker();
        tracker2.Observe("{\"message\":{\"content\":\"hi\"}," +
            "\"done\":false}", out chunk);
        tracker2.Observe("{\"message\":{\"content\":\"\"}," +
            "\"done_reason\":\"length\"}", out chunk);
        check(tracker2.Observe("{\"message\":{\"content\":\"extra\"}}",
                  out chunk) == ProviderStreamEvent.Malformed,
            "net1007 tracker: payload after ollama done_reason rejected");
        var tracker3 = new ProviderStreamTracker();
        check(tracker3.Observe("{\"type\":\"message_delta\",\"delta\":" +
                  "{\"stop_reason\":\"end_turn\"}}", out chunk) ==
                  ProviderStreamEvent.Terminal &&
              tracker3.Observe("{\"type\":\"message_stop\"}", out chunk) ==
                  ProviderStreamEvent.Terminal,
            "net1007 tracker: message_stop after stop_reason still clean (guard)");

        // G4: Gemini toolUsePromptTokenCount is input spend outside
        // promptTokenCount; cachedContentTokenCount is a subset and
        // must not be added again (guard).
        int? prompt, completion;
        ProviderProtocol.ExtractUsage(JObject.Parse(
            "{\"usageMetadata\":{\"promptTokenCount\":100," +
            "\"toolUsePromptTokenCount\":40,\"candidatesTokenCount\":5," +
            "\"cachedContentTokenCount\":90}}"),
            out prompt, out completion);
        check(prompt == 140 && completion == 5,
            "net1007 usage: gemini tool-use prompt counted, cache subset not");

        // G5: endpoint config merged per-field could splice one
        // host's BaseUrl with the other host's Model/ApiType — a
        // pair nobody chose, key sent to the spliced endpoint.
        var mergedCfg = SettingsMerge.MergeSettings(
            JObject.Parse("{\"CustomProvider\":{\"BaseUrl\":\"https://a/v1\"," +
                          "\"Model\":\"model-a\",\"ApiType\":\"OpenAI\"}}"),
            JObject.Parse("{\"CustomProvider\":{\"BaseUrl\":\"https://a/v1\"," +
                          "\"Model\":\"model-b\",\"ApiType\":\"OpenAI\"}}"),
            JObject.Parse("{\"CustomProvider\":{\"BaseUrl\":\"https://c/v1\"," +
                          "\"Model\":\"model-a\",\"ApiType\":\"Anthropic\"}}"));
        var cfg = (JObject)mergedCfg["CustomProvider"];
        check((string)cfg["BaseUrl"] == "https://a/v1" &&
              (string)cfg["Model"] == "model-b" &&
              (string)cfg["ApiType"] == "OpenAI",
            "net1007 settings merge: endpoint config never spliced across hosts");
        var mergedCfgRemote = SettingsMerge.MergeSettings(
            JObject.Parse("{\"CustomProvider\":{\"BaseUrl\":\"https://a/v1\"," +
                          "\"Model\":\"model-a\"},\"Language\":\"en\"}"),
            JObject.Parse("{\"CustomProvider\":{\"BaseUrl\":\"https://a/v1\"," +
                          "\"Model\":\"model-a\"},\"Language\":\"fa\"}"),
            JObject.Parse("{\"CustomProvider\":{\"BaseUrl\":\"https://c/v1\"," +
                          "\"Model\":\"model-c\"},\"Language\":\"en\"}"));
        var cfgRemote = (JObject)mergedCfgRemote["CustomProvider"];
        check((string)cfgRemote["BaseUrl"] == "https://c/v1" &&
              (string)cfgRemote["Model"] == "model-c",
            "net1007 settings merge: untouched local takes remote config whole (guard)");

        // G6: a negated build imperative is a question/instruction
        // Ask must answer, not redirect ("do not build...explain").
        check(AgentModePolicy.AskBuildRedirect(
                  "Do not build a database; explain sorting instead.") == null,
            "net1007 ask redirect: negated build not redirected");
        check(AgentModePolicy.AskBuildRedirect(
                  "دیتابیس نساز، فقط مرتب‌سازی را توضیح بده") == null,
            "net1007 ask redirect: fa negated build not redirected");
        check(AgentModePolicy.AskBuildRedirect(
                  "Build a database for sales.") != null,
            "net1007 ask redirect: plain build still redirected (guard)");

        // G7: a negated-switch phrase anywhere disabled stale-Ask
        // detection for a later real switch instruction.
        check(AgentModePolicy.IsStaleAskRefusal(
                  "No need to switch providers, but switch to Plan mode " +
                  "so I can write.", AgentMode.Edit),
            "net1007 stale ask: negated phrase does not mask real switch");
        check(!AgentModePolicy.IsStaleAskRefusal(
                  "No need to switch to Plan mode; I can write here.",
                  AgentMode.Edit),
            "net1007 stale ask: genuine no-need-to-switch not refusal (guard)");

        // G8: Gemini catalog entry with an EMPTY
        // supportedGenerationMethods array (unknown, weak gateway)
        // dropped the model; embeddings-only still filtered.
        var geminiModels = ProviderProtocol.ParseGeminiModels(JObject.Parse(
            "{\"models\":[{\"name\":\"models/gemini-x\"," +
            "\"supportedGenerationMethods\":[]}," +
            "{\"name\":\"models/embed-1\",\"supportedGenerationMethods\":" +
            "[\"embedContent\"]}]}"));
        check(geminiModels.Count == 1 && geminiModels[0] == "gemini-x",
            "net1007 gemini models: empty methods list is unknown, not filtered");

        // G9: Mistral finish_reason "model_length" is a length
        // truncation, not an unknown verdict.
        check(ProviderProtocol.NormalizeFinishReason("model_length") ==
                  ProviderProtocol.FinishLength,
            "net1007 finish: model_length reads as length");
    }
}
