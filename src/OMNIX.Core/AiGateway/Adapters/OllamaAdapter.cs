using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Errors;
using OMNIX.Core.Storage;
using OMNIX.Core.Tools;
using OMNIX.Core.Logging;

namespace OMNIX.Core.AiGateway.Adapters
{
    /// <summary>
    /// Ollama adapter (local AI, port 11434). NDJSON streaming via /api/chat.
    /// Vision is enabled only when the installed model is multimodal. Request/history replay,
    /// streamed assistant output and model discovery are bounded so a local endpoint cannot grow
    /// memory without limit inside an Office host.
    /// </summary>
    public sealed class OllamaAdapter : IProviderAdapter
    {
        private const int MaxAssistantChars = 2 * 1024 * 1024;
        private const int MaxJsonBodyBytes = 8 * 1024 * 1024;
        private const int MaxImageBytes = 20 * 1024 * 1024;
        private const int MaxModels = 5000;

        private ProviderCredentials _creds;
        private static readonly string[] KnownVisionMarkers =
        {
            "llava", "bakllava", "moondream", "minicpm-v", "qwen2-vl", "qwen2.5vl",
            "llama3.2-vision", "vision", "gemma3", "gemma3n",
            "mistral-small3.1", "granite3.2-vision", "llava", "qwen2.5vl"
        };

        public OllamaAdapter()
        {
            Info = new ProviderInfo
            {
                Id = "ollama",
                DisplayName = "Ollama (Local)",
                Kind = ProviderKind.Local,
                Vision = VisionSupport.DependsOnModel,
                DefaultModel = "",
                RequiresApiKey = false,
                Notes = "Runs on this PC (port 11434). Vision requires a multimodal local model."
            };
        }

        public ProviderInfo Info { get; private set; }

        public void Configure(ProviderCredentials credentials) { _creds = credentials ?? new ProviderCredentials(); }

        private string BaseUrl
        {
            get
            {
                return (_creds != null && !string.IsNullOrEmpty(_creds.BaseUrl))
                    ? _creds.BaseUrl.TrimEnd('/')
                    : "http://localhost:11434";
            }
        }

        private string Model
        {
            // Never invent a model: an unselected Ollama must fail with a
            // clear "select a model" instead of 404ing on a guessed llava
            // (and claiming vision for it in SupportsVisionNow).
            get
            {
                if (_creds != null && !string.IsNullOrWhiteSpace(_creds.Model))
                    return _creds.Model.Trim();
                return ""; // detected models are never auto-selected
            }
        }


        private static JObject BuildMessage(ChatTurn turn)
        {
            var msg = new JObject { { "role", turn.Role == ChatRole.Assistant ? "assistant" : "user" } };
            msg["content"] = turn.Text ?? "";
            if (turn.HasImages)
            {
                var images = new JArray();
                foreach (var img in turn.Images.Where(i => i != null && i.PngBytes != null && i.PngBytes.Length > 0))
                {
                    if (img.PngBytes.Length > MaxImageBytes)
                        throw OmnixException.Model("Image attachment exceeds the 20 MB OMNIX safety limit.");
                    images.Add(Convert.ToBase64String(img.PngBytes));
                }
                msg["images"] = images;
            }
            return msg;
        }

        private static ProviderToolCall DecodeOllamaToolCall(JObject call)
        {
            if (call == null) return null;
            string functionName = ProviderProtocol.SafeString(call.SelectToken("function.name")) ?? "";
            JToken arguments = call.SelectToken("function.arguments");

            // Scalar/array arguments are malformed, never {} or "5".
            string argsJson = ProviderProtocol.NativeToolArgumentsJson(arguments);
            if (string.Equals(functionName, "omnix_tool", StringComparison.OrdinalIgnoreCase) &&
                argsJson != ProviderProtocol.MalformedNativeToolArguments) // __MALFORMED_NATIVE_TOOL_ARGUMENTS__
            {
                var root = ProviderProtocol.ParseObjectBounded(argsJson);
                string tool = ToolNames.Normalize(ProviderProtocol.SafeString(root["tool"]) ?? "");
                return new ProviderToolCall
                {
                    Id = "",
                    Name = tool,
                    ArgumentsJson =
                        ProviderProtocol.NativeToolArgumentsJson(root["args"])
                };
            }

            return new ProviderToolCall
            {
                Id = "",
                Name = ToolNames.Normalize(functionName),
                ArgumentsJson = argsJson
            };
        }

