using System;

namespace OMNIX.Core.Ui
{
    /// <summary>
    /// Pure parsing/normalisation for the Settings page's numeric and
    /// execution-delay fields (no WPF, unit-tested on Linux). The page
    /// previously used int.TryParse directly: Persian digits typed in a
    /// Persian UI ("۵۰۰") failed the parse and silently reset the limit
    /// to the default, huge values were accepted unbounded, and saving
    /// Settings rewrote the chat speed picker's Instant (1 ms) to the
    /// slider minimum (100 ms) because the slider cannot represent it.
    /// </summary>
    public static class SettingsInput
    {
        public const int MinHistoryMessages = 10;
        public const int MaxHistoryMessages = 5000;
        public const int MinHistoryDays = 1;
        public const int MaxHistoryDays = 3650;
        public const string DefaultBusinessLocale =
            "Afghanistan; Dari; currency AFN";

        /// <summary>History limit from a text box: fa/ar digits accepted,
        /// blank/garbage keeps the fallback, result clamped to [min,max]
        /// so a typed 100000000 cannot make history retention unbounded.</summary>
        public static int ParseHistoryLimit(string text, int fallback,
            int min, int max)
        {
            int value;
            if (!TryParseLocalizedInt(text, out value))
                value = fallback;
            if (value < min) value = min;
            if (value > max) value = max;
            return value;
        }

        public static bool TryParseLocalizedInt(string text, out int value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string t = text.Trim();
            var chars = new System.Text.StringBuilder(t.Length);
            for (int i = 0; i < t.Length; i++)
            {
                char c = t[i];
                if (c >= '\u06F0' && c <= '\u06F9') c = (char)('0' + (c - '\u06F0'));
                else if (c >= '\u0660' && c <= '\u0669') c = (char)('0' + (c - '\u0660'));
                // Thousands separators as typed in fa/en
                // ("۱٬۰۰۰", "1,000", "1 000") are grouping, not
                // garbage that resets the limit to the fallback.
                else if (c == '\u066C' || c == ',' || c == ' ' ||
                         c == '\u00A0' || c == '\u2009')
                    continue;
                chars.Append(c);
            }
            return int.TryParse(chars.ToString(), out value);
        }

        /// <summary>Execution delay to persist from the Settings controls.
        /// Teaching mode keeps its 800 ms floor (its hint promises it);
        /// visible-steps off + teaching off means no staged delay; a
        /// sub-slider current delay (chat Instant = 1 ms) survives a
        /// Settings save that left the slider at its clamped minimum.</summary>
        public static int ExecutionDelayForSave(bool visibleSteps,
            bool teachingMode, int sliderValue, int currentDelayMs)
        {
            return ExecutionDelayForSave(visibleSteps, teachingMode,
                sliderValue, currentDelayMs, false);
        }

        /// <summary>Slider-untouched variant: the snap-to-tick slider
        /// cannot represent every stored delay (Normal 250 ms on a
        /// 100 ms tick grid snaps to 200/300 on load), so merely
        /// opening and leaving Settings silently rewrote the pace.
        /// When the user never moved the slider, the stored delay
        /// survives verbatim (teaching floor still applies).</summary>
        public static int ExecutionDelayForSave(bool visibleSteps,
            bool teachingMode, int sliderValue, int currentDelayMs,
            bool sliderUntouchedSinceLoad)
        {
            // Clamp both inputs: a hand-edited settings value or a
            // tool-set delay must not persist an absurd pace.
            sliderValue = Math.Max(0, Math.Min(5000, sliderValue));
            currentDelayMs = Math.Max(0, Math.Min(5000, currentDelayMs));
            int delay = visibleSteps ? sliderValue : 0;
            if (visibleSteps && sliderUntouchedSinceLoad &&
                currentDelayMs > 0)
                delay = currentDelayMs;
            else if (visibleSteps && currentDelayMs > 0 &&
                currentDelayMs < 100 && sliderValue <= 100)
                delay = currentDelayMs;
            if (teachingMode) delay = Math.Max(800, delay);
            return delay;
        }

