using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;

// Provider/agent/settings bug-hunt lane (2026-12-23 19:37): pinned
// provider/model, settings save failure honesty, scalar tool args,
// shared repair budget, no resend after invisible chunks, native-tool
// rejection narrowing, post-terminal stream payload, catalog paging,
// Retry-After ms in body, semantic health success, test gate transfer.
// Source contracts where WPF/live providers cannot run here.
public static class BughuntNet1937Tests
{
    private static string Source(params string[] parts)
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
            dir = dir.Parent;
        string path = dir == null ? Directory.GetCurrentDirectory() : dir.FullName;
        foreach (string part in parts) path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    public static void Run(Action<bool, string> check)
    {
        string gateway = Source("src", "OMNIX.Core", "AiGateway", "AiGateway.cs");
        check(gateway.Contains("pinnedProvider") &&
              gateway.Contains("pinnedCredentials") &&
              gateway.Contains("switching to LocalOnly mid-request") &&
              !gateway.Contains("IProviderAdapter provider = _router.Resolve"),
            "net1937: provider/model/endpoint/privacy pinned per request");

        string executor = Source("src", "OMNIX.Core", "Tools", "ToolExecutor.cs");
        check(executor.Contains("LastSaveSucceeded") &&
              executor.Contains("nothing was applied or verified") &&
              executor.Contains("save_failed"),
            "net1937: update_settings save failure is not verified success");

        string gemini = Source("src", "OMNIX.Core", "AiGateway", "Adapters", "GeminiAdapter.cs");
        string ollama = Source("src", "OMNIX.Core", "AiGateway", "Adapters", "OllamaAdapter.cs");
        string client = Source("src", "OMNIX.Core", "AiGateway", "Http", "OpenAiCompatibleClient.cs");
        check(gemini.Contains("Present-but-non-object args") &&
              ollama.Contains("__MALFORMED_NATIVE_TOOL_ARGUMENTS__") &&
              client.Contains("NativeToolArgumentsJson"),
            "net1937: Gemini/Ollama/OpenAI scalar tool args are malformed, never {}");

        int kind = 0, total = RepairTurnBudget.MaxTotalRepairTurns;
        check(!RepairTurnBudget.TrySpend(ref kind, 3, ref total) && kind == 0 &&
              gateway.Contains("TrySpend(ref protocolRepairTurns") &&
              gateway.Contains("TrySpend(ref staleAskRepairTurns") &&
              gateway.Contains("TrySpend(ref failedWriteRepairTurns"),
            "net1937: raw-XML/stale-Ask/failed-write repairs share total budget");

        var progress = new StreamProgress();
        bool fresh = progress.AllowRetry;
        progress.Observe(null);
        check(fresh && progress.SawChunk && !progress.SawVisible &&
              !progress.AllowRetry &&
              gemini.Contains("sawDelta = true; onDelta(part)") &&
              ollama.Contains("sawDelta = true; onDelta(part)") &&
              client.Contains("sawChunk = true"),
            "net1937: invisible reasoning/tool chunk vetoes resend");

        check(!ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "{\"error\":{\"message\":\"context length exceeded near tool_call\"}}") &&
              !ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "invalid value: 'tools' history entry is malformed") &&
              ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "tools are not supported for this model") &&
              ProviderProtocol.LooksLikeNativeToolRejection(422,
                  "unknown parameter: tools"),
            "net1937: native-tool rejection needs explicit tool blame");

        var tracker = new ProviderStreamTracker();
        JObject chunk;
        tracker.Observe("{\"choices\":[{\"delta\":{\"content\":\"x\"},\"finish_reason\":\"length\"}]}",
            out chunk);
        var post = tracker.Observe(
            "{\"choices\":[{\"delta\":{\"reasoning_content\":\"more\"},\"finish_reason\":\"stop\"}]}",
            out chunk);
        check(post == ProviderStreamEvent.Malformed &&
              tracker.FinishReason == ProviderProtocol.FinishLength,
            "net1937: post-terminal reasoning rejected, finish not overwritten");

        check(gemini.Contains("seenTokens.Add(nextToken)") &&
              client.Contains("cursors.Add(") &&
              client.Contains("result_info.total_pages"),
            "net1937: Gemini token cycle stopped, Cloudflare total_pages honored");

        check(ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"retry_after_ms\":2500}}") == 3 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"retryAfterMs\":400}}") == 1 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"error\":{\"retry_after_ms\":2500}}")) == 3,
            "net1937: Retry-After milliseconds in body honored");

        check(gateway.Contains("semanticSuccess") &&
              gateway.Contains("FinishContentFilter") &&
              gateway.Contains("FinishEofUnverified"),
            "net1937: health success only after semantic check");

        string pipeline = Source("src", "OMNIX.Core", "AiGateway", "ModelTestPipeline.cs");
        check(pipeline.Contains("registerAbandoned") &&
              pipeline.Contains("abandoned.ContinueWith"),
            "net1937: abandoned model probe keeps its semaphore slot");
    }
}
