using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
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
        /// <summary>Sentinel arguments for a native call whose args were
        /// present but not a JSON object (scalar/array/non-JSON string):
        /// the gateway routes it to protocol repair, never executes the
        /// tool argument-less as if args were {}.</summary>
        public const string MalformedNativeToolArguments =
            "__MALFORMED_NATIVE_TOOL_ARGUMENTS__";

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
            // BOM may follow leading whitespace from a proxy.
            json = json.TrimStart();
            if (json.Length > 0 && json[0] == '\uFEFF')
                json = json.Substring(1);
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
            // BOM may follow leading whitespace from a proxy.
            json = json.TrimStart();
            if (json.Length > 0 && json[0] == '\uFEFF')
                json = json.Substring(1);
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
            if (token != null && token.Type == JTokenType.String)
            {
                // Weak gateways quote numbers ("index":"1",
                // "prompt_tokens":"100"); rejecting them merged
                // parallel tool calls and zeroed usage.
                int parsed;
                string text = ((string)token ?? "").Trim();
                return int.TryParse(text,
                    System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out parsed) ? (int?)parsed : null;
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
            promptTokens = FirstUsageCount(
                SafeTokenCount(root.SelectToken("usage.prompt_tokens")),
                // Anthropic input_tokens EXCLUDES cache read/creation
                // tokens; omitting them undercounted every cached
                // prompt in diagnostics/budget math.
                SumTokenCounts(
                    SafeTokenCount(root.SelectToken("usage.input_tokens")),
                    SafeTokenCount(root.SelectToken("usage.cache_read_input_tokens")),
                    SafeTokenCount(root.SelectToken("usage.cache_creation_input_tokens"))),
                SumTokenCounts(
                    SafeTokenCount(root.SelectToken("message.usage.input_tokens")),
                    SafeTokenCount(root.SelectToken("message.usage.cache_read_input_tokens")),
                    SafeTokenCount(root.SelectToken("message.usage.cache_creation_input_tokens"))),
                // Gemini toolUsePromptTokenCount is prompt-side and
                // likewise outside promptTokenCount.
                SumTokenCounts(
                    SafeTokenCount(root.SelectToken("usageMetadata.promptTokenCount")),
                    SafeTokenCount(root.SelectToken("usageMetadata.toolUsePromptTokenCount"))),
                SafeTokenCount(root["prompt_eval_count"]));
            completionTokens = FirstUsageCount(
                SafeTokenCount(root.SelectToken("usage.completion_tokens")),
                SafeTokenCount(root.SelectToken("usage.output_tokens")),
                SafeTokenCount(root.SelectToken("message.usage.output_tokens")),
                // Gemini candidatesTokenCount excludes thinking tokens;
                // total output is candidates + thoughts.
                SumTokenCounts(
                    SafeTokenCount(root.SelectToken("usageMetadata.candidatesTokenCount")),
                    SafeTokenCount(root.SelectToken("usageMetadata.thoughtsTokenCount"))),
                SafeTokenCount(root["eval_count"]));
        }

        // First positive count wins: a zero placeholder in one
        // dialect ("prompt_tokens":0 beside a real Anthropic
        // input_tokens) must not shadow the real count; a genuine
        // lone zero is still reported as zero, not absent.
        private static int? FirstUsageCount(params int?[] counts)
        {
            int? firstPresent = null;
            foreach (int? count in counts)
            {
                if (!count.HasValue) continue;
                if (count.Value > 0) return count;
                if (!firstPresent.HasValue) firstPresent = count;
            }
            return firstPresent;
        }

        // Sum of present token counts, null when none present (a lone
        // cache/thought count without its base is still real usage).
        private static int? SumTokenCounts(params int?[] counts)
        {
            long total = 0;
            bool any = false;
            foreach (int? count in counts)
                if (count.HasValue) { total += count.Value; any = true; }
            if (!any) return null;
            return total > int.MaxValue ? int.MaxValue : (int)total;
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
            // Weak gateways emit content as an array of bare
            // strings (["hello ", "world"]); ignoring them lost
            // the whole answer. But a bare string beside typed
            // parts is junk/metadata, not assistant text.
            bool hasTypedParts = false;
            foreach (JToken entry in parts)
                if (entry is JObject) { hasTypedParts = true; break; }
            var sb = new StringBuilder();
            foreach (JToken entry in parts)
            {
                string bare = SafeString(entry);
                if (bare != null)
                {
                    if (!hasTypedParts) sb.Append(bare);
                    continue;
                }
                var part = entry as JObject;
                if (part == null) continue;
                // Reasoning/thinking parts also carry a "text" field on some
                // gateways; only genuine text parts are assistant output.
                string partType = SafeString(part["type"]);
                if (partType != null &&
                    !string.Equals(partType, "text", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(partType, "output_text", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(partType, "refusal", StringComparison.OrdinalIgnoreCase))
                    continue;
                string partText = SafeString(part["text"]) ??
                    // Refusal parts carry the text under "refusal";
                    // dropping it collapsed the answer to empty.
                    (string.Equals(partType, "refusal",
                        StringComparison.OrdinalIgnoreCase)
                        ? SafeString(part["refusal"]) : null) ??
                    // Weak gateways put text-part text under
                    // "content" instead of "text".
                    SafeString(part["content"]);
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
            // Object form: {"reasoning":{"text":"..."}}.
            var single = token as JObject;
            if (single != null)
                return SafeString(single["text"]) ??
                       SafeString(single["thinking"]) ??
                       SafeString(single["reasoning"]) ??
                       SafeString(single["summary"]) ??
                       SafeString(single["content"]);
            var parts = token as JArray;
            if (parts == null) return null;
            var sb = new StringBuilder();
            foreach (var part in parts)
            {
                // Bare-string parts, like content arrays.
                string bare = SafeString(part);
                if (bare != null) { sb.Append(bare); continue; }
                var partObj = part as JObject;
                if (partObj == null) continue;
                var part2 = partObj;
                string partText = SafeString(part2["text"]) ??
                                  SafeString(part2["thinking"]) ??
                                  SafeString(part2["reasoning"]) ??
                                  // OpenRouter reasoning.summary parts.
                                  SafeString(part2["summary"]);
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

        /// <summary>Native tool arguments normalized to a JSON OBJECT
        /// string, or the malformed sentinel. Absent/null/empty means
        /// no arguments ("{}"); an object passes through; a string must
        /// itself contain a JSON object (weak Gemini/Ollama gateways
        /// stringify args). A present scalar/array/non-JSON string is
        /// malformed protocol — silently substituting {} executed the
        /// tool argument-less (Gemini args:5 / args:"..." bug).</summary>
        public static string NativeToolArgumentsJson(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return "{}";
            if (token.Type == JTokenType.Object)
            {
                string json = token.ToString(Formatting.None);
                return json.Length > MaxFunctionArgChars
                    ? MalformedNativeToolArguments : json;
            }
            string text = SafeString(token);
            if (text != null)
            {
                string trimmed = text.Trim();
                if (trimmed.Length == 0) return "{}";
                if (trimmed.Length > MaxFunctionArgChars)
                    return MalformedNativeToolArguments;
                try
                {
                    return ParseObjectBounded(trimmed)
                        .ToString(Formatting.None);
                }
                catch { return MalformedNativeToolArguments; }
            }
            return MalformedNativeToolArguments;
        }

        /// <summary>Absent/JSON-null arguments legitimately mean {};
        /// a scalar (42/true) is malformed data, not an empty call:
        /// collapsing both to {} executed all-optional tools
        /// argument-less instead of the malformed-args repair.</summary>
        public static string ToolArgumentsJsonOrMalformed(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null)
                return "{}";
            return ToolArgumentsJson(token) ??
                "__MALFORMED_NATIVE_TOOL_ARGUMENTS__";
        }

        /// <summary>First non-whitespace candidate, trimmed; a
        /// whitespace id must not shadow a valid name/cursor.</summary>
        public static string FirstNonWhitespace(params string[] values)
        {
            if (values != null)
                foreach (string value in values)
                    if (!string.IsNullOrWhiteSpace(value))
                        return value.Trim();
            return null;
        }

        /// <summary>Anthropic streamed tool input. Spec: the
        /// content_block_start input is an empty-object placeholder
        /// and the real arguments arrive as input_json_delta
        /// partial_json fragments. Some Anthropic-compatible proxies
        /// instead put the FULL input object in the block start and
        /// then repeat it as deltas; appending both produced
        /// {"a":1}{"a":1} and the call died as malformed. Rule: a
        /// non-empty start input is kept only when no real delta
        /// arrives (proxy without deltas); once deltas carry
        /// non-whitespace, the delta stream alone is authoritative.</summary>
        /// <summary>Merge one streamed string tool-argument fragment
        /// into the accumulated text. Spec gateways send fragments
        /// that append; snapshot/replay gateways resend the complete
        /// or cumulative-so-far JSON. Appending anything
        /// non-whitespace after a complete JSON value can never be a
        /// legit continuation, and a fragment that already starts
        /// with the accumulated text is cumulative -- both replace
        /// instead of splicing into malformed "{...}{...}".</summary>
        public static string MergeToolArgumentFragment(string existing,
            string fragment)
        {
            if (string.IsNullOrEmpty(fragment)) return existing ?? "";
            if (string.IsNullOrEmpty(existing)) return fragment;
            string trimmedExisting = existing.Trim();
            string trimmedFragment = fragment.Trim();
            if (trimmedFragment.Length == 0) return existing;
            if (trimmedFragment == trimmedExisting) return existing;
            if (fragment.StartsWith(existing, StringComparison.Ordinal))
                return fragment;
            if (IsCompleteJsonValue(trimmedExisting) &&
                (trimmedFragment.StartsWith("{", StringComparison.Ordinal) ||
                 trimmedFragment.StartsWith("[", StringComparison.Ordinal)))
                return fragment;
            return existing + fragment;
        }

        private static bool IsCompleteJsonValue(string text)
        {
            if (string.IsNullOrEmpty(text) ||
                (text[0] != '{' && text[0] != '[')) return false;
            try { ParseTokenBounded(text); return true; }
            catch { return false; }
        }

        public sealed class AnthropicToolInput
        {
            private string _seed;
            private readonly StringBuilder _deltas = new StringBuilder();
            private bool _deltaHasContent;

            public int Length
            {
                get
                {
                    // Once deltas are authoritative the seed no
                    // longer counts toward the argument bound.
                    return Math.Max(
                        !_deltaHasContent && _seed != null
                            ? _seed.Length : 0,
                        _deltas.Length);
                }
            }

            public void SeedFromBlockStart(JToken input)
            {
                if (_seed != null || _deltaHasContent) return;
                if (input == null || input.Type == JTokenType.Null)
                    return;
                var obj = input as JObject;
                if (obj != null)
                {
                    if (obj.Count > 0)
                        _seed = obj.ToString(Formatting.None);
                    return;
                }
                // Weak proxies send the input as a JSON string.
                string text = SafeString(input);
                if (text != null)
                {
                    if (!string.IsNullOrWhiteSpace(text))
                        _seed = text.Trim();
                    return;
                }
                // Scalar/array input is malformed data, not an
                // empty call: ignoring it executed the tool with
                // {} instead of the malformed-args repair.
                _seed = "__MALFORMED_NATIVE_TOOL_ARGUMENTS__";
            }

            /// <summary>True when appending this delta would push the
            /// AUTHORITATIVE argument text past the cap. Before the
            /// first content delta the seed counts (it is the result
            /// if no delta arrives); a content delta replaces the
            /// seed, so seed+delta must never be summed -- a proxy
            /// repeating a 100k seed as one 50k first fragment was
            /// rejected as over-sized although the delta stream
            /// itself was within cap.</summary>
            public bool ExceedsCapWith(string partialJson, int cap)
            {
                if (string.IsNullOrEmpty(partialJson)) return Length > cap;
                if (!_deltaHasContent &&
                    string.IsNullOrWhiteSpace(partialJson))
                    return Length > cap;
                return _deltas.Length + partialJson.Length > cap;
            }

            /// <summary>Would appending this delta exceed the cap?
            /// A non-whitespace delta makes the delta stream
            /// authoritative and replaces the seed, so counting
            /// seed+delta threw near-cap seed+repeat proxies whose
            /// real arguments fit.</summary>
            public bool WouldExceed(string partialJson, int cap)
            {
                int incoming = partialJson == null
                    ? 0 : partialJson.Length;
                bool deltaAuthoritative = _deltaHasContent ||
                    !string.IsNullOrWhiteSpace(partialJson);
                int baseLength = deltaAuthoritative
                    ? _deltas.Length : Length;
                return baseLength + incoming > cap;
            }

            public void AppendDelta(string partialJson)
            {
                if (string.IsNullOrEmpty(partialJson)) return;
                if (!_deltaHasContent &&
                    !string.IsNullOrWhiteSpace(partialJson))
                    _deltaHasContent = true;
                _deltas.Append(partialJson);
            }

            public string Result
            {
                get
                {
                    if (_deltaHasContent) return _deltas.ToString();
                    return _seed ?? _deltas.ToString();
                }
            }
        }

        // Learned output-cap parameter name, keyed by endpoint+model.
        // The learned flag used to live on the client instance, but
        // Custom/AgentRouter build a fresh client per send, so every
        // request re-earned the 400 + resend; and on long-lived
        // preset clients one model's learned name leaked onto the
        // next selected model. Bounded; a full cache resets (the
        // name is re-learned on the next rejection).
        private static readonly Dictionary<string, bool> _capNameByEndpointModel =
            new Dictionary<string, bool>();
        private static readonly object _capNameLock = new object();

        private static string CapNameKey(string baseUrl, string model)
        {
            string url = (baseUrl ?? "").Trim().TrimEnd('/');
            Uri uri;
            if (Uri.TryCreate(url, UriKind.Absolute, out uri) &&
                !string.IsNullOrEmpty(uri.Host))
                // Scheme/host case-insensitive; path case is not
                // (tenant segments), so it is kept verbatim.
                url = uri.Scheme + "://" + uri.Host + ":" + uri.Port +
                      uri.AbsolutePath.TrimEnd('/') +
                      // Tenants differing only by query (api-version /
                      // deployment) are different endpoints; hash it
                      // so a key-bearing query is never retained.
                      (string.IsNullOrEmpty(uri.Query)
                          ? "" : "?#" + QueryFingerprint(uri.Query));
            return url + "\n" + (model ?? "").Trim();
        }

        private static string QueryFingerprint(string query)
        {
            uint hash = 2166136261u;
            foreach (char c in query)
            {
                hash ^= c;
                hash *= 16777619u;
            }
            return query.Length + "-" + hash.ToString("x8");
        }

        public static bool UseMaxCompletionTokens(string baseUrl, string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return false;
            lock (_capNameLock)
            {
                bool value;
                return _capNameByEndpointModel.TryGetValue(
                    CapNameKey(baseUrl, model), out value) && value;
            }
        }

        public static void LearnMaxCompletionTokens(
            string baseUrl, string model, bool useMaxCompletionTokens)
        {
            if (string.IsNullOrWhiteSpace(model)) return;
            lock (_capNameLock)
            {
                string key = CapNameKey(baseUrl, model);
                // Re-learning an existing key at the cap must not
                // wipe every other endpoint's learned name.
                if (_capNameByEndpointModel.Count >= 256 &&
                    !_capNameByEndpointModel.ContainsKey(key))
                    _capNameByEndpointModel.Clear();
                _capNameByEndpointModel[key] = useMaxCompletionTokens;
            }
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
            // Root = no path segment left after trim/collapse: the raw
            // AbsolutePath of "https://host//" is "//", which skipped
            // the default version segment the collapse exists to save.
            bool root = schemeEnd < 0 ||
                        value.IndexOf('/', schemeEnd + 3) < 0;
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
                // RFC 7230 token is ASCII only: char.IsLetterOrDigit
                // admitted "X-Tést", which strict servers reject and
                // TryAddWithoutValidation would emit verbatim.
                bool token = (c >= 'a' && c <= 'z') ||
                    (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') ||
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
        /// <summary>Transport details classified by whether the
        /// request may already have reached the provider. A reset/
        /// aborted connection after the POST was accepted is
        /// indistinguishable from a pre-send failure at the
        /// HttpRequestException level, and resending it duplicates
        /// a counted attempt — the exact uncertain-turn resend the
        /// no-resend rules forbid. Only provably pre-send failures
        /// (DNS, refused, unreachable, TLS handshake) keep
        /// category=transport_failure (retryable); everything else
        /// is transport_uncertain and RetryPolicy must not resend.
        /// Only the exception type name is surfaced, never a message.</summary>
        public static string TransportErrorDetails(string providerName,
            Exception exception)
        {
            string category = IsTransportUncertain(exception)
                ? "transport_uncertain" : "transport_failure";
            return "Provider=" + SafeLabel(providerName, "UnknownProvider") +
                   "; category=" + category +
                   "; transport_phase=" +
                   (category == "transport_uncertain" ? "uncertain" : "pre_send") +
                   "; exception=" +
                   SafeLabel(exception == null ? null
                       : exception.GetType().Name, "Exception") +
                   "; provider_response_body=REDACTED";
        }

        /// <summary>True when a transport failure may have happened
        /// after the provider received the request (reset/aborted/
        /// receive failure/timeout/unknown), so resending could
        /// duplicate a counted attempt. False only for provably
        /// pre-send failures found in the inner-exception chain.</summary>
        public static bool IsTransportUncertain(Exception exception)
        {
            // net0707 union: whole-tree walk, inverted for
            // IsTransportUncertain semantics.
            // Walk the WHOLE exception tree, not one InnerException
            // chain: net48 HttpClient can wrap the real DNS/connect
            // failure as a non-first inner of an AggregateException,
            // and the single-chain walk classified that provably
            // unsent turn as uncertain (never retried). Fail closed
            // the other way too: any post-send Web/Socket status
            // anywhere in the tree vetoes pre-send, even beside a
            // DNS failure, because the turn may have been billed.
            bool preSendEvidence = false;
            var stack = new System.Collections.Generic.Stack<Exception>();
            if (exception != null) stack.Push(exception);
            // Visited-set, not a node budget: a budget could be
            // exhausted by many pre-send inners before a post-send
            // veto deeper in the tree was popped, classifying a
            // possibly-billed turn as pre-send (automatic resend).
            var visited = new System.Collections.Generic.HashSet<Exception>();
            while (stack.Count > 0)
            {
                Exception ex = stack.Pop();
                if (!visited.Add(ex)) continue;
                var aggregate = ex as AggregateException;
                if (aggregate != null)
                {
                    foreach (Exception inner in aggregate.InnerExceptions)
                        if (inner != null) stack.Push(inner);
                    continue;
                }
                var web = ex as WebException;
                if (web != null)
                {
                    switch (web.Status)
                    {
                        case WebExceptionStatus.NameResolutionFailure:
                        case WebExceptionStatus.ConnectFailure:
                        case WebExceptionStatus.SecureChannelFailure:
                        case WebExceptionStatus.ProxyNameResolutionFailure:
                        case WebExceptionStatus.TrustFailure:
                            preSendEvidence = true;
                            break;
                        default:
                            return true; // post-send/unknown phase vetoes pre-send
                    }
                }
                var socket = ex as SocketException;
                if (socket != null)
                {
                    switch (socket.SocketErrorCode)
                    {
                        case SocketError.ConnectionRefused:
                        case SocketError.HostNotFound:
                        case SocketError.NoData:
                        case SocketError.TryAgain:
                        case SocketError.NetworkUnreachable:
                        case SocketError.HostUnreachable:
                        case SocketError.AddressNotAvailable:
                        case SocketError.NetworkDown:
                            preSendEvidence = true;
                            break;
                        default:
                            return true;
                    }
                }
                if (ex.InnerException != null) stack.Push(ex.InnerException);
            }
            // No recognizable pre-send cause anywhere in the tree: a
            // bare HttpRequestException/IOException can be a reset
            // after the provider accepted and billed the request.
            return !preSendEvidence;
        }

        /// <summary>Complement of IsTransportUncertain (net lane
        /// name): true only for provably pre-send failures with no
        /// post-send veto anywhere in the exception tree.</summary>
        public static bool IsPreSendTransportFailure(Exception exception)
        {
            return !IsTransportUncertain(exception);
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
                "tool_choice", "parallel_tool_calls",
                "functiondeclarations", "function_declarations",
                "function calling is not supported",
                "function calling not supported",
                "function declarations", "function declaration",
                "function calling", "function_call", "input_schema",
                "additionalproperties", "additional_properties", "anyof",
                "tools are not supported", "tools not supported",
                "tool calling is not supported",
                "tool calling not supported", "does not support tools",
                "does not support function calling",
                "unsupported parameter: tools", "unknown parameter: tools",
                "unknown field: tools", "invalid tools",
                "tools parameter", "tools field",
                "tool parameters", "function parameters"
                // Deliberately absent: bare tool_call/tool_use/
                // function_call/'tools'/anyof/additionalProperties/
                // "tool name"/"parameters"/"invoke" -- a context-length,
                // history-validation or sampling 400 merely mentioning
                // them is not a tool-schema rejection and must not burn
                // a counted text-protocol resend.
            };
            // A signature alone is not a rejection: error bodies echo
            // request fragments ("context length exceeded ... 'tools'
            // ...", a history tool_call the provider dislikes for an
            // unrelated reason), and resending those as text protocol
            // burned a counted attempt and masked the real error. The
            // signature must sit near rejection language.
            string[] rejectionMarkers =
            {
                "unsupported", "not supported", "does not support",
                "unknown", "unrecognized", "invalid", "not allowed",
                "not enabled", "unexpected", "only", "must not",
                "cannot be used", "not available", "not permitted",
                "rejected"
            };
            foreach (string signature in signatures)
            {
                int searchFrom = 0;
                while (searchFrom < text.Length)
                {
                    int at = text.IndexOf(signature, searchFrom,
                        StringComparison.OrdinalIgnoreCase);
                    if (at < 0) break;
                    searchFrom = at + signature.Length;
                    int from = Math.Max(0, at - 96);
                    int length = Math.Min(text.Length - from,
                        signature.Length + 192);
                    string window = text.Substring(from, length);
                    foreach (string marker in rejectionMarkers)
                        if (window.IndexOf(marker,
                                StringComparison.OrdinalIgnoreCase) >= 0)
                            return true;
                }
            }
            // Schema-shape complaints tied to a function/tool context,
            // again only with rejection language nearby.
            bool schema = text.IndexOf("schema", StringComparison.OrdinalIgnoreCase) >= 0;
            bool toolContext = text.IndexOf("tool", StringComparison.OrdinalIgnoreCase) >= 0 ||
                               text.IndexOf("function", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!schema || !toolContext) return false;
            foreach (string marker in rejectionMarkers)
                if (text.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            return false;
        }

        /// <summary>True when a 400/422 body says the output-cap
        /// parameter name is wrong for this model (newer OpenAI models
        /// reject max_tokens and require max_completion_tokens). The
        /// client resends once with the other name; the selected model
        /// and every other parameter stay identical. Merely mentioning
        /// both names is NOT enough: a value-too-large 400 ("max_tokens
        /// 65536 exceeds this model's limit; max_completion_tokens
        /// shares the cap") used to toggle the name and resend the same
        /// oversized request as a second counted attempt.</summary>
        public static bool LooksLikeMaxTokensRejection(int statusCode, string body)
        {
            if (statusCode != 400 && statusCode != 422) return false;
            if (string.IsNullOrEmpty(body)) return false;
            string text = body.Length > 16384 ? body.Substring(0, 16384) : body;
            bool mentionsCap =
                text.IndexOf("max_completion_tokens",
                    StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("max_tokens",
                    StringComparison.OrdinalIgnoreCase) >= 0;
            if (!mentionsCap) return false;
            string[] renameMarkers =
            {
                "unsupported parameter", "unknown parameter",
                "unrecognized parameter", "unrecognised parameter",
                "unexpected parameter", "invalid parameter",
                "is not supported with this model",
                "not supported with this model",
                "use 'max_completion_tokens' instead",
                "use \"max_completion_tokens\" instead",
                "use max_completion_tokens instead",
                "use 'max_tokens' instead",
                "use \"max_tokens\" instead",
                "use max_tokens instead",
                "instead of 'max_tokens'",
                "instead of 'max_completion_tokens'",
                "instead of max_tokens",
                "instead of max_completion_tokens"
            };
            foreach (string marker in renameMarkers)
                if (text.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            return false;
        }

        /// <summary>Fallback gate over redacted technical details: only the
        /// mapper's native_tools_unsupported category (400/422 with a tool
        /// signature in the body) earns the text-protocol resend.</summary>
        public static bool IsNativeToolRejectionDetails(string technicalDetails)
        {
            if (string.IsNullOrEmpty(technicalDetails)) return false;
            if (ProviderCategory(technicalDetails) != "native_tools_unsupported")
                return false;
            return HasExactDetailField(technicalDetails, "HTTP", "400") ||
                   HasExactDetailField(technicalDetails, "HTTP", "422");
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
                // Scalar/string/array args are malformed, never {}
                // (NativeToolArgumentsJson): a stringified JSON object
                // is salvaged, anything else routes to repair.
                string args = NativeToolArgumentsJson(call["args"]);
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
            foreach (var entry in models)
            {
                if (list.Count >= MaxModelIds) break;
                var model = entry as JObject;
                // Bare-string rows, like ParseDataModels.
                string name = model == null
                    ? SafeString(entry) : SafeString(model["name"]);
                if (string.IsNullOrWhiteSpace(name)) continue;
                name = name.Trim();
                if (model != null)
                {
                    var methods = model["supportedGenerationMethods"] as JArray;
                    string methodText = SafeString(
                        model["supportedGenerationMethods"]);
                    if (methods != null && !methods.Any(m =>
                            string.Equals(SafeString(m), "generateContent", StringComparison.OrdinalIgnoreCase)))
                        continue;
                    if (methodText != null &&
                        !string.Equals(methodText.Trim(),
                            "generateContent",
                            StringComparison.OrdinalIgnoreCase))
                        continue;
                }
                string id = name.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
                    ? name.Substring("models/".Length).Trim() : name;
                // Length is the id's, after the prefix is stripped.
                if (id.Length > 0 && id.Length <= MaxModelIdChars &&
                    seen.Add(id)) list.Add(id);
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
                    if (string.IsNullOrWhiteSpace(id) && obj != null)
                        id = FirstNonWhitespace(SafeString(obj["id"]),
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

        /// <summary>Next catalog page cursor as (query parameter,
        /// value), or null when the catalog is exhausted. Anthropic
        /// pages with has_more+last_id (after_id); other compatible
        /// gateways use next_cursor / pagination.next_cursor (cursor)
        /// or nextPageToken (pageToken). Only following Anthropic's
        /// shape silently truncated every other paged catalog at page
        /// one. A next-link URL is deliberately never followed: it
        /// could point the API key at a different origin.</summary>
        public static KeyValuePair<string, string>? NextCatalogCursor(JObject root)
        {
            if (root == null) return null;
            // Whitespace cursor must not shadow a valid fallback
            // spelling (?? only skips null).
            string nextCursor = FirstNonWhitespace(
                SafeString(root["next_cursor"]),
                SafeString(root.SelectToken("pagination.next_cursor")),
                SafeString(root.SelectToken("paging.next_cursor")));
            if (!string.IsNullOrWhiteSpace(nextCursor) &&
                nextCursor.Length <= 2048)
                return new KeyValuePair<string, string>(
                    "cursor", nextCursor.Trim());
            bool hasMore = SafeBool(root["has_more"]) == true ||
                SafeBool(root.SelectToken("pagination.has_more")) == true;
            string lastId = FirstNonWhitespace(
                SafeString(root["last_id"]),
                SafeString(root.SelectToken("pagination.last_id")));
            if (hasMore && !string.IsNullOrWhiteSpace(lastId) &&
                lastId.Length <= 512)
                return new KeyValuePair<string, string>(
                    "after_id", lastId.Trim());
            string pageToken = FirstNonWhitespace(
                SafeString(root["nextPageToken"]),
                SafeString(root["next_page_token"]));
            if (!string.IsNullOrWhiteSpace(pageToken) &&
                pageToken.Length <= 2048)
                return new KeyValuePair<string, string>(
                    "pageToken", pageToken.Trim());
            return null;
        }

        /// <summary>
        /// Delay before retrying a 429, or 0 for "do not retry". Only a provider-sent
        /// Retry-After of at most 30s is honored: a daily-quota 429 (OpenRouter free,
        /// Groq daily cap) must fail fast instead of burning more counted attempts,
        /// while a per-minute refill (Groq TPM) is worth one short wait.
        /// </summary>
        public static int? ParseRetryAfterHeader(string raw, DateTimeOffset now)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string text = raw.Trim();
            if (text.StartsWith("+", StringComparison.Ordinal))
                text = text.Substring(1).Trim();
            bool digits = text.Length > 0;
            foreach (char c in text)
                // ASCII only: char.IsDigit admits Arabic-Indic/fullwidth
                // digits, long.TryParse then failed and the overflow
                // branch read a garbage header as a one-hour wait.
                if (c < '0' || c > '9') digits = false;
            if (digits)
            {
                long seconds;
                if (!long.TryParse(text, out seconds)) return 3600;
                return (int)Math.Min(seconds, 3600);
            }
            // Fractional delta-seconds ("0.5") from some gateways:
            // ceiling to whole seconds, never rounding a provider's
            // requested wait down to an instant hammering retry.
            double fractional;
            if (double.TryParse(text,
                    System.Globalization.NumberStyles.AllowDecimalPoint,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out fractional) && fractional >= 0 &&
                !double.IsNaN(fractional))
                // Overflow to +Infinity is still a provider asking
                // for a huge wait: cap at one hour like the integer
                // form, never read it as absent and retry at once.
                return double.IsInfinity(fractional) ? 3600
                    : (int)Math.Ceiling(Math.Min(fractional, 3600));
            return RetryAfterHttpDateSeconds(text, now);
        }

        /// <summary>HTTP-date Retry-After value as seconds from now
        /// (ceiling, clamped 0..3600), or null when not a date.</summary>
        public static int? RetryAfterHttpDateSeconds(string text,
            DateTimeOffset now)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string value = text.Trim();
            // Require a date shape (weekday comma or GMT suffix) so a
            // stray word/number is never read as a date.
            // asctime ("Wed Oct 21 07:28:00 2026") is the third
            // RFC 9110 HTTP-date format: no comma, no GMT suffix.
            // RFC 9110 asctime pads single-digit days with a space
            // ("Wed Oct  7 07:28:00 2026": value[8] is the pad,
            // value[9] the digit) -- requiring a digit at [8]
            // rejected every asctime date on days 1-9.
            bool asctime = value.Length >= 24 &&
                value[3] == ' ' && value[7] == ' ' &&
                char.IsLetter(value[0]) &&
                (char.IsDigit(value[8]) ||
                 (value[8] == ' ' && char.IsDigit(value[9])));
            if (value.IndexOf(',') < 0 && !asctime &&
                !value.EndsWith("GMT", StringComparison.OrdinalIgnoreCase))
                return null;
            // Ignore the weekday name: a gateway with a wrong weekday
            // still sent an unambiguous date, and TryParse rejects
            // weekday/date mismatches.
            int comma = value.IndexOf(',');
            string datePart = comma >= 0
                ? value.Substring(comma + 1).Trim() : value;
            DateTimeOffset date;
            if (!DateTimeOffset.TryParse(datePart,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal |
                    System.Globalization.DateTimeStyles.AdjustToUniversal,
                    out date) &&
                // asctime exact shape (day may be space-padded).
                !DateTimeOffset.TryParseExact(
                    System.Text.RegularExpressions.Regex.Replace(
                        datePart, "\\s+", " "),
                    new[] { "ddd MMM d HH:mm:ss yyyy",
                            "ddd MMM dd HH:mm:ss yyyy" },
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal |
                    System.Globalization.DateTimeStyles.AdjustToUniversal,
                    out date))
                return null;
            double seconds = (date - now).TotalSeconds;
            if (seconds <= 0) return 0;
            return (int)Math.Ceiling(Math.Min(seconds, 3600));
        }

        /// <summary>
        /// True when redacted provider-error details describe a
        /// retryable failure, by EXACT category: provider_unavailable
        /// without a long Retry-After veto, or a rate-limit with a
        /// short provider-sent Retry-After. Substring matching let
        /// "category=provider_unavailable_evil" retry and let a
        /// "provider_timeout" mention elsewhere in the details veto
        /// a genuinely retryable outage.
        /// </summary>
        public static bool IsRetryableProviderDetails(string technicalDetails)
        {
            if (string.IsNullOrEmpty(technicalDetails)) return false;
            if (ProviderCategory(technicalDetails) == "provider_unavailable")
                return UnavailableRetryDelayMs(technicalDetails) >= 0;
            return RateLimitRetryDelayMs(technicalDetails) > 0;
        }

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

        /// <summary>Exact "name=value" field from redacted technical
        /// details, or null. Substring matching let lookalikes steer
        /// routing: "x_transport_phase=pre_send",
        /// "transport_phase=pre_send_but_billed" and a nested
        /// "note=category=payment_required" all matched the real
        /// field. The name must start at a field boundary (start,
        /// ';', whitespace) and the whole value token must match;
        /// conflicting duplicates fail closed (null).</summary>
        public static string DetailFieldValue(string technicalDetails,
            string fieldName)
        {
            if (string.IsNullOrEmpty(technicalDetails) ||
                string.IsNullOrEmpty(fieldName)) return null;
            string marker = fieldName + "=";
            string found = null;
            int search = 0;
            while (search < technicalDetails.Length)
            {
                int at = technicalDetails.IndexOf(marker, search,
                    StringComparison.OrdinalIgnoreCase);
                if (at < 0) break;
                search = at + marker.Length;
                if (at > 0)
                {
                    char before = technicalDetails[at - 1];
                    if (before != ';' && !char.IsWhiteSpace(before))
                        continue;
                }
                int start = at + marker.Length;
                int end = start;
                while (end < technicalDetails.Length &&
                       (char.IsLetterOrDigit(technicalDetails[end]) ||
                        technicalDetails[end] == '_' ||
                        technicalDetails[end] == '-'))
                    end++;
                if (end == start) continue;
                string value = technicalDetails.Substring(start, end - start);
                if (found == null) found = value;
                else if (!string.Equals(found, value,
                             StringComparison.OrdinalIgnoreCase))
                    return null; // conflicting duplicates: fail closed
            }
            return found;
        }

        /// <summary>True when the exact field carries exactly this
        /// value (see DetailFieldValue).</summary>
        public static bool HasExactDetailField(string technicalDetails,
            string fieldName, string expectedValue)
        {
            string value = DetailFieldValue(technicalDetails, fieldName);
            return value != null && string.Equals(value, expectedValue,
                StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Value of "category=..." in redacted technical details, or "".
        /// Categories are OMNIX's own routing vocabulary (HttpStatusMapper /
        /// adapters); provider bodies never reach this string.</summary>
        public static string ProviderCategory(string technicalDetails)
        {
            string value = DetailFieldValue(technicalDetails, "category");
            return value == null ? "" : value.ToLowerInvariant();
        }

        /// <summary>Provider-sent Retry-After seconds from redacted details, or -1.</summary>
        public static int RetryAfterSecondsFromDetails(string technicalDetails)
        {
            string value = DetailFieldValue(technicalDetails,
                "retry_after_seconds");
            int seconds;
            if (value == null || !int.TryParse(value, out seconds) ||
                seconds < 0)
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
            if (category == "rate_limit_or_quota" ||
                category == "provider_unavailable" ||
                // 408/504/524 Retry-After was preserved in the
                // diagnostic "for the cooldown decision" but this
                // decision never read it: a 504 asking for an hour
                // cooled nothing and the next send resent the heavy
                // request immediately.
                category == "provider_timeout")
            {
                int retryAfter = RetryAfterSecondsFromDetails(technicalDetails);
                // Short refill (<=30s) is RetryPolicy's one-retry case, not
                // a circuit event. Anything longer is quota/overload
                // asking us not to come back: a 503 with Retry-After
                // 3600 previously got no cooldown at all, so the next
                // manual send went straight back into the overload.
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
            // A success envelope ({"error":{"success":true,
            // "type":"rate_limit_error"}}) is not a failure: the
            // status extraction must obey the same rule as
            // HasEmbeddedError, or a complete answer is discarded
            // as a 429 with a cooldown.
            int? status = null;
            if (IsErrorToken(root["error"]))
                status = ErrorObjectStatus(root["error"] as JObject) ??
                    ErrorStringStatus(SafeString(root["error"]));
            if (status.HasValue) return status;
            // GraphQL-style plural errors[].
            var errors = root["errors"] as JArray;
            if (errors != null)
                foreach (var entry in errors)
                {
                    if (!IsErrorToken(entry)) continue;
                    status = ErrorObjectStatus(entry as JObject) ??
                        ErrorObjectStatus((entry as JObject) == null
                            ? null
                            : (entry as JObject)["extensions"] as JObject) ??
                        ErrorStringStatus(SafeString(entry));
                    if (status.HasValue) return status;
                }
            // OpenRouter mid-stream: choices[0].error alongside finish_reason.
            status = ErrorObjectStatus(
                root.SelectToken("choices[0].error") as JObject) ??
                ErrorStringStatus(SafeString(
                    root.SelectToken("choices[0].error")));
            if (status.HasValue) return status;
            status = ErrorObjectStatus(
                root.SelectToken("choices[0].delta.error") as JObject) ??
                ErrorStringStatus(SafeString(
                    root.SelectToken("choices[0].delta.error")));
            if (status.HasValue) return status;
            // FastAPI/custom gateways: {"detail":{...}} and GraphQL-style
            // {"errors":[{...}]} inside a 200 body are the same failure
            // wearing another name; without them a 429 collapsed into
            // empty_response with no cooldown.
            status = ErrorObjectStatus(root["detail"] as JObject);
            if (status.HasValue) return status;
            return null;
        }

        // {"error":"429 rate limit exceeded"}: a leading HTTP code
        // in the string is the status; without it the failure read
        // as generic embedded_error (no retry/cooldown decision).
        private static int? ErrorStringStatus(string error)
        {
            if (string.IsNullOrWhiteSpace(error)) return null;
            string text = error.Trim();
            if (text.Length >= 3 &&
                char.IsDigit(text[0]) && char.IsDigit(text[1]) &&
                char.IsDigit(text[2]) &&
                (text.Length == 3 || !char.IsDigit(text[3])))
            {
                int code = (text[0] - '0') * 100 +
                           (text[1] - '0') * 10 + (text[2] - '0');
                if (code >= 400 && code <= 599) return code;
            }
            return TypeStatus(text);
        }

        /// <summary>True when the body carries an error object/string at
        /// all, even one whose code/type OMNIX does not recognize. Such a
        /// body is a provider failure, never an empty catalog/response:
        /// callers use this to fail with an embedded-error category
        /// instead of collapsing into empty_response / no models.</summary>
        public static bool HasEmbeddedError(JObject root)
        {
            if (root == null) return false;
            if (IsErrorToken(root["error"]) ||
                IsErrorToken(root.SelectToken("choices[0].error")) ||
                IsErrorToken(root.SelectToken("choices[0].delta.error")))
                return true;
            // detail/errors only count when they carry an error shape
            // (code/type/message): a bare {"detail":"..."} beside a
            // valid answer is metadata some gateways always emit.
            var detail = root["detail"] as JObject;
            if (detail != null && IsErrorToken(detail) &&
                (detail["code"] != null || detail["type"] != null ||
                 detail["status"] != null))
                return true;
            var errors = root["errors"] as JArray;
            return errors != null && errors.Any(IsErrorToken);
        }

        private static bool IsErrorToken(JToken error)
        {
            if (error == null || error.Type == JTokenType.Null) return false;
            if (error.Type == JTokenType.String)
                return !string.IsNullOrWhiteSpace((string)error);
            var obj = error as JObject;
            if (obj != null)
            {
                // {"error":{"success":true,"message":"ok"}} is a success
                // envelope: the descriptive message/status beside the
                // success marker must not discard the answer/catalog
                // that rode along. An explicit failure code or a
                // success:false beside it still counts as an error.
                bool successTrue = false, successFalse = false;
                int? explicitCode = null;
                foreach (var prop in obj.Properties())
                {
                    if ((string.Equals(prop.Name, "success", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(prop.Name, "ok", StringComparison.OrdinalIgnoreCase)) &&
                        prop.Value != null &&
                        prop.Value.Type == JTokenType.Boolean)
                    {
                        if ((bool)prop.Value) successTrue = true;
                        else successFalse = true;
                    }
                    if (string.Equals(prop.Name, "code", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(prop.Name, "status_code", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(prop.Name, "http_status", StringComparison.OrdinalIgnoreCase))
                        explicitCode = explicitCode ?? StatusValue(prop.Value);
                }
                if (successTrue && !successFalse && !explicitCode.HasValue)
                    return false;
                // {"error":{"code":200,"message":"ok"}} beside a real
                // answer is a success envelope, not a failure.
                int? rawCode = SafeInt(obj["code"]) ??
                    SafeInt(obj["status_code"]) ??
                    SafeInt(obj["http_status"]);
                if (!successFalse && rawCode.HasValue &&
                    rawCode.Value >= 200 && rawCode.Value < 300 &&
                    !explicitCode.HasValue)
                    return false;
                // Weak gateways emit {"error":{"code":null,"message":null}}
                // alongside a complete answer; an object whose every
                // value is null/empty carries no failure.
                foreach (var prop in obj.Properties())
                {
                    // {"error":{"success":true}} / {"ok":true} is a
                    // success envelope, not a failure; success:false
                    // still counts via the bool rule below.
                    if ((string.Equals(prop.Name, "success", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(prop.Name, "ok", StringComparison.OrdinalIgnoreCase)) &&
                        prop.Value != null && prop.Value.Type == JTokenType.Boolean &&
                        (bool)prop.Value)
                        continue;
                    if (IsErrorToken(prop.Value)) return true;
                }
                return false;
            }
            var array = error as JArray;
            if (array != null)
            {
                foreach (var item in array)
                    if (IsErrorToken(item)) return true;
                return false;
            }
            // error:false / error:0 is a success envelope from weak
            // gateways; discarding the complete answer/catalog that
            // rode along was wrong. error:true / nonzero still fail.
            if (error.Type == JTokenType.Boolean) return (bool)error;
            if (error.Type == JTokenType.Integer || error.Type == JTokenType.Float)
            {
                try { return Convert.ToDouble(error) != 0; }
                catch { return true; }
            }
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
            var error = root["error"] as JObject;
            return RetryAfterValue(error) ??
                   RetryAfterValue(root.SelectToken("choices[0].error") as JObject) ??
                   RetryAfterValue(root) ??
                   // Routers nest it: error.metadata.retry_after,
                   // error.detail.retry_after, error.headers["retry-after"].
                   // Direct-keys-only lost the cooldown for exactly the
                   // gateways that embed errors mid-stream.
                   RetryAfterValue(error == null ? null
                       : error["metadata"] as JObject) ??
                   RetryAfterValue(error == null ? null
                       : error["detail"] as JObject) ??
                   RetryAfterValue(error == null ? null
                       : error["headers"] as JObject) ??
                   RetryAfterValue(root["metadata"] as JObject) ??
                   RetryAfterValue(root["detail"] as JObject) ??
                   RetryDelayDetail(error) ??
                   RetryDelayDetail(
                       root.SelectToken("choices[0].error") as JObject);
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
                double.IsNaN(seconds) || seconds < 0)
                return null;
            // Overflow ("1e999s") caps like every other form.
            return double.IsInfinity(seconds) ? 3600
                : (int)Math.Ceiling(Math.Min(seconds, 3600));
        }

        /// <summary>Retry-After in any provider spelling: plain seconds
        /// ("30", "1.5"), milliseconds ("1500ms"), protobuf duration
        /// ("30s"), or an HTTP-date / ISO timestamp ("Wed, 21 Oct 2015
        /// 07:28:00 GMT"). Whole seconds, ceiling, capped at one hour;
        /// a past date means retry now (0). Null when unparseable.
        /// The ms/date forms used to be dropped, so the retry policy
        /// resent immediately against an explicit provider wait.</summary>
        public static int? ParseRetryAfterText(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            string text = value.Trim().Trim('"');
            if (text.EndsWith("ms", StringComparison.OrdinalIgnoreCase))
            {
                double ms;
                if (double.TryParse(text.Substring(0, text.Length - 2).Trim(),
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out ms) && !double.IsNaN(ms) &&
                    !double.IsInfinity(ms) && ms >= 0)
                    return (int)Math.Ceiling(Math.Min(ms / 1000.0, 3600));
                return null;
            }
            int? duration = ParseRetryDelay(text);
            if (duration.HasValue) return duration;
            double seconds;
            if (double.TryParse(text,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out seconds) && !double.IsNaN(seconds) &&
                !double.IsInfinity(seconds) && seconds >= 0)
                return (int)Math.Ceiling(Math.Min(seconds, 3600));
            DateTimeOffset when;
            if (DateTimeOffset.TryParse(text,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal |
                    System.Globalization.DateTimeStyles.AdjustToUniversal,
                    out when))
            {
                double until = (when - DateTimeOffset.UtcNow).TotalSeconds;
                if (until < 0) until = 0;
                return (int)Math.Ceiling(Math.Min(until, 3600));
            }
            return null;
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
                else
                {
                    // String spellings: "30", "1500ms", "30s", HTTP-date.
                    int? parsed = ParseRetryAfterText(SafeString(token));
                    if (!parsed.HasValue) continue;
                    seconds = parsed.Value;
                    if (key.EndsWith("_ms", StringComparison.OrdinalIgnoreCase) ||
                        key.EndsWith("Ms", StringComparison.Ordinal))
                    {
                        // A bare number under an *_ms key is already
                        // milliseconds; ParseRetryAfterText read it as
                        // seconds, so scale back (the "1500ms" string
                        // form was converted inside the helper and a
                        // second scale would shrink it to ~0).
                        string raw = (SafeString(token) ?? "").Trim();
                        double bare;
                        if (double.TryParse(raw,
                                System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture,
                                out bare))
                            seconds = bare / 1000.0;
                    }
                    if (seconds > 3600) seconds = 3600;
                    return (int)Math.Ceiling(seconds);
                }
                if (double.IsNaN(seconds) || seconds < 0)
                    continue;
                if (double.IsInfinity(seconds)) return 3600;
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
            // Complete JSON: the structured field wins. The raw
            // scan below is only for truncated bodies; scanning a
            // complete body let a nested/unrelated retry_after
            // mention beat the real error field.
            try
            {
                int? structured = EmbeddedRetryAfterSeconds(
                    ParseObjectBounded(text));
                if (structured.HasValue) return structured;
            }
            catch { }
            foreach (string key in new[] { "\"retry_after_seconds\"", "\"retry_after\"", "\"retryAfterSeconds\"", "\"retryAfter\"", "\"retry-after\"", "\"retry_after_ms\"", "\"retryAfterMs\"" })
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
                    // All JSON whitespace: pretty-printed bodies put
                    // \r/\n around the colon and value.
                    while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
                    if (i >= text.Length || text[i] != ':') continue;
                    i++;
                    while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
                    // Quoted spelling ("1500ms", "30s", HTTP-date):
                    // read the string value whole and parse it.
                    if (i < text.Length && text[i] == '"')
                    {
                        int close = text.IndexOf('"', i + 1);
                        if (close > i)
                        {
                            string quoted = text.Substring(i + 1, close - i - 1);
                            int? parsedQuoted = ParseRetryAfterText(quoted);
                            if (parsedQuoted.HasValue)
                            {
                                bool msKey = key.IndexOf("_ms",
                                        StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    key.IndexOf("Ms\"",
                                        StringComparison.Ordinal) >= 0;
                                double bareQuoted;
                                if (msKey && double.TryParse(quoted.Trim(),
                                        System.Globalization.NumberStyles.Float,
                                        System.Globalization.CultureInfo.InvariantCulture,
                                        out bareQuoted) && bareQuoted >= 0)
                                    return (int)Math.Ceiling(
                                        Math.Min(bareQuoted / 1000.0, 3600));
                                return parsedQuoted;
                            }
                        }
                        continue;
                    }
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
                        seconds >= 0 && !double.IsNaN(seconds))
                    {
                        // retry_after_ms / retryAfterMs carry
                        // milliseconds: reading 30000 as seconds capped
                        // to a one-hour circuit instead of a 30s wait.
                        if (key.IndexOf("_ms",
                                StringComparison.OrdinalIgnoreCase) >= 0 ||
                            key.IndexOf("Ms\"",
                                StringComparison.Ordinal) >= 0)
                            seconds = seconds / 1000.0;
                        return (int)Math.Ceiling(Math.Min(seconds, 3600));
                    }
                }
            }
            // Gemini RetryInfo in a (possibly truncated) HTTP error body:
            // "retryDelay": "30s". Every occurrence: a bogus first
            // mention (message text, non-duration value) must not hide
            // the real RetryInfo entry behind it.
            int delaySearch = 0;
            while (delaySearch < text.Length)
            {
                int delayAt = text.IndexOf("\"retryDelay\"", delaySearch,
                    StringComparison.OrdinalIgnoreCase);
                if (delayAt < 0) break;
                delaySearch = delayAt + "\"retryDelay\"".Length;
                int i = delaySearch;
                while (i < text.Length && (char.IsWhiteSpace(text[i]) ||
                       text[i] == ':' || text[i] == '"')) i++;
                int start = i;
                while (i < text.Length &&
                       ((text[i] >= '0' && text[i] <= '9') ||
                        text[i] == '.' || text[i] == 's' || text[i] == 'S')) i++;
                if (i > start)
                {
                    int? parsed = ParseRetryDelay(
                        text.Substring(start, i - start));
                    if (parsed.HasValue) return parsed;
                }
            }
            // Prose forms several free gateways use instead of a field:
            // "Please retry in 30s", "try again in 2 minutes", and a
            // plain-text "Retry-After: 30" body. Only the number is
            // read; bounded markers keep unrelated numbers out.
            foreach (string marker in new[]
                     { "retry in ", "try again in ", "retry-after:" })
            {
                int at = text.IndexOf(marker,
                    StringComparison.OrdinalIgnoreCase);
                if (at < 0) continue;
                int i = at + marker.Length;
                while (i < text.Length && text[i] == ' ') i++;
                int start = i;
                while (i < text.Length &&
                       (char.IsDigit(text[i]) || text[i] == '.')) i++;
                double amount;
                if (i == start || !double.TryParse(
                        text.Substring(start, i - start),
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out amount) || amount < 0)
                {
                    // Plain-text HTTP-date form:
                    // "Retry-After: Wed, 23 Dec 2026 19:00:00 GMT".
                    if (marker == "retry-after:")
                    {
                        int lineEnd = text.IndexOfAny(
                            new[] { '\n', '\r', '"' }, start);
                        string rest = text.Substring(start,
                            (lineEnd < 0 ? text.Length : lineEnd) - start);
                        int? dated = ParseRetryAfterText(rest.Trim());
                        if (dated.HasValue) return dated;
                    }
                    continue;
                }
                string tail = text.Substring(i,
                    Math.Min(12, text.Length - i)).ToLowerInvariant();
                double seconds = amount;
                if (tail.StartsWith(" minute") || tail.StartsWith(" min") ||
                    tail.StartsWith("m ") || tail == "m")
                    seconds = amount * 60;
                else if (tail.StartsWith(" hour") || tail.StartsWith("h ") ||
                         tail == "h")
                    seconds = amount * 3600;
                else if (tail.StartsWith("ms"))
                    seconds = amount / 1000.0;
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
        /// <summary>Anthropic pause_turn: a long-running turn paused and
        /// expects continuation; the partial text is NOT a final answer.</summary>
        public const string FinishPauseTurn = "pause_turn";

        public static string NormalizeFinishReason(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            // Separator variants ("content-filter", "max tokens",
            // "tool-calls") name the same reasons; fold to the
            // canonical underscore form before matching.
            // Collapse separator runs ("content  filter",
            // "max\ttokens") to the canonical underscore form.
            var folded = new StringBuilder();
            foreach (char c in raw.Trim().ToLowerInvariant())
            {
                char f = (c == '-' || c == ' ' || c == '\t') ? '_' : c;
                if (f == '_' && folded.Length > 0 &&
                    folded[folded.Length - 1] == '_') continue;
                folded.Append(f);
            }
            string value = folded.ToString().Trim('_');
            // Absence, not a terminal reason: weak gateways serialize
            // a missing finish reason as literal "null"/"none", and
            // Gemini re-serializes enum defaults (*_UNSPECIFIED =
            // "not stopped / not blocked"). Non-terminal progress
            // markers likewise must not end the stream and discard
            // the real content after them as post-terminal.
            if (value == "null" || value == "none" ||
                value == "nil" || value == "undefined" ||
                value.EndsWith("_unspecified", StringComparison.Ordinal) ||
                value == "unspecified" ||
                value == "in_progress" || value == "pending" ||
                value == "streaming" || value == "partial" ||
                value == "processing" || value == "running")
                return null;
            switch (value)
            {
                case "stop":
                case "end_turn":
                case "stop_sequence":
                case "complete":
                case "completed":
                case "eos":
                case "eos_token":
                    return FinishStop;
                case "tool_calls":
                case "tool_call":
                case "tool_use":
                case "function_call":
                    return FinishToolCalls;
                case "length":
                case "max_tokens":
                case "max_output_tokens":
                case "model_context_window_exceeded":
                // Mistral model_length / Responses incomplete: the
                // output (and any tool arguments in it) is truncated,
                // exactly like length; unmapped, it read as an unknown
                // success and the half-written call executed.
                case "model_length":
                case "incomplete":
                    return FinishLength;
                case "content_filter":
                case "safety":
                case "recitation":
                case "blocklist":
                case "prohibited_content":
                case "spii":
                case "refusal":
                case "image_safety":
                case "image_prohibited_content":
                case "image_recitation":
                case "error_toxic":
                // Remaining Gemini FinishReason block values: an empty
                // blocked reply must read as content_filter, not
                // empty_response (which opens the availability circuit).
                case "image_other":
                case "no_image":
                case "language":
                    return FinishContentFilter;
                case "pause_turn":
                    return FinishPauseTurn;
                // Gemini OTHER / Ollama load-unload: generation did
                // not complete; partial text beside them is not a
                // successful final answer.
                case "other":
                case "load":
                case "unload":
                    return FinishError;
                case "error":
                // Gemini tool-call failures: text beside them is not a
                // successful final answer.
                case "malformed_function_call":
                case "unexpected_tool_call":
                case "too_many_tool_calls":
                // DeepSeek insufficient_system_resource and generic
                // interruption markers: terminal-but-failed, never a
                // successful turn whose partial tool call may run.
                // ("other" maps to FinishError above; "language" is a block.)
                case "insufficient_system_resource":
                // ("image_other"/"no_image" map to content_filter
                // above: an empty blocked reply must not open the
                // availability circuit as empty_response.)
                case "missing_thought_signature":
                case "malformed_response":
                case "abort":
                case "interrupted":
                case "cancelled":
                case "canceled":
                case "aborted":
                case "timeout":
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

        /// <summary>True for a normalized finish reason OMNIX does not
        /// understand (preserved verbatim for diagnostics). Beside a
        /// tool call it must fail closed: the provider signalled a
        /// non-success terminal state we cannot interpret, so the
        /// call must not execute (net0937).</summary>
        public static bool IsUnknownFinishReason(string finish)
        {
            return finish != null &&
                finish != FinishStop && finish != FinishToolCalls &&
                finish != FinishLength && finish != FinishContentFilter &&
                finish != FinishError && finish != FinishEofUnverified;
        }

        /// <summary>Capability-probe success finishes only: a
        /// length/filter/error/unknown finish beside a tool call is
        /// not proof the model works (the gateway itself refuses to
        /// execute that call), so it must not record Working/TextOnly.</summary>
        public static bool IsProbeSuccessFinish(string finish)
        {
            return finish == null || finish == FinishStop ||
                finish == FinishToolCalls;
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

        /// <summary>Gemini prompt block (promptFeedback.blockReason),
        /// or null when absent / BLOCK_REASON_UNSPECIFIED. A set
        /// blockReason means the prompt was blocked and no candidate
        /// is returned — a content-filter verdict, not an empty
        /// response and not a provider outage.</summary>
        public static string GeminiBlockReason(JObject root)
        {
            if (root == null) return null;
            string block = SafeString(
                root.SelectToken("promptFeedback.blockReason"));
            if (string.IsNullOrWhiteSpace(block)) return null;
            string value = block.Trim();
            return value.EndsWith("_UNSPECIFIED",
                       StringComparison.OrdinalIgnoreCase)
                ? null : value;
        }

        public static string ExtractFinishReason(JObject chunk)
        {
            if (chunk == null) return null;
            // Prompt blocked before generation: no candidate exists
            // to carry finishReason, so without this the verdict
            // collapsed into empty_response (circuit-counted).
            if (GeminiBlockReason(chunk) != null)
                return FinishContentFilter;
            string[] candidates = new[]
            {
                SafeString(chunk.SelectToken("choices[0].finish_reason")),
                SafeString(chunk.SelectToken("choices[0].delta.finish_reason")),
                SafeString(chunk.SelectToken("choices[0].message.finish_reason")),
                SafeString(chunk.SelectToken("delta.stop_reason")),
                SafeString(chunk.SelectToken("choices[0].delta.stop_reason")),
                SafeString(chunk.SelectToken("choices[0].message.stop_reason")),
                SafeString(chunk["stop_reason"]),
                SafeString(chunk.SelectToken("candidates[0].finishReason")),
                SafeString(chunk["done_reason"])
            };
            string firstUnknown = null;
            foreach (string candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate)) continue;
                // A non-normalizable candidate ("null", "!!!") must
                // not shadow a real nested reason beside it; an
                // unknown one must not shadow a known nested reason
                // either (first KNOWN wins, unknown only as fallback).
                string normalized = NormalizeFinishReason(candidate);
                if (normalized == null) continue;
                if (!IsUnknownFinishReason(normalized))
                    return normalized;
                if (firstUnknown == null) firstUnknown = normalized;
            }
            return firstUnknown;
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
            // A CLOSED text-protocol block is complete, not truncated:
            // gateways without [DONE]/finish_reason failed every tool
            // turn at EOF. Accept only when EVERY fence has a closing
            // fence and parseable object body; a second, unclosed
            // fence after a valid first block is still truncation.
            int fenceSearch = 0;
            while (true)
            {
                int fence = text.IndexOf("```omnix_tool", fenceSearch,
                    StringComparison.OrdinalIgnoreCase);
                if (fence < 0) break;
                int bodyStart = text.IndexOf('\n', fence);
                if (bodyStart < 0) return false;
                int close = text.IndexOf("```", bodyStart + 1, StringComparison.Ordinal);
                if (close < 0) return false;
                string body = text.Substring(bodyStart + 1, close - bodyStart - 1).Trim();
                try
                {
                    var parsed = ParseObjectBounded(body);
                    if (!(parsed is JObject)) return false;
                }
                catch { return false; }
                fenceSearch = close + 3;
            }
            if (text.IndexOf("<tool_call>", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            // Unclosed invoke/function_calls/[tool_call]/function/
            // tool_use blocks are truncation, not text: salvaging
            // one executed a write with silently missing arguments.
            foreach (var pair in new[]
                     {
                         Tuple.Create("<function_calls", "</function_calls"),
                         Tuple.Create("<antml:function_calls", "</antml:function_calls"),
                         Tuple.Create("<invoke", "</invoke"),
                         Tuple.Create("<antml:invoke", "</antml:invoke"),
                         Tuple.Create("[tool_call]", "[/tool_call]"),
                         Tuple.Create("<function=", "</function"),
                         Tuple.Create("<tool_use", "</tool_use")
                     })
                if (CountOccurrences(text, pair.Item1) >
                    CountOccurrences(text, pair.Item2))
                    return false;
            if (text.IndexOf("<|tool_call_start|>", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            return true;
        }


        private static int CountOccurrences(string text, string marker)
        {
            int count = 0, at = 0;
            while ((at = text.IndexOf(marker, at,
                       StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                count++;
                at += marker.Length;
            }
            return count;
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
            // Tolerate a raw header value carrying parameters
            // ("text/html; charset=utf-8"): MediaType strips them,
            // but not every caller passes a parsed media type.
            string value = (mediaType ?? "").Trim();
            int semi = value.IndexOf(';');
            if (semi >= 0) value = value.Substring(0, semi).Trim();
            return string.Equals(value, "text/html",
                       StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(value, "application/xhtml+xml",
                       StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Body sniff for endpoints that label an HTML
        /// login/proxy page as application/json (or send no content
        /// type): a JSON/SSE body never starts with a doctype/html
        /// tag, so this cannot misfire on a real provider answer.
        /// Only the head is inspected; the body is never retained.</summary>
        public static bool LooksLikeHtmlBody(string body)
        {
            if (string.IsNullOrEmpty(body)) return false;
            int i = 0;
            while (i < body.Length &&
                   (char.IsWhiteSpace(body[i]) || body[i] == '\uFEFF'))
                i++;
            string head = body.Substring(i,
                Math.Min(64, body.Length - i)).ToLowerInvariant();
            return head.StartsWith("<!doctype html",
                       StringComparison.Ordinal) ||
                   head.StartsWith("<html", StringComparison.Ordinal) &&
                       (head.Length == 5 ||
                        head[5] == ' ' || head[5] == '>' ||
                        head[5] == '\t' || head[5] == '\r' ||
                        head[5] == '\n');
        }

        /// <summary>Category for statuses the mapper does not special-case:
        /// 400 is a rejected request (like 422). Transient 5xx are
        /// provider unavailability — including Anthropic 529
        /// overloaded_error (platform.claude.com/docs/en/api/errors)
        /// and Cloudflare 520-523 origin errors. Deterministic 5xx
        /// (501 not implemented, 505, 511, 525/526 SSL) will fail
        /// identically on resend, so they are provider_http_error:
        /// never retried, never circuit-counted as an outage.</summary>
        public static string CategoryForHttpStatus(int statusCode)
        {
            if (statusCode == 400 || statusCode == 422) return "request_rejected";
            switch (statusCode)
            {
                case 425:
                case 500:
                case 502:
                case 503:
                case 520:
                case 521:
                case 522:
                case 523:
                case 529:
                    return "provider_unavailable";
                default:
                    return "provider_http_error";
            }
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

        /// <summary>How a chat response body must be read, by media
        /// type first: a gateway that streams SSE despite
        /// stream:false (capability probe) or answers NDJSON
        /// chunks must not lose the whole answer to a JSON parse /
        /// SSE line reader that ignores every line. Unknown labels
        /// keep the requested shape (unlabeled SSE keeps working).
        /// Returns "sse", "ndjson" or "json".</summary>
        public static string ClassifyResponseBody(string mediaType,
            bool streamRequested)
        {
            string value = (mediaType ?? "").Trim().ToLowerInvariant();
            int semi = value.IndexOf(';');
            if (semi >= 0) value = value.Substring(0, semi).Trim();
            if (value == "text/event-stream") return "sse";
            if (value.IndexOf("ndjson", StringComparison.Ordinal) >= 0 ||
                value.IndexOf("json-lines", StringComparison.Ordinal) >= 0)
                return "ndjson";
            if (value == "application/json" ||
                value.EndsWith("+json", StringComparison.Ordinal))
                return "json";
            return streamRequested ? "sse" : "json";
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
        private long _attemptStartTicks;
        private long _backoffUntilTicks;

        public StreamProgress()
        {
            _lastChunkTicks = DateTime.UtcNow.Ticks;
            _attemptStartTicks = _lastChunkTicks;
        }

        /// <summary>A retry is a NEW attempt with its own first-token
        /// clock: the previous attempt's wait/backoff must not eat the
        /// 90s bound, and its last keepalive must not mask a stall in
        /// this attempt. SawChunk/SawVisible are NOT reset — retry is
        /// only allowed before any chunk, and generation evidence from
        /// an earlier attempt still vetoes any further resend.</summary>
        public void BeginAttempt()
        {
            long now = DateTime.UtcNow.Ticks;
            System.Threading.Interlocked.Exchange(
                ref _attemptStartTicks, now);
            System.Threading.Interlocked.Exchange(
                ref _lastChunkTicks, now);
            System.Threading.Interlocked.Exchange(
                ref _backoffUntilTicks, 0);
        }

        /// <summary>A scheduled retry backoff is provider-asked
        /// waiting, not a stall: push both watchdog clocks past the
        /// delay so the first-token/stall bounds measure from when
        /// the retry actually sends (BeginAttempt then re-anchors
        /// them at send time). Without this a 65s queue + 30s
        /// Retry-After was killed mid-backoff at the 90s bound and
        /// the earned refill retry never sent.</summary>
        public void BeginBackoff(int delayMs)
        {
            if (delayMs <= 0)
            {
                System.Threading.Interlocked.Exchange(
                    ref _backoffUntilTicks, 0);
                return;
            }
            long until = DateTime.UtcNow.Ticks +
                TimeSpan.FromMilliseconds(delayMs).Ticks;
            System.Threading.Interlocked.Exchange(
                ref _attemptStartTicks, until);
            System.Threading.Interlocked.Exchange(
                ref _lastChunkTicks, until);
            // Explicit backoff state too (net1037 union): the
            // watchdog exempts InBackoff directly, so a future
            // clock change cannot silently re-arm it mid-wait.
            // The 180s round bound still caps the total wait.
            System.Threading.Interlocked.Exchange(
                ref _backoffUntilTicks, until);
        }

        public bool InBackoff
        {
            get
            {
                long until = System.Threading.Interlocked.Read(
                    ref _backoffUntilTicks);
                return until > DateTime.UtcNow.Ticks;
            }
        }

        public long AttemptStartTicks
        {
            get { return System.Threading.Interlocked.Read(
                ref _attemptStartTicks); }
        }

        /// <summary>Records one delta; returns true only for the first
        /// visible (non-empty) delta. Empty string = transport
        /// keepalive (SSE comment): liveness for the stall watchdog,
        /// but no chunk and no generation evidence. Null = a real
        /// reasoning/tool chunk with no visible text: the provider
        /// provably received and is processing the turn.</summary>
        public bool Observe(string part)
        {
            System.Threading.Interlocked.Exchange(ref _lastChunkTicks,
                DateTime.UtcNow.Ticks);
            if (part != null && part.Length == 0) return false;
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

        /// <summary>Retry/fallback is safe only until the provider
        /// emits ANY chunk. Reasoning/tool-only chunks arrive as empty
        /// heartbeat deltas: the model is already generating (and the
        /// attempt is counted), so resending after them duplicates a
        /// billed attempt and can splice a second tool call onto the
        /// first. Visible-only veto was the bug.</summary>
        public bool AllowRetry { get { return !SawChunk; } }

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
                if (SawTerminal)
                {
                    // Trailing error after a complete terminal marker
                    // (gateway keepalive/usage trailer gone wrong) must
                    // not discard the finished response the user
                    // already streamed. The terminal verdict stands.
                    chunk = null;
                    return ProviderStreamEvent.Terminal;
                }
                LastError = "provider streaming error; response body redacted";
                LastErrorStatus = ProviderProtocol.EmbeddedErrorStatus(chunk);
                // Nested/prose Retry-After forms the structured walk
                // misses still ride in the raw chunk text.
                LastRetryAfterSeconds =
                    ProviderProtocol.EmbeddedRetryAfterSeconds(chunk) ??
                    ProviderProtocol.BodyRetryAfterSeconds(data);
                // An error trailer AFTER a clean terminal marker
                // (finish_reason stop / message_stop) must not
                // discard the completed answer — the same error
                // after [DONE] is never even read. Record it, keep
                // the answer; a pre-terminal error still fails.
                if (SawTerminal) return ProviderStreamEvent.Terminal;
                return ProviderStreamEvent.Error;
            }
            // Gemini prompt block: a content-filter terminal, not a
            // stream_error (which counts against availability).
            if (ProviderProtocol.GeminiBlockReason(chunk) != null)
            {
                if (!SawTerminal)
                    FinishReason = ProviderProtocol.FinishContentFilter;
                SawTerminal = true;
                return ProviderStreamEvent.Terminal;
            }
            string finishReason = ProviderProtocol.ExtractFinishReason(chunk);
            // A metadata trailer after the terminal chunk must not
            // overwrite the real finish reason (length -> stop turned
            // a truncated answer into a claimed-complete one).
            if (finishReason != null && !SawTerminal)
                FinishReason = finishReason;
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
            // Gemini promptFeedback.blockReason is handled as a
            // content-filter terminal in Observe, not an error.
            return false;
        }

        // A JSON null / empty array / empty object tool field in a
        // usage trailer is metadata, not payload: SelectToken
        // returns a JValue for null, so != null discarded whole
        // completed answers behind such trailers.
        private static bool HasToolPayload(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null ||
                token.Type == JTokenType.Undefined)
                return false;
            var array = token as JArray;
            if (array != null) return array.Count > 0;
            var obj = token as JObject;
            if (obj != null) return obj.Count > 0;
            return true;
        }

        private static bool HasPayload(JObject chunk)
        {
            if (!string.IsNullOrEmpty(ProviderProtocol.ExtractOpenAiContent(
                    chunk.SelectToken("choices[0].delta.content")))) return true;
            if (!string.IsNullOrEmpty(ProviderProtocol.ExtractOpenAiContent(
                    chunk.SelectToken("choices[0].message.content")))) return true;
            // Reasoning/thinking fragments are payload too: appending
            // them after terminal splices a second generation.
            if (ProviderProtocol.ExtractReasoningText(
                    chunk.SelectToken("choices[0].delta")) != null) return true;
            if (!string.IsNullOrEmpty(ProviderProtocol.SafeString(
                    chunk.SelectToken("delta.thinking")))) return true;
            if (!string.IsNullOrEmpty(ProviderProtocol.SafeString(
                    chunk.SelectToken("message.thinking")))) return true;
            var deltaToolCalls = chunk.SelectToken("choices[0].delta.tool_calls") as JArray;
            if (deltaToolCalls != null && deltaToolCalls.Count > 0) return true;
            if (HasToolPayload(chunk.SelectToken("choices[0].delta.tool_calls"))) return true;
            if (HasToolPayload(chunk.SelectToken("choices[0].delta.function_call"))) return true;
            if (!string.IsNullOrEmpty(ProviderProtocol.SafeString(
                    chunk.SelectToken("choices[0].delta.reasoning_content")))) return true;
            if (HasToolPayload(chunk.SelectToken("choices[0].delta.audio"))) return true;
            if (!string.IsNullOrEmpty(ProviderProtocol.SafeString(chunk.SelectToken("delta.text")))) return true;
            // delta.refusal is appended as visible text by the
            // client; post-terminal it spliced onto a finished
            // answer exactly like post-terminal reasoning did.
            // Whole-body shape beside a terminal marker is payload
            // too: choices[0].message.tool_calls is exactly what the
            // non-streaming parser consumes (net0607).
            if (HasToolPayload(chunk.SelectToken("choices[0].message.tool_calls"))) return true;
            if (HasToolPayload(chunk.SelectToken("choices[0].message.function_call"))) return true;
            if (!string.IsNullOrEmpty(ProviderProtocol.SafeString(
                    chunk.SelectToken("choices[0].delta.refusal")))) return true;
            if (!string.IsNullOrEmpty(ProviderProtocol.SafeString(
                    chunk.SelectToken("choices[0].message.refusal")))) return true;
            if (!string.IsNullOrEmpty(ProviderProtocol.SafeString(
                    chunk.SelectToken("delta.thinking")))) return true;
            if (!string.IsNullOrEmpty(ProviderProtocol.SafeString(
                    chunk.SelectToken("content_block.thinking")))) return true;
            if (!string.IsNullOrEmpty(ProviderProtocol.SafeString(chunk.SelectToken("delta.partial_json")))) return true;
            if (string.Equals(ProviderProtocol.SafeString(chunk.SelectToken("content_block.type")),
                    "tool_use", StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.IsNullOrEmpty(ProviderProtocol.SafeString(
                    chunk.SelectToken("content_block.text")))) return true;
            if (!string.IsNullOrEmpty(ProviderProtocol.SafeString(chunk.SelectToken("message.content")))) return true;
            // Reasoning/thinking after a terminal marker is payload
            // too, not a metadata trailer.
            if (!string.IsNullOrEmpty(ProviderProtocol.ExtractReasoningText(
                    chunk.SelectToken("choices[0].delta")))) return true;
            if (!string.IsNullOrEmpty(ProviderProtocol.ExtractReasoningText(
                    chunk.SelectToken("choices[0].message")))) return true;
            if (!string.IsNullOrEmpty(ProviderProtocol.SafeString(
                    chunk.SelectToken("delta.thinking")))) return true;
            if (!string.IsNullOrEmpty(ProviderProtocol.SafeString(
                    chunk.SelectToken("content_block.thinking")))) return true;
            if (HasToolPayload(chunk.SelectToken("message.tool_calls"))) return true;
            if (ProviderProtocol.ParseGeminiText(chunk).Length > 0) return true;
            // Gemini thought parts are reasoning payload (ParseGeminiText
            // deliberately skips them for display).
            if (HasToolPayload(chunk.SelectToken("message.tool_calls"))) return true;
            if (!string.IsNullOrEmpty(ProviderProtocol.SafeString(
                    chunk.SelectToken("delta.signature")))) return true;
            var geminiParts = chunk.SelectToken(
                "candidates[0].content.parts") as JArray;
            if (geminiParts != null)
                foreach (var part in geminiParts.OfType<JObject>())
                    if (ProviderProtocol.SafeBool(part["thought"]) == true &&
                        !string.IsNullOrEmpty(
                            ProviderProtocol.SafeString(part["text"])))
                        return true;
            return ProviderProtocol.ParseGeminiFunctionCalls(chunk).Count > 0;
        }

        private static bool IsTerminalChunk(JObject chunk)
        {
            if (string.Equals(ProviderProtocol.SafeString(chunk["type"]), "message_stop", StringComparison.OrdinalIgnoreCase))
                return true; // Anthropic
            // Anthropic message_delta carries stop_reason but is not
            // terminal: message_stop follows (usage may ride between).
            // Treating it as terminal made message_stop a
            // post-terminal violation and discarded the answer.
            if (string.Equals(ProviderProtocol.SafeString(chunk["type"]), "message_delta", StringComparison.OrdinalIgnoreCase))
                return false;
            if (ProviderProtocol.SafeBool(chunk["done"]) == true)
                return true; // Ollama NDJSON
            // OpenAI-compatible, including weak gateways that nest
            // finish_reason inside delta/message. Normalized, not raw
            // non-whitespace: a literal "null"/"none" finish_reason
            // on every chunk is absence, and treating it as terminal
            // made the next real chunk a post-terminal violation.
            // ExtractFinishReason covers every dialect's field.
            return ProviderProtocol.ExtractFinishReason(chunk) != null;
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
