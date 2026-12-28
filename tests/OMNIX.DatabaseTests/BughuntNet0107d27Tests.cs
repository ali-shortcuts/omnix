using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;

// Providers bug-hunt lane (2026-12-27 01:07): backlog --
// non-sole {value} catalog root, usage under
// choices[].message, out-of-range numeric enum
// Normalize, single-entry endpoint array wrapped
// fields, unknown/structural fields in settings merge
// (never loosen Ask/LocalOnly/Vision-No).
public static class BughuntNet0107d27Tests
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
        // G1: non-sole {value} catalog root beside an
        // id/object marker is the same catalog; sole
        // form already worked, a genuine data array
        // beside a value field must stay authoritative.
        var root1 = ProviderProtocol.ParseCatalogRoot(
            "{\"value\":{\"data\":[{\"id\":\"m1\"}]," +
            "\"has_more\":true,\"last_id\":\"c1\"}," +
            "\"object\":\"list\"}");
        var models1 = ProviderProtocol.ParseDataModels(root1);
        var root2 = ProviderProtocol.ParseCatalogRoot(
            "{\"value\":[{\"id\":\"m2\"}],\"object\":\"list\"}");
        var models2 = ProviderProtocol.ParseDataModels(root2);
        var root3 = ProviderProtocol.ParseCatalogRoot(
            "{\"value\":{\"models\":[{\"name\":\"models/g1\"," +
            "\"supportedGenerationMethods\":[\"generateContent\"]}]," +
            "\"nextPageToken\":\"t1\"},\"id\":\"x\"}");
        var gemini = ProviderProtocol.ParseGeminiModels(root3);
        check(models1.Count == 1 && models1[0] == "m1" &&
              ProviderProtocol.ScalarText(root1["last_id"]) == "c1" &&
              models2.Count == 1 && models2[0] == "m2" &&
              gemini.Count == 1 && gemini[0] == "g1" &&
              ProviderProtocol.ScalarText(root3["nextPageToken"]) == "t1",
            "net0107d27 catalog: non-sole {value} root read + cursors");
        var guard = ProviderProtocol.ParseCatalogRoot(
            "{\"data\":[{\"id\":\"real\"}]," +
            "\"value\":{\"data\":[{\"id\":\"fake\"}]}}");
        var guardModels = ProviderProtocol.ParseDataModels(guard);
        check(guardModels.Count == 1 && guardModels[0] == "real",
            "net0107d27 catalog guard: genuine data beside value wins");

        // G2: usage under choices[].message / choices[]
        // itself (weak gateways nest spend there) is the
        // same spend; top-level usage stays authoritative.
        check(Usage("{\"choices\":[{\"message\":{\"content\":\"hi\"," +
                    "\"usage\":{\"prompt_tokens\":10," +
                    "\"completion_tokens\":5}}}]}", 10, 5) &&
              Usage("{\"choices\":[{\"usage\":{\"prompt_tokens\":7," +
                    "\"completion_tokens\":3}}]}", 7, 3) &&
              Usage("{\"choices\":[{\"message\":{\"value\":{\"usage\":" +
                    "{\"input_tokens\":12,\"output_tokens\":4}}," +
                    "\"role\":\"assistant\"}}]}", 12, 4),
            "net0107d27 usage: choices[].message/choice usage read");
        check(Usage("{\"usage\":{\"prompt_tokens\":1," +
                    "\"completion_tokens\":2},\"choices\":[{\"message\":" +
                    "{\"usage\":{\"prompt_tokens\":9," +
                    "\"completion_tokens\":9}}}]}", 1, 2) &&
              Usage("{\"candidates\":[{\"usageMetadata\":" +
                    "{\"promptTokenCount\":11," +
                    "\"candidatesTokenCount\":6}}]}", 11, 6) &&
              Usage("{\"output\":[{\"usage\":{\"input_tokens\":8," +
                    "\"output_tokens\":2}}]}", 8, 2),
            "net0107d27 usage: top-level wins, candidates/output read");

        // G3: out-of-range numeric enum (bare, {value},
        // [x]) must fail closed in Normalize, never pass
        // through to ClampLimits' looser defaults
        // (Plan/AskBeforeSending/Auto).
        var settings = J(
            "{\"AgentMode\":99,\"Privacy\":99," +
            "\"VisionOverride\":99,\"Theme\":99}");
        SettingsMerge.NormalizeStructuralSafetyFields(settings);
        var dto = settings.ToObject<OmnixSettings>();
        check(dto.AgentMode == OMNIX.Core.Tools.AgentMode.Ask &&
              dto.Privacy == PrivacyMode.LocalOnly &&
              dto.VisionOverride == OMNIX.Core.Tools.VisionOverride.No &&
              dto.Theme == ThemeMode.Dark,
            "net0107d27 enum: bare out-of-range fails closed");
        var settingsB = J(
            "{\"AgentMode\":{\"value\":99},\"Privacy\":[-1]," +
            "\"VisionOverride\":{\"value\":-5},\"Theme\":[42]}");
        SettingsMerge.NormalizeStructuralSafetyFields(settingsB);
        var dtoB = settingsB.ToObject<OmnixSettings>();
        check(dtoB.AgentMode == OMNIX.Core.Tools.AgentMode.Ask &&
              dtoB.Privacy == PrivacyMode.LocalOnly &&
              dtoB.VisionOverride == OMNIX.Core.Tools.VisionOverride.No &&
              dtoB.Theme == ThemeMode.Dark,
            "net0107d27 enum: wrapped out-of-range fails closed");
        var settingsC = J(
            "{\"AgentMode\":2,\"Privacy\":2," +
            "\"VisionOverride\":1,\"Theme\":1}");
        SettingsMerge.NormalizeStructuralSafetyFields(settingsC);
        var dtoC = settingsC.ToObject<OmnixSettings>();
        check(dtoC.AgentMode == OMNIX.Core.Tools.AgentMode.Edit &&
              dtoC.Privacy == PrivacyMode.AskBeforeSending &&
              dtoC.VisionOverride == OMNIX.Core.Tools.VisionOverride.Yes &&
              dtoC.Theme == ThemeMode.Light,
            "net0107d27 enum guard: in-range values unchanged");

        // G4: single-entry endpoint array with wrapped
        // fields, and non-sole {value} endpoint wrappers.
        var ep = J(
            "{\"CustomProvider\":[{\"BaseUrl\":" +
            "{\"value\":\"http://a/v1\"},\"Model\":[\"m1\"]," +
            "\"SupportsVision\":{\"value\":false}," +
            "\"ApiType\":{\"name\":\"Anthropic\"}," +
            "\"Name\":[\"Ep\"]}]}");
        SettingsMerge.NormalizeStructuralSafetyFields(ep);
        var epDto = ep.ToObject<OmnixSettings>();
        check(epDto.CustomProvider != null &&
              epDto.CustomProvider.BaseUrl == "http://a/v1" &&
              epDto.CustomProvider.Model == "m1" &&
              epDto.CustomProvider.SupportsVision == false &&
              epDto.CustomProvider.ApiType == "Anthropic" &&
              epDto.CustomProvider.Name == "Ep",
            "net0107d27 endpoint: single-entry array wrapped fields read");
        var ep2 = J(
            "{\"CustomProvider\":[{\"value\":{\"BaseUrl\":" +
            "\"http://b/v1\",\"SupportsVision\":false}," +
            "\"id\":\"x\"}]," +
            "\"AgentRouter\":{\"value\":[{\"BaseUrl\":" +
            "\"http://c/v1\",\"SupportsVision\":[false]}]," +
            "\"id\":\"y\"}}");
        SettingsMerge.NormalizeStructuralSafetyFields(ep2);
        var ep2Dto = ep2.ToObject<OmnixSettings>();
        check(ep2Dto.CustomProvider != null &&
              ep2Dto.CustomProvider.BaseUrl == "http://b/v1" &&
              ep2Dto.CustomProvider.SupportsVision == false &&
              ep2Dto.AgentRouter != null &&
              ep2Dto.AgentRouter.BaseUrl == "http://c/v1" &&
              ep2Dto.AgentRouter.SupportsVision == false,
            "net0107d27 endpoint: non-sole {value} wrappers read");

        // G5: structural safety fields on BOTH merge
        // sides: per-key object merge read only the
        // inner "value" key local-wins, loosening
        // LocalOnly/No/confirm/monitor opt-out.
        var race = SettingsMerge.MergeSettings(
            J("{\"Privacy\":2,\"VisionOverride\":0," +
              "\"ConfirmEveryWrite\":false," +
              "\"MonitorFullChatText\":true," +
              "\"PreferLocalWhenAvailable\":false}"),
            J("{\"Privacy\":{\"value\":\"CloudAllowed\"}," +
              "\"VisionOverride\":{\"value\":\"Yes\"}," +
              "\"ConfirmEveryWrite\":{\"value\":false}," +
              "\"MonitorFullChatText\":{\"value\":true}," +
              "\"PreferLocalWhenAvailable\":{\"value\":false}}"),
            J("{\"Privacy\":{\"value\":\"LocalOnly\"}," +
              "\"VisionOverride\":{\"value\":\"No\"}," +
              "\"ConfirmEveryWrite\":{\"value\":true}," +
              "\"MonitorFullChatText\":{\"value\":false}," +
              "\"PreferLocalWhenAvailable\":{\"value\":true}}"));
        var raceDto = race.ToObject<OmnixSettings>();
        check(raceDto.Privacy == PrivacyMode.LocalOnly &&
              raceDto.VisionOverride ==
                  OMNIX.Core.Tools.VisionOverride.No &&
              raceDto.ConfirmEveryWrite &&
              raceDto.MonitorFullChatText == false &&
              raceDto.PreferLocalWhenAvailable,
            "net0107d27 merge: both-structural safety race restrictive");
        var race2 = SettingsMerge.MergeSettings(
            J("{\"Privacy\":2,\"ContextMaxChars\":6000}"),
            J("{\"Privacy\":{\"value\":\"CloudAllowed\"}," +
              "\"ContextMaxChars\":{\"value\":6000}}"),
            J("{\"Privacy\":{\"name\":\"LocalOnly\"}," +
              "\"ContextMaxChars\":{\"value\":500}}"));
        var race2Dto = race2.ToObject<OmnixSettings>();
        check(race2Dto.Privacy == PrivacyMode.LocalOnly &&
              race2Dto.ContextMaxChars == 500,
            "net0107d27 merge: mixed wrapper keys + cap race restrictive");
        // Unknown structural field must not crash the
        // load or loosen known guards beside it.
        var unknown = J(
            "{\"AgentMode\":1,\"Privacy\":0,\"VisionOverride\":2," +
            "\"FutureField\":{\"value\":{\"nested\":[1,2]}}," +
            "\"MonitorFullChatTextEnabled\":{\"value\":false}}");
        SettingsMerge.NormalizeStructuralSafetyFields(unknown);
        var unknownDto = unknown.ToObject<OmnixSettings>();
        check(unknownDto.AgentMode == OMNIX.Core.Tools.AgentMode.Ask &&
              unknownDto.Privacy == PrivacyMode.LocalOnly &&
              unknownDto.VisionOverride ==
                  OMNIX.Core.Tools.VisionOverride.No,
            "net0107d27 settings: unknown structural field harmless");

        // G6 fresh: non-sole {value} catalog ENTRY and
        // Gemini data-array/entry forms; catalog
        // adapters must share ParseCatalogRoot (bare
        // array / {value} root emptied HF/OpenRouter/
        // Ollama/Gemini Load Models).
        var entryModels = ProviderProtocol.ParseDataModels(J(
            "{\"data\":[{\"value\":{\"id\":\"m9\"}," +
            "\"object\":\"model\"}]}"));
        var geminiData = ProviderProtocol.ParseGeminiModels(J(
            "{\"data\":[{\"value\":{\"name\":\"models/g9\"," +
            "\"supportedGenerationMethods\":[\"generateContent\"]}," +
            "\"id\":\"x\"}]}"));
        check(entryModels.Count == 1 && entryModels[0] == "m9" &&
              geminiData.Count == 1 && geminiData[0] == "g9",
            "net0107d27 catalog fresh: non-sole entry + gemini data read");
        string adapters = "";
        foreach (string file in new[] { "GeminiAdapter.cs",
                     "HuggingFaceAdapter.cs", "OllamaAdapter.cs",
                     "OpenRouterAdapter.cs" })
            adapters += Source("src", "OMNIX.Core", "AiGateway",
                "Adapters", file) + "\n@@@\n";
        int catalogRoots = 0;
        foreach (string part in adapters.Split(
                     new[] { "@@@" }, StringSplitOptions.None))
            if (part.Contains("ParseCatalogRoot(json)")) catalogRoots++;
        string client = Source("src", "OMNIX.Core", "AiGateway",
            "Http", "OpenAiCompatibleClient.cs");
        check(catalogRoots == 4 &&
              client.Contains("ValueArray(root[\"data\"])") &&
              client.Contains("CatalogEntryObject(item)"),
            "net0107d27 catalog fresh: adapters/client share root+entry nav");

        // G7 fresh: endpoint SupportsVision both-changed
        // race (structural or scalar) must keep false;
        // settings/protectedKeys container wrappers must
        // unwrap before ToObject in the loader.
        var visionRace = SettingsMerge.MergeSettings(
            J("{\"CustomProvider\":{\"BaseUrl\":\"http://a/v1\"," +
              "\"SupportsVision\":true}}"),
            J("{\"CustomProvider\":{\"BaseUrl\":\"http://a/v1\"," +
              "\"SupportsVision\":{\"value\":true}}}"),
            J("{\"CustomProvider\":{\"BaseUrl\":\"http://a/v1\"," +
              "\"SupportsVision\":{\"value\":false}}}"));
        var visionDto = visionRace.ToObject<OmnixSettings>();
        check(visionDto.CustomProvider != null &&
              visionDto.CustomProvider.SupportsVision == false,
            "net0107d27 endpoint fresh: SupportsVision race keeps false");
        string manager = Source("src", "OMNIX.Core", "Settings",
            "SettingsManager.cs");
        var container = SettingsMerge.NormalizeSettingsContainer(
            J("{\"settings\":{\"value\":{\"AgentMode\":1," +
              "\"Privacy\":0},\"id\":\"x\"}}")["settings"]);
        var container2 = SettingsMerge.NormalizeSettingsContainer(
            J("{\"settings\":[{\"AgentMode\":1}]}")["settings"]);
        check(manager.Contains("NormalizeSettingsContainer") &&
              container != null &&
              (int)container["AgentMode"] == 1 &&
              container2 != null &&
              (int)container2["AgentMode"] == 1,
            "net0107d27 settings fresh: container wrappers unwrap on load");

        // G8 fresh: legacy top-level SavedModels list
        // set-merge must survive Normalize (dict-array
        // normalization emptied it to {}).
        var savedMerge = SettingsMerge.MergeSettings(
            J("{\"SavedModels\":\"m1\"}"),
            J("{\"SavedModels\":[\"m1\",\"m2\"]}"),
            J("{\"SavedModels\":[\"m1\",\"m3\"]}"));
        string savedText = savedMerge["SavedModels"].ToString();
        check(savedText.Contains("m2") && savedText.Contains("m3"),
            "net0107d27 settings fresh: legacy SavedModels list kept");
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
