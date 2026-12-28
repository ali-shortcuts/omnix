using System;

namespace OMNIX.Core.Ui
{
    /// <summary>
    /// Pure width policy for the OMNIX task pane, shared by the Excel, Word
    /// and PowerPoint hosts. No Office/WinForms/WPF dependency: unit-tested
    /// on any OS (tests/OMNIX.DatabaseTests/PaneWidthTests.cs). The Win32 /
    /// settings glue lives in TaskPaneWidthHost.cs.
    ///
    /// Units: a VSTO CustomTaskPane.Width is in device pixels, so every
    /// width the user sees or chooses is tracked in device-independent
    /// pixels (DIP, 1/96 inch) and converted with the host window's DPI
    /// scale at apply time. The persisted width is DIP, so moving between
    /// monitors with different scaling keeps the same visual size.
    ///
    /// Default: 420 DIP (was a fixed 360px in every host, which real-Office
    /// use showed is too narrow for chat, tables and code). 420 DIP leaves
    /// about 800 DIP of document on a 1366-wide laptop and about 1360 DIP
    /// on a 1920-wide desktop, while the host-fraction caps below keep the
    /// pane from swallowing a small or non-maximized Office window: a
    /// first open (no saved width) takes at most 45% of the host window,
    /// and even an explicitly saved/user-dragged width is clamped to at
    /// most 70% of the host window and never wider than the host window
    /// minus a document sliver.
    /// </summary>
    public static class TaskPaneWidth
    {
        /// <summary>Default width when the user has never resized: 420 DIP.</summary>
        public const int DefaultWidthDip = 420;
        /// <summary>Narrowest width ever applied or restored.</summary>
        public const int MinWidthDip = 260;
        /// <summary>Widest width ever applied or restored (was a 640px clamp).</summary>
        public const int MaxWidthDip = 1000;
        /// <summary>First-open cap: fraction of the host window width.</summary>
        public const double DefaultHostFraction = 0.45;
        /// <summary>Cap for a saved or user-dragged width.</summary>
        public const double MaxHostFraction = 0.70;
        /// <summary>Document sliver always left visible beside the pane.</summary>
        public const int MinDocumentSliverPx = 80;
        /// <summary>Resize changes within this many DIP are layout jitter,
        /// not a user choice worth persisting.</summary>
        public const int PersistToleranceDip = 4;

        /// <summary>Sanitize a persisted width. 0 (or negative) means
        /// "never resized" and stays 0 so the responsive default applies;
        /// a hand-edited/corrupt value is clamped into range instead of
        /// being honoured literally.</summary>
        public static int SanitizeSavedDip(int savedDip)
        {
            if (savedDip <= 0) return 0;
            if (savedDip < MinWidthDip) return MinWidthDip;
            if (savedDip > MaxWidthDip) return MaxWidthDip;
            return savedDip;
        }

        /// <summary>DPI scale (1.0 = 96 DPI) made safe: unknown/NaN/absurd
        /// values fall back to 1.0, real scales are clamped to 0.5..4.0.</summary>
        public static double SanitizeDpiScale(double dpiScale)
        {
            if (double.IsNaN(dpiScale) || double.IsInfinity(dpiScale) || dpiScale <= 0)
                return 1.0;
            if (dpiScale < 0.5) return 0.5;
            if (dpiScale > 4.0) return 4.0;
            return dpiScale;
        }

        public static int DipToPx(int dip, double dpiScale)
        {
            return (int)Math.Round(dip * SanitizeDpiScale(dpiScale));
        }

        public static int PxToDip(int px, double dpiScale)
        {
            return (int)Math.Round(px / SanitizeDpiScale(dpiScale));
        }

