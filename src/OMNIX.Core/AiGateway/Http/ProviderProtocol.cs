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
                "\"tools\"", "tools."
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

        /// <summary>
        /// True when suggesting a different provider/model can plausibly
        /// help. Deterministic request errors (400/409/413/422 shapes) are
        /// excluded: the same request would fail the same way elsewhere,
        /// and a failover prompt there only teaches the user to ignore it.
        /// </summary>
        public static bool FailoverCanHelp(string technicalDetails)
        {
            switch (ProviderCategory(technicalDetails))
            {
                case "request_rejected":
                case "native_tools_unsupported":
                case "request_too_large":
                case "provider_conflict":
                case "data_policy_no_eligible_endpoint":
                    return false;
                default:
                    return true;
            }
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
                case "model_overloaded":
                case "service_unavailable":
                case "unavailable":
                    return 503;
                case "api_error":
                case "internal":
                case "internal_error":
                    return 500;
                case "authentication_error":
                case "invalid_api_key":
                case "unauthenticated":
                    return 401;
                case "permission_error":
                case "permission_denied":
                    return 403;
                case "not_found_error":
                case "not_found":
                    return 404;
                case "request_too_large":
                    return 413;
                case "deadline_exceeded":
                    return 504;
                case "invalid_request_error":
                case "invalid_argument":
                case "failed_precondition":
                // Context overflow is a request-shape failure here, not
                // 413: another provider/model may have a larger window,
                // so failover must stay offerable.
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
                   RetryAfterValue(root);
        }

        private static int? RetryAfterValue(JObject obj)
        {
            if (obj == null) return null;
            foreach (string key in new[] { "retry_after_seconds", "retry_after", "retryAfterSeconds", "retryAfter", "retry-after" })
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
                int at = text.IndexOf(key, StringComparison.OrdinalIgnoreCase);
                if (at < 0) continue;
                int i = at + key.Length;
                while (i < text.Length && (text[i] == ' ' || text[i] == '\t')) i++;
                if (i >= text.Length || text[i] != ':') continue;
                i++;
                while (i < text.Length && (text[i] == ' ' || text[i] == '\t' || text[i] == '"')) i++;
                int start = i;
                while (i < text.Length && (char.IsDigit(text[i]) || text[i] == '.')) i++;
                double seconds;
                if (i > start && double.TryParse(text.Substring(start, i - start),
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out seconds) &&
                    seconds >= 0)
                    return (int)Math.Ceiling(Math.Min(seconds, 3600));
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

        public static string NormalizeFinishReason(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string value = raw.Trim().ToLowerInvariant();
            switch (value)
            {
                case "stop":
                case "end_turn":
                case "stop_sequence":
                case "pause_turn":
                    return FinishStop;
                case "tool_calls":
                case "tool_use":
                case "function_call":
                    return FinishToolCalls;
                case "length":
                case "max_tokens":
                case "max_output_tokens":
                    return FinishLength;
                case "content_filter":
                case "safety":
                case "recitation":
                case "blocklist":
                case "prohibited_content":
                case "spii":
                case "refusal":
                case "image_safety":
                    return FinishContentFilter;
                case "error":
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
        public static string ExtractFinishReason(JObject chunk)
        {
            if (chunk == null) return null;
            string raw = SafeString(chunk.SelectToken("choices[0].finish_reason"))
                ?? SafeString(chunk.SelectToken("delta.stop_reason"))
                ?? SafeString(chunk["stop_reason"])
                ?? SafeString(chunk.SelectToken("candidates[0].finishReason"))
                ?? SafeString(chunk["done_reason"]);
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
