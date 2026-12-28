using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;

// Settings model-flow tests (v0.2): one Test model(s) action for preset
// and Custom providers. The pipeline is exercised with a mocked provider
// (no network/key/Office): connection + selected + every detected model,
// exactly one probe each, bounded concurrency, per-model timeout, Stop
// cancellation keeping finished rows, selection never auto-switched, and
// honest manual-entry fallback when an endpoint lists no models.
internal static class SettingsModelTests
{
    private sealed class MockProvider
    {
        public ConnectionTestResult Connection = new ConnectionTestResult
        {
            State = ConnectionTestState.Connected,
            EndpointReachable = true,
            CatalogAvailable = true,
            DiscoveredModels = new List<string>()
        };
        public readonly Dictionary<string, ModelVerificationResult> Outcomes =
            new Dictionary<string, ModelVerificationResult>(StringComparer.Ordinal);
        public readonly Dictionary<string, int> ProbeCounts =
            new Dictionary<string, int>(StringComparer.Ordinal);
        public int ConnectionCalls;
        public int DelayMs;
        public int MaxObservedConcurrency;
        private int _inFlight;
        private readonly object _gate = new object();

        public Task<ConnectionTestResult> Connect(CancellationToken ct)
        {
            Interlocked.Increment(ref ConnectionCalls);
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(Connection);
        }

        public async Task<ModelVerificationResult> Probe(string model, CancellationToken ct)
        {
            lock (_gate)
            {
                int n;
                ProbeCounts[model] = ProbeCounts.TryGetValue(model, out n) ? n + 1 : 1;
                _inFlight++;
                if (_inFlight > MaxObservedConcurrency) MaxObservedConcurrency = _inFlight;
            }
            try
            {
                if (DelayMs > 0) await Task.Delay(DelayMs, ct).ConfigureAwait(false);
                ModelVerificationResult outcome;
                if (Outcomes.TryGetValue(model, out outcome)) return outcome;
                return Working(model);
            }
            finally
            {
                lock (_gate) _inFlight--;
            }
        }

        public int ProbesFor(string model)
        {
            int n;
            return ProbeCounts.TryGetValue(model, out n) ? n : 0;
        }
    }

    private static ModelVerificationResult Working(string model)
    {
        return new ModelVerificationResult
        {
            ModelId = model,
            State = ModelVerificationState.Working,
            ToolCallingVerified = true,
            ToolTransport = "native",
            Summary = "Working"
        };
    }

    private static ModelVerificationResult Failed(string model, int http)
    {
        return new ModelVerificationResult
        {
            ModelId = model,
            State = ModelTestPipeline.StateForHttpStatus(http),
            HttpStatus = http,
            Summary = "HTTP " + http
        };
    }

