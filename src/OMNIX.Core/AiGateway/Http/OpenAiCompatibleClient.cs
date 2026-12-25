using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Errors;
using OMNIX.Core.Storage;
using OMNIX.Core.Tools;
using OMNIX.Core.Logging;

namespace OMNIX.Core.AiGateway.Http
{
    /// <summary>
    /// Shared OpenAI-compatible chat-completions client (stream: true, SSE).
    /// Used by Groq, OpenRouter, LM Studio and Custom providers so behavior is identical
    /// across them. Request history plus response/model bodies are bounded before full
    /// materialization so a malformed endpoint or long chat cannot consume unbounded memory
    /// inside Excel/Word/PowerPoint.
    /// </summary>
    public sealed class OpenAiCompatibleClient
    {
        private const int MaxAssistantChars = 2 * 1024 * 1024;
        // Streamed tool calls: one OMNIX tool per turn is the contract, and
        // the gateway rejects arguments over 64K, so accumulation beyond
        // these bounds is a malformed endpoint, not a bigger answer.
        private const int MaxStreamingToolCalls = 16;
        private const int MaxToolArgumentChars = 128 * 1024;
        private const int MaxJsonBodyBytes = 8 * 1024 * 1024;
        private const int MaxImageBytes = 20 * 1024 * 1024;
        private const int MaxModelCount = 5000;

        private readonly string _baseUrl;
        private readonly string _catalogPath;
        private readonly bool _pagedCatalog;
        private readonly bool _anthropic;
        private readonly CustomApiMode _mode;
        private readonly string _providerDisplayName;
        private readonly Dictionary<string, string> _extraHeaders;
        private readonly HttpMessageHandler _handlerOverride;

        public OpenAiCompatibleClient(string baseUrl, string providerDisplayName, Dictionary<string, string> extraHeaders = null, bool anthropic = false, string catalogPath = null, bool pagedCatalog = false, CustomApiMode mode = CustomApiMode.OpenAi, HttpMessageHandler handlerOverride = null)
        {
            if (string.IsNullOrWhiteSpace(baseUrl)) throw new ArgumentException("baseUrl is required", "baseUrl");
            _baseUrl = baseUrl.TrimEnd('/');
            // The catalog request carries the API key, so a catalog path
            // must stay relative to the configured base: an absolute or
            // protocol-relative value would silently send the key to a
            // different host (Uri resolution replaces the authority).
            if (catalogPath != null)
            {
                Uri absolute;
                if (catalogPath.StartsWith("//", StringComparison.Ordinal) ||
                    catalogPath.IndexOfAny(new[] { ' ', '\r', '\n', '\\' }) >= 0 ||
                    Uri.TryCreate(catalogPath, UriKind.Absolute, out absolute))
                    throw new ArgumentException(
                        "catalogPath must be relative to the provider base URL",
                        "catalogPath");
            }
            _catalogPath = catalogPath;
            _pagedCatalog = pagedCatalog;
            _providerDisplayName = providerDisplayName;
            // Extra headers are code-supplied constants; validate and copy
            // them once so a bad name/value (CR/LF injection, auth override)
            // can never reach TryAddWithoutValidation at send time.
            if (extraHeaders != null)
            {
                _extraHeaders = new Dictionary<string, string>();
                foreach (var kv in extraHeaders)
                {
                    if (!ProviderProtocol.IsValidExtraHeaderName(kv.Key) ||
                        !ProviderProtocol.IsValidHeaderValue(kv.Value))
                        throw new ArgumentException(
                            "Invalid extra header for provider " + providerDisplayName, "extraHeaders");
                    _extraHeaders[kv.Key] = kv.Value;
                }
            }
            _handlerOverride = handlerOverride;
            _mode = anthropic ? CustomApiMode.Anthropic : mode;
            _anthropic = _mode == CustomApiMode.Anthropic;
        }

        private HttpClient CreateClient(TimeSpan? timeout)
        {
            if (_handlerOverride == null)
                return HttpClientFactory.CreateForEndpoint(_baseUrl, timeout);
            var client = new HttpClient(_handlerOverride, false);
            client.Timeout = timeout ?? TimeSpan.FromSeconds(240);
            return client;
        }

        // Single auth-header path for chat + catalog: the API key is
        // cleaned/validated first (a pasted key with CR/LF or spaces is an
        // auth error to fix in Settings, never header injection and never
        // echoed), then placed per dialect. Empty key = keyless provider.
        private void ApplyHeaders(HttpRequestMessage req, string apiKey)
        {
            string key;
            if (!ProviderProtocol.TryCleanApiKey(apiKey, out key))
                throw OmnixException.Auth(_providerDisplayName +
                    " API key contains invalid characters (spaces or line breaks). Re-enter the key in Settings." +
                    "; category=invalid_api_key_format");
            if (_anthropic)
            {
                req.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
                if (key != null) req.Headers.TryAddWithoutValidation("x-api-key", key);
            }
            else if (_mode == CustomApiMode.Gemini)
            {
                if (key != null) req.Headers.TryAddWithoutValidation("x-goog-api-key", key);
            }
            else if (key != null)
                // TryCleanApiKey already rejected space/control/non-ASCII;
                // AuthenticationHeaderValue additionally rejects '/'/'='
                // (base64-style keys) with FormatException, which surfaced
                // as a bogus transport failure for a valid key.
                req.Headers.TryAddWithoutValidation(
                    "Authorization", "Bearer " + key);
            if (_extraHeaders != null)
                foreach (var kv in _extraHeaders)
                    req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
        }

        private static JObject BuildMessage(ChatTurn turn)
        {
            var msg = new JObject();
            msg["role"] = RoleToString(turn.Role);

            if (turn.HasImages)
            {
                var content = new JArray();
                if (!string.IsNullOrEmpty(turn.Text))
                    content.Add(new JObject { { "type", "text" }, { "text", turn.Text } });
                foreach (var img in turn.Images.Where(i => i != null && i.PngBytes != null && i.PngBytes.Length > 0))
                {
                    if (img.PngBytes.Length > MaxImageBytes)
                        throw OmnixException.Model("Image attachment exceeds the 20 MB OMNIX safety limit.");
                    string b64 = Convert.ToBase64String(img.PngBytes);
                    content.Add(new JObject
                    {
                        { "type", "image_url" },
                        { "image_url", new JObject { { "url", "data:image/png;base64," + b64 } } }
                    });
                }
                msg["content"] = content;
            }
            else
            {
                msg["content"] = turn.Text ?? "";
            }
            return msg;
        }

        private static string RoleToString(ChatRole role)
        {
            switch (role)
            {
                case ChatRole.Assistant: return "assistant";
                case ChatRole.System: return "system";
                default: return "user";
            }
        }

        private static ProviderToolCall DecodeProviderToolCall(string id, string functionName, string argumentsJson)
        {
            string function = (functionName ?? "").Trim();
            if (string.Equals(function, "omnix_tool", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    if (argumentsJson != null && argumentsJson.Length > MaxToolArgumentChars)
                        return new ProviderToolCall { Id = id ?? "", Name = "", ArgumentsJson = "__MALFORMED_NATIVE_TOOL_ARGUMENTS__" };
                    if (argumentsJson == ProviderProtocol.MalformedNativeToolArguments)
                        return new ProviderToolCall { Id = id ?? "", Name = "", ArgumentsJson = argumentsJson };
                    var root = string.IsNullOrWhiteSpace(argumentsJson) ? new JObject()
                        : ProviderProtocol.ParseObjectBounded(argumentsJson);
                    string tool = ToolNames.Normalize(ProviderProtocol.SafeString(root["tool"]) ?? "");
                    // Inner args scalar/array is malformed, never
                    // executed as "5"/"[]" or silently {}.
                    string argsJson = ProviderProtocol.NativeToolArgumentsJson(root["args"]);
                    return new ProviderToolCall { Id = id ?? "", Name = tool, ArgumentsJson = argsJson };
                }
                catch
                {
                    return new ProviderToolCall { Id = id ?? "", Name = "", ArgumentsJson = "__MALFORMED_NATIVE_TOOL_ARGUMENTS__" };
                }
            }

            // Compatibility: some OpenAI-like servers ignore the wrapper schema and emit the
            // canonical tool name directly. Accept it only if normalization lands on the existing
            // hard whitelist; the Gateway/ToolExecutor still validates it again.
            string normalized = ToolNames.Normalize(function);
            return new ProviderToolCall
            {
                Id = id ?? "",
                Name = normalized,
                ArgumentsJson = string.IsNullOrWhiteSpace(argumentsJson) ? "{}"
                    : argumentsJson.Length > MaxToolArgumentChars
                        ? "__MALFORMED_NATIVE_TOOL_ARGUMENTS__" : argumentsJson
            };
        }

        private sealed class StreamingToolAccumulator
        {
            public string Id;
            public string Name;
            public int? Index;
            public readonly StringBuilder Arguments = new StringBuilder();
            // Anthropic dialect only: block-start seed vs delta
            // stream arbitration (ProviderProtocol.AnthropicToolInput).
            public readonly ProviderProtocol.AnthropicToolInput AnthropicInput =
                new ProviderProtocol.AnthropicToolInput();
        }

