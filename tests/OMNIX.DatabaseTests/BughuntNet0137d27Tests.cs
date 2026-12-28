using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;

// Providers bug-hunt lane (2026-12-27 01:37): backlog --
// 3 legacy function_call stale source pins (net0007/
// net1807/net1937) refreshed to {value}-safe navigation
// text; fresh hunt below.
public static class BughuntNet0137d27Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }
    private static bool Usage(string json, int prompt, int completion)
    {
        int? p, c;
        ProviderProtocol.ExtractUsage(J(json), out p, out c);
        return p == prompt && c == completion;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1 usage: candidates[].content usageMetadata,
        // array-wrapped counts, metadata/meta spend
        // envelope (top-level stays authoritative).
        check(Usage("{\"candidates\":[{\"content\":{\"usageMetadata\":" +
                    "{\"promptTokenCount\":11,\"candidatesTokenCount\":6}}}]}", 11, 6),
            "net0137d27 usage: candidates.content usageMetadata read");
        check(Usage("{\"usage\":{\"prompt_tokens\":{\"value\":10,\"unit\":\"tokens\"}," +
                    "\"completion_tokens\":[5]}}", 10, 5),
            "net0137d27 usage: non-sole {value} + [count] read");
        check(Usage("{\"choices\":[{\"delta\":{\"usage\":{\"prompt_tokens\":3," +
                    "\"completion_tokens\":2}}}]}", 3, 2),
            "net0137d27 usage guard: delta usage still read");
        check(Usage("{\"metadata\":{\"usage\":{\"prompt_tokens\":4," +
                    "\"completion_tokens\":1}}}", 4, 1),
            "net0137d27 usage: metadata envelope read");
        // G2 catalog: {model:"..."} entry rows beside
        // {value:"..."}/{name} rows; id wins over model.
        var m1 = ProviderProtocol.ParseDataModels(J(
            "{\"data\":[{\"model\":\"m1\"},{\"value\":\"m2\",\"object\":\"model\"}," +
            "{\"name\":\"m3\"}]}"));
        check(m1.Count == 3, "net0137d27 catalog: model/value/name entries read: " +
              string.Join(",", m1));
        var m2 = ProviderProtocol.ParseDataModels(J(
            "{\"models\":[\"a\",\"b\"],\"items\":[{\"id\":\"c\"}]}"));
        check(m2.Count >= 2, "net0137d27 catalog guard: models root read: " +
              string.Join(",", m2));
        var g1 = ProviderProtocol.ParseGeminiModels(J(
            "{\"models\":[{\"name\":\"models/g1\"," +
            "\"supportedGenerationMethods\":\"generateContent, countTokens\"}," +
            "{\"name\":\"models/g2\",\"supportedGenerationMethods\":" +
            "{\"value\":[\"generateContent\"],\"id\":\"x\"}}]}"));
        check(g1.Count == 2, "net0137d27 catalog guard: gemini string/value methods: " +
              string.Join(",", g1));
        // G3 guard: enum shapes already fail closed.
        var s1 = J("{\"AgentMode\":1.5,\"Privacy\":\"99\"," +
                   "\"VisionOverride\":true,\"Theme\":\"blue\"}");
        SettingsMerge.NormalizeStructuralSafetyFields(s1);
        var d1 = s1.ToObject<OmnixSettings>();
        check(d1.AgentMode == OMNIX.Core.Tools.AgentMode.Ask &&
              d1.Privacy == PrivacyMode.LocalOnly &&
              d1.VisionOverride == OMNIX.Core.Tools.VisionOverride.No &&
              d1.Theme == ThemeMode.Dark,
            "net0137d27 enum guard: float/string99/bool/word closed: " +
            d1.AgentMode + "/" + d1.Privacy + "/" +
            d1.VisionOverride + "/" + d1.Theme);
        var s2 = J("{\"Privacy\":{\"name\":99},\"AgentMode\":[99]}");
        SettingsMerge.NormalizeStructuralSafetyFields(s2);
        var d2 = s2.ToObject<OmnixSettings>();
        check(d2.Privacy == PrivacyMode.LocalOnly &&
              d2.AgentMode == OMNIX.Core.Tools.AgentMode.Ask,
            "net0137d27 enum guard: name99/array99 closed: " +
            d2.Privacy + "/" + d2.AgentMode);
        // G4 guard: endpoint vision shapes already read.
        var e1 = J("{\"CustomProvider\":{\"BaseUrl\":\"http://a/v1\"," +
                   "\"SupportsVision\":\"false\",\"ApiType\":99}}");
        SettingsMerge.NormalizeStructuralSafetyFields(e1);
        var ed1 = e1.ToObject<OmnixSettings>();
        check(ed1.CustomProvider != null &&
              ed1.CustomProvider.SupportsVision == false,
            "net0137d27 endpoint guard: SupportsVision \"false\": " +
            (ed1.CustomProvider == null ? "null" :
             ed1.CustomProvider.SupportsVision.ToString()) +
            " api=" + (ed1.CustomProvider == null ? "" :
             ed1.CustomProvider.ApiType));
        var e2 = J("{\"CustomProvider\":{\"BaseUrl\":\"http://a/v1\"," +
                   "\"SupportsVision\":0}}");
        SettingsMerge.NormalizeStructuralSafetyFields(e2);
        var ed2 = e2.ToObject<OmnixSettings>();
        check(ed2.CustomProvider != null &&
              ed2.CustomProvider.SupportsVision == false,
            "net0137d27 endpoint guard: SupportsVision 0: " +
            (ed2.CustomProvider == null ? "null" :
             ed2.CustomProvider.SupportsVision.ToString()));
        // scalar SupportsVision both-changed race
        var vr = SettingsMerge.MergeSettings(
            J("{\"CustomProvider\":{\"BaseUrl\":\"http://a/v1\",\"SupportsVision\":true}}"),
            J("{\"CustomProvider\":{\"BaseUrl\":\"http://a/v1\",\"SupportsVision\":true}}"),
            J("{\"CustomProvider\":{\"BaseUrl\":\"http://a/v1\",\"SupportsVision\":false}}"));
        var vrd = vr.ToObject<OmnixSettings>();
        check(vrd.CustomProvider != null &&
              vrd.CustomProvider.SupportsVision == false,
            "net0137d27 endpoint guard: vision scalar race keeps false");
        // G5 error: non-sole {value:{code}} verdict
        // (HasEmbeddedError already saw it).
        check(ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":{\"value\":{\"code\":429},\"type\":\"x\"}}")) == 429,
            "net0137d27 error: non-sole {value} code verdict");
        check(ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":[{\"code\":500}]}")) == 500,
            "net0137d27 error guard: array code verdict");
        check(ProviderProtocol.HasEmbeddedError(J(
                  "{\"error\":{\"value\":{\"message\":\"boom\"},\"id\":\"x\"}}")),
            "net0137d27 error guard: has-error non-sole value");
        // G6 streaming: non-sole {value} delta payload
        // must trip the post-terminal splice guard.
        check(ProviderProtocol.ExtractFinishReason(J(
                  "{\"choices\":[{\"delta\":{\"value\":{\"finish_reason\":\"stop\"}," +
                  "\"role\":\"assistant\"}}]}")) == ProviderProtocol.FinishStop,
            "net0137d27 stream guard: finish delta non-sole value");
        check(ProviderProtocol.ChunkHasPayload(J(
                  "{\"choices\":[{\"delta\":{\"value\":{\"content\":\"hi\"}," +
                  "\"role\":\"assistant\"}}]}")),
            "net0137d27 stream: payload delta non-sole value");
        check(ProviderProtocol.ExtractOpenAiContent(
                  J("{\"c\":{\"value\":\"hi\",\"type\":\"text\"}}")["c"]) == "hi",
            "net0137d27 stream guard: content non-sole value scalar");
        check(Usage("{\"usage\":{\"prompt_tokens\":1," +
                    "\"completion_tokens\":2},\"metadata\":{\"usage\":" +
                    "{\"prompt_tokens\":9,\"completion_tokens\":9}}}", 1, 2) &&
              !ProviderProtocol.ChunkHasPayload(J(
                  "{\"choices\":[{\"delta\":{\"value\":" +
                  "{\"usage\":{\"prompt_tokens\":3}}," +
                  "\"role\":\"assistant\"}}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(J(
                  "{\"error\":{\"code\":402,\"value\":{\"code\":429}}}")) == 402,
            "net0137d27 guards: top usage/code win, usage-only delta no payload");
        var m3 = ProviderProtocol.ParseDataModels(J(
            "{\"data\":[{\"id\":\"real\",\"model\":\"other\"}," +
            "{\"model\":{\"id\":\"nested\"}}]}"));
        check(m3.Count == 2 && m3[0] == "real" && m3[1] == "nested",
            "net0137d27 catalog guard: id wins, nested model.id read");
        string catalogSrc = "";
        foreach (string file in new[] { "HuggingFaceAdapter.cs",
                     "OpenRouterAdapter.cs" })
            catalogSrc += Source("src", "OMNIX.Core", "AiGateway",
                "Adapters", file);
        string clientSrc = Source("src", "OMNIX.Core", "AiGateway",
            "Http", "OpenAiCompatibleClient.cs");
        check(catalogSrc.Split(new[] { "CatalogEntryId(m)" },
                  StringSplitOptions.None).Length == 3 &&
              clientSrc.Contains("CatalogEntryId(m)"),
            "net0137d27 catalog: client/HF/OpenRouter share entry id");
    }

    private static string Source(params string[] parts)
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
            dir = dir.Parent;
        string path = dir != null ? dir.FullName : Directory.GetCurrentDirectory();
        foreach (string part in parts) path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }
}
