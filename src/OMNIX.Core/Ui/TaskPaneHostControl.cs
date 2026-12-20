using System;
using System.Windows.Forms;
using System.Windows.Forms.Integration;
using OMNIX.Core.Logging;
using OMNIX.Core.Ui;

namespace OMNIX.Core.Ui
{
    /// <summary>
    /// WinForms control placed inside the Office CustomTaskPane; hosts the WPF WorkspaceView
    /// through an ElementHost (spec Section 3, Layer 2: WinForms⇄WPF bridge).
    /// </summary>
    public sealed class TaskPaneHostControl : UserControl
    {
        private readonly ElementHost _host;
        private readonly WorkspaceView _view;
        private bool _disposeStarted;

        public TaskPaneHostControl(WorkspaceView view)
        {
            if (view == null) throw new ArgumentNullException("view");
            _view = view;
            _host = new ElementHost
            {
                Dock = DockStyle.Fill,
                Child = view
            };
            Controls.Add(_host);
        }

        public WorkspaceView View { get { return _view; } }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposeStarted)
            {
                _disposeStarted = true;
                try
                {
                    if (_view != null) _view.OnPaneClosing();
                }
                catch (Exception ex)
                {
                    Logger.Error("ui", "Pane closing notification failed", ex);
                }
                // Explicitly disconnect the WPF child: relying on the
                // WinForms child-dispose cascade alone can leave the
                // ElementHost holding the view (and its subscriptions)
                // alive past Office window teardown.
                try { if (_host != null) { _host.Child = null; _host.Dispose(); } }
                catch (Exception ex)
                {
                    Logger.Error("ui", "ElementHost dispose failed", ex);
                }
            }
            base.Dispose(disposing);
        }
    }
}
