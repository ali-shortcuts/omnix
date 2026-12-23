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
            var token = ParseTokenBounded(json);
            var root = token as JObject;
            if (root == null)
                throw new JsonReaderException("provider returned a JSON value that is not an object");
            return root;
        }

        /// <summary>Any JSON value with the same depth/trailing caps as
        /// ParseObjectBounded (some catalogs are a top-level array).</summary>
        public static JToken ParseTokenBounded(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new JsonReaderException("provider returned an empty JSON body");
            if (json[0] == '\uFEFF') json = json.Substring(1);
            using (var reader = new JsonTextReader(new StringReader(json)))
            {
                reader.DateParseHandling = DateParseHandling.None;
                reader.MaxDepth = MaxJsonDepth;
                var root = JToken.Load(reader);
                if (reader.Read())
                    throw new JsonReaderException("provider returned trailing content after the JSON value");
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
            // Some gateways serialize indexes/token counts as 1.0; an
            // integral float is the same value, a fractional one is not.
            if (token != null && token.Type == JTokenType.Float)
            {
                try
                {
                    double d = (double)token;
                    if (double.IsNaN(d) || double.IsInfinity(d) ||
                        d != Math.Floor(d) || d < int.MinValue || d > int.MaxValue)
                        return null;
                    return (int)d;
                }
                catch { return null; }
            }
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
            // Strict typing is intentional: a quoted "true" done marker is
            // wrong-typed data, not a terminal signal (perf tests pin this).
            return token != null && token.Type == JTokenType.Boolean
                ? (bool)token : (bool?)null;
        }

        /// <summary>Non-negative token count from a usage field, or null.
        /// A hostile/buggy gateway sending negative or absurd counts must
        /// not poison diagnostics/budget math downstream.</summary>
        public static int? SafeTokenCount(JToken token)
        {
            int? value = SafeInt(token);
            return value.HasValue && value.Value >= 0 ? value : (int?)null;
        }

        /// <summary>Prompt/completion token counts in every dialect OMNIX
        /// speaks: OpenAI usage.prompt_tokens, Anthropic
        /// usage.input_tokens (also nested under message.usage in
        /// message_start), Gemini usageMetadata.*TokenCount and Ollama
        /// prompt_eval_count/eval_count. Nulls when absent.</summary>
        public static void ExtractUsage(JObject root,
            out int? promptTokens, out int? completionTokens)
        {
            promptTokens = null;
            completionTokens = null;
            if (root == null) return;
            promptTokens = SafeTokenCount(root.SelectToken("usage.prompt_tokens")) ??
                SafeTokenCount(root.SelectToken("usage.input_tokens")) ??
                SafeTokenCount(root.SelectToken("message.usage.input_tokens")) ??
                SafeTokenCount(root.SelectToken("usageMetadata.promptTokenCount")) ??
                SafeTokenCount(root["prompt_eval_count"]);
            completionTokens = SafeTokenCount(root.SelectToken("usage.completion_tokens")) ??
                SafeTokenCount(root.SelectToken("usage.output_tokens")) ??
                SafeTokenCount(root.SelectToken("message.usage.output_tokens")) ??
                SafeTokenCount(root.SelectToken("usageMetadata.candidatesTokenCount")) ??
                SafeTokenCount(root["eval_count"]);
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


        /// <summary>
        /// Reasoning/thinking text carried by one message/delta object, in
        /// every dialect OMNIX meets: reasoning_content (DeepSeek),
        /// reasoning (OpenRouter), thinking_content / thinking (Anthropic
        /// thinking_delta, Ollama message.thinking, weak gateways),
        /// reasoning_text, or an array of parts (reasoning_details /
        /// content parts typed thinking|reasoning). Counted for the
        /// monitor and treated as provider life; never assistant text.
        /// Null when the node carries no reasoning.
        /// </summary>
        public static string ExtractReasoningText(JToken node)
        {
            var obj = node as JObject;
            if (obj == null) return null;
            foreach (string field in new[]
                     { "reasoning_content", "reasoning", "thinking_content",
                       "thinking", "reasoning_text", "thought" })
            {
                string text = ReasoningTokenText(obj[field]);
                if (!string.IsNullOrEmpty(text)) return text;
            }
            string details = ReasoningTokenText(obj["reasoning_details"]);
            return string.IsNullOrEmpty(details) ? null : details;
        }

        private static string ReasoningTokenText(JToken token)
        {
            string text = SafeString(token);
            if (text != null) return text;
            var parts = token as JArray;
            if (parts == null) return null;
            var sb = new StringBuilder();
            foreach (var part in parts.OfType<JObject>())
            {
                string partText = SafeString(part["text"]) ??
                                  SafeString(part["thinking"]) ??
                                  SafeString(part["reasoning"]);
                if (partText != null) sb.Append(partText);
            }
            return sb.Length == 0 ? null : sb.ToString();
        }

        /// <summary>
        /// Tool-call arguments as JSON text. The OpenAI shape is a string,
        /// but weak compatible gateways emit the arguments as a JSON
        /// object/array directly; reading only the string form silently
        /// replaced real arguments with "{}" and the tool then ran with
        /// empty input. Null for absent/scalar arguments.
        /// </summary>
        public static string ToolArgumentsJson(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return null;
            string text = SafeString(token);
            if (text != null) return text;
            if (token.Type == JTokenType.Object || token.Type == JTokenType.Array)
                return token.ToString(Formatting.None);
            return null;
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
        /// Mode-aware reduction of a pasted custom-provider URL to its base.
        /// Only the suffixes of the selected dialect are stripped: an
        /// Anthropic base ending in /chat/completions (or an OpenAI base
        /// ending in /messages) is a wrong-mode paste and must surface as a
        /// visible 404, not be silently rerouted to a different API shape.
        /// A bare host gets the dialect's default version segment (Gemini
        /// v1beta, the others v1). Input must already be a validated
        /// absolute http(s) URL (EndpointPolicy); no SSRF checks here.
        /// </summary>
        public static string NormalizeBaseUrlForMode(string absoluteUrl, CustomApiMode mode)
        {
            var uri = new Uri((absoluteUrl ?? "").Trim());
            string value = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
            // A pasted double slash (https://host//v1) 404s on strict
            // servers once /chat/completions is appended; collapse runs
            // of '/' in the path only, never the scheme separator.
            int schemeEnd = value.IndexOf("://", StringComparison.Ordinal);
            if (schemeEnd >= 0)
            {
                int pathAt = value.IndexOf('/', schemeEnd + 3);
                if (pathAt >= 0)
                {
                    var collapsed = new StringBuilder(value.Substring(0, pathAt));
                    bool previousSlash = false;
                    for (int i = pathAt; i < value.Length; i++)
                    {
                        if (value[i] == '/')
                        {
                            if (previousSlash) continue;
                            previousSlash = true;
                        }
                        else previousSlash = false;
                        collapsed.Append(value[i]);
                    }
                    value = collapsed.ToString();
                }
            }
            bool root = uri.AbsolutePath == "/" || uri.AbsolutePath.Length == 0;
            if (mode == CustomApiMode.Gemini)
            {
                // Pasted generate URL (.../v1beta/models/<id>:generateContent)
                // reduces to .../v1beta; ChatEndpoint re-adds /models/<id>.
                foreach (string verb in new[] { ":streamGenerateContent", ":generateContent" })
                {
                    if (value.EndsWith(verb, StringComparison.OrdinalIgnoreCase))
                    {
                        int modelsAt = value.LastIndexOf("/models/", StringComparison.OrdinalIgnoreCase);
                        return modelsAt > 0 ? value.Substring(0, modelsAt)
                                            : value.Substring(0, value.Length - verb.Length);
                    }
                }
                if (value.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
                    return value.Substring(0, value.Length - "/models".Length);
                return root ? value + "/v1beta" : value;
            }
            string chatSuffix = mode == CustomApiMode.Anthropic ? "/messages" : "/chat/completions";
            if (value.EndsWith(chatSuffix, StringComparison.OrdinalIgnoreCase))
                return value.Substring(0, value.Length - chatSuffix.Length);
            if (value.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
                return value.Substring(0, value.Length - "/models".Length);
            return root ? value + "/v1" : value;
        }

        // ---- Header / API-key validation ----------------------------------
        // Keys and extra headers are placed with TryAddWithoutValidation or
        // AuthenticationHeaderValue, so a pasted key carrying CR/LF (or a
        // whole copied header line) would otherwise become header injection
        // against the provider, or a FormatException echoing the key into
        // an error message. Validation never echoes the value back.

        public const int MaxApiKeyChars = 8192;
        public const int MaxHeaderValueChars = 8192;

        /// <summary>Trims a pasted API key and rejects control/space/non-ASCII
        /// characters. Empty input is valid (keyless providers): cleaned=null.</summary>
        public static bool TryCleanApiKey(string raw, out string cleaned)
        {
            cleaned = null;
            if (string.IsNullOrWhiteSpace(raw)) return true;
            string value = raw.Trim();
            if (value.Length > MaxApiKeyChars) return false;
            foreach (char c in value)
                if (c <= ' ' || c >= 0x7f) return false;
            cleaned = value;
            return true;
        }

        /// <summary>RFC 7230 token check for a header name, plus a blocklist of
        /// headers OMNIX owns (auth, host, framing): an extra header must
        /// never duplicate or override the credential/framing headers.</summary>
        public static bool IsValidExtraHeaderName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 128) return false;
            foreach (char c in name)
            {
                bool token = char.IsLetterOrDigit(c) ||
                    "!#$%&'*+-.^_`|~".IndexOf(c) >= 0;
                if (!token) return false;
            }
            switch (name.ToLowerInvariant())
            {
                case "authorization":
                case "x-api-key":
                case "x-goog-api-key":
                case "anthropic-version":
                case "host":
                case "content-length":
                case "content-type":
                case "connection":
                case "transfer-encoding":
                case "cookie":
                // Proxy/framing headers: an extra header must never
                // impersonate proxy credentials, spoof the forwarded
                // chain a gateway rate-limits by, or fight the handler's
                // own decompression/framing.
                case "proxy-authorization":
                case "proxy-connection":
                case "forwarded":
                case "x-forwarded-for":
                case "x-forwarded-host":
                case "x-forwarded-proto":
                case "x-forwarded-port":
                case "via":
                case "expect":
                case "te":
                case "trailer":
                case "upgrade":
                case "accept-encoding":
                    return false;
                default:
                    return true;
            }
        }

        /// <summary>Header value with no CR/LF/control characters (tab and
        /// visible ASCII only), bounded. Null/empty is invalid here; callers
        /// that allow an absent value check that first.</summary>
        public static bool IsValidHeaderValue(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > MaxHeaderValueChars)
                return false;
            foreach (char c in value)
                if ((c < ' ' && c != '\t') || c >= 0x7f) return false;
            return true;
        }

        // ---- Transport-error redaction ------------------------------------
        /// <summary>
        /// Redacted technical details for a transport failure. Exception
        /// messages from the HTTP stack can embed the request URL, proxy
        /// details or a malformed header value (the API key), so only the
        /// exception type name — label-sanitized — is ever surfaced/logged.
        /// </summary>
        public static string TransportErrorDetails(string providerName, string exceptionTypeName)
        {
            return "Provider=" + SafeLabel(providerName, "UnknownProvider") +
                   "; category=transport_failure; exception=" +
                   SafeLabel(exceptionTypeName, "Exception") +
                   "; provider_response_body=REDACTED";
        }

        private static string SafeLabel(string value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value)) return fallback;
            var sb = new StringBuilder();
            foreach (char c in value.Trim())
            {
                if (sb.Length >= 80) break;
                if (char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_' || c == '.')
                    sb.Append(c);
            }
            return sb.Length == 0 ? fallback : sb.ToString();
        }

        // ---- Native-tool fallback narrowing -------------------------------
        /// <summary>
        /// True when a 400/422 body actually blames the native tool/function
        /// declarations. Any other 400/422 (bad model, context too long,
        /// invalid image, unknown sampling parameter) must NOT trigger the
        /// text-protocol resend: it would burn a second counted attempt and
        /// mask the real error behind a duplicate failure.
        /// </summary>
        public static bool LooksLikeNativeToolRejection(int statusCode, string body)
        {
            if (statusCode != 400 && statusCode != 422) return false;
            if (string.IsNullOrEmpty(body)) return false;
            string text = body.Length > 16384 ? body.Substring(0, 16384) : body;
            string[] signatures =
            {
                "tool_choice", "parallel_tool_calls", "tool_use", "tool_call",
                "functiondeclarations", "function_declarations",
                "function calling", "function_call", "input_schema",
                "additionalproperties", "additional_properties", "anyof",
                "tools are not supported", "tools not supported",
                "tool calling", "does not support tools",
                "unsupported parameter: tools", "unknown parameter: tools",
                "unknown field: tools", "invalid tools", "'tools'",
                 "\"tools\"", "tools parameter", "tools field",
                "tool parameters", "function parameters",
                "tool name", "invalid function", "function name"
                // Deliberately absent: bare "parameters", "invoke" and
                // "tools." -- a context-length or sampling 400 mentioning
                // "invalid parameters" is not a tool-schema rejection and
                // must not burn a counted text-protocol resend.
            };
            foreach (string signature in signatures)
                if (text.IndexOf(signature, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            // Schema-shape complaints tied to a function/tool context.
            bool schema = text.IndexOf("schema", StringComparison.OrdinalIgnoreCase) >= 0;
            bool toolContext = text.IndexOf("tool", StringComparison.OrdinalIgnoreCase) >= 0 ||
                               text.IndexOf("function", StringComparison.OrdinalIgnoreCase) >= 0;
            return schema && toolContext;
        }

        /// <summary>True when a 400/422 body says the output-cap
        /// parameter name is wrong for this model (newer OpenAI models
        /// reject max_tokens and require max_completion_tokens). The
        /// client resends once with the other name; the selected model
        /// and every other parameter stay identical.</summary>
        public static bool LooksLikeMaxTokensRejection(int statusCode, string body)
        {
            if (statusCode != 400 && statusCode != 422) return false;
            if (string.IsNullOrEmpty(body)) return false;
            string text = body.Length > 16384 ? body.Substring(0, 16384) : body;
            return text.IndexOf("max_completion_tokens",
                       StringComparison.OrdinalIgnoreCase) >= 0 &&
                   text.IndexOf("max_tokens",
                       StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Fallback gate over redacted technical details: only the
        /// mapper's native_tools_unsupported category (400/422 with a tool
        /// signature in the body) earns the text-protocol resend.</summary>
        public static bool IsNativeToolRejectionDetails(string technicalDetails)
        {
            if (string.IsNullOrEmpty(technicalDetails)) return false;
            if (ProviderCategory(technicalDetails) != "native_tools_unsupported")
                return false;
            return technicalDetails.IndexOf("HTTP=400", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   technicalDetails.IndexOf("HTTP=422", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>True for a history/user turn carrying nothing sendable:
        /// Anthropic and Gemini reject empty text parts, so such turns are
        /// dropped instead of emitted as {"text":""}.</summary>
        public static bool IsEmptyTurn(string text, bool hasImages)
        {
            return !hasImages && string.IsNullOrWhiteSpace(text);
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

        /// <summary>Model ids from a provider catalog. Standard shape is
        /// OpenAI/Anthropic {data:[{id}]}, but weak compatible servers also
        /// emit {models:[...]} / {result:[...]}, bare string entries, or
        /// {name} instead of {id}; all are read, trimmed and deduped so
        /// Load Models does not silently return an empty list.</summary>
        public static List<string> ParseDataModels(JObject root)
        {
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (root == null) return list;
            foreach (string key in new[] { "data", "models", "result" })
            {
                var array = root[key] as JArray;
                if (array == null) continue;
                foreach (JToken entry in array)
                {
                    if (list.Count >= MaxModelIds) return list;
                    string id = SafeString(entry);
                    var obj = entry as JObject;
                    if (id == null && obj != null)
                        id = FirstNonBlank(SafeString(obj["id"]),
                            SafeString(obj["name"]));
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    id = id.Trim();
                    if (id.Length <= MaxModelIdChars && seen.Add(id))
                        list.Add(id);
                }
                if (list.Count > 0) return list;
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
            if (ProviderCategory(technicalDetails) != "rate_limit_or_quota")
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


        /// <summary>
        /// Server-directed retry delay from redacted details, for both
        /// rate_limit_or_quota (429) and provider_unavailable (500/502/
        /// 503/504/529 with Retry-After). Returns milliseconds to wait,
        /// 0 when the provider sent no Retry-After (caller backoff), or
        /// -1 for "do not retry": a Retry-After beyond 30s is an explicit
        /// instruction not to come back yet, and hammering it after a
        /// fixed 750ms only burns counted free-tier attempts.
        /// </summary>
        public static int ServerRetryDelayMs(string technicalDetails)
        {
            string category = ProviderCategory(technicalDetails);
            if (category != "rate_limit_or_quota" &&
                category != "provider_unavailable")
                return 0;
            int seconds = RetryAfterSecondsFromDetails(technicalDetails);
            if (seconds < 0) return 0;
            if (seconds > 30) return -1;
            return Math.Max(250, seconds * 1000);
        }

        /// <summary>Value of "category=..." in redacted technical details, or "".
        /// Categories are OMNIX's own routing vocabulary (HttpStatusMapper /
        /// adapters); provider bodies never reach this string.</summary>
        public static string ProviderCategory(string technicalDetails)
        {
            if (string.IsNullOrEmpty(technicalDetails)) return "";
            const string marker = "category=";
            int at = technicalDetails.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return "";
            int start = at + marker.Length;
            int end = start;
            while (end < technicalDetails.Length &&
                   (char.IsLetterOrDigit(technicalDetails[end]) || technicalDetails[end] == '_'))
                end++;
            return end == start ? "" : technicalDetails.Substring(start, end - start).ToLowerInvariant();
        }

        /// <summary>Provider-sent Retry-After seconds from redacted details, or -1.</summary>
        public static int RetryAfterSecondsFromDetails(string technicalDetails)
        {
            if (string.IsNullOrEmpty(technicalDetails)) return -1;
            const string marker = "retry_after_seconds=";
            int at = technicalDetails.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return -1;
            int start = at + marker.Length;
            int end = start;
            while (end < technicalDetails.Length && char.IsDigit(technicalDetails[end])) end++;
            int seconds;
            if (end == start || !int.TryParse(technicalDetails.Substring(start, end - start), out seconds))
                return -1;
            return seconds;
        }

        /// <summary>
        /// Immediate circuit-breaker cooldown (seconds) for failures that will
        /// not heal inside one request, or 0 for "count toward the normal
        /// threshold instead". A 402 (empty credit) and a long-Retry-After
        /// 429 (daily free quota; OpenRouter counts failed attempts) must
        /// stop the NEXT send immediately, per model, instead of burning
        /// another counted attempt to reach a generic failure threshold.
        /// Cooldowns are capped at one hour: after that a single probe is
        /// cheaper than locking a topped-up / refilled account out all day,
        /// and switching model/provider is never blocked by this state.
        /// </summary>
        public static int ImmediateCooldownSeconds(string technicalDetails)
        {
            string category = ProviderCategory(technicalDetails);
            if (category == "payment_required") return 300;
            if (category == "rate_limit_or_quota")
            {
                int retryAfter = RetryAfterSecondsFromDetails(technicalDetails);
                // Short refill (<=30s) is RetryPolicy's one-retry case, not
                // a circuit event. Anything longer is quota, not refill.
                if (retryAfter > 30) return Math.Min(retryAfter, 3600);
            }
            return 0;
        }

        // ---- Embedded (HTTP 200 / mid-stream) errors -------------------------
        // Several gateways (OpenRouter/Kilo-style routers, Anthropic and
        // Gemini streaming) report failure inside a 200 body or an SSE
        // error chunk instead of the HTTP status line: {"error":{"code":429}}
        // or {"type":"error","error":{"type":"overloaded_error"}}. Without
        // extracting that status, a 402/429 collapses into a generic
        // empty_response: wrong user message, no immediate circuit cooldown,
        // no rate-limit retry decision. Only the numeric code / known type
        // vocabulary is read; the provider message is never copied out.

        /// <summary>HTTP status embedded in a provider error object, or null
        /// when the body carries no recognizable error status.</summary>
        public static int? EmbeddedErrorStatus(JObject root)
        {
            if (root == null) return null;
            int? status = ErrorObjectStatus(root["error"] as JObject);
            if (status.HasValue) return status;
            // OpenRouter mid-stream: choices[0].error alongside finish_reason.
            return ErrorObjectStatus(root.SelectToken("choices[0].error") as JObject);
        }

        /// <summary>True when the body carries an error object/string at
        /// all, even one whose code/type OMNIX does not recognize. Such a
        /// body is a provider failure, never an empty catalog/response:
        /// callers use this to fail with an embedded-error category
        /// instead of collapsing into empty_response / no models.</summary>
        public static bool HasEmbeddedError(JObject root)
        {
            if (root == null) return false;
            return IsErrorToken(root["error"]) ||
                   IsErrorToken(root.SelectToken("choices[0].error"));
        }

        private static bool IsErrorToken(JToken error)
        {
            if (error == null || error.Type == JTokenType.Null) return false;
            if (error.Type == JTokenType.String)
                return !string.IsNullOrWhiteSpace((string)error);
            var obj = error as JObject;
            if (obj != null) return obj.Count > 0;
            var array = error as JArray;
            if (array != null) return array.Count > 0;
            // A bare number/bool error field is still an error field.
            return true;
        }

        private static int? ErrorObjectStatus(JObject error)
        {
            if (error == null) return null;
            int? code = StatusValue(error["code"]) ?? StatusValue(error["status_code"]) ??
                        StatusValue(error["http_status"]);
            if (code.HasValue) return code;
            string status = SafeString(error["status"]);
            int? byStatus = StatusValue(error["status"]) ?? TypeStatus(status);
            if (byStatus.HasValue) return byStatus;
            return TypeStatus(SafeString(error["type"])) ??
                   TypeStatus(SafeString(error["code"]));
        }

        private static int? StatusValue(JToken token)
        {
            int? value = SafeInt(token);
            if (!value.HasValue)
            {
                string text = SafeString(token);
                int parsed;
                if (text != null && int.TryParse(text.Trim(), out parsed)) value = parsed;
            }
            return value.HasValue && value.Value >= 400 && value.Value <= 599
                ? value : (int?)null;
        }

        private static int? TypeStatus(string type)
        {
            if (string.IsNullOrWhiteSpace(type)) return null;
            switch (type.Trim().ToLowerInvariant())
            {
                case "rate_limit_error":
                case "rate_limit":
                case "rate_limit_exceeded":
                case "rate_limited":
                case "too_many_requests":
                case "resource_exhausted":
                case "insufficient_quota":
                case "quota_exceeded":
                case "quota_exhausted":
                    return 429;
                case "payment_required":
                case "insufficient_credits":
                case "insufficient_credit":
                case "insufficient_balance":
                case "credit_balance_too_low":
                case "billing_hard_limit_reached":
                case "out_of_credits":
                    return 402;
                case "overloaded_error":
                case "overloaded":
                case "model_overloaded":
                case "service_unavailable":
                case "service_unavailable_error":
                case "unavailable":
                    return 503;
                case "api_error":
                case "internal":
                case "internal_error":
                case "server_error":
                case "api_connection_error":
                    return 500;
                case "timeout_error":
                case "request_timeout":
                case "gateway_timeout":
                    return 504;
                case "billing_error":
                case "insufficient_funds":
                    return 402;
                case "authentication_error":
                case "invalid_api_key":
                case "unauthenticated":
                    return 401;
                case "permission_error":
                case "permission_denied":
                    return 403;
                case "not_found_error":
                case "not_found":
                case "model_not_found":
                    return 404;
                case "request_too_large":
                    return 413;
                case "deadline_exceeded":
                    return 504;
                // Deterministic prompt rejection, not an outage: must
                // not open the availability circuit as stream_error.
                case "content_policy_violation":
                case "content_filter":
                case "moderation_blocked":
                case "invalid_request_error":
                case "invalid_request":
                case "invalid_argument":
                case "failed_precondition":
                // Context overflow is a request-shape failure here, not 413.
                case "context_length_exceeded":
                case "max_context_length_exceeded":
                    return 400;
                default:
                    return null;
            }
        }

        /// <summary>Retry-After seconds embedded in a provider error object
        /// (retry_after_seconds / retry_after / retryAfterSeconds), capped
        /// at one hour; null when absent or not a plain number.</summary>
        public static int? EmbeddedRetryAfterSeconds(JObject root)
        {
            if (root == null) return null;
            return RetryAfterValue(root["error"] as JObject) ??
                   RetryAfterValue(root.SelectToken("choices[0].error") as JObject) ??
                   RetryAfterValue(root) ??
                   RetryDelayDetail(root["error"] as JObject);
        }

        // Google/Gemini 429 shape: error.details[] carries a RetryInfo
        // entry {"@type":".../RetryInfo","retryDelay":"30s"} instead of
        // a Retry-After header or numeric field. Without reading it, a
        // short Gemini refill looked like an unbounded quota failure.
        private static int? RetryDelayDetail(JObject error)
        {
            var details = error == null ? null : error["details"] as JArray;
            if (details == null) return null;
            foreach (var entry in details.OfType<JObject>().Take(16))
            {
                int? seconds = ParseRetryDelay(SafeString(entry["retryDelay"]));
                if (seconds.HasValue) return seconds;
            }
            return null;
        }

        /// <summary>Protobuf duration ("30s", "1.5s") as whole seconds
        /// (ceiling, capped at one hour), or null.</summary>
        public static int? ParseRetryDelay(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            string text = value.Trim();
            if (!text.EndsWith("s", StringComparison.OrdinalIgnoreCase))
                return null;
            double seconds;
            if (!double.TryParse(text.Substring(0, text.Length - 1),
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out seconds) ||
                double.IsNaN(seconds) || double.IsInfinity(seconds) ||
                seconds < 0)
                return null;
            return (int)Math.Ceiling(Math.Min(seconds, 3600));
        }

        private static int? RetryAfterValue(JObject obj)
        {
            if (obj == null) return null;
            foreach (string key in new[] { "retry_after_seconds", "retry_after", "retryAfterSeconds", "retryAfter", "retry-after", "retry_after_ms", "retryAfterMs" })
            {
                JToken token = obj[key];
                double seconds;
                if (token != null && (token.Type == JTokenType.Integer ||
                                      token.Type == JTokenType.Float))
                {
                    try { seconds = (double)token; }
                    catch { continue; }
                }
                else if (!double.TryParse(SafeString(token),
                             System.Globalization.NumberStyles.Float,
                             System.Globalization.CultureInfo.InvariantCulture,
                             out seconds))
                    continue;
                if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
                    continue;
                if (key.EndsWith("_ms", StringComparison.OrdinalIgnoreCase) ||
                    key.EndsWith("Ms", StringComparison.Ordinal))
                    seconds = seconds / 1000.0;
                if (seconds > 3600) seconds = 3600;
                return (int)Math.Ceiling(seconds);
            }
            return null;
        }

        /// <summary>Retry-After seconds from a raw error body that may be
        /// truncated JSON (header absent). Scans only for the exact numeric
        /// keys; the body itself is never returned or logged.</summary>
        public static int? BodyRetryAfterSeconds(string body)
        {
            if (string.IsNullOrEmpty(body)) return null;
            string text = body.Length > 16384 ? body.Substring(0, 16384) : body;
            foreach (string key in new[] { "\"retry_after_seconds\"", "\"retry_after\"", "\"retryAfterSeconds\"", "\"retryAfter\"", "\"retry-after\"" })
            {
                // Every occurrence: the first mention may sit inside a
                // message string or carry a non-numeric value while the
                // real field follows it.
                int searchFrom = 0;
                while (searchFrom < text.Length)
                {
                    int at = text.IndexOf(key, searchFrom, StringComparison.OrdinalIgnoreCase);
                    if (at < 0) break;
                    searchFrom = at + key.Length;
                    int i = at + key.Length;
                    while (i < text.Length && (text[i] == ' ' || text[i] == '\t')) i++;
                    if (i >= text.Length || text[i] != ':') continue;
                    i++;
                    while (i < text.Length && (text[i] == ' ' || text[i] == '\t' || text[i] == '"')) i++;
                    int start = i;
                    // Exponent form is valid JSON (1e2 == 100s): stopping
                    // at 'e' read it as 1s and retried against the quota
                    // instruction. The sign is only consumed right after
                    // the exponent marker so trailing text stays out.
                    while (i < text.Length && (char.IsDigit(text[i]) ||
                           text[i] == '.' || text[i] == 'e' || text[i] == 'E' ||
                           ((text[i] == '+' || text[i] == '-') && i > start &&
                            (text[i - 1] == 'e' || text[i - 1] == 'E')))) i++;
                    double seconds;
                    if (i > start && double.TryParse(text.Substring(start, i - start),
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out seconds) &&
                        seconds >= 0)
                        return (int)Math.Ceiling(Math.Min(seconds, 3600));
                }
            }
            // Gemini RetryInfo in a (possibly truncated) HTTP error body:
            // "retryDelay": "30s".
            int delayAt = text.IndexOf("\"retryDelay\"",
                StringComparison.OrdinalIgnoreCase);
            if (delayAt >= 0)
            {
                int i = delayAt + "\"retryDelay\"".Length;
                while (i < text.Length && (text[i] == ' ' || text[i] == '\t' ||
                       text[i] == ':' || text[i] == '"')) i++;
                int start = i;
                while (i < text.Length && (char.IsDigit(text[i]) ||
                       text[i] == '.' || text[i] == 's' || text[i] == 'S')) i++;
                if (i > start)
                    return ParseRetryDelay(text.Substring(start, i - start));
            }
            return null;
        }

        // ---- Finish reasons -------------------------------------------------
        // Every dialect names why generation stopped, and the reason changes
        // what the gateway may claim: "length" means the text/tool args are
        // truncated, "content_filter"/SAFETY/refusal means the model did not
        // answer, "error" (OpenRouter) means the upstream failed mid-stream.
        // Normalizing here keeps that policy in one tested place instead of
        // each adapter silently treating any terminal marker as success.
        public const string FinishStop = "stop";
        public const string FinishToolCalls = "tool_calls";
        public const string FinishLength = "length";
        public const string FinishContentFilter = "content_filter";
        public const string FinishError = "error";
        /// <summary>Clean EOF with content but no terminal marker (accepted
        /// text-only; see ShouldAcceptEofWithoutTerminal).</summary>
        public const string FinishEofUnverified = "eof_unverified";
        /// <summary>Anthropic pause_turn: a long-running turn paused and
        /// expects continuation; the partial text is NOT a final answer.</summary>
        public const string FinishPauseTurn = "pause_turn";

        public static string NormalizeFinishReason(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string value = raw.Trim().ToLowerInvariant();
            switch (value)
            {
                case "stop":
                case "end_turn":
                case "stop_sequence":
                case "complete":
                case "completed":
                case "eos":
                    return FinishStop;
                case "tool_calls":
                case "tool_use":
                case "function_call":
                    return FinishToolCalls;
                case "length":
                case "max_tokens":
                case "max_output_tokens":
                case "model_context_window_exceeded":
                    return FinishLength;
                case "content_filter":
                case "safety":
                case "recitation":
                case "blocklist":
                case "prohibited_content":
                case "spii":
                case "refusal":
                case "image_safety":
                case "error_toxic":
                // Remaining Gemini FinishReason block values: an empty
                // blocked reply must read as content_filter, not
                // empty_response (which opens the availability circuit).
                case "language":
                case "image_prohibited_content":
                case "image_other":
                case "no_image":
                    return FinishContentFilter;
                case "pause_turn":
                    return FinishPauseTurn;
                case "error":
                // Gemini tool-call failures: text beside them is not a
                // successful final answer.
                case "malformed_function_call":
                case "unexpected_tool_call":
                case "too_many_tool_calls":
                    return FinishError;
                default:
                    // Unknown reasons stay visible (bounded, label-safe) for
                    // diagnostics instead of being folded into "stop".
                    var chars = new List<char>();
                    foreach (char c in value)
                    {
                        if (chars.Count >= 40) break;
                        if (char.IsLetterOrDigit(c) || c == '_' || c == '-') chars.Add(c);
                    }
                    return chars.Count == 0 ? null : new string(chars.ToArray());
            }
        }

        /// <summary>Finish reason carried by one chunk/body in any dialect:
        /// OpenAI finish_reason, Anthropic stop_reason (message_delta or
        /// whole body), Gemini finishReason, Ollama done_reason.</summary>
        // First non-blank of several dialect spellings: a gateway that
        // sends finish_reason:"" beside delta.finish_reason:"stop" must
        // not shadow the real value (?? only skips null).
        internal static string FirstNonBlank(params string[] values)
        {
            if (values != null)
                foreach (string value in values)
                    if (!string.IsNullOrWhiteSpace(value)) return value;
            return null;
        }

        public static string ExtractFinishReason(JObject chunk)
        {
            if (chunk == null) return null;
            string raw = FirstNonBlank(
                SafeString(chunk.SelectToken("choices[0].finish_reason")),
                SafeString(chunk.SelectToken("choices[0].delta.finish_reason")),
                SafeString(chunk.SelectToken("choices[0].message.finish_reason")),
                SafeString(chunk.SelectToken("delta.stop_reason")),
                SafeString(chunk["stop_reason"]),
                SafeString(chunk.SelectToken("candidates[0].finishReason")),
                SafeString(chunk["done_reason"]));
            return NormalizeFinishReason(raw);
        }

        /// <summary>
        /// Strict-terminal-marker risk control. Some OpenAI-compatible
        /// gateways close a clean stream without [DONE]/finish_reason;
        /// discarding a complete-looking plain-text answer (and retrying,
        /// burning counted free-tier attempts) is worse than accepting it
        /// flagged eof_unverified. Tool calls are never accepted this way:
        /// truncated tool arguments could execute a half-specified write,
        /// and an unclosed text-protocol tool block is truncation, not text.
        /// </summary>
        public static bool ShouldAcceptEofWithoutTerminal(
            string text, bool hasNativeToolCalls)
        {
            if (hasNativeToolCalls) return false;
            if (string.IsNullOrWhiteSpace(text)) return false;
            if (text.IndexOf("```omnix_tool", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            if (text.IndexOf("<tool_call>", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            if (text.IndexOf("<|tool_call_start|>", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            return true;
        }


        /// <summary>Catalog model id normalized for selection/storage: a
        /// whitespace-padded id (" model-a ") must dedupe and select as the
        /// same model everywhere, not as a distinct broken entry. Null when
        /// empty/over-long.</summary>
        public static string NormalizeModelId(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            string value = id.Trim();
            return value.Length <= MaxModelIdChars ? value : null;
        }

        /// <summary>A 200 text/html body is a proxy/captive-portal/login
        /// page, not a provider answer (HTML error pages also arrive with
        /// error statuses, where the status alone is mapped). Detecting it
        /// by content type gives an honest category instead of a JSON
        /// parse failure or a truncated stream.</summary>
        public static bool IsHtmlContentType(string mediaType)
        {
            return string.Equals((mediaType ?? "").Trim(), "text/html",
                       StringComparison.OrdinalIgnoreCase) ||
                   string.Equals((mediaType ?? "").Trim(), "application/xhtml+xml",
                       StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Category for statuses the mapper does not special-case:
        /// 400 is a rejected request (like 422), and every 5xx is provider
        /// unavailability — including Anthropic 529 overloaded_error
        /// (platform.claude.com/docs/en/api/errors) and Cloudflare 52x
        /// origin errors, which previously fell into provider_http_error
        /// and were never retried.</summary>
        public static string CategoryForHttpStatus(int statusCode)
        {
            if (statusCode == 400 || statusCode == 422) return "request_rejected";
            if (statusCode >= 500 && statusCode <= 599) return "provider_unavailable";
            return "provider_http_error";
        }

        /// <summary>Retry delay for a provider_unavailable failure that
        /// carried Retry-After: -1 = do not retry (provider asked for a
        /// wait over 30s; resending after ~1s is a retry storm against an
        /// overloaded endpoint), 0 = no Retry-After (default backoff),
        /// otherwise the honored delay in ms.</summary>
        public static int UnavailableRetryDelayMs(string technicalDetails)
        {
            if (ProviderCategory(technicalDetails) != "provider_unavailable")
                return 0;
            int seconds = RetryAfterSecondsFromDetails(technicalDetails);
            if (seconds < 0) return 0;
            if (seconds > 30) return -1;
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
                    return persian ? "اعتبار ارائه‌دهنده تمام شده؛ شارژ یا ارائه‌دهنده رایگان دیگری انتخاب کنید."
                                   : "Provider credit is empty; top up or pick another free provider.";
                case 429:
                    return persian ? "سقف استفاده پر شده؛ کمی صبر کنید." : "Rate limit reached; wait a little.";
                case 400:
                case 422:
                    return persian ? "درخواست قبول نشد؛ مدل و حالت اتصال را بررسی کنید."
                                   : "Request rejected; check model and connection mode.";
                default:
                    return statusCode >= 500
                        ? (persian ? "سرور ارائه‌دهنده در دسترس نیست." : "Provider server unavailable.")
                        : (persian ? "خطای اتصال به ارائه‌دهنده." : "Provider connection error.");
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
    /// Separates stream liveness from visible output. Adapters emit an
    /// empty-string delta as a heartbeat for reasoning/tool-only chunks:
    /// that must reset the stall watchdog, but it is NOT partial output —
    /// treating it as such (the old sawDelta flag) vetoed the bounded
    /// retry/fallback after a transient failure even though nothing was
    /// shown, and reported first_token before any token. Thread-safe:
    /// deltas arrive on the provider task, the watchdog polls elsewhere.
    /// </summary>
    public sealed class StreamProgress
    {
        private int _sawChunk;
        private int _sawVisible;
        private long _lastChunkTicks;

        public StreamProgress()
        {
            _lastChunkTicks = DateTime.UtcNow.Ticks;
        }

        /// <summary>Records one delta; returns true only for the first
        /// visible (non-empty) delta.</summary>
        public bool Observe(string part)
        {
            System.Threading.Interlocked.Exchange(ref _lastChunkTicks,
                DateTime.UtcNow.Ticks);
            System.Threading.Interlocked.Exchange(ref _sawChunk, 1);
            if (string.IsNullOrEmpty(part)) return false;
            return System.Threading.Interlocked.Exchange(ref _sawVisible, 1) == 0;
        }

        public bool SawChunk
        {
            get { return System.Threading.Volatile.Read(ref _sawChunk) != 0; }
        }

        public bool SawVisible
        {
            get { return System.Threading.Volatile.Read(ref _sawVisible) != 0; }
        }

        /// <summary>Retry/fallback is safe until visible output exists.</summary>
        public bool AllowRetry { get { return !SawVisible; } }

        public long LastChunkTicks
        {
            get { return System.Threading.Interlocked.Read(ref _lastChunkTicks); }
        }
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
        /// <summary>HTTP status embedded in the error chunk (402/429/...),
        /// when the gateway sent one inside the stream instead of the
        /// status line. Null for plain-text/malformed errors.</summary>
        public int? LastErrorStatus { get; private set; }
        public int? LastRetryAfterSeconds { get; private set; }
        /// <summary>Normalized finish reason (ProviderProtocol.Finish*), or
        /// null when the provider never sent one ([DONE]-only streams).
        /// Captured from non-terminal chunks too: Anthropic sends
        /// stop_reason on message_delta before message_stop.</summary>
        public string FinishReason { get; private set; }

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
            if (string.Equals(data.Trim(), "[DONE]", StringComparison.OrdinalIgnoreCase))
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
                LastErrorStatus = ProviderProtocol.EmbeddedErrorStatus(chunk);
                LastRetryAfterSeconds = ProviderProtocol.EmbeddedRetryAfterSeconds(chunk);
                return ProviderStreamEvent.Error;
            }
            string finishReason = ProviderProtocol.ExtractFinishReason(chunk);
            if (finishReason != null) FinishReason = finishReason;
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
            // Top-level or choices[0] error, same definition as the
            // whole-body path: an empty {} / "" error beside real
            // content is not a failure, a choices-level error is.
            if (ProviderProtocol.HasEmbeddedError(chunk)) return true;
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
            if (!string.IsNullOrEmpty(ProviderProtocol.SafeString(
                    chunk.SelectToken("content_block.text")))) return true;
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
            // OpenAI-compatible, including weak gateways that nest
            // finish_reason inside delta/message.
            string finish = ProviderProtocol.FirstNonBlank(
                ProviderProtocol.SafeString(chunk.SelectToken("choices[0].finish_reason")),
                ProviderProtocol.SafeString(chunk.SelectToken("choices[0].delta.finish_reason")),
                ProviderProtocol.SafeString(chunk.SelectToken("choices[0].message.finish_reason")));
            if (!string.IsNullOrWhiteSpace(finish))
                return true;
            string geminiFinish = ProviderProtocol.SafeString(chunk.SelectToken("candidates[0].finishReason"));
            return !string.IsNullOrWhiteSpace(geminiFinish); // Gemini
        }

        /// <summary>Clean bilingual verdict for a stream that ended early.</summary>
        public string IncompleteText(bool persian)
        {
            return persian
                ? "پاسخ ارائه‌دهنده نیمه‌کاره قطع شد؛ دوباره تلاش کنید."
                : "Provider response was cut off mid-stream; please retry.";
        }
    }
}
