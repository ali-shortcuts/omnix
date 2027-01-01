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
                    // Present scalar inner args (42/true) are malformed,
                    // same rule ArgumentText applies to the outer shape:
                    // "42" as ArgumentsJson bypassed the repair sentinel.
                    string argsJson =
                        ProviderProtocol.NativeToolArgumentsJson(root["args"]);
                    return new ProviderToolCall { Id = id ?? "", Name = tool, ArgumentsJson = string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson };
                }
                catch (Exception ex) when (ex is JsonException ||
                    ex is FormatException)
                {
                    return new ProviderToolCall { Id = id ?? "", Name = "", ArgumentsJson = "__MALFORMED_NATIVE_TOOL_ARGUMENTS__" };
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
            // Cap real calls, not dictionary keys: one call may carry
            // both an index key and an id alias (see AccumulatorForDelta).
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
                         (candidate.Index == index.Value &&
                          candidate.Index.Value == index.Value)))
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
            // Cumulative-id continuation: gateways resend the
            // call id as a growing prefix ("call_" -> "call_1");
            // route to the most recent accumulator whose id is a
            // prefix of (or prefixed by) this one, like exact-id
            // routing, or sequential calls splice together.
            if (!string.IsNullOrEmpty(id) && !index.HasValue)
            {
                for (int ci = ordered.Count - 1; ci >= 0; ci--)
                {
                    var candidate = ordered[ci];
                    if (!string.IsNullOrEmpty(candidate.Id) &&
                        candidate.Id != id &&
                        (id.StartsWith(candidate.Id, StringComparison.Ordinal) ||
                         candidate.Id.StartsWith(id, StringComparison.Ordinal)))
                    {
                        accumulators["id:" + id] = candidate;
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
                string key = "i" + index.Value;
                // Identity unification: an earlier id-only delta and a
                // later index+id delta (or the reverse) are ONE call.
                // Keying them separately split it into two half-calls
                // (name without args, args without name).
                StreamingToolAccumulator byId = null;
                if (!string.IsNullOrEmpty(id) &&
                    !accumulators.TryGetValue("id:" + id, out byId))
                {
                    foreach (var candidate in ordered)
                        if (string.Equals(candidate.Id, id,
                                StringComparison.Ordinal))
                        { byId = candidate; break; }
                }
                StreamingToolAccumulator existing;
                if (!accumulators.TryGetValue(key, out existing) &&
                    byId != null)
                {
                    accumulators[key] = byId;
                    return byId;
                }
                existing = AccumulatorFor(accumulators, ordered, key);
                if (byId != null && !object.ReferenceEquals(existing, byId) &&
                    string.IsNullOrEmpty(existing.Id) &&
                    string.IsNullOrEmpty(existing.Name) &&
                    existing.Arguments.Length == 0)
                {
                    // Empty index placeholder beside the real id-keyed
                    // call: adopt the real one, drop the placeholder.
                    ordered.Remove(existing);
                    accumulators[key] = byId;
                    return byId;
                }
                if (byId != null &&
                    !object.ReferenceEquals(existing, byId) &&
                    (string.IsNullOrEmpty(existing.Id) ||
                     string.Equals(existing.Id, id,
                         StringComparison.Ordinal)))
                {
                    // Both halves non-empty (index-only name delta,
                    // id-only args delta, then the linking index+id
                    // delta): returning either half orphaned the
                    // other as a second corrupt call. Merge them.
                    var merged = MergeSplitToolCall(
                        accumulators, ordered, existing, byId);
                    accumulators[key] = merged;
                    accumulators["id:" + id] = merged;
                    return merged;
                }
                // Index reuse with a NEW call id (sequential calls,
                // parallel disabled) is a second call, not a delta of
                // the first: merging concatenated names/arguments
                // into one corrupt call. Remap the index slot to the
                // new accumulator so following id-less deltas (the
                // OpenAI shape) continue the latest call.
                bool distinctId = !string.IsNullOrEmpty(id) &&
                    !string.IsNullOrEmpty(existing.Id) &&
                    !string.Equals(existing.Id, id, StringComparison.Ordinal);
                if (distinctId &&
                    (hasName ||
                     !string.IsNullOrEmpty(existing.Name) ||
                     existing.Arguments.Length > 0))
                {
                    if (ordered.Count >= MaxStreamingToolCalls)
                        throw OmnixException.Provider(_providerDisplayName +
                            " streamed too many tool calls; response rejected.");
                    var replacement = new StreamingToolAccumulator();
                    accumulators[key] = replacement;
                    accumulators["id:" + id] = replacement;
                    ordered.Add(replacement);
                    return replacement;
                }
                if (!string.IsNullOrEmpty(id) && byId == null)
                    accumulators["id:" + id] = existing;
                return existing;
            }
            if (!string.IsNullOrEmpty(id))
            {
                foreach (var candidate in ordered)
                    if (string.Equals(candidate.Id, id,
                            StringComparison.Ordinal))
                        return candidate;
                return AccumulatorFor(accumulators, ordered, "id:" + id);
            }
            if (ordered.Count > 0) return ordered[ordered.Count - 1];
            return AccumulatorFor(accumulators, ordered, "i0");
        }

        // Merge two accumulators proven to be one call (see
        // AccumulatorForDelta). Earlier-first-appearance wins the
        // slot; argument fragments concatenate in that order, with
        // cumulative-resend deduplication.
        private StreamingToolAccumulator MergeSplitToolCall(
            Dictionary<string, StreamingToolAccumulator> accumulators,
            List<StreamingToolAccumulator> ordered,
            StreamingToolAccumulator a, StreamingToolAccumulator b)
        {
            var earlier = ordered.IndexOf(a) <= ordered.IndexOf(b) ? a : b;
            var later = object.ReferenceEquals(earlier, a) ? b : a;
            if (string.IsNullOrEmpty(earlier.Id)) earlier.Id = later.Id;
            earlier.Name = MergeLabel(earlier.Name, later.Name);
            if (later.Arguments.Length > 0)
            {
                string fragment = later.Arguments.ToString();
                string suffix = ProviderProtocol.CumulativeSuffix(
                    earlier.Arguments.ToString(), fragment);
                if (suffix != null) fragment = suffix;
                if (earlier.Arguments.Length + fragment.Length >
                        MaxToolArgumentChars)
                    throw OmnixException.Provider(_providerDisplayName +
                        " streamed over-sized tool arguments; response rejected.");
                earlier.Arguments.Append(fragment);
            }
            ordered.Remove(later);
            var keys = new List<string>(accumulators.Keys);
            foreach (string k in keys)
                if (object.ReferenceEquals(accumulators[k], later))
                    accumulators[k] = earlier;
            return earlier;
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
            // Delta semantics: append. A fragment that happens to be a
            // prefix/suffix of what arrived so far is a legitimate next
            // piece ("abcab" + "ab"), never a repeat to swallow.
            string merged = existing + fragment;
            return merged.Length <= 512 ? merged : existing;
        }

        // Streamed ids/names are labels, not payloads: an over-long one is
        // dropped (name then fails the whitelist) instead of being retained.
        private static string BoundedLabel(string value)
        {
            return value != null && value.Length <= 512 ? value : null;
        }

        // {value}-safe navigation: SelectToken paths die
        // on a wrapped intermediate (delta/tool_calls/
        // content_block/message), dropping the streamed
        // call or text. ValueObject unwraps each level.
        private static JToken NestedToken(JObject root,
            params string[] fields)
        {
            JToken current = root;
            foreach (string field in fields)
            {
                var obj = ProviderProtocol.ValueObject(current);
                if (obj == null) return null;
                current = obj[field];
                if (current == null) return null;
            }
            return current;
        }

        private static JObject FirstChoice(JObject chunk)
        {
            var choices = ProviderProtocol.ValueArray(
                chunk == null ? null : chunk["choices"]);
            if (choices != null)
                foreach (var item in choices)
                {
                    var choice = ProviderProtocol.ValueObject(item);
                    if (choice != null) return choice;
                }
            return ProviderProtocol.ValueObject(
                chunk == null ? null : chunk["choices"]);
        }

        private static JToken ChoiceToken(JObject chunk,
            params string[] fields)
        {
            return NestedToken(FirstChoice(chunk), fields);
        }

        // Streamed arguments fragment: {value:"..."} is
        // the same fragment (accumulate), never a
        // whole-object replace with {"value":...}.
        private static string StreamingArgsText(JToken argsToken,
            out bool wholeObject)
        {
            wholeObject = argsToken != null &&
                argsToken.Type != JTokenType.String &&
                argsToken.Type != JTokenType.Null;
            if (argsToken != null && argsToken.Type == JTokenType.Object)
            {
                string fragment = ProviderProtocol.ScalarText(argsToken);
                if (fragment != null)
                {
                    wholeObject = false;
                    return fragment;
                }
            }
            return argsToken == null || argsToken.Type == JTokenType.Null
                ? "" : ArgumentText(argsToken);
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
            return ProviderProtocol.ToolArgumentsJsonOrMalformed(token);
        }

        private static List<ProviderToolCall> ParseOpenAiNonStreamingToolCalls(JObject root)
        {
            // Container shapes live in ProviderProtocol
            // (ParseOpenAiToolCallParts): tool_calls object/
            // camelCase, wrapper-less entries, root message.
            var result = new List<ProviderToolCall>();
            // Empty tool_calls must not shadow legacy
            // function_call: ParseOpenAiToolCallParts falls
            // through to legacy only when no tool_call object
            // entries exist.
            var wholeToolCalls = ProviderProtocol.ValueArray(
                ProviderProtocol.NavObject(root["choices"]) != null
                    ? null : root["tool_calls"]);
            bool hasToolCallObjects = wholeToolCalls != null &&
                wholeToolCalls.OfType<JObject>().Any();
            foreach (var part in
                     ProviderProtocol.ParseOpenAiToolCallParts(root))
            {
                // Same cap as streaming: a non-streaming body must not
                // smuggle unbounded tool calls past AddNativeCall.
                if (result.Count >= MaxStreamingToolCalls)
                    throw OmnixException.Provider("Provider returned too many tool calls; response rejected.");
                result.Add(DecodeProviderToolCall(
                    BoundedLabel(part.Id) ?? "",
                    BoundedLabel(part.Name) ?? "",
                    part.Arguments));
            }
            return result;
        }

        private static List<ProviderToolCall> ParseAnthropicNonStreamingToolCalls(JObject root)
        {
            var result = new List<ProviderToolCall>();
            // Direct content parts: a string input is already
            // JSON text and must not be re-quoted
            // (NativeToolArgumentsJson parses it back to an
            // object; ArgumentText would stringify it).
            var content = ProviderProtocol.ValueArray(root["content"]);
            if (content != null)
            {
                foreach (var part in content
                             .Select(ProviderProtocol.ValueObject)
                             .Where(x => x != null))
                {
                    if (!string.Equals(
                            ProviderProtocol.ScalarText(part["type"]),
                            "tool_use", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (result.Count >= MaxStreamingToolCalls)
                        throw OmnixException.Provider("Provider returned too many tool calls; response rejected.");
                    result.Add(DecodeProviderToolCall(
                        BoundedLabel(ProviderProtocol.ScalarText(part["id"])) ?? "",
                        BoundedLabel(ProviderProtocol.ScalarText(part["name"])) ?? "",
                        ProviderProtocol.NativeToolArgumentsJson(part["input"])));
                }
                if (result.Count > 0) return result;
            }
            foreach (var part in
                     ProviderProtocol.ParseAnthropicToolCallParts(root))
            {
                if (result.Count >= MaxStreamingToolCalls)
                    throw OmnixException.Provider("Provider returned too many tool calls; response rejected.");
                result.Add(DecodeProviderToolCall(
                    BoundedLabel(part.Id) ?? "",
                    BoundedLabel(part.Name) ?? "",
                    part.Arguments));
            }
            return result;
        }

        private static List<ProviderToolCall> MaterializeStreamingCalls(
            List<StreamingToolAccumulator> sequence)
        {
            var parts = new List<ProviderProtocol.ToolCallParts>();
            foreach (var a in sequence)
            {
                string anthropicArgs = a.AnthropicInput.Result;
                parts.Add(new ProviderProtocol.ToolCallParts
                {
                    Id = a.Id,
                    Name = a.Name,
                    Arguments = !string.IsNullOrEmpty(anthropicArgs)
                        ? anthropicArgs : a.Arguments.ToString()
                });
            }
            // Unlinked split (name half + args half, no linking
            // delta): merge when unambiguous, else malformed-repair.
            parts = ProviderProtocol.MergeUnlinkedToolHalves(parts);
            var result = new List<ProviderToolCall>();
            foreach (var a in parts)
            {
                // Empty placeholder delta ({"index":0} / function_call:{})
                // beside a finished text answer is not a call: decoding
                // it diverted complete text into the tool-repair path.
                if (string.IsNullOrWhiteSpace(a.Name) &&
                    string.IsNullOrWhiteSpace(a.Arguments))
                    continue;
                result.Add(DecodeProviderToolCall(a.Id, a.Name, a.Arguments));
            }
            return result;
        }

        // Only a default for the public BuildPayload/SendRawAsync
        // shapes; SendAsync never reads it (see selectedModel): one
        // shared client serves every pane, and a mutable field let a
        // concurrent send swap the model between payload build,
        // endpoint selection (Gemini URL) and the cap-name flip.
        private volatile string _configuredModel;
        // Set after a model rejects max_tokens by name (newer OpenAI
        // models require max_completion_tokens); toggled back if a
        // later model rejects that name instead. Same selected model,
        // same cap value, only the parameter name changes.
        private bool UseMaxCompletionTokens(string model)
        {
            return MaxTokensParamMemory.UseCompletionTokens(
                _baseUrl, model);
        }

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
            return BuildPayload(request, stream, _configuredModel);
        }

        private string BuildPayload(ChatRequest request, bool stream,
            string selectedModel)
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
                { "model", selectedModel ?? "default" },
                { "messages", messages },
                { "stream", stream }
            };

            string capParameter = UseMaxCompletionTokens(selectedModel)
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
                    ? Math.Min(request.MaxOutputTokens, 65536)
                    : ProviderProtocol.AnthropicDefaultMaxTokens;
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
            string selectedModel = model.Trim();
            bool stream = onDelta != null;
            // ANY delta vetoes a fallback resend, including the empty
            // heartbeat emitted for reasoning/tool-only chunks: the
            // provider is already generating and the attempt counted.
            bool sawDelta = false;
            Action<string> tracked = onDelta == null ? (Action<string>)null
                : part => { if (part == null || part.Length > 0) sawDelta = true; onDelta(part); };
            // Two independent one-time repairs, in either order: a model
            // can reject BOTH the output-cap parameter name and the
            // native tool schema, and the second rejection only surfaces
            // on the first repair's resend. Each repair still fires at
            // most once, never after partial output, never another model.
            bool flippedMaxTokens = false;
            bool usedTextFallback = false;
            ChatRequest current = request;
            while (true)
            {
                try
                {
                    string body = BuildPayload(current, stream,
                        selectedModel);
                    bool toolsSent = current != null &&
                        current.UseNativeTools;
                    bool capSent = !_anthropic &&
                        _mode != CustomApiMode.Gemini &&
                        (IsNvidia || (current != null &&
                            current.MaxOutputTokens > 0));
                    return await SendRawAsync(body, apiKey, tracked, ct,
                        selectedModel, toolsSent, capSent)
                        .ConfigureAwait(false);
                }
                catch (OmnixException ex)
                {
                    // Flip only when a cap was actually sent: with no
                    // cap field the resend is byte-identical (same 400,
                    // burned attempt) and poisons the toggle.
                    bool capWasSent = IsNvidia ||
                        (current != null && current.MaxOutputTokens > 0);
                    if (!sawDelta && !flippedMaxTokens && capWasSent && !_anthropic &&
                        _mode != CustomApiMode.Gemini &&
                        ProviderProtocol.ProviderCategory(ex.TechnicalDetails) ==
                            "max_tokens_unsupported")
                    {
                        flippedMaxTokens = true;
                        bool flippedToCompletion =
                            MaxTokensParamMemory.Flip(_baseUrl, selectedModel);
                        ProviderProtocol.LearnMaxCompletionTokens(
                            _baseUrl, selectedModel, flippedToCompletion);
                        Logger.Gateway("Provider rejected the output-cap parameter name; resending with " +
                            (UseMaxCompletionTokens(selectedModel) ? "max_completion_tokens" : "max_tokens") +
                            ". provider=" + _providerDisplayName);
                        continue;
                    }
                    // Never resend after partial output: the retry would splice
                    // a second answer onto the deltas already shown/billed.
                    if (!sawDelta && !usedTextFallback && current != null &&
                        current.UseNativeTools && IsNativeToolSchemaRejection(ex))
                    {
                        usedTextFallback = true;
                        Logger.Gateway("Provider rejected native tool schema; retrying this provider turn with OMNIX text-protocol fallback. provider=" +
                                       _providerDisplayName + "; category=native_tools_unsupported");
                        current = new ChatRequest
                        {
                            SystemPrompt = (current.SystemPrompt ?? "") +
                                ProviderProtocol.TextTransportNotice,
                            History = current.History,
                            UserTurn = current.UserTurn,
                            UseNativeTools = false,
                            MaxOutputTokens = current.MaxOutputTokens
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

        public Task<ChatResponse> SendRawAsync(string jsonBody, string apiKey,
            Action<string> onDelta, CancellationToken ct)
        {
            return SendRawAsync(jsonBody, apiKey, onDelta, ct,
                _configuredModel, null, null);
        }

        private async Task<ChatResponse> SendRawAsync(string jsonBody,
            string apiKey, Action<string> onDelta, CancellationToken ct,
            string selectedModel, bool? toolsSent, bool? capSent)
        {
            try
            {
                using (var client = CreateClient(null))
                using (var req = new HttpRequestMessage(HttpMethod.Post, ProviderProtocol.ChatEndpoint(_mode, _baseUrl, selectedModel, onDelta != null)))
                {
                    ApplyHeaders(req, apiKey);

                    req.Content = new StringContent(jsonBody ?? "{}", Encoding.UTF8, "application/json");
                    using (var response = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            string err = await SseLineReader.ReadErrorBodyAsync(response, ct).ConfigureAwait(false);
                            throw HttpStatusMapper.Map((int)response.StatusCode, err, _providerDisplayName,
                                RetryAfterSeconds(response),
                                toolsSent, capSent);
                        }

                        var sb = new StringBuilder();
                        var nativeCalls = new List<ProviderToolCall>();
                        string model = selectedModel;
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
                            // Gemini array stream (alt=sse stripped by
                            // a proxy) arrives as application/json: an
                            // array of chunk objects, not one object.
                            var chunkArray = ProviderProtocol.ParseChunkArrayBounded(full);
                            if (chunkArray != null)
                            {
                                var arrayTextMerger = new CumulativeDeltaMerger();
                                var arrayReasoningMerger = new CumulativeDeltaMerger();
                                var arrayDeduper = new ToolCallChunkDeduper();
                                bool arrayTerminal = false;
                                foreach (JObject element in chunkArray)
                                {
                                    // Same post-terminal rule as SSE:
                                    // payload after finish_reason is a
                                    // second spliced answer/tool call,
                                    // not a trailer. Usage-only
                                    // trailers stay allowed.
                                    if (arrayTerminal &&
                                        ProviderProtocol.ChunkHasPayload(element))
                                        throw OmnixException.Provider(_providerDisplayName +
                                            " returned payload after the terminal chunk." +
                                            "; category=malformed_stream; provider_response_body=REDACTED");
                                    int? elementStatus = ProviderProtocol.EmbeddedErrorStatus(element);
                                    if (elementStatus.HasValue)
                                        throw HttpStatusMapper.Map(elementStatus.Value,
                                            element["error"] != null ? element["error"].ToString(Formatting.None) : "",
                                            _providerDisplayName,
                                            ProviderProtocol.EmbeddedRetryAfterSeconds(element),
                                            toolsSent, capSent);
                                    if (ProviderProtocol.HasEmbeddedError(element))
                                        throw OmnixException.Provider(_providerDisplayName +
                                            " returned an embedded error with no recognizable status." +
                                            "; category=embedded_error; provider_response_body=REDACTED");
                                    model = BoundedLabel(ProviderProtocol.ScalarText(element["model"])) ?? model;
                                    string elementFinish = ProviderProtocol.ExtractFinishReason(element);
                                    if (elementFinish != null)
                                    {
                                        finishReason = elementFinish;
                                        arrayTerminal = true;
                                    }
                                    int? elementPrompt, elementCompletion;
                                    ProviderProtocol.ExtractUsage(element, out elementPrompt, out elementCompletion);
                                    if (elementPrompt.HasValue) promptTokens = elementPrompt.Value;
                                    if (elementCompletion.HasValue) completionTokens = elementCompletion.Value;
                                    string elementText;
                                    arrayDeduper.BeginChunk();
                                    if (_mode == CustomApiMode.Gemini)
                                    {
                                        reasoningChars += arrayReasoningMerger.Append(
                                            ProviderProtocol.ParseGeminiThoughtText(element)).Length;
                                        elementText = ProviderProtocol.ParseGeminiText(element);
                                        foreach (var call in ProviderProtocol.ParseGeminiFunctionCalls(element))
                                            if (!arrayDeduper.IsDuplicate(call.Key, call.Value))
                                                AddNativeCall(nativeCalls, DecodeProviderToolCall("", call.Key, call.Value));
                                    }
                                    else if (_anthropic)
                                    {
                                        elementText = string.Concat((ProviderProtocol.ValueArray(element["content"]) ?? new JArray())
                                            .Select(ProviderProtocol.ValueObject).Where(x => x != null)
                                            .Where(x => string.Equals(ProviderProtocol.SafeString(x["type"]), "text", StringComparison.OrdinalIgnoreCase))
                                            .Select(x => ProviderProtocol.ScalarText(x["text"]) ?? ""));
                                        reasoningChars += arrayReasoningMerger.Append(string.Concat(
                                            (ProviderProtocol.ValueArray(element["content"]) ?? new JArray())
                                            .Select(ProviderProtocol.ValueObject).Where(x => x != null)
                                            .Where(x => string.Equals(ProviderProtocol.SafeString(x["type"]), "thinking", StringComparison.OrdinalIgnoreCase))
                                            .Select(x => ProviderProtocol.ScalarText(x["thinking"]) ?? ""))).Length;
                                        foreach (var call in ParseAnthropicNonStreamingToolCalls(element))
                                            if (!arrayDeduper.IsDuplicate(call.Name, call.ArgumentsJson))
                                                AddNativeCall(nativeCalls, call);
                                    }
                                    else
                                    {
                                        elementText = ProviderProtocol.ExtractOpenAiContent(
                                            ChoiceToken(element, "delta", "content"));
                                        if (string.IsNullOrEmpty(elementText))
                                            elementText = ProviderProtocol.ExtractOpenAiContent(
                                                ChoiceToken(element, "message", "content"));
                                        foreach (var call in ParseOpenAiNonStreamingToolCalls(element))
                                            if (!arrayDeduper.IsDuplicate(call.Name, call.ArgumentsJson))
                                                AddNativeCall(nativeCalls, call);
                                    }
                                    arrayDeduper.EndChunk();
                                    string elementDelta = arrayTextMerger.Append(elementText);
                                    if (!string.IsNullOrEmpty(elementDelta))
                                    {
                                        if (sb.Length + elementDelta.Length > MaxAssistantChars)
                                            throw OmnixException.Provider(_providerDisplayName + " returned an over-sized assistant response.");
                                        sb.Append(elementDelta);
                                        if (onDelta != null) onDelta(elementDelta);
                                    }
                                }
                                string arrayFlushed = arrayTextMerger.Flush();
                                if (!string.IsNullOrEmpty(arrayFlushed))
                                {
                                    if (sb.Length + arrayFlushed.Length > MaxAssistantChars)
                                        throw OmnixException.Provider(_providerDisplayName + " returned an over-sized assistant response.");
                                    sb.Append(arrayFlushed);
                                    if (onDelta != null) onDelta(arrayFlushed);
                                }
                                reasoningChars += arrayReasoningMerger.Flush().Length;
                            }
                            else
                            {
                            var root = ProviderProtocol.ParseObjectBounded(full);
                            // 200-with-error-body (routers): keep the
                            // embedded 402/429/... category instead of
                            // collapsing into empty_response.
                            int? embeddedStatus = ProviderProtocol.EmbeddedErrorStatus(root);
                            if (embeddedStatus.HasValue)
                                throw HttpStatusMapper.Map(embeddedStatus.Value,
                                    root["error"] != null ? root["error"].ToString(Formatting.None) : "",
                                    _providerDisplayName,
                                    ProviderProtocol.EmbeddedRetryAfterSeconds(root),
                                    toolsSent, capSent);
                            if (ProviderProtocol.HasEmbeddedError(root))
                                throw OmnixException.Provider(_providerDisplayName +
                                    " returned an embedded error with no recognizable status." +
                                    "; category=embedded_error; provider_response_body=REDACTED");
                            model = BoundedLabel(ProviderProtocol.ScalarText(root["model"])) ?? model;
                            finishReason = ProviderProtocol.ExtractFinishReason(root);
                            int? usagePrompt, usageCompletion;
                            ProviderProtocol.ExtractUsage(root, out usagePrompt, out usageCompletion);
                            if (usagePrompt.HasValue) promptTokens = usagePrompt.Value;
                            if (usageCompletion.HasValue) completionTokens = usageCompletion.Value;
                            string reasoningText = ProviderProtocol.ExtractReasoningText(
                                NestedToken(FirstChoice(root), "message"));
                            if (reasoningText != null)
                                reasoningChars += reasoningText.Length;
                            string text;
                            if (_mode == CustomApiMode.Gemini)
                            {
                                reasoningChars += ProviderProtocol
                                    .ParseGeminiThoughtText(root).Length;
                                text = ProviderProtocol.ParseGeminiText(root);
                                foreach (var call in ProviderProtocol.ParseGeminiFunctionCalls(root))
                                    AddNativeCall(nativeCalls, DecodeProviderToolCall("", call.Key, call.Value));
                            }
                            else if (_anthropic)
                            {
                                text = string.Concat((ProviderProtocol.ValueArray(root["content"]) ?? new JArray())
                                    .Select(ProviderProtocol.ValueObject).Where(x => x != null)
                                    .Where(x => string.Equals(ProviderProtocol.SafeString(x["type"]), "text", StringComparison.OrdinalIgnoreCase))
                                    .Select(x => ProviderProtocol.ScalarText(x["text"]) ?? ""));
                                reasoningChars += (ProviderProtocol.ValueArray(root["content"]) ?? new JArray())
                                    .Select(ProviderProtocol.ValueObject).Where(x => x != null)
                                    .Where(x => string.Equals(ProviderProtocol.SafeString(x["type"]), "thinking", StringComparison.OrdinalIgnoreCase))
                                    .Sum(x => (ProviderProtocol.ScalarText(x["thinking"]) ?? "").Length);
                                nativeCalls.AddRange(ParseAnthropicNonStreamingToolCalls(root));
                            }
                            else
                            {
                                text = ProviderProtocol.ExtractOpenAiContent(
                                    ChoiceToken(root, "message", "content"));
                                if (string.IsNullOrEmpty(text))
                                    // A refusal is the model's answer, not
                                    // an empty response.
                                    text = ProviderProtocol.ScalarText(
                                        ChoiceToken(root, "message", "refusal")) ?? "";
                                nativeCalls.AddRange(ParseOpenAiNonStreamingToolCalls(root));
                            }

                            if (text.Length > MaxAssistantChars)
                                throw OmnixException.Provider(_providerDisplayName + " returned an over-sized assistant response.");
                            sb.Append(text);
                            if (onDelta != null && !string.IsNullOrEmpty(text)) onDelta(text);
                            }
                        }
                        else
                        {
                            // Cumulative-delta gateways resend the whole
                            // answer per chunk; the merger emits only the
                            // new suffix (ordinary deltas pass through).
                            bool sawNativeToolCalls = false;
                            bool sawChunk = false;
                            Action<string> emitDelta = onDelta ?? (part => { });
                            var textMerger = new CumulativeDeltaMerger();
                            // Cumulative gateways resend reasoning whole
                            // per chunk too; count only new suffixes or
                            // reasoningChars inflates once per chunk.
                            var reasoningMerger = new CumulativeDeltaMerger();
                            var geminiCallDeduper = new ToolCallChunkDeduper();
                            var accumulators = new Dictionary<string, StreamingToolAccumulator>();
                            var orderedAccumulators = new List<StreamingToolAccumulator>();
                            // Hosted/server tool blocks are
                            // provider-side: remember their
                            // index/id so their continuation
                            // deltas never become a local
                            // call either.
                            var hostedToolIndexes =
                                new HashSet<int>();
                            var hostedToolIds =
                                new HashSet<string>();
                            var tracker = new ProviderStreamTracker();
                            // NDJSON dialect (application/x-ndjson /
                            // jsonl): bare JSON lines, no data: prefix.
                            string streamBodyKind =
                                ProviderProtocol.ClassifyResponseBody(
                                    mediaType, true);
                            bool ndjson = streamBodyKind == "ndjson" ||
                                (mediaType != null &&
                                 mediaType.IndexOf("jsonl",
                                     StringComparison.OrdinalIgnoreCase) >= 0);
                            using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                            {
                              bool breakAfterChunk = false;
                              bool sawTerminalChunk = false;
                              int postTerminalTrailers = 0;
                              int postTerminalKeepalives = 0;
                              bool keepaliveLimitHit = false;
                              // Socket silence after finish_reason (no
                              // [DONE], no keepalives): keepalive and
                              // trailer counts never advance, so a
                              // held-open silent socket stalled a
                              // complete answer into the watchdog.
                              // A short grace lets the usage trailer /
                              // [DONE] arrive, then cancels the read.
                              bool postTerminalSilenceHit = false;
                              System.Threading.Timer postTerminalTimer = null;
                              using (var streamCts = CancellationTokenSource
                                         .CreateLinkedTokenSource(ct))
                              try
                              {
                                foreach (string data in (ndjson
                                    ? SseLineReader.ReadNdjsonLines(stream, streamCts.Token,
                                             () =>
                                             {
                                                 if (sawTerminalChunk)
                                                 {
                                                     if (++postTerminalKeepalives > 8)
                                                     {
                                                         keepaliveLimitHit = true;
                                                         streamCts.Cancel();
                                                     }
                                                 }
                                                 else if (onDelta != null) onDelta(string.Empty);
                                             })
                                    : SseLineReader.ReadDataLines(stream, streamCts.Token,
                                             () =>
                                             {
                                                 // Keepalives after the terminal
                                                 // chunk are not provider life:
                                                 // heartbeating them reset the
                                                 // stall watchdog and a held-open
                                                 // socket stalled a complete
                                                 // answer into the round timeout.
                                                 if (sawTerminalChunk)
                                                 {
                                                     if (++postTerminalKeepalives > 8)
                                                     {
                                                         keepaliveLimitHit = true;
                                                         streamCts.Cancel();
                                                     }
                                                 }
                                                 else onDelta(string.Empty);
                                             })))
                                {
                                    JObject chunk;
                                    var streamEvent = tracker.Observe(data, out chunk);
                                    if (streamEvent == ProviderStreamEvent.Error ||
                                        streamEvent == ProviderStreamEvent.Malformed)
                                    {
                                        if (tracker.LastErrorStatus.HasValue)
                                            // Keep the error object as
                                            // the detection body (never
                                            // copied into diagnostics):
                                            // an empty body lost the
                                            // guardrail/tool/max-tokens
                                            // categorization the same
                                            // failure earns non-streaming.
                                            throw HttpStatusMapper.Map(tracker.LastErrorStatus.Value,
                                                chunk == null ? "" :
                                                    (chunk["error"] ?? chunk)
                                                        .ToString(Formatting.None),
                                                _providerDisplayName,
                                                tracker.LastRetryAfterSeconds,
                                                toolsSent, capSent);
                                        throw OmnixException.Provider(_providerDisplayName + ": " +
                                            tracker.LastError + "." +
                                            "; category=" + (streamEvent == ProviderStreamEvent.Error
                                                ? "stream_error" : "stream_malformed") +
                                            "; provider_response_body=REDACTED");
                                    }
                                    if (chunk == null) break; // [DONE]
                                    // Terminal already seen: only a
                                    // bounded number of metadata
                                    // trailers (usage) may follow. A
                                    // gateway holding the socket open
                                    // with keepalives after finish
                                    // must not stall a complete answer
                                    // into the round timeout.
                                    if (sawChunk && sawTerminalChunk &&
                                        ++postTerminalTrailers > 4) break;
                                    if (streamEvent == ProviderStreamEvent.Terminal)
                                    {
                                        sawTerminalChunk = true;
                                        if (_anthropic ||
                                            _mode == CustomApiMode.Gemini ||
                                            ProviderProtocol.SafeBool(chunk["done"]) == true)
                                            breakAfterChunk = true;
                                        else if (postTerminalTimer == null)
                                        {
                                            var cts = streamCts;
                                            postTerminalTimer =
                                                new System.Threading.Timer(
                                                    _ =>
                                                    {
                                                        postTerminalSilenceHit = true;
                                                        try { cts.Cancel(); }
                                                        catch { }
                                                    }, null, 3000,
                                                    System.Threading.Timeout.Infinite);
                                        }
                                    }
                                    // Activity heartbeat: tool-call and
                                    // reasoning deltas are provider life,
                                    // even with no visible text. Null =
                                    // real chunk (generation evidence,
                                    // vetoes any resend); "" is reserved
                                    // for transport keepalives only.
                                    // Provider "ping" frames are
                                    // keepalives, not generation
                                    // evidence: heartbeat only.
                                    string chunkType = ProviderProtocol.ScalarText(chunk["type"]);
                                    if (chunkType == "ping")
                                    {
                                        if (onDelta != null) onDelta(string.Empty);
                                        continue;
                                    }
                                    sawChunk = true;
                                    emitDelta(null);

                                    model = BoundedLabel(ProviderProtocol.ScalarText(chunk["model"])) ?? model;
                                    int? chunkPrompt, chunkCompletion;
                                    ProviderProtocol.ExtractUsage(chunk, out chunkPrompt, out chunkCompletion);
                                    // Cumulative counts never shrink:
                                    // a later cache-only usage chunk
                                    // must not overwrite the real total.
                                    if (chunkPrompt.HasValue) promptTokens = Math.Max(promptTokens, chunkPrompt.Value);
                                    if (chunkCompletion.HasValue) completionTokens = Math.Max(completionTokens, chunkCompletion.Value);
                                    string reasoningDelta = ProviderProtocol.ExtractReasoningText(
                                        NestedToken(FirstChoice(chunk), "delta")) ??
                                        // Anthropic thinking_delta: delta.thinking
                                        ProviderProtocol.ScalarText(NestedToken(chunk, "delta", "thinking")) ??
                                        // Anthropic thinking in
                                        // content_block_start.
                                        ProviderProtocol.ExtractReasoningText(
                                            NestedToken(chunk, "content_block"));
                                    if (reasoningDelta == null &&
                                        _mode == CustomApiMode.Gemini)
                                        // Custom-Gemini thought parts are
                                        // reasoning (dedicated adapter
                                        // counts them; this path reported 0).
                                        reasoningDelta = ProviderProtocol
                                            .ParseGeminiThoughtText(chunk);
                                    if (reasoningDelta != null)
                                        reasoningChars += reasoningMerger
                                            .Append(reasoningDelta).Length;

                                    if (_mode == CustomApiMode.Gemini)
                                    {
                                        string delta = textMerger.Append(
                                            ProviderProtocol.ParseGeminiText(chunk));
                                        if (!string.IsNullOrEmpty(delta))
                                        {
                                            if (sb.Length + delta.Length > MaxAssistantChars)
                                                throw OmnixException.Provider(_providerDisplayName + " streamed an over-sized assistant response.");
                                            sb.Append(delta);
                                            emitDelta(delta);
                                        }
                                        // A terminal chunk repeating an
                                        // earlier functionCall is one call
                                        // (dedicated Gemini adapter rule);
                                        // identical calls in the SAME chunk
                                        // are parallel and stay.
                                        // Previous-chunk dedupe only:
                                        // A,B,A is legitimate.
                                        var priorGeminiCalls =
                                            geminiCallDeduper.PreviousKeys;
                                        var chunkGeminiCalls =
                                            new List<string>();
                                        foreach (var call in ProviderProtocol.ParseGeminiFunctionCalls(chunk))
                                        {
                                            var decoded = DecodeProviderToolCall("", call.Key, call.Value);
                                            string callKey = decoded.Name + "\n" +
                                                decoded.ArgumentsJson;
                                            bool duplicate = false;
                                            if (priorGeminiCalls.Remove(callKey))
                                                duplicate = true;
                                            if (!duplicate)
                                                AddNativeCall(nativeCalls, decoded);
                                            chunkGeminiCalls.Add(callKey);
                                        }
                                        geminiCallDeduper.ReplacePrevious(
                                            chunkGeminiCalls);
                                    }
                                    else if (_anthropic)
                                    {
                                        string type = ProviderProtocol.ScalarText(chunk["type"]) ?? "";
                                        string deltaType = ProviderProtocol.ScalarText(NestedToken(chunk, "delta", "type"));
                                        // Nullable: forcing slot 0 when index is omitted or
                                        // string-typed split the tool block from its
                                        // input_json_delta (most-recent fallback exists).
                                        int? index = ProviderProtocol.SafeInt(chunk["index"]);
                                        if (type == "content_block_start" &&
                                            ProviderProtocol.IsHostedToolType(
                                                NestedToken(chunk, "content_block", "type")))
                                        {
                                            if (index.HasValue)
                                                hostedToolIndexes.Add(index.Value);
                                            string hostedId = BoundedLabel(
                                                ProviderProtocol.ScalarText(
                                                    NestedToken(chunk, "content_block", "id")));
                                            if (!string.IsNullOrEmpty(hostedId))
                                                hostedToolIds.Add(hostedId);
                                        }
                                        if (type == "content_block_start" &&
                                            string.Equals(ProviderProtocol.ScalarText(NestedToken(chunk, "content_block", "type")), "tool_use", StringComparison.OrdinalIgnoreCase))
                                        {
                                            if (index.HasValue)
                                                hostedToolIndexes.Remove(index.Value);
                                            var acc = AccumulatorForDelta(accumulators, orderedAccumulators, index,
                                                BoundedLabel(ProviderProtocol.ScalarText(NestedToken(chunk, "content_block", "id"))));
                                            acc.Id = MergeLabel(acc.Id, BoundedLabel(ProviderProtocol.ScalarText(NestedToken(chunk, "content_block", "id"))));
                                            acc.Name = MergeLabel(acc.Name, BoundedLabel(ProviderProtocol.ScalarText(NestedToken(chunk, "content_block", "name"))));
                                            // Seed vs delta arbitration:
                                            // a non-empty block-start
                                            // input is the result only
                                            // if no input_json_delta
                                            // arrives; appending both
                                            // spliced seed+delta into
                                            // corrupt arguments.
                                            // Present scalar/array
                                            // input seeds the malformed
                                            // sentinel inside
                                            // SeedFromBlockStart.
                                            acc.AnthropicInput.SeedFromBlockStart(
                                                NestedToken(chunk, "content_block", "input"));
                                            if (acc.AnthropicInput.Length >
                                                    MaxToolArgumentChars)
                                                throw OmnixException.Provider(_providerDisplayName +
                                                    " streamed over-sized tool arguments; response rejected.");
                                        }
                                        else if (type == "content_block_delta" &&
                                                 (deltaType == null ||
                                                  string.Equals(deltaType, "input_json_delta", StringComparison.OrdinalIgnoreCase)) &&
                                                 !(index.HasValue &&
                                                   hostedToolIndexes.Contains(index.Value)) &&
                                                 NestedToken(chunk, "delta", "partial_json") != null)
                                        {
                                            var acc = AccumulatorForDelta(accumulators, orderedAccumulators, index, null);
                                            var partialToken = NestedToken(chunk, "delta", "partial_json");
                                            if (partialToken != null &&
                                                partialToken.Type != JTokenType.Null)
                                            {
                                                // Non-string partial_json was
                                                // silently dropped and the
                                                // tool ran with "{}" args.
                                                // Object = whole-args dialect
                                                // (replace); scalar/array =
                                                // malformed sentinel.
                                                string partial = ProviderProtocol.ScalarText(partialToken);
                                                if (partial != null)
                                                {
                                                    if (acc.AnthropicInput.WouldExceed(
                                                            partial, MaxToolArgumentChars) ||
                                                        (string.IsNullOrWhiteSpace(partial) &&
                                                         acc.AnthropicInput.ExceedsCapWith(
                                                             partial, MaxToolArgumentChars)))
                                                        throw OmnixException.Provider(_providerDisplayName +
                                                            " streamed over-sized tool arguments; response rejected.");
                                                    acc.AnthropicInput.AppendDelta(partial);
                                                }
                                                else if (partialToken.Type == JTokenType.Object)
                                                {
                                                    // Whole-args object
                                                    // (sole-{value}
                                                    // unwraps inside
                                                    // ArgumentText).
                                                    acc.Arguments.Length = 0;
                                                    AppendToolArguments(acc,
                                                        ArgumentText(partialToken));
                                                }
                                                else
                                                {
                                                    acc.Arguments.Length = 0;
                                                    AppendToolArguments(acc,
                                                        "__MALFORMED_NATIVE_TOOL_ARGUMENTS__");
                                                }
                                            }
                                        }

                                        // Some gateways put the first text
                                        // fragment in content_block_start
                                        // (content_block.text) instead of a
                                        // delta; dropping it lost the head
                                        // of the answer.
                                        if (type == "content_block_start" &&
                                            string.Equals(ProviderProtocol.ScalarText(NestedToken(chunk, "content_block", "type")), "text", StringComparison.OrdinalIgnoreCase))
                                        {
                                            string initial = textMerger.Append(
                                                ProviderProtocol.ScalarText(NestedToken(chunk, "content_block", "text")));
                                            if (!string.IsNullOrEmpty(initial))
                                            {
                                                if (sb.Length + initial.Length > MaxAssistantChars)
                                                    throw OmnixException.Provider(_providerDisplayName + " streamed an over-sized assistant response.");
                                                sb.Append(initial);
                                                onDelta(initial);
                                            }
                                        }
                                        string delta = textMerger.Append(
                                            ProviderProtocol.ScalarText(NestedToken(chunk, "delta", "text")));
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
                                        // tool_calls as a bare object, not a 1-element array,
                                        // is the same delta (ValueArray wraps it).
                                        var toolDeltas = ProviderProtocol.ValueArray(ChoiceToken(chunk, "delta", "tool_calls"));
                                        if (toolDeltas != null &&
                                            (toolDeltas.OfType<JObject>().Any() ||
                                             toolDeltas.Select(ProviderProtocol.ValueObject).Any(x => x != null)))
                                        {
                                            sawNativeToolCalls = true;
                                            int deltaPosition = 0;
                                            foreach (JObject toolDelta in toolDeltas.Select(ProviderProtocol.ValueObject).Where(x => x != null))
                                            {
                                                int? index = ProviderProtocol.SafeInt(toolDelta["index"]);
                                                // Several entries in ONE chunk with no
                                                // index/id are parallel calls: array
                                                // position is their identity, else
                                                // they merge into one corrupt call.
                                                if (!index.HasValue && toolDeltas.Count > 1 &&
                                                    string.IsNullOrEmpty(BoundedLabel(
                                                        ProviderProtocol.ScalarText(toolDelta["id"]))))
                                                    index = deltaPosition;
                                                deltaPosition++;
                                                string id = BoundedLabel(ProviderProtocol.ScalarText(toolDelta["id"]));
                                                // Hosted/server entries
                                                // in a delta are
                                                // provider-side, never
                                                // a local call; their
                                                // untyped continuations
                                                // are skipped too. A
                                                // new id at the same
                                                // index is a new call.
                                                if (ProviderProtocol.IsHostedToolType(
                                                        toolDelta["type"]))
                                                {
                                                    if (index.HasValue)
                                                        hostedToolIndexes.Add(index.Value);
                                                    if (!string.IsNullOrEmpty(id))
                                                        hostedToolIds.Add(id);
                                                    continue;
                                                }
                                                if ((!string.IsNullOrEmpty(id) &&
                                                     hostedToolIds.Contains(id)) ||
                                                    (index.HasValue &&
                                                     hostedToolIndexes.Contains(index.Value) &&
                                                     string.IsNullOrEmpty(id)))
                                                    continue;
                                                string name = BoundedLabel(ProviderProtocol.ScalarText(NestedToken(toolDelta, "function", "name")));
                                                var acc = AccumulatorForDelta(accumulators, orderedAccumulators, index, id,
                                                    hasName: !string.IsNullOrEmpty(name));
                                                JToken argsToken = NestedToken(toolDelta, "function", "arguments");
                                                bool wholeArgs;
                                                string args = StreamingArgsText(
                                                    argsToken, out wholeArgs);
                                                acc.Id = MergeLabel(acc.Id, id);
                                                acc.Name = MergeLabel(acc.Name, name);
                                                // String fragments accumulate
                                                // across deltas; a whole-object
                                                // arguments value replaces any
                                                // partial text (gateway dialect).
                                                if (wholeArgs)
                                                    acc.Arguments.Length = 0;
                                                AppendToolArguments(acc, args);
                                            }
                                        }
                                        else if (!sawNativeToolCalls)
                                        {
                                            var legacy = ProviderProtocol.ValueObject(ChoiceToken(chunk, "delta", "function_call"));
                                            if (legacy != null)
                                            {
                                                var acc = AccumulatorForDelta(accumulators, orderedAccumulators, 0, null);
                                                string name = BoundedLabel(ProviderProtocol.ScalarText(legacy["name"]));
                                                JToken legacyArgs = legacy["arguments"];
                                                bool wholeLegacyArgs;
                                                string args = StreamingArgsText(
                                                    legacyArgs, out wholeLegacyArgs);
                                                acc.Name = MergeLabel(acc.Name, name);
                                                // Same whole-object replace
                                                // rule as tool_calls above.
                                                if (wholeLegacyArgs)
                                                    acc.Arguments.Length = 0;
                                                AppendToolArguments(acc, args);
                                            }
                                        }

                                        string delta = ProviderProtocol.ExtractOpenAiContent(
                                            ChoiceToken(chunk, "delta", "content"));
                                        if (string.IsNullOrEmpty(delta))
                                            delta = ProviderProtocol.ScalarText(
                                                ChoiceToken(chunk, "delta", "refusal"));
                                        // Weak gateways send one final
                                        // message-shaped chunk instead of
                                        // deltas. Read it only when nothing
                                        // streamed yet, so a full-text
                                        // trailer after real deltas never
                                        // duplicates the answer.
                                        string streamedMessageText = null;
                                        // Text dedupe gates on sb, tool
                                        // extraction only on no delta
                                        // accumulators: text deltas then
                                        // a message-shaped final chunk
                                        // carrying tool_calls must still
                                        // execute the call.
                                        // Delta TEXT beside message-shaped
                                        // tool_calls (final chunk) must not
                                        // gate the calls out; only real
                                        // delta tool accumulators do. An
                                        // empty placeholder accumulator is
                                        // not a real delta call either.
                                        bool hasDeltaCalls = false;
                                        foreach (var existing in orderedAccumulators)
                                            if (!string.IsNullOrEmpty(existing.Name) ||
                                                existing.Arguments.Length > 0)
                                                hasDeltaCalls = true;
                                        if (!hasDeltaCalls)
                                        {
                                            if (sb.Length == 0 &&
                                                string.IsNullOrEmpty(delta))
                                                streamedMessageText = ProviderProtocol.ExtractOpenAiContent(
                                                    ChoiceToken(chunk, "message", "content"));
                                            if (sb.Length == 0 &&
                                                string.IsNullOrEmpty(delta) &&
                                                string.IsNullOrEmpty(streamedMessageText))
                                                streamedMessageText = ProviderProtocol.ScalarText(
                                                    ChoiceToken(chunk, "message", "refusal"));
                                            bool messageShape =
                                                ChoiceToken(chunk, "message", "tool_calls") != null ||
                                                ChoiceToken(chunk, "message", "function_call") != null;
                                            var messageCalls = !messageShape ? null
                                                : ProviderProtocol.ValueArray(
                                                ChoiceToken(chunk, "message", "tool_calls"));
                                            if (messageCalls == null || messageCalls.Count == 0)
                                            {
                                                // Legacy message-shaped trailer:
                                                // function_call beside finish_reason
                                                // "function_call" was dropped and
                                                // the turn failed empty_response.
                                                var messageLegacy = ProviderProtocol.ValueObject(
                                                    ChoiceToken(chunk, "message", "function_call"));
                                                if (messageLegacy != null && messageLegacy.Count > 0)
                                                {
                                                    var legacyAcc = AccumulatorFor(accumulators,
                                                        orderedAccumulators,
                                                        "m" + orderedAccumulators.Count);
                                                    legacyAcc.Name = BoundedLabel(ProviderProtocol.ScalarText(
                                                        messageLegacy["name"]));
                                                    AppendToolArguments(legacyAcc, ArgumentText(
                                                        messageLegacy["arguments"]));
                                                }
                                            }
                                            if (messageCalls != null)
                                                foreach (JObject messageCall in messageCalls.Select(ProviderProtocol.ValueObject).Where(x => x != null))
                                                {
                                                    if (ProviderProtocol.IsHostedToolType(
                                                            messageCall["type"]))
                                                        continue;
                                                    var acc = AccumulatorFor(accumulators,
                                                        orderedAccumulators,
                                                        "m" + orderedAccumulators.Count);
                                                    acc.Id = BoundedLabel(ProviderProtocol.ScalarText(messageCall["id"]));
                                                    acc.Name = BoundedLabel(ProviderProtocol.ScalarText(
                                                        NestedToken(messageCall, "function", "name")));
                                                    AppendToolArguments(acc, ArgumentText(
                                                        NestedToken(messageCall, "function", "arguments")));
                                                }
                                            if (!string.IsNullOrEmpty(streamedMessageText))
                                                delta = streamedMessageText;
                                        }
                                        delta = textMerger.Append(delta);
                                        if (!string.IsNullOrEmpty(delta))
                                        {
                                            if (sb.Length + delta.Length > MaxAssistantChars)
                                                throw OmnixException.Provider(_providerDisplayName + " streamed an over-sized assistant response.");
                                            sb.Append(delta);
                                            emitDelta(delta);
                                        }
                                    }
                                    if (breakAfterChunk) break;
                                }
                              }
                              catch (OperationCanceledException)
                                  when (keepaliveLimitHit && tracker.IsComplete ||
                                        postTerminalSilenceHit &&
                                        tracker.IsComplete)
                              {
                                  // Bounded post-terminal keepalive grace
                                  // exhausted: return the finished answer.
                              }
                              catch (IOException)
                              {
                                  // Connection reset after the terminal
                                  // marker: the answer is complete;
                                  // discarding it for a missing FIN
                                  // loses a finished reply. Before
                                  // terminal it stays a transport
                                  // failure (classified below).
                                  if (!tracker.IsComplete) throw;
                              }
                              finally
                              {
                                  if (postTerminalTimer != null)
                                      postTerminalTimer.Dispose();
                              }
                            }
                            // A held ambiguous short repeat with no
                            // disambiguating chunk was real content.
                            string flushedText = textMerger.Flush();
                            if (!string.IsNullOrEmpty(flushedText))
                            {
                                if (sb.Length + flushedText.Length > MaxAssistantChars)
                                    throw OmnixException.Provider(_providerDisplayName + " streamed an over-sized assistant response.");
                                sb.Append(flushedText);
                                onDelta(flushedText);
                            }
                            reasoningChars += reasoningMerger.Flush().Length;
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
                                if (ProviderProtocol.ShouldAcceptEofWithVerdict(finishReason))
                                {
                                    // Verdict known (message_delta
                                    // stop_reason), only message_stop
                                    // missing: keep the real finish
                                    // reason, tool calls included.
                                    Logger.Gateway("Provider stream ended at clean EOF after a terminal verdict; accepting response as labelled. provider=" +
                                                   _providerDisplayName);
                                }
                                else if (ProviderProtocol.ShouldAcceptEofWithoutTerminal(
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
            catch (JsonException)
            {
                // A 200 JSON body/stream chunk that does not
                // parse: malformed provider response, honestly
                // categorized, never a transport retry.
                throw OmnixException.Provider(_providerDisplayName +
                    " returned malformed JSON." +
                    "; category=invalid_response; provider_response_body=REDACTED");
            }
            catch (InvalidDataException)
            {
                throw OmnixException.Provider(_providerDisplayName +
                    " returned a malformed or over-sized response." +
                    "; category=invalid_response; provider_response_body=REDACTED");
            }
            catch (IOException ex)
            {
                // Mid-body reset (after headers, before terminal):
                // same network failure as a reset before headers, so
                // retry/circuit accounting must not depend on header
                // timing. Visible-output veto still prevents resend
                // after partial text.
                throw OmnixException.Network(
                    ProviderProtocol.TransportErrorDetails(_providerDisplayName, ex));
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
                var geminiPageTokens = new HashSet<string>(StringComparer.Ordinal);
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
                                    RetryAfterSeconds(response),
                                    false, false);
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
                            var root = ProviderProtocol.ParseCatalogRoot(json);
                            int? catalogError = ProviderProtocol.EmbeddedErrorStatus(root);
                            if (catalogError.HasValue)
                                throw HttpStatusMapper.Map(catalogError.Value,
                                    root["error"] != null ? root["error"].ToString(Formatting.None) : "",
                                    _providerDisplayName,
                                    ProviderProtocol.EmbeddedRetryAfterSeconds(root),
                                    false, false);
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
                                string nextRaw = ProviderProtocol.ScalarText(root["nextPageToken"]);
                                string geminiNext = nextRaw == null ? null : nextRaw.Trim();
                                // Cycle guard (A->B->A), same as the
                                // Anthropic cursor set: an immediate-
                                // repeat check alone burned all 50
                                // catalog pages on a cycling token.
                                if (list.Count == geminiBeforePage && page > 0 ||
                                    string.IsNullOrEmpty(geminiNext) || geminiNext.Length > 2048 ||
                                    !geminiPageTokens.Add(geminiNext) || list.Count >= MaxModelCount)
                                    return list;
                                geminiPageToken = geminiNext;
                                continue;
                            }
                            // {value:[...]} data/result is the
                            // same catalog page; bare casts
                            // emptied Anthropic/paged catalogs
                            // (no ParseDataModels fallback) and
                            // threw "no data array" beside models.
                            // Non-sole {value:[...],page:1}
                            // data/result is the same page;
                            // sole-only navigation threw "no
                            // data array" on paged catalogs
                            // (no ParseDataModels fallback).
                            var dataArray = ProviderProtocol.NavArray(root["data"]) ??
                                ProviderProtocol.ValueArray(root["data"]);
                            // Empty data[] must not shadow a
                            // populated result[] (paged catalogs).
                            if (_pagedCatalog &&
                                (dataArray == null || dataArray.Count == 0))
                                dataArray = ProviderProtocol.NavArray(root["result"]) ??
                                    ProviderProtocol.ValueArray(root["result"]) ??
                                    dataArray;
                            if (dataArray == null && !_pagedCatalog)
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
                                                        int cursorBeforePage = list.Count;
                            int beforePage = cursorBeforePage;
                            if (dataArray != null)
                            foreach (var item in dataArray)
                            {
                                var m = ProviderProtocol.CatalogEntryObject(item);
                                // {name} instead of {id} (and blank id
                                // beside a name) is a weak-catalog shape
                                // for every catalog kind, not only paged.
                                var itemObj = m;
                                string id = m != null
                                    ? ProviderProtocol.NormalizeModelId(
                                          ProviderProtocol.CatalogEntryId(m))
                                    : null;
                                if (id == null && itemObj != null)
                                    id = ProviderProtocol.NormalizeModelId(
                                        ProviderProtocol.FirstNonWhitespace(
                                            ProviderProtocol.SafeString(itemObj["name"])));
                                if (id == null)
                                    id = ProviderProtocol.NormalizeModelId(
                                        ProviderProtocol.ModelIdText(item));
                                if (id != null && seenModels.Add(id))
                                    list.Add(id);
                                if (list.Count >= MaxModelCount) return list;
                            }
                            // Present-but-empty/invalid data must not
                            // mask the fallback shapes ParseDataModels
                            // reads ({models:[...]} beside data:[]):
                            // the catalog listed nothing although
                            // models were right there.
                            if (!_pagedCatalog && !_anthropic &&
                                list.Count == beforePage)
                            {
                                foreach (string id in
                                         ProviderProtocol.ParseDataModels(root))
                                {
                                    if (list.Count >= MaxModelCount) break;
                                    if (seenModels.Add(id)) list.Add(id);
                                }
                                return list;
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
                            // has_more/last_id pagination is not
                            // Anthropic-only: compatible gateways
                            // use the same cursor shape.
                            if (ProviderProtocol.SafeBool(root["has_more"]) != true) return list;
                            string cursorRaw = ProviderProtocol.ScalarText(root["last_id"]);
                            cursor = cursorRaw == null ? null : cursorRaw.Trim();
                            string next = string.IsNullOrWhiteSpace(cursor) ? null : cursor;
                            if (next != null && next.Length > 512) next = null;
                            // A broken/repeated cursor must not discard
                            // the models already listed: return the
                            // partial catalog the user can pick from.
                            if (list.Count == cursorBeforePage && page > 0 ||
                                string.IsNullOrEmpty(next) ||
                                !cursors.Add(next))
                                return list;
                            cursor = next;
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
                // Binding wait is the MAX of Retry-After,
                // retry-after-ms and ratelimit-reset hints: a
                // short Retry-After beside a long reset resent
                // into the still-closed limit.
                var retryAfter = response.Headers.RetryAfter;
                double seconds = -1;
                if (retryAfter != null && retryAfter.Delta.HasValue)
                    seconds = Math.Max(seconds,
                        retryAfter.Delta.Value.TotalSeconds);
                if (retryAfter != null && retryAfter.Date.HasValue)
                    seconds = Math.Max(seconds,
                        (retryAfter.Date.Value -
                            DateTimeOffset.UtcNow).TotalSeconds);
                double ms;
                if (TryRetryAfterMsHeader(response, out ms))
                    seconds = Math.Max(seconds, ms / 1000.0);
                int? reset = RateLimitResetSeconds(response);
                if (reset.HasValue)
                    seconds = Math.Max(seconds, reset.Value);
                // Invalid typed values ("30s", "30.5") never reach
                // Headers.RetryAfter: salvage the raw header text.
                System.Collections.Generic.IEnumerable<string> rawValues;
                if (response.Headers.TryGetValues(
                        "Retry-After", out rawValues))
                    foreach (string raw in rawValues)
                    {
                        int? salvaged =
                            ProviderProtocol.ParseRetryAfterHeader(
                                raw, DateTimeOffset.UtcNow) ??
                            ProviderProtocol.ParseRetryAfterText(raw);
                        if (salvaged.HasValue)
                            seconds = Math.Max(seconds,
                                salvaged.Value);
                    }
                if (seconds < 0 &&
                    !(retryAfter != null &&
                      (retryAfter.Delta.HasValue ||
                       retryAfter.Date.HasValue)))
                    return null;
                if (seconds < 0) seconds = 0;
                if (seconds > 3600) seconds = 3600;
                return (int)Math.Ceiling(seconds);
            }
            catch { }
            return null;
        }

        private static int? RateLimitResetSeconds(
            System.Net.Http.HttpResponseMessage response)
        {
            string[] names =
            {
                "x-ratelimit-reset-requests",
                "x-ratelimit-reset-tokens",
                "anthropic-ratelimit-requests-reset",
                "anthropic-ratelimit-tokens-reset",
                "x-ratelimit-reset"
            };
            int? best = null;
            foreach (string name in names)
            {
                System.Collections.Generic.IEnumerable<string> values;
                if (!response.Headers.TryGetValues(name, out values))
                    continue;
                foreach (string value in values)
                {
                    int? parsed = ProviderProtocol
                        .ParseRateLimitResetSeconds(
                            value, DateTimeOffset.UtcNow);
                    // The binding limit is the later reset.
                    if (parsed.HasValue &&
                        (!best.HasValue || parsed.Value > best.Value))
                        best = parsed;
                }
            }
            return best;
        }

        private static bool TryRetryAfterMsHeader(
            System.Net.Http.HttpResponseMessage response, out double ms)
        {
            ms = -1;
            foreach (string name in new[] { "retry-after-ms", "x-retry-after-ms" })
            {
                System.Collections.Generic.IEnumerable<string> values;
                if (!response.Headers.TryGetValues(name, out values)) continue;
                foreach (string value in values)
                {
                    double parsed;
                    if (double.TryParse((value ?? "").Trim(),
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture,
                            out parsed) &&
                        !double.IsNaN(parsed) && !double.IsInfinity(parsed) &&
                        parsed >= 0)
                    {
                        if (parsed > ms) ms = parsed;
                    }
                }
            }
            return ms >= 0;
        }

    }
}
