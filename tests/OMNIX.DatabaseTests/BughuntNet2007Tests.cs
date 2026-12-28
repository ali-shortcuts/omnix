using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Security;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;
using OMNIX.Core.Ui;

// Provider/agent/settings bug-hunt lane (2026-12-23 20:07): backlog
// from the 19:37 report — preset-switch Detect/Test cancellation +
// rejected-key report, empty catalog data, 500-model display cap
// label, stale pending switch, legacy plaintext cleanup — plus new
// finds (test-cap honest count, Not-working row label, fabricated
// catalog entries, monitor token for @cf models, registry trim).
// Behavioural where pure; source contracts where WPF/live providers
// cannot run here.
public static class BughuntNet2007Tests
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

    private sealed class CatalogHandler : HttpMessageHandler
    {
        private readonly string _json;
        public CatalogHandler(string json) { _json = json; }
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken ct)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_json, Encoding.UTF8,
                    "application/json")
            });
        }
    }

    private static List<string> Catalog(string json, bool paged = false)
    {
        var client = new OpenAiCompatibleClient(
            "https://example.invalid/v1", "Test",
            catalogPath: paged ? "models/search" : null,
            pagedCatalog: paged,
            handlerOverride: new CatalogHandler(json));
        return client.ListModelsAsync(null, CancellationToken.None)
            .GetAwaiter().GetResult().ToList();
    }

    public static void Run(Action<bool, string> check)
    {
        string settings = Source("src", "OMNIX.Core", "Ui", "Views",
            "SettingsView.xaml.cs");
        int presetAt = settings.IndexOf("public void ApplyProviderPreset",
            StringComparison.Ordinal);
        string preset = presetAt >= 0
            ? settings.Substring(presetAt, Math.Min(4600,
                settings.Length - presetAt)) : "";
        check(preset.Contains("CancelProviderOperation()") &&
              preset.Contains("_discoveredModels.Clear()") &&
              preset.Contains("bool keyOk = SaveDisplayedProviderFields()") &&
              preset.Contains("S.Settings.SaveFailed"),
            "net2007: preset switch cancels Detect/Test, clears catalog, reports rejected key");
        check(settings.Contains("bool keyOk = SaveDisplayedProviderFields();") &&
              settings.Contains("key_rejected") &&
              settings.Contains("settings.PendingProviderId = null;"),
            "net2007: provider switch + tab-leave report rejected key; explicit save clears stale pending");

        // Empty catalog data must not shadow fallback shapes.
        check(Catalog("{\"data\":[],\"models\":[{\"id\":\"m1\"}]}")
                .SequenceEqual(new[] { "m1" }) &&
              Catalog("{\"data\":[{\"name\":\"n1\"}]}")
                .SequenceEqual(new[] { "n1" }) &&
              Catalog("{\"data\":[{\"foo\":1}],\"models\":[\"m2\"]}")
                .SequenceEqual(new[] { "m2" }) &&
              Catalog("{\"data\":[]}", paged: false).Count == 0 &&
              Catalog("{\"data\":[],\"result\":[{\"name\":\"cf1\"}]," +
                      "\"result_info\":{\"total_pages\":1}}", paged: true)
                .SequenceEqual(new[] { "cf1" }),
            "net2007: empty data[] falls back to models/result, {name} entries list, truly empty stays empty");
        check(settings.Contains("S.Settings.NoModelsListed"),
            "net2007: empty/unsupported catalog is said honestly, not blank");

        string openRouter = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "OpenRouterAdapter.cs");
        string huggingFace = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "HuggingFaceAdapter.cs");
        check(openRouter.Contains("if (all.Count == 0)") &&
              !huggingFace.Contains("ordered.Add(Model)"),
            "net2007: OpenRouter/HuggingFace never fabricate a catalog entry for an empty catalog");

        // 500-model display cap label + test-cap honest count.
        string en = Source("src", "OMNIX.Core", "Localization", "Strings-en.xml");
        string fa = Source("src", "OMNIX.Core", "Localization", "Strings-fa.xml");
        check(settings.Contains("S.Settings.MoreModelsNotShown") &&
              settings.Contains("hiddenCount") &&
              en.Contains("S.Settings.MoreModelsNotShown") &&
              fa.Contains("S.Settings.MoreModelsNotShown") &&
              en.Contains("S.Settings.NoModelsListed") &&
              fa.Contains("S.Settings.NoModelsListed") &&
              en.Contains("S.Settings.ModelsNotTested") &&
              fa.Contains("S.Settings.ModelsNotTested") &&
              en.Contains("S.Settings.ModelState.NotWorking") &&
              fa.Contains("S.Settings.ModelState.NotWorking"),
            "net2007: 500-cap footer + honest-count strings exist in en and fa");
        check(settings.Contains("S.Settings.ModelState.NotWorking") &&
              settings.Contains("_lastTestNotTested = run.UntestedCount"),
            "net2007: final rows read Not working + reason; summary reports untested remainder");

        var detected = Enumerable.Range(0, 150)
            .Select(i => "model-" + i).ToList();
        var run = ModelTestPipeline.RunAsync(
            detected, "selected-model",
            ct => Task.FromResult(new ConnectionTestResult
            {
                State = ConnectionTestState.Connected,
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
        check(run.Results.Count == 100 && run.Truncated &&
              run.UntestedCount == 51 &&
              run.Results[0].ModelId == "selected-model",
            "net2007: pipeline reports exact untested count past the 100 cap, selected first");

        // Stale pending switch: unknown provider drops whole pending.
        var stale = new OmnixSettings
        {
            SelectedProviderId = "groq",
            PendingProviderId = "removed-provider",
            PendingModel = "some-model",
            Models = new Dictionary<string, string>
                { { "groq", "kept-model" } }
        };
        bool staleChanged = ModelSelfAccess.ApplyPending(stale);
        check(staleChanged && stale.SelectedProviderId == "groq" &&
              stale.Models["groq"] == "kept-model" &&
              stale.PendingProviderId == null && stale.PendingModel == null,
            "net2007: unknown pending provider drops pending, model never cross-assigned");
        string longModel = new string('m', 300);
        var valid = new OmnixSettings
        {
            SelectedProviderId = "groq",
            PendingProviderId = "openrouter",
            PendingModel = longModel
        };
        check(ModelSelfAccess.ApplyPending(valid) &&
              valid.SelectedProviderId == "openrouter" &&
              valid.Models["openrouter"] == longModel,
            "net2007: pending model up to the 512-char catalog cap applies, not silently dropped");

        // Legacy plaintext cleanup completeness.
        bool found;
        var snake = LegacyKeyMigration.ExtractPlaintextKeys(
            JObject.Parse("{\"api_keys\":{\"groq\":\"sk-test-1\"}}"),
            out found);
        check(found && snake.TryGetValue("groq", out string snakeKey) &&
              snakeKey == "sk-test-1",
            "net2007: api_keys map is migrated and flagged for purge");
        var nested = LegacyKeyMigration.ExtractPlaintextKeys(
            JObject.Parse("{\"settings\":{\"credentials\":" +
                "{\"openrouter\":{\"secretKey\":\"sk-test-2\"}}}}"),
            out found);
        check(found && nested.TryGetValue("openrouter", out string nestedKey) &&
              nestedKey == "sk-test-2",
            "net2007: credentials/secretKey shapes are migrated and flagged");
        var deep = new JObject();
        JObject cursor = deep;
        for (int i = 0; i < 12; i++)
        {
            var next = new JObject();
            cursor["wrap"] = next;
            cursor = next;
        }
        cursor["apiKey"] = "sk-test-3";
        LegacyKeyMigration.ExtractPlaintextKeys(deep, out found);
        check(found,
            "net2007: unscanned deep tail fails closed (purge), never silently left");
        var kept = new JObject
        {
            ["settings"] = new JObject
            {
                ["savedModels"] = new JObject
                {
                    ["groq"] = new JArray(Enumerable.Range(0, 6000)
                        .Select(i => "model-" + i))
                },
                ["apiKey"] = "sk-test-4",
                ["selectedProviderId"] = "groq"
            }
        };
        var afterKept = LegacyKeyMigration.ExtractPlaintextKeys(kept,
            out found);
        check(found && afterKept.TryGetValue("groq", out string keptKey) &&
              keptKey == "sk-test-4",
            "net2007: huge kept-model list does not exhaust the plaintext scan budget");
        var clean = new JObject
        {
            ["settings"] = new JObject
            {
                ["savedModels"] = new JObject
                {
                    ["groq"] = new JArray(Enumerable.Range(0, 6000)
                        .Select(i => "model-" + i))
                }
            },
            ["protectedKeys"] = new JObject { ["groq"] = "AAAA" }
        };
        LegacyKeyMigration.ExtractPlaintextKeys(clean, out found);
        check(!found,
            "net2007: clean file with many kept models is not flagged for purge");

        // New finds: monitor token + registry trim.
        check(SettingsInput.SafeMonitorToken("@cf/meta/llama-3.1-8b") ==
                "@cf/meta/llama-3.1-8b" &&
              SettingsInput.SafeMonitorToken("sk-" + "proj-abcdefghij") ==
                "<invalid>",
            "net2007: Cloudflare @cf model ids reach the monitor, key-shaped tokens still blocked");
        check(new ProviderRegistry().Get(" groq ") != null &&
              new ProviderRegistry().Get("  ") == null,
            "net2007: provider registry trims stored provider ids");

        // Key pasted as model id must never reach the journal raw.
        string diagnostics = Source("src", "OMNIX.Core", "AiGateway",
            "ProviderDiagnostics.cs");
        check(!diagnostics.Contains("\"; model=\" + model") &&
              diagnostics.Contains("SafeMonitorToken(model)") &&
              diagnostics.Contains("SafeMonitorToken(selectedModel)") &&
              SettingsInput.SafeMonitorToken(
                  "ya29" + ".AHES6ZRnAbCdEfGhIjKlMnOpQrStUvWx") == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0" +
                  ".SflKxwRJSMeKKF2QT4fwpMeJf36POk6yJV") == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "meta-llama/llama-3.3-70b-instruct:free") ==
                  "meta-llama/llama-3.3-70b-instruct:free",
            "net2007: diagnostics journal sanitizes model ids; JWT/OAuth tokens blocked, real ids pass");

        // Blank transient Custom endpoint never falls back to saved.
        bool blankThrew = false;
        try
        {
            new OMNIX.Core.AiGateway.Adapters
                .CustomOpenAiCompatibleAdapter()
                .Configure(new ProviderCredentials
                {
                    BaseUrl = "",
                    ApiKey = "typed-key",
                    Model = ""
                });
        }
        catch (Exception) { blankThrew = true; }
        string custom = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "CustomOpenAiCompatibleAdapter.cs");
        check(blankThrew &&
              !custom.Contains("url = cp.BaseUrl") &&
              !custom.Contains("creds.Model = cp.Model") &&
              !custom.Contains("raw = cp.BaseUrl"),
            "net2007: blank Custom Base URL fails honestly, typed key never sent to saved endpoint");

        // Threshold circuit-open never shortens a longer cooldown.
        var health = new ProviderHealthTracker();
        health.RecordFailure("groq", "m",
            new OMNIX.Core.Errors.OmnixException(
                OMNIX.Core.Errors.ErrorCode.PROVIDER_ERROR, "quota",
                "category=rate_limit_or_quota;retry_after_seconds=3600",
                ""));
        double before = health.GetRemainingCooldown("groq", "m")
            .TotalSeconds;
        for (int i = 0; i < 4; i++)
            health.RecordFailure("groq", "m",
                OMNIX.Core.Errors.ErrorCode.NETWORK_ERROR);
        check(before > 3500 &&
              health.GetRemainingCooldown("groq", "m").TotalSeconds > 3500,
            "net2007: threshold failures never shorten a 3600s quota cooldown");

        // Local probe: one catalog request inside the deadline.
        string privacy = Source("src", "OMNIX.Core", "AiGateway",
            "PrivacyGate.cs");
        int probeAt = privacy.IndexOf("ProbeLocalProviderAsync",
            StringComparison.Ordinal);
        string probe = probeAt >= 0
            ? privacy.Substring(probeAt, Math.Min(1600,
                privacy.Length - probeAt)) : "";
        check(probe.Contains("p.ListModelsAsync") &&
              !probe.Contains("RefreshLocalModelHintAsync") &&
              !probe.Contains("TestConnectionAsync"),
            "net2007: local probe makes exactly one catalog request in its deadline");

        // Chat-menu explicit pick clears stale pending.
        string chat = Source("src", "OMNIX.Core", "Ui", "Views",
            "ChatView.xaml.cs");
        int selectAt = chat.IndexOf("private void SelectSavedModel",
            StringComparison.Ordinal);
        string select = selectAt >= 0
            ? chat.Substring(selectAt, Math.Min(1200,
                chat.Length - selectAt)) : "";
        check(select.Contains("settings.PendingProviderId = null") &&
              select.Contains("settings.PendingModel = null"),
            "net2007: chat model-menu pick clears stale pending switch");

        // Failed legacy purge retries on reload (same stamp).
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-net2007-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "settings.dat");
        string json = "{\"settings\":" +
            Newtonsoft.Json.JsonConvert.SerializeObject(
                OmnixSettings.CreateDefaults()) +
            ",\"api_keys\":{\"groq\":\"sk-legacy-retry\"}}";
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes("OMNIXS01")
            .Concat(Encoding.UTF8.GetBytes(json)).ToArray());
        var protector = new FlakyProtector();
        using (var host = new SettingsManager(path, false, protector))
        {
            bool stillPlain = File.ReadAllText(path)
                .Contains("sk-legacy-retry");
            protector.FailProtect = false;
            host.ReloadIfChanged();
            check(stillPlain &&
                  !File.ReadAllText(path).Contains("sk-legacy-retry") &&
                  host.GetApiKey("groq") == "sk-legacy-retry",
                "net2007: failed legacy plaintext purge retries on reload until clean");
        }
        string settingsMgr = Source("src", "OMNIX.Core", "Settings",
            "SettingsManager.cs");
        string settingsView = Source("src", "OMNIX.Core", "Ui",
            "Views", "SettingsView.xaml.cs");
        check(settingsMgr.Contains("LooksLikeRawKey") &&
              settingsMgr.Contains("FutureSchema") &&
              settingsView.Contains("ModelSearchBox") &&
              settingsView.Contains("OnModelSearchChanged"),
            "net2007 backlog: raw key in protectedKeys migrates, future-schema purge no retry loop, models searchable past 500");
    }

    private sealed class FlakyProtector : ISettingsProtector
    {
        public bool FailProtect = true;
        public byte[] Protect(byte[] plain)
        {
            if (FailProtect)
                throw new InvalidOperationException("fake DPAPI down");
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
    }
}
