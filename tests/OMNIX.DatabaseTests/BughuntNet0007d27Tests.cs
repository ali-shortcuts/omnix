using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;

// Providers bug-hunt lane (2026-12-27 00:07): backlog --
// OpenAiCompatibleClient catalog casts, nested usage
// under message {value}, settings dictionary array
// forms, pane/UI shapes beyond dock/width/theme/lang.
public static class BughuntNet0007d27Tests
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
    private static bool Usage(string json, int prompt, int completion)
    {
        int? p, c;
        ProviderProtocol.ExtractUsage(J(json), out p, out c);
        return p == prompt && c == completion;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: catalog root/entry {value} + client casts.
        // Anthropic/paged catalogs never fell back to
        // ParseDataModels, so a wrapped data array/entry
        // emptied or threw, and a wrapped cursor token
        // silently truncated pagination to page one.
        var root1 = ProviderProtocol.ParseCatalogRoot(
            "{\"value\":{\"data\":[{\"id\":\"m1\"}]}}");
        var models1 = ProviderProtocol.ParseDataModels(root1);
        var root2 = ProviderProtocol.ParseCatalogRoot(
            "{\"value\":[{\"value\":{\"id\":\"m2\"}}]}");
        var models2 = ProviderProtocol.ParseDataModels(root2);
        check(models1.Count == 1 && models1[0] == "m1" &&
              models2.Count == 1 && models2[0] == "m2",
            "net0007d27 catalog: {value} root object/array read");
        string client = Source("src", "OMNIX.Core",
            "AiGateway", "Http", "OpenAiCompatibleClient.cs");
        check(client.Contains("NavArray(root[\"data\"])") &&
              client.Contains("NavArray(root[\"result\"])") &&
              client.Contains("CatalogEntryObject(item)") &&
              client.Contains("ScalarText(root[\"last_id\"])") &&
              client.Contains("ScalarText(root[\"nextPageToken\"])") &&
              !client.Contains("root[\"data\"] as JArray") &&
              !client.Contains("var m = item as JObject"),
            "net0007d27 catalog client: {value}-safe data/entry/cursors");

        // G2: usage under a non-sole {value} message/
        // response wrapper (wrapper beside id) is the
        // same spend; sole-wrapper and array forms are
        // guards that already worked.
        check(Usage("{\"message\":{\"value\":{\"usage\":" +
                    "{\"input_tokens\":10,\"output_tokens\":5}}," +
                    "\"id\":\"msg1\"}}", 10, 5) &&
              Usage("{\"response\":{\"value\":{\"usage\":" +
                    "{\"prompt_tokens\":7,\"completion_tokens\":3}}," +
                    "\"id\":\"r1\"}}", 7, 3),
            "net0007d27 usage: non-sole {value} message/response read");
        check(Usage("{\"message\":{\"value\":{\"usage\":{\"value\":" +
                    "{\"input_tokens\":12,\"cache_read_input_tokens\":2," +
                    "\"output_tokens\":4}}},\"id\":\"x\"}}", 14, 4) &&
              Usage("{\"message\":{\"usage\":[{\"input_tokens\":11," +
                    "\"output_tokens\":6}]}}", 11, 6),
            "net0007d27 usage: wrapped usage under wrapper, array guard");

        // G3: dictionary array forms (key/value entries,
        // entry objects, pairs) are the same map; an
        // unparseable dict/endpoint shape must be dropped,
        // never left to crash the whole load and reset
        // Ask/LocalOnly/No with everything else.
        var settings = J(
            "{\"AgentMode\":\"Ask\",\"Privacy\":\"LocalOnly\"," +
            "\"VisionOverride\":\"No\"," +
            "\"Models\":[{\"key\":\"ollama\",\"value\":\"llama-x\"}," +
            "{\"key\":\"groq\",\"value\":{\"value\":\"m1\"}}]," +
            "\"SavedModels\":[{\"key\":\"ollama\",\"value\":" +
            "[\"a\",{\"value\":\"b\"}]}]," +
            "\"StandingInstructions\":[[\"excel\",\"be brief\"]]}");
        SettingsMerge.NormalizeStructuralSafetyFields(settings);
        var dto = settings.ToObject<OmnixSettings>();
        check(dto.AgentMode == OMNIX.Core.Tools.AgentMode.Ask &&
              dto.Privacy == PrivacyMode.LocalOnly &&
              dto.VisionOverride == OMNIX.Core.Tools.VisionOverride.No &&
              dto.Models["ollama"] == "llama-x" &&
              dto.Models["groq"] == "m1" &&
              dto.SavedModels["ollama"].Count == 2 &&
              dto.StandingInstructions["excel"] == "be brief",
            "net0007d27 settings: dict array forms normalize, guards hold");
        var settings2 = J(
            "{\"AgentMode\":\"Ask\",\"Privacy\":\"LocalOnly\"," +
            "\"Models\":[{\"ollama\":\"llama-x\"},{\"groq\":\"m1\"}]," +
            "\"SavedModels\":\"banana\"," +
            "\"CustomProvider\":[{\"BaseUrl\":\"http://a/v1\"}," +
            "{\"BaseUrl\":\"http://b/v1\"}]}");
        SettingsMerge.NormalizeStructuralSafetyFields(settings2);
        var dto2 = settings2.ToObject<OmnixSettings>();
        check(dto2.AgentMode == OMNIX.Core.Tools.AgentMode.Ask &&
              dto2.Privacy == PrivacyMode.LocalOnly &&
              dto2.Models.Count == 2 &&
              dto2.Models["groq"] == "m1" &&
              dto2.SavedModels == null &&
              dto2.CustomProvider == null,
            "net0007d27 settings: entry-object dict, bad shapes dropped");

        // G4: pane/UI + remaining fields: caps in
        // {value}/[x] form read; unparseable structural
        // enum/bool/cap shapes fail closed instead of
        // crashing the load (Ask/LocalOnly/No, monitor
        // full-text off, confirm-on, prefer-local on).
        var settings3 = J(
            "{\"HistoryMaxMessages\":{\"value\":700}," +
            "\"ContextMaxTokens\":[4000]," +
            "\"HistoryMaxAgeDays\":{\"name\":\"90\"}," +
            "\"ExecutionStepDelayMs\":[\"300\"]}");
        SettingsMerge.NormalizeStructuralSafetyFields(settings3);
        var dto3 = settings3.ToObject<OmnixSettings>();
        check(dto3.HistoryMaxMessages == 700 &&
              dto3.ContextMaxTokens == 4000 &&
              dto3.HistoryMaxAgeDays == 90 &&
              dto3.ExecutionStepDelayMs == 300,
            "net0007d27 pane/caps: {value}/[x]/{name} numeric forms read");
        var settings4 = J(
            "{\"AgentMode\":{\"value\":\"banana\"}," +
            "\"Privacy\":[\"banana\"]," +
            "\"VisionOverride\":{\"value\":[\"banana\"]}," +
            "\"Theme\":{\"value\":\"banana\"}," +
            "\"MonitorFullChatText\":{\"value\":\"banana\"}," +
            "\"ConfirmEveryWrite\":[\"banana\"]," +
            "\"PreferLocalWhenAvailable\":{\"value\":\"banana\"}," +
            "\"ContextMaxChars\":{\"value\":\"banana\"}}");
        SettingsMerge.NormalizeStructuralSafetyFields(settings4);
        var dto4 = settings4.ToObject<OmnixSettings>();
        check(dto4.AgentMode == OMNIX.Core.Tools.AgentMode.Ask &&
              dto4.Privacy == PrivacyMode.LocalOnly &&
              dto4.VisionOverride == OMNIX.Core.Tools.VisionOverride.No &&
              dto4.MonitorFullChatText == false &&
              dto4.ConfirmEveryWrite &&
              dto4.PreferLocalWhenAvailable,
            "net0007d27 pane/safety: unparseable structural fails closed");
    }
}
