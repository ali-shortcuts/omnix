using System;
using System.Collections.Generic;
using XL = Microsoft.Office.Interop.Excel;
using Microsoft.Office.Tools;
using OMNIX.Core.Context;
using OMNIX.Core.Logging;
using OMNIX.Core.Ui;

namespace OMNIX.Excel
{
    /// <summary>
    /// Per-window task pane management for Excel (spec Section 5):
    /// every open workbook window gets its OWN pane + its own chat/context.
    /// Docked RIGHT (msoCTPDockPositionRight), responsive default width
    /// (560 DIP, host/DPI aware; see OMNIX.Core.Ui.TaskPaneWidth),
    /// user-resizable with the chosen width remembered across sessions.
    /// </summary>
    public sealed class ExcelTaskPaneService
    {
        private readonly ThisAddIn _addIn;
        private readonly IHostAdapter _adapter;
        private readonly Dictionary<IntPtr, CustomTaskPane> _panes = new Dictionary<IntPtr, CustomTaskPane>();
        private readonly Dictionary<IntPtr, WorkspaceController> _controllers = new Dictionary<IntPtr, WorkspaceController>();
        private bool _disposed;
        private bool _attached;
        private int _startupTicks;
        private readonly HashSet<IntPtr> _automaticAttempts = new HashSet<IntPtr>();
        private readonly HashSet<IntPtr> _creating = new HashSet<IntPtr>();
        private System.Windows.Forms.Timer _startupTimer;

        public ExcelTaskPaneService(ThisAddIn addIn, IHostAdapter adapter)
        {
            _addIn = addIn;
            _adapter = adapter;
        }

        public void AttachEvents()
        {
            if (_disposed || _attached) return;
            try
            {
                _addIn.Application.WindowActivate += OnWindowActivate;
                _addIn.Application.SheetSelectionChange += OnSheetSelectionChange;
                _startupTimer = new System.Windows.Forms.Timer { Interval = 1500 };
                _startupTimer.Tick += OnStartupTick;
                _startupTimer.Start();
                _attached = true; // only once fully attached
                Logger.Startup("ExcelTaskPaneService events attached");
            }
            catch
            {
                // Partial attach (an event/timer step threw midway):
                // roll back what did subscribe so no handler leaks
                // into a service startup is about to discard.
                DetachEvents();
                throw;
            }
        }

        public void DetachEvents()
        {
            _attached = false;
            // DetachEvents must never throw: callers sequence it before
            // DisposeAll, and a timer failure must not skip disposing
            // controllers/panes or unsubscribing the Office events.
            try
            {
                if (_startupTimer != null)
                {
                    _startupTimer.Stop();
                    _startupTimer.Tick -= OnStartupTick;
                    _startupTimer.Dispose();
                    _startupTimer = null;
                }
            }
            catch { _startupTimer = null; }
            try
            {
                _addIn.Application.WindowActivate -= OnWindowActivate;
                _addIn.Application.SheetSelectionChange -= OnSheetSelectionChange;
            }
            catch
            {
                // Application may already be torn down during shutdown.
                Logger.Startup("DetachEvents: application events already gone");
            }
        }

        private IntPtr KeyOf(XL.Window window)
        {
            if (window == null) return IntPtr.Zero;
            try { return (IntPtr)window.Hwnd; }
            catch { return IntPtr.Zero; }
        }

        // Evaluating Application.ActiveWindow can itself throw (no window
        // open) before KeyOf's guard runs; route every lookup through here.
        // COM note: the ActiveWindow/Application RCWs are deliberately NOT
        // Marshal.ReleaseComObject'd. Interop identity-unifies RCWs, so the
        // instance obtained here may be the same RCW VSTO holds for the
        // task pane's owner window; releasing it could invalidate the pane.
        // The GC finalizer releases our reference when it is dropped.
        private IntPtr ActiveWindowKey()
        {
            try { return KeyOf(_addIn.Application.ActiveWindow); }
            catch { return IntPtr.Zero; }
        }

