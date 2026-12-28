using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Security;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lanes 2026-12-23 19:07 + 18:37
// remainder: pinned request provider, honest settings save, Gemini
// args, catalog/privacy/repair/test-pipeline fixes. Mocked shapes only.
public static class Bughunt1907NetTests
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

    private static string Source(string root, params string[] parts)
    {
        string path = root;
        foreach (string part in parts) path = Path.Combine(path, part);
        return File.ReadAllText(path);
    }

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        string sentinel = ProviderProtocol.MalformedNativeToolArguments;

        // ---- Gemini/native tool args never silently become {} ----
        check(ProviderProtocol.NativeToolArgumentsJson(null) == "{}" &&
              ProviderProtocol.NativeToolArgumentsJson(new JValue(5)) == sentinel &&
              ProviderProtocol.NativeToolArgumentsJson(new JArray(1)) == sentinel &&
              ProviderProtocol.NativeToolArgumentsJson(new JValue("hello")) == sentinel &&
              ProviderProtocol.NativeToolArgumentsJson(
                  new JValue("{\"a\":1}")) == "{\"a\":1}" &&
              ProviderProtocol.NativeToolArgumentsJson(
                  JObject.Parse("{\"a\":1}")) == "{\"a\":1}",
            "fix6net: scalar/array/string native args are malformed, stringified object salvaged");
        var geminiCalls = ProviderProtocol.ParseGeminiFunctionCalls(JObject.Parse(
            "{\"candidates\":[{\"content\":{\"parts\":[" +
            "{\"functionCall\":{\"name\":\"write\",\"args\":5}}," +
            "{\"functionCall\":{\"name\":\"read\",\"args\":\"{\\\"x\\\":2}\"}}]}}]}"));
        check(geminiCalls.Count == 2 && geminiCalls[0].Value == sentinel &&
              geminiCalls[1].Value == "{\"x\":2}",
            "fix6net: Gemini scalar args sentinel, stringified args salvaged");

        // ---- Rejection false positives ----
        check(!ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "{\"error\":{\"message\":\"context length exceeded; tools history too long\"}}") &&
              ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "{\"error\":{\"message\":\"tools are not supported by this model\"}}"),
            "fix6net: native-tool rejection needs rejection language near signature");
        check(!ProviderProtocol.LooksLikeMaxTokensRejection(400,
                  "{\"error\":{\"message\":\"max_tokens 999999 exceeds limit; max_completion_tokens also capped\"}}") &&
              ProviderProtocol.LooksLikeMaxTokensRejection(400,
                  "{\"error\":{\"message\":\"Unsupported parameter: 'max_tokens'. Use 'max_completion_tokens' instead.\"}}"),
            "fix6net: max-token rename only on explicit unsupported-parameter language");

        // ---- Retry-After forms ----
        check(ProviderProtocol.ParseRetryAfterText("1500ms") == 2 &&
              ProviderProtocol.ParseRetryAfterText("1.5s") == 2 &&
              ProviderProtocol.ParseRetryAfterText("30") == 30 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"error\":{\"retry_after_ms\":30000}}") == 30 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"retry_after\":\"1500ms\"}") == 2,
            "fix6net: Retry-After ms/duration forms parsed and scaled");

        // ---- Heartbeat vetoes retry ----
        var progress = new StreamProgress();
        progress.Observe(null);
        check(progress.SawChunk && !progress.AllowRetry,
            "fix6net: empty heartbeat chunk vetoes retry/fallback resend");

        // ---- Stream tracker post-terminal discipline ----
        var tracker = new ProviderStreamTracker();
        JObject chunk;
        tracker.Observe("{\"choices\":[{\"delta\":{\"content\":\"hi\"},\"finish_reason\":\"length\"}]}", out chunk);
        var afterError = tracker.Observe(
            "{\"error\":{\"message\":\"late failure\"}}", out chunk);
        check(afterError == ProviderStreamEvent.Terminal && chunk == null &&
              tracker.FinishReason == ProviderProtocol.FinishLength,
            "fix6net: post-terminal error/trailer cannot discard or overwrite finish reason");

        // ---- SSE multiline >256K assembled whole ----
        var big = new StringBuilder();
        big.Append("data: {\n");
        big.Append("data: \"text\": \"");
        big.Append('x', 300000);
        big.Append("\",\n");
        big.Append("data: \"brace\": \"} not a closer\"\n");
        big.Append("data: }\n\n");
        List<string> events;
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(big.ToString())))
            events = SseLineReader.ReadDataLines(ms, CancellationToken.None).ToList();
        check(events.Count == 1 && events[0].Length > 300000 &&
              JObject.Parse(events[0])["brace"].ToString() == "} not a closer",
            "fix6net: pretty multiline SSE event over 256K dispatched whole");

        // ---- Catalog cursor helper ----
        var cursor = ProviderProtocol.NextCatalogCursor(
            JObject.Parse("{\"has_more\":true,\"last_id\":\"m9\"}"));
        var cursor2 = ProviderProtocol.NextCatalogCursor(
            JObject.Parse("{\"nextPageToken\":\"tok2\"}"));
        check(cursor.HasValue && cursor.Value.Key == "after_id" &&
              cursor.Value.Value == "m9" &&
              cursor2.HasValue && cursor2.Value.Key == "pageToken",
            "fix6net: catalog cursors has_more/last_id and pageToken");

        // ---- Repair budget shared ----
        int kind = 0, total = 0;
        bool spent = true;
        for (int i = 0; i < RepairTurnBudget.MaxTotalRepairTurns; i++)
            spent = spent && RepairTurnBudget.TrySpend(ref kind, 99, ref total);
        check(spent && !RepairTurnBudget.TrySpend(ref kind, 99, ref total),
            "fix6net: shared repair budget caps total across kinds");
        string gateway = Source(root, "src", "OMNIX.Core", "AiGateway", "AiGateway.cs");
        check(!gateway.Contains("protocolRepairTurns++ <") &&
              !gateway.Contains("failedWriteRepairTurns++ <") &&
              gateway.Contains("TrySpend(ref staleAskRepairTurns") &&
              gateway.Contains("planBudgetOk"),
            "fix6net: every repair kind charges the shared budget");

        // ---- Gateway pinning + health + privacy identity ----
        check(gateway.Contains("pinnedProvider") &&
              gateway.Contains("FreshInstance") &&
              gateway.Contains("pinned at request start") &&
              gateway.Contains("semanticSuccess") &&
              gateway.Contains("EnsureAllowedAsync(provider,"),
            "fix6net: gateway pins provider/model/credentials, semantic health, pinned privacy");

        // FreshInstance must not swap a composed (fixture/embedder)
        // adapter for the real network adapter: that sent harness
        // requests to the real endpoint (CI round 9). Built-in
        // adapters still get a fresh instance per request.
        var fixtureRegistry = new ProviderRegistry();
        var fixtureProviders = (List<IProviderAdapter>)typeof(ProviderRegistry)
            .GetField("_providers",
                System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Instance)
            .GetValue(fixtureRegistry);
        var fixtureAdapter = new FixtureCustomAdapter();
        fixtureProviders.Clear();
        fixtureProviders.Add(fixtureAdapter);
        var fixtureRouter = new ProviderRouter(fixtureRegistry);
        check(object.ReferenceEquals(
                  fixtureRouter.FreshInstance("custom"), fixtureAdapter) &&
              !object.ReferenceEquals(
                  new ProviderRouter(new ProviderRegistry())
                      .FreshInstance("custom"),
                  new ProviderRegistry().Get("custom")),
            "round9: FreshInstance preserves composed adapter, freshens built-in");
        // PinFreshInstance goes through CreateRequestInstance, not
        // FreshInstance: switch-by-id there discarded the composed
        // fixture and sent ResponsiveGatewayRegression to the real
        // endpoint (CI head 56d8655). Same guard must hold, and a
        // built-in adapter must still be freshened per request.
        var builtinRegistry = new ProviderRegistry();
        check(object.ReferenceEquals(
                  fixtureRegistry.CreateRequestInstance("custom"),
                  fixtureAdapter) &&
              !object.ReferenceEquals(
                  builtinRegistry.CreateRequestInstance("custom"),
                  builtinRegistry.Get("custom")),
            "v02: CreateRequestInstance preserves composed adapter, freshens built-in");
        // ProviderRegistry.All is a deliberate read-only view: the
        // privacy acceptance harness cast it to IList and Added its
        // fakes, throwing "Collection is read-only" on CI. Pin the
        // view read-only (harnesses compose via the backing list),
        // and pin BuildCredentials for a composed adapter: it must
        // hand over the selected model instead of rejecting the
        // composed id as unknown (which silently turned every
        // privacy-acceptance fake scenario into "no model
        // selected"), while an id the registry does not hold still
        // throws loudly.
        var allView = builtinRegistry.All as IList<IProviderAdapter>;
        bool allAddThrew = false;
        try { if (allView != null) allView.Add(fixtureAdapter); }
        catch (NotSupportedException) { allAddThrew = true; }
        check(allView != null && allView.IsReadOnly && allAddThrew,
            "v02: ProviderRegistry.All is a read-only view");
        var composedRegistry = new ProviderRegistry();
        var composedProviders = (List<IProviderAdapter>)typeof(ProviderRegistry)
            .GetField("_providers",
                System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Instance)
            .GetValue(composedRegistry);
        composedProviders.Add(new FixtureCustomAdapter("composed-fixture"));
        var liveSettings = SettingsManager.Instance.Settings;
        string priorComposedModel = null;
        bool hadComposedModel = liveSettings.Models != null &&
            liveSettings.Models.TryGetValue("composed-fixture",
                out priorComposedModel);
        if (liveSettings.Models == null)
            liveSettings.Models = new Dictionary<string, string>();
        liveSettings.Models["composed-fixture"] = "fixture-model";
        bool composedCredsOk = false;
        bool unknownCredsThrew = false;
        try
        {
            var composedCreds = new ProviderRouter(composedRegistry)
                .BuildCredentials("composed-fixture");
            composedCredsOk = composedCreds != null &&
                composedCreds.Model == "fixture-model" &&
                string.IsNullOrEmpty(composedCreds.ApiKey) &&
                string.IsNullOrEmpty(composedCreds.BaseUrl);
            try
            {
                new ProviderRouter(composedRegistry)
                    .BuildCredentials("no-such-provider");
            }
            catch (Exception) { unknownCredsThrew = true; }
        }
        finally
        {
            if (hadComposedModel)
                liveSettings.Models["composed-fixture"] =
                    priorComposedModel;
            else
                liveSettings.Models.Remove("composed-fixture");
        }
        check(composedCredsOk && unknownCredsThrew,
            "v02: BuildCredentials serves composed adapter, rejects unknown id");

        // ---- Pending provider/model leaks ----
        var settings = new OmnixSettings { SelectedProviderId = "groq" };
        ModelSelfAccess.Apply(new ModelSelfAccess.Change
            { ProviderId = "openrouter" }, settings, null);
        ModelSelfAccess.Apply(new ModelSelfAccess.Change
            { Model = "m1" }, settings, null);
        check(settings.PendingProviderId == "openrouter" &&
              settings.PendingModel == "m1",
            "fix6net: model-only change keeps pending provider");
        var settings2 = new OmnixSettings
        {
            SelectedProviderId = "groq",
            PendingProviderId = "no-such-provider",
            PendingModel = "leaked-model"
        };
        ModelSelfAccess.ApplyPending(settings2);
        check(settings2.SelectedProviderId == "groq" &&
              settings2.PendingModel == null,
            "fix6net: invalid pending provider drops pending model too");

        // ---- Short-secret redaction ----
        LogRedactor.ClearKnownSecretsForTests();
        LogRedactor.RegisterKnownSecret("x7k9p");
        string redacted = LogRedactor.Redact("key is x7k9p ok, word ax7k9pz stays");
        check(!redacted.Contains(" x7k9p ") && redacted.Contains("ax7k9pz"),
            "fix6net: short known secret redacted at token boundary only");
        LogRedactor.ClearKnownSecretsForTests();

        // ---- Legacy plaintext variants ----
        bool found;
        var extracted = LegacyKeyMigration.ExtractPlaintextKeys(JObject.Parse(
            "{\"settings\":{\"groq\":{\"apiKeyValue\":\"secret-1\"}," +
            "\"keyConfigured\":true,\"tokenCount\":3}}"), out found);
        check(found && extracted.ContainsKey("groq") &&
              extracted["groq"] == "secret-1",
            "fix6net: legacy apiKeyValue variant extracted for purge");

        // ---- Model test pipeline: ProviderRejected config blocks probes ----
        int probes = 0;
        var blocked = ModelTestPipeline.RunAsync(
            new[] { "m1", "m2" }, "m1",
            token => Task.FromResult(new ConnectionTestResult
            {
                State = ConnectionTestState.ProviderRejected,
                ConfigurationRejected = true
            }),
            (model, token) =>
            {
                Interlocked.Increment(ref probes);
                return Task.FromResult(new ModelVerificationResult
                { ModelId = model, State = ModelVerificationState.Working });
            },
            null, null, 2, TimeSpan.FromSeconds(5),
            CancellationToken.None).GetAwaiter().GetResult();
        check(probes == 0 && blocked.Results.Count == 2,
            "fix6net: locally rejected configuration does not probe every model");

        // ---- Abandoned probe holds its concurrency slot ----
        int started = 0;
        var releaseFirst = new ManualResetEventSlim(false);
        var runTask = ModelTestPipeline.RunAsync(
            new[] { "slow", "second" }, "slow",
            token => Task.FromResult(new ConnectionTestResult
            {
                State = ConnectionTestState.Connected,
                EndpointReachable = true,
                CatalogAvailable = true,
                DiscoveredModels = new List<string> { "slow", "second" }
            }),
            async (model, token) =>
            {
                if (Interlocked.Increment(ref started) == 1)
                    await Task.Run(() => releaseFirst.Wait(
                        TimeSpan.FromSeconds(30))).ConfigureAwait(false);
                return new ModelVerificationResult
                { ModelId = model, State = ModelVerificationState.Working };
            },
            null, null, 1, TimeSpan.FromMilliseconds(300),
            CancellationToken.None);
        Thread.Sleep(1200);
        bool secondHeld = Volatile.Read(ref started) == 1;
        releaseFirst.Set();
        var run = runTask.GetAwaiter().GetResult();
        check(secondHeld && run.Results.Count == 2 &&
              run.Results.Any(r => r.State == ModelVerificationState.TimedOut),
            "fix6net: abandoned probe holds slot until it really finishes");

        // ---- Source contracts: settings/chat/executor UI lanes ----
        string settingsView = Source(root, "src", "OMNIX.Core", "Ui",
            "Views", "SettingsView.xaml.cs");
        check(settingsView.Contains("ConfirmProviderContact") &&
              settingsView.Contains("S.Privacy.ProbeConfirmText") &&
              settingsView.Contains("credentialRotated") &&
              settingsView.Contains("settings_api_key_changed\", \"failed\"") &&
              settingsView.Contains("operationRunning"),
            "fix6net: Settings AskBeforeSending gate, stale catalog, honest key save, rows disabled");
        string chatView = Source(root, "src", "OMNIX.Core", "Ui",
            "Views", "ChatView.xaml.cs");
        check(chatView.Contains("tightening") &&
              chatView.Contains("settings.PendingProviderId = null"),
            "fix6net: ChatView tightening while busy, pending cleared on model select");
        string executor = Source(root, "src", "OMNIX.Core", "Tools",
            "ToolExecutor.cs");
        check(executor.Contains("save_failed") &&
              executor.Contains("nothing was applied or verified") &&
              executor.Contains("mode_tightened_reconfirm") &&
              executor.Contains("substitutedHighRisk"),
            "fix6net: update-settings save rollback, preview revalidation, mode-tighten reconfirm");
        string diagnostics = Source(root, "src", "OMNIX.Core", "AiGateway",
            "ProviderDiagnostics.cs");
        check(diagnostics.Contains("ConfigurationRejected = true"),
            "fix6net: diagnostics marks local configuration rejection");
    }

    private sealed class FixtureCustomAdapter : IProviderAdapter
    {
        private readonly string _id;
        public FixtureCustomAdapter() : this("custom") { }
        public FixtureCustomAdapter(string id) { _id = id; }
        public ProviderInfo Info
        {
            get
            {
                return new ProviderInfo
                {
                    Id = _id, DisplayName = "Fixture",
                    Kind = ProviderKind.Cloud, Vision = VisionSupport.No
                };
            }
        }
        public void Configure(ProviderCredentials credentials) { }
        public Task<IReadOnlyList<string>> ListModelsAsync(
            CancellationToken ct)
        {
            return Task.FromResult<IReadOnlyList<string>>(new string[0]);
        }
        public Task<bool> TestConnectionAsync(CancellationToken ct)
        {
            return Task.FromResult(true);
        }
        public Task<ChatResponse> SendAsync(ChatRequest request,
            Action<string> onDelta, CancellationToken ct)
        {
            return Task.FromResult(new ChatResponse { Text = "fixture" });
        }
        public bool SupportsVisionNow() { return false; }
    }
}
