using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Localization;
using OMNIX.Core.Settings;

// Provider/agent/settings fresh hunt (net1107, 2026-12-24 11:07).
// Mocked/source shapes only; no live provider, no real Windows.
public static class BughuntNet1107Tests
{
    private sealed class FakeProtector : ISettingsProtector
    {
        public byte[] Protect(byte[] plain)
        {
            var r = new byte[plain.Length + 1];
            r[0] = 0xA5;
            for (int i = 0; i < plain.Length; i++)
                r[i + 1] = (byte)(plain[i] ^ 0x5A);
            return r;
        }
        public byte[] Unprotect(byte[] b)
        {
            if (b.Length == 0 || b[0] != 0xA5)
                throw new InvalidOperationException("fake DPAPI failure");
            var r = new byte[b.Length - 1];
            for (int i = 0; i < r.Length; i++) r[i] = (byte)(b[i + 1] ^ 0x5A);
            return r;
        }
    }

    private static string ReadSource(params string[] parts)
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            string candidate = cwd;
            foreach (string part in parts)
                candidate = Path.Combine(candidate, part);
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
            cwd = Path.GetDirectoryName(cwd);
        }
        return "";
    }

    private static string TempPath()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-net1107-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "settings.dat");
    }

    private static object CallStatic(Type type, string name,
        params object[] args)
    {
        MethodInfo m = type.GetMethod(name,
            BindingFlags.Public | BindingFlags.Static);
        if (m == null) return null;
        return m.Invoke(null, args);
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Scalar tool arguments became {} and could execute.
        {
            object scalar = CallStatic(typeof(ProviderProtocol),
                "ToolArgumentsJsonOrMalformed",
                new object[] { JToken.Parse("42") });
            object absent = CallStatic(typeof(ProviderProtocol),
                "ToolArgumentsJsonOrMalformed", new object[] { null });
            object obj = CallStatic(typeof(ProviderProtocol),
                "ToolArgumentsJsonOrMalformed",
                new object[] { JToken.Parse("{\"a\":1}") });
            check(scalar != null &&
                  ((string)scalar).Contains("MALFORMED") &&
                  (string)absent == "{}" &&
                  (string)obj == "{\"a\":1}",
                "net1107: scalar tool args malformed, absent is {}");
            string client = ReadSource("src", "OMNIX.Core", "AiGateway",
                "Http", "OpenAiCompatibleClient.cs");
            string ollama = ReadSource("src", "OMNIX.Core", "AiGateway",
                "Adapters", "OllamaAdapter.cs");
            check(client.Contains("ToolArgumentsJsonOrMalformed") &&
                  (ollama.Contains("ToolArgumentsJsonOrMalformed") ||
                   ollama.Contains("NativeToolArgumentsJson")),
                "net1107: whole-body/streaming/ollama use scalar guard");
        }

        // 2. Index-less fragment for reused id -> most recent call.
        {
            string client = ReadSource("src", "OMNIX.Core", "AiGateway",
                "Http", "OpenAiCompatibleClient.cs");
            check(client.Contains(
                    "for (int ci = ordered.Count - 1; ci >= 0; ci--)"),
                "net1107: exact-id match scans most-recent first");
        }

        // 3. Space-padded asctime Retry-After (day 1-9).
        {
            int? secs = ProviderProtocol.ParseRetryAfterHeader(
                "Tue Oct  6 07:28:00 2026",
                new DateTimeOffset(2026, 10, 6, 7, 27, 0, TimeSpan.Zero));
            check(secs.HasValue && secs.Value == 60,
                "net1107: space-padded asctime Retry-After parsed");
        }

        // 4. Anthropic seed+delta near cap must not throw early.
        {
            var input = new ProviderProtocol.AnthropicToolInput();
            input.SeedFromBlockStart(JToken.Parse(
                "{\"x\":\"" + new string('a', 100000) + "\"}"));
            MethodInfo m = typeof(ProviderProtocol.AnthropicToolInput)
                .GetMethod("WouldExceed");
            object over = m == null ? null : m.Invoke(input,
                new object[] { new string('b', 40000), 131072 });
            object wsOver = m == null ? null : m.Invoke(input,
                new object[] { new string(' ', 40000), 131072 });
            check(over != null && !(bool)over && (bool)wsOver,
                "net1107: anthropic delta cap ignores replaced seed");
            string client = ReadSource("src", "OMNIX.Core", "AiGateway",
                "Http", "OpenAiCompatibleClient.cs");
            check(client.Contains("AnthropicInput.WouldExceed"),
                "net1107: client checks WouldExceed before append");
        }

        // 5. Cursor/Gemini pagination stops on no-new-ids page.
        {
            string client = ReadSource("src", "OMNIX.Core", "AiGateway",
                "Http", "OpenAiCompatibleClient.cs");
            check(client.Contains("geminiBeforePage") &&
                  client.Contains("cursorBeforePage"),
                "net1107: cursor/gemini pagination stops on empty page");
        }

        // 6. Whitespace id shadows valid name; whitespace cursor.
        {
            var models = ProviderProtocol.ParseDataModels(
                JObject.Parse("{\"data\":[{\"id\":\" \",\"name\":\"model-a\"}]}"));
            check(models.Count == 1 && models[0] == "model-a",
                "net1107: whitespace catalog id falls back to name");
            string client = ReadSource("src", "OMNIX.Core", "AiGateway",
                "Http", "OpenAiCompatibleClient.cs");
            check(client.Contains("FirstNonWhitespace") ||
                  client.Contains("IsNullOrWhiteSpace(cursor)"),
                "net1107: whitespace cursor treated as absent");
        }

        // 7. Re-selecting current mode cancels pending loosening.
        {
            string chat = ReadSource("src", "OMNIX.Core", "Ui", "Views",
                "ChatView.xaml.cs");
            check(chat.Contains("settings.AgentMode == mode") &&
                  chat.Contains("PendingAgentMode = null"),
                "net1107: re-selecting current mode cancels pending");
        }

        // 8. Later failed/cancelled write clears lastWriteVerified.
        {
            string gw = ReadSource("src", "OMNIX.Core", "AiGateway",
                "AiGateway.cs");
            int clears = 0, at = 0;
            while ((at = gw.IndexOf("lastWriteVerified = false;", at,
                       StringComparison.Ordinal)) >= 0)
            { clears++; at += 10; }
            check(clears >= 3,
                "net1107: failed/cancelled writes clear verified flag");
        }

        // 9. fa activity labels fully localized for new tokens.
        {
            string[] labels =
            {
                "settings · update_omnix_settings · at=confirmation · why=user_decision",
                "retrying · attempt 2 · at=provider · why=transient_failure",
                "reading model reply · tool=read_document",
                "repairing tool call · why=malformed_tool_args",
                "alignment · execute now, no more listing",
                "plan required · submit_execution_plan",
                "no valid answer · why=no_model_selected",
                "no valid answer · why=raw_tool_xml_unparsed",
                "no valid answer · why=discovery_loop"
            };
            bool clean = true;
            foreach (string label in labels)
            {
                string fa = ActivityLabels.Localize(label, "fa");
                if (fa.Contains("confirmation") ||
                    fa.Contains("user decision") ||
                    fa.Contains("retrying") ||
                    fa.Contains("transient failure") ||
                    fa.Contains("reading model reply") ||
                    fa.Contains("repairing tool call") ||
                    fa.Contains("execute now") ||
                    fa.Contains("required") ||
                    fa.Contains("no model selected") ||
                    fa.Contains("raw tool xml unparsed") ||
                    fa.Contains("discovery loop") ||
                    fa.StartsWith("settings ", StringComparison.Ordinal) ||
                    fa.StartsWith("alignment ", StringComparison.Ordinal))
                    clean = false;
            }
            check(clean, "net1107: fa activity labels have no English fragments");
        }

        // 10. Watchdog timeout recorded once with precise cause.
        {
            string gw = ReadSource("src", "OMNIX.Core", "AiGateway",
                "AiGateway.cs");
            check(gw.Contains("watchdogReported") &&
                  gw.Contains("if (!watchdogReported)"),
                "net1107: watchdog timeout not re-recorded generically");
        }

        // 11. confirmation_wait exited on outcome at all sites.
        {
            string exec = ReadSource("src", "OMNIX.Core", "Tools",
                "ToolExecutor.cs");
            check(exec.Contains("ExitConfirmationWait"),
                "net1107: confirmation_wait exited after outcome");
        }

        // 12. External rotation not resurrected by untouched box.
        {
            string view = ReadSource("src", "OMNIX.Core", "Ui", "Views",
                "SettingsView.xaml.cs");
            check(view.Contains("bool keyDirty = _apiKeyTouched"),
                "net1107: external refresh keys dirty off touched flag");
        }

        // 13. Vision invalidation only own endpoint, persisted.
        {
            string view = ReadSource("src", "OMNIX.Core", "Ui", "Views",
                "SettingsView.xaml.cs");
            check(view.Contains("InvalidateVisionForKeyRotation") &&
                  view.Contains("SaveExplicit()"),
                "net1107: vision invalidation scoped and persisted");
        }

        // 14. Catalog fingerprint canonical for presets.
        {
            string view = ReadSource("src", "OMNIX.Core", "Ui", "Views",
                "SettingsView.xaml.cs");
            check(view.Contains("CanonicalCatalogBaseUrl") &&
                  !view.Contains(".TrimEnd('/').ToLowerInvariant()"),
                "net1107: catalog fingerprint canonical, path case kept");
        }

        // 15. Padded protectedKeys id normalized at load.
        {
            var protector = new FakeProtector();
            string blob = "dpapi1:" + Convert.ToBase64String(
                protector.Protect(Encoding.UTF8.GetBytes(
                    "gsk-padded-key-1234567890")));
            string path = TempPath();
            File.WriteAllText(path, "OMNIXS01{\"settings\":" +
                "{\"SchemaVersion\":6},\"protectedKeys\":{\" groq \":\"" +
                blob + "\"}}");
            using (var host = new SettingsManager(path, false, protector))
            {
                check(host.GetApiKey("groq") ==
                      "gsk-padded-key-1234567890",
                    "net1107: padded protected key id loads trimmed");
                host.SetApiKey("groq", null);
                check(string.IsNullOrEmpty(host.GetApiKey("groq")) &&
                      !File.ReadAllText(path).Contains(blob),
                    "net1107: padded protected key clearable from disk");
            }
        }

        // 16. ClampLimits dedupes before capping model maps.
        {
            var settings = new OmnixSettings();
            settings.Models = new Dictionary<string, string>();
            for (int i = 0; i < 100; i++)
                settings.Models["provider" + i] = "model" + i;
            settings.Models["Provider0"] = "";
            settings.SavedModels =
                new Dictionary<string, List<string>>();
            var saved = new List<string>();
            for (int i = 0; i < 500; i++) saved.Add("model" + i);
            saved.Insert(0, "model0");
            settings.SavedModels["groq"] = saved;
            settings.ClampLimits();
            check(settings.Models.Count == 100 &&
                  settings.Models.ContainsKey("provider99") &&
                  settings.SavedModels["groq"].Count == 500 &&
                  settings.SavedModels["groq"].Contains("model499"),
                "net1107: model maps dedupe before cap, uniques kept");
        }

        // 17. Availability failures must not shorten long cooldown;
        //     provider-bucket last failure visible in model snapshot.
        //     (ProviderHealth needs WPF OmnixException: source pins.)
        {
            string health = ReadSource("src", "OMNIX.Core", "AiGateway",
                "ProviderHealth.cs");
            check(health.Contains("DateTime thresholdUntil") &&
                  health.Contains("state.CircuitOpenUntilUtc.Value < thresholdUntil"),
                "net1107: later failures do not shorten long cooldown");
            check(health.Contains("providerState.LastFailureUtc") &&
                  health.Contains("providerState.LastErrorCode"),
                "net1107: snapshot last failure matches open circuit");
        }

        // 18. Model-specific 403/402 keeps cached verdicts; fresh
        //     401 invalidates and publishes the correction.
        {
            Func<int, ModelTestRunResult> runWith = status =>
            {
                var published = new List<ModelVerificationResult>();
                var run = ModelTestPipeline.RunAsync(
                    new[] { "model-a", "model-b" }, "model-b",
                    ct => Task.FromResult(new ConnectionTestResult
                    {
                        State = ConnectionTestState.Connected,
                        DiscoveredModels = new[] { "model-a", "model-b" }
                    }),
                    (model, ct) => Task.FromResult(
                        new ModelVerificationResult
                        {
                            ModelId = model,
                            State = ModelTestPipeline
                                .StateForHttpStatus(status),
                            HttpStatus = status,
                            ErrorCategory = "AUTH_ERROR",
                            Summary = "denied"
                        }),
                    null,
                    (result, done, total) => published.Add(result),
                    2, TimeSpan.FromSeconds(5), CancellationToken.None,
                    model => model == "model-a"
                        ? new ModelVerificationResult
                        {
                            ModelId = model,
                            State = ModelVerificationState.Working,
                            ToolCallingVerified = true,
                            Summary = "working"
                        }
                        : null).GetAwaiter().GetResult();
                return run;
            };
            var run403 = runWith(403);
            var a403 = run403.Results.First(r => r.ModelId == "model-a");
            var run402 = runWith(402);
            var a402 = run402.Results.First(r => r.ModelId == "model-a");
            check(a403.State == ModelVerificationState.Working &&
                  a402.State == ModelVerificationState.Working,
                "net1107: model 403/402 keeps cached working verdict");

            var published401 = new List<ModelVerificationResult>();
            var run401 = ModelTestPipeline.RunAsync(
                new[] { "model-a", "model-b" }, "model-b",
                ct => Task.FromResult(new ConnectionTestResult
                {
                    State = ConnectionTestState.Connected,
                    DiscoveredModels = new[] { "model-a", "model-b" }
                }),
                (model, ct) => Task.FromResult(
                    new ModelVerificationResult
                    {
                        ModelId = model,
                        State = ModelVerificationState.AccessDenied,
                        HttpStatus = 401,
                        ErrorCategory = "AUTH_ERROR",
                        Summary = "denied"
                    }),
                null,
                (result, done, total) => published401.Add(result),
                2, TimeSpan.FromSeconds(5), CancellationToken.None,
                model => model == "model-a"
                    ? new ModelVerificationResult
                    {
                        ModelId = model,
                        State = ModelVerificationState.Working,
                        ToolCallingVerified = true,
                        Summary = "working"
                    }
                    : null).GetAwaiter().GetResult();
            var a401 = run401.Results.First(r => r.ModelId == "model-a");
            var lastPublishedA = published401
                .LastOrDefault(r => r.ModelId == "model-a");
            check(a401.State == ModelVerificationState.AccessDenied &&
                  lastPublishedA != null &&
                  lastPublishedA.State ==
                      ModelVerificationState.AccessDenied,
                "net1107: fresh 401 invalidates cache and publishes fix");
            string evidence = ReadSource("src", "OMNIX.Core", "AiGateway",
                "ModelCapabilityEvidence.cs");
            string diag = ReadSource("src", "OMNIX.Core", "AiGateway",
                "ProviderDiagnostics.cs");
            check(evidence.Contains("public static void Forget") &&
                  diag.Contains("ModelCapabilityEvidence.Forget"),
                "net1107: dead key purges capability evidence");
        }
    }
}
