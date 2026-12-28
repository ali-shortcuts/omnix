using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Security;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Provider/settings/modes bug-hunt lane (2026-12-23 22:07): backlog
// from the 21:07 report plus new particles (timeout cooldown,
// SSE event:error nested-type defeat).
public static class BughuntNet2207Tests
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

    private static string WriteSettings(JObject root)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-net2207-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "settings.dat");
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes("OMNIXS01")
            .Concat(Encoding.UTF8.GetBytes(
                root.ToString(Formatting.None))).ToArray());
        return path;
    }

    private static JObject Root()
    {
        return new JObject
        {
            ["settings"] = JObject.FromObject(OmnixSettings.CreateDefaults())
        };
    }

    public static void Run(Action<bool, string> check)
    {
        string settingsView = Source("src", "OMNIX.Core", "Ui", "Views",
            "SettingsView.xaml.cs");
        string chatView = Source("src", "OMNIX.Core", "Ui", "Views",
            "ChatView.xaml.cs");
        string gateway = Source("src", "OMNIX.Core", "AiGateway",
            "AiGateway.cs");
        string executor = Source("src", "OMNIX.Core", "Tools",
            "ToolExecutor.cs");

        // ---- multi-line SSE first line >256K ----
        {
            string big = new string('x', 300 * 1024);
            string payload =
                "data: {\"choices\":[{\"delta\":{\"content\":\"" + big +
                "\"}}\n" +
                "data: ,\"finish_reason\":\"stop\"}]}\n\n" +
                "data: [DONE]\n\n";
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(payload)))
            {
                var lines = SseLineReader.ReadDataLines(ms,
                    CancellationToken.None).ToList();
                check(lines.Count == 2 &&
                      lines[0].Contains("\"finish_reason\":\"stop\"") &&
                      lines[0].Length > 300 * 1024 &&
                      lines[1] == "[DONE]",
                    "net2207: >256K first line of multi-line SSE event not dispatched early");
            }
            // Complete huge single-line event still dispatches
            // without a blank separator.
            string huge = "{\"choices\":[{\"delta\":{\"content\":\"" +
                big + "\"},\"finish_reason\":\"stop\"}]}";
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(
                "data: " + huge + "\ndata: [DONE]\n")))
            {
                var lines = SseLineReader.ReadDataLines(ms,
                    CancellationToken.None).ToList();
                check(lines.Count == 2 && lines[1] == "[DONE]",
                    "net2207: complete >256K SSE event dispatches per line");
            }
        }

        // ---- SSE event:error defeated by nested type (new) ----
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(
            "event: error\ndata: {\"code\":429,\"message\":\"quota\"," +
            "\"metadata\":{\"type\":\"rate\"}}\n\n")))
        {
            var lines = SseLineReader.ReadDataLines(ms,
                CancellationToken.None).ToList();
            var tracker = new ProviderStreamTracker();
            JObject chunk;
            check(lines.Count == 1 &&
                  tracker.Observe(lines[0], out chunk) ==
                      ProviderStreamEvent.Error &&
                  tracker.LastErrorStatus == 429,
                "net2207: event:error with nested type still surfaces as error");
        }

        // ---- Retry-After HTTP-date body / invalid raw header ----
        {
            string date = DateTimeOffset.UtcNow.AddSeconds(120)
                .ToString("R", CultureInfo.InvariantCulture);
            int? embedded = ProviderProtocol.EmbeddedRetryAfterSeconds(
                JObject.Parse("{\"error\":{\"code\":429,\"retry_after\":\"" +
                    date + "\"}}"));
            int? body = ProviderProtocol.BodyRetryAfterSeconds(
                "{\"retry_after\":\"" + date + "\"}");
            int? prose = ProviderProtocol.BodyRetryAfterSeconds(
                "Retry-After: " + date);
            check(embedded.HasValue && embedded.Value > 60 &&
                  embedded.Value <= 120 &&
                  body.HasValue && body.Value > 60 &&
                  prose.HasValue && prose.Value > 60 &&
                  ProviderProtocol.ParseRetryAfterText("30s") == 30 &&
                  ProviderProtocol.ParseRetryAfterText(
                      DateTimeOffset.UtcNow.AddHours(-1)
                          .ToString("R", CultureInfo.InvariantCulture)) == 0,
                "net2207: Retry-After HTTP-date in embedded/body/prose forms read");
            using (var response = new HttpResponseMessage(
                (HttpStatusCode)429))
            {
                response.Headers.TryAddWithoutValidation(
                    "Retry-After", "30s");
                check(OpenAiCompatibleClient.RetryAfterSeconds(response) == 30,
                    "net2207: invalid typed Retry-After header salvaged from raw value");
            }
            using (var response = new HttpResponseMessage(
                (HttpStatusCode)429))
            {
                response.Headers.TryAddWithoutValidation(
                    "Retry-After", "30.5");
                check(OpenAiCompatibleClient.RetryAfterSeconds(response) == 31,
                    "net2207: fractional Retry-After header salvaged from raw value");
            }
        }

        // ---- timeout Retry-After cooldown (new) ----
        check(ProviderProtocol.ImmediateCooldownSeconds(
                "Provider=Mock; HTTP=504; category=provider_timeout; " +
                "retry_after_seconds=3600") == 3600 &&
              ProviderProtocol.ImmediateCooldownSeconds(
                "Provider=Mock; HTTP=504; category=provider_timeout") == 0,
            "net2207: 504 Retry-After cools down instead of immediate resend");

        // ---- gateway model substitution in probe ----
        check(ProviderDiagnostics.IsModelSubstitution(
                  "strong-model", "cheap-model") &&
              !ProviderDiagnostics.IsModelSubstitution(
                  "gpt-4o", "gpt-4o-2024-08-06") &&
              !ProviderDiagnostics.IsModelSubstitution(
                  "gpt-4o", "openai/gpt-4o") &&
              !ProviderDiagnostics.IsModelSubstitution(
                  "model:free", "model") &&
              !ProviderDiagnostics.IsModelSubstitution("model", null),
            "net2207: substitution predicate canonical forms");
        check(Source("src", "OMNIX.Core", "AiGateway",
                  "ProviderDiagnostics.cs")
                  .Contains("substitution flagged"),
            "net2207: gateway model substitution flagged, canonical ids tolerated");

        // ---- privacy Allow-once not cached whole request ----
        check(gateway.Contains("cacheableApproval") &&
              gateway.Contains("if (cacheableApproval)") &&
              Source("src", "OMNIX.Core", "AiGateway", "PrivacyGate.cs")
                  .Contains("return outcome.Item2;"),
            "net2207: Allow-once approval not cached for later rounds");

        // ---- modes: button visible while busy; Edit->Plan stages ----
        check(chatView.Contains(
                  "ModeMenuButton.Visibility = Visibility.Visible") &&
              !chatView.Contains(
                  "ComposerToolbarLeft.Visibility = busy") &&
              executor.Contains("plan_tightened_remaining_shown") &&
              executor.Contains("modeBeforeDbConfirmation"),
            "net2207: mode selector visible while busy; Edit->Plan confirms remaining stages");
        {
            int applied = 0;
            var runner = new StageRunner
            {
                Apply = stage => applied++,
                ConfirmStage = stage =>
                    Task.FromResult(stage.Id != "s2")
            };
            var stages = new List<CompiledStage>
            {
                new CompiledStage { Id = "s1", Tool = "write_to_cell",
                    Description = "one", Args = new JObject() },
                new CompiledStage { Id = "s2", Tool = "write_to_cell",
                    Description = "two", Args = new JObject() },
                new CompiledStage { Id = "s3", Tool = "write_to_cell",
                    Description = "three", Args = new JObject() }
            };
            var run = runner.RunAsync(stages).GetAwaiter().GetResult();
            check(run.Outcome == StageRunOutcome.Stopped &&
                  run.Completed == 1 && applied == 1,
                "net2207: declined stage confirmation stops remaining stages");
        }

        // ---- settings UI particles (source-wired) ----
        check(settingsView.Contains("HasPreservedProtectedKey") &&
              settingsView.Contains("settings_api_key_changed\", \"save_failed\"") &&
              settingsView.Contains("TryEndpointConfig(_displayedProviderId)") &&
              settingsView.Contains("credentialRotated") &&
              settingsView.Contains("ApiKeyPlainBox.Text = \"\";"),
            "net2207: preserved clear, honest PersistApiKey, vision/stale-catalog/eye-unload wired");

        // ---- vision evidence: preset rotation cannot clear custom ----
        {
            var settings = OmnixSettings.CreateDefaults();
            settings.CustomProvider.SupportsVision = true;
            check(settings.TryEndpointConfig("groq") == null &&
                  settings.TryEndpointConfig("custom") ==
                      settings.CustomProvider &&
                  settings.CustomProvider.SupportsVision == true,
                "net2207: preset id owns no endpoint config; custom vision untouched");
        }

        var protector = new FakeProtector();

        // ---- nested protectedKeys sweep ----
        {
            var root = Root();
            ((JObject)root["settings"])["protectedKeys"] = new JObject
            {
                ["groq"] = "sk-" + "nested-plain-key-123456"
            };
            string path = WriteSettings(root);
            using (var host = new SettingsManager(path, false, protector))
            {
                string onDisk = File.ReadAllText(path);
                check(host.GetApiKey("groq") ==
                          "sk-" + "nested-plain-key-123456" &&
                      !onDisk.Contains("sk-" + "nested-plain-key-123456"),
                    "net2207: nested protectedKeys raw key migrated + purged");
            }
        }

        // ---- raw key under empty / >64-char provider id ----
        {
            var root = Root();
            root["protectedKeys"] = new JObject
            {
                [""] = "sk-" + "empty-id-raw-key-123456",
                [new string('p', 65)] = "sk-" + "long-id-raw-key-123456",
                ["groq"] = protector.ProtectText("gsk-real-key")
            };
            string path = WriteSettings(root);
            using (var host = new SettingsManager(path, false, protector))
            {
                string onDisk = File.ReadAllText(path);
                check(host.GetApiKey("groq") == "gsk-real-key" &&
                      !onDisk.Contains("sk-" + "empty-id-raw-key-123456") &&
                      !onDisk.Contains("sk-" + "long-id-raw-key-123456"),
                    "net2207: raw key under empty/>64 id purged, valid key kept");
            }
        }

        // ---- long base64 raw key vs other-user DPAPI ----
        {
            string longRaw = new string('A', 600) + "==";
            string otherUserDpapi = "AQAAANCMnd8BFdERjHoAwE/Cl+sBAAAA" +
                new string('x', 300);
            check(LegacyKeyMigration.LooksLikeRawApiKey(longRaw) &&
                  !LegacyKeyMigration.LooksLikeRawApiKey(otherUserDpapi) &&
                  LegacyKeyMigration.HasRawKeyPrefix(
                      new string('B', 5000)),
                "net2207: long base64 raw key recognized; DPAPI-prefix blob preserved");
            var root = Root();
            root["protectedKeys"] = new JObject
            {
                ["custom"] = longRaw,
                ["groq"] = otherUserDpapi
            };
            string path = WriteSettings(root);
            using (var host = new SettingsManager(path, false, protector))
            {
                string onDisk = File.ReadAllText(path);
                check(host.GetApiKey("custom") == longRaw &&
                      host.GetApiKey("groq") == null &&
                      host.HasPreservedProtectedKey("groq") &&
                      !onDisk.Contains(longRaw),
                    "net2207: long base64 key migrated to DPAPI; other-user blob preserved");
            }
        }

        // ---- preserved undecryptable key clear path ----
        {
            // Marked ciphertext: unmarked non-DPAPI garbage is
            // purged by design; preserved entries are dpapi1:/DPAPI
            // shaped but undecryptable here (other user/machine).
            string cipher = "dpapi1:" + Convert.ToBase64String(
                Enumerable.Range(1, 64).Select(i => (byte)i).ToArray());
            var root = Root();
            root["protectedKeys"] = new JObject { ["groq"] = cipher };
            string path = WriteSettings(root);
            using (var host = new SettingsManager(path, false, protector))
            {
                bool preserved = host.HasPreservedProtectedKey("groq") &&
                    host.GetApiKey("groq") == null;
                host.SetApiKey("groq", "");
                check(preserved &&
                      !host.HasPreservedProtectedKey("groq") &&
                      !File.ReadAllText(path).Contains(cipher),
                    "net2207: preserved undecryptable key clearable and removed");
            }
        }

        // ---- legacy migration >200 keys ----
        {
            var root = Root();
            var legacy = new JObject();
            for (int i = 0; i < 205; i++)
                legacy["provider" + i.ToString("000")] =
                    "sk-" + "legacy-key-" + i + "-1234567890";
            root["apiKeys"] = legacy;
            string path = WriteSettings(root);
            using (var host = new SettingsManager(path, false, protector))
            {
                string onDisk = File.ReadAllText(path);
                check(host.GetApiKey("provider000") != null &&
                      host.GetApiKey("provider199") != null &&
                      host.GetApiKey("provider200") == null &&
                      host.GetApiKey("provider204") == null &&
                      !onDisk.Contains("sk-" + "legacy-key-204"),
                    "net2207: legacy migration capped at 200, excess purged not half-lost");
            }
            // Restart: the 200 kept keys still decrypt.
            using (var host = new SettingsManager(path, false, protector))
            {
                check(host.GetApiKey("provider199") != null,
                    "net2207: capped legacy keys survive restart");
            }
        }
        // ---- new particles from parallel hunters ----
        check(LegacyKeyMigration.HasKnownSecretPrefix(
                  "sk-" + "wrong-field-paste-1234567890") &&
              !LegacyKeyMigration.HasKnownSecretPrefix(
                  "meta-llama/llama-3.1-70b") &&
              AgentModePolicy.IsHighRisk("execute_office_capability",
                  "{\"capability\":\"slide.layout_by_name\"}") &&
              AgentModePolicy.IsHighRisk("execute_office_capability",
                  "{\"capability\":\"page.size\"}") &&
              AgentModePolicy.IsHighRisk("execute_office_capability",
                  "{\"capability\":\"slide.hidden\"}") &&
              RuntimeDiagnosticJournal.IsFailureStatus("finish_content_filter") &&
              RuntimeDiagnosticJournal.IsFailureStatus("provider_exception") &&
              RuntimeDiagnosticJournal.IsFailureStatus("cancelled_provider") &&
              gateway.Contains("semanticSuccess ? \"success\""),
            "net2207: known-secret prefix, high-risk variants, monitor failure statuses");
        {
            var settings = OmnixSettings.CreateDefaults();
            settings.Models["groq"] = "sk-" + "wrong-field-paste-1234567890";
            settings.Models["custom"] = "meta-llama/llama-3.1-70b";
            settings.SavedModels["groq"] = new List<string>
                { "gsk_wrong-field-1234567890", "llama-3.3-70b" };
            settings.ClampLimits();
            check(settings.Models["groq"] == "" &&
                  settings.Models["custom"] == "meta-llama/llama-3.1-70b" &&
                  settings.SavedModels["groq"].Count == 1,
                "net2207: secret-shaped model id dropped, real model ids kept");
        }
        {
            // 200 preserved foreign entries first, own key last:
            // budget starvation demoted the own key.
            var root = Root();
            var keys = new JObject();
            string foreign = "AQAAANCMnd8BFdERjHoAwE/Cl+sBAAAA" +
                new string('y', 200);
            for (int i = 0; i < 200; i++)
                keys["foreign" + i.ToString("000")] = foreign;
            keys["groq"] = protector.ProtectText("gsk-own-key");
            root["protectedKeys"] = keys;
            string path = WriteSettings(root);
            using (var host = new SettingsManager(path, false, protector))
            {
                check(host.GetApiKey("groq") == "gsk-own-key" &&
                      host.HasPreservedProtectedKey("foreign000"),
                    "net2207: preserved entries do not starve own key decrypt budget");
            }
        }

    }
}

