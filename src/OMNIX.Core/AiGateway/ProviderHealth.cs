using System;
using System.Collections.Generic;
using OMNIX.Core.Errors;

namespace OMNIX.Core.AiGateway
{
    /// <summary>
    /// Read-only provider health snapshot used by routing, diagnostics and UI.
    /// No prompts, Office content, API keys or provider response bodies are retained here.
    /// </summary>
    public sealed class ProviderHealthSnapshot
    {
        public string ProviderId { get; internal set; }
        /// <summary>Model this state belongs to ("" = provider-level state
        /// from local probes / legacy callers). Free-tier quotas are
        /// per model on Groq/OpenRouter/Kilo, so health is too: one
        /// model's exhausted quota must not block another model on the
        /// same provider, and vice versa.</summary>
        public string Model { get; internal set; }
        public int SuccessCount { get; internal set; }
        public int FailureCount { get; internal set; }
        public int ConsecutiveAvailabilityFailures { get; internal set; }
        public long AverageLatencyMs { get; internal set; }
        public DateTime? LastSuccessUtc { get; internal set; }
        public DateTime? LastFailureUtc { get; internal set; }
        public DateTime? CircuitOpenUntilUtc { get; internal set; }
        public ErrorCode LastErrorCode { get; internal set; }
        public bool IsCircuitOpen { get; internal set; }
        public int RoutingPenalty { get; internal set; }
    }

    /// <summary>
    /// Adaptive, in-memory provider health engine.
    ///
    /// - Tracks every provider+model independently instead of using one global failure counter.
    /// - Opens a short circuit only for availability/outage or rate-limit pressure.
    /// - 402 (empty credit) and long-Retry-After 429 (daily quota) open the
    ///   per-model circuit immediately (ProviderProtocol.ImmediateCooldownSeconds)
    ///   so the next send does not burn another counted free-tier attempt.
    /// - Deterministic request/config errors never poison provider availability.
    /// - Uses bounded exponential cooldowns so a broken provider cannot repeatedly stall Office.
    /// - Maintains a latency EWMA used only to rank compatible local
    ///   candidates under LocalOnly / PreferLocal (never cloud failover:
    ///   the selected provider/model stays and errors surface inline).
    /// - Never persists user data and never silently changes cloud providers.
    /// </summary>
    public sealed class ProviderHealthTracker
    {
        private sealed class State
        {
            public int SuccessCount;
            public int FailureCount;
            public int ConsecutiveAvailabilityFailures;
            public int CircuitOpenCount;
            public long AverageLatencyMs;
            public DateTime? LastSuccessUtc;
            public DateTime? LastFailureUtc;
            public DateTime? CircuitOpenUntilUtc;
            // Opened by an immediate quota/payment cooldown
            // (402/long-429), not the failure threshold: a stale
            // in-flight success must not clear it (below).
            public bool CircuitIsImmediate;
            public ErrorCode LastErrorCode;
        }

        private readonly object _gate = new object();
        // Ordinal: model ids are case-sensitive on several providers
        // ("Qwen/..." vs "qwen/..." are different models with different
        // quotas); Key() folds only the provider id's case.
        private readonly Dictionary<string, State> _states =
            new Dictionary<string, State>(StringComparer.Ordinal);
        // Latency EWMA input clamp: a hostile/huge latency value
        // wrapped (avg*3+latency) negative and poisoned ranking.
        private const long MaxLatencyMs = 600000;
        // State cap: catalog-sized model floods must not grow the
        // map without bound for the life of the process.
        private const int MaxStates = 512;
        private readonly int _failureThreshold;
        private readonly TimeSpan _baseCooldown;
        private readonly TimeSpan _maxCooldown;

        public ProviderHealthTracker()
            : this(2, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5))
        {
        }

        public ProviderHealthTracker(int failureThreshold, TimeSpan baseCooldown, TimeSpan maxCooldown)
        {
            if (failureThreshold < 1) failureThreshold = 1;
            if (baseCooldown <= TimeSpan.Zero) baseCooldown = TimeSpan.FromSeconds(1);
            if (maxCooldown < baseCooldown) maxCooldown = baseCooldown;
            _failureThreshold = failureThreshold;
            _baseCooldown = baseCooldown;
            _maxCooldown = maxCooldown;
        }

        public void RecordSuccess(string providerId, long latencyMs)
        {
            RecordSuccess(providerId, null, latencyMs);
        }