        private StreamingToolAccumulator AccumulatorFor(
            Dictionary<string, StreamingToolAccumulator> accumulators,
            List<StreamingToolAccumulator> ordered, string key)
        {
            StreamingToolAccumulator acc;
            if (accumulators.TryGetValue(key, out acc)) return acc;
            // Cap on real calls, not dictionary keys: exact-id
            // adoption adds an "i<index>" alias for a call already
            // keyed "id:...", so counting keys rejected 9 parallel
            // calls against the 16-call cap.
            if (ordered.Count >= MaxStreamingToolCalls)
                throw OmnixException.Provider(_providerDisplayName +
                    " streamed too many tool calls; response rejected.");
            acc = new StreamingToolAccumulator();
            accumulators[key] = acc;
            ordered.Add(acc);
            return acc;
        }

        // Tool-call identity in a stream: the index when the gateway
        // sends one, else the call id. Defaulting every index-less call
        // to slot 0 merged parallel calls into one corrupt argument
        // string. A fragment with neither index nor id continues the
        // most recent call (the only reading that keeps arguments whole).
        private StreamingToolAccumulator AccumulatorForDelta(
            Dictionary<string, StreamingToolAccumulator> accumulators,
            List<StreamingToolAccumulator> ordered,
            int? index, string id, bool forceNew = false,
            bool hasName = false)
        {
            // Exact id is the same call regardless of index presence:
            // a first chunk {id, name} without index and a later
            // {index:0, id, arguments} split into a named empty call
            // plus a nameless args call before this.
            if (!string.IsNullOrEmpty(id))
            {
                // Most-recent first: sequential calls reusing one id
                // at different indexes are distinct, and an
                // index-less continuation belongs to the current
                // (latest) one, not the first.
                for (int ci = ordered.Count - 1; ci >= 0; ci--)
                {
                    var candidate = ordered[ci];
                    // Exact id is the same call only at a compatible
                    // index: sequential calls reusing one id at a
                    // different index are distinct calls (merging
                    // spliced names and arguments into one).
                    if (candidate.Id == id &&
                        (!index.HasValue || !candidate.Index.HasValue ||
                         candidate.Index.Value == index.Value))
                    {
                        if (!candidate.Index.HasValue && index.HasValue)
                        {
                            candidate.Index = index.Value;
                            accumulators["i" + index.Value] = candidate;
                        }
                        return candidate;
                    }
                }
            }
            if (forceNew && !index.HasValue && string.IsNullOrEmpty(id))
                // Anthropic content_block_start with neither index
                // nor id opens a NEW block: defaulting it to slot 0
                // spliced the second tool call into the first.
                return AccumulatorFor(accumulators, ordered,
                    "seq" + ordered.Count + ":" +
                    Guid.NewGuid().ToString("N"));
            if (index.HasValue)
            {
                if (index.Value < 0)
                    throw OmnixException.Provider(_providerDisplayName +
                        " streamed a negative tool-call index; response rejected.");
                // Sequential calls may reuse one index (call A index 0,
                // then call B index 0). The CURRENT accumulator for an
                // index is the last one created for it: id-less argument
                // fragments belong to B, not to A. Prefix-id routing is
                // only for nameless continuations (call_1 vs call_10).
                if (!string.IsNullOrEmpty(id) && !hasName)
                {
                    // Cumulative-id continuation fragments carry no
                    // function name. A chunk WITH a name and a
                    // prefix-related id (call_1 then call_10 reusing
                    // index 0) is a NEW call, not a continuation:
                    // prefix-routing it spliced both calls into one.
                    // Most-recent first, like exact-id routing: a
                    // sequential call reusing the index must not
                    // splice its fragments into the earlier call
                    // whose id is a prefix of the new one.
                    for (int ci = ordered.Count - 1; ci >= 0; ci--)
                    {
                        var candidate = ordered[ci];
                        if (!string.IsNullOrEmpty(candidate.Id) &&
                            (id.StartsWith(candidate.Id, StringComparison.Ordinal) ||
                             candidate.Id.StartsWith(id, StringComparison.Ordinal)) &&
                            candidate.Index == index.Value)
                        {
                            accumulators["i" + index.Value] = candidate;
                            return candidate;
                        }
                    }
                }
                StreamingToolAccumulator current;
                if (accumulators.TryGetValue("i" + index.Value, out current))
                {
                    bool distinctId = !string.IsNullOrEmpty(id) &&
                        !string.IsNullOrEmpty(current.Id) &&
                        current.Id != id &&
                        (hasName ||
                         (!id.StartsWith(current.Id, StringComparison.Ordinal) &&
                          !current.Id.StartsWith(id, StringComparison.Ordinal)));
                    if (!distinctId) return current;
                    var fresh = AccumulatorFor(accumulators, ordered,
                        "i" + index.Value + "#" + ordered.Count);
                    fresh.Index = index.Value;
                    accumulators["i" + index.Value] = fresh;
                    return fresh;
                }
                var created = AccumulatorFor(accumulators, ordered,
                    "i" + index.Value);
                created.Index = index.Value;
                return created;
            }
            if (!string.IsNullOrEmpty(id))
                return AccumulatorFor(accumulators, ordered, "id:" + id);
            if (ordered.Count > 0) return ordered[ordered.Count - 1];
            return AccumulatorFor(accumulators, ordered, "i0");
        }

        // Streamed name/id labels arrive as a full value, a repeat of it,
        // a cumulative prefix, or fragments ("omnix_" + "tool") depending
        // on the gateway. Replacing on every fragment kept only the last
        // piece and the call then failed the whitelist.
        private static string MergeLabel(string existing, string fragment)
        {
            if (string.IsNullOrEmpty(fragment)) return existing;
            if (string.IsNullOrEmpty(existing)) return fragment;
            if (fragment == existing ||
                fragment.StartsWith(existing, StringComparison.Ordinal))
                return fragment;
            if (existing.EndsWith(fragment, StringComparison.Ordinal) ||
                existing.StartsWith(fragment, StringComparison.Ordinal))
                return existing;
            string merged = existing + fragment;
            return merged.Length <= 512 ? merged : existing;
        }

        // Streamed ids/names are labels, not payloads: an over-long one is
        // dropped (name then fails the whitelist) instead of being retained.
        private static string BoundedLabel(string value)
        {
            return value != null && value.Length <= 512 ? value : null;
        }

        private void AppendToolArguments(StreamingToolAccumulator acc, string fragment)
        {
            if (string.IsNullOrEmpty(fragment)) return;
            // Snapshot/replay gateways resend complete or
            // cumulative-so-far string arguments; blind append
            // spliced "{...}{...}" and lost the call.
            string merged = ProviderProtocol.MergeToolArgumentFragment(
                acc.Arguments.ToString(), fragment);
            if (merged.Length > MaxToolArgumentChars)
                throw OmnixException.Provider(_providerDisplayName +
                    " streamed over-sized tool arguments; response rejected.");
            acc.Arguments.Length = 0;
            acc.Arguments.Append(merged);
        }

        private void AddNativeCall(List<ProviderToolCall> nativeCalls, ProviderToolCall call)
        {
            if (nativeCalls.Count >= MaxStreamingToolCalls)
                throw OmnixException.Provider(_providerDisplayName +
                    " returned too many tool calls; response rejected.");
            nativeCalls.Add(call);
        }

        // Absent/null arguments mean "{}"; a PRESENT scalar (42, true)
        // is malformed protocol, not an executable empty-args call:
        // ToolArgumentsJson returns null for both, and "?? {}" then ran
        // the tool argument-less. The sentinel routes it to the gateway
        // protocol-repair turn like other malformed native arguments.
        private static string ArgumentText(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return "{}";
            return ProviderProtocol.ToolArgumentsJson(token) ??
                "__MALFORMED_NATIVE_TOOL_ARGUMENTS__";
        }

        private static List<ProviderToolCall> ParseOpenAiNonStreamingToolCalls(JObject root)
        {
            var result = new List<ProviderToolCall>();
            var calls = root.SelectToken("choices[0].message.tool_calls") as JArray;
            // An empty / non-object tool_calls array beside a real
            // legacy function_call (weak gateways emit both shapes)
            // must not shadow the call that actually carries work.
            if (calls != null && calls.OfType<JObject>().Any())
            {
                foreach (JObject call in calls.OfType<JObject>())
                {
                    // Same cap as streaming: a non-streaming body must not
                    // smuggle unbounded tool calls past AddNativeCall.
                    if (result.Count >= MaxStreamingToolCalls)
                        throw OmnixException.Provider("Provider returned too many tool calls; response rejected.");
                    string id = BoundedLabel(ProviderProtocol.SafeString(call["id"])) ?? "";
                    string name = BoundedLabel(ProviderProtocol.SafeString(call.SelectToken("function.name"))) ?? "";
                    string args = ProviderProtocol
                        .ToolArgumentsJsonOrMalformed(
                            call.SelectToken("function.arguments"));
                    result.Add(DecodeProviderToolCall(id, name, args));
                }
            }
            else
            {
                var legacy = root.SelectToken("choices[0].message.function_call") as JObject;
                if (legacy != null)
                    result.Add(DecodeProviderToolCall("",
                        ProviderProtocol.SafeString(legacy["name"]) ?? "",
                        ProviderProtocol.ToolArgumentsJsonOrMalformed(
                            legacy["arguments"])));
            }
            return result;
        }

