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
                    // net48 on supported Windows reliably supports TLS 1.2. Do not OR legacy TLS
                    // protocols back in; certificate validation remains the platform default.
                    ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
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
                UseProxy = !ShouldBypassProxy(endpoint)
            };
            var client = new HttpClient(handler);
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

        public static IEnumerable<string> ReadDataLines(Stream stream, CancellationToken ct)
        {
            if (stream == null) yield break;
            foreach (string line in ReadLines(stream, ct))
            {
                if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    string data = line.Substring(5).Trim();
                    if (data.Length > 0) yield return data;
                }
            }
        }

        /// <summary>Reads NDJSON lines (one JSON object per line — Ollama style).</summary>
        public static IEnumerable<string> ReadNdjsonLines(Stream stream, CancellationToken ct)
        {
            if (stream == null) yield break;
            foreach (string line in ReadLines(stream, ct))
            {
                string trimmed = line.Trim();
                if (trimmed.Length > 0) yield return trimmed;
            }
        }

        // Whole-stream ceiling (data + keepalive comments): the assistant
        // text cap is 2M chars and tool arguments are capped far below
        // this, so anything larger is a malformed/hostile endpoint.
        private const int MaxTotalChars = 24 * 1024 * 1024;

        private static IEnumerable<string> ReadLines(Stream stream, CancellationToken ct)
        {
            var bytes = new byte[BufferBytes];
            var chars = new char[Encoding.UTF8.GetMaxCharCount(BufferBytes)];
            // Strict UTF-8: invalid/truncated sequences are a provider
            // protocol error, never silently replaced with U+FFFD inside
            // otherwise-valid JSON text.
            Decoder decoder = new UTF8Encoding(false, true).GetDecoder();
            var pending = new StringBuilder();
            int start = 0;         // pending[0..start) already yielded
            int scanFrom = 0;      // pending[start..scanFrom) contains no '\n'
            long totalChars = 0;
            bool firstChar = true;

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
                catch (IOException)
                {
                    throw;
                }

                if (read <= 0) break;

                int byteIndex = 0;
                while (byteIndex < read)
                {
                    int bytesUsed, charsUsed;
                    bool completed;
                    decoder.Convert(bytes, byteIndex, read - byteIndex, chars, 0, chars.Length, false,
                        out bytesUsed, out charsUsed, out completed);
                    byteIndex += bytesUsed;
                    int offset = 0;
                    // A BOM before the first "data:" would otherwise
                    // swallow the first chunk of the answer.
                    if (firstChar && charsUsed > 0)
                    {
                        if (chars[0] == '\uFEFF') offset = 1;
                        firstChar = false;
                    }
                    if (charsUsed > offset) pending.Append(chars, offset, charsUsed - offset);
                    totalChars += charsUsed;
                    if (pending.Length - start > MaxPendingChars)
                        throw new InvalidDataException("Provider stream contains an over-sized line/no-newline payload.");
                    if (totalChars > MaxTotalChars)
                        throw new InvalidDataException("Provider stream exceeded the OMNIX safety limit.");
                }

                // Extract complete lines scanning only newly arrived text.
                // Consumed text is dropped by advancing `start`, never by
                // Remove(0, n): shifting the pending tail after every socket
                // read is O(n^2) memmove for a slow-drip endpoint that mixes
                // short complete lines with one long growing line.
                for (int i = scanFrom; i < pending.Length; i++)
                {
                    if (pending[i] != '\n') continue;
                    string line = pending.ToString(start, i - start).TrimEnd('\r');
                    start = i + 1;
                    scanFrom = start;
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
            decoder.Convert(new byte[0], 0, 0, chars, 0, chars.Length, true,
                out flushBytes, out flushChars, out flushCompleted);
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
                yield return pending.ToString(start, pending.Length - start).TrimEnd('\r');
        }

        /// <summary>
        /// Reads a normal JSON/text HTTP body without allowing an endpoint to allocate an unlimited
        /// string inside an Office process. Callers choose a route-specific byte cap.
        /// </summary>
        public static async Task<string> ReadBodyBoundedAsync(HttpContent content, int maxBytes, CancellationToken ct)
        {
            if (content == null) return string.Empty;
            if (maxBytes <= 0) throw new ArgumentOutOfRangeException("maxBytes");

            using (var stream = await content.ReadAsStreamAsync().ConfigureAwait(false))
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
                    int read = await stream.ReadAsync(buffer, 0,
                        (int)Math.Min(buffer.Length, remaining), ct).ConfigureAwait(false);
                    if (read <= 0) break;
                    ms.Write(buffer, 0, read);
                    if (ms.Length > maxBytes)
                        throw new InvalidDataException("HTTP response body exceeded the OMNIX safety limit.");
                }
                // Strict UTF-8, same rule as the streaming reader: invalid
                // bytes are a provider protocol error, not U+FFFD silently
                // spliced into assistant text or tool arguments.
                return new UTF8Encoding(false, true).GetString(ms.ToArray());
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
                        int read = await stream.ReadAsync(buffer, 0, want, ct).ConfigureAwait(false);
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
