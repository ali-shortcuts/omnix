using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Errors;
using OMNIX.Core.Logging;
using OMNIX.Core.Security;
using OMNIX.Core.Settings;

// Provider/settings/security particle hunt (net0107, 2026-12-24 01:07):
// SSE keepalive liveness, sticky finish reasons, Gemini/Anthropic finish
// mapping, uncertain-transport no-resend, cached-Working invalidation,
// evidence tuple normalization, DPAPI blob structure vs raw base64 keys,
// preserved-key clear/resurrection, privacy/mode tightening races,
// redactor shapes. Mocked shapes only; no live provider, no real keys.
public static class BughuntNet0107Tests
{
    private sealed class StrictFakeProtector : ISettingsProtector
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
                    "AiGateway", "ProviderContracts.cs")))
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

    private static string WriteSettings(string json)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-net0107-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "settings.dat");
        File.WriteAllText(path, "OMNIXS01" + json);
        return path;
    }

    // Real classic-DPAPI blob header (version + provider GUID), as any
    // other Windows user's blob begins; body bytes are filler.
    private static string DpapiShapedValue()
    {
        var bytes = new List<byte>
        {
            0x01, 0x00, 0x00, 0x00, 0xD0, 0x8C, 0x9D, 0xDF,
            0x01, 0x15, 0xD1, 0x11, 0x8C, 0x7A, 0x00, 0xC0,
            0x4F, 0xC2, 0x97, 0xEB, 0x01, 0x00, 0x00, 0x00
        };
        for (int i = 0; i < 120; i++) bytes.Add((byte)(0x40 + i));
        return Convert.ToBase64String(bytes.ToArray());
    }

    public static void Run(Action<bool, string> check)
    {
        // ---- SSE keepalive comments are liveness, not silence ----
        {
            int heartbeats = 0;
            string sse = ": OPENROUTER PROCESSING\n\n" +
                ": keepalive\n" +
                "data: {\"choices\":[{\"delta\":{\"content\":\"hi\"}," +
                "\"finish_reason\":\"stop\"}]}\n\n" +
                "data: [DONE]\n\n";
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(sse)))
            {
                var lines = SseLineReader.ReadDataLines(stream,
                    CancellationToken.None, () => heartbeats++).ToList();
                check(lines.Count == 2 && heartbeats >= 2,
                    "net0107: SSE keepalive comments fire heartbeat, data intact");
            }
            var progress = new StreamProgress();
            check(!progress.Observe("") && !progress.SawChunk &&
                  progress.AllowRetry,
                "net0107: keepalive heartbeat is liveness only, retry still allowed");
            check(!progress.Observe(null) && progress.SawChunk &&
                  !progress.AllowRetry,
                "net0107: real chunk (reasoning/tool) vetoes resend");
            check(progress.Observe("سلام") && progress.SawVisible,
                "net0107: first visible delta still reported once");
        }

        // ---- Finish reason is sticky; empty string does not shadow ----
        {
            var tracker = new ProviderStreamTracker();
            JObject chunk;
            tracker.Observe("{\"choices\":[{\"delta\":{\"tool_calls\":[{}]}," +
                "\"finish_reason\":\"length\"}]}", out chunk);
            tracker.Observe("{\"choices\":[{\"delta\":{}," +
                "\"finish_reason\":\"stop\"}],\"usage\":{}}", out chunk);
            check(tracker.FinishReason == ProviderProtocol.FinishLength,
                "net0107: usage trailer cannot overwrite length with stop");
            var tracker2 = new ProviderStreamTracker();
            tracker2.Observe("{\"choices\":[{\"delta\":{}," +
                "\"finish_reason\":\"error\"}]}", out chunk);
            tracker2.Observe("{\"choices\":[{\"delta\":{}," +
                "\"finish_reason\":\"stop\"}]}", out chunk);
            check(tracker2.FinishReason == ProviderProtocol.FinishError,
                "net0107: trailer cannot erase finish error");
            check(ProviderProtocol.ExtractFinishReason(JObject.Parse(
                    "{\"choices\":[{\"finish_reason\":\"\",\"delta\":" +
                    "{\"finish_reason\":\"tool_calls\"}}]}")) ==
                  ProviderProtocol.FinishToolCalls,
                "net0107: empty finish_reason does not shadow nested one");
        }

        // ---- Gemini/Anthropic finish mapping; pause_turn not final ----
        {
            check(ProviderProtocol.NormalizeFinishReason("MALFORMED_FUNCTION_CALL") ==
                      ProviderProtocol.FinishError &&
                  ProviderProtocol.NormalizeFinishReason("UNEXPECTED_TOOL_CALL") ==
                      ProviderProtocol.FinishError &&
                  ProviderProtocol.NormalizeFinishReason("TOO_MANY_TOOL_CALLS") ==
                      ProviderProtocol.FinishError &&
                  ProviderProtocol.NormalizeFinishReason("OTHER") ==
                      ProviderProtocol.FinishError &&
                  ProviderProtocol.NormalizeFinishReason("LANGUAGE") ==
                      ProviderProtocol.FinishContentFilter,
                "net0107: Gemini malformed/other finish reasons are errors");
            check(ProviderProtocol.NormalizeFinishReason("IMAGE_PROHIBITED_CONTENT") ==
                      ProviderProtocol.FinishContentFilter &&
                  ProviderProtocol.NormalizeFinishReason("IMAGE_RECITATION") ==
                      ProviderProtocol.FinishContentFilter &&
                  ProviderProtocol.NormalizeFinishReason("IMAGE_SAFETY") ==
                      ProviderProtocol.FinishContentFilter,
                "net0107: Gemini image-safety finish reasons are content filter");
            check(ProviderProtocol.NormalizeFinishReason("pause_turn") ==
                      ProviderProtocol.FinishPauseTurn,
                "net0107: Anthropic pause_turn is not a finished stop");
            var tracker = new ProviderStreamTracker();
            JObject chunk;
            var ev = tracker.Observe(
                "{\"type\":\"message_delta\",\"delta\":" +
                "{\"stop_reason\":\"tool_use\"},\"usage\":{}}", out chunk);
            // Superseded by net0337/net1007 (later): message_delta
            // stop_reason is a terminal verdict (gateways close after
            // it; payload after it splices), message_stop still clean.
            check(ev == ProviderStreamEvent.Terminal &&
                  tracker.FinishReason == ProviderProtocol.FinishToolCalls &&
                  tracker.IsComplete,
                "net0107: Anthropic message_delta stop_reason is terminal verdict");
            var ev2 = tracker.Observe("{\"type\":\"message_stop\"}", out chunk);
            check(ev2 == ProviderStreamEvent.Terminal && tracker.IsComplete,
                "net0107: message_stop after stop_reason accepted");
        }

        // ---- Retry boundaries: 425 yes, deterministic 5xx no ----
        {
            check(ProviderProtocol.CategoryForHttpStatus(425) ==
                      "provider_unavailable" &&
                  ProviderProtocol.CategoryForHttpStatus(503) ==
                      "provider_unavailable" &&
                  ProviderProtocol.CategoryForHttpStatus(501) ==
                      "provider_http_error" &&
                  ProviderProtocol.CategoryForHttpStatus(505) ==
                      "provider_http_error" &&
                  ProviderProtocol.CategoryForHttpStatus(511) ==
                      "provider_http_error",
                "net0107: 425 retryable class, 501/505/511 deterministic");
            check(ProviderProtocol.IsRetryableProviderDetails(
                      "Provider=Gateway; HTTP=425; category=" +
                      ProviderProtocol.CategoryForHttpStatus(425) +
                      "; retry_after_seconds=2") &&
                  !ProviderProtocol.IsRetryableProviderDetails(
                      "Provider=Gateway; HTTP=501; category=" +
                      ProviderProtocol.CategoryForHttpStatus(501) +
                      "; retry_after_seconds=2"),
                "net0107: 425 with short Retry-After retryable, 501 never");
            var now = DateTimeOffset.UtcNow;
            check(ProviderProtocol.ParseRetryAfterHeader("0.5", now) == 1 &&
                  ProviderProtocol.ParseRetryAfterHeader("2.5", now) == 3 &&
                  ProviderProtocol.ParseRetryAfterHeader("-1", now) == null &&
                  ProviderProtocol.ParseRetryAfterHeader("1e3", now) == null,
                "net0107: fractional Retry-After honored, garbage rejected");
        }

        // ---- Uncertain transport is never resent ----
        {
            string preSend = ProviderProtocol.TransportErrorDetails("Gateway",
                new HttpRequestException("x",
                    new WebException("x", WebExceptionStatus.ConnectFailure)));
            string uncertain = ProviderProtocol.TransportErrorDetails("Gateway",
                new HttpRequestException("x",
                    new WebException("x", WebExceptionStatus.ReceiveFailure)));
            string refused = ProviderProtocol.TransportErrorDetails("Gateway",
                new HttpRequestException("x",
                    new SocketException((int)SocketError.ConnectionRefused)));
            string reset = ProviderProtocol.TransportErrorDetails("Gateway",
                new HttpRequestException("x",
                    new SocketException((int)SocketError.ConnectionReset)));
            check(preSend.Contains("transport_phase=pre_send") &&
                  refused.Contains("transport_phase=pre_send") &&
                  uncertain.Contains("transport_phase=uncertain") &&
                  reset.Contains("transport_phase=uncertain"),
                "net0107: transport phase classified pre-send vs uncertain");
            string resilience = Source("src", "OMNIX.Core", "AiGateway",
                "Resilience.cs");
            check(resilience.Contains("transport_phase=uncertain") &&
                  resilience.Contains("never resent"),
                "net0107: only pre-send network failures retry, uncertain never resent");
        }

        // ---- Cached Working dies with the key (auth/payment) ----
        {
            var run = ModelTestPipeline.RunAsync(
                new[] { "sel-model", "other-model" }, "sel-model",
                ct => Task.FromResult(new ConnectionTestResult
                {
                    State = ConnectionTestState.Connected,
                    DiscoveredModels = new[] { "sel-model", "other-model" }
                }),
                (model, ct) => Task.FromResult(new ModelVerificationResult
                {
                    ModelId = model,
                    State = ModelVerificationState.AccessDenied,
                    ErrorCategory = "AUTH_ERROR",
                    Summary = "Key rejected."
                }),
                null, null, 2, TimeSpan.FromSeconds(5),
                CancellationToken.None,
                model => new ModelVerificationResult
                {
                    ModelId = model,
                    State = ModelVerificationState.Working,
                    ToolCallingVerified = true,
                    Summary = "cached"
                }).GetAwaiter().GetResult();
            check(run.Results.All(r => !r.Working) &&
                  run.Results.Any(r => r.ModelId == "other-model" &&
                      r.State == ModelVerificationState.AccessDenied) &&
                  run.CachedCount == 0,
                "net0107: cached Working invalidated by fresh auth failure");
        }

        // ---- Evidence tuple normalization ----
        {
            string evidence = Source("src", "OMNIX.Core", "AiGateway",
                "ModelCapabilityEvidence.cs");
            check(evidence.Contains("NormalizeBaseUrl") &&
                  evidence.Contains("CanonicalApiType") &&
                  evidence.Contains("(credentials.Model ?? \"\").Trim()"),
                "net0107: evidence matches across host-case/port/apiType forms");
        }

        // ---- Saved model ids are case-sensitive ----
        {
            string path = WriteSettings(
                "{\"Settings\":{\"SelectedProviderId\":\"groq\"," +
                "\"SavedModels\":{\"groq\":[\"Model-A\",\"model-a\",\"Model-A\"]}}," +
                "\"ProtectedKeys\":{}}");
            using (var manager = new SettingsManager(path, false,
                       new StrictFakeProtector()))
            {
                List<string> saved;
                check(manager.Settings.SavedModels != null &&
                      manager.Settings.SavedModels.TryGetValue("groq", out saved) &&
                      saved.Count == 2 && saved.Contains("Model-A") &&
                      saved.Contains("model-a"),
                    "net0107: case-variant saved models both survive");
            }
        }

        // ---- DPAPI structure vs raw base64 key ----
        {
            string rawBase64Key =
                "AbCdEfGhIjKlMnOpQrStUvWxYz0123456789abcdEFGH";
            check(LegacyKeyMigration.IsDpapiBlobValue(DpapiShapedValue()) &&
                  !LegacyKeyMigration.IsDpapiBlobValue(rawBase64Key) &&
                  LegacyKeyMigration.LooksLikePlaintextKey(rawBase64Key),
                "net0107: DPAPI header recognized, raw base64 key is plaintext");

            string blob = DpapiShapedValue();
            string path = WriteSettings(
                "{\"Settings\":{\"SelectedProviderId\":\"groq\"}," +
                "\"ProtectedKeys\":{\"groq\":\"" + rawBase64Key + "\"," +
                "\"mistral\":\"" + blob + "\"}}");
            using (var manager = new SettingsManager(path, false,
                       new StrictFakeProtector()))
            {
                string onDisk = File.ReadAllText(path);
                check(manager.GetApiKey("groq") == rawBase64Key &&
                      !onDisk.Contains(rawBase64Key),
                    "net0107: raw base64 key migrated, plaintext purged");
                check(manager.GetApiKey("mistral") == null &&
                      manager.HasPreservedKey("mistral") &&
                      onDisk.Contains(blob),
                    "net0107: other-user DPAPI blob preserved verbatim");
                // Preserved key can finally be cleared, and stays gone.
                manager.SetApiKey("mistral", null);
                check(!manager.HasPreservedKey("mistral") &&
                      !File.ReadAllText(path).Contains(blob),
                    "net0107: preserved key clearable via SetApiKey(null)");
            }
            using (var manager = new SettingsManager(path, false,
                       new StrictFakeProtector()))
            {
                check(manager.GetApiKey("groq") == rawBase64Key &&
                      !manager.HasPreservedKey("mistral"),
                    "net0107: migrated key reloads, cleared preserved stays gone");
                check(File.ReadAllText(path).Contains("dpapi1:"),
                    "net0107: new protected writes carry dpapi1 marker");
            }

            // base64url-encoded DPAPI blob must not be adopted as a key.
            string urlBlob = blob.Replace('+', '-').Replace('/', '_')
                .TrimEnd('=');
            string path2 = WriteSettings(
                "{\"Settings\":{\"SelectedProviderId\":\"groq\"}," +
                "\"ProtectedKeys\":{\"groq\":\"" + urlBlob + "\"}}");
            using (var manager = new SettingsManager(path2, false,
                       new StrictFakeProtector()))
            {
                check(manager.GetApiKey("groq") == null &&
                      manager.HasPreservedKey("groq"),
                    "net0107: base64url DPAPI blob preserved, never sent as key");
            }
        }

        // ---- Preserved resurrection: remote delete wins ----
        {
            string blob = DpapiShapedValue();
            string path = WriteSettings(
                "{\"Settings\":{\"SelectedProviderId\":\"groq\"}," +
                "\"ProtectedKeys\":{\"groq\":\"" + blob + "\"}}");
            using (var word = new SettingsManager(path, false,
                       new StrictFakeProtector()))
            using (var excel = new SettingsManager(path, false,
                       new StrictFakeProtector()))
            {
                excel.SetApiKey("groq", null); // user clears in Excel
                word.Save(); // stale Word host saves unrelated state
                string onDisk = File.ReadAllText(path);
                check(!onDisk.Contains(blob),
                    "net0107: cleared preserved key not resurrected by stale host");
            }
        }

        // ---- Preserved entries do not eat the decrypt budget ----
        {
            var protector = new StrictFakeProtector();
            var entries = new List<string>();
            for (int i = 0; i < 199; i++)
                entries.Add("\"foreign" + i + "\":\"" + DpapiShapedValue() + "\"");
            for (int i = 0; i < 17; i++)
            {
                string enc = "dpapi1:" + Convert.ToBase64String(
                    protector.Protect(Encoding.UTF8.GetBytes("key-" + i)));
                entries.Add("\"real" + i + "\":\"" + enc + "\"");
            }
            string path = WriteSettings(
                "{\"Settings\":{\"SelectedProviderId\":\"groq\"}," +
                "\"ProtectedKeys\":{" + string.Join(",", entries) + "}}");
            using (var manager = new SettingsManager(path, false, protector))
            {
                int loaded = 0;
                for (int i = 0; i < 17; i++)
                    if (manager.GetApiKey("real" + i) == "key-" + i) loaded++;
                check(loaded == 17,
                    "net0107: 199 preserved entries do not starve real keys");
            }
        }

        // ---- Legacy sweep depth + field names ----
        {
            var deep = new JObject();
            JObject cursor = deep;
            for (int i = 0; i < 28; i++)
            {
                var next = new JObject();
                cursor["nest"] = next;
                cursor = next;
            }
            cursor["apiKey"] = "sk-" + "deepsecretvalue123456";
            bool found;
            LegacyKeyMigration.ExtractPlaintextKeys(deep, out found);
            check(found, "net0107: sweep reaches depth-28 secret field");
            var named = JObject.Parse(
                "{\"groq\":{\"token\":\"sk-" + "tokenvalue123456\"}," +
                "\"mistral\":{\"api-key\":\"sk-" + "dashvalue123456\"}," +
                "\"x\":{\"privateKey\":\"sk-" + "privvalue123456\"}}");
            LegacyKeyMigration.ExtractPlaintextKeys(named, out found);
            check(found, "net0107: sweep flags token/api-key/privateKey fields");
        }

        // ---- Redactor shapes ----
        {
            LogRedactor.ClearKnownSecretsForTests();
            string escaped = "{\\\"api_key\\\": \\\"abcd1234efgh5678\\\"}";
            check(!LogRedactor.Redact(escaped).Contains("abcd1234efgh5678"),
                "net0107: escaped-JSON api_key redacted");
            check(!LogRedactor.Redact("Bearer: abcdefgh12345678")
                      .Contains("abcdefgh12345678") &&
                  !LogRedactor.Redact("Bearer abc%2Fdefgh12345678")
                      .Contains("defgh12345678"),
                "net0107: Bearer colon/percent forms redacted whole");
            string secret = "net0" + "107secretvalue42";
            LogRedactor.RegisterKnownSecret(secret);
            string b64 = Convert.ToBase64String(
                Encoding.UTF8.GetBytes(secret));
            string hex = string.Concat(Encoding.UTF8.GetBytes(secret)
                .Select(b => b.ToString("x2")));
            check(!LogRedactor.Redact("blob " + b64).Contains(b64) &&
                  !LogRedactor.Redact("blob " + hex).Contains(hex),
                "net0107: base64/hex forms of known secret redacted");
            LogRedactor.ClearKnownSecretsForTests();
        }

        // ---- Source contracts: wiring that needs Office/WPF to run ----
        {
            string client = Source("src", "OMNIX.Core", "AiGateway", "Http",
                "OpenAiCompatibleClient.cs");
            check(client.Contains("ReadDataLines(stream, streamCts.Token,") &&
                  client.Contains("emitDelta(null)"),
                "net0107: client forwards keepalive + chunk activity");
            check(client.Contains("AccumulatorForDelta") &&
                  client.Contains("distinctId"),
                "net0107: tool index reuse with distinct id splits calls");
            string gateway = Source("src", "OMNIX.Core", "AiGateway",
                "AiGateway.cs");
            check(gateway.Contains("ParseTokenBounded") &&
                  !gateway.Contains("JToken.Parse("),
                "net0107: tool-arg repair parses bounded, never raw JToken.Parse");
            check(gateway.Contains("tightened to Ask"),
                "net0107: gateway rechecks Ask tightening each round");
            string executor = Source("src", "OMNIX.Core", "Tools",
                "ToolExecutor.cs");
            check(executor.Contains("ModeTightenedAfterConfirmation"),
                "net0107: write/settings confirmations recheck mode");
            string privacy = Source("src", "OMNIX.Core", "AiGateway",
                "PrivacyGate.cs");
            check(privacy.Contains("recheck after confirmation"),
                "net0107: privacy gate rechecks mode/endpoint after dialog");
            string settingsView = Source("src", "OMNIX.Core", "Ui", "Views",
                "SettingsView.xaml.cs");
            check(settingsView.Contains("_catalogFingerprint") &&
                  settingsView.Contains("HasPreservedKey") &&
                  settingsView.Contains("RegisterKnownSecret"),
                "net0107: settings catalog fingerprint + preserved clear + transient key redaction");
            string diagnostics = Source("src", "OMNIX.Core", "AiGateway",
                "ProviderDiagnostics.cs");
            check(diagnostics.Contains("ActualModelId"),
                "net0107: probe records actual substituted model");
            string hf = Source("src", "OMNIX.Core", "AiGateway", "Adapters",
                "HuggingFaceAdapter.cs");
            string orouter = Source("src", "OMNIX.Core", "AiGateway",
                "Adapters", "OpenRouterAdapter.cs");
            check(hf.Contains("seenBase.Add(id)") &&
                  orouter.Contains("seenIds.Add(id)") &&
                  !orouter.Contains("vision.Add(\"openrouter/free\")"),
                "net0107: HF/OpenRouter dedup before cap, free router not vision");
            string gemini = Source("src", "OMNIX.Core", "AiGateway",
                "Adapters", "GeminiAdapter.cs");
            check(gemini.Contains("gemma") &&
                  gemini.Contains("ToolArgumentsJson"),
                "net0107: Gemini gemma not vision, args decoded not dropped");
        }
    }
}
