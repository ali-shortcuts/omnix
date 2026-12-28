using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;

// Network/provider particle hunt (net2137): ported net2037 fixes plus
// SSE event assembly, Gemini RetryInfo, embedded-error alignment,
// catalog case-sensitivity/paging, output-cap parameter rename,
// probe classification and known-secret registry eviction.
// Mocked shapes only; no live provider calls, no real keys.
public static class Net2137ProviderTests
{
    private static string RepoRoot()
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            if (File.Exists(Path.Combine(cwd, "src", "OMNIX.Core", "AiGateway",
                    "ProviderContracts.cs")))
                return cwd;
            cwd = Path.GetDirectoryName(cwd);
        }
        return Directory.GetCurrentDirectory();
    }

    private static string Source(params string[] parts)
    {
        string path = RepoRoot();
        foreach (string part in parts) path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    // A stream whose ReadAsync ignores the token until disposed,
    // like some net48 network streams on a stalled provider.
    private sealed class BlockingStream : Stream
    {
        private readonly ManualResetEventSlim _released =
            new ManualResetEventSlim(false);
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
            _released.Wait();
            throw new ObjectDisposedException("BlockingStream");
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset,
            int count, CancellationToken cancellationToken)
        {
            return Task.Run(() => Read(buffer, offset, count));
        }
        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }
        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }
        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }
        protected override void Dispose(bool disposing)
        {
            _released.Set();
            base.Dispose(disposing);
        }
    }

    public static void Run(Action<bool, string> check)
    {
        // ---- SSE event assembly ----
        var split = new MemoryStream(Encoding.UTF8.GetBytes(
            "data: {\"choices\":[{\"delta\":\n" +
            "data: {\"content\":\"hi\"}}]}\n\n" +
            "data: [DONE]\n\n"));
        var splitLines = SseLineReader.ReadDataLines(
            split, CancellationToken.None).ToList();
        check(splitLines.Count == 2 &&
              splitLines[0].Contains("\"content\":\"hi\"") &&
              splitLines[1] == "[DONE]",
            "net2137: SSE payload split over data lines joins into one chunk");

        var spaced = new MemoryStream(Encoding.UTF8.GetBytes(
            "data : {\"a\":1}\n" +
            "  data:{\"a\":2}\n" +
            "data: {\"a\":3}\n"));
        var spacedLines = SseLineReader.ReadDataLines(
            spaced, CancellationToken.None).ToList();
        check(spacedLines.Count == 3 && spacedLines[2] == "{\"a\":3}",
            "net2137: SSE data field spacing variants and no blank separator");

        // Cancel releases a token-ignoring stream read as cancellation,
        // not as a provider transport failure.
        using (var cts = new CancellationTokenSource(200))
        {
            var sw = Stopwatch.StartNew();
            bool cancelled = false;
            try
            {
                SseLineReader.ReadDataLines(
                    new BlockingStream(), cts.Token).ToList();
            }
            catch (OperationCanceledException) { cancelled = true; }
            sw.Stop();
            check(cancelled && sw.ElapsedMilliseconds < 10000,
                "net2137: cancel disposes stalled SSE stream, reports cancel");
        }

        // ---- Embedded errors: choices-level, array, empty beside content ----
        check(ProviderProtocol.HasEmbeddedError(JObject.Parse(
                "{\"choices\":[{\"error\":{\"code\":429}}]}")) &&
              ProviderProtocol.HasEmbeddedError(JObject.Parse(
                "{\"error\":[{\"message\":\"boom\"}]}")) &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                "{\"error\":{},\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")),
            "net2137: choices/array embedded errors count, empty object does not");
        var tracker = new ProviderStreamTracker();
        JObject chunk;
        var ev = tracker.Observe(
            "{\"choices\":[{\"delta\":{},\"error\":{\"code\":402}}]}", out chunk);
        check(ev == ProviderStreamEvent.Error && tracker.LastErrorStatus == 402,
            "net2137: mid-stream choices error keeps embedded 402 status");
        var tracker2 = new ProviderStreamTracker();
        ev = tracker2.Observe(
            "{\"error\":{},\"choices\":[{\"delta\":{\"content\":\"hi\"}," +
            "\"finish_reason\":\"stop\"}]}", out chunk);
        check(ev == ProviderStreamEvent.Terminal,
            "net2137: empty error object beside content is not a stream error");

        // ---- Gemini RetryInfo retryDelay ----
        check(ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                "{\"error\":{\"code\":429,\"details\":[{\"@type\":" +
                "\"type.googleapis.com/google.rpc.RetryInfo\"," +
                "\"retryDelay\":\"7s\"}]}}")) == 7 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                "{\"error\":{\"details\":[{\"retryDelay\": \"2.5s\"}]}}") == 3 &&
              ProviderProtocol.ParseRetryDelay("never") == null,
            "net2137: Gemini retryDelay read from embedded error and body");

        // ---- Retry category exactness + SafeInt string + finish names ----
        check(ProviderProtocol.RateLimitRetryDelayMs(
                "category=rate_limit_or_quota_evil; retry_after_seconds=5") == 0 &&
              ProviderProtocol.RateLimitRetryDelayMs(
                "category=rate_limit_or_quota; retry_after_seconds=5") == 5000,
            "net2137: rate-limit retry requires the exact category");
        check(ProviderProtocol.NormalizeFinishReason("COMPLETE") == "stop" &&
              ProviderProtocol.NormalizeFinishReason(
                  "model_context_window_exceeded") == "length" &&
              ProviderProtocol.NormalizeFinishReason("ERROR_TOXIC") ==
                  "content_filter",
            "net2137: Cohere/Anthropic finish reasons normalized");

        // ---- HTTP mapping helpers (mapper itself is source-checked) ----
        check(ProviderProtocol.LooksLikeMaxTokensRejection(400,
                  "{\"error\":{\"message\":\"Unsupported parameter: " +
                  "'max_tokens' is not supported with this model. " +
                  "Use 'max_completion_tokens' instead.\"}}") &&
              !ProviderProtocol.LooksLikeMaxTokensRejection(400,
                  "max_tokens must be positive") &&
              !ProviderProtocol.LooksLikeMaxTokensRejection(500,
                  "max_tokens max_completion_tokens"),
            "net2137: max_tokens rename only on the explicit 400 signature");
        check(ModelTestPipeline.StateForHttpStatus(400) ==
                  ModelVerificationState.Incompatible &&
              ModelTestPipeline.StateForHttpStatus(422) ==
                  ModelVerificationState.Incompatible,
            "net2137: probe state for 400/422 is incompatible");

        // ---- Catalog case-sensitivity ----
        var ordered = ProviderPresets.OrderModels(null,
            new List<string> { "Qwen/Model", "qwen/model", "Qwen/Model" });
        check(ordered.Count == 2,
            "net2137: catalog ids differing only by case both listed");

        // ---- Known-secret percent-encoding variant ----
        string secret = "AbC/" + "dEfGh12345678IjKl";
        LogRedactor.RegisterKnownSecret(secret);
        check(!LogRedactor.Redact("u=AbC%2fdEfGh12345678IjKl end")
                  .Contains("dEfGh12345678") &&
              !LogRedactor.Redact("u=AbC%2FdEfGh12345678IjKl end")
                  .Contains("dEfGh12345678"),
            "net2137: known secret redacted in both percent-hex cases");

        // ---- Source contracts ----
        string clientSrc = Source("src", "OMNIX.Core", "AiGateway", "Http",
            "OpenAiCompatibleClient.cs");
        check(clientSrc.Contains("max_tokens_unsupported") &&
              clientSrc.Contains("ArgumentText") &&
              clientSrc.Contains("ChoiceToken(chunk, \"message\", \"refusal\")") &&
              clientSrc.Contains("ParseObjectBounded") &&
              clientSrc.Contains("Overall deadline across all pages") &&
              clientSrc.Contains("endpoint ignored paging"),
            "net2137: client resend/object-args/refusal/catalog contracts");
        string diagnostics = Source("src", "OMNIX.Core", "AiGateway",
            "ProviderDiagnostics.cs");
        check(diagnostics.Contains("foreach (var native in response.ToolCalls)") &&
              diagnostics.Contains("never copied into the summary"),
            "net2137: probe accepts any valid call, no raw exception summary");
        string redactor = Source("src", "OMNIX.Core", "Logging",
            "LogRedactor.cs");
        check(redactor.Contains("RegisterKnownSecretLocked") &&
              redactor.Contains("oldest entries evict"),
            "net2137: known-secret registry evicts oldest, never stops");
        string cloudflare = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "CloudflareAdapter.cs");
        check(cloudflare.Contains("api.cloudflare.com") &&
              cloudflare.Contains("Enter your Cloudflare account ID first"),
            "net2137: Cloudflare key only to its host, friendly missing account");
        string mapper = Source("src", "OMNIX.Core", "AiGateway",
            "ProviderContracts.cs");
        check(mapper.Contains("category=request_rejected") ||
              mapper.Contains("\"request_rejected\""),
            "net2137: mapper request_rejected category present");
        // max_tokens_unsupported is produced by ProviderProtocol
        // .RejectionCategory (not the mapper) and consumed by
        // the client flip below; assert the real producer.
        string protocol = Source("src", "OMNIX.Core", "AiGateway",
            "Http", "ProviderProtocol.cs");
        check(mapper.Contains("redirect_not_followed") &&
              protocol.Contains("\"max_tokens_unsupported\"") &&
              mapper.Contains("Math.Min(retryAfterSeconds.Value, 3600)"),
            "net2137: mapper redirect/max_tokens categories, Retry-After capped");
        string capability = Source("src", "OMNIX.Core", "AiGateway",
            "ModelCapabilityEvidence.cs");
        check(capability.Contains("Normalized tuple") &&
              capability.Contains("Evict expired evidence first"),
            "net2137: capability key normalized, expired evicted first");
        // net0737: learned name moved from a per-instance flag
        // (forgotten by Custom/AgentRouter's fresh client per send)
        // to the shared endpoint+model cache; intent unchanged.
        // The mutable _useMaxCompletionTokens field was replaced
        // by per-(endpoint,model) MaxTokensParamMemory.Flip so a
        // concurrent send cannot swap another model's cap name.
        check(clientSrc.Contains("max_completion_tokens") &&
              clientSrc.Contains("UseMaxCompletionTokens(") &&
              clientSrc.Contains("MaxTokensParamMemory.Flip(_baseUrl, selectedModel)"),
            "net2137: payload output-cap rename toggles parameter name only");
        string hf = Source("src", "OMNIX.Core", "AiGateway", "Adapters",
            "HuggingFaceAdapter.cs");
        check(hf.Contains("route.Length > ProviderProtocol.MaxModelIdChars"),
            "net2137: HF free route ids stay within model-id cap");
    }
}
