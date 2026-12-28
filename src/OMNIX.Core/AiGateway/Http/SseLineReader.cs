using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Security;

namespace OMNIX.Core.AiGateway.Http
{
    /// <summary>
    /// Shared HttpClient factory. Cloud/custom HTTPS uses normal Windows certificate validation;
    /// OMNIX never installs a validation bypass. TLS 1.0/1.1 are deliberately not enabled.
    /// Automatic redirects are disabled so Authorization headers and Office context cannot be
    /// silently redirected to a different origin/scheme by a provider or custom endpoint.
    /// Loopback/private-LAN endpoints bypass the system proxy: a corporate/
    /// filtering proxy cannot reach the user's Ollama/LM Studio/LAN box, and
    /// routing clear-text LAN HTTP (with its API key) through a proxy would
    /// leak it off-LAN. Public cloud endpoints keep the system proxy, which
    /// may be the only egress route on managed/filtered networks.
    /// </summary>
    public static class HttpClientFactory
    {
        private static readonly object Gate = new object();
        private static bool _tlsConfigured;

        public static void EnsureTls()
        {
            if (_tlsConfigured) return;
            lock (Gate)
            {
                if (_tlsConfigured) return;
                try
                {
                    // net48 on supported Windows reliably supports TLS 1.2.
                    // Strip legacy protocols (SSL3/TLS1.0/TLS1.1) and require
                    // TLS 1.2, but preserve anything newer the host/OS
                    // already enabled (TLS 1.3): assigning exactly Tls12
                    // silently downgraded every connection in the Office
                    // process, including other add-ins sharing it.
                    // Certificate validation remains the platform default.
                    const int legacy = 48 | 192 | 768; // Ssl3 | Tls | Tls11
                    int current = (int)ServicePointManager.SecurityProtocol;
                    ServicePointManager.SecurityProtocol =
                        (SecurityProtocolType)((current & ~legacy) |
                            (int)SecurityProtocolType.Tls12);
                }
                catch { }
                _tlsConfigured = true;
            }
        }

        /// <summary>
        /// True only for an absolute loopback endpoint (127.0.0.0/8, ::1 or
        /// localhost). Such traffic must never be sent through a system or
        /// corporate proxy: a proxy cannot reach the user's local model
        /// server, proxy auto-detection (WPAD) can stall the first request
        /// for seconds, and routing a supposedly local prompt through a
        /// proxy would break the local-only privacy promise.
        /// </summary>
        public static bool IsLoopbackEndpoint(string endpoint)
        {
            Uri uri;
            return !string.IsNullOrWhiteSpace(endpoint) &&
                   Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out uri) &&
                   (uri.IsLoopback ||
                    string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// True when an endpoint is loopback or private-LAN (RFC1918,
        /// CGNAT/Tailscale, ULA, *.local, intranet name) per EndpointPolicy:
        /// a system proxy generally cannot reach the user's own LAN model
        /// server, routing clear-text LAN HTTP through a proxy would leak it
        /// off-LAN, and proxy auto-detection only adds first-request stall.
        /// Public cloud endpoints keep the system proxy; unparseable
        /// endpoints keep it too.
        /// </summary>
        public static bool ShouldBypassProxy(string endpointUrl)
        {
            Uri uri;
            if (string.IsNullOrWhiteSpace(endpointUrl) ||
                !Uri.TryCreate(endpointUrl.Trim(), UriKind.Absolute, out uri) ||
                string.IsNullOrEmpty(uri.Host))
                return false;
            return EndpointPolicy.Classify(uri.Host) != EndpointClass.Public;
        }

        public static HttpClient Create(TimeSpan? timeout = null, string endpointUrl = null)
        {
            return CreateForEndpoint(endpointUrl, timeout);
        }

        /// <summary>
        /// Creates a client for a known endpoint. Loopback endpoints bypass
        /// any proxy explicitly; non-loopback endpoints keep the normal
        /// Windows/system proxy behaviour corporate users may require.
        /// </summary>
        public static HttpClient CreateForEndpoint(string endpoint, TimeSpan? timeout = null)
        {
            EnsureTls();
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                AllowAutoRedirect = false,
                // No cookie jar: a provider Set-Cookie must never be
                // replayed on the next catalog page / request (session
                // fixation), and OMNIX auth is header-only by design.
                UseCookies = false,
                UseProxy = !ShouldBypassProxy(endpoint)
            };
            var client = new HttpClient(handler, disposeHandler: true);
            // HttpClient.Timeout throws on zero/negative; clamp caller values
            // so a corrupt setting can never crash provider construction.
            // Above gateway round bound (180s): gateway watchdog owns
            // timeout diagnosis, HttpClient must not kill first.
            TimeSpan effective = timeout ?? TimeSpan.FromSeconds(240);
            if (effective <= TimeSpan.Zero) effective = TimeSpan.FromSeconds(240);
            if (effective > TimeSpan.FromMinutes(10)) effective = TimeSpan.FromMinutes(10);
            client.Timeout = effective;
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            return client;
        }
    }

    /// <summary>
    /// Reads SSE/NDJSON incrementally with a cancellation-aware socket read and a stateful UTF-8
    /// decoder. The stateful decoder prevents non-ASCII text from being corrupted when one UTF-8
    /// code point is split across network chunks. Accumulator limits prevent a malformed endpoint
    /// from growing an unbounded no-newline buffer inside an Office process.
    /// </summary>
    public static class SseLineReader
    {
        private const int BufferBytes = 8192;
        private const int MaxPendingChars = 4 * 1024 * 1024;
        // Error bodies: stream-scan up to 8 MB, retain head 24K +
        // keyword windows 48K + true tail 24K (under the 128K
        // detection window, so nothing retained is cut again).
        // Head+tail of only the first 1 MB lost the routing
        // signature whenever a gateway echoed a huge request and
        // put its error message in the middle or past 1 MB.
        private const int MaxErrorScanBytes = 8 * 1024 * 1024;
        private const int MaxErrorKeepBytes = 24 * 1024;
        // Two tiers inside the 48K window budget: strong windows (a stem tied
        // to a rejection/retry/guardrail phrase) get 36K, bare
        // harmless stem mentions only 12K, each as a small context
        // slice. Retaining prev+chunk+next (~24K) per mention let
        // two harmless "tool" mentions in an echoed request exhaust
        // the whole budget before the real signature appeared.
        private const int MaxStrongWindowChars = 36 * 1024;
        private const int MaxWeakWindowChars = 12 * 1024;

