using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Errors;
using OMNIX.Core.Security;
using OMNIX.Core.Settings;
using OMNIX.Core.Storage;

// Provider/settings/agent bug-hunt lane (2026-12-23 21:07): backlog
// from the 20:37 report — gateway live-switch-to-Ask rounds, provider
// pin from request start, probe verdict, Stop in modal, streaming
// embedded-error/NDJSON/Gemini safety/Retry-After body/Anthropic
// delta-no-index, unknown-prefix raw key preserved.
public static class BughuntNet2107Tests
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

    private sealed class MockProvider : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        public const string BaseUrl = "https://mock.invalid/v1";
        public MockProvider(Func<HttpRequestMessage, HttpResponseMessage> respond)
        { _respond = respond; }
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        { return Task.FromResult(_respond(request)); }
    }

    private static HttpResponseMessage Body(string body, string mediaType)
    {
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, mediaType)
        };
    }

    private static HttpResponseMessage Sse(params string[] dataLines)
    {
        var sb = new StringBuilder();
        foreach (string line in dataLines)
            sb.Append("data: ").Append(line).Append("\n\n");
        return Body(sb.ToString(), "text/event-stream");
    }

    private static ChatResponse Send(MockProvider mock,
        CustomApiMode mode = CustomApiMode.OpenAi)
    {
        var client = new OpenAiCompatibleClient(MockProvider.BaseUrl, "Mock",
            null, false, null, false, mode, mock);
        var request = new ChatRequest
        {
            SystemPrompt = "sys",
            History = new List<ChatTurn>(),
            UserTurn = new ChatTurn { Role = ChatRole.User, Text = "hello" },
            UseNativeTools = true
        };
        return client.SendAsync(request, "mock-key",
            "mock-model", d => { }, CancellationToken.None)
            .GetAwaiter().GetResult();
    }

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
            if (protectedBytes.Length == 0 || protectedBytes[0] != 0xA5)
                throw new InvalidOperationException("fake DPAPI failure");
            var result = new byte[protectedBytes.Length - 1];
            for (int i = 0; i < result.Length; i++)
                result[i] = (byte)(protectedBytes[i + 1] ^ 0x5A);
            return result;
        }
        public string ProtectText(string text)
        {
            return Convert.ToBase64String(
                Protect(Encoding.UTF8.GetBytes(text)));
        }
    }

    public static void Run(Action<bool, string> check)
    {
        string gateway = Source("src", "OMNIX.Core", "AiGateway", "AiGateway.cs");
        string dialogs = Source("src", "OMNIX.Core", "Ui", "Dialogs", "OmnixDialogs.cs");
        string controller = Source("src", "OMNIX.Core", "Ui", "WorkspaceController.cs");
        string executor = Source("src", "OMNIX.Core", "Tools", "ToolExecutor.cs");

        // ---- gateway live-switch-to-Ask rounds + provider pin ----
        // Provenance (NET3): pin comment respelled when the pin
        // moved ahead of deterministic/context phases; same
        // request-start pin, still before deterministic-first.
        int pinAt = gateway.IndexOf(
            "Provider/model/credentials pinned at request start",
            StringComparison.Ordinal);
        int deterministicAt = gateway.IndexOf("Deterministic-first for a clear",
            StringComparison.Ordinal);
        check(pinAt >= 0 && deterministicAt > pinAt &&
              gateway.Contains("pinError") &&
              gateway.Contains("mode_tightened_mid_request") &&
              gateway.Contains("mode_tightened_ask") &&
              gateway.Contains("agentMode != AgentMode.Ask") &&
              gateway.Contains("hostAdapter, ct).ConfigureAwait(true)"),
            "net2107: provider pinned at request start; Ask tightening ends rounds; preflight cancellable");

        // ---- Stop in modal ----
        check(dialogs.Contains("dialog_ctrl_c_stop") &&
              dialogs.Contains("dialog_stop_close") &&
              dialogs.Contains("CancellationToken ct, Action onStop") &&
              controller.Contains("ConfirmWritePreview(preview, token, StopStreaming)") &&
              controller.Contains("requestToken, StopStreaming") &&
              executor.Contains("Func<WritePreview, CancellationToken, Task<bool>>") &&
              executor.Contains("WriteConfirmation(preview, ct)"),
            "net2107: Stop/Ctrl+C closes modal safely with the request token");

        // ---- streaming embedded error shapes ----
        check(!ProviderProtocol.HasEmbeddedError(JObject.Parse(
                "{\"error\":{\"message\":null,\"code\":null},\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")) &&
              ProviderProtocol.HasEmbeddedError(JObject.Parse(
                "{\"detail\":{\"code\":429,\"message\":\"slow\"}}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                "{\"errors\":[{\"extensions\":{\"code\":503}}]}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                "{\"choices\":[{\"delta\":{\"error\":{\"code\":402}}}]}")) == 402,
            "net2107: all-null error is no error; detail/errors/delta.error embedded errors read");

        var tracker = new ProviderStreamTracker();
        JObject chunk;
        tracker.Observe(
            "{\"choices\":[{\"delta\":{\"content\":\"hi\"},\"finish_reason\":\"stop\"}]}",
            out chunk);
        var trailerEvent = tracker.Observe(
                "{\"choices\":[{\"delta\":{\"tool_calls\":null,\"function_call\":null}}],\"usage\":{}}",
                out chunk);
        check(trailerEvent != ProviderStreamEvent.Malformed &&
              trailerEvent != ProviderStreamEvent.Error &&
              tracker.Observe(
                  "{\"error\":{\"code\":503,\"message\":\"late\"}}",
                  out chunk) == ProviderStreamEvent.Terminal &&
              tracker.FinishReason == ProviderProtocol.FinishStop,
            "net2107: null-tool trailer + post-terminal error keep the completed answer");

        // SSE event: error name surfaces even without type/error fields.
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(
            "event: error\ndata: {\"message\":\"overloaded\",\"code\":503}\n\n")))
        {
            var lines = SseLineReader.ReadDataLines(ms, CancellationToken.None).ToList();
            var errorTracker = new ProviderStreamTracker();
            check(lines.Count == 1 &&
                  errorTracker.Observe(lines[0], out chunk) ==
                      ProviderStreamEvent.Error &&
                  errorTracker.LastErrorStatus == 503,
                "net2107: SSE event:error name reaches the tracker as an error");
        }

        // ---- NDJSON ----
        {
            var mock = new MockProvider(req => Body(
                "{\"choices\":[{\"delta\":{\"content\":\"Hel\"}}]}\n" +
                "{\"choices\":[{\"delta\":{\"content\":\"lo\"},\"finish_reason\":\"stop\"}]}\n",
                "application/x-ndjson"));
            var resp = Send(mock);
            check(resp.Text == "Hello" &&
                  resp.FinishReason == ProviderProtocol.FinishStop,
                "net2107: NDJSON OpenAI-compatible stream assembles, not truncated");
        }
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(
            "{\"choices\":[{\"delta\":{\"content\":\"x\"}}]}\n")))
        {
            var lines = SseLineReader.ReadDataLines(ms, CancellationToken.None).ToList();
            check(lines.Count == 1 && lines[0].Contains("\"choices\""),
                "net2107: bare NDJSON line on SSE reader is not dropped");
        }

        // ---- Gemini safety ----
        var blockTracker = new ProviderStreamTracker();
        check(blockTracker.Observe(
                "{\"promptFeedback\":{\"blockReason\":\"SAFETY\"}}",
                out chunk) == ProviderStreamEvent.Terminal &&
              blockTracker.FinishReason == ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.ExtractFinishReason(JObject.Parse(
                  "{\"promptFeedback\":{\"blockReason\":\"PROHIBITED_CONTENT\"}}")) ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.GeminiBlockReason(JObject.Parse(
                  "{\"promptFeedback\":{\"blockReason\":\"BLOCK_REASON_UNSPECIFIED\"}}")) == null &&
              ProviderProtocol.NormalizeFinishReason("FINISH_REASON_UNSPECIFIED") == null &&
              ProviderProtocol.NormalizeFinishReason("OTHER") ==
                  ProviderProtocol.FinishError,
            "net2107: Gemini blockReason is content_filter; unspecified is not terminal");
        var unspecifiedTracker = new ProviderStreamTracker();
        check(unspecifiedTracker.Observe(
                "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"hi\"}]},\"finishReason\":\"FINISH_REASON_UNSPECIFIED\"}]}",
                out chunk) == ProviderStreamEvent.Chunk &&
              !unspecifiedTracker.IsComplete,
            "net2107: FINISH_REASON_UNSPECIFIED does not end the stream");

        // ---- Retry-After body forms ----
        check(ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                "{\"error\":{\"code\":429,\"metadata\":{\"retry_after\":45}}}")) == 45 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"message\":\"Please retry in 30s\"}}") == 30 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "Rate limited. Try again in 2 minutes.") == 120 &&
              ProviderProtocol.BodyRetryAfterSeconds("Retry-After: 17") == 17,
            "net2107: nested/prose/plain Retry-After body forms read");
        var nestedTracker = new ProviderStreamTracker();
        nestedTracker.Observe(
            "{\"error\":{\"code\":429,\"message\":\"retry in 44s\"}}", out chunk);
        check(nestedTracker.LastRetryAfterSeconds == 44,
            "net2107: streaming embedded error keeps prose Retry-After");
        var timeoutEx = HttpStatusMapper.Map(
            504, "{\"retry_after\":90}", "Mock", null);
        check((timeoutEx.TechnicalDetails ?? "")
                .Contains("retry_after_seconds=90"),
            "net2107: 504 body Retry-After preserved");

        // ---- Anthropic delta-no-index + OpenAI same-index new id ----
        {
            var mock = new MockProvider(req => Sse(
                "{\"type\":\"content_block_start\",\"content_block\":{\"type\":\"tool_use\",\"id\":\"call-a\",\"name\":\"read_document_map\",\"input\":{}}}",
                "{\"type\":\"content_block_delta\",\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"{\\\"offset\\\":1}\"}}",
                "{\"type\":\"content_block_start\",\"content_block\":{\"type\":\"tool_use\",\"id\":\"call-b\",\"name\":\"read_office_access\",\"input\":{}}}",
                "{\"type\":\"content_block_delta\",\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"{}\"}}",
                "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"tool_use\"}}",
                "{\"type\":\"message_stop\"}"));
            var resp = Send(mock, CustomApiMode.Anthropic);
            check(resp.ToolCalls != null && resp.ToolCalls.Count == 2 &&
                  resp.ToolCalls[0].Name == "read_document_map" &&
                  resp.ToolCalls[0].ArgumentsJson == "{\"offset\":1}" &&
                  resp.ToolCalls[1].Name == "read_office_access",
                "net2107: two index-less Anthropic tool blocks stay two calls");
        }
        {
            var mock = new MockProvider(req => Sse(
                "{\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"a\",\"function\":{\"name\":\"read_document_map\",\"arguments\":\"{\\\"offset\\\":1}\"}}]}}]}",
                "{\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"b\",\"function\":{\"name\":\"read_office_access\",\"arguments\":\"{}\"}}]}}]}",
                "{\"choices\":[{\"delta\":{},\"finish_reason\":\"tool_calls\"}]}",
                "[DONE]"));
            var resp = Send(mock);
            check(resp.ToolCalls != null && resp.ToolCalls.Count == 2 &&
                  resp.ToolCalls[0].ArgumentsJson == "{\"offset\":1}" &&
                  resp.ToolCalls[1].Name == "read_office_access",
                "net2107: same index with new id splits, never splices");
        }
        {
            // Identical parallel Gemini calls in one chunk: both run;
            // the same call repeated in a later chunk dedupes.
            var mock = new MockProvider(req => Sse(
                "{\"candidates\":[{\"content\":{\"parts\":[" +
                "{\"functionCall\":{\"name\":\"read_office_access\",\"args\":{}}}," +
                "{\"functionCall\":{\"name\":\"read_office_access\",\"args\":{}}}]}}]}",
                "{\"candidates\":[{\"content\":{\"parts\":[" +
                "{\"functionCall\":{\"name\":\"read_office_access\",\"args\":{}}}]},\"finishReason\":\"STOP\"}]}"));
            var resp = Send(mock, CustomApiMode.Gemini);
            check(resp.ToolCalls != null && resp.ToolCalls.Count == 2,
                "net2107: identical parallel Gemini calls kept, cross-chunk repeat deduped");
        }

        // ---- probe verdict ----
        string diagnostics = Source("src", "OMNIX.Core", "AiGateway",
            "ProviderDiagnostics.cs");
        check(diagnostics.Contains("args.Count == 0") &&
              diagnostics.Contains("FinishContentFilter") &&
              diagnostics.Contains("FinishPauseTurn"),
            "net2107: probe Working requires empty-args call on a clean finish");
        var cachedRun = ModelTestPipeline.RunAsync(
            new[] { "model-a", "model-b" }, "model-a",
            ct => Task.FromResult(new ConnectionTestResult
            {
                State = ConnectionTestState.Connected,
                DiscoveredModels = new List<string> { "model-a", "model-b" }
            }),
            (model, ct) => Task.FromResult(new ModelVerificationResult
            {
                ModelId = model,
                State = ModelVerificationState.TextOnly
            }),
            null, null, 2, TimeSpan.FromSeconds(5),
            CancellationToken.None,
            model => new ModelVerificationResult
            {
                ModelId = model,
                State = ModelVerificationState.Working,
                ToolCallingVerified = false
            }).GetAwaiter().GetResult();
        check(cachedRun.CachedCount == 0 &&
              !cachedRun.Results.Any(r => r.Working),
            "net2107: cached Working without verified tool calling never published");

        // ---- unknown-prefix raw key ----
        check(LegacyKeyMigration.LooksLikeRawApiKey(
                "custom-key_9f8e7d6c5b4a3210fedcba") &&
              LegacyKeyMigration.LooksLikeRawApiKey(
                "eyJ" + "hbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.signaturepart") &&
              LegacyKeyMigration.LooksLikeRawApiKey(
                "0123456789abcdef0123456789abcdef") &&
              !LegacyKeyMigration.LooksLikeRawApiKey(
                "AQAAANCMnd8BFdERjHoAwE/Cl+sBAAAA" + new string('x', 180)) &&
              LegacyKeyMigration.HasRawKeyPrefix(
                  "custom-" + new string('z', 5000)),
            "net2107: unknown-prefix raw keys recognized; DPAPI blob untouched");

        var protector = new FakeProtector();
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-net2107-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "settings.dat");
        var root = new JObject
        {
            ["settings"] = JObject.FromObject(OmnixSettings.CreateDefaults()),
            ["protectedKeys"] = new JObject
            {
                ["custom"] = "custom-key_9f8e7d6c5b4a3210fedcba",
                ["groq"] = "0123456789abcdef0123456789abcdef",
                ["nvidia"] = protector.ProtectText("nvapi" + "-real-key"),
                ["zai"] = "custom-" + new string('z', 5000)
            }
        };
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes("OMNIXS01")
            .Concat(Encoding.UTF8.GetBytes(
                root.ToString(Formatting.None))).ToArray());
        using (var host = new SettingsManager(path, false, protector))
        {
            string onDisk = File.ReadAllText(path);
            check(host.GetApiKey("custom") ==
                      "custom-key_9f8e7d6c5b4a3210fedcba" &&
                  host.GetApiKey("groq") ==
                      "0123456789abcdef0123456789abcdef" &&
                  host.GetApiKey("nvidia") == "nvapi" + "-real-key" &&
                  host.GetApiKey("zai") == null &&
                  !onDisk.Contains("custom-key_9f8e7d6c5b4a3210fedcba") &&
                  !onDisk.Contains("0123456789abcdef0123456789abcdef") &&
                  !onDisk.Contains(new string('z', 100)),
                "net2107: unknown-prefix raw keys migrated to DPAPI or dropped, never plaintext");
        }

        // Model id stored with stray spaces normalizes to the catalog id.
        var settings = OmnixSettings.CreateDefaults();
        settings.Models["groq"] = "  model-a  ";
        settings.ClampLimits();
        check(settings.Models["groq"] == "model-a",
            "net2107: stored model id trimmed on normalize");
    }
}
