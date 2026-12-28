using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;

// Provider/agent/settings particle hunt (net0137, 2026-12-24 01:37):
// AiGateway terminal paths, visible retry + per-attempt clock,
// diagnostics generic failures, local-probe single request, catalog
// cursor pagination + HTML sniff, vision marker boundaries, cached-row
// retention warnings, health/evidence identity. Mocked shapes only;
// no live provider, no real keys.
public static class BughuntNet0137Tests
{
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
        // ---- Visible retry + per-attempt clock ----
        {
            string resilience = Source("src", "OMNIX.Core", "AiGateway",
                "Resilience.cs");
            check(resilience.Contains(
                      "Action<int, OmnixException, int> onRetry") &&
                  resilience.Contains("onRetry(retryCount + 1, ex, delayMs)") &&
                  resilience.IndexOf("onRetry(retryCount + 1",
                      StringComparison.Ordinal) <
                  resilience.IndexOf("await Task.Delay(delayMs",
                      StringComparison.Ordinal),
                "net0137: retry callback fires before backoff resend");
            var progress = new StreamProgress();
            progress.Observe("");
            long firstAttempt = progress.AttemptStartTicks;
            Thread.Sleep(15);
            progress.BeginAttempt();
            check(progress.AttemptStartTicks > firstAttempt &&
                  progress.LastChunkTicks >= progress.AttemptStartTicks &&
                  !progress.SawChunk && progress.AllowRetry,
                "net0137: BeginAttempt restarts first-token clock");
            progress.Observe(null);
            progress.BeginAttempt();
            check(progress.SawChunk && !progress.AllowRetry,
                "net0137: BeginAttempt never erases chunk evidence");
        }

        // ---- HTML content-type / body sniff ----
        {
            check(ProviderProtocol.IsHtmlContentType(
                      "text/html; charset=utf-8") &&
                  ProviderProtocol.IsHtmlContentType(
                      " application/xhtml+xml ; charset=utf-8") &&
                  !ProviderProtocol.IsHtmlContentType(
                      "application/json; charset=utf-8"),
                "net0137: html content-type tolerates parameters");
            check(ProviderProtocol.LooksLikeHtmlBody(
                      "  <!DOCTYPE html><html>login") &&
                  ProviderProtocol.LooksLikeHtmlBody(
                      "\uFEFF<html lang=\"en\">") &&
                  !ProviderProtocol.LooksLikeHtmlBody(
                      "{\"data\":[]}") &&
                  !ProviderProtocol.LooksLikeHtmlBody(
                      "data: {\"choices\":[]}") &&
                  !ProviderProtocol.LooksLikeHtmlBody("<htmlx>"),
                "net0137: html body sniff, json/SSE never misfires");
        }

        // ---- Vision marker boundaries ----
        {
            string contracts = Source("src", "OMNIX.Core", "AiGateway",
                "ProviderContracts.cs");
            check(contracts.Contains("public static bool HasMarker") &&
                  contracts.Contains("!char.IsLetter(m[hit - 1])") &&
                  contracts.Contains("!char.IsLetterOrDigit(m[end])"),
                "net0137: vision markers are token-boundary matched");
            check(contracts.Contains("unavailableRetryAfter") &&
                  contracts.Contains("CS0136"),
                "net0137: switch-scope retry-after rename (was CS0136)");
            string ollama = Source("src", "OMNIX.Core", "AiGateway",
                "Adapters", "OllamaAdapter.cs");
            check(!ollama.Contains("\"granite3.1-moe\"") &&
                  ollama.Contains("HasMarker") &&
                  ollama.Contains("gemma3n"),
                "net0137: ollama text MoE no longer claims vision");
            foreach (string adapter in new[]
                     { "GroqAdapter.cs", "LmStudioAdapter.cs",
                       "MistralAdapter.cs" })
            {
                string text = Source("src", "OMNIX.Core", "AiGateway",
                    "Adapters", adapter);
                check(text.Contains("VisionCapability.HasMarker") &&
                      !text.Contains("m.Contains(\"vision\")") &&
                      !text.Contains("m.Contains(\"vl\")"),
                    "net0137: " + adapter + " uses boundary markers");
            }
        }

