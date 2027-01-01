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
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Errors;
using OMNIX.Core.Storage;
using OMNIX.Core.Tools;
using OMNIX.Core.Logging;

namespace OMNIX.Core.AiGateway.Adapters
{
    /// <summary>
    /// Gemini adapter — multimodal Gemini models (image + text).
    /// Endpoint: POST /v1beta/models/{model}:streamGenerateContent?alt=sse.
    /// API key travels in x-goog-api-key (never a logged query string). Request history plus
    /// responses/model catalogs are bounded before full materialization to protect Office hosts.
    /// </summary>
    public sealed class GeminiAdapter : IProviderAdapter
    {
        private const string Base = "https://generativelanguage.googleapis.com/v1beta";
        private const int MaxAssistantChars = 2 * 1024 * 1024;
        private const int MaxJsonBodyBytes = 8 * 1024 * 1024;
        private const int MaxImageBytes = 20 * 1024 * 1024;
        private const int MaxModels = 5000;

        private volatile ProviderCredentials _creds;

        public ProviderInfo Info { get; private set; }

        public GeminiAdapter()
        {
            Info = new ProviderInfo
            {
                Id = "gemini",
                DisplayName = "Google Gemini",
                Kind = ProviderKind.Cloud,
                Vision = VisionSupport.Yes,
                DefaultModel = "",
                RequiresApiKey = true,
                Notes = "Multimodal Gemini provider. Current access/price metadata is maintained in ProviderRegistry."
            };
        }

        public void Configure(ProviderCredentials credentials) { _creds = credentials ?? new ProviderCredentials(); }

        private string Model { get { return ModelOf(_creds); } }

