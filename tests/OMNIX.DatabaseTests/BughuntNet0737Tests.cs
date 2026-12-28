using System.Reflection;
using System.Text;
using OMNIX.Core.Logging;
using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;

// Provider/agent/settings particle hunt (net0737, 2026-12-24 07:37):
// backlog -- Anthropic tool-arg duplication (full input in
// content_block_start repeated as input_json_delta), global
// UserWaitClock across panes, max_completion_tokens learned name
// forgotten for Custom/AgentRouter (fresh client per send).
// Mocked shapes only; no live provider.
public static class BughuntNet0737Tests
{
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

    public static void Run(Action<bool, string> check)
    {
        // 1. Anthropic duplication: proxy puts the full input in
        //    content_block_start AND repeats it as deltas. The old
        //    append-both produced {"a":1}{"a":1} (malformed).
        {
            var input = new ProviderProtocol.AnthropicToolInput();
            input.SeedFromBlockStart(JObject.Parse("{\"a\":1}"));
            input.AppendDelta("{\"a\":");
            input.AppendDelta("1}");
            check(input.Result == "{\"a\":1}",
                "net0737: anthropic seed+deltas repeat is not duplicated");
        }
        // Spec shape: empty placeholder seed, deltas build the input.
        {
            var input = new ProviderProtocol.AnthropicToolInput();
            input.SeedFromBlockStart(JObject.Parse("{}"));
            input.AppendDelta("{\"tool\":\"read\"");
            input.AppendDelta(",\"args\":{}}");
            check(input.Result == "{\"tool\":\"read\",\"args\":{}}",
                "net0737: anthropic spec placeholder + deltas");
        }
        // Proxy without deltas: the full start input is the arguments.
        {
            var input = new ProviderProtocol.AnthropicToolInput();
            input.SeedFromBlockStart(JObject.Parse("{\"x\":true}"));
            check(input.Result == "{\"x\":true}",
                "net0737: anthropic seed-only input kept");
            input.AppendDelta("  ");
            check(input.Result == "{\"x\":true}",
                "net0737: whitespace-only delta does not drop seed");
        }
        // String-form seed (weak proxy) and late/duplicate seeds.
        {
            var input = new ProviderProtocol.AnthropicToolInput();
            input.SeedFromBlockStart(new JValue(" {\"s\":2} "));
            check(input.Result == "{\"s\":2}",
                "net0737: anthropic string-form seed kept");
            var late = new ProviderProtocol.AnthropicToolInput();
            late.AppendDelta("{\"d\":3}");
            late.SeedFromBlockStart(JObject.Parse("{\"other\":9}"));
            check(late.Result == "{\"d\":3}",
                "net0737: seed after deltas ignored");
            var twice = new ProviderProtocol.AnthropicToolInput();
            twice.SeedFromBlockStart(JObject.Parse("{\"first\":1}"));
            twice.SeedFromBlockStart(JObject.Parse("{\"second\":2}"));
            check(twice.Result == "{\"first\":1}",
                "net0737: repeated block-start seed ignored");
        }

        // 2. Learned cap name survives fresh clients (Custom /
        //    AgentRouter build one per send), keyed endpoint+model:
        //    no leak to another model or a case-different tenant path.
        {
            string url = "https://Example.test/TenantA/v1/";
            check(!ProviderProtocol.UseMaxCompletionTokens(url, "net0737-model"),
                "net0737: cap name defaults to max_tokens");
            ProviderProtocol.LearnMaxCompletionTokens(url, "net0737-model", true);
            check(ProviderProtocol.UseMaxCompletionTokens(
                    "https://example.test/TenantA/v1", "net0737-model"),
                "net0737: learned cap name remembered across clients");
            check(!ProviderProtocol.UseMaxCompletionTokens(url, "other-model"),
                "net0737: learned cap name does not leak to other model");
            check(!ProviderProtocol.UseMaxCompletionTokens(
                    "https://example.test/tenanta/v1", "net0737-model"),
                "net0737: learned cap name is path-case sensitive");
            ProviderProtocol.LearnMaxCompletionTokens(url, "net0737-model", false);
            check(!ProviderProtocol.UseMaxCompletionTokens(url, "net0737-model"),
                "net0737: cap name toggles back when rejected");
            ProviderProtocol.LearnMaxCompletionTokens(url, "  ", true);
            check(!ProviderProtocol.UseMaxCompletionTokens(url, ""),
                "net0737: blank model learns nothing");
        }

        // 3. UserWaitClock is per-request: pane A's dialog must not
        //    stretch pane B's task cap; nested measures count once.
        {
            TimeSpan aTotal = TimeSpan.Zero, bTotal = TimeSpan.Zero;
            var paneA = Task.Run(() =>
            {
                using (var wait = UserWaitClock.BeginRequest())
                {
                    using (UserWaitClock.Measure()) Thread.Sleep(80);
                    aTotal = wait.Total;
                }
            });
            var paneB = Task.Run(() =>
            {
                using (var wait = UserWaitClock.BeginRequest())
                {
                    Thread.Sleep(120);
                    bTotal = wait.Total;
                }
            });
            Task.WaitAll(paneA, paneB);
            check(aTotal >= TimeSpan.FromMilliseconds(60),
                "net0737: own dialog wait attributed to its request");
            check(bTotal == TimeSpan.Zero,
                "net0737: other pane wait does not stretch this request");

            using (var wait = UserWaitClock.BeginRequest())
            {
                var wall = Stopwatch.StartNew();
                using (UserWaitClock.Measure())
                {
                    Thread.Sleep(30);
                    using (UserWaitClock.Measure()) Thread.Sleep(30);
                }
                wall.Stop();
                check(wait.Total >= TimeSpan.FromMilliseconds(50) &&
                      wait.Total <= wall.Elapsed +
                          TimeSpan.FromMilliseconds(15),
                    "net0737: nested measure counted once (" +
                    (int)wait.Total.TotalMilliseconds + "ms)");
            }

            var disposed = UserWaitClock.BeginRequest();
            disposed.Dispose();
            using (UserWaitClock.Measure()) Thread.Sleep(20);
            check(disposed.Total == TimeSpan.Zero,
                "net0737: wait after request ends not attributed to it");
        }

        // 4. Wiring: client/gateway actually use the fixed paths
        //    (client and gateway are not compiled into this host).
        {
            string client = ReadSource("src", "OMNIX.Core", "AiGateway",
                "Http", "OpenAiCompatibleClient.cs");
            check(client.Contains("AnthropicInput.SeedFromBlockStart") &&
                  client.Contains("AnthropicInput.AppendDelta") &&
                  !client.Contains("AppendToolArguments(acc, input"),
                "net0737: client arbitrates anthropic seed vs deltas");
            check(client.Contains("LearnMaxCompletionTokens") &&
                  client.Contains("UseMaxCompletionTokens") &&
                  !client.Contains("_useMaxCompletionTokens"),
                "net0737: client uses shared learned cap name");
            check(client.Contains(
                    "NativeToolArgumentsJson(part[\"input\"])"),
                "net0737: non-streaming anthropic string input not re-quoted");
            string gateway = ReadSource("src", "OMNIX.Core", "AiGateway",
                "AiGateway.cs");
            check(gateway.Contains("UserWaitClock.BeginRequest()") &&
                  !gateway.Contains("UserWaitClock.Total -"),
                "net0737: gateway subtracts only its own user wait");
            check(gateway.Contains("planRequiredTurns = 0;"),
                "net0737: plan-required budget refills on verified progress");
        }
        // 5. Fresh particles (parallel hunter, verified in code):
        //    overlay loosening another host's Ask, speed-preset
        //    remap on every save, untrimmed provider ids, model-test
        //    Truncated dropped on early exits, health-map bound,
        //    retry caps consuming the rate-limit refill retry.
        {
            // Snapshot Edit(2), live Plan(0), merged Ask(1) from
            // another host: overlay must not loosen Ask to Plan.
            var merged = JObject.Parse("{\"AgentMode\":1}");
            SettingsMerge.ApplyLiveSafetyOverlay(
                JObject.Parse("{\"AgentMode\":2}"),
                JObject.Parse("{\"AgentMode\":0}"), merged);
            check((int)merged["AgentMode"] == 1,
                "net0737: overlay does not loosen merged Ask to Plan");
            var mergedEdit = JObject.Parse("{\"AgentMode\":2}");
            SettingsMerge.ApplyLiveSafetyOverlay(
                JObject.Parse("{\"AgentMode\":2}"),
                JObject.Parse("{\"AgentMode\":0}"), mergedEdit);
            check((int)mergedEdit["AgentMode"] == 0,
                "net0737: overlay still writes live Plan tightening");
        }
        {
            var current = OmnixSettings.CreateDefaults();
            current.SchemaVersion = 6;
            current.ExecutionStepDelayMs = 300;
            current.ClampLimits();
            check(current.ExecutionStepDelayMs == 300,
                "net0737: slider delay 300 survives save clamp");
            current.ExecutionStepDelayMs = 800;
            current.ClampLimits();
            check(current.ExecutionStepDelayMs == 800,
                "net0737: teaching floor 800 survives save clamp");
            var legacy = OmnixSettings.CreateDefaults();
            legacy.ExecutionStepDelayMs = 1500;
            check(legacy.MigrateLegacySpeedPreset() &&
                  legacy.ExecutionStepDelayMs == 700,
                "net0737: legacy preset remaps once in migration");
        }
        {
            var s = OmnixSettings.CreateDefaults();
            s.SelectedProviderId = " groq ";
            s.PendingProviderId = " kilo ";
            s.PreferredLocalProviderId = " ollama ";
            s.ClampLimits();
            check(s.SelectedProviderId == "groq" &&
                  s.PendingProviderId == "kilo" &&
                  s.PreferredLocalProviderId == "ollama",
                "net0737: provider ids trimmed on clamp");
            string manager = ReadSource("src", "OMNIX.Core",
                "Settings", "SettingsManager.cs");
            check(manager.Contains("TryGetValue(providerId.Trim()"),
                "net0737: GetApiKey trims lookup id like SetApiKey");
        }
        {
            var detected = Enumerable.Range(0, 101)
                .Select(i => "model-" + i).ToList();
            var run = ModelTestPipeline.RunAsync(
                detected, "model-0",
                token => { throw new InvalidOperationException("boom"); },
                (model, token) => Task.FromResult(
                    new ModelVerificationResult { ModelId = model }),
                null, null, 1, TimeSpan.FromSeconds(5),
                CancellationToken.None).GetAwaiter().GetResult();
            check(run.Results.Count == 100 && run.Truncated &&
                  run.DetectedCount == 101,
                "net0737: connection-fault exit keeps Truncated flag");
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                var stopped = ModelTestPipeline.RunAsync(
                    detected, "model-0",
                    token => Task.FromResult(new ConnectionTestResult
                    {
                        State = ConnectionTestState.Connected
                    }),
                    (model, token) => Task.FromResult(
                        new ModelVerificationResult { ModelId = model }),
                    null, null, 1, TimeSpan.FromSeconds(5),
                    cts.Token).GetAwaiter().GetResult();
                check(stopped.Cancelled && stopped.Truncated &&
                      stopped.DetectedCount == 101,
                    "net0737: stopped exit keeps Truncated flag");
            }
        }
        {
            string health = ReadSource("src", "OMNIX.Core",
                "AiGateway", "ProviderHealth.cs");
            check(health.Contains("soonestKey") &&
                  health.Contains("evictKey = soonestKey"),
                "net0737: health map evicts soonest circuit at bound");
            string resilience = ReadSource("src", "OMNIX.Core",
                "AiGateway", "Resilience.cs");
            check(resilience.Contains("otherRetries >= 2") &&
                  resilience.Contains("rateLimitRetries >= 1") &&
                  !resilience.Contains("retryCount >= 2"),
                "net0737: retry caps separate, refill retry preserved");
        }