        // ---- Catalog cursor pagination + HTML ----
        {
            string client = Source("src", "OMNIX.Core", "AiGateway",
                "Http", "OpenAiCompatibleClient.cs");
            check(client.Contains(
                      "SafeBool(root[\"has_more\"]) != true") &&
                  !client.Contains("!_anthropic ||") &&
                  client.Contains("after_id="),
                "net0137: openai-compatible has_more cursor followed");
            check(client.Contains("LooksLikeHtmlBody(json)") &&
                  client.Contains("LooksLikeHtmlBody(full)") &&
                  client.Contains("IsHtmlContentType(catalogMediaType)"),
                "net0137: html catalog/chat bodies named honestly");
            check(client.Contains("partial catalog") &&
                  client.Contains("if (list.Count > 0) return list;") &&
                  client.Contains("cursors.Add(next)"),
                "net0137: catalog partial-on-deadline + token cycle guard");
            string gemini = Source("src", "OMNIX.Core", "AiGateway",
                "Adapters", "GeminiAdapter.cs");
            check(gemini.Contains("seenTokens.Add(nextToken)") &&
                  gemini.Contains("if (list.Count > 0) return list;"),
                "net0137: gemini catalog cycle guard + partial return");
        }

        // ---- Pipeline: generic connection fault, row retention ----
        {
            var run = ModelTestPipeline.RunAsync(
                new[] { "a", "b" }, "a",
                ct => { throw new InvalidOperationException("boom"); },
                (model, ct) => Task.FromResult(
                    new ModelVerificationResult
                    {
                        ModelId = model,
                        State = ModelVerificationState.Working,
                        ToolCallingVerified = true
                    }),
                null, null, 2, TimeSpan.FromSeconds(5),
                CancellationToken.None)
                .GetAwaiter().GetResult();
            check(run.Results.Count == 2 &&
                  run.Results.All(r =>
                      r.State == ModelVerificationState.Failed &&
                      r.ErrorCategory == "CORE_ERROR") &&
                  run.Connection.Summary.Contains(
                      "InvalidOperationException") &&
                  !run.Connection.Summary.Contains("boom"),
                "net0137: generic connection fault yields rows, type only");

            Func<string, ModelVerificationResult> cached = model =>
                new ModelVerificationResult
                {
                    ModelId = model,
                    State = ModelVerificationState.Working,
                    ToolCallingVerified = true,
                    Summary = "Working earlier."
                };
            var retained = ModelTestPipeline.RunAsync(
                new[] { "a", "b" }, "a",
                ct => Task.FromResult(new ConnectionTestResult
                {
                    State = ConnectionTestState.RateLimited,
                    ErrorCategory = "PROVIDER_ERROR",
                    Summary = "Rate limited."
                }),
                (model, ct) => Task.FromResult(
                    new ModelVerificationResult { ModelId = model }),
                null, null, 2, TimeSpan.FromSeconds(5),
                CancellationToken.None, cached)
                .GetAwaiter().GetResult();
            check(retained.Results.All(r => r.Working && r.FromCache &&
                      r.Summary.Contains("not re-verified")) &&
                  retained.CachedCount == 2,
                "net0137: rate-limited connection retains cached rows + warning");

            var overwritten = ModelTestPipeline.RunAsync(
                new[] { "a", "b" }, "a",
                ct => Task.FromResult(new ConnectionTestResult
                {
                    State = ConnectionTestState.AuthenticationFailed,
                    ErrorCategory = "AUTH_ERROR",
                    Summary = "Key rejected."
                }),
                (model, ct) => Task.FromResult(
                    new ModelVerificationResult { ModelId = model }),
                null, null, 2, TimeSpan.FromSeconds(5),
                CancellationToken.None, cached)
                .GetAwaiter().GetResult();
            check(overwritten.Results.All(r =>
                      r.State == ModelVerificationState.AccessDenied &&
                      !r.FromCache),
                "net0137: auth failure still invalidates cached rows");

            var freshTransient = ModelTestPipeline.RunAsync(
                new[] { "a", "b" }, "a",
                ct => Task.FromResult(new ConnectionTestResult
                {
                    State = ConnectionTestState.Connected,
                    DiscoveredModels = new List<string> { "a", "b" }
                }),
                (model, ct) => Task.FromResult(
                    new ModelVerificationResult
                    {
                        ModelId = model,
                        State = ModelVerificationState.RateLimited,
                        Summary = "429"
                    }),
                null, null, 2, TimeSpan.FromSeconds(5),
                CancellationToken.None, cached)
                .GetAwaiter().GetResult();
            var cachedRow = freshTransient.Results
                .First(r => r.ModelId == "b");
            check(cachedRow.Working && cachedRow.FromCache &&
                  cachedRow.Summary.Contains("not re-verified"),
                "net0137: fresh 429 warns beside retained cached row");
        }

