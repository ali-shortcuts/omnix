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
    /// (420 DIP, host/DPI aware; see OMNIX.Core.Ui.TaskPaneWidth),
    /// user-resizable with the chosen width remembered across sessions.
    /// </summary>
    public sealed class ExcelTaskPaneService
    {
        private readonly ThisAddIn _addIn;
        private readonly IHostAdapter _adapter;
        private readonly Dictionary<IntPtr, CustomTaskPane> _panes = new Dictionary<IntPtr, CustomTaskPane>();
        private readonly Dictionary<IntPtr, WorkspaceController> _controllers = new Dictionary<IntPtr, WorkspaceController>();
        private readonly Dictionary<IntPtr, TaskPaneWidthHost.ResizeTracker> _widthTrackers = new Dictionary<IntPtr, TaskPaneWidthHost.ResizeTracker>();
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
            // Re-attach after a detach must get a fresh startup
            // window: without this, _startupTicks stays past the
            // bound and the timer stops on its first tick, so the
            // already-active window never gets its automatic pane.
            _startupTicks = 0;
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
                if (!ShowPaneVerified(key, "auto_window"))
                    _automaticAttempts.Remove(key);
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
                    controller.RefreshContextBarCoalesced();
            }
            catch { }
        }

        private CustomTaskPane EnsurePane(IntPtr key, object ownerWindow = null)
        {
            if (_disposed || key == IntPtr.Zero || !_creating.Add(key)) return null;
            try { return CreatePane(key, ownerWindow); }
            finally { _creating.Remove(key); }
        }

        private static string PaneCaption()
        {
            // Office owns the pane title bar and rejects a blank
            // caption (proven in real Excel), so the caption is the
            // most minimal non-empty mark possible; the real header
            // is the in-pane Chat|Templates|Settings row directly
            // below it. E_INVALIDARG falls back to "Chat" at Add.
            return "\u00B7";
        }

        private CustomTaskPane CreatePane(IntPtr key, object ownerWindow)
        {
            if (_disposed || key == IntPtr.Zero) return null;

            CustomTaskPane pane;
            if (_panes.TryGetValue(key, out pane) && pane != null) return pane;

            object window = ownerWindow ?? ActiveWindowObject();
            if (window == null) return null;
            // No explicit owner: the pane would be bound to whatever
            // window is active NOW but stored under `key`. If the
            // user switched windows since `key` was captured (stale
            // pane recreation, activation race), that attaches the
            // pane to the wrong document window. Fail cleanly; the
            // next activation/ribbon click retries with a fresh key.
            if (ownerWindow == null && ActiveWindowKey() != key)
                return null;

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
                // Non-empty pane title is REQUIRED in real Office:
                // a blank caption made CustomTaskPanes.Add fail /
                // the pane never appear in Excel 2024. Ali wants no
                // OMNIX label visible, so the caption is the
                // minimal non-empty mark from PaneCaption() —
                // non-empty, so the pane still opens.
                RuntimeDiagnosticJournal.Event("pane_create_start", null,
                    "start", null, null, "host=Excel");
                try
                {
                    pane = _addIn.CustomTaskPanes.Add(hostControl, PaneCaption(), window);
                }
                catch (ArgumentException ex)
                {
                    // Real Office rejects some captions with
                    // E_INVALIDARG (0x80070057) — proven by Ali's bug
                    // file for the blank title. One fallback retry
                    // with a different non-empty caption, then give up
                    // loudly in the monitor instead of silently.
                    RuntimeDiagnosticJournal.Event("pane_create_fallback",
                        null, ex.GetType().Name, null, null, "host=Excel");
                    pane = _addIn.CustomTaskPanes.Add(hostControl, "Chat", window);
                }
                RuntimeDiagnosticJournal.Event("pane_create_ok", null,
                    "created", null, null, "host=Excel");
                pane.DockPositionRestrict = Microsoft.Office.Core.MsoCTPDockPositionRestrict.msoCTPDockPositionRestrictNone;
                    pane.DockPosition = SavedDockPosition();
                // Saved user width, else the responsive 420 DIP default,
                // clamped to this host window and scaled for its DPI.
                initialWidthPx = TaskPaneWidthHost.InitialWidthPx(hostControl, (IntPtr)key);
                // initialWidthPx is already device pixels (saved DIP
                // or the 420 DIP default, DPI-scaled and host-clamped
                // by TaskPaneWidthHost). Capping it at DefaultWidthDip
                // mixed units: a saved width over 420 DIP was never
                // restored, and at 150% DPI the pane opened at
                // 420px = 280 DIP instead of the intended 420 DIP.
                try { pane.Width = initialWidthPx; } catch { }
                    try { if (pane.DockPosition == Microsoft.Office.Core.MsoCTPDockPosition.msoCTPDockPositionFloating) pane.Height = 640; } catch { }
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
            _widthTrackers[key] = TaskPaneWidthHost.TrackResize(hostControl, (IntPtr)key,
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

        private static Microsoft.Office.Core.MsoCTPDockPosition SavedDockPosition()
        {
            try
            {
                string dock = OMNIX.Core.Settings.SettingsManager.Instance
                    .Settings.TaskPaneDock;
                if (dock == "Left")
                    return Microsoft.Office.Core.MsoCTPDockPosition.msoCTPDockPositionLeft;
                if (dock == "Floating")
                    return Microsoft.Office.Core.MsoCTPDockPosition.msoCTPDockPositionFloating;
            }
            catch { }
            return Microsoft.Office.Core.MsoCTPDockPosition.msoCTPDockPositionRight;
        }

        private static void PersistDock(string dock)
        {
            try
            {
                var settings = OMNIX.Core.Settings.SettingsManager.Instance;
                if (settings.Settings.TaskPaneDock == dock) return;
                settings.Settings.TaskPaneDock = dock;
                settings.QueueSave();
            }
            catch { }
        }

        private static void ClearSavedWidth()
        {
            try
            {
                var settings = OMNIX.Core.Settings.SettingsManager.Instance;
                if (settings.Settings.TaskPaneWidthDip == 0) return;
                settings.Settings.TaskPaneWidthDip = 0;
                settings.QueueSave();
            }
            catch { }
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
                    // Persist only AFTER the COM apply succeeds:
                    // persisting first left settings claiming a dock
                    // the pane never took when the set threw, and the
                    // next open then forced that phantom dock.
                    case PaneChromeAction.DockRight:
                        pane.DockPosition = Microsoft.Office.Core.MsoCTPDockPosition.msoCTPDockPositionRight;
                        PersistDock("Right");
                        pane.Visible = true;
                        break;
                    case PaneChromeAction.DockLeft:
                        pane.DockPosition = Microsoft.Office.Core.MsoCTPDockPosition.msoCTPDockPositionLeft;
                        PersistDock("Left");
                        pane.Visible = true;
                        break;
                    case PaneChromeAction.ResetDefault:
                        {
                            pane.DockPositionRestrict = Microsoft.Office.Core.MsoCTPDockPositionRestrict.msoCTPDockPositionRestrictNone;
                            pane.DockPosition = Microsoft.Office.Core.MsoCTPDockPosition.msoCTPDockPositionRight;
                            PersistDock("Right");
                            // A reset that keeps the saved width is not a
                            // reset: the next pane creation restored the
                            // old width. Clear it first (0 = responsive
                            // default) so InitialWidthPx resolves the
                            // same host-clamped, DPI-scaled device-pixel
                            // default a fresh pane gets — not raw
                            // DIP-as-pixels, and not an unclamped width
                            // on a narrow host window.
                            ClearSavedWidth();
                            int resetWidthPx = TaskPaneWidthHost.InitialWidthPx(
                                pane.Control as TaskPaneHostControl,
                                (IntPtr)key);
                            // Re-baseline the resize tracker BEFORE
                            // applying the width: the SizeChanged this
                            // raises may arrive synchronously or long
                            // after this handler returns, and either way
                            // it is programmatic — without the new
                            // baseline the tracker persisted the reset
                            // width straight back as a user choice,
                            // undoing the clear above.
                            TaskPaneWidthHost.ResizeTracker tracker;
                            if (!_widthTrackers.TryGetValue(key, out tracker))
                                tracker = null;
                            if (tracker != null)
                                tracker.ResetBaseline(resetWidthPx);
                            try { pane.Width = resetWidthPx; } catch { }
                            try
                            {
                                pane.Visible = true;
                            }
                            finally
                            {
                                // Runs even when Visible throws: a
                                // failed show must not leave the reset
                                // half-persisted. Re-baseline on the
                                // pane's ACTUAL width (the assign may
                                // have failed or Office adjusted it, so
                                // a late SizeChanged at that width is
                                // still recognised as programmatic),
                                // then clear again in case a synchronous
                                // SizeChanged already persisted.
                                try
                                {
                                    if (tracker != null)
                                        tracker.ResetBaseline(pane.Width);
                                }
                                catch { }
                                ClearSavedWidth();
                            }
                        }
                        break;
                    case PaneChromeAction.Float:
                        pane.DockPosition = Microsoft.Office.Core.MsoCTPDockPosition.msoCTPDockPositionFloating;
                        PersistDock("Floating");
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

        private void OnPaneVisibleChanged(object sender, EventArgs e)
        {
            try
            {
            var pane = sender as CustomTaskPane;
            if (pane != null)
                RuntimeDiagnosticJournal.Event("pane_visibility", null,
                    pane.Visible ? "shown" : "hidden", null, null,
                    "host=Excel; width=" + pane.Width);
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
                _widthTrackers.Remove(key);
                // Also remove from the VSTO collection: dropping only
                // our dictionary entry left the stale pane (and its
                // host control) orphaned in CustomTaskPanes forever —
                // DisposeAll iterates _panes, so it never cleaned
                // these up, and every stale-pane recreation leaked
                // another one. Removal may dispose the host control,
                // whose Disposed handler re-enters ReleaseWindow and
                // returns early (key already gone, expectedPane set).
                try { _addIn.CustomTaskPanes.Remove(pane); } catch { }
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

        // Show the pane and VERIFY it became visible. A stale or
        // disposed pane left in _panes (host control torn down without
        // ReleaseWindow, HWND reuse, Office hiding the pane) used to
        // make every ribbon click silently do nothing: Visible=true
        // either threw into the ribbon catch or stayed false. Now a
        // failed/still-hidden pane is released and recreated once, and
        // every step lands in the bug monitor with ms timing.
        private bool ShowPaneVerified(IntPtr key, string reason)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            RuntimeDiagnosticJournal.Event("pane_show_requested", null,
                reason, null, null, "host=Excel");
            for (int attempt = 0; attempt < 2; attempt++)
            {
                CustomTaskPane pane = null;
                try
                {
                    pane = EnsurePane(key);
                    if (pane == null)
                    {
                        RuntimeDiagnosticJournal.Event("pane_create_null",
                            null, "attempt" + attempt,
                            clock.ElapsedMilliseconds, null, "host=Excel");
                        continue;
                    }
                    // Office can restore a floating/centered pane on
                    // first open; re-assert the arranged dock (default
                    // right) before showing — but only on mismatch:
                    // an unconditional set on every show can reset a
                    // floating pane's arranged position/size even
                    // when it is already exactly where it belongs.
                    try
                    {
                        if (pane.DockPosition != SavedDockPosition())
                        {
                            pane.DockPositionRestrict = Microsoft.Office.Core.MsoCTPDockPositionRestrict.msoCTPDockPositionRestrictNone;
                            pane.DockPosition = SavedDockPosition();
                        }
                    }
                    catch { }
                    pane.Visible = true;
                    try
                    {
                        // Braces matter: without them the DockPosition
                        // set ran unconditionally on every show, even
                        // when already correctly docked — a redundant
                        // COM set that can reset a floating pane's
                        // position/size the user arranged.
                        if (pane.Visible &&
                            pane.DockPosition != SavedDockPosition())
                        {
                            pane.DockPositionRestrict = Microsoft.Office.Core.MsoCTPDockPositionRestrict.msoCTPDockPositionRestrictNone;
                            pane.DockPosition = SavedDockPosition();
                        }
                    }
                    catch { }
                    if (pane.Visible)
                    {
                        RuntimeDiagnosticJournal.Event(
                            "pane_visible_verified", null, reason,
                            clock.ElapsedMilliseconds, null,
                            "host=Excel; attempt=" + attempt);
                        return true;
                    }
                    RuntimeDiagnosticJournal.Event("pane_visible_still_false",
                        null, reason, clock.ElapsedMilliseconds, null,
                        "host=Excel; attempt=" + attempt);
                    ReleaseWindow(key, pane, "visible stayed false");
                }
                catch (Exception ex)
                {
                    Logger.Error("ui", "ShowPaneVerified failed (" + reason +
                        ", attempt " + attempt + ")", ex);
                    RuntimeDiagnosticJournal.Event("pane_show_failed", null,
                        ex.GetType().Name, clock.ElapsedMilliseconds, null,
                        "host=Excel; attempt=" + attempt);
                    if (pane != null)
                    {
                        try { ReleaseWindow(key, pane, "show failed"); }
                        catch { }
                    }
                }
            }
            RuntimeDiagnosticJournal.Event("pane_show_failed_final", null,
                reason, clock.ElapsedMilliseconds, null, "host=Excel");
            return false;
        }

        public void ToggleActive()
        {
            if (_disposed) return;
            IntPtr key = ActiveWindowKey();
            if (key == IntPtr.Zero) return;
            // Open Workspace is idempotent (second click keeps the
            // pane open); closing uses the Office X or the in-pane
            // menu's Close pane action. Reopen after close/dispose
            // goes through the same verified path.
            ShowPaneVerified(key, "ribbon_workspace");
        }

        public void ShowSettings()
        {
            if (_disposed) return;
            IntPtr key = ActiveWindowKey();
            if (key == IntPtr.Zero) return;
            if (!ShowPaneVerified(key, "ribbon_settings")) return;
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

            // Snapshots: a controller/pane teardown callback that
            // re-enters ReleaseWindow would otherwise mutate the
            // dictionary mid-foreach and throw out of DisposeAll,
            // skipping pane removal entirely.
            foreach (var controller in new List<WorkspaceController>(_controllers.Values))
            {
                try { if (controller != null) controller.Dispose(); }
                catch (Exception ex) { Logger.Error("ui", "Controller dispose failed", ex); }
            }
            _controllers.Clear();

            foreach (var pane in new List<CustomTaskPane>(_panes.Values))
            {
                if (pane == null) continue;
                try { pane.VisibleChanged -= OnPaneVisibleChanged; } catch { }
                try { _addIn.CustomTaskPanes.Remove(pane); }
                catch (Exception ex) { Logger.Error("ui", "Task pane removal failed", ex); }
            }
            _panes.Clear();
            _widthTrackers.Clear();
            Logger.Startup("ExcelTaskPaneService disposed all panes/controllers");
        }
    }
}
