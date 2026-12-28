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
            // Collapse whitespace runs and ZWNJ so "switch\n
            // provider" / ارائه‌دهنده spellings cannot slip past.
            var sb = new System.Text.StringBuilder(text.Length);
            bool lastSpace = false;
            foreach (char c in text.ToLowerInvariant())
            {
                // Zero-width/bidi marks are stripped outright:
                // "switch\u200bprovider" slipped past as one word.
                // mon0137: LRM/RLM/ALM (200e/200f/061c) were left
                // embedded, unlike Normalize which strips them.
                if (c == '\ufeff' ||
                    (c >= '\u202a' && c <= '\u202e') ||
                    (c >= '\u2066' && c <= '\u2069'))
                    continue;
                // ZWSP/ZWNJ act as the word separator they hide:
                // stripping them fused "switchprovider" into a
                // word no phrase matched.
                if (char.IsWhiteSpace(c) || c == '\u200c' ||
                    c == '\u200b' || c == '\u200d' ||
                    c == '\u200e' || c == '\u200f' ||
                    c == '\u061c')
                {
                    if (!lastSpace) sb.Append(' ');
                    lastSpace = true;
                }
                else { sb.Append(c); lastSpace = false; }
            }
            string t = sb.ToString();
            // mon1337: reworded dialog text slipped the fixed
            // phrase list ("Switch your provider", "switch:
            // provider", Arabic-yeh Persian, ezafe). Normalize
            // punctuation to spaces, fold Arabic ي/ك to Persian
            // ی/ک, drop the ezafe mark, then scan verb..noun
            // and noun..verb word windows.
            var nb = new System.Text.StringBuilder(t.Length);
            bool lastNbSpace = true;
            foreach (char c in t)
            {
                char ch = c == '\u064a' ? '\u06cc' :
                    c == '\u0643' ? '\u06a9' : c;
                if (ch == '\u0654') continue;
                if (char.IsLetterOrDigit(ch))
                { nb.Append(ch); lastNbSpace = false; }
                else if (!lastNbSpace)
                { nb.Append(' '); lastNbSpace = true; }
            }
            string n = " " + nb.ToString().Trim() + " ";
            string[] words = n.Split(
                new[] { ' ' },
                System.StringSplitOptions.RemoveEmptyEntries);
            // mon2137d26 guard reclassification: generic
            // verbs (try/use/select/choose) anywhere in a
            // +/- window flagged whole source files
            // ("model ... try {", "model select failed",
            // "provider endpoint privacy key change").
            // Strong verbs count before the noun, switch
            // also after it (mon1407), change/replace
            // after only when adjacent; weak verbs only
            // before the noun with an article/other word
            // ("try a different provider" -- also in the
            // phrase list below).
            var strong = new System.Collections.Generic.HashSet<string>(
                new[] { "switch", "switching", "change",
                        "changing", "replace" });
            var weak = new System.Collections.Generic.HashSet<string>(
                new[] { "select", "choose", "try", "use" });
            for (int i = 0; i < words.Length; i++)
            {
                bool noun = words[i] == "provider" ||
                    words[i] == "providers" ||
                    words[i] == "model" || words[i] == "models";
                if (!noun) continue;
                for (int j = System.Math.Max(0, i - 3);
                     j < i; j++)
                {
                    if (strong.Contains(words[j]))
                        return true;
                    if (weak.Contains(words[j]) &&
                        i - j <= 3 &&
                        (j + 1 == i ||
                         words[j + 1] == "a" ||
                         words[j + 1] == "an" ||
                         words[j + 1] == "another" ||
                         words[j + 1] == "different" ||
                         words[j + 1] == "other"))
                        return true;
                }
                for (int j = i + 1;
                     j < System.Math.Min(words.Length, i + 5);
                     j++)
                {
                    if (words[j] == "switch" ||
                        words[j] == "switching")
                        return true;
                    if (j == i + 1 &&
                        (words[j] == "change" ||
                         words[j] == "replace"))
                        return true;
                }
            }
            if (n.Contains(" مدل را تغییر ") ||
                n.Contains(" ارائه دهنده را تغییر ") ||
                n.Contains(" تعویض مدل ") ||
                n.Contains(" تعویض ارائه دهنده ") ||
                n.Contains(" ارائه دهنده دیگری ") ||
                n.Contains(" مدل دیگری "))
                return true;
            string fa = NormalizeLabel(text);
            // Integration phrase list on a punctuation-collapsed
            // copy ("switch: provider", "switch-provider").
            string tp = System.Text.RegularExpressions.Regex.Replace(
                t, @"[\s\-_/\\.,:;!?()\[\]]+", " ");
            if (tp.Contains("switch provider") ||
                tp.Contains("switch your provider") ||
                tp.Contains("switch your model") ||
                tp.Contains("switch the provider") ||
                tp.Contains("switch the model") ||
                tp.Contains("switch to another"))
                return true;
            return t.Contains("switch, provider") ||
                   t.Contains("change the provider") ||
                   t.Contains("switching providers") ||
                   t.Contains("switching provider") ||
                   t.Contains("switching model") ||
                   t.Contains("changing provider") ||
                   t.Contains("changing model") ||
                   t.Contains("switch provider") ||
                   t.Contains("switch-provider") ||
                   t.Contains("switch to a different") ||
                   t.Contains("switch model") ||
                   t.Contains("usable alternative") ||
                   t.Contains("another provider") ||
                   t.Contains("another model") ||
                   t.Contains("choose another") ||
                   t.Contains("pick a free provider") ||
                   t.Contains("pick a free model") ||
                   t.Contains("faster provider") ||
                   t.Contains("different model") ||
                   t.Contains("different provider") ||
                   t.Contains("switching provider") ||
                   t.Contains("switching model") ||
                   t.Contains("provider switch") ||
                   t.Contains("model switch") ||
                   t.Contains("select another") ||
                   t.Contains("pick another") ||
                   t.Contains("fallback provider") ||
                   t.Contains("fallback model") ||
                   t.Contains("alternative provider") ||
                   t.Contains("alternative model") ||
                   t.Contains("other provider") ||
                   t.Contains("other model") ||
                   t.Contains("backup model") ||
                   t.Contains("backup provider") ||
                   t.Contains("secondary model") ||
                   t.Contains("secondary provider") ||
                   t.Contains("alternate model") ||
                   t.Contains("alternate provider") ||
                   t.Contains("swap model") ||
                   t.Contains("swap provider") ||
                   t.Contains("switch to a free") ||
                   t.Contains("switch to another") ||
                   t.Contains("cheaper model") ||
                   t.Contains("cheaper provider") ||
                   t.Contains("faster model") ||
                   t.Contains("stronger model") ||
                   t.Contains("better model") ||
                   t.Contains("better provider") ||
                   t.Contains("smarter model") ||
                   t.Contains("larger model") ||
                   t.Contains("bigger model") ||
                   t.Contains("premium model") ||
                   t.Contains("premium provider") ||
                   t.Contains("use a free model") ||
                   t.Contains("try a free model") ||
                   t.Contains("newer model") ||
                   t.Contains("upgraded model") ||
                   t.Contains("flagship model") ||
                   t.Contains("paid model") ||
                   t.Contains("advanced model") ||
                   t.Contains("top model") ||
                   t.Contains("best model") ||
                   t.Contains("pro model") ||
                   t.Contains("more capable model") ||
                   t.Contains("capable model") ||
                   t.Contains("leading model") ||
                   t.Contains("latest model") ||
                   t.Contains("flagship provider") ||
                   t.Contains("powerful model") ||
                   t.Contains("frontier model") ||
                   t.Contains("superior model") ||
                   t.Contains("top-tier model") ||
                   t.Contains("state-of-the-art model") ||
                   t.Contains("elite model") ||
                   t.Contains("cutting-edge model") ||
                   t.Contains("next-gen model") ||
                   t.Contains("next-generation model") ||
                   t.Contains("high-end model") ||
                   t.Contains("professional model") ||
                   t.Contains("enterprise model") ||
                   t.Contains("commercial model") ||
                   t.Contains("ultimate model") ||
                   t.Contains("supreme model") ||
                   t.Contains("top-of-the-line model") ||
                   t.Contains("world-class model") ||
                   t.Contains("best-in-class model") ||
                   t.Contains("industry-leading model") ||
                   t.Contains("flagship-tier model") ||
                   t.Contains("first-class model") ||
                   t.Contains("top-rated model") ||
                   t.Contains("gold-standard model") ||
                   t.Contains("highest-rated model") ||
                   t.Contains("award-winning model") ||
                   t.Contains("industry-standard model") ||
                   t.Contains("market-leading model") ||
                   t.Contains("category-leading model") ||
                   t.Contains("best-selling model") ||
                   t.Contains("top-selling model") ||
                   t.Contains("most-trusted model") ||
                   t.Contains("highest-performing model") ||
                   t.Contains("most-popular model") ||
                   t.Contains("widely-used model") ||
                   t.Contains("fastest-growing model") ||
                   t.Contains("best-reviewed model") ||
                   t.Contains("most-recommended model") ||
                   t.Contains("highest-scoring model") ||
                   t.Contains("best-value model") ||
                   t.Contains("top-performing model") ||
                   t.Contains("highest-quality model") ||
                   t.Contains("top-ranked model") ||
                   t.Contains("most-intelligent model") ||
                   t.Contains("highest-accuracy model") ||
                   t.Contains("most-capable model") ||
                   t.Contains("best-equipped model") ||
                   t.Contains("top-choice model") ||
                   t.Contains("first-choice model") ||
                   t.Contains("top-pick model") ||
                   t.Contains("best-pick model") ||
                   t.Contains("editors-choice model") ||
                   t.Contains("preferred model") ||
                   t.Contains("celebrated model") ||
                   t.Contains("acclaimed model") ||
                   t.Contains("superior model") ||
                   t.Contains("distinguished model") ||
                   t.Contains("esteemed model") ||
                   t.Contains("notable model") ||
                   t.Contains("renowned model") ||
                   t.Contains("prestigious model") ||
                   t.Contains("eminent model") ||
                   t.Contains("illustrious model") ||
                   t.Contains("famed model") ||
                   t.Contains("prominent model") ||
                   text.Contains("مدل تخصصی‌تر") ||
                   text.Contains("مدل کامل‌تر") ||
                   text.Contains("مدل داناتر") ||
                   text.Contains("مدل دقیق‌تر") ||
                   text.Contains("مدل باهوش‌تر") ||
                   text.Contains("مدل محبوب‌تر") ||
                   text.Contains("مدل پرفروش‌تر") ||
                   text.Contains("مدل پرطرفدارتر") ||
                   text.Contains("مدل توصیه‌شده‌تر") ||
                   text.Contains("مدل باکیفیت‌تر") ||
                   text.Contains("مدل دقیق‌تر") ||
                   text.Contains("مدل منتخب") ||
                   text.Contains("مدل برجسته") ||
                   text.Contains("مدل نامدار") ||
                   text.Contains("مدل سرشناس") ||
                   text.Contains("مدل مشهور") ||
                   text.Contains("مدل هوشمندتر") ||
                   text.Contains("مدل توانمندتر") ||
                   text.Contains("مدل پیشرفته استفاده") ||
                   text.Contains("مدل حرفه‌ای") ||
                   text.Contains("مدل برتر") ||
                   text.Contains("مدل جدیدتر") ||
                   text.Contains("مدل پیشرفته‌تر") ||
                   text.Contains("مدل بهتر") ||
                   text.Contains("مدل قوی‌تر") ||
                   text.Contains("مدل بزرگ‌تر") ||
                   text.Contains("مدل ارزان‌تر") ||
                   text.Contains("مدل سریع‌تر") ||
                   text.Contains("مدل را عوض") ||
                   text.Contains("ارائه‌دهنده را تغییر") ||
                   text.Contains("ارائه دهنده را تغییر") ||
                   text.Contains("ارائه‌دهنده را عوض") ||
                   text.Contains("ارائه دهنده را عوض") ||
                   text.Contains("مدل جایگزین") ||
                   text.Contains("مدل دیگری") ||
                   text.Contains("ارائه‌دهنده دیگری") ||
                   text.Contains("ارائه دهنده دیگری") ||
                   text.Contains("مدل/ارائه‌دهنده دیگری") ||
                   text.Contains("مدل عوض") ||
                   text.Contains("مدل را تغییر") ||
                   text.Contains("مدل دیگر") ||
                   text.Contains("ارائه‌دهنده دیگر") ||
                   text.Contains("ارائه دهنده دیگر") ||
                   text.Contains("مدل پشتیبان") ||
                   text.Contains("ارائه‌دهنده پشتیبان") ||
                   text.Contains("مدل قدرتمندتر") ||
                   text.Contains("مدل را جایگزین") ||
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
