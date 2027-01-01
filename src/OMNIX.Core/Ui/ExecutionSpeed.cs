using System;

namespace OMNIX.Core.Ui
{
    /// <summary>
    /// Pure execution-speed presets (per-stage visual pace). There is
    /// no speed button in the composer: pace is chosen by the Settings
    /// stage-pause slider or the model settings tool. Fresh installs
    /// default to Normal; a persisted Slow value is preserved (never
    /// silently reset).
    /// </summary>
    public static class ExecutionSpeed
    {
        // Visual pace preset only (not model speed): Instant 0,
        // Fast 100, Normal 250, Slow 700 (teaching). The preset
        // is spent from a per-request total budget
        // (VisualLoop.MaxTotalPaceMsPerRequest), never multiplied
        // by stage count. Labels say build speed in UI tooltip.
        public const int SlowMs = 700;
        public const int NormalMs = 250;
        public const int FastMs = 100;
        public const int InstantMs = 0;

        public enum Preset { Slow, Normal, Fast, Instant }

        public static Preset PresetFor(int delayMs)
        {
            if (delayMs >= 500) return Preset.Slow;
            if (delayMs >= 175) return Preset.Normal;
            if (delayMs >= 50) return Preset.Fast;
            return Preset.Instant;
        }

        /// <summary>Next preset delay in the Normal → Fast → Instant →
        /// Slow cycle. Custom slider values first snap to their bucket's
        /// successor.</summary>
        public static int NextDelay(int delayMs)
        {
            switch (PresetFor(delayMs))
            {
                case Preset.Normal: return FastMs;
                case Preset.Fast: return InstantMs;
                case Preset.Instant: return SlowMs;
                default: return NormalMs;
            }
        }

        /// <summary>Compact elapsed clock for the composer status row:
        /// 0:07, 1:05, 1:02:03. Negative spans clamp to zero.</summary>
        public static string FormatElapsed(TimeSpan elapsed)
        {
            if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
            // Clamp before the int cast: a huge span overflowed.
            if (elapsed.TotalSeconds > 359999)
                elapsed = TimeSpan.FromSeconds(359999);
            int totalSeconds = (int)elapsed.TotalSeconds;
            int hours = totalSeconds / 3600;
            int minutes = (totalSeconds % 3600) / 60;
            int seconds = totalSeconds % 60;
            return hours > 0
                ? hours + ":" + minutes.ToString("00") + ":" + seconds.ToString("00")
                : minutes + ":" + seconds.ToString("00");
        }

    }
}