        public void RecordSuccess(string providerId, string model, long latencyMs)
        {
            if (string.IsNullOrWhiteSpace(providerId)) return;
            lock (_gate)
            {
                var state = GetOrCreate(providerId, model);
                state.SuccessCount++;
                state.LastSuccessUtc = DateTime.UtcNow;
                // Sends are blocked while an immediate quota/
                // payment cooldown is open, so a success recorded
                // then is a stale in-flight request sent before
                // the 402/long-429 landed: it cannot prove quota
                // was restored and must not reopen the circuit
                // for another counted attempt. A threshold
                // circuit (outage) success is real probe evidence
                // and still clears, as does any success after
                // the cooldown expires.
                bool preserveImmediate =
                    state.CircuitIsImmediate &&
                    state.CircuitOpenUntilUtc.HasValue &&
                    state.CircuitOpenUntilUtc.Value > DateTime.UtcNow;
                if (!preserveImmediate)
                {
                    state.ConsecutiveAvailabilityFailures = 0;
                    state.LastErrorCode = ErrorCode.None;
                    state.CircuitOpenUntilUtc = null;
                    state.CircuitIsImmediate = false;
                    if (state.CircuitOpenCount > 0)
                        state.CircuitOpenCount--;
                }

                if (latencyMs > 0)
                {
                    long clamped = Math.Min(latencyMs, MaxLatencyMs);
                    if (state.AverageLatencyMs <= 0) state.AverageLatencyMs = clamped;
                    else state.AverageLatencyMs = ((state.AverageLatencyMs * 3L) + clamped) / 4L;
                }
            }
        }

        /// <summary>
        /// Records a coarse failure classification. This overload is used by local connectivity
        /// probes where no provider HTTP category exists.
        /// </summary>
        public void RecordFailure(string providerId, ErrorCode code)
        {
            RecordFailureCore(providerId, null, code, IsAvailabilityFailure(code), 0);
        }

        public void RecordFailure(string providerId, string model, ErrorCode code)
        {
            RecordFailureCore(providerId, model, code, IsAvailabilityFailure(code), 0);
        }

        /// <summary>Failure with an explicit immediate cooldown
        /// (402 empty credit / long-Retry-After quota): opens the
        /// per-model circuit at once for the given seconds.</summary>
        public void RecordFailure(string providerId, string model,
            ErrorCode code, int immediateCooldownSeconds)
        {
            RecordFailureCore(providerId, model, code,
                IsAvailabilityFailure(code) || immediateCooldownSeconds > 0,
                immediateCooldownSeconds);
        }

        /// <summary>
        /// Records a gateway/provider failure with enough classification to avoid treating
        /// deterministic request/config errors as provider availability outages.
        /// </summary>
        public void RecordFailure(string providerId, OmnixException error)
        {
            RecordFailure(providerId, null, error);
        }

        public void RecordFailure(string providerId, string model, OmnixException error)
        {
            if (error == null)
            {
                RecordFailureCore(providerId, model, ErrorCode.PROVIDER_ERROR, true, 0);
                return;
            }
            RecordFailureCore(providerId, model, error.Code, ShouldOpenCircuit(error),
                Http.ProviderProtocol.ImmediateCooldownSeconds(error.TechnicalDetails));
        }

        /// <summary>Forget every circuit/cooldown. Called when the
        /// stored API keys change: a fresh key/account or topped-up
        /// credit must not stay blocked by the old key's 402/long-429
        /// circuit for up to an hour (selected model stays selected).</summary>
        public void ResetAll()
        {
            lock (_gate) _states.Clear();
        }

        public bool IsCircuitOpen(string providerId)
        {
            return GetSnapshot(providerId).IsCircuitOpen;
        }

        public bool IsCircuitOpen(string providerId, string model)
        {
            return GetSnapshot(providerId, model).IsCircuitOpen;
        }

        public TimeSpan GetRemainingCooldown(string providerId)
        {
            return GetRemainingCooldown(providerId, null);
        }

        public TimeSpan GetRemainingCooldown(string providerId, string model)
        {
            lock (_gate)
            {
                if (string.IsNullOrWhiteSpace(providerId))
                    return TimeSpan.Zero;
                // Provider-level state (local probes) and provider+model
                // state are different buckets; a cooldown in either must
                // be visible to both query shapes.
                TimeSpan best = TimeSpan.Zero;
                foreach (string m in new[] { model, null })
                {
                    State state;
                    if (!_states.TryGetValue(Key(providerId, m), out state) ||
                        !state.CircuitOpenUntilUtc.HasValue)
                        continue;
                    var remaining = state.CircuitOpenUntilUtc.Value - DateTime.UtcNow;
                    if (remaining > best) best = remaining;
                }
                return best;
            }
        }

