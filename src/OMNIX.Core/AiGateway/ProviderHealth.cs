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
            public ErrorCode LastErrorCode;
        }

        private readonly object _gate = new object();
        private readonly Dictionary<string, State> _states =
            new Dictionary<string, State>(StringComparer.OrdinalIgnoreCase);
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
                state.ConsecutiveAvailabilityFailures = 0;
                state.LastSuccessUtc = DateTime.UtcNow;
                state.LastErrorCode = ErrorCode.None;
                state.CircuitOpenUntilUtc = null;
                if (state.CircuitOpenCount > 0) state.CircuitOpenCount--;

                if (latencyMs > 0)
                {
                    if (state.AverageLatencyMs <= 0) state.AverageLatencyMs = latencyMs;
                    else state.AverageLatencyMs = ((state.AverageLatencyMs * 3L) + latencyMs) / 4L;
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
                State state;
                if (string.IsNullOrWhiteSpace(providerId) ||
                    !_states.TryGetValue(Key(providerId, model), out state) ||
                    !state.CircuitOpenUntilUtc.HasValue)
                    return TimeSpan.Zero;

                var remaining = state.CircuitOpenUntilUtc.Value - DateTime.UtcNow;
                return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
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
                if (!_states.TryGetValue(Key(id, modelId), out state))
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

                DateTime now = DateTime.UtcNow;
                bool open = state.CircuitOpenUntilUtc.HasValue && state.CircuitOpenUntilUtc.Value > now;
                int penalty = 0;

                if (open)
                {
                    penalty = 1000000;
                }
                else
                {
                    penalty += state.ConsecutiveAvailabilityFailures * 600;
                    if (state.AverageLatencyMs > 0)
                        penalty += (int)Math.Min(1500L, state.AverageLatencyMs / 10L);

                    if (state.LastFailureUtc.HasValue && state.LastFailureUtc.Value > now.AddMinutes(-10))
                    {
                        if (state.LastErrorCode == ErrorCode.AUTH_ERROR || state.LastErrorCode == ErrorCode.MODEL_ERROR)
                            penalty += 5000;
                        else if (IsAvailabilityFailure(state.LastErrorCode))
                            penalty += 1200;
                    }
                }

                return new ProviderHealthSnapshot
                {
                    ProviderId = id,
                    Model = modelId,
                    SuccessCount = state.SuccessCount,
                    FailureCount = state.FailureCount,
                    ConsecutiveAvailabilityFailures = state.ConsecutiveAvailabilityFailures,
                    AverageLatencyMs = state.AverageLatencyMs,
                    LastSuccessUtc = state.LastSuccessUtc,
                    LastFailureUtc = state.LastFailureUtc,
                    CircuitOpenUntilUtc = state.CircuitOpenUntilUtc,
                    LastErrorCode = state.LastErrorCode,
                    IsCircuitOpen = open,
                    RoutingPenalty = penalty
                };
            }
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

            string details = error.TechnicalDetails ?? string.Empty;
            return details.IndexOf("category=provider_unavailable", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   details.IndexOf("category=provider_timeout", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   details.IndexOf("category=rate_limit_or_quota", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   details.IndexOf("category=payment_required", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   details.IndexOf("category=stream_truncated", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   details.IndexOf("category=stream_error", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   details.IndexOf("category=empty_response", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   details.IndexOf("category=circuit_open", StringComparison.OrdinalIgnoreCase) >= 0;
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
                    state.ConsecutiveAvailabilityFailures = 0;
                    DateTime until = DateTime.UtcNow.AddSeconds(immediateCooldownSeconds);
                    if (!state.CircuitOpenUntilUtc.HasValue ||
                        state.CircuitOpenUntilUtc.Value < until)
                        state.CircuitOpenUntilUtc = until;
                    return;
                }

                state.ConsecutiveAvailabilityFailures++;
                if (state.ConsecutiveAvailabilityFailures < _failureThreshold) return;

                state.ConsecutiveAvailabilityFailures = 0;
                state.CircuitOpenCount++;
                double multiplier = Math.Pow(2.0, Math.Min(6, state.CircuitOpenCount - 1));
                long ticks = (long)Math.Min(_maxCooldown.Ticks, _baseCooldown.Ticks * multiplier);
                state.CircuitOpenUntilUtc = DateTime.UtcNow.AddTicks(ticks);
            }
        }

        private static string Key(string providerId, string model)
        {
            return (providerId ?? string.Empty).Trim() + "\n" +
                   (model ?? string.Empty).Trim();
        }

        private State GetOrCreate(string providerId, string model)
        {
            string key = Key(providerId, model);
            State state;
            if (!_states.TryGetValue(key, out state))
            {
                state = new State();
                _states[key] = state;
            }
            return state;
        }
    }
}
