using System.Net.Http;
using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Security;
using OMNIX.Core.Settings;

// Provider/agent/settings particle hunt (net0507, 2026-12-24 05:07):
// byte-level stream heartbeat, error:false envelopes, tool-cap alias
// keys, custom-Gemini duplicate calls, catalog name rows/cursor,
// partial-apply counts, settings-only verification trap, verification
// repair reset, corrupt-at-startup overwrite, dpapi1: plaintext,
// pin path case, LocalOnly loopback, unsendable keys, approval wait
// vs the 10-minute cap. Mocked shapes only; no live provider/keys.
public static class BughuntNet0507Tests
{
    private sealed class FakeProtector : ISettingsProtector
    {
        public byte[] Protect(byte[] plain)
        {
            var result = new byte[plain.Length + 1];
            result[0] = 0x5A;
            for (int i = 0; i < plain.Length; i++)
                result[i + 1] = (byte)(plain[i] ^ 0xA5);
            return result;
        }
        public byte[] Unprotect(byte[] protectedBytes)
        {
            if (protectedBytes == null || protectedBytes.Length == 0 ||
                protectedBytes[0] != 0x5A)
                throw new System.Security.Cryptography.CryptographicException(
                    "not protected by this user");
            var result = new byte[protectedBytes.Length - 1];
            for (int i = 0; i < result.Length; i++)
                result[i] = (byte)(protectedBytes[i + 1] ^ 0xA5);
            return result;
        }
    }

    private static string RepoRoot()
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            if (File.Exists(Path.Combine(cwd, "src", "OMNIX.Core",
                    "AiGateway", "AiGateway.cs")))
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

