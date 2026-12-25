using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Provider/agent/settings fresh hunt (net1207, 2026-12-24 12:07).
// Mocked/source shapes only; no live provider, no real Windows.
public static class BughuntNet1207Tests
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


    private sealed class ChunkStream : MemoryStream
    {
        private readonly int _chunk;
        public ChunkStream(byte[] data, int chunk) : base(data)
        { _chunk = chunk; }
        public override Task<int> ReadAsync(byte[] buffer, int offset,
            int count, CancellationToken ct)
        {
            if (Position >= Length)
                throw new IOException("simulated stall");
            return Task.FromResult(Read(buffer, offset,
                Math.Min(count, _chunk)));
        }
    }

    private sealed class ThrowingContent : HttpContent
    {
        protected override Task<Stream> CreateContentReadStreamAsync()
        {
            throw new ObjectDisposedException("content");
        }
        protected override Task SerializeToStreamAsync(Stream stream,
            TransportContext context)
        {
            return Task.FromResult(0);
        }
        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Escaped retry_after key inside a message string must not
        //    beat the real field that follows it in a truncated body.
        {
            string body = "{\"error\":{\"detail\":" +
                "{\"retry_after\":999},\"retry_after\":5}}";
            check(ProviderProtocol.BodyRetryAfterSeconds(body) == 5,
                "net1207: nested retry_after does not beat real field");
            string delayBody = "{\"error\":{\"detail\":" +
                "{\"retryDelay\":\"999s\"}," +
                "\"details\":[{\"retryDelay\":\"7s\"}]}}";
            check(ProviderProtocol.BodyRetryAfterSeconds(delayBody) == 7,
                "net1207: nested retryDelay does not beat RetryInfo");
        }

        // 2. Duration-string retry_after and choices-level RetryInfo.
        {
            var root = JObject.Parse(
                "{\"error\":{\"retry_after\":\"30s\"}}");
            check(ProviderProtocol.EmbeddedRetryAfterSeconds(root) == 30,
                "net1207: retry_after duration string parsed");
            check(ProviderProtocol.BodyRetryAfterSeconds(
                    "{\"retry_after\":\"30s\"}") == 30,
                "net1207: body retry_after duration string parsed");
            var choices = JObject.Parse("{\"choices\":[{\"error\":" +
                "{\"details\":[{\"retryDelay\":\"9s\"}]}}]}");
            check(ProviderProtocol.EmbeddedRetryAfterSeconds(choices) == 9,
                "net1207: choices error RetryInfo read");
        }

        // 3. Zero usage placeholder must not shadow a real count in
        //    another dialect beside it; a genuine lone zero stays zero.
        {
            int? prompt, completion;
            ProviderProtocol.ExtractUsage(JObject.Parse(
                "{\"usage\":{\"prompt_tokens\":0,\"input_tokens\":120," +
                "\"completion_tokens\":0,\"output_tokens\":34}}"),
                out prompt, out completion);
            check(prompt == 120 && completion == 34,
                "net1207: zero usage does not shadow real counts");
            ProviderProtocol.ExtractUsage(JObject.Parse(
                "{\"usage\":{\"prompt_tokens\":0," +
                "\"completion_tokens\":0}}"),
                out prompt, out completion);
            check(prompt == 0 && completion == 0,
                "net1207: lone zero usage stays zero");
        }

        // 4. Anthropic whole-body text/thinking type match is
        //    case-insensitive like the streaming path.
        {
            string client = ReadSource("src", "OMNIX.Core", "AiGateway",
                "Http", "OpenAiCompatibleClient.cs");
            check(client.IndexOf(
                    "string.Equals(ProviderProtocol.SafeString(x[\"type\"]), \"text\"",
                    StringComparison.Ordinal) >= 0 &&
                  client.IndexOf(
                    "string.Equals(ProviderProtocol.SafeString(x[\"type\"]), \"thinking\"",
                    StringComparison.Ordinal) >= 0,
                "net1207: anthropic body part types case-insensitive");
        }

        // 5. Reasoning as bare-string array / object form is counted.
        {
            check(ProviderProtocol.ExtractReasoningText(JObject.Parse(
                    "{\"reasoning_details\":[\"thinking hard\"]}")) ==
                    "thinking hard",
                "net1207: reasoning bare-string parts read");
            check(ProviderProtocol.ExtractReasoningText(JObject.Parse(
                    "{\"reasoning\":{\"text\":\"deep thought\"}}")) ==
                    "deep thought",
                "net1207: reasoning object form read");
        }

        // 6. Text part carrying its text under "content".
        {
            check(ProviderProtocol.ExtractOpenAiContent(JToken.Parse(
                    "[{\"type\":\"text\",\"content\":\"hello\"}]")) ==
                    "hello",
                "net1207: text part content field read");
        }

        // 7. Gemini catalog: bare strings, string methods field,
        //    id length measured after the models/ prefix is stripped.
        {
            string longId = new string('m', 512);
            var root = JObject.Parse("{\"models\":[\"gemini-a\"," +
                "{\"name\":\"models/gemini-b\"," +
                "\"supportedGenerationMethods\":\"generateContent\"}," +
                "{\"name\":\"models/embed-x\"," +
                "\"supportedGenerationMethods\":\"embedContent\"}," +
                "{\"name\":\"models/" + longId + "\"}]}");
            List<string> ids = ProviderProtocol.ParseGeminiModels(root);
            check(ids.Contains("gemini-a") && ids.Contains("gemini-b") &&
                  !ids.Contains("embed-x") && ids.Contains(longId),
                "net1207: gemini catalog weak shapes read");
        }

        // 8. Learned cap name is keyed by the full endpoint incl.
        //    query; re-learning an existing key must not clear all.
        {
            string model = "net1207-model-" + Guid.NewGuid().ToString("N");
            ProviderProtocol.LearnMaxCompletionTokens(
                "https://gw.example/v1?tenant=a", model, true);
            check(ProviderProtocol.UseMaxCompletionTokens(
                    "https://gw.example/v1?tenant=a", model) &&
                  !ProviderProtocol.UseMaxCompletionTokens(
                    "https://gw.example/v1?tenant=b", model),
                "net1207: cap-name key includes endpoint query");
            string protocol = ReadSource("src", "OMNIX.Core",
                "AiGateway", "Http", "ProviderProtocol.cs");
            check(protocol.IndexOf(
                    "!_capNameByEndpointModel.ContainsKey(key)",
                    StringComparison.Ordinal) >= 0,
                "net1207: cap-name relearn does not clear cache");
        }

        // 9. Scalar/array Anthropic block-start input is malformed,
        //    not an empty argument object that executes.
        {
            var scalar = new ProviderProtocol.AnthropicToolInput();
            scalar.SeedFromBlockStart(JToken.Parse("42"));
            check(scalar.Result ==
                    "__MALFORMED_NATIVE_TOOL_ARGUMENTS__",
                "net1207: scalar anthropic seed malformed");
            var array = new ProviderProtocol.AnthropicToolInput();
            array.SeedFromBlockStart(JToken.Parse("[1,2]"));
            check(array.Result ==
                    "__MALFORMED_NATIVE_TOOL_ARGUMENTS__",
                "net1207: array anthropic seed malformed");
            var empty = new ProviderProtocol.AnthropicToolInput();
            empty.SeedFromBlockStart(JObject.Parse("{}"));
            check(empty.Result == "",
                "net1207: empty anthropic seed stays empty");
        }

        // 10. Reasoning payload after a terminal marker is payload.
        {
            var tracker = new ProviderStreamTracker();
            JObject chunk;
            tracker.Observe(
                "{\"choices\":[{\"delta\":{\"content\":\"hi\"}," +
                "\"finish_reason\":\"stop\"}]}", out chunk);
            var ev = tracker.Observe(
                "{\"choices\":[{\"delta\":" +
                "{\"reasoning_content\":\"more\"}}]}", out chunk);
            check(ev == ProviderStreamEvent.Malformed,
                "net1207: post-terminal reasoning is payload");
            var tracker2 = new ProviderStreamTracker();
            tracker2.Observe("{\"type\":\"message_stop\"}", out chunk);
            var ev2 = tracker2.Observe(
                "{\"type\":\"content_block_delta\",\"delta\":" +
                "{\"type\":\"thinking_delta\",\"thinking\":\"more\"}}",
                out chunk);
            check(ev2 == ProviderStreamEvent.Malformed,
                "net1207: post-terminal thinking is payload");
        }

        // 11. Gemini output cap clamped like the other dialects.
        {
            string client = ReadSource("src", "OMNIX.Core", "AiGateway",
                "Http", "OpenAiCompatibleClient.cs");
            check(client.IndexOf(
                    "\"maxOutputTokens\", Math.Min(request.MaxOutputTokens, 65536)",
                    StringComparison.Ordinal) >= 0,
                "net1207: gemini output cap clamped");
        }

        // 12. Finish-reason separators collapse; an unknown candidate
        //     must not shadow a known nested reason.
        {
            check(ProviderProtocol.NormalizeFinishReason(
                    "content  filter") ==
                    ProviderProtocol.FinishContentFilter &&
                  ProviderProtocol.NormalizeFinishReason(
                    "max\ttokens") == ProviderProtocol.FinishLength,
                "net1207: finish separators collapse");
            check(ProviderProtocol.ExtractFinishReason(JObject.Parse(
                    "{\"choices\":[{\"finish_reason\":\"weird_state\"," +
                    "\"delta\":{\"stop_reason\":\"end_turn\"}}]}")) ==
                    ProviderProtocol.FinishStop,
                "net1207: unknown finish does not shadow known");
            check(ProviderProtocol.ExtractFinishReason(JObject.Parse(
                    "{\"choices\":[{\"finish_reason\":\"length\"," +
                    "\"delta\":{\"stop_reason\":\"end_turn\"}}]}")) ==
                    ProviderProtocol.FinishLength,
                "net1207: first known finish still wins");
        }

        // 13. 5xx Retry-After in details is capped at one hour like 429.
        {
            string contracts = ReadSource("src", "OMNIX.Core",
                "AiGateway", "ProviderContracts.cs");
            int first = contracts.IndexOf(
                "Math.Min(retryAfterSeconds.Value, 3600)",
                StringComparison.Ordinal);
            int second = first < 0 ? -1 : contracts.IndexOf(
                "Math.Min(retryAfterSeconds.Value, 3600)",
                first + 1, StringComparison.Ordinal);
            check(second >= 0, "net1207: 5xx retry-after capped");
        }

        // 14. Repeated BOM / BOM after whitespace still parses.
        {
            bool ok = true;
            try
            {
                var root = ProviderProtocol.ParseObjectBounded(
                    "\uFEFF \uFEFF{\"a\":1}");
                ok = (int)root["a"] == 1;
            }
            catch { ok = false; }
            check(ok, "net1207: repeated BOM body parses");
        }
        // 15. Cumulative-id prefix routing scans most-recent first,
        //     like exact-id routing (sequential call splice).
        {
            string client = ReadSource("src", "OMNIX.Core", "AiGateway",
                "Http", "OpenAiCompatibleClient.cs");
            int at = client.IndexOf("Cumulative-id continuation",
                StringComparison.Ordinal);
            string slice = at < 0 ? "" : client.Substring(at,
                Math.Min(900, client.Length - at));
            check(slice.IndexOf("ordered.Count - 1",
                    StringComparison.Ordinal) >= 0,
                "net1207: prefix routing most-recent first");
        }

        // 16. EOF without terminal: unclosed invoke/function_calls/
        //     [tool_call]/function/tool_use blocks are truncation.
        {
            check(!ProviderProtocol.ShouldAcceptEofWithoutTerminal(
                    "<function_calls><invoke name=\"write_to_cell\">" +
                    "<parameter name=\"sheet\">S</parameter>", false) &&
                  !ProviderProtocol.ShouldAcceptEofWithoutTerminal(
                    "[tool_call]{\"tool\":\"write_to_cell\"}", false) &&
                  !ProviderProtocol.ShouldAcceptEofWithoutTerminal(
                    "<function=write_to_cell>{\"sheet\":\"S\"}", false) &&
                  !ProviderProtocol.ShouldAcceptEofWithoutTerminal(
                    "<tool_use name=\"write_to_cell\">{\"sheet\":\"S\"}",
                    false),
                "net1207: unclosed tool blocks reject EOF accept");
            check(ProviderProtocol.ShouldAcceptEofWithoutTerminal(
                    "<function_calls><invoke name=\"read_selection\">" +
                    "</invoke></function_calls>", false),
                "net1207: closed invoke block still EOF-accepted");
        }

        // 17. Response dispatch by media type (SSE on probe, NDJSON).
        {
            MethodInfo m = typeof(ProviderProtocol).GetMethod(
                "ClassifyResponseBody",
                BindingFlags.Public | BindingFlags.Static);
            Func<string, bool, string> classify = (mt, stream) =>
                m == null ? null : (string)m.Invoke(null,
                    new object[] { mt, stream });
            check(classify("text/event-stream", false) == "sse" &&
                  classify("application/x-ndjson", true) == "ndjson" &&
                  classify("application/json", true) == "json" &&
                  classify(null, true) == "sse" &&
                  classify(null, false) == "json",
                "net1207: response body dispatch by media type");
            string client = ReadSource("src", "OMNIX.Core", "AiGateway",
                "Http", "OpenAiCompatibleClient.cs");
            check(client.IndexOf("ClassifyResponseBody",
                    StringComparison.Ordinal) >= 0 &&
                  client.IndexOf("ReadNdjsonLines",
                    StringComparison.Ordinal) >= 0,
                "net1207: client wires media-type dispatch");
        }

        // 18. Spaced SSE field name still heartbeats byte-level.
        {
            string payload = "data : {\"a\":\"" +
                new string('x', 200);
            long lastBeatAt = 0;
            using (var stream = new ChunkStream(
                Encoding.UTF8.GetBytes(payload), 4))
            {
                try
                {
                    foreach (string line in SseLineReader.ReadDataLines(
                        stream, CancellationToken.None,
                        () => lastBeatAt = stream.Position))
                    { }
                }
                catch (IOException) { }
            }
            check(lastBeatAt > 100,
                "net1207: spaced data field heartbeats");
        }

        // 19. Cancel during body-open is cancellation, not transport.
        {
            bool cancelled = false;
            try
            {
                using (var cts = new CancellationTokenSource())
                {
                    cts.Cancel();
                    SseLineReader.ReadBodyBoundedAsync(
                        new ThrowingContent(), 1024, cts.Token)
                        .GetAwaiter().GetResult();
                }
            }
            catch (OperationCanceledException) { cancelled = true; }
            catch { }
            check(cancelled,
                "net1207: body-open cancel is cancellation");
        }

        // 20. Cancellation stops already-buffered SSE lines.
        {
            bool threw = false;
            using (var cts = new CancellationTokenSource())
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(
                "data: {\"a\":1}\n\ndata: {\"b\":2}\n\ndata: [DONE]\n")))
            using (var e = SseLineReader.ReadDataLines(
                stream, cts.Token).GetEnumerator())
            {
                e.MoveNext();
                cts.Cancel();
                try { e.MoveNext(); }
                catch (OperationCanceledException) { threw = true; }
            }
            check(threw, "net1207: buffered lines honour cancel");
        }

        // 21. Success envelope has no embedded status; errors[] read.
        {
            var ok = JObject.Parse("{\"error\":{\"success\":true," +
                "\"type\":\"rate_limit_error\"}," +
                "\"choices\":[{\"message\":{\"content\":\"hi\"}}]}");
            check(ProviderProtocol.EmbeddedErrorStatus(ok) == null &&
                  !ProviderProtocol.HasEmbeddedError(ok),
                "net1207: success envelope has no error status");
            var plural = JObject.Parse(
                "{\"errors\":[{\"code\":429,\"message\":\"slow\"}]}");
            check(ProviderProtocol.EmbeddedErrorStatus(plural) == 429 &&
                  ProviderProtocol.HasEmbeddedError(plural),
                "net1207: plural errors array read");
        }
        // 22. Gateway gates SalvagedTruncated writes like length.
        {
            string gateway = ReadSource("src", "OMNIX.Core",
                "AiGateway", "AiGateway.cs");
            check(gateway.IndexOf("call.SalvagedTruncated",
                    StringComparison.Ordinal) >= 0,
                "net1207: salvaged truncated write gated");
            var call = ToolCallParser.Parse(
                "<invoke name=\"write_to_cell\">" +
                "<parameter name=\"sheet\">S</parameter>" +
                "<parameter name=\"address\">B2</parameter>" +
                "<parameter name=\"value\">cut mid");
            check(call != null && call.SalvagedTruncated,
                "net1207: truncated invoke flagged salvaged");
        }

        // 23. Argument keys case-insensitive; exact case wins.
        {
            check(ToolArguments.Parse("{\"Value\":\"x\"}")
                    .Get("value", null) == "x" &&
                  ToolArguments.Parse("{\"value\":1,\"Value\":2}")
                    .Token("value").ToString() == "1",
                "net1207: tool argument keys case-insensitive");
        }

        // 24. Overwrite/hide capabilities confirm in Full access.
        {
            bool all = true;
            foreach (string cap in new[]
                     {
                         "header.even_page", "footer.even_page",
                         "notes.set", "slide.hidden",
                         "content_control.set_text", "shape.text",
                         "style.modify", "transition.apply_all"
                     })
                all = all && AgentModePolicy.RequiresConfirmation(
                    AgentMode.Edit, "execute_office_capability",
                    "{\"capability\":\"" + cap + "\",\"args\":{}}");
            check(all, "net1207: overwrite/hide caps confirm in Edit");
        }

        // 25. Flattened args survive args:null/{}/"" beside them.
        {
            bool all = true;
            foreach (string empty in new[] { "null", "{}", "\"\"" })
            {
                var call = ToolCallParser.Parse(
                    "{\"tool\":\"write_to_cell\",\"args\":" + empty +
                    ",\"sheet\":\"S\",\"address\":\"B2\",\"value\":1}");
                all = all && call != null &&
                    call.ArgumentsJson.IndexOf("\"sheet\"",
                        StringComparison.Ordinal) >= 0 &&
                    call.ArgumentsJson.IndexOf("\"value\"",
                        StringComparison.Ordinal) >= 0;
            }
            check(all, "net1207: flattened args not discarded");
        }

        // 26. PrivacyGate epoch rechecked after the dialog.
        {
            string gate = ReadSource("src", "OMNIX.Core", "AiGateway",
                "PrivacyGate.cs");
            check(gate.IndexOf("epochAtDialog",
                    StringComparison.Ordinal) >= 0,
                "net1207: privacy epoch rechecked after dialog");
        }

        // 27. Live overlay covers pending loosening + exposure caps.
        {
            var snapshot = JObject.Parse(
                "{\"PendingAgentMode\":\"Edit\"," +
                "\"ContextMaxChars\":131072,\"HistoryMaxMessages\":50}");
            var live = JObject.Parse(
                "{\"PendingAgentMode\":null,\"ContextMaxChars\":6000," +
                "\"HistoryMaxMessages\":10}");
            var merged = JObject.Parse(snapshot.ToString());
            SettingsMerge.ApplyLiveSafetyOverlay(snapshot, live, merged);
            check(merged["PendingAgentMode"].Type ==
                      JTokenType.Null &&
                  (int)merged["ContextMaxChars"] == 6000 &&
                  (int)merged["HistoryMaxMessages"] == 10,
                "net1207: overlay pending/caps tightening");
        }

        // 28. JSON-escaped known secret redacted whole.
        {
            try
            {
                LogRedactor.ClearKnownSecretsForTests();
                LogRedactor.RegisterKnownSecret("xY9\"abcDEF12");
                string redacted = LogRedactor.Redact(
                    "{\"api_key\":\"xY9\\\"abcDEF12\"}");
                check(redacted.IndexOf("abcDEF12",
                        StringComparison.Ordinal) < 0,
                    "net1207: json-escaped secret redacted");
            }
            finally { LogRedactor.ClearKnownSecretsForTests(); }
        }

        // 29. Free models survive the 100-model probe cap.
        {
            var detected = new List<string>();
            for (int i = 0; i < 150; i++) detected.Add("paid-" + i);
            detected[140] = "vendor/model:free";
            bool truncated;
            var candidates = ModelTestPipeline.Candidates(
                detected, "paid-0", out truncated);
            check(candidates.Count == 100 && truncated &&
                  candidates.Contains("vendor/model:free") &&
                  candidates[0] == "paid-0",
                "net1207: free model inside probe cap");
        }

        // 30. Pin policy: query change is an endpoint change.
        {
            check(ProviderPinPolicy.Decide(
                    "custom", "m", "https://h.example/v1", "OpenAI",
                    false, "custom", "m",
                    "https://h.example/v1?tenant=b", "OpenAI") ==
                    ProviderPinPolicy.StopEndpointChanged &&
                  ProviderPinPolicy.Decide(
                    "custom", "m", "https://h.example/v1", "OpenAI",
                    false, "custom", "m",
                    "https://h.example/v1/", "OpenAI") ==
                    ProviderPinPolicy.Same,
                "net1207: pin host key includes query");
        }

        // 31. Health snapshot merges provider-bucket counts.
        {
            string health = ReadSource("src", "OMNIX.Core",
                "AiGateway", "ProviderHealth.cs");
            check(health.IndexOf("providerState.FailureCount",
                    StringComparison.Ordinal) >= 0 &&
                  health.IndexOf("providerState.LastSuccessUtc",
                    StringComparison.Ordinal) >= 0,
                "net1207: health snapshot merges provider counts");
        }
    }
}
