using System;

namespace OMNIX.Core.Ui
{
    /// <summary>
    /// Pure execution-speed presets for the compact composer status row.
    /// The control is a cycle button (no ComboBox popup, which misbehaved
    /// in the real Excel task pane): Normal → Fast → Instant → Slow.
    /// Fresh installs default to Normal; Slow is reached only by explicit
    /// cycling past Instant or by an explicit Settings-slider value, and a
    /// persisted Slow value is preserved (never silently reset).
    /// </summary>
    public static class ExecutionSpeed
    {
        // Per-stage visual pace only (not model speed). Old Normal
        // 800ms × 109 stages = ~87s of pure waiting. New: Instant 0,
        // Fast 100, Normal 250 (visible live build), Slow 700
        // (teaching). Labels say build speed in UI tooltip.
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

        public static int DelayFor(Preset preset)
        {
            switch (preset)
            {
                case Preset.Slow: return SlowMs;
                case Preset.Fast: return FastMs;
                case Preset.Instant: return InstantMs;
                default: return NormalMs;
            }
        }

        /// <summary>Next delay when the compact speed button is clicked.
        /// Custom slider values first snap to their bucket's successor.</summary>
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

        public static string LabelKey(int delayMs)
        {
            switch (PresetFor(delayMs))
            {
                case Preset.Slow: return "S.Speed.Slow";
                case Preset.Fast: return "S.Speed.Fast";
                case Preset.Instant: return "S.Speed.Instant";
                default: return "S.Speed.Normal";
            }
        }

        /// <summary>Compact elapsed clock for the composer status row:
        /// 0:07, 1:05, 1:02:03. Negative spans clamp to zero.</summary>
        public static string FormatElapsed(TimeSpan elapsed)
        {
            if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
            int totalSeconds = (int)elapsed.TotalSeconds;
            int hours = totalSeconds / 3600;
            int minutes = (totalSeconds % 3600) / 60;
            int seconds = totalSeconds % 60;
            return hours > 0
                ? hours + ":" + minutes.ToString("00") + ":" + seconds.ToString("00")
                : minutes + ":" + seconds.ToString("00");
        }

        /// <summary>After this long in a waiting/processing phase the status
        /// row adds precise still-waiting recovery guidance instead of
        /// looking silently stuck.</summary>
        public static readonly TimeSpan StillWaitingThreshold =
            TimeSpan.FromSeconds(20);

        public static bool IsStillWaiting(string phase, TimeSpan elapsed)
        {
            // Provider-waiting phases only; terminal phases
            // (complete/failed/cancelled/timeout/incomplete) and
            // Office stage execution are never "still waiting".
            return elapsed >= StillWaitingThreshold &&
                   (phase == "waiting" || phase == "processing" ||
                    phase == "preparing" || phase == "context_read" ||
                    phase == "skill_load" || phase == "provider_resolved" ||
                    phase == "provider_request_sent" ||
                    phase == "first_token" || phase == "streaming" ||
                    phase == "retry" || phase == "failover");
        }
    }
}