        public int GetRoutingPenalty(string providerId)
        {
            return GetSnapshot(providerId).RoutingPenalty;
        }

        public int GetRoutingPenalty(string providerId, string model)
        {
            return GetSnapshot(providerId, model).RoutingPenalty;
        }

        public ProviderHealthSnapshot GetSnapshot(string providerId)
        {
            return GetSnapshot(providerId, null);
        }

        public ProviderHealthSnapshot GetSnapshot(string providerId, string model)
        {
            string id = providerId ?? string.Empty;
            string modelId = (model ?? string.Empty).Trim();
            lock (_gate)
            {
                State state;
                bool hasState = _states.TryGetValue(Key(id, modelId), out state);
                // Provider-level bucket (local-probe failures record
                // there) must also gate provider+model routing: repeated
                // Ollama probe failures opened a circuit routing never
                // consulted when a model was selected. Per-model quota
                // isolation is preserved the other way: a model bucket
                // never leaks into the provider-level snapshot.
                State providerState = null;
                if (modelId.Length > 0)
                    _states.TryGetValue(Key(id, null), out providerState);
                if (!hasState && providerState == null)
                {
                    return new ProviderHealthSnapshot
                    {
                        ProviderId = id,
                        Model = modelId,
                        LastErrorCode = ErrorCode.None,
                        RoutingPenalty = 0,
                        IsCircuitOpen = false
                    };
                }
                if (!hasState) state = new State();

                DateTime now = DateTime.UtcNow;
                bool open;
                int penalty = PenaltyFor(state, now, out open);
                if (providerState != null)
                {
                    bool providerOpen;
                    int providerPenalty = PenaltyFor(providerState, now, out providerOpen);
                    open = open || providerOpen;
                    if (providerPenalty > penalty) penalty = providerPenalty;
                }

                return new ProviderHealthSnapshot
                {
                    ProviderId = id,
                    Model = modelId,
                    // Merge the provider bucket like last-failure
                    // below: a circuit opened by provider-level
                    // failures must not snapshot as open with
                    // FailureCount=0 / no last success.
                    SuccessCount = state.SuccessCount +
                        (providerState != null
                            ? providerState.SuccessCount : 0),
                    FailureCount = state.FailureCount +
                        (providerState != null
                            ? providerState.FailureCount : 0),
                    ConsecutiveAvailabilityFailures = Math.Max(
                        state.ConsecutiveAvailabilityFailures,
                        providerState != null
                            ? providerState.ConsecutiveAvailabilityFailures
                            : 0),
                    AverageLatencyMs = state.AverageLatencyMs,
                    LastSuccessUtc =
                        providerState != null &&
                        providerState.LastSuccessUtc.HasValue &&
                        (!state.LastSuccessUtc.HasValue ||
                         providerState.LastSuccessUtc.Value >
                             state.LastSuccessUtc.Value)
                            ? providerState.LastSuccessUtc
                            : state.LastSuccessUtc,
                    // When the open circuit came from the provider
                    // bucket, last failure must describe that
                    // failure, not the empty model bucket.
                    LastFailureUtc =
                        providerState != null &&
                        providerState.LastFailureUtc.HasValue &&
                        (!state.LastFailureUtc.HasValue ||
                         providerState.LastFailureUtc.Value >
                             state.LastFailureUtc.Value)
                            ? providerState.LastFailureUtc
                            : state.LastFailureUtc,
                    CircuitOpenUntilUtc =
                        providerState != null &&
                        providerState.CircuitOpenUntilUtc.HasValue &&
                        (!state.CircuitOpenUntilUtc.HasValue ||
                         providerState.CircuitOpenUntilUtc.Value >
                             state.CircuitOpenUntilUtc.Value)
                            ? providerState.CircuitOpenUntilUtc
                            : state.CircuitOpenUntilUtc,
                    LastErrorCode =
                        providerState != null &&
                        providerState.LastFailureUtc.HasValue &&
                        (!state.LastFailureUtc.HasValue ||
                         providerState.LastFailureUtc.Value >
                             state.LastFailureUtc.Value)
                            ? providerState.LastErrorCode
                            : state.LastErrorCode,
                    IsCircuitOpen = open,
                    RoutingPenalty = penalty
                };
            }
        }