        /// <summary>Monitor-safe token for a user-typed id (model /
        /// provider / skill): only a plain id-shaped value is
        /// recorded; anything else (a key pasted into the model
        /// box, detail-forging ';'/'=') becomes "&lt;invalid&gt;" so
        /// the bug file never carries it, even in structured
        /// fields that bypass detail redaction.</summary>
        public static string SafeMonitorToken(string value)
        {
            string v = (value ?? "").Trim();
            if (v.Length == 0 || v.Length > 80) return "<invalid>";
            for (int i = 0; i < v.Length; i++)
            {
                char c = v[i];
                bool ok = (c >= 'a' && c <= 'z') ||
                    (c >= 'A' && c <= 'Z') ||
                    (c >= '0' && c <= '9') ||
                    c == '.' || c == '-' || c == '_' || c == '/' ||
                    // '@' leads every Cloudflare Workers AI model id
                    // (@cf/meta/...); without it those models were
                    // always "<invalid>" in the bug monitor.
                    c == ':' || c == '+' || c == '@';
                if (!ok) return "<invalid>";
            }
            // Known API-key prefixes are never model ids, however short
            // or separator-rich (sk-proj-..., gsk_..., AIza... pasted
            // into the model box previously passed verbatim).
            string lower = v.ToLowerInvariant();
            foreach (string prefix in new[]
                     {
                         "sk-", "sk_", "gsk_", "xai-", "hf_", "nvapi-",
                         "csk-", "pplx-", "r8_", "fw_", "pa-", "aiza",
                         "aq.", "ghp_", "gho_", "ghu_", "ghs_", "ghr_",
                         "github_pat_", "xoxb-", "xoxp-", "akia", "asia",
                         "ya29.", "glpat-", "eyj"
                     })
                if (lower.StartsWith(prefix, StringComparison.Ordinal))
                    return "<invalid>";
            // Key-shaped long opaque tokens are never model ids, but
            // length/case alone must not block real long ids
            // (DeepSeek-R1-Distill-Qwen-32B-Instruct is 38 chars of
            // mixed case joined only by '-'). Judge by segment shape:
            // a key is random chunks (upper+lower+digit in one chunk,
            // or several long lower+digit chunks, or a UUID); a model
            // id is word/number segments. Separators do NOT exempt a
            // token: a JWT or ya29.* OAuth token contains '.'/'-'
            // and previously passed verbatim.
            if (v.Length >= 32)
            {
                if (IsUuidShape(v)) return "<invalid>";
                string[] segments = v.Split('-', '_', '/', ':', '.', '+', '@');
                int randomChunks = 0, lowerDigitChunks = 0;
                foreach (string segment in segments)
                {
                    bool up = false, low = false, dig = false;
                    foreach (char c in segment)
                    {
                        if (c >= 'A' && c <= 'Z') up = true;
                        else if (c >= 'a' && c <= 'z') low = true;
                        else if (c >= '0' && c <= '9') dig = true;
                    }
                    if (segment.Length >= 6 && up && low && dig)
                        randomChunks++;
                    else if (segment.Length >= 8 && low && dig && !up)
                        lowerDigitChunks++;
                }
                if (segments.Length == 1)
                    // One opaque 32+ chunk with no separator at all
                    // is never a model id.
                    return "<invalid>";
                else if (randomChunks >= 2 || lowerDigitChunks >= 3)
                    return "<invalid>";
            }
            return v;
        }

        private static bool IsUuidShape(string v)
        {
            if (v.Length != 36 || v[8] != '-' || v[13] != '-' ||
                v[18] != '-' || v[23] != '-') return false;
            for (int i = 0; i < v.Length; i++)
            {
                if (i == 8 || i == 13 || i == 18 || i == 23) continue;
                char c = v[i];
                bool hex = (c >= '0' && c <= '9') ||
                    (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            return true;
        }

        /// <summary>Blank business defaults fall back to the shipped
        /// Afghan default instead of persisting an empty string the
        /// next load would show as a blank, unexplained field.</summary>
        public static string NormalizeBusinessLocale(string text)
        {
            string t = (text ?? "").Trim();
            if (t.Length == 0) return DefaultBusinessLocale;
            // Bounded: this string is persisted and injected into
            // prompts; an unbounded paste bloats both. Never split
            // a surrogate pair at the cap: a lone surrogate would
            // persist and inject as a broken character.
            if (t.Length <= 200) return t;
            int cut = 200;
            if (char.IsHighSurrogate(t[cut - 1])) cut--;
            return t.Substring(0, cut);
        }
    }
}
