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

        private ProviderCredentials _creds;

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

        private string Model
        {
            get
            {
                string model = _creds == null || string.IsNullOrWhiteSpace(_creds.Model)
                    ? Info.DefaultModel : _creds.Model.Trim();
                // Manual entry often pastes the catalog form "models/<id>".
                if (model != null && model.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
                    model = model.Substring("models/".Length);
                return model;
            }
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
            if (parts.Count == 0) parts.Add(new JObject { { "text", "" } });
            return new JObject { { "parts", parts } };
        }

        private static JObject BuildNativeFunctionDeclaration()
        {
            var names = new JArray();
            foreach (string name in ToolNames.AllWhitelisted) names.Add(name);
            return new JObject
            {
                { "name", "omnix_tool" },
                { "description", "Execute exactly one approved OMNIX Office tool. Use one tool call per turn." },
                { "parameters", new JObject
                    {
                        { "type", "OBJECT" },
                        { "properties", new JObject
                            {
                                { "tool", new JObject
                                    {
                                        { "type", "STRING" },
                                        { "enum", names },
                                        { "description", "Exact OMNIX tool name from the hard whitelist." }
                                    }
                                },
                                { "args_json", new JObject
                                    {
                                        { "type", "STRING" },
                                        { "description", "Compact valid JSON object containing the arguments for the selected OMNIX tool." }
                                    }
                                }
                            }
                        },
                        { "required", new JArray("tool", "args_json") }
                    }
                }
            };
        }

        private static ProviderToolCall DecodeGeminiFunctionCall(JObject call)
        {
            if (call == null) return null;
            string functionName = ProviderProtocol.SafeString(call["name"]) ?? "";
            var args = call["args"] as JObject ?? new JObject();

            if (string.Equals(functionName, "omnix_tool", StringComparison.OrdinalIgnoreCase))
            {
                string tool = ToolNames.Normalize(ProviderProtocol.SafeString(args["tool"]) ?? "");
                string argsJson = ProviderProtocol.SafeString(args["args_json"]);
                if (string.IsNullOrWhiteSpace(argsJson) && args["args"] != null)
                    argsJson = args["args"].Type == JTokenType.String
                        ? (string)args["args"]
                        : args["args"].ToString(Formatting.None);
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
            if (!string.IsNullOrEmpty(request.SystemPrompt))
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
                        { "functionDeclarations", new JArray(BuildNativeFunctionDeclaration()) }
                    }
                };
                payload["toolConfig"] = new JObject
                {
                    { "functionCallingConfig", new JObject { { "mode", "AUTO" } } }
                };
            }

            return payload.ToString(Formatting.None);
        }

        public async Task<ChatResponse> SendAsync(ChatRequest request, Action<string> onDelta, CancellationToken ct)
        {
            if (_creds == null || string.IsNullOrEmpty(_creds.ApiKey))
                throw OmnixException.Auth("No Gemini API key configured.");

            if (string.IsNullOrWhiteSpace(Model))
                throw OmnixException.Model("Select a Gemini model from Load Models or enter a model ID before sending.");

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
                    Logger.Gateway("Gemini rejected native function declarations; retrying this provider turn with OMNIX text-protocol fallback.");
                    var fallback = new ChatRequest
                    {
                        SystemPrompt = request.SystemPrompt,
                        History = request.History,
                        UserTurn = request.UserTurn,
                        UseNativeTools = false
                    };
                    return await SendOnceAsync(fallback, tracked, ct).ConfigureAwait(false);
                }
                throw;
            }
        }

        private static bool IsNativeToolSchemaRejection(OmnixException ex)
        {
            if (ex == null || ex.Code != ErrorCode.PROVIDER_ERROR) return false;
            string details = ex.TechnicalDetails ?? "";
            return details.IndexOf("HTTP=400", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   details.IndexOf("HTTP=422", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private async Task<ChatResponse> SendOnceAsync(ChatRequest request, Action<string> onDelta, CancellationToken ct)
        {
            string url = Base + "/models/" + Uri.EscapeDataString(Model) +
                         (onDelta != null ? ":streamGenerateContent?alt=sse" : ":generateContent");

            try
            {
                using (var client = HttpClientFactory.Create())
                using (var req = new HttpRequestMessage(HttpMethod.Post, url))
                {
                    req.Headers.TryAddWithoutValidation("x-goog-api-key", _creds.ApiKey);
                    req.Content = new StringContent(BuildPayload(request, onDelta != null), Encoding.UTF8, "application/json");
                    using (var response = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            string err = await SseLineReader.ReadErrorBodyAsync(response, ct).ConfigureAwait(false);
                            throw HttpStatusMapper.Map((int)response.StatusCode, err, "Gemini",
                                OpenAiCompatibleClient.RetryAfterSeconds(response));
                        }

                        var sb = new StringBuilder();
                        var nativeCalls = new List<ProviderToolCall>();
                        bool streamComplete = false;
                        string finishReason = null;
                        if (onDelta == null)
                        {
                            string full = await SseLineReader.ReadBodyBoundedAsync(response.Content, MaxJsonBodyBytes, ct).ConfigureAwait(false);
                            var root = ProviderProtocol.ParseObjectBounded(full);
                            finishReason = ProviderProtocol.ExtractFinishReason(root);
                            foreach (JObject part in root.SelectTokens("candidates[0].content.parts[*]").OfType<JObject>())
                            {
                                if (ProviderProtocol.SafeBool(part["thought"]) == true) continue;
                                string text = ProviderProtocol.SafeString(part["text"]);
                                if (!string.IsNullOrEmpty(text))
                                {
                                    if (sb.Length + text.Length > MaxAssistantChars)
                                        throw OmnixException.Provider("Gemini returned an over-sized assistant response.");
                                    sb.Append(text);
                                }

                                var functionCall = part["functionCall"] as JObject;
                                if (functionCall != null)
                                {
                                    var decoded = DecodeGeminiFunctionCall(functionCall);
                                    if (decoded != null)
                                    {
                                        if (nativeCalls.Count >= 16)
                                            throw OmnixException.Provider("Gemini returned too many tool calls; response rejected.");
                                        nativeCalls.Add(decoded);
                                    }
                                }
                            }
                        }
                        else
                        {
                            var tracker = new ProviderStreamTracker();
                            using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                            {
                                foreach (string data in SseLineReader.ReadDataLines(stream, ct))
                                {
                                    JObject chunk;
                                    var streamEvent = tracker.Observe(data, out chunk);
                                    if (streamEvent == ProviderStreamEvent.Error ||
                                        streamEvent == ProviderStreamEvent.Malformed)
                                        throw OmnixException.Provider("Gemini: " + tracker.LastError + ".");
                                    if (chunk == null) break; // [DONE]

                                    foreach (JObject part in chunk.SelectTokens("candidates[0].content.parts[*]").OfType<JObject>())
                                    {
                                        if (ProviderProtocol.SafeBool(part["thought"]) == true) continue;
                                        string delta = ProviderProtocol.SafeString(part["text"]);
                                        if (!string.IsNullOrEmpty(delta))
                                        {
                                            if (sb.Length + delta.Length > MaxAssistantChars)
                                                throw OmnixException.Provider("Gemini streamed an over-sized assistant response.");
                                            sb.Append(delta);
                                            onDelta(delta);
                                        }

                                        var functionCall = part["functionCall"] as JObject;
                                        if (functionCall != null)
                                        {
                                            var decoded = DecodeGeminiFunctionCall(functionCall);
                                            if (decoded != null &&
                                                !nativeCalls.Any(x => string.Equals(x.Name, decoded.Name, StringComparison.Ordinal) &&
                                                                      string.Equals(x.ArgumentsJson, decoded.ArgumentsJson, StringComparison.Ordinal)))
                                            {
                                                if (nativeCalls.Count >= 16)
                                                    throw OmnixException.Provider("Gemini streamed too many tool calls; response rejected.");
                                                nativeCalls.Add(decoded);
                                            }
                                        }
                                    }
                                }
                            }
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
                            Model = Model,
                            FinishReason = finishReason,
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
            catch (HttpRequestException ex) { throw OmnixException.Network("Gemini: " + ex.Message); }
            catch (OmnixException) { throw; }
            catch (Exception ex) { throw OmnixException.Provider("Gemini transport failure: " + ex.Message); }
        }

        public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct)
        {
            if (_creds == null || string.IsNullOrEmpty(_creds.ApiKey))
                throw OmnixException.Auth("No Gemini API key configured.");

            try
            {
                var list = new List<string>();
                var seenModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string pageToken = null;
                int pages = 0;

                using (var client = HttpClientFactory.Create(TimeSpan.FromSeconds(20)))
                {
                    do
                    {
                        ct.ThrowIfCancellationRequested();
                        string url = Base + "/models?pageSize=1000" +
                                     (string.IsNullOrEmpty(pageToken) ? "" : "&pageToken=" + Uri.EscapeDataString(pageToken));
                        using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                        {
                            req.Headers.TryAddWithoutValidation("x-goog-api-key", _creds.ApiKey);
                            using (var response = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                            {
                                if (!response.IsSuccessStatusCode)
                                {
                                    string err = await SseLineReader.ReadErrorBodyAsync(response, ct).ConfigureAwait(false);
                                    throw HttpStatusMapper.Map((int)response.StatusCode, err, "Gemini",
                                        OpenAiCompatibleClient.RetryAfterSeconds(response));
                                }

                                string json = await SseLineReader.ReadBodyBoundedAsync(response.Content, MaxJsonBodyBytes, ct).ConfigureAwait(false);
                                var root = ProviderProtocol.ParseObjectBounded(json);
                                var models = root["models"] as JArray;
                                if (models != null)
                                foreach (var m in models.OfType<JObject>())
                                {
                                    if (list.Count >= MaxModels) break;
                                    string name = ProviderProtocol.SafeString(m["name"]) ?? "";
                                    if (name.Length > ProviderProtocol.MaxModelIdChars) continue;
                                    if (name.StartsWith("models/", StringComparison.Ordinal)) name = name.Substring(7);
                                    var methods = m["supportedGenerationMethods"] as JArray;
                                    if (methods != null && !methods.Any(t => ProviderProtocol.SafeString(t) == "generateContent")) continue;
                                    // Registry guidance recommends Gemma for its
                                    // larger free quota; it must be listable.
                                    if (!name.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase) &&
                                        !name.StartsWith("gemma-", StringComparison.OrdinalIgnoreCase)) continue;
                                    if (!string.IsNullOrWhiteSpace(name) && seenModels.Add(name))
                                        list.Add(name);
                                }
                                pageToken = list.Count >= MaxModels ? null
                                    : ProviderProtocol.SafeString(root["nextPageToken"]);
                                if (pageToken != null && pageToken.Length > 2048) pageToken = null;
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
                    throw OmnixException.Timeout("Gemini model discovery timed out.");
                throw;
            }
            catch (HttpRequestException ex) { throw OmnixException.Network("Gemini models: " + ex.Message); }
            catch (OmnixException) { throw; }
            catch (Exception ex) { throw OmnixException.Provider("Gemini model discovery failure: " + ex.Message); }
        }

        public async Task<bool> TestConnectionAsync(CancellationToken ct)
        {
            try
            {
                var models = await ListModelsAsync(ct).ConfigureAwait(false);
                return models != null && models.Count > 0;
            }
            catch
            {
                return false;
            }
        }

        public bool SupportsVisionNow() { return VisionCapability.Effective(Info.Id, Model, true, false); }

    }
}
