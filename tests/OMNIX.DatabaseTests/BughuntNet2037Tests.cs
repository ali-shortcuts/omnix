using OMNIX.Core.Tools;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Errors;
using OMNIX.Core.Logging;
using OMNIX.Core.Security;
using OMNIX.Core.Settings;

// Provider/settings bug-hunt lane (2026-12-23 20:37): backlog from
// the 20:07 report — search/show models past the 500-row page,
// future-schema purge retrying on every reload, raw key stored
// under protectedKeys kept as "ciphertext" — plus kept-list cap
// honesty and invalid decrypted/legacy keys.
public static class BughuntNet2037Tests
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

    private static string TempSettingsPath()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-net2037-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "settings.dat");
    }

    private static void WriteSettingsFile(string path,
        OmnixSettings settings, JObject extra)
    {
        var root = new JObject
        {
            ["settings"] = JObject.FromObject(settings)
        };
        if (extra != null)
            foreach (var prop in extra.Properties())
                root[prop.Name] = prop.Value;
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes("OMNIXS01")
            .Concat(Encoding.UTF8.GetBytes(
                root.ToString(Formatting.None))).ToArray());
    }

    private static int RefusalLogCount()
    {
        return Logger.RecentErrors(1000)
            .Count(line => line.Contains("schema 97 is newer"));
    }

    public static void Run(Action<bool, string> check)
    {
        // ---- model search past the 500-row page ----
        var rows = Enumerable.Range(0, 600)
            .Select(i => new ModelVerificationResult
            {
                ModelId = "model-" + i.ToString("D4"),
                State = ModelVerificationState.Unknown
            }).ToList();
        int hidden;
        var searched = ModelTestPipeline.VisibleModelRows(
            rows, "model-059", "", null, 500, out hidden);
        check(searched.Count == 10 && hidden == 0 &&
              searched.Any(r => r.ModelId == "model-0599"),
            "net2037: search filters before the 500 cap; model-0599 reachable");
        var pinned = ModelTestPipeline.VisibleModelRows(
            rows, "", "model-0599", new[] { "model-0598" }, 500,
            out hidden);
        check(pinned.Count == 500 && hidden == 100 &&
              pinned[0].ModelId == "model-0599" &&
              pinned[1].ModelId == "model-0598",
            "net2037: selected+kept pinned ahead of cap, hidden count exact");
        var none = ModelTestPipeline.VisibleModelRows(
            rows, "no-such-model", "", null, 500, out hidden);
        check(none.Count == 0 && hidden == 0,
            "net2037: search with no match is empty, not the full catalog");

        string settingsView = Source("src", "OMNIX.Core", "Ui",
            "Views", "SettingsView.xaml.cs");
        string settingsXaml = Source("src", "OMNIX.Core", "Ui",
            "Views", "SettingsView.xaml");
        string en = Source("src", "OMNIX.Core", "Localization",
            "Strings-en.xml");
        string fa = Source("src", "OMNIX.Core", "Localization",
            "Strings-fa.xml");
        check(settingsXaml.Contains("ModelSearchBox") &&
              settingsView.Contains("VisibleModelRows") &&
              settingsView.Contains("OnModelSearchChanged") &&
              settingsView.Contains("ClearModelSearch()") &&
              en.Contains("S.Settings.SearchModels") &&
              fa.Contains("S.Settings.SearchModels") &&
              en.Contains("S.Settings.NoModelsMatchSearch") &&
              fa.Contains("S.Settings.NoModelsMatchSearch"),
            "net2037: model search box wired, cleared on provider switch, fa/en strings");
        check(settingsView.Contains("S.Settings.KeptModelsFull") &&
              settingsView.Contains(
                  "OmnixSettings.MaxSavedModelsPerProvider") &&
              en.Contains("S.Settings.KeptModelsFull") &&
              fa.Contains("S.Settings.KeptModelsFull"),
            "net2037: 501st keep refused honestly with the save-side cap constant");

        var catalog = Enumerable.Range(0, 150)
            .Select(i => "model-" + i).ToList();
        var priorRows = new Dictionary<string, ModelVerificationResult>
        {
            ["model-149"] = new ModelVerificationResult
            {
                ModelId = "model-149",
                State = ModelVerificationState.Working,
                ToolCallingVerified = true
            },
            ["gone-model"] = new ModelVerificationResult
            {
                ModelId = "gone-model",
                State = ModelVerificationState.Unknown
            }
        };
        var mergedRows = ModelTestPipeline.MergeTestRows(
            priorRows, catalog, catalog.Take(100).ToList());
        check(mergedRows.Count == 150 &&
              mergedRows["model-0"].State ==
                  ModelVerificationState.Testing &&
              mergedRows["model-120"].State ==
                  ModelVerificationState.Unknown &&
              mergedRows["model-149"].Working &&
              !mergedRows.ContainsKey("gone-model") &&
              settingsView.Contains("MergeTestRows"),
            "net2037: Test keeps the full catalog; only candidates flip to Testing");

        int validateAt = settingsView.IndexOf(
            "Validate the typed key BEFORE", StringComparison.Ordinal);
        int mutateAt = settingsView.IndexOf(
            "settings.Models[_displayedProviderId] = EffectiveModelId",
            StringComparison.Ordinal);
        check(validateAt >= 0 && mutateAt > validateAt &&
              settingsView.Contains("FlushPendingSave()") &&
              settingsView.Contains("saved_key_rejected"),
            "net2037: rejected key commits nothing; tab-leave journal waits for the write");

        // Test accounting reconciles on blocked/cancelled exits.
        var blockedRun = ModelTestPipeline.RunAsync(
            catalog, "model-0",
            ct => Task.FromResult(new ConnectionTestResult
            {
                State = ConnectionTestState.AuthenticationFailed,
                DiscoveredModels = new List<string>()
            }),
            (model, ct) => Task.FromResult(new ModelVerificationResult
            {
                ModelId = model,
                State = ModelVerificationState.Working,
                ToolCallingVerified = true
            }),
            null, null, 6, TimeSpan.FromSeconds(5),
            CancellationToken.None).GetAwaiter().GetResult();
        check(blockedRun.Results.Count == 100 &&
              blockedRun.NotProbedCount == 100 &&
              blockedRun.UntestedCount == 50 && blockedRun.Truncated &&
              !blockedRun.Results.Any(r => r.Working),
            "net2037: blocked connection reports not-probed, never fake verdicts");
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            var cancelledRun = ModelTestPipeline.RunAsync(
                catalog, "manual-model",
                ct => { ct.ThrowIfCancellationRequested();
                    return Task.FromResult(new ConnectionTestResult()); },
                (model, ct) => Task.FromResult(
                    new ModelVerificationResult { ModelId = model }),
                null, null, 6, TimeSpan.FromSeconds(5),
                cts.Token).GetAwaiter().GetResult();
            check(cancelledRun.Cancelled && cancelledRun.Truncated &&
                  cancelledRun.UntestedCount == 51 &&
                  cancelledRun.NotProbedCount == 100 &&
                  cancelledRun.Results.Count == 100,
                "net2037: stop during connection reconciles detected/rows/untested");
        }
        string chatView = Source("src", "OMNIX.Core", "Ui", "Views",
            "ChatView.xaml.cs");
        int modeAt = chatView.IndexOf("private void OnModeSelected",
            StringComparison.Ordinal);
        int modeEnd = modeAt >= 0 ? chatView.IndexOf(
            "private void OnModelMenu", modeAt,
            StringComparison.Ordinal) : -1;
        string modeBody = modeAt >= 0 && modeEnd > modeAt
            ? chatView.Substring(modeAt, modeEnd - modeAt) : "";
        string privacyGate = Source("src", "OMNIX.Core", "AiGateway",
            "PrivacyGate.cs");
        check(!modeBody.Contains("if (_busy) return;") &&
              modeBody.Contains("SyncModeSelector()") &&
              privacyGate.Contains(
                  "string.IsNullOrWhiteSpace(LocalModel(provider.Info.Id))") &&
              settingsView.Contains("S.Settings.ModelsNotProbed") &&
              en.Contains("S.Settings.ModelsNotProbed") &&
              fa.Contains("S.Settings.ModelsCached"),
            "net2037: mode tightening while busy applies; local route needs selected model");

        // ---- raw key under protectedKeys ----
        check(LegacyKeyMigration.LooksLikeRawApiKey(
                "sk-" + "proj-abcdefghijklmnop") &&
              LegacyKeyMigration.LooksLikeRawApiKey(
                "AIza" + new string('a', 35)) &&
              LegacyKeyMigration.LooksLikeRawApiKey(
                "AKIA" + new string('B', 16)) &&
              !LegacyKeyMigration.LooksLikeRawApiKey("AAAA") &&
              !LegacyKeyMigration.LooksLikeRawApiKey(
                "AQAAANCMnd8BFdERjHoAwE/Cl+sBAAAA" +
                new string('x', 180)) &&
              !LegacyKeyMigration.LooksLikeRawApiKey("sk-" + "short") &&
              !LegacyKeyMigration.LooksLikeRawApiKey(
                "AIza" + new string('a', 20)),
            "net2037: raw-key shape detection never matches DPAPI base64");

        var protector = new FakeProtector();
        string rawPath = TempSettingsPath();
        string googleKey = "AIza" + new string('g', 35);
        WriteSettingsFile(rawPath, OmnixSettings.CreateDefaults(),
            new JObject
            {
                ["protectedKeys"] = new JObject
                {
                    [" groq "] = "sk-" + "raw-in-protected-123456",
                    ["gemini"] = googleKey,
                    ["custom"] = "sk-" + "" + new string('z', 5000),
                    ["nvidia"] = protector.ProtectText("nvapi" + "-real-key")
                }
            });
        using (var host = new SettingsManager(rawPath, false, protector))
        {
            string onDisk = File.ReadAllText(rawPath);
            check(host.GetApiKey("groq") == "sk-" + "raw-in-protected-123456",
                "net2037 diag: groq migrated");
            check(host.GetApiKey(" groq ") == "sk-" + "raw-in-protected-123456",
                "net2037 diag: groq padded lookup");
            check(host.GetApiKey("gemini") == googleKey,
                "net2037 diag: gemini migrated");
            check(host.GetApiKey("custom") == null,
                "net2037 diag: oversized custom dropped");
            check(host.GetApiKey("nvidia") == "nvapi" + "-real-key",
                "net2037 diag: nvidia preserved-decrypted");
            check(!onDisk.Contains("sk-" + "raw-in-protected-123456") &&
                  !onDisk.Contains(googleKey) &&
                  !onDisk.Contains(new string('z', 100)),
                "net2037 diag: plaintext purged from disk");
            check(host.GetApiKey("groq") == "sk-" + "raw-in-protected-123456" &&
                  host.GetApiKey("gemini") == googleKey &&
                  host.GetApiKey("custom") == null &&
                  host.GetApiKey("nvidia") == "nvapi" + "-real-key" &&
                  !onDisk.Contains("sk-" + "raw-in-protected-123456") &&
                  !onDisk.Contains(googleKey) &&
                  !onDisk.Contains(new string('z', 100)),
                "net2037: raw keys in protectedKeys migrated to DPAPI or dropped, never left plaintext");
        }

        // ---- invalid decrypted / oversized legacy keys ----
        string invalidPath = TempSettingsPath();
        WriteSettingsFile(invalidPath, OmnixSettings.CreateDefaults(),
            new JObject
            {
                ["protectedKeys"] = new JObject
                {
                    ["groq"] = protector.ProtectText("bad\u0001key"),
                    ["gemini"] = protector.ProtectText(
                        new string('k', 5000)),
                    ["nvidia"] = protector.ProtectText("good-key")
                },
                ["api_keys"] = new JObject
                {
                    ["openrouter"] = "sk-" + "" + new string('y', 5000)
                }
            });
        using (var host = new SettingsManager(invalidPath, false, protector))
        {
            check(host.GetApiKey("groq") == null &&
                  host.GetApiKey("gemini") == null &&
                  host.GetApiKey("openrouter") == null &&
                  host.GetApiKey("nvidia") == "good-key" &&
                  !File.ReadAllText(invalidPath)
                      .Contains(new string('y', 100)),
                "net2037: control-char/oversized keys dropped and purged, valid key kept");
        }

        // ---- streaming/retry next layer ----
        check(!ProviderProtocol.HasEmbeddedError(JObject.Parse(
                "{\"error\":false,\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")) &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                "{\"error\":0}")) &&
              ProviderProtocol.HasEmbeddedError(JObject.Parse(
                "{\"error\":true}")) &&
              ProviderProtocol.HasEmbeddedError(JObject.Parse(
                "{\"error\":429}")),
            "net2037: error:false/0 beside a valid answer is not an error");
        var refusalTracker = new ProviderStreamTracker();
        JObject refusalChunk;
        refusalTracker.Observe(
            "{\"choices\":[{\"delta\":{\"content\":\"hi\"},\"finish_reason\":\"stop\"}]}",
            out refusalChunk);
        check(refusalTracker.Observe(
                "{\"choices\":[{\"delta\":{\"refusal\":\"more\"}}]}",
                out refusalChunk) == ProviderStreamEvent.Malformed,
            "net2037: post-terminal refusal rejected, not spliced");
        check(ProviderProtocol.CategoryForHttpStatus(501) ==
                  "provider_http_error" &&
              ProviderProtocol.CategoryForHttpStatus(511) ==
                  "provider_http_error" &&
              ProviderProtocol.CategoryForHttpStatus(525) ==
                  "provider_http_error" &&
              ProviderProtocol.CategoryForHttpStatus(503) ==
                  "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(529) ==
                  "provider_unavailable" &&
              ProviderProtocol.ImmediateCooldownSeconds(
                  "category=provider_unavailable;retry_after_seconds=3600") == 3600 &&
              ProviderProtocol.ImmediateCooldownSeconds(
                  "category=provider_unavailable;retry_after_seconds=10") == 0,
            "net2037: deterministic 5xx not retried; long-Retry-After 503 cools down");
        var refused = new System.Net.Http.HttpRequestException("x",
            new System.Net.Sockets.SocketException(
                (int)System.Net.Sockets.SocketError.ConnectionRefused));
        var reset = new System.Net.Http.HttpRequestException("x",
            new System.Net.Sockets.SocketException(
                (int)System.Net.Sockets.SocketError.ConnectionReset));
        check(!ProviderProtocol.IsTransportUncertain(refused) &&
              ProviderProtocol.IsTransportUncertain(reset) &&
              ProviderProtocol.IsTransportUncertain(
                  new System.Net.Http.HttpRequestException("x")) &&
              ProviderProtocol.TransportErrorDetails("P", reset)
                  .Contains("category=transport_uncertain") &&
              !RetryPolicy.IsRetryable(OmnixException.Network(
                  "category=transport_uncertain")) &&
              RetryPolicy.IsRetryable(OmnixException.Network(
                  "category=transport_failure; transport_phase=pre_send")),
            "net2037: uncertain transport never resent; pre-send failure still retries");
        string clientSource = Source("src", "OMNIX.Core", "AiGateway",
            "Http", "OpenAiCompatibleClient.cs");
        check(clientSource.Contains("catch (JsonException)") &&
              clientSource.Contains("catch (IOException)") &&
              clientSource.Contains("category=stream_truncated"),
            "net2037: malformed JSON / mid-stream reset honestly categorized");

        // ---- future-schema purge must not retry/log forever ----
        string futurePath = TempSettingsPath();
        var futureSettings = OmnixSettings.CreateDefaults();
        futureSettings.SchemaVersion = 97;
        WriteSettingsFile(futurePath, futureSettings, new JObject
        {
            ["api_keys"] = new JObject
            {
                ["groq"] = "sk-" + "future-legacy-123"
            }
        });
        int refusalsBefore = RefusalLogCount();
        using (var host = new SettingsManager(futurePath, false, protector))
        {
            host.ReloadIfChanged();
            host.ReloadIfChanged();
            host.ReloadIfChanged();
            host.Save();
            host.Save();
            check(RefusalLogCount() - refusalsBefore == 1 &&
                  File.ReadAllText(futurePath)
                      .Contains("sk-" + "future-legacy-123"),
                "net2037: future-schema purge refused once, not retried/re-logged per reload or toggle");

            // A parseable current-schema file replaces it: the
            // pending purge retries and completes.
            WriteSettingsFile(futurePath,
                OmnixSettings.CreateDefaults(), new JObject
                {
                    ["api_keys"] = new JObject
                    {
                        ["groq"] = "sk-" + "future-legacy-123"
                    }
                });
            host.ReloadIfChanged();
            check(host.GetApiKey("groq") == "sk-" + "future-legacy-123" &&
                  !File.ReadAllText(futurePath)
                      .Contains("sk-" + "future-legacy-123"),
                "net2037: purge resumes and completes once a current-schema file is in place");
        }
    }
}