        /// <summary>
        /// Width in device pixels to assign to a newly created pane.
        /// savedDip is the persisted user width (0 = never resized);
        /// hostWindowWidthPx is the Office window width in device pixels
        /// (0 = unknown, then only the absolute DIP bounds apply).
        /// </summary>
        public static int ResolveInitialWidthPx(int savedDip, int hostWindowWidthPx, double dpiScale)
        {
            double scale = SanitizeDpiScale(dpiScale);
            int saved = SanitizeSavedDip(savedDip);
            int dip = saved > 0 ? saved : DefaultWidthDip;
            double fraction = saved > 0 ? MaxHostFraction : DefaultHostFraction;
            int px = DipToPx(dip, scale);
            int upperPx = UpperBoundPx(hostWindowWidthPx, fraction, scale);
            int lowerPx = Math.Min(DipToPx(MinWidthDip, scale), upperPx);
            if (px > upperPx) px = upperPx;
            if (px < lowerPx) px = lowerPx;
            return px;
        }

        /// <summary>
        /// Clamp a live pane width (user drag, or the host window
        /// shrinking around the pane) to the widest allowed right now.
        /// There is deliberately no lower clamp here: a user dragging
        /// narrower than MinWidthDip is obeyed for this session (Office
        /// enforces its own minimum); only the restored width is floored.
        /// </summary>
        public static int ClampResizeWidthPx(int currentPx, int hostWindowWidthPx, double dpiScale)
        {
            if (currentPx <= 0) return currentPx;
            int upperPx = UpperBoundPx(hostWindowWidthPx, MaxHostFraction,
                SanitizeDpiScale(dpiScale));
            return currentPx > upperPx ? upperPx : currentPx;
        }

        /// <summary>DIP value to persist for a live pane width in pixels.</summary>
        public static int PersistDipForPx(int widthPx, double dpiScale)
        {
            return SanitizeSavedDip(PxToDip(widthPx, dpiScale));
        }

        /// <summary>
        /// True when a live width is a new user choice worth persisting,
        /// relative to the baseline (the width we applied at creation, or
        /// the last width we persisted). This is what stops the responsive
        /// default — or a clamp forced by a small host window — from being
        /// written back as if the user had chosen it.
        /// </summary>
        public static bool ShouldPersist(int widthPx, double dpiScale, int baselineDip)
        {
            int dip = PersistDipForPx(widthPx, dpiScale);
            if (dip <= 0) return false;
            return Math.Abs(dip - baselineDip) > PersistToleranceDip;
        }

        /// <summary>True when a clamp at the host-fraction cap is the
        /// user's own drag into the cap (persist it), false when the
        /// host window shrank around an already-wide pane (clamp for
        /// now, keep the wider saved width). The old "last width
        /// within 2px of the cap" test misread a gradual host-window
        /// shrink (many small steps) as user growth and persisted
        /// every step. Host width is the discriminator: if the host
        /// got narrower since the last event, it was not a drag.</summary>
        public static bool ClampIsUserChoice(int lastPanePx, int clampedPx,
            int lastHostPx, int hostPx)
        {
            if (hostPx > 0 && lastHostPx > 0 && hostPx < lastHostPx)
                return false;
            return lastPanePx <= clampedPx + 2;
        }

        private static int UpperBoundPx(int hostWindowWidthPx, double fraction, double scale)
        {
            int upperPx = DipToPx(MaxWidthDip, scale);
            if (hostWindowWidthPx > 0)
            {
                int fractionPx = (int)Math.Floor(hostWindowWidthPx * fraction);
                // A very small host window still gets a usable pane: the
                // fraction cap never pushes below the minimum width...
                int minPx = DipToPx(MinWidthDip, scale);
                if (fractionPx < minPx) fractionPx = minPx;
                if (fractionPx < upperPx) upperPx = fractionPx;
                // ...but the pane must never cover the whole host window:
                // always leave a document sliver, even on a tiny window.
                int sliverPx = hostWindowWidthPx - MinDocumentSliverPx;
                if (sliverPx < upperPx) upperPx = sliverPx;
                if (upperPx < 1) upperPx = 1;
            }
            return upperPx;
        }
    }
}
