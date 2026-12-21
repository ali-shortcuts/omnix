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
            var chars = new char[t.Length];
            for (int i = 0; i < t.Length; i++)
            {
                char c = t[i];
                if (c >= '\u06F0' && c <= '\u06F9') c = (char)('0' + (c - '\u06F0'));
                else if (c >= '\u0660' && c <= '\u0669') c = (char)('0' + (c - '\u0660'));
                chars[i] = c;
            }
            return int.TryParse(new string(chars), out value);
        }

        /// <summary>Execution delay to persist from the Settings controls.
        /// Teaching mode keeps its 800 ms floor (its hint promises it);
        /// visible-steps off + teaching off means no staged delay; a
        /// sub-slider current delay (chat Instant = 1 ms) survives a
        /// Settings save that left the slider at its clamped minimum.</summary>
        public static int ExecutionDelayForSave(bool visibleSteps,
            bool teachingMode, int sliderValue, int currentDelayMs)
        {
            int delay = visibleSteps ? sliderValue : 0;
            if (visibleSteps && currentDelayMs > 0 && currentDelayMs < 100
                && sliderValue <= 100)
                delay = currentDelayMs;
            if (teachingMode) delay = Math.Max(800, delay);
            return delay;
        }

        /// <summary>Blank business defaults fall back to the shipped
        /// Afghan default instead of persisting an empty string the
        /// next load would show as a blank, unexplained field.</summary>
        public static string NormalizeBusinessLocale(string text)
        {
            string t = (text ?? "").Trim();
            return t.Length == 0 ? DefaultBusinessLocale : t;
        }
    }
}
