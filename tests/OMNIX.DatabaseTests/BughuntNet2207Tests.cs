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
                ["groq"] = "sk-nested-plain-key-123456"
            };
            string path = WriteSettings(root);
            using (var host = new SettingsManager(path, false, protector))
            {
                string onDisk = File.ReadAllText(path);
                check(host.GetApiKey("groq") ==
                          "sk-nested-plain-key-123456" &&
                      !onDisk.Contains("sk-nested-plain-key-123456"),
                    "net2207: nested protectedKeys raw key migrated + purged");
            }
        }

        // ---- raw key under empty / >64-char provider id ----
        {
            var root = Root();
            root["protectedKeys"] = new JObject
            {
                [""] = "sk-empty-id-raw-key-123456",
                [new string('p', 65)] = "sk-long-id-raw-key-123456",
                ["groq"] = protector.ProtectText("gsk-real-key")
            };
            string path = WriteSettings(root);
            using (var host = new SettingsManager(path, false, protector))
            {
                string onDisk = File.ReadAllText(path);
                check(host.GetApiKey("groq") == "gsk-real-key" &&
                      !onDisk.Contains("sk-empty-id-raw-key-123456") &&
                      !onDisk.Contains("sk-long-id-raw-key-123456"),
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
                    "sk-legacy-key-" + i + "-1234567890";
            root["apiKeys"] = legacy;
            string path = WriteSettings(root);
            using (var host = new SettingsManager(path, false, protector))
            {
                string onDisk = File.ReadAllText(path);
                check(host.GetApiKey("provider000") != null &&
                      host.GetApiKey("provider199") != null &&
                      host.GetApiKey("provider200") == null &&
                      host.GetApiKey("provider204") == null &&
                      !onDisk.Contains("sk-legacy-key-204"),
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
                  "sk-wrong-field-paste-1234567890") &&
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
            settings.Models["groq"] = "sk-wrong-field-paste-1234567890";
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