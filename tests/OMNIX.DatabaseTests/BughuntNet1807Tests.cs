using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Provider/agent/settings bug-hunt lane (2026-12-24 18:07): no
// switch-provider/model advice anywhere user-visible (selected model
// stays), scalar tool arguments on every dialect path, and mode
// confirmation gates that normalize provider tool names. Mocked shapes
// only; no live provider.
public static class BughuntNet1807Tests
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

    public static void Run(Action<bool, string> check)
    {
        // ---- No switch-provider/model advice, fa or en ----
        string[] advice =
        {
            "choose another model", "try another model",
            "another provider", "switch provider", "switch model",
            "pick a free provider", "pick a free model",
            "faster provider", "مدل دیگری", "ارائه‌دهنده دیگری",
            "ارائه‌دهنده را عوض", "مدل/ارائه‌دهنده دیگری"
        };
        bool guardCatches = true;
        foreach (string phrase in advice)
            guardCatches &= ActivityMonitorGuard.IsForbiddenSwitchText(
                "x " + phrase + " y");
        check(guardCatches,
            "net1807: switch-advice guard catches every phrasing");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try again. Wait a little, then test again.") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "دوباره تلاش کنید."),
            "net1807: plain retry wording is not switch advice");

        string[] userFacing =
        {
            Source("src", "OMNIX.Core", "AiGateway", "AiGateway.cs"),
            Source("src", "OMNIX.Core", "AiGateway", "ProviderDiagnostics.cs"),
            Source("src", "OMNIX.Core", "Tools", "DuplicateCallBreaker.cs"),
            Source("src", "OMNIX.Core", "Tools", "ToolExecutor.cs"),
            Source("src", "OMNIX.Core", "Logging", "BugMonitorAudit.cs")
        };
        // Initial provider selection ("Pick a free provider" when none
        // is selected yet) is not switch advice; exclude it from scan.
        string[] scanAdvice =
        {
            "choose another model", "try another model",
            "another provider", "switch provider", "switch model",
            "faster provider", "مدل دیگری", "ارائه‌دهنده دیگری",
            "ارائه‌دهنده را عوض", "مدل/ارائه‌دهنده دیگری"
        };
        bool clean = true;
        foreach (string src in userFacing)
            foreach (string phrase in scanAdvice)
                clean &= src.IndexOf(phrase,
                    StringComparison.OrdinalIgnoreCase) < 0;
        check(clean,
            "net1807: no switch advice in gateway/diagnostics/tools/audit");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  ProviderProtocol.ShortError(402, false)) &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  ProviderProtocol.ShortError(402, true)) &&
              ProviderProtocol.ShortError(402, false).Contains("credit"),
            "net1807: 402 short error keeps credit fact, no switch advice");

        // ---- Scalar tool arguments: every dialect, never "{}"/"42" ----
        var geminiScalar = ProviderProtocol.ParseGeminiFunctionCalls(
            JObject.Parse("{\"candidates\":[{\"content\":{\"parts\":[" +
                "{\"functionCall\":{\"name\":\"write_to_cell\"," +
                "\"args\":42}}]}}]}"));
        check(geminiScalar.Count == 1 &&
              geminiScalar[0].Value ==
                  "__MALFORMED_NATIVE_TOOL_ARGUMENTS__",
            "net1807: Gemini scalar args route to malformed sentinel");
        var geminiOk = ProviderProtocol.ParseGeminiFunctionCalls(
            JObject.Parse("{\"candidates\":[{\"content\":{\"parts\":[" +
                "{\"functionCall\":{\"name\":\"write_to_cell\"," +
                "\"args\":{\"cell\":\"A1\"}}}]}}]}"));
        check(geminiOk.Count == 1 && geminiOk[0].Value.Contains("A1"),
            "net1807: Gemini object args still pass through");
        string client = Source("src", "OMNIX.Core", "AiGateway", "Http",
            "OpenAiCompatibleClient.cs");
        string gemini = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "GeminiAdapter.cs");
        string ollama = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "OllamaAdapter.cs");
        check(client.Contains(
                  "NativeToolArgumentsJson(root[\"args\"])") &&
              // Pin refreshed: Anthropic block-start input seeds via
              // SeedFromBlockStart ({value}-safe NestedToken), scalar
              // input still routes to the sentinel inside it.
              client.Contains(
                  "SeedFromBlockStart(") &&
              client.Contains(
                  "NestedToken(chunk, \"content_block\", \"input\")") &&
              gemini.Contains("argsToken != null && args == null") &&
              ollama.Contains("ToolArgumentsJson(args)") &&
              ollama.Contains("ToolArgumentsJson(arguments)"),
            "net1807: wrapper/Anthropic/Gemini/Ollama scalar args sentinel");

        // ---- Mode gates normalize provider tool names ----
        check(AgentModePolicy.RequiresConfirmation(AgentMode.Plan,
                  "functions.write_to_cell", "{}") &&
              AgentModePolicy.RequiresConfirmation(AgentMode.Plan,
                  "writeToCell", "{}") &&
              AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
                  "executeOfficeCapability",
                  "{\"capability\":\"worksheet.delete\"}") &&
              AgentModePolicy.IsWriteBlocked(AgentMode.Ask,
                  "functions.build_database"),
            "net1807: Plan/Full/Ask gates see through name wrappers");
        // ---- Endpoint secrets never persist, even in malformed URLs ----
        string[] leaky =
        {
            "ftp://user:CANARY@host.example/v1",
            "//user:CANARY@host.example/v1?key=CANARY",
            "host.example/v1?api_key=CANARY",
            "https://ho st.example/v1?key=CANARY#CANARY",
            "user:CANARY@host.example/v1"
        };
        bool strippedAll = true;
        foreach (string url in leaky)
        {
            var settings = OmnixSettings.CreateDefaults();
            settings.CustomProvider = new CustomProviderConfig
                { BaseUrl = url };
            settings.ClampLimits();
            strippedAll &= settings.CustomProvider.BaseUrl != null &&
                settings.CustomProvider.BaseUrl.IndexOf("CANARY",
                    StringComparison.Ordinal) < 0;
        }
        var cleanSettings = OmnixSettings.CreateDefaults();
        cleanSettings.CustomProvider = new CustomProviderConfig
            { BaseUrl = "http://localhost:11434/v1" };
        cleanSettings.ClampLimits();
        check(strippedAll &&
              cleanSettings.CustomProvider.BaseUrl ==
                  "http://localhost:11434/v1",
            "net1807: malformed endpoint secrets stripped, clean kept");

        // ---- Diagnostics journal never carries raw model/key text ----
        string diagnostics = Source("src", "OMNIX.Core", "AiGateway",
            "ProviderDiagnostics.cs");
        check(diagnostics.Contains(
                  "SafeMonitorToken(selectedModel)") &&
              diagnostics.Contains("SafeMonitorToken(model)") &&
              diagnostics.Contains(
                  "LogRedactor.RegisterKnownSecret(credentials.ApiKey)") &&
              !diagnostics.Contains("\"; model=\" + model"),
            "net1807: diagnostics journal tokenizes model, registers key");

        // ---- Body retry_after_ms honored on HTTP-error path ----
        check(ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"retry_after_ms\":60000}") == 60 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"retryAfterMs\":1500}") == 2 &&
              // Max-hint contract (net0437d27, later): the longer
              // explicit wait binds, seconds field does not shadow ms.
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"retry_after\":7,\"retry_after_ms\":60000}") == 60 &&
              ProviderProtocol.ImmediateCooldownSeconds(
                  "category=rate_limit_or_quota; retry_after_seconds=" +
                  ProviderProtocol.BodyRetryAfterSeconds(
                      "{\"retry_after_ms\":120000}").Value) == 120,
            "net1807: body retry_after_ms feeds delay/cooldown decisions");

        // ---- Catalog 429: probe selected only, others Unknown ----
        int probes = 0;
        var catalogRun = ModelTestPipeline.RunAsync(
            new[] { "sel", "other" }, "sel",
            ct => Task.FromResult(new ConnectionTestResult
            {
                State = ConnectionTestState.RateLimited,
                HttpStatus = 429,
                Summary = "catalog limited"
            }),
            (model, ct) =>
            {
                Interlocked.Increment(ref probes);
                return Task.FromResult(new ModelVerificationResult
                {
                    ModelId = model,
                    State = ModelVerificationState.Working
                });
            },
            null, null, 2, TimeSpan.FromSeconds(5),
            CancellationToken.None).GetAwaiter().GetResult();
        check(probes == 1 &&
              catalogRun.Results.Single(r => r.ModelId == "sel").State ==
                  ModelVerificationState.Working &&
              catalogRun.Results.Single(r => r.ModelId == "other").State ==
                  ModelVerificationState.Unknown &&
              !catalogRun.Connection.BlocksModelProbes,
            "net1807: catalog 429 probes selected only, rest Unknown");

        check(!AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
                  "write_to_cell", "{\"cell\":\"A1\"}") &&
              !AgentModePolicy.RequiresConfirmation(AgentMode.Plan,
                  "read_document", "{}"),
            "net1807: routine Full write and Plan read stay unconfirmed");
    }
}