    private static string TempSettings(string json)
    {
        string path = Path.Combine(Path.GetTempPath(),
            "omnix-net0507-" + Guid.NewGuid().ToString("N") + ".dat");
        File.WriteAllText(path, json.StartsWith("{") ? "OMNIXS01" + json : json);
        return path;
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Byte-level heartbeat: a partial data: line trickling in
        // heartbeats before any newline; garbage drip does not.
        {
            int beats = 0;
            var lines = SseLineReader.ReadDataLines(
                new MemoryStream(Encoding.UTF8.GetBytes(
                    "data: {\"choices\":[{\"delta\":{\"content\":\"hi\"}}]}\n\n")),
                CancellationToken.None, () => beats++).ToList();
            check(lines.Count == 1 && beats > 0,
                "net0507: data-line bytes heartbeat before line completes");
            int garbageBeats = 0;
            SseLineReader.ReadDataLines(
                new MemoryStream(Encoding.UTF8.GetBytes(
                    "<html><body>proxy error page drip</body></html>\n")),
                CancellationToken.None, () => garbageBeats++).ToList();
            check(garbageBeats == 0,
                "net0507: garbage drip earns no heartbeat");
            int ndBeats = 0;
            var nd = SseLineReader.ReadNdjsonLines(
                new MemoryStream(Encoding.UTF8.GetBytes(
                    "{\"message\":{\"content\":\"hi\"},\"done\":true}\n")),
                CancellationToken.None, () => ndBeats++).ToList();
            check(nd.Count == 1 && ndBeats > 0,
                "net0507: NDJSON partial-line bytes heartbeat");
            int ndGarbage = 0;
            SseLineReader.ReadNdjsonLines(
                new MemoryStream(Encoding.UTF8.GetBytes("<html>nope</html>\n")),
                CancellationToken.None, () => ndGarbage++).ToList();
            check(ndGarbage == 0,
                "net0507: NDJSON garbage earns no heartbeat");
        }

        // 2. error:false / 0 / {success:true} are success envelopes.
        check(!ProviderProtocol.HasEmbeddedError(
                JObject.Parse("{\"error\":false,\"choices\":[{}]}")),
            "net0507: error:false is not an embedded error");
        check(!ProviderProtocol.HasEmbeddedError(
                JObject.Parse("{\"error\":0,\"data\":[]}")),
            "net0507: error:0 is not an embedded error");
        check(!ProviderProtocol.HasEmbeddedError(
                JObject.Parse("{\"error\":{\"code\":0,\"message\":\"\"}}")),
            "net0507: error code 0 empty message is not an error");
        check(!ProviderProtocol.HasEmbeddedError(
                JObject.Parse("{\"error\":{\"success\":true}}")),
            "net0507: error success:true is not an error");
        check(ProviderProtocol.HasEmbeddedError(
                JObject.Parse("{\"error\":true}")) &&
              ProviderProtocol.HasEmbeddedError(
                JObject.Parse("{\"error\":{\"success\":false,\"message\":\"x\"}}")),
            "net0507: error:true / success:false still fail");

        // 3-5. Client particles (source-verified; client not in the
        // net8 test compile set).
        string client = Source("src", "OMNIX.Core", "AiGateway", "Http",
            "OpenAiCompatibleClient.cs");
        check(client.Contains("if (ordered.Count >= MaxStreamingToolCalls)"),
            "net0507: streaming tool cap counts calls, not alias keys");
        // Union: dedupe against the prior-chunk snapshot
        // (identical parallel calls in one chunk stay two calls).
        check(client.Contains("var priorGeminiCalls") &&
              client.Contains("bool duplicate = false;") &&
              client.Contains("if (!duplicate)"),
            "net0507: custom Gemini repeated functionCall deduped");
        check(client.Contains(
                "ProviderProtocol.SafeString(itemObj[\"name\"])));"),
            "net0507: catalog name-only data rows listed");
        check(client.Contains("\"&after_id=\"") &&
              client.Contains("Uri.EscapeDataString(cursor)"),
            "net0507: catalog cursor survives custom catalogPath");

        // 6-8. Agent particles (source-verified).
        string executor = Source("src", "OMNIX.Core", "Tools",
            "ToolExecutor.cs");
        check(executor.Contains("AppliedWrites = 1,") &&
              executor.Contains("AppliedButUnverified = true") &&
              !executor.Contains("throw new InvalidOperationException(partialNote"),
            "net0507: partial apply returns counted applied-failure");
        check(executor.Contains("settingsResult.VerifiedWrites = 1;"),
            "net0507: settings-only success counted verified");
        string gateway = Source("src", "OMNIX.Core", "AiGateway",
            "AiGateway.cs");
        check(gateway.Contains("result.VerifiedWrites > 0 ||") &&
              gateway.Contains("verificationRepairTurns = 0;"),
            "net0507: verification budget refills only on verified progress");
        check(gateway.Contains("taskElapsed() >= TimeSpan.FromMinutes(10)") &&
              executor.Contains("UserWaitClock.Measure()"),
            "net0507: 10-minute cap excludes user approval wait");

        // 14. UserWaitClock actually accumulates.
        {
            TimeSpan before = UserWaitClock.Total;
            using (UserWaitClock.Measure()) Thread.Sleep(30);
            check(UserWaitClock.Total - before >= TimeSpan.FromMilliseconds(20),
                "net0507: UserWaitClock accumulates dialog time");
        }

        // 9. Corrupt at startup: routine save must not overwrite.
        {
            string path = TempSettings("OMNIXS01{not json");
            using (var host = new SettingsManager(path, false,
                       new FakeProtector()))
            {
                host.Settings.UiLanguage = "fa";
                host.Save();
                check(!host.LastSaveSucceeded &&
                      File.ReadAllText(path) == "OMNIXS01{not json",
                    "net0507: routine save keeps corrupt-at-startup file");
                host.SaveExplicit();
                check(host.LastSaveSucceeded,
                    "net0507: explicit save still recovers corrupt file");
            }
        }

        // 10. dpapi1: + base64(plaintext) migrated + purged, not kept.
        {
            string marked = "dpapi1:" + Convert.ToBase64String(
                Encoding.UTF8.GetBytes("sk-marked-plaintext-key-123"));
            string path = TempSettings(
                "{\"settings\":{\"SchemaVersion\":6},\"protectedKeys\":{\"groq\":\"" +
                marked + "\"}}");
            using (var host = new SettingsManager(path, false,
                       new FakeProtector()))
            {
                check(host.GetApiKey("groq") == "sk-marked-plaintext-key-123",
                    "net0507: dpapi1-marked plaintext migrated");
                check(!File.ReadAllText(path).Contains(marked),
                    "net0507: dpapi1-marked plaintext purged from disk");
            }
        }

        // 11. Pin: path case is a different endpoint; host case same.
        check(ProviderPinPolicy.Decide("custom", "m",
                "https://host/TenantA/v1", null, false,
                "custom", "m", "https://host/tenanta/v1", null) ==
              ProviderPinPolicy.StopEndpointChanged,
            "net0507: pin stops on endpoint path-case change");
        check(ProviderPinPolicy.Decide("custom", "m",
                "https://HOST/v1/", null, false,
                "custom", "m", "https://host/v1", null) ==
              ProviderPinPolicy.Same,
            "net0507: pin ignores host case and trailing slash");

        // 12. LocalOnly loopback definition matches EndpointPolicy.
        check(EndpointPolicy.Classify("models.localhost") ==
                  EndpointClass.Loopback &&
              EndpointPolicy.Classify("127.0.0.2") ==
                  EndpointClass.Loopback &&
              Source("src", "OMNIX.Core", "AiGateway", "PrivacyGate.cs")
                  .Contains("EndpointPolicy.Classify(uri.Host)"),
            "net0507: LocalOnly uses shared loopback classification");

        // 13. Unsendable keys rejected at save, previous kept.
        {
            string path = TempSettings(
                "{\"settings\":{\"SchemaVersion\":6},\"protectedKeys\":{}}");
            using (var host = new SettingsManager(path, false,
                       new FakeProtector()))
            {
                host.SetApiKey("groq", "sk-good-key-123");
                check(host.GetApiKey("groq") == "sk-good-key-123",
                    "net0507: sendable key saved");
                host.SetApiKey("groq", "Bearer sk-good-key-123");
                check(!host.LastSaveSucceeded &&
                      host.GetApiKey("groq") == "sk-good-key-123",
                    "net0507: space-bearing key rejected, previous kept");
                host.SetApiKey("groq", "sk-\u200bhidden");
                check(!host.LastSaveSucceeded &&
                      host.GetApiKey("groq") == "sk-good-key-123",
                    "net0507: non-ASCII key rejected, previous kept");
            }
        }
    }
}