        private void OnStartupTick(object sender, EventArgs args)
        {
            if (_disposed) return;
            // No document window yet: retry briefly, then stop — opening a
            // document later still arrives via WindowActivate. Ticking a
            // COM call every 1.5s for the whole session is pure waste.
            if (++_startupTicks > 40)
            {
                if (_startupTimer != null) _startupTimer.Stop();
                return;
            }
            try {
                var window = _addIn.Application.ActiveWindow;
                IntPtr key = KeyOf(window);
                if (key == IntPtr.Zero) return;
                ShowNewWindow(key, window);
                // Stop only once the pane exists. A transient failure
                // (COM busy) keeps the bounded tick retry alive instead
                // of leaving the already-active window pane-less until
                // the user switches windows or clicks the ribbon.
                if (_panes.ContainsKey(key) && _startupTimer != null)
                    _startupTimer.Stop();
            } catch (Exception ex) { Logger.Error("ui", "Deferred startup workspace failed", ex); }
        }

        private void ShowNewWindow(IntPtr key, object window)
        {
            var paneClock = System.Diagnostics.Stopwatch.StartNew();
            if (_disposed || key == IntPtr.Zero || _panes.ContainsKey(key)) return;
            if (!_automaticAttempts.Add(key)) return; // One automatic attempt per window.
            try
            {
                var pane = EnsurePane(key, window);
                if (pane == null)
                {
                    // Transient failure (COM busy, no history yet): allow
                    // the next window activation to retry instead of
                    // permanently suppressing the automatic pane.
                    _automaticAttempts.Remove(key);
                    return;
                }
                pane.Visible = true;
                BugMonitorAudit.RecordTiming("pane_open_auto", paneClock.ElapsedMilliseconds, "Excel");
            }
            catch
            {
                _automaticAttempts.Remove(key);
                throw;
            }
        }

        private void OnWindowActivate(XL.Workbook wb, XL.Window wn)
        {
            try
            {
                IntPtr key = KeyOf(wn);
                ShowNewWindow(key, wn);
                WorkspaceController controller;
                if (_controllers.TryGetValue(key, out controller) && controller != null)
                    controller.RefreshContextBar();
            }
            catch (Exception ex)
            {
                Logger.Error("ui", "Excel OnWindowActivate failed", ex);
            }
        }

        private void OnSheetSelectionChange(object sh, XL.Range target)
        {
            try
            {
                IntPtr key = ActiveWindowKey();
                WorkspaceController controller;
                if (key != IntPtr.Zero && _controllers.TryGetValue(key, out controller))
                    controller.RefreshContextBar();
            }
            catch { }
        }

        private CustomTaskPane EnsurePane(IntPtr key, object ownerWindow = null)
        {
            if (_disposed || key == IntPtr.Zero || !_creating.Add(key)) return null;
            try { return CreatePane(key, ownerWindow); }
            finally { _creating.Remove(key); }
        }

