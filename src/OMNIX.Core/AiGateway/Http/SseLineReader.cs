using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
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
        private const int MaxErrorBodyChars = 16 * 1024;

        public static IEnumerable<string> ReadDataLines(Stream stream,
            CancellationToken ct)
        {
            foreach (string line in ReadDataLines(stream, ct, null))
                yield return line;
        }

        /// <param name="onHeartbeat">Called for SSE comment keepalives
        /// (": OPENROUTER PROCESSING") and event/id/retry fields:
        /// provider liveness that must reset the stall watchdog
        /// without counting as a data chunk.</param>
        public static IEnumerable<string> ReadDataLines(Stream stream,
            CancellationToken ct, Action onHeartbeat)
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
            string pendingEvent = null;
            foreach (string line in ReadLines(stream, ct, onHeartbeat, false))
            {
                string data;
                if (TryParseDataField(line, out data))
                {
                    // An empty data: line inside a multi-line event is
                    // a blank payload line (LF), not a dispatch: the
                    // empty buffer parsed as "complete" and flushed a
                    // half-written JSON object as its own chunk.
                    if (data.Length == 0 && pending != null &&
                        pending.Length > 0)
                    {
                        pending.Append('\n');
                        balance.Append("\n");
                        continue;
                    }
                    if (pending == null) pending = new StringBuilder();
                    else { pending.Append('\n'); balance.Append("\n"); }
                    pending.Append(data);
                    balance.Append(data);
                    if (pending.Length > MaxPendingChars)
                        throw new InvalidDataException("Provider stream contains an over-sized SSE event.");
                    if (balance.IsComplete)
                    {
                        string buffered = pending.ToString();
                        pending = null;
                        balance = new JsonBalance();
                        string eventName = pendingEvent;
                        pendingEvent = null;
                        if (buffered.Trim().Length > 0)
                            yield return WrapEvent(eventName, buffered.Trim());
                    }
                    else if (onHeartbeat != null && data.Length > 0)
                    {
                        // A data: line of an incomplete multi-line
                        // event is protocol liveness (pretty-printed
                        // JSON / large tool args trickling in): without
                        // this the stall watchdog killed an actively
                        // streaming response. Garbage lines still do
                        // not count (only data: reaches here).
                        onHeartbeat();
                    }
                }
                else if (IsEventField(line))
                {
                    // The event NAME is protocol: "event: error" with a
                    // payload lacking type/error fields was read as a
                    // plain chunk and a partial answer then passed as
                    // eof_unverified success. Keep the name for the
                    // event's data. Field order inside an event is
                    // not fixed (net0837/net0937): an event: line
                    // between data: lines belongs to the SAME event
                    // and must not dispatch the half-read payload;
                    // only a blank line (or completeness) dispatches.
                    int colon = line.IndexOf(':');
                    pendingEvent = TrimField(line.Substring(colon + 1));
                    if (onHeartbeat != null) onHeartbeat();
                }
                else if (line.Length == 0)
                {
                    // Blank-line keepalives are provider liveness too:
                    // excluding them tripped the stall watchdog during
                    // long generations on blank-line-keepalive gateways.
                    if (onHeartbeat != null)
                        onHeartbeat();
                    if (pending != null)
                    {
                        string buffered = pending.ToString();
                        pending = null;
                        balance = new JsonBalance();
                        string eventName = pendingEvent;
                        pendingEvent = null;
                        if (buffered.Trim().Length > 0)
                            yield return WrapEvent(eventName, buffered.Trim());
                    }
                    else pendingEvent = null;
                }
                else if (pending == null && IsBareJsonLine(line))
                {
                    // NDJSON dialect on an OpenAI-compatible endpoint
                    // (bare JSON object per line, no data: prefix):
                    // silently dropping every line ended the stream
                    // as a misleading stream_truncated.
                    yield return line.Trim();
                }
                else if (onHeartbeat != null && IsKeepaliveField(line))
                {
                    // Comments (": keepalive") and id:/retry: fields
                    // neither dispatch nor disturb a pending event,
                    // but they are provider liveness. Any OTHER
                    // unrecognized line (HTML/proxy garbage drip) must
                    // NOT reset the watchdog, or a dead endpoint hangs
                    // until the round bound instead of failing fast.
                    onHeartbeat();
                }
            }
            if (pending != null && pending.ToString().Trim().Length > 0)
                yield return WrapEvent(pendingEvent, pending.ToString().Trim());
        }

        private static bool IsCompleteData(string data)
        {
            // Case-insensitive like the tracker: a lowercase [done]
            // otherwise fell into the JSON-array branch, never parsed,
            // and merged with the next chunk into one malformed event
            // (net0607). A JSON array chunk split over data lines
            // accumulates like an object via JsonBalance.
            if (string.Equals((data ?? "").Trim(), "[DONE]",
                    StringComparison.OrdinalIgnoreCase)) return true;
            var balance = new JsonBalance();
            balance.Append(data);
            return balance.IsComplete;
        }

        private static bool IsBareJsonLine(string line)
        {
            string trimmed = (line ?? "").Trim();
            return string.Equals(trimmed, "[DONE]",
                       StringComparison.OrdinalIgnoreCase) ||
                   (trimmed.StartsWith("{", StringComparison.Ordinal) &&
                    IsCompleteData(trimmed));
        }

        // Surface the SSE event name the payload may omit: error and
        // message_stop events whose data lacks a type field still
        // reach the tracker as what they are. The payload object is
        // preserved inside "error" so embedded status/Retry-After
        // extraction keeps working; message text stays redacted
        // downstream like every provider body.
        private static string WrapEvent(string eventName, string data)
        {
            if (string.IsNullOrEmpty(eventName)) return data;
            if (string.Equals(eventName, "error",
                    StringComparison.OrdinalIgnoreCase))
            {
                // Top-level keys only: a substring search was
                // defeated by a nested "type"/"error" (metadata),
                // leaving the tracker no error shape to see and
                // the partial answer passing as eof_unverified.
                if (HasTopLevelKey(data, "error") ||
                    HasTopLevelKey(data, "type"))
                    return data;
                return data.StartsWith("{", StringComparison.Ordinal)
                    ? "{\"type\":\"error\",\"error\":" + data + "}"
                    : "{\"type\":\"error\"}";
            }
            if (string.Equals(eventName, "message_stop",
                    StringComparison.OrdinalIgnoreCase) &&
                !HasTopLevelKey(data, "type"))
                return "{\"type\":\"message_stop\"}";
            return data;
        }

        private static bool HasTopLevelKey(string data, string key)
        {
            if (string.IsNullOrEmpty(data) ||
                !data.StartsWith("{", StringComparison.Ordinal))
                return false;
            try
            {
                var obj = ProviderProtocol.ParseObjectBounded(data);
                return obj != null && obj[key] != null;
            }
            catch { return false; }
        }

        // Trim() does not remove U+FEFF: a proxy prefix of
        // whitespace+BOM (" \uFEFFdata: ...") made the field name
        // "\uFEFFdata" and silently swallowed the first chunk.
        private static string TrimField(string value)
        {
            return value == null ? null
                : value.Trim(' ', '\t', '\r', '\n', '\uFEFF');
        }

        // Field parsing tolerant of gateway spacing ("data:...",
        // "data: ...", "data : ...", leading spaces). Value trimmed:
        // payloads are JSON or [DONE], never significant-whitespace.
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
            string s = line.TrimStart();
            return s.StartsWith(":", StringComparison.Ordinal) ||
                   s.StartsWith("id:", StringComparison.OrdinalIgnoreCase) ||
                   s.StartsWith("retry:", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsEventField(string line)
        {
            if (line == null) return false;
            int colon = line.IndexOf(':');
            return colon >= 0 && string.Equals(
                TrimField(line.Substring(0, colon)), "event",
                StringComparison.OrdinalIgnoreCase);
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

        /// <summary>Reads NDJSON lines (one JSON object per line — Ollama style).</summary>
        public static IEnumerable<string> ReadNdjsonLines(Stream stream, CancellationToken ct)
        {
            foreach (string line in ReadNdjsonLines(stream, ct, null))
                yield return line;
        }

        public static IEnumerable<string> ReadNdjsonLines(Stream stream,
            CancellationToken ct, Action onHeartbeat)
        {
            if (stream == null) yield break;
            foreach (string line in ReadLines(stream, ct, onHeartbeat, true))
            {
                string trimmed = line.Trim();
                if (trimmed.Length > 0) yield return trimmed;
                // Blank-line keepalive (same rule as SSE): a completed
                // empty line is liveness; unterminated whitespace is not.
                else if (onHeartbeat != null && line.Length == 0)
                    onHeartbeat();
            }
        }

        // Whole-stream ceiling (data + keepalive comments): the assistant
        // text cap is 2M chars and tool arguments are capped far below
        // this, so anything larger is a malformed/hostile endpoint.
        private const int MaxTotalChars = 24 * 1024 * 1024;

        private static IEnumerable<string> ReadLines(Stream stream,
            CancellationToken ct, Action onHeartbeat, bool ndjson)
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

                // Byte-level liveness: one huge single-line chunk
                // (big tool arguments) trickling in for >75s never
                // completed a line, so no heartbeat fired and the
                // stall watchdog killed a live stream. Bytes count
                // only while the partial line still looks like
                // protocol (data:/event:/comment/JSON start), so a
                // garbage/HTML drip cannot defeat the watchdog.
                // Whitespace-only chunks never count: a dead endpoint
                // trickling spaces (before any field, or after
                // "data:") reset the watchdog forever. Blank-LINE
                // keepalives still heartbeat at the line layer.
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
                    // Stop must not keep delivering already-buffered
                    // lines: the dispose-on-cancel registration does
                    // not affect the pending buffer.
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
                ct.ThrowIfCancellationRequested();
                yield return pending.ToString(start, pending.Length - start).TrimEnd('\r', '\n');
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

            // Stop must release a stalled body read immediately, like
            // the streaming reader: some net48 network streams ignore
            // the ReadAsync token until bytes arrive, so disposing the
            // content on cancel is what actually unblocks the read
            // instead of hanging until the HttpClient timeout.
            using (ct.Register(() =>
            {
                try { content.Dispose(); } catch { }
            }))
            {
            Stream stream;
            try
            {
                stream = await content.ReadAsStreamAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException ||
                                       ex is ObjectDisposedException)
            {
                // Cancel/deadline landing during stream-open is
                // cancellation, not a transport/invalid-body failure.
                if (ct.IsCancellationRequested)
                    throw new OperationCanceledException(ct);
                throw;
            }
            using (stream)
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
                    int read = await ReadWithCancellationAsync(stream, buffer,
                        (int)Math.Min(buffer.Length, remaining), ct).ConfigureAwait(false);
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
        }

        public static async Task<string> ReadErrorBodyAsync(HttpResponseMessage response, CancellationToken ct)
        {
            if (response == null || response.Content == null) return "(no body)";
            try
            {
                // Keep the first bytes of an over-sized error body instead
                // of discarding it: routing signatures HttpStatusMapper
                // detects (e.g. OpenRouter data-policy) sit at the start.
                using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var ms = new MemoryStream())
                {
                    var buffer = new byte[BufferBytes];
                    bool truncated = false;
                    while (ms.Length <= MaxErrorBodyChars)
                    {
                        ct.ThrowIfCancellationRequested();
                        int want = (int)Math.Min(buffer.Length, (long)MaxErrorBodyChars + 1L - ms.Length);
                        int read = await ReadWithCancellationAsync(stream, buffer, want, ct).ConfigureAwait(false);
                        if (read <= 0) break;
                        ms.Write(buffer, 0, read);
                        if (ms.Length > MaxErrorBodyChars) truncated = true;
                    }
                    byte[] bytes = ms.ToArray();
                    int count = truncated ? MaxErrorBodyChars : bytes.Length;
                    // Replacement fallback: a truncated multi-byte tail in
                    // an error body must not lose the ASCII signature.
                    string text = new UTF8Encoding(false, false).GetString(bytes, 0, count);
                    return truncated ? text + "…[truncated]" : text;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return "(no body)";
            }
        }
    }
}