        public string BuildPayload(ChatRequest request)
        {
            request = ChatRequestBudgeter.Apply(request);

            var messages = new JArray();
            if (!string.IsNullOrEmpty(request.SystemPrompt))
                messages.Add(new JObject { { "role", "system" }, { "content", request.SystemPrompt } });
            if (request.History != null)
                foreach (var t in request.History)
                    if (t != null && t.Role != ChatRole.System &&
                        !ProviderProtocol.IsEmptyTurn(t.Text, t.HasImages))
                        messages.Add(BuildMessage(t));
            if (request.UserTurn != null &&
                !ProviderProtocol.IsEmptyTurn(request.UserTurn.Text, request.UserTurn.HasImages))
                messages.Add(BuildMessage(request.UserTurn));

            var payload = new JObject
            {
                { "model", Model },
                { "messages", messages },
                { "stream", true }
            };
            if (request.UseNativeTools)
                payload["tools"] = ToolSchemas.BuildOpenAiTools(request.NativeToolNames); // per-tool typed schemas; wrapper decode kept for compatibility
            if (request.MaxOutputTokens > 0)
                payload["options"] = new JObject
                {
                    { "num_predict", Math.Min(request.MaxOutputTokens, 65536) }
                };
            return payload.ToString(Formatting.None);
        }

        public async Task<ChatResponse> SendAsync(ChatRequest request, Action<string> onDelta, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(Model))
                throw OmnixException.Model("Select an Ollama model from Load Models first (no model is selected).");
            bool sawDelta = false;
            Action<string> tracked = onDelta == null ? (Action<string>)null
                : part => { sawDelta = true; onDelta(part); };
            try
            {
                return await SendOnceAsync(request, tracked, ct).ConfigureAwait(false);
            }
            catch (OmnixException ex)
            {
                if (!sawDelta && request != null && request.UseNativeTools && IsNativeToolSchemaRejection(ex))
                {
                    Logger.Gateway("Ollama rejected native tool schema; retrying this turn with OMNIX text-protocol fallback.");
                    var fallback = new ChatRequest
                    {
                        SystemPrompt = request.SystemPrompt,
                        History = request.History,
                        UserTurn = request.UserTurn,
                        UseNativeTools = false,
                        MaxOutputTokens = request.MaxOutputTokens
                    };
                    return await SendOnceAsync(fallback, tracked, ct).ConfigureAwait(false);
                }
                throw;
            }
        }

        private static bool IsNativeToolSchemaRejection(OmnixException ex)
        {
            return ex != null && ex.Code == ErrorCode.PROVIDER_ERROR &&
                   ProviderProtocol.IsNativeToolRejectionDetails(ex.TechnicalDetails);
        }

