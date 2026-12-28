using System;
using System.Collections.Generic;
using System.IO;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Provider/mode/settings bug-hunt lane (2026-12-25 03:07). Mocked shapes
// only; no live provider calls, no real keys.
public static class BughuntNet0307Tests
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

    private static int KeptCalls(params string[][] chunks)
    {
        var deduper = new ToolCallChunkDeduper();
        int kept = 0;
        foreach (string[] chunk in chunks)
        {
            deduper.BeginChunk();
            foreach (string call in chunk)
                if (!deduper.IsDuplicate(call, "{}")) kept++;
            deduper.EndChunk();
        }
        return kept;
    }

    public static void Run(Action<bool, string> check)
    {
        // A,B,A: identical call after a different one is legitimate;
        // cumulative resend (A then A,B then A,B,C) dedupes; identical
        // calls inside one chunk are parallel and kept.
        check(KeptCalls(new[] { "a" }, new[] { "b" }, new[] { "a" }) == 3,
            "net0307 A,B,A tool calls all kept");
        check(KeptCalls(new[] { "a" }, new[] { "a", "b" },
                  new[] { "a", "b", "c" }) == 3,
            "net0307 cumulative tool-call resend deduped");
        check(KeptCalls(new[] { "a", "a" }) == 2 &&
              KeptCalls(new[] { "a" }, new[] { "a" }) == 1,
            "net0307 same-chunk parallel kept, terminal repeat dropped");
        string gemini = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "GeminiAdapter.cs");
        string ollama = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "OllamaAdapter.cs");
        check(gemini.Contains("ToolCallChunkDeduper") &&
              ollama.Contains("ToolCallChunkDeduper") &&
              !gemini.Contains("callsBeforeChunk") &&
              !ollama.Contains("callsBeforeChunk"),
            "net0307 gemini/ollama wire chunk deduper");

        // Learned max-tokens parameter: survives client recreation
        // (process-wide), keyed by endpoint+model so another model or
        // endpoint is not poisoned.
        MaxTokensParamMemory.ForgetAll();
        check(!MaxTokensParamMemory.UseCompletionTokens("https://x/v1", "m1") &&
              MaxTokensParamMemory.Flip("https://x/v1", "m1") &&
              MaxTokensParamMemory.UseCompletionTokens("https://x/v1/", "m1") &&
              !MaxTokensParamMemory.UseCompletionTokens("https://x/v1", "m2") &&
              !MaxTokensParamMemory.UseCompletionTokens("https://y/v1", "m1"),
            "net0307 max-tokens memory endpoint+model keyed");
        check(!MaxTokensParamMemory.Flip("https://x/v1", "m1"),
            "net0307 max-tokens memory flips back per model");
        MaxTokensParamMemory.ForgetAll();
        string client = Source("src", "OMNIX.Core", "AiGateway", "Http",
            "OpenAiCompatibleClient.cs");
        check(client.Contains("MaxTokensParamMemory.Flip") &&
              client.Contains("MaxTokensParamMemory.UseCompletionTokens"),
            "net0307 client uses learned max-tokens memory");

        // Anthropic default cap no longer truncates at 4096.
        check(ProviderProtocol.AnthropicDefaultMaxTokens >= 16384 &&
              client.Contains("AnthropicDefaultMaxTokens") &&
              !client.Contains(": 4096"),
            "net0307 anthropic default cap raised");

        // Mid-text cumulative divergence is dropped, not appended.
        var merger = new CumulativeDeltaMerger();
        string text = merger.Append("Hello brave ") +
                      merger.Append("Hello brave new world") +
                      merger.Append("Hello brave old world!!") +
                      merger.Append("Hello brave new world!") +
                      merger.Flush();
        check(text == "Hello brave new world!",
            "net0307 cumulative divergence not appended");
        var ordinary = new CumulativeDeltaMerger();
        check(ordinary.Append("Hello brave new world") +
              ordinary.Append(" and more") + ordinary.Flush() ==
              "Hello brave new world and more",
            "net0307 ordinary delta after cumulative still appends");

        // Pasted key in model field never leaks via read_omnix_settings.
        var settings = OmnixSettings.CreateDefaults();
        settings.SelectedProviderId = "custom";
        settings.Models = new Dictionary<string, string>
        {
            { "custom", "sk-" + "1234567890abcdefghij" },
            { "groq", "llama-3.3-70b-versatile" }
        };
        string read = ModelSelfAccess.ReadSettings(settings,
            id => false, "Excel", "auto");
        check(!read.Contains("sk-1234567890") &&
              read.Contains("llama-3.3-70b-versatile") &&
              read.Contains("redacted"),
            "net0307 pasted key redacted in read_omnix_settings");
        string error;
        check(ModelSelfAccess.Parse(
                  "{\"changes\":{\"model\":\"sk-" + "1234567890abcdefghij\"}}",
                  settings, "Excel", out error) == null,
            "net0307 key-like model change rejected");

        // Wiring checks for paths that need net48/WPF to execute.
        string gateway = Source("src", "OMNIX.Core", "AiGateway",
            "AiGateway.cs");
        check(gateway.Contains("tightened to Ask \" +") &&
              gateway.Contains("during retry wait"),
            "net0307 ask tightening stops retry resend");
        string privacy = Source("src", "OMNIX.Core", "AiGateway",
            "PrivacyGate.cs");
        check(!privacy.Contains("ResolveAvailableLocal(settings"),
            "net0307 prefer-local never substitutes selected provider");
        string custom = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "CustomOpenAiCompatibleAdapter.cs");
        check(custom.Contains("cp.Model") &&
              custom.Contains("Evidence is for the probed model only"),
            "net0307 stale vision evidence not trusted for new model");
        string executor = Source("src", "OMNIX.Core", "Tools",
            "ToolExecutor.cs");
        string manager = Source("src", "OMNIX.Core", "Settings",
            "SettingsManager.cs");
        check(manager.Contains("BasePrivacy") &&
              manager.Contains("BaseVisionOverride") &&
              executor.Contains("BasePrivacy") &&
              executor.Contains("BaseVisionOverride"),
            "net0307 rollback keeps remote privacy/vision tightening");
    }
}
