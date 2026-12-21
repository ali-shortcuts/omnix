using System;
using System.Runtime.InteropServices;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;

namespace OMNIX.Core.Ui
{
    /// <summary>
    /// Host-side glue for <see cref="TaskPaneWidth"/>: reads the persisted
    /// width from the shared settings store, measures the Office host
    /// window (device pixels + per-window DPI), and tracks user resizes so
    /// the chosen width is remembered across sessions and hosts.
    ///
    /// Persistence goes through SettingsManager like every other setting:
    /// OmnixSettings.TaskPaneWidthDip (0 = never resized) in the shared
    /// settings.dat, saved with the debounced QueueSave path, so the
    /// existing cross-process mutex + three-way merge behaviour applies
    /// unchanged (a drag in Excel merges with, and never clobbers, a save
    /// from Word/PowerPoint, and vice versa). Shutdown already flushes the
    /// queued save in every host's ThisAddIn.
    ///
    /// A VSTO CustomTaskPane has no resize event; the WinForms host
    /// control's SizeChanged is the resize signal (the same signal the
    /// old fixed 640px clamp used). The pane's own Width (via the
    /// delegates, so this class needs no VSTO reference) is authoritative
    /// — persisting the host control's client width instead would shrink
    /// the pane by its border on every restore.
    /// </summary>
    public static class TaskPaneWidthHost
    {
        /// <summary>
        /// Device-pixel width for a newly created pane: the user's saved
        /// width if any, else the responsive 560 DIP default, clamped to
        /// the host window and scaled for its DPI. Never throws — a
        /// settings/Win32 failure must not stop the pane opening, it just
        /// falls back to the plain default.
        /// </summary>
        public static int InitialWidthPx(TaskPaneHostControl hostControl, IntPtr hostWindow)
        {
            try
            {
                int savedDip = SettingsManager.Instance.Settings.TaskPaneWidthDip;
                return TaskPaneWidth.ResolveInitialWidthPx(savedDip,
                    HostWindowWidthPx(hostWindow),
                    DpiScale(hostControl, hostWindow));
            }
            catch (Exception ex)
            {
                Logger.Error("ui", "Task pane initial width failed; using default", ex);
                return TaskPaneWidth.DefaultWidthDip;
            }
        }

        /// <summary>
        /// Start clamping + remembering resizes for one pane.
        /// appliedWidthPx is the width just assigned at creation: it is
        /// the baseline, so neither the responsive default nor a clamp
        /// forced by a small host window is persisted as a user choice.
        /// The tracker is kept alive by the host control's events and
        /// detaches itself when the host control is disposed.
        /// </summary>
        public static void TrackResize(TaskPaneHostControl hostControl, IntPtr hostWindow,
            Func<int> getPaneWidthPx, Action<int> setPaneWidthPx, int appliedWidthPx)
        {
            if (hostControl == null || getPaneWidthPx == null || setPaneWidthPx == null)
                return;
            new ResizeTracker(hostControl, hostWindow, getPaneWidthPx,
                setPaneWidthPx, appliedWidthPx);
        }

        private sealed class ResizeTracker
        {
            private readonly TaskPaneHostControl _hostControl;
            private readonly IntPtr _hostWindow;
            private readonly Func<int> _getPaneWidthPx;
            private readonly Action<int> _setPaneWidthPx;
            private int _baselineDip;
            private int _lastPx;
            private bool _settled;
            private bool _applying;
            private bool _detached;

            public ResizeTracker(TaskPaneHostControl hostControl, IntPtr hostWindow,
                Func<int> getPaneWidthPx, Action<int> setPaneWidthPx, int appliedWidthPx)
            {
                _hostControl = hostControl;
                _hostWindow = hostWindow;
                _getPaneWidthPx = getPaneWidthPx;
                _setPaneWidthPx = setPaneWidthPx;
                _lastPx = appliedWidthPx;
                _baselineDip = TaskPaneWidth.PersistDipForPx(appliedWidthPx,
                    DpiScale(hostControl, hostWindow));
                _hostControl.SizeChanged += OnSizeChanged;
                _hostControl.Disposed += OnDisposed;
            }

