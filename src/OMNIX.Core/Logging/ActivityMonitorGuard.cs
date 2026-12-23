using System;
using System.Collections.Generic;

namespace OMNIX.Core.Logging
{
    /// <summary>
    /// Particle-level guard for Ali's live-activity rules, which the
    /// monitor previously could not see at all (ChatView recorded no
    /// BugMonitor particle for the header, the chronological lines or
    /// Stop latency, so a wrong header / hour-only timestamp / slow
    /// Stop left no trace in omnix-bugs.json):
    ///  1. While waiting, the header is ONLY the localized
    ///     "Waiting for model" label — no operation, provider, round
    ///     or Ctrl+C suffix. Stopping is the only other visible
    ///     state; empty is legal only when nothing is being waited
    ///     on (idle/terminal). Empty while waiting is exactly the
    ///     "activity showed nothing" class Ali saw in Excel, so it
    ///     must produce a particle, not silence.
    ///  2. Activity lines are chronological (old top, latest bottom)
    ///     with a full HH:mm:ss stamp; an hour-only stamp makes order
    ///     unprovable within the hour.
    ///  3. Stop reacts immediately: request-to-idle latency over the
    ///     warn budget is a finding, over the fail budget an error.
    ///  4. No switch-provider / usable-alternative dialog text may
    ///     ever be produced; the selected model stays.
    /// Pure and host-safe: verdict strings only, never throws.
    /// </summary>
    public static class ActivityMonitorGuard
    {
        public const long StopWarnMs = 1000;
        public const long StopFailMs = 5000;

        /// <summary>"" = legal; otherwise a stable violation token.
        /// Idle/terminal form: an empty header is legal.</summary>
        public static string HeaderViolation(string header,
            string waitingLabel, string stoppingLabel)
        {
            return HeaderViolation(header, waitingLabel, stoppingLabel,
                false);
        }

        /// <summary>"" = legal; otherwise a stable violation token.
        /// expectVisible=true while a request is busy and not in a
        /// terminal phase: the Waiting/Stopping header MUST be on
        /// screen, so empty is header_empty_while_waiting.</summary>
        public static string HeaderViolation(string header,
            string waitingLabel, string stoppingLabel, bool expectVisible)
        {
            string h = (header ?? "").Trim();
            if (h.Length == 0)
                return expectVisible ? "header_empty_while_waiting" : "";
            if (h == (waitingLabel ?? "").Trim()) return "";
            if (h == (stoppingLabel ?? "").Trim()) return "";
            string w = (waitingLabel ?? "").Trim();
            if (w.Length > 0 && h.StartsWith(w, StringComparison.Ordinal))
                return "header_suffix_after_waiting";
            if (h.IndexOf("Still waiting", StringComparison.OrdinalIgnoreCase) >= 0 ||
                h.IndexOf("provider", StringComparison.OrdinalIgnoreCase) >= 0)
                return "header_forbidden_waiting_text";
            return "header_not_waiting_only";
        }

        /// <summary>True only for a full HH:mm:ss (24h) stamp.</summary>
        public static bool IsFullTimeStamp(string stamp)
        {
            if (stamp == null || stamp.Length != 8) return false;
            if (stamp[2] != ':' || stamp[5] != ':') return false;
            for (int i = 0; i < 8; i++)
            {
                if (i == 2 || i == 5) continue;
                if (stamp[i] < '0' || stamp[i] > '9') return false;
            }
            int hh = (stamp[0] - '0') * 10 + (stamp[1] - '0');
            int mm = (stamp[3] - '0') * 10 + (stamp[4] - '0');
            int ss = (stamp[6] - '0') * 10 + (stamp[7] - '0');
            return hh < 24 && mm < 60 && ss < 60;
        }

        /// <summary>Index of the first out-of-order (decreasing)
        /// elapsed-ms entry, or -1 when chronological. Equal is legal
        /// (several steps inside one millisecond).</summary>
        public static int FirstOutOfOrder(IList<long> elapsedMs)
        {
            if (elapsedMs == null) return -1;
            for (int i = 1; i < elapsedMs.Count; i++)
                if (elapsedMs[i] < elapsedMs[i - 1]) return i;
            return -1;
        }

        /// <summary>"ok" | "warning" | "error" for Stop latency.
        /// Negative (clock skew) is clamped to ok, never a finding.</summary>
        public static string StopLatencyVerdict(long latencyMs)
        {
            if (latencyMs > StopFailMs) return "error";
            if (latencyMs > StopWarnMs) return "warning";
            return "ok";
        }

        /// <summary>True when text is switch-provider / alternative
        /// dialog wording that must never reach the user (fa+en).</summary>
        public static bool IsForbiddenSwitchText(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string t = text.ToLowerInvariant();
            return t.Contains("switch provider") ||
                   t.Contains("switch-provider") ||
                   t.Contains("usable alternative") ||
                   t.Contains("another provider") ||
                   text.Contains("ارائه‌دهنده را عوض") ||
                   text.Contains("ارائه دهنده را عوض") ||
                   text.Contains("مدل جایگزین");
        }
    }
}