        private static List<ProviderToolCall> ParseAnthropicNonStreamingToolCalls(JObject root)
        {
            var result = new List<ProviderToolCall>();
            foreach (JObject part in (root["content"] as JArray ?? new JArray()).OfType<JObject>())
            {
                if (!string.Equals(ProviderProtocol.SafeString(part["type"]), "tool_use", StringComparison.OrdinalIgnoreCase)) continue;
                if (result.Count >= MaxStreamingToolCalls)
                    throw OmnixException.Provider("Provider returned too many tool calls; response rejected.");
                string id = BoundedLabel(ProviderProtocol.SafeString(part["id"])) ?? "";
                string name = BoundedLabel(ProviderProtocol.SafeString(part["name"])) ?? "";
                // NativeToolArgumentsJson, not ToString: a weak proxy
                // sending input as a JSON string got it re-quoted
                // and the wrapper decode failed; scalar/array input
                // is malformed, never silently {}.
                string args = ProviderProtocol.NativeToolArgumentsJson(part["input"]);
                result.Add(DecodeProviderToolCall(id, name, args));
            }
            return result;
        }

        private static List<ProviderToolCall> MaterializeStreamingCalls(
            List<StreamingToolAccumulator> ordered)
        {
            var result = new List<ProviderToolCall>();
            // index is the position in the tool_calls array: when
            // every call carries a distinct index, materialise in
            // index order even if index 1 streamed before index 0.
            // Duplicate indices are sequential index reuse, where
            // arrival order is the only correct order.
            var sequence = ordered;
            if (ordered.Count > 1 &&
                ordered.All(a => a.Index.HasValue) &&
                ordered.Select(a => a.Index.Value).Distinct().Count() ==
                    ordered.Count)
                sequence = ordered.OrderBy(a => a.Index.Value).ToList();
            foreach (var a in sequence)
            {
                string args = a.Arguments.Length > 0
                    ? a.Arguments.ToString() : a.AnthropicInput.Result;
                // Empty placeholder delta ({"tool_calls":[{}]}):
                // no id, name or arguments is not a call; a spurious
                // empty-name call also blocked EOF text acceptance.
                if (string.IsNullOrEmpty(a.Id) &&
                    string.IsNullOrEmpty(a.Name) &&
                    string.IsNullOrWhiteSpace(args))
                    continue;
                result.Add(DecodeProviderToolCall(a.Id, a.Name, args));
            }
            return result;
        }

        private string _configuredModel;
        // Output-cap parameter name learned per endpoint+model in
        // ProviderProtocol (newer OpenAI models require
        // max_completion_tokens): Custom/AgentRouter create a fresh
        // client per send, so an instance flag was forgotten every
        // request and each one re-earned the 400 + resend. Same
        // selected model, same cap value, only the name changes.

        // NVIDIA hosted endpoints prefill slowly with OMNIX's full
        // prompt/history and some models generate unboundedly without
        // an output cap (Ali: every NVIDIA model timed out). Compact
        // payload + explicit max_tokens; model selection unchanged.
        internal bool IsNvidia
        {
            get
            {
                if (string.Equals(_providerDisplayName, "NVIDIA",
                        StringComparison.OrdinalIgnoreCase))
                    return true;
                Uri uri;
                return Uri.TryCreate(_baseUrl ?? "", UriKind.Absolute, out uri) &&
                    (string.Equals(uri.Host, "integrate.api.nvidia.com",
                        StringComparison.OrdinalIgnoreCase) ||
                     uri.Host.EndsWith(".nvidia.com", StringComparison.OrdinalIgnoreCase));
            }
        }
        internal const int NvidiaMaxTokens = 2048;

        public void SetModel(string model)
        {
            _configuredModel = model;
        }

        public string BuildPayload(ChatRequest request, bool stream)
        {
            request = ChatRequestBudgeter.Apply(request, IsNvidia);
            if (_mode == CustomApiMode.Gemini) return BuildGeminiPayload(request);

            var messages = new JArray();
            if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
                messages.Add(new JObject { { "role", "system" }, { "content", request.SystemPrompt } });
            if (request.History != null)
                foreach (var t in request.History)
                    if (t != null && !ProviderProtocol.IsEmptyTurn(t.Text, t.HasImages))
                        messages.Add(BuildMessage(t));
            if (request.UserTurn != null &&
                !ProviderProtocol.IsEmptyTurn(request.UserTurn.Text, request.UserTurn.HasImages))
                messages.Add(BuildMessage(request.UserTurn));

            var payload = new JObject
            {
                { "model", _configuredModel ?? "default" },
                { "messages", messages },
                { "stream", stream }
            };

            string capParameter = ProviderProtocol.UseMaxCompletionTokens(
                    _baseUrl, _configuredModel)
                ? "max_completion_tokens" : "max_tokens";
            if (IsNvidia && !_anthropic)
                payload[capParameter] = NvidiaMaxTokens;
            // Probe output cap (speed lane): bounds rambling prose. It
            // may only tighten the NVIDIA cap, never raise it back to a
            // value that times the hosted endpoint out, and no caller
            // value reaches the wire unclamped.
            if (request.MaxOutputTokens > 0 && !_anthropic)
                payload[capParameter] = Math.Min(
                    Math.Min(request.MaxOutputTokens, 65536),
                    IsNvidia ? NvidiaMaxTokens : 65536);

            if (request.UseNativeTools)
            {
                // Per-tool typed schemas (ToolSchemas), one function per
                // whitelisted tool. Parallel calls are disabled where the
                // dialect supports it: OMNIX executes one verified Office
                // operation at a time, and a parallel batch only costs a
                // counted repair turn. Gateways that reject the schema or
                // the parallel flag fall back to the text protocol in
                // SendAsync only when the 400/422 body blames the tool
                // declarations (native_tools_unsupported) and no partial
                // output was emitted yet.
                if (_anthropic)
                {
                    payload["tools"] = ToolSchemas.BuildAnthropicTools(request.NativeToolNames);
                    payload["tool_choice"] = new JObject
                    {
                        { "type", "auto" },
                        { "disable_parallel_tool_use", true }
                    };
                }
                else
                {
                    payload["tools"] = ToolSchemas.BuildOpenAiTools(request.NativeToolNames);
                    payload["tool_choice"] = "auto";
                    payload["parallel_tool_calls"] = false;
                }
            }

            if (_anthropic)
            {
                payload["max_tokens"] = request.MaxOutputTokens > 0
                    ? Math.Min(request.MaxOutputTokens, 65536) : 4096;
                if (!string.IsNullOrWhiteSpace(request.SystemPrompt)) payload["system"] = request.SystemPrompt;
                var converted = new JArray();
                foreach (JObject message in messages)
                {
                    if ((string)message["role"] == "system") continue;
                    var parts = message["content"] as JArray;
                    if (parts != null)
                        foreach (JObject part in parts)
                            if ((string)part["type"] == "image_url")
                            {
                                string url = (string)part.SelectToken("image_url.url");
                                part.Remove("image_url");
                                part["type"] = "image";
                                part["source"] = new JObject { { "type", "base64" }, { "media_type", "image/png" }, { "data", url.Substring(url.IndexOf(',') + 1) } };
                            }
                    AddMergedAnthropic(converted, message);
                }
                // Anthropic requires the first message to be user; a bounded
                // history tail can legitimately start with an assistant turn.
                if (converted.Count == 0 ||
                    (string)((JObject)converted[0])["role"] != "user")
                    converted.Insert(0, new JObject
                    {
                        { "role", "user" },
                        { "content", "(conversation continues)" }
                    });
                payload["messages"] = converted;
            }
            return payload.ToString(Formatting.None);
        }

        // Anthropic also requires alternating roles; consecutive same-role
        // turns (e.g. a retained failed user turn plus the new one) merge.
        private static void AddMergedAnthropic(JArray converted, JObject message)
        {
            if (converted.Count > 0)
            {
                var last = (JObject)converted[converted.Count - 1];
                if ((string)last["role"] == (string)message["role"])
                {
                    var lastParts = last["content"] as JArray;
                    var parts = message["content"] as JArray;
                    if (lastParts == null && parts == null)
                    {
                        last["content"] = ((string)last["content"] ?? "") + "\n" +
                                          ((string)message["content"] ?? "");
                        return;
                    }
                    var merged = new JArray();
                    if (lastParts != null) foreach (var part in lastParts) merged.Add(part.DeepClone());
                    else if (!string.IsNullOrEmpty((string)last["content"]))
                        merged.Add(new JObject { { "type", "text" }, { "text", (string)last["content"] } });
                    if (parts != null) foreach (var part in parts) merged.Add(part.DeepClone());
                    else if (!string.IsNullOrEmpty((string)message["content"]))
                        merged.Add(new JObject { { "type", "text" }, { "text", (string)message["content"] } });
                    if (merged.Count == 0)
                        merged.Add(new JObject { { "type", "text" }, { "text", "(empty message)" } });
                    last["content"] = merged;
                    return;
                }
            }
            converted.Add(message);
        }