        public static IEnumerable<string> ReadDataLines(Stream stream, CancellationToken ct,
            Action onHeartbeat = null)
        {
            if (stream == null) yield break;
            // SSE spec: consecutive data: lines in one event are joined
            // with LF (pretty-printed JSON from compatible gateways
            // arrives that way); a blank line dispatches the event.
            // Providers that omit the blank separator must not merge
            // distinct chunks, so a buffer that already parses as one
            // complete JSON object (or [DONE]) dispatches immediately.
            StringBuilder pending = null;
            var balance = new JsonBalance();
            bool pendingRaw = false;
            // Raw JSON-array stream (Gemini streamGenerateContent
            // without alt=sse, e.g. a proxy stripped it): a top-level
            // array of chunk objects, compact or pretty-printed,
            // raw or inside data:. Unwrap each object as it closes.
            JsonArrayScanner array = null;
            bool justDispatched = false;
            // SSE event name for the pending event. Discarding it made
            // "event: error" frames whose data carries no error/type
            // key ({"message":...} or plain text) read as payload-less
            // chunks, so truncated text passed as complete.
            string pendingEvent = null;
            foreach (string line in ReadLines(stream, ct, onHeartbeat))
            {
                string data;
                bool isDataField = TryParseDataField(line, out data);
                string trimmedLine = line.Trim();

                if (array != null)
                {
                    // SSE comment/event/id/retry lines interleaved
                    // between pretty-array elements are framing,
                    // not array content: feeding them to the
                    // scanner malformed the whole reply.
                    if (!isDataField &&
                        (trimmedLine.StartsWith(":",
                             StringComparison.Ordinal) ||
                         IsEventField(line) || IsKnownField(line)))
                    {
                        string ev;
                        if (TryParseEventField(line, out ev))
                            pendingEvent = ev;
                        if (onHeartbeat != null) onHeartbeat();
                        continue;
                    }
                    var outputs = array.Feed(
                        (isDataField ? data : line) + "\n");
                    if (outputs.Count == 0 && onHeartbeat != null)
                        onHeartbeat();
                    foreach (string output in outputs)
                        yield return WrapEventError(output, pendingEvent);
                    if (!array.Active) { array = null; pendingEvent = null; }
                    continue;
                }

                // Mislabeled content type: a raw JSON body (single or
                // pretty-printed) or NDJSON arriving on the SSE path
                // has no data: prefix. Treat a leading-'{' line (and
                // its raw continuation lines while incomplete) as
                // data instead of silently discarding the answer.
                if (!isDataField &&
                    trimmedLine.Length > 0 &&
                    !trimmedLine.StartsWith(":", StringComparison.Ordinal) &&
                    !IsEventField(line) &&
                    !IsKnownField(line) &&
                    (trimmedLine.StartsWith("{", StringComparison.Ordinal) ||
                     trimmedLine.StartsWith("[", StringComparison.Ordinal) ||
                     pendingRaw))
                {
                    data = trimmedLine;
                    if (pending == null) pendingRaw = true;
                }
                if (data != null)
                {
                    if (data.Length > 0) justDispatched = false;
                    // Empty data: with nothing pending is a keepalive,
                    // not an event; inside a multi-line event it is a
                    // blank payload line (LF), not a dispatch.
                    if (data.Length == 0)
                    {
                        if (pending != null && pending.Length > 0)
                            pending.Append('\n');
                        else if (onHeartbeat != null)
                            onHeartbeat();
                        continue;
                    }
                    // Exact keepalive tokens are provider life, not a
                    // malformed chunk.
                    if (pending == null &&
                        !IsErrorEvent(pendingEvent) &&
                        (string.Equals(data, "ping",
                             StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(data, "keepalive",
                             StringComparison.OrdinalIgnoreCase)))
                    {
                        if (onHeartbeat != null) onHeartbeat();
                        continue;
                    }
                    if (pending == null &&
                        data.StartsWith("[", StringComparison.Ordinal) &&
                        data != "[DONE]")
                    {
                        array = new JsonArrayScanner();
                        var outputs = array.Feed(data + "\n");
                        if (outputs.Count == 0 && onHeartbeat != null)
                            onHeartbeat();
                        foreach (string output in outputs)
                            yield return WrapEventError(output, pendingEvent);
                        if (!array.Active) { array = null; pendingEvent = null; }
                        pendingRaw = false;
                        continue;
                    }
                    if (pending == null) pending = new StringBuilder();
                    else { pending.Append('\n'); balance.Append("\n"); }
                    pending.Append(data);
                    balance.Append(data);
                    if (pending.Length > MaxPendingChars)
                        throw new InvalidDataException("Provider stream contains an over-sized SSE event.");
                    // Only copy+parse when the buffer could close:
                    // re-parsing a growing multi-line event on every
                    // data: line is quadratic in event size.
                    bool dispatched = false;
                    if (CouldBeComplete(pending) && balance.IsComplete)
                    {
                        string buffered = pending.ToString();
                        string bufferedTrimmed = buffered.Trim();
                        // Balanced-but-malformed JSON dispatches now:
                        // keeping it pending merged the NEXT chunk
                        // into one malformed event and poisoned the
                        // rest of the stream.
                        bool balancedJson =
                            (bufferedTrimmed.StartsWith("{", StringComparison.Ordinal) &&
                             bufferedTrimmed.EndsWith("}", StringComparison.Ordinal)) ||
                            (bufferedTrimmed.StartsWith("[", StringComparison.Ordinal) &&
                             bufferedTrimmed.EndsWith("]", StringComparison.Ordinal));
                        if (balancedJson || IsCompleteData(buffered))
                        {
                            pending = null;
                            balance = new JsonBalance();
                            pendingRaw = false;
                            dispatched = true;
                            justDispatched = true;
                            string eventType = pendingEvent;
                            pendingEvent = null;
                            if (buffered.Trim().Length > 0)
                                yield return WrapEventError(
                                    buffered.Trim(), eventType);
                        }
                    }
                    // An incomplete multi-line event dripping in is
                    // provider life: without a heartbeat a slow huge
                    // tool-call chunk looks stalled to the watchdog.
                    if (!dispatched && onHeartbeat != null)
                        onHeartbeat();
                }
                else if (trimmedLine.Length == 0 || IsEventField(line))
                {
                    // Blank/whitespace lines dispatch a pending event;
                    // with nothing pending they are keepalives (and a
                    // bare "event: ping" frame likewise). Heartbeat
                    // either way when nothing dispatched, or the
                    // stall watchdog / post-terminal grace never sees
                    // a blank-line keepalive gateway as alive/done.
                    bool dispatched = false;
                    string eventValue;
                    bool isEventLine = TryParseEventField(line, out eventValue);
                    // Field order inside one event is not guaranteed:
                    // an event: line between data: lines of a
                    // multi-line event labels THAT event. Dispatching
                    // here emitted the incomplete fragment and lost
                    // the label (event: error read as a chunk). A
                    // complete pending buffer already dispatched on
                    // its data line, so pending here is incomplete.
                    if (isEventLine && pending != null)
                    {
                        pendingEvent = eventValue;
                        justDispatched = false;
                        if (onHeartbeat != null) onHeartbeat();
                        continue;
                    }
                    if (pending != null)
                    {
                        string buffered = pending.ToString();
                        pending = null;
                        balance = new JsonBalance();
                        pendingRaw = false;
                        if (buffered.Trim().Length > 0)
                        {
                            dispatched = true;
                            string eventType = pendingEvent;
                            pendingEvent = null;
                            yield return WrapEventError(
                                buffered.Trim(), eventType);
                        }
                    }
                    if (isEventLine)
                    {
                        pendingEvent = eventValue;
                    }
                    else
                    {
                        // Bare "event: error" + blank: the provider
                        // signalled failure with no data at all.
                        if (!dispatched && !justDispatched &&
                            IsErrorEvent(pendingEvent))
                        {
                            dispatched = true;
                            yield return WrapEventError("", pendingEvent);
                        }
                        pendingEvent = null;
                    }
                    // Blank lines are provider life even when
                    // they separate a just-dispatched event
                    // (net0237: only the dispatch blanks beat;
                    // garbage lines never do).
                    if (!dispatched && onHeartbeat != null)
                        onHeartbeat();
                    justDispatched = false;
                }
                // Comments (": keepalive", leading space tolerated),
                // id:/retry: and unknown fields ("ping", "x-keepalive:")
                // neither dispatch nor disturb a pending event. They
                // ARE provider life, though: surface them as
                // heartbeats or the stall watchdog kills a gateway
                // that keepalives through long reasoning prefill.
                else if (onHeartbeat != null && IsKeepaliveField(line))
                    onHeartbeat();
            }
            if (array != null)
            {
                // Flush outputs carry the pending event label
                // too: an unclosed array under "event: error"
                // yielded its fragment unwrapped at EOF.
                foreach (string output in array.Flush())
                    yield return WrapEventError(output, pendingEvent);
            }
            else if (pending != null &&
                     pending.ToString().Trim().Length > 0)
                yield return WrapEventError(
                    pending.ToString().Trim(), pendingEvent);
            else if (IsErrorEvent(pendingEvent))
                // Bare "event: error" at EOF (no blank separator,
                // e.g. right after a dispatched [DONE]): the
                // failure verdict must not vanish with the
                // stream, or truncated text passes complete.
                yield return WrapEventError("", pendingEvent);
        }

        /// <summary>Incremental unwrapper for a top-level JSON array
        /// of chunk objects. Yields each object as its closing brace
        /// arrives (string/escape aware, bounded). A non-object array
        /// is yielded whole so the tracker still calls it malformed
        /// instead of the reader silently dropping it.</summary>
        private sealed class JsonArrayScanner
        {
            private readonly StringBuilder _object = new StringBuilder();
            private readonly StringBuilder _raw = new StringBuilder();
            private int _depth;
            private bool _inString;
            private bool _escaped;
            private bool _nonObject;
            private bool _sawObject;
            private bool _started;
            private int _nestedArrays;
            private bool _badElement;
            private bool _suppressObject;
            // Top-level comma grammar: 0 = expect element/end,
            // 1 = expect comma/end, 2 = expect element (after a
            // comma). Ignoring commas accepted missing/extra/
            // leading/trailing commas as a clean chunk array.
            private int _commaState;
            private bool _inScalar;
            private int _stringNested;

            public bool Active { get; private set; }

            public JsonArrayScanner() { Active = true; }

            public List<string> Feed(string text)
            {
                var outputs = new List<string>();
                for (int index = 0; index < text.Length; index++)
                {
                    char c = text[index];
                    if (!Active) break;
                    // _raw exists only to yield a NON-object array
                    // whole. Retaining it after object elements
                    // started accumulated the entire stream and
                    // threw at the 4M pending cap however small each
                    // chunk was, discarding a long legit answer.
                    if (!_sawObject)
                    {
                        _raw.Append(c);
                        if (_raw.Length > MaxPendingChars)
                            throw new InvalidDataException(
                                "Provider stream contains an over-sized SSE event.");
                    }
                    if (_depth > 0)
                    {
                        _object.Append(c);
                        if (_object.Length > MaxPendingChars)
                            throw new InvalidDataException(
                                "Provider stream contains an over-sized SSE event.");
                        if (_escaped) _escaped = false;
                        else if (_inString && c == '\\') _escaped = true;
                        else if (c == '"') _inString = !_inString;
                        else if (!_inString && c == '{') _depth++;
                        else if (!_inString && c == '}')
                        {
                            _depth--;
                            if (_depth == 0)
                            {
                                if (!_suppressObject)
                                    outputs.Add(_object.ToString());
                                _suppressObject = false;
                                _object.Length = 0;
                                if (_nestedArrays == 0)
                                { _commaState = 1; _inScalar = false; }
                            }
                        }
                        continue;
                    }
                    // A string element at array level: a ']' inside
                    // it is content, not the array close (the old
                    // scan closed early and dropped the rest).
                    if (_inString)
                    {
                        if (_escaped) _escaped = false;
                        else if (c == '\\') _escaped = true;
                        else if (c == '"')
                        {
                            _inString = false;
                            if (_stringNested == 0)
                            { _commaState = 1; _inScalar = false; }
                        }
                        continue;
                    }
                    if (c == '"')
                    {
                        _nonObject = true;
                        if (_sawObject) _badElement = true;
                        if (_nestedArrays == 0 && _commaState == 1)
                            _badElement = true; // missing comma
                        _stringNested = _nestedArrays;
                        _inString = true;
                        _escaped = false;
                    }
                    else if (c == '{')
                    {
                        if (_nestedArrays == 0 && _commaState == 1)
                            _badElement = true; // missing comma
                        // An object after a non-object element (or
                        // inside a nested array) is not a clean
                        // chunk array: mark it so a malformed
                        // marker follows instead of silently
                        // dropping the other element.
                        if (_nonObject || _nestedArrays > 0)
                            _badElement = true;
                        _suppressObject = _nestedArrays > 0;
                        _sawObject = true;
                        _raw.Length = 0;
                        _depth = 1;
                        _inString = false;
                        _escaped = false;
                        _object.Append(c);
                    }
                    else if (c == '[')
                    {
                        if (!_started) _started = true;
                        else
                        {
                            if (_nestedArrays == 0 &&
                                _commaState == 1)
                                _badElement = true; // missing comma
                            _nonObject = true;
                            _nestedArrays++;
                            if (_sawObject) _badElement = true;
                        }
                    }
                    else if (c == ']')
                    {
                        if (_nestedArrays > 0)
                        {
                            _nestedArrays--;
                            if (_nestedArrays == 0)
                            { _commaState = 1; _inScalar = false; }
                            continue;
                        }
                        if (_commaState == 2)
                            _badElement = true; // trailing comma
                        Active = false;
                        // Malformed grammar gets the [] marker
                        // whatever the element type: a pure
                        // scalar array ([1 2]) yielded raw text
                        // while a mixed one yielded the marker.
                        if (_badElement)
                            outputs.Add("[]");
                        else if (_nonObject && !_sawObject &&
                            _raw.ToString().Trim().Length > 0)
                            outputs.Add(_raw.ToString().Trim());
                        // Same-line trailing data after the array
                        // (e.g. "[{...}] [DONE]") is a real next
                        // frame or garbage the tracker must judge,
                        // never silently dropped bytes.
                        string rest = text.Substring(index + 1).Trim();
                        if (rest.Length > 0) outputs.Add(rest);
                        break;
                    }
                    else if (c == ',')
                    {
                        if (_nestedArrays == 0)
                        {
                            // Leading/double comma: no element
                            // precedes it at top level.
                            if (_commaState != 1)
                                _badElement = true;
                            _commaState = 2;
                            _inScalar = false;
                        }
                    }
                    else if (!char.IsWhiteSpace(c))
                    {
                        _nonObject = true;
                        if (_sawObject) _badElement = true;
                        if (_nestedArrays == 0)
                        {
                            if (_commaState == 1 && !_inScalar)
                                _badElement = true; // missing comma
                            _commaState = 1;
                            _inScalar = true;
                        }
                    }
                    else _inScalar = false;
                }
                return outputs;
            }

            public List<string> Flush()
            {
                var outputs = new List<string>();
                Active = false;
                if (_commaState == 2) _badElement = true;
                if (_badElement && !_sawObject)
                    outputs.Add("[]");
                else if (_nonObject && !_sawObject &&
                    _raw.ToString().Trim().Length > 0)
                    outputs.Add(_raw.ToString().Trim());
                else
                {
                    if (_object.Length > 0)
                        outputs.Add(_object.ToString());
                    // Trailing non-object element at EOF (array
                    // never closed) must not vanish either.
                    if (_badElement) outputs.Add("[]");
                }
                return outputs;
            }
        }

        // Field parsing tolerant of gateway spacing ("data:...",
        // "data: ...", "data : ...", leading spaces). Value trimmed:
        // payloads are JSON or [DONE], never significant-whitespace.
        // Trim() does not remove U+FEFF: a proxy prefix of
        // whitespace+BOM (" \uFEFFdata: ...") made the field name
        // "\uFEFFdata" and silently swallowed the first chunk.
        private static string TrimField(string value)
        {
            return value == null ? null
                : value.Trim(' ', '\t', '\r', '\n', '\uFEFF');
        }

        private static bool TryParseDataField(string line, out string data)
        {
            data = null;
            if (line == null) return false;
            int colon = line.IndexOf(':');
            if (colon < 0) return false;
            if (!string.Equals(TrimField(line.Substring(0, colon)), "data",
                    StringComparison.OrdinalIgnoreCase))
                return false;
            data = TrimField(line.Substring(colon + 1));
            return true;
        }

        // Same spacing tolerance as data: ("event : message", leading
        // spaces); a strict prefix check merged the next event into a
        // pending incomplete one on such gateways.
        private static bool IsKeepaliveField(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return false;
            string s = line.Trim();
            if (s.StartsWith(":", StringComparison.Ordinal)) return true;
            // Field-shaped keepalives (ping, ping: 1, x-keepalive: 1)
            // are provider life; HTML/proxy garbage (<html>...) is
            // not and must not reset the watchdog.
            int i = 0;
            if (!char.IsLetter(s[0])) return false;
            while (i < s.Length &&
                   (char.IsLetterOrDigit(s[i]) || s[i] == '-' || s[i] == '_'))
                i++;
            if (i < s.Length && s[i] == ':') return true;
            // Bare word: only known keepalive names are provider
            // life; arbitrary garbage words ("not-a-field") must
            // not reset the stall watchdog.
            string bare = s.Substring(0, i);
            return i == s.Length &&
                (string.Equals(bare, "ping", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(bare, "keepalive", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(bare, "heartbeat", StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsEventField(string line)
        {
            string value;
            return TryParseEventField(line, out value);
        }

        private static bool TryParseEventField(string line, out string value)
        {
            value = null;
            if (line == null) return false;
            int colon = line.IndexOf(':');
            if (colon < 0 || !string.Equals(
                    line.Substring(0, colon).Trim(), "event",
                    StringComparison.OrdinalIgnoreCase))
                return false;
            value = line.Substring(colon + 1).Trim();
            return true;
        }

        private static bool IsErrorEvent(string eventType)
        {
            // Gateways label failure frames exception/failure/
            // failed as well as error; reading only "error" let
            // their data pass as a payload-less chunk and
            // truncated text as a complete answer.
            // Separator spellings ("fatal-error",
            // "stream-failure") are the same label.
            string canonical = (eventType ?? "").Trim()
                .ToLowerInvariant().Replace('-', '_')
                .Replace(' ', '_').Replace('.', '_');
            switch (canonical)
            {
                case "error":
                case "exception":
                case "failure":
                case "failed":
                case "fatal":
                case "fatal_error":
                case "stream_error":
                case "stream_failure":
                case "provider_error":
                case "provider_failure":
                case "request_failed":
                case "generation_error":
                case "error_occurred":
                    return true;
                default:
                    return false;
            }
        }

        // An "event: error" frame is a provider failure whatever its
        // data shape: wrap payloads that carry no error/type marker
        // of their own so the tracker classifies them as Error (with
        // any embedded code preserved) instead of a chunk.
        private static string WrapEventError(string data, string eventType)
        {
            if (!IsErrorEvent(eventType)) return data;
            string trimmed = (data ?? "").Trim();
            if (trimmed.StartsWith("{", StringComparison.Ordinal))
            {
                try
                {
                    var parsed = ProviderProtocol.ParseObjectBounded(trimmed);
                    if (ProviderProtocol.HasEmbeddedError(parsed) ||
                        string.Equals(ProviderProtocol.SafeString(parsed["type"]),
                            "error", StringComparison.OrdinalIgnoreCase))
                        return trimmed;
                    return new JObject { { "error", parsed } }
                        .ToString(Formatting.None);
                }
                catch { }
            }
            return new JObject
            {
                { "error", new JObject
                    { { "message", trimmed.Length > 0 ? trimmed
                        : "provider streaming error" } } }
            }.ToString(Formatting.None);
        }

        // id:/retry: are SSE fields, never raw-JSON continuations.
        private static bool IsKnownField(string line)
        {
            if (line == null) return false;
            int colon = line.IndexOf(':');
            if (colon < 0) return false;
            string field = line.Substring(0, colon).Trim();
            return string.Equals(field, "id", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(field, "retry", StringComparison.OrdinalIgnoreCase);
        }

        // A JSON-object buffer can only be complete when its last
        // non-whitespace char is '}'; plain-text/[DONE] buffers
        // dispatch per line as before.
        private static bool CouldBeComplete(StringBuilder pending)
        {
            int start = 0;
            while (start < pending.Length && char.IsWhiteSpace(pending[start]))
                start++;
            if (start >= pending.Length) return false;
            if (pending[start] != '{') return true;
            int end = pending.Length - 1;
            while (end > start && char.IsWhiteSpace(pending[end])) end--;
            return pending[end] == '}';
        }

        // Incremental JSON-object completeness for multi-line SSE
        // events: brace/bracket depth outside strings, updated per
        // appended segment (linear total). The old check dispatched
        // any buffer over 256K as "complete", so a pretty-printed
        // chunk larger than that was flushed half-written and the
        // tracker rejected the whole reply as malformed; re-parsing
        // the growing buffer per line was quadratic. Plain-text /
        // [DONE] data (not starting with '{') dispatches per line,
        // exactly as before multi-line support.
        private sealed class JsonBalance
        {
            private int _depth;
            private bool _inString;
            private bool _escaped;
            private bool _started;
            private bool _plainText;

            public void Append(string segment)
            {
                if (string.IsNullOrEmpty(segment)) return;
                if (!_started && !_plainText)
                {
                    string trimmed = segment.TrimStart();
                    if (trimmed.Length == 0) return;
                    if (trimmed[0] != '{' && trimmed[0] != '[') { _plainText = true; return; }
                    _started = true;
                }
                if (_plainText) return;
                foreach (char c in segment)
                {
                    if (_inString)
                    {
                        if (_escaped) _escaped = false;
                        else if (c == '\\') _escaped = true;
                        else if (c == '"') _inString = false;
                        continue;
                    }
                    if (c == '"') _inString = true;
                    else if (c == '{' || c == '[') _depth++;
                    else if (c == '}' || c == ']') _depth--;
                }
            }

            public bool IsComplete
            {
                get
                {
                    if (_plainText) return true;
                    // depth<0: unbalanced closer — dispatch now so the
                    // tracker reports malformed instead of accumulating
                    // to the pending cap.
                    return _started && !_inString && _depth <= 0;
                }
            }
        }

        private static bool IsCompleteData(string data)
        {
            string trimmed = data.Trim();
            // Case-insensitive like the tracker: a lowercase [done]
            // otherwise fell into the JSON-array branch, never parsed,
            // and merged with the next chunk into one malformed event.
            if (string.Equals(trimmed, "[DONE]",
                    StringComparison.OrdinalIgnoreCase)) return true;
            // A huge buffer is NOT complete by size: a pretty-printed
            // event whose first data: line alone crosses 256K (or
            // whose cumulative multi-line size does) while still
            // incomplete must keep accumulating up to
            // MaxPendingChars, not dispatch a fragment the tracker
            // then fails as malformed. Re-parse only once the buffer
            // could close (ends with '}'), avoiding quadratic
            // re-parsing of a growing buffer.
            if (trimmed.Length > 256 * 1024 &&
                trimmed.StartsWith("{", StringComparison.Ordinal) &&
                !trimmed.EndsWith("}", StringComparison.Ordinal))
                return false;
            // A JSON array chunk split over data lines accumulates
            // like an object via JsonBalance.
            if (trimmed.StartsWith("[", StringComparison.Ordinal))
            {
                var balance = new JsonBalance();
                balance.Append(trimmed);
                return balance.IsComplete;
            }
            // Only an incomplete JSON object accumulates: plain-text
            // data lines and complete chunks dispatch per line, exactly
            // as before multi-line support.
            if (!trimmed.StartsWith("{", StringComparison.Ordinal)) return true;
            try
            {
                ProviderProtocol.ParseObjectBounded(trimmed);
                return true;
            }
            catch { return false; }
        }

        // True when the text is one closed JSON object: braces and
        // brackets balance outside strings and the outer object
        // closes exactly at the end (trailing junk after the close
        // is not one object). Unterminated string = incomplete.
        private static bool IsBalancedJsonObject(string text)
        {
            // Cheap pre-check so a growing multi-line buffer does
            // not rescan in full after every appended line.
            if (text.Length == 0 || text[text.Length - 1] != '}')
                return false;
            int depth = 0;
            bool inString = false, escaped = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inString)
                {
                    if (escaped) escaped = false;
                    else if (c == '\\') escaped = true;
                    else if (c == '"') inString = false;
                    continue;
                }
                if (c == '"') inString = true;
                else if (c == '{' || c == '[') depth++;
                else if (c == '}' || c == ']')
                {
                    depth--;
                    if (depth < 0) return false;
                    if (depth == 0)
                        return text.Substring(i + 1).Trim().Length == 0;
                }
            }
            return false;
        }

        /// <summary>Reads NDJSON lines (one JSON object per line — Ollama style).
        /// Blank keepalive lines surface as heartbeats: discarding them
        /// silently made a live-but-quiet stream look stalled.</summary>
        public static IEnumerable<string> ReadNdjsonLines(Stream stream,
            CancellationToken ct, Action onHeartbeat = null)
        {
            if (stream == null) yield break;
            foreach (string line in ReadLines(stream, ct, onHeartbeat, true))
            {
                string trimmed = line.Trim();
                if (trimmed.Length > 0) yield return trimmed;
                else if (onHeartbeat != null && line.Length == 0)
                    onHeartbeat();
            }
        }

        // Whole-stream ceiling (data + keepalive comments): the assistant
        // text cap is 2M chars and tool arguments are capped far below
        // this, so anything larger is a malformed/hostile endpoint.
        private const int MaxTotalChars = 24 * 1024 * 1024;

        // onHeartbeat fires when bytes arrive but complete no line:
        // a provider dripping one huge line slowly is alive, and
        // without this the stall watchdog killed it mid-line.
        private static IEnumerable<string> ReadLines(Stream stream,
            CancellationToken ct, Action onHeartbeat = null,
            bool ndjson = false)
        {
            var bytes = new byte[BufferBytes];
            var chars = new char[Encoding.UTF8.GetMaxCharCount(BufferBytes)];
            // Strict UTF-8: invalid/truncated sequences are a provider
            // protocol error, never silently replaced with U+FFFD inside
            // otherwise-valid JSON text.
            Decoder decoder = new UTF8Encoding(false, true).GetDecoder();
            var pending = new StringBuilder();
            int start = 0;         // pending[0..start) already yielded
            int scanFrom = 0;      // pending[start..scanFrom) contains no terminator
            bool skipLf = false;   // previous line ended CR: swallow one LF (CRLF)
            long totalChars = 0;
            bool firstChar = true;
            // Some net48 network streams ignore the ReadAsync token
            // until bytes arrive; disposing the stream on cancel is
            // what actually releases a Stop/watchdog-abandoned read
            // instead of pinning the thread to the HttpClient timeout.
            using (ct.Register(() =>
            {
                try { stream.Dispose(); } catch { }
            }))
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int read;
                try
                {
                    read = stream.ReadAsync(bytes, 0, bytes.Length, ct).GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException ||
                                           ex is ObjectDisposedException)
                {
                    // Our own cancel-dispose above surfaces as IO/disposed,
                    // not cancellation: report the cancel the caller asked
                    // for, never a provider transport failure.
                    if (ct.IsCancellationRequested)
                        throw new OperationCanceledException(ct);
                    throw;
                }

                if (read <= 0) break;

                bool chunkHasNonWhitespace = false;
                int byteIndex = 0;
                while (byteIndex < read)
                {
                    int bytesUsed, charsUsed;
                    bool completed;
                    try
                    {
                        decoder.Convert(bytes, byteIndex, read - byteIndex, chars, 0, chars.Length, false,
                            out bytesUsed, out charsUsed, out completed);
                    }
                    catch (DecoderFallbackException)
                    {
                        // Callers classify InvalidDataException as a
                        // malformed provider response; a raw decoder
                        // exception fell into the generic transport bucket.
                        throw new InvalidDataException(
                            "Provider stream is not valid UTF-8.");
                    }
                    byteIndex += bytesUsed;
                    int offset = 0;
                    // A BOM before the first "data:" would otherwise
                    // swallow the first chunk of the answer.
                    if (firstChar && charsUsed > 0)
                    {
                        if (chars[0] == '\uFEFF') offset = 1;
                        firstChar = false;
                    }
                    if (!chunkHasNonWhitespace)
                        for (int ci = offset; ci < charsUsed; ci++)
                            if (!char.IsWhiteSpace(chars[ci]))
                            { chunkHasNonWhitespace = true; break; }
                    if (charsUsed > offset) pending.Append(chars, offset, charsUsed - offset);
                    totalChars += charsUsed;
                    if (pending.Length - start > MaxPendingChars)
                        throw new InvalidDataException("Provider stream contains an over-sized line/no-newline payload.");
                    if (totalChars > MaxTotalChars)
                        throw new InvalidDataException("Provider stream exceeded the OMNIX safety limit.");
                }

                // Byte-level liveness before line extraction: bytes
                // that complete a protocol line in this same read
                // are still provider life. Whitespace-only and
                // garbage/HTML chunks never count.
                if (onHeartbeat != null && chunkHasNonWhitespace &&
                    PartialLineLooksLikeProtocol(pending, start, ndjson))
                    onHeartbeat();
                // Extract complete lines scanning only newly arrived text.
                // Consumed text is dropped by advancing `start`, never by
                // Remove(0, n): shifting the pending tail after every socket
                // read is O(n^2) memmove for a slow-drip endpoint that mixes
                // short complete lines with one long growing line.
                // SSE lines end CRLF, LF or CR alone; a CR-only stream
                // previously accumulated until the pending cap and then
                // failed as over-sized instead of streaming.
                for (int i = scanFrom; i < pending.Length; i++)
                {
                    char c = pending[i];
                    if (skipLf)
                    {
                        skipLf = false;
                        if (c == '\n')
                        {
                            start = i + 1;
                            scanFrom = start;
                            continue;
                        }
                    }
                    if (c != '\n' && c != '\r') continue;
                    string line = pending.ToString(start, i - start);
                    start = i + 1;
                    scanFrom = start;
                    if (c == '\r') skipLf = true;
                    // Already-buffered lines honour cancel: Stop
                    // must not drain a whole buffered stream first.
                    ct.ThrowIfCancellationRequested();
                    yield return line;
                }
                scanFrom = pending.Length;
                // Compact occasionally so the yielded prefix cannot grow
                // without bound across a long stream.
                if (start >= 65536 && start >= pending.Length / 2)
                {
                    pending.Remove(0, start);
                    scanFrom -= start;
                    start = 0;
                }
            }

            // Flush any final decoder state and a final line that was not newline-terminated.
            int flushBytes, flushChars;
            bool flushCompleted;
            try
            {
                decoder.Convert(new byte[0], 0, 0, chars, 0, chars.Length, true,
                    out flushBytes, out flushChars, out flushCompleted);
            }
            catch (DecoderFallbackException)
            {
                throw new InvalidDataException(
                    "Provider stream ended inside a UTF-8 sequence.");
            }
            int flushOffset = 0;
            if (firstChar && flushChars > 0)
            {
                if (chars[0] == '\uFEFF') flushOffset = 1;
                firstChar = false;
            }
            if (flushChars > flushOffset) pending.Append(chars, flushOffset, flushChars - flushOffset);
            totalChars += flushChars;
            if (pending.Length - start > MaxPendingChars || totalChars > MaxTotalChars)
                throw new InvalidDataException("Provider stream final line exceeded the safety limit.");
            if (pending.Length > start)
            {
                string finalLine = pending.ToString(start,
                    pending.Length - start).TrimEnd('\r', '\n');
                // Unterminated whitespace drip is not a keepalive
                // line; yielding it heartbeated a dead endpoint.
                if (finalLine.Trim().Length > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    yield return finalLine;
                }
            }
        }

        private static bool PartialLineLooksLikeProtocol(
            StringBuilder pending, int start, bool ndjson)
        {
            int i = start;
            while (i < pending.Length && (pending[i] == ' ' || pending[i] == '\t')) i++;
            if (i >= pending.Length) return false; // only spacing: not protocol yet
            if (ndjson) return pending[i] == '{' || pending[i] == '[';
            if (pending[i] == ':') return true; // SSE comment keepalive
            // Spaced field names ("data : ...") are accepted by
            // TryParseDataField, so they must heartbeat too: compare
            // with spaces/tabs removed.
            int take = Math.Min(pending.Length - i, 12);
            string head = pending.ToString(i, take).ToLowerInvariant()
                .Replace(" ", "").Replace("\t", "");
            foreach (string field in new[] { "data:", "event:", "id:", "retry:" })
                if (field.StartsWith(head, StringComparison.Ordinal) ||
                    head.StartsWith(field, StringComparison.Ordinal))
                    return true;
            return false;
        }

        /// <summary>
        /// Reads a normal JSON/text HTTP body without allowing an endpoint to allocate an unlimited
        /// string inside an Office process. Callers choose a route-specific byte cap.
        /// </summary>
        // net48 network streams can ignore the cancellation token in
        // ReadAsync; Stop must still release a stalled body read
        // immediately, so race the read against cancellation and
        // abandon (dispose) the stream on cancel.
        private static async Task<int> ReadWithCancellationAsync(
            Stream stream, byte[] buffer, int count, CancellationToken ct)
        {
            var readTask = stream.ReadAsync(buffer, 0, count, ct);
            if (!ct.CanBeCanceled) return await readTask.ConfigureAwait(false);
            var cancelled = new TaskCompletionSource<bool>();
            using (ct.Register(() => cancelled.TrySetResult(true)))
            {
                var finished = await Task.WhenAny(readTask, cancelled.Task)
                    .ConfigureAwait(false);
                if (finished != readTask)
                {
                    try { stream.Dispose(); } catch { }
                    ct.ThrowIfCancellationRequested();
                }
            }
            return await readTask.ConfigureAwait(false);
        }

        public static async Task<string> ReadBodyBoundedAsync(HttpContent content, int maxBytes, CancellationToken ct)
        {
            if (content == null) return string.Empty;
            if (maxBytes <= 0) throw new ArgumentOutOfRangeException("maxBytes");
            ct.ThrowIfCancellationRequested();

            using (var stream = await content.ReadAsStreamAsync().ConfigureAwait(false))
            // Cancel-dispose like ReadLines: a stalled body on a
            // token-ignoring net48 stream must release on Stop, not
            // pin until the HttpClient timeout.
            using (ct.Register(() => { try { stream.Dispose(); } catch { } }))
            using (var ms = new MemoryStream())
            {
                var buffer = new byte[BufferBytes];
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    // long arithmetic: maxBytes == int.MaxValue must not wrap
                    // the +1 sentinel negative and reject every body.
                    long remaining = (long)maxBytes + 1L - ms.Length;
                    if (remaining <= 0)
                        throw new InvalidDataException("HTTP response body exceeded the OMNIX safety limit.");
                    int read;
                    try
                    {
                        read = await ReadWithCancellationAsync(stream, buffer,
                            (int)Math.Min(buffer.Length, remaining), ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when ((ex is IOException ||
                        ex is ObjectDisposedException) &&
                        ct.IsCancellationRequested)
                    {
                        throw new OperationCanceledException(ct);
                    }
                    if (read <= 0) break;
                    ms.Write(buffer, 0, read);
                    if (ms.Length > maxBytes)
                        throw new InvalidDataException("HTTP response body exceeded the OMNIX safety limit.");
                }
                // Strict UTF-8, same rule as the streaming reader: invalid
                // bytes are a provider protocol error, not U+FFFD silently
                // spliced into assistant text or tool arguments.
                try
                {
                    return new UTF8Encoding(false, true).GetString(ms.ToArray());
                }
                catch (DecoderFallbackException)
                {
                    throw new InvalidDataException(
                        "Provider response body is not valid UTF-8.");
                }
            }
        }

        public static async Task<string> ReadErrorBodyAsync(HttpResponseMessage response, CancellationToken ct)
        {
            if (response == null || response.Content == null) return "(no body)";
            try
            {
                using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (ct.Register(() => { try { stream.Dispose(); } catch { } }))
                {
                    var utf8 = new UTF8Encoding(false, false);
                    var buffer = new byte[BufferBytes];
                    var small = new MemoryStream();
                    var head = new MemoryStream();
                    var tail = new MemoryStream();
                    var strongWindows = new StringBuilder();
                    var weakWindows = new StringBuilder();
                    // Per-stem sub-budgets inside each tier: 28+
                    // strong-looking mentions of ONE stem (echoed
                    // catalog: "tool entry is not supported" x60)
                    // filled the whole strong tier and a later
                    // signature of a different stem (max_tokens,
                    // retry, guardrail) was lost. Each stem keeps
                    // its own share, so no stem can starve another.
                    var strongByStem =
                        new Dictionary<string, int>();
                    var weakByStem = new Dictionary<string, int>();
                    string overlap = "";
                    long scannedChars = 0;
                    long strongCoveredTo = -1;
                    long weakCoveredTo = -1;
                    long total = 0;
                    bool truncated = false;
                    // Stems of every routing signature read from an
                    // error body (tool/max-tokens rejection, body
                    // Retry-After, OpenRouter guardrail): a chunk
                    // carrying one is retained wherever it sits.
                    string[] stems = { "tool", "function", "max_tokens",
                        "max_completion", "retry", "guardrail",
                        "data policy" };
                    // A stem only earns a wide window when a routing
                    // phrase sits near it; otherwise it is a harmless
                    // mention (echoed request, catalog text).
                    string[] strongPhrases = { "not supported",
                        "unsupported", "unknown", "unrecognized",
                        "unrecognised", "invalid", "not allowed",
                        "disabled", "does not support",
                        "doesn't support", "not permitted", "unexpected",
                        "retry_after", "retryafter", "retry-after",
                        "retrydelay", "guardrail restrictions",
                        "openrouter.ai/settings/privacy",
                        "max_completion", "tool_choice",
                        "parallel_tool_calls", "tool_use", "tool_call",
                        "functiondeclarations", "function_declarations",
                        "function calling", "function_call",
                        "toolconfig", "tool_config" };
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (total > MaxErrorScanBytes) { truncated = true; break; }
                        int want = (int)Math.Min(buffer.Length,
                            (long)MaxErrorScanBytes + 1L - total);
                        int read = await ReadWithCancellationAsync(stream, buffer, want, ct).ConfigureAwait(false);
                        if (read <= 0) break;
                        total += read;
                        if (total > MaxErrorScanBytes) truncated = true;
                        if (small != null)
                        {
                            if (total <= MaxErrorKeepBytes * 2) small.Write(buffer, 0, read);
                            else { small.Dispose(); small = null; }
                        }
                        if (head.Length < MaxErrorKeepBytes)
                            head.Write(buffer, 0, (int)Math.Min(read,
                                MaxErrorKeepBytes - head.Length));
                        tail.Write(buffer, 0, read);
                        if (tail.Length > MaxErrorKeepBytes * 2)
                        {
                            byte[] tailBytes = tail.ToArray();
                            tail.SetLength(0);
                            tail.Write(tailBytes,
                                tailBytes.Length - MaxErrorKeepBytes,
                                MaxErrorKeepBytes);
                        }
                        if (strongWindows.Length < MaxStrongWindowChars ||
                            weakWindows.Length < MaxWeakWindowChars)
                        {
                            string chunk = utf8.GetString(buffer, 0, read);
                            // Overlap carries stems/phrases split at
                            // the chunk seam; absolute offsets dedupe
                            // occurrences already covered by a window.
                            string scan = overlap + chunk;
                            long scanBase = scannedChars - overlap.Length;
                            foreach (string stem in stems)
                            {
                                int from = 0;
                                while (from < scan.Length)
                                {
                                    int at = scan.IndexOf(stem, from,
                                        StringComparison.OrdinalIgnoreCase);
                                    if (at < 0) break;
                                    from = at + stem.Length;
                                    long absolute = scanBase + at;
                                    if (absolute + stem.Length <=
                                        scannedChars)
                                        continue; // seen in overlap
                                    int ctxFrom = Math.Max(0, at - 640);
                                    int ctxTo = Math.Min(scan.Length,
                                        at + stem.Length + 640);
                                    string context = scan.Substring(
                                        ctxFrom, ctxTo - ctxFrom);
                                    bool strong = false;
                                    foreach (string phrase in strongPhrases)
                                        if (context.IndexOf(phrase,
                                                StringComparison
                                                    .OrdinalIgnoreCase) >= 0)
                                        { strong = true; break; }
                                    var tier = strong
                                        ? strongWindows : weakWindows;
                                    int tierCap = strong
                                        ? MaxStrongWindowChars
                                        : MaxWeakWindowChars;
                                    long coveredTo = strong
                                        ? strongCoveredTo : weakCoveredTo;
                                    var byStem = strong
                                        ? strongByStem : weakByStem;
                                    int stemUsed;
                                    byStem.TryGetValue(stem,
                                        out stemUsed);
                                    int stemCap = tierCap / stems.Length;
                                    if (tier.Length >= tierCap ||
                                        stemUsed >= stemCap ||
                                        absolute < coveredTo)
                                        continue;
                                    int radius = strong ? 640 : 192;
                                    int winFrom = Math.Max(0, at - radius);
                                    int winTo = Math.Min(scan.Length,
                                        at + stem.Length + radius);
                                    // Separator: windows must never
                                    // splice into a fake clause.
                                    if (tier.Length > 0)
                                        tier.Append("\n\u2026\n");
                                    int room = Math.Min(
                                        tierCap - tier.Length,
                                        stemCap - stemUsed);
                                    int take = Math.Min(room,
                                        winTo - winFrom);
                                    if (take > 0)
                                    {
                                        tier.Append(scan, winFrom, take);
                                        byStem[stem] = stemUsed + take;
                                    }
                                    long covered = scanBase + winFrom + take;
                                    if (strong)
                                        strongCoveredTo = Math.Max(
                                            strongCoveredTo, covered);
                                    else
                                        weakCoveredTo = Math.Max(
                                            weakCoveredTo, covered);
                                }
                            }
                            scannedChars += chunk.Length;
                            overlap = scan.Length > 4096
                                ? scan.Substring(scan.Length - 4096)
                                : scan;
                        }
                    }
                    if (small != null)
                    {
                        byte[] bytes = small.ToArray();
                        small.Dispose();
                        string whole = utf8.GetString(bytes, 0,
                            bytes.Length);
                        if (!truncated && whole.Length <= 16384)
                            return whole;
                        // Mid-size body: retain head + signature
                        // windows + tail inside a bounded result,
                        // never the whole body verbatim.
                        string windows = strongWindows.ToString() +
                            weakWindows.ToString();
                        if (windows.Length > 6000)
                            windows = windows.Substring(0, 6000);
                        string headPart = whole.Length > 6000
                            ? whole.Substring(0, 6000) : whole;
                        string tailPart = whole.Length > 6000
                            ? whole.Substring(whole.Length - 6000)
                            : "";
                        return headPart + "\n\u2026[truncated]\n" +
                               windows +
                               "\n\u2026[truncated]\n" + tailPart;
                    }
                    string headText = utf8.GetString(head.ToArray());
                    byte[] tailAll = tail.ToArray();
                    int tailStart = Math.Max(0,
                        tailAll.Length - MaxErrorKeepBytes);
                    string tailText = utf8.GetString(tailAll, tailStart,
                        tailAll.Length - tailStart);
                    return headText + "\n\u2026[truncated]\n" +
                           strongWindows.ToString() +
                           "\n\u2026[truncated]\n" +
                           weakWindows.ToString() +
                           "\n\u2026[truncated]\n" + tailText;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when ((ex is IOException ||
                ex is ObjectDisposedException) && ct.IsCancellationRequested)
            {
                // Our cancel-dispose faulted the read: that is the
                // caller's cancellation, never a "(no body)" HTTP error
                // that retry logic then acts on.
                throw new OperationCanceledException(ct);
            }
            catch
            {
                if (ct.IsCancellationRequested)
                    throw new OperationCanceledException(ct);
                return "(no body)";
            }
        }
    }
}
