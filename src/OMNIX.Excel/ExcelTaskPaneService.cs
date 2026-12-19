using System;
using System.Collections.Generic;
using System.Windows.Forms;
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
    /// Docked RIGHT (msoCTPDockPositionRight), default width 360px, user-resizable.
    /// </summary>
    public sealed class ExcelTaskPaneService
    {
        private const int DefaultWidth = 360;
        private const int MaxWidth = 640;

        private readonly ThisAddIn _addIn;
        private readonly IHostAdapter _adapter;
        private readonly Dictionary<IntPtr, CustomTaskPane> _panes = new Dictionary<IntPtr, CustomTaskPane>();
        private readonly Dictionary<IntPtr, WorkspaceController> _controllers = new Dictionary<IntPtr, WorkspaceController>();
        private bool _clamping;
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
            _addIn.Application.WindowActivate += OnWindowActivate;
            _addIn.Application.WindowDeactivate += OnWindowDeactivate;
            _addIn.Application.SheetSelectionChange += OnSheetSelectionChange;
            _addIn.Application.WorkbookBeforeClose += OnWorkbookBeforeClose;
            _startupTimer = new System.Windows.Forms.Timer { Interval = 1500 };
            _startupTimer.Tick += OnStartupTick;
            _startupTimer.Start();
            _attached = true; // only once fully attached
            Logger.Startup("ExcelTaskPaneService events attached");
        }

        public void DetachEvents()
        {
            _attached = false;
            if (_startupTimer != null)
            {
                _startupTimer.Stop();
                _startupTimer.Tick -= OnStartupTick;
                _startupTimer.Dispose();
                _startupTimer = null;
            }
            try
            {
                _addIn.Application.WindowActivate -= OnWindowActivate;
                _addIn.Application.WindowDeactivate -= OnWindowDeactivate;
                _addIn.Application.SheetSelectionChange -= OnSheetSelectionChange;
                _addIn.Application.WorkbookBeforeClose -= OnWorkbookBeforeClose;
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
                _startupTimer.Stop(); // Stop before construction, including its failure path.
                ShowNewWindow(key, window);
            } catch (Exception ex) { Logger.Error("ui", "Deferred startup workspace failed", ex); }
        }

        private void ShowNewWindow(IntPtr key, object window)
        {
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

        private void OnWindowDeactivate(XL.Workbook wb, XL.Window wn) { }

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

        private void OnWorkbookBeforeClose(XL.Workbook wb, ref bool cancel)
        {
            // Excel can still cancel this event, so cleanup must not happen here. VSTO disposes
            // the window-bound host control only after the window is actually torn down; the
            // host-control Disposed handler then releases the matching controller/pane state.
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

            TaskPaneHostControl hostControl = null;
            try
            {
                hostControl = new TaskPaneHostControl(controller.View);
                pane = _addIn.CustomTaskPanes.Add(hostControl, "OMNIX", window);
                pane.DockPosition = Microsoft.Office.Core.MsoCTPDockPosition.msoCTPDockPositionRight;
                try { pane.Width = DefaultWidth; } catch { }
                pane.VisibleChanged += OnPaneVisibleChanged;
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
            CustomTaskPane capturedPane = pane;
            hostControl.SizeChanged += delegate { ClampPaneWidth(capturedPane); };
            hostControl.Disposed += delegate
            {
                if (!_disposed)
                    ReleaseWindow(key, capturedPane, "task-pane host disposed");
            };

            Logger.Startup("Excel task pane created for window " + key + " (width " + DefaultWidth + ", docked right)");
            return pane;
        }

        private object ActiveWindowObject()
        {
            try { return _addIn.Application.ActiveWindow; }
            catch { return null; }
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
                foreach (var kv in _panes)
                {
                    if (ReferenceEquals(kv.Value, pane))
                    {
                        WorkspaceController controller;
                        if (_controllers.TryGetValue(kv.Key, out controller) && controller != null)
                            controller.OnPaneClosing();
                        break;
                    }
                }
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
            if (_disposed) return;
            IntPtr key = ActiveWindowKey();
            if (key == IntPtr.Zero) return;
            CustomTaskPane pane = EnsurePane(key);
            if (pane == null) return;
            // Open Workspace is idempotent; closing uses the pane close button.
            pane.Visible = true;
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
            DetachEvents();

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