        // ---- Diagnostics: generic probe, detect deadline ----
        {
            string diag = Source("src", "OMNIX.Core", "AiGateway",
                "ProviderDiagnostics.cs");
            check(diag.Contains("provider probe crashed") &&
                  diag.Contains("ex.GetType().Name") &&
                  diag.Contains("DetectTimeout") &&
                  diag.Contains("FromSeconds(24)") &&
                  diag.Contains("TestConnectionTimeout") &&
                  diag.Contains("FromSeconds(60)") &&
                  diag.Contains("Model discovery timed out after"),
                "net0137: generic probe row + detect 24s/test 60s bounds");
            check(diag.Contains("\"detect_models\",\n                    \"exception\"") ||
                  diag.Contains("detect_models") &&
                  diag.Contains("test_models") &&
                  diag.Contains("model_probe"),
                "net0137: diagnostics terminal exception particles");
        }

        // ---- Local probe: one request, particles ----
        {
            string privacy = Source("src", "OMNIX.Core", "AiGateway",
                "PrivacyGate.cs");
            check(privacy.Contains("\"local_probe\"") &&
                  // Union probe: ONE ListModelsAsync on a fresh
                  // adapter serves hint + availability (registry
                  // RefreshLocalModelHintAsync would Configure the
                  // possibly-pinned registry adapter).
                  privacy.Contains("p.ListModelsAsync(cts.Token)") &&
                  privacy.Contains("SetLocalModelHint(p.Info.Id, null)") &&
                  !privacy.Contains(".TestConnectionAsync("),
                "net0137: local probe single request + journal particle");
            string registry = Source("src", "OMNIX.Core", "AiGateway",
                "ProviderRegistry.cs");
            check(registry.Contains(
                      "Task<IReadOnlyList<string>> RefreshLocalModelHintAsync") &&
                  registry.Contains("_localModelHints[id] = null"),
                "net0137: hint refresh returns models, clears stale hint");
        }

        // ---- Health identity + evidence substitution ----
        {
            string health = Source("src", "OMNIX.Core", "AiGateway",
                "ProviderHealth.cs");
            check(health.Contains("uri.Scheme.ToLowerInvariant()") &&
                  health.Contains("StableTag(path)") &&
                  health.Contains("_states.Count >= 512"),
                "net0137: health key splits scheme/path (hashed), map bounded");
            string evidence = Source("src", "OMNIX.Core", "AiGateway",
                "ModelCapabilityEvidence.cs");
            check(evidence.Contains("result.ActualModelId") &&
                  evidence.Contains("oldestKey") &&
                  !evidence.Contains("Entries.Clear()"),
                "net0137: substituted verdict unrecorded, evict oldest not all");
        }

        // ---- Gateway terminal paths (source particles) ----
        {
            string gateway = Source("src", "OMNIX.Core", "AiGateway",
                "AiGateway.cs");
            check(gateway.Contains("ChatAsyncCore") &&
                  gateway.Contains("RequestTerminalState") &&
                  gateway.Contains("terminal.Begun && !terminal.Terminal") &&
                  gateway.Contains("MarkRequestBegun()"),
                "net0137: unguarded throw after BeginRequest abandons once");
            check(gateway.Contains("\"ask_blocked_write\", 0, 0, true") &&
                  gateway.Contains("\"tightened_to_ask\"") &&
                  gateway.Contains("\"raw_tool_xml_unparsed\""),
                "net0137: ask/tightened/raw-xml returns carry terminals");
            check(gateway.Contains("\"no_valid_answer\", null") &&
                  gateway.Contains("\"provider_retry\"") &&
                  gateway.Contains("progress.BeginAttempt()") &&
                  gateway.Contains("firstTokenDeadline()"),
                "net0137: circuit/retry particles + per-attempt clock wired");
            check(gateway.Contains("\"cancelled_late_result\"") &&
                  gateway.Contains("sync") &&
                  gateway.Contains("cannot be interrupted"),
                "net0137: rescue/tool late results after Stop recorded, not continued");
        }
    }
}