        // 6. Streaming/protocol particles (second hunter, probe-
        //    verified): malformed SSE chunk poisoning, finish-reason
        //    variants, pretty-JSON Retry-After, string numbers,
        //    embedded string error, pre-send veto starvation,
        //    asctime Retry-After, reasoning/refusal extraction, BOM.
        {
            var events = SseLineReader.ReadDataLines(
                new System.IO.MemoryStream(System.Text.Encoding.UTF8
                    .GetBytes("data: {\"a\": }\n" +
                              "data: {\"b\":1}\n" +
                              "data: [DONE]\n")),
                CancellationToken.None).ToList();
            check(events.Count == 3 && events[2] == "[DONE]",
                "net0737: malformed SSE chunk does not poison stream");
            check(ProviderProtocol.NormalizeFinishReason("in_progress") == null &&
                  ProviderProtocol.NormalizeFinishReason("pending") == null,
                "net0737: non-terminal finish markers are not terminal");
            check(ProviderProtocol.NormalizeFinishReason("content-filter") ==
                      ProviderProtocol.FinishContentFilter &&
                  ProviderProtocol.NormalizeFinishReason("max tokens") ==
                      ProviderProtocol.FinishLength &&
                  ProviderProtocol.NormalizeFinishReason("tool-calls") ==
                      ProviderProtocol.FinishToolCalls,
                "net0737: finish-reason separator variants normalize");
            check(ProviderProtocol.BodyRetryAfterSeconds(
                      "{\"error\":{\"retry_after\":\n5}}") == 5 &&
                  ProviderProtocol.BodyRetryAfterSeconds(
                      "{\"retryDelay\":\n\"30s\"}") == 30,
                "net0737: pretty-printed Retry-After body parsed");
            check(ProviderProtocol.SafeInt(new JValue("1")) == 1 &&
                  ProviderProtocol.SafeInt(new JValue(" 42 ")) == 42 &&
                  ProviderProtocol.SafeInt(new JValue("1.5")) == null,
                "net0737: string-typed integers parsed, fractional rejected");
            int? prompt, completion;
            ProviderProtocol.ExtractUsage(JObject.Parse(
                "{\"usage\":{\"prompt_tokens\":\"100\"," +
                "\"completion_tokens\":\"7\"}}"),
                out prompt, out completion);
            check(prompt == 100 && completion == 7,
                "net0737: string usage counts extracted");
            check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                      "{\"error\":\"429 rate limit exceeded\"}")) == 429,
                "net0737: embedded string error carries its status");
            check(!ProviderProtocol.HasEmbeddedError(JObject.Parse(
                      "{\"error\":{\"code\":200,\"message\":\"ok\"}}")),
                "net0737: code-200 error envelope is success");
            var inners = new List<Exception>
            {
                new System.Net.WebException("receive",
                    System.Net.WebExceptionStatus.ReceiveFailure)
            };
            for (int i = 0; i < 70; i++)
                inners.Add(new System.Net.WebException("dns",
                    System.Net.WebExceptionStatus.NameResolutionFailure));
            check(!ProviderProtocol.IsPreSendTransportFailure(
                      new AggregateException(inners)),
                "net0737: post-send veto not budget-starved");
            var now = new DateTimeOffset(2026, 10, 21, 7, 27, 0,
                TimeSpan.Zero);
            check(ProviderProtocol.ParseRetryAfterHeader(
                      "Wed Oct 21 07:28:00 2026", now) == 60 &&
                  ProviderProtocol.ParseRetryAfterHeader("+5", now) == 5,
                "net0737: asctime and +delta Retry-After parsed");
            check(ProviderProtocol.ExtractReasoningText(JObject.Parse(
                      "{\"reasoning_details\":[{\"type\":" +
                      "\"reasoning.summary\",\"summary\":\"sum\"}]}"))
                      == "sum",
                "net0737: reasoning summary extracted");
            check(ProviderProtocol.ExtractOpenAiContent(JArray.Parse(
                      "[{\"type\":\"refusal\",\"refusal\":\"no\"}]"))
                      == "no",
                "net0737: refusal part text extracted");
            check(ProviderProtocol.ParseObjectBounded(
                      " \uFEFF{\"a\":1}")["a"] != null,
                "net0737: BOM after whitespace parses");
            string client = ReadSource("src", "OMNIX.Core", "AiGateway",
                "Http", "OpenAiCompatibleClient.cs");
            check(client.Contains("argsToken.Type == JTokenType.Object") &&
                  client.Contains("candidate.Index.Value == index.Value") &&
                  client.Contains("NativeToolArgumentsJson(root[\"args\"])") &&
                  client.Contains("ex is JsonException"),
                "net0737: client scalar/id-reuse/args-null/json-error guards");
        }

    }
}