        private string BuildGeminiPayload(ChatRequest request)
        {
            var contents = new JArray();
            var turns = new List<ChatTurn>();
            if (request.History != null) turns.AddRange(request.History);
            if (request.UserTurn != null) turns.Add(request.UserTurn);
            foreach (var turn in turns)
            {
                if (turn == null || turn.Role == ChatRole.System) continue;
                var parts = new JArray();
                if (!string.IsNullOrEmpty(turn.Text))
                    parts.Add(new JObject { { "text", turn.Text } });
                if (turn.HasImages)
                    foreach (var img in turn.Images.Where(i => i != null && i.PngBytes != null && i.PngBytes.Length > 0))
                    {
                        if (img.PngBytes.Length > MaxImageBytes)
                            throw OmnixException.Model("Image attachment exceeds the 20 MB OMNIX safety limit.");
                        parts.Add(new JObject { { "inlineData", new JObject
                            { { "mimeType", "image/png" }, { "data", Convert.ToBase64String(img.PngBytes) } } } });
                    }
                // Gemini rejects empty text parts; an empty turn carries
                // nothing, so drop it (the placeholder below covers the
                // all-empty conversation).
                if (parts.Count == 0) continue;
                string role = turn.Role == ChatRole.Assistant ? "model" : "user";
                // Gemini contents must alternate and start with user.
                if (contents.Count > 0 &&
                    (string)((JObject)contents[contents.Count - 1])["role"] == role)
                {
                    var lastParts = (JArray)((JObject)contents[contents.Count - 1])["parts"];
                    foreach (var part in parts) lastParts.Add(part.DeepClone());
                }
                else
                {
                    contents.Add(new JObject
                    {
                        { "role", role },
                        { "parts", parts }
                    });
                }
            }
            if (contents.Count == 0 ||
                (string)((JObject)contents[0])["role"] != "user")
                contents.Insert(0, new JObject
                {
                    { "role", "user" },
                    { "parts", new JArray(new JObject { { "text", "(conversation continues)" } }) }
                });
            var payload = new JObject { { "contents", contents } };
            if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
                payload["systemInstruction"] = new JObject
                    { { "parts", new JArray(new JObject { { "text", request.SystemPrompt } }) } };
            if (request.UseNativeTools)
                payload["tools"] = new JArray(new JObject
                {
                    { "functionDeclarations", ToolSchemas.BuildGeminiTools(request.NativeToolNames) }
                });
            if (request.MaxOutputTokens > 0)
                payload["generationConfig"] = new JObject
                {
                    { "maxOutputTokens", Math.Min(request.MaxOutputTokens, 65536) }
                };
            return payload.ToString(Formatting.None);
        }

        public async Task<ChatResponse> SendAsync(ChatRequest request, string apiKey, string model,
            Action<string> onDelta, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(model))
                throw OmnixException.Model("Select a model for " + _providerDisplayName +
                    " first (no model is selected; OMNIX never picks one automatically).");
            _configuredModel = model.Trim();
            bool stream = onDelta != null;
            // ANY delta vetoes a fallback resend, including the empty
            // heartbeat emitted for reasoning/tool-only chunks: the
            // provider is already generating and the attempt counted.
            bool sawChunk = false;
            Action<string> tracked = onDelta == null ? (Action<string>)null
                : part => { if (part == null || part.Length > 0) sawChunk = true; onDelta(part); };
            // Two known rejections can stack (output-cap name AND
            // native tool schema): apply each fallback at most once,
            // in whichever order the provider reports them, instead
            // of fixing the first and dying on the second. An empty
            // heartbeat delta is not output and must not block the
            // resend (net1207 sawDelta rule).
            bool capRenamed = false;
            bool toolsDropped = false;
            ChatRequest effective = request;
            while (true)
            {
                try
                {
                    string body = BuildPayload(effective, stream);
                    return await SendRawAsync(body, apiKey, tracked, ct).ConfigureAwait(false);
                }
                catch (OmnixException ex)
                {
                    if (sawChunk) throw;
                    if (!capRenamed && !_anthropic &&
                        _mode != CustomApiMode.Gemini &&
                        ProviderProtocol.ProviderCategory(ex.TechnicalDetails) ==
                            "max_tokens_unsupported")
                    {
                        capRenamed = true;
                        bool useCompletion = !ProviderProtocol
                            .UseMaxCompletionTokens(_baseUrl, _configuredModel);
                        ProviderProtocol.LearnMaxCompletionTokens(
                            _baseUrl, _configuredModel, useCompletion);
                        Logger.Gateway("Provider rejected the output-cap parameter name; resending with " +
                            (useCompletion ? "max_completion_tokens" : "max_tokens") +
                            ". provider=" + _providerDisplayName);
                        continue;
                    }
                    if (!toolsDropped && effective != null &&
                        effective.UseNativeTools && IsNativeToolSchemaRejection(ex))
                    {
                        toolsDropped = true;
                        Logger.Gateway("Provider rejected native tool schema; retrying this provider turn with OMNIX text-protocol fallback. provider=" +
                                       _providerDisplayName + "; category=native_tools_unsupported");
                        effective = new ChatRequest
                        {
                            SystemPrompt = effective.SystemPrompt,
                            History = effective.History,
                            UserTurn = effective.UserTurn,
                            UseNativeTools = false,
                            MaxOutputTokens = effective.MaxOutputTokens,
                            NativeToolNames = effective.NativeToolNames
                        };
                        continue;
                    }
                    throw;
                }
            }
        }

        private static bool IsNativeToolSchemaRejection(OmnixException ex)
        {
            return ex != null && ex.Code == ErrorCode.PROVIDER_ERROR &&
                   ProviderProtocol.IsNativeToolRejectionDetails(ex.TechnicalDetails);
        }

