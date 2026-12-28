using System.Net.Http;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Provider/agent/settings particle hunt (net0607, 2026-12-24 06:07):
// lowercase [done] merge, second unclosed tool fence at EOF, Gemini
// null/string args, post-terminal message tool_calls, bare-host //
// version segment, non-ASCII Retry-After digits, success envelope
// with message, BLOCK_REASON_UNSPECIFIED, non-ASCII header name,
// spaced function-declarations rejection, base64url known secret,
// usage cache/thoughts, retryDelay second occurrence, loopback
// AgentRouter in LocalOnly, fingerprint name escaping, string content
// parts, padded model ids in settings. Mocked shapes only.
public static class BughuntNet0607Tests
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

    public static void Run(Action<bool, string> check)
    {
        // 1. Lowercase [done] dispatches as its own SSE event.
        {
            var lines = SseLineReader.ReadDataLines(
                new MemoryStream(Encoding.UTF8.GetBytes(
                    "data: {\"choices\":[{\"delta\":{\"content\":\"hi\"}}]}\n" +
                    "data: [done]\n" +
                    "data: {\"usage\":{\"prompt_tokens\":3}}\n\n")),
                CancellationToken.None).ToList();
            check(lines.Count == 3 && lines[1] == "[done]",
                "net0607: lowercase [done] not merged into next chunk");
        }

        // 2. A second, unclosed omnix_tool fence is truncation.
        check(!ProviderProtocol.ShouldAcceptEofWithoutTerminal(
                "```omnix_tool\n{\"tool\":\"x\",\"args\":{}}\n```\n" +
                "```omnix_tool\n{\"tool\":\"y\"", false),
            "net0607: second unclosed tool fence rejected at EOF");
        check(ProviderProtocol.ShouldAcceptEofWithoutTerminal(
                "```omnix_tool\n{\"tool\":\"x\",\"args\":{}}\n```\n" +
                "```omnix_tool\n{\"tool\":\"y\",\"args\":{}}\n```", false),
            "net0607: two closed tool fences accepted at EOF");

        // 3. Gemini functionCall args null / string form.
        {
            var nullArgs = ProviderProtocol.ParseGeminiFunctionCalls(
                JObject.Parse("{\"candidates\":[{\"content\":{\"parts\":" +
                    "[{\"functionCall\":{\"name\":\"omnix_tool\",\"args\":null}}]}}]}"));
            check(nullArgs.Count == 1 && nullArgs[0].Value == "{}",
                "net0607: Gemini args:null becomes empty object");
            var stringArgs = ProviderProtocol.ParseGeminiFunctionCalls(
                JObject.Parse("{\"candidates\":[{\"content\":{\"parts\":" +
                    "[{\"functionCall\":{\"name\":\"omnix_tool\"," +
                    "\"args\":\"{\\\"tool\\\":\\\"x\\\"}\"}}]}}]}"));
            check(stringArgs.Count == 1 &&
                  stringArgs[0].Value == "{\"tool\":\"x\"}",
                "net0607: Gemini string args not double-quoted");
        }

        // 4. Post-terminal choices[0].message.tool_calls is payload.
        {
            var tracker = new ProviderStreamTracker();
            JObject chunk;
            tracker.Observe(
                "{\"choices\":[{\"finish_reason\":\"stop\",\"delta\":{}}]}",
                out chunk);
            check(tracker.Observe(
                    "{\"choices\":[{\"message\":{\"tool_calls\":[{\"id\":\"c1\"}]}}]}",
                    out chunk) == ProviderStreamEvent.Malformed,
                "net0607: post-terminal message tool_calls malformed");
            var tracker2 = new ProviderStreamTracker();
            tracker2.Observe(
                "{\"choices\":[{\"finish_reason\":\"stop\",\"delta\":{}}]}",
                out chunk);
            check(tracker2.Observe(
                    "{\"choices\":[{\"message\":{\"function_call\":{\"name\":\"x\"}}}]}",
                    out chunk) == ProviderStreamEvent.Malformed,
                "net0607: post-terminal message function_call malformed");
        }

        // 5. Bare host with // keeps the default version segment.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                "https://host//", CustomApiMode.OpenAi) ==
              "https://host/v1",
            "net0607: bare host // gets /v1");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                "https://host//", CustomApiMode.Gemini) ==
              "https://host/v1beta",
            "net0607: bare host // gets /v1beta");

        // 6. Non-ASCII digit Retry-After is absent, not one hour.
        check(ProviderProtocol.ParseRetryAfterHeader(
                "٥", DateTimeOffset.UtcNow) == null,
            "net0607: Arabic-Indic Retry-After digit reads absent");
        check(ProviderProtocol.ParseRetryAfterHeader(
                "99999999999999999999", DateTimeOffset.UtcNow) == 3600,
            "net0607: ASCII Retry-After overflow still caps at 3600");

        // 7. Success envelope with a message keeps the answer.
        check(!ProviderProtocol.HasEmbeddedError(JObject.Parse(
                "{\"error\":{\"success\":true,\"message\":\"ok\"}," +
                "\"choices\":[{}]}")),
            "net0607: error success:true with message is not an error");
        check(!ProviderProtocol.HasEmbeddedError(JObject.Parse(
                "{\"error\":{\"ok\":true,\"status\":\"success\"}}")),
            "net0607: error ok:true with status is not an error");
        check(ProviderProtocol.HasEmbeddedError(JObject.Parse(
                "{\"error\":{\"success\":true,\"code\":429}}")),
            "net0607: success:true with code 429 still fails");

        // 8. BLOCK_REASON_UNSPECIFIED is not a block.
        {
            var tracker = new ProviderStreamTracker();
            JObject chunk;
            check(tracker.Observe(
                    "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"hi\"}]}}]," +
                    "\"promptFeedback\":{\"blockReason\":\"BLOCK_REASON_UNSPECIFIED\"}}",
                    out chunk) == ProviderStreamEvent.Chunk,
                "net0607: BLOCK_REASON_UNSPECIFIED chunk is content");
            var tracker2 = new ProviderStreamTracker();
            // Union with v0.2 net2107: a real blockReason is a
            // content-filter terminal (not content, not a provider
            // outage error); BLOCK_REASON_UNSPECIFIED above is content.
            check(tracker2.Observe(
                    "{\"promptFeedback\":{\"blockReason\":\"SAFETY\"}}",
                    out chunk) == ProviderStreamEvent.Terminal &&
                  tracker2.FinishReason ==
                      ProviderProtocol.FinishContentFilter,
                "net0607: real blockReason still a content-filter terminal");
        }

        // 9. Header names are RFC tokens (ASCII only).
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Tést") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Test"),
            "net0607: non-ASCII extra header name rejected");

        // 10. Spaced function-declarations rejection is native-tool.
        check(ProviderProtocol.LooksLikeNativeToolRejection(400,
                "{\"error\":{\"message\":\"Function declarations are " +
                "not supported for this model\"}}"),
            "net0607: spaced function declarations rejection detected");

        // 11. Base64url / unpadded forms of a known secret redact.
        {
            LogRedactor.ClearKnownSecretsForTests();
            try
            {
                string secret = ">>>???testkey123";
                LogRedactor.RegisterKnownSecret(secret);
                string urlForm = Convert.ToBase64String(
                        Encoding.UTF8.GetBytes(secret))
                    .Replace('+', '-').Replace('/', '_').TrimEnd('=');
                check(!LogRedactor.Redact("copy " + urlForm + " end")
                        .Contains(urlForm),
                    "net0607: base64url known secret redacted");
                string unpadded = Convert.ToBase64String(
                    Encoding.UTF8.GetBytes(secret)).TrimEnd('=');
                check(!LogRedactor.Redact("copy " + unpadded + " end")
                        .Contains(unpadded),
                    "net0607: unpadded base64 known secret redacted");
            }
            finally { LogRedactor.ClearKnownSecretsForTests(); }
        }

        // 12. Usage totals include Anthropic cache / Gemini thoughts.
        {
            int? prompt, completion;
            ProviderProtocol.ExtractUsage(JObject.Parse(
                "{\"usage\":{\"input_tokens\":100," +
                "\"cache_read_input_tokens\":50," +
                "\"cache_creation_input_tokens\":10,\"output_tokens\":20}}"),
                out prompt, out completion);
            check(prompt == 160 && completion == 20,
                "net0607: Anthropic usage includes cache tokens");
            ProviderProtocol.ExtractUsage(JObject.Parse(
                "{\"usageMetadata\":{\"promptTokenCount\":100," +
                "\"toolUsePromptTokenCount\":5,\"candidatesTokenCount\":20," +
                "\"thoughtsTokenCount\":30}}"),
                out prompt, out completion);
            check(prompt == 105 && completion == 50,
                "net0607: Gemini usage includes tool/thought tokens");
        }

        // 13. retryDelay: a bogus first mention must not hide the real one.
        check(ProviderProtocol.BodyRetryAfterSeconds(
                "{\"message\":\"retryDelay mentioned\",\"error\":{\"details\":" +
                "[{\"retryDelay\":\"bogus\"},{\"retryDelay\":\"30s\"}]}}") == 30,
            "net0607: second retryDelay occurrence honored");

        // 14. Loopback AgentRouter resolves in LocalOnly like Custom
        // (source-verified; PrivacyGate not in the net8 compile set).
        {
            string gate = Source("src", "OMNIX.Core", "AiGateway",
                "PrivacyGate.cs");
            check(gate.Contains("ResolveSelectedLoopbackEndpoint") &&
                  gate.Contains("\"agentrouter\"") &&
                  gate.Contains("settings.EndpointConfig(id)"),
                "net0607: loopback AgentRouter accepted in LocalOnly");
        }

        // 15. Fingerprint canonical form escapes property names.
        check(DuplicateCallBreaker.Fingerprint("tool",
                  "{\"x\\\":1,\\\"y\":2}") !=
              DuplicateCallBreaker.Fingerprint("tool",
                  "{\"x\":1,\"y\":2}"),
            "net0607: fingerprint distinguishes quoted property names");

        // 16. Content array of bare strings is assistant text.
        check(ProviderProtocol.ExtractOpenAiContent(
                JArray.Parse("[\"hello \",\"world\"]")) == "hello world",
            "net0607: string content parts joined");

        // 17. Padded model ids normalize in settings.
        {
            var settings = OmnixSettings.CreateDefaults();
            settings.Models["groq"] = "  model-a  ";
            settings.CustomProvider.Model = "  model-b  ";
            settings.CustomProvider.BaseUrl = "  https://host/v1  ";
            settings.ClampLimits();
            check(settings.Models["groq"] == "model-a" &&
                  settings.CustomProvider.Model == "model-b" &&
                  settings.CustomProvider.BaseUrl == "https://host/v1",
                "net0607: padded model/endpoint settings trimmed");
        }

        // 18. Consent epoch: privacy tighten+restore cannot resurrect
        // a cached per-request approval (source-verified).
        check(Source("src", "OMNIX.Core", "AiGateway", "PrivacyGate.cs")
                  .Contains("SessionEpoch") &&
              Source("src", "OMNIX.Core", "AiGateway", "AiGateway.cs")
                  .Contains("_privacy.SessionEpoch"),
            "net0607: approval cache keys on consent epoch");

        // 19. CamelCase token assignments redact.
        {
            string redacted = LogRedactor.Redact(
                "{\"refreshToken\":\"AbCdEfGhIjKlMnOp\"," +
                "\"accessToken\":\"QrStUvWxYz123456\"}");
            check(!redacted.Contains("AbCdEfGhIjKlMnOp") &&
                  !redacted.Contains("QrStUvWxYz123456"),
                "net0607: camelCase token values redacted");
        }

        // 20. Export redaction drops whole paths / bare endpoints.
        {
            string exported = LogRedactor.RedactForExport(
                "endpoint api.internal.example:8443/v1/models " +
                "file \\\\NAS\\share\\Tax2026.xlsx " +
                "and /home/ali/projects/Tax2026.xlsx");
            check(!exported.Contains("api.internal.example") &&
                  !exported.Contains("Tax2026") &&
                  !exported.Contains("NAS"),
                "net0607: export drops bare endpoint and path tails");
        }

        // 21. Explicit corrupt recovery keeps preserved ciphertext.
        {
            string blob = "dpapi1:" + Convert.ToBase64String(
                new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 });
            string path = Path.Combine(Path.GetTempPath(),
                "omnix-net0607-" + Guid.NewGuid().ToString("N") + ".dat");
            File.WriteAllText(path, "OMNIXS01{\"settings\":" +
                "{\"SchemaVersion\":6},\"protectedKeys\":{\"groq\":\"" +
                blob + "\"}}");
            using (var host = new SettingsManager(path, false,
                       new FakeProtector()))
            {
                check(host.HasPreservedKey("groq"),
                    "net0607: preserved key loaded before corruption");
                File.WriteAllText(path, "OMNIXS01{not json");
                host.SaveExplicit();
                check(host.LastSaveSucceeded &&
                      host.HasPreservedKey("groq") &&
                      File.ReadAllText(path).Contains(blob),
                    "net0607: corrupt recovery keeps preserved ciphertext");
            }
        }

        // 22. Numeric respelling is the same fingerprint.
        check(DuplicateCallBreaker.Fingerprint("tool", "{\"value\":1}") ==
              DuplicateCallBreaker.Fingerprint("tool", "{\"value\":1.0}") &&
              DuplicateCallBreaker.Fingerprint("tool", "{\"value\":100}") ==
              DuplicateCallBreaker.Fingerprint("tool", "{\"value\":1e2}"),
            "net0607: numeric respelling keeps fingerprint");
    }
}

