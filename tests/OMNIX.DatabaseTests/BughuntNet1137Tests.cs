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

// Providers/modes/settings bug-hunt lane (2026-12-25 11:37):
// backlog (ambiguous tool halves, top-level string array) + fresh hunt.
public static class BughuntNet1137Tests
{
    private static List<string> Sse(string text)
    {
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(text)))
            return SseLineReader.ReadDataLines(
                ms, CancellationToken.None).ToList();
    }

    public static void Run(Action<bool, string> check)
    {
        // G1 backlog: ambiguous >2 unlinked halves were "malformed
        // by design" but the name halves decoded to name+{} calls
        // that could execute; they must carry the malformed
        // sentinel into the repair path instead.
        var ambiguous = new List<ProviderProtocol.ToolCallParts>
        {
            new ProviderProtocol.ToolCallParts
                { Id = "", Name = "write_to_cell", Arguments = "" },
            new ProviderProtocol.ToolCallParts
                { Id = "", Name = "read_range", Arguments = "" },
            new ProviderProtocol.ToolCallParts
                { Id = "call_1", Name = "",
                  Arguments = "{\"cell\":\"A1\"}" }
        };
        var amb = ProviderProtocol.MergeUnlinkedToolHalves(ambiguous);
        check(amb.Count == 3 &&
              amb[0].Arguments == "__MALFORMED_NATIVE_TOOL_ARGUMENTS__" &&
              amb[1].Arguments == "__MALFORMED_NATIVE_TOOL_ARGUMENTS__",
            "net1137 halves: ambiguous name halves marked malformed");
        var parallel = new List<ProviderProtocol.ToolCallParts>
        {
            new ProviderProtocol.ToolCallParts
                { Id = "a", Name = "read_range", Arguments = "{}" },
            new ProviderProtocol.ToolCallParts
                { Id = "b", Name = "write_to_cell",
                  Arguments = "{\"cell\":\"A1\"}" }
        };
        var par = ProviderProtocol.MergeUnlinkedToolHalves(parallel);
        check(par.Count == 2 && par[0].Arguments == "{}" &&
              par[1].Arguments == "{\"cell\":\"A1\"}",
            "net1137 halves: complete parallel calls untouched (guard)");

        // G2 backlog/fresh: top-level chunk-array scanner dropped
        // non-object elements beside objects, closed early on a
        // ']' inside a string element, dropped same-line trailing
        // data after the closing ']', and let one array element
        // grow past the pending cap across lines.
        var mixed = Sse("[{\"choices\":[]}, \"extra\"]\n");
        check(mixed.Count == 2,
            "net1137 array: non-object element not silently dropped");
        var strings = Sse("[\"a]b\",\"c\"]\n");
        check(strings.Count == 1 && strings[0] == "[\"a]b\",\"c\"]",
            "net1137 array: bracket inside string element does not close");
        var trailing = Sse("[{\"a\":1}] [DONE]\n");
        check(trailing.Count == 2 && trailing[1] == "[DONE]",
            "net1137 array: trailing same-line data not dropped");
        var nested = Sse("[[{\"a\":1}]]\n");
        check(nested.Contains("[]"),
            "net1137 array: nested array element marked malformed");
        var big = new StringBuilder("[{");
        for (int i = 0; i < 45; i++)
            big.Append("\"k").Append(i).Append("\":\"")
               .Append(new string('a', 100000)).Append("\",\n");
        big.Append("\"z\":1}]\n");
        bool capped = false;
        try { Sse(big.ToString()); }
        catch (InvalidDataException) { capped = true; }
        check(capped,
            "net1137 array: one element cannot exceed pending cap");
        var cleanArray = Sse("[{\"a\":1},{\"b\":2}]\n");
        check(cleanArray.Count == 2 && cleanArray[0] == "{\"a\":1}",
            "net1137 array: clean chunk array unchanged (guard)");

        // G3: an event: line arriving between the data: lines of
        // one multi-line event dispatched the incomplete fragment
        // and lost the error label; SSE field order inside an
        // event must not matter.
        var eventAfter = Sse(
            "data: {\"message\":\nevent: error\n" +
            "data: \"overloaded\"}\n\n");
        check(eventAfter.Count == 1 &&
              eventAfter[0].Contains("\"error\""),
            "net1137 sse: event after data keeps label, no fragment");
        var eventBefore = Sse(
            "event: error\ndata: {\"message\":\"overloaded\"}\n\n");
        check(eventBefore.Count == 1 &&
              eventBefore[0].Contains("\"error\""),
            "net1137 sse: event before data still error (guard)");

        // G4: endpoint sanitizer cut an encoded ?/# delimiter and
        // returned early, leaving user:pass@ in plaintext settings;
        // a ;matrix-param secret persisted too.
        var settings = OmnixSettings.CreateDefaults();
        settings.CustomProvider.BaseUrl =
            "https://user:" + "pass@host.example/v1%3fkey=SECRET1";
        settings.ClampLimits();
        check(settings.CustomProvider.BaseUrl ==
                  "https://host.example/v1",
            "net1137 settings: encoded delimiter cut still strips userinfo");
        settings.CustomProvider.BaseUrl =
            "https://host.example/v1;jsessionid=SECRET2";
        settings.ClampLimits();
        check(!settings.CustomProvider.BaseUrl.Contains("SECRET2"),
            "net1137 settings: matrix-param secret not persisted");
        settings.CustomProvider.BaseUrl = "https://host.example/v1";
        settings.ClampLimits();
        check(settings.CustomProvider.BaseUrl == "https://host.example/v1",
            "net1137 settings: clean endpoint unchanged (guard)");

        // G5: extra-header blocklist missed credential header
        // names other ecosystems use (Azure api-key, subscription
        // key, Cloudflare Access secret, AWS session token).
        check(!ProviderProtocol.IsValidExtraHeaderName("api-key") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Auth-Token") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "Ocp-Apim-Subscription-Key") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "CF-Access-Client-Secret") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Amz-Security-Token"),
            "net1137 headers: credential header names blocked");
        check(ProviderProtocol.IsValidExtraHeaderName("X-Title") &&
              ProviderProtocol.IsValidExtraHeaderName("HTTP-Referer") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Request-Id") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Monkey"),
            "net1137 headers: ordinary extra headers still allowed (guard)");

        // G6: Ask redirect missed curly-apostrophe negation and
        // why-questions, and a contrasted second imperative
        // ("do not build X, but build Y") escaped the redirect.
        check(AgentModePolicy.AskBuildRedirect(
                  "Don’t build a database; explain sorting instead.") == null,
            "net1137 ask redirect: curly-apostrophe negation honoured");
        check(AgentModePolicy.AskBuildRedirect(
                  "Why build a database for this?") == null,
            "net1137 ask redirect: why-question answered, not redirected");
        check(AgentModePolicy.AskBuildRedirect(
                  "Do not build a database, but build a table instead.") != null,
            "net1137 ask redirect: contrasted build still redirected");
        check(AgentModePolicy.AskBuildRedirect(
                  "Build a database for sales.") != null &&
              AgentModePolicy.AskBuildRedirect(
                  "Explain how to build a table.") == null,
            "net1137 ask redirect: plain build/question unchanged (guard)");

        // G7: mode Parse loosened "Ask mode" / fa Q&A name to Plan
        // (writes with confirmation) instead of Ask.
        check(AgentModePolicy.Parse("Ask mode") == AgentMode.Ask &&
              AgentModePolicy.Parse("پرسش و پاسخ") == AgentMode.Ask &&
              AgentModePolicy.Parse("حالت برنامه") == AgentMode.Plan &&
              AgentModePolicy.Parse("Plan mode") == AgentMode.Plan &&
              AgentModePolicy.Parse("Edit mode") == AgentMode.Edit,
            "net1137 mode parse: display-name variants round-trip");
        check(AgentModePolicy.Parse("2") == AgentMode.Plan &&
              AgentModePolicy.Parse("Full access") == AgentMode.Edit,
            "net1137 mode parse: numeric/full-access unchanged (guard)");

        // G8: max-tokens param memory keyed endpoints without the
        // query (api-version tenants poisoned each other) and grew
        // without bound.
        MaxTokensParamMemory.ForgetAll();
        MaxTokensParamMemory.Flip(
            "https://host.example/v1?api-version=2024", "model-a");
        check(MaxTokensParamMemory.UseCompletionTokens(
                  "https://host.example/v1?api-version=2024", "model-a") &&
              !MaxTokensParamMemory.UseCompletionTokens(
                  "https://host.example/v1?api-version=2025", "model-a"),
            "net1137 cap memory: query distinguishes endpoints");
        for (int i = 0; i < 600; i++)
            MaxTokensParamMemory.Flip(
                "https://host.example/v1", "model-" + i);
        check(!MaxTokensParamMemory.UseCompletionTokens(
                  "https://host.example/v1?api-version=2024", "model-a"),
            "net1137 cap memory: learned set is bounded");
        MaxTokensParamMemory.ForgetAll();

        // G9: OpenAI refusal content part was skipped as a
        // non-text part, losing the refusal answer and letting it
        // splice in after a terminal marker.
        check(ProviderProtocol.ExtractOpenAiContent(JArray.Parse(
                  "[{\"type\":\"refusal\",\"refusal\":\"I cannot\"}]")) ==
                  "I cannot",
            "net1137 content: refusal part text extracted");
        check(ProviderProtocol.ChunkHasPayload(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":[" +
                  "{\"type\":\"refusal\",\"refusal\":\"I cannot\"}]}}]}")),
            "net1137 chunk payload: refusal part counts");
        check(ProviderProtocol.ExtractOpenAiContent(JArray.Parse(
                  "[{\"type\":\"thinking\",\"text\":\"secret\"}]")) == null,
            "net1137 content: thinking part still excluded (guard)");

        // G10: key merge treated an emptied key as a present value
        // (cleared key resurrected / blocked the other host), and
        // spaced privacy enum names fell back to local-wins,
        // loosening the other host's LocalOnly.
        var mergedKeys = SettingsMerge.MergeKeys(
            new Dictionary<string, string> { { "gemini", "old" } },
            new Dictionary<string, string> { { "gemini", "" } },
            new Dictionary<string, string> { { "gemini", "new" } });
        check(!mergedKeys.ContainsKey("gemini"),
            "net1137 key merge: emptied key is a deletion");
        var mergedPrivacy = SettingsMerge.MergeSettings(
            JObject.Parse("{\"Privacy\":2}"),
            JObject.Parse("{\"Privacy\":\"Cloud allowed\"}"),
            JObject.Parse("{\"Privacy\":\"Local only\"}"));
        check(mergedPrivacy["Privacy"].Type == JTokenType.Integer &&
              (int)mergedPrivacy["Privacy"] == 0,
            "net1137 settings merge: spaced privacy names most-restrictive");

        // G11: Models/SavedModels 100-provider cap dropped the
        // first entries, including the selected provider's model.
        var cappedSettings = OmnixSettings.CreateDefaults();
        cappedSettings.SelectedProviderId = "kilo";
        cappedSettings.Models =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            { { "kilo", "model-x" } };
        cappedSettings.SavedModels =
            new Dictionary<string, List<string>>(
                StringComparer.OrdinalIgnoreCase)
            { { "kilo", new List<string> { "model-x" } } };
        for (int i = 0; i < 100; i++)
        {
            cappedSettings.Models["junk" + i] = "m";
            cappedSettings.SavedModels["junk" + i] =
                new List<string> { "m" };
        }
        cappedSettings.ClampLimits();
        check(cappedSettings.Models.Count == 100 &&
              cappedSettings.Models.ContainsKey("kilo") &&
              cappedSettings.SavedModels.ContainsKey("kilo"),
            "net1137 settings cap: selected provider survives cap");
    }
}