        private static int PenaltyFor(State state, DateTime now, out bool open)
        {
            open = state.CircuitOpenUntilUtc.HasValue &&
                   state.CircuitOpenUntilUtc.Value > now;
            if (open) return 1000000;
            int penalty = state.ConsecutiveAvailabilityFailures * 600;
            if (state.AverageLatencyMs > 0)
                penalty += (int)Math.Min(1500L, state.AverageLatencyMs / 10L);
            if (state.LastFailureUtc.HasValue &&
                state.LastFailureUtc.Value > now.AddMinutes(-10))
            {
                if (state.LastErrorCode == ErrorCode.AUTH_ERROR ||
                    state.LastErrorCode == ErrorCode.MODEL_ERROR)
                    penalty += 5000;
                else if (IsAvailabilityFailure(state.LastErrorCode))
                    penalty += 1200;
            }
            return penalty;
        }

        public static bool IsAvailabilityFailure(ErrorCode code)
        {
            return code == ErrorCode.NETWORK_ERROR ||
                   code == ErrorCode.TIMEOUT ||
                   code == ErrorCode.PROVIDER_ERROR;
        }

        public static bool ShouldOpenCircuit(OmnixException error)
        {
            if (error == null) return true;
            if (error.Code == ErrorCode.NETWORK_ERROR || error.Code == ErrorCode.TIMEOUT) return true;
            if (error.Code != ErrorCode.PROVIDER_ERROR) return false;

            // Exact category, not substring: "category=provider_unavailable"
            // as a prefix of some other token must not open the circuit.
            switch (Http.ProviderProtocol.ProviderCategory(error.TechnicalDetails))
            {
                case "provider_unavailable":
                case "provider_timeout":
                case "rate_limit_or_quota":
                case "payment_required":
                case "stream_truncated":
                case "stream_error":
                case "empty_response":
                    return true;
                // circuit_open is thrown BEFORE any send by our own
                // gate: recording it as a provider failure let two
                // blocked Send presses overwrite a long immediate
                // cooldown (402/daily-quota) with the 30s base
                // circuit and burn a counted attempt.
                default:
                    return false;
            }
        }

        private void RecordFailureCore(string providerId, string model, ErrorCode code,
            bool availabilityFailure, int immediateCooldownSeconds)
        {
            if (string.IsNullOrWhiteSpace(providerId)) return;
            lock (_gate)
            {
                var state = GetOrCreate(providerId, model);
                state.FailureCount++;
                state.LastFailureUtc = DateTime.UtcNow;
                state.LastErrorCode = code;

                if (!availabilityFailure)
                {
                    // Deterministic errors (auth/model/request shape) do
                    // not poison availability — and do not erase an
                    // outage streak either: a 401 between two 503s is
                    // not evidence the provider recovered.
                    return;
                }

                if (immediateCooldownSeconds > 0)
                {
                    state.CircuitIsImmediate = true;
                    state.ConsecutiveAvailabilityFailures = 0;
                    // Clamp: an absurd value overflowed
                    // DateTime.AddSeconds and crashed the
                    // failure path instead of opening a circuit.
                    DateTime until = DateTime.UtcNow.AddSeconds(
                        Math.Min(immediateCooldownSeconds, 86400));
                    if (!state.CircuitOpenUntilUtc.HasValue ||
                        state.CircuitOpenUntilUtc.Value < until)
                        state.CircuitOpenUntilUtc = until;
                    return;
                }

                // Circuit already open: sends are blocked, so this
                // failure is stale/in-flight and must not escalate
                // or extend the cooldown it cannot have tested.
                if (state.CircuitOpenUntilUtc.HasValue &&
                    state.CircuitOpenUntilUtc.Value > DateTime.UtcNow)
                    return;
                state.ConsecutiveAvailabilityFailures++;
                if (state.ConsecutiveAvailabilityFailures < _failureThreshold) return;

                state.ConsecutiveAvailabilityFailures = 0;
                state.CircuitOpenCount++;
                double multiplier = Math.Pow(2.0, Math.Min(6, state.CircuitOpenCount - 1));
                long ticks = (long)Math.Min(_maxCooldown.Ticks, _baseCooldown.Ticks * multiplier);
                // Never shorten an existing longer immediate cooldown
                // (402/long-429): a probe failure streak must not
                // reopen the circuit early and burn counted attempts.
                DateTime thresholdUntil = DateTime.UtcNow.AddTicks(ticks);
                if (!state.CircuitOpenUntilUtc.HasValue ||
                    state.CircuitOpenUntilUtc.Value < thresholdUntil)
                {
                    state.CircuitOpenUntilUtc = thresholdUntil;
                    state.CircuitIsImmediate = false;
                }
            }
        }