        private CustomTaskPane CreatePane(IntPtr key, object ownerWindow)
        {
            if (_disposed || key == IntPtr.Zero) return null;

            CustomTaskPane pane;
            if (_panes.TryGetValue(key, out pane) && pane != null) return pane;

            object window = ownerWindow ?? ActiveWindowObject();
            if (window == null) return null;

            // Ribbon can precede startup: never build a controller on a
            // null shared history.
            ThisAddIn.EnsureSharedServices();
            var controller = new WorkspaceController(_adapter, ThisAddIn.SharedHistory);
            _controllers[key] = controller;
            // In-pane Close/dock menu (see PaneChrome): the Office
            // title-bar dropdown/X cannot be hidden or merged through
            // any supported API, so OMNIX mirrors the actions in its
            // own menu and applies them here, via the supported
            // CustomTaskPane Visible / DockPosition properties only.
            // The handler looks the pane up by key at click time, so
            // it is safe before Add finishes and after release.
            controller.PaneChromeActionRequested +=
                delegate(PaneChromeAction action) { ApplyPaneChromeAction(key, action); };

            TaskPaneHostControl hostControl = null;
            int initialWidthPx = TaskPaneWidth.DefaultWidthDip;
            try
            {
                hostControl = new TaskPaneHostControl(controller.View);
                // Blank pane title: Office chrome would repeat a large
                // "OMNIX" above the pane's own compact header row
                // (brand + Chat + Templates + menu). One title only.
                pane = _addIn.CustomTaskPanes.Add(hostControl, "", window);
                pane.DockPosition = Microsoft.Office.Core.MsoCTPDockPosition.msoCTPDockPositionRight;
                // Saved user width, else the responsive 560 DIP default,
                // clamped to this host window and scaled for its DPI.
                initialWidthPx = TaskPaneWidthHost.InitialWidthPx(hostControl, (IntPtr)key);
                try { pane.Width = initialWidthPx; } catch { }
                pane.VisibleChanged += OnPaneVisibleChanged;
                if (hostControl.IsDisposed)
                {
                    // Window torn down during Add: do not resurrect a
                    // dead pane/controller pair into _panes (every later
                    // ribbon click would throw on it). Returning null
                    // lets the automatic/ribbon path retry cleanly.
                    _controllers.Remove(key);
                    try { controller.Dispose(); } catch { }
                    try { pane.VisibleChanged -= OnPaneVisibleChanged; } catch { }
                    try { _addIn.CustomTaskPanes.Remove(pane); } catch { }
                    return null;
                }
            }
            catch
            {
                // Any failure after controller creation (host control, COM
                // add, dock, subscribe) must release it: a leaked
                // controller keeps its ThemeChanged subscription and
                // provider state alive for the whole Office session.
                _controllers.Remove(key);
                try { controller.Dispose(); } catch { }
                try { if (hostControl != null) hostControl.Dispose(); } catch { }
                // If Add succeeded before a later step failed, do not leave
                // an orphan pane in the VSTO collection.
                try { if (pane != null) _addIn.CustomTaskPanes.Remove(pane); } catch { }
                throw;
            }
            _panes[key] = pane;

            // A VSTO CustomTaskPane is window-bound. When Office destroys the underlying
            // window it disposes our WinForms host control; use that post-close signal to
            // release the per-window controller immediately instead of retaining stale
            // chat/provider/cancellation/COM state until the entire add-in shuts down.
            // WorkbookBeforeClose is deliberately NOT subscribed: Excel
            // can still cancel it, so cleanup there would be wrong.
            // This post-teardown Disposed signal is the release point.
            CustomTaskPane capturedPane = pane;
            // Clamp live resizes to the host window and remember the
            // user's chosen width (shared settings, all three hosts).
            TaskPaneWidthHost.TrackResize(hostControl, (IntPtr)key,
                delegate { return capturedPane.Width; },
                delegate(int widthPx) { capturedPane.Width = widthPx; },
                initialWidthPx);
            hostControl.Disposed += delegate
            {
                if (!_disposed)
                    ReleaseWindow(key, capturedPane, "task-pane host disposed");
            };

            Logger.Startup("Excel task pane created for window " + key + " (width " + initialWidthPx + "px, docked right)");
            return pane;
        }

        private object ActiveWindowObject()
        {
            try { return _addIn.Application.ActiveWindow; }
            catch { return null; }
        }

        // Apply an in-pane Close/dock request through the supported
        // CustomTaskPane surface only. Close sets Visible=false, the
        // exact path the Office X button takes (VisibleChanged ->
        // OnPaneClosing cancels any running request; the ribbon
        // button reopens the pane). Never throws into Office.
        private void ApplyPaneChromeAction(IntPtr key, PaneChromeAction action)
        {
            if (_disposed) return;
            CustomTaskPane pane;
            if (!_panes.TryGetValue(key, out pane) || pane == null) return;
            try
            {
                switch (action)
                {
                    case PaneChromeAction.Close:
                        pane.Visible = false;
                        break;
                    case PaneChromeAction.DockRight:
                        pane.DockPosition = Microsoft.Office.Core.MsoCTPDockPosition.msoCTPDockPositionRight;
                        pane.Visible = true;
                        break;
                    case PaneChromeAction.DockLeft:
                        pane.DockPosition = Microsoft.Office.Core.MsoCTPDockPosition.msoCTPDockPositionLeft;
                        pane.Visible = true;
                        break;
                    case PaneChromeAction.Float:
                        pane.DockPosition = Microsoft.Office.Core.MsoCTPDockPosition.msoCTPDockPositionFloating;
                        pane.Visible = true;
                        break;
                }
                Logger.Startup("Excel pane chrome action applied: " + action);
            }
            catch (Exception ex)
            {
                Logger.Error("ui", "Excel pane chrome action failed: " + action, ex);
            }
        }

