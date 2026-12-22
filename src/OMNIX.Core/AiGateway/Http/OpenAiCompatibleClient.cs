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

        public OpenAiCompatibleClient(string baseUrl, string providerDisplayName, Dictionary<string, string> extraHeaders = null, bool anthropic = false, string catalogPath = null, bool pagedCatalog = false, CustomApiMode mode = CustomApiMode.OpenAi)
        {
            if (string.IsNullOrWhiteSpace(baseUrl)) throw new ArgumentException("baseUrl is required", "baseUrl");
            _baseUrl = baseUrl.TrimEnd('/');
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
            _mode = anthropic ? CustomApiMode.Anthropic : mode;
            _anthropic = _mode == CustomApiMode.Anthropic;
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
            Dictionary<int, StreamingToolAccumulator> accumulators, int index)
        {
            StreamingToolAccumulator acc;
            if (accumulators.TryGetValue(index, out acc)) return acc;
            if (index < 0 || accumulators.Count >= MaxStreamingToolCalls)
                throw OmnixException.Provider(_providerDisplayName +
                    " streamed too many tool calls; response rejected.");
            acc = new StreamingToolAccumulator();
            accumulators[index] = acc;
            return acc;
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

        private static List<ProviderToolCall> ParseOpenAiNonStreamingToolCalls(JObject root)
        {
            var result = new List<ProviderToolCall>();
            var calls = root.SelectToken("choices[0].message.tool_calls") as JArray;
            if (calls != null)
            {
                foreach (JObject call in calls.OfType<JObject>())
                {
                    // Same cap as streaming: a non-streaming body must not
                    // smuggle unbounded tool calls past AddNativeCall.
                    if (result.Count >= MaxStreamingToolCalls)
                        throw OmnixException.Provider("Provider returned too many tool calls; response rejected.");
                    string id = ProviderProtocol.SafeString(call["id"]) ?? "";
                    string name = ProviderProtocol.SafeString(call.SelectToken("function.name")) ?? "";
                    string args = ProviderProtocol.SafeString(call.SelectToken("function.arguments")) ?? "{}";
                    result.Add(DecodeProviderToolCall(id, name, args));
                }
            }
            else
            {
                var legacy = root.SelectToken("choices[0].message.function_call") as JObject;
                if (legacy != null)
                    result.Add(DecodeProviderToolCall("",
                        ProviderProtocol.SafeString(legacy["name"]) ?? "",
                        ProviderProtocol.SafeString(legacy["arguments"]) ?? "{}"));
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
                string id = ProviderProtocol.SafeString(part["id"]) ?? "";
                string name = ProviderProtocol.SafeString(part["name"]) ?? "";
                string args = part["input"] != null ? part["input"].ToString(Formatting.None) : "{}";
                result.Add(DecodeProviderToolCall(id, name, args));
            }
            return result;
        }

        private static List<ProviderToolCall> MaterializeStreamingCalls(
            Dictionary<int, StreamingToolAccumulator> accumulators)
        {
            var result = new List<ProviderToolCall>();
            foreach (var kv in accumulators.OrderBy(x => x.Key))
            {
                var a = kv.Value;
                result.Add(DecodeProviderToolCall(a.Id, a.Name, a.Arguments.ToString()));
            }
            return result;
        }

        private string _configuredModel;

        // NVIDIA hosted endpoints prefill slowly with OMNIX's full
        // prompt/history and some models generate unboundedly without
        // an output cap (Ali: every NVIDIA model timed out). Compact
        // payload + explicit max_tokens; model selection unchanged.
        internal bool IsNvidia
        {
            get
            {
                return string.Equals(_providerDisplayName, "NVIDIA",
                        StringComparison.OrdinalIgnoreCase) ||
                    (_baseUrl ?? "").IndexOf("integrate.api.nvidia.com",
                        StringComparison.OrdinalIgnoreCase) >= 0;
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

            if (IsNvidia && !_anthropic)
                payload["max_tokens"] = NvidiaMaxTokens;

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
                    payload["tools"] = ToolSchemas.BuildAnthropicTools();
                    payload["tool_choice"] = new JObject
                    {
                        { "type", "auto" },
                        { "disable_parallel_tool_use", true }
                    };
                }
                else
                {
                    payload["tools"] = ToolSchemas.BuildOpenAiTools();
                    payload["tool_choice"] = "auto";
                    payload["parallel_tool_calls"] = false;
                }
            }

            if (_anthropic)
            {
                payload["max_tokens"] = 4096;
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
                    { "functionDeclarations", ToolSchemas.BuildGeminiTools() }
                });
            return payload.ToString(Formatting.None);
        }

        public async Task<ChatResponse> SendAsync(ChatRequest request, string apiKey, string model,
            Action<string> onDelta, CancellationToken ct)
        {
            _configuredModel = model;
            bool stream = onDelta != null;
            bool sawDelta = false;
            Action<string> tracked = onDelta == null ? (Action<string>)null
                : part => { sawDelta = true; onDelta(part); };
            try
            {
                string body = BuildPayload(request, stream);
                return await SendRawAsync(body, apiKey, tracked, ct).ConfigureAwait(false);
            }
            catch (OmnixException ex)
            {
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
                        UseNativeTools = false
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
                using (var client = HttpClientFactory.CreateForEndpoint(_baseUrl))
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
                            model = ProviderProtocol.SafeString(root.SelectToken("model")) ?? model;
                            finishReason = ProviderProtocol.ExtractFinishReason(root);
                            promptTokens = ProviderProtocol.SafeInt(root.SelectToken("usage.prompt_tokens")) ?? 0;
                            completionTokens = ProviderProtocol.SafeInt(root.SelectToken("usage.completion_tokens")) ?? 0;
                            string reasoningText =
                                ProviderProtocol.SafeString(root.SelectToken("choices[0].message.reasoning_content")) ??
                                ProviderProtocol.SafeString(root.SelectToken("choices[0].message.reasoning"));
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
                                nativeCalls.AddRange(ParseAnthropicNonStreamingToolCalls(root));
                            }
                            else
                            {
                                text = ProviderProtocol.ExtractOpenAiContent(
                                    root.SelectToken("choices[0].message.content")) ?? "";
                                nativeCalls.AddRange(ParseOpenAiNonStreamingToolCalls(root));
                            }

                            if (text.Length > MaxAssistantChars)
                                throw OmnixException.Provider(_providerDisplayName + " returned an over-sized assistant response.");
                            sb.Append(text);
                            if (onDelta != null && !string.IsNullOrEmpty(text)) onDelta(text);
                        }
                        else
                        {
                            var accumulators = new Dictionary<int, StreamingToolAccumulator>();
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

                                    model = ProviderProtocol.SafeString(chunk.SelectToken("model")) ?? model;
                                    int? chunkPrompt = ProviderProtocol.SafeInt(chunk.SelectToken("usage.prompt_tokens"));
                                    if (chunkPrompt.HasValue) promptTokens = chunkPrompt.Value;
                                    int? chunkCompletion = ProviderProtocol.SafeInt(chunk.SelectToken("usage.completion_tokens"));
                                    if (chunkCompletion.HasValue) completionTokens = chunkCompletion.Value;
                                    string reasoningDelta =
                                        ProviderProtocol.SafeString(chunk.SelectToken("choices[0].delta.reasoning_content")) ??
                                        ProviderProtocol.SafeString(chunk.SelectToken("choices[0].delta.reasoning"));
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
                                            var acc = AccumulatorFor(accumulators, index);
                                            acc.Id = BoundedLabel(ProviderProtocol.SafeString(chunk.SelectToken("content_block.id"))) ?? acc.Id;
                                            acc.Name = BoundedLabel(ProviderProtocol.SafeString(chunk.SelectToken("content_block.name"))) ?? acc.Name;
                                            var input = chunk.SelectToken("content_block.input") as JObject;
                                            if (input != null && input.Count > 0 && acc.Arguments.Length == 0)
                                                AppendToolArguments(acc, input.ToString(Formatting.None));
                                        }
                                        else if (type == "content_block_delta" &&
                                                 string.Equals(ProviderProtocol.SafeString(chunk.SelectToken("delta.type")), "input_json_delta", StringComparison.OrdinalIgnoreCase))
                                        {
                                            var acc = AccumulatorFor(accumulators, index);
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
                                        if (toolDeltas != null)
                                        {
                                            foreach (JObject toolDelta in toolDeltas.OfType<JObject>())
                                            {
                                                int index = ProviderProtocol.SafeInt(toolDelta["index"]) ?? 0;
                                                var acc = AccumulatorFor(accumulators, index);
                                                string id = BoundedLabel(ProviderProtocol.SafeString(toolDelta["id"]));
                                                string name = BoundedLabel(ProviderProtocol.SafeString(toolDelta.SelectToken("function.name")));
                                                string args = ProviderProtocol.SafeString(toolDelta.SelectToken("function.arguments"));
                                                if (!string.IsNullOrEmpty(id)) acc.Id = id;
                                                if (!string.IsNullOrEmpty(name)) acc.Name = name;
                                                AppendToolArguments(acc, args);
                                            }
                                        }
                                        else
                                        {
                                            var legacy = chunk.SelectToken("choices[0].delta.function_call") as JObject;
                                            if (legacy != null)
                                            {
                                                var acc = AccumulatorFor(accumulators, 0);
                                                string name = BoundedLabel(ProviderProtocol.SafeString(legacy["name"]));
                                                string args = ProviderProtocol.SafeString(legacy["arguments"]);
                                                if (!string.IsNullOrEmpty(name)) acc.Name = name;
                                                AppendToolArguments(acc, args);
                                            }
                                        }

                                        string delta = ProviderProtocol.ExtractOpenAiContent(
                                            chunk.SelectToken("choices[0].delta.content"));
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
                            nativeCalls.AddRange(MaterializeStreamingCalls(accumulators));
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
            try
            {
                var list = new List<string>();
                var seenModels = new HashSet<string>(StringComparer.Ordinal);
                var cursors = new HashSet<string>(StringComparer.Ordinal);
                string cursor = null;
                using (var client = HttpClientFactory.CreateForEndpoint(_baseUrl, TimeSpan.FromSeconds(20)))
                for (int page = 0; page < 50; page++)
                {
                    string url = _baseUrl + "/models" + (cursor == null ? "" : "?after_id=" + Uri.EscapeDataString(cursor));
                    if (_catalogPath != null)
                        url = new Uri(new Uri(_baseUrl + "/"), _catalogPath).AbsoluteUri +
                            (_pagedCatalog ? "&page=" + (page + 1) : "");
                    using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        ApplyHeaders(req, apiKey);
                        using (var response = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                        {
                            if (!response.IsSuccessStatusCode)
                            {
                                string err = await SseLineReader.ReadErrorBodyAsync(response, ct).ConfigureAwait(false);
                                throw HttpStatusMapper.Map((int)response.StatusCode, err, _providerDisplayName,
                                    RetryAfterSeconds(response));
                            }
                            string json = await SseLineReader.ReadBodyBoundedAsync(response.Content, MaxJsonBodyBytes, ct).ConfigureAwait(false);
                            var root = ProviderProtocol.ParseObjectBounded(json);
                            int? catalogError = ProviderProtocol.EmbeddedErrorStatus(root);
                            if (catalogError.HasValue)
                                throw HttpStatusMapper.Map(catalogError.Value,
                                    root["error"] != null ? root["error"].ToString(Formatting.None) : "",
                                    _providerDisplayName,
                                    ProviderProtocol.EmbeddedRetryAfterSeconds(root));
                            if (_mode == CustomApiMode.Gemini)
                            {
                                foreach (string id in ProviderProtocol.ParseGeminiModels(root))
                                {
                                    if (list.Count >= MaxModelCount) break;
                                    if (seenModels.Add(id)) list.Add(id);
                                }
                                return list;
                            }
                            var dataArray = root["data"] as JArray ??
                                (_pagedCatalog ? root["result"] as JArray : null);
                            if (dataArray != null)
                            foreach (var m in dataArray.OfType<JObject>())
                            {
                                string id = ProviderProtocol.SafeString(m["id"]) ??
                                    (_pagedCatalog ? ProviderProtocol.SafeString(m["name"]) : null);
                                if (!string.IsNullOrWhiteSpace(id) &&
                                    id.Length <= ProviderProtocol.MaxModelIdChars && seenModels.Add(id))
                                    list.Add(id);
                                if (list.Count >= MaxModelCount) return list;
                            }
                            if (_pagedCatalog)
                            {
                                var data = dataArray;
                                if (data == null) throw OmnixException.Provider("Model catalog has no data array.");
                                if (data.Count < 100) return list;
                                continue;
                            }
                            if (!_anthropic || ProviderProtocol.SafeBool(root["has_more"]) != true) return list;
                            cursor = ProviderProtocol.SafeString(root["last_id"]);
                            if (cursor != null && cursor.Length > 512) cursor = null;
                            if (string.IsNullOrEmpty(cursor) || !cursors.Add(cursor))
                                throw OmnixException.Provider("Model catalog returned an invalid pagination cursor. Enter a model ID manually.");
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
