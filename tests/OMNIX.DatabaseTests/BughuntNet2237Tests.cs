using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;

// Provider/mode/settings bug-hunt lane (2026-12-24 22:37). Mocked shapes
// only; no live provider calls, no real keys.
public static class BughuntNet2237Tests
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

    private static int Count(string haystack, string needle)
    {
        int count = 0, at = 0;
        while ((at = haystack.IndexOf(needle, at, StringComparison.Ordinal)) >= 0)
        { count++; at += needle.Length; }
        return count;
    }

    public static void Run(Action<bool, string> check)
    {
        // ---- Suspected: Net2037 double registration in the full suite ----
        // Running the same suite twice doubles its checks in the reported
        // pass count and wastes CI time; every suite registers once in
        // the full (no-args) run. Subset filters above it may repeat.
        string program = Source("tests", "OMNIX.DatabaseTests", "Program.cs");
        int fullAt = program.IndexOf("PlanOrchestrationTests.Run",
            StringComparison.Ordinal);
        string full = fullAt >= 0 ? program.Substring(fullAt) : "";
        check(Count(full, "Net2037ProviderTests.Run") == 1,
            "net2237: Net2037ProviderTests registered once in full suite");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string duplicate = null;
        foreach (Match m in Regex.Matches(full,
                     @"(?m)^\s+(\w+)\.Run\("))
        {
            if (!seen.Add(m.Groups[1].Value)) { duplicate = m.Groups[1].Value; break; }
        }
        check(duplicate == null,
            "net2237: no suite registered twice in full run" +
            (duplicate == null ? "" : " (dup: " + duplicate + ")"));

        // ---- Suspected: SettingsChanged subscription accumulation ----
        // AiGateway is per-workspace (one per pane/document). An anonymous
        // handler on the process-wide SettingsManager singleton captures
        // the gateway forever: every opened document leaks a gateway and
        // every ApiKeys change resets health on all dead gateways.
        string gateway = Source("src", "OMNIX.Core", "AiGateway", "AiGateway.cs");
        string controller = Source("src", "OMNIX.Core", "Ui",
            "WorkspaceController.cs");
        check(gateway.Contains("class AiGateway : IDisposable") &&
              gateway.Contains("SettingsChanged -= OnSettingsChanged") &&
              !gateway.Contains("SettingsChanged += (sender, args)"),
            "net2237: AiGateway unsubscribes its named SettingsChanged handler");
        check(controller.Contains("_gateway.Dispose()"),
            "net2237: WorkspaceController.Dispose disposes its gateway");

        // ---- Settings ids: whitespace must not break the selection ----
        // Models keys/values are trimmed on normalize, but the selected /
        // pending / preferred provider ids were only capped: a hand-edited
        // or synced " gemini " resolved to no provider at all ("not
        // registered") while the model map held "gemini". Same for the
        // Cloudflare account id (identity vs credentials disagreed) and
        // the endpoint model/apiType fallbacks.
        var settings = OmnixSettings.CreateDefaults();
        settings.SelectedProviderId = "  gemini  ";
        settings.PendingProviderId = " groq ";
        settings.PreferredLocalProviderId = " ollama ";
        settings.CloudflareAccountId = " 0123456789abcdef0123456789abcdef ";
        settings.CustomProvider = new CustomProviderConfig
        {
            Name = " Mine ",
            BaseUrl = " https://example.com/v1 ",
            Model = " model-a ",
            ApiType = " Anthropic "
        };
        settings.ClampLimits();
        check(settings.SelectedProviderId == "gemini" &&
              settings.PendingProviderId == "groq" &&
              settings.PreferredLocalProviderId == "ollama" &&
              settings.CloudflareAccountId ==
                  "0123456789abcdef0123456789abcdef",
            "net2237: provider/account ids trimmed by ClampLimits");
        check(settings.CustomProvider.Model == "model-a" &&
              settings.CustomProvider.ApiType == "Anthropic" &&
              settings.CustomProvider.BaseUrl == "https://example.com/v1",
            "net2237: endpoint model/apiType/baseUrl trimmed by ClampLimits");

        // ---- Privacy consent label must identify the destination ----
        // IdentityFor re-asks when scheme/port/account change, but the
        // label showed only the host (custom) or bare name (Cloudflare):
        // http://host:1234 and https://host:9999, or two Cloudflare
        // accounts, produced identical consent prompts.
        string privacy = Source("src", "OMNIX.Core", "AiGateway",
            "PrivacyGate.cs");
        check(privacy.Contains("uri.Scheme") && privacy.Contains("uri.Port"),
            "net2237: privacy consent label carries scheme and port");
        // Method-scoped (net0837: fixed 1600-char window went stale
        // when path labelling grew the method; behaviour was present).
        int labelAt = privacy.IndexOf("private static string DestinationLabel",
            StringComparison.Ordinal);
        int labelEnd = labelAt >= 0 ? privacy.IndexOf(
            "public bool IsSessionApproved", labelAt,
            StringComparison.Ordinal) : -1;
        string labelBody = labelAt >= 0 && labelEnd > labelAt
            ? privacy.Substring(labelAt, labelEnd - labelAt) : "";
        check(labelBody.Contains("CloudflareAccountId"),
            "net2237: privacy consent label identifies Cloudflare account");
        // ---- Retry wait must not be killed by the stream watchdog ----
        // BeginAttempt ran only after RetryPolicy's delay, so a 30s
        // Retry-After wait could cross the 90s first-token / 75s stall
        // bound set by attempt 1 and the earned retry never sent.
        var progress = new StreamProgress();
        progress.Observe("chunk");
        long beforeWait = DateTime.UtcNow.Ticks;
        progress.BeginRetryWait(30000);
        check(!progress.SawChunk &&
              progress.LastChunkTicks >=
                  beforeWait + TimeSpan.FromSeconds(29).Ticks,
            "net2237: retry wait extends stall clock by the delay");
        string resilience = Source("src", "OMNIX.Core", "AiGateway",
            "Resilience.cs");
        check(Count(resilience, "onRetryWait") >= 3,
            "net2237: retry wait announced on every retry path");
        string gatewaySrc = Source("src", "OMNIX.Core", "AiGateway",
            "AiGateway.cs");
        check(gatewaySrc.Contains("BeginRetryWait"),
            "net2237: gateway extends watchdog clocks over retry wait");

        // ---- Post-terminal payload shapes the client consumes ----
        string[] trailers =
        {
            "{\"choices\":[{\"message\":{\"tool_calls\":[{\"id\":\"1\"}]}}]}",
            "{\"choices\":[{\"delta\":{\"refusal\":\"no\"}}]}",
            "{\"type\":\"content_block_start\",\"content_block\":" +
                "{\"type\":\"text\",\"text\":\"late\"}}",
            "{\"type\":\"content_block_delta\",\"delta\":" +
                "{\"type\":\"input_json_delta\",\"partial_json\":{\"a\":1}}}",
            "{\"type\":\"content_block_delta\",\"delta\":" +
                "{\"type\":\"thinking_delta\",\"thinking\":\"late\"}}"
        };
        bool allMalformed = true;
        foreach (string trailer in trailers)
        {
            var tracker = new ProviderStreamTracker();
            Newtonsoft.Json.Linq.JObject chunk;
            tracker.Observe(
                "{\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}",
                out chunk);
            if (tracker.Observe(trailer, out chunk) !=
                ProviderStreamEvent.Malformed)
                allMalformed = false;
        }
        check(allMalformed,
            "net2237: post-terminal payload shapes are malformed");

        // ---- Message-shaped final tool call after text deltas ----
        string client = Source("src", "OMNIX.Core", "AiGateway", "Http",
            "OpenAiCompatibleClient.cs");
        check(!client.Contains(
                  "string.IsNullOrEmpty(delta) && sb.Length == 0 &&") &&
              client.Contains("sb.Length == 0"),
            "net2237: final message tool_calls not gated on empty text");

        // ---- Whitespace catalog cursor/token ----
        string geminiAdapter = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "GeminiAdapter.cs");
        check(client.Contains("nextRaw.Trim()") &&
              client.Contains("cursorRaw.Trim()") &&
              geminiAdapter.Contains("nextTokenRaw.Trim()"),
            "net2237: catalog cursors/tokens trimmed before use");

        // ---- Duplicate catalog rows must not consume the cap ----
        string openRouter = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "OpenRouterAdapter.cs");
        string huggingFace = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "HuggingFaceAdapter.cs");
        check(openRouter.Contains("seenIds.Add(id)") &&
              huggingFace.Contains("seenBase.Add(id)"),
            "net2237: catalog duplicates gated before the model cap");

        // ---- Multi-line SSE event over 256K dispatched incomplete ----
        string big = new string('x', 300 * 1024);
        string sse = "data: {\"a\":\"" + big + "\"\n" +
                     "data: ,\"b\":1}\n\n";
        List<string> lines;
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(sse)))
            lines = SseLineReader.ReadDataLines(
                ms, CancellationToken.None).ToList();
        bool parses = false;
        try
        {
            parses = lines.Count == 1 &&
                ProviderProtocol.ParseObjectBounded(lines[0]) != null;
        }
        catch { }
        check(parses,
            "net2237: multi-line SSE event over 256K stays whole" +
            " (lines=" + lines.Count + " lens=" +
            string.Join(",", lines.Select(l => l.Length)) + ")");

        // ---- Settings hunter finds ----
        string settingsManager = Source("src", "OMNIX.Core", "Settings",
            "SettingsManager.cs");
        check(Count(settingsManager, "RebasePendingSnapshot") >= 3,
            "net2237: queued save rebased on cross-host reload");
        string settingsView = Source("src", "OMNIX.Core", "Ui", "Views",
            "SettingsView.xaml.cs");
        // Block-scoped (net0837: fixed 500-char window went stale by
        // 5 chars of comment; behaviour was present).
        int unkeepAt = settingsView.IndexOf(
            "settings.Models[_displayedProviderId] = \"\";",
            StringComparison.Ordinal);
        int unkeepEnd = unkeepAt >= 0 ? settingsView.IndexOf(
            "SettingsManager.Instance.QueueSave();", unkeepAt,
            StringComparison.Ordinal) : -1;
        string unkeepBody = unkeepAt >= 0 && unkeepEnd > unkeepAt
            ? settingsView.Substring(unkeepAt, unkeepEnd - unkeepAt) : "";
        check(unkeepBody.Contains(".Model = \"\""),
            "net2237: unkeep clears endpoint model fallback too");
        int setKeyAt = settingsView.IndexOf(
            "SettingsManager.Instance.SetApiKey(_displayedProviderId, key);",
            StringComparison.Ordinal);
        int visionClearAt = settingsView.IndexOf(
            "cfg.SupportsVision = null;", StringComparison.Ordinal);
        check(visionClearAt >= 0 && setKeyAt >= 0 &&
              visionClearAt < setKeyAt,
            "net2237: vision evidence cleared before key save persists");
        string toolExecutor = Source("src", "OMNIX.Core", "Tools",
            "ToolExecutor.cs");
        check(toolExecutor.Contains("staleSettingsConfirmation") ||
              toolExecutor.Contains("settings changed while confirmation"),
            "net2237: settings confirmation revalidated after dialog");
        string chatView = Source("src", "OMNIX.Core", "Ui", "Views",
            "ChatView.xaml.cs");
        check(!chatView.Contains("SaveExplicit()"),
            "net2237: mode/theme clicks use routine Save, not explicit");
        check(chatView.Contains("BaseAgentMode") &&
              settingsManager.Contains("BaseAgentMode"),
            "net2237: mode save-failure revert respects remote base mode");

    }
}