// ---- Lane-side counterpart (post-freeze net lane, same cycle name,
// different checks): kept whole as BughuntNet0607LaneTests so neither side's
// checks are lost in the merge. ----

// Provider/mode/settings bug-hunt lane (2026-12-25 06:07): 05:37
// backlog (signature-window exhaustion by harmless mentions,
// Settings-test vs local-probe shared instance, multi-model
// selection + API-key mask deep hunt) + fresh particles.
public static class BughuntNet0607LaneTests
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

    private static string ReadError(string body)
    {
        using (var response = new HttpResponseMessage(
                   System.Net.HttpStatusCode.BadRequest))
        {
            response.Content = new StringContent(body, Encoding.UTF8);
            return SseLineReader.ReadErrorBodyAsync(
                response, CancellationToken.None)
                .GetAwaiter().GetResult();
        }
    }

    // Harmless stem mentions spread through an echoed request: each
    // one used to retain prev+chunk+next (~24K), so two mentions
    // exhausted the 48K keyword budget and the real signature
    // later in the body was dropped.
    private static string Harmless(string mention, int count)
    {
        var sb = new StringBuilder();
        sb.Append(new string('x', 100 * 1024));
        for (int i = 0; i < count; i++)
        {
            sb.Append(mention).Append(i).Append("; ");
            sb.Append(new string('x', 3000));
        }
        return sb.ToString();
    }

    public static void Run(Action<bool, string> check)
    {
        string tail = new string('y', 100 * 1024);

        string toolBody = ReadError(
            Harmless("the tool catalog entry is fine ", 60) +
            " tools are not supported by this model " + tail);
        check(ProviderProtocol.LooksLikeNativeToolRejection(400, toolBody),
            "net0607 tool signature after harmless tool mentions retained");

        string capBody = ReadError(
            Harmless("max_tokens is set to a value ", 60) +
            " 'max_tokens' is not supported, use 'max_completion_tokens' " +
            tail);
        check(ProviderProtocol.LooksLikeMaxTokensRejection(400, capBody),
            "net0607 max_tokens signature after harmless mentions retained");

        string retryBody = ReadError(
            Harmless("retry policy entry is fine ", 60) +
            " {\"retry_after_seconds\": 42} " + tail);
        check(ProviderProtocol.BodyRetryAfterSeconds(retryBody) == 42,
            "net0607 body retry-after after harmless retry mentions retained");

        string guardBody = ReadError(
            Harmless("guardrail profile entry is fine ", 60) +
            " No endpoints available matching your guardrail " +
            "restrictions and data policy " + tail);
        check(guardBody.IndexOf(
                  "No endpoints available matching your guardrail",
                  StringComparison.OrdinalIgnoreCase) >= 0,
            "net0607 guardrail signature after harmless mentions retained");

        check(toolBody.Length < 200 * 1024 && retryBody.Length < 200 * 1024,
            "net0607 retained error body stays bounded");

        string benign = ReadError(
            Harmless("the tool catalog entry is fine ", 60) + tail);
        check(!ProviderProtocol.LooksLikeNativeToolRejection(400, benign),
            "net0607 harmless mentions alone earn no false rejection");

        // ---- Backlog: local probe on the shared registry instance.
        // Settings test already uses a fresh adapter; the probe
        // Configure()d the shared ollama/lmstudio instance and
        // refreshed the model hint through it, so a concurrent
        // probe/test could swap its state mid-flight.
        string router = Source("src", "OMNIX.Core", "AiGateway",
            "PrivacyGate.cs");
        string registry = Source("src", "OMNIX.Core", "AiGateway",
            "ProviderRegistry.cs");
        check(router.Contains("CreateRequestInstance(p.Info.Id)") &&
              registry.Contains(
                  "RefreshLocalModelHintAsync(string id,\n            IProviderAdapter adapter") ||
              registry.Contains("IProviderAdapter adapter, CancellationToken"),
            "net0607 local probe uses per-probe adapter instance");

        // ---- Multi-model selection deep hunt: chat model menu.
        // SavedModels may hold 100 providers x 500 models; building
        // 50k MenuItems froze the pane, and the checked row compared
        // provider ids ordinally so a case-variant stored key never
        // showed the selected model checked.
        string chat = Source("src", "OMNIX.Core", "Ui", "Views",
            "ChatView.xaml.cs");
        check(chat.Contains("MaxModelMenuItems") &&
              chat.Contains("OrdinalIgnoreCase") &&
              chat.Contains("settings.SelectedProviderId"),
            "net0607 chat model menu bounded, checked row case-insensitive");

        // Unkeeping the model a confirmed pending switch targets:
        // ApplyPending at next request start re-kept and selected
        // it, overriding the user's latest explicit unkeep.
        string settingsView = Source("src", "OMNIX.Core", "Ui",
            "Views", "SettingsView.xaml.cs");
        int rememberAt = settingsView.IndexOf("private void RememberModel",
            StringComparison.Ordinal);
        string remember = rememberAt >= 0
            ? settingsView.Substring(rememberAt,
                Math.Min(6000, settingsView.Length - rememberAt)) : "";
        // Select already clears pending once; unkeep must clear it
        // too (a second site), or this check passes on select alone.
        int pendingClears = 0, scan = 0;
        while ((scan = remember.IndexOf("PendingModel = null", scan,
                   StringComparison.Ordinal)) >= 0)
        { pendingClears++; scan++; }
        check(pendingClears >= 2,
            "net0607 unkeep cancels pending switch to same model");

        // ---- API-key mask deep hunt: revealed plain key on unload.
        // Tab-leave re-masks via SavePendingEdits, but Unloaded
        // (pane/host teardown without tab switch) left the plain
        // key sitting in the collapsed visual tree.
        int unloadAt = settingsView.IndexOf("Unloaded +=",
            StringComparison.Ordinal);
        string unload = unloadAt >= 0
            ? settingsView.Substring(unloadAt,
                Math.Min(1800, settingsView.Length - unloadAt)) : "";
        // Provenance (NET3): unload now delegates to MaskApiKey()
        // (ui2207 refactor, NET2) instead of inlining the clear;
        // pin the delegation plus MaskApiKey's own clear/flag.
        int maskAt = settingsView.IndexOf("public void MaskApiKey()",
            StringComparison.Ordinal);
        string mask = maskAt >= 0
            ? settingsView.Substring(maskAt,
                Math.Min(900, settingsView.Length - maskAt)) : "";
        check(unload.Contains("MaskApiKey()") &&
              mask.Contains("ApiKeyPlainBox.Text = \"\"") &&
              mask.Contains("_apiKeyVisible = false"),
            "net0607 unload re-masks revealed api key");

        // Healthy (disprove): every load/provider switch re-masks.
        int loadAt = settingsView.IndexOf("private void LoadStoredApiKey",
            StringComparison.Ordinal);
        string load = loadAt >= 0
            ? settingsView.Substring(loadAt,
                Math.Min(900, settingsView.Length - loadAt)) : "";
        check(load.Contains("ApiKeyPlainBox.Text = \"\"") &&
              load.Contains("ApiKeyEyeButton.IsChecked = false") &&
              load.Contains("_apiKeyVisible = false"),
            "net0607 stored key load always re-masks (healthy)");

        // Healthy (disprove): several kept models at once survive
        // normalization; model ids stay case-sensitive, provider
        // keys merge case-insensitively, duplicates fold.
        var settings = new OmnixSettings
        {
            SavedModels = new Dictionary<string, List<string>>
            {
                { "Gemini", new List<string> { "model-a", "model-b" } },
                { "gemini", new List<string> { "Model-A", "model-a", " model-c " } }
            }
        };
        settings.ClampLimits();
        List<string> kept;
        bool multiOk = settings.SavedModels != null &&
            settings.SavedModels.TryGetValue("gemini", out kept) &&
            kept.Count == 4 && kept.Contains("model-a") &&
            kept.Contains("model-b") && kept.Contains("Model-A") &&
            kept.Contains("model-c");
        check(multiOk,
            "net0607 several kept models survive normalization (healthy)");
    }
}
