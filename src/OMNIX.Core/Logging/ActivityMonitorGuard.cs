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
        /// Unknown-expectation form: empty, waiting and stopping
        /// are all legal shapes.</summary>
        public static string HeaderViolation(string header,
            string waitingLabel, string stoppingLabel)
        {
            return HeaderViolationCore(header, waitingLabel,
                stoppingLabel, -1);
        }

        /// <summary>"" = legal; otherwise a stable violation token.
        /// expectVisible=true while a request is busy and not in a
        /// terminal phase: the Waiting/Stopping header MUST be on
        /// screen, so empty is header_empty_while_waiting.
        /// expectVisible=false is terminal/idle: a Waiting/Stopping
        /// header still on screen is header_stale_while_idle (the
        /// stuck-activity class), not legal.</summary>
        public static string HeaderViolation(string header,
            string waitingLabel, string stoppingLabel, bool expectVisible)
        {
            return HeaderViolationCore(header, waitingLabel,
                stoppingLabel, expectVisible ? 1 : 0);
        }

        // Bidi marks, ZWNJ and Arabic/Persian letter variants in a
        // rendered label false-positived the ordinal compare.
        private static string NormalizeLabel(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new System.Text.StringBuilder();
            bool lastSpace = true;
            foreach (char ch in text)
            {
                if (ch == '\u200e' || ch == '\u200f' ||
                    ch == '\u200c' || ch == '\u200d' ||
                    ch == '\u0640' || ch == '\u0654' ||
                    (ch >= '\u064b' && ch <= '\u0652') ||
                    ch == '\ufeff' ||
                    (ch >= '\u202a' && ch <= '\u202e') ||
                    (ch >= '\u2066' && ch <= '\u2069'))
                    continue;
                char c = ch;
                if (c == '\u064a') c = '\u06cc'; // Arabic yeh -> Persian
                if (c == '\u0643') c = '\u06a9'; // Arabic kaf -> Persian
                if (char.IsWhiteSpace(c))
                {
                    if (!lastSpace) sb.Append(' ');
                    lastSpace = true;
                    continue;
                }
                sb.Append(c);
                lastSpace = false;
            }
            return sb.ToString().Trim();
        }

        private static string HeaderViolationCore(string header,
            string waitingLabel, string stoppingLabel, int expect)
        {
            string h = NormalizeLabel(header);
            string w = NormalizeLabel(waitingLabel);
            string st = NormalizeLabel(stoppingLabel);
            if (h.Length == 0)
                return expect == 1 ? "header_empty_while_waiting" : "";
            if (string.Equals(h, w, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(h, st, StringComparison.OrdinalIgnoreCase))
                return expect == 0 ? "header_stale_while_idle" : "";
            if (w.Length > 0 && h.StartsWith(w, StringComparison.OrdinalIgnoreCase))
                return "header_suffix_after_waiting";
            if (h.IndexOf("Still waiting", StringComparison.OrdinalIgnoreCase) >= 0 ||
                h.IndexOf("provider", StringComparison.OrdinalIgnoreCase) >= 0 ||
                h.Contains("هنوز منتظر") ||
                h.Contains("منتظر ارائه"))
                return "header_forbidden_waiting_text";
            return "header_not_waiting_only";
        }

        /// <summary>True only for a full HH:mm:ss (24h) stamp.</summary>
        public static bool IsFullTimeStamp(string stamp)
        {
            // The fa UI renders Persian digits; fold them (and
            // Arabic-Indic) before the shape check.
            if (stamp != null)
            {
                var folded = new System.Text.StringBuilder(stamp.Length);
                foreach (char ch in stamp)
                {
                    if (ch >= '\u06f0' && ch <= '\u06f9')
                        folded.Append((char)('0' + ch - '\u06f0'));
                    else if (ch >= '\u0660' && ch <= '\u0669')
                        folded.Append((char)('0' + ch - '\u0660'));
                    else if (ch >= '\uff10' && ch <= '\uff19')
                        folded.Append((char)('0' + ch - '\uff10'));
                    else if (ch == '\uff1a') folded.Append(':');
                    else if (ch == '\u200e' || ch == '\u200f' ||
                             ch == '\ufeff') { /* bidi mark */ }
                    else folded.Append(ch);
                }
                stamp = folded.ToString();
            }
            if (stamp != null) stamp = stamp.Trim();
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
            // Collapse whitespace/punctuation variants ("switch
            //  provider", "switch\nprovider") before matching.
            string t = System.Text.RegularExpressions.Regex.Replace(
                text.ToLowerInvariant(), @"[\s\-_/\\.,:;!?()\[\]]+", " ");
            string fa = NormalizeLabel(text);
            return t.Contains("switch provider") ||
                   t.Contains("switch your provider") ||
                   t.Contains("switch your model") ||
                   t.Contains("switch the provider") ||
                   t.Contains("switch the model") ||
                   t.Contains("switch to another") ||
                   t.Contains("switch model") ||
                   System.Text.RegularExpressions.Regex.IsMatch(t,
                       @"\bchange provider\b") ||
                   t.Contains("change your provider") ||
                   t.Contains("change your model") ||
                   System.Text.RegularExpressions.Regex.IsMatch(t,
                       @"\bchange model\b") ||
                   t.Contains("different provider") ||
                   t.Contains("different model") ||
                   t.Contains("another provider") ||
                   t.Contains("another model") ||
                   t.Contains("usable alternative") ||
                   t.Contains("switching provider") ||
                   t.Contains("switching model") ||
                   fa.Contains("ارائهدهنده را عوض") ||
                   fa.Contains("ارائه دهنده را عوض") ||
                   fa.Contains("مدل جایگزین") ||
                   fa.Contains("مدل دیگری") ||
                   // دیگر + verb (very common fa phrasing):
                   // «یک مدل دیگر انتخاب کنید» matched nothing.
                   System.Text.RegularExpressions.Regex.IsMatch(fa,
                       "(مدل|ارائهدهنده|ارائه دهنده) دیگر") ||
                   fa.Contains("مدل دیگر") ||
                   fa.Contains("ارائهدهنده دیگر") ||
                   fa.Contains("ارائه دهنده دیگر") ||
                   fa.Contains("ارائهدهنده دیگری") ||
                   fa.Contains("تغییر ارائهدهنده") ||
                   fa.Contains("تعویض مدل") ||
                   fa.Contains("تعویض ارائهدهنده") ||
                   fa.Contains("تعویض ارائه دهنده") ||
                   System.Text.RegularExpressions.Regex.IsMatch(fa,
                       "(مدل|ارائهدهنده|ارائه دهنده) دیگری") ||
                   fa.Contains("مدل را عوض") ||
                   fa.Contains("عوض کردن مدل") ||
                   fa.Contains("تغییر مدل") ||
                   fa.Contains("ارائهدهنده جایگزین") ||
                   fa.Contains("ارائه دهنده جایگزین") ||
                   fa.Contains("را در تنظیمات عوض") ||
                   fa.Contains("را در تنظیمات تغییر") ||
                   // Object-first fa forms: مدل را تغییر دهید /
                   // ارائه‌دهنده را تغییر دهید escaped every
                   // verb-first pattern above.
                   System.Text.RegularExpressions.Regex.IsMatch(fa,
                       "(مدل|ارائهدهنده|ارائه دهنده) را (تغییر|عوض|جایگزین)") ||
                   // New-model fa forms: مدل جدیدی انتخاب کنید /
                   // ارائه‌دهنده جدید انتخاب کنید escaped.
                   System.Text.RegularExpressions.Regex.IsMatch(fa,
                       "(مدل|ارائهدهنده|ارائه دهنده) (جدیدی|جدید|بهتری|بهتر)") ||
                   fa.Contains("هنوز منتظر ارائه") ||
                   fa.Contains("منتظر ارائهدهنده") ||
                   fa.Contains("منتظر ارائه دهنده") ||
                   // switch/select/choose/try ... new/another/
                   // different model/provider.
                   System.Text.RegularExpressions.Regex.IsMatch(t,
                       @"\b(switch|select|choose|try|change|pick|use|move|migrate)\b.{0,40}\b(new|another|different|better)\b.{0,20}\b(model|provider)\b") ||
                   System.Text.RegularExpressions.Regex.IsMatch(t,
                       @"\b(switch|change)\s+(to\s+)?(a\s+|the\s+|your\s+|his\s+|her\s+|their\s+)?(model|provider)\b") ||
                   // "switch to a better model" / "pick a new
                   // model": adjective between article and noun.
                   System.Text.RegularExpressions.Regex.IsMatch(t,
                       @"\b(switch|select|choose|try|change|pick|use|move|migrate)\s+(to\s+)?(a\s+|the\s+)?(new|another|different|better)\s+(model|provider)\b") ||
                   // swap/replace the model; choose a working/
                   // usable model escaped every verb/adjective.
                   System.Text.RegularExpressions.Regex.IsMatch(t,
                       @"\b(swap|replace)\s+(the\s+|your\s+)?(model|provider)\b") ||
                   System.Text.RegularExpressions.Regex.IsMatch(t,
                       @"\b(switch|select|choose|try|change|pick|use|swap|replace)\s+(to\s+)?(a\s+|the\s+)?(working|usable)\s+(model|provider)\b") ||
                   t.Contains("try a model") ||
                   t.Contains("switch model") ||
                   t.Contains("pick a free") ||
                   text.Contains("ارائه‌دهنده را عوض") ||
                   text.Contains("ارائه دهنده را عوض") ||
                   text.Contains("مدل جایگزین") ||
                   text.Contains("مدل دیگری") ||
                   text.Contains("ارائه‌دهنده دیگری") ||
                   text.Contains("ارائه دهنده دیگری");
        }
    }
}
