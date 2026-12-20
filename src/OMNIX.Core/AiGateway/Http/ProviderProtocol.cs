using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.AiGateway.Http
{
    /// <summary>Custom-provider compatibility modes. Short names match Settings.</summary>
    public enum CustomApiMode
    {
        OpenAi,
        Anthropic,
        Gemini
    }

    /// <summary>
    /// Pure protocol shapes for the three custom-provider modes (request
    /// endpoints, tool declarations, response/model parsing). No HTTP here:
    /// every function is unit-tested against mocked provider JSON.
    /// </summary>
    public static class ProviderProtocol
    {
        public const int MaxModelIds = 5000;
        public const int MaxModelIdChars = 512;
        public const int MaxFunctionCalls = 16;
        public const int MaxFunctionArgChars = 128 * 1024;
        public const int MaxJsonDepth = 64;

        /// <summary>
        /// Parses one provider JSON object with a hard nesting cap. A plain
        /// JObject.Parse on a hostile/malformed endpoint body (megabytes of
        /// "[[[[...") recurses inside Newtonsoft and can stack-overflow the
        /// Office process — an uncatchable crash. MaxDepth turns that into a
        /// catchable JsonReaderException. Trailing content is rejected too.
        /// </summary>
        public static JObject ParseObjectBounded(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new JsonReaderException("provider returned an empty JSON body");
            // Some gateways prefix JSON with a UTF-8 BOM; the streaming
            // reader strips it, the whole-body path must too.
            if (json[0] == '\uFEFF') json = json.Substring(1);
            using (var reader = new JsonTextReader(new StringReader(json)))
            {
                reader.DateParseHandling = DateParseHandling.None;
                reader.MaxDepth = MaxJsonDepth;
                var root = JObject.Load(reader);
                if (reader.Read())
                    throw new JsonReaderException("provider returned trailing content after the JSON object");
                return root;
            }
        }

        /// <summary>String value of a token, or null when it is not a JSON
        /// string. A bare (string) cast throws on objects/arrays/numbers a
        /// malformed gateway may send where text was expected.</summary>
        public static string SafeString(JToken token)
        {
            return token != null && token.Type == JTokenType.String
                ? (string)token : null;
        }

        public static int? SafeInt(JToken token)
        {
            if (token == null || token.Type != JTokenType.Integer) return null;
            // A hostile index beyond Int64 is stored as BigInteger and a
            // bare (long) cast throws OverflowException, breaking "Safe".
            try
            {
                long value = (long)token;
                return value < int.MinValue || value > int.MaxValue ? (int?)null : (int)value;
            }
            catch { return null; }
        }

        public static bool? SafeBool(JToken token)
        {
            return token != null && token.Type == JTokenType.Boolean
                ? (bool)token : (bool?)null;
        }

        /// <summary>
        /// OpenAI message/delta content: usually a string, but some
        /// compatible gateways emit an array of parts
        /// ([{"type":"text","text":"..."}]). Join the text parts instead of
        /// crashing on the cast; non-text parts are ignored.
        /// </summary>
        public static string ExtractOpenAiContent(JToken token)
        {
            string text = SafeString(token);
            if (text != null) return text;
            var parts = token as JArray;
            if (parts == null) return null;
            var sb = new StringBuilder();
            foreach (var part in parts.OfType<JObject>())
            {
                // Reasoning/thinking parts also carry a "text" field on some
                // gateways; only genuine text parts are assistant output.
                string partType = SafeString(part["type"]);
                if (partType != null &&
                    !string.Equals(partType, "text", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(partType, "output_text", StringComparison.OrdinalIgnoreCase))
                    continue;
                string partText = SafeString(part["text"]);
                if (partText != null) sb.Append(partText);
            }
            return sb.Length == 0 ? null : sb.ToString();
        }

        public static CustomApiMode ParseMode(string apiType)
        {
            apiType = (apiType ?? "").Trim();
            if (string.Equals(apiType, "Anthropic", StringComparison.OrdinalIgnoreCase))
                return CustomApiMode.Anthropic;
            if (string.Equals(apiType, "Gemini", StringComparison.OrdinalIgnoreCase))
                return CustomApiMode.Gemini;
            return CustomApiMode.OpenAi;
        }

        public static string ModeName(CustomApiMode mode)
        {
            return mode == CustomApiMode.Anthropic ? "Anthropic"
                : mode == CustomApiMode.Gemini ? "Gemini" : "OpenAI";
        }

        /// <summary>Chat endpoint for a mode. Gemini embeds the model in the path.</summary>
        public static string ChatEndpoint(CustomApiMode mode, string baseUrl, string model, bool stream)
        {
            string base_ = (baseUrl ?? "").Trim().TrimEnd('/');
            switch (mode)
            {
                case CustomApiMode.Anthropic:
                    return base_ + "/messages";
                case CustomApiMode.Gemini:
                    string id = (model ?? "").Trim();
                    if (id.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
                        id = id.Substring("models/".Length);
                    return base_ + "/models/" + Uri.EscapeDataString(id) +
                           (stream ? ":streamGenerateContent?alt=sse" : ":generateContent");
                default:
                    return base_ + "/chat/completions";
            }
        }

        public static string ModelsEndpoint(CustomApiMode mode, string baseUrl)
        {
            return (baseUrl ?? "").Trim().TrimEnd('/') + "/models";
        }

        /// <summary>
        /// Gemini function declaration for the single OMNIX tool wrapper.
        /// Gemini's schema dialect rejects additionalProperties, so it is omitted;
        /// the hard whitelist enum still constrains the tool name.
        /// </summary>
        public static JObject BuildGeminiToolDeclaration(IEnumerable<string> toolNames)
        {
            var names = new JArray();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string name in toolNames ?? Enumerable.Empty<string>())
                if (!string.IsNullOrWhiteSpace(name) && seen.Add(name)) names.Add(name);
            return new JObject
            {
                ["functionDeclarations"] = new JArray(new JObject
                {
                    ["name"] = "omnix_tool",
                    ["description"] = "Execute exactly one approved OMNIX Office tool. Use one tool call per provider turn.",
                    ["parameters"] = new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JObject
                        {
                            ["tool"] = new JObject
                            {
                                ["type"] = "string",
                                ["enum"] = names,
                                ["description"] = "Exact OMNIX tool name from the hard whitelist."
                            },
                            ["args"] = new JObject
                            {
                                ["type"] = "object",
                                ["description"] = "Arguments for the selected OMNIX tool."
                            }
                        },
                        ["required"] = new JArray("tool", "args")
                    }
                })
            };
        }

        /// <summary>Text of one Gemini response/chunk (candidates[0].content.parts[].text).</summary>
        public static string ParseGeminiText(JObject root)
        {
            var parts = root == null ? null : root.SelectToken("candidates[0].content.parts") as JArray;
            if (parts == null) return "";
            var sb = new StringBuilder();
            foreach (var part in parts.OfType<JObject>())
            {
                // Thought parts are model reasoning, never assistant text.
                if (SafeBool(part["thought"]) == true) continue;
                string text = SafeString(part["text"]);
                if (text != null) sb.Append(text);
            }
            return sb.ToString();
        }

        /// <summary>Function calls of one Gemini response/chunk as (name, argsJson) pairs.</summary>
        public static List<KeyValuePair<string, string>> ParseGeminiFunctionCalls(JObject root)
        {
            var result = new List<KeyValuePair<string, string>>();
            var parts = root == null ? null : root.SelectToken("candidates[0].content.parts") as JArray;
            if (parts == null) return result;
            foreach (var part in parts.OfType<JObject>())
            {
                var call = part["functionCall"] as JObject;
                if (call == null) continue;
                if (result.Count >= MaxFunctionCalls)
                    throw new InvalidDataException("provider returned too many function calls");
                string name = SafeString(call["name"]) ?? "";
                string args = call["args"] != null ? call["args"].ToString(Formatting.None) : "{}";
                if (args.Length > MaxFunctionArgChars)
                    throw new InvalidDataException("provider function-call arguments exceeded the OMNIX safety limit");
                result.Add(new KeyValuePair<string, string>(name, args));
            }
            return result;
        }

        /// <summary>
        /// Model ids from a Gemini catalog ({models:[{name:"models/x",
        /// supportedGenerationMethods:["generateContent"]}]}). Non-generative
        /// models (embeddings etc.) are filtered when the field is present.
        /// </summary>
        public static List<string> ParseGeminiModels(JObject root)
        {
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var models = root == null ? null : root["models"] as JArray;
            if (models == null) return list;
            foreach (var model in models.OfType<JObject>())
            {
                if (list.Count >= MaxModelIds) break;
                string name = SafeString(model["name"]);
                if (string.IsNullOrWhiteSpace(name)) continue;
                name = name.Trim();
                if (name.Length > MaxModelIdChars) continue;
                var methods = model["supportedGenerationMethods"] as JArray;
                if (methods != null && !methods.Any(m =>
                        string.Equals(SafeString(m), "generateContent", StringComparison.OrdinalIgnoreCase)))
                    continue;
                string id = name.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
                    ? name.Substring("models/".Length).Trim() : name;
                if (id.Length > 0 && seen.Add(id)) list.Add(id);
            }
            return list;
        }

        /// <summary>Model ids from OpenAI/Anthropic catalogs ({data:[{id}]}).</summary>
        public static List<string> ParseDataModels(JObject root)
        {
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var data = root == null ? null : root["data"] as JArray;
            if (data == null) return list;
            foreach (var model in data.OfType<JObject>())
            {
                if (list.Count >= MaxModelIds) break;
                string id = SafeString(model["id"]);
                if (string.IsNullOrWhiteSpace(id)) continue;
                id = id.Trim();
                if (id.Length <= MaxModelIdChars && seen.Add(id))
                    list.Add(id);
            }
            return list;
        }

        /// <summary>
        /// Delay before retrying a 429, or 0 for "do not retry". Only a provider-sent
        /// Retry-After of at most 30s is honored: a daily-quota 429 (OpenRouter free,
        /// Groq daily cap) must fail fast instead of burning more counted attempts,
        /// while a per-minute refill (Groq TPM) is worth one short wait.
        /// </summary>
        public static int RateLimitRetryDelayMs(string technicalDetails)
        {
            if (string.IsNullOrEmpty(technicalDetails)) return 0;
            if (technicalDetails.IndexOf("category=rate_limit_or_quota", StringComparison.OrdinalIgnoreCase) < 0)
                return 0;
            const string marker = "retry_after_seconds=";
            int at = technicalDetails.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return 0;
            int start = at + marker.Length;
            int end = start;
            while (end < technicalDetails.Length && char.IsDigit(technicalDetails[end])) end++;
            int seconds;
            if (end == start || !int.TryParse(technicalDetails.Substring(start, end - start), out seconds))
                return 0;
            if (seconds > 30) return 0;
            // Retry-After: 0 means "retry now"; still leave a small gap so a
            // hammering loop cannot burn counted free-tier attempts instantly.
            return Math.Max(250, seconds * 1000);
        }

        /// <summary>Short user-facing error per HTTP status (fa/en), no provider body.</summary>
        public static string ShortError(int statusCode, bool persian)
        {
            switch (statusCode)
            {
                case 401:
                case 403:
                    return persian ? "کلید API قبول نشد." : "API key rejected.";
                case 404:
                    return persian ? "مدل یا آدرس پیدا نشد." : "Model or endpoint not found.";
                case 402:
                    return persian ? "اعتبار پرووایدر تمام شده؛ شارژ یا پرووایدر رایگان دیگری انتخاب کنید."
                                   : "Provider credit is empty; top up or pick another free provider.";
                case 429:
                    return persian ? "سقف استفاده پر شده؛ کمی صبر کنید." : "Rate limit reached; wait a little.";
                case 400:
                case 422:
                    return persian ? "درخواست قبول نشد؛ مدل و حالت اتصال را بررسی کنید."
                                   : "Request rejected; check model and connection mode.";
                default:
                    return statusCode >= 500
                        ? (persian ? "سرور پرووایدر در دسترس نیست." : "Provider server unavailable.")
                        : (persian ? "خطای اتصال به پرووایدر." : "Provider connection error.");
            }
        }
    }

    /// <summary>What one streamed provider chunk turned out to be.</summary>
    public enum ProviderStreamEvent
    {
        Chunk,      // ordinary content/tool delta; process it
        Terminal,   // stream finished cleanly (may still carry content)
        Error,      // provider sent an error object mid-stream
        Malformed   // data line was not a JSON object / caps exceeded
    }

    /// <summary>
    /// Pure state machine over streamed provider chunks (OpenAI SSE,
    /// Anthropic SSE, Gemini SSE, Ollama NDJSON). It exists so a truncated
    /// or corrupt stream can never be mistaken for a complete answer:
    /// callers feed every data line through Observe, process Chunk/Terminal
    /// payloads, fail cleanly on Error/Malformed, and after EOF require
    /// IsComplete — a connection that simply drops mid-answer (no [DONE],
    /// finish_reason, message_stop, finishReason or done:true) is a
    /// provider error, not a short reply. Chunk count and total data size
    /// are capped so a malformed endpoint cannot keep an Office process
    /// parsing forever inside the round timeout.
    /// </summary>
    public sealed class ProviderStreamTracker
    {
        public const int MaxChunks = 100000;
        public const int MaxDataChars = 16 * 1024 * 1024;

        public int ChunkCount { get; private set; }
        public long DataChars { get; private set; }
        public bool SawTerminal { get; private set; }
        public string LastError { get; private set; }

        /// <summary>True only when a real terminal marker was observed.</summary>
        public bool IsComplete { get { return SawTerminal; } }

        public ProviderStreamEvent Observe(string data, out JObject chunk)
        {
            chunk = null;
            ChunkCount++;
            DataChars += data == null ? 0 : data.Length;
            if (ChunkCount > MaxChunks || DataChars > MaxDataChars)
            {
                LastError = "provider stream exceeded the OMNIX safety limit (" +
                            ChunkCount + " chunks, " + DataChars + " chars)";
                return ProviderStreamEvent.Malformed;
            }
            if (string.IsNullOrWhiteSpace(data))
            {
                LastError = "provider sent an empty streaming chunk";
                return ProviderStreamEvent.Malformed;
            }
            if (data == "[DONE]")
            {
                SawTerminal = true;
                return ProviderStreamEvent.Terminal;
            }
            try { chunk = ProviderProtocol.ParseObjectBounded(data); }
            catch
            {
                // A non-JSON data line means bytes were lost or the endpoint
                // is not speaking the protocol; silently skipping it (the
                // old behaviour) dropped tool-argument fragments and then
                // presented the remainder as a complete response.
                LastError = "provider sent a malformed streaming chunk";
                return ProviderStreamEvent.Malformed;
            }

            if (IsErrorChunk(chunk))
            {
                LastError = "provider streaming error; response body redacted";
                return ProviderStreamEvent.Error;
            }
            bool postTerminalPayload = false;
            if (SawTerminal)
            {
                try { postTerminalPayload = HasPayload(chunk); }
                catch { postTerminalPayload = true; }
            }
            if (postTerminalPayload)
            {
                // Content after finish_reason/message_stop/done:true is a
                // protocol violation; appending it would splice two answers.
                // Metadata-only trailers (a usage chunk with empty choices
                // after finish_reason, pings) carry no payload and are
                // accepted, or gateways that emit them lose whole replies.
                LastError = "provider sent data after the stream had finished";
                return ProviderStreamEvent.Malformed;
            }
            if (IsTerminalChunk(chunk))
            {
                SawTerminal = true;
                return ProviderStreamEvent.Terminal;
            }
            return ProviderStreamEvent.Chunk;
        }

        private static bool IsErrorChunk(JObject chunk)
        {
            // Anthropic: {"type":"error",...}; OpenAI/Gemini/Ollama:
            // {"error":{...}} or {"error":"..."}.
            if (string.Equals(ProviderProtocol.SafeString(chunk["type"]), "error", StringComparison.OrdinalIgnoreCase))
                return true;
            var error = chunk["error"];
            if (error != null && error.Type != JTokenType.Null &&
                !(error.Type == JTokenType.String && string.IsNullOrWhiteSpace((string)error)))
                return true;
            // Gemini safety block with no candidate is a refusal, not text.
            string block = ProviderProtocol.SafeString(chunk.SelectToken("promptFeedback.blockReason"));
            return !string.IsNullOrWhiteSpace(block);
        }

        private static bool HasPayload(JObject chunk)
        {
            if (!string.IsNullOrEmpty(ProviderProtocol.ExtractOpenAiContent(
                    chunk.SelectToken("choices[0].delta.content")))) return true;
            if (!string.IsNullOrEmpty(ProviderProtocol.ExtractOpenAiContent(
                    chunk.SelectToken("choices[0].message.content")))) return true;
            if (chunk.SelectToken("choices[0].delta.tool_calls") != null) return true;
            if (chunk.SelectToken("choices[0].delta.function_call") != null) return true;
            if (!string.IsNullOrEmpty(ProviderProtocol.SafeString(chunk.SelectToken("delta.text")))) return true;
            if (!string.IsNullOrEmpty(ProviderProtocol.SafeString(chunk.SelectToken("delta.partial_json")))) return true;
            if (string.Equals(ProviderProtocol.SafeString(chunk.SelectToken("content_block.type")),
                    "tool_use", StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.IsNullOrEmpty(ProviderProtocol.SafeString(chunk.SelectToken("message.content")))) return true;
            if (chunk.SelectToken("message.tool_calls") != null) return true;
            if (ProviderProtocol.ParseGeminiText(chunk).Length > 0) return true;
            return ProviderProtocol.ParseGeminiFunctionCalls(chunk).Count > 0;
        }

        private static bool IsTerminalChunk(JObject chunk)
        {
            if (string.Equals(ProviderProtocol.SafeString(chunk["type"]), "message_stop", StringComparison.OrdinalIgnoreCase))
                return true; // Anthropic
            if (ProviderProtocol.SafeBool(chunk["done"]) == true)
                return true; // Ollama NDJSON
            string finish = ProviderProtocol.SafeString(chunk.SelectToken("choices[0].finish_reason"));
            if (!string.IsNullOrWhiteSpace(finish))
                return true; // OpenAI-compatible
            string geminiFinish = ProviderProtocol.SafeString(chunk.SelectToken("candidates[0].finishReason"));
            return !string.IsNullOrWhiteSpace(geminiFinish); // Gemini
        }

        /// <summary>Clean bilingual verdict for a stream that ended early.</summary>
        public string IncompleteText(bool persian)
        {
            return persian
                ? "پاسخ پرووایدر نیمه‌کاره قطع شد؛ دوباره تلاش کنید."
                : "Provider response was cut off mid-stream; please retry.";
        }
    }
}
