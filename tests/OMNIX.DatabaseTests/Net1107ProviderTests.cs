using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Adapters;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Errors;
using OMNIX.Core.Storage;

// Network/provider bug-hunt lane 11:07 (2026-12-23): the real
// OpenAiCompatibleClient + every adapter now compile into this test
// assembly (previously only ProviderProtocol/SseLineReader did, so a
// duplicate-variable compile error in HuggingFaceAdapter and dropped
// streaming tool-call arguments shipped untested). A mock
// HttpMessageHandler provider proves streaming assembly, error
// surfacing, redirect refusal, catalog parsing and Stop cancellation
// end to end. No live provider, no real API key (a fake marker key
// proves it never leaks into errors).
public static class Net1107ProviderTests
{
    private sealed class MockProvider : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        public int Requests;
        public string LastUrl;
        public string LastHeaders;
        public const string BaseUrl = "https://mock.invalid/v1";

        public MockProvider(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            _respond = respond;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Requests);
            LastUrl = request.RequestUri.ToString();
            var sb = new StringBuilder();
            foreach (var header in request.Headers)
                sb.Append(header.Key).Append(": ")
                  .Append(string.Join(",", header.Value)).Append("\n");
            LastHeaders = sb.ToString();
            return Task.FromResult(_respond(request));
        }
    }

    private sealed class StallStream : Stream
    {
        private readonly ManualResetEventSlim _gate = new ManualResetEventSlim(false);
        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position
        {
            get { throw new NotSupportedException(); }
            set { throw new NotSupportedException(); }
        }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            _gate.Wait();
            throw new ObjectDisposedException("stall");
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count,
            CancellationToken cancellationToken)
        {
            // Deliberately ignores the token, like a net48 network stream:
            // only disposing the stream releases this read.
            return Task.Run(() => Read(buffer, offset, count));
        }
        public override long Seek(long offset, SeekOrigin origin)
        { throw new NotSupportedException(); }
        public override void SetLength(long value)
        { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count)
        { throw new NotSupportedException(); }
        protected override void Dispose(bool disposing)
        {
            _gate.Set();
            base.Dispose(disposing);
        }
    }

    private static HttpResponseMessage Respond(int status, string contentType,
        string body, string retryAfter = null, string location = null)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent(body, Encoding.UTF8, contentType)
        };
        if (retryAfter != null)
            response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
        if (location != null)
            response.Headers.TryAddWithoutValidation("Location", location);
        return response;
    }

    private static HttpResponseMessage Sse(params string[] dataLines)
    {
        var sb = new StringBuilder();
        foreach (string line in dataLines) sb.Append("data: ").Append(line).Append("\n\n");
        return Respond(200, "text/event-stream", sb.ToString());
    }

    private static ChatRequest Request()
    {
        return new ChatRequest
        {
            SystemPrompt = "sys",
            History = new List<ChatTurn>(),
            UserTurn = new ChatTurn { Role = ChatRole.User, Text = "hello" },
            UseNativeTools = true
        };
    }

    private static ChatResponse Send(MockProvider mock, CustomApiMode mode = CustomApiMode.OpenAi,
        bool stream = true, string apiKey = "sk-" + "testmarker1234567890")
    {
        var client = new OpenAiCompatibleClient(MockProvider.BaseUrl, "Mock",
            null, false, null, false, mode, mock);
        var deltas = new List<string>();
        return client.SendAsync(Request(), apiKey, "mock-model",
            stream ? (Action<string>)(d => deltas.Add(d)) : null,
            CancellationToken.None).GetAwaiter().GetResult();
    }

    public static void Run(Action<bool, string> check)
    {
        // ---- Streaming OpenAI tool calls: argument fragments assembled ----
        {
            var mock = new MockProvider(req => Sse(
                "{\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"call_1\",\"function\":{\"name\":\"read_document_\",\"arguments\":\"{\\\"off\"}}]}}]}",
                "{\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"name\":\"map\",\"arguments\":\"set\\\":3}\"}}]}}]}",
                "{\"choices\":[{\"delta\":{},\"finish_reason\":\"tool_calls\"}]}",
                "[DONE]"));
            var resp = Send(mock);
            check(resp.ToolCalls != null && resp.ToolCalls.Count == 1 &&
                  resp.ToolCalls[0].Name == "read_document_map" &&
                  resp.ToolCalls[0].ArgumentsJson == "{\"offset\":3}" &&
                  resp.ToolCalls[0].Id == "call_1",
                "net1107: streaming tool-call argument fragments assembled, not dropped");
            check(mock.LastHeaders != null &&
                  mock.LastHeaders.IndexOf("Authorization: Bearer sk-testmarker", StringComparison.OrdinalIgnoreCase) >= 0 &&
                  mock.LastUrl.IndexOf("sk-testmarker", StringComparison.Ordinal) < 0,
                "net1107: bearer key in header only, never in URL");
        }

        // Object-form arguments replace, parallel indexes stay separate.
        {
            var mock = new MockProvider(req => Sse(
                "{\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"a\",\"function\":{\"name\":\"read_document_map\",\"arguments\":{\"offset\":7}}},{\"index\":1,\"id\":\"b\",\"function\":{\"name\":\"read_selection\",\"arguments\":\"{}\"}}]}}]}",
                "{\"choices\":[{\"delta\":{},\"finish_reason\":\"tool_calls\"}]}",
                "[DONE]"));
            var resp = Send(mock);
            check(resp.ToolCalls != null && resp.ToolCalls.Count == 2 &&
                  resp.ToolCalls[0].ArgumentsJson == "{\"offset\":7}" &&
                  resp.ToolCalls[1].Name == "read_selection" &&
                  resp.ToolCalls[1].ArgumentsJson == "{}",
                "net1107: object-form streaming arguments kept; parallel calls not merged");
        }

        // ---- Anthropic streaming tool input ----
        {
            var mock = new MockProvider(req => Sse(
                "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"tool_use\",\"id\":\"toolu_1\",\"name\":\"read_selection\",\"input\":{}}}",
                "{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"{\\\"x\\\":\"}}",
                "{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"1}\"}}",
                "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"tool_use\"}}",
                "{\"type\":\"message_stop\"}"));
            var resp = Send(mock, CustomApiMode.Anthropic);
            check(resp.ToolCalls != null && resp.ToolCalls.Count == 1 &&
                  resp.ToolCalls[0].ArgumentsJson == "{\"x\":1}" &&
                  mock.LastHeaders.IndexOf("x-api-key: sk-testmarker", StringComparison.OrdinalIgnoreCase) >= 0 &&
                  mock.LastUrl.IndexOf("/v1/messages", StringComparison.Ordinal) >= 0,
                "net1107: anthropic input_json_delta assembled with x-api-key header");
        }

        // ---- Gemini custom-mode streaming function call ----
        {
            var mock = new MockProvider(req => Sse(
                "{\"candidates\":[{\"content\":{\"parts\":[{\"functionCall\":{\"name\":\"read_selection\",\"args\":{}}}]},\"finishReason\":\"STOP\"}]}"));
            var resp = Send(mock, CustomApiMode.Gemini);
            check(resp.ToolCalls != null && resp.ToolCalls.Count == 1 &&
                  resp.ToolCalls[0].Name == "read_selection" &&
                  mock.LastHeaders.IndexOf("x-goog-api-key: sk-testmarker", StringComparison.OrdinalIgnoreCase) >= 0 &&
                  mock.LastUrl.IndexOf(":streamGenerateContent", StringComparison.Ordinal) >= 0 &&
                  mock.LastUrl.IndexOf("sk-testmarker", StringComparison.Ordinal) < 0,
                "net1107: gemini functionCall parsed, key in header not URL");
        }

        // ---- 429 surfaces real category + Retry-After, key never leaks ----
        {
            var mock = new MockProvider(req => Respond(429, "application/json",
                "{\"error\":{\"message\":\"slow down sk-" + "testmarker1234567890\"}}", "12"));
            string details = null, message = null;
            try { Send(mock); }
            catch (OmnixException ex) { details = ex.TechnicalDetails; message = ex.Message; }
            check(details != null && details.IndexOf("category=rate_limit_or_quota", StringComparison.Ordinal) >= 0 &&
                  details.IndexOf("retry_after_seconds=12", StringComparison.Ordinal) >= 0 &&
                  (details + message).IndexOf("sk-testmarker", StringComparison.Ordinal) < 0,
                "net1107: 429 real error surfaced, Retry-After kept, key/body redacted");
        }

        // ---- Redirect never followed with the key ----
        {
            var mock = new MockProvider(req => Respond(302, "text/plain", "",
                null, "https://evil.invalid/steal"));
            string details = null;
            try { Send(mock); }
            catch (OmnixException ex) { details = ex.TechnicalDetails; }
            check(details != null && details.IndexOf("category=redirect_not_followed", StringComparison.Ordinal) >= 0 &&
                  mock.Requests == 1,
                "net1107: redirect refused, key not forwarded to another origin");
        }

        // ---- Catalog dedupe ----
        {
            var mock = new MockProvider(req => Respond(200, "application/json",
                "{\"data\":[{\"id\":\"model-a\"},{\"id\":\"model-a\"},{\"id\":\" model-b \"}]}"));
            var client = new OpenAiCompatibleClient(MockProvider.BaseUrl, "Mock",
                null, false, null, false, CustomApiMode.OpenAi, mock);
            var models = client.ListModelsAsync("sk-" + "testmarker1234567890", CancellationToken.None)
                .GetAwaiter().GetResult();
            check(models.Count == 2 && models[0] == "model-a" && models[1] == "model-b",
                "net1107: model catalog trimmed and deduped");
        }

        // ---- Stop cancels a stalled non-streaming body promptly ----
        {
            var mock = new MockProvider(req => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new StallStream())
            });
            mock.ToString();
            var client = new OpenAiCompatibleClient(MockProvider.BaseUrl, "Mock",
                null, false, null, false, CustomApiMode.OpenAi, mock);
            using (var cts = new CancellationTokenSource())
            {
                var task = client.SendAsync(Request(), "sk-" + "testmarker1234567890",
                    "mock-model", null, cts.Token);
                Thread.Sleep(300);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                cts.Cancel();
                bool cancelled = false;
                System.Threading.Tasks.Task finished;
                using (var delayCts = new CancellationTokenSource())
                {
                    var delay = Task.Delay(5000, delayCts.Token);
                    finished = Task.WhenAny(task, delay).GetAwaiter().GetResult();
                    // CA2027: cancel the losing delay instead of leaving
                    // its timer running after the race is decided.
                    delayCts.Cancel();
                }
                if (finished == task)
                {
                    try { task.GetAwaiter().GetResult(); }
                    catch (OperationCanceledException) { cancelled = true; }
                    catch { }
                }
                check(cancelled && sw.ElapsedMilliseconds < 5000,
                    "net1107: Stop cancels stalled body read immediately");
            }
        }

        // ---- Output-cap clamp reaches every dialect ----
        var gemini = new GeminiAdapter();
        gemini.Configure(new ProviderCredentials { ApiKey = "k", Model = "gemini-x" });
        var big = Request(); big.MaxOutputTokens = int.MaxValue;
        check(gemini.BuildPayload(big, true).IndexOf("\"maxOutputTokens\":65536", StringComparison.Ordinal) >= 0,
            "net1107: gemini maxOutputTokens clamped like other dialects");
        var ollama = new OllamaAdapter();
        ollama.Configure(new ProviderCredentials { Model = "llama" });
        check(ollama.BuildPayload(big).IndexOf("\"num_predict\":65536", StringComparison.Ordinal) >= 0,
            "net1107: ollama num_predict clamped like other dialects");

        // Adapter compile coverage (Hugging Face duplicate-variable bug):
        // constructing every adapter proves the files compile and wire.
        check(new HuggingFaceAdapter().Info.Id == "huggingface" &&
              new OpenRouterAdapter().Info.Id == "openrouter" &&
              new GroqAdapter().Info.Id == "groq" &&
              new MistralAdapter().Info.Id == "mistral" &&
              new CerebrasAdapter().Info.Id == "cerebras" &&
              new LmStudioAdapter().Info.Id == "lmstudio",
            "net1107: all provider adapters compile into the test assembly");
    }
}
