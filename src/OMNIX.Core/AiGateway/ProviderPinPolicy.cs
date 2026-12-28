using System;
using System.Diagnostics;
using System.Threading;

namespace OMNIX.Core.AiGateway
{
    /// <summary>Per-request provider pin. The agent loop re-resolved
    /// provider+model+credentials every round, so a mid-request change
    /// (user selection, PreferLocal/local-availability flap, endpoint or
    /// key edit in another host) silently redirected later rounds —
    /// history and tool results included — to a different provider/model
    /// than the request started with. Policy: provider/model selection
    /// changes defer to the next request (pinned identity keeps serving
    /// this request); endpoint host/protocol or API-key changes stop the
    /// request before anything else is sent (continuing would send to
    /// the old host/with a revoked key, switching would send history to
    /// a new host unasked). Pure: unit-tested without Office/network.
    /// Key values are compared by the caller and never enter detail
    /// strings.</summary>
    /// <summary>Time the USER spent reading/answering a confirmation
    /// or privacy dialog. The 10-minute task cap bounds model/tool
    /// work, not the user's reading time: a 9-minute preview review
    /// used to eat the whole budget and the verified result never
    /// reached the model. Gateway subtracts the wait accumulated
    /// during the request from its task clock.</summary>
    public static class UserWaitClock
    {
        private static long _totalTicks;

        // The wait belongs to ONE request: panes/hosts run requests
        // concurrently, and the old single global total subtracted
        // pane A's dialog reading from pane B's task clock too,
        // stretching B's 10-minute cap by however long the user spent
        // answering A. The current request rides the async flow
        // (Measure scopes are opened inside the gateway's flow, before
        // any dialog dispatch), so each request accumulates only its
        // own waits. Total stays as the process-wide diagnostic sum.
        private static readonly AsyncLocal<RequestWait> _current =
            new AsyncLocal<RequestWait>();
        private static readonly AsyncLocal<int> _measureDepth =
            new AsyncLocal<int>();

        public static TimeSpan Total
        {
            get { return TimeSpan.FromTicks(Interlocked.Read(ref _totalTicks)); }
        }

        /// <summary>Starts attributing Measure() waits in this async
        /// flow to a fresh per-request accumulator. Dispose restores
        /// the previous request (nested/sequential requests).</summary>
        public static RequestWait BeginRequest()
        {
            var wait = new RequestWait(_current.Value);
            _current.Value = wait;
            return wait;
        }

        public sealed class RequestWait : IDisposable
        {
            private readonly RequestWait _previous;
            private long _ticks;
            private int _done;

            internal RequestWait(RequestWait previous)
            {
                _previous = previous;
            }

            public TimeSpan Total
            {
                get { return TimeSpan.FromTicks(Interlocked.Read(ref _ticks)); }
            }

            internal void Add(long ticks)
            {
                Interlocked.Add(ref _ticks, ticks);
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _done, 1) != 0) return;
                if (_current.Value == this) _current.Value = _previous;
            }
        }

        public static IDisposable Measure()
        {
            // A Measure nested inside another Measure in the same
            // flow (privacy dialog inside a confirmation path) is
            // already inside the outer span: counting both doubled
            // the same wall time and stretched the task cap.
            if (_measureDepth.Value > 0) return new Scope(null, false);
            _measureDepth.Value = 1;
            return new Scope(_current.Value, true);
        }

        private sealed class Scope : IDisposable
        {
            private readonly RequestWait _request;
            private readonly bool _counted;
            private readonly Stopwatch _watch = Stopwatch.StartNew();
            private int _done;

            public Scope(RequestWait request, bool counted)
            {
                _request = request;
                _counted = counted;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _done, 1) != 0) return;
                _watch.Stop();
                if (!_counted) return;
                _measureDepth.Value = 0;
                Interlocked.Add(ref _totalTicks, _watch.Elapsed.Ticks);
                if (_request != null) _request.Add(_watch.Elapsed.Ticks);
            }
        }
    }

    public static class ProviderPinPolicy
    {
        public const string Same = "same";
        public const string DeferSelectionChange = "defer_selection_change";
        public const string StopEndpointChanged = "stop_endpoint_changed";
        public const string StopKeyChanged = "stop_key_changed";

        public static string Decide(
            string pinnedProviderId, string pinnedModel,
            string pinnedBaseUrl, string pinnedApiType, bool keyChanged,
            string resolvedProviderId, string resolvedModel,
            string resolvedBaseUrl, string resolvedApiType)
        {
            bool sameProvider = string.Equals(pinnedProviderId ?? "",
                resolvedProviderId ?? "", StringComparison.OrdinalIgnoreCase);
            if (keyChanged) return StopKeyChanged;
            if (sameProvider &&
                // Ordinal: HostKey already lowercases scheme/host via
                // Uri, but the path is case-sensitive — /TenantA/v1
                // vs /tenanta/v1 is a different endpoint and must stop.
                (!string.Equals(HostKey(pinnedBaseUrl),
                     HostKey(resolvedBaseUrl), StringComparison.Ordinal) ||
                 !string.Equals(NormalizeApiType(pinnedApiType),
                     NormalizeApiType(resolvedApiType),
                     StringComparison.OrdinalIgnoreCase)))
                return StopEndpointChanged;
            if (!sameProvider ||
                !string.Equals((pinnedModel ?? "").Trim(),
                    (resolvedModel ?? "").Trim(), StringComparison.Ordinal))
                return DeferSelectionChange;
            return Same;
        }

        private static string Fingerprint(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            uint hash = 2166136261u;
            foreach (char c in value)
            {
                hash ^= c;
                hash *= 16777619u;
            }
            return "?#" + value.Length + "-" + hash.ToString("x8");
        }

        private static string NormalizeApiType(string apiType)
        {
            string value = (apiType ?? "").Trim();
            // Empty means the OpenAI-compatible default everywhere in
            // the adapters; materializing it in Settings mid-request
            // is not a protocol change.
            return value.Length == 0 ? "OpenAI" : value;
        }

        /// <summary>Scheme+host+port+path identity of an endpoint;
        /// a trailing slash (/v1 vs /v1/) does not stop a request, a
        /// different host/scheme/port/path does (Cloudflare account id
        /// lives in the path). Unparseable values compare verbatim.</summary>
        public static string HostKey(string baseUrl)
        {
            string value = (baseUrl ?? "").Trim();
            Uri uri;
            if (value.Length > 0 &&
                Uri.TryCreate(value, UriKind.Absolute, out uri) &&
                !string.IsNullOrEmpty(uri.Host))
                // Explicit default port (https://host:443/v1) is the
                // same endpoint as https://host/v1; settings sync
                // materialising it must not stop a healthy request.
                // Query/userinfo/fragment changes are endpoint
                // changes; fingerprint them, never retain raw
                // (a query may carry a key).
                return uri.Scheme + "://" + uri.Host +
                       (uri.IsDefaultPort ? "" : ":" + uri.Port) +
                       uri.AbsolutePath.TrimEnd('/') +
                       Fingerprint(uri.UserInfo + uri.Query +
                           uri.Fragment);
            return value.TrimEnd('/');
        }
    }
}
