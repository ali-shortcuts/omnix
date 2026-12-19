using System;
using System.Collections.Generic;
using System.Linq;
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
        public static CustomApiMode ParseMode(string apiType)
        {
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
            string base_ = (baseUrl ?? "").TrimEnd('/');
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
            return (baseUrl ?? "").TrimEnd('/') + "/models";
        }

        /// <summary>
        /// Gemini function declaration for the single OMNIX tool wrapper.
        /// Gemini's schema dialect rejects additionalProperties, so it is omitted;
        /// the hard whitelist enum still constrains the tool name.
        /// </summary>
        public static JObject BuildGeminiToolDeclaration(IEnumerable<string> toolNames)
        {
            var names = new JArray();
            foreach (string name in toolNames) names.Add(name);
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
            return string.Concat(parts.OfType<JObject>()
                .Where(p => p["text"] != null)
                .Select(p => (string)p["text"]));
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
                string name = (string)call["name"] ?? "";
                string args = call["args"] != null ? call["args"].ToString(Formatting.None) : "{}";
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
            var models = root == null ? null : root["models"] as JArray;
            if (models == null) return list;
            foreach (var model in models.OfType<JObject>())
            {
                string name = (string)model["name"];
                if (string.IsNullOrWhiteSpace(name)) continue;
                var methods = model["supportedGenerationMethods"] as JArray;
                if (methods != null && !methods.Any(m =>
                        string.Equals((string)m, "generateContent", StringComparison.OrdinalIgnoreCase)))
                    continue;
                string id = name.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
                    ? name.Substring("models/".Length) : name;
                if (!list.Contains(id)) list.Add(id);
            }
            return list;
        }

        /// <summary>Model ids from OpenAI/Anthropic catalogs ({data:[{id}]}).</summary>
        public static List<string> ParseDataModels(JObject root)
        {
            var list = new List<string>();
            var data = root == null ? null : root["data"] as JArray;
            if (data == null) return list;
            foreach (var model in data.OfType<JObject>())
            {
                string id = (string)model["id"];
                if (!string.IsNullOrWhiteSpace(id) && !list.Contains(id)) list.Add(id);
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
            return Math.Max(1, seconds) * 1000;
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
            try { chunk = JObject.Parse(data); }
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
            if (string.Equals((string)chunk["type"], "error", StringComparison.OrdinalIgnoreCase))
                return true;
            var error = chunk["error"];
            if (error != null && error.Type != JTokenType.Null &&
                !(error.Type == JTokenType.String && string.IsNullOrWhiteSpace((string)error)))
                return true;
            // Gemini safety block with no candidate is a refusal, not text.
            string block = (string)chunk.SelectToken("promptFeedback.blockReason");
            return !string.IsNullOrWhiteSpace(block);
        }

        private static bool IsTerminalChunk(JObject chunk)
        {
            if (string.Equals((string)chunk["type"], "message_stop", StringComparison.OrdinalIgnoreCase))
                return true; // Anthropic
            if ((bool?)chunk["done"] == true)
                return true; // Ollama NDJSON
            string finish = (string)chunk.SelectToken("choices[0].finish_reason");
            if (!string.IsNullOrWhiteSpace(finish))
                return true; // OpenAI-compatible
            string geminiFinish = (string)chunk.SelectToken("candidates[0].finishReason");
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
