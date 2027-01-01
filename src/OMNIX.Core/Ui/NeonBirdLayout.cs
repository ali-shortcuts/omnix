using System;
using System.Collections.Generic;

namespace OMNIX.Core.Ui
{
    /// <summary>
    /// Neon code-bird welcome layout (Ali approved image
    /// 2026-12-31): a bird formed from READABLE code glyphs
    /// (&lt;/&gt;, {}, [], =&gt;, # …) sweeping over a glowing A
    /// with a tilted orbit ring and core orb, on black. The hero
    /// shows exactly two texts — the Preview pill and
    /// "How can OMNIX help?" — nothing else.
    ///
    /// Pure deterministic geometry (no WPF): the view materializes
    /// the glyphs once and animates transforms only. Glyph count
    /// is bounded so the pane never pays for the decoration during
    /// real work; animation pauses while hidden or busy
    /// (<see cref="ShouldAnimate"/>).
    /// </summary>
    public static class NeonBirdLayout
    {
        public const double CanvasSize = 300;
        public const int MaxGlyphs = 84;
        // Readability floor (Ali's one change to the approved
        // design: the code on the bird must be READABLE). The
        // old field ran 7-10px at opacity 0.35 for the scatter/
        // filament glyphs — illegible specks, and the twinkle
        // layer multiplied them dimmer still. No glyph is now
        // smaller than 11px or fainter than 0.75 before twinkle.
        public const double MinGlyphSize = 11;
        public const double MinGlyphOpacity = 0.75;

        // A mark centre and orbit geometry (logical canvas units).
        public const double ACenterX = 150;
        public const double ACenterY = 196;
        public const double OrbitRadiusX = 108;
        public const double OrbitRadiusY = 40;
        public const double OrbitTiltDegrees = -20;

        private static readonly string[] GlyphSet =
        {
            "</>", "{}", "[]", "=>", "#", ";", "()",
            "0", "1", "&&", "::", "/*", "*/", "+=", "!="
        };

        public sealed class Glyph
        {
            public string Text;
            public double X;
            public double Y;
            public double Size;
            public double Opacity;
            public int TwinkleGroup; // 0..2, phase-offset opacity
        }

        /// <summary>Animation runs only for a visible, idle,
        /// empty chat with OS motion allowed. Hidden pane, busy
        /// request, existing messages or reduced motion all pause
        /// it — the still mark remains.</summary>
        public static bool ShouldAnimate(bool heroVisible,
            bool busy, bool motionAllowed)
        {
            return heroVisible && !busy && motionAllowed;
        }

        /// <summary>Point on the tilted orbit ellipse at angle
        /// <paramref name="angleRadians"/> around the A.</summary>
        public static void OrbitPoint(double angleRadians,
            out double x, out double y)
        {
            double ex = OrbitRadiusX * Math.Cos(angleRadians);
            double ey = OrbitRadiusY * Math.Sin(angleRadians);
            double tilt = OrbitTiltDegrees * Math.PI / 180.0;
            double cos = Math.Cos(tilt), sin = Math.Sin(tilt);
            x = ACenterX + ex * cos - ey * sin;
            y = ACenterY + ex * sin + ey * cos;
        }

        /// <summary>Deterministic glyph field: wing sweep,
        /// head/body, tail swirl around the A, sparse scatter.
        /// Same layout every open (no random reshuffle).</summary>
        public static List<Glyph> Glyphs()
        {
            var glyphs = new List<Glyph>(MaxGlyphs);
            int seed = 0;

            // Wing: quadratic sweep from far left up to the head.
            AddCurve(glyphs, ref seed, 26,
                4, 128, 84, 34, 188, 92, 13, 30);
            // Second wing filament, lower and fainter.
            AddCurve(glyphs, ref seed, 14,
                2, 158, 76, 92, 176, 108, 9, 22);
            // Head/body: short arc tightening to the beak.
            AddCurve(glyphs, ref seed, 10,
                176, 108, 196, 84, 224, 104, 5, 12);
            // Tail swirl: arc sweeping under/around the A.
            for (int i = 0; i < 22; i++)
            {
                double t = i / 21.0;
                double angle = (150 + 250 * t) * Math.PI / 180.0;
                double radius = 138 - 42 * t;
                double x = 150 + radius * Math.Cos(angle);
                double y = 188 + radius * 0.82 * Math.Sin(angle);
                Add(glyphs, ref seed, x, y, 10, 16);
            }
            // Sparse scatter upper-right, like the approved image.
            for (int i = 0; i < 12; i++)
            {
                double x = 196 + Hash(seed * 7 + 1) * 96;
                double y = 8 + Hash(seed * 13 + 2) * 92;
                Add(glyphs, ref seed, x, y, 7, 8);
            }
            return glyphs;
        }

        private static void AddCurve(List<Glyph> glyphs,
            ref int seed, int count,
            double x0, double y0, double x1, double y1,
            double x2, double y2, double jitter, double spread)
        {
            for (int i = 0; i < count; i++)
            {
                double t = count == 1 ? 0 : i / (double)(count - 1);
                double u = 1 - t;
                double x = u * u * x0 + 2 * u * t * x1 + t * t * x2;
                double y = u * u * y0 + 2 * u * t * y1 + t * t * y2;
                // Deterministic perpendicular-ish jitter so the
                // filament reads as flowing code, not a dotted line.
                x += (Hash(seed * 3 + 5) - 0.5) * spread;
                y += (Hash(seed * 5 + 9) - 0.5) * jitter * 2;
                Add(glyphs, ref seed, x, y, 10, 18);
            }
        }

        private static void Add(List<Glyph> glyphs, ref int seed,
            double x, double y, double minSize, double sizeSpan)
        {
            if (glyphs.Count >= MaxGlyphs) return;
            double h = Hash(seed * 11 + 3);
            glyphs.Add(new Glyph
            {
                Text = GlyphSet[seed % GlyphSet.Length],
                X = Clamp(x, 0, CanvasSize - 24),
                Y = Clamp(y, 0, CanvasSize - 16),
                Size = Math.Max(MinGlyphSize,
                    minSize + h * sizeSpan * 0.35),
                Opacity = MinGlyphOpacity +
                    (1 - MinGlyphOpacity) * Hash(seed * 17 + 7),
                TwinkleGroup = seed % 3
            });
            seed++;
        }

        // Stable 0..1 hash (no Random: identical hero each open).
        private static double Hash(int n)
        {
            unchecked
            {
                int v = n * 1103515245 + 12345;
                v = (v >> 16) & 0x7fff;
                return v / 32767.0;
            }
        }

        private static double Clamp(double v, double lo, double hi)
        {
            return v < lo ? lo : (v > hi ? hi : v);
        }
    }
}
