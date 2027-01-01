namespace OMNIX.Core.Ui
{
    /// <summary>
    /// Coalescing gate for selection-driven context refreshes.
    /// Excel SheetSelectionChange / Word+PowerPoint
    /// WindowSelectionChange fire on every click and arrow key,
    /// and each one used to run a full synchronous ReadContext
    /// (selection previews, named ranges, charts) on the Office
    /// UI thread inside the event handler — clicking around the
    /// document paid that COM bill per click, and follow-along's
    /// own Select re-entered it per stage outside batch mode.
    ///
    /// Leading + trailing: the first request after a quiet gap
    /// runs immediately (context bar stays live), a burst inside
    /// the window collapses to ONE trailing run, so the final
    /// selection is always the one read. Send, pane open and
    /// window activation bypass the gate (immediate refresh) and
    /// call <see cref="NoteImmediateRun"/> so a queued trailing
    /// run cannot re-read stale state right after them.
    /// Pure and clock-injected so the burst arithmetic is
    /// testable without Office.
    /// </summary>
    public sealed class ContextRefreshGate
    {
        public const long MinIntervalMs = 150;

        private long _lastRunMs = -1;
        private bool _trailingPending;

        /// <summary>True: run the refresh now. False: a trailing
        /// run is owed; the caller schedules one timer for
        /// <see cref="TrailingDelayMs"/> (re-arming it is harmless:
        /// only the first trailing request is recorded).</summary>
        public bool Request(long nowMs)
        {
            if (_lastRunMs < 0 ||
                nowMs - _lastRunMs >= MinIntervalMs)
            {
                _lastRunMs = nowMs;
                _trailingPending = false;
                return true;
            }
            _trailingPending = true;
            return false;
        }

        /// <summary>Milliseconds until the trailing run is due
        /// (never negative, never past one interval).</summary>
        public long TrailingDelayMs(long nowMs)
        {
            if (_lastRunMs < 0) return 0;
            long delay = MinIntervalMs - (nowMs - _lastRunMs);
            if (delay < 0) return 0;
            return delay > MinIntervalMs ? MinIntervalMs : delay;
        }

        /// <summary>Trailing timer fired: true exactly once per
        /// burst, and only when the interval has actually elapsed
        /// (an early/re-armed timer re-checks instead of running
        /// a second full read inside the window).</summary>
        public bool ConsumeTrailing(long nowMs)
        {
            if (!_trailingPending) return false;
            if (_lastRunMs >= 0 &&
                nowMs - _lastRunMs < MinIntervalMs)
                return false;
            _trailingPending = false;
            _lastRunMs = nowMs;
            return true;
        }

        public bool TrailingPending
        {
            get { return _trailingPending; }
        }

        /// <summary>An immediate (ungated) refresh just ran:
        /// restart the window and drop any owed trailing run —
        /// it would only re-read what was just read.</summary>
        public void NoteImmediateRun(long nowMs)
        {
            _lastRunMs = nowMs;
            _trailingPending = false;
        }
    }
}