        public async Task<ChatResponse> SendRawAsync(string jsonBody, string apiKey,
            Action<string> onDelta, CancellationToken ct)
        {
            try
            {
                using (var client = CreateClient(null))
                using (var req = new HttpRequestMessage(HttpMethod.Post, ProviderProtocol.ChatEndpoint(_mode, _baseUrl, _configuredModel, onDelta != null)))
                {
                    ApplyHeaders(req, apiKey);

                    req.Content = new StringContent(jsonBody ?? "{}", Encoding.UTF8, "application/json");
                    using (var response = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            string err = await SseLineReader.ReadErrorBodyAsync(response, ct).ConfigureAwait(false);
                            throw HttpStatusMapper.Map((int)response.StatusCode, err, _providerDisplayName,
                                RetryAfterSeconds(response));
                        }

                        var sb = new StringBuilder();
                        var nativeCalls = new List<ProviderToolCall>();
                        string model = _configuredModel;
                        string finishReason = null;
                        int httpStatus = (int)response.StatusCode;
                        int reasoningChars = 0;
                        int promptTokens = 0, completionTokens = 0;

                        // Some compatible gateways return JSON even when stream=true.
                        string mediaType = response.Content.Headers.ContentType != null
                            ? response.Content.Headers.ContentType.MediaType : null;
                        if (ProviderProtocol.IsHtmlContentType(mediaType))
                            throw OmnixException.Provider(_providerDisplayName +
                                " returned an HTML page instead of an API response (proxy or login page?). Check the endpoint URL." +
                                "; category=unexpected_html_response; provider_response_body=REDACTED");
                        // Media type first: SSE despite stream:false
                        // (probe) and NDJSON chunks keep their answer;
                        // unknown labels keep the requested shape.
                        string bodyKind = ProviderProtocol.ClassifyResponseBody(
                            mediaType, onDelta != null);
                        if (bodyKind == "json")
                        {
                            string full = await SseLineReader.ReadBodyBoundedAsync(response.Content, MaxJsonBodyBytes, ct).ConfigureAwait(false);
                            if (ProviderProtocol.LooksLikeHtmlBody(full))
                                throw OmnixException.Provider(_providerDisplayName +
                                    " returned an HTML page instead of an API response (proxy or login page?). Check the endpoint URL." +
                                    "; category=unexpected_html_response; provider_response_body=REDACTED");
                            var root = ProviderProtocol.ParseObjectBounded(full);
                            // 200-with-error-body (routers): keep the
                            // embedded 402/429/... category instead of
                            // collapsing into empty_response.
                            int? embeddedStatus = ProviderProtocol.EmbeddedErrorStatus(root);
                            if (embeddedStatus.HasValue)
                                throw HttpStatusMapper.Map(embeddedStatus.Value,
                                    root["error"] != null ? root["error"].ToString(Formatting.None) : "",
                                    _providerDisplayName,
                                    ProviderProtocol.EmbeddedRetryAfterSeconds(root));
                            if (ProviderProtocol.HasEmbeddedError(root))
                                throw OmnixException.Provider(_providerDisplayName +
                                    " returned an embedded error with no recognizable status." +
                                    "; category=embedded_error; provider_response_body=REDACTED");
                            model = BoundedLabel(ProviderProtocol.SafeString(root.SelectToken("model"))) ?? model;
                            finishReason = ProviderProtocol.ExtractFinishReason(root);
                            int? usagePrompt, usageCompletion;
                            ProviderProtocol.ExtractUsage(root, out usagePrompt, out usageCompletion);
                            if (usagePrompt.HasValue) promptTokens = usagePrompt.Value;
                            if (usageCompletion.HasValue) completionTokens = usageCompletion.Value;
                            string reasoningText = ProviderProtocol.ExtractReasoningText(
                                root.SelectToken("choices[0].message"));
                            if (reasoningText != null)
                                reasoningChars += reasoningText.Length;
                            string text;
                            if (_mode == CustomApiMode.Gemini)
                            {
                                text = ProviderProtocol.ParseGeminiText(root);
                                foreach (var call in ProviderProtocol.ParseGeminiFunctionCalls(root))
                                    AddNativeCall(nativeCalls, DecodeProviderToolCall("", call.Key, call.Value));
                            }
                            else if (_anthropic)
                            {
                                text = string.Concat((root["content"] as JArray ?? new JArray())
                                    .OfType<JObject>()
                                    .Where(x => string.Equals(ProviderProtocol.SafeString(x["type"]), "text", StringComparison.OrdinalIgnoreCase))
                                    .Select(x => ProviderProtocol.SafeString(x["text"]) ?? ""));
                                reasoningChars += (root["content"] as JArray ?? new JArray())
                                    .OfType<JObject>()
                                    .Where(x => string.Equals(ProviderProtocol.SafeString(x["type"]), "thinking", StringComparison.OrdinalIgnoreCase))
                                    .Sum(x => (ProviderProtocol.SafeString(x["thinking"]) ?? "").Length);
                                nativeCalls.AddRange(ParseAnthropicNonStreamingToolCalls(root));
                            }
                            else
                            {
                                text = ProviderProtocol.ExtractOpenAiContent(
                                    root.SelectToken("choices[0].message.content"));
                                if (string.IsNullOrEmpty(text))
                                    // A refusal is the model's answer, not
                                    // an empty response.
                                    text = ProviderProtocol.SafeString(
                                        root.SelectToken("choices[0].message.refusal")) ?? "";
                                nativeCalls.AddRange(ParseOpenAiNonStreamingToolCalls(root));
                            }

                            if (text.Length > MaxAssistantChars)
                                throw OmnixException.Provider(_providerDisplayName + " returned an over-sized assistant response.");
                            sb.Append(text);
                            if (onDelta != null && !string.IsNullOrEmpty(text)) onDelta(text);
                        }
                        else
                        {
                            bool sawNativeToolCalls = false;
                            Action<string> emitDelta = onDelta ?? (part => { });
                            var accumulators = new Dictionary<string, StreamingToolAccumulator>();
                            var orderedAccumulators = new List<StreamingToolAccumulator>();
                            var tracker = new ProviderStreamTracker();
                            // NDJSON dialect (application/x-ndjson /
                            // jsonl): bare JSON lines, no data: prefix.
                            bool ndjson = mediaType != null &&
                                (mediaType.IndexOf("ndjson",
                                     StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 mediaType.IndexOf("jsonl",
                                     StringComparison.OrdinalIgnoreCase) >= 0);
                            using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                            {
                                foreach (string data in (ndjson || bodyKind == "ndjson")
                                    ? SseLineReader.ReadNdjsonLines(stream, ct,
                                        () => emitDelta(""))
                                    : SseLineReader.ReadDataLines(stream, ct,
                                        () => emitDelta("")))
                                {
                                    JObject chunk;
                                    var streamEvent = tracker.Observe(data, out chunk);
                                    if (streamEvent == ProviderStreamEvent.Error ||
                                        streamEvent == ProviderStreamEvent.Malformed)
                                    {
                                        if (tracker.LastErrorStatus.HasValue)
                                            throw HttpStatusMapper.Map(tracker.LastErrorStatus.Value,
                                                "", _providerDisplayName,
                                                tracker.LastRetryAfterSeconds);
                                        throw OmnixException.Provider(_providerDisplayName + ": " +
                                            tracker.LastError + "." +
                                            "; category=" + (streamEvent == ProviderStreamEvent.Error
                                                ? "stream_error" : "stream_malformed") +
                                            "; provider_response_body=REDACTED");
                                    }
                                    if (chunk == null) break; // [DONE]
                                    // Anthropic ping keepalive: liveness
                                    // only. Counting it as a real chunk
                                    // vetoed retry after a drop that
                                    // happened before any generation.
                                    if (string.Equals(
                                            ProviderProtocol.SafeString(chunk["type"]),
                                            "ping", StringComparison.OrdinalIgnoreCase))
                                    {
                                        onDelta("");
                                        continue;
                                    }
                                    // Chunk activity: tool-call and
                                    // reasoning deltas are provider life
                                    // even with no visible text. Null
                                    // delta = real chunk (vetoes resend);
                                    // "" is keepalive liveness only.
                                    emitDelta(null);

                                    model = BoundedLabel(ProviderProtocol.SafeString(chunk.SelectToken("model"))) ?? model;
                                    int? chunkPrompt, chunkCompletion;
                                    ProviderProtocol.ExtractUsage(chunk, out chunkPrompt, out chunkCompletion);
                                    // Cumulative counts never shrink:
                                    // a later cache-only usage chunk
                                    // must not overwrite the real total.
                                    if (chunkPrompt.HasValue) promptTokens = Math.Max(promptTokens, chunkPrompt.Value);
                                    if (chunkCompletion.HasValue) completionTokens = Math.Max(completionTokens, chunkCompletion.Value);
                                    string reasoningDelta = ProviderProtocol.ExtractReasoningText(
                                        chunk.SelectToken("choices[0].delta")) ??
                                        // Anthropic thinking_delta: delta.thinking
                                        ProviderProtocol.SafeString(chunk.SelectToken("delta.thinking"));
                                    if (reasoningDelta != null)
                                        reasoningChars += reasoningDelta.Length;

                                    if (_mode == CustomApiMode.Gemini)
                                    {
                                        string delta = ProviderProtocol.ParseGeminiText(chunk);
                                        if (!string.IsNullOrEmpty(delta))
                                        {
                                            if (sb.Length + delta.Length > MaxAssistantChars)
                                                throw OmnixException.Provider(_providerDisplayName + " streamed an over-sized assistant response.");
                                            sb.Append(delta);
                                            emitDelta(delta);
                                        }
                                        // Dedupe repeats ACROSS chunks (a
                                        // gateway re-emitting the call in
                                        // its final chunk executed it
                                        // twice), never within one chunk:
                                        // two identical parallel calls in
                                        // one chunk are two calls.
                                        var priorGeminiCalls = new List<ProviderToolCall>(nativeCalls);
                                        foreach (var call in ProviderProtocol.ParseGeminiFunctionCalls(chunk))
                                        {
                                            var decoded = DecodeProviderToolCall("", call.Key, call.Value);
                                            // Custom Gemini endpoints repeat
                                            // the same functionCall part in a
                                            // later/final chunk; the dedicated
                                            // adapter dedupes identical
                                            // name+args, this path executed
                                            // the duplicate (or burned a
                                            // repair round on it). Snapshot
                                            // check: within-chunk identical
                                            // parallel calls stay two calls.
                                            bool duplicate = false;
                                            foreach (var existing in priorGeminiCalls)
                                                if (string.Equals(existing.Name, decoded.Name, StringComparison.Ordinal) &&
                                                    string.Equals(existing.ArgumentsJson, decoded.ArgumentsJson, StringComparison.Ordinal))
                                                { duplicate = true; break; }
                                            if (!duplicate)
                                                AddNativeCall(nativeCalls, decoded);
                                        }
                                    }
                                    else if (_anthropic)
                                    {
                                        string type = ProviderProtocol.SafeString(chunk["type"]) ?? "";
                                        // Index-less Anthropic dialect: a
                                        // block start opens a new call
                                        // (by id when present), a delta
                                        // continues the most recent one.
                                        // Defaulting both to slot 0 spliced
                                        // the second tool call into the
                                        // first call's arguments.
                                        int? index = ProviderProtocol.SafeInt(chunk["index"]);
                                        if (type == "content_block_start" &&
                                            string.Equals(ProviderProtocol.SafeString(chunk.SelectToken("content_block.type")), "tool_use", StringComparison.OrdinalIgnoreCase))
                                        {
                                            string blockId = BoundedLabel(ProviderProtocol.SafeString(chunk.SelectToken("content_block.id")));
                                            var acc = AccumulatorForDelta(accumulators, orderedAccumulators, index, blockId, forceNew: true, hasName: true);
                                            acc.Id = MergeLabel(acc.Id, BoundedLabel(ProviderProtocol.SafeString(chunk.SelectToken("content_block.id"))));
                                            acc.Name = MergeLabel(acc.Name, BoundedLabel(ProviderProtocol.SafeString(chunk.SelectToken("content_block.name"))));
                                            // Seed only: if input_json_delta
                                            // fragments follow (the spec
                                            // path, and proxies repeating
                                            // the full input as deltas),
                                            // they alone are the arguments;
                                            // appending both duplicated
                                            // the JSON object.
                                            acc.AnthropicInput.SeedFromBlockStart(
                                                chunk.SelectToken("content_block.input"));
                                        }
                                        else if (type == "content_block_start" &&
                                                 string.Equals(ProviderProtocol.SafeString(chunk.SelectToken("content_block.type")), "text", StringComparison.OrdinalIgnoreCase))
                                        {
                                            // Some Anthropic-compatible gateways
                                            // put the first text fragment in the
                                            // block start instead of a delta;
                                            // dropping it lost the answer's head.
                                            string initial = ProviderProtocol.SafeString(chunk.SelectToken("content_block.text"));
                                            if (!string.IsNullOrEmpty(initial))
                                            {
                                                if (sb.Length + initial.Length > MaxAssistantChars)
                                                    throw OmnixException.Provider(_providerDisplayName + " streamed an over-sized assistant response.");
                                                sb.Append(initial);
                                                onDelta(initial);
                                            }
                                        }
                                        else if (type == "content_block_start" &&
                                                 string.Equals(ProviderProtocol.SafeString(chunk.SelectToken("content_block.type")), "thinking", StringComparison.OrdinalIgnoreCase))
                                        {
                                            string initialThinking = ProviderProtocol.SafeString(chunk.SelectToken("content_block.thinking"));
                                            if (initialThinking != null)
                                                reasoningChars += initialThinking.Length;
                                        }
                                        else if (type == "content_block_delta" &&
                                                 string.Equals(ProviderProtocol.SafeString(chunk.SelectToken("delta.type")), "input_json_delta", StringComparison.OrdinalIgnoreCase))
                                        {
                                            var acc = AccumulatorForDelta(accumulators, orderedAccumulators, index, null);
                                            string partial = ProviderProtocol.SafeString(chunk.SelectToken("delta.partial_json"));
                                            if (!string.IsNullOrEmpty(partial) &&
                                                (acc.AnthropicInput.ExceedsCapWith(partial, MaxToolArgumentChars) ||
                                                 acc.AnthropicInput.WouldExceed(partial, MaxToolArgumentChars)))
                                                throw OmnixException.Provider(_providerDisplayName +
                                                    " streamed over-sized tool arguments; response rejected.");
                                            acc.AnthropicInput.AppendDelta(partial);
                                        }

                                        // Block-start initial text is appended
                                        // in its branch above; only real
                                        // deltas append here (re-reading the
                                        // block start doubled the head).
                                        string delta = type == "content_block_start"
                                            ? null
                                            : ProviderProtocol.SafeString(chunk.SelectToken("delta.text"));
                                        if (!string.IsNullOrEmpty(delta))
                                        {
                                            if (sb.Length + delta.Length > MaxAssistantChars)
                                                throw OmnixException.Provider(_providerDisplayName + " streamed an over-sized assistant response.");
                                            sb.Append(delta);
                                            emitDelta(delta);
                                        }
                                    }
                                    else
                                    {
                                        // Weak gateways stream the
                                        // whole-message shape inside SSE
                                        // (choices[0].message.*): the
                                        // tracker accepts it as terminal
                                        // payload, so consume it instead
                                        // of reporting empty_response.
                                        bool messageShape =
                                            chunk.SelectToken("choices[0].delta") == null &&
                                            chunk.SelectToken("choices[0].message") != null;
                                        var toolDeltas = chunk.SelectToken("choices[0].delta.tool_calls") as JArray;
                                        if (toolDeltas == null)
                                        {
                                            var single = chunk.SelectToken("choices[0].delta.tool_calls") as JObject;
                                            if (single != null) toolDeltas = new JArray(single); // bare object, not a 1-element array
                                        }
                                        // Empty/non-object tool_calls beside a
                                        // real legacy function_call must not
                                        // shadow it (same rule as whole-body).
                                        if (toolDeltas != null &&
                                            toolDeltas.OfType<JObject>().Any())
                                        {
                                            sawNativeToolCalls = true;
                                            foreach (JObject toolDelta in toolDeltas.OfType<JObject>())
                                            {
                                                int? index = ProviderProtocol.SafeInt(toolDelta["index"]);
                                                string id = BoundedLabel(ProviderProtocol.SafeString(toolDelta["id"]));
                                                string name = BoundedLabel(ProviderProtocol.SafeString(toolDelta.SelectToken("function.name")));
                                                var acc = AccumulatorForDelta(accumulators, orderedAccumulators, index, id,
                                                    hasName: !string.IsNullOrEmpty(name));
                                                JToken argsToken = toolDelta.SelectToken("function.arguments");
                                                // Scalar fragment is
                                                // malformed, not absent:
                                                // dropping it executed
                                                // partial args.
                                                string args = argsToken == null ||
                                                    argsToken.Type == JTokenType.Null
                                                    ? null
                                                    : ProviderProtocol
                                                        .ToolArgumentsJsonOrMalformed(argsToken);
                                                acc.Id = MergeLabel(acc.Id, id);
                                                acc.Name = MergeLabel(acc.Name, name);
                                                // String fragments accumulate
                                                // across deltas; a whole-object
                                                // arguments value replaces any
                                                // partial text (gateway dialect).
                                                // Only an object/array is a
                                                // cumulative snapshot that
                                                // replaces; a scalar fragment
                                                // (123) wiped real args to {}.
                                                if (argsToken != null &&
                                                    (argsToken.Type == JTokenType.Object ||
                                                     argsToken.Type == JTokenType.Array))
                                                    acc.Arguments.Length = 0;
                                                AppendToolArguments(acc, args);
                                            }
                                        }
                                        else if (!sawNativeToolCalls)
                                        {
                                            // Empty tool_calls:[] beside a
                                            // legacy function_call must not
                                            // swallow it; once the native
                                            // dialect appeared, a legacy
                                            // echo is a duplicate, not a call.
                                            var legacy = chunk.SelectToken("choices[0].delta.function_call") as JObject;
                                            if (legacy != null)
                                            {
                                                var acc = AccumulatorForDelta(accumulators, orderedAccumulators, 0, null);
                                                string name = BoundedLabel(ProviderProtocol.SafeString(legacy["name"]));
                                                JToken legacyArgs = legacy["arguments"];
                                                string args = legacyArgs == null ||
                                                    legacyArgs.Type == JTokenType.Null
                                                    ? null
                                                    : ProviderProtocol
                                                        .ToolArgumentsJsonOrMalformed(
                                                            legacyArgs);
                                                acc.Name = MergeLabel(acc.Name, name);
                                                // Same rule as tool_calls above: an
                                                // object-form value is cumulative,
                                                // so it replaces the buffer; the
                                                // legacy path appended it on every
                                                // delta and duplicated the JSON.
                                                if (legacyArgs != null &&
                                                    (legacyArgs.Type == JTokenType.Object ||
                                                     legacyArgs.Type == JTokenType.Array))
                                                    acc.Arguments.Length = 0;
                                                AppendToolArguments(acc, args);
                                            }
                                        }

                                        string delta = ProviderProtocol.ExtractOpenAiContent(
                                            chunk.SelectToken("choices[0].delta.content"));
                                        if (string.IsNullOrEmpty(delta))
                                            delta = ProviderProtocol.SafeString(
                                                chunk.SelectToken("choices[0].delta.refusal"));
                                        if (messageShape)
                                        {
                                            // Whole-message chunk carries
                                            // its calls complete; dedupe a
                                            // gateway repeating the final
                                            // message chunk.
                                            foreach (var call in ParseOpenAiNonStreamingToolCalls(chunk))
                                            {
                                                bool duplicate = nativeCalls.Any(existing =>
                                                    string.Equals(existing.Id, call.Id, StringComparison.Ordinal) &&
                                                    string.Equals(existing.Name, call.Name, StringComparison.Ordinal) &&
                                                    string.Equals(existing.ArgumentsJson, call.ArgumentsJson, StringComparison.Ordinal));
                                                if (!duplicate)
                                                    AddNativeCall(nativeCalls, call);
                                            }
                                            if (string.IsNullOrEmpty(delta))
                                                delta = ProviderProtocol.ExtractOpenAiContent(
                                                    chunk.SelectToken("choices[0].message.content")) ??
                                                    ProviderProtocol.SafeString(
                                                        chunk.SelectToken("choices[0].message.refusal"));
                                        }
                                        if (!string.IsNullOrEmpty(delta))
                                        {
                                            if (sb.Length + delta.Length > MaxAssistantChars)
                                                throw OmnixException.Provider(_providerDisplayName + " streamed an over-sized assistant response.");
                                            sb.Append(delta);
                                            emitDelta(delta);
                                        }
                                    }
                                }
                            }
                            finishReason = tracker.FinishReason;
                            nativeCalls.AddRange(MaterializeStreamingCalls(orderedAccumulators));
                            if (!tracker.IsComplete)
                            {
                                // Strict-terminal-marker risk: some
                                // compatible gateways close a clean
                                // plain-text stream with no [DONE] /
                                // finish_reason. Accept that text flagged
                                // eof_unverified instead of discarding it
                                // and burning a counted retry; tool calls
                                // and tool-protocol text stay strict
                                // (ProviderProtocol policy + tests).
                                if (ProviderProtocol.ShouldAcceptEofWithoutTerminal(
                                        sb.ToString(), nativeCalls.Count > 0))
                                {
                                    // A finish reason already seen (Anthropic
                                    // stop_reason on message_delta before a
                                    // dropped message_stop) is knowledge, not
                                    // absence: overwriting length/refusal
                                    // with eof_unverified hid the truncation.
                                    if (finishReason == null ||
                                        finishReason == ProviderProtocol.FinishStop ||
                                        finishReason == ProviderProtocol.FinishToolCalls)
                                        finishReason = ProviderProtocol.FinishEofUnverified;
                                    Logger.Gateway("Provider stream ended at clean EOF without terminal marker; accepting plain-text response as eof_unverified. provider=" +
                                                   _providerDisplayName);
                                }
                                else
                                    throw OmnixException.Provider(_providerDisplayName +
                                        " stream ended before completion (truncated response). " +
                                        tracker.IncompleteText(false) +
                                        "; category=stream_truncated; provider_response_body=REDACTED");
                            }
                        }

                        if (sb.Length == 0 && nativeCalls.Count == 0 &&
                            finishReason != ProviderProtocol.FinishContentFilter &&
                            finishReason != ProviderProtocol.FinishLength &&
                            finishReason != ProviderProtocol.FinishPauseTurn &&
                            finishReason != ProviderProtocol.FinishError)
                            throw OmnixException.Provider(_providerDisplayName +
                                " returned no assistant text or tool calls. Check the model and endpoint protocol." +
                                "; category=empty_response; provider_response_body=REDACTED");

                        if (nativeCalls.Count > 0)
                            Logger.Gateway("Provider response contains native tool call(s): count=" + nativeCalls.Count +
                                           "; provider=" + _providerDisplayName);

                        return new ChatResponse
                        {
                            Text = sb.ToString(),
                            Model = model,
                            FinishReason = finishReason,
                            HttpStatus = httpStatus,
                            ReasoningChars = reasoningChars,
                            PromptTokens = promptTokens,
                            CompletionTokens = completionTokens,
                            ToolCalls = nativeCalls.Count > 0 ? nativeCalls : null
                        };
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // HttpClient.Timeout surfaces as cancellation with the
                // caller's token untouched; that is a timeout, not a cancel.
                if (!ct.IsCancellationRequested)
                    throw OmnixException.Timeout(_providerDisplayName + " request timed out.");
                throw;
            }
            catch (HttpRequestException ex)
            {
                throw OmnixException.Network(
                    ProviderProtocol.TransportErrorDetails(_providerDisplayName, ex));
            }
            catch (Exception ex) when (ex is InvalidDataException ||
                                       ex is JsonException)
            {
                // Over-sized/invalid-UTF-8 body or stream, or a 200
                // JSON body that does not parse: a malformed provider
                // response, not a transport failure.
                throw OmnixException.Provider(_providerDisplayName +
                    " returned a malformed or over-sized response." +
                    "; category=invalid_response; provider_response_body=REDACTED");
            }
            catch (JsonException)
            {
                // 200 with a non-JSON/truncated body: transport
                // succeeded, the payload is malformed. Labelling it
                // transport_failure lied in diagnostics and never
                // opened the circuit for a broken endpoint.
                throw OmnixException.Provider(_providerDisplayName +
                    " returned a malformed response." +
                    "; category=invalid_response; provider_response_body=REDACTED");
            }
            catch (IOException)
            {
                // Reset while reading the response/stream: the
                // request may already be billed; never resent, and
                // counted like a clean-EOF truncation.
                throw OmnixException.Provider(_providerDisplayName +
                    " response was cut off mid-stream." +
                    "; category=stream_truncated; provider_response_body=REDACTED");
            }
            catch (OmnixException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw OmnixException.Provider(
                    ProviderProtocol.TransportErrorDetails(_providerDisplayName, ex));
            }
        }

        public async Task<IReadOnlyList<string>> ListModelsAsync(string apiKey, CancellationToken ct)
        {
            // Overall deadline across all pages: a per-page timeout alone
            // allowed 50 pages x 20s of hanging Load Models. User Stop
            // (ct) stays a cancel; deadline expiry is a timeout.
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
            deadline.CancelAfter(TimeSpan.FromSeconds(60));
            CancellationToken token = deadline.Token;
            var list = new List<string>();
            try
            {
                var seenModels = new HashSet<string>(StringComparer.Ordinal);
                var cursors = new HashSet<string>(StringComparer.Ordinal);
                string cursor = null;
                string cursorParam = "after_id"; // after_id= cursor
                string geminiPageToken = null;
                var geminiTokens = new HashSet<string>(StringComparer.Ordinal);
                using (var client = CreateClient(TimeSpan.FromSeconds(20)))
                for (int page = 0; page < 50; page++)
                {
                    string url = _baseUrl + "/models" + (cursor == null ? "" : "?" + cursorParam + "=" + Uri.EscapeDataString(cursor));
                    if (_mode == CustomApiMode.Gemini)
                        url = _baseUrl + "/models?pageSize=1000" +
                            (geminiPageToken == null ? ""
                                : "&pageToken=" + Uri.EscapeDataString(geminiPageToken));
                    if (_catalogPath != null)
                    {
                        url = new Uri(new Uri(_baseUrl + "/"), _catalogPath).AbsoluteUri;
                        if (_pagedCatalog)
                            url += (url.IndexOf('?') >= 0 ? "&page=" : "?page=") + (page + 1);
                        else if (cursor != null)
                            // Cursor pagination must survive a custom
                            // catalog path; rebuilding the URL without
                            // after_id refetched page 1 and silently
                            // returned it as the whole catalog.
                            url += (url.IndexOf('?') >= 0 ? "&after_id=" : "?after_id=") +
                                Uri.EscapeDataString(cursor);
                    }
                    using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        ApplyHeaders(req, apiKey);
                        using (var response = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
                        {
                            if (!response.IsSuccessStatusCode)
                            {
                                string err = await SseLineReader.ReadErrorBodyAsync(response, token).ConfigureAwait(false);
                                throw HttpStatusMapper.Map((int)response.StatusCode, err, _providerDisplayName,
                                    RetryAfterSeconds(response));
                            }
                            string catalogMediaType =
                                response.Content.Headers.ContentType != null
                                    ? response.Content.Headers.ContentType.MediaType
                                    : null;
                            if (ProviderProtocol.IsHtmlContentType(catalogMediaType))
                                throw OmnixException.Provider(_providerDisplayName +
                                    " model catalog returned an HTML page instead of JSON (proxy or login page?). Check the endpoint URL." +
                                    "; category=unexpected_html_response; provider_response_body=REDACTED");
                            string json = await SseLineReader.ReadBodyBoundedAsync(response.Content, MaxJsonBodyBytes, token).ConfigureAwait(false);
                            if (ProviderProtocol.LooksLikeHtmlBody(json))
                                throw OmnixException.Provider(_providerDisplayName +
                                    " model catalog returned an HTML page instead of JSON (proxy or login page?). Check the endpoint URL." +
                                    "; category=unexpected_html_response; provider_response_body=REDACTED");
                            var root = ProviderProtocol.ParseObjectBounded(json);
                            int? catalogError = ProviderProtocol.EmbeddedErrorStatus(root);
                            if (catalogError.HasValue)
                                throw HttpStatusMapper.Map(catalogError.Value,
                                    root["error"] != null ? root["error"].ToString(Formatting.None) : "",
                                    _providerDisplayName,
                                    ProviderProtocol.EmbeddedRetryAfterSeconds(root));
                            if (ProviderProtocol.HasEmbeddedError(root))
                                throw OmnixException.Provider(_providerDisplayName +
                                    " model catalog returned an embedded error." +
                                    "; category=embedded_error; provider_response_body=REDACTED");
                            if (_mode == CustomApiMode.Gemini)
                            {
                                int geminiBeforePage = list.Count;
                                foreach (string id in ProviderProtocol.ParseGeminiModels(root))
                                {
                                    if (list.Count >= MaxModelCount) break;
                                    if (seenModels.Add(id)) list.Add(id);
                                }
                                // Follow nextPageToken like the dedicated
                                // Gemini adapter: returning page one only
                                // hid every later model from Settings.
                                // Empty/duplicate page: stop
                                // instead of following fresh
                                // tokens for 50 pages.
                                if (list.Count == geminiBeforePage)
                                    return list;
                                string nextToken = ProviderProtocol
                                    .FirstNonWhitespace(
                                        ProviderProtocol.SafeString(
                                            root["nextPageToken"]));
                                // Token cycle (A->B->A) must stop too,
                                // not just an immediate repeat: it
                                // burned all 50 catalog pages.
                                if (string.IsNullOrEmpty(nextToken) || nextToken.Length > 2048 ||
                                    !geminiTokens.Add(nextToken) ||
                                    list.Count >= MaxModelCount)
                                    return list;
                                geminiPageToken = nextToken;
                                continue;
                            }
                            var dataArray = root["data"] as JArray;
                            // An EMPTY data array must not shadow the
                            // fallback shapes: weak servers emit
                            // {data:[],models:[...]} (and Cloudflare's
                            // native shape is {result:[...]}), and the
                            // empty array previously returned an empty
                            // catalog while models were listed beside it.
                            if (_pagedCatalog &&
                                (dataArray == null || dataArray.Count == 0))
                            {
                                var resultArray = root["result"] as JArray;
                                if (resultArray != null &&
                                    resultArray.Count > 0)
                                    dataArray = resultArray;
                            }
                            bool anthropicHasMore =
                                ProviderProtocol.SafeBool(root["has_more"]) != true ? false : true;
                            if (!_pagedCatalog && !anthropicHasMore &&
                                (dataArray == null || dataArray.Count == 0))
                            {
                                // Weak compatible catalogs: {models:[...]},
                                // string entries, {name} instead of {id}.
                                foreach (string id in ProviderProtocol.ParseDataModels(root))
                                {
                                    if (list.Count >= MaxModelCount) break;
                                    if (seenModels.Add(id)) list.Add(id);
                                }
                                return list;
                            }
                                                        int beforePage = list.Count;
                            if (dataArray != null)
                            foreach (var item in dataArray)
                            {
                                var itemObj = item as JObject;
                                // {name} without {id} is a weak-catalog
                                // shape ParseDataModels already accepts;
                                // ignoring it here returned an empty
                                // catalog for servers that list models.
                                // Name-only rows in a data array were
                                // dropped unless paged, while
                                // {models:[{name}]} worked; string rows
                                // keep working too.
                                string id = ProviderProtocol.NormalizeModelId(
                                    ProviderProtocol.FirstNonWhitespace(
                                        ProviderProtocol.SafeString(item),
                                        itemObj == null ? null :
                                            ProviderProtocol.SafeString(itemObj["id"]),
                                        // Name-only rows in a data array
                                        // were dropped unless paged, while
                                        // {models:[{name}]} worked.
                                        itemObj == null ? null :
                                            ProviderProtocol.SafeString(itemObj["name"])));
                                if (id != null && seenModels.Add(id))
                                    list.Add(id);
                                if (list.Count >= MaxModelCount) return list;
                            }
                            if (_pagedCatalog)
                            {
                                var data = dataArray;
                                // Missing data/result array is an empty
                                // catalog (CatalogUnavailable upstream),
                                // exactly like data:[] — not a hard
                                // provider failure. Models from earlier
                                // pages are kept.
                                if (data == null) return list;
                                // A page with no new ids means the
                                // endpoint ignored paging; stop instead of
                                // burning 50 catalog requests on duplicates.
                                // result_info.total_pages is authoritative:
                                // a server-capped page size (<100) must
                                // not truncate the catalog early.
                                int? totalPages = ProviderProtocol.SafeInt(
                                    root.SelectToken("result_info.total_pages"));
                                int? actualPerPage = ProviderProtocol.SafeInt(
                                    root.SelectToken("result_info.per_page"));
                                if (totalPages.HasValue)
                                {
                                    if (page + 1 >= totalPages.Value)
                                        return list;
                                    continue;
                                }
                                // A full page with no new ids means the
                                // endpoint ignored paging; stop instead of
                                // burning 50 catalog requests on duplicates.
                                int pageSize = actualPerPage.HasValue &&
                                    actualPerPage.Value > 0
                                    ? actualPerPage.Value : 100;
                                if (data.Count < pageSize) return list;
                                continue;
                            }
                            // Cursor pagination is not Anthropic-only:
                            // OpenAI-compatible gateways also page
                            // /models with has_more + last_id (or the
                            // last row's id). NextCatalogCursor covers
                            // next_cursor/pagination/pageToken shapes;
                            // the last-row fallback below covers a
                            // whitespace/absent last_id.
                            int cursorBeforePage = beforePage;
                            var nextCursor = ProviderProtocol.NextCatalogCursor(root);
                            if (!nextCursor.HasValue &&
                                ProviderProtocol.SafeBool(root["has_more"]) == true &&
                                dataArray != null && dataArray.Count > 0)
                            {
                                var lastItem = dataArray[dataArray.Count - 1];
                                var lastObj = lastItem as JObject;
                                string lastRowCursor = ProviderProtocol.FirstNonWhitespace(
                                    ProviderProtocol.SafeString(lastItem),
                                    lastObj == null ? null :
                                        ProviderProtocol.SafeString(lastObj["id"]),
                                    lastObj == null ? null :
                                        ProviderProtocol.SafeString(lastObj["name"]));
                                if (!string.IsNullOrEmpty(lastRowCursor) &&
                                    lastRowCursor.Length <= 512)
                                    nextCursor = new System.Collections.Generic.KeyValuePair<string, string>(
                                        "after_id", lastRowCursor);
                            }
                            if (!nextCursor.HasValue ||
                                list.Count == cursorBeforePage)
                            {
                                // Empty/duplicate page with a fresh
                                // cursor each time looped 50 pages.
                                // data present but every entry
                                // unusable while a fallback shape
                                // lists models: read it instead of
                                // reporting an empty catalog.
                                if (list.Count == 0)
                                    foreach (string id in ProviderProtocol.ParseDataModels(root))
                                    {
                                        if (list.Count >= MaxModelCount) break;
                                        if (seenModels.Add(id)) list.Add(id);
                                    }
                                return list;
                            }
                            cursorParam = nextCursor.Value.Key;
                            string next = nextCursor.Value.Value;
                            cursor = next;
                            // A broken/repeated cursor must not discard
                            // the models already listed: return the
                            // partial catalog the user can pick from.
                            if (string.IsNullOrEmpty(cursor) ||
                                !cursors.Add(next))
                                return list;
                        }
                    }
                }
                return list;
            }
            catch (OperationCanceledException)
            {
                if (!ct.IsCancellationRequested)
                {
                    // Deadline after some pages listed real models:
                    // return the partial catalog (same precedent as a
                    // broken cursor) instead of discarding every
                    // model because a later page hung.
                    if (list.Count > 0) return list;
                    throw OmnixException.Timeout(_providerDisplayName + " model discovery timed out.");
                }
                throw;
            }
            catch (OmnixException) { throw; }
            catch (HttpRequestException) { throw OmnixException.Network(_providerDisplayName + " model discovery could not reach the endpoint."); }
            catch (Exception) { throw OmnixException.Provider(_providerDisplayName + " returned an invalid model catalog. Enter a model ID manually."); }
            }
        }

        /// <summary>Retry-After as whole seconds (delta or HTTP-date), capped; null when absent/invalid.</summary>
        internal static int? RetryAfterSeconds(System.Net.Http.HttpResponseMessage response)
        {
            try
            {
                var retryAfter = response.Headers.RetryAfter;
                if (retryAfter != null)
                {
                    double seconds;
                    if (retryAfter.Delta.HasValue) seconds = retryAfter.Delta.Value.TotalSeconds;
                    else if (retryAfter.Date.HasValue)
                        seconds = (retryAfter.Date.Value - DateTimeOffset.UtcNow).TotalSeconds;
                    else seconds = -1;
                    if (seconds >= 0)
                    {
                        if (seconds > 3600) seconds = 3600;
                        return (int)Math.Ceiling(seconds);
                    }
                }
                // Nonstandard spellings .NET refuses to parse into
                // RetryAfter ("1500ms", fractional "1.5", ISO date):
                // read the raw header instead of dropping the wait.
                System.Collections.Generic.IEnumerable<string> raw;
                if (response.Headers.TryGetValues("Retry-After", out raw))
                    foreach (string value in raw)
                    {
                        int? parsed = ProviderProtocol.ParseRetryAfterText(value);
                        if (parsed.HasValue) return parsed;
                    }
                return null;
            }
            catch { /* fall through to the raw header */ }
            // Invalid typed header (negative delta, "30s", a date
            // shape the typed parser rejects): the raw value is
            // still on the response, and discarding it retried
            // straight into the provider's cooldown instruction.
            try
            {
                System.Collections.Generic.IEnumerable<string> values;
                if (response.Headers.TryGetValues("Retry-After", out values))
                    foreach (string value in values)
                    {
                        int? parsed =
                            ProviderProtocol.ParseRetryAfterText(value);
                        if (parsed.HasValue) return parsed;
                    }
            }
            catch { }
            return null;
        }

    }
}