// ---- Lane-side counterpart (post-freeze net lane, same cycle name,
// different checks): kept whole as BughuntNet0507LaneTests so neither side's
// checks are lost in the merge. ----

// Provider/mode/settings bug-hunt lane (2026-12-25 05:07): 04:07
// backlog verification + fresh modes/privacy/retry hunt. Mocked
// shapes only; no live provider calls.
public static class BughuntNet0507LaneTests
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

    // Stream that hands out exactly the queued chunks, one per read:
    // a provider dripping a partial line (no newline yet) across reads.
    private sealed class ChunkStream : Stream
    {
        private readonly Queue<byte[]> _chunks;
        public ChunkStream(params string[] chunks)
        {
            _chunks = new Queue<byte[]>(
                chunks.Select(c => Encoding.UTF8.GetBytes(c)));
        }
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
            if (_chunks.Count == 0) return 0;
            byte[] chunk = _chunks.Dequeue();
            int n = Math.Min(count, chunk.Length);
            Array.Copy(chunk, 0, buffer, offset, n);
            return n;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset,
            int count, CancellationToken cancellationToken)
        {
            return Task.FromResult(Read(buffer, offset, count));
        }
        public override long Seek(long offset, SeekOrigin origin)
        { throw new NotSupportedException(); }
        public override void SetLength(long value)
        { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count)
        { throw new NotSupportedException(); }
    }

    public static void Run(Action<bool, string> check)
    {
        // ---- Partial-line heartbeat (backlog) ----
        // Bytes arriving without a newline are provider life: the
        // stall watchdog must see a heartbeat, not kill a gateway
        // dripping one huge tool-call line slowly.
        int sseBeats = 0;
        List<string> sseLines;
        using (var stream = new ChunkStream(
                   "data: {\"a\":\"", "x", "y\"}\n\n"))
            sseLines = SseLineReader.ReadDataLines(stream,
                CancellationToken.None, delegate { sseBeats++; }).ToList();
        check(sseLines.Count == 1 && sseLines[0].Contains("\"xy\"") &&
              sseBeats >= 1,
            "net0507 partial sse line drips heartbeat");

        int ndBeats = 0;
        List<string> ndLines;
        using (var stream = new ChunkStream(
                   "{\"message\":{\"content\":\"", "hi\"},\"done\":true}\n"))
            ndLines = SseLineReader.ReadNdjsonLines(stream,
                CancellationToken.None, delegate { ndBeats++; }).ToList();
        check(ndLines.Count == 1 && ndBeats >= 1,
            "net0507 partial ndjson line drips heartbeat");

        // ---- Tool-rejection signature after char 16384 / escaped ----
        string pad = new string('x', 20000);
        check(ProviderProtocol.LooksLikeNativeToolRejection(400,
                  pad + " tools are not supported by this model") &&
              ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "{\"error\":{\"message\":\"tool\\u005fchoice is not supported\"}}") &&
              ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "{\"error\":{\"message\":\"tools are not\\u0020supported\"}}") &&
              ProviderProtocol.LooksLikeNativeToolRejection(422,
                  "{\"error\":{\"message\":\"\\u0074ools are unsupported\"}}") &&
              !ProviderProtocol.LooksLikeNativeToolRejection(400,
                  pad + " context length exceeded") &&
              !ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "{\"error\":{\"message\":\"response_format schema invalid\"}}"),
            "net0507 tool rejection seen past 16384 and json-escaped");

        check(ProviderProtocol.LooksLikeMaxTokensRejection(400,
                  pad + " max_tokens is not supported, use max_completion_tokens") &&
              ProviderProtocol.LooksLikeMaxTokensRejection(400,
                  "{\"error\":{\"message\":\"max\\u005ftokens is not supported\"}}") &&
              !ProviderProtocol.LooksLikeMaxTokensRejection(400,
                  pad + " max_tokens too large"),
            "net0507 max tokens rejection seen past 16384 and escaped");

        // Error-body capture keeps head AND tail: a gateway echoing
        // the request first puts the routing signature at the end.
        string huge = "HEADMARK " + new string('y', 60000) +
                      " tools are not supported TAILMARK";
        string captured;
        using (var response = new HttpResponseMessage(
                   System.Net.HttpStatusCode.BadRequest)
               { Content = new StringContent(huge) })
            captured = SseLineReader.ReadErrorBodyAsync(response,
                CancellationToken.None).GetAwaiter().GetResult();
        check(captured.Contains("HEADMARK") &&
              captured.Contains("tools are not supported") &&
              captured.Contains("TAILMARK") && captured.Length < 80000,
            "net0507 error body capture keeps head and tail");

        // ---- Mapper categorization knows tools/cap sent (backlog) --
        string contracts = Source("src", "OMNIX.Core", "AiGateway",
            "ProviderContracts.cs");
        string client = Source("src", "OMNIX.Core", "AiGateway", "Http",
            "OpenAiCompatibleClient.cs");
        string gemini = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "GeminiAdapter.cs");
        string ollama = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "OllamaAdapter.cs");
        check(contracts.Contains("RejectionCategory") &&
              client.Contains("toolsSent") &&
              gemini.Contains("toolsSent") &&
              ollama.Contains("toolsSent"),
            "net0507 mapper categorization wired with tools-sent knowledge");

        check(ProviderProtocol.RejectionCategory(400,
                  "tools are not supported", false, false) == null &&
              ProviderProtocol.RejectionCategory(400,
                  "tools are not supported", true, false) ==
                  "native_tools_unsupported" &&
              ProviderProtocol.RejectionCategory(400,
                  "max_tokens is not supported", false, false) == null &&
              ProviderProtocol.RejectionCategory(400,
                  "max_tokens is not supported", false, true) ==
                  "max_tokens_unsupported" &&
              ProviderProtocol.RejectionCategory(400,
                  "tools are not supported", null, null) ==
                  "native_tools_unsupported",
            "net0507 rejection category respects tools cap sent");

        // ---- Shared _configuredModel in preset clients (backlog) ---
        // Two panes/models on one shared client: the model must ride
        // the call, never a mutable field another send can swap
        // between payload build and endpoint/flip.
        check(!client.Contains("_configuredModel = model.Trim()") &&
              client.Contains("selectedModel"),
            "net0507 client model rides the call, not shared field");

        // ---- Mutable Info.Kind in Custom (backlog) ----
        // Kind must publish atomically with the snapshot it describes:
        // mutating the shared Info before the snapshot swap let
        // PrivacyGate see Local while the send still used the old
        // cloud snapshot (and vice versa).
        string custom = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "CustomOpenAiCompatibleAdapter.cs");
        check(!custom.Contains("Info.Kind =") &&
              custom.Contains("CloneInfo"),
            "net0507 custom kind publishes with snapshot, never mutated");

        // ---- Gemini/Ollama one-shot capture (backlog) ----
        // Credentials captured once per send/list: a concurrent
        // Configure (another pane) must not swap model/key/base
        // mid-send or on the text-fallback resend (selected model
        // stays), nor relabel the response.
        check(gemini.Contains("ProviderCredentials creds = _creds") &&
              !gemini.Contains("Model = Model,") &&
              ollama.Contains("ProviderCredentials creds = _creds") &&
              !ollama.Contains("Model = Model,"),
            "net0507 gemini ollama capture credentials once per call");

        // ---- Fresh privacy: LocalOnly Resolve stale Kind ----
        // Endpoint-configured providers (custom/agentrouter) may only
        // resolve as local via the loopback-verified path; a stale
        // Kind=Local from a previous loopback endpoint must not let
        // a now-cloud endpoint through the generic Local branch.
        string privacy = Source("src", "OMNIX.Core", "AiGateway",
            "PrivacyGate.cs");
        check(privacy.Contains("IsEndpointConfigured(selected.Info.Id)"),
            "net0507 localonly resolve distrusts stale endpoint kind");
    }
}