// ---- Lane-side counterpart (post-freeze net lane, same cycle name,
// different checks): kept whole as BughuntNet2207LaneTests so neither side's
// checks are lost in the merge. ----

// Provider/mode/settings bug-hunt lane (2026-12-24 22:07). Mocked shapes
// only; no live provider calls, no real keys.
public static class BughuntNet2207LaneTests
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

    private static JObject Obj(string json)
    {
        return ProviderProtocol.ParseObjectBounded(json);
    }

    public static void Run(Action<bool, string> check)
    {
        // ---- SettingsMerge: privacy opt-out must win a both-changed race ----
        // MonitorFullChatText=false is the user's opt-out of full-chat
        // recording; a stale host that set it true (or left the default)
        // must never resurrect recording over the other host's opt-out.
        var mergedOptOut = SettingsMerge.MergeSettings(
            Obj("{\"MonitorFullChatText\":null}"),
            Obj("{\"MonitorFullChatText\":true}"),
            Obj("{\"MonitorFullChatText\":false}"));
        var mergedOptOut2 = SettingsMerge.MergeSettings(
            Obj("{\"MonitorFullChatText\":true}"),
            Obj("{\"MonitorFullChatText\":false}"),
            Obj("{\"MonitorFullChatText\":null}"));
        check(mergedOptOut["MonitorFullChatText"] != null &&
              mergedOptOut["MonitorFullChatText"].Type == JTokenType.Boolean &&
              !(bool)mergedOptOut["MonitorFullChatText"] &&
              mergedOptOut2["MonitorFullChatText"] != null &&
              !(bool)mergedOptOut2["MonitorFullChatText"],
            "net2207: MonitorFullChatText opt-out wins settings merge both ways");

        // A hand-edited huge integer in a both-changed exposure cap must
        // not crash the merge (token.Value<int> overflow) and the smaller
        // (more restrictive) cap still wins.
        bool mergeThrew = false;
        JObject mergedCap = null;
        try
        {
            mergedCap = SettingsMerge.MergeSettings(
                Obj("{\"ContextMaxChars\":6000}"),
                Obj("{\"ContextMaxChars\":9999999999}"),
                Obj("{\"ContextMaxChars\":4000}"));
        }
        catch { mergeThrew = true; }
        check(!mergeThrew && mergedCap != null &&
              (long)mergedCap["ContextMaxChars"] == 4000,
            "net2207: settings merge survives huge hand-edited cap, smaller wins");

        // Key merge with case-sensitive dictionaries (JSON deserialization
        // shape): a locally rotated key under different provider-id casing
        // is an edit, not a deletion of the stored key.
        var mergedKeys = SettingsMerge.MergeKeys(
            new Dictionary<string, string> { { "Gemini", "old" } },
            new Dictionary<string, string> { { "gemini", "new" } },
            new Dictionary<string, string> { { "Gemini", "old" } });
        check(mergedKeys.Count == 1 &&
              mergedKeys.Values.First() == "new" &&
              SettingsMerge.KeysEqual(
                  new Dictionary<string, string> { { "Gemini", "k" } },
                  new Dictionary<string, string> { { "gemini", "k" } }),
            "net2207: key merge/equality ignore provider-id casing, no key loss");

        // Selected model ids are trimmed on normalize like saved models:
        // " model-a " must select/probe as the same model everywhere.
        var settings = OmnixSettings.CreateDefaults();
        settings.Models = new Dictionary<string, string>
        {
            { "gemini", "  model-a  " },
            { "groq", "   " }
        };
        settings.ClampLimits();
        check(settings.Models["gemini"] == "model-a" &&
              settings.Models["groq"] == "",
            "net2207: selected model ids trimmed by ClampLimits");

        // ---- Modes ----
        // DisplayName(fa) round-trips through Parse: the Persian Ask label
        // must not loosen to Plan.
        check(AgentModePolicy.Parse(AgentModePolicy.DisplayName(AgentMode.Ask, true)) == AgentMode.Ask &&
              AgentModePolicy.Parse(AgentModePolicy.DisplayName(AgentMode.Plan, true)) == AgentMode.Plan &&
              AgentModePolicy.Parse(AgentModePolicy.DisplayName(AgentMode.Edit, true)) == AgentMode.Edit &&
              AgentModePolicy.Parse(AgentModePolicy.DisplayName(AgentMode.Ask, false)) == AgentMode.Ask,
            "net2207: mode DisplayName round-trips through Parse (fa/en)");
        // Ask blocks EVERY tool name, whitelisted or not (defense in depth
        // if a future tool reaches the executor before whitelist checks).
        check(AgentModePolicy.IsToolBlocked(AgentMode.Ask, "some_future_tool") &&
              AgentModePolicy.IsToolBlocked(AgentMode.Ask, "") &&
              !AgentModePolicy.IsToolBlocked(AgentMode.Plan, "some_future_tool"),
            "net2207: Ask blocks every tool name, not only whitelisted ones");

        // ---- Provider protocol ----
        // Gemini usage: thinking tokens are completion-side spend; a
        // thoughts-only reply must not report zero completion tokens.
        int? prompt, completion;
        ProviderProtocol.ExtractUsage(Obj(
            "{\"usageMetadata\":{\"promptTokenCount\":10," +
            "\"candidatesTokenCount\":5,\"thoughtsTokenCount\":7}}"),
            out prompt, out completion);
        int? prompt2, completion2;
        ProviderProtocol.ExtractUsage(Obj(
            "{\"usageMetadata\":{\"promptTokenCount\":10," +
            "\"thoughtsTokenCount\":7}}"),
            out prompt2, out completion2);
        check(prompt == 10 && completion == 12 &&
              prompt2 == 10 && completion2 == 7,
            "net2207: Gemini thoughtsTokenCount counts as completion tokens");

        // A Gemini catalog entry advertising only streamGenerateContent
        // is still a chat model OMNIX can call (it streams by default).
        var geminiModels = ProviderProtocol.ParseGeminiModels(Obj(
            "{\"models\":[" +
            "{\"name\":\"models/stream-only\",\"supportedGenerationMethods\":[\"streamGenerateContent\"]}," +
            "{\"name\":\"models/embed\",\"supportedGenerationMethods\":[\"embedContent\"]}," +
            "{\"name\":\"models/plain\",\"supportedGenerationMethods\":[\"generateContent\"]}]}"));
        check(geminiModels.Contains("stream-only") &&
              geminiModels.Contains("plain") &&
              !geminiModels.Contains("embed"),
            "net2207: streamGenerateContent-only Gemini model stays listable");

        // Gemini tuned model ids live outside models/: the endpoint must
        // not produce /models/tunedModels%2Fid.
        string tuned = ProviderProtocol.ChatEndpoint(
            CustomApiMode.Gemini, "https://generativelanguage.googleapis.com/v1beta",
            "tunedModels/abc123", true);
        check(tuned.EndsWith("/v1beta/tunedModels/abc123:streamGenerateContent?alt=sse",
                  StringComparison.Ordinal),
            "net2207: Gemini tunedModels endpoint path is not double-prefixed");

        // ---- Model test pipeline ----
        check(ModelTestPipeline.TimeoutFor("model-a", "  model-a  ",
                  ModelTestPipeline.DefaultPerModelTimeout) ==
              ModelTestPipeline.DefaultPerModelTimeout &&
              ModelTestPipeline.StateForHttpStatus(504) ==
                  ModelVerificationState.TimedOut &&
              ModelTestPipeline.StateForHttpStatus(524) ==
                  ModelVerificationState.TimedOut,
            "net2207: selected-model timeout trims id; 504/524 classify TimedOut");

        // A cached Working row without verified tool calling is not the
        // stable positive evidence that may skip a fresh probe.
        int probes = 0;
        var run = ModelTestPipeline.RunAsync(
            new[] { "model-a", "model-b" }, "model-a",
            ct => Task.FromResult(new ConnectionTestResult
            {
                State = ConnectionTestState.Connected,
                EndpointReachable = true,
                CatalogAvailable = true
            }),
            (model, ct) =>
            {
                Interlocked.Increment(ref probes);
                return Task.FromResult(new ModelVerificationResult
                {
                    ModelId = model,
                    State = ModelVerificationState.Working,
                    ToolCallingVerified = true
                });
            },
            null, null, 2, ModelTestPipeline.DefaultPerModelTimeout,
            CancellationToken.None,
            model => new ModelVerificationResult
            {
                ModelId = model,
                State = ModelVerificationState.Working,
                ToolCallingVerified = false
            }).GetAwaiter().GetResult();
        check(probes == 2 && run.CachedCount == 0 &&
              run.Results.All(r => r.Working),
            "net2207: cached Working without tool proof does not skip probe");

        // ---- Source contracts (client/adapter not compiled here) ----
        string client = Source("src", "OMNIX.Core", "AiGateway", "Http",
            "OpenAiCompatibleClient.cs");
        // Gemini pageToken cycles (A->B->A) must stop like Anthropic's
        // cursor set, not burn all 50 catalog pages.
        // Provenance (NET3): token local renamed next ->
        // geminiNext in the merged catalog loop; same cycle set.
        check(client.Contains("geminiPageTokens") &&
              client.Contains("geminiPageTokens.Add(geminiNext)"),
            "net2207: Gemini catalog pageToken cycle detection");
        // Gemini output cap is clamped like OpenAI/Anthropic paths.
        check(client.Contains(
                  "\"maxOutputTokens\", Math.Min(request.MaxOutputTokens, 65536)"),
            "net2207: Gemini maxOutputTokens clamped");
        // Streaming final chunk carrying message.content/tool_calls (weak
        // gateways) is read, not dropped after deltas.
        check(client.Contains("ChoiceToken(chunk, \"message\", \"tool_calls\")") &&
              client.Contains("streamedMessageText"),
            "net2207: streaming message-shaped final chunk is read");
        // Anthropic content_block_start initial text is not dropped.
        check(client.Contains("content_block.text"),
            "net2207: Anthropic content_block_start text is read");
        string geminiAdapter = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "GeminiAdapter.cs");
        // Provenance (NET3): adapter cycle set is seenTokens
        // (pinned under that name by net0137/net1937); same guard.
        check(geminiAdapter.Contains("streamGenerateContent") &&
              geminiAdapter.Contains("seenTokens.Add(nextToken)"),
            "net2207: Gemini adapter lists stream-only models, token cycle guard");

        // ---- Batch 2 (parallel hunter, verified) ----
        // Cross-host SavedModels keep-selections merge as a set: both
        // hosts' additions survive, a removal relative to base honoured.
        var mergedSaved = SettingsMerge.MergeSettings(
            Obj("{\"SavedModels\":{\"groq\":[]}}"),
            Obj("{\"SavedModels\":{\"groq\":[\"model-b\"]}}"),
            Obj("{\"SavedModels\":{\"groq\":[\"model-a\"]}}"));
        var mergedSaved2 = SettingsMerge.MergeSettings(
            Obj("{\"SavedModels\":{\"groq\":[\"a\",\"b\"]}}"),
            Obj("{\"SavedModels\":{\"groq\":[\"a\"]}}"),
            Obj("{\"SavedModels\":{\"groq\":[\"a\",\"b\",\"c\"]}}"));
        var savedList = mergedSaved.SelectToken("SavedModels.groq") as JArray;
        var savedList2 = mergedSaved2.SelectToken("SavedModels.groq") as JArray;
        check(savedList != null && savedList.Count == 2 &&
              savedList.Values<string>().Contains("model-a") &&
              savedList.Values<string>().Contains("model-b") &&
              savedList2 != null && savedList2.Count == 2 &&
              savedList2.Values<string>().Contains("a") &&
              savedList2.Values<string>().Contains("c"),
            "net2207: SavedModels cross-host set merge keeps both, honours removal");

        // Step-delay slider values persist at current schema; only a
        // legacy-schema file gets the preset remap, once.
        var currentSchema = OmnixSettings.CreateDefaults();
        currentSchema.ExecutionStepDelayMs = 800;
        currentSchema.ClampLimits();
        var legacySchema = OmnixSettings.CreateDefaults();
        legacySchema.SchemaVersion = 5;
        legacySchema.ExecutionStepDelayMs = 800;
        legacySchema.ClampLimits();
        check(currentSchema.ExecutionStepDelayMs == 800 &&
              legacySchema.ExecutionStepDelayMs == 250,
            "net2207: step delay 800 persists at schema 6, remaps only legacy");

        // Catalog auth failure is not inference evidence: probe the
        // selected model fresh, others stay Unknown (like catalog 429).
        int catalogProbes = 0;
        var catalogRun = ModelTestPipeline.RunAsync(
            new[] { "model-a", "model-b" }, "model-a",
            ct => Task.FromResult(new ConnectionTestResult
            {
                State = ConnectionTestState.AuthenticationFailed,
                EndpointReachable = true,
                CatalogAvailable = false,
                ErrorCategory = "AUTH_ERROR",
                HttpStatus = 401
            }),
            (model, ct) =>
            {
                Interlocked.Increment(ref catalogProbes);
                return Task.FromResult(new ModelVerificationResult
                {
                    ModelId = model,
                    State = ModelVerificationState.Working,
                    ToolCallingVerified = true
                });
            },
            null, null, 2, ModelTestPipeline.DefaultPerModelTimeout,
            CancellationToken.None).GetAwaiter().GetResult();
        check(catalogProbes == 1 &&
              catalogRun.Results.First(r => r.ModelId == "model-a").Working &&
              catalogRun.Results.First(r => r.ModelId == "model-b").State ==
                  ModelVerificationState.Unknown,
            "net2207: catalog 401 still probes selected model, others Unknown");

        // Source contracts for non-compiled gateway files.
        string privacy = Source("src", "OMNIX.Core", "AiGateway",
            "PrivacyGate.cs");
        check(privacy.Contains("privacyAfterCallback") &&
              privacy.Contains("DestinationLabel"),
            "net2207: privacy re-checked after dialog, destination host shown");
        string gateway = Source("src", "OMNIX.Core", "AiGateway",
            "AiGateway.cs");
        check(gateway.Contains("mode tightened to Ask") &&
              gateway.Contains("HasField(\"ApiKeys\")"),
            "net2207: live Ask tightening stops rounds; key change resets health");
        string evidence = Source("src", "OMNIX.Core", "AiGateway",
            "ModelCapabilityEvidence.cs");
        check(evidence.Contains("deterministic failure evicts"),
            "net2207: deterministic probe failure evicts cached Working");
        string health = Source("src", "OMNIX.Core", "AiGateway",
            "ProviderHealth.cs");
        check(health.Contains("public void ResetAll()"),
            "net2207: provider health circuit can be reset on key change");

        // ---- Batch 3 (protocol hunter, verified) ----
        // Post-terminal usage trailer with empty/null tool_calls is
        // metadata, not payload: the complete answer must survive.
        var tracker = new ProviderStreamTracker();
        JObject chunk;
        tracker.Observe(
            "{\"choices\":[{\"delta\":{\"content\":\"hi\"},\"finish_reason\":\"stop\"}]}",
            out chunk);
        var trailerEvent = tracker.Observe(
            "{\"choices\":[{\"delta\":{\"content\":\"\",\"tool_calls\":[]},\"finish_reason\":null}],\"usage\":{\"total_tokens\":3}}",
            out chunk);
        var tracker2 = new ProviderStreamTracker();
        tracker2.Observe(
            "{\"choices\":[{\"delta\":{\"content\":\"hi\"},\"finish_reason\":\"stop\"}]}",
            out chunk);
        var trailer2 = tracker2.Observe(
            "{\"choices\":[{\"delta\":{\"tool_calls\":null,\"function_call\":null}}]}",
            out chunk);
        var tracker3 = new ProviderStreamTracker();
        tracker3.Observe(
            "{\"choices\":[{\"delta\":{\"content\":\"hi\"},\"finish_reason\":\"stop\"}]}",
            out chunk);
        var trailer3 = tracker3.Observe(
            "{\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0}]}}]}",
            out chunk);
        check(trailerEvent != ProviderStreamEvent.Malformed &&
              trailer2 != ProviderStreamEvent.Malformed &&
              trailer3 == ProviderStreamEvent.Malformed && tracker.IsComplete,
            "net2207: empty/null tool_calls trailer is metadata, real one malformed");

        // Pretty-printed error JSON: Retry-After scan skips CR/LF too.
        check(ProviderProtocol.BodyRetryAfterSeconds(
                  "{\n  \"error\": {\n    \"retry_after\":\n      120\n  }\n}") == 120 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"retry_after\"\n: 120}") == 120 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"retryDelay\":\n\"45s\"}") == 45,
            "net2207: BodyRetryAfterSeconds reads pretty-printed JSON");

        // Gemini prompt block is a refusal (content_filter), not
        // empty_response / stream_error.
        var blockTracker = new ProviderStreamTracker();
        var blockEvent = blockTracker.Observe(
            "{\"promptFeedback\":{\"blockReason\":\"SAFETY\"}}", out chunk);
        check(ProviderProtocol.ExtractFinishReason(Obj(
                  "{\"promptFeedback\":{\"blockReason\":\"SAFETY\"}}")) ==
                  ProviderProtocol.FinishContentFilter &&
              blockEvent == ProviderStreamEvent.Terminal &&
              blockTracker.FinishReason == ProviderProtocol.FinishContentFilter,
            "net2207: Gemini promptFeedback blockReason is content_filter terminal");

        // Thought parts never execute as tool calls.
        check(ProviderProtocol.ParseGeminiFunctionCalls(Obj(
                  "{\"candidates\":[{\"content\":{\"parts\":[{\"thought\":true," +
                  "\"functionCall\":{\"name\":\"omnix_tool\",\"args\":{}}}]}}]}")).Count == 0 &&
              ProviderProtocol.ParseGeminiFunctionCalls(Obj(
                  "{\"candidates\":[{\"content\":{\"parts\":[" +
                  "{\"functionCall\":{\"name\":\"omnix_tool\",\"args\":{}}}]}}]}")).Count == 1,
            "net2207: Gemini thought functionCall is not executed");

        // Usage sum cannot overflow negative on hostile counts.
        int? bigPrompt, bigCompletion;
        ProviderProtocol.ExtractUsage(Obj(
            "{\"usageMetadata\":{\"promptTokenCount\":1," +
            "\"candidatesTokenCount\":2147483647,\"thoughtsTokenCount\":2147483647}}"),
            out bigPrompt, out bigCompletion);
        check(bigCompletion.HasValue && bigCompletion.Value > 0,
            "net2207: Gemini usage sum clamps instead of overflowing");

        // Cancel releases a token-ignoring body read (Stop must not
        // hang to HttpClient timeout, error body must not mask cancel).
        check(CancelReleasesBodyRead(),
            "net2207: cancel disposes stalled body/error-body reads");

        // Source contracts: Anthropic scalar input, catalog name
        // fallback, max_tokens flip only when a cap was sent.
        // Provenance (NET3): block-start input now seeds via
        // AnthropicInput.SeedFromBlockStart (net0737/net1807),
        // which sends scalar/array input to the malformed
        // sentinel; type-absent partial_json still accepted.
        check(client.Contains("AnthropicInput.SeedFromBlockStart(") &&
              client.Contains("NestedToken(chunk, \"content_block\", \"input\")") &&
              client.Contains("deltaType == null"),
            "net2207: Anthropic scalar tool input malformed, partial_json type-absent ok");
        check(!client.Contains("(_pagedCatalog ? ProviderProtocol.SafeString(m[\"name\"])"),
            "net2207: catalog {name} fallback unconditional");
        check(client.Contains("capWasSent"),
            "net2207: max_tokens flip only when a cap was sent");
    }

    // Stream whose ReadAsync ignores the token until disposed, like a
    // stalled net48 network stream.
    private sealed class StalledStream : Stream
    {
        private readonly TaskCompletionSource<int> _gate =
            new TaskCompletionSource<int>();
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
            throw new NotSupportedException();
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset,
            int count, CancellationToken cancellationToken)
        {
            return _gate.Task;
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
            _gate.TrySetException(new ObjectDisposedException("stalled"));
            base.Dispose(disposing);
        }
    }

    private sealed class StalledContent : HttpContent
    {
        protected override Task<Stream> CreateContentReadStreamAsync()
        {
            return Task.FromResult<Stream>(new StalledStream());
        }
        protected override Task SerializeToStreamAsync(Stream stream,
            System.Net.TransportContext context)
        {
            return Task.FromResult(0);
        }
        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private static bool CancelReleasesBodyRead()
    {
        try
        {
            using (var cts = new CancellationTokenSource())
            {
                var read = SseLineReader.ReadBodyBoundedAsync(
                    new StalledContent(), 1024, cts.Token);
                cts.CancelAfter(100);
                try { read.GetAwaiter().GetResult(); return false; }
                catch (OperationCanceledException) { }
            }
            using (var cts = new CancellationTokenSource())
            using (var response = new HttpResponseMessage(
                       System.Net.HttpStatusCode.TooManyRequests)
                   { Content = new StalledContent() })
            {
                var read = SseLineReader.ReadErrorBodyAsync(response, cts.Token);
                cts.CancelAfter(100);
                try { read.GetAwaiter().GetResult(); return false; }
                catch (OperationCanceledException) { }
            }
            return true;
        }
        catch { return false; }
    }
}
