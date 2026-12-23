using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;

// Provider/model/settings bug-hunt lane (2026-12-22 17:37): heartbeat vs
// visible output, 529/5xx + Retry-After, SSE multi-line/CR, embedded
// unknown errors, HTML 200, model-id normalization, native-tool signature
// narrowing, TestConnection cancellation. Mocked shapes only.
public static class ProviderBughunt1737Tests
{
    private static List<string> ReadSse(string text)
    {
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(text)))
            return SseLineReader.ReadDataLines(ms, CancellationToken.None).ToList();
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln"))) return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }

    public static void Run(Action<bool, string> check)
    {
        // ---- Heartbeat is liveness, not visible output ----
        var progress = new StreamProgress();
        check(!progress.SawChunk && progress.AllowRetry,
            "bughunt1737: fresh progress allows retry, no chunk yet");
        check(!progress.Observe("") && progress.SawChunk && !progress.SawVisible &&
              progress.AllowRetry,
            "bughunt1737: empty heartbeat resets watchdog but keeps retry allowed");
        check(progress.Observe("سلام") && progress.SawVisible && !progress.AllowRetry &&
              !progress.Observe("دنیا"),
            "bughunt1737: first visible delta reported once, then retry vetoed");

        // ---- 529/5xx category + Retry-After discipline ----
        check(ProviderProtocol.CategoryForHttpStatus(529) == "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(520) == "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(503) == "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(400) == "request_rejected" &&
              ProviderProtocol.CategoryForHttpStatus(422) == "request_rejected" &&
              ProviderProtocol.CategoryForHttpStatus(418) == "provider_http_error",
            "bughunt1737: 529/52x unavailable, 400 request_rejected");
        check(ProviderProtocol.UnavailableRetryDelayMs(
                  "Provider=X; HTTP=529; category=provider_unavailable; retry_after_seconds=120") == -1 &&
              ProviderProtocol.UnavailableRetryDelayMs(
                  "Provider=X; HTTP=503; category=provider_unavailable; retry_after_seconds=5") == 5000 &&
              ProviderProtocol.UnavailableRetryDelayMs(
                  "Provider=X; HTTP=503; category=provider_unavailable") == 0 &&
              ProviderProtocol.UnavailableRetryDelayMs(
                  "Provider=X; HTTP=429; category=rate_limit_or_quota; retry_after_seconds=120") == 0,
            "bughunt1737: long Retry-After on unavailable blocks resend, short honored");

        // ---- SSE multi-line data + no-blank-separator + CR-only ----
        var multi = ReadSse("event: message\r\ndata: {\"choices\":[{\"delta\":\r\ndata: {\"content\":\"hi\"}}]}\r\n\r\ndata: [DONE]\r\n\r\n");
        check(multi.Count == 2 && multi[0].Contains("\"content\":\"hi\"") && multi[1] == "[DONE]",
            "bughunt1737: multi-line SSE data joined into one chunk");
        var noBlank = ReadSse("data: {\"a\":1}\ndata: {\"b\":2}\ndata: [DONE]\n");
        check(noBlank.Count == 3 && noBlank[0] == "{\"a\":1}" && noBlank[2] == "[DONE]",
            "bughunt1737: complete chunks without blank separator stay separate");
        var crOnly = ReadSse("data: {\"a\":1}\rdata: [DONE]\r");
        check(crOnly.Count == 2 && crOnly[1] == "[DONE]",
            "bughunt1737: CR-only SSE line endings stream");
        var keepalive = ReadSse(": keepalive\ndata: {\"a\":\n: ping\ndata: 1}\n\n");
        check(keepalive.Count == 1 && keepalive[0].Contains("\"a\":"),
            "bughunt1737: keepalive comments do not split a pending event");

        // ---- Embedded unknown error / HTML 200 ----
        check(ProviderProtocol.HasEmbeddedError(JObject.Parse("{\"error\":{\"message\":\"boom\"}}")) &&
              ProviderProtocol.HasEmbeddedError(JObject.Parse("{\"error\":\"model gone\"}")) &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse("{\"error\":null,\"choices\":[]}")) &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse("{\"error\":\"\"}")) &&
              !ProviderProtocol.HasEmbeddedError(null),
            "bughunt1737: unknown embedded error detected, empty/null ignored");
        check(ProviderProtocol.IsHtmlContentType("text/html") &&
              ProviderProtocol.IsHtmlContentType(" Text/HTML ") &&
              !ProviderProtocol.IsHtmlContentType("application/json") &&
              !ProviderProtocol.IsHtmlContentType(null),
            "bughunt1737: HTML 200 content type detected");

        // ---- Model id normalization ----
        check(ProviderProtocol.NormalizeModelId("  model-a ") == "model-a" &&
              ProviderProtocol.NormalizeModelId("   ") == null &&
              ProviderProtocol.NormalizeModelId(null) == null &&
              ProviderProtocol.NormalizeModelId(new string('x', 513)) == null,
            "bughunt1737: model ids trimmed, empty/over-long dropped");

        // ---- Native-tool signature narrowing ----
        check(!ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "{\"error\":{\"message\":\"parameters are invalid: temperature\"}}") &&
              !ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "cannot invoke model: capacity") &&
              ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "invalid tool parameters schema") &&
              ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "tools are not supported for this model"),
            "bughunt1737: bare parameters/invoke no longer trigger fallback resend");

        // ---- TestConnection must not swallow caller cancellation ----
        string root = RepoRoot();
        string adaptersDir = Path.Combine(root, "src", "OMNIX.Core", "AiGateway", "Adapters");
        var adapterFiles = Directory.Exists(adaptersDir)
            ? Directory.GetFiles(adaptersDir, "*.cs") : new string[0];
        int withTest = 0, withCancelRethrow = 0;
        foreach (string file in adapterFiles)
        {
            string code = File.ReadAllText(file);
            if (!code.Contains("TestConnectionAsync")) continue;
            withTest++;
            int at = code.IndexOf("TestConnectionAsync", StringComparison.Ordinal);
            if (code.IndexOf("ct.IsCancellationRequested", at, StringComparison.Ordinal) >= 0)
                withCancelRethrow++;
        }
        check(withTest >= 10 && withCancelRethrow == withTest,
            "bughunt1737: every adapter TestConnection rethrows caller cancellation");

        // ---- Gateway/clients use visible-only retry veto + heartbeats ----
        string gateway = File.ReadAllText(Path.Combine(root,
            "src", "OMNIX.Core", "AiGateway", "AiGateway.cs"));
        string gemini = File.ReadAllText(Path.Combine(adaptersDir, "GeminiAdapter.cs"));
        string ollama = File.ReadAllText(Path.Combine(adaptersDir, "OllamaAdapter.cs"));
        check(gateway.Contains("progress.AllowRetry") && gateway.Contains("!progress.SawChunk") &&
              gemini.Contains("onDelta(string.Empty)") &&
              ollama.Contains("onDelta(string.Empty)"),
            "bughunt1737: gateway watchdog/retry split, Gemini+Ollama heartbeat");
    }
}