    private static ModelTestRunResult RunPipeline(
        MockProvider mock, IEnumerable<string> detected, string selected,
        CancellationToken ct = default(CancellationToken),
        int concurrency = 3, int timeoutMs = 15000,
        Action<ModelVerificationResult, int, int> onResult = null,
        Action<IReadOnlyList<string>, ConnectionTestResult> onCandidates = null)
    {
        return ModelTestPipeline.RunAsync(
            detected, selected, mock.Connect, mock.Probe,
            onCandidates, onResult, concurrency,
            TimeSpan.FromMilliseconds(timeoutMs), ct).GetAwaiter().GetResult();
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

    private static string Read(string root, string relative)
    {
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    public static void Run(Action<bool, string> check)
    {
        // ---- Candidate set: dedupe, selected guaranteed, cap ----
        bool truncated;
        var candidates = ModelTestPipeline.Candidates(
            new[] { "a", "b", "a", " ", "selected" }, "selected", out truncated);
        check(candidates.Count == 3 && candidates[0] == "selected" && !truncated,
            "settings-models: candidates dedupe and test selected first");
        var many = Enumerable.Range(0, 150).Select(i => "m" + i).ToList();
        candidates = ModelTestPipeline.Candidates(many, "manual-one", out truncated);
        check(candidates.Count == ModelTestPipeline.MaxModelsToTest && truncated &&
              candidates.Contains("manual-one"),
            "settings-models: candidate cap keeps selected/manual model");

        var unknown = ModelTestPipeline.UnknownResults(new[] { "a", "b", "a" });
        check(unknown.Count == 2 && unknown.All(r => r.State == ModelVerificationState.Unknown && !r.IsFinal),
            "settings-models: Detect rows start Unknown, not failed");

        // ---- All working; connection-listed models join the one run ----
        var mock = new MockProvider();
        mock.Connection.DiscoveredModels = new List<string> { "a", "b", "c" };
        var published = new List<string>();
        var run = RunPipeline(mock, new[] { "a" }, "b",
            onResult: (r, done, total) => published.Add(r.ModelId));
        check(mock.ConnectionCalls == 1, "settings-models: one connection/catalog request");
        check(run.Results.Count == 3 && run.Results.All(r => r.Working),
            "settings-models: all detected models tested and working");
        check(mock.ProbesFor("b") == 1 && mock.ProbesFor("a") == 1 && mock.ProbesFor("c") == 1,
            "settings-models: exactly one probe per model, selected not retested");
        check(run.SelectedModelId == "b" && published.Count == 3,
            "settings-models: selection preserved, every result published");

        // ---- Mixed working / text-only / concise HTTP reasons ----
        mock = new MockProvider();
        mock.Outcomes["text"] = new ModelVerificationResult
        {
            ModelId = "text", State = ModelVerificationState.TextOnly, Summary = "text"
        };
        mock.Outcomes["denied"] = Failed("denied", 401);
        mock.Outcomes["broke"] = Failed("broke", 402);
        mock.Outcomes["limited"] = Failed("limited", 429);
        mock.Outcomes["gone"] = Failed("gone", 404);
        run = RunPipeline(mock, new[] { "ok", "text", "denied", "broke", "limited", "gone" }, "ok");
        var byId = run.Results.ToDictionary(r => r.ModelId);
        check(byId["ok"].Working && byId["text"].State == ModelVerificationState.TextOnly &&
              byId["denied"].State == ModelVerificationState.AccessDenied &&
              byId["broke"].State == ModelVerificationState.PaymentRequired &&
              byId["limited"].State == ModelVerificationState.RateLimited &&
              byId["gone"].State == ModelVerificationState.NotFoundOrUnavailable,
            "settings-models: working/text-only/401/402/429/404 rows are distinct");
        check(ModelTestPipeline.StateForHttpStatus(403) == ModelVerificationState.AccessDenied &&
              ModelTestPipeline.StateForHttpStatus(408) == ModelVerificationState.TimedOut &&
              ModelTestPipeline.StateForHttpStatus(500) == ModelVerificationState.Failed,
            "settings-models: HTTP status mapping is concise and stable");

        // ---- Per-model timeout does not stall the rest ----
        mock = new MockProvider();
        var slow = new MockProvider { DelayMs = 5000 };
        run = ModelTestPipeline.RunAsync(
            new[] { "fast" }, "slow-model",
            mock.Connect,
            (model, ct) => model == "slow-model"
                ? slow.Probe(model, ct)
                : Task.FromResult(Working(model)),
            null, null, 3, TimeSpan.FromMilliseconds(150),
            CancellationToken.None).GetAwaiter().GetResult();
        byId = run.Results.ToDictionary(r => r.ModelId);
        check(byId["slow-model"].State == ModelVerificationState.TimedOut && byId["fast"].Working,
            "settings-models: per-model timeout marks one row, others finish");

        // ---- Stop: finished rows kept, the rest marked Cancelled ----
        mock = new MockProvider { DelayMs = 5000 };
        using (var cts = new CancellationTokenSource())
        using (var firstDone = new ManualResetEventSlim(false))
        {
            var task = ModelTestPipeline.RunAsync(
                new[] { "a", "b", "c", "d" }, "a",
                new MockProvider().Connect,
                (model, ct) => model == "a"
                    ? Task.FromResult(Working(model))
                    : mock.Probe(model, ct),
                null,
                (result, completed, total) =>
                { if (result.Working) firstDone.Set(); },
                2, TimeSpan.FromSeconds(30), cts.Token);
            // Deterministic: cancel only after the finished row is
            // recorded (fixed Sleep flaked under load).
            firstDone.Wait(TimeSpan.FromSeconds(10));
            cts.Cancel();
            run = task.GetAwaiter().GetResult();
        }
        check(run.Cancelled && run.Results.Count == 4 &&
              run.Results.Any(r => r.Working) &&
              run.Results.Any(r => r.State == ModelVerificationState.Cancelled),
            "settings-models: Stop keeps finished results, marks the rest");

        // ---- Bounded concurrency ----
        mock = new MockProvider { DelayMs = 60 };
        run = RunPipeline(mock,
            Enumerable.Range(0, 12).Select(i => "m" + i), "m0", concurrency: 3);
        check(run.Results.Count == 12 && run.Results.All(r => r.Working) &&
              mock.MaxObservedConcurrency <= 3 && mock.MaxObservedConcurrency > 1,
            "settings-models: concurrency bounded at 3 (observed " +
            mock.MaxObservedConcurrency + ")");

        // ---- Catalog auth failure: probe selected only (net2207) ----
        mock = new MockProvider();
        mock.Connection = new ConnectionTestResult
        {
            State = ConnectionTestState.AuthenticationFailed,
            EndpointReachable = true, HttpStatus = 401,
            DiscoveredModels = new List<string>(),
            Summary = "bad key"
        };
        run = RunPipeline(mock, new[] { "a", "b" }, "a");
        check(mock.ProbeCounts.Count == 1 && run.Results.Count == 2 &&
              run.Results.First(r => r.ModelId == "a").Working &&
              run.Results.First(r => r.ModelId == "b").State ==
                  ModelVerificationState.Unknown,
            "settings-models: catalog auth failure probes selected only, others Unknown");

        // ---- Listing unsupported: manual model still tested/selectable ----
        check(ModelTestPipeline.IsListingUnsupportedStatus(404) &&
              ModelTestPipeline.IsListingUnsupportedStatus(405) &&
              ModelTestPipeline.IsListingUnsupportedStatus(501) &&
              !ModelTestPipeline.IsListingUnsupportedStatus(401),
            "settings-models: 404/405/501 mean listing unsupported, 401 does not");
        mock = new MockProvider();
        mock.Connection = new ConnectionTestResult
        {
            State = ConnectionTestState.CatalogUnavailable,
            EndpointReachable = true, HttpStatus = 404,
            DiscoveredModels = new List<string>(),
            Summary = "no catalog"
        };
        run = RunPipeline(mock, new string[0], "typed/model-id");
        check(run.Results.Count == 1 && run.Results[0].Working &&
              run.Connection.ListingUnsupported && !run.Connection.BlocksModelProbes,
            "settings-models: manual model tested when listing unsupported");

        // ---- Custom provider modes share the same flow ----
        foreach (string apiType in new[] { "OpenAI", "Anthropic", "Gemini" })
        {
            var mode = ProviderProtocol.ParseMode(apiType);
            check(ProviderProtocol.ModeName(mode) == apiType &&
                  ProviderProtocol.ModelsEndpoint(mode, "https://example.test/v1/") ==
                      "https://example.test/v1/models",
                "settings-models: custom " + apiType + " detect uses /models");
            var customMock = new MockProvider();
            customMock.Connection = new ConnectionTestResult
            {
                State = ConnectionTestState.CatalogUnavailable,
                EndpointReachable = true, HttpStatus = 404,
                DiscoveredModels = new List<string>()
            };
            var customRun = RunPipeline(customMock, new string[0], "custom-model");
            check(customRun.Results.Count == 1 && customRun.Results[0].Working,
                "settings-models: custom " + apiType + " manual fallback tests working");
        }
        check(ProviderProtocol.ChatEndpoint(CustomApiMode.Anthropic, "https://x.test/v1", "m", false)
                  .EndsWith("/messages") &&
              ProviderProtocol.ChatEndpoint(CustomApiMode.Gemini, "https://x.test/v1beta", "models/m", false)
                  .Contains("/models/m:generateContent") &&
              ProviderProtocol.ChatEndpoint(CustomApiMode.OpenAi, "https://x.test/v1", "m", false)
                  .EndsWith("/chat/completions"),
            "settings-models: custom chat endpoints stay mode-correct");

        // ---- UI contract: simplified buttons only, fa/en labels ----
        string root = RepoRoot();
        string xaml = Read(root, "src/OMNIX.Core/Ui/Views/SettingsView.xaml");
        string code = Read(root, "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
        string en = Read(root, "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root, "src/OMNIX.Core/Localization/Strings-fa.xml");
        string diagnostics = Read(root, "src/OMNIX.Core/AiGateway/ProviderDiagnostics.cs");
        check(xaml.Contains("TestModelsButton") && xaml.Contains("LoadModelsButton") &&
              xaml.Contains("GetApiKeyButton") && xaml.Contains("S.Settings.Models"),
            "settings-models: Models + Detect + Get API Key + Test model(s) present");
        check(!xaml.Contains("ProviderDocsButton") && !xaml.Contains("VerifyModelsButton") &&
              !xaml.Contains("x:Name=\"TestButton\"") && !xaml.Contains("x:Name=\"TestModelButton\""),
            "settings-models: Provider docs/Test connection/Verify buttons gone");
        check(!code.Contains("OnProviderDocs") && !code.Contains("OnTestConnection") &&
              !code.Contains("OnVerifyModels") && code.Contains("OnTestModels") &&
              code.Contains("DetectModelsAsync"),
            "settings-models: dead handlers gone, one test handler remains");
        check(!diagnostics.Contains("TestConnectionOnlyAsync") &&
              !diagnostics.Contains("VerifyModelsAsync") &&
              diagnostics.Contains("TestModelsAsync") &&
              diagnostics.Contains("DetectModelsAsync"),
            "settings-models: diagnostics merged into detect + test-models");
        check(en.Contains(">Test model(s)<") && en.Contains(">Models<") &&
              !en.Contains(">Provider docs<") && !en.Contains(">Test connection<") &&
              !en.Contains(">Verify models<"),
            "settings-models: English labels, removed labels gone");
        check(fa.Contains("آزمایش مدل(ها)") && fa.Contains(">مدل‌ها<"),
            "settings-models: Persian labels present");
        check(code.Contains("ApiKeyOptional") && diagnostics.Contains("FreshAdapter"),
            "settings-models: keyless/optional-key path and isolated adapters kept");
        check(xaml.Contains("ApiKeyEyeButton") &&
              xaml.Contains("PasswordChar=\"*\"") &&
              xaml.Contains("ApiKeyPlainBox") &&
              code.Contains("LoadStoredApiKey") &&
              code.Contains("GetApiKey(providerId)") &&
              code.Contains("PersistApiKey") &&
              code.Contains("OnApiKeyLostFocus") &&
              !code.Contains("ApiKeyBox.Clear()"),
            "settings: stored API key returns masked, eye show/hide, persists on leave");
        check(!xaml.Contains("SelectedModelsText") &&
              code.Contains("IsEnabled = true") &&
              code.Contains("settings.SavedModels") &&
              code.Contains("SettingsManager.Instance.QueueSave()"),
            "settings-models: several models multi-selected into Models selection");
        check(!xaml.Contains("TestModelsDisclosure") &&
              !xaml.Contains("WorkingModelsOnlyCheck") &&
              !xaml.Contains("ModelVerificationText") &&
              !xaml.Contains("KeyStateText") &&
              !xaml.Contains("VerifiedModelSearch") &&
              !en.Contains("Testing sends") &&
              !en.Contains("Status is unknown") &&
              !en.Contains("TestModelsSummary") &&
              en.Contains(">{0} models<") &&
              code.Contains("RenderModelList") &&
              code.Contains("stateText.Length == 0"),
            "settings: clean layout, count + names only, tested state per row");
        check(code.Contains("RememberModel(captured.ModelId, true, true)") &&
              code.Contains("bool select = false") &&
              code.Contains("if (select)") &&
              code.Contains("current = model;") &&
              code.Contains("settings.Models[_displayedProviderId] = model;") &&
              code.IndexOf("ModelCombo.Text = captured.ModelId;") <
                  code.IndexOf("RememberModel(captured.ModelId, true, true)") &&
              code.Contains("settings.SelectedProviderId = _displayedProviderId") &&
              code.Contains("customConfig.Model = model"),
            "settings: model-name click persists selection without Save");
        check(xaml.IndexOf("VerifiedModelsPanel") <
                  xaml.IndexOf("TestResultText") &&
              !code.Contains("S.Settings.LoadingModels\"") &&
              !code.Contains("S.Settings.TestingModels") &&
              !code.Contains("StoppedKept") &&
              !xaml.Contains("StandingHint") &&
              !xaml.Contains("S.Settings.PrivacyMode") &&
              en.Contains(">Keep in Models<"),
            "settings: results below names, prose removed");
    }
}