        private static string ModelOf(ProviderCredentials creds)
        {
            string model = creds == null || string.IsNullOrWhiteSpace(creds.Model)
                ? "" : creds.Model.Trim();
            // Manual entry often pastes the catalog form "models/<id>".
            if (model != null && model.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
                model = model.Substring("models/".Length).Trim();
            return model;
        }

        private static JObject BuildPart(ChatTurn turn)
        {
            var parts = new JArray();
            if (!string.IsNullOrEmpty(turn.Text))
                parts.Add(new JObject { { "text", turn.Text } });
            if (turn.HasImages)
            {
                foreach (var img in turn.Images.Where(i => i != null && i.PngBytes != null && i.PngBytes.Length > 0))
                {
                    if (img.PngBytes.Length > MaxImageBytes)
                        throw OmnixException.Model("Image attachment exceeds the 20 MB OMNIX safety limit.");
                    parts.Add(new JObject
                    {
                        { "inline_data", new JObject { { "mime_type", "image/png" },
                            { "data", Convert.ToBase64String(img.PngBytes) } } }
                    });
                }
            }
            // Gemini rejects empty text parts; signal "nothing sendable"
            // with null and let the caller drop the turn.
            if (parts.Count == 0) return null;
            return new JObject { { "parts", parts } };
        }

        // Validated key for the x-goog-api-key header: a pasted key with
        // CR/LF or spaces is an auth error, never header injection.
        private static string CleanApiKey(ProviderCredentials creds)
        {
            string key;
            if (!ProviderProtocol.TryCleanApiKey(creds != null ? creds.ApiKey : null, out key) ||
                key == null)
                throw OmnixException.Auth("Gemini API key contains invalid characters (spaces or line breaks). Re-enter the key in Settings." +
                    "; category=invalid_api_key_format");
            return key;
        }

        private static ProviderToolCall DecodeGeminiFunctionCall(JObject call)
        {
            // {value}-wrapped call/name/args is the same
            // call; bare casts dropped it or ran it
            // argument-less / malformed.
            call = ProviderProtocol.NavObject(call) ?? call;
            if (call == null) return null;
            string functionName =
                (ProviderProtocol.ScalarText(call["name"]) ?? "").Trim();
            JToken argsToken = null;
            foreach (string field in new[]
                     { "args", "arguments", "parameters", "input" })
                if (call[field] != null &&
                    call[field].Type != JTokenType.Null)
                { argsToken = call[field]; break; }
            // Present-but-non-object args (scalar/array) are malformed,
            // never silently "{}" executed argument-less.
            var args = ProviderProtocol.NavObject(argsToken);
            if (argsToken != null && args == null)
                return new ProviderToolCall
                {
                    Id = "",
                    Name = ToolNames.Normalize(functionName),
                    ArgumentsJson = "__MALFORMED_NATIVE_TOOL_ARGUMENTS__"
                };
            args = args ?? new JObject();

            if (string.Equals(functionName, "omnix_tool", StringComparison.OrdinalIgnoreCase))
            {
                string tool = ToolNames.Normalize(
                    ProviderProtocol.ScalarText(args["tool"]) ?? "");
                string argsJson =
                    ProviderProtocol.ScalarText(args["args_json"]);
                if (string.IsNullOrWhiteSpace(argsJson) && args["args"] != null)
                    argsJson = ProviderProtocol.ToolArgumentsJson(args["args"]) ??
                        "__MALFORMED_NATIVE_TOOL_ARGUMENTS__";
                return new ProviderToolCall
                {
                    Id = "",
                    Name = tool,
                    ArgumentsJson = string.IsNullOrWhiteSpace(argsJson) ? "{}"
                        : argsJson.Length > ProviderProtocol.MaxFunctionArgChars
                            ? "__MALFORMED_NATIVE_TOOL_ARGUMENTS__" : argsJson
                };
            }

            string directArgs = args.ToString(Formatting.None);
            return new ProviderToolCall
            {
                Id = "",
                Name = ToolNames.Normalize(functionName),
                ArgumentsJson = directArgs.Length > ProviderProtocol.MaxFunctionArgChars
                    ? "__MALFORMED_NATIVE_TOOL_ARGUMENTS__" : directArgs
            };
        }

        // Every call a part carries: functionCall /
        // function_call, single or array, {value}-wrapped,
        // or a bare name/args part. Thought parts are
        // reasoning, never executed calls.
        private static List<ProviderToolCall> DecodeGeminiPartCalls(
            JObject part)
        {
            var calls = new List<ProviderToolCall>();
            if (part == null ||
                ProviderProtocol.IsThoughtPart(part))
                return calls;
            JToken callToken = part["functionCall"] ??
                               part["function_call"];
            if (callToken == null && part["text"] == null &&
                part["name"] != null &&
                (part["args"] != null ||
                 part["arguments"] != null ||
                 part["parameters"] != null ||
                 part["input"] != null))
                callToken = part;
            var callArray = ProviderProtocol.NavArray(callToken);
            if (callArray != null)
            {
                foreach (JToken entry in callArray)
                {
                    var decoded = DecodeGeminiFunctionCall(
                        ProviderProtocol.NavObject(entry));
                    if (decoded != null) calls.Add(decoded);
                }
                return calls;
            }
            var single = DecodeGeminiFunctionCall(
                ProviderProtocol.NavObject(callToken));
            if (single != null) calls.Add(single);
            return calls;
        }

        public string BuildPayload(ChatRequest request, bool stream)
        {
            request = ChatRequestBudgeter.Apply(request);

            var contents = new JArray();
            var turns = new List<ChatTurn>();
            if (request.History != null) turns.AddRange(request.History);
            if (request.UserTurn != null) turns.Add(request.UserTurn);
            foreach (var t in turns)
            {
                if (t == null || t.Role == ChatRole.System) continue;
                var part = BuildPart(t);
                if (part == null) continue;
                string role = t.Role == ChatRole.Assistant ? "model" : "user";
                part["role"] = role;
                // Gemini contents must alternate and start with user; a
                // bounded history tail can start with a model turn.
                if (contents.Count > 0 &&
                    (string)((JObject)contents[contents.Count - 1])["role"] == role)
                {
                    var lastParts = (JArray)((JObject)contents[contents.Count - 1])["parts"];
                    foreach (var p in (JArray)part["parts"]) lastParts.Add(p.DeepClone());
                }
                else contents.Add(part);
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
                {
                    { "parts", new JArray { new JObject { { "text", request.SystemPrompt } } } }
                };

            if (request.UseNativeTools)
            {
                payload["tools"] = new JArray
                {
                    new JObject
                    {
                        { "functionDeclarations", ToolSchemas.BuildGeminiTools(request.NativeToolNames) }
                    }
                };
                payload["toolConfig"] = new JObject
                {
                    { "functionCallingConfig", new JObject { { "mode", "AUTO" } } }
                };
            }
            if (request.MaxOutputTokens > 0)
                payload["generationConfig"] = new JObject
                {
                    { "maxOutputTokens", Math.Min(request.MaxOutputTokens, 65536) }
                };

            return payload.ToString(Formatting.None);
        }

        public async Task<ChatResponse> SendAsync(ChatRequest request, Action<string> onDelta, CancellationToken ct)
        {
            // One-shot capture: a concurrent Configure (another pane)
            // must not swap model/key mid-send or on the fallback
            // resend, nor relabel the response. Selected stays.
            ProviderCredentials creds = _creds;
            if (creds == null || string.IsNullOrEmpty(creds.ApiKey))
                throw OmnixException.Auth("No Gemini API key configured.");

            if (string.IsNullOrWhiteSpace(ModelOf(creds)))
                throw OmnixException.Model("Select a Gemini model from Load Models or enter a model ID before sending.");

            // Any chunk (incl. empty reasoning/tool heartbeat) vetoes
            // the fallback resend: generation already started/counted.
            bool sawDelta = false;
            Action<string> tracked = onDelta == null ? (Action<string>)null
                : part => { sawDelta = true; onDelta(part); };
            try
            {
                return await SendOnceAsync(creds, request, tracked, ct).ConfigureAwait(false);
            }
            catch (OmnixException ex)
            {
                if (!sawDelta && request != null && request.UseNativeTools && IsNativeToolSchemaRejection(ex))
                {
                    Logger.Gateway("Gemini rejected native function declarations; retrying this provider turn with OMNIX text-protocol fallback.");
                    var fallback = new ChatRequest
                    {
                        SystemPrompt = (request.SystemPrompt ?? "") +
                            ProviderProtocol.TextTransportNotice,
                        History = request.History,
                        UserTurn = request.UserTurn,
                        UseNativeTools = false,
                        MaxOutputTokens = request.MaxOutputTokens
                    };
                    return await SendOnceAsync(creds, fallback, tracked, ct).ConfigureAwait(false);
                }
                throw;
            }
        }

        private static bool IsNativeToolSchemaRejection(OmnixException ex)
        {
            return ex != null && ex.Code == ErrorCode.PROVIDER_ERROR &&
                   ProviderProtocol.IsNativeToolRejectionDetails(ex.TechnicalDetails);
        }

        private async Task<ChatResponse> SendOnceAsync(
            ProviderCredentials creds, ChatRequest request,
            Action<string> onDelta, CancellationToken ct)
        {
            string model = ModelOf(creds);
            bool toolsSent = request != null && request.UseNativeTools;
            // Tuned models live under tunedModels/<id>, not models/<id>
            // (ProviderProtocol's custom-Gemini path already does this;
            // escaping the slash here 404ed every manual tuned model).
            string url = model.StartsWith("tunedModels/",
                             StringComparison.OrdinalIgnoreCase)
                ? Base + "/tunedModels/" + Uri.EscapeDataString(
                      model.Substring("tunedModels/".Length)) +
                  (onDelta != null ? ":streamGenerateContent?alt=sse" : ":generateContent")
                : Base + "/models/" + Uri.EscapeDataString(model) +
                         (onDelta != null ? ":streamGenerateContent?alt=sse" : ":generateContent");

            try
            {
                using (var client = HttpClientFactory.Create(null, url))
                using (var req = new HttpRequestMessage(HttpMethod.Post, url))
                {
                    req.Headers.TryAddWithoutValidation("x-goog-api-key", CleanApiKey(creds));
                    req.Content = new StringContent(BuildPayload(request, onDelta != null), Encoding.UTF8, "application/json");
                    using (var response = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            string err = await SseLineReader.ReadErrorBodyAsync(response, ct).ConfigureAwait(false);
                            throw HttpStatusMapper.Map((int)response.StatusCode, err, "Gemini",
                                OpenAiCompatibleClient.RetryAfterSeconds(response),
                                toolsSent, false);
                        }

                        if (ProviderProtocol.IsHtmlContentType(
                                response.Content.Headers.ContentType != null
                                    ? response.Content.Headers.ContentType.MediaType : null))
                            throw OmnixException.Provider(
                                "Gemini returned an HTML page instead of an API response (proxy or login page?)." +
                                "; category=unexpected_html_response; provider_response_body=REDACTED");
                        var sb = new StringBuilder();
                        var nativeCalls = new List<ProviderToolCall>();
                        bool streamComplete = false;
                        string finishReason = null;
                        int reasoningChars = 0;
                        int promptTokens = 0, completionTokens = 0;
                        if (onDelta == null)
                        {
                            string full = await SseLineReader.ReadBodyBoundedAsync(response.Content, MaxJsonBodyBytes, ct).ConfigureAwait(false);
                            var root = ProviderProtocol.ParseObjectBounded(full);
                            int? embeddedStatus = ProviderProtocol.EmbeddedErrorStatus(root);
                            if (embeddedStatus.HasValue)
                                throw HttpStatusMapper.Map(embeddedStatus.Value,
                                    root["error"] != null ? root["error"].ToString(Newtonsoft.Json.Formatting.None) : "",
                                    "Gemini", ProviderProtocol.EmbeddedRetryAfterSeconds(root),
                                    toolsSent, false);
                            if (ProviderProtocol.HasEmbeddedError(root))
                                throw OmnixException.Provider(
                                    "Gemini returned an embedded error with no recognizable status." +
                                    "; category=embedded_error; provider_response_body=REDACTED");
                            finishReason = ProviderProtocol.ExtractFinishReason(root);
                            int? usagePrompt, usageCompletion;
                            ProviderProtocol.ExtractUsage(root, out usagePrompt, out usageCompletion);
                            if (usagePrompt.HasValue) promptTokens = usagePrompt.Value;
                            if (usageCompletion.HasValue) completionTokens = usageCompletion.Value;
                            string bareContent;
                            var rootParts = ProviderProtocol
                                .GeminiPartTokens(root, out bareContent);
                            if (!string.IsNullOrEmpty(bareContent))
                            {
                                if (sb.Length + bareContent.Length > MaxAssistantChars)
                                    throw OmnixException.Provider("Gemini returned an over-sized assistant response.");
                                sb.Append(bareContent);
                            }
                            foreach (JToken partToken in rootParts)
                            {
                                string barePart =
                                    ProviderProtocol.SafeString(partToken);
                                if (barePart != null)
                                {
                                    if (sb.Length + barePart.Length > MaxAssistantChars)
                                        throw OmnixException.Provider("Gemini returned an over-sized assistant response.");
                                    sb.Append(barePart);
                                    continue;
                                }
                                var part = partToken as JObject;
                                if (part == null) continue;
                                if (ProviderProtocol.IsThoughtPart(part))
                                {
                                    reasoningChars += (ProviderProtocol
                                        .GeminiPartText(part) ?? "").Length;
                                    continue;
                                }
                                string text = ProviderProtocol
                                    .GeminiPartText(part);
                                if (!string.IsNullOrEmpty(text))
                                {
                                    if (sb.Length + text.Length > MaxAssistantChars)
                                        throw OmnixException.Provider("Gemini returned an over-sized assistant response.");
                                    sb.Append(text);
                                }
                                foreach (var decoded in
                                         DecodeGeminiPartCalls(part))
                                {
                                    if (nativeCalls.Count >= 16)
                                        throw OmnixException.Provider("Gemini returned too many tool calls; response rejected.");
                                    nativeCalls.Add(decoded);
                                }
                            }
                        }
                        else
                        {
                            var tracker = new ProviderStreamTracker();
                            var textMerger = new CumulativeDeltaMerger();
                            var reasoningMerger = new CumulativeDeltaMerger();
                            var callDeduper = new ToolCallChunkDeduper();
                            using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                            {
                                foreach (string data in SseLineReader.ReadDataLines(stream, ct,
                                             () => onDelta(string.Empty)))
                                {
                                    JObject chunk;
                                    var streamEvent = tracker.Observe(data, out chunk);
                                    if (streamEvent == ProviderStreamEvent.Error ||
                                        streamEvent == ProviderStreamEvent.Malformed)
                                    {
                                        if (tracker.LastErrorStatus.HasValue)
                                            throw HttpStatusMapper.Map(tracker.LastErrorStatus.Value,
                                                "", "Gemini", tracker.LastRetryAfterSeconds,
                                                toolsSent, false);
                                        throw OmnixException.Provider("Gemini: " + tracker.LastError + "." +
                                            "; category=" + (streamEvent == ProviderStreamEvent.Error
                                                ? "stream_error" : "stream_malformed") +
                                            "; provider_response_body=REDACTED");
                                    }
                                    if (chunk == null) break; // [DONE]
                                    // Chunk activity: a tool-call/reasoning
                                    // chunk is provider life for the watchdog
                                    // even with no visible text yet. Null =
                                    // real chunk; "" = keepalive only.
                                    if (onDelta != null) onDelta(null);
                                    int? chunkPrompt, chunkCompletion;
                                    ProviderProtocol.ExtractUsage(chunk, out chunkPrompt, out chunkCompletion);
                                    if (chunkPrompt.HasValue) promptTokens = chunkPrompt.Value;
                                    if (chunkCompletion.HasValue) completionTokens = chunkCompletion.Value;

                                    // Dedupe only against the previous
                                    // chunk (cumulative resend); A,B,A is
                                    // legitimate. Same-chunk identical
                                    // calls are parallel calls.
                                    callDeduper.BeginChunk();
                                    string chunkBare;
                                    var chunkParts = ProviderProtocol
                                        .GeminiPartTokens(chunk, out chunkBare);
                                    if (!string.IsNullOrEmpty(chunkBare))
                                    {
                                        string bareDelta =
                                            textMerger.Append(chunkBare);
                                        if (!string.IsNullOrEmpty(bareDelta))
                                        {
                                            if (sb.Length + bareDelta.Length > MaxAssistantChars)
                                                throw OmnixException.Provider("Gemini streamed an over-sized assistant response.");
                                            sb.Append(bareDelta);
                                            onDelta(bareDelta);
                                        }
                                    }
                                    foreach (JToken partToken in chunkParts)
                                    {
                                        string barePart =
                                            ProviderProtocol.SafeString(partToken);
                                        if (barePart != null)
                                        {
                                            string bareDelta =
                                                textMerger.Append(barePart);
                                            if (!string.IsNullOrEmpty(bareDelta))
                                            {
                                                if (sb.Length + bareDelta.Length > MaxAssistantChars)
                                                    throw OmnixException.Provider("Gemini streamed an over-sized assistant response.");
                                                sb.Append(bareDelta);
                                                onDelta(bareDelta);
                                            }
                                            continue;
                                        }
                                        var part = partToken as JObject;
                                        if (part == null) continue;
                                        if (ProviderProtocol.IsThoughtPart(part))
                                        {
                                            // Cumulative gateways resend
                                            // thought whole; count suffix only.
                                            reasoningChars += reasoningMerger.Append(
                                                ProviderProtocol.GeminiPartText(part)).Length;
                                            continue;
                                        }
                                        string delta = textMerger.Append(
                                            ProviderProtocol.GeminiPartText(part));
                                        if (!string.IsNullOrEmpty(delta))
                                        {
                                            if (sb.Length + delta.Length > MaxAssistantChars)
                                                throw OmnixException.Provider("Gemini streamed an over-sized assistant response.");
                                            sb.Append(delta);
                                            onDelta(delta);
                                        }
                                        foreach (var decoded in
                                                 DecodeGeminiPartCalls(part))
                                        {
                                            if (!callDeduper.IsDuplicate(decoded.Name, decoded.ArgumentsJson))
                                            {
                                                if (nativeCalls.Count >= 16)
                                                    throw OmnixException.Provider("Gemini streamed too many tool calls; response rejected.");
                                                nativeCalls.Add(decoded);
                                            }
                                        }
                                    }
                                    callDeduper.EndChunk();
                                    // Terminal chunk processed above: a
                                    // held-open socket / keepalives after
                                    // finishReason must not stall the
                                    // complete answer (client path breaks).
                                    if (streamEvent == ProviderStreamEvent.Terminal)
                                        break;
                                }
                            }
                            string flushedText = textMerger.Flush();
                            if (!string.IsNullOrEmpty(flushedText))
                            {
                                if (sb.Length + flushedText.Length > MaxAssistantChars)
                                    throw OmnixException.Provider("Gemini streamed an over-sized assistant response.");
                                sb.Append(flushedText);
                                onDelta(flushedText);
                            }
                            reasoningChars += reasoningMerger.Flush().Length;
                            streamComplete = tracker.IsComplete;
                            finishReason = tracker.FinishReason;
                        }

                        if (onDelta != null && !streamComplete)
                            throw OmnixException.Provider("Gemini stream ended before completion (truncated response)." +
                                "; category=stream_truncated; provider_response_body=REDACTED");
                        if (sb.Length == 0 && nativeCalls.Count == 0 &&
                            finishReason != ProviderProtocol.FinishContentFilter &&
                            finishReason != ProviderProtocol.FinishLength &&
                            finishReason != ProviderProtocol.FinishError)
                            throw OmnixException.Provider(
                                "Gemini returned no assistant text or tool calls (possible safety block). Check the model and prompt." +
                                "; category=empty_response; provider_response_body=REDACTED");
                        if (nativeCalls.Count > 0)
                            Logger.Gateway("Gemini response contains native tool call(s): count=" + nativeCalls.Count);

                        return new ChatResponse
                        {
                            Text = sb.ToString(),
                            Model = model,
                            FinishReason = finishReason,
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
                    throw OmnixException.Timeout("Gemini request timed out.");
                throw;
            }
            catch (HttpRequestException ex)
            { throw OmnixException.Network(ProviderProtocol.TransportErrorDetails("Gemini", ex)); }
            catch (InvalidDataException)
            { throw OmnixException.Provider("Gemini returned a malformed or over-sized response.; category=invalid_response; provider_response_body=REDACTED"); }
            catch (JsonException)
            { throw OmnixException.Provider("Gemini returned a malformed response.; category=invalid_response; provider_response_body=REDACTED"); }
            catch (IOException)
            { throw OmnixException.Provider("Gemini response was cut off mid-stream.; category=stream_truncated; provider_response_body=REDACTED"); }
            catch (OmnixException) { throw; }
            catch (Exception ex)
            { throw OmnixException.Provider(ProviderProtocol.TransportErrorDetails("Gemini", ex)); }
        }

        public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct)
        {
            ProviderCredentials creds = _creds;
            if (creds == null || string.IsNullOrEmpty(creds.ApiKey))
                throw OmnixException.Auth("No Gemini API key configured.");

            // Overall deadline across pages (5 x 20s per-page was up to
            // 100s of hanging Load Models); user Stop stays a cancel.
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
            deadline.CancelAfter(TimeSpan.FromSeconds(60));
            CancellationToken token = deadline.Token;
            var list = new List<string>();
            try
            {
                var seenModels = new HashSet<string>(StringComparer.Ordinal);
                var seenTokens = new HashSet<string>(StringComparer.Ordinal);
                string pageToken = null;
                int pages = 0;

                using (var client = HttpClientFactory.Create(TimeSpan.FromSeconds(20), Base))
                {
                    do
                    {
                        token.ThrowIfCancellationRequested();
                        string url = Base + "/models?pageSize=1000" +
                                     (string.IsNullOrEmpty(pageToken) ? "" : "&pageToken=" + Uri.EscapeDataString(pageToken));
                        using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                        {
                            req.Headers.TryAddWithoutValidation("x-goog-api-key", CleanApiKey(creds));
                            using (var response = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
                            {
                                if (!response.IsSuccessStatusCode)
                                {
                                    string err = await SseLineReader.ReadErrorBodyAsync(response, token).ConfigureAwait(false);
                                    throw HttpStatusMapper.Map((int)response.StatusCode, err, "Gemini",
                                        OpenAiCompatibleClient.RetryAfterSeconds(response),
                                        false, false);
                                }

                                string json = await SseLineReader.ReadBodyBoundedAsync(response.Content, MaxJsonBodyBytes, token).ConfigureAwait(false);
                                var root = ProviderProtocol.ParseCatalogRoot(json);
                                int? catalogError = ProviderProtocol.EmbeddedErrorStatus(root);
                                if (catalogError.HasValue)
                                    throw HttpStatusMapper.Map(catalogError.Value, "", "Gemini",
                                        ProviderProtocol.EmbeddedRetryAfterSeconds(root),
                                        false, false);
                                if (ProviderProtocol.HasEmbeddedError(root))
                                    throw OmnixException.Provider(
                                        "Gemini model catalog returned an embedded error." +
                                        "; category=embedded_error; provider_response_body=REDACTED");
                                // Shared catalog parser: {value}
                                // models/entry/name/methods and
                                // snake/spaced method forms are
                                // the same catalog; the adapter's
                                // bare casts emptied Load Models.
                                foreach (string name in ProviderProtocol
                                             .ParseGeminiModels(root))
                                {
                                    if (list.Count >= MaxModels) break;
                                    // Registry guidance recommends Gemma for its
                                    // larger free quota; it must be listable.
                                    if (!name.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase) &&
                                        !name.StartsWith("gemma-", StringComparison.OrdinalIgnoreCase)) continue;
                                    if (seenModels.Add(name))
                                        list.Add(name);
                                }
                                string nextTokenRaw = list.Count >= MaxModels ? null
                                    : ProviderProtocol.ScalarText(root["nextPageToken"]);
                                // Whitespace-only token is a broken
                                // cursor: stop with page 1 instead of
                                // requesting pageToken=%20 and losing it.
                                string nextToken = nextTokenRaw == null
                                    ? null : nextTokenRaw.Trim();
                                // A repeated token would page the same
                                // models until the page cap; stop with
                                // what is already listed.
                                // Cycle guard (A->B->A), not only an
                                // immediate repeat.
                                pageToken = nextToken != null && nextToken.Length <= 2048 &&
                                    seenTokens.Add(nextToken) ? nextToken : null;
                            }
                        }
                        pages++;
                    }
                    while (!string.IsNullOrEmpty(pageToken) && pages < 5);
                }
                return list;
            }
            catch (OperationCanceledException)
            {
                if (!ct.IsCancellationRequested)
                {
                    // Partial catalog precedent: models already
                    // listed are real; a hung later page must not
                    // discard them.
                    if (list.Count > 0) return list;
                    throw OmnixException.Timeout("Gemini model discovery timed out.");
                }
                throw;
            }
            catch (HttpRequestException ex)
            { throw OmnixException.Network(ProviderProtocol.TransportErrorDetails("Gemini", ex)); }
            catch (OmnixException) { throw; }
            catch (Exception ex)
            { throw OmnixException.Provider(ProviderProtocol.TransportErrorDetails("Gemini", ex)); }
            }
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
            // Catalog admits text Gemma models beside Gemini; a blanket
            // provider flag sent images to text-only Gemma. Only
            // gemini-* ids carry the provider vision flag; gemma-*
            // falls to the known-model table / unknown=no.
            string model = (Model ?? "").Trim();
            bool geminiFlag = model.StartsWith("gemini-",
                StringComparison.OrdinalIgnoreCase);
            return VisionCapability.Effective(Info.Id, Model, geminiFlag, false);
        }

    }
}