        /// <summary>Health identity for endpoint-configurable
        /// providers includes the host: a quota/outage cooldown on
        /// custom host A must not block the same model id on host B.
        /// (Model pins themselves remain per-provider by product
        /// decision — Custom is one slot whose model carries across
        /// hosts; see OmnixSettings.Models.)</summary>
        public static string HostKey(string providerId, string baseUrl)
        {
            string id = (providerId ?? string.Empty).Trim().ToLowerInvariant();
            if (id != "custom" && id != "agentrouter") return id;
            Uri uri;
            if (!Uri.TryCreate((baseUrl ?? "").Trim(),
                    UriKind.Absolute, out uri))
                // Hash, never raw (the key surfaces in snapshots and
                // the value can carry a tenant segment); case kept,
                // as in the parsed-path branch below.
                return id + "|" + StableTag((baseUrl ?? "").Trim());
            // Scheme + path distinguish endpoints on one host
            // (http vs https, /v1 vs a tenant path): host alone
            // conflated their quotas/cooldowns. The path is hashed:
            // it can carry a tenant/account segment and the key
            // surfaces in snapshots, so it never appears raw.
            string path = uri.AbsolutePath.TrimEnd('/');
            // Path case is significant (tenant segments /TenantA vs
            // /tenanta are different endpoints with separate quotas,
            // as ProviderPinPolicy already treats it); only scheme
            // and host fold case.
            string pathTag = path.Length == 0 ? "" :
                "|" + StableTag(path);
            return id + "|" + uri.Scheme.ToLowerInvariant() + "://" +
                uri.Host.ToLowerInvariant() +
                (uri.IsDefaultPort ? "" : ":" + uri.Port) + pathTag;
        }

        private static string Key(string providerId, string model)
        {
            return (providerId ?? string.Empty).Trim().ToLowerInvariant() + "\n" +
                   (model ?? string.Empty).Trim();
        }

        private static string StableTag(string value)
        {
            // FNV-1a: stable across runs, no crypto needed for a
            // health-bucket tag (not a secret store).
            uint hash = 2166136261u;
            foreach (char c in value)
            {
                hash ^= c;
                hash *= 16777619u;
            }
            return hash.ToString("x8");
        }

        private State GetOrCreate(string providerId, string model)
        {
            string key = Key(providerId, model);
            State state;
            if (!_states.TryGetValue(key, out state))
            {
                if (_states.Count >= 512) EvictOldestState(); // MaxStates
                state = new State();
                _states[key] = state;
            }
            return state;
        }

        // Evict the least-recently-active state, preferring one
        // whose circuit is not open: evicting an open circuit
        // would silently reopen a quota/payment cooldown and
        // burn counted attempts.
        private void EvictOldestState()
        {
            string victim = null;
            DateTime victimAt = DateTime.MaxValue;
            string soonestKey = null;
            DateTime soonestAt = DateTime.MaxValue;
            DateTime now = DateTime.UtcNow;
            foreach (var kv in _states)
            {
                DateTime at = kv.Value.LastSuccessUtc ??
                    kv.Value.LastFailureUtc ?? DateTime.MinValue;
                if (kv.Value.LastFailureUtc.HasValue &&
                    kv.Value.LastFailureUtc.Value > at)
                    at = kv.Value.LastFailureUtc.Value;
                bool open = kv.Value.CircuitOpenUntilUtc.HasValue &&
                    kv.Value.CircuitOpenUntilUtc.Value > now;
                if (open)
                {
                    // All-open bound: evict the circuit expiring
                    // soonest (least remaining cooldown lost),
                    // not the least-recently-active long cooldown.
                    if (kv.Value.CircuitOpenUntilUtc.Value < soonestAt)
                    { soonestKey = kv.Key; soonestAt = kv.Value.CircuitOpenUntilUtc.Value; }
                }
                else if (at < victimAt)
                { victim = kv.Key; victimAt = at; }
            }
            string evictKey = victim;
            if (evictKey == null) evictKey = soonestKey;
            string remove = evictKey;
            if (remove != null) _states.Remove(remove);
        }
    }
}
