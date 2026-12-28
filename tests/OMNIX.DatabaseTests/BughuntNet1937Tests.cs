using System.Linq;
using OMNIX.Core.Context;
using OMNIX.Core.Security;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;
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

// ---- Lane-side counterpart (post-freeze net lane, same cycle name,
// different checks): kept whole as BughuntNet1937LaneTests so neither side's
// checks are lost in the merge. ----

// Provider/mode/settings bug-hunt lane (2026-12-24 19:37): selected
// provider/model never silently substituted, privacy gate fails
// closed, Ask sends no tool-loop history, stored keys and handoff
// temp files are never silently dropped/orphaned.
public static class BughuntNet1937LaneTests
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
            var result = new byte[protectedBytes.Length - 1];
            for (int i = 0; i < result.Length; i++)
                result[i] = (byte)(protectedBytes[i + 1] ^ 0x5A);
            return result;
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }

    private static string Source(params string[] parts)
    {
        string path = RepoRoot();
        foreach (string part in parts) path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    private static int Count(string text, string needle)
    {
        int count = 0, at = 0;
        while ((at = text.IndexOf(needle, at, StringComparison.Ordinal)) >= 0)
        { count++; at += needle.Length; }
        return count;
    }

    public static void Run(Action<bool, string> check)
    {
        // ---- Endpoint classification ----
        // Superseded by net0507 (later): RFC 6761 .localhost is
        // loopback and LocalOnly shares EndpointPolicy classification,
        // so models.localhost accepted by Detect/Test is local in chat.
        check(EndpointPolicy.Classify("evil.localhost") == EndpointClass.Loopback &&
              EndpointPolicy.Classify("a.b.localhost") == EndpointClass.Loopback,
            "net1937: *.localhost is loopback (RFC6761, net0507)");
        check(EndpointPolicy.Classify("localhost") == EndpointClass.Loopback &&
              EndpointPolicy.Classify("100.101.102.103") == EndpointClass.PrivateLan,
            "net1937: exact localhost loopback; CGNAT/Tailscale stays LAN");

        // ---- Invalid-base64 protected key preserved, not dropped ----
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-net1937-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var dto = new JObject
            {
                ["settings"] = new JObject(),
                ["protectedKeys"] = new JObject
                {
                    ["groq"] = "!!!not-base64!!!"
                }
            };
            string path = Path.Combine(dir, "settings.dat");
            File.WriteAllText(path, "OMNIXS01" + dto.ToString());
            using (var manager = new SettingsManager(path, false,
                       new FakeProtector()))
            {
                check(manager.GetApiKey("groq") == null,
                    "net1937: invalid-base64 key unavailable this session");
                manager.SaveExplicit();
            }
            string saved = File.ReadAllText(path);
            JObject savedDto = JObject.Parse(saved.Substring(8));
            var keys = savedDto["protectedKeys"] as JObject;
            check(keys != null && (string)keys["groq"] == "!!!not-base64!!!",
                "net1937: invalid-base64 ciphertext preserved across save");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }

        // ---- Handoff Save failure leaves no orphan .tmp ----
        string hdir = Path.Combine(Path.GetTempPath(),
            "omnix-net1937-handoff-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(hdir);
        try
        {
            string packetPath = Path.Combine(hdir, "packet.dat");
            Directory.CreateDirectory(packetPath); // Replace/Move must fail
            var store = new CrossAppHandoffStore(packetPath);
            var now = DateTime.UtcNow;
            bool ok = store.Save(new CrossAppHandoffPacket
            {
                Id = "t1937", SourceHost = "Excel", DocumentName = "a.xlsx",
                Body = "hello", CreatedUtc = now,
                ExpiresUtc = now.AddMinutes(5)
            });
            check(!ok && Directory.GetFiles(hdir, "*.tmp").Length == 0,
                "net1937: failed handoff save cleans its temp file");
        }
        finally { try { Directory.Delete(hdir, true); } catch { } }

        // ---- Source contracts for gateway files outside this slice ----
        string privacy = Source("src", "OMNIX.Core", "AiGateway",
            "PrivacyGate.cs");
        string gateway = Source("src", "OMNIX.Core", "AiGateway",
            "AiGateway.cs");
        string cerebras = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "CerebrasAdapter.cs");
        string client = Source("src", "OMNIX.Core", "AiGateway", "Http",
            "OpenAiCompatibleClient.cs");

        // Stronger since net0837: PreferLocal no longer substitutes
        // at all and the dormant helper is deleted, not just uncalled
        // from LocalOnly.
        check(!privacy.Contains("ResolveAvailableLocal") &&
              privacy.Contains("PreferLocalWhenAvailable") &&
              privacy.Contains("return selectedLocal;"),
            "net1937: LocalOnly/PreferLocal never substitute a provider");
        check(!privacy.Contains("provider == null || provider.Info.Kind == ProviderKind.Local) return;") &&
              privacy.Contains("provider == null || provider.Info == null"),
            "net1937: privacy gate fails closed on null provider");
        string[] advice =
        {
            "Switch to a local AI provider", "Use a local AI provider",
            "Use a Vision-capable provider",
            "Load a multimodal local model in Ollama",
            "Choose a multimodal local model"
        };
        check(!advice.Any(a => privacy.Contains(a) ||
                               gateway.Contains(a) ||
                               cerebras.Contains(a)),
            "net1937: no switch-provider/model advice in gateway errors");
        check(gateway.Contains("pinnedProvider") &&
              Count(gateway, "_router.Resolve(") == 1 &&
              Count(gateway, "_router.BuildCredentials(") == 1,
            "net1937: provider+credentials pinned for the whole request");
        check(gateway.Contains("IsToolLoopHistoryText"),
            "net1937: Ask history filters tool-loop turns");
        check(!gateway.Contains("PrivacyImageSendProbe = () => true") &&
              gateway.Contains("IsSessionApproved"),
            "net1937: image-send probe reflects real privacy approval");
        check(Count(gateway, "toolExecutor.Execution.NextAction()") == 1 &&
              gateway.Contains("NextActionOrEmpty(ToolExecutor") &&
              gateway.Contains("execution != null"),
            "net1937: repair paths never dereference null toolExecutor");
        check(!client.Contains("existing.EndsWith(fragment") &&
              !client.Contains("existing.StartsWith(fragment"),
            "net1937: MergeLabel never swallows a legit fragment");
        check(privacy.Contains("default:") &&
              privacy.Contains("is not a known provider"),
            "net1937: BuildCredentials rejects unknown provider loudly");
        // Pin refreshed net0137d27: legacy decode now
        // appends ArgumentText(messageLegacy["arguments"])
        // via AppendToolArguments (syntactically closed,
        // sentinel on scalar args); old bare statement gone.
        check(client.Contains(
                  "AppendToolArguments(legacyAcc, ArgumentText(") &&
              client.Contains("messageLegacy[\"arguments\"]"),
            "net1937: legacy function_call decode is syntactically closed");
        check(AgentModePolicy.IsToolLoopHistoryText(
                  "OMNIX TOOL RESULT: rows=3") &&
              AgentModePolicy.IsToolLoopHistoryText(
                  "OMNIX RUNTIME MUTATION REQUIRED: x") &&
              !AgentModePolicy.IsToolLoopHistoryText(
                  "What is a pivot table?") &&
              !AgentModePolicy.IsToolLoopHistoryText(null),
            "net1937: tool-loop history predicate exact");
    }
}