// ---- Lane-side counterpart (post-freeze net lane, same cycle name,
// different checks): kept whole as BughuntNet0737LaneTests so neither side's
// checks are lost in the merge. ----

// Provider/mode/settings bug-hunt lane (2026-12-25 07:37), from the
// 07:07 backlog. Source-asserts are labelled where the client/adapter
// assembly is not compiled into this test project.
public static class BughuntNet0737LaneTests
{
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
            if (protectedBytes == null || protectedBytes.Length == 0 ||
                protectedBytes[0] != 0xA5)
                throw new InvalidDataException("bad blob");
            var result = new byte[protectedBytes.Length - 1];
            for (int i = 0; i < result.Length; i++)
                result[i] = (byte)(protectedBytes[i + 1] ^ 0x5A);
            return result;
        }
    }

    private static string Source(params string[] parts)
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
            dir = dir.Parent;
        string path = dir != null ? dir.FullName : Directory.GetCurrentDirectory();
        foreach (string part in parts) path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    private static List<string> Sse(string text)
    {
        var lines = new List<string>();
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(text)))
            foreach (string line in SseLineReader.ReadDataLines(
                         ms, CancellationToken.None))
                lines.Add(line);
        return lines;
    }

    public static void Run(Action<bool, string> check)
    {
        // event: error frame whose data has no error/type/code key:
        // the event name was discarded, so {"message":...} read as a
        // payload-less chunk and truncated text passed as complete.
        var errLines = Sse(
            "data: {\"choices\":[{\"delta\":{\"content\":\"part\"}}]}\n\n" +
            "event: error\ndata: {\"message\":\"overloaded now\"}\n\n");
        var tracker = new ProviderStreamTracker();
        JObject chunk;
        ProviderStreamEvent last = ProviderStreamEvent.Chunk;
        foreach (string line in errLines) last = tracker.Observe(line, out chunk);
        check(errLines.Count == 2 && last == ProviderStreamEvent.Error,
            "net0737 event:error without error key is an error");
        var plainLines = Sse("event: error\ndata: overloaded plain\n\n");
        var tracker2 = new ProviderStreamTracker();
        check(plainLines.Count == 1 &&
              tracker2.Observe(plainLines[0], out chunk) ==
                  ProviderStreamEvent.Error,
            "net0737 event:error plain-text data is an error");
        var okLines = Sse(
            "event: message\ndata: {\"choices\":[{\"delta\":{\"content\":\"hi\"},\"finish_reason\":\"stop\"}]}\n\n");
        var tracker3 = new ProviderStreamTracker();
        check(okLines.Count == 1 &&
              tracker3.Observe(okLines[0], out chunk) ==
                  ProviderStreamEvent.Terminal,
            "net0737 event:message chunk not wrapped as error");

        // Signature false positives: a gateway echoing the request
        // (tool_choice/tools/messages, max_tokens) beside an unrelated
        // error earned the native-tool / cap-flip resend, burning a
        // counted attempt and masking the real error.
        string echoed =
            "{\"error\":{\"message\":\"invalid temperature\",\"param\":\"temperature\"}," +
            "\"request\":{\"tool_choice\":\"auto\",\"max_tokens\":100," +
            "\"max_completion_tokens\":100,\"tools\":[{\"function\":{\"name\":\"x\"}}]," +
            "\"messages\":[{\"content\":\"tool name invalid function\"}]}}";
        check(!ProviderProtocol.LooksLikeNativeToolRejection(400, echoed) &&
              !ProviderProtocol.LooksLikeMaxTokensRejection(400, echoed),
            "net0737 echoed request does not fake tool/cap rejection");
        check(ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "{\"error\":{\"message\":\"tools are not supported\"}," +
                  "\"request\":{\"temperature\":9}}") &&
              ProviderProtocol.LooksLikeMaxTokensRejection(400,
                  "{\"error\":{\"message\":\"'max_tokens' is not supported, " +
                  "use 'max_completion_tokens'\"}}") &&
              ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "{\"error\":{\"message\":\"unknown parameter\",\"param\":\"tools\"}}"),
            "net0737 real tool/cap rejections still detected");

        // Tool-call identity split, both halves non-empty: index-only
        // delta (name), id-only delta (args), then index+id linking
        // them left two half-calls. Client not in this assembly:
        // source contract.
        string client = Source("src", "OMNIX.Core", "AiGateway", "Http",
            "OpenAiCompatibleClient.cs");
        check(client.Contains("MergeSplitToolCall"),
            "net0737 split index/id tool call merged (wiring)");

        // Socket silence after finish_reason (no [DONE], no
        // keepalives): only keepalive/trailer counts were bounded, so
        // a held-open silent socket stalled a complete answer into
        // the watchdog timeout. Source contract (client not here).
        check(client.Contains("postTerminalSilence"),
            "net0737 post-terminal silence grace cancels read (wiring)");

        // Empty typed base URL fell back to the SAVED endpoint while
        // keeping the typed key: clearing the URL box and pressing
        // Load Models probed the old endpoint with the new key.
        // Adapter not in this assembly: source contract.
        string adapter = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "CustomOpenAiCompatibleAdapter.cs");
        check(!adapter.Contains(
                  "if (string.IsNullOrWhiteSpace(url) && cp != null) url = cp.BaseUrl;") &&
              !adapter.Contains(
                  "if (string.IsNullOrWhiteSpace(raw) && cp != null)"),
            "net0737 empty base url never probes saved endpoint (wiring)");

        // Redaction leaks: escaped quote ended the quoted-secret
        // match early; api\u005fkey (JSON-escaped underscore) never
        // matched; bare Basic credentials, forward-slash UNC and
        // /root + ~user paths persisted verbatim.
        string redacted = LogRedactor.Redact(
            "{\"password\":\"abc\\\"defSECRET99\"} " +
            "{\"api\\u005fkey\":\"escapedkey99\"} " +
            "Basic dXNlcjpwYXNzd29yZA== " +
            "//fileserver99/share99/doc " +
            "/root/.ssh99/id ~alice99/docs");
        if (redacted.IndexOf("defSECRET99", StringComparison.Ordinal) >= 0 ||
            redacted.IndexOf("escapedkey99", StringComparison.Ordinal) >= 0 ||
            redacted.IndexOf("dXNlcjpwYXNzd29yZA", StringComparison.Ordinal) >= 0 ||
            redacted.IndexOf("fileserver99", StringComparison.Ordinal) >= 0 ||
            redacted.IndexOf(".ssh99", StringComparison.Ordinal) >= 0 ||
            redacted.IndexOf("alice99", StringComparison.Ordinal) >= 0)
            Console.WriteLine("  detail net0737 redacted=<" +
                redacted + ">");
        check(redacted.IndexOf("defSECRET99", StringComparison.Ordinal) < 0 &&
              redacted.IndexOf("escapedkey99", StringComparison.Ordinal) < 0 &&
              redacted.IndexOf("dXNlcjpwYXNzd29yZA", StringComparison.Ordinal) < 0 &&
              redacted.IndexOf("fileserver99", StringComparison.Ordinal) < 0 &&
              redacted.IndexOf(".ssh99", StringComparison.Ordinal) < 0 &&
              redacted.IndexOf("alice99", StringComparison.Ordinal) < 0,
            "net0737 escaped-quote/unicode-key/basic/unc/posix redacted");

        // %3fkey= in a base URL: Uri.Query is empty (the ? is
        // percent-encoded in the path), so the sanitizer persisted
        // the secret in plaintext settings.
        var settings = OmnixSettings.CreateDefaults();
        settings.CustomProvider = new CustomProviderConfig();
        settings.AgentRouter = new CustomProviderConfig();
        settings.CustomProvider.BaseUrl =
            "https://host.example/v1%3fkey=SECRET99";
        settings.AgentRouter.BaseUrl =
            "https://host.example/v1%23token=SECRET88";
        settings.ClampLimits();
        check(settings.CustomProvider.BaseUrl.IndexOf("SECRET99",
                  StringComparison.Ordinal) < 0 &&
              settings.AgentRouter.BaseUrl.IndexOf("SECRET88",
                  StringComparison.Ordinal) < 0 &&
              settings.CustomProvider.BaseUrl.EndsWith("/v1",
                  StringComparison.Ordinal),
            "net0737 percent-encoded query in base url not persisted");

        // x-ratelimit-reset-* unread: a 429 with only OpenAI-style
        // reset headers (Go durations) / Anthropic reset timestamps
        // earned no cooldown. Parser is pure (reflection so this
        // check is red, not a compile error, before it exists);
        // client wiring is a source contract.
        MethodInfo parser = typeof(ProviderProtocol).GetMethod(
            "ParseRateLimitResetSeconds",
            BindingFlags.Public | BindingFlags.Static);
        bool resetOk = false;
        if (parser != null)
        {
            var now = new DateTimeOffset(2026, 12, 25, 0, 0, 0,
                TimeSpan.Zero);
            resetOk =
                (int?)parser.Invoke(null, new object[] { "6m0s", now }) == 360 &&
                (int?)parser.Invoke(null, new object[] { "1.5s", now }) == 2 &&
                (int?)parser.Invoke(null, new object[] { "45", now }) == 45 &&
                (int?)parser.Invoke(null, new object[] {
                    "2026-12-25T00:02:00Z", now }) == 120 &&
                (int?)parser.Invoke(null, new object[] { "junk", now }) == null;
        }
        check(resetOk && client.Contains("x-ratelimit-reset-requests"),
            "net0737 ratelimit reset headers parsed for cooldown");

        // Duplicate / case-variant settings keys: last-wins silently
        // loosened Privacy (AskBeforeSending then CloudAllowed) in a
        // hand-edited/torn file instead of failing safe as corrupt.
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-net0737-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string[] bodies =
            {
                "{\"settings\":{\"SchemaVersion\":6,\"Privacy\":2," +
                    "\"privacy\":1},\"protectedKeys\":{}}",
                "{\"settings\":{\"SchemaVersion\":6,\"Privacy\":2," +
                    "\"Privacy\":1},\"protectedKeys\":{}}"
            };
            bool failSafe = true;
            for (int i = 0; i < bodies.Length; i++)
            {
                string path = Path.Combine(dir, "s" + i + ".dat");
                File.WriteAllText(path, "OMNIXS01" + bodies[i]);
                using (var manager = new SettingsManager(path, false,
                           new FakeProtector()))
                {
                    if (!manager.DiskStateCorrupt ||
                        manager.Settings.Privacy !=
                            PrivacyMode.AskBeforeSending)
                        failSafe = false;
                }
            }
            check(failSafe,
                "net0737 duplicate/case-variant settings keys fail safe");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
