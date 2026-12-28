using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;

// Providers bug-hunt lane (2026-12-26 23:37): backlog --
// {value}-wrapped shapes in Gemini/Ollama/HuggingFace
// adapters, remaining settings fields load/merge shapes,
// tracker choices {value}, pane mode shapes. Fresh --
// OpenRouter catalog {value}, catalog entry {value}.
public static class BughuntNet2337d26Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }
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
        // G1: tracker choices {value}: wrapped choices/
        // delta/message/tool_calls payload must count
        // (post-terminal splice), wrapped finish_reason
        // must close the stream, wrapped promptFeedback
        // block must read as terminal refusal, and a
        // usage-only wrapped trailer stays no-payload.
        check(ProviderProtocol.ChunkHasPayload(J(
                  "{\"choices\":{\"value\":[{\"delta\":" +
                  "{\"value\":{\"content\":\"splice\"}}}]}}")) &&
              ProviderProtocol.ChunkHasPayload(J(
                  "{\"choices\":[{\"value\":{\"message\":" +
                  "{\"tool_calls\":{\"value\":[{\"id\":\"c1\"}]}}}}]}")) &&
              ProviderProtocol.ChunkHasPayload(J(
                  "{\"content_block\":{\"value\":" +
                  "{\"type\":{\"value\":\"tool_use\"}}}}")) &&
              !ProviderProtocol.ChunkHasPayload(J(
                  "{\"choices\":{\"value\":[]},\"usage\":" +
                  "{\"prompt_tokens\":3}}")),
            "net2337d26 tracker: {value} choices payload counted, trailer not");
        check(ProviderProtocol.ExtractFinishReason(J(
                  "{\"choices\":{\"value\":[{\"value\":" +
                  "{\"finish_reason\":\"stop\"}}]}}")) ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.ExtractFinishReason(J(
                  "{\"response\":{\"value\":{\"choices\":[" +
                  "{\"finish_reason\":\"length\"}]}}}")) ==
                  ProviderProtocol.FinishLength,
            "net2337d26 tracker: {value} choices/response finish read");
        var tracker = new ProviderStreamTracker();
        JObject chunk;
        var ev = tracker.Observe(
            "{\"promptFeedback\":{\"value\":" +
            "{\"blockReason\":{\"value\":\"SAFETY\"}}}}",
            out chunk);
        check(ev == ProviderStreamEvent.Terminal &&
              tracker.FinishReason ==
                  ProviderProtocol.FinishContentFilter,
            "net2337d26 tracker: {value} promptFeedback block terminal");
        var tracker2 = new ProviderStreamTracker();
        tracker2.Observe(
            "{\"choices\":[{\"delta\":{\"content\":\"hi\"}," +
            "\"finish_reason\":\"stop\"}]}", out chunk);
        check(tracker2.Observe(
                  "{\"choices\":{\"value\":[{\"delta\":" +
                  "{\"content\":\"splice\"}}]}}", out chunk) ==
                  ProviderStreamEvent.Malformed,
            "net2337d26 tracker: post-terminal {value} splice rejected");

        // G2: catalog entry {value} (Gemini/Ollama/HF
        // shapes share these parsers).
        var geminiModels = ProviderProtocol.ParseGeminiModels(J(
            "{\"models\":{\"value\":[{\"value\":{\"name\":" +
            "\"models/gemini-x\",\"supportedGenerationMethods\":" +
            "{\"value\":[{\"value\":\"generateContent\"}]}}}]}}"));
        check(geminiModels.Count == 1 &&
              geminiModels[0] == "gemini-x",
            "net2337d26 catalog: {value} gemini entry/methods read");
        var dataModels = ProviderProtocol.ParseDataModels(J(
            "{\"models\":{\"value\":[{\"value\":{\"name\":\"llama-x\"}}]}}"));
        check(dataModels.Count == 1 && dataModels[0] == "llama-x",
            "net2337d26 catalog: {value} ollama entry read");

        // G3: adapters navigate via the shared {value}-
        // safe parsers, never bare SelectToken paths that
        // die on a wrapper intermediate.
        string gemini = Source("src", "OMNIX.Core",
            "AiGateway", "Adapters", "GeminiAdapter.cs");
        string ollama = Source("src", "OMNIX.Core",
            "AiGateway", "Adapters", "OllamaAdapter.cs");
        string hf = Source("src", "OMNIX.Core",
            "AiGateway", "Adapters", "HuggingFaceAdapter.cs");
        string openRouter = Source("src", "OMNIX.Core",
            "AiGateway", "Adapters", "OpenRouterAdapter.cs");
        check(!gemini.Contains("SelectTokens(") &&
              gemini.Contains("GeminiPartTokens") &&
              gemini.Contains("ParseGeminiModels") &&
              gemini.Contains("DecodeGeminiPartCalls"),
            "net2337d26 gemini adapter: shared {value}-safe parts/catalog");
        check(!ollama.Contains("SelectToken(") &&
              ollama.Contains("NavObject(obj[\"message\"])") &&
              ollama.Contains("ParseDataModels"),
            "net2337d26 ollama adapter: {value}-safe message/tool_calls/catalog");
        check(!hf.Contains("SelectToken(") &&
              hf.Contains("NavArray(root[\"data\"])") &&
              hf.Contains("ScalarText(provider[\"status\"])") &&
              !openRouter.Contains("SelectToken(") &&
              openRouter.Contains("NavArray(root[\"data\"])"),
            "net2337d26 hf/openrouter catalog: {value}-safe data/entry/providers");

        // G4: remaining settings fields structural forms
        // normalize instead of crashing the whole load
        // into corrupt defaults; safety values keep
        // their restrictive reading (Ask/LocalOnly/No,
        // SupportsVision false stays false).
        var settings = J(
            "{\"AgentMode\":{\"value\":\"Ask\"}," +
            "\"Privacy\":[\"LocalOnly\"]," +
            "\"VisionOverride\":{\"value\":\"No\"}," +
            "\"Theme\":{\"value\":\"Dark\"}," +
            "\"ExecutionTeachingMode\":{\"value\":true}," +
            "\"TaskPaneWidthDip\":{\"value\":420}," +
            "\"TaskPaneDock\":{\"value\":\"Left\"}," +
            "\"UiLanguage\":[\"fa\"]," +
            "\"SelectedProviderId\":{\"value\":\"ollama\"}," +
            "\"Models\":{\"value\":{\"ollama\":{\"value\":\"llama-x\"}}}," +
            "\"SavedModels\":{\"ollama\":{\"value\":[{\"value\":\"llama-x\"}]}}," +
            "\"CustomProvider\":{\"value\":{\"BaseUrl\":" +
            "{\"value\":\"http://localhost:8080/v1\"}," +
            "\"SupportsVision\":{\"value\":false}}}," +
            "\"AgentRouter\":{\"SupportsVision\":{\"value\":\"banana\"}}}");
        SettingsMerge.NormalizeStructuralSafetyFields(settings);
        var dto = settings.ToObject<OmnixSettings>();
        check(dto.AgentMode == OMNIX.Core.Tools.AgentMode.Ask &&
              dto.Privacy == PrivacyMode.LocalOnly &&
              dto.VisionOverride ==
                  OMNIX.Core.Tools.VisionOverride.No &&
              dto.Theme == ThemeMode.Dark &&
              dto.ExecutionTeachingMode &&
              dto.TaskPaneWidthDip == 420 &&
              dto.TaskPaneDock == "Left" &&
              dto.UiLanguage == "fa" &&
              dto.SelectedProviderId == "ollama" &&
              dto.Models["ollama"] == "llama-x" &&
              dto.SavedModels["ollama"].Count == 1 &&
              dto.CustomProvider.BaseUrl ==
                  "http://localhost:8080/v1" &&
              dto.CustomProvider.SupportsVision == false &&
              dto.AgentRouter.SupportsVision == false,
            "net2337d26 settings: remaining structural fields normalize, guards hold");
        // A Models map with a provider literally named
        // "value" is a map, not a wrapper.
        var valueProvider = J(
            "{\"Models\":{\"value\":\"model-x\",\"ollama\":\"llama-x\"}}");
        SettingsMerge.NormalizeStructuralSafetyFields(valueProvider);
        check(valueProvider["Models"]["value"].ToString() == "model-x" &&
              valueProvider["Models"]["ollama"].ToString() == "llama-x",
            "net2337d26 settings: provider named value not unwrapped");
        // Merge path: wrapped Theme/pane/string/dict on
        // the remote side survive the merge normalized.
        var merged = SettingsMerge.MergeSettings(
            J("{\"Theme\":0,\"TaskPaneDock\":\"Right\"}"),
            J("{\"Theme\":0,\"TaskPaneDock\":\"Right\"}"),
            J("{\"Theme\":{\"value\":\"Dark\"}," +
              "\"TaskPaneDock\":{\"value\":\"Floating\"}," +
              "\"Models\":{\"value\":{\"groq\":{\"value\":\"m1\"}}}}"));
        check(merged["Theme"].Type == JTokenType.Integer &&
              (int)merged["Theme"] == 2 &&
              merged["TaskPaneDock"].ToString() == "Floating" &&
              merged["Models"]["groq"].ToString() == "m1",
            "net2337d26 merge: wrapped theme/pane/models normalize");
    }
}
