using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace OMNIX.Core.Agent
{
    /// <summary>Pure phase-level waiting diagnosis. Records only phase
    /// names, bounded redacted labels and elapsed time; never prompts,
    /// document content, keys or endpoints.</summary>
    public sealed class RequestPhaseTracker
    {
        public static readonly string[] KnownPhases = {
            "context_read","skill_load","provider_resolved","provider_request_sent",
            "first_token","streaming","tool_call_received","plan_compile",
            "confirmation_wait","stage_execution","stage_verify","timeout",
            "skill_loaded_waiting_build","deterministic_rescue",
            "text_protocol","tool_repair","no_valid_answer",
            // Real gateway phases: missing here, they collapsed to
            // context_read, which EmitActivity treats as a new-request
            // burst start — activity total reset to ~0 mid-request.
            "alignment_guard","execution_plan","intent_route",
            "retry","failover","complete","failed","cancelled","incomplete" };
        // Request-terminal phases: nothing is being waited on any more,
        // so heartbeat/still-waiting must stop and waitingFor is none.
        // A later non-terminal transition (repair/failover round) may
        // legitimately follow a per-tool failed/timeout/incomplete.
        public static bool IsTerminalPhase(string phase)
        {
            switch (NormalizePhase(phase)) {
                case "complete": case "failed": case "cancelled":
                case "timeout": case "incomplete": return true;
                default: return false;
            }
        }
        private readonly Func<long> _nowMs;
        private long _phaseStartedMs;
        private long _lastHeartbeatMs;
        private bool _hasTransitioned;
        public string Phase { get; private set; }
        public string Detail { get; private set; }
        public string Provider { get; private set; }
        public string Model { get; private set; }
        public List<string> History { get; private set; }

        public RequestPhaseTracker(Func<long> nowMs = null)
        {
            // Monotonic Stopwatch clock, not TickCount & int.MaxValue:
            // that wraps every ~24.8 days of uptime, after which
            // PhaseElapsedMs collapsed to 0 and HeartbeatDue could
            // never fire again for a phase spanning the wrap (the
            // "still waiting" diagnosis silently died).
            _nowMs = nowMs ?? (() => Stopwatch.GetTimestamp() * 1000 /
                Stopwatch.Frequency);
            Phase = "context_read"; Detail = ""; History = new List<string>();
            _phaseStartedMs = _nowMs(); _lastHeartbeatMs = _phaseStartedMs;
        }
        public long PhaseElapsedMs { get { return Math.Max(0, _nowMs() - _phaseStartedMs); } }
        public void SetProvider(string provider, string model)
        { Provider = Safe(provider, 64); Model = Safe(model, 96); }
        public string PreviousPhase { get; private set; }
        public string Transition(string phase, string detail = null)
        {
            phase = NormalizePhase(phase);
            // Idle gap before a new request is not waiting: first
            // transition out of a terminal phase (or re-entering
            // context_read after terminal) starts fresh instead of
            // reporting previousElapsedMs=1143000 (Ali file).
            // The tracker lives as long as the pane: the first
            // transition's "previous" phase is pane idle time, not
            // waiting (same idle-gap rule as terminal -> new request).
            bool freshStart = !_hasTransitioned ||
                (IsTerminalPhase(Phase) && !IsTerminalPhase(phase));
            _hasTransitioned = true;
            long elapsed = freshStart ? 0 : PhaseElapsedMs;
            PreviousPhase = Phase;
            History.Add(Phase + ":" + elapsed + "ms");
            if (History.Count > 64) History.RemoveAt(0);
            Phase = phase; Detail = Safe(detail, 160);
            _phaseStartedMs = _nowMs(); _lastHeartbeatMs = _phaseStartedMs;
            return Diagnostic(elapsed);
        }
        public bool HeartbeatDue(long intervalMs = 10000)
        {
            if (!_hasTransitioned || IsTerminalPhase(Phase)) return false;
            long now = _nowMs();
            if (now - _lastHeartbeatMs < Math.Max(1000, intervalMs)) return false;
            _lastHeartbeatMs = now; return true;
        }
        public string Diagnostic(long previousElapsedMs = -1)
        {
            return "phase=" + Phase + ";phaseElapsedMs=" + PhaseElapsedMs +
                (PreviousPhase != null ? ";previousPhase=" + PreviousPhase : "") +
                (previousElapsedMs >= 0 ? ";previousElapsedMs=" + previousElapsedMs : "") +
                ";provider=" + (Provider ?? "unknown") + ";model=" + (Model ?? "unknown") +
                ";waitingFor=" + WaitingFor(Phase) +
                (Detail.Length > 0 ? ";detail=" + Detail : "");
        }
        public static string NormalizePhase(string phase)
        {
            string p = (phase ?? "").Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_');
            // Return the allowlist constant itself, never input-derived
            // text, so only known phase names can reach logs/UI.
            foreach (string known in KnownPhases) if (p == known) return known;
            switch (p) {
                case "preparing": case "processing": return "context_read";
                // Real caller names: collapsing them to context_read
                // reset the activity burst clock mid-request.
                case "provider_retry": return "retry";
                case "waiting": return "provider_request_sent";
                case "preview": return "confirmation_wait";
                case "apply": case "repair": return "stage_execution";
                case "verify": case "verified": return "stage_verify";
                default: return "context_read";
            }
        }
        public static string WaitingFor(string phase)
        {
            if (IsTerminalPhase(phase)) return "none";
            switch (NormalizePhase(phase)) {
                case "provider_request_sent": return "provider_first_token";
                case "first_token": case "streaming": return "provider_stream";
                case "confirmation_wait": return "user_apply_or_cancel";
                case "stage_execution": return "office_write";
                case "stage_verify": return "office_readback";
                case "skill_loaded_waiting_build":
                    return "build_database_tool_call";
                case "deterministic_rescue":
                    return "inline_confirmation_or_build";
                case "text_protocol": return "model_text_tool_call";
                case "tool_repair": return "repaired_tool_call";
                case "no_valid_answer": return "none";
                case "retry": return "provider_retry";
                case "failover": return "alternate_provider";
                default: return NormalizePhase(phase);
            }
        }
        public static string Safe(string value, int max)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            // Canonical export-grade redaction (keys, bearer tokens,
            // URLs, emails, paths) instead of a hand-rolled pattern:
            // one sanitizer for every log-bound label.
            string s = Logging.LogRedactor.RedactForExport(value.Trim());
            s = Regex.Replace(s, @"\s+", " ");
            if (s.Length <= max) return s;
            // Never split a surrogate pair: a lone high surrogate in
            // a log/UI label renders as U+FFFD and can break strict
            // JSON/text encoders downstream.
            int cut = max;
            if (cut > 0 && char.IsHighSurrogate(s[cut - 1])) cut--;
            return s.Substring(0, cut);
        }
    }
}