        private void ClampPaneWidth(CustomTaskPane pane)
        {
            if (_clamping || pane == null) return;
            try
            {
                if (pane.Width > MaxWidth)
                {
                    _clamping = true;
                    pane.Width = MaxWidth;
                }
            }
            catch { }
            finally { _clamping = false; }
        }

        private void OnPaneVisibleChanged(object sender, EventArgs e)
        {
            try
            {
            var pane = sender as CustomTaskPane;
            if (pane != null && !pane.Visible)
            {
                // Resolve the controller first, call it AFTER the loop:
                // OnPaneClosing can re-enter (pane/host teardown ->
                // ReleaseWindow) and mutating _panes mid-foreach throws.
                WorkspaceController closing = null;
                foreach (var kv in _panes)
                {
                    if (ReferenceEquals(kv.Value, pane))
                    {
                        _controllers.TryGetValue(kv.Key, out closing);
                        break;
                    }
                }
                if (closing != null) closing.OnPaneClosing();
            }
            }
            catch (Exception ex)
            {
                // pane.Visible is a COM call; a torn-down pane must not
                // throw back into Office from this event handler.
                Logger.Error("ui", "OnPaneVisibleChanged failed", ex);
            }
        }

        private void ReleaseWindow(IntPtr key, CustomTaskPane expectedPane, string reason)
        {
            if (key == IntPtr.Zero) return;

            CustomTaskPane pane;
            if (_panes.TryGetValue(key, out pane))
            {
                // HWND values can be reused by Windows. A late dispose from an old host must
                // never tear down a newly-created OMNIX pane that happens to have the same key.
                if (expectedPane != null && !ReferenceEquals(pane, expectedPane))
                    return;

                try { pane.VisibleChanged -= OnPaneVisibleChanged; } catch { }
                _panes.Remove(key);
            }
            else if (expectedPane != null)
            {
                return;
            }

            _automaticAttempts.Remove(key);
            WorkspaceController controller;
            if (_controllers.TryGetValue(key, out controller))
            {
                _controllers.Remove(key);
                try { if (controller != null) controller.OnPaneClosing(); }
                catch (Exception ex) { Logger.Error("ui", "Pane closing failed", ex); }
                try { if (controller != null) controller.Dispose(); }
                catch (Exception ex) { Logger.Error("ui", "Controller dispose failed", ex); }
            }

            Logger.Startup("Excel task pane released for window " + key + " (" + reason + ")");
        }

        public void ToggleActive()
        {
            var paneClock = System.Diagnostics.Stopwatch.StartNew();
            if (_disposed) return;
            IntPtr key = ActiveWindowKey();
            if (key == IntPtr.Zero) return;
            CustomTaskPane pane = EnsurePane(key);
            if (pane == null) return;
            // Open Workspace is idempotent; closing uses the Office X
            // or the in-pane menu's Close pane action.
            pane.Visible = true;
            BugMonitorAudit.RecordTiming("pane_open", paneClock.ElapsedMilliseconds, "Excel");
        }

        public void ShowSettings()
        {
            if (_disposed) return;
            IntPtr key = ActiveWindowKey();
            if (key == IntPtr.Zero) return;
            CustomTaskPane pane = EnsurePane(key);
            if (pane == null) return;
            pane.Visible = true;
            WorkspaceController controller;
            if (_controllers.TryGetValue(key, out controller) && controller != null)
                controller.View.ShowSettingsTab();
        }

        public void DisposeAll()
        {
            if (_disposed) return;
            _disposed = true;
            try { DetachEvents(); }
            catch (Exception ex) { Logger.Error("ui", "Detach during DisposeAll failed", ex); }

            foreach (var controller in _controllers.Values)
            {
                try { if (controller != null) controller.Dispose(); }
                catch (Exception ex) { Logger.Error("ui", "Controller dispose failed", ex); }
            }
            _controllers.Clear();

            foreach (var pane in _panes.Values)
            {
                if (pane == null) continue;
                try { pane.VisibleChanged -= OnPaneVisibleChanged; } catch { }
                try { _addIn.CustomTaskPanes.Remove(pane); }
                catch (Exception ex) { Logger.Error("ui", "Task pane removal failed", ex); }
            }
            _panes.Clear();
            Logger.Startup("ExcelTaskPaneService disposed all panes/controllers");
        }
    }
}