            private void OnDisposed(object sender, EventArgs e)
            {
                if (_detached) return;
                _detached = true;
                try { _hostControl.SizeChanged -= OnSizeChanged; } catch { }
                try { _hostControl.Disposed -= OnDisposed; } catch { }
            }

            private void OnSizeChanged(object sender, EventArgs e)
            {
                if (_detached || _applying) return;
                try
                {
                    int px = _getPaneWidthPx();
                    if (px <= 0) return;
                    double scale = DpiScale(_hostControl, _hostWindow);
                    int hostPx = HostWindowWidthPx(_hostWindow);

                    int clamped = TaskPaneWidth.ClampResizeWidthPx(px, hostPx, scale);
                    if (clamped < px)
                    {
                        // Growing into the cap (user drag) means the cap
                        // IS the user's choice: persist it. The host
                        // window shrinking around an already-wide pane is
                        // not a choice: clamp for now, keep the wider
                        // saved width for the next roomy window.
                        bool userGrewIntoCap = _lastPx <= clamped + 2;
                        _applying = true;
                        try { _setPaneWidthPx(clamped); }
                        finally { _applying = false; }
                        _lastPx = clamped;
                        _settled = true;
                        if (userGrewIntoCap)
                            Persist(clamped, scale);
                        else
                            _baselineDip = TaskPaneWidth.PersistDipForPx(clamped, scale);
                        return;
                    }

                    if (!_settled)
                    {
                        // First layout after creation: Office may adjust
                        // the width we assigned. That adjustment is not a
                        // user resize; it only sets the baseline.
                        _settled = true;
                        _lastPx = px;
                        _baselineDip = TaskPaneWidth.PersistDipForPx(px, scale);
                        return;
                    }

                    _lastPx = px;
                    if (TaskPaneWidth.ShouldPersist(px, scale, _baselineDip))
                        Persist(px, scale);
                }
                catch
                {
                    // The pane/host may be mid-teardown (COM width read on
                    // a destroyed window). A resize must never throw back
                    // into Office.
                }
            }

            private void Persist(int widthPx, double scale)
            {
                int dip = TaskPaneWidth.PersistDipForPx(widthPx, scale);
                if (dip <= 0) return;
                _baselineDip = dip;
                try
                {
                    var settings = SettingsManager.Instance;
                    if (settings.Settings.TaskPaneWidthDip == dip) return;
                    settings.Settings.TaskPaneWidthDip = dip;
                    // Debounced + merged cross-process, like mode/language
                    // toggles; flushed on shutdown by ThisAddIn.
                    settings.QueueSave();
                }
                catch (Exception ex)
                {
                    Logger.Error("ui", "Task pane width persist failed", ex);
                }
            }
        }

        // ---------------------------------------------------------- Win32

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hWnd);

        /// <summary>Office window width in device pixels, 0 if unknown.</summary>
        private static int HostWindowWidthPx(IntPtr hostWindow)
        {
            if (hostWindow == IntPtr.Zero) return 0;
            try
            {
                Rect rect;
                if (!GetWindowRect(hostWindow, out rect)) return 0;
                int width = rect.Right - rect.Left;
                return width > 0 ? width : 0;
            }
            catch { return 0; }
        }

        /// <summary>
        /// DPI scale of the host window. GetDpiForWindow is per-window
        /// (correct when Office sits on a differently scaled monitor);
        /// it needs Windows 10 1607+, so older systems fall back to the
        /// host control's DeviceDpi, then to 1.0.
        /// </summary>
        private static double DpiScale(TaskPaneHostControl hostControl, IntPtr hostWindow)
        {
            if (hostWindow != IntPtr.Zero)
            {
                try
                {
                    uint dpi = GetDpiForWindow(hostWindow);
                    if (dpi > 0) return TaskPaneWidth.SanitizeDpiScale(dpi / 96.0);
                }
                catch (EntryPointNotFoundException) { }
                catch (DllNotFoundException) { }
                catch { }
            }
            try
            {
                if (hostControl != null && hostControl.DeviceDpi > 0)
                    return TaskPaneWidth.SanitizeDpiScale(hostControl.DeviceDpi / 96.0);
            }
            catch { }
            return 1.0;
        }
    }
}