// ---- Lane-side counterpart (post-freeze net lane, same cycle name,
// different checks): kept whole as BughuntNet0137LaneTests so neither side's
// checks are lost in the merge. ----

// Provider/mode/settings bug-hunt lane (2026-12-25 01:37). Mocked shapes
// only; no live provider calls, no real keys.
public static class BughuntNet0137LaneTests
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

    private static string Feed(CumulativeDeltaMerger merger, params string[] deltas)
    {
        string text = "";
        foreach (string delta in deltas) text += merger.Append(delta);
        // Stream end: held ambiguous short repeat flushes as content
        // (net0237); every production caller flushes the same way.
        text += merger.Flush();
        return text;
    }

    public static void Run(Action<bool, string> check)
    {
        // ---- Cumulative-delta gateways (text) ----
        // Some OpenAI-compatible gateways resend the whole answer so far
        // in every chunk instead of a delta; appending duplicated it.
        check(Feed(new CumulativeDeltaMerger(),
                  "Hel", "Hello", "Hello wor", "Hello world") ==
              "Hello world",
            "net0137 cumulative text chunks merge to the final answer once");
        check(Feed(new CumulativeDeltaMerger(),
                  "Hello world", "Hello world", "Hello world!") ==
              "Hello world!",
            "net0137 cumulative retransmit of the whole text adds nothing");
        // Ordinary delta streams stay byte-identical, including a
        // legitimately repeated short delta.
        check(Feed(new CumulativeDeltaMerger(), "Hel", "lo ", "wor", "ld") ==
                  "Hello world" &&
              Feed(new CumulativeDeltaMerger(), "ha", "ha", "ha") == "hahaha" &&
              Feed(new CumulativeDeltaMerger(), "ab", "cd", "ab") == "abcdab",
            "net0137 ordinary deltas and short repeats are unchanged");

        // ---- Cumulative tool-argument fragments ----
        // JSON argument fragments that restart from the accumulated
        // prefix are cumulative resends; appending corrupted the JSON.
        check(ProviderProtocol.CumulativeSuffix(
                  "{\"tool\":\"read\"", "{\"tool\":\"read\",\"args\":{}}") ==
                  ",\"args\":{}}" &&
              ProviderProtocol.CumulativeSuffix("{\"a\":1}", "{\"a\":1}") == "" &&
              ProviderProtocol.CumulativeSuffix("{\"a\":", "1}") == null &&
              ProviderProtocol.CumulativeSuffix("", "{\"a\":1}") == null,
            "net0137 cumulative tool-argument suffix detection");
        string client = Source("src", "OMNIX.Core", "AiGateway", "Http",
            "OpenAiCompatibleClient.cs");
        check(client.IndexOf("acc.Arguments.ToString(), fragment",
                  StringComparison.Ordinal) >= 0 &&
              client.IndexOf("new CumulativeDeltaMerger()",
                  StringComparison.Ordinal) >= 0,
            "net0137 client routes text and tool args through cumulative merge");

        // ---- Gemini/Ollama tool-call dedupe scope ----
        // Dedupe exists for a terminal chunk repeating an earlier call;
        // it must not swallow a second identical call delivered in the
        // SAME chunk (parallel calls), and the custom-Gemini client path
        // must dedupe cross-chunk repeats like the dedicated adapter.
        string gemini = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "GeminiAdapter.cs");
        string ollama = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "OllamaAdapter.cs");
        check(gemini.IndexOf("ToolCallChunkDeduper", StringComparison.Ordinal) >= 0 &&
              ollama.IndexOf("ToolCallChunkDeduper", StringComparison.Ordinal) >= 0,
            "net0137 gemini/ollama dedupe only against previous chunk");
        check(client.IndexOf("geminiCallDeduper",
                  StringComparison.Ordinal) >= 0,
            "net0137 custom-gemini stream dedupes repeated function calls");

        // ---- Output-cap clamp parity ----
        // The shared client clamps MaxOutputTokens to 65536; the Gemini
        // and Ollama adapters sent any caller value unclamped.
check(gemini.IndexOf("Math.Min(request.MaxOutputTokens, 65536)",
                  StringComparison.Ordinal) >= 0,
            "net0137 gemini maxOutputTokens clamped to 65536");
        check(ollama.IndexOf("Math.Min(request.MaxOutputTokens, 65536)",
                  StringComparison.Ordinal) >= 0,
            "net0137 ollama num_predict clamped to 65536");
    }
}
