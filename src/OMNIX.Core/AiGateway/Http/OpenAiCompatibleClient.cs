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
                req.Headers.Authorization =
                    new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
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
                    var root = string.IsNullOrWhiteSpace(argumentsJson) ? new JObject()
                        : ProviderProtocol.ParseObjectBounded(argumentsJson);
                    string tool = ToolNames.Normalize(ProviderProtocol.SafeString(root["tool"]) ?? "");
                    JToken args = root["args"];
                    string argsJson = args == null ? "{}" :
                        args.Type == JTokenType.String ? (string)args : args.ToString(Formatting.None);
                    return new ProviderToolCall { Id = id ?? "", Name = tool, ArgumentsJson = string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson };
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
            public readonly StringBuilder Arguments = new StringBuilder();
        }

        private StreamingToolAccumulator AccumulatorFor(
            Dictionary<string, StreamingToolAccumulator> accumulators,
            List<StreamingToolAccumulator> ordered, string key)
        {
            StreamingToolAccumulator acc;
            if (accumulators.TryGetValue(key, out acc)) return acc;
            if (accumulators.Count >= MaxStreamingToolCalls)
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
            int? index, string id)
        {
            if (index.HasValue)
            {
                if (index.Value < 0)
                    throw OmnixException.Provider(_providerDisplayName +
                        " streamed a negative tool-call index; response rejected.");
                return AccumulatorFor(accumulators, ordered, "i" + index.Value);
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
            if (acc.Arguments.Length + fragment.Length > MaxToolArgumentChars)
                throw OmnixException.Provider(_providerDisplayName +
                    " streamed over-sized tool arguments; response rejected.");
            acc.Arguments.Append(fragment);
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
            // An empty tool_calls array beside a legacy function_call
            // (some gateways emit both fields) must not swallow the call.
            if (calls != null && calls.Count > 0)
            {
                foreach (JObject call in calls.OfType<JObject>())
                {
                    // Same cap as streaming: a non-streaming body must not
                    // smuggle unbounded tool calls past AddNativeCall.
                    if (result.Count >= MaxStreamingToolCalls)
                        throw OmnixException.Provider("Provider returned too many tool calls; response rejected.");
                    string id = BoundedLabel(ProviderProtocol.SafeString(call["id"])) ?? "";
                    string name = BoundedLabel(ProviderProtocol.SafeString(call.SelectToken("function.name"))) ?? "";
                    string args = ArgumentText(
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
                        ArgumentText(legacy["arguments"])));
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
                string args = part["input"] != null ? part["input"].ToString(Formatting.None) : "{}";
                result.Add(DecodeProviderToolCall(id, name, args));
            }
            return result;
        }

        private static List<ProviderToolCall> MaterializeStreamingCalls(
            List<StreamingToolAccumulator> ordered)
        {
            var result = new List<ProviderToolCall>();
            foreach (var a in ordered)
                result.Add(DecodeProviderToolCall(a.Id, a.Name, a.Arguments.ToString()));
            return result;
        }

        private string _configuredModel;
        // Set after a model rejects max_tokens by name (newer OpenAI
        // models require max_completion_tokens); toggled back if a
        // later model rejects that name instead. Same selected model,
        // same cap value, only the parameter name changes.
        private bool _useMaxCompletionTokens;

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

        public void SetModel(string model) { _configuredModel = model; }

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

            string capParameter = _useMaxCompletionTokens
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
                    { "maxOutputTokens", request.MaxOutputTokens }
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
            bool sawDelta = false;
            // Empty heartbeat deltas are liveness, not partial output:
            // they must not veto the native-tool fallback resend.
            Action<string> tracked = onDelta == null ? (Action<string>)null
                : part => { if (!string.IsNullOrEmpty(part)) sawDelta = true; onDelta(part); };
            try
            {
                string body = BuildPayload(request, stream);
                return await SendRawAsync(body, apiKey, tracked, ct).ConfigureAwait(false);
            }
            catch (OmnixException ex)
            {
                // Output-cap parameter renamed by this model: resend the
                // identical request once with the other name. Never after
                // partial output, never a different model.
                if (!sawDelta && !_anthropic &&
                    _mode != CustomApiMode.Gemini &&
                    ProviderProtocol.ProviderCategory(ex.TechnicalDetails) ==
                        "max_tokens_unsupported")
                {
                    _useMaxCompletionTokens = !_useMaxCompletionTokens;
                    Logger.Gateway("Provider rejected the output-cap parameter name; resending with " +
                        (_useMaxCompletionTokens ? "max_completion_tokens" : "max_tokens") +
                        ". provider=" + _providerDisplayName);
                    string retryBody = BuildPayload(request, stream);
                    return await SendRawAsync(retryBody, apiKey, tracked, ct).ConfigureAwait(false);
                }
                // Never resend after partial output: the retry would splice
                // a second answer onto the deltas already shown/billed.
                if (!sawDelta && request != null && request.UseNativeTools && IsNativeToolSchemaRejection(ex))
                {
                    Logger.Gateway("Provider rejected native tool schema; retrying this provider turn with OMNIX text-protocol fallback. provider=" +
                                   _providerDisplayName + "; category=native_tools_unsupported");
                    var fallback = new ChatRequest
                    {
                        SystemPrompt = request.SystemPrompt,
                        History = request.History,
                        UserTurn = request.UserTurn,
                        UseNativeTools = false,
                        MaxOutputTokens = request.MaxOutputTokens
                    };
                    string body = BuildPayload(fallback, stream);
                    return await SendRawAsync(body, apiKey, tracked, ct).ConfigureAwait(false);
                }
                throw;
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
                        bool jsonResponse = string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase) ||
                            (mediaType != null && mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase));
                        if (onDelta == null || jsonResponse)
                        {
                            string full = await SseLineReader.ReadBodyBoundedAsync(response.Content, MaxJsonBodyBytes, ct).ConfigureAwait(false);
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
                                    .Where(x => ProviderProtocol.SafeString(x["type"]) == "text")
                                    .Select(x => ProviderProtocol.SafeString(x["text"]) ?? ""));
                                reasoningChars += (root["content"] as JArray ?? new JArray())
                                    .OfType<JObject>()
                                    .Where(x => ProviderProtocol.SafeString(x["type"]) == "thinking")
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
                            var accumulators = new Dictionary<string, StreamingToolAccumulator>();
                            var orderedAccumulators = new List<StreamingToolAccumulator>();
                            var tracker = new ProviderStreamTracker();
                            using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                            {
                                foreach (string data in SseLineReader.ReadDataLines(stream, ct))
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
                                    // Activity heartbeat: tool-call and
                                    // reasoning deltas are provider life,
                                    // even with no visible text. Empty
                                    // delta updates gateway watchdog only.
                                    onDelta(string.Empty);

                                    model = BoundedLabel(ProviderProtocol.SafeString(chunk.SelectToken("model"))) ?? model;
                                    int? chunkPrompt, chunkCompletion;
                                    ProviderProtocol.ExtractUsage(chunk, out chunkPrompt, out chunkCompletion);
                                    if (chunkPrompt.HasValue) promptTokens = chunkPrompt.Value;
                                    if (chunkCompletion.HasValue) completionTokens = chunkCompletion.Value;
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
                                            onDelta(delta);
                                        }
                                        foreach (var call in ProviderProtocol.ParseGeminiFunctionCalls(chunk))
                                            AddNativeCall(nativeCalls, DecodeProviderToolCall("", call.Key, call.Value));
                                    }
                                    else if (_anthropic)
                                    {
                                        string type = ProviderProtocol.SafeString(chunk["type"]) ?? "";
                                        int index = ProviderProtocol.SafeInt(chunk["index"]) ?? 0;
                                        if (type == "content_block_start" &&
                                            string.Equals(ProviderProtocol.SafeString(chunk.SelectToken("content_block.type")), "tool_use", StringComparison.OrdinalIgnoreCase))
                                        {
                                            var acc = AccumulatorForDelta(accumulators, orderedAccumulators, index, null);
                                            acc.Id = MergeLabel(acc.Id, BoundedLabel(ProviderProtocol.SafeString(chunk.SelectToken("content_block.id"))));
                                            acc.Name = MergeLabel(acc.Name, BoundedLabel(ProviderProtocol.SafeString(chunk.SelectToken("content_block.name"))));
                                            var input = chunk.SelectToken("content_block.input") as JObject;
                                            if (input != null && input.Count > 0 && acc.Arguments.Length == 0)
                                                AppendToolArguments(acc, input.ToString(Formatting.None));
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
                                            AppendToolArguments(acc, partial);
                                        }

                                        string delta = ProviderProtocol.SafeString(chunk.SelectToken("delta.text"));
                                        if (!string.IsNullOrEmpty(delta))
                                        {
                                            if (sb.Length + delta.Length > MaxAssistantChars)
                                                throw OmnixException.Provider(_providerDisplayName + " streamed an over-sized assistant response.");
                                            sb.Append(delta);
                                            onDelta(delta);
                                        }
                                    }
                                    else
                                    {
                                        var toolDeltas = chunk.SelectToken("choices[0].delta.tool_calls") as JArray;
                                        if (toolDeltas != null && toolDeltas.Count > 0)
                                        {
                                            sawNativeToolCalls = true;
                                            foreach (JObject toolDelta in toolDeltas.OfType<JObject>())
                                            {
                                                int? index = ProviderProtocol.SafeInt(toolDelta["index"]);
                                                string id = BoundedLabel(ProviderProtocol.SafeString(toolDelta["id"]));
                                                var acc = AccumulatorForDelta(accumulators, orderedAccumulators, index, id);
                                                string name = BoundedLabel(ProviderProtocol.SafeString(toolDelta.SelectToken("function.name")));
                                                JToken argsToken = toolDelta.SelectToken("function.arguments");
                                                string args = argsToken == null ||
                                                    argsToken.Type == JTokenType.Null
                                                    ? "" : ArgumentText(argsToken);
                                                acc.Id = MergeLabel(acc.Id, id);
                                                acc.Name = MergeLabel(acc.Name, name);
                                                // String fragments accumulate
                                                // across deltas; a whole-object
                                                // arguments value replaces any
                                                // partial text (gateway dialect).
                                                if (argsToken != null &&
                                                    argsToken.Type != JTokenType.String &&
                                                    argsToken.Type != JTokenType.Null)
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
                                                    ? "" : ArgumentText(legacyArgs);
                                                acc.Name = MergeLabel(acc.Name, name);
                                                // Same rule as tool_calls above: an
                                                // object-form value is cumulative,
                                                // so it replaces the buffer; the
                                                // legacy path appended it on every
                                                // delta and duplicated the JSON.
                                                if (legacyArgs != null &&
                                                    legacyArgs.Type != JTokenType.String &&
                                                    legacyArgs.Type != JTokenType.Null)
                                                    acc.Arguments.Length = 0;
                                                AppendToolArguments(acc, args);
                                            }
                                        }

                                        string delta = ProviderProtocol.ExtractOpenAiContent(
                                            chunk.SelectToken("choices[0].delta.content"));
                                        if (string.IsNullOrEmpty(delta))
                                            delta = ProviderProtocol.SafeString(
                                                chunk.SelectToken("choices[0].delta.refusal"));
                                        if (!string.IsNullOrEmpty(delta))
                                        {
                                            if (sb.Length + delta.Length > MaxAssistantChars)
                                                throw OmnixException.Provider(_providerDisplayName + " streamed an over-sized assistant response.");
                                            sb.Append(delta);
                                            onDelta(delta);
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
                    ProviderProtocol.TransportErrorDetails(_providerDisplayName, ex.GetType().Name));
            }
            catch (InvalidDataException)
            {
                // Over-sized/invalid-UTF-8 body or stream: a malformed
                // provider response, not a transport failure.
                throw OmnixException.Provider(_providerDisplayName +
                    " returned a malformed or over-sized response." +
                    "; category=invalid_response; provider_response_body=REDACTED");
            }
            catch (OmnixException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw OmnixException.Provider(
                    ProviderProtocol.TransportErrorDetails(_providerDisplayName, ex.GetType().Name));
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
            try
            {
                var list = new List<string>();
                var seenModels = new HashSet<string>(StringComparer.Ordinal);
                var cursors = new HashSet<string>(StringComparer.Ordinal);
                string cursor = null;
                string geminiPageToken = null;
                using (var client = CreateClient(TimeSpan.FromSeconds(20)))
                for (int page = 0; page < 50; page++)
                {
                    string url = _baseUrl + "/models" + (cursor == null ? "" : "?after_id=" + Uri.EscapeDataString(cursor));
                    if (_mode == CustomApiMode.Gemini)
                        url = _baseUrl + "/models?pageSize=1000" +
                            (geminiPageToken == null ? ""
                                : "&pageToken=" + Uri.EscapeDataString(geminiPageToken));
                    if (_catalogPath != null)
                    {
                        url = new Uri(new Uri(_baseUrl + "/"), _catalogPath).AbsoluteUri;
                        if (_pagedCatalog)
                            url += (url.IndexOf('?') >= 0 ? "&page=" : "?page=") + (page + 1);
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
                            string json = await SseLineReader.ReadBodyBoundedAsync(response.Content, MaxJsonBodyBytes, token).ConfigureAwait(false);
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
                                foreach (string id in ProviderProtocol.ParseGeminiModels(root))
                                {
                                    if (list.Count >= MaxModelCount) break;
                                    if (seenModels.Add(id)) list.Add(id);
                                }
                                // Follow nextPageToken like the dedicated
                                // Gemini adapter: returning page one only
                                // hid every later model from Settings.
                                string next = ProviderProtocol.SafeString(root["nextPageToken"]);
                                if (string.IsNullOrEmpty(next) || next.Length > 2048 ||
                                    next == geminiPageToken || list.Count >= MaxModelCount)
                                    return list;
                                geminiPageToken = next;
                                continue;
                            }
                            var dataArray = root["data"] as JArray ??
                                (_pagedCatalog ? root["result"] as JArray : null);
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
                                                        int beforePage = list.Count;
                            if (dataArray != null)
                            foreach (var item in dataArray)
                            {
                                var m = item as JObject;
                                string id = ProviderProtocol.NormalizeModelId(
                                    m != null ? ProviderProtocol.SafeString(m["id"]) ??
                                    (_pagedCatalog ? ProviderProtocol.SafeString(m["name"]) : null)
                                    : ProviderProtocol.SafeString(item));
                                if (id != null && seenModels.Add(id))
                                    list.Add(id);
                                if (list.Count >= MaxModelCount) return list;
                            }
                            if (_pagedCatalog)
                            {
                                var data = dataArray;
                                if (data == null) throw OmnixException.Provider("Model catalog has no data array.");
                                // A full page with no new ids means the
                                // endpoint ignored paging; stop instead of
                                // burning 50 catalog requests on duplicates.
                                if (data.Count < 100 || list.Count == beforePage) return list;
                                continue;
                            }
                            if (!_anthropic || ProviderProtocol.SafeBool(root["has_more"]) != true) return list;
                            cursor = ProviderProtocol.SafeString(root["last_id"]);
                            if (cursor != null && cursor.Length > 512) cursor = null;
                            // A broken/repeated cursor must not discard
                            // the models already listed: return the
                            // partial catalog the user can pick from.
                            if (string.IsNullOrEmpty(cursor) || !cursors.Add(cursor))
                                return list;
                        }
                    }
                }
                return list;
            }
            catch (OperationCanceledException)
            {
                if (!ct.IsCancellationRequested)
                    throw OmnixException.Timeout(_providerDisplayName + " model discovery timed out.");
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
                if (retryAfter == null) return null;
                double seconds;
                if (retryAfter.Delta.HasValue) seconds = retryAfter.Delta.Value.TotalSeconds;
                else if (retryAfter.Date.HasValue)
                    seconds = (retryAfter.Date.Value - DateTimeOffset.UtcNow).TotalSeconds;
                else return null;
                if (seconds < 0) seconds = 0;
                if (seconds > 3600) seconds = 3600;
                return (int)Math.Ceiling(seconds);
            }
            catch { return null; }
        }

    }
}
