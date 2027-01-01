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

        /// <summary>Canonical text-transport envelope, appended to
        /// the system prompt whenever a turn runs WITHOUT native
        /// functions (capability evidence, forced repair, or a
        /// provider rejecting native schemas mid-turn). The base
        /// prompt states both transports conditionally, but a weak
        /// model cannot be trusted to notice the functions vanished
        /// and switch formats by itself — it kept emitting native
        /// function syntax / bare args as text. This tail notice is
        /// the single unambiguous instruction for such a turn and
        /// must stay byte-identical everywhere it is used.</summary>
        public const string TextTransportNotice =
            "\nTOOL TRANSPORT THIS TURN: no native functions are " +
            "offered. To call a tool, reply with ONLY one fenced " +
            "block and no prose:\n```omnix_tool\n" +
            "{\"tool\":\"<tool name>\",\"args\":{...}}\n```\n" +
            "Replace <tool name> and ... with real values; args " +
            "is one JSON object, double-quoted keys/strings, no " +
            "placeholders. Shorthand like name {a,b} elsewhere " +
            "means that tool's args only: put it inside \"args\", " +
            "never send it bare, and never use a dotted " +
            "capability id as the tool name.";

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

        /// <summary>Top-level array of chunk objects (Gemini
        /// streamGenerateContent without alt=sse returns exactly
        /// this, application/json). Null when the body is not an
        /// array; throws on a non-object/oversized array so it stays
        /// a malformed response, never silently dropped.</summary>
        public static List<JObject> ParseChunkArrayBounded(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            string trimmed = json.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            if (!trimmed.StartsWith("[", StringComparison.Ordinal))
                return null;
            var array = ParseTokenBounded(json) as JArray;
            if (array == null || array.Count > 4096)
                throw new JsonReaderException(
                    "provider returned an over-sized JSON array");
            var chunks = new List<JObject>();
            foreach (JToken element in array)
            {
                var chunk = element as JObject;
                if (chunk == null)
                    throw new JsonReaderException(
                        "provider returned a JSON array of non-objects");
                chunks.Add(chunk);
            }
            return chunks;
        }

        /// <summary>Any JSON value with the same depth/trailing caps as
        /// ParseObjectBounded (some catalogs are a top-level array).</summary>
        public static JToken ParseTokenBounded(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new JsonReaderException("provider returned an empty JSON body");
            // BOM may sit after proxy-prepended whitespace, not only
            // at index 0; strip any leading whitespace/BOM run.
            int start = 0;
            while (start < json.Length &&
                   (char.IsWhiteSpace(json[start]) || json[start] == '\uFEFF'))
                start++;
            if (start >= json.Length)
                throw new JsonReaderException("provider returned an empty JSON body");
            if (start > 0) json = json.Substring(start);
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

        /// <summary>Model-catalog root: the standard object shape, or
        /// a bare top-level array from weak compatible servers
        /// ([{"id":...}] / ["m1","m2"]) wrapped as {data:[...]} so
        /// one catalog path reads both. Anything else is malformed.</summary>
        public static JObject ParseCatalogRoot(string json)
        {
            var token = ParseTokenBounded(json);
            // {value} root is the same catalog, sole or
            // beside an id/object marker:
            // {value:{data:[...]},object:"list"} read as
            // an empty catalog (and lost has_more/
            // last_id/nextPageToken cursors) beside real
            // models. A genuine data/models/result array
            // or an error beside the value field stays
            // authoritative and is never replaced by it.
            for (int depth = 0; depth < 4; depth++)
            {
                var wrapped = token as JObject;
                if (wrapped == null ||
                    !(wrapped["value"] is JObject ||
                      wrapped["value"] is JArray) ||
                    wrapped["data"] != null ||
                    wrapped["models"] != null ||
                    wrapped["result"] != null ||
                    wrapped["error"] != null ||
                    wrapped["errors"] != null)
                    break;
                token = wrapped["value"];
            }
            var root = token as JObject;
            if (root != null) return root;
            var array = token as JArray;
            if (array != null) return new JObject { { "data", array } };
            throw new JsonReaderException(
                "provider returned a model catalog that is not an object or array");
        }

        /// <summary>String value of a token, or null when it is not a JSON
        /// string. A bare (string) cast throws on objects/arrays/numbers a
        /// malformed gateway may send where text was expected.</summary>
        public static string SafeString(JToken token)
        {
            return token != null && token.Type == JTokenType.String
                ? (string)token : null;
        }

        // A scalar field wrapped as {value: "..."} (weak
        // gateway re-serialisation, the same container usage
        // counts and Gemini call names already unwrap) is the
        // same type/name/id; reading only the bare string
        // leaked wrapped reasoning as assistant text and
        // dropped wrapped tool calls. Bounded nesting.
        public static string ScalarText(JToken token)
        {
            return ScalarText(token, 0);
        }

        // A container wrapped as {value: <container>} is
        // the same container (usage object, method list,
        // catalog array); bounded nesting, scalar values
        // are returned as-is for the caller to classify.
        internal static JToken UnwrapValue(JToken token)
        {
            for (int depth = 0; depth < 4; depth++)
            {
                var wrapped = token as JObject;
                if (wrapped == null ||
                    wrapped["value"] == null)
                    break;
                token = wrapped["value"];
            }
            return token;
        }

        // {value}-safe container navigation: a wrapped
        // choices/delta/tool_calls/content_block is the
        // same container; SelectToken paths die on the
        // wrapper intermediate and dropped the call.
        internal static JObject ValueObject(JToken token)
        {
            return UnwrapValue(token) as JObject;
        }

        internal static JArray ValueArray(JToken token)
        {
            return UnwrapValue(token) as JArray;
        }

        // Sole-{value} navigation: unwrap only a wrapper
        // carrying nothing else, so a genuine object with
        // a "value" field beside its real fields (a part,
        // a choice) is never replaced by that field.
        internal static JObject NavObject(JToken token)
        {
            for (int depth = 0; depth < 4; depth++)
            {
                var obj = token as JObject;
                if (obj == null || obj.Count != 1 ||
                    !(obj["value"] is JObject))
                    return obj;
                token = obj["value"];
            }
            return token as JObject;
        }

        internal static JArray NavArray(JToken token)
        {
            for (int depth = 0; depth < 4; depth++)
            {
                var obj = token as JObject;
                if (obj == null || obj.Count != 1 ||
                    !(obj["value"] is JArray))
                    break;
                token = obj["value"];
            }
            return token as JArray;
        }

        // Catalog entry in {value:{id/name:...}} form,
        // sole or beside an object/id marker: sole-only
        // NavObject left the wrapper as the entry, its
        // id/name/architecture hidden inside, and the
        // model was dropped. An entry carrying its own
        // id/name beside a value field is genuine and
        // is never replaced by that field.
        internal static JObject CatalogEntryObject(JToken token)
        {
            for (int depth = 0; depth < 4; depth++)
            {
                var obj = NavObject(token);
                if (obj == null) return null;
                var inner = obj["value"] as JObject;
                if (inner == null) return obj;
                // Outer identity wins only for the field
                // it actually carries: {id:"x",value:
                // {name:"models/g"}} is a wrapped Gemini
                // entry beside a marker id, while
                // {id:"real",value:{id:"fake"}} is a
                // genuine entry with a value field.
                bool outerIdentity =
                    (obj["id"] != null && inner["id"] != null) ||
                    (obj["name"] != null &&
                     inner["name"] != null) ||
                    (inner["id"] == null &&
                     inner["name"] == null);
                if (outerIdentity) return obj;
                token = inner;
            }
            return token as JObject;
        }

        // Gemini prompt-block reason in any container:
        // promptFeedback itself {value}-wrapped died on
        // the SelectToken path and the terminal refusal
        // read as a live chunk / empty response.
        internal static string GeminiBlockReason(JObject chunk)
        {
            if (chunk == null) return null;
            foreach (string key in new[]
                     { "promptFeedback", "prompt_feedback" })
            {
                var feedback = NavObject(chunk[key]) ??
                    ValueObject(chunk[key]);
                if (feedback == null) continue;
                string block = ScalarText(
                    feedback["blockReason"]) ??
                    ScalarText(feedback["block_reason"]);
                // BLOCK_REASON_UNSPECIFIED is a placeholder,
                // not a block verdict.
                if (!string.IsNullOrWhiteSpace(block) &&
                    !string.Equals(block.Trim(),
                        "BLOCK_REASON_UNSPECIFIED",
                        StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(block.Trim(), "UNSPECIFIED",
                        StringComparison.OrdinalIgnoreCase))
                    return block;
            }
            return null;
        }

        private static string ScalarText(JToken token, int depth)
        {
            string text = SafeString(token);
            if (text != null || depth > 4) return text;
            var wrapped = token as JObject;
            return wrapped == null ? null
                : ScalarText(wrapped["value"], depth + 1);
        }

        public static int? SafeInt(JToken token)
        {
            // A {value:2} streaming tool index is the same
            // index; reading it null merged parallel calls
            // into the most-recent accumulator. A wrapped
            // STRING ({value:"2"}) stays strict-null: the
            // wrapper is a typed container, and quoting
            // inside it is wrong-typed data (net2237d26),
            // unlike a bare quoted index from weak gateways.
            bool wrapped = token is JObject;
            token = UnwrapValue(token);
            if (wrapped && token != null &&
                token.Type == JTokenType.String) return null;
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
            // A {value:true} wrapper is the same boolean.
            token = UnwrapValue(token);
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
        // Usage count in any serialisation: a string count
        // ("prompt_tokens":"100") is the same spend; reading
        // only the numeric form reported it as zero. Negative
        // or fractional strings stay null, like SafeTokenCount.
        private static int? UsageCount(JToken token)
        {
            int? value = SafeTokenCount(token);
            if (value.HasValue) return value;
            // A count as a one-item array ([5]) is the same
            // spend without its wrapper, like usage itself.
            var countArray = token as JArray;
            if (countArray != null)
                return countArray.Count > 0
                    ? UsageCount(countArray[0]) : (int?)null;
            // A count wrapped as {value}/{count}/{total} is
            // the same spend; reading only the bare number
            // reported it as zero. The inner value still
            // passes every fractional/negative guard below.
            var wrapped = token as JObject;
            if (wrapped != null)
            {
                foreach (string field in
                         new[] { "value", "count", "total" })
                {
                    int? inner = UsageCount(wrapped[field]);
                    if (inner.HasValue) return inner;
                }
                return null;
            }
            string text = SafeString(token);
            if (text == null) return null;
            text = text.Trim();
            // Persian/Arabic-Indic digits are the same count
            // in the user's own numerals; ASCII-only reading
            // reported that spend as zero.
            var digitSb = new StringBuilder(text.Length);
            foreach (char ch in text)
                digitSb.Append(
                    ch >= '\u06F0' && ch <= '\u06F9'
                        ? (char)('0' + ch - '\u06F0')
                    : ch >= '\u0660' && ch <= '\u0669'
                        ? (char)('0' + ch - '\u0660')
                    : ch);
            text = digitSb.ToString();
            if (text.StartsWith("+", StringComparison.Ordinal))
                text = text.Substring(1);
            // Scientific notation ("1.2e3") is the same count;
            // only an integral, non-negative value qualifies,
            // fractional/negative forms stay null.
            if (text.IndexOf('e') >= 0 || text.IndexOf('E') >= 0)
            {
                double sci;
                bool shape = text.Length > 0 &&
                    text.All(ch => char.IsDigit(ch) || ch == '.' ||
                                   ch == 'e' || ch == 'E' ||
                                   ch == '+' || ch == '-');
                if (!shape || !double.TryParse(text,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo
                            .InvariantCulture, out sci) ||
                    double.IsNaN(sci) || double.IsInfinity(sci) ||
                    sci < 0 || sci != Math.Floor(sci) ||
                    sci > int.MaxValue)
                    return null;
                return (int)sci;
            }
            // Integral float string ("300.0") is the same
            // count SafeInt accepts in numeric form;
            // fractional stays null.
            int dot = text.IndexOf('.');
            if (dot >= 0)
            {
                string fraction = text.Substring(dot + 1);
                if (fraction.Length == 0 ||
                    fraction.Trim('0').Length > 0)
                    return null;
                text = text.Substring(0, dot);
            }
            // Thousands-grouped string ("1,000") is the same
            // count; only strict 3-digit groups qualify, so
            // an ambiguous decimal comma ("1,5") stays null.
            if (text.IndexOf(',') >= 0)
            {
                string[] groups = text.Split(',');
                for (int i = 0; i < groups.Length; i++)
                    if (groups[i].Length != (i == 0
                            ? groups[i].Length : 3) ||
                        groups[i].Length == 0 || groups[i].Length > 3 ||
                        !groups[i].All(char.IsDigit))
                        return null;
                text = string.Concat(groups);
            }
            int parsed;
            if (text.Length > 0 && text.All(char.IsDigit) &&
                int.TryParse(text, out parsed))
                return parsed;
            return null;
        }

        public static void ExtractUsage(JObject root,
            out int? promptTokens, out int? completionTokens)
        {
            promptTokens = null;
            completionTokens = null;
            if (root == null) return;
            // The same usage object nested under response/data/
            // result/message is the same spend; reading only the
            // top level (plus response.usage paths) reported
            // data/message/Gemini-under-response usage as zero.
            var candidates = new List<JObject>(
                WrapperRoots(root, true));
            // Usage nested under choices[].message (or
            // the choice/candidate/output item itself)
            // is the same spend weak gateways report
            // there instead of at the top level; reading
            // only wrapper roots reported it as zero.
            // Appended after the wrapper roots, so a
            // top-level usage stays authoritative and
            // the nested copy never double-counts.
            foreach (JObject wrapper in
                     new List<JObject>(candidates))
                foreach (JObject item in
                         ChoiceLikeItems(wrapper))
                {
                    candidates.Add(item);
                    // candidates[].content carries the same
                    // usageMetadata nest message/delta do.
                    foreach (string nestKey in new[]
                             { "message", "delta", "content" })
                    {
                        var nest = NavObject(item[nestKey]);
                        if (nest != null) candidates.Add(nest);
                        // Non-sole {value:{usage:...},role}
                        // message: the inner body beside
                        // its role is the same spend.
                        var nestInner = ValueObject(item[nestKey]);
                        if (nestInner != null &&
                            !object.ReferenceEquals(
                                nestInner, nest))
                            candidates.Add(nestInner);
                        var nestArray = NavArray(item[nestKey]);
                        if (nestArray != null)
                            candidates.AddRange(nestArray
                                .Take(4).Select(NavObject)
                                .Where(o => o != null));
                    }
                }
            // Usage under metadata/meta/x_groq (gateway spend
            // envelope) is the same spend; appended after
            // the wrapper roots so top-level usage wins.
            foreach (JObject wrapper in
                     new List<JObject>(candidates))
                foreach (string metaKey in new[]
                         { "metadata", "meta", "x_groq" })
                {
                    var meta = NavObject(wrapper[metaKey]);
                    if (meta != null) candidates.Add(meta);
                    var metaInner = ValueObject(wrapper[metaKey]);
                    if (metaInner != null &&
                        !object.ReferenceEquals(metaInner, meta))
                        candidates.Add(metaInner);
                }
            foreach (JObject candidate in candidates)
            {
                int? p, c;
                ExtractUsageSingle(candidate, out p, out c);
                if (promptTokens == null) promptTokens = p;
                if (completionTokens == null) completionTokens = c;
                if (promptTokens.HasValue &&
                    completionTokens.HasValue) break;
            }
        }

        private static void ExtractUsageSingle(JObject root,
            out int? promptTokens, out int? completionTokens)
        {
            promptTokens = null;
            completionTokens = null;
            // A side summed from only some of its components
            // (thoughts without candidates, prompt without
            // toolUse, input without cache) is a lower bound,
            // not the exact side; the total derivation below
            // needs to know which sides are partial.
            bool promptPartial = false;
            bool completionPartial = false;
            // The primary prompt component (prompt_tokens /
            // promptTokenCount / input_tokens) present means
            // the prompt side is anchored: a remainder over
            // a thoughts-only completion is the missing
            // candidates, not toolUse/cache.
            bool promptPrimaryPresent = false;
            if (root == null) return;
            // Usage wrapped as {value:{...}} is the same
            // spend; path-only reading reported it as zero.
            // Only an object/array value unwraps, so a
            // scalar value beside real fields changes
            // nothing.
            foreach (string usageKey in new[]
                     { "usage", "usageMetadata",
                       "usage_metadata" })
            {
                JToken unwrapped = UnwrapValue(root[usageKey]);
                if ((unwrapped is JObject ||
                     unwrapped is JArray) &&
                    !object.ReferenceEquals(
                        unwrapped, root[usageKey]))
                {
                    root = (JObject)root.DeepClone();
                    root[usageKey] = unwrapped.DeepClone();
                }
            }
            // Usage {value:{...}} under response/message
            // is the same spend as at the root; only the
            // root containers unwrapped above, so a
            // Responses/message_start event reported zero.
            foreach (string nestKey in new[]
                     { "response", "message" })
            {
                var nest = root[nestKey] as JObject;
                if (nest == null) continue;
                foreach (string usageKey in new[]
                         { "usage", "usageMetadata",
                           "usage_metadata" })
                {
                    JToken unwrapped =
                        UnwrapValue(nest[usageKey]);
                    if ((unwrapped is JObject ||
                         unwrapped is JArray) &&
                        !object.ReferenceEquals(
                            unwrapped, nest[usageKey]))
                    {
                        root = (JObject)root.DeepClone();
                        ((JObject)root[nestKey])[usageKey] =
                            unwrapped.DeepClone();
                        nest = (JObject)root[nestKey];
                    }
                }
            }
            // Usage as a one-item array is the same object
            // without its wrapper -- for usageMetadata /
            // usage_metadata exactly as for usage.
            foreach (string usageKey in new[]
                     { "usage", "usageMetadata",
                       "usage_metadata" })
            {
                var usageArray = root[usageKey] as JArray;
                if (usageArray == null) continue;
                var first = usageArray.OfType<JObject>()
                    .FirstOrDefault();
                if (first == null) continue;
                root = (JObject)root.DeepClone();
                root[usageKey] = first.DeepClone();
            }
            // Responses-API completed event nests the same
            // usage under response.usage.
            // camelCase promptTokens (JS gateways) is the
            // same field in its other spelling.
            promptTokens = UsageCount(root.SelectToken("usage.prompt_tokens")) ??
                UsageCount(root.SelectToken("usage.promptTokens")) ??
                UsageCount(root.SelectToken(
                    "response.usage.prompt_tokens")) ??
                UsageCount(root.SelectToken(
                    "response.usage.promptTokens")) ??
                UsageCount(root["prompt_eval_count"]) ??
                // llama.cpp timings is the only spend when
                // usage is absent (prompt_n/predicted_n).
                UsageCount(root.SelectToken("timings.prompt_n")) ??
                // Cohere v2 usage.tokens (actual) over
                // usage.billed_units, v1 meta.tokens /
                // meta.billed_units (meta is a candidate
                // root above): unread, Cohere spend was 0.
                UsageCount(root.SelectToken(
                    "usage.tokens.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "tokens.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "usage.billed_units.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "billed_units.input_tokens")) ??
                // Short tokens{input,output} spelling of the
                // same Cohere spend (weak gateways drop the
                // _tokens suffix): unread, it reported zero.
                UsageCount(root.SelectToken(
                    "usage.tokens.input")) ??
                UsageCount(root.SelectToken(
                    "tokens.input")) ??
                UsageCount(root.SelectToken(
                    "usage.billed_units.input")) ??
                UsageCount(root.SelectToken(
                    "billed_units.input")) ??
                // Credits-metered gateways nest the same
                // token spend under credits{...} (object
                // only: a scalar credits is money, never
                // tokens); unread, it reported zero.
                UsageCount(root.SelectToken(
                    "usage.credits.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "credits.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "usage.credits.input")) ??
                UsageCount(root.SelectToken(
                    "credits.input")) ??
                UsageCount(root.SelectToken(
                    "usage.credits.prompt")) ??
                UsageCount(root.SelectToken(
                    "credits.prompt")) ??
                // Points-metered gateways nest the same
                // token spend under points{...} (object
                // only: scalar points are a balance, never
                // tokens); unread, it reported zero. A
                // cost object counts only its explicitly
                // token-named fields: bare cost input/output
                // is money and must never read as tokens.
                UsageCount(root.SelectToken(
                    "usage.points.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "points.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "usage.points.input")) ??
                UsageCount(root.SelectToken(
                    "points.input")) ??
                UsageCount(root.SelectToken(
                    "usage.points.prompt")) ??
                UsageCount(root.SelectToken(
                    "points.prompt")) ??
                UsageCount(root.SelectToken(
                    "usage.cost.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "cost.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "usage.cost.prompt_tokens")) ??
                UsageCount(root.SelectToken(
                    "cost.prompt_tokens")) ??
                // Quota/allowance objects count only their
                // explicitly token-named fields (like cost):
                // bare quota/allowance input/output is a
                // limit or remaining balance, never spend,
                // and a scalar quota/allowance is a balance.
                UsageCount(root.SelectToken(
                    "usage.quota.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "quota.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "usage.quota.prompt_tokens")) ??
                UsageCount(root.SelectToken(
                    "quota.prompt_tokens")) ??
                UsageCount(root.SelectToken(
                    "usage.allowance.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "allowance.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "usage.allowance.prompt_tokens")) ??
                UsageCount(root.SelectToken(
                    "allowance.prompt_tokens")) ??
                // Balance/wallet objects count only their
                // explicitly token-named fields (like
                // quota): bare balance/wallet input/output
                // is money or remaining credit, never
                // spend, and a scalar balance/wallet is
                // money.
                UsageCount(root.SelectToken(
                    "usage.balance.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "balance.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "usage.balance.prompt_tokens")) ??
                UsageCount(root.SelectToken(
                    "balance.prompt_tokens")) ??
                UsageCount(root.SelectToken(
                    "usage.wallet.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "wallet.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "usage.wallet.prompt_tokens")) ??
                UsageCount(root.SelectToken(
                    "wallet.prompt_tokens")) ??
                // Budget/billing objects count only their
                // explicitly token-named fields (like
                // balance): bare budget/billing
                // input/output is a limit or money, never
                // spend, and a scalar is money.
                UsageCount(root.SelectToken(
                    "usage.budget.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "budget.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "usage.budget.prompt_tokens")) ??
                UsageCount(root.SelectToken(
                    "budget.prompt_tokens")) ??
                UsageCount(root.SelectToken(
                    "usage.billing.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "billing.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "usage.billing.prompt_tokens")) ??
                UsageCount(root.SelectToken(
                    "billing.prompt_tokens")) ??
                // Meter/invoice objects count only their
                // explicitly token-named fields (like
                // billing): bare meter/invoice
                // input/output is a reading or money,
                // never spend, and a scalar is a
                // reading/money.
                UsageCount(root.SelectToken(
                    "usage.meter.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "meter.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "usage.meter.prompt_tokens")) ??
                UsageCount(root.SelectToken(
                    "meter.prompt_tokens")) ??
                UsageCount(root.SelectToken(
                    "usage.invoice.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "invoice.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "usage.invoice.prompt_tokens")) ??
                UsageCount(root.SelectToken(
                    "invoice.prompt_tokens")) ??
                // Statement/receipt objects count only
                // their explicitly token-named fields
                // (like invoice): bare statement/receipt
                // input/output is money, never spend,
                // and a scalar is money.
                UsageCount(root.SelectToken(
                    "usage.statement.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "statement.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "usage.statement.prompt_tokens")) ??
                UsageCount(root.SelectToken(
                    "statement.prompt_tokens")) ??
                UsageCount(root.SelectToken(
                    "usage.receipt.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "receipt.input_tokens")) ??
                UsageCount(root.SelectToken(
                    "usage.receipt.prompt_tokens")) ??
                UsageCount(root.SelectToken(
                    "receipt.prompt_tokens")) ??
                // Replicate metrics / watsonx spell input
                // spend input_token_count (under metrics or
                // usage); unread, it reported zero.
                UsageCount(root.SelectToken(
                    "usage.input_token_count")) ??
                UsageCount(root.SelectToken(
                    "metrics.input_token_count")) ??
                UsageCount(root["input_token_count"]) ??
                // Short/abbreviated shape usage{input,prompt,in}
                // is the same spend with the _tokens suffix
                // dropped entirely (weak gateways); unread, it
                // reported zero. Only under usage/response.usage
                // (a bare top-level input is request echo, not
                // spend) and after every canonical spelling, so
                // prompt_tokens stays authoritative.
                UsageCount(root.SelectToken("usage.input")) ??
                UsageCount(root.SelectToken("usage.prompt")) ??
                UsageCount(root.SelectToken("usage.in")) ??
                UsageCount(root.SelectToken(
                    "response.usage.input")) ??
                UsageCount(root.SelectToken(
                    "response.usage.prompt")) ??
                UsageCount(root.SelectToken(
                    "response.usage.in"));
            promptPrimaryPresent = promptTokens.HasValue;
            if (promptTokens == null)
            {
                // Gemini toolUsePromptTokenCount is input spend
                // outside promptTokenCount (cachedContentTokenCount
                // is a subset of it and is never added again).
                // Snake_case usage_metadata is the same
                // protobuf message in its other JSON spelling.
                int? geminiPrompt = UsageCount(
                    root.SelectToken("usageMetadata.promptTokenCount")) ??
                    UsageCount(root.SelectToken(
                        "usage_metadata.prompt_token_count"));
                int? toolUsePrompt = UsageCount(
                    root.SelectToken("usageMetadata.toolUsePromptTokenCount")) ??
                    UsageCount(root.SelectToken(
                        "usage_metadata.tool_use_prompt_token_count"));
                if (geminiPrompt.HasValue || toolUsePrompt.HasValue)
                {
                    promptTokens = (int)Math.Min(int.MaxValue,
                        (long)(geminiPrompt ?? 0) + (toolUsePrompt ?? 0));
                    promptPartial = !geminiPrompt.HasValue ||
                        !toolUsePrompt.HasValue;
                    promptPrimaryPresent =
                        geminiPrompt.HasValue;
                }
                else
                {
                    // Gemini Interactions usage: total_input_tokens
                    // EXCLUDES total_tool_use_tokens (both billed
                    // as input; total_cached_tokens is a subset,
                    // never added). Unread, the call reported
                    // zero prompt spend.
                    int? interactionsInput = UsageCount(
                        root.SelectToken(
                            "usage.total_input_tokens")) ??
                        UsageCount(root.SelectToken(
                            "usage.totalInputTokens"));
                    int? interactionsToolUse = UsageCount(
                        root.SelectToken(
                            "usage.total_tool_use_tokens")) ??
                        UsageCount(root.SelectToken(
                            "usage.totalToolUseTokens"));
                    if (interactionsInput.HasValue ||
                        interactionsToolUse.HasValue)
                    {
                        promptTokens = (int)Math.Min(
                            int.MaxValue,
                            (long)(interactionsInput ?? 0) +
                            (interactionsToolUse ?? 0));
                        promptPartial =
                            !interactionsInput.HasValue ||
                            !interactionsToolUse.HasValue;
                        promptPrimaryPresent =
                            interactionsInput.HasValue;
                    }
                }
            }
            if (promptTokens == null || promptTokens.Value == 0)
            {
                // Anthropic input_tokens EXCLUDES cache read/creation
                // tokens (unlike OpenAI cached_tokens, a subset of
                // prompt_tokens): reading it alone under-reports the
                // whole cached prefix as free.
                int? input = UsageCount(root.SelectToken("usage.input_tokens")) ??
                    UsageCount(root.SelectToken("usage.inputTokens")) ??
                    UsageCount(root.SelectToken("message.usage.input_tokens")) ??
                    UsageCount(root.SelectToken(
                        "response.usage.input_tokens")) ??
                    UsageCount(root.SelectToken(
                        "response.usage.inputTokens"));
                // Bedrock Converse cacheRead/cacheWrite
                // InputTokens are the same excluded-from-
                // inputTokens cache spend in camelCase.
                int? cacheRead = UsageCount(root.SelectToken(
                        "usage.cache_read_input_tokens")) ??
                    UsageCount(root.SelectToken(
                        "usage.cacheReadInputTokens")) ??
                    UsageCount(root.SelectToken(
                        "message.usage.cache_read_input_tokens")) ??
                    UsageCount(root.SelectToken(
                        "response.usage.cache_read_input_tokens"));
                int? cacheCreation = UsageCount(root.SelectToken(
                        "usage.cache_creation_input_tokens")) ??
                    UsageCount(root.SelectToken(
                        "usage.cacheWriteInputTokens")) ??
                    UsageCount(root.SelectToken(
                        "message.usage.cache_creation_input_tokens")) ??
                    UsageCount(root.SelectToken(
                        "response.usage.cache_creation_input_tokens"));
                if (cacheCreation == null)
                {
                    // Breakdown-only shape (no flat total):
                    // cache_creation.ephemeral_5m/1h_input_tokens
                    // is the same spend split by TTL; reading
                    // only the flat field reported it as free.
                    // Never added beside the flat total (that
                    // would double-count the same tokens).
                    // response.usage breakdown is the same
                    // spend (the flat response fields above
                    // already read it); missing it let the
                    // partial root pass shadow the fuller
                    // response candidate and report cache
                    // creation as free. cache_creation
                    // wrapped as {value:{...}} likewise.
                    int? ephemeral5m = UsageCount(root.SelectToken(
                            "usage.cache_creation.ephemeral_5m_input_tokens")) ??
                        UsageCount(root.SelectToken(
                            "message.usage.cache_creation.ephemeral_5m_input_tokens")) ??
                        UsageCount(root.SelectToken(
                            "response.usage.cache_creation.ephemeral_5m_input_tokens")) ??
                        UsageCount(root.SelectToken(
                            "usage.cache_creation.value.ephemeral_5m_input_tokens")) ??
                        UsageCount(root.SelectToken(
                            "message.usage.cache_creation.value.ephemeral_5m_input_tokens")) ??
                        UsageCount(root.SelectToken(
                            "response.usage.cache_creation.value.ephemeral_5m_input_tokens"));
                    int? ephemeral1h = UsageCount(root.SelectToken(
                            "usage.cache_creation.ephemeral_1h_input_tokens")) ??
                        UsageCount(root.SelectToken(
                            "message.usage.cache_creation.ephemeral_1h_input_tokens")) ??
                        UsageCount(root.SelectToken(
                            "response.usage.cache_creation.ephemeral_1h_input_tokens")) ??
                        UsageCount(root.SelectToken(
                            "usage.cache_creation.value.ephemeral_1h_input_tokens")) ??
                        UsageCount(root.SelectToken(
                            "message.usage.cache_creation.value.ephemeral_1h_input_tokens")) ??
                        UsageCount(root.SelectToken(
                            "response.usage.cache_creation.value.ephemeral_1h_input_tokens"));
                    if (ephemeral5m.HasValue || ephemeral1h.HasValue)
                        cacheCreation = (int)Math.Min(int.MaxValue,
                            (long)(ephemeral5m ?? 0) +
                            (ephemeral1h ?? 0));
                }
                if ((input.HasValue || cacheRead.HasValue ||
                    cacheCreation.HasValue) &&
                    (promptTokens == null ||
                     (long)(input ?? 0) + (cacheRead ?? 0) +
                        (cacheCreation ?? 0) > 0))
                {
                    promptTokens = (int)Math.Min(int.MaxValue,
                        (long)(input ?? 0) + (cacheRead ?? 0) +
                        (cacheCreation ?? 0));
                    promptPartial = !input.HasValue ||
                        !cacheRead.HasValue ||
                        !cacheCreation.HasValue;
                    promptPrimaryPresent = input.HasValue;
                }
            }
            completionTokens = UsageCount(root.SelectToken("usage.completion_tokens")) ??
                UsageCount(root.SelectToken("usage.completionTokens")) ??
                UsageCount(root.SelectToken(
                    "response.usage.completion_tokens")) ??
                UsageCount(root.SelectToken(
                    "response.usage.completionTokens")) ??
                UsageCount(root.SelectToken("usage.output_tokens")) ??
                UsageCount(root.SelectToken("usage.outputTokens")) ??
                UsageCount(root.SelectToken("message.usage.output_tokens")) ??
                UsageCount(root.SelectToken(
                    "response.usage.output_tokens")) ??
                UsageCount(root.SelectToken(
                    "response.usage.outputTokens")) ??
                UsageCount(root["eval_count"]) ??
                UsageCount(root.SelectToken(
                    "timings.predicted_n")) ??
                UsageCount(root.SelectToken(
                    "usage.tokens.output_tokens")) ??
                UsageCount(root.SelectToken(
                    "tokens.output_tokens")) ??
                UsageCount(root.SelectToken(
                    "usage.billed_units.output_tokens")) ??
                UsageCount(root.SelectToken(
                    "billed_units.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "usage.tokens.output")) ??
                    UsageCount(root.SelectToken(
                        "tokens.output")) ??
                    UsageCount(root.SelectToken(
                        "usage.billed_units.output")) ??
                    UsageCount(root.SelectToken(
                        "billed_units.output")) ??
                    // Credits object, completion side
                    // (same rule as the prompt side).
                    UsageCount(root.SelectToken(
                        "usage.credits.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "credits.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "usage.credits.output")) ??
                    UsageCount(root.SelectToken(
                        "credits.output")) ??
                    UsageCount(root.SelectToken(
                        "usage.credits.completion")) ??
                    UsageCount(root.SelectToken(
                        "credits.completion")) ??
                    // Points/cost object, completion side
                    // (same rules as the prompt side).
                    UsageCount(root.SelectToken(
                        "usage.points.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "points.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "usage.points.output")) ??
                    UsageCount(root.SelectToken(
                        "points.output")) ??
                    UsageCount(root.SelectToken(
                        "usage.points.completion")) ??
                    UsageCount(root.SelectToken(
                        "points.completion")) ??
                    UsageCount(root.SelectToken(
                        "usage.cost.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "cost.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "usage.cost.completion_tokens")) ??
                    UsageCount(root.SelectToken(
                        "cost.completion_tokens")) ??
                    // Quota/allowance object, completion
                    // side (same token-named-only rule).
                    UsageCount(root.SelectToken(
                        "usage.quota.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "quota.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "usage.quota.completion_tokens")) ??
                    UsageCount(root.SelectToken(
                        "quota.completion_tokens")) ??
                    UsageCount(root.SelectToken(
                        "usage.allowance.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "allowance.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "usage.allowance.completion_tokens")) ??
                    UsageCount(root.SelectToken(
                        "allowance.completion_tokens")) ??
                    // Balance/wallet object, completion
                    // side (same token-named-only rule).
                    UsageCount(root.SelectToken(
                        "usage.balance.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "balance.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "usage.balance.completion_tokens")) ??
                    UsageCount(root.SelectToken(
                        "balance.completion_tokens")) ??
                    UsageCount(root.SelectToken(
                        "usage.wallet.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "wallet.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "usage.wallet.completion_tokens")) ??
                    UsageCount(root.SelectToken(
                        "wallet.completion_tokens")) ??
                    // Budget/billing object, completion
                    // side (same token-named-only rule).
                    UsageCount(root.SelectToken(
                        "usage.budget.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "budget.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "usage.budget.completion_tokens")) ??
                    UsageCount(root.SelectToken(
                        "budget.completion_tokens")) ??
                    UsageCount(root.SelectToken(
                        "usage.billing.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "billing.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "usage.billing.completion_tokens")) ??
                    UsageCount(root.SelectToken(
                        "billing.completion_tokens")) ??
                    // Meter/invoice object, completion
                    // side (same token-named-only rule).
                    UsageCount(root.SelectToken(
                        "usage.meter.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "meter.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "usage.meter.completion_tokens")) ??
                    UsageCount(root.SelectToken(
                        "meter.completion_tokens")) ??
                    UsageCount(root.SelectToken(
                        "usage.invoice.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "invoice.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "usage.invoice.completion_tokens")) ??
                    UsageCount(root.SelectToken(
                        "invoice.completion_tokens")) ??
                    // Statement/receipt object, completion
                    // side (same token-named-only rule).
                    UsageCount(root.SelectToken(
                        "usage.statement.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "statement.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "usage.statement.completion_tokens")) ??
                    UsageCount(root.SelectToken(
                        "statement.completion_tokens")) ??
                    UsageCount(root.SelectToken(
                        "usage.receipt.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "receipt.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "usage.receipt.completion_tokens")) ??
                    UsageCount(root.SelectToken(
                        "receipt.completion_tokens")) ??
                    // Replicate output_token_count / watsonx
                    // generated_token_count likewise.
                    UsageCount(root.SelectToken(
                        "usage.output_token_count")) ??
                    UsageCount(root.SelectToken(
                        "metrics.output_token_count")) ??
                    UsageCount(root["output_token_count"]) ??
                    UsageCount(root.SelectToken(
                        "usage.generated_token_count")) ??
                    UsageCount(root.SelectToken(
                        "metrics.generated_token_count")) ??
                    UsageCount(root["generated_token_count"]) ??
                    // Short shape completion side, same rule
                    // as the prompt side above.
                    UsageCount(root.SelectToken("usage.output")) ??
                    UsageCount(root.SelectToken(
                        "usage.completion")) ??
                    UsageCount(root.SelectToken("usage.out")) ??
                    UsageCount(root.SelectToken(
                        "response.usage.output")) ??
                    UsageCount(root.SelectToken(
                        "response.usage.completion")) ??
                    UsageCount(root.SelectToken(
                        "response.usage.out"));
            if (completionTokens.HasValue &&
                completionTokens.Value == 0)
            {
                // Zero placeholder must not shadow the real count
                // in the other dialect beside it.
                int? altCompletion =
                    UsageCount(root.SelectToken("usage.output_tokens")) ??
                    UsageCount(root.SelectToken("usage.outputTokens")) ??
                    UsageCount(root.SelectToken(
                        "message.usage.output_tokens")) ??
                    UsageCount(root.SelectToken(
                        "response.usage.output_tokens"));
                if (altCompletion.HasValue &&
                    altCompletion.Value > 0)
                    completionTokens = altCompletion;
            }
            if (completionTokens == null)
            {
                // Gemini splits completion spend: candidatesTokenCount
                // excludes thoughtsTokenCount, so reading either alone
                // under-reports (a thoughts-only reply read as zero).
                int? candidates = UsageCount(
                    root.SelectToken("usageMetadata.candidatesTokenCount")) ??
                    UsageCount(root.SelectToken(
                        "usage_metadata.candidates_token_count"));
                int? thoughts = UsageCount(
                    root.SelectToken("usageMetadata.thoughtsTokenCount")) ??
                    UsageCount(root.SelectToken(
                        "usage_metadata.thoughts_token_count"));
                if (candidates.HasValue || thoughts.HasValue)
                {
                    completionTokens = (int)Math.Min(int.MaxValue,
                        (long)(candidates ?? 0) + (thoughts ?? 0));
                    completionPartial = !candidates.HasValue ||
                        !thoughts.HasValue;
                }
                else
                {
                    // Interactions completion likewise splits:
                    // total_output_tokens excludes
                    // total_thought_tokens.
                    int? interactionsOutput = UsageCount(
                        root.SelectToken(
                            "usage.total_output_tokens")) ??
                        UsageCount(root.SelectToken(
                            "usage.totalOutputTokens"));
                    int? interactionsThought = UsageCount(
                        root.SelectToken(
                            "usage.total_thought_tokens")) ??
                        UsageCount(root.SelectToken(
                            "usage.totalThoughtTokens"));
                    if (interactionsOutput.HasValue ||
                        interactionsThought.HasValue)
                    {
                        completionTokens = (int)Math.Min(
                            int.MaxValue,
                            (long)(interactionsOutput ?? 0) +
                            (interactionsThought ?? 0));
                        completionPartial =
                            !interactionsOutput.HasValue ||
                            !interactionsThought.HasValue;
                    }
                }
            }
            // Total + one explicit side is the same spend:
            // a gateway reporting total_tokens beside only
            // prompt (or only completion) left the other
            // side reading as zero. Total alone cannot be
            // split, and an inconsistent total (< the known
            // side) derives nothing.
            {
                int? total = UsageCount(root.SelectToken(
                        "usage.total_tokens")) ??
                    UsageCount(root.SelectToken(
                        "usage.totalTokens")) ??
                    UsageCount(root.SelectToken(
                        "response.usage.total_tokens")) ??
                    UsageCount(root.SelectToken(
                        "response.usage.totalTokens")) ??
                    UsageCount(root.SelectToken(
                        "usageMetadata.totalTokenCount")) ??
                    UsageCount(root.SelectToken(
                        "usage_metadata.total_token_count"));
                if (total.HasValue &&
                    promptTokens.HasValue !=
                        completionTokens.HasValue)
                {
                    int known = promptTokens ??
                        completionTokens.Value;
                    if (total.Value >= known)
                    {
                        if (promptTokens == null)
                            promptTokens = total.Value - known;
                        else
                            completionTokens =
                                total.Value - known;
                    }
                }
                else if (total.HasValue &&
                    promptTokens.HasValue &&
                    completionTokens.HasValue &&
                    (long)total.Value >
                        (long)promptTokens.Value +
                        completionTokens.Value)
                {
                    // Thoughts-only (or candidates-only,
                    // prompt-only, input-only) beside the
                    // exact other side and a larger total:
                    // the missing component is the remainder.
                    // Treating the partial sum as exact
                    // under-reported that side. Both sides
                    // partial with no primary prompt anchor
                    // cannot be split, and both exact
                    // means an inconsistent total that must
                    // not rewrite either side.
                    if (completionPartial &&
                        (!promptPartial ||
                         promptPrimaryPresent))
                        completionTokens =
                            total.Value - promptTokens.Value;
                    else if (promptPartial &&
                             !completionPartial)
                        promptTokens =
                            total.Value - completionTokens.Value;
                }
            }
        }

        // Part-type name in canonical form: trimmed,
        // lower-case, separator spellings folded to "_"
        // ("output-text" / "output text" / "Output_Text"
        // are one type). Empty when absent.
        private static string NormalizePartType(string raw)
        {
            string value = (raw ?? "").Trim().ToLowerInvariant()
                .Replace('-', '_').Replace(' ', '_')
                .Replace('.', '_');
            while (value.Contains("__"))
                value = value.Replace("__", "_");
            return value.Trim('_');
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
            // A numeric scalar answer/part (weak gateway
            // emitting 42 instead of "42") is the same text;
            // dropping it read the reply as empty. Bool/null
            // stay non-text.
            if (token != null &&
                (token.Type == JTokenType.Integer ||
                 token.Type == JTokenType.Float))
                return Convert.ToString(
                    ((JValue)token).Value,
                    System.Globalization.CultureInfo
                        .InvariantCulture);
            // Cohere {message:{content:[...]}} and Bedrock
            // Converse {output:{message:{content:[{text}]}}}
            // carry the same assistant text one nest down;
            // reading only choices[].message.content (the
            // caller's path) or a bare part array read both
            // as an empty reply.
            var nest = token as JObject;
            if (nest != null && nest["text"] == null &&
                nest["content"] == null && nest["value"] == null)
            {
                var message = ValueObject(nest["message"]);
                if (message == null)
                {
                    var output = ValueObject(nest["output"]);
                    if (output != null)
                        message = ValueObject(output["message"]);
                }
                if (message != null && message["content"] != null)
                    return ExtractOpenAiContent(
                        message["content"]);
            }
            // A single part object is the same content without
            // the array wrapper some gateways omit.
            var single = token as JObject;
            var parts = token as JArray ??
                (single == null ? null : new JArray(single));
            if (parts == null) return null;
            // Weak gateways emit content as an array of bare
            // strings (["hello ", "world"]), also beside typed
            // parts; ignoring them lost the whole answer.
            // Genuine string text parts win over stray fallback
            // shapes: a bare/numeric fragment beside real typed
            // text is junk, but the same fragment alone (or
            // leading, weak-gateway style) is the answer.
            bool hasStringTextPart = false;
            foreach (JToken probe in parts)
            {
                var probePart = probe as JObject;
                if (probePart == null) continue;
                string probeType = NormalizePartType(
                    ScalarText(probePart["type"]));
                if (probeType.Length != 0 && probeType != "text" &&
                    probeType != "output_text" &&
                    probeType != "refusal") continue;
                if (SafeString(probePart["text"]) != null ||
                    SafeString(probePart["content"]) != null ||
                    SafeString(probePart["value"]) != null ||
                    SafeString(probePart["refusal"]) != null)
                    hasStringTextPart = true;
            }
            var sb = new StringBuilder();
            bool seenObjectPart = false;
            foreach (JToken item in parts)
            {
                // Bare string parts (weak gateways) are text too:
                // skipping them dropped the whole answer. A bare
                // fragment trailing genuine typed text is stray
                // junk, not a continuation.
                string bare = SafeString(item);
                if (bare != null)
                {
                    if (!seenObjectPart || !hasStringTextPart)
                        sb.Append(bare);
                    continue;
                }
                if (item.Type == JTokenType.Integer ||
                    item.Type == JTokenType.Float)
                {
                    if (!hasStringTextPart)
                        sb.Append(ExtractOpenAiContent(item));
                    continue;
                }
                var part = item as JObject;
                if (part == null) continue;
                seenObjectPart = true;
                // Reasoning/thinking parts also carry a "text" field on some
                // gateways; only genuine text parts are assistant output.
                // A spaced type (" text ") is the same part, and
                // separator spellings ("output-text",
                // "output text") are the same type name.
                string partType = NormalizePartType(
                    ScalarText(part["type"]));
                if (partType.Length == 0) partType = null;
                // A refusal part carries its text in "refusal", not
                // "text": skipping it lost the model's refusal
                // answer entirely (and post-terminal splices of it).
                // The refusal value in any container (bare
                // string, {value}, part array) is that text.
                if (partType == "refusal")
                {
                    string refusal =
                        ExtractOpenAiContent(part["refusal"]);
                    if (refusal != null) sb.Append(refusal);
                    continue;
                }
                if (partType != null && partType != "text" &&
                    partType != "output_text")
                    continue;
                // Assistants shape carries the text as
                // {"value": "..."} instead of a bare string;
                // weak gateways use "content"/"value" fields or
                // a nested part array under "text" -- all the
                // same assistant text once the type gate passed.
                foreach (string field in
                         new[] { "text", "content", "value" })
                {
                    // Numeric text beside genuine string text is
                    // a stray fragment; alone it is the answer.
                    if (hasStringTextPart && part[field] != null &&
                        (part[field].Type == JTokenType.Integer ||
                         part[field].Type == JTokenType.Float))
                        continue;
                    string partText =
                        ExtractOpenAiContent(part[field]);
                    if (partText != null)
                    {
                        sb.Append(partText);
                        break;
                    }
                }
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
                     { "reasoning_content", "reasoningContent",
                       "reasoning", "thinking_content",
                       "thinkingContent", "thinking",
                       "reasoning_text", "reasoningText",
                       "thought" })
            {
                string text = ReasoningTokenText(obj[field]);
                if (!string.IsNullOrEmpty(text)) return text;
            }
            string details = ReasoningTokenText(
                obj["reasoning_details"] ?? obj["reasoningDetails"]);
            if (!string.IsNullOrEmpty(details)) return details;
            // Reasoning carried as a typed content part
            // ({content:[{type:"thinking",thinking:...}]},
            // or the node itself as that part) is the same
            // reasoning; reading only reasoning_* fields
            // made a reasoning-only delta read as no
            // payload. Text parts and redacted/encrypted
            // blocks are never reasoning text.
            var contentParts = new List<JObject>();
            var contentArray = obj["content"] as JArray;
            if (contentArray != null)
                contentParts.AddRange(
                    contentArray.OfType<JObject>());
            else if (obj["content"] is JObject)
                contentParts.Add((JObject)obj["content"]);
            contentParts.Add(obj);
            foreach (var part in contentParts)
            {
                string partType = NormalizePartType(
                    ScalarText(part["type"]));
                if (partType != "thinking" &&
                    partType != "reasoning" &&
                    partType != "reasoning_text" &&
                    partType != "thought")
                    continue;
                foreach (string field in new[]
                         { "thinking", "reasoning", "text",
                           "content", "value" })
                {
                    string partText =
                        ReasoningTokenText(part[field]);
                    if (!string.IsNullOrEmpty(partText))
                        return partText;
                }
            }
            return null;
        }

        private static string ReasoningTokenText(JToken token)
        {
            return ReasoningTokenText(token, 0);
        }

        // Nested forms are the same reasoning: a part carrying
        // "content" (string or part array), a nested array of
        // parts, or the whole field as an object
        // ({"reasoning":{"content":...}}) were invisible, so a
        // reasoning-only chunk read as no payload. Encrypted
        // parts stay excluded whatever field carries the blob.
        private static string ReasoningTokenText(JToken token, int depth)
        {
            if (token == null || depth > 8) return null;
            string text = SafeString(token);
            if (text != null) return text;
            // Numeric scalar reasoning (42 for "42") is the
            // same reasoning, sibling of numeric content;
            // dropping it read the chunk as no payload.
            if (token.Type == JTokenType.Integer ||
                token.Type == JTokenType.Float)
                return ExtractOpenAiContent(token);
            var parts = token as JArray;
            if (parts != null)
            {
                var sb = new StringBuilder();
                foreach (JToken item in parts)
                {
                    string partText = ReasoningTokenText(item, depth + 1);
                    if (partText != null) sb.Append(partText);
                }
                return sb.Length == 0 ? null : sb.ToString();
            }
            var part = token as JObject;
            if (part == null) return null;
            string partType = ScalarText(part["type"]) ?? "";
            if (partType.IndexOf("encrypted",
                    StringComparison.OrdinalIgnoreCase) >= 0)
                return null;
            foreach (string field in new[]
                     { "text", "thinking", "reasoning", "summary",
                       "content", "value" })
            {
                string partText = ReasoningTokenText(
                    part[field], depth + 1);
                if (!string.IsNullOrEmpty(partText)) return partText;
            }
            return null;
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
            // Sole-{value} arguments ({value:"{...}"} or
            // {value:{...}}) are the wrapper form, not a
            // tool argument literally named value: passing
            // them through ran the tool on {"value":...}.
            // Multi-key objects and scalar values stay
            // verbatim (a real value argument).
            for (int depth = 0; depth < 4; depth++)
            {
                var sole = token as JObject;
                if (sole == null || sole.Count != 1 ||
                    sole["value"] == null) break;
                JToken inner = sole["value"];
                string innerText = SafeString(inner);
                bool wrapper = inner.Type == JTokenType.Object ||
                    inner.Type == JTokenType.Array ||
                    (innerText != null &&
                     (innerText.TrimStart().StartsWith("{",
                          StringComparison.Ordinal) ||
                      innerText.TrimStart().StartsWith("[",
                          StringComparison.Ordinal)));
                if (!wrapper) break;
                token = inner;
            }
            if (token == null || token.Type == JTokenType.Null) return null;
            string text = SafeString(token);
            if (text != null)
            {
                // A BOM-prefixed arguments string is the same
                // document; the object parser rejects the BOM
                // in some paths and the call was diverted to
                // repair.
                string trimmed = text.TrimStart('\uFEFF', ' ', '\t',
                    '\r', '\n');
                // Double-encoded arguments: the gateway
                // JSON-encoded the already-encoded string, so
                // the value is "\"{...}\"" instead of "{...}".
                // Unwrap (bounded) only when the inner value
                // is itself an object/array document; a quoted
                // scalar stays verbatim for the malformed path.
                for (int pass = 0; pass < 3 &&
                         trimmed.StartsWith("\"",
                             StringComparison.Ordinal); pass++)
                {
                    string inner;
                    try
                    {
                        inner = SafeString(
                            ParseTokenBounded(trimmed));
                    }
                    catch { break; }
                    if (inner == null) break;
                    string innerTrimmed = inner.TrimStart(
                        '\uFEFF', ' ', '\t', '\r', '\n');
                    if (!innerTrimmed.StartsWith("{",
                            StringComparison.Ordinal) &&
                        !innerTrimmed.StartsWith("[",
                            StringComparison.Ordinal) &&
                        !innerTrimmed.StartsWith("\"",
                            StringComparison.Ordinal))
                        break;
                    trimmed = innerTrimmed;
                }
                return trimmed == text ? text : trimmed;
            }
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

        public static bool UseMaxCompletionTokens(string baseUrl, string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return false;
            return MaxTokensParamMemory.UseCompletionTokens(baseUrl, model);
        }

        public static void LearnMaxCompletionTokens(
            string baseUrl, string model, bool useMaxCompletionTokens)
        {
            if (string.IsNullOrWhiteSpace(model)) return;
            MaxTokensParamMemory.Set(baseUrl, model,
                useMaxCompletionTokens);
        }

        public static CustomApiMode ParseMode(string apiType)
        {
            // Dialect synonyms are the same API shape: a saved
            // "claude"/"anthropic-messages"/"google-gemini" that
            // fell through to OpenAI got /chat/completions and
            // Bearer auth against a Messages/Gemini endpoint.
            var sb = new StringBuilder();
            foreach (char c in (apiType ?? "").Trim().ToLowerInvariant())
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            string dialect = sb.ToString();
            // "<dialect>-compatible" (gateway advertising) and
            // "<dialect>-api" are the same shape; the suffix
            // alone must not reroute to OpenAI. Stripping is
            // safe: "openai-compatible" still defaults OpenAI.
            bool stripped = true;
            while (stripped)
            {
                stripped = false;
                foreach (string suffix in new[] { "compatible", "api",
                             "protocol", "format", "style", "sdk",
                             "native", "direct", "wire",
                             "endpoint", "gateway", "proxy",
                             "service", "platform", "cloud",
                             "hosted", "router", "bridge",
                             "adapter", "client", "relay",
                             "mirror", "edge", "hub", "node",
                             "server", "worker", "instance", "connector",
                             "plugin", "upstream", "extension",
                             "integration", "module", "provider",
                             "engine", "runtime", "driver",
                             "wrapper", "channel", "backend", "handler",
                             "cluster", "deployment", "host",
                             "container", "system", "network", "environment",
                             "namespace", "tenant", "region", "zone",
                             "domain", "application", "interface",
                             "product", "solution", "offering", "suite",
                             "package", "toolkit", "framework",
                             "library", "stack", "console",
                             "dashboard", "portal", "playground",
                             "workbench", "studio", "lab",
                             "center", "centre", "workspace",
                             "office", "gallery", "arena",
                             "marketplace", "arcade", "pavilion",
                             "storefront", "bazaar",
                             "showroom", "expo", "fair",
                             "mall", "depot", "harbor",
                             "terminal", "kiosk", "booth",
                             "wharf", "lounge", "marina",
                             "atrium", "terrace", "plaza",
                             "courtyard", "piazza", "balcony",
                             "veranda", "conservatory",
                             "orangery", "greenhouse",
                             "solarium", "gazebo",
                             "pergola", "rotunda",
                             "cupola", "belvedere",
                             "cloister", "loggia",
                             "portico", "colonnade",
                             "basilica", "cathedral",
                             "chapel", "abbey",
                             "monastery", "temple",
                             "shrine", "pagoda" })
                    if (dialect.Length > suffix.Length &&
                        dialect.EndsWith(suffix, StringComparison.Ordinal))
                    {
                        dialect = dialect.Substring(
                            0, dialect.Length - suffix.Length);
                        stripped = true;
                    }
            }
            // Any preposition compound ("claude-across-bedrock",
            // "gemini-beyond-vertex-ai") is the same dialect on
            // the same host; enumerating prepositions missed a
            // new one every gateway. The dialect token decides,
            // so claude-on-vertex stays Anthropic (below).
            if ((dialect.StartsWith("claude", StringComparison.Ordinal) ||
                 dialect.StartsWith("anthropic", StringComparison.Ordinal) ||
                 dialect.StartsWith("messages", StringComparison.Ordinal)) &&
                dialect.Contains("bedrock"))
                return CustomApiMode.Anthropic;
            // Claude Messages on Vertex AI is still the
            // Messages shape, not Gemini generateContent.
            if ((dialect.StartsWith("messages", StringComparison.Ordinal) &&
                 (dialect.Contains("vertexai") ||
                  dialect.Contains("vertex"))) ||
                (dialect.StartsWith("vertex", StringComparison.Ordinal) &&
                 dialect.Contains("messages")))
                return CustomApiMode.Anthropic;
            // Claude Messages on Azure is still the Messages
            // shape; bare "azure"/"openai-azure" stay OpenAI.
            if (((dialect.StartsWith("messages", StringComparison.Ordinal) ||
                  dialect.StartsWith("claude", StringComparison.Ordinal) ||
                  dialect.StartsWith("anthropic", StringComparison.Ordinal)) &&
                 dialect.Contains("azure")) ||
                (dialect.StartsWith("azure", StringComparison.Ordinal) &&
                 (dialect.Contains("messages") ||
                  dialect.Contains("claude") ||
                  dialect.Contains("anthropic"))))
                return CustomApiMode.Anthropic;
            if ((dialect.StartsWith("gemini", StringComparison.Ordinal) ||
                 dialect.StartsWith("google", StringComparison.Ordinal) ||
                 dialect.StartsWith("vertex", StringComparison.Ordinal)) &&
                dialect.Contains("vertexai"))
                return CustomApiMode.Gemini;
            switch (dialect)
            {
                case "anthropic":
                case "claude":
                case "anthropicmessages":
                case "claudemessages":
                case "messages":
                case "messagesapi":
                // Claude on AWS Bedrock speaks the Anthropic
                // Messages shape; "bedrock" falling through to
                // OpenAI sent /chat/completions to it.
                case "bedrock":
                case "awsbedrock":
                case "amazonbedrock":
                case "bedrockclaude":
                case "claudebedrock":
                // "<dialect>-api" / Claude-on-AWS spellings are the
                // same Messages shape; falling through sent
                // /chat/completions to a Messages endpoint.
                case "anthropicapi":
                case "claudeapi":
                case "awsclaude":
                case "amazonclaude":
                // Compound spellings of the same dialects.
                case "anthropicmessagesapi":
                case "claudemessagesapi":
                case "awsbedrockclaude":
                case "amazonbedrockclaude":
                case "anthropicclaude":
                case "claudeanthropic":
                case "bedrockanthropic":
                case "anthropicbedrock":
                case "claudeonbedrock":
                case "anthropiconbedrock":
                case "anthropiconaws":
                case "claudeonaws":
                // Claude on Vertex AI speaks the same Messages
                // shape; "claude-vertex" fell through to OpenAI.
                case "claudeonvertex":
                case "vertexclaude":
                case "claudevertex":
                case "anthropiconvertex":
                case "vertexanthropic":
                case "anthropicvertex":
                case "claudevertexai":
                case "anthropicvertexai":
                case "claudeonvertexai":
                case "anthropiconvertexai":
                case "claudeinbedrock":
                case "anthropicinbedrock":
                case "claudeviabedrock":
                case "anthropicviabedrock":
                case "claudethroughbedrock":
                case "anthropicthroughbedrock":
                case "claudeinsidebedrock":
                case "anthropicinsidebedrock":
                case "claudewithinbedrock":
                case "anthropicwithinbedrock":
                case "claudeunderbedrock":
                case "anthropicunderbedrock":
                case "claudebehindbedrock":
                case "anthropicbehindbedrock":
                case "claudealongsidebedrock":
                case "anthropicalongsidebedrock":
                case "claudebesidebedrock":
                case "anthropicbesidebedrock":
                case "claudenearbedrock":
                case "anthropicnearbedrock":
                case "claudearoundbedrock":
                case "anthropicaroundbedrock":
                case "awsanthropic":
                    return CustomApiMode.Anthropic;
                case "gemini":
                case "google":
                case "googlegemini":
                case "geminiai":
                case "googleaistudio":
                case "aistudio":
                // Vertex AI serves the same Gemini
                // generateContent shape; "vertex" falling
                // through to OpenAI sent /chat/completions +
                // Bearer to a Vertex endpoint.
                case "vertex":
                case "vertexai":
                case "googlevertex":
                case "googlevertexai":
                case "vertexgemini":
                case "geminivertex":
                case "googleai":
                case "makersuite":
                case "geminiapi":
                case "googlegeminiapi":
                case "vertexaigemini":
                case "geminivertexai":
                case "geminigoogle":
                case "geminiaistudio":
                case "geminionvertex":
                case "googlecloudvertex":
                case "googlecloudgemini":
                case "aistudiogemini":
                case "googleonvertex":
                case "googleonvertexai":
                case "geminionvertexai":
                case "googleinvertexai":
                case "geminiviavertexai":
                case "googleviavertexai":
                case "geminithroughvertexai":
                case "googlethroughvertexai":
                case "geminiinsidevertexai":
                case "googleinsidevertexai":
                case "geminiwithinvertexai":
                case "googlewithinvertexai":
                case "geminiundervertexai":
                case "googleundervertexai":
                case "geminibehindvertexai":
                case "googlebehindvertexai":
                case "geminialongsidevertexai":
                case "googlealongsidevertexai":
                case "geminibesidevertexai":
                case "googlebesidevertexai":
                case "gemininearvertexai":
                case "googlenearvertexai":
                case "geminiaroundvertexai":
                case "googlearoundvertexai":
                case "vertexgoogle":
                    return CustomApiMode.Gemini;
                default:
                    return CustomApiMode.OpenAi;
            }
        }

        public static string ModeName(CustomApiMode mode)
        {
            return mode == CustomApiMode.Anthropic ? "Anthropic"
                : mode == CustomApiMode.Gemini ? "Gemini" : "OpenAI";
        }

        /// <summary>Chat endpoint for a mode. Gemini embeds the model in the path.</summary>
        // Append a path suffix to a base that may carry a
        // query (Azure ?api-version=...) or a pasted fragment:
        // appending after them was a guaranteed 404. The query
        // belongs after the path (merged ahead of any suffix
        // query such as alt=sse); the fragment is dropped.
        private static string JoinEndpoint(string baseUrl,
            string suffix)
        {
            string b = (baseUrl ?? "").Trim();
            int hash = b.IndexOf('#');
            if (hash >= 0) b = b.Substring(0, hash);
            string query = null;
            int q = b.IndexOf('?');
            if (q >= 0)
            {
                query = b.Substring(q + 1);
                b = b.Substring(0, q);
            }
            string result = b.TrimEnd('/') + suffix;
            if (!string.IsNullOrEmpty(query))
            {
                int sq = result.IndexOf('?');
                if (sq < 0) return result + "?" + query;
                // A base query already carrying a parameter
                // the suffix sets (alt=json beside alt=sse)
                // duplicated it, and servers honouring the
                // first value never streamed. The suffix
                // value wins; other base pairs keep order.
                string suffixQuery = result.Substring(sq + 1);
                var suffixKeys = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase);
                foreach (string pair in suffixQuery.Split('&'))
                    suffixKeys.Add(pair.Split('=')[0]);
                var kept = new List<string>();
                foreach (string pair in query.Split('&'))
                    if (pair.Length > 0 &&
                        !suffixKeys.Contains(pair.Split('=')[0]))
                        kept.Add(pair);
                kept.Add(suffixQuery);
                result = result.Substring(0, sq + 1) +
                    string.Join("&", kept);
            }
            return result;
        }

        public static string ChatEndpoint(CustomApiMode mode, string baseUrl, string model, bool stream)
        {
            switch (mode)
            {
                case CustomApiMode.Anthropic:
                    return JoinEndpoint(baseUrl, "/messages");
                case CustomApiMode.Gemini:
                    string id = (model ?? "").Trim();
                    // A model copied from JSON or a request
                    // URL ('"g1"', "https://.../v1beta/models/
                    // g1:generateContent?key=...") is the same
                    // model; escaping the quotes/URL was a
                    // guaranteed 404.
                    while (id.Length >= 2 &&
                           ((id[0] == '"' &&
                             id[id.Length - 1] == '"') ||
                            (id[0] == '\'' &&
                             id[id.Length - 1] == '\'') ||
                            (id[0] == '`' &&
                             id[id.Length - 1] == '`')))
                        id = id.Substring(1, id.Length - 2)
                            .Trim();
                    if (id.IndexOf("://",
                            StringComparison.Ordinal) >= 0)
                    {
                        int tunedAt = id.LastIndexOf(
                            "/tunedModels/",
                            StringComparison.OrdinalIgnoreCase);
                        int modelsAt = id.LastIndexOf(
                            "/models/",
                            StringComparison.OrdinalIgnoreCase);
                        if (tunedAt >= 0 && tunedAt > modelsAt)
                            id = "tunedModels/" + id.Substring(
                                tunedAt + "/tunedModels/".Length);
                        else if (modelsAt >= 0)
                            id = id.Substring(
                                modelsAt + "/models/".Length);
                    }
                    id = id.TrimStart('/');
                    // A model copied from a request URL carries
                    // its query/fragment/trailing slash
                    // ("g1:generateContent?key=...",
                    // "models/g1/?alt=sse"); escaping that
                    // punctuation was a guaranteed 404. The
                    // query is the endpoint's to add, never
                    // part of the model id.
                    int cut = id.IndexOfAny(new[] { '?', '#' });
                    if (cut >= 0) id = id.Substring(0, cut);
                    id = id.Trim().TrimEnd('/').Trim();
                    // A model pasted with its verb
                    // ("g1:generateContent") is the same model;
                    // escaping the colon produced a 404.
                    foreach (string verb in new[]
                             { ":streamGenerateContent",
                               ":generateContent", ":countTokens",
                               ":embedContent" })
                        if (id.EndsWith(verb,
                                StringComparison.OrdinalIgnoreCase))
                            id = id.Substring(0,
                                id.Length - verb.Length).Trim();
                    // A repeated prefix (catalog id re-pasted as
                    // models/models/x) is the same model.
                    while (id.StartsWith("models/",
                               StringComparison.OrdinalIgnoreCase))
                        id = id.Substring("models/".Length)
                            .Trim().TrimStart('/').TrimEnd('/')
                            .Trim();
                    // Tuned models live at /tunedModels/{id}, not under
                    // /models/: escaping the slash produced
                    // /models/tunedModels%2Fid and a guaranteed 404.
                    if (id.StartsWith("tunedModels/", StringComparison.OrdinalIgnoreCase))
                        return JoinEndpoint(baseUrl, "/tunedModels/" +
                               Uri.EscapeDataString(id.Substring("tunedModels/".Length).Trim().TrimEnd('/').Trim()) +
                               (stream ? ":streamGenerateContent?alt=sse" : ":generateContent"));
                    return JoinEndpoint(baseUrl, "/models/" +
                           Uri.EscapeDataString(id) +
                           (stream ? ":streamGenerateContent?alt=sse" : ":generateContent"));
                default:
                    return JoinEndpoint(baseUrl, "/chat/completions");
            }
        }

        public static string ModelsEndpoint(CustomApiMode mode, string baseUrl)
        {
            return JoinEndpoint(baseUrl, "/models");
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
            // Root after slash collapsing: "https://host//" has
            // AbsolutePath "//" (not "/") yet is still the bare host
            // and must gain the version segment like "https://host/".
            int rootSchemeEnd = value.IndexOf("://", StringComparison.Ordinal);
            bool root = rootSchemeEnd < 0 ||
                        value.IndexOf('/', rootSchemeEnd + 3) < 0;
            if (mode == CustomApiMode.Gemini)
            {
                // Pasted generate URL (.../v1beta/models/<id>:generateContent)
                // reduces to .../v1beta; ChatEndpoint re-adds /models/<id>.
                foreach (string verb in new[] { ":streamGenerateContent", ":generateContent",
                        ":countTokens", ":embedContent", ":batchEmbedContents",
                        ":predict", ":streamPredict", ":rawPredict",
                        ":streamRawPredict", ":generateAnswer",
                        ":generateMessage", ":generateText",
                        ":batchGenerateContent", ":embedText",
                        ":countTextTokens", ":predictLongRunning",
                        ":asyncBatchGenerateContent",
                        ":batchEmbedContent",
                        ":bidiGenerateContent",
                        ":fetchPredictOperation",
                        ":generateVideos",
                        ":countMessageTokens",
                        ":generateImages",
                        ":streamGenerateAnswer",
                        ":streamGenerateText",
                        ":generateSpeech",
                        ":generateAudio",
                        ":streamGenerateSpeech", ":streamGenerateAudio",
                        ":generateMusic", ":streamGenerateMusic",
                        ":streamGenerateVideos", ":generateImage",
                        ":streamGenerateImages", ":generateVideo",
                        ":streamGenerateVideo", ":generateCode",
                        ":streamGenerateCode", ":transcribeAudio",
                        ":streamTranscribeAudio", ":synthesizeSpeech",
                        ":generateCaption", ":generateEmbeddings",
                        ":embedTexts", ":translateText",
                        ":streamTranslateText", ":detectLanguage",
                        ":generateSummary", ":summarizeText",
                        ":classifyText", ":extractEntities",
                        ":analyzeSentiment", ":generateOutline",
                        ":summarizeDocument", ":translateDocument",
                        ":classifyDocument", ":extractKeywords",
                        ":rewriteText", ":proofreadText",
                        ":expandText", ":shortenText",
                        ":correctText", ":formatText",
                        ":polishText", ":condenseText",
                        ":paraphraseText", ":humanizeText",
                        ":simplifyText", ":elaborateText",
                        ":rewordText", ":formalizeText",
                        ":clarifyText", ":restyleText",
                        ":adjustText", ":reviseText",
                        ":toneText", ":voiceText",
                        ":captionText", ":dubText",
                        ":editText", ":narrateText",
                        ":annotateText", ":highlightText",
                        ":underlineText", ":bookmarkText",
                        ":tagText", ":labelText",
                        ":sortText", ":filterText",
                        ":searchText", ":rankText",
                        ":scoreText", ":gradeText" })
                {
                    if (value.EndsWith(verb, StringComparison.OrdinalIgnoreCase))
                    {
                        // Tuned models paste as .../tunedModels/<id>:verb;
                        // "/models/" does not match inside "/tunedModels/",
                        // so the resource segment survived as the base and
                        // ChatEndpoint appended /models/<id> after it (404).
                        int modelsAt = value.LastIndexOf("/models/", StringComparison.OrdinalIgnoreCase);
                        int tunedAt = value.LastIndexOf("/tunedModels/", StringComparison.OrdinalIgnoreCase);
                        int resourceAt = Math.Max(modelsAt, tunedAt);
                        return resourceAt > 0 ? value.Substring(0, resourceAt)
                                            : value.Substring(0, value.Length - verb.Length);
                    }
                }
                if (value.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
                    return value.Substring(0, value.Length - "/models".Length);
                // Bare model-resource paste (.../v1beta/models/<id> or
                // .../tunedModels/<id>, no verb): the resource segment is
                // not a base; ChatEndpoint re-adds it from the selection.
                foreach (string resource in new[] { "/models/", "/tunedModels/" })
                {
                    int at = value.LastIndexOf(resource, StringComparison.OrdinalIgnoreCase);
                    if (at > 0 && value.IndexOf('/', at + resource.Length) < 0)
                        return value.Substring(0, at);
                }
                return root ? value + "/v1beta" : value;
            }
            // Anthropic count-tokens paste (.../v1/messages/count_tokens)
            // is the same dialect: keeping it as base appended
            // /messages after it (guaranteed 404).
            if (mode == CustomApiMode.Anthropic &&
                value.EndsWith("/messages/count_tokens",
                    StringComparison.OrdinalIgnoreCase))
                return value.Substring(0,
                    value.Length - "/messages/count_tokens".Length);
            // Anthropic batch paste (.../v1/messages/batches) is
            // the same dialect sub-endpoint, not a base.
            if (mode == CustomApiMode.Anthropic &&
                value.EndsWith("/messages/batches",
                    StringComparison.OrdinalIgnoreCase))
                return value.Substring(0,
                    value.Length - "/messages/batches".Length);
            // Anthropic batch-results paste
            // (.../v1/messages/batches/<id>/results) likewise:
            // the resource check below required no slash after
            // the id, so /results survived as the base.
            if (mode == CustomApiMode.Anthropic &&
                value.EndsWith("/results",
                    StringComparison.OrdinalIgnoreCase))
            {
                int resultsAt = value.LastIndexOf(
                    "/messages/batches/",
                    StringComparison.OrdinalIgnoreCase);
                if (resultsAt > 0)
                    return value.Substring(0, resultsAt);
            }
            // Anthropic batch-cancel paste
            // (.../v1/messages/batches/<id>/cancel) likewise.
            if (mode == CustomApiMode.Anthropic &&
                value.EndsWith("/cancel",
                    StringComparison.OrdinalIgnoreCase))
            {
                int cancelAt = value.LastIndexOf(
                    "/messages/batches/",
                    StringComparison.OrdinalIgnoreCase);
                if (cancelAt > 0)
                    return value.Substring(0, cancelAt);
            }
            // Anthropic batch-resource paste
            // (.../v1/messages/batches/<id>) likewise.
            if (mode == CustomApiMode.Anthropic)
            {
                int batchAt = value.LastIndexOf("/messages/batches/",
                    StringComparison.OrdinalIgnoreCase);
                if (batchAt > 0 && value.IndexOf('/',
                        batchAt + "/messages/batches/".Length) < 0)
                    return value.Substring(0, batchAt);
            }
            // Legacy Anthropic Text Completions paste
            // (.../v1/complete) is the same dialect, not a base.
            if (mode == CustomApiMode.Anthropic &&
                value.EndsWith("/complete",
                    StringComparison.OrdinalIgnoreCase))
                return value.Substring(0,
                    value.Length - "/complete".Length);
            // Anthropic file-content paste
            // (.../v1/files/<id>/content) likewise: the
            // resource check below required no slash after
            // the id, so /content survived as the base.
            if (mode == CustomApiMode.Anthropic &&
                value.EndsWith("/content",
                    StringComparison.OrdinalIgnoreCase))
            {
                int contentAt = value.LastIndexOf(
                    "/files/", StringComparison.OrdinalIgnoreCase);
                if (contentAt > 0)
                    return value.Substring(0, contentAt);
            }
            // Anthropic workspace/org sub-resource paste
            // (.../v1/workspaces/<id>/members|invites|api_keys|
            // roles|permissions|limits) likewise.
            if (mode == CustomApiMode.Anthropic &&
                (value.EndsWith("/members",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/invites",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/roles",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/permissions",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/limits",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/quotas",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/rate_limits",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/usage",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/audit_logs",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/billing",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/invoices",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/subscriptions",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/webhooks",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/credits",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/balance",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/alerts",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/spending",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/payments",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/taxes",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/discounts",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/coupons",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/refunds",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/receipts",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/statements",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/charges",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/payouts",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/settlements",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/wallets",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/topups",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/transfers",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/disputes",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/debits",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/withdrawals",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/tax-documents",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/beneficiaries",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/deposits",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/loans",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/credit-cards",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/debit-cards",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/bank-accounts",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/savings-accounts",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/checking-accounts",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/mortgage-accounts",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/payment-cards",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/gift-cards",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/credit-accounts",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/debit-accounts",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/loan-accounts",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/deposit-accounts",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/retirement-accounts",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/investment-accounts",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/brokerage-accounts",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/trust-accounts",
                     StringComparison.OrdinalIgnoreCase) ||
                 value.EndsWith("/api_keys",
                     StringComparison.OrdinalIgnoreCase)))
            {
                int membersAt = Math.Max(
                    value.LastIndexOf("/workspaces/",
                        StringComparison.OrdinalIgnoreCase),
                    value.LastIndexOf("/organizations/",
                        StringComparison.OrdinalIgnoreCase));
                if (membersAt > 0)
                    return value.Substring(0, membersAt);
            }
            // Anthropic resource pastes (.../v1/files/<id>,
            // /skills/<id>, /agents/<id>, /sessions/<id>,
            // /environments/<id>, /vaults/<id>) are not a
            // base; keeping the id appended /messages after
            // it (guaranteed 404).
            if (mode == CustomApiMode.Anthropic)
                foreach (string resource in new[] { "/files/",
                             "/skills/", "/agents/", "/sessions/",
                             "/environments/", "/vaults/",
                             "/organizations/", "/workspaces/",
                             "/api_keys/", "/invites/" })
                {
                    int at = value.LastIndexOf(resource,
                        StringComparison.OrdinalIgnoreCase);
                    if (at > 0 && value.IndexOf('/',
                            at + resource.Length) < 0)
                        return value.Substring(0, at);
                }
            // Anthropic Files/Skills pastes (.../v1/files,
            // /v1/skills) are same-dialect sub-endpoints.
            if (mode == CustomApiMode.Anthropic)
                foreach (string suffix in new[] { "/files", "/skills",
                             "/agents", "/sessions",
                             "/environments", "/vaults",
                             "/organizations", "/workspaces",
                             "/api_keys", "/invites" })
                    if (value.EndsWith(suffix,
                            StringComparison.OrdinalIgnoreCase))
                        return value.Substring(0,
                            value.Length - suffix.Length);
            // OpenAI Responses / legacy completions and sibling
            // sub-endpoint pastes (embeddings, moderations,
            // images, audio) are same-dialect; only in OpenAI
            // mode, a wrong-mode paste must still surface 404.
            // OpenAI response input-items paste
            // (.../v1/responses/<id>/input_items) likewise.
            if (mode == CustomApiMode.OpenAi &&
                value.EndsWith("/input_items",
                    StringComparison.OrdinalIgnoreCase))
            {
                int itemsAt = value.LastIndexOf(
                    "/responses/", StringComparison.OrdinalIgnoreCase);
                if (itemsAt > 0)
                    return value.Substring(0, itemsAt);
            }
            // OpenAI resource pastes (.../v1/responses/<id>,
            // /batches/<id>, /vector_stores/<id>,
            // /assistants/<id>, /threads/<id>,
            // /conversations/<id>, /containers/<id>,
            // /uploads/<id>, /videos/<id>, /evals/<id>,
            // /fine_tuning/jobs/<id>) are not a base; keeping
            // the id appended /chat/completions after it
            // (guaranteed 404).
            if (mode == CustomApiMode.OpenAi)
                foreach (string resource in new[] { "/responses/",
                             "/batches/", "/vector_stores/",
                             "/assistants/", "/threads/",
                             "/conversations/", "/containers/",
                             "/uploads/", "/videos/", "/evals/",
                             "/fine_tuning/jobs/", "/files/", "/projects/" })
                {
                    int at = value.LastIndexOf(resource,
                        StringComparison.OrdinalIgnoreCase);
                    if (at > 0 && value.IndexOf('/',
                            at + resource.Length) < 0)
                        return value.Substring(0, at);
                }
            // OpenAI nested resource pastes
            // (.../v1/containers/<id>/files,
            // /projects/<id>/users, /organization/invites,
            // /threads/<id>/runs/<id>/steps) likewise: any
            // known sub-resource ending under a known parent
            // resource is a paste, not a base.
            if (mode == CustomApiMode.OpenAi)
            {
                string[] nestedEndings = { "/files", "/parts",
                    "/messages", "/runs", "/events", "/users",
                    "/service_accounts", "/api_keys", "/invites",
                    "/groups", "/projects", "/checkpoints",
                    "/steps", "/members", "/roles",
                    "/permissions", "/limits", "/quotas",
                    "/rate_limits", "/usage", "/audit_logs",
                    "/billing", "/invoices", "/subscriptions",
                    "/webhooks", "/credits", "/balance",
                    "/alerts", "/spending", "/payments",
                    "/taxes", "/discounts", "/coupons",
                    "/refunds", "/receipts", "/statements",
                    "/charges", "/payouts", "/settlements",
                    "/wallets", "/topups", "/transfers",
                    "/disputes", "/debits", "/withdrawals",
                    "/tax-documents", "/beneficiaries",
                    "/deposits", "/loans",
                    "/credit-cards", "/debit-cards",
                    "/bank-accounts", "/savings-accounts",
                    "/checking-accounts", "/mortgage-accounts",
                    "/payment-cards", "/gift-cards",
                    "/credit-accounts", "/debit-accounts",
                    "/loan-accounts", "/deposit-accounts",
                    "/retirement-accounts", "/investment-accounts",
                    "/brokerage-accounts", "/trust-accounts" };
                string[] nestedParents = { "/containers/",
                    "/uploads/", "/threads/", "/evals/",
                    "/fine_tuning/jobs/", "/vector_stores/",
                    "/projects/", "/organization/",
                    "/assistants/", "/responses/", "/batches/" };
                bool nestedEnding = false;
                foreach (string ending in nestedEndings)
                    if (value.EndsWith(ending,
                            StringComparison.OrdinalIgnoreCase))
                        nestedEnding = true;
                if (nestedEnding)
                {
                    int nestedAt = -1;
                    foreach (string parent in nestedParents)
                        nestedAt = Math.Max(nestedAt,
                            value.LastIndexOf(parent,
                                StringComparison.OrdinalIgnoreCase));
                    if (nestedAt > 0)
                        return value.Substring(0, nestedAt);
                }
            }
            if (mode == CustomApiMode.OpenAi)
                foreach (string suffix in new[]
                         { "/responses", "/completions", "/embeddings",
                           "/moderations", "/images/generations",
                           "/images/edits", "/audio/transcriptions",
                           "/audio/translations", "/audio/speech",
                           "/batches", "/fine_tuning/jobs",
                           "/vector_stores", "/assistants",
                           "/threads", "/realtime", "/videos",
                           "/evals", "/uploads", "/conversations",
                           "/containers", "/chatkit",
                           "/images/variations",
                           "/fine_tuning/checkpoints",
                           "/realtime/sessions",
                           "/realtime/client_secrets",
                           "/responses/input_tokens",
                           "/responses/compact",
                           "/realtime/calls",
                           "/realtime/transcription_sessions",
                           "/chatkit/sessions",
                           "/audio/voices",
                           "/realtime/translations", "/files", "/projects",
                           "/organization/users", "/organization" })
                    if (value.EndsWith(suffix,
                            StringComparison.OrdinalIgnoreCase) &&
                        !value.EndsWith("/chat/completions",
                            StringComparison.OrdinalIgnoreCase))
                        return value.Substring(0,
                            value.Length - suffix.Length);
            string chatSuffix = mode == CustomApiMode.Anthropic ? "/messages" : "/chat/completions";
            if (value.EndsWith(chatSuffix, StringComparison.OrdinalIgnoreCase))
                return value.Substring(0, value.Length - chatSuffix.Length);
            if (value.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
                return value.Substring(0, value.Length - "/models".Length);
            // Model-resource paste (.../v1/models/<id>, no verb)
            // is not a base in any dialect; ChatEndpoint and the
            // catalog re-add the selected model themselves.
            {
                int modelsAt = value.LastIndexOf("/models/",
                    StringComparison.OrdinalIgnoreCase);
                if (modelsAt > 0 && value.IndexOf('/',
                        modelsAt + "/models/".Length) < 0)
                    return value.Substring(0, modelsAt);
            }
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
                // also accepts Unicode letters (X-Tést), which the HTTP
                // stack then rejects or mangles at send time.
                bool token = (c >= 'a' && c <= 'z') ||
                    (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') ||
                    "!#$%&'*+-.^_`|~".IndexOf(c) >= 0;
                if (!token) return false;
            }
            // Credential-shaped names from other ecosystems (Azure
            // api-key / Ocp-Apim-Subscription-Key, X-Auth-Token,
            // CF-Access-Client-Secret, X-Amz-Security-Token) must
            // not ride along as "extra" headers either. Segment
            // match, so X-Monkey / X-Author stay allowed.
            // Underscore/dot spellings are the same header to
            // servers that normalise them (Proxy_Authorization,
            // Content_Length, api.key), and concatenated forms
            // (apikey, accesstoken) are the same credential.
            string normalized = name.ToLowerInvariant()
                .Replace('_', '-').Replace('.', '-');
            foreach (string segment in normalized.Split('-'))
            {
                // Any "<body>-print" segment is the same
                // biometric credential (elbow/knee/ankle/...);
                // enumerating body parts missed a new one
                // every gateway. Benign print words stay.
                if (segment.Length > "print".Length &&
                    segment.EndsWith("print",
                        StringComparison.Ordinal) &&
                    segment != "blueprint" &&
                    segment != "sprint" &&
                    segment != "imprint" &&
                    segment != "footprint" &&
                    segment != "reprint" &&
                    segment != "preprint" &&
                    segment != "overprint" &&
                    segment != "misprint")
                    return false;
                // Any "<body>-vein" segment is the same
                // biometric credential (wrist/neck/temple).
                if (segment.Length > "vein".Length &&
                    segment.EndsWith("vein",
                        StringComparison.Ordinal))
                    return false;
                // Any "<body>-iris/-retina/-pupil" segment is
                // the same biometric credential.
                foreach (string eye in new[]
                             { "iris", "retina", "pupil",
                               "cornea", "sclera", "lens",
                               "eyelid", "eyebrow", "eyelash",
                               "jawline", "cheekbone",
                               "neckline", "temple",
                               "forehead", "hairline",
                               "nostril", "earlobe",
                               "chinstrap", "wristbone",
                               "shinbone", "collarbone",
                               "jawbone", "hipbone",
                               "kneebone", "anklebone",
                               "elbowbone", "thighbone",
                               "shoulderbone", "breastbone",
                               "tailbone" })
                    if (segment.Length > eye.Length &&
                        segment.EndsWith(eye,
                            StringComparison.Ordinal))
                        return false;
                switch (segment)
                {
                    case "auth":
                    case "token":
                    case "secret":
                    case "password":
                    case "passwd":
                    case "cookie":
                    case "credential":
                    case "credentials":
                    case "key":
                    case "apikey":
                    case "accesstoken":
                    case "authtoken":
                    case "clientsecret":
                    // Signing/one-time-code/bearer segment names
                    // are the same credential in extra headers.
                    case "signature":
                    case "jwt":
                    case "otp":
                    case "pwd":
                    case "passphrase":
                    case "bearer":
                    case "passcode":
                    case "totp":
                    case "pin":
                    case "seed":
                    case "mnemonic":
                    case "csrf":
                    case "xsrf":
                    case "passkey":
                    case "wallet":
                    case "biometric":
                    // Session/federation credential segments are
                    // the same credential in extra headers.
                    case "session":
                    case "oauth":
                    case "saml":
                    case "oidc":
                    case "sso":
                    case "mfa":
                    case "webauthn":
                    case "kerberos":
                    case "fingerprint":
                    case "smartcard":
                    case "certificate":
                    case "keycard":
                    case "voiceprint":
                    case "retina":
                    case "iris":
                    case "faceid":
                    case "palmprint":
                    case "faceprint":
                    case "palmvein":
                    case "fingervein":
                    case "voiceid":
                    case "gait":
                    case "keystroke":
                    case "dna":
                    case "genome":
                    case "gaitprint":
                    case "earprint":
                    case "handprint":
                    case "veinprint":
                    case "ecg":
                    case "brainwave":
                    case "lipprint":
                    case "tongueprint":
                    case "odorprint":
                    case "sweatprint":
                    case "knuckleprint":
                    case "noseprint":
                    case "chinprint":
                    case "foreheadprint":
                    case "cheekprint":
                    case "jawprint":
                    case "shoulderprint":
                        return false;
                }
            }
            // Any "<app>-verification-code/-link" compound is
            // the same one-time credential; enumerating app
            // names (whatsapp/telegram/signal/...) missed a
            // new one every gateway. Bare country/region-code
            // stays allowed.
            if (normalized.EndsWith("-verification-code",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-verification-link",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-confirmation-code",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-confirmation-link",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-activation-code",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-activation-link",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-login-code",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-login-link",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-signup-code",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-signup-link",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-magic-link",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-magic-code",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-otp-code",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-invite-link",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-invite-code",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-onboarding-link",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-recovery-link",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-recovery-code",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-reset-code",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-registration-code",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-registration-link",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-enrollment-link",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-enrollment-code",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-invitation-link",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-invitation-code",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-join-code",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-join-link",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-guest-code",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-guest-link",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-access-link",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-entry-code",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-entry-link",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-welcome-code",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-welcome-link",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-referral-code",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-referral-link",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-promo-code",
                    StringComparison.Ordinal) ||
                normalized.EndsWith("-promo-link",
                    StringComparison.Ordinal))
                return false;
            switch (normalized)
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
                // Code-compound credential names: bare "code"
                // segment stays allowed (X-Country-Code).
                case "access-code":
                case "x-access-code":
                case "verification-code":
                case "x-verification-code":
                case "backup-code":
                case "x-backup-code":
                case "session-id":
                case "x-session-id":
                case "login-code":
                case "x-login-code":
                case "reset-code":
                case "x-reset-code":
                case "invite-code":
                case "x-invite-code":
                case "magic-link":
                case "x-magic-link":
                case "recovery-code":
                case "x-recovery-code":
                case "auth-code":
                case "x-auth-code":
                case "one-time-code":
                case "x-one-time-code":
                case "security-code":
                case "sms-code":
                case "x-sms-code":
                case "email-code":
                case "x-email-code":
                case "reset-link":
                case "x-reset-link":
                case "pairing-code":
                case "x-pairing-code":
                case "activation-code":
                case "x-activation-code":
                case "confirmation-code":
                case "x-confirmation-code":
                case "invite-link":
                case "x-invite-link":
                case "login-link":
                case "x-login-link":
                case "magic-code":
                case "x-magic-code":
                case "signin-code":
                case "x-signin-code":
                case "verify-code":
                case "x-verify-code":
                case "auth-link":
                case "x-auth-link":
                case "recovery-link":
                case "x-recovery-link":
                case "setup-code":
                case "x-setup-code":
                case "enrollment-code":
                case "x-enrollment-code":
                case "verify-link":
                case "x-verify-link":
                case "signin-link":
                case "x-signin-link":
                case "signup-code":
                case "x-signup-code":
                case "onboarding-code":
                case "x-onboarding-code":
                case "welcome-code":
                case "x-welcome-code":
                case "welcome-link":
                case "x-welcome-link":
                case "claim-code":
                case "x-claim-code":
                case "claim-link":
                case "x-claim-link":
                case "activation-link":
                case "x-activation-link":
                case "pairing-link":
                case "x-pairing-link":
                case "enrollment-link":
                case "x-enrollment-link":
                case "signup-link":
                case "x-signup-link":
                case "passwordless-code":
                case "x-passwordless-code":
                case "verification-link":
                case "x-verification-link":
                case "email-verification-link":
                case "x-email-verification-link":
                case "account-activation-link":
                case "x-account-activation-link":
                case "two-factor-code":
                case "x-two-factor-code":
                case "2fa-code":
                case "x-2fa-code":
                case "password-reset-link":
                case "x-password-reset-link":
                case "account-recovery-link":
                case "x-account-recovery-link":
                case "email-confirmation-link":
                case "x-email-confirmation-link":
                case "phone-verification-code":
                case "x-phone-verification-code":
                case "sms-verification-code":
                case "x-sms-verification-code":
                case "whatsapp-verification-code":
                case "x-whatsapp-verification-code":
                case "telegram-verification-code":
                case "x-telegram-verification-code":
                case "authenticator-app-code":
                case "x-authenticator-app-code":
                case "voice-verification-code":
                case "x-voice-verification-code":
                case "face-verification-code":
                case "x-face-verification-code":
                case "x-security-code":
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
        // Detection window for rejection signatures: head AND tail
        // (a gateway echoing the request first puts the actual error
        // message after tens of KB), with JSON string escapes decoded
        // (tool\u005fchoice / not\u0020supported are the same words
        // on the wire). Bounded so a hostile body cannot make the
        // signature scan unbounded.
        // plainFallback: body was not JSON with error fields, so the
        // whole text is scanned -- callers must clause-bind every
        // signature then (a plain-text page echoing the request JSON
        // beside an unrelated error otherwise fakes a rejection).
        // JSON with no error fields scans as empty: its tool/cap
        // mentions are echo/data, never an error statement.
        private static string DetectionText(string body,
            out bool plainFallback)
        {
            plainFallback = false;
            bool isJson;
            string errorText = ExtractErrorText(body, out isJson);
            if (errorText != null) return errorText;
            if (isJson) return "";
            plainFallback = true;
            string text = body;
            if (text.Length > 131072)
                text = text.Substring(0, 65536) + "\n" +
                       text.Substring(text.Length - 65536);
            if (text.IndexOf('\\') < 0) return text;
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c != '\\' || i + 1 >= text.Length)
                {
                    sb.Append(c);
                    continue;
                }
                char next = text[i + 1];
                if (next == 'u' && i + 5 < text.Length)
                {
                    int code = 0;
                    bool hex = true;
                    for (int k = 0; k < 4; k++)
                    {
                        char h = text[i + 2 + k];
                        int digit = h >= '0' && h <= '9' ? h - '0'
                            : h >= 'a' && h <= 'f' ? h - 'a' + 10
                            : h >= 'A' && h <= 'F' ? h - 'A' + 10 : -1;
                        if (digit < 0) { hex = false; break; }
                        code = code * 16 + digit;
                    }
                    if (hex)
                    {
                        sb.Append((char)code);
                        i += 5;
                        continue;
                    }
                }
                switch (next)
                {
                    case '/': sb.Append('/'); i++; break;
                    case '\\': sb.Append('\\'); i++; break;
                    case '"': sb.Append('"'); i++; break;
                    case 'n': sb.Append('\n'); i++; break;
                    case 'r': sb.Append('\r'); i++; break;
                    case 't': sb.Append('\t'); i++; break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        // Error-field text of a JSON error body, or null when the
        // body is not JSON / carries no error fields (plain-text
        // errors keep whole-body scanning). Echo containers
        // (request/input/echo/payload/messages/tools) are never
        // descended into, wherever they nest.
        private static string ExtractErrorText(string body,
            out bool isJson)
        {
            isJson = false;
            if (string.IsNullOrWhiteSpace(body) || body.Length > 1024 * 1024)
                return null;
            string trimmed = body.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            if (!trimmed.StartsWith("{", StringComparison.Ordinal) &&
                !trimmed.StartsWith("[", StringComparison.Ordinal))
                return null;
            JToken root;
            try { root = ParseTokenBounded(body); }
            catch { return null; }
            isJson = true;
            var parts = new List<string>();
            CollectErrorText(root, parts, 0, false, root is JArray);
            if (parts.Count == 0) return null;
            string joined = string.Join(" ", parts.ToArray());
            return joined.Length > 131072
                ? joined.Substring(0, 131072) : joined;
        }

        private static void CollectErrorText(JToken token,
            List<string> parts, int depth, bool inError,
            bool rootArray = false)
        {
            if (token == null || depth > 8 || parts.Count > 64) return;
            var obj = token as JObject;
            if (obj != null)
            {
                foreach (var property in obj.Properties())
                {
                    string name = property.Name.ToLowerInvariant();
                    if (name == "request" || name == "input" ||
                        name == "echo" || name == "payload" ||
                        name == "messages" || name == "tools" ||
                        name == "body" || name == "prompt" ||
                        name == "choices" || name == "response" ||
                        name == "output" || name == "result" ||
                        name == "completion" || name == "delta")
                        continue;
                    bool errorField =
                        name == "error" || name == "errors" ||
                        name == "message" || name == "detail" ||
                        name == "details" || name == "title" ||
                        name == "param" || name == "parameter" ||
                        name == "code" || name == "type" ||
                        name == "status" || name == "reason" ||
                        name == "msg" || name == "description" ||
                        name == "error_description" ||
                        name == "error_message" ||
                        name == "errormessage" ||
                        name == "error_code" || name == "errorcode" ||
                        name == "error_type" || name == "errortype" ||
                        name == "error_text" || name == "errortext" ||
                        name == "fault" || name == "faultstring" ||
                        name == "exception";
                    if (errorField || inError)
                    {
                        // Inside an error container every scalar is
                        // error text (errors:["..."], faultstring,
                        // detail:[{msg}]) except loc/path keys, whose
                        // values are field names, not statements --
                        // unless the sibling verdict is FastAPI
                        // extra_forbidden, where loc is the ONLY
                        // place the rejected parameter is named.
                        if (name == "loc" || name == "location" ||
                            name == "path")
                        {
                            string verdict =
                                (SafeString(obj["type"]) ?? "") + " " +
                                (SafeString(obj["msg"]) ?? "") + " " +
                                (SafeString(obj["message"]) ?? "");
                            if (verdict.IndexOf("extra_forbidden",
                                    StringComparison.OrdinalIgnoreCase) < 0 &&
                                verdict.IndexOf("Extra inputs are not permitted",
                                    StringComparison.OrdinalIgnoreCase) < 0)
                                continue;
                            CollectErrorText(property.Value, parts,
                                depth + 1, true);
                            continue;
                        }
                        var text = property.Value as JValue;
                        if (text != null && text.Value != null)
                            parts.Add(text.Value.ToString());
                        else
                            CollectErrorText(property.Value, parts,
                                depth + 1, true);
                    }
                    else if (property.Value is JObject ||
                             property.Value is JArray)
                        CollectErrorText(property.Value, parts,
                            depth + 1, false);
                }
                return;
            }
            var array = token as JArray;
            if (array != null)
                foreach (JToken item in array)
                {
                    var scalar = item as JValue;
                    // A top-level JSON array body is an error list:
                    // its string items are the error text. Nested
                    // echo arrays ({"data":[...]}) stay unscanned.
                    if ((inError || rootArray) && scalar != null &&
                        scalar.Value != null)
                        parts.Add(scalar.Value.ToString());
                    else
                        CollectErrorText(item, parts, depth + 1, inError,
                            rootArray && item is JArray);
                }
        }

        // Clause containing text[index..index+length): bounded by
        // ; , newline or sentence-ending ". ".
        private static string ClauseAround(string text, int index,
            int length)
        {
            int from = index;
            while (from > 0 && text[from - 1] != ';' &&
                   text[from - 1] != ',' && text[from - 1] != '\n' &&
                   !(text[from - 1] == ' ' && from > 1 &&
                     text[from - 2] == '.'))
                from--;
            int to = index + length;
            while (to < text.Length && text[to] != ';' &&
                   text[to] != ',' && text[to] != '\n' &&
                   !(text[to] == '.' &&
                     (to + 1 >= text.Length || text[to + 1] == ' ')))
                to++;
            return text.Substring(from, to - from);
        }

        /// <summary>Seconds until a rate-limit reset header value:
        /// OpenAI x-ratelimit-reset-* Go durations ("6m0s", "1.5s",
        /// "1h2m3s"), a plain seconds count, or an Anthropic
        /// *-ratelimit-*-reset RFC3339 timestamp. Null when
        /// unparseable; capped at one hour like Retry-After.</summary>
        public static int? ParseRateLimitResetSeconds(string value,
            DateTimeOffset now)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            string text = value.Trim();
            double plain;
            if (double.TryParse(text,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out plain) &&
                !double.IsNaN(plain) && !double.IsInfinity(plain) &&
                plain >= 0)
            {
                // Some gateways send x-ratelimit-reset as
                // a Unix epoch (seconds, or milliseconds),
                // not a delta: reading it as a delta capped
                // every such 429 at a full hour. A delta
                // that large is not a real wait; values
                // below 1e9 (pre-2001 epoch) stay deltas.
                if (plain >= 1000000000000.0)
                    plain /= 1000.0;
                if (plain >= 1000000000.0)
                    return CapResetSeconds(plain -
                        now.ToUnixTimeSeconds());
                return CapResetSeconds(plain);
            }
            DateTimeOffset when;
            if (DateTimeOffset.TryParse(text,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal,
                    out when) && text.IndexOf('T') >= 0)
                return CapResetSeconds((when - now).TotalSeconds);
            // Go duration: one or more <number><unit> groups.
            double total = 0;
            int i = 0;
            bool any = false;
            while (i < text.Length)
            {
                int start = i;
                while (i < text.Length &&
                       (char.IsDigit(text[i]) || text[i] == '.'))
                    i++;
                // Exponent amount ("1e999s" caps at an hour, like
                // the JSON-number form): stopping at 'e' read it
                // as no wait.
                if (i < text.Length &&
                    (text[i] == 'e' || text[i] == 'E'))
                {
                    int exp = i + 1;
                    if (exp < text.Length &&
                        (text[exp] == '+' || text[exp] == '-'))
                        exp++;
                    int expDigits = exp;
                    while (exp < text.Length &&
                           char.IsDigit(text[exp])) exp++;
                    if (exp > expDigits) i = exp;
                }
                double amount;
                if (i == start || !double.TryParse(
                        text.Substring(start, i - start),
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out amount))
                    return null;
                double factor;
                if (i + 1 < text.Length && text[i] == 'm' &&
                    text[i + 1] == 's') { factor = 0.001; i += 2; }
                else if (i < text.Length && text[i] == 'h')
                    { factor = 3600; i++; }
                else if (i < text.Length && text[i] == 'm')
                    { factor = 60; i++; }
                else if (i < text.Length && text[i] == 's')
                    { factor = 1; i++; }
                else return null;
                total += amount * factor;
                any = true;
            }
            return any ? CapResetSeconds(total) : (int?)null;
        }

        private static int CapResetSeconds(double seconds)
        {
            if (seconds < 0) seconds = 0;
            if (seconds > 3600) seconds = 3600;
            return (int)Math.Ceiling(seconds);
        }

        /// <summary>Rejection category for a 400/422, or null. The
        /// caller states what it actually sent: a body blaming tools
        /// earns native_tools_unsupported only when tools were sent
        /// (catalog/text-mode errors must not label the model
        /// tool-incompatible), likewise the cap parameter name.
        /// null = unknown (legacy callers keep signature detection).</summary>
        public static string RejectionCategory(int statusCode, string body,
            bool? toolsSent, bool? capSent)
        {
            if (toolsSent != false &&
                LooksLikeNativeToolRejection(statusCode, body))
                return "native_tools_unsupported";
            if (capSent != false &&
                LooksLikeMaxTokensRejection(statusCode, body))
                return "max_tokens_unsupported";
            return null;
        }

        public static bool LooksLikeNativeToolRejection(int statusCode, string body)
        {
            if (statusCode != 400 && statusCode != 422) return false;
            if (string.IsNullOrEmpty(body)) return false;
            bool plainFallback;
            string text = DetectionText(body, out plainFallback);
            string[] rejectionPhrases =
            {
                "not supported", "unsupported", "unknown", "unrecognized",
                "unrecognised", "invalid", "not allowed", "disabled",
                "only 'auto' is allowed", "only \"auto\" is allowed",
                "only auto is allowed",
                "does not support", "doesn't support", "no tool support",
                "no function support", "not permitted", "unexpected"
            };
            // Unambiguous tool/function-declaration signatures.
            string[] signatures =
            {
                "tool_choice", "parallel_tool_calls", "tool_use", "tool_call",
                "functiondeclarations", "function_declarations",
                "function declarations", "function calling", "function_call",
                "functioncall", "toolconfig", "tool_config",
                "tools are not supported", "tools not supported",
                "tool calling", "does not support tools",
                "unsupported parameter: tools", "unknown parameter: tools",
                "unknown field: tools", "invalid tools",
                "tools parameter", "tools field",
                "tool parameters", "function parameters",
                "tool name", "invalid function", "function name"
                // Deliberately absent: bare "parameters", "invoke",
                // "anyof", "additionalProperties" and "input_schema" --
                // a response_format/schema 400 mentioning those is not
                // a tool-schema rejection and must not burn a counted
                // text-protocol resend (they count only with a real
                // tool/function context below).
            };
            foreach (string signature in signatures)
            {
                int at = 0;
                while (true)
                {
                    at = text.IndexOf(signature, at,
                        StringComparison.OrdinalIgnoreCase);
                    if (at < 0) break;
                    // Plain-text fallback scans the whole body: a
                    // signature inside an echoed request JSON counts
                    // only when its own clause states a rejection.
                    // Explicit blame required: a signature mention
                    // beside an unrelated failure (context length
                    // near tool_call) is not a tool rejection.
                    string clause = ClauseAround(text, at,
                        signature.Length);
                    if (clause.IndexOf("history",
                            StringComparison.OrdinalIgnoreCase) >= 0 ||
                        clause.IndexOf("context length",
                            StringComparison.OrdinalIgnoreCase) >= 0)
                    { at += signature.Length; continue; }
                    foreach (string phrase in rejectionPhrases)
                        if (clause.IndexOf(phrase,
                                StringComparison.OrdinalIgnoreCase) >= 0)
                            return true;
                    at += signature.Length;
                }
            }
            bool toolContext =
                OMNIX.Core.Util.RegexGuard.IsMatch(text,
                    @"\b(tools?|functions?)\b",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!toolContext) return false;
            // Prose forms: "tool use is not supported", "functions
            // are not supported", "tools[0]: unknown field",
            // "Unrecognized request argument: tools" -- a tool/function
            // word tied to a rejection phrase. Word boundaries keep
            // model names like "toolbox-7b" out.
            // Same clause, not mere co-presence: a body echoing the
            // request ("param":"tools") plus an unrelated "invalid
            // temperature" / "context length exceeded" in another
            // clause must not earn the resend.
            foreach (System.Text.RegularExpressions.Match match in
                OMNIX.Core.Util.RegexGuard.MatchList(text,
                    @"\b(tools?|functions?)\b",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            {
                string clause = ClauseAround(text, match.Index,
                    match.Length);
                if (clause.IndexOf("history",
                        StringComparison.OrdinalIgnoreCase) >= 0 ||
                    clause.IndexOf("context length",
                        StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;
                foreach (string phrase in rejectionPhrases)
                    if (clause.IndexOf(phrase,
                            StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
            }
            return false;
        }

        internal static bool IsCredentialSegmentName(string segment)
        {
            if (string.IsNullOrEmpty(segment)) return false;
            var sb = new StringBuilder();
            foreach (char c in segment.Trim().ToLowerInvariant())
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            string credentialName = sb.ToString();
            // Any "<service>-password" segment carries the
            // password as its value; enumerating services
            // (hetzner/ovh/scaleway/...) missed a new one
            // every gateway.
            if (credentialName.Length > "password".Length &&
                credentialName.EndsWith("password",
                    StringComparison.Ordinal))
                return true;
            // Same root for "<service>-secret/-token/-api-key":
            // the segment names the credential whose value
            // follows. "secretary"/"tokenize"/"monkey" do not
            // end with the credential word and stay readable.
            foreach (string credentialSuffix in new[]
                         { "secret", "token", "apikey", "credential",
                           "passphrase", "privatekey", "accesskey",
                           "secretkey", "authkey", "masterkey",
                           "sessionkey", "encryptionkey",
                           "signingkey", "consumerkey",
                           "serverkey", "webhookkey",
                           "clientkey", "devicekey",
                           "licensekey", "productkey",
                           "activationkey", "tenantkey",
                           "projectkey", "workspacekey",
                           "orgkey", "accountkey",
                           "teamkey", "groupkey",
                           "departmentkey", "branchkey",
                           "divisionkey", "unitkey",
                           "sectionkey", "officekey",
                           "deskkey", "regionkey",
                           "zonekey", "floorkey",
                           "levelkey", "towerkey",
                           "blockkey", "suitekey",
                           "roomkey", "hallkey",
                           "wingkey" })
                if (credentialName.Length >
                        credentialSuffix.Length &&
                    credentialName.EndsWith(credentialSuffix,
                        StringComparison.Ordinal))
                    return true;
            switch (credentialName)
            {
                case "token": case "apikey": case "key":
                case "secret": case "password": case "passwd":
                case "auth": case "accesstoken": case "authtoken":
                case "credential": case "credentials":
                case "session": case "sessionid":
                case "jsessionid": case "privatekey":
                case "clientsecret": case "bearertoken":
                // Header-style names as path segments
                // (/x-api-key/<value>, /authorization/<value>)
                // leaked the value into labels/settings.
                case "xapikey": case "authorization":
                case "bearer": case "accesskey":
                case "secretkey": case "apitoken":
                case "refreshtoken": case "idtoken":
                case "authkey": case "signature":
                case "sessiontoken": case "xauthtoken":
                case "apisecret": case "signingkey":
                case "webhooksecret": case "cookie":
                case "pwd": case "passphrase": case "masterkey":
                case "sharedsecret": case "encryptionkey":
                case "jwt": case "otp":
                case "passcode": case "totp":
                case "recoverykey": case "backupcode":
                case "verificationcode": case "securitykey":
                case "mnemonic": case "seedphrase":
                case "accesscode": case "authcode":
                case "otpcode": case "sessionkey":
                case "signingsecret": case "secretaccesskey":
                case "privatetoken":
                case "recoveryphrase": case "clientkey":
                case "appsecret": case "masterpassword":
                case "consumersecret": case "adminpassword":
                case "rootpassword": case "walletkey":
                case "dbpassword": case "databasepassword":
                case "sshkey": case "sshprivatekey":
                case "vaulttoken": case "wifipassword":
                case "smtppassword": case "keystorepassword":
                case "redispassword": case "mysqlpassword":
                case "postgrespassword": case "ldappassword":
                case "vpnpassword": case "proxypassword":
                case "mongodbpassword": case "oraclepassword":
                case "ftppassword": case "mailpassword":
                case "servicepassword":
                case "sqlserverpassword":
                case "windowspassword":
                case "linuxpassword":
                case "gitlabpassword":
                case "githubpassword":
                case "bitbucketpassword":
                case "dockerpassword":
                case "kubernetespassword":
                case "mariadbpassword":
                case "couchdbpassword":
                case "influxdbpassword":
                case "neo4jpassword":
                case "azurepassword":
                case "awspassword":
                case "openapassword":
                case "openaipassword":
                case "anthropicpassword":
                case "googlepassword":
                case "geminipassword":
                case "jenkinspassword":
                case "npmpassword":
                case "pypipassword":
                case "nugetpassword":
                case "cloudflarepassword":
                case "herokupassword":
                case "supabasepassword":
                case "firebasepassword":
                case "netlifypassword":
                case "vercelpassword":
                case "renderpassword":
                case "railwaypassword":
                case "flyiopassword":
                case "digitaloceanpassword":
                case "linodepassword":
                case "vultrpassword":
                    return true;
                default:
                    return false;
            }
        }

        internal static bool IsKeyLikeSegment(string segment)
        {
            if (string.IsNullOrEmpty(segment)) return false;
            string seg = segment.Trim();
            foreach (string prefix in new[]
                     { "sk-", "sk_", "ghp_", "gho_", "github_pat_",
                       "AIza", "xai-", "gsk_", "hf_", "pplx-",
                       "glpat-", "xoxb-", "xoxp-", "ya29.",
                       "dop_v1_", "npm_", "whsec_", "rk_live_",
                       "rk_test_", "xapp-", "pypi-", "GOCSPX-",
                       "shpat_", "shpca_", "shppa_", "shpss_",
                       "sq0csp-", "sq0atp-", "xoxa-", "xoxr-",
                       "xoxs-", "nvapi-", "csk-", "pk_live_",
                       "pk_test_", "doo_v1_", "dor_v1_",
                       "xoxe-", "ghu_", "ghs_", "ghr_",
                       "dckr_pat_", "sbp_", "tvly-",
                       "jina_", "fw_", "lin_api_", "ntn_",
                       "vck_", "sk_live_", "sk_test_",
                       "sq0idp-", "glsoat-", "sb_secret_",
                       "glrt-", "gldt-", "sb_publishable_",
                       "glcbt-", "glagent-", "HRKU-", "dp.st.",
                       "tgp_v1_", "gloas-", "pscale_tkn_",
                       "pscale_pw_", "xkeysib-", "ddapp_", "nfp_",
                       "lsv2_", "phx_", "sntrys_", "phc_" })
                if (seg.StartsWith(prefix, StringComparison.Ordinal))
                    return true;
            if ((seg.StartsWith("AKIA", StringComparison.Ordinal) ||
                 seg.StartsWith("ASIA", StringComparison.Ordinal) ||
                 seg.StartsWith("ABIA", StringComparison.Ordinal) ||
                 seg.StartsWith("ACCA", StringComparison.Ordinal) ||
                 seg.StartsWith("LTAI", StringComparison.Ordinal) ||
                 seg.StartsWith("AKID", StringComparison.Ordinal)) &&
                seg.Length >= 16)
                return true;
            // Short-prefix shapes (Replicate r8_, SendGrid SG.,
            // Databricks dapi) count only at key length, so
            // benign r8_model/dapiary segments stay readable.
            return seg.Length >= 15 &&
                   (seg.StartsWith("r8_", StringComparison.Ordinal) ||
                    seg.StartsWith("re_", StringComparison.Ordinal) ||
                    seg.StartsWith("SG.", StringComparison.Ordinal) ||
                    seg.StartsWith("dapi", StringComparison.Ordinal) ||
                    seg.StartsWith("EAA", StringComparison.Ordinal) ||
                    seg.StartsWith("IGQVJ", StringComparison.Ordinal) ||
                    seg.StartsWith("EAAC", StringComparison.Ordinal) ||
                   seg.StartsWith("pa-", StringComparison.Ordinal) ||
                    // LaunchDarkly sdk-/mob- and Flagsmith ser.
                    // keys count only at key length, so benign
                    // sdk-team/mob-team segments stay readable.
                    seg.StartsWith("sdk-", StringComparison.Ordinal) ||
                    seg.StartsWith("mob-", StringComparison.Ordinal) ||
                    seg.StartsWith("ser.", StringComparison.Ordinal) ||
                    seg.StartsWith("csk_", StringComparison.Ordinal) ||
                    seg.StartsWith("gsk-", StringComparison.Ordinal) ||
                    seg.StartsWith("xai_", StringComparison.Ordinal) ||
                    seg.StartsWith("fal_", StringComparison.Ordinal) ||
                    seg.StartsWith("exa_", StringComparison.Ordinal) ||
                    seg.StartsWith("voy_", StringComparison.Ordinal) ||
                    seg.StartsWith("bfl_", StringComparison.Ordinal) ||
                    seg.StartsWith("luma_", StringComparison.Ordinal) ||
                    seg.StartsWith("hedra_", StringComparison.Ordinal) ||
                    seg.StartsWith("pika_", StringComparison.Ordinal) ||
                    seg.StartsWith("runway_", StringComparison.Ordinal) ||
                    seg.StartsWith("kling_", StringComparison.Ordinal) ||
                    seg.StartsWith("hailuo_", StringComparison.Ordinal) ||
                    seg.StartsWith("minimax_", StringComparison.Ordinal) ||
                    seg.StartsWith("suno_", StringComparison.Ordinal) ||
                    seg.StartsWith("ideogram_", StringComparison.Ordinal) ||
                    seg.StartsWith("recraft_", StringComparison.Ordinal) ||
                    seg.StartsWith("krea_", StringComparison.Ordinal) ||
                    seg.StartsWith("leonardo_", StringComparison.Ordinal) ||
                    seg.StartsWith("heygen_", StringComparison.Ordinal) ||
                    seg.StartsWith("synthesia_", StringComparison.Ordinal) ||
                    seg.StartsWith("elevenlabs_", StringComparison.Ordinal) ||
                    seg.StartsWith("descript_", StringComparison.Ordinal) ||
                    seg.StartsWith("murf_", StringComparison.Ordinal) ||
                    seg.StartsWith("playht_", StringComparison.Ordinal) ||
                    seg.StartsWith("resemble_", StringComparison.Ordinal) ||
                    seg.StartsWith("wellsaid_", StringComparison.Ordinal) ||
                    seg.StartsWith("haiper_", StringComparison.Ordinal) ||
                    seg.StartsWith("vidu_", StringComparison.Ordinal) ||
                    seg.StartsWith("pixverse_", StringComparison.Ordinal) ||
                    seg.StartsWith("viggle_", StringComparison.Ordinal) ||
                    seg.StartsWith("morph_", StringComparison.Ordinal) ||
                    seg.StartsWith("sora_", StringComparison.Ordinal) ||
                    seg.StartsWith("udio_", StringComparison.Ordinal) ||
                    seg.StartsWith("riffusion_", StringComparison.Ordinal));
        }

        /// <summary>Path part of a destination label for consent
        /// prompts: scheme://host:port alone made two tenants/paths
        /// on one host indistinguishable. Query/fragment/userinfo
        /// never shown (they can carry keys); long opaque segments
        /// (account ids, key-like path parts) are masked; ordinary
        /// segments (/v1, /TenantA) stay readable. "" for root.</summary>
        public static string DestinationPathLabel(string baseUrl)
        {
            Uri uri;
            if (string.IsNullOrWhiteSpace(baseUrl) ||
                !Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out uri))
                return "";
            string path = uri.AbsolutePath ?? "";
            if (path.Length <= 1) return "";
            string[] segments = path.Split('/');
            bool maskNext = false;
            for (int i = 0; i < segments.Length; i++)
            {
                string seg = segments[i];
                // Percent-encoding must not hide the ;/= below
                // (token%3DSECRET, v1%3Bsid%3DSECRET): decode first,
                // then mask; a decoded slash stays escaped so the
                // label shape cannot fake extra path segments.
                // Repeatedly: double-encoding (token%253DSECRET)
                // survived one decode with the secret visible.
                for (int pass = 0; pass < 3; pass++)
                {
                    string decoded;
                    try { decoded = Uri.UnescapeDataString(seg); }
                    catch { break; }
                    if (decoded == seg) break;
                    seg = decoded;
                }
                seg = seg.Replace("/", "%2F");
                // Path params (;jsessionid=...) and key=value
                // segments carry session/token values: the consent
                // prompt needs the shape, never the value.
                int semi = seg.IndexOf(';');
                if (semi >= 0) seg = seg.Substring(0, semi);
                int eq = seg.IndexOf('=');
                if (eq > 0) seg = seg.Substring(0, eq) + "=\u2026";
                // token:SECRET colon form, a value segment after
                // a credential-name segment (/token/SECRET), and
                // key-like segments (sk-...) are secrets too,
                // however short.
                int colon = seg.IndexOf(':');
                if (colon > 0 && IsCredentialSegmentName(
                        seg.Substring(0, colon)))
                    seg = seg.Substring(0, colon) + ":\u2026";
                bool credentialName = eq < 0 && colon < 0 &&
                    IsCredentialSegmentName(seg);
                if (maskNext && seg.Length > 0) seg = "\u2026";
                else if (IsKeyLikeSegment(seg)) seg = "\u2026";
                maskNext = credentialName;
                segments[i] = seg;
                if (seg.Length >= 20)
                    segments[i] = seg.Substring(0, 2) + "\u2026" +
                        seg.Substring(seg.Length - 2);
            }
            string label = string.Join("/", segments).TrimEnd('/');
            if (label.Length > 80)
                label = label.Substring(0, 79) + "\u2026";
            return label == "/" ? "" : label;
        }

        /// <summary>Exact Cloudflare Workers AI base shape:
        /// https://api.cloudflare.com/client/v4/accounts/{32-hex}/ai/v1
        /// with no port/userinfo/query/fragment. Host-only validation
        /// let a crafted base send the key to an arbitrary path/port
        /// on that host.</summary>
        public static bool IsCloudflareBaseUrl(string baseUrl)
        {
            Uri parsed;
            if (string.IsNullOrWhiteSpace(baseUrl) ||
                !Uri.TryCreate(baseUrl.Trim().TrimEnd('/'),
                    UriKind.Absolute, out parsed))
                return false;
            if (parsed.Scheme != Uri.UriSchemeHttps ||
                !string.Equals(parsed.Host, "api.cloudflare.com",
                    StringComparison.OrdinalIgnoreCase) ||
                !parsed.IsDefaultPort ||
                !string.IsNullOrEmpty(parsed.UserInfo) ||
                !string.IsNullOrEmpty(parsed.Query) ||
                !string.IsNullOrEmpty(parsed.Fragment))
                return false;
            string[] segments = parsed.AbsolutePath.Split(
                new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length != 6 ||
                segments[0] != "client" || segments[1] != "v4" ||
                segments[2] != "accounts" || segments[4] != "ai" ||
                segments[5] != "v1")
                return false;
            string account = segments[3];
            if (account.Length != 32) return false;
            foreach (char c in account)
                if (!Uri.IsHexDigit(c)) return false;
            return true;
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
            bool plainFallback;
            string text = DetectionText(body, out plainFallback);
            bool namesParameter =
                text.IndexOf("max_completion_tokens",
                    StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("max_tokens",
                    StringComparison.OrdinalIgnoreCase) >= 0;
            if (!namesParameter) return false;
            // A value error ("too large", "exceeds the limit") is not a
            // parameter-name rejection: flipping the name resends the
            // same oversized value and poisons the learned toggle.
            string[] valueErrors =
            {
                "too large", "exceeds", "greater than", "must be positive",
                "must be at least", "out of range"
            };
            if (!plainFallback)
                foreach (string phrase in valueErrors)
                    if (text.IndexOf(phrase,
                            StringComparison.OrdinalIgnoreCase) >= 0)
                        return false;
            // Classic OpenAI shape names both parameters ("'max_tokens'
            // is not supported... Use 'max_completion_tokens' instead");
            // other gateways name only the rejected one, so a rejection
            // phrase tied to either name also counts. Plain-text
            // fallback: both names may be an echoed request, so the
            // clause-bound phrase below must decide.
            if (!plainFallback &&
                text.IndexOf("max_completion_tokens",
                    StringComparison.OrdinalIgnoreCase) >= 0 &&
                text.IndexOf("max_tokens",
                    StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            string[] rejectionPhrases =
            {
                "not supported", "unsupported", "unknown parameter",
                "unrecognized parameter", "unexpected parameter",
                "invalid parameter", "not allowed", "not permitted",
                "extra inputs are not permitted"
            };
            // Same clause as a cap-parameter name, not mere
            // co-presence: "max_tokens: 99999; temperature
            // unsupported" is a value error, not a name rejection.
            foreach (string capName in new[]
                     { "max_completion_tokens", "max_tokens" })
            {
                int at = 0;
                while (true)
                {
                    at = text.IndexOf(capName, at,
                        StringComparison.OrdinalIgnoreCase);
                    if (at < 0) break;
                    string clause = ClauseAround(text, at,
                        capName.Length);
                    if (plainFallback)
                        foreach (string phrase in valueErrors)
                            if (clause.IndexOf(phrase,
                                    StringComparison.OrdinalIgnoreCase) >= 0)
                                return false;
                    foreach (string phrase in rejectionPhrases)
                        if (clause.IndexOf(phrase,
                                StringComparison.OrdinalIgnoreCase) >= 0)
                            return true;
                    at += capName.Length;
                }
            }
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
            int at = FieldMarkerIndex(technicalDetails, "HTTP=");
            if (at < 0) return false;
            int start = at + 5, end = start;
            while (end < technicalDetails.Length &&
                   char.IsDigit(technicalDetails[end])) end++;
            int status;
            return int.TryParse(technicalDetails.Substring(start,
                       end - start), out status) &&
                   (status == 400 || status == 422);
        }

        /// <summary>True for a history/user turn carrying nothing sendable:
        /// Anthropic and Gemini reject empty text parts, so such turns are
        /// dropped instead of emitted as {"text":""}.</summary>
        public static bool IsEmptyTurn(string text, bool hasImages)
        {
            return !hasImages && string.IsNullOrWhiteSpace(text);
        }

        public sealed class ToolCallParts
        {
            public string Id;
            public string Name;
            public string Arguments;
        }

        // Present scalar arguments are malformed protocol,
        // never a runnable empty call; absent/null is "{}".
        private static string ToolArgumentText(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null)
                return "{}";
            return ToolArgumentsJson(token) ??
                "__MALFORMED_NATIVE_TOOL_ARGUMENTS__";
        }

        private static JToken FirstPresentField(JObject obj,
            params string[] fields)
        {
            if (obj != null)
                foreach (string field in fields)
                    if (obj[field] != null &&
                        obj[field].Type != JTokenType.Null)
                        return obj[field];
            return null;
        }

        /// <summary>Non-streaming OpenAI-dialect tool calls as
        /// raw (id, name, argumentsJson) parts. Containers in
        /// every wrapper form: tool_calls/toolCalls as array
        /// or single object, entry with or without the
        /// function wrapper (function as a bare name), args
        /// under arguments/args/input/parameters, message
        /// under choices[0]/choices-object/delta/root
        /// (Ollama), legacy function_call when no tool_calls
        /// parse. Reading only choices[0].message.tool_calls[]
        /// .function.arguments dropped those calls as an
        /// empty turn.</summary>
        // Hosted/server tool entries are provider-side
        // and never execute locally, in streaming deltas
        // exactly as in a non-streaming body, even when
        // they carry the wrapper name. Client-executed
        // types (function/custom/shell/apply_patch calls)
        // stay local.
        public static bool IsHostedToolType(JToken typeToken)
        {
            string entryType = NormalizePartType(
                ScalarText(typeToken));
            if (entryType.Length == 0 ||
                entryType == "function" ||
                entryType == "function_call" ||
                entryType == "tool_call" ||
                entryType == "tool_use" ||
                entryType == "custom" ||
                entryType == "custom_tool_call" ||
                entryType == "shell_call" ||
                entryType == "local_shell_call" ||
                entryType == "apply_patch_call")
                return false;
            if (entryType.Contains("server") ||
                entryType.Contains("hosted") ||
                entryType.Contains("tool_result"))
                return true;
            switch (entryType)
            {
                case "web_search":
                case "web_search_preview":
                case "file_search":
                case "code_interpreter":
                case "computer_use":
                case "computer_use_preview":
                case "image_generation":
                case "mcp":
                    return true;
            }
            return entryType.EndsWith("_call",
                StringComparison.Ordinal);
        }

        // Index-keyed object ({"0":{...},"1":{...}}) is a JS
        // gateway's serialisation of the same array; reading
        // it as one entry dropped every call/block. Null when
        // any key is not a non-negative index (a genuine
        // single object stays a single entry).
        private static List<JObject> IndexedObjectEntries(
            JObject obj)
        {
            if (obj == null || obj.Count == 0) return null;
            var indexed = new List<KeyValuePair<int, JObject>>();
            foreach (var prop in obj.Properties())
            {
                int index;
                var entry = ValueObject(prop.Value);
                if (entry == null ||
                    !int.TryParse(prop.Name, out index) ||
                    index < 0)
                    return null;
                indexed.Add(new KeyValuePair<int, JObject>(
                    index, entry));
            }
            return indexed.OrderBy(pair => pair.Key)
                .Select(pair => pair.Value).ToList();
        }

        public static List<ToolCallParts> ParseOpenAiToolCallParts(
            JObject root)
        {
            var result = new List<ToolCallParts>();
            if (root == null) return result;
            // Every container level may carry the {value}
            // wrapper (choices/message/delta/tool_calls/
            // entry/function/function_call): reading only
            // bare containers dropped those calls as an
            // empty turn or decoded an empty-name call.
            var nodes = new List<JObject>();
            var choices = ValueArray(root["choices"]);
            var choice = choices == null
                ? ValueObject(root["choices"])
                : choices.Select(ValueObject)
                    .FirstOrDefault(c => c != null);
            if (choice != null)
            {
                var message = ValueObject(choice["message"]);
                if (message != null) nodes.Add(message);
                var delta = ValueObject(choice["delta"]);
                if (delta != null) nodes.Add(delta);
                nodes.Add(choice);
            }
            var rootMessage = ValueObject(root["message"]);
            if (rootMessage != null) nodes.Add(rootMessage);
            var rootDelta = ValueObject(root["delta"]);
            if (rootDelta != null) nodes.Add(rootDelta);
            nodes.Add(root);
            foreach (var node in nodes)
            {
                var callsToken = node["tool_calls"] ??
                                 node["toolCalls"];
                var entries = new List<JObject>();
                var callsArray = ValueArray(callsToken);
                if (callsArray != null)
                    entries.AddRange(callsArray
                        .Select(ValueObject)
                        .Where(e => e != null));
                else if (ValueObject(callsToken) != null)
                {
                    var indexed = IndexedObjectEntries(
                        ValueObject(callsToken));
                    if (indexed != null)
                        entries.AddRange(indexed);
                    else
                        entries.Add(ValueObject(callsToken));
                }
                foreach (var entry in entries)
                {
                    // Hosted/server tool entries are
                    // provider-side and never execute locally
                    // (sibling of the Anthropic
                    // server_tool_use guard), even inside
                    // tool_calls carrying the wrapper name.
                    if (IsHostedToolType(entry["type"]))
                        continue;
                    var function = ValueObject(entry["function"]);
                    string name = ScalarText(
                        FirstPresentField(function, "name")) ??
                        ScalarText(entry["function"]) ??
                        ScalarText(FirstPresentField(entry,
                            "name", "tool", "function_name")) ??
                        "";
                    JToken args = FirstPresentField(function,
                            "arguments", "args", "input",
                            "parameters") ??
                        FirstPresentField(entry,
                            "arguments", "args", "input",
                            "parameters");
                    result.Add(new ToolCallParts
                    {
                        Id = ScalarText(FirstPresentField(entry,
                                "id", "call_id",
                                "tool_call_id")) ?? "",
                        Name = name.Trim(),
                        Arguments = ToolArgumentText(args)
                    });
                }
                if (result.Count > 0) return result;
                var legacy = ValueObject(node["function_call"]);
                if (legacy == null)
                {
                    var legacyArray =
                        ValueArray(node["function_call"]);
                    if (legacyArray != null)
                        legacy = legacyArray
                            .Select(ValueObject)
                            .FirstOrDefault(e => e != null);
                }
                if (legacy != null)
                {
                    result.Add(new ToolCallParts
                    {
                        Id = "",
                        Name = (ScalarText(legacy["name"]) ?? "")
                            .Trim(),
                        Arguments = ToolArgumentText(
                            FirstPresentField(legacy,
                                "arguments", "args", "input",
                                "parameters"))
                    });
                    return result;
                }
            }
            return result;
        }

        /// <summary>Non-streaming Anthropic tool_use blocks as
        /// raw parts: content as array or single block,
        /// separator/spaced type spelling ("tool-use"),
        /// input under input/arguments/args/parameters.
        /// server_tool_use blocks are provider-side and are
        /// never executed locally.</summary>
        public static List<ToolCallParts>
            ParseAnthropicToolCallParts(JObject root)
        {
            var result = new List<ToolCallParts>();
            if (root == null) return result;
            var roots = new List<JObject> { root };
            var message = ValueObject(root["message"]);
            if (message != null) roots.Add(message);
            foreach (var candidate in roots)
            {
                // {value} message/content/block wrappers
                // are the same blocks.
                var parts = new List<JObject>();
                var contentArray = ValueArray(candidate["content"]);
                if (contentArray != null)
                    parts.AddRange(contentArray
                        .Select(ValueObject)
                        .Where(e => e != null));
                else if (ValueObject(candidate["content"]) != null)
                {
                    var indexed = IndexedObjectEntries(
                        ValueObject(candidate["content"]));
                    if (indexed != null)
                        parts.AddRange(indexed);
                    else
                        parts.Add(
                            ValueObject(candidate["content"]));
                }
                foreach (var part in parts)
                {
                    if (NormalizePartType(
                            ScalarText(part["type"])) !=
                        "tool_use")
                        continue;
                    result.Add(new ToolCallParts
                    {
                        Id = ScalarText(part["id"]) ?? "",
                        Name = (ScalarText(part["name"]) ?? "")
                            .Trim(),
                        Arguments = ToolArgumentText(
                            FirstPresentField(part,
                                "input", "arguments", "args",
                                "parameters"))
                    });
                }
                if (result.Count > 0) return result;
            }
            return result;
        }

        // Placeholder tool arguments in any quoting/numeric-zero
        // spelling ("'null'", "\"0.000\"", "-0.00", "0e0") are
        // not a complete call: enumerating spellings missed a
        // new one every gateway, so strip quote layers and
        // classify the bare token / numeric value instead.
        private static bool IsPlaceholderToolArgs(string compactArgs)
        {
            string token = (compactArgs ?? "").ToLowerInvariant();
            // Quote layers and bracket wrappers ("[null]",
            // "(0.00)", "{'pending'}") are the same placeholder;
            // stripping only quotes counted them complete. A
            // real object/array strips to its inner JSON, which
            // is never a bare placeholder token below.
            for (int pass = 0; pass < 4 && token.Length >= 2; pass++)
            {
                char first = token[0], last = token[token.Length - 1];
                if ((first == '"' && last == '"') ||
                    (first == '\'' && last == '\'') ||
                    (first == '[' && last == ']') ||
                    (first == '(' && last == ')') ||
                    (first == '<' && last == '>') ||
                    (first == '\u00AB' && last == '\u00BB') ||
                    (first == '\u2039' && last == '\u203A') ||
                    (first == '`' && last == '`') ||
                    (first == '\u2018' && last == '\u2019') ||
                    (first == '\u201C' && last == '\u201D') ||
                    (first == '\u300A' && last == '\u300B') ||
                    (first == '\u3008' && last == '\u3009') ||
                    (first == '\u3010' && last == '\u3011') ||
                    (first == '\u3014' && last == '\u3015') ||
                    (first == '\u3016' && last == '\u3017') ||
                    (first == '\u3018' && last == '\u3019') ||
                    (first == '\u301A' && last == '\u301B') ||
                    (System.Globalization.CharUnicodeInfo
                         .GetUnicodeCategory(first) ==
                         System.Globalization.UnicodeCategory
                             .OpenPunctuation &&
                     System.Globalization.CharUnicodeInfo
                         .GetUnicodeCategory(last) ==
                         System.Globalization.UnicodeCategory
                             .ClosePunctuation) ||
                    (System.Globalization.CharUnicodeInfo
                         .GetUnicodeCategory(first) ==
                         System.Globalization.UnicodeCategory
                             .InitialQuotePunctuation &&
                     System.Globalization.CharUnicodeInfo
                         .GetUnicodeCategory(last) ==
                         System.Globalization.UnicodeCategory
                             .FinalQuotePunctuation) ||
                    (first == '{' && last == '}'))
                    token = token.Substring(1, token.Length - 2);
                else break;
            }
            switch (token)
            {
                case "": case "{}": case "[]": case "null":
                case "undefined": case "none": case "nil":
                case "false": case "true": case "empty":
                case "nan": case "void": case "na": case "n/a":
                case "missing": case "pending":
                case "placeholder": case "tbd": case "unknown":
                case "infinity": case "+infinity":
                case "-infinity": case "inf": case "+inf":
                case "-inf": case "...": case "\u2026":
                case "\u2014": case "\u2013": case "\u00B7\u00B7\u00B7":
                case "--": case "-": case "n.a.":
                case "\u2022": case "\u00B7":
                case "\u25E6": case "\u25CB":
                case "\u25A0": case "\u25A1":
                case "\u25C6": case "\u25C7":
                case "\u25CF": case "\u25CE":
                case "\u25B2": case "\u25BC":
                case "\u2605": case "\u2606":
                    return true;
            }
            // Any single OtherSymbol (star/heart/suit) is the
            // same placeholder glyph; a single letter is not.
            // Same root for any single MathSymbol (forall/in),
            // CurrencySymbol ($) or LetterNumber (roman numeral).
            if (token.Length == 1 &&
                (System.Globalization.CharUnicodeInfo
                    .GetUnicodeCategory(token[0]) ==
                    System.Globalization.UnicodeCategory.OtherSymbol ||
                 System.Globalization.CharUnicodeInfo
                    .GetUnicodeCategory(token[0]) ==
                    System.Globalization.UnicodeCategory.MathSymbol ||
                 System.Globalization.CharUnicodeInfo
                    .GetUnicodeCategory(token[0]) ==
                    System.Globalization.UnicodeCategory.CurrencySymbol ||
                 System.Globalization.CharUnicodeInfo
                    .GetUnicodeCategory(token[0]) ==
                    System.Globalization.UnicodeCategory.LetterNumber ||
                 System.Globalization.CharUnicodeInfo
                    .GetUnicodeCategory(token[0]) ==
                    System.Globalization.UnicodeCategory.ModifierSymbol ||
                 System.Globalization.CharUnicodeInfo
                    .GetUnicodeCategory(token[0]) ==
                    System.Globalization.UnicodeCategory.OtherNumber))
                return true;
            double number;
            return double.TryParse(token,
                       System.Globalization.NumberStyles.Float,
                       System.Globalization.CultureInfo.InvariantCulture,
                       out number) &&
                   number == 0.0;
        }

        /// <summary>Unlinked split: an index-only name half and an
        /// id-only arguments half with no linking delta. When those
        /// are the ONLY two non-empty accumulators and their ids are
        /// compatible, they are one call; anything ambiguous stays
        /// malformed for the repair path, never guessed.</summary>
        public static List<ToolCallParts> MergeUnlinkedToolHalves(
            List<ToolCallParts> parts)
        {
            if (parts == null) return new List<ToolCallParts>();
            ToolCallParts nameHalf = null, argsHalf = null;
            var nameHalves = new List<ToolCallParts>();
            int argsHalves = 0;
            int nonEmpty = 0;
            foreach (var part in parts)
            {
                if (part == null) continue;
                bool hasName = !string.IsNullOrWhiteSpace(part.Name);
                // Placeholder args ("{}", "null", "[]") are not a
                // complete call beside a nameless real-args half:
                // counting them complete executed name+{} routine
                // and dropped the real arguments.
                string compactArgs = (part.Arguments ?? "")
                    .Replace(" ", "").Replace("\t", "")
                    .Replace("\r", "").Replace("\n", "");
                bool hasArgs = compactArgs.Length > 0 &&
                    !IsPlaceholderToolArgs(compactArgs);
                if (!hasName && !hasArgs) continue;
                nonEmpty++;
                if (hasName && !hasArgs)
                { nameHalf = part; nameHalves.Add(part); }
                else if (!hasName && hasArgs)
                { argsHalf = part; argsHalves++; }
            }
            if (nonEmpty != 2 || nameHalf == null || argsHalf == null)
            {
                // Ambiguous split (>2 parts with both half kinds):
                // guessing which name owns the arguments could
                // execute a write with invented/empty input, and
                // leaving the halves plain decoded name+{} calls.
                // Mark the name halves malformed so the repair
                // path, not the executor, sees them.
                if (nonEmpty > 2 && nameHalves.Count > 0 &&
                    argsHalves > 0)
                    foreach (var half in nameHalves)
                        half.Arguments =
                            "__MALFORMED_NATIVE_TOOL_ARGUMENTS__";
                return parts;
            }
            if (!string.IsNullOrEmpty(nameHalf.Id) &&
                !string.IsNullOrEmpty(argsHalf.Id) &&
                !string.Equals(nameHalf.Id, argsHalf.Id,
                    StringComparison.Ordinal))
            {
                // Different ids prove these are two incomplete
                // calls, not one: the name half must not decode
                // to an executable name+{} while the other
                // call's real arguments are dropped.
                nameHalf.Arguments =
                    "__MALFORMED_NATIVE_TOOL_ARGUMENTS__";
                return parts;
            }
            if (string.IsNullOrEmpty(nameHalf.Id))
                nameHalf.Id = argsHalf.Id;
            nameHalf.Arguments = argsHalf.Arguments;
            var result = new List<ToolCallParts>();
            foreach (var part in parts)
                if (!object.ReferenceEquals(part, argsHalf))
                    result.Add(part);
            return result;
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
            // A padded name is the same tool: entering it in
            // the enum verbatim (and deduping it apart from
            // its trimmed twin) let the model return only a
            // name the executor whitelist rejects.
            foreach (string raw in toolNames ?? Enumerable.Empty<string>())
            {
                string name = (raw ?? "").Trim();
                if (name.Length > 0 && seen.Add(name))
                    names.Add(name);
            }
            var toolProperty = new JObject
            {
                ["type"] = "string",
                ["description"] = "Exact OMNIX tool name from the hard whitelist."
            };
            // An empty enum is invalid in Gemini's schema
            // dialect and rejects the whole request; omit
            // it when no name survives (the executor
            // whitelist still constrains the call).
            if (names.Count > 0) toolProperty["enum"] = names;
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
                            ["tool"] = toolProperty,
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

        /// <summary>
        /// New suffix when a streamed fragment is a cumulative resend
        /// (the whole accumulated value plus more, or an exact repeat),
        /// else null when it is an ordinary delta. For JSON tool
        /// arguments a fragment restarting from the accumulated prefix
        /// can only be a cumulative gateway: appending it corrupted
        /// the arguments into unparseable JSON.
        /// </summary>
        /// Anthropic requires max_tokens; the old 4096 default silently
        /// truncated long database/tool answers (normal requests carry
        /// no explicit cap). Modern Claude models accept far more; an
        /// explicit caller cap still wins.
        public const int AnthropicDefaultMaxTokens = 16384;

        public static string CumulativeSuffix(string accumulated, string fragment)
        {
            if (string.IsNullOrEmpty(accumulated) ||
                string.IsNullOrEmpty(fragment))
                return null;
            if (fragment.Length >= accumulated.Length &&
                fragment.StartsWith(accumulated, StringComparison.Ordinal))
            {
                string ordinalSuffix =
                    fragment.Substring(accumulated.Length);
                // Ordinal prefix ending on a high surrogate
                // whose pair arrives in the other encoding
                // (escaped prefix, literal low surrogate)
                // must complete in the prefix encoding.
                bool escapedHigh;
                if (EndsWithHighSurrogate(accumulated,
                        out escapedHigh))
                    ordinalSuffix = CompleteSurrogateSuffix(
                        ordinalSuffix, escapedHigh);
                return ordinalSuffix;
            }
            // Pretty-print resend: a cumulative gateway that
            // re-serialises the JSON arguments (compact ->
            // pretty or the reverse) resends the same
            // document with different whitespace OUTSIDE
            // strings. Ordinal-prefix matching missed it
            // and appending the resend corrupted the
            // arguments. Only JSON-shaped values qualify,
            // and whitespace inside a string must match
            // exactly, so ordinary text deltas and
            // divergent values stay ordinary deltas.
            string accHead = accumulated.TrimStart(
                '\uFEFF', ' ', '\t', '\r', '\n');
            string fragHead = fragment.TrimStart(
                '\uFEFF', ' ', '\t', '\r', '\n');
            if (accHead.Length == 0 || fragHead.Length == 0 ||
                (accHead[0] != '{' && accHead[0] != '[') ||
                fragHead[0] != accHead[0])
                return null;
            int a = 0, f = 0;
            bool inString = false;
            char lastAccUnit = '\0', lastFragUnit = '\0';
            bool lastAccEscaped = false;
            bool lastWasStringUnit = false;
            while (true)
            {
                if (!inString)
                {
                    while (a < accumulated.Length &&
                           char.IsWhiteSpace(accumulated[a])) a++;
                    while (f < fragment.Length &&
                           char.IsWhiteSpace(fragment[f])) f++;
                }
                if (a >= accumulated.Length)
                {
                    string suffix = fragment.Substring(f);
                    if (suffix.Trim().Length == 0)
                        return "";
                    // Prefix ends on a high surrogate and
                    // the pair arrives in the other
                    // encoding: complete it in the prefix
                    // encoding or the appended arguments
                    // carry a lone surrogate.
                    if (lastWasStringUnit &&
                        char.IsHighSurrogate(lastAccUnit))
                        suffix = CompleteSurrogateSuffix(
                            suffix, lastAccEscaped);
                    return suffix;
                }
                if (f >= fragment.Length)
                {
                    // Snapshot ending on a high surrogate
                    // whose pair is the accumulated next
                    // unit is nothing new, like a snapshot
                    // ending mid-escape.
                    if (lastWasStringUnit &&
                        char.IsHighSurrogate(lastFragUnit) &&
                        a < accumulated.Length)
                    {
                        int nextLen; bool nextDelim;
                        char nextUnit = DecodeStringUnit(
                            accumulated, a, out nextLen,
                            out nextDelim);
                        if (!nextDelim &&
                            char.IsLowSurrogate(nextUnit))
                            return "";
                    }
                    return null;
                }
                if (inString)
                {
                    // Mid-escape cut: the streamed prefix can
                    // end inside an escape ("\u00", a lone
                    // "\") while the cumulative resend
                    // re-serialises pretty/escape-equivalent.
                    // The cut tail is a prefix of the resend's
                    // next unit, so the suffix completes the
                    // escape instead of appending the resend
                    // and corrupting the arguments. A resend
                    // snapshot ending mid-escape is nothing
                    // new when its cut tail could encode the
                    // accumulated next unit.
                    string accCut = IncompleteEscapeTail(
                        accumulated, a);
                    string fragCut = IncompleteEscapeTail(
                        fragment, f);
                    if (accCut != null && fragCut != null)
                        return EscapeCutsCompatible(
                            accCut, fragCut) ? "" : null;
                    if (accCut != null)
                    {
                        int cutLen; bool cutDelim;
                        char cutUnit = DecodeStringUnit(
                            fragment, f, out cutLen,
                            out cutDelim);
                        string completion = cutDelim ? null
                            : EscapeCompletion(accCut, cutUnit);
                        if (completion == null) return null;
                        string remainder =
                            fragment.Substring(f + cutLen);
                        // Completing a cut escape to a high
                        // surrogate: its pair must follow in
                        // escaped form, not literal.
                        if (char.IsHighSurrogate(cutUnit))
                            remainder =
                                CompleteSurrogateSuffix(
                                    remainder, true);
                        return completion + remainder;
                    }
                    if (fragCut != null)
                    {
                        int cutLen; bool cutDelim;
                        char cutUnit = DecodeStringUnit(
                            accumulated, a, out cutLen,
                            out cutDelim);
                        return !cutDelim &&
                            EscapeCompletion(fragCut,
                                cutUnit) != null
                            ? "" : null;
                    }
                    // Escape-equivalent resend: the same
                    // string re-serialised with \uXXXX / \/
                    // / \n escapes (or the reverse) is the
                    // same document; char matching missed it
                    // and appending corrupted the arguments.
                    // Compare decoded string units; a literal
                    // closing quote only matches a literal
                    // closing quote, never an escaped one.
                    int lenA, lenF;
                    bool delimA, delimF;
                    char unitA = DecodeStringUnit(
                        accumulated, a, out lenA, out delimA);
                    char unitF = DecodeStringUnit(
                        fragment, f, out lenF, out delimF);
                    if (unitA != unitF || delimA != delimF)
                        return null;
                    a += lenA; f += lenF;
                    lastAccUnit = unitA;
                    lastFragUnit = unitF;
                    lastAccEscaped = lenA > 1;
                    lastWasStringUnit = !delimA;
                    if (delimA) inString = false;
                    continue;
                }
                if (accumulated[a] != fragment[f]) return null;
                if (accumulated[a] == '"') inString = true;
                lastWasStringUnit = false;
                a++; f++;
            }
        }

        // One JSON string unit at s[i]: a literal char, or
        // an escape sequence decoded to its char. delim is
        // true only for an unescaped closing quote.
        private static char DecodeStringUnit(string s, int i,
            out int length, out bool delim)
        {
            delim = false;
            length = 1;
            if (s[i] != '\\' || i + 1 >= s.Length)
            {
                delim = s[i] == '"';
                return s[i];
            }
            char esc = s[i + 1];
            switch (esc)
            {
                case '"': length = 2; return '"';
                case '\\': length = 2; return '\\';
                case '/': length = 2; return '/';
                case 'b': length = 2; return '\b';
                case 'f': length = 2; return '\f';
                case 'n': length = 2; return '\n';
                case 'r': length = 2; return '\r';
                case 't': length = 2; return '\t';
                case 'u':
                    if (i + 5 < s.Length)
                    {
                        int code;
                        if (int.TryParse(
                                s.Substring(i + 2, 4),
                                System.Globalization.NumberStyles
                                    .HexNumber,
                                System.Globalization.CultureInfo
                                    .InvariantCulture, out code))
                        {
                            length = 6;
                            return (char)code;
                        }
                    }
                    return s[i];
                default: return s[i];
            }
        }

        // The incomplete escape at s[i..] when the string
        // ends inside it: a lone "\", or "\u" plus fewer
        // than four hex digits. Null otherwise (a complete
        // escape, an invalid one, or more text follows).
        private static string IncompleteEscapeTail(string s,
            int i)
        {
            if (i >= s.Length || s[i] != '\\') return null;
            if (i == s.Length - 1) return "\\";
            if (s[i + 1] != 'u' || s.Length - i >= 6)
                return null;
            for (int k = i + 2; k < s.Length; k++)
                if (!Uri.IsHexDigit(s[k])) return null;
            return s.Substring(i);
        }

        // Text completing a cut escape so it decodes to
        // unit, or null when the cut digits cannot encode
        // it ("\u01" can never become "A").
        private static string EscapeCompletion(string cut,
            char unit)
        {
            if (cut == "\\")
            {
                switch (unit)
                {
                    case '"': return "\"";
                    case '\\': return "\\";
                    case '/': return "/";
                    case '\b': return "b";
                    case '\f': return "f";
                    case '\n': return "n";
                    case '\r': return "r";
                    case '\t': return "t";
                    default:
                        return "u" + ((int)unit).ToString(
                            "x4", System.Globalization
                                .CultureInfo.InvariantCulture);
                }
            }
            string hex = ((int)unit).ToString("x4",
                System.Globalization.CultureInfo
                    .InvariantCulture);
            string digits = cut.Substring(2);
            return hex.StartsWith(digits,
                    StringComparison.OrdinalIgnoreCase)
                ? hex.Substring(digits.Length) : null;
        }

        // Two cut escapes can be the same unit when one is
        // a prefix of the other ("\" / "\u0" / "\u00").
        private static bool EscapeCutsCompatible(string a,
            string b)
        {
            return a.StartsWith(b,
                    StringComparison.OrdinalIgnoreCase) ||
                b.StartsWith(a,
                    StringComparison.OrdinalIgnoreCase);
        }

        // Suffix completing a high surrogate: when its
        // low-surrogate pair arrives in the opposite
        // encoding (literal after an escaped high, or
        // escaped after a literal high), re-encode the
        // pair in the accumulated encoding so the
        // appended JSON carries one valid pair.
        private static string CompleteSurrogateSuffix(
            string suffix, bool accumulatedEscaped)
        {
            if (string.IsNullOrEmpty(suffix)) return suffix;
            if (accumulatedEscaped &&
                char.IsLowSurrogate(suffix[0]))
                return "\\u" + ((int)suffix[0]).ToString(
                    "x4", System.Globalization
                        .CultureInfo.InvariantCulture) +
                    suffix.Substring(1);
            if (!accumulatedEscaped &&
                suffix.Length >= 6 && suffix[0] == '\\' &&
                (suffix[1] == 'u' || suffix[1] == 'U'))
            {
                int code;
                if (int.TryParse(suffix.Substring(2, 4),
                        System.Globalization.NumberStyles
                            .HexNumber,
                        System.Globalization.CultureInfo
                            .InvariantCulture, out code) &&
                    char.IsLowSurrogate((char)code))
                    return (char)code + suffix.Substring(6);
            }
            return suffix;
        }

        // Whether text ends on a high surrogate, literal
        // or as a \uXXXX escape (an escaped backslash
        // before the u is literal text, not an escape).
        private static bool EndsWithHighSurrogate(
            string text, out bool escaped)
        {
            escaped = false;
            if (string.IsNullOrEmpty(text)) return false;
            if (char.IsHighSurrogate(text[text.Length - 1]))
                return true;
            if (text.Length < 6 ||
                text[text.Length - 6] != '\\' ||
                (text[text.Length - 5] != 'u' &&
                 text[text.Length - 5] != 'U'))
                return false;
            int code;
            if (!int.TryParse(
                    text.Substring(text.Length - 4, 4),
                    System.Globalization.NumberStyles
                        .HexNumber,
                    System.Globalization.CultureInfo
                        .InvariantCulture, out code) ||
                !char.IsHighSurrogate((char)code))
                return false;
            int run = 0;
            for (int i = text.Length - 7;
                 i >= 0 && text[i] == '\\'; i--)
                run++;
            if (run % 2 == 1) return false;
            escaped = true;
            return true;
        }

        // Thought flag as boolean or string "true" (weak proxy
        // re-serialisation): either way it is reasoning, never
        // assistant text or an executable call.
        internal static bool IsThoughtPart(JObject part)
        {
            // thought:1 / "yes" (weak proxy re-serialisation)
            // is the same flag; reading only true/"true"
            // leaked reasoning into assistant text and let a
            // thought functionCall execute.
            // thought:{value:true} is the same flag;
            // reading only the bare scalar leaked the
            // reasoning and executed thought calls.
            JToken thought = UnwrapValue(part["thought"]);
            string thoughtText = (SafeString(thought) ?? "")
                .Trim();
            return SafeBool(thought) == true ||
                   SafeInt(thought) == 1 ||
                   string.Equals(thoughtText, "true",
                       StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(thoughtText, "yes",
                       StringComparison.OrdinalIgnoreCase) ||
                   thoughtText == "1";
        }

        /// <summary>Text of one Gemini response/chunk (candidates[0].content.parts[].text).</summary>
        // Gemini candidate containers in every wrapper form:
        // candidates as a single object, parts as a single
        // object, content as a bare string. Reading only the
        // array/array form dropped the whole answer as empty.
        private static List<JToken> GeminiParts(JObject root,
            out string bareContent)
        {
            bareContent = null;
            var result = new List<JToken>();
            if (root == null) return result;
            JObject candidate = null;
            // {value}-wrapped candidates/candidate/content/
            // parts containers are the same candidate;
            // bare-container-only reading dropped the
            // whole answer (bare content {value:"hi"}
            // read as an empty turn).
            var candidates = UnwrapValue(root["candidates"]) as JArray;
            if (candidates != null)
                candidate = candidates.OfType<JObject>()
                    .FirstOrDefault();
            else
                candidate = UnwrapValue(root["candidates"]) as JObject;
            if (candidate != null)
                candidate = UnwrapValue(candidate) as JObject ?? candidate;
            if (candidate == null && root["candidates"] == null)
            {
                // The candidate without its wrapper: under a
                // singular "candidate" key, or the root
                // itself carrying content/parts. Requiring
                // candidates[] dropped that answer as an
                // empty turn. An explicit empty candidates
                // array is NOT resurrected from root fields,
                // and a root with neither content nor parts
                // (an error body) is not a candidate.
                candidate = UnwrapValue(root["candidate"]) as JObject;
                if (candidate == null &&
                    UnwrapValue(root["candidate"]) is JArray)
                    candidate = ((JArray)UnwrapValue(root["candidate"]))
                        .OfType<JObject>().FirstOrDefault();
                if (candidate != null)
                    candidate = UnwrapValue(candidate) as JObject ?? candidate;
                if (candidate == null &&
                    RootLooksLikeGeminiCandidate(root))
                    candidate = root;
            }
            if (candidate == null) return result;
            JToken contentToken = UnwrapValue(candidate["content"]);
            bareContent = SafeString(contentToken);
            // content as a bare part array, parts directly
            // on the candidate, or parts as a bare string
            // are the same candidate without one wrapper
            // layer; reading only content.parts[] dropped
            // the whole answer as an empty turn.
            if (!(contentToken is JObject))
                AddGeminiPartTokens(result, contentToken);
            var content = contentToken as JObject;
            if (content != null)
                AddGeminiPartTokens(result,
                    UnwrapValue(content["parts"]));
            AddGeminiPartTokens(result,
                UnwrapValue(candidate["parts"]));
            if (result.Count == 0)
                bareContent = bareContent ??
                    ScalarText(candidate["text"]);
            return result;
        }

        // Root-as-candidate shape check: parts on the root,
        // content as an object/string, or a content array
        // of untyped Gemini parts. A content array of
        // TYPED parts is the Anthropic/OpenAI block shape,
        // not a Gemini candidate -- claiming it here made
        // an unknown typed block read as Gemini text.
        private static bool RootLooksLikeGeminiCandidate(
            JObject root)
        {
            if (root["parts"] != null) return true;
            var content = UnwrapValue(root["content"]);
            if (content == null) return false;
            if (content is JObject) return true;
            if (content.Type == JTokenType.String) return true;
            var array = content as JArray;
            if (array == null) return false;
            foreach (JToken item in array)
            {
                if (item.Type == JTokenType.String)
                    return true;
                var part = item as JObject;
                if (part != null && part["type"] == null &&
                    (part["text"] != null ||
                     part["functionCall"] != null ||
                     part["function_call"] != null ||
                     part["inlineData"] != null ||
                     part["inline_data"] != null ||
                     part["thought"] != null))
                    return true;
            }
            return false;
        }

        private static void AddGeminiPartTokens(
            List<JToken> result, JToken token)
        {
            token = UnwrapValue(token);
            var array = token as JArray;
            if (array != null)
            {
                foreach (JToken item in array)
                {
                    JToken unwrapped = UnwrapValue(item);
                    // A part wrapped as {value:{text:...}}
                    // is the same part; only unwrap when
                    // the inner value is itself a part/
                    // string, so a genuine part carrying a
                    // "value" field beside text survives.
                    var itemObj = item as JObject;
                    if (itemObj != null &&
                        itemObj["text"] == null &&
                        itemObj["functionCall"] == null &&
                        itemObj["function_call"] == null &&
                        itemObj["thought"] == null &&
                        (unwrapped is JObject ||
                         unwrapped is JArray ||
                         (unwrapped is JValue &&
                          unwrapped.Type == JTokenType.String)))
                        AddGeminiPartTokens(result, unwrapped);
                    else
                        result.Add(item);
                }
                return;
            }
            if (token is JObject || token is JValue &&
                token.Type == JTokenType.String)
                result.Add(token);
        }

        // Part text in any container: bare string, {value},
        // or a nested part array -- the same shapes
        // ExtractOpenAiContent already reads for OpenAI.
        internal static string GeminiPartText(JObject part)
        {
            return ExtractOpenAiContent(part["text"]);
        }

        // Shared Gemini part navigation for the native
        // adapter: its own SelectToken path died on any
        // {value} candidates/content/parts intermediate
        // and dropped the whole answer/tool call.
        internal static List<JToken> GeminiPartTokens(
            JObject root, out string bareContent)
        {
            return GeminiParts(root, out bareContent);
        }

        public static string ParseGeminiText(JObject root)
        {
            string bareContent;
            var parts = GeminiParts(root, out bareContent);
            if (bareContent != null) return bareContent;
            bool hasStringTextPart = false;
            foreach (JToken probe in parts)
            {
                var probePart = probe as JObject;
                if (probePart != null && !IsThoughtPart(probePart) &&
                    SafeString(probePart["text"]) != null)
                    hasStringTextPart = true;
            }
            var sb = new StringBuilder();
            bool seenObjectPart = false;
            foreach (JToken item in parts)
            {
                // Bare string parts (weak gateways) are text too;
                // a bare fragment trailing genuine text is junk.
                string bare = SafeString(item);
                if (bare != null)
                {
                    if (!seenObjectPart || !hasStringTextPart)
                        sb.Append(bare);
                    continue;
                }
                var part = item as JObject;
                if (part == null) continue;
                seenObjectPart = true;
                // Thought parts are model reasoning, never assistant text.
                if (IsThoughtPart(part)) continue;
                // Non-string (numeric) text beside genuine string
                // text is a stray fragment; alone it is the answer.
                if (hasStringTextPart && part["text"] != null &&
                    (part["text"].Type == JTokenType.Integer ||
                     part["text"].Type == JTokenType.Float))
                    continue;
                string text = GeminiPartText(part);
                if (text != null) sb.Append(text);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Thought/reasoning text of one Gemini response/chunk
        /// (parts with thought=true). Counted as reasoning chars; the
        /// custom-Gemini client path dropped it and reported zero.
        /// </summary>
        public static string ParseGeminiThoughtText(JObject root)
        {
            string bareContent;
            var parts = GeminiParts(root, out bareContent);
            var sb = new StringBuilder();
            foreach (var part in parts.OfType<JObject>())
            {
                if (!IsThoughtPart(part)) continue;
                string text = GeminiPartText(part);
                if (text != null) sb.Append(text);
            }
            return sb.ToString();
        }

        /// <summary>Function calls of one Gemini response/chunk as (name, argsJson) pairs.</summary>
        public static List<KeyValuePair<string, string>> ParseGeminiFunctionCalls(JObject root)
        {
            var result = new List<KeyValuePair<string, string>>();
            string bareContent;
            var parts = GeminiParts(root, out bareContent);
            foreach (var part in parts.OfType<JObject>())
            {
                // Thought parts are reasoning, never executed calls
                // (ParseGeminiText already skips them for text).
                if (IsThoughtPart(part)) continue;
                // Snake_case is the same protobuf field
                // (function_call/inline_data): reading only
                // camelCase dropped the call as an empty turn.
                // functionCall as an array is the same
                // call(s) without the single-object wrapper.
                var callToken = part["functionCall"] ??
                                part["function_call"];
                // A bare part carrying name/args without the
                // functionCall wrapper is the same call; a
                // text part that merely mentions a name is
                // not (thought parts are skipped above).
                if (callToken == null && part["text"] == null &&
                    part["name"] != null &&
                    (part["args"] != null ||
                     part["arguments"] != null ||
                     part["parameters"] != null ||
                     part["input"] != null))
                    callToken = part;
                var callArray = callToken as JArray;
                if (callArray != null)
                {
                    foreach (var nested in
                             callArray.OfType<JObject>())
                    {
                        var holder = new JObject
                        {
                            ["functionCall"] = nested.DeepClone()
                        };
                        var rootHolder = new JObject
                        {
                            ["candidates"] = new JArray(
                                new JObject
                                {
                                    ["parts"] = new JArray(holder)
                                })
                        };
                        foreach (var nestedCall in
                                 ParseGeminiFunctionCalls(rootHolder))
                        {
                            if (result.Count >= MaxFunctionCalls)
                                throw new InvalidDataException("provider returned too many function calls");
                            result.Add(nestedCall);
                        }
                    }
                    continue;
                }
                var call = callToken as JObject;
                if (call == null) continue;
                if (result.Count >= MaxFunctionCalls)
                    throw new InvalidDataException("provider returned too many function calls");
                // Padded name / name as {value} is the same
                // tool; verbatim it failed the executor
                // whitelist and the call was dropped.
                // A numeric/bool name is malformed, never the
                // tool "7"; only string or {value}/{text}
                // string containers name a call.
                var nameObject = call["name"] as JObject;
                string name = (SafeString(call["name"]) ??
                    (nameObject == null ? null
                        : SafeString(nameObject["value"]) ??
                          SafeString(nameObject["text"])) ?? "")
                    .Trim();
                // Args under arguments/parameters/input (the
                // names sibling dialects use) are the same
                // arguments; reading only "args" ran the tool
                // empty. First present non-null container wins.
                JToken argsToken = null;
                foreach (string argsField in new[]
                         { "args", "arguments", "parameters",
                           "input" })
                    if (call[argsField] != null &&
                        call[argsField].Type != JTokenType.Null)
                    { argsToken = call[argsField]; break; }
                // Present scalar args are malformed protocol, never a
                // runnable "42": ToolArgumentsJson is null exactly then.
                string args = argsToken == null
                    ? "{}"
                    : ToolArgumentsJson(argsToken) ??
                      "__MALFORMED_NATIVE_TOOL_ARGUMENTS__";
                if (args.Length > MaxFunctionArgChars)
                    args = MalformedNativeToolArguments;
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
            if (root == null) return list;
            // models as a single object or an object-map is the
            // same catalog without the array wrapper. A
            // bare-array catalog root arrives as {data:[...]}
            // (ParseCatalogRoot) and a weak Gemini gateway
            // may emit data beside no models at all: same
            // entries, read the same way.
            var modelsToken = UnwrapValue(root["models"]) ??
                UnwrapValue(root["data"]);
            var modelsArray = modelsToken as JArray;
            var modelsObj = CatalogEntryObject(modelsToken);
            // Entries carry their dict key (null outside a
            // map): a dict-of-models Gemini catalog keys
            // metadata-only values by resource name.
            var models = new List<KeyValuePair<string, JObject>>();
            if (modelsArray != null)
                // Entry {value:{name:...}}, sole or beside
                // a marker, is the same catalog entry;
                // name-only reading dropped it.
                foreach (JToken e in modelsArray)
                {
                    var entryObj = CatalogEntryObject(e);
                    // Bare string entry ("models/gemini-x") is
                    // the same catalog row ParseDataModels
                    // reads; object-only reading emptied it.
                    if (entryObj == null &&
                        e != null && e.Type == JTokenType.String &&
                        !string.IsNullOrWhiteSpace((string)e))
                        entryObj = new JObject
                            { { "name", (string)e } };
                    if (entryObj != null)
                        models.Add(new KeyValuePair<string, JObject>(
                            null, entryObj));
                }
            else if (modelsObj != null &&
                     modelsObj["name"] != null)
                models.Add(new KeyValuePair<string, JObject>(
                    null, modelsObj));
            else if (modelsObj != null)
                foreach (var prop in modelsObj.Properties())
                {
                    if (IsCatalogMetadataKey(prop.Name)) continue;
                    var entryObj = CatalogEntryObject(prop.Value);
                    if (entryObj != null ||
                        prop.Value == null ||
                        prop.Value.Type == JTokenType.Null ||
                        prop.Value.Type == JTokenType.String)
                        models.Add(new KeyValuePair<string, JObject>(
                            prop.Name, entryObj ?? new JObject()));
                }
            else return list;
            foreach (var pair in models)
            {
                var model = pair.Value;
                if (list.Count >= MaxModelIds) break;
                // name:{value:"models/x"} is the same
                // catalog entry; SafeString-only reading
                // dropped the model. Dict key is the name
                // when the value carries none.
                string name = ScalarText(model["name"]) ?? pair.Key;
                if (string.IsNullOrWhiteSpace(name)) continue;
                name = name.Trim();
                // Vertex resource name
                // "publishers/google/models/<id>": the
                // callable id is the segment after /models/,
                // exactly like the bare "models/<id>" form;
                // keeping the whole path made every Vertex
                // model uncallable. Strip before the length
                // cap so a long resource prefix cannot drop
                // a short id.
                int modelsAt = name.LastIndexOf("/models/",
                    StringComparison.OrdinalIgnoreCase);
                if (modelsAt >= 0)
                    name = name.Substring(
                        modelsAt + "/models/".Length).Trim();
                if (name.Length > MaxModelIdChars + 16) continue;
                // OMNIX streams by default: a model advertising only
                // streamGenerateContent is still callable and listable.
                // Method names in any container -- array, bare or
                // comma-joined string, snake_case field, spaced
                // entries -- are the same advertisement; reading
                // only the exact array form dropped callable models.
                var methodNames = new List<string>();
                foreach (string field in new[]
                         { "supportedGenerationMethods",
                           "supported_generation_methods" })
                {
                    // Methods wrapped as {value:[...]} /
                    // {value:"generateContent"} and entries
                    // as {value:"generateContent"} are the
                    // same advertisement.
                    JToken fieldToken =
                        UnwrapValue(model[field]);
                    var arr = fieldToken as JArray;
                    if (arr != null)
                        foreach (JToken m in arr)
                            methodNames.AddRange(
                                (ScalarText(m) ?? "")
                                    .Split(','));
                    else
                        methodNames.AddRange(
                            (ScalarText(fieldToken) ?? "")
                                .Split(','));
                }
                methodNames = methodNames
                    .Select(m => m.Trim())
                    .Where(m => m.Length > 0).ToList();
                if (methodNames.Count > 0 && !methodNames.Any(m =>
                        string.Equals(m, "generateContent", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(m, "streamGenerateContent", StringComparison.OrdinalIgnoreCase)))
                    continue;
                string id = name.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
                    ? name.Substring("models/".Length).Trim() : name;
                // Cap the callable id segment, not the resource name:
                // "models/<512-char id>" fits, and a tunedModels/ id
                // keeps its prefix for ChatEndpoint but is measured
                // on the segment after it.
                string measure = id.StartsWith("tunedModels/",
                        StringComparison.OrdinalIgnoreCase)
                    ? id.Substring("tunedModels/".Length) : id;
                if (measure.Length > 0 && measure.Length <= MaxModelIdChars &&
                    seen.Add(id)) list.Add(id);
            }
            return list;
        }

        /// <summary>Model id text from a catalog entry: string, or a
        /// bare integer id some gateways emit ({"id":456}) read as
        /// its decimal text instead of dropping the model.</summary>
        public static string ModelIdText(JToken token)
        {
            // id:{value:"gpt-x"} / {value:456} is the
            // same id; an object carrying id/name is a
            // catalog entry, never its value field.
            var wrapped = token as JObject;
            if (wrapped != null && wrapped["value"] != null &&
                wrapped["id"] == null &&
                wrapped["name"] == null)
                return ModelIdText(wrapped["value"]);
            string text = SafeString(token);
            if (text != null) return text;
            // Integral float id ({"id":456.0}) is the same id
            // as the integer form; fractional stays invalid.
            if (token != null && token.Type == JTokenType.Float)
            {
                try
                {
                    double d = (double)token;
                    if (double.IsNaN(d) || double.IsInfinity(d) ||
                        d != Math.Floor(d) ||
                        d < long.MinValue || d > long.MaxValue)
                        return null;
                    return ((long)d).ToString(
                        System.Globalization.CultureInfo
                            .InvariantCulture);
                }
                catch { return null; }
            }
            if (token == null || token.Type != JTokenType.Integer)
                return null;
            try
            {
                return ((long)token).ToString(
                    System.Globalization.CultureInfo.InvariantCulture);
            }
            catch { return null; }
        }

        // Catalog entry identity in every weak-catalog
        // spelling: {id}, {name}, or {model:"..."} /
        // {model:{id/name}} (Ollama-style rows in an
        // OpenAI-shaped catalog). Reading only id/name
        // dropped the model-field rows from Load Models.
        internal static string CatalogEntryId(JObject entry)
        {
            if (entry == null) return null;
            var modelObj = CatalogEntryObject(entry["model"]);
            // Replicate {owner,name}: the model id is
            // owner/name; name alone is not callable.
            string owner = ModelIdText(entry["owner"]);
            string entryName = ModelIdText(entry["name"]);
            string ownerName = !string.IsNullOrWhiteSpace(owner) &&
                    !string.IsNullOrWhiteSpace(entryName) &&
                    entryName.IndexOf('/') < 0
                ? owner.Trim() + "/" + entryName.Trim() : null;
            return FirstNonBlank(
                ModelIdText(entry["id"]),
                // HF modelId / Bedrock modelId entry rows, and
                // snake_case model_id/model_name weak catalogs.
                ModelIdText(entry["modelId"]),
                ModelIdText(entry["model_id"]),
                ownerName,
                entryName,
                ModelIdText(entry["model_name"]),
                ModelIdText(entry["model"]),
                modelObj == null ? null
                    : ModelIdText(modelObj["id"]),
                modelObj == null ? null
                    : ModelIdText(modelObj["name"]));
        }

        // Keys of a dict-shaped catalog that are envelope
        // metadata, never a model id: {"data":{"object":
        // "list","total":3}} minted fake models "list"/"3"
        // from the scalar values, and a pagination object
        // would mint "pagination" from its key.
        private static bool IsCatalogMetadataKey(string key)
        {
            switch ((key ?? "").Trim().ToLowerInvariant())
            {
                case "object": case "total": case "count":
                case "has_more": case "hasmore": case "next":
                case "previous": case "prev": case "pagination":
                case "links": case "meta": case "metadata":
                case "usage": case "error": case "status":
                case "type": case "version": case "created":
                case "updated": case "limit": case "offset":
                case "page": case "per_page": case "cursor":
                case "first": case "last": case "self":
                case "href": case "url":
                    return true;
                default:
                    return false;
            }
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
            foreach (string key in new[] { "data", "models", "result",
                     // Replicate results[], Bedrock
                     // modelSummaries[] catalogs.
                     "results", "modelSummaries",
                     // Azure deployments list: value[] rows
                     // whose name is the callable deployment.
                     "value" })
            {
                var array = UnwrapValue(root[key]) as JArray;
                // Object-map catalog ({data:{a:{id:...}}}) is
                // the same entries keyed by name; array-only
                // reading emptied Load Models. A single
                // {id,name} object is one entry, not its
                // property values; a bare scalar is one entry.
                var map = UnwrapValue(root[key]) as JObject;
                if (array == null && map == null &&
                    root[key] == null) continue;
                // Nested envelope (data.models, result.data):
                // the map is another catalog root, not a
                // dict-of-models whose array values carry no
                // identity. Identity-bearing maps stay single
                // entries below.
                if (map != null &&
                    map["id"] == null && map["name"] == null &&
                    map["model"] == null &&
                    map["modelId"] == null &&
                    map["model_id"] == null &&
                    map["model_name"] == null &&
                    (map["data"] is JArray || map["data"] is JObject ||
                     map["models"] is JArray ||
                     map["models"] is JObject ||
                     map["result"] is JArray ||
                     map["result"] is JObject ||
                     map["results"] is JArray ||
                     map["value"] is JArray))
                {
                    var nested = ParseDataModels(map);
                    if (nested.Count > 0) return nested;
                    continue;
                }
                // Entries carry their dict key (null outside a
                // map): dict-of-models catalogs key metadata-
                // only values by model id, so the key IS the
                // identity when the value carries none.
                var entries = new List<KeyValuePair<string, JToken>>();
                if (array != null)
                    foreach (JToken e in array)
                        entries.Add(new KeyValuePair<string, JToken>(null, e));
                else if (map != null &&
                         (map["id"] != null || map["name"] != null ||
                          map["model"] != null ||
                          map["modelId"] != null ||
                          map["model_id"] != null ||
                          map["model_name"] != null))
                    entries.Add(new KeyValuePair<string, JToken>(null, map));
                else if (map != null)
                    foreach (var prop in map.Properties())
                        entries.Add(new KeyValuePair<string, JToken>(
                            prop.Name, prop.Value));
                else entries.Add(new KeyValuePair<string, JToken>(
                    null, root[key]));
                foreach (var pair in entries)
                {
                    if (list.Count >= MaxModelIds) return list;
                    JToken entry = pair.Value;
                    string dictKey = pair.Key;
                    if (dictKey != null &&
                        IsCatalogMetadataKey(dictKey))
                        continue;
                    // Entry {value:{id/name:...}}, sole or
                    // beside a marker, is the same catalog
                    // entry (Ollama/HF shapes).
                    var obj = CatalogEntryObject(entry);
                    string id = obj == null ? null
                        : CatalogEntryId(obj);
                    if (id == null && dictKey == null)
                        // A bare numeric/string entry is the
                        // same id ModelIdText reads inside an
                        // object. Inside a dict a scalar value
                        // is metadata, never the id.
                        id = ModelIdText(entry);
                    if (id == null && dictKey != null &&
                        (obj != null || entry == null ||
                         entry.Type == JTokenType.Null ||
                         entry.Type == JTokenType.String))
                        // Key is the callable id; a string
                        // value beside it is a display name
                        // ("gpt-x":"GPT X"), never callable.
                        id = dictKey;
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

        // Whole-field marker in "; key=value" technical details:
        // "subcategory=..." / "xretry_after_seconds=..." must not
        // spoof the routing field that follows.
        private static int FieldMarkerIndex(string details,
            string marker)
        {
            int at = 0;
            while (true)
            {
                at = details.IndexOf(marker, at,
                    StringComparison.OrdinalIgnoreCase);
                if (at < 0) return -1;
                int before = at - 1;
                while (before >= 0 && details[before] == ' ')
                    before--;
                if (before < 0 || details[before] == ';')
                    return at;
                at += marker.Length;
            }
        }

        public static int RateLimitRetryDelayMs(string technicalDetails)
        {
            if (string.IsNullOrEmpty(technicalDetails)) return 0;
            if (ProviderCategory(technicalDetails) != "rate_limit_or_quota")
                return 0;
            int seconds = RetryAfterSecondsFromDetails(technicalDetails);
            if (seconds < 0 || seconds > 30) return 0;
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
            if (string.IsNullOrEmpty(technicalDetails)) return "";
            const string marker = "category=";
            int at = FieldMarkerIndex(technicalDetails, marker);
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
            int at = FieldMarkerIndex(technicalDetails, marker);
            if (at < 0) return -1;
            int start = at + marker.Length;
            int end = start;
            while (end < technicalDetails.Length && char.IsDigit(technicalDetails[end])) end++;
            if (end == start) return -1;
            // Junk suffix ("45x") is not a wait: reading 45 resent
            // against a field that never said 45 seconds.
            if (end < technicalDetails.Length &&
                (char.IsLetterOrDigit(technicalDetails[end]) ||
                 technicalDetails[end] == '.' ||
                 technicalDetails[end] == '_'))
                return -1;
            int seconds;
            if (!int.TryParse(
                    technicalDetails.Substring(start, end - start),
                    out seconds) || seconds < 0)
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
            int? status = ErrorTokenStatus(root["error"]) ??
                ErrorTokenStatus(root["errors"]) ??
                // Responses-API failure event nests the error
                // under "response"; reading only the top level
                // lost its 402/429 verdict entirely.
                ErrorTokenStatus(root.SelectToken("response.error")) ??
                // Azure APIM fault / gateway exception wrappers
                // carry the same verdict under another key.
                ErrorTokenStatus(root["fault"]) ??
                ErrorTokenStatus(root["exception"]) ??
                ErrorTokenStatus(root["problem"]) ??
                ErrorTokenStatus(root["failure"]) ??
                ErrorTokenStatus(root["issue"]) ??
                ErrorTokenStatus(root["alert"]) ??
                ErrorTokenStatus(root["incident"]) ??
                ErrorTokenStatus(root["outage"]) ??
                ErrorTokenStatus(root["degradation"]) ??
                ErrorTokenStatus(root["maintenance"]) ??
                ErrorTokenStatus(root["disruption"]) ??
                ErrorTokenStatus(root["slowdown"]) ??
                ErrorTokenStatus(root["interruption"]) ??
                ErrorTokenStatus(root["advisory"]) ??
                // FastAPI/gateway shape: {"detail":{"code":429}}
                // carried no verdict at all. Only a status-
                // bearing detail object counts (see below), so
                // a benign "detail" field is never an error.
                ErrorTokenStatus(root["detail"]);
            if (status.HasValue) return status;
            // data/result envelope error ({"data":{"error":
            // {"code":429}}}) is the same failure usage/finish
            // wrapper readers already honour; top-level-only
            // reading collapsed it to empty_response / an
            // empty catalog with no retry verdict.
            foreach (JObject wrapper in WrapperRoots(root, false))
            {
                if (object.ReferenceEquals(wrapper, root))
                    continue;
                status = ErrorTokenStatus(wrapper["error"]) ??
                    ErrorTokenStatus(wrapper["errors"]);
                if (status.HasValue) return status;
            }
            // Response as an array of events: the error event
            // inside carries the same verdict as response.error.
            var responseArray = root["response"] as JArray;
            if (responseArray != null)
                foreach (var entry in responseArray
                             .OfType<JObject>().Take(4))
                {
                    status = ErrorTokenStatus(entry["error"]);
                    if (status.HasValue) return status;
                }
            // OpenRouter mid-stream: choices[].error alongside
            // finish_reason, object or array form alike. Any
            // choice, not only [0]: an error in choice[1] beside
            // a clean choice[0] is still a provider failure.
            // Gemini candidates[] / Responses output[] are the
            // same per-item container, choices as a single
            // object the same item without its array, and a
            // choice-level fault/detail wrapper the same
            // verdict recognised at top level.
            foreach (JObject item in ChoiceLikeItems(root))
            {
                status = ErrorTokenStatus(item["error"]) ??
                    ErrorTokenStatus(item["fault"]) ??
                    ErrorTokenStatus(item["exception"]) ??
                    ErrorTokenStatus(item["problem"]) ??
                    ErrorTokenStatus(item["failure"]) ??
                    ErrorTokenStatus(item["detail"]);
                if (status.HasValue) return status;
                // delta.error / message.error is the same
                // per-choice verdict one nest down.
                foreach (string nest in new[] { "delta", "message" })
                {
                    var nestedItem = NavObject(item[nest]);
                    if (nestedItem == null) continue;
                    status = ErrorTokenStatus(nestedItem["error"]) ??
                        ErrorTokenStatus(nestedItem["fault"]) ??
                        ErrorTokenStatus(nestedItem["detail"]);
                    if (status.HasValue) return status;
                }
            }
            return TopLevelErrorStatus(root);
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
                IsErrorToken(root["errors"]) ||
                IsErrorToken(root["fault"]) ||
                IsErrorToken(root["exception"]) ||
                IsErrorToken(root["problem"]) ||
                IsErrorToken(root["failure"]) ||
                IsErrorToken(root["issue"]) ||
                IsErrorToken(root["alert"]) ||
                IsErrorToken(root["incident"]) ||
                IsErrorToken(root["outage"]) ||
                IsErrorToken(root["degradation"]) ||
                IsErrorToken(root["maintenance"]) ||
                IsErrorToken(root["disruption"]) ||
                IsErrorToken(root["slowdown"]) ||
                IsErrorToken(root["interruption"]) ||
                IsErrorToken(root["advisory"]) ||
                IsErrorToken(root.SelectToken("response.error")) ||
                ErrorTokenStatus(root["detail"]).HasValue)
                return true;
            foreach (JObject wrapper in WrapperRoots(root, false))
            {
                if (object.ReferenceEquals(wrapper, root))
                    continue;
                if (IsErrorToken(wrapper["error"]) ||
                    IsErrorToken(wrapper["errors"]))
                    return true;
            }
            var responseArray = root["response"] as JArray;
            if (responseArray != null)
                foreach (var entry in responseArray
                             .OfType<JObject>().Take(4))
                    if (IsErrorToken(entry["error"])) return true;
            foreach (JObject item in ChoiceLikeItems(root))
            {
                if (IsErrorToken(item["error"]) ||
                    IsErrorToken(item["fault"]) ||
                    IsErrorToken(item["exception"]) ||
                    IsErrorToken(item["problem"]) ||
                    IsErrorToken(item["failure"]) ||
                    ErrorTokenStatus(item["detail"]).HasValue)
                    return true;
                foreach (string nest in new[] { "delta", "message" })
                {
                    var nestedItem = NavObject(item[nest]);
                    if (nestedItem != null &&
                        (IsErrorToken(nestedItem["error"]) ||
                         IsErrorToken(nestedItem["fault"]) ||
                         ErrorTokenStatus(nestedItem["detail"]).HasValue))
                        return true;
                }
            }
            return TopLevelErrorStatus(root).HasValue;
        }

        // Gateways that put the failure at top level under an
        // "event: error" frame (or a bare catalog error):
        // {"code":529,"message":"overloaded"} with no error/type
        // key. Invisible to the tracker, truncated text was then
        // accepted as complete. A payload-bearing body (choices/
        // candidates) or a sub-400 code is never this shape.
        // AWS/Bedrock JSON errors carry the verdict in a
        // top-level "__type" ("ThrottlingException", often
        // namespaced "com.amazonaws.bedrock#ValidationException")
        // beside "message" -- sometimes with no message at
        // all. Reading only code/status lost the 429/400/403
        // verdict, so a throttled Bedrock reply read as an
        // empty success and was never retried as rate limit.
        private static int? AwsTypeStatus(JToken token)
        {
            string type = ScalarText(token);
            if (string.IsNullOrWhiteSpace(type)) return null;
            int hash = type.LastIndexOf('#');
            if (hash >= 0 && hash + 1 < type.Length)
                type = type.Substring(hash + 1);
            return TypeStatus(type);
        }

        private static int? TopLevelErrorStatus(JObject root)
        {
            if (root == null || root["choices"] != null ||
                root["candidates"] != null)
                return null;
            int? aws = AwsTypeStatus(root["__type"]);
            if (aws.HasValue) return aws;
            if (string.IsNullOrWhiteSpace(ScalarText(root["message"])))
                return null;
            return StatusValue(root["code"]) ??
                   StatusValue(root["status_code"]) ??
                   StatusValue(root["status"]) ??
                   TypeStatus(ScalarText(root["status"]));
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
            if (array != null) return array.Count > 0;
            // error:false / error:0 is a success marker on some
            // gateways, not a failure; true / a nonzero code is.
            if (error.Type == JTokenType.Boolean)
                return (bool)error;
            int? number = SafeInt(error);
            if (number.HasValue) return number.Value != 0;
            return true;
        }

        // Per-item response containers (choices / Gemini
        // candidates / Responses output), array or single
        // object form alike, first items of each.
        private static List<JObject> ChoiceLikeItems(JObject root)
        {
            var items = new List<JObject>();
            if (root == null) return items;
            // Singular "choice"/"candidate" wrappers are
            // the same item without the array.
            foreach (string key in new[]
                     { "choices", "candidates", "output",
                       "choice", "candidate" })
            {
                // {value}-wrapped choices/candidates/output
                // and {value} entries are the same items;
                // bare casts made the wrapper itself the
                // item, hiding finish_reason/delta inside.
                var array = NavArray(root[key]);
                if (array != null)
                    items.AddRange(array.Take(4)
                        .Select(NavObject)
                        .Where(item => item != null));
                else if (NavObject(root[key]) != null)
                    items.Add(NavObject(root[key]));
            }
            return items;
        }

        // Wrapper roots carrying the same body one level down
        // (Responses response, gateway data/result envelopes,
        // optionally Anthropic message): error/content paths
        // already honour these nestings, finish/payload/usage
        // reading only the top level lost the same verdict,
        // payload and spend. Array form: first event objects.
        private static List<JObject> WrapperRoots(JObject root,
            bool includeMessage)
        {
            var roots = new List<JObject>();
            if (root == null) return roots;
            roots.Add(root);
            string[] keys = includeMessage
                ? new[] { "response", "data", "result", "message" }
                : new[] { "response", "data", "result" };
            foreach (string key in keys)
            {
                // response/data/result/message {value}-
                // wrapped (or {value} entries) is the same
                // body; bare casts hid its usage/finish/
                // payload from every wrapper-root reader.
                var obj = NavObject(root[key]);
                if (obj != null)
                {
                    roots.Add(obj);
                    // Non-sole wrapper ({value:{usage:...},
                    // id:...}) is the same body beside its
                    // id; sole-only navigation hid its
                    // usage/finish. Added as an extra
                    // candidate, never replacing the outer
                    // object a genuine "value" field sits in.
                    var inner = NavObject(obj["value"]);
                    if (inner != null &&
                        !object.ReferenceEquals(inner, obj))
                        roots.Add(inner);
                    continue;
                }
                var array = NavArray(root[key]);
                if (array != null)
                    roots.AddRange(array.Take(4)
                        .Select(NavObject)
                        .Where(item => item != null));
            }
            return roots;
        }

        // Finish verdict in any container: bare string, array
        // of spellings, or object carrying reason/value/type.
        private static string FinishTokenText(JToken token, int depth)
        {
            if (token == null || depth > 4) return null;
            string text = SafeString(token);
            if (text != null) return text;
            var array = token as JArray;
            if (array != null)
                foreach (JToken item in array.Take(4))
                {
                    string itemText =
                        FinishTokenText(item, depth + 1);
                    if (!string.IsNullOrWhiteSpace(itemText))
                        return itemText;
                }
            var obj = token as JObject;
            if (obj != null)
                foreach (string field in new[]
                         { "reason", "value", "type", "name",
                           "status" })
                {
                    string fieldText =
                        FinishTokenText(obj[field], depth + 1);
                    if (!string.IsNullOrWhiteSpace(fieldText))
                        return fieldText;
                }
            return null;
        }

        // Error carried as an array ({"error":[{...}]},
        // {"errors":[{...}]}): the first element carries the
        // verdict, exactly like the object form. A bare scalar
        // ({"error":"rate_limit_exceeded"}, {"error":429}) is
        // the same verdict without its object wrapper, and an
        // array of arrays nests it one level deeper.
        private static int? ErrorTokenStatus(JToken token)
        {
            return ErrorTokenStatus(token, 0);
        }

        private static int? ErrorTokenStatus(JToken token, int depth)
        {
            if (token == null || depth > 4) return null;
            var obj = token as JObject;
            if (obj != null) return ErrorObjectStatus(obj);
            var array = token as JArray;
            if (array != null)
            {
                foreach (var item in array.Take(8))
                {
                    int? status = ErrorTokenStatus(item, depth + 1);
                    if (status.HasValue) return status;
                }
                return null;
            }
            // A bare string with spaces is a message, not a
            // type token: "model not found" must not invent
            // a 404 verdict (type spellings have no spaces).
            string scalar = ScalarText(token);
            if (scalar != null &&
                scalar.IndexOfAny(new[] { ' ', '\t' }) >= 0)
            {
                // Leading status ("429 rate limit exceeded")
                // is the verdict; prose without one is not.
                string head = scalar.Trim().Split(
                    new[] { ' ', '\t' })[0];
                int leading;
                return int.TryParse(head, out leading) &&
                       leading >= 400 && leading <= 599
                    ? leading : (int?)null;
            }
            return StatusValue(token) ?? TypeStatus(scalar);
        }

        private static int? ErrorObjectStatus(JObject error)
        {
            if (error == null) return null;
            // Success envelope: success/ok:true with no failure
            // code beside it -- a descriptive type next to it is
            // not a verdict (same rule as IsErrorToken).
            bool successTrue = false, successFalse = false;
            foreach (var prop in error.Properties())
                if ((string.Equals(prop.Name, "success",
                         StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(prop.Name, "ok",
                         StringComparison.OrdinalIgnoreCase)) &&
                    prop.Value != null &&
                    prop.Value.Type == JTokenType.Boolean)
                {
                    if ((bool)prop.Value) successTrue = true;
                    else successFalse = true;
                }
            if (successTrue && !successFalse &&
                !StatusValue(error["code"]).HasValue &&
                !StatusValue(error["status_code"]).HasValue &&
                !StatusValue(error["http_status"]).HasValue)
                return null;
            int? code = StatusValue(error["code"]) ?? StatusValue(error["status_code"]) ??
                        StatusValue(error["http_status"]) ??
                        StatusValue(error["statusCode"]) ??
                        StatusValue(error["httpStatus"]) ??
                        StatusValue(error["httpStatusCode"]) ??
                        StatusValue(error["error-status"]) ??
                        StatusValue(error["error_status"]) ??
                        StatusValue(error["http_code"]) ??
                        StatusValue(error["response_code"]) ??
                        StatusValue(error["errorCode"]) ??
                        StatusValue(error["http_status_code"]) ??
                        StatusValue(error["response_status_code"]) ??
                        StatusValue(error["error_code"]) ??
                        StatusValue(error["error_status_code"]) ??
                        StatusValue(error["failure_code"]) ??
                        StatusValue(error["error_http_status"]) ??
                        StatusValue(error["failure_status_code"]) ??
                        StatusValue(error["upstream_status_code"]) ??
                        StatusValue(error["provider_status_code"]) ??
                        StatusValue(error["upstream_http_status"]) ??
                        StatusValue(error["provider_http_status"]) ??
                        StatusValue(error["gateway_http_status"]) ??
                        StatusValue(error["backend_http_status"]) ??
                        StatusValue(error["origin_http_status"]) ??
                        StatusValue(error["proxy_http_status"]) ??
                        StatusValue(error["edge_http_status"]) ??
                        StatusValue(error["frontend_http_status"]);
            if (code.HasValue) return code;
            // Any "<hop>_http_status" key (relay/cdn/...) is
            // the same verdict; enumerating hop names missed
            // a new one every gateway.
            foreach (JProperty property in error.Properties())
                if (property.Name.EndsWith("_http_status",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_status_code",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_error_code",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_fault_code",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_cause_code",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_reason_code",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_detail_code",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_result_code",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_outcome_code",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_response_code",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_return_code",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_judgment_code",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_finding_code",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_ruling_code",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_decision_code",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_determination_code",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_resolution_code",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_verdict_code",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_sentence_code",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_decree_code",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_edict_code",
                        StringComparison.OrdinalIgnoreCase))
                {
                    int? hop = StatusValue(property.Value);
                    if (hop.HasValue) return hop;
                }
            // Double-nested gateway shape
            // {"error":{"error":{"code":402}}}: the inner
            // object carries the verdict.
            int? nested = ErrorTokenStatus(error["error"]) ??
                // Non-sole {value:{code:429},type:...} is
                // the same verdict beside its type marker;
                // HasEmbeddedError saw it, status did not.
                ErrorTokenStatus(error["value"]) ??
                ErrorTokenStatus(error["detail"]) ??
                // details[]/details-object, cause and
                // inner/original-error nesting carry the same
                // inner verdict (a message-only detail entry
                // still yields null and falls through).
                ErrorTokenStatus(error["details"]) ??
                ErrorTokenStatus(error["cause"]) ??
                ErrorTokenStatus(error["inner_error"]) ??
                ErrorTokenStatus(error["innerError"]) ??
                ErrorTokenStatus(error["original_error"]) ??
                ErrorTokenStatus(error["originalError"]) ??
                // GraphQL-style errors[]: verdict under extensions.
                ErrorTokenStatus(error["extensions"]);
            if (nested.HasValue) return nested;
            string status = ScalarText(error["status"]);
            int? byStatus = StatusValue(error["status"]) ?? TypeStatus(status);
            if (byStatus.HasValue) return byStatus;
            return AwsTypeStatus(error["__type"]) ??
                   TypeStatus(ScalarText(error["type"])) ??
                   TypeStatus(ScalarText(error["code"])) ??
                   // error_code/errorType/reason/kind key shapes
                   // carry the same type verdict under another key.
                   TypeStatus(ScalarText(error["error_code"])) ??
                   TypeStatus(ScalarText(error["errorCode"])) ??
                   TypeStatus(ScalarText(error["error_type"])) ??
                   TypeStatus(ScalarText(error["errorType"])) ??
                   TypeStatus(ScalarText(error["reason"])) ??
                   TypeStatus(ScalarText(error["error_name"])) ??
                   TypeStatus(ScalarText(error["errorName"])) ??
                   TypeStatus(ScalarText(error["kind"])) ??
                   TypeStatus(ScalarText(error["failure_type"])) ??
                   TypeStatus(ScalarText(error["fault_type"])) ??
                   TypeStatus(ScalarText(error["error_kind"])) ??
                   TypeStatus(ScalarText(error["failure_kind"])) ??
                   TypeStatus(ScalarText(error["fault_kind"])) ??
                   TypeStatus(ScalarText(error["error_category"])) ??
                   TypeStatus(ScalarText(error["failure_category"])) ??
                   TypeStatus(ScalarText(error["fault_category"])) ??
                   TypeStatus(ScalarText(error["error_class"])) ??
                   TypeStatus(ScalarText(error["failure_class"])) ??
                   TypeStatus(ScalarText(error["fault_class"])) ??
                   TypeStatus(ScalarText(error["problem_category"])) ??
                   TypeStatus(ScalarText(error["problem_class"])) ??
                   TypeStatus(ScalarText(error["issue_category"])) ??
                   TypeStatus(ScalarText(error["issue_class"])) ??
                   TypeStatus(ScalarText(error["incident_category"])) ??
                   TypeStatus(ScalarText(error["incident_class"])) ??
                   GenericTypeKeyStatus(error) ??
                   // Bare wrapped verdict
                   // ({"error":{"value":"rate_limit..."}} /
                   // {"value":429}) is the same error
                   // without its type/code key.
                   TypeStatus(ScalarText(error)) ??
                   StatusValue(error);
        }

        // Any "<x>_class"/"<x>_category" key (event/alert/
        // notice/...) carries the same type verdict;
        // enumerating key names missed a new one every
        // gateway. Explicit keys above keep priority.
        private static int? GenericTypeKeyStatus(JObject error)
        {
            foreach (JProperty property in error.Properties())
                if (property.Name.EndsWith("_class",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_category",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_kind",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_reason",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_fault",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_cause",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_origin",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_source",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_channel",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_transport",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_medium",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_via",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_outcome",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_route",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_verdict",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_path",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_disposition",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_assessment",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_appraisal",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_evaluation",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_judgement",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_review",
                        StringComparison.OrdinalIgnoreCase) ||
                    property.Name.EndsWith("_inspection",
                        StringComparison.OrdinalIgnoreCase))
                {
                    int? status =
                        TypeStatus(ScalarText(property.Value));
                    if (status.HasValue) return status;
                }
            return null;
        }

        private static int? StatusValue(JToken token)
        {
            // code:{value:429} is the same verdict.
            token = UnwrapValue(token);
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

        // camelCase/PascalCase spellings (Azure
        // DeploymentNotFound, rateLimitExceeded, maxTokens)
        // are the same verdict as the snake_case form;
        // exact-match lost them. Acronym runs stay together
        // (APIError -> API_Error, not A_P_I_Error).
        private static string Decamelize(string text)
        {
            var sb = new StringBuilder(text.Length + 4);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (i > 0 && char.IsUpper(c) &&
                    (char.IsLower(text[i - 1]) ||
                     char.IsDigit(text[i - 1]) ||
                     (char.IsUpper(text[i - 1]) &&
                      i + 1 < text.Length &&
                      char.IsLower(text[i + 1]))))
                    sb.Append('_');
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static int? TypeStatus(string type)
        {
            int? status = TypeStatusCore(type);
            if (status.HasValue ||
                string.IsNullOrWhiteSpace(type))
                return status;
            // *Exception spellings of a known bare type
            // (TooManyRequestsException, LimitExceeded-
            // Exception, RequestThrottledException) are the
            // same verdict; only enumerated *Exception forms
            // classified, the rest fell through to null.
            // Core first, so enumerated forms keep theirs.
            string canonical = Decamelize(type.Trim())
                .ToLowerInvariant()
                .Replace('-', '_').Replace(' ', '_')
                .Replace('.', '_').Replace('/', '_');
            while (canonical.Contains("__"))
                canonical = canonical.Replace("__", "_");
            if (canonical.EndsWith("_exception",
                    StringComparison.Ordinal) &&
                canonical.Length > "_exception".Length)
                return TypeStatusCore(canonical.Substring(0,
                    canonical.Length - "_exception".Length));
            return null;
        }

        private static int? TypeStatusCore(string type)
        {
            if (string.IsNullOrWhiteSpace(type)) return null;
            // Separator spellings ("rate-limit-exceeded",
            // "payment required", "service.overloaded") are
            // the same type; exact-match lost the verdict.
            string canonical = Decamelize(type.Trim()).ToLowerInvariant()
                .Replace('-', '_').Replace(' ', '_')
                .Replace('.', '_').Replace('/', '_');
            while (canonical.Contains("__"))
                canonical = canonical.Replace("__", "_");
            // Subject beats suffix: a money subject
            // (credit/balance/wallet/prepaid/...) that is
            // exhausted/depleted is 402, not the generic
            // "<x>_exhausted/_depleted" 429 below, and a
            // credential subject (api_key/token/session/
            // ...) disabled/revoked/expired is 401, not
            // the generic "<x>_disabled" 403. The suffix
            // classes shadowed the exact switch verdicts
            // (wallet_depleted, credit_exhausted,
            // api_key_disabled) and lost the payment /
            // re-auth classification. Non-money/non-
            // credential subjects keep the suffix verdict
            // (hourly_depleted 429, account_disabled 403).
            {
                string[] segments = canonical.Split('_');
                bool money = segments.Any(s =>
                    s == "credit" || s == "credits" ||
                    s == "balance" || s == "wallet" ||
                    s == "funds" || s == "prepaid" ||
                    s == "budget" || s == "billing" ||
                    s == "subscription" || s == "payment" ||
                    s == "card" || s == "invoice" ||
                    s == "trial" || s == "plan");
                bool credential = segments.Any(s =>
                    s == "key" || s == "token" ||
                    s == "password" || s == "credential" ||
                    s == "credentials" || s == "session" ||
                    s == "auth" || s == "login");
                if (money &&
                    (canonical.EndsWith("_exhausted",
                         StringComparison.Ordinal) ||
                     canonical.EndsWith("_depleted",
                         StringComparison.Ordinal) ||
                     canonical.EndsWith("_expired",
                         StringComparison.Ordinal) ||
                     canonical.EndsWith("_declined",
                         StringComparison.Ordinal) ||
                     canonical.EndsWith("_overdue",
                         StringComparison.Ordinal)))
                    return 402;
                if (credential &&
                    (canonical.EndsWith("_disabled",
                         StringComparison.Ordinal) ||
                     canonical.EndsWith("_revoked",
                         StringComparison.Ordinal) ||
                     canonical.EndsWith("_expired",
                         StringComparison.Ordinal) ||
                     canonical.EndsWith("_locked",
                         StringComparison.Ordinal) ||
                     canonical.EndsWith("_suspended",
                         StringComparison.Ordinal)))
                    return 401;
            }
            // Root suffix classes: "<x>_quota_exceeded" is
            // 429, "<x>_unavailable/_overloaded" 503,
            // "<x>_access_denied" 403, credential-expiry
            // 401 and "<x>_declined/_overdue" 402, whatever
            // x a gateway invents. "subscription_expired"
            // is not a credential expiry and stays 402
            // in the switch below.
            if (canonical.EndsWith("_quota_exceeded",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_quota_exhausted",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_limit_exceeded",
                    StringComparison.Ordinal) ||
                canonical == "limit_exceeded")
                return 429;
            if (canonical.EndsWith("_unavailable",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_overloaded",
                    StringComparison.Ordinal))
                return 503;
            if (canonical.EndsWith("_access_denied",
                    StringComparison.Ordinal))
                return 403;
            if (canonical.EndsWith("_token_expired",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_password_expired",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_key_expired",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_credential_expired",
                    StringComparison.Ordinal))
                return 401;
            if (canonical.EndsWith("_declined",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_overdue",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_payment_required",
                    StringComparison.Ordinal))
                return 402;
            // Same root classes: "<x>_rate_limited" 429,
            // "<x>_forbidden" 403, "<x>_unauthorized" 401,
            // "<x>_not_found" 404.
            if (canonical.EndsWith("_rate_limited",
                    StringComparison.Ordinal))
                return 429;
            if (canonical.EndsWith("_forbidden",
                    StringComparison.Ordinal))
                return 403;
            if (canonical.EndsWith("_unauthorized",
                    StringComparison.Ordinal))
                return 401;
            if (canonical.EndsWith("_not_found",
                    StringComparison.Ordinal))
                return 404;
            // Same root classes: "<x>_throttled" 429 and
            // "<x>_suspended/_banned" 403.
            if (canonical.EndsWith("_throttled",
                    StringComparison.Ordinal))
                return 429;
            if (canonical.EndsWith("_suspended",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_banned",
                    StringComparison.Ordinal))
                return 403;
            // Same root classes: "<x>_depleted" 429 and
            // "<x>_locked/_disabled" 403.
            if (canonical.EndsWith("_depleted",
                    StringComparison.Ordinal))
                return 429;
            if (canonical.EndsWith("_locked",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_disabled",
                    StringComparison.Ordinal))
                return 403;
            // Same root classes: "<x>_exhausted" 429 and
            // "<x>_frozen/_deactivated" 403.
            if (canonical.EndsWith("_exhausted",
                    StringComparison.Ordinal))
                return 429;
            if (canonical.EndsWith("_frozen",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_deactivated",
                    StringComparison.Ordinal))
                return 403;
            // Same root classes: "<x>_saturated" 429 and
            // "<x>_blacklisted/_restricted" 403.
            if (canonical.EndsWith("_saturated",
                    StringComparison.Ordinal))
                return 429;
            if (canonical.EndsWith("_blacklisted",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_restricted",
                    StringComparison.Ordinal))
                return 403;
            // Same root classes: "<x>_congested" 429 and
            // "<x>_barred/_excluded" 403.
            if (canonical.EndsWith("_congested",
                    StringComparison.Ordinal))
                return 429;
            if (canonical.EndsWith("_barred",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_excluded",
                    StringComparison.Ordinal))
                return 403;
            // Same root classes: "<x>_crowded" 429 and
            // "<x>_ostracized/_banished" 403.
            if (canonical.EndsWith("_crowded",
                    StringComparison.Ordinal))
                return 429;
            if (canonical.EndsWith("_ostracized",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_banished",
                    StringComparison.Ordinal))
                return 403;
            // Same root classes: "<x>_swamped" 429 and
            // "<x>_exiled/_deported" 403.
            if (canonical.EndsWith("_swamped",
                    StringComparison.Ordinal))
                return 429;
            if (canonical.EndsWith("_exiled",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_deported",
                    StringComparison.Ordinal))
                return 403;
            // Same root classes: "<x>_inundated/_deluged" 429
            // and "<x>_evicted/_expelled" 403.
            if (canonical.EndsWith("_inundated",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_deluged",
                    StringComparison.Ordinal))
                return 429;
            if (canonical.EndsWith("_evicted",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_expelled",
                    StringComparison.Ordinal))
                return 403;
            // Same root classes: "<x>_flooded/_overwhelmed" 429
            // and "<x>_shunned/_spurned" 403.
            if (canonical.EndsWith("_flooded",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_overwhelmed",
                    StringComparison.Ordinal))
                return 429;
            if (canonical.EndsWith("_shunned",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_spurned",
                    StringComparison.Ordinal))
                return 403;
            // Same root classes: "<x>_jammed/_clogged" 429
            // and "<x>_excommunicated/_debarred" 403.
            if (canonical.EndsWith("_jammed",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_clogged",
                    StringComparison.Ordinal))
                return 429;
            if (canonical.EndsWith("_excommunicated",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_debarred",
                    StringComparison.Ordinal))
                return 403;
            switch (canonical)
            {
                case "servicequotaexceededexception":
                case "service_quota_exceeded_exception":
                case "rate_limit_error":
                case "rate_limit_reached":
                case "request_rate_limit":
                case "rate_limit":
                case "rate_limit_exceeded":
                case "rate_limited":
                case "throttlingexception":
                case "throttling_exception":
                case "too_many_requests":
                case "resource_exhausted":
                case "insufficient_quota":
                case "quota_exceeded":
                case "quota_exhausted":
                case "usage_limit_reached":
                case "request_limit_exceeded":
                case "provisioned_throughput_exceeded":
                case "concurrency_limit_exceeded":
                case "too_many_concurrent_requests":
                case "quota_limit_exceeded":
                case "rate_limit_hit":
                case "token_quota_exceeded":
                case "daily_limit_exceeded":
                case "monthly_quota_exceeded":
                case "weekly_limit_exceeded":
                case "hourly_limit_exceeded":
                case "minute_limit_exceeded":
                case "daily_quota_exceeded":
                case "weekly_quota_exceeded":
                case "annual_quota_exceeded":
                case "yearly_quota_exceeded":
                case "monthly_limit_exceeded":
                case "quarterly_quota_exceeded":
                    return 429;
                case "payment_required":
                case "credit_exhausted":
                case "credits_exhausted":
                case "balance_exhausted":
                case "insufficient_credits":
                case "insufficient_credit":
                case "insufficient_balance":
                case "credit_balance_too_low":
                case "billing_hard_limit_reached":
                case "out_of_credits":
                case "spending_limit_reached":
                case "credit_limit_reached":
                case "trial_expired":
                case "subscription_required":
                case "credits_depleted":
                case "plan_required":
                case "balance_depleted":
                case "upgrade_required":
                case "wallet_depleted":
                case "funds_depleted":
                case "budget_exceeded":
                case "prepaid_balance_exhausted":
                case "credit_card_declined":
                case "account_overdue":
                case "payment_declined":
                case "card_expired":
                case "invoice_overdue":
                case "subscription_past_due":
                case "card_declined":
                case "subscription_expired":
                case "billing_overdue":
                    return 402;
                case "overloaded_error":
                case "service_overloaded":
                case "model_overloaded_error":
                case "overloaded":
                case "model_overloaded":
                case "service_unavailable":
                case "serviceunavailableexception":
                case "service_unavailable_exception":
                case "service_unavailable_error":
                case "unavailable":
                case "model_unavailable":
                case "temporarily_unavailable":
                case "modelnotreadyexception":
                case "model_not_ready_exception":
                case "server_busy":
                case "capacity_exceeded":
                case "engine_overloaded":
                case "over_capacity":
                case "capacity_unavailable":
                case "resource_unavailable":
                case "node_unavailable":
                case "model_busy":
                case "server_at_capacity":
                case "cluster_unavailable":
                case "endpoint_overloaded":
                case "gpu_unavailable":
                case "shard_unavailable":
                case "region_unavailable":
                case "zone_unavailable":
                case "datacenter_unavailable":
                case "replica_unavailable":
                case "instance_unavailable":
                case "container_unavailable":
                    return 503;
                case "model_stream_error_exception":
                case "modelstreamerrorexception":
                case "model_error_exception":
                case "modelerrorexception":
                case "internal_server_exception":
                case "internalserverexception":
                case "api_error":
                case "internal":
                case "internal_error":
                case "server_error":
                case "api_connection_error":
                case "internal_server_error":
                    return 500;
                case "bad_gateway":
                    return 502;
                case "timeout_error":
                case "modeltimeoutexception":
                case "model_timeout_exception":
                case "request_timeout":
                case "gateway_timeout":
                case "upstream_timeout":
                case "request_timed_out":
                    return 504;
                case "billing_error":
                case "insufficient_funds":
                    return 402;
                case "authentication_error":
                case "authentication_failed":
                case "invalid_api_key":
                case "unauthenticated":
                case "unauthorized":
                case "token_expired":
                case "expired_token":
                case "invalid_token":
                case "invalid_credentials":
                case "api_key_expired":
                case "auth_expired":
                case "key_revoked":
                case "api_key_revoked":
                case "session_expired":
                case "token_revoked":
                case "login_expired":
                case "credential_revoked":
                case "refresh_token_expired":
                case "password_expired":
                case "access_token_expired":
                case "api_key_disabled":
                    return 401;
                case "permission_error":
                case "authorization_failed":
                case "permission_denied":
                case "accessdeniedexception":
                case "access_denied_exception":
                case "forbidden":
                case "account_suspended":
                case "account_disabled":
                case "organization_suspended":
                case "account_banned":
                case "ip_not_allowed":
                case "model_access_denied":
                case "region_not_allowed":
                case "organization_access_denied":
                case "workspace_access_denied":
                case "project_access_denied":
                case "country_not_allowed":
                case "tenant_access_denied":
                case "team_access_denied":
                    return 403;
                case "resourcenotfoundexception":
                case "resource_not_found_exception":
                case "resource_not_found":
                case "not_found_error":
                case "not_found":
                case "model_not_found":
                case "deployment_not_found":
                case "endpoint_not_found":
                    return 404;
                case "request_too_large":
                case "payload_too_large":
                    return 413;
                case "unprocessable_entity":
                    return 422;
                case "unsupported_media_type":
                    return 415;
                case "precondition_failed":
                    return 412;
                case "gone":
                    return 410;
                case "deadline_exceeded":
                    return 504;
                // Remaining Google canonical statuses (Gemini
                // error.status): unmapped, they collapsed into a
                // generic stream_error with no category at all.
                case "aborted":
                case "conflict":
                case "already_exists":
                case "conflictexception":
                case "conflict_exception":
                    return 409;
                // Google canonical CANCELLED maps to 499.
                case "cancelled":
                case "canceled":
                    return 499;
                case "out_of_range":
                    return 400;
                case "unimplemented":
                case "not_implemented":
                    return 501;
                case "data_loss":
                case "unknown":
                    return 500;
                // Deterministic prompt rejection, not an outage: must
                // not open the availability circuit as stream_error.
                case "content_policy_violation":
                case "content_filter":
                case "content_filtered":
                // Groq deterministic request verdicts.
                case "model_decommissioned":
                case "tool_use_failed":
                case "json_validate_failed":
                case "moderation_blocked":
                case "invalid_request_error":
                case "bad_request":
                case "validationexception":
                case "validation_exception":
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
            int? retry = MaxRetryHint(RetryAfterValue(root["error"] as JObject),
                   RetryAfterToken(root["error"]),
                   RetryAfterToken(root["errors"]),
                   RetryAfterValue(
                       root.SelectToken("response.error") as JObject),
                   RetryAfterValue(root),
                   RetryDelayDetail(root["error"] as JObject),
                   // Root/response RetryInfo containers: numeric
                   // retry_after there was honoured, retryDelay
                   // dropped, so the resend ignored the wait.
                   RetryDelayDetail(root),
                   RetryDelayDetail(
                       root.SelectToken("response.error") as JObject),
                   RetryDelayToken(root["error"]),
                   RetryDelayToken(root["errors"]),
                   // Same wrappers EmbeddedErrorStatus
                   // recognises (fault/exception/detail...):
                   // their retry wait was dropped, so the
                   // resend ignored the provider instruction.
                   RetryAfterValue(root["fault"] as JObject),
                   RetryAfterValue(root["exception"] as JObject),
                   RetryAfterValue(root["problem"] as JObject),
                   RetryAfterValue(root["failure"] as JObject),
                   RetryAfterValue(root["issue"] as JObject),
                   RetryAfterValue(root["alert"] as JObject),
                   RetryAfterValue(root["incident"] as JObject),
                   RetryAfterValue(root["detail"] as JObject),
                   RetryDelayDetail(root["fault"] as JObject),
                   RetryDelayDetail(root["exception"] as JObject),
                   RetryDelayDetail(root["detail"] as JObject),
                   // Same wrappers again: their RetryInfo
                   // retryDelay was dropped while numeric
                   // retry_after under them was honoured.
                   RetryDelayDetail(root["problem"] as JObject),
                   RetryDelayDetail(root["failure"] as JObject),
                   RetryDelayDetail(root["issue"] as JObject),
                   RetryDelayDetail(root["alert"] as JObject),
                   RetryDelayDetail(root["incident"] as JObject) );
            if (retry.HasValue && retry.Value >= 3600) return retry;
            // Same per-item containers EmbeddedErrorStatus
            // recognises (candidates/output/choices-object):
            // their retry wait was dropped the same way.
            foreach (JObject choice in ChoiceLikeItems(root))
            {
                retry = MaxRetryHint(retry,
                        RetryAfterValue(choice["error"] as JObject),
                        RetryAfterToken(choice["error"]),
                        RetryDelayDetail(choice["error"] as JObject),
                        // Choice-level wait (no error wrapper)
                        // is the same provider instruction.
                        RetryAfterValue(choice),
                        RetryDelayDetail(choice));
                if (retry.HasValue && retry.Value >= 3600)
                    return retry;
            }
            // data/result envelope error: its retry wait was
            // dropped with its verdict (see EmbeddedErrorStatus).
            foreach (JObject wrapper in WrapperRoots(root, false))
            {
                if (object.ReferenceEquals(wrapper, root))
                    continue;
                retry = MaxRetryHint(retry, RetryAfterValue(
                        wrapper["error"] as JObject),
                    RetryAfterToken(wrapper["error"]),
                    RetryAfterToken(wrapper["errors"]),
                    RetryDelayDetail(wrapper["error"] as JObject));
                if (retry.HasValue && retry.Value >= 3600)
                    return retry;
            }
            return retry;
        }

        // Google/Gemini 429 shape: error.details[] carries a RetryInfo
        // entry {"@type":".../RetryInfo","retryDelay":"30s"} instead of
        // a Retry-After header or numeric field. Without reading it, a
        // short Gemini refill looked like an unbounded quota failure.
        // One retryDelay value: protobuf duration string, or
        // the numeric/bare-seconds form a weak gateway emits
        // for the same field. Negative/invalid stays null.
        private static int? RetryDelayValue(JToken token)
        {
            if (token != null && (token.Type == JTokenType.Integer ||
                                  token.Type == JTokenType.Float))
            {
                try
                {
                    double numeric = (double)token;
                    if (double.IsNaN(numeric) ||
                        double.IsInfinity(numeric) || numeric < 0)
                        return null;
                    return (int)Math.Ceiling(
                        Math.Min(numeric, 3600));
                }
                catch { return null; }
            }
            string text = SafeString(token);
            int? parsed = ParseRetryDelay(text);
            if (parsed.HasValue) return parsed;
            double bare;
            if (text != null && double.TryParse(text.Trim(),
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out bare) &&
                !double.IsNaN(bare) && !double.IsInfinity(bare) &&
                bare >= 0)
                return (int)Math.Ceiling(Math.Min(bare, 3600));
            return null;
        }

        private static int? RetryDelayDetail(JObject error)
        {
            if (error == null) return null;
            // details as a single object is the same RetryInfo
            // entry without the array wrapper.
            var single = error["details"] as JObject;
            if (single != null)
                return MaxRetryHint(
                    RetryDelayValue(single["retryDelay"]),
                    RetryDelayValue(single["retry_delay"]));
            var details = error["details"] as JArray;
            if (details == null) return null;
            int? best = null;
            foreach (var entry in details.OfType<JObject>().Take(16))
                best = MaxRetryHint(best,
                    RetryDelayValue(entry["retryDelay"]),
                    RetryDelayValue(entry["retry_delay"]));
            return best;
        }

        private static int? RetryDelayToken(JToken token)
        {
            var array = token as JArray;
            if (array == null) return null;
            int? best = null;
            foreach (var item in array.OfType<JObject>().Take(4))
                best = MaxRetryHint(best, RetryDelayDetail(item));
            return best;
        }

        /// <summary>Protobuf duration ("30s", "1.5s") as whole seconds
        /// (ceiling, capped at one hour), or null.</summary>
        public static int? ParseRetryDelay(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            string text = value.Trim().ToLowerInvariant();
            // Sentence-final period ("90s.", "PT45S.") is
            // punctuation around the same explicit wait;
            // a bare "90." still has no unit and stays
            // invalid below.
            if (text.Length > 1 &&
                text.EndsWith(".", StringComparison.Ordinal))
                text = text.Substring(0, text.Length - 1);
            // Clock ("1:30", "1:02:03") and ISO8601 duration
            // ("PT1M30S", "P1DT2H") spellings are the same
            // explicit wait; parsing only unit suffixes read
            // them as no wait and resent immediately against
            // the provider instruction. Trailing clock parts
            // must be < 60 and unknown ISO units stay invalid.
            if (text.IndexOf(':') >= 0)
            {
                string[] parts = text.Split(':');
                if (parts.Length < 2 || parts.Length > 3)
                    return null;
                double clockTotal = 0;
                for (int p = 0; p < parts.Length; p++)
                {
                    double part;
                    if (!double.TryParse(parts[p],
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo
                                .InvariantCulture, out part) ||
                        double.IsNaN(part) ||
                        double.IsInfinity(part) || part < 0 ||
                        (p > 0 && part >= 60) ||
                        (p < parts.Length - 1 &&
                         part != Math.Floor(part)))
                        return null;
                    clockTotal = clockTotal * 60 + part;
                }
                return (int)Math.Ceiling(
                    Math.Min(clockTotal, 3600));
            }
            if (text.StartsWith("p", StringComparison.Ordinal))
            {
                // ISO8601: P<n>D T<n>H<n>M<n>S (either side
                // optional, at least one component required).
                int pos = 1;
                double isoTotal = 0;
                bool isoAny = false;
                bool inTime = false;
                while (pos < text.Length)
                {
                    if (text[pos] == 't')
                    {
                        if (inTime) return null;
                        inTime = true;
                        pos++;
                        continue;
                    }
                    int numStart = pos;
                    while (pos < text.Length &&
                           (char.IsDigit(text[pos]) ||
                            text[pos] == '.'))
                        pos++;
                    double amount;
                    if (pos == numStart || pos >= text.Length ||
                        !double.TryParse(
                            text.Substring(numStart,
                                pos - numStart),
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo
                                .InvariantCulture, out amount) ||
                        double.IsNaN(amount) ||
                        double.IsInfinity(amount) || amount < 0)
                        return null;
                    char unit = text[pos++];
                    double factor;
                    if (!inTime && unit == 'w') factor = 604800;
                    else if (!inTime && unit == 'd') factor = 86400;
                    else if (inTime && unit == 'h') factor = 3600;
                    else if (inTime && unit == 'm') factor = 60;
                    else if (inTime && unit == 's') factor = 1;
                    else return null;
                    isoTotal += amount * factor;
                    isoAny = true;
                }
                if (!isoAny) return null;
                return (int)Math.Ceiling(
                    Math.Min(isoTotal, 3600));
            }
            // Compound gateway durations ("1m30s", "2m", "1h",
            // "500ms") are the same explicit wait as the
            // protobuf "30s" form; parsing only a trailing
            // seconds unit read them as no wait and resent
            // immediately against the provider instruction.
            // Long-form and space-separated spellings
            // ("90 seconds", "1 minute 30 seconds", "1m 30s")
            // are the same wait again; unit names are matched
            // longest-first so "milliseconds" is not read as
            // "m" + junk, and a trailing unknown word
            // ("90 secondz", "1 fortnight") stays invalid.
            string[] unitNames = { "milliseconds", "millisecond",
                "seconds", "second", "minutes", "minute",
                "hours", "hour", "secs", "sec", "mins", "min",
                "hrs", "hr", "ms", "s", "m", "h" };
            double[] unitFactors = { 0.001, 0.001, 1, 1, 60, 60,
                3600, 3600, 1, 1, 60, 60, 3600, 3600, 0.001,
                1, 60, 3600 };
            double total = 0;
            int i = 0;
            bool any = false;
            while (i < text.Length)
            {
                while (i < text.Length && text[i] == ' ') i++;
                // Comma/semicolon-separated groups
                // ("1m,30s", "1m; 30s") are the same wait;
                // a leading or trailing separator with no
                // group after it stays invalid.
                if (any && i < text.Length &&
                    (text[i] == ',' || text[i] == ';' ||
                     text[i] == '|' || text[i] == '/' ||
                     text[i] == '+' || text[i] == '&' ||
                     text[i] == '_' || text[i] == '~' ||
                     text[i] == '#' || text[i] == '@' ||
                     text[i] == '*' || text[i] == '^' ||
                     text[i] == '%' || text[i] == '$'))
                {
                    i++;
                    while (i < text.Length && text[i] == ' ') i++;
                    if (i >= text.Length) return null;
                }
                if (i >= text.Length) break;
                int start = i;
                while (i < text.Length &&
                       (char.IsDigit(text[i]) || text[i] == '.'))
                    i++;
                // Exponent amount ("1e999s" = huge wait, capped):
                // stopping at 'e' read it as no unit/invalid.
                if (i < text.Length && text[i] == 'e' &&
                    i + 1 < text.Length &&
                    (char.IsDigit(text[i + 1]) ||
                     ((text[i + 1] == '+' || text[i + 1] == '-') &&
                      i + 2 < text.Length &&
                      char.IsDigit(text[i + 2]))))
                {
                    i++;
                    if (text[i] == '+' || text[i] == '-') i++;
                    while (i < text.Length && char.IsDigit(text[i])) i++;
                }
                double amount;
                if (i == start ||
                    !double.TryParse(
                        text.Substring(start, i - start),
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo
                            .InvariantCulture, out amount) ||
                    double.IsNaN(amount) || amount < 0)
                    return null;
                while (i < text.Length && text[i] == ' ') i++;
                double factor = -1;
                for (int u = 0; u < unitNames.Length; u++)
                {
                    string unit = unitNames[u];
                    if (i + unit.Length <= text.Length &&
                        string.Compare(text, i, unit, 0,
                            unit.Length,
                            StringComparison.Ordinal) == 0)
                    {
                        factor = unitFactors[u];
                        i += unit.Length;
                        break;
                    }
                }
                if (factor < 0) return null;
                total += amount * factor;
                any = true;
            }
            if (!any) return null;
            return (int)Math.Ceiling(Math.Min(total, 3600));
        }

        private static int? RetryAfterToken(JToken token)
        {
            var array = token as JArray;
            if (array == null) return null;
            int? best = null;
            foreach (var item in array.OfType<JObject>().Take(4))
                best = MaxRetryHint(best, RetryAfterValue(item));
            return best;
        }

        // Millisecond spellings: "_ms"/"Ms" suffixes, the
        // hyphenated header forms the client already honours
        // ("retry-after-ms", "x-retry-after-ms") and the long
        // "retryAfterMilliseconds"; reading them as seconds
        // capped a 60s wait at an hour, dropping them resent
        // against the provider instruction.
        private static bool IsMillisecondRetryKey(string key)
        {
            return key.EndsWith("_ms",
                       StringComparison.OrdinalIgnoreCase) ||
                   key.EndsWith("-ms",
                       StringComparison.OrdinalIgnoreCase) ||
                   key.EndsWith("Ms", StringComparison.Ordinal) ||
                   key.EndsWith("Milliseconds",
                       StringComparison.OrdinalIgnoreCase);
        }

        private static int? RetryAfterValue(JObject obj)
        {
            return RetryAfterValue(obj, false);
        }

        private static int? RetryAfterValue(JObject obj, bool shallow)
        {
            if (obj == null) return null;
            // Double-nested {"error":{"error":{...retry...}}}.
            int? best = shallow ? null
                : MaxRetryHint(
                    RetryAfterValue(obj["error"] as JObject),
                    // metadata/meta/headers/detail nesting is
                    // the same provider wait one level down.
                    RetryAfterValue(obj["metadata"] as JObject),
                    RetryAfterValue(obj["meta"] as JObject),
                    RetryAfterValue(obj["headers"] as JObject),
                    RetryAfterValue(obj["detail"] as JObject));
            foreach (string key in new[] { "retry_after_seconds", "retry_after", "retryAfterSeconds", "retryAfter", "retry-after", "retry_delay", "retry-delay", "retryDelay", "retry_after_ms", "retryAfterMs", "retry-after-ms", "x-retry-after-ms", "retryAfterMilliseconds" })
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
                {
                    // String-seconds dialect ("retry_after":"30s"):
                    // same protobuf-duration shape as Gemini retryDelay.
                    int? parsed = IsMillisecondRetryKey(key)
                        ? null : ParseRetryDelay(SafeString(token)) ??
                            ParseRetryAfterText(SafeString(token));
                    if (!parsed.HasValue) continue;
                    best = MaxRetryHint(best, parsed);
                    continue;
                }
                if (double.IsNaN(seconds) || seconds < 0)
                    continue;
                // 1e999 JSON number: a huge explicit wait, capped.
                if (double.IsInfinity(seconds)) seconds = 3600;
                if (IsMillisecondRetryKey(key))
                    seconds = seconds / 1000.0;
                if (seconds > 3600) seconds = 3600;
                best = MaxRetryHint(best,
                    (int)Math.Ceiling(seconds));
            }
            return best;
        }

        // Decode JSON \uXXXX escapes only (see BodyRetryAfterSeconds).
        private static string DecodeUnicodeEscapes(string text)
        {
            if (text.IndexOf("\\u", StringComparison.Ordinal) < 0)
                return text;
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\\' && i + 5 < text.Length &&
                    text[i + 1] == 'u')
                {
                    int code = 0;
                    bool hex = true;
                    for (int k = 0; k < 4; k++)
                    {
                        char h = text[i + 2 + k];
                        int digit = h >= '0' && h <= '9' ? h - '0'
                            : h >= 'a' && h <= 'f' ? h - 'a' + 10
                            : h >= 'A' && h <= 'F' ? h - 'A' + 10 : -1;
                        if (digit < 0) { hex = false; break; }
                        code = code * 16 + digit;
                    }
                    if (hex)
                    {
                        sb.Append((char)code);
                        i += 5;
                        continue;
                    }
                }
                sb.Append(text[i]);
            }
            return sb.ToString();
        }

        /// <summary>Retry-After seconds from a raw error body that may be
        /// truncated JSON (header absent). Scans only for the exact numeric
        /// keys; the body itself is never returned or logged.</summary>
        // Binding wait is the MAX of header and body hints
        // (capped 3600): header-wins resent after a short
        // header into a longer body quota instruction.
        public static int? MaxRetryAfterSeconds(int? header, string body)
        {
            int? best = header.HasValue && header.Value >= 0
                ? Math.Min(header.Value, 3600) : (int?)null;
            int? bodyWait = BodyRetryAfterSeconds(body);
            if (bodyWait.HasValue &&
                (!best.HasValue || bodyWait.Value > best.Value))
                best = Math.Min(bodyWait.Value, 3600);
            return best;
        }

        internal static int? MaxRetryHint(params int?[] hints)
        {
            int? best = null;
            foreach (int? hint in hints)
                if (hint.HasValue && hint.Value >= 0 &&
                    (!best.HasValue || hint.Value > best.Value))
                    best = Math.Min(hint.Value, 3600);
            return best;
        }

        public static bool BodyHasQuotaCode(string body)
        {
            if (string.IsNullOrEmpty(body)) return false;
            // Pretty JSON puts newlines around the colon;
            // stripping only space/tab read it as a refill.
            // Hyphen/space spellings of the code
            // ("insufficient-quota", "insufficient quota"),
            // unicode-escaped keys/values
            // ("insufficient\u005fquota"), and the code under
            // status/reason or as the bare error string are
            // the same payment verdict; reading only
            // code/type/error_code with the exact underscore
            // spelling burned counted attempts on a refill
            // wait. Quotes stay, so a prose message mention
            // (message key, longer value) never matches.
            string compact = DecodeUnicodeEscapes(body)
                .Replace(" ", "").Replace("\t", "")
                .Replace("\r", "").Replace("\n", "")
                .Replace("_", "").Replace("-", "");
            foreach (string code in new[] { "insufficientquota",
                         "insufficientcredits", "insufficientcredit",
                         "insufficientbalance", "creditbalancetoolow",
                         "billinghardlimitreached", "outofcredits",
                         "insufficientfunds", "billingerror" })
                foreach (string key in new[] { "code", "type",
                             "errorcode", "status", "reason",
                             "error" })
                    if (compact.IndexOf(
                            "\"" + key + "\":\"" + code + "\"",
                            StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
            return false;
        }

        public static int? BodyRetryAfterSeconds(string body)
        {
            if (string.IsNullOrEmpty(body)) return null;
            // Structured priority first: the error-level field /
            // RetryInfo details beat a nested detail mention
            // ({"error":{"detail":{"retry_after":999},
            // "retry_after":5}} is 5, not the max). Truncated or
            // prose bodies fall through to the scan below.
            try
            {
                var parsedRoot = JObject.Parse(body);
                var parsedError = parsedRoot["error"] as JObject;
                int? priority = MaxRetryHint(
                    RetryAfterValue(parsedError, true),
                    RetryDelayDetail(parsedError),
                    RetryAfterValue(parsedRoot, true),
                    RetryDelayDetail(parsedRoot));
                if (priority.HasValue) return priority;
                int? embedded = EmbeddedRetryAfterSeconds(parsedRoot);
                if (embedded.HasValue) return embedded;
            }
            catch { }
            // Same bound as DetectionText: retained error bodies put
            // the retry field in a keyword window past the 24K head,
            // so a 16K head-only scan never saw it.
            string text = body.Length > 131072
                ? body.Substring(0, 65536) + "\n" +
                  body.Substring(body.Length - 65536)
                : body;
            // JSON unicode escapes in key names are the same key
            // ("retry\u005fafter_seconds", "retry\u0044elay"):
            // literal matching missed the provider's explicit wait
            // and resent early. Decode \uXXXX only -- decoding \"
            // would promote an escaped mention inside a message
            // string into a fake field that shadows the real one.
            text = DecodeUnicodeEscapes(text);
            // Max across hint keys (per key, first valid wins so
            // an escaped message mention cannot shadow): a short
            // retry_after beside a long retry_after_ms resent
            // into the longer instruction. Ignoring retry_after_ms
            // resent after 750ms against an explicit 60s wait and
            // skipped the long-429 immediate cooldown.
            int? best = null;
            foreach (string key in new[] { "\"retry_after_seconds\"", "\"retry_after\"", "\"retryAfterSeconds\"", "\"retryAfter\"", "\"retry-after\"", "\"retry_delay\"", "\"retry-delay\"", "\"retryDelay\"", "\"retry_after_ms\"", "\"retryAfterMs\"", "\"retry-after-ms\"", "\"x-retry-after-ms\"", "\"retryAfterMilliseconds\"" })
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
                    while (i < text.Length && (text[i] == ' ' || text[i] == '\t' ||
                       text[i] == '\r' || text[i] == '\n')) i++;
                    if (i >= text.Length || text[i] != ':') continue;
                    i++;
                    while (i < text.Length && (text[i] == ' ' || text[i] == '\t' ||
                       text[i] == '\r' || text[i] == '\n')) i++;
                    bool quoted = i < text.Length && text[i] == '"';
                    if (quoted) i++;
                    int start = i;
                    // Quoted compound duration ("1m30s",
                    // "2 minutes") is the same explicit wait
                    // the embedded path parses whole; reading
                    // only its leading number resent after
                    // 1s/2s. Plain/exponent strings fall
                    // through to the numeric scan below, and
                    // millisecond keys stay numeric-only.
                    if (quoted && !IsMillisecondRetryKey(
                            key.Trim('"')))
                    {
                        int close = text.IndexOf('"', start);
                        if (close > start && close - start <= 64)
                        {
                            int? compound = ParseRetryDelay(
                                text.Substring(start, close - start));
                            if (compound.HasValue)
                            {
                                best = MaxRetryHint(best, compound);
                                break;
                            }
                        }
                    }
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
                    {
                        if (IsMillisecondRetryKey(key.Trim('"')))
                            seconds = seconds / 1000.0;
                        best = MaxRetryHint(best,
                            (int)Math.Ceiling(
                                Math.Min(seconds, 3600)));
                        break;
                    }
                }
            }
            // Gemini RetryInfo in a (possibly truncated) HTTP error body:
            // "retryDelay": "30s". Every occurrence, like the numeric
            // keys above: an escaped mention inside a message string
            // must not shadow the real RetryInfo field after it.
            int searchDelayFrom = 0;
            while (searchDelayFrom < text.Length)
            {
                int delayAt = text.IndexOf("\"retryDelay\"", searchDelayFrom,
                    StringComparison.OrdinalIgnoreCase);
                if (delayAt < 0) break;
                searchDelayFrom = delayAt + "\"retryDelay\"".Length;
                int i = searchDelayFrom;
                while (i < text.Length && (text[i] == ' ' || text[i] == '\t' ||
                       text[i] == '\r' || text[i] == '\n' ||
                       text[i] == ':' || text[i] == '"')) i++;
                int start = i;
                // Long-form values ("2 minutes") need the
                // whole quoted token; the closing quote stops
                // the scan, so following fields stay out.
                while (i < text.Length && (char.IsDigit(text[i]) ||
                       text[i] == '.' || text[i] == ' ' ||
                       text[i] == ':' || text[i] == ',' ||
                       text[i] == ';' || text[i] == '|' ||
                       text[i] == '/' || text[i] == '+' ||
                       text[i] == '&' || text[i] == '_' ||
                       text[i] == '~' || text[i] == '#' ||
                       text[i] == '@' || text[i] == '*' ||
                       text[i] == '^' || text[i] == '%' ||
                       text[i] == '$' ||
                       (text[i] >= 'a' && text[i] <= 'z') ||
                       (text[i] >= 'A' && text[i] <= 'Z'))) i++;
                if (i > start)
                {
                    string scanned = text.Substring(start, i - start);
                    int? parsed = ParseRetryDelay(scanned);
                    if (parsed.HasValue)
                        return MaxRetryHint(best, parsed);
                    // Numeric/bare-seconds retryDelay (30 or
                    // "30") is the same explicit wait; the
                    // scan may carry a trailing separator.
                    double bare;
                    if (double.TryParse(
                            scanned.Trim().TrimEnd(',', ';', ' '),
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo
                                .InvariantCulture, out bare) &&
                        !double.IsNaN(bare) &&
                        !double.IsInfinity(bare) && bare >= 0)
                        return MaxRetryHint(best,
                            (int)Math.Ceiling(
                                Math.Min(bare, 3600)));
                }
            }
            // Prose/header form ("Retry-After: Wed, 21 Oct ... GMT"
            // or "Retry-After: 30s") in a plain-text error body.
            int proseAt = text.IndexOf("retry-after",
                StringComparison.OrdinalIgnoreCase);
            if (proseAt >= 0)
            {
                int colon = text.IndexOf(':', proseAt);
                if (colon >= 0 && colon - proseAt <= 16)
                {
                    string rest = text.Substring(colon + 1).Trim();
                    int nl = rest.IndexOf('\n');
                    if (nl >= 0) rest = rest.Substring(0, nl).Trim();
                    int? prose = ParseRetryAfterText(rest) ??
                        RetryAfterHttpDateSeconds(rest,
                            DateTimeOffset.UtcNow);
                    if (prose.HasValue)
                        best = MaxRetryHint(best, prose);
                }
            }
            // Prose wait ("Please retry in 30s", "Try again in
            // 2 minutes", "wait 45 seconds"): the provider's
            // explicit instruction in message text.
            foreach (System.Text.RegularExpressions.Match proseMatch in
                OMNIX.Core.Util.RegexGuard.MatchList(text,
                    @"\b(?:retry|try again|wait|come back)\b[^0-9]{0,24}?(\d+(?:\.\d+)?)\s*(ms|milliseconds?|seconds?|secs?|s|minutes?|mins?|m|hours?|hrs?|h)\b",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            {
                double amount;
                if (!double.TryParse(proseMatch.Groups[1].Value,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out amount) || amount < 0) continue;
                string unit = proseMatch.Groups[2].Value
                    .ToLowerInvariant();
                double factor = unit.StartsWith("ms") ||
                        unit.StartsWith("millisecond") ? 0.001
                    : unit.StartsWith("m") ? 60
                    : unit.StartsWith("h") ? 3600 : 1;
                best = MaxRetryHint(best, (int)Math.Ceiling(
                    Math.Min(amount * factor, 3600)));
            }
            return best;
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
            // Placeholder enum spellings are NOT verdicts: Gemini sends
            // FINISH_REASON_UNSPECIFIED on intermediate chunks and weak
            // gateways send finish_reason:"null"/"in_progress" on deltas.
            // Treating them as terminal made the NEXT real chunk fail
            // the whole answer as post-terminal data.
            // Separator spellings ("content-filter", "max
            // tokens", "tool-calls") are the same verdict; the
            // unknown-label form below keeps the original text.
            string canonical = Decamelize(raw.Trim())
                .ToLowerInvariant().Replace('-', '_')
                .Replace(' ', '_').Replace('.', '_')
                .Replace('\t', '_').Replace('\r', '_').Replace('\n', '_');
            // Raw special-token markers surfaced by local
            // gateways (<|im_end|>, <|eot_id|>, </s>) are the
            // stop verdict, wrappers and all.
            if (canonical == "</s>") return FinishStop;
            canonical = canonical.Trim('<', '>', '|', '/');
            while (canonical.Contains("__"))
                canonical = canonical.Replace("__", "_");
            // Enum-name spellings (FINISH_REASON_STOP from Gemini
            // gateways) are the same verdict as the bare name.
            if (canonical.StartsWith("finish_reason_",
                    StringComparison.Ordinal))
                canonical = canonical.Substring("finish_reason_".Length);
            if (canonical == "null" || canonical == "none" ||
                canonical == "undefined" ||
                canonical == "unspecified" ||
                canonical == "streaming" ||
                canonical == "generating" ||
                canonical == "processing" ||
                canonical == "queued" ||
                canonical == "waiting" ||
                canonical == "initializing" ||
                canonical == "connecting" ||
                canonical == "awaiting" ||
                canonical == "preparing" ||
                canonical == "thinking" ||
                canonical == "reasoning" ||
                canonical == "working" ||
                canonical == "loading" ||
                canonical == "formulating" ||
                canonical == "buffering" ||
                canonical == "fetching" ||
                canonical == "retrieving" ||
                canonical == "uploading" ||
                canonical == "analyzing" ||
                canonical == "evaluating" ||
                canonical == "planning" ||
                canonical == "drafting" ||
                canonical == "composing" ||
                canonical == "searching" ||
                canonical == "started" ||
                canonical == "running" ||
                canonical == "in_progress" || canonical == "pending" ||
                canonical == "rendering" ||
                canonical == "transcribing" ||
                canonical == "summarizing" ||
                canonical == "translating" ||
                canonical == "warming_up" ||
                canonical == "indexing" ||
                canonical == "reranking" ||
                canonical == "classifying" ||
                canonical == "extracting" ||
                canonical == "tokenizing" ||
                canonical == "chunking" ||
                canonical == "embedding" ||
                canonical == "downloading" ||
                canonical == "validating" ||
                canonical == "verifying" ||
                canonical == "authenticating" ||
                canonical == "authorizing" ||
                canonical == "negotiating" ||
                canonical == "provisioning" ||
                canonical == "checking" ||
                canonical == "refreshing" ||
                canonical == "retrying" ||
                canonical == "reconnecting" ||
                canonical == "handshaking" ||
                canonical == "syncing" ||
                canonical == "updating" ||
                canonical == "migrating" ||
                canonical == "backfilling" ||
                canonical == "polling" ||
                canonical == "booting" ||
                canonical == "spinning" ||
                canonical == "launching" ||
                canonical == "scaling" ||
                canonical == "warming" ||
                canonical == "deploying" ||
                canonical == "restarting" ||
                canonical == "queuing" ||
                canonical == "scheduling" ||
                canonical == "allocating" ||
                canonical == "bootstrapping" ||
                canonical == "seeding" ||
                canonical == "compacting" ||
                canonical == "draining" ||
                canonical == "throttling" ||
                canonical == "dispatching" ||
                canonical == "orchestrating" ||
                canonical == "hydrating" ||
                canonical == "reconciling" ||
                canonical == "backpressuring" ||
                canonical == "fanning" ||
                canonical == "sharding" ||
                canonical == "rebalancing" ||
                canonical == "prefetching" ||
                canonical == "coalescing" ||
                canonical == "crowding" ||
                canonical == "clogging" ||
                canonical == "jamming" ||
                canonical == "surging" ||
                canonical == "spiking" ||
                canonical == "swelling" ||
                canonical == "bulging" ||
                canonical == "ballooning" ||
                canonical == "mushrooming" ||
                canonical == "snowballing" ||
                canonical == "escalating" ||
                canonical == "mounting" ||
                canonical == "intensifying" ||
                canonical == "worsening" ||
                canonical == "deepening" ||
                canonical == "burgeoning" ||
                canonical == "proliferating" ||
                canonical == "amplifying" ||
                canonical == "spiraling" ||
                canonical == "compounding" ||
                canonical == "multiplying" ||
                canonical == "expanding" ||
                canonical == "growing" ||
                canonical == "augmenting" ||
                canonical == "enlarging" ||
                canonical.EndsWith("_unspecified", StringComparison.Ordinal))
                return null;
            // Root suffix classes: "<x>_complete/_completed"
            // is the stop verdict, "<x>_budget_exceeded" the
            // length verdict and "<x>_down" the error verdict,
            // whatever x a gateway invents (dialog/workflow/
            // pipeline, prompt/input, replica/instance).
            // "incomplete"/"not_complete"/"countdown" lack the
            // underscore suffix and stay unknown labels.
            if ((canonical.EndsWith("_complete",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_complete",
                     StringComparison.Ordinal)) ||
                (canonical.EndsWith("_completed",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_completed",
                     StringComparison.Ordinal)))
                return FinishStop;
            if (canonical.EndsWith("_budget_exceeded",
                    StringComparison.Ordinal))
                return FinishLength;
            if (canonical.EndsWith("_down",
                    StringComparison.Ordinal))
                return FinishError;
            // Same root classes: "<x>_finished/_done" stop,
            // "<x>_blocked" content-filter and
            // "<x>_unavailable/_overloaded" error. Negated
            // "not_finished"/"not_done"/"not_blocked" stay
            // unknown labels.
            if ((canonical.EndsWith("_finished",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_finished",
                     StringComparison.Ordinal)) ||
                (canonical.EndsWith("_done",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_done",
                     StringComparison.Ordinal)))
                return FinishStop;
            if (canonical.EndsWith("_blocked",
                    StringComparison.Ordinal) &&
                !canonical.EndsWith("not_blocked",
                    StringComparison.Ordinal))
                return FinishContentFilter;
            if (canonical.EndsWith("_unavailable",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_overloaded",
                    StringComparison.Ordinal))
                return FinishError;
            // Same root classes: "<x>_ended/_concluded" stop,
            // "<x>_censored" content-filter and
            // "<x>_timed_out/_timeout" error. Negated
            // "not_ended"/"not_censored" stay unknown.
            if ((canonical.EndsWith("_ended",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_ended",
                     StringComparison.Ordinal)) ||
                (canonical.EndsWith("_concluded",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_concluded",
                     StringComparison.Ordinal)))
                return FinishStop;
            if (canonical.EndsWith("_censored",
                    StringComparison.Ordinal) &&
                !canonical.EndsWith("not_censored",
                    StringComparison.Ordinal))
                return FinishContentFilter;
            if (canonical.EndsWith("_timed_out",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_timeout",
                    StringComparison.Ordinal))
                return FinishError;
            // Same root classes: "<x>_closed/_sealed" stop,
            // "<x>_redacted/_masked" content-filter and
            // "<x>_revoked" error. Negated forms stay unknown.
            if ((canonical.EndsWith("_closed",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_closed",
                     StringComparison.Ordinal)) ||
                (canonical.EndsWith("_sealed",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_sealed",
                     StringComparison.Ordinal)))
                return FinishStop;
            if ((canonical.EndsWith("_redacted",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_redacted",
                     StringComparison.Ordinal)) ||
                (canonical.EndsWith("_masked",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_masked",
                     StringComparison.Ordinal)))
                return FinishContentFilter;
            if (canonical.EndsWith("_revoked",
                    StringComparison.Ordinal))
                return FinishError;
            // Same root classes: "<x>_wrapped/_settled" stop,
            // "<x>_scrubbed/_sanitized" content-filter and
            // "<x>_invalidated" error. Negated forms stay unknown.
            if ((canonical.EndsWith("_wrapped",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_wrapped",
                     StringComparison.Ordinal)) ||
                (canonical.EndsWith("_settled",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_settled",
                     StringComparison.Ordinal)))
                return FinishStop;
            if ((canonical.EndsWith("_scrubbed",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_scrubbed",
                     StringComparison.Ordinal)) ||
                (canonical.EndsWith("_sanitized",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_sanitized",
                     StringComparison.Ordinal)))
                return FinishContentFilter;
            if (canonical.EndsWith("_invalidated",
                    StringComparison.Ordinal))
                return FinishError;
            // Same root classes: "<x>_archived/_retired" stop,
            // "<x>_quarantined/_suppressed" content-filter and
            // "<x>_terminated" error. Negated forms stay unknown.
            if ((canonical.EndsWith("_archived",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_archived",
                     StringComparison.Ordinal)) ||
                (canonical.EndsWith("_retired",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_retired",
                     StringComparison.Ordinal)))
                return FinishStop;
            if ((canonical.EndsWith("_quarantined",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_quarantined",
                     StringComparison.Ordinal)) ||
                (canonical.EndsWith("_suppressed",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_suppressed",
                     StringComparison.Ordinal)))
                return FinishContentFilter;
            if (canonical.EndsWith("_terminated",
                    StringComparison.Ordinal))
                return FinishError;
            // Same root classes: "<x>_finalized/_delivered"
            // stop, "<x>_flagged/_intercepted" content-filter
            // and "<x>_crashed" error. Negated forms stay
            // unknown.
            if ((canonical.EndsWith("_finalized",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_finalized",
                     StringComparison.Ordinal)) ||
                (canonical.EndsWith("_delivered",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_delivered",
                     StringComparison.Ordinal)))
                return FinishStop;
            if ((canonical.EndsWith("_flagged",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_flagged",
                     StringComparison.Ordinal)) ||
                (canonical.EndsWith("_intercepted",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_intercepted",
                     StringComparison.Ordinal)))
                return FinishContentFilter;
            if (canonical.EndsWith("_crashed",
                    StringComparison.Ordinal))
                return FinishError;
            // Same root classes: "<x>_published/_released"
            // stop, "<x>_withheld/_removed" content-filter
            // and "<x>_aborted" error. Negated forms stay
            // unknown.
            if ((canonical.EndsWith("_published",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_published",
                     StringComparison.Ordinal)) ||
                (canonical.EndsWith("_released",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_released",
                     StringComparison.Ordinal)))
                return FinishStop;
            if ((canonical.EndsWith("_withheld",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_withheld",
                     StringComparison.Ordinal)) ||
                (canonical.EndsWith("_removed",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_removed",
                     StringComparison.Ordinal)))
                return FinishContentFilter;
            if (canonical.EndsWith("_aborted",
                    StringComparison.Ordinal))
                return FinishError;
            // Same root classes: "<x>_issued/_disclosed"
            // stop, "<x>_sequestered/_impounded"
            // content-filter and "<x>_voided" error.
            // Negated forms stay unknown.
            if ((canonical.EndsWith("_issued",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_issued",
                     StringComparison.Ordinal)) ||
                (canonical.EndsWith("_disclosed",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_disclosed",
                     StringComparison.Ordinal)))
                return FinishStop;
            if ((canonical.EndsWith("_sequestered",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_sequestered",
                     StringComparison.Ordinal)) ||
                (canonical.EndsWith("_impounded",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_impounded",
                     StringComparison.Ordinal)))
                return FinishContentFilter;
            if (canonical.EndsWith("_voided",
                    StringComparison.Ordinal))
                return FinishError;
            // Same root classes: "<x>_relayed/_transmitted"
            // stop, "<x>_seized/_detained" content-filter and
            // "<x>_rescinded" error. Negated forms stay unknown.
            if ((canonical.EndsWith("_relayed",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_relayed",
                     StringComparison.Ordinal)) ||
                (canonical.EndsWith("_transmitted",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_transmitted",
                     StringComparison.Ordinal)))
                return FinishStop;
            if ((canonical.EndsWith("_seized",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_seized",
                     StringComparison.Ordinal)) ||
                (canonical.EndsWith("_detained",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_detained",
                     StringComparison.Ordinal)))
                return FinishContentFilter;
            if (canonical.EndsWith("_rescinded",
                    StringComparison.Ordinal))
                return FinishError;
            // Same root classes: "<x>_dispatched" stop,
            // "<x>_confiscated/_forfeited" content-filter and
            // "<x>_annulled/_repealed" error. Negated stay unknown.
            if (canonical.EndsWith("_dispatched",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_dispatched",
                     StringComparison.Ordinal))
                return FinishStop;
            if ((canonical.EndsWith("_confiscated",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_confiscated",
                     StringComparison.Ordinal)) ||
                (canonical.EndsWith("_forfeited",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_forfeited",
                     StringComparison.Ordinal)))
                return FinishContentFilter;
            if (canonical.EndsWith("_annulled",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_repealed",
                    StringComparison.Ordinal))
                return FinishError;
            // Same root classes: "<x>_conveyed" stop,
            // "<x>_garnished" content-filter and
            // "<x>_nullified/_overturned" error.
            if (canonical.EndsWith("_conveyed",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_conveyed",
                     StringComparison.Ordinal))
                return FinishStop;
            if (canonical.EndsWith("_garnished",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_garnished",
                     StringComparison.Ordinal))
                return FinishContentFilter;
            if (canonical.EndsWith("_nullified",
                    StringComparison.Ordinal) ||
                canonical.EndsWith("_overturned",
                    StringComparison.Ordinal))
                return FinishError;
            // Same root classes: "<x>_presented" stop,
            // "<x>_expurgated" content-filter and
            // "<x>_quashed" error.
            if (canonical.EndsWith("_presented",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_presented",
                     StringComparison.Ordinal))
                return FinishStop;
            if (canonical.EndsWith("_expurgated",
                     StringComparison.Ordinal) &&
                 !canonical.EndsWith("not_expurgated",
                     StringComparison.Ordinal))
                return FinishContentFilter;
            if (canonical.EndsWith("_quashed",
                    StringComparison.Ordinal))
                return FinishError;
            switch (canonical)
            {
                case "stop":
                case "end_turn":
                case "stop_sequence":
                case "complete":
                case "completed":
                case "eos":
                // TGI/HF verdict spelling.
                case "eos_token":
                // Chat-template end markers surfaced by gateways.
                case "end_of_turn":
                case "im_end":
                case "endoftext":
                case "eot_id":
                case "end_of_sentence":
                case "end":
                case "stop_token":
                case "end_of_text":
                case "natural_stop":
                case "generation_complete":
                case "turn_complete":
                case "response_complete":
                case "generation_finished":
                case "end_of_sequence":
                case "normal_stop":
                case "natural_completion":
                case "sequence_complete":
                case "success":
                case "succeeded":
                case "done":
                case "finished":
                case "normal_completion":
                case "answer_complete":
                case "reply_complete":
                case "message_complete":
                case "generation_done":
                case "output_complete":
                case "text_complete":
                case "chat_complete":
                case "conversation_complete":
                case "turn_completed":
                case "stream_complete":
                case "inference_complete":
                case "session_complete":
                case "task_complete":
                case "job_complete":
                case "query_complete":
                case "request_complete":
                case "prompt_complete":
                case "completion_complete":
                    return FinishStop;
                case "tool_calls":
                case "tool_call":
                case "tool_use":
                case "function_call":
                case "function_calls":
                    return FinishToolCalls;
                case "length":
                case "truncated":
                case "token_limit":
                case "context_length_exceeded":
                case "model_length":
                case "max_tokens":
                case "max_token":
                case "max_output_tokens":
                case "max_new_tokens":
                case "max_length":
                case "context_limit":
                case "max_context_length":
                case "context_exceeded":
                case "output_limit":
                case "output_limit_reached":
                case "model_context_window_exceeded":
                case "token_budget_exceeded":
                case "context_window_exceeded":
                case "max_generation_tokens":
                case "output_token_limit":
                case "response_truncated":
                case "output_limit_exceeded":
                case "max_tokens_reached":
                case "token_limit_exceeded":
                case "output_truncated":
                case "max_output_reached":
                case "output_capped":
                case "response_capped":
                case "token_capped":
                case "context_capped":
                case "output_exhausted":
                case "response_exhausted":
                case "length_limit":
                case "token_cap":
                case "context_exhausted":
                case "token_exhausted":
                case "budget_exhausted":
                case "output_budget_exceeded":
                case "response_budget_exceeded":
                case "generation_budget_exceeded":
                case "completion_budget_exceeded":
                case "incomplete":
                    return FinishLength;
                case "content_filter":
                case "policy_violation":
                case "safety_block":
                case "moderation":
                case "unsafe_content":
                case "policy_block":
                case "harmful_content":
                case "policy_filtered":
                case "safety_violation":
                case "content_blocked":
                case "disallowed_content":
                case "policy_blocked":
                case "safety_filtered":
                case "abuse_blocked":
                case "copyright_blocked":
                case "harm_blocked":
                case "unsafe_blocked":
                case "spam_blocked":
                case "hate_blocked":
                case "violence_blocked":
                case "harassment_blocked":
                case "self_harm_blocked":
                case "sexual_blocked":
                case "extremist_blocked":
                case "misinformation_blocked":
                case "profanity_blocked":
                case "graphic_blocked":
                case "weapons_blocked":
                case "drugs_blocked":
                case "gambling_blocked":
                case "alcohol_blocked":
                case "tobacco_blocked":
                case "horror_blocked":
                // Bedrock stopReason verdicts.
                case "content_filtered":
                case "guardrail_intervened":
                case "safety_blocked":
                case "blocked":
                case "filtered":
                case "safety_filter":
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
                case "language":
                case "image_other":
                case "no_image":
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
                // Cohere ERROR_LIMIT / timeout verdicts: partial
                // text beside them is not a complete answer.
                case "error_limit":
                case "timeout":
                case "timed_out":
                case "rate_limited":
                // Gemini OTHER is "unknown reason" termination and
                // cancelled/failed/aborted are failure verdicts:
                // partial text/tool calls beside them were claimed
                // as a successful complete answer.
                case "cancelled":
                case "canceled":
                case "failed":
                case "aborted":
                // Gemini tool-call failures: text beside them is not a
                // successful final answer.
                case "malformed_function_call":
                case "unexpected_tool_call":
                case "too_many_tool_calls":
                // Gemini generation failures: partial text beside
                // them is not a successful final answer.
                case "malformed_response":
                case "missing_thought_signature":
                // DeepSeek capacity verdict and vLLM abort: partial
                // text beside them is not a complete answer.
                case "insufficient_system_resource":
                case "interrupted":
                case "abort":
                // Bedrock Converse malformed-output verdicts.
                case "malformed_model_output":
                case "malformed_tool_use":
                case "upstream_error":
                case "provider_error":
                case "stream_error":
                case "inference_error":
                case "generation_failed":
                case "model_failure":
                case "upstream_failure":
                case "provider_failure":
                case "request_failed":
                case "gateway_error":
                case "generation_error":
                case "inference_failed":
                case "upstream_unavailable":
                case "provider_unavailable":
                case "gateway_unavailable":
                case "service_down":
                case "upstream_down":
                case "provider_down":
                case "backend_unavailable":
                case "host_unavailable":
                case "backend_down":
                case "host_down":
                case "endpoint_unavailable":
                case "cluster_down":
                case "node_down":
                case "region_unavailable":
                case "datacenter_down":
                case "zone_down":
                case "shard_down":
                    return FinishError;
                default:
                    // Unknown reasons stay visible (bounded, label-safe) for
                    // diagnostics instead of being folded into "stop".
                    var chars = new List<char>();
                    foreach (char c in canonical)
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

        /// <summary>True when a chunk carries answer/tool payload (not
        /// a usage/metadata trailer). Shared by the SSE tracker and
        /// the JSON chunk-array path so post-terminal payload is
        /// rejected identically in both transports.</summary>
        public static bool ChunkHasPayload(JObject chunk)
        {
            return ChunkHasPayload(chunk, 0);
        }

        private static bool ChunkHasPayload(JObject chunk, int depth)
        {
            if (chunk == null || depth > 4) return false;
            // Same body nested under response/data/result is
            // the same payload; top-level-only reading let
            // post-terminal splices pass inside the envelope.
            foreach (JObject wrapper in WrapperRoots(chunk, false))
                if (!object.ReferenceEquals(wrapper, chunk) &&
                    ChunkHasPayload(wrapper, depth + 1))
                    return true;
            // {value}-safe navigation throughout: bare
            // SelectToken paths died on a wrapped choices/
            // delta/message/content_block intermediate, so
            // post-terminal payload spliced in unseen and
            // live payload read as a metadata trailer.
            var nodes = new List<JObject>();
            foreach (JObject item in ChoiceLikeItems(chunk))
            {
                if (!string.IsNullOrEmpty(
                        ExtractOpenAiContent(item["content"])))
                    return true;
                foreach (string sub in new[] { "delta", "message" })
                {
                    var node = NavObject(item[sub]);
                    if (node != null) nodes.Add(node);
                    // Non-sole {value:{content:...},role}
                    // delta/message: sole-only navigation
                    // hid its payload from the splice guard.
                    var inner = ValueObject(item[sub]);
                    if (inner != null &&
                        !object.ReferenceEquals(inner, node))
                        nodes.Add(inner);
                }
                if (HasCallPayload(item["tool_calls"]) ||
                    HasCallPayload(item["function_call"]))
                    return true;
            }
            var rootDelta = NavObject(chunk["delta"]);
            var rootMessage = NavObject(chunk["message"]);
            var contentBlock = NavObject(chunk["content_block"]) ??
                ValueObject(chunk["content_block"]);
            if (rootDelta != null) nodes.Add(rootDelta);
            if (rootMessage != null) nodes.Add(rootMessage);
            foreach (string sub in new[] { "delta", "message" })
            {
                var inner = ValueObject(chunk[sub]);
                if (inner != null &&
                    !nodes.Contains(inner))
                    nodes.Add(inner);
            }
            foreach (JObject node in nodes)
            {
                // Numeric scalar text (42 for "42") is payload
                // here exactly as in content; SafeString-only
                // reading let such chunks pass as no payload.
                if (!string.IsNullOrEmpty(
                        ExtractOpenAiContent(node["content"])) ||
                    !string.IsNullOrEmpty(
                        ExtractOpenAiContent(node["refusal"])) ||
                    !string.IsNullOrEmpty(
                        ExtractOpenAiContent(node["text"])) ||
                    !string.IsNullOrEmpty(
                        ExtractOpenAiContent(node["thinking"])) ||
                    !string.IsNullOrEmpty(
                        ExtractReasoningText(node)))
                    return true;
                if (HasCallPayload(node["tool_calls"]) ||
                    HasCallPayload(node["function_call"]))
                    return true;
                var partialJson = node["partial_json"];
                if (partialJson != null &&
                    partialJson.Type != JTokenType.Null &&
                    (partialJson.Type != JTokenType.String ||
                     !string.IsNullOrEmpty(
                         SafeString(partialJson))))
                    return true;
                // Audio transcript deltas are payload:
                // missing them let post-terminal splices
                // pass and read media-only replies as empty.
                var audio = NavObject(node["audio"]);
                if (audio != null && !string.IsNullOrEmpty(
                        ExtractOpenAiContent(
                            audio["transcript"])))
                    return true;
            }
            if (contentBlock != null &&
                (!string.IsNullOrEmpty(ExtractOpenAiContent(
                     contentBlock["text"])) ||
                 string.Equals(
                     ScalarText(contentBlock["type"]),
                     "tool_use",
                     StringComparison.OrdinalIgnoreCase)))
                return true;
            // Anthropic non-streaming content array (chunk-array path).
            var content = NavArray(chunk["content"]);
            if (content != null)
                foreach (JToken entry in content)
                {
                    var part = NavObject(entry);
                    if (part == null) continue;
                    string partType = ScalarText(part["type"]);
                    // Case-insensitive like every other part-type
                    // match here: a weak gateway's "Text"/
                    // "Tool_Use" read as no payload.
                    if (string.Equals(partType, "tool_use",
                            StringComparison.OrdinalIgnoreCase) ||
                        // Anthropic server-tool / redacted-thinking
                        // blocks are payload beside the answer.
                        string.Equals(partType, "server_tool_use",
                            StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(partType, "web_search_tool_result",
                            StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(partType, "redacted_thinking",
                            StringComparison.OrdinalIgnoreCase))
                        return true;
                    if (string.Equals(partType, "text",
                            StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrEmpty(ExtractOpenAiContent(part["text"])))
                        return true;
                    if (string.Equals(partType, "thinking",
                            StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrEmpty(ExtractOpenAiContent(part["thinking"])))
                        return true;
                }
            string geminiBare;
            var geminiParts = GeminiParts(chunk, out geminiBare);
            if (geminiParts != null)
                foreach (var part in geminiParts.OfType<JObject>())
                    if (!IsThoughtPart(part) &&
                        (part["inlineData"] is JObject ||
                         part["inline_data"] is JObject ||
                         part["fileData"] is JObject ||
                         part["file_data"] is JObject ||
                         // Gemini code-execution parts are model
                         // output, not a metadata trailer.
                         part["executableCode"] is JObject ||
                         part["executable_code"] is JObject ||
                         part["codeExecutionResult"] is JObject ||
                         part["code_execution_result"] is JObject))
                        return true;
            // Responses-API streaming delta is a bare string
            // ({"type":"response.output_text.delta","delta":..});
            // missing it read the chunk as no payload.
            string chunkType = ScalarText(chunk["type"]) ?? "";
            if (chunkType.IndexOf(".delta",
                    StringComparison.OrdinalIgnoreCase) >= 0 &&
                !string.IsNullOrEmpty(
                    ExtractOpenAiContent(chunk["delta"])))
                return true;
            if (ParseGeminiText(chunk).Length > 0) return true;
            if (ParseGeminiThoughtText(chunk).Length > 0)
                return true;
            if (ParseGeminiFunctionCalls(chunk).Count > 0)
                return true;
            return false;
        }

        // tool_calls/function_call payload in array, single
        // object, or sole-{value} container form.
        private static bool HasCallPayload(JToken token)
        {
            var array = NavArray(token);
            if (array != null) return array.Count > 0;
            var obj = NavObject(token);
            return obj != null && obj.Count > 0;
        }

        public static string ExtractFinishReason(JObject chunk)
        {
            if (chunk == null) return null;
            // Camel/snake/nested spellings of the same field
            // (weak gateways, Responses incomplete_details):
            // reading only the canonical names left a length/
            // safety verdict invisible and truncated text
            // passed as a complete answer. The same verdict
            // inside choices/candidates/output as a single
            // object, under a response/data/result envelope, or
            // as an object/array token is that same field.
            string unknownVerdict = null;
            foreach (JObject root in WrapperRoots(chunk, false))
            {
                foreach (JObject item in ChoiceLikeItems(root))
                {
                    string itemVerdict = FirstFinishVerdict(
                        item["finish_reason"], item["finishReason"],
                        item["stop_reason"], item["done_reason"]);
                    if (IsKnownFinishReason(itemVerdict))
                        return itemVerdict;
                    if (unknownVerdict == null)
                        unknownVerdict = itemVerdict;
                    foreach (string sub in new[]
                             { "delta", "message" })
                    {
                        var node = UnwrapValue(item[sub]) as JObject;
                        if (node == null) continue;
                        string subVerdict = FirstFinishVerdict(
                            node["finish_reason"],
                            node["finishReason"],
                            node["stop_reason"]);
                        if (IsKnownFinishReason(subVerdict))
                            return subVerdict;
                        if (unknownVerdict == null)
                            unknownVerdict = subVerdict;
                    }
                }
                var delta = UnwrapValue(root["delta"]) as JObject;
                var message = UnwrapValue(root["message"]) as JObject;
                string verdict = FirstFinishVerdict(
                    delta == null ? null : delta["stop_reason"],
                    delta == null ? null : delta["finish_reason"],
                    root["stop_reason"],
                    message == null ? null : message["stop_reason"],
                    root["finish_reason"], root["finishReason"],
                    root.SelectToken(
                        "incomplete_details.reason"),
                    root.SelectToken(
                        "response.incomplete_details.reason"),
                    root["done_reason"]);
                if (IsKnownFinishReason(verdict)) return verdict;
                if (unknownVerdict == null) unknownVerdict = verdict;
            }
            // Gemini prompt block with no candidate is a refusal, not an
            // empty response: blockReason SAFETY/BLOCKLIST/... all read
            // as content_filter. Snake prompt_feedback/block_reason
            // is the same protobuf field.
            foreach (JObject root in WrapperRoots(chunk, false))
            {
                string block = null;
                foreach (string key in new[]
                         { "promptFeedback", "prompt_feedback" })
                {
                    var feedback = UnwrapValue(root[key]) as JObject;
                    if (feedback == null) continue;
                    block = FinishTokenText(
                        feedback["blockReason"], 0) ??
                        FinishTokenText(
                            feedback["block_reason"], 0);
                    if (!string.IsNullOrWhiteSpace(block)) break;
                }
                if (string.IsNullOrWhiteSpace(block) ||
                    string.Equals(block.Trim(),
                        "BLOCK_REASON_UNSPECIFIED",
                        StringComparison.OrdinalIgnoreCase))
                    continue;
                string blockNormalized =
                    NormalizeFinishReason(block);
                return blockNormalized == FinishContentFilter
                    ? blockNormalized : FinishContentFilter;
            }
            return unknownVerdict;
        }

        internal static bool IsKnownFinishReason(string value)
        {
            return value == FinishStop || value == FinishToolCalls ||
                value == FinishLength || value == FinishContentFilter ||
                value == FinishError || value == FinishPauseTurn ||
                value == FinishEofUnverified;
        }

        private static string FirstFinishVerdict(
            params JToken[] tokens)
        {
            string unknown = null;
            if (tokens != null)
                foreach (JToken token in tokens)
                {
                    string normalized = NormalizeFinishReason(
                        FinishTokenText(token, 0));
                    if (normalized == null) continue;
                    // Unknown label must not shadow a known
                    // verdict in a sibling field.
                    if (IsKnownFinishReason(normalized))
                        return normalized;
                    if (unknown == null) unknown = normalized;
                }
            return unknown;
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

        /// <summary>Clean EOF after a known terminal verdict (Anthropic
        /// stop_reason on message_delta, Ollama done_reason) whose final
        /// marker (message_stop / done:true) never arrived: the verdict
        /// is knowledge, so the reply -- including tool calls, which the
        /// no-terminal path above rightly rejects -- is complete as
        /// labelled, not truncated. Unknown/error verdicts stay strict.</summary>
        public static bool ShouldAcceptEofWithVerdict(string finishReason)
        {
            return finishReason == FinishStop ||
                   finishReason == FinishToolCalls ||
                   finishReason == FinishLength ||
                   finishReason == FinishContentFilter ||
                   finishReason == FinishPauseTurn;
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
            // Parameters ("text/html; charset=utf-8") are the
            // same login/captive-portal page; exact-match missed
            // the common real-world spelling entirely.
            // Backtick-quoted and space-padded quoted forms
            // ("`text/html`", "\" text/html \"") are the same
            // page; quote-trim alone left the padding behind.
            // BOM/ZWSP/NBSP-prefixed and space-slashed
            // ("text / html") forms are the same page.
            // Every unicode space flavour (en/em/figure/
            // punctuation/medium-math/ogham/line-separator)
            // is the same spacing; enumerating code points
            // missed a new one every gateway.
            var spaced = new StringBuilder();
            foreach (char c in (mediaType ?? ""))
            {
                // Zero-width/format characters inside the type
                // ("text<ZWJ>/html", soft-hyphen, word-joiner,
                // bidi marks/controls) are the same page;
                // enumerating code points missed a new one
                // every gateway, so strip the whole Unicode
                // Format (Cf) category. U+180E is no longer
                // Cf in current Unicode and stays explicit.
                if (c == '\u180E' ||
                    System.Globalization.CharUnicodeInfo
                        .GetUnicodeCategory(c) ==
                        System.Globalization.UnicodeCategory.Format ||
                    System.Globalization.CharUnicodeInfo
                        .GetUnicodeCategory(c) ==
                        System.Globalization.UnicodeCategory.Control ||
                    System.Globalization.CharUnicodeInfo
                        .GetUnicodeCategory(c) ==
                        System.Globalization.UnicodeCategory.PrivateUse ||
                    System.Globalization.CharUnicodeInfo
                        .GetUnicodeCategory(c) ==
                        System.Globalization.UnicodeCategory.NonSpacingMark ||
                    System.Globalization.CharUnicodeInfo
                        .GetUnicodeCategory(c) ==
                        System.Globalization.UnicodeCategory.EnclosingMark ||
                    System.Globalization.CharUnicodeInfo
                        .GetUnicodeCategory(c) ==
                        System.Globalization.UnicodeCategory.SpacingCombiningMark ||
                    System.Globalization.CharUnicodeInfo
                        .GetUnicodeCategory(c) ==
                        System.Globalization.UnicodeCategory.ModifierLetter ||
                    System.Globalization.CharUnicodeInfo
                        .GetUnicodeCategory(c) ==
                        System.Globalization.UnicodeCategory.ModifierSymbol ||
                    System.Globalization.CharUnicodeInfo
                        .GetUnicodeCategory(c) ==
                        System.Globalization.UnicodeCategory.CurrencySymbol ||
                    // MathSymbol obfuscation, but '+' is Sm
                    // too and xhtml+xml must keep it.
                    (c != '+' &&
                     System.Globalization.CharUnicodeInfo
                        .GetUnicodeCategory(c) ==
                        System.Globalization.UnicodeCategory.MathSymbol) ||
                    System.Globalization.CharUnicodeInfo
                        .GetUnicodeCategory(c) ==
                        System.Globalization.UnicodeCategory.OtherSymbol ||
                    System.Globalization.CharUnicodeInfo
                        .GetUnicodeCategory(c) ==
                        System.Globalization.UnicodeCategory.LetterNumber ||
                    System.Globalization.CharUnicodeInfo
                        .GetUnicodeCategory(c) ==
                        System.Globalization.UnicodeCategory.OtherNumber)
                    continue;
                spaced.Append(char.IsWhiteSpace(c) ? ' ' : c);
            }
            string value = spaced.ToString()
                .Trim(' ', '\t', '\r', '\n', '\uFEFF',
                    '\u200B', '\u00A0', '\u2060',
                    '\u200D', '\u00AD')
                .Trim('"', '\'', '`')
                .Trim(' ', '\t', '\uFEFF', '\u200B',
                    '\u00A0', '\u2060', '\u200D',
                    '\u00AD')
                .Replace("\t/\t", "/").Replace("\t/", "/")
                .Replace("/\t", "/")
                .Replace(" / ", "/").Replace(" /", "/")
                .Replace("/ ", "/");
            int semi = value.IndexOf(';');
            if (semi >= 0) value = value.Substring(0, semi)
                .Trim(' ', '\t', '\u00A0', '\u200B',
                    '\uFEFF', '\u2060', '\u200D',
                    '\u00AD')
                .Trim('"', '\'', '`')
                .Trim(' ', '\t', '\u00A0');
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
            // 425 Too Early explicitly means "retry later"; it was
            // provider_http_error and never retried.
            if (statusCode == 425) return "provider_unavailable";
            // 494 nginx request-header-too-large, 498
            // token expired/invalid and 499 client
            // closed request are deterministic: the
            // same request never heals on resend, so
            // no Retry-After earns one (never switch
            // model/provider either). 532 unassigned
            // and 598 network read timeout stay
            // retryable provider_unavailable below.
            if (statusCode == 494 || statusCode == 498 ||
                statusCode == 499)
                return "provider_http_error";
            // Deterministic 5xx never heal on resend: 501 not
            // implemented, 505 HTTP version, 506 variant negotiation,
            // 507 insufficient storage, 508 loop detected, 509
            // bandwidth limit exceeded, 510 not extended, 511
            // captive-portal auth, 525 SSL handshake failed,
            // 526 invalid origin SSL certificate and 530
            // origin DNS error (Cloudflare; 520-524 and 527
            // Railgun listener connection failure stay
            // transient origin failures). As
            // provider_unavailable
            // each earned two resends of the heavy request plus a
            // circuit cooldown; the exact error must surface instead
            // (the selected provider/model is never switched).
            if (statusCode == 501 || statusCode == 505 ||
                statusCode == 506 || statusCode == 507 ||
                statusCode == 508 || statusCode == 509 ||
                statusCode == 510 || statusCode == 511 ||
                statusCode == 525 || statusCode == 526 ||
                statusCode == 530)
                return "provider_http_error";
            // 512-519 unassigned and 520-524/527
            // Cloudflare transient origin failures (and
            // the rest of IANA-unassigned 512-599 with
            // no vendor meaning) stay here, Retry-After
            // honored
            // via provider_unavailable:
            // an unknown 5xx is treated as its x00
            // equivalent (RFC 9110), so it is retryable
            // provider_unavailable, never an invented
            // deterministic meaning.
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

        /// <summary>Per-class retry budget: transient (unavailable/
        /// network) 2, short-Retry-After 429 exactly 1, generic
        /// defensive 1, with a total ceiling of 3 retries. A shared
        /// counter let two transient failures eat the 429's earned
        /// refill retry (and a transient failure eat the generic one),
        /// contradicting the separate-budget policy.</summary>
        public static bool RetryBudgetAllows(int transientRetries,
            int rateLimitRetries, int genericRetries,
            bool isRateLimit, bool isGeneric)
        {
            if (transientRetries + rateLimitRetries + genericRetries >= 3)
                return false;
            if (isRateLimit) return rateLimitRetries < 1;
            if (isGeneric) return genericRetries < 1;
            return transientRetries < 2;
        }

        /// <summary>Milliseconds left on the round deadline after earned
        /// retry waits. Extensions accumulate: recomputing from the
        /// original budget each wait shrank the deadline by every
        /// earlier wait and could cancel the second retry mid-wait,
        /// misreporting it as a provider timeout. Still capped by the
        /// task bound, never below 1ms.</summary>
        public static double RoundDeadlineRemainingMs(double roundBudgetMs,
            double elapsedMs, double accumulatedExtensionMs,
            double taskRemainingMs)
        {
            // NaN/Infinity from a corrupt budget/clock must
            // never yield a NaN remaining (instant cancel) or
            // an unbounded wait: non-finite budget/extension/
            // elapsed count as 0, a non-finite task bound as
            // the round budget itself.
            // +Infinity is a legitimate unbounded bound (the
            // other cap still applies via Math.Min); NaN and
            // -Infinity are corrupt and count as 0.
            if (double.IsNaN(roundBudgetMs) ||
                double.IsNegativeInfinity(roundBudgetMs))
                roundBudgetMs = 0;
            if (double.IsNaN(elapsedMs) ||
                double.IsNegativeInfinity(elapsedMs)) elapsedMs = 0;
            if (double.IsNaN(accumulatedExtensionMs) ||
                double.IsNegativeInfinity(accumulatedExtensionMs))
                accumulatedExtensionMs = 0;
            if (double.IsNaN(taskRemainingMs) ||
                double.IsNegativeInfinity(taskRemainingMs))
                taskRemainingMs = roundBudgetMs +
                    accumulatedExtensionMs;
            // Negative elapsed/extension (clock skew, corrupt
            // wait accounting) must not stretch the remaining
            // past the budget itself.
            if (elapsedMs < 0) elapsedMs = 0;
            if (accumulatedExtensionMs < 0)
                accumulatedExtensionMs = 0;
            double remaining = Math.Min(
                roundBudgetMs + accumulatedExtensionMs - elapsedMs,
                taskRemainingMs);
            // +Infinity budget beside +Infinity elapsed is
            // NaN arithmetic, never a NaN remaining.
            if (double.IsNaN(remaining)) return 1;
            // Both bounds unbounded (or huge finite corrupt
            // values) overflowed CancelAfter's TimeSpan; the
            // task bound is 10 minutes, so cap there.
            return Math.Min(600000, Math.Max(1, remaining));
        }

        /// <summary>Exception types that can never heal on a resend
        /// (bad argument/URI, parse failure, unsupported shape): the
        /// generic defensive retry only re-sent the heavy request to
        /// fail identically. Transport types (HttpRequest/Socket/IO)
        /// are deliberately absent and keep their one retry.</summary>
        public static bool IsDeterministicExceptionType(string typeName)
        {
            if (string.IsNullOrEmpty(typeName)) return false;
            switch (typeName)
            {
                case "ArgumentException":
                case "ArgumentNullException":
                case "ArgumentOutOfRangeException":
                case "InvalidOperationException":
                case "NotSupportedException":
                case "NotImplementedException":
                case "FormatException":
                case "UriFormatException":
                case "InvalidCastException":
                case "OverflowException":
                case "KeyNotFoundException":
                case "IndexOutOfRangeException":
                case "NullReferenceException":
                case "JsonException":
                case "JsonReaderException":
                case "JsonSerializationException":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Whether a retry resend is blocked by the privacy mode
        /// in force NOW. Approval recorded under an earlier mode (e.g.
        /// CloudAllowed at round start) is not approval under
        /// AskBeforeSending: tightening during the retry wait must stop
        /// the resend unless the user approved under the current mode
        /// identity or for the session. LocalOnly always blocks cloud.</summary>
        public static bool RetryResendBlocked(string privacyModeNow,
            bool approvedUnderCurrentMode, bool sessionApproved)
        {
            if (string.Equals(privacyModeNow, "LocalOnly",
                    StringComparison.OrdinalIgnoreCase))
                return true;
            return string.Equals(privacyModeNow, "AskBeforeSending",
                       StringComparison.OrdinalIgnoreCase) &&
                   !approvedUnderCurrentMode && !sessionApproved;
        }

        /// <summary>True when a non-throwing provider reply is usable
        /// evidence of health: visible text, tool calls, or a refusal /
        /// pause verdict. A null/empty reply recorded as success cleared
        /// the circuit and failure streak, so repeated empty responses
        /// could never open the circuit.</summary>
        public static bool IsUsableReply(string text, int toolCallCount,
            string finishReason)
        {
            if (!string.IsNullOrWhiteSpace(text)) return true;
            if (toolCallCount > 0) return true;
            return finishReason == FinishContentFilter ||
                   finishReason == FinishPauseTurn;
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
                    return persian ? "اعتبار ارائه‌دهنده تمام شده؛ حساب را شارژ کنید."
                                   : "Provider credit is empty; top up the account.";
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
            // Huge fractional delta ("999...9.5"): shape-check
            // before parsing so overflow can never read as
            // absent; any integer part past 4 digits caps.
            int dotAt = text.IndexOf('.');
            if (dotAt > 4)
            {
                bool fracShape = dotAt < text.Length - 1;
                for (int i = 0; i < text.Length && fracShape; i++)
                    if (i != dotAt && (text[i] < '0' || text[i] > '9'))
                        fracShape = false;
                if (fracShape) return 3600;
            }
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
                    OMNIX.Core.Util.RegexGuard.Replace(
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

        /// <summary>Retry wait (Retry-After/backoff) starts now: the
        /// watchdog clocks must cover the wait plus the next attempt,
        /// or a 30s Retry-After after a slow first attempt crosses
        /// the 90s/75s bound mid-wait and the earned retry is killed
        /// as a timeout. SawVisible preserved like BeginAttempt.</summary>
        public void BeginRetryWait(int delayMs)
        {
            System.Threading.Interlocked.Exchange(ref _lastChunkTicks,
                DateTime.UtcNow.AddMilliseconds(
                    Math.Max(0, delayMs)).Ticks);
            System.Threading.Interlocked.Exchange(ref _sawChunk, 0);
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
    /// Merges streamed assistant-text chunks from either dialect:
    /// ordinary deltas append as-is, while cumulative gateways (every
    /// chunk resends the whole answer so far) contribute only their
    /// new suffix — appending those duplicated the answer once per
    /// chunk. Cumulative mode is established only by a chunk that
    /// extends the entire accumulated text (or an exact retransmit of
    /// a long accumulated text). A short exact repeat ("Hel" resent,
    /// or a legitimate "ha"+"ha") is ambiguous, so it is held for one
    /// chunk: a following chunk extending the single accumulated text
    /// proves a cumulative retransmit (held repeat dropped), while an
    /// ordinary delta or Flush() at stream end proves real content
    /// (held repeat emitted). Append returns the suffix to emit.
    /// </summary>
    public sealed class CumulativeDeltaMerger
    {
        private string _accumulated = "";
        private string _held = "";
        private bool _cumulative;

        public string Append(string delta)
        {
            if (string.IsNullOrEmpty(delta)) return "";
            if (_accumulated.Length == 0)
            {
                _accumulated = delta;
                return delta;
            }
            if (_cumulative)
            {
                string suffix = ProviderProtocol.CumulativeSuffix(
                    _accumulated, delta);
                if (suffix != null)
                {
                    _accumulated = delta;
                    return suffix;
                }
                // Retransmit of an earlier cumulative snapshot.
                if (_accumulated.StartsWith(delta, StringComparison.Ordinal))
                    return "";
                // Mid-text divergence: a cumulative chunk that repeats
                // a long prefix of the whole answer then diverges is a
                // revised resend, not a delta. Appending it duplicated
                // the shared prefix mid-answer; drop it and let the
                // next cumulative chunk deliver the true suffix.
                int common = 0;
                while (common < _accumulated.Length &&
                       common < delta.Length &&
                       _accumulated[common] == delta[common]) common++;
                if (common >= 8 && common * 2 >= _accumulated.Length)
                    return "";
                _accumulated += delta;
                return delta;
            }
            if (_held.Length > 0)
            {
                string doubled = _accumulated + _held;
                if (delta.Length >= doubled.Length &&
                    delta.StartsWith(doubled, StringComparison.Ordinal))
                {
                    // The held repeat was real content and the stream
                    // is cumulative from the doubled text onward.
                    string emit = _held + delta.Substring(doubled.Length);
                    _held = "";
                    _accumulated = delta;
                    _cumulative = true;
                    return emit;
                }
                if (delta.Length > _accumulated.Length &&
                    delta.StartsWith(_accumulated, StringComparison.Ordinal))
                {
                    // Cumulative gateway: the held repeat was a whole-
                    // text retransmit, not content.
                    string suffix = delta.Substring(_accumulated.Length);
                    _held = "";
                    _accumulated = delta;
                    _cumulative = true;
                    return suffix;
                }
                if (delta.Length > _accumulated.Length &&
                    delta.Length < _held.Length &&
                    _held.StartsWith(delta, StringComparison.Ordinal))
                {
                    // Retransmit of the held candidate (or an earlier
                    // snapshot of it): keep holding, emit nothing.
                    return "";
                }
                if (delta == _accumulated ||
                    (delta.Length >= 2 &&
                     delta.Length < _accumulated.Length &&
                     _accumulated.StartsWith(delta, StringComparison.Ordinal)))
                {
                    // Still ambiguous (another repeat, or an earlier
                    // snapshot retransmit): keep holding. A 1-char
                    // accumulated with a longer held candidate must not
                    // grow the candidate with the retransmitted char.
                    if (_accumulated.Length > 1 || _held == _accumulated)
                        _held += delta;
                    return "";
                }
                // Ordinary delta: held repeats were real content.
                string prefix = _held;
                _held = "";
                _accumulated += prefix;
                return prefix + Append(delta);
            }
            // A 1-char accumulated text cannot decide the dialect:
            // "a" then "abc" fits both cumulative and ordinary, and
            // deciding immediately either duplicated the prefix
            // (cumulative) or ate a char (ordinary "a","ab","c").
            // Hold the candidate; the next chunk decides (held branch
            // above), Flush settles a 2-chunk stream.
            if (_accumulated.Length == 1 &&
                delta.StartsWith(_accumulated, StringComparison.Ordinal))
            {
                _held = delta;
                return "";
            }
            bool extendsWhole = delta.Length > _accumulated.Length &&
                delta.StartsWith(_accumulated, StringComparison.Ordinal) &&
                _accumulated.Length >= 2;
            bool longRetransmit = delta == _accumulated &&
                _accumulated.Length >= 8;
            if (extendsWhole || longRetransmit)
            {
                _cumulative = true;
                string suffix = delta.Substring(_accumulated.Length);
                _accumulated = delta;
                return suffix;
            }
            if (delta == _accumulated && _accumulated.Length >= 2)
            {
                _held = delta;
                return "";
            }
            _accumulated += delta;
            return delta;
        }

        /// <summary>
        /// Stream end: a still-held ambiguous repeat was real content
        /// (no cumulative chunk ever proved otherwise), so emit it.
        /// </summary>
        public string Flush()
        {
            string held = _held;
            _held = "";
            // 2-chunk stream "a","ab": the pre-hold behaviour locked
            // cumulative here; keep it. Longer candidates and exact
            // repeats flush as real content.
            if (_accumulated.Length == 1 && held.Length == 2 &&
                held.StartsWith(_accumulated, StringComparison.Ordinal))
            {
                string suffix = held.Substring(1);
                _accumulated = held;
                return suffix;
            }
            _accumulated += held;
            return held;
        }
    }

    /// <summary>
    /// Dedupe for streamed tool calls without an id (Gemini/Ollama):
    /// cumulative gateways resend earlier calls in the NEXT chunk, so
    /// only the immediately previous chunk's calls (as a multiset) are
    /// duplicates. Deduping against every earlier chunk dropped a
    /// legitimate A,B,A sequence. Identical calls inside one chunk
    /// are parallel calls and are kept.
    /// </summary>
    public sealed class ToolCallChunkDeduper
    {
        private List<string> _previous = new List<string>();
        private List<string> _current = new List<string>();
        public void BeginChunk() { _current = new List<string>(); }
        public bool IsDuplicate(string name, string argumentsJson)
        {
            string key = (name ?? "") + "\n" + (argumentsJson ?? "");
            _current.Add(key);
            int at = _previous.IndexOf(key);
            if (at < 0) return false;
            _previous.RemoveAt(at);
            return true;
        }
        public void EndChunk() { _previous = _current; }
        public List<string> PreviousKeys
        {
            get { return new List<string>(_previous); }
        }
        public void ReplacePrevious(List<string> keys)
        {
            _previous = keys != null
                ? new List<string>(keys) : new List<string>();
        }
    }

    /// <summary>
    /// Learned output-cap parameter name, keyed by endpoint+model and
    /// process-wide: Custom builds a fresh client per send and
    /// Cloudflare per Configure, so an instance flag was forgotten and
    /// every request re-paid the rejection; an unkeyed flag poisoned
    /// the next model on the same client.
    /// </summary>
    public static class MaxTokensParamMemory
    {
        private static readonly Dictionary<string, bool> _capNameByEndpointModel =
            new Dictionary<string, bool>();
        private static string Key(string endpoint, string model)
        {
            // Scheme/host are case-insensitive, the path is not:
            // /TenantA and /tenanta on one gateway host are
            // different tenants, and lowercasing the whole URL
            // poisoned one with the other's learned flip.
            string ep = (endpoint ?? "").Trim().TrimEnd('/');
            Uri uri;
            if (Uri.TryCreate(ep, UriKind.Absolute, out uri) &&
                !string.IsNullOrEmpty(uri.Host))
            {
                // Query distinguishes tenants too (Azure
                // api-version deployments on one host/path), and
                // so does userinfo: dropping it made two
                // credential tenants on one host/path share the
                // learned flip. Both are hashed into the key,
                // never stored as plaintext secrets.
                string identity = (uri.UserInfo ?? "") + "\n" +
                                  (uri.Query ?? "");
                string suffix = "";
                if (identity.Trim('\n').Length > 0)
                {
                    using (var sha = System.Security.Cryptography
                               .SHA256.Create())
                    {
                        byte[] hash = sha.ComputeHash(
                            Encoding.UTF8.GetBytes(identity));
                        var hex = new StringBuilder("#");
                        foreach (byte b in hash)
                            hex.Append(b.ToString("x2"));
                        suffix = hex.ToString();
                    }
                }
                ep = uri.Scheme.ToLowerInvariant() + "://" +
                     uri.Host.ToLowerInvariant() +
                     (uri.IsDefaultPort ? "" : ":" + uri.Port) +
                     uri.AbsolutePath.TrimEnd('/') + suffix;
            }
            return ep + "\n" + (model ?? "").Trim();
        }
        public static bool UseCompletionTokens(string endpoint, string model)
        {
            lock (_capNameByEndpointModel)
            {
                bool value;
                return _capNameByEndpointModel.TryGetValue(Key(endpoint, model), out value)
                    && value;
            }
        }
        public static bool Flip(string endpoint, string model)
        {
            lock (_capNameByEndpointModel)
            {
                string key = Key(endpoint, model);
                bool next = !(_capNameByEndpointModel.ContainsKey(key) && _capNameByEndpointModel[key]);
                // Bounded: a catalog flood of model ids must not
                // grow this for the life of the process. Clearing
                // only costs one re-learned rejection per pair.
                if (_capNameByEndpointModel.Count >= 512 &&
                    !_capNameByEndpointModel.ContainsKey(key))
                    _capNameByEndpointModel.Clear();
                _capNameByEndpointModel[key] = next;
                return next;
            }
        }
        public static void Set(string endpoint, string model, bool value)
        {
            lock (_capNameByEndpointModel)
            {
                string key = Key(endpoint, model);
                if (_capNameByEndpointModel.Count >= 512 &&
                    !_capNameByEndpointModel.ContainsKey(key))
                    _capNameByEndpointModel.Clear();
                _capNameByEndpointModel[key] = value;
            }
        }
        public static void ForgetAll() { lock (_capNameByEndpointModel) _capNameByEndpointModel.Clear(); }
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

        private bool _sawPayload;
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

            // Gemini prompt block before any payload is a terminal
            // refusal (content_filter), not a stream error. After real
            // payload it stays an error (truncated answer).
            // {value}-wrapped / snake_case blockReason is
            // the same refusal; SafeString-only reading
            // treated the terminal block as a live chunk.
            string blockReason =
                ProviderProtocol.GeminiBlockReason(chunk);
            if (!string.IsNullOrWhiteSpace(blockReason) &&
                !string.Equals(blockReason.Trim(),
                    "BLOCK_REASON_UNSPECIFIED",
                    StringComparison.OrdinalIgnoreCase) &&
                !_sawPayload && !HasPayload(chunk))
            {
                if (FinishReason == null)
                    FinishReason = ProviderProtocol.FinishContentFilter;
                SawTerminal = true;
                return ProviderStreamEvent.Terminal;
            }
            if (IsErrorChunk(chunk))
            {
                // Cleanup error trailer AFTER a clean terminal marker:
                // the answer already finished; discarding it for a
                // post-terminal error loses a complete reply. A
                // finish_reason=error verdict stays an error.
                if (SawTerminal &&
                    FinishReason != ProviderProtocol.FinishError)
                {
                    // ...but an error trailer CARRYING payload is
                    // post-terminal data like any other: processing
                    // it spliced a second answer/tool call after
                    // the finished one.
                    bool trailerPayload;
                    try { trailerPayload = HasPayload(chunk); }
                    catch { trailerPayload = true; }
                    if (trailerPayload)
                    {
                        LastError =
                            "provider sent data after the stream had finished";
                        return ProviderStreamEvent.Malformed;
                    }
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
            if (!string.IsNullOrWhiteSpace(blockReason) &&
                !string.Equals(blockReason.Trim(),
                    "BLOCK_REASON_UNSPECIFIED",
                    StringComparison.OrdinalIgnoreCase))
            {
                if (!SawTerminal)
                    FinishReason = ProviderProtocol.FinishContentFilter;
                SawTerminal = true;
                return ProviderStreamEvent.Terminal;
            }
            string finishReason = ProviderProtocol.ExtractFinishReason(chunk);
            // First verdict wins: a metadata trailer after the terminal
            // chunk must not revise "length"/"content_filter" into
            // "stop" and mask a truncated/refused answer as complete.
            if (finishReason != null && FinishReason == null)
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
            try { if (HasPayload(chunk)) _sawPayload = true; }
            catch { _sawPayload = true; }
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
            if (string.Equals(ProviderProtocol.ScalarText(chunk["type"]), "error", StringComparison.OrdinalIgnoreCase))
                return true;
            // Top-level or choices[0] error, same definition as the
            // whole-body path: an empty {} / "" error beside real
            // content is not a failure, a choices-level error is.
            if (ProviderProtocol.HasEmbeddedError(chunk)) return true;
            // Gemini safety block with no candidate is a refusal, not text.
            string block =
                ProviderProtocol.GeminiBlockReason(chunk);
            // BLOCK_REASON_UNSPECIFIED beside a valid candidate is the
            // enum default, not a block (Observe/ExtractFinishReason
            // already read it that way; this check discarded the reply).
            return !string.IsNullOrWhiteSpace(block) &&
                !string.Equals(block.Trim(), "BLOCK_REASON_UNSPECIFIED",
                    StringComparison.OrdinalIgnoreCase);
        }

        private static bool HasPayload(JObject chunk)
        {
            return ProviderProtocol.ChunkHasPayload(chunk);
        }

        private static bool IsTerminalChunk(JObject chunk)
        {
            // {value}-wrapped type/done is the same marker;
            // SafeString/SafeBool-only reading left a
            // finished stream reading as truncated at EOF.
            // Quoted "true" done stays non-terminal (strict
            // typing pin); only the container unwraps.
            if (string.Equals(ProviderProtocol.ScalarText(chunk["type"]), "message_stop", StringComparison.OrdinalIgnoreCase))
                return true; // Anthropic
            // message_delta stop_reason IS a terminal verdict
            // (net0337/net1007, later than net0107): compatible
            // gateways close right after it without message_stop,
            // and payload after it splices a second answer. A
            // following message_stop carries no payload and stays
            // clean via the post-terminal trailer rule.
            if (ProviderProtocol.SafeBool(
                    ProviderProtocol.UnwrapValue(chunk["done"])) == true)
                return true; // Ollama NDJSON
            // Any finish verdict ExtractFinishReason reads
            // ({value}/object/array containers, delta/message
            // nesting, choice[1], wrapper roots, Anthropic
            // stop_reason, Ollama done_reason, Gemini
            // finishReason/block) is terminal here too:
            // the narrower SafeString list captured the
            // verdict yet never closed the stream, so a
            // clean EOF after it read as truncation and
            // post-verdict payload was not post-terminal.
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