// ---- Lane-side counterpart (post-freeze net lane, same cycle name,
// different checks): kept whole as BughuntNet2037LaneTests so neither side's
// checks are lost in the merge. ----

// Provider/mode/settings bug-hunt lane (2026-12-24 20:37): wildcard-DNS
// metadata names with a prefix label, finish-reason masking after the
// terminal chunk, header-name token strictness, base-URL root slashes,
// retry-delay extraction, case-distinct saved model ids, unknown mode
// enum fail-open, and combined provider-rejection resends.
public static class BughuntNet2037LaneTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }

    private static string Source(params string[] parts)
    {
        string path = RepoRoot();
        foreach (string part in parts) path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    private static bool EndpointOk(string url)
    {
        Uri uri; EndpointClass cls; EndpointError err;
        return EndpointPolicy.TryValidateCustomEndpoint(url, out uri, out cls, out err);
    }

    public static void Run(Action<bool, string> check)
    {
        // ---- SSRF: wildcard-DNS metadata quad behind a prefix label ----
        // nip.io/sslip.io resolve ANY prefix labels in front of the
        // embedded quad, so "app.169.254.169.254.nip.io" reaches IMDS
        // exactly like the leading-quad spelling.
        check(!EndpointOk("https://app.169.254.169.254.nip.io/v1") &&
              !EndpointOk("https://app.169-254-169-254.sslip.io/v1") &&
              !EndpointOk("https://x.y.0.0.0.0.nip.io/v1") &&
              EndpointPolicy.IsMetadataHost("app.169.254.169.254.nip.io"),
            "net2037: prefixed wildcard-DNS metadata quad is blocked");
        // A public embedded quad behind a prefix stays a public HTTPS
        // endpoint (never upgraded to local, never blocked).
        check(EndpointOk("https://app.203.0.113.7.nip.io/v1") &&
              !EndpointOk("http://app.203.0.113.7.nip.io/v1"),
            "net2037: prefixed public wildcard-DNS quad stays public HTTPS-only");

        // ---- Streaming: finish reason cannot be revised after terminal ----
        var tracker = new ProviderStreamTracker();
        JObject chunk;
        tracker.Observe(
            "{\"choices\":[{\"delta\":{\"content\":\"hi\"},\"finish_reason\":\"length\"}]}",
            out chunk);
        tracker.Observe(
            "{\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}",
            out chunk);
        check(tracker.FinishReason == ProviderProtocol.FinishLength,
            "net2037: post-terminal trailer cannot mask length truncation as stop");
        var tracker2 = new ProviderStreamTracker();
        tracker2.Observe(
            "{\"choices\":[{\"delta\":{\"content\":\"hi\"},\"finish_reason\":\"content_filter\"}]}",
            out chunk);
        tracker2.Observe("{\"choices\":[],\"usage\":{\"total_tokens\":3}}", out chunk);
        check(tracker2.FinishReason == ProviderProtocol.FinishContentFilter &&
              tracker2.IsComplete,
            "net2037: usage trailer after content_filter keeps the filter verdict");

        // ---- Extra header names: RFC 7230 token is ASCII only ----
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Tést") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-عنوان") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Title"),
            "net2037: non-ASCII extra header name is not a valid token");

        // ---- Base URL: root with repeated slashes still gets /v1 ----
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com//", CustomApiMode.OpenAi) ==
              "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com///", CustomApiMode.Gemini) ==
              "https://api.example.com/v1beta" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com//v1", CustomApiMode.OpenAi) ==
              "https://api.example.com/v1",
            "net2037: slash-only root base URL still gains the version segment");

        // ---- Retry-After extraction: later retryDelay / string seconds ----
        check(ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"message\":\"\\\"retryDelay\\\": \\\"soon\\\"\",\"error\":{\"details\":[" +
                  "{\"retryDelay\":\"45s\"}]}}") == 45,
            "net2037: body retryDelay scan skips a non-field first mention");
        check(ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"error\":{\"code\":429,\"retry_after\":\"30s\"}}")) == 30 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"error\":{\"code\":429,\"retry_after\":\"1.5s\"}}")) == 2,
            "net2037: embedded retry_after string seconds are honored");

        // ---- Saved models: ids are case-sensitive ----
        var settings = OmnixSettings.CreateDefaults();
        settings.SavedModels = new Dictionary<string, List<string>>
        {
            { "custom", new List<string> { "Model-A", "model-a", "Model-A" } }
        };
        settings.ClampLimits();
        check(settings.SavedModels["custom"].Count == 2 &&
              settings.SavedModels["custom"].Contains("Model-A") &&
              settings.SavedModels["custom"].Contains("model-a"),
            "net2037: case-distinct saved model ids both survive normalization");

        // ---- Unknown AgentMode enum fails safe (Plan), never Edit ----
        var unknown = (AgentMode)99;
        check(AgentModePolicy.MoreRestrictive(unknown, AgentMode.Edit) ==
                  AgentMode.Plan &&
              AgentModePolicy.MoreRestrictive(AgentMode.Edit, unknown) ==
                  AgentMode.Plan &&
              AgentModePolicy.RequiresConfirmation(unknown,
                  ToolNames.WriteToCell, "{}") &&
              AgentModePolicy.DisplayName(unknown, false) == "Plan",
            "net2037: unknown agent-mode value is Plan, never Full access");

        // ---- Combined rejection: max_tokens flip AND tool fallback ----
        // A model can reject both the output-cap name and native tools;
        // each repair earns its own single resend, in either order.
        string client = Source("src", "OMNIX.Core", "AiGateway", "Http",
            "OpenAiCompatibleClient.cs");
        check(client.Contains("bool flippedMaxTokens") &&
              client.Contains("bool usedTextFallback") &&
              client.Contains("while (true)"),
            "net2037: max_tokens flip and text fallback each get one resend");

        // ---- Privacy/vision fail closed on missing identity/settings ----
        string privacy = Source("src", "OMNIX.Core", "AiGateway",
            "PrivacyGate.cs");
        check(privacy.Contains("provider.Info == null"),
            "net2037: privacy gate fails closed when provider info is missing");
        string contracts = Source("src", "OMNIX.Core", "AiGateway",
            "ProviderContracts.cs");
        check(contracts.Contains("catch { return false; }"),
            "net2037: vision routing fails closed when settings cannot be read");

        // ---- Settings key box: dirty is vs the displayed snapshot ----
        // Comparing against GetApiKey after a reload compares against
        // the NEW remote key, so an untouched box looked "dirty" and
        // resurrected a rotated/deleted key on the next save.
        string settingsView = Source("src", "OMNIX.Core", "Ui", "Views",
            "SettingsView.xaml.cs");
        check(settingsView.Contains("_displayedStoredKey") &&
              settingsView.Contains("_displayedStoredKey ?? \"\""),
            "net2037: key dirty check uses the displayed-key snapshot");
        // Rotating a cloud key must not clear Custom vision evidence:
        // EndpointConfig returns Custom for every non-agentrouter id.
        check(settingsView.Contains(
                  "if (_displayedProviderId == \"custom\" ||\n                    _displayedProviderId == \"agentrouter\")"),
            "net2037: key rotation clears vision evidence only for endpoints");
        // A rejected key (oversized/control chars) is not "changed".
        check(settingsView.Contains("settings_api_key_rejected"),
            "net2037: rejected API key is journaled as rejected, not changed");

        // ---- Mode selector works while busy (tightening stops writes) ----
        string chatView = Source("src", "OMNIX.Core", "Ui", "Views",
            "ChatView.xaml.cs");
        int modeAt = chatView.IndexOf("private void OnModeSelected",
            StringComparison.Ordinal);
        string modeBody = modeAt >= 0
            ? chatView.Substring(modeAt, Math.Min(600,
                chatView.Length - modeAt)) : "";
        check(modeBody.Length > 0 && !modeBody.Contains("if (_busy) return;"),
            "net2037: mode can be tightened to Ask during a request");

        // ---- Explicit save/model pick cancels a pending switch ----
        check(settingsView.Contains("SaveProviderFields(false, cancelPending: true)") &&
              chatView.Contains("settings.PendingProviderId = null"),
            "net2037: explicit save/model pick cancels pending switch");

        // ---- Tightening Edit->Plan mid-apply voids auto-confirm ----
        check(!AgentModePolicy.ConfirmationStillValid(AgentMode.Edit,
                  AgentMode.Plan, ToolNames.WriteToCell, "{}") &&
              AgentModePolicy.ConfirmationStillValid(AgentMode.Plan,
                  AgentMode.Plan, ToolNames.WriteToCell, "{}") &&
              AgentModePolicy.ConfirmationStillValid(AgentMode.Edit,
                  AgentMode.Edit, ToolNames.WriteToCell, "{}"),
            "net2037: Edit auto-apply does not survive tightening to Plan");
        string executor = Source("src", "OMNIX.Core", "Tools",
            "ToolExecutor.cs");
        check(executor.Contains("ConfirmationStillValid(confirmationMode") &&
              executor.Contains("confirmedMode, EffectiveMode()") &&
              executor.Contains("confirmedMode = EffectiveMode();"),
            "net2037: write and database stages re-check tightening, " +
            "re-confirmation refreshes the confirmed mode");

        // ---- No switch-model advice in failure text ----
        string gateway = Source("src", "OMNIX.Core", "AiGateway",
            "AiGateway.cs");
        check(!gateway.Contains("Try a model"),
            "net2037: failure text never advises switching model");

        // ---- Transition forms: HTTPS through translator, ISATAP ----
        check(!EndpointOk("http://[64:ff9b::c0a8:101]/v1") &&
              EndpointOk("https://[64:ff9b::c0a8:101]/v1") &&
              !EndpointOk("http://[2002:c0a8:101::1]/v1") &&
              !EndpointOk("http://[::192.168.1.1]/v1") &&
              EndpointOk("http://192.168.1.1/v1") &&
              !EndpointOk("https://[2001:db8::5efe:a9fe:a9fe]/v1"),
            "net2037: IPv6 transition endpoints require HTTPS, ISATAP metadata blocked");

        // ---- LocalOnly loopback for agentrouter + Cloudflare identity ----
        check(privacy.Contains("EndpointPolicy.Classify(uri.Host)") &&
              privacy.Contains("\"agentrouter\"") &&
              privacy.Contains("CloudflareAccountId"),
            "net2037: LocalOnly classifies endpoint, session identity includes account");

        // ---- Ollama local kind enforced at adapter boundary ----
        string ollama = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "OllamaAdapter.cs");
        check(ollama.Contains("EndpointClass.Loopback"),
            "net2037: Ollama refuses non-loopback base URL");

        // ---- retry-after-ms header + partial_json + index reuse ----
        string client2 = Source("src", "OMNIX.Core", "AiGateway", "Http",
            "OpenAiCompatibleClient.cs");
        check(client2.Contains("\"retry-after-ms\"") &&
              client2.Contains("partialToken") &&
              client2.Contains("accumulators[key] = replacement"),
            "net2037: retry-after-ms header, partial_json shape, index reuse handled");

        // ---- SSE keepalive heartbeat + per-attempt stall clock ----
        int heartbeats = 0;
        using (var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
                   ": keepalive\n: keepalive\ndata: {\"a\":1}\n\n")))
        {
            var lines = new List<string>(SseLineReader.ReadDataLines(
                ms, System.Threading.CancellationToken.None,
                () => heartbeats++));
            // >= : byte-level liveness (net0507) may add beats for the
            // same read; exact count is not the contract.
            check(heartbeats >= 2 && lines.Count == 1,
                "net2037: SSE keepalive comments surface as heartbeats");
        }
        var progress = new StreamProgress();
        progress.Observe("");
        progress.BeginAttempt();
        check(!progress.SawChunk && progress.AllowRetry,
            "net2037: retry attempt resets stall clock, keeps retry veto state");
        progress.Observe("visible");
        progress.BeginAttempt();
        check(!progress.AllowRetry,
            "net2037: visible output still vetoes retry after BeginAttempt");
    }
}