        private async Task<ChatResponse> SendOnceAsync(ChatRequest request, Action<string> onDelta, CancellationToken ct)
        {
            try
            {
                using (var client = HttpClientFactory.CreateForEndpoint(BaseUrl))
                using (var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/api/chat"))
                {
                    req.Content = new StringContent(BuildPayload(request), Encoding.UTF8, "application/json");
                    using (var response = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            string err = await SseLineReader.ReadErrorBodyAsync(response, ct).ConfigureAwait(false);
                            throw HttpStatusMapper.Map((int)response.StatusCode, err, "Ollama",
                                OpenAiCompatibleClient.RetryAfterSeconds(response));
                        }

                        if (ProviderProtocol.IsHtmlContentType(
                                response.Content.Headers.ContentType != null
                                    ? response.Content.Headers.ContentType.MediaType : null))
                            throw OmnixException.Provider(
                                "Ollama returned an HTML page instead of an API response (wrong port or proxy?)." +
                                "; category=unexpected_html_response; provider_response_body=REDACTED");
                        var sb = new StringBuilder();
                        var nativeCalls = new List<ProviderToolCall>();
                        var tracker = new ProviderStreamTracker();
                        int reasoningChars = 0;
                        int promptTokens = 0, completionTokens = 0;
                        using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        {
                            foreach (string line in SseLineReader.ReadNdjsonLines(stream, ct,
                                onDelta == null ? (Action)null : () => onDelta("")))
                            {
                                JObject obj;
                                var streamEvent = tracker.Observe(line, out obj);
                                if (streamEvent == ProviderStreamEvent.Error ||
                                    streamEvent == ProviderStreamEvent.Malformed)
                                {
                                    if (tracker.LastErrorStatus.HasValue)
                                        throw HttpStatusMapper.Map(tracker.LastErrorStatus.Value,
                                            "", "Ollama", tracker.LastRetryAfterSeconds);
                                    throw OmnixException.Provider("Ollama: " + tracker.LastError + "." +
                                        "; category=" + (streamEvent == ProviderStreamEvent.Error
                                            ? "stream_error" : "stream_malformed") +
                                        "; provider_response_body=REDACTED");
                                }
                                if (obj == null) break;
                                // Chunk activity for the gateway watchdog:
                                // tool-call chunks are provider life.
                                // Null = real chunk; "" = keepalive only.
                                if (onDelta != null) onDelta(null);
                                string thinking = ProviderProtocol.ExtractReasoningText(
                                    obj.SelectToken("message"));
                                if (thinking != null) reasoningChars += thinking.Length;
                                int? chunkPrompt, chunkCompletion;
                                ProviderProtocol.ExtractUsage(obj, out chunkPrompt, out chunkCompletion);
                                if (chunkPrompt.HasValue) promptTokens = chunkPrompt.Value;
                                if (chunkCompletion.HasValue) completionTokens = chunkCompletion.Value;

                                string delta = ProviderProtocol.SafeString(obj.SelectToken("message.content"));
                                if (!string.IsNullOrEmpty(delta))
                                {
                                    if (sb.Length + delta.Length > MaxAssistantChars)
                                        throw OmnixException.Provider("Ollama streamed an over-sized assistant response.");
                                    sb.Append(delta);
                                    if (onDelta != null) onDelta(delta);
                                }

                                var toolCalls = obj.SelectToken("message.tool_calls") as JArray;
                                if (toolCalls != null)
                                {
                                    // Cross-chunk repeats dedupe;
                                    // identical parallel calls inside
                                    // one chunk are two calls.
                                    var priorCalls = new List<ProviderToolCall>(nativeCalls);
                                    foreach (JObject toolCall in toolCalls.OfType<JObject>())
                                    {
                                        var decoded = DecodeOllamaToolCall(toolCall);
                                        if (decoded != null &&
                                            !priorCalls.Any(x => string.Equals(x.Name, decoded.Name, StringComparison.Ordinal) &&
                                                                  string.Equals(x.ArgumentsJson, decoded.ArgumentsJson, StringComparison.Ordinal)))
                                        {
                                            if (nativeCalls.Count >= 16)
                                                throw OmnixException.Provider("Ollama streamed too many tool calls; response rejected.");
                                            nativeCalls.Add(decoded);
                                        }
                                    }
                                }

                                if (ProviderProtocol.SafeBool(obj["done"]) == true) break;
                            }
                        }

                        if (!tracker.IsComplete)
                            throw OmnixException.Provider("Ollama stream ended before completion (truncated response)." +
                                "; category=stream_truncated; provider_response_body=REDACTED");
                        if (sb.Length == 0 && nativeCalls.Count == 0 &&
                            tracker.FinishReason != ProviderProtocol.FinishLength &&
                            tracker.FinishReason != ProviderProtocol.FinishContentFilter &&
                            tracker.FinishReason != ProviderProtocol.FinishError)
                            throw OmnixException.Provider("Ollama returned no assistant text or tool calls. Check the selected model." +
                                "; category=empty_response; provider_response_body=REDACTED");
                        if (nativeCalls.Count > 0)
                            Logger.Gateway("Ollama response contains native tool call(s): count=" + nativeCalls.Count);

                        return new ChatResponse
                        {
                            Text = sb.ToString(),
                            Model = Model,
                            FinishReason = tracker.FinishReason,
                            HttpStatus = (int)response.StatusCode,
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
                if (!ct.IsCancellationRequested)
                    throw OmnixException.Timeout("Ollama request timed out.");
                throw;
            }
            catch (HttpRequestException ex)
            { throw OmnixException.Network(ProviderProtocol.TransportErrorDetails("Ollama", ex)); }
            catch (System.IO.InvalidDataException)
            { throw OmnixException.Provider("Ollama returned a malformed or over-sized response.; category=invalid_response; provider_response_body=REDACTED"); }
            catch (JsonException)
            { throw OmnixException.Provider("Ollama returned a malformed response.; category=invalid_response; provider_response_body=REDACTED"); }
            catch (System.IO.IOException)
            { throw OmnixException.Provider("Ollama response was cut off mid-stream.; category=stream_truncated; provider_response_body=REDACTED"); }
            catch (OmnixException) { throw; }
            catch (Exception ex)
            { throw OmnixException.Provider(ProviderProtocol.TransportErrorDetails("Ollama", ex)); }
        }

        public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct)
        {
            try
            {
                using (var client = HttpClientFactory.CreateForEndpoint(BaseUrl, TimeSpan.FromSeconds(10)))
                using (var req = new HttpRequestMessage(HttpMethod.Get, BaseUrl + "/api/tags"))
                using (var response = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        string err = await SseLineReader.ReadErrorBodyAsync(response, ct).ConfigureAwait(false);
                        throw HttpStatusMapper.Map((int)response.StatusCode, err, "Ollama",
                                        OpenAiCompatibleClient.RetryAfterSeconds(response));
                    }

                    string json = await SseLineReader.ReadBodyBoundedAsync(response.Content, MaxJsonBodyBytes, ct).ConfigureAwait(false);
                    var root = ProviderProtocol.ParseObjectBounded(json);
                    int? catalogError = ProviderProtocol.EmbeddedErrorStatus(root);
                    if (catalogError.HasValue)
                        throw HttpStatusMapper.Map(catalogError.Value, "", "Ollama",
                            ProviderProtocol.EmbeddedRetryAfterSeconds(root));
                    if (ProviderProtocol.HasEmbeddedError(root))
                        throw OmnixException.Provider(
                            "Ollama model catalog returned an embedded error.; category=embedded_error; provider_response_body=REDACTED");
                    var list = new List<string>();
                    var seenModels = new HashSet<string>(StringComparer.Ordinal);
                    var models = root["models"] as JArray;
                    if (models != null)
                    foreach (var m in models.OfType<JObject>())
                    {
                        if (list.Count >= MaxModels) break;
                        string name = ProviderProtocol.NormalizeModelId(
                            ProviderProtocol.SafeString(m["name"]));
                        if (name != null && seenModels.Add(name))
                            list.Add(name);
                    }
                    return list;
                }
            }
            catch (OperationCanceledException)
            {
                if (!ct.IsCancellationRequested)
                    throw OmnixException.Timeout("Ollama model discovery timed out.");
                throw;
            }
            catch (HttpRequestException ex)
            {
                throw OmnixException.Network(
                    ProviderProtocol.TransportErrorDetails("Ollama", ex));
            }
            catch (OmnixException) { throw; }
            catch (Exception ex)
            { throw OmnixException.Provider(ProviderProtocol.TransportErrorDetails("Ollama", ex)); }
        }

        public async Task<bool> TestConnectionAsync(CancellationToken ct)
        {
            try
            {
                var models = await ListModelsAsync(ct).ConfigureAwait(false);
                return models != null && models.Count > 0;
            }
            catch (OperationCanceledException)
            {
                // Stop/timeout of the caller is not "connection failed":
                // swallowing it mislabels the model/provider as broken.
                if (ct.IsCancellationRequested) throw;
                return false;
            }
            catch
            {
                return false;
            }
        }

        public bool SupportsVisionNow()
        {
            // granite3.1-moe was listed here: it is a text MoE, so
            // claiming vision sent images to a model that cannot see.
            bool flag = VisionCapability.HasMarker(Model,
                KnownVisionMarkers);
            return VisionCapability.Effective(Info.Id, Model, flag, false);
        }
    }
}
