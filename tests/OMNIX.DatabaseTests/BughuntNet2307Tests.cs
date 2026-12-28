using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Security;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Provider/mode/settings bug-hunt lane (2026-12-24 23:07). Mocked shapes
// only; no live provider calls, no real keys.
public static class BughuntNet2307Tests
{
    private sealed class FakeProtector : ISettingsProtector
    {
        public byte[] Protect(byte[] plain)
        {
            var result = new byte[plain.Length + 1];
            result[0] = 0xA5;
            for (int i = 0; i < plain.Length; i++)
                result[i + 1] = (byte)(plain[i] ^ 0x5A);
            return result;
        }
        public byte[] Unprotect(byte[] protectedBytes)
        {
            if (protectedBytes == null || protectedBytes.Length == 0 ||
                protectedBytes[0] != 0xA5)
                throw new InvalidDataException("bad blob");
            var result = new byte[protectedBytes.Length - 1];
            for (int i = 0; i < result.Length; i++)
                result[i] = (byte)(protectedBytes[i + 1] ^ 0x5A);
            return result;
        }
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

    private static List<string> Sse(string text)
    {
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(text)))
            return SseLineReader.ReadDataLines(ms, CancellationToken.None).ToList();
    }

    public static void Run(Action<bool, string> check)
    {
        // ---- BaseAgentMode must read the integer enum token ----
        // SettingsJson serializes AgentMode as a number; the salvaged
        // (string) cast threw, so a failed mode-loosening save never
        // reverted and Full access stayed live in memory.
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-net2307-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "settings.dat");
            using (var manager = new SettingsManager(path, false,
                       new FakeProtector()))
            {
                manager.Settings.AgentMode = AgentMode.Ask;
                manager.Save();
                check(manager.LastSaveSucceeded &&
                      manager.BaseAgentMode == AgentMode.Ask,
                    "net2307: BaseAgentMode reads integer Ask token");
                manager.Settings.AgentMode = AgentMode.Edit;
                manager.Save();
                check(manager.BaseAgentMode == AgentMode.Edit,
                    "net2307: BaseAgentMode reads integer Edit token");
            }
            // ---- Corrupt settings.dat fails safe to Ask ----
            File.WriteAllText(path, "OMNIXS01{not json");
            using (var manager = new SettingsManager(path, false,
                       new FakeProtector()))
            {
                check(manager.Settings.AgentMode == AgentMode.Ask &&
                      manager.Settings.Privacy ==
                          PrivacyMode.AskBeforeSending,
                    "net2307: corrupt settings fail safe to Ask mode");
            }
        }
        finally { try { Directory.Delete(dir, true); } catch { } }

        // ---- Pending switch with unknown provider drops whole switch ----
        var pending = OmnixSettings.CreateDefaults();
        pending.SelectedProviderId = "groq";
        pending.Models = new Dictionary<string, string>
            { { "groq", "chosen-model" } };
        pending.PendingProviderId = "bogus-provider";
        pending.PendingModel = "foreign-model";
        bool changed = ModelSelfAccess.ApplyPending(pending);
        check(changed && pending.SelectedProviderId == "groq" &&
              pending.Models["groq"] == "chosen-model" &&
              pending.PendingProviderId == null &&
              pending.PendingModel == null,
            "net2307: unknown pending provider drops switch, model kept");
        // Model-only pending (no provider) still applies to selected.
        pending.PendingModel = "next-model";
        ModelSelfAccess.ApplyPending(pending);
        check(pending.Models["groq"] == "next-model",
            "net2307: model-only pending still applies");
        // Known provider + model applies as before.
        pending.PendingProviderId = "gemini";
        pending.PendingModel = "gemini-x";
        ModelSelfAccess.ApplyPending(pending);
        check(pending.SelectedProviderId == "gemini" &&
              pending.Models["gemini"] == "gemini-x",
            "net2307: known pending provider switch applies");

        // ---- Error trailer after clean terminal keeps the answer ----
        var tracker = new ProviderStreamTracker();
        Newtonsoft.Json.Linq.JObject chunk;
        tracker.Observe(
            "{\"choices\":[{\"delta\":{\"content\":\"hi\"}," +
            "\"finish_reason\":\"stop\"}]}", out chunk);
        check(tracker.Observe(
                  "{\"error\":{\"message\":\"cleanup\"}}", out chunk) ==
              ProviderStreamEvent.Terminal && tracker.IsComplete,
            "net2307: error trailer after terminal is not fatal");
        var early = new ProviderStreamTracker();
        check(early.Observe("{\"error\":{\"message\":\"boom\"}}",
                  out chunk) == ProviderStreamEvent.Error,
            "net2307: error before terminal stays an error");

        // ---- Mislabeled content type: raw JSON on the SSE path ----
        var raw = Sse("{\"choices\":[{\"message\":{\"content\":\"x\"}}]}\n");
        check(raw.Count == 1 && raw[0].StartsWith("{"),
            "net2307: raw JSON line on SSE path is not discarded");
        var pretty = Sse("{\n  \"choices\": [\n    {\"message\": " +
                         "{\"content\": \"x\"}}\n  ]\n}\n");
        check(pretty.Count == 1 &&
              ProviderProtocol.ParseObjectBounded(pretty[0]) != null,
            "net2307: pretty raw JSON on SSE path stays whole");
        var ndjson = Sse("{\"a\":1}\n{\"b\":2}\n");
        check(ndjson.Count == 2,
            "net2307: NDJSON lines on SSE path each dispatch");
        var normal = Sse("data: {\"a\":1}\n\ndata: [DONE]\n\n");
        check(normal.Count == 2 && normal[1] == "[DONE]",
            "net2307: normal SSE unchanged by raw-JSON sniffing");
        // Multi-line SSE event in many small lines still completes.
        var sb = new StringBuilder();
        sb.Append("data: {\"text\":\"");
        for (int i = 0; i < 2000; i++) sb.Append("data: xxxxxxxxxx\n");
        sb.Append("data: \"}\n\n");
        var many = Sse(sb.ToString());
        check(many.Count == 1 &&
              ProviderProtocol.ParseObjectBounded(many[0]) != null,
            "net2307: many-line SSE event completes whole");

        // ---- Retry-After: escaped message mention is not a field ----
        check(ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"message\":\"quota; " +
                  "\\\"retry_after\\\": 5\"}}") == null,
            "net2307: escaped retry_after in message not honored");
        check(ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"retry_after\":5}}") == 5,
            "net2307: real retry_after field honored");

        // ---- Wildcard-DNS metadata: dashed prefix / dashed IPv6 ----
        check(EndpointPolicy.IsMetadataHost(
                  "www-169-254-169-254.sslip.io") &&
              EndpointPolicy.IsMetadataHost(
                  "169-254-169-254-app.nip.io") &&
              EndpointPolicy.IsMetadataHost("fd00-ec2--254.sslip.io") &&
              EndpointPolicy.IsMetadataHost("fe80--1.sslip.io"),
            "net2307: dashed wildcard-DNS metadata hosts blocked");
        check(!EndpointPolicy.IsMetadataHost(
                  "www-203-0-113-7.sslip.io") &&
              !EndpointPolicy.IsMetadataHost(
                  "my-app-server.example.com") &&
              !EndpointPolicy.IsMetadataHost("::1"),
            "net2307: public dashed names and ::1 not blocked");

        // ---- Source-level guards for UI/executor paths ----
        string executor = Source("src", "OMNIX.Core", "Tools",
            "ToolExecutor.cs");
        check(executor.Contains("save_failed_rolled_back") &&
              executor.Contains("LastSaveSucceeded"),
            "net2307: settings change rolls back on save failure");
        string settingsView = Source("src", "OMNIX.Core", "Ui", "Views",
            "SettingsView.xaml.cs");
        check(settingsView.Contains("_displayIsFallback") &&
              settingsView.Contains("!_displayIsFallback"),
            "net2307: fallback display never persisted as selection");
        string client = Source("src", "OMNIX.Core", "AiGateway", "Http",
            "OpenAiCompatibleClient.cs");
        check(client.Contains("catch (IOException ex)") &&
              client.Contains("catch (JsonException)") &&
              client.Contains("postTerminalTrailers"),
            "net2307: mid-body reset is network, trailers bounded");
        string gateway = Source("src", "OMNIX.Core", "AiGateway",
            "AiGateway.cs");
        check(gateway.Contains("roundBudgetMs") &&
              gateway.Contains("roundClock"),
            "net2307: round bound extends over retry wait");
        string privacy = Source("src", "OMNIX.Core", "AiGateway",
            "PrivacyGate.cs");
        check(privacy.Contains("pinnedBaseUrl") &&
              gateway.Contains("providerCredentials.BaseUrl") &&
              !gateway.Contains("endpointConfig.BaseUrl"),
            "net2307: privacy consent describes pinned destination");
        string resilience = Source("src", "OMNIX.Core", "AiGateway",
            "Resilience.cs");
        check(resilience.Contains("beforeRetryAsync") &&
              gateway.Contains("PrivacyGate: tightened"),
            "net2307: retry resend re-validates privacy");
        string diagnostics = Source("src", "OMNIX.Core", "AiGateway",
            "ProviderDiagnostics.cs");
        check(!diagnostics.Contains("Select a local provider"),
            "net2307: no switch-provider advice in diagnostics");
        string managerSrc = Source("src", "OMNIX.Core", "Settings",
            "SettingsManager.cs");
        int saveCoreAt = managerSrc.IndexOf("private bool SaveCore",
            StringComparison.Ordinal);
        string saveCoreHead = saveCoreAt >= 0
            ? managerSrc.Substring(saveCoreAt,
                Math.Min(600, managerSrc.Length - saveCoreAt)) : "";
        check(saveCoreHead.Contains("_lastSaveSucceeded = false;") &&
              saveCoreHead.IndexOf("_lastSaveSucceeded = false;",
                  StringComparison.Ordinal) <
              saveCoreHead.IndexOf("if (_disposed)",
                  StringComparison.Ordinal),
            "net2307: disposed save cannot report stale success");
    }
}
