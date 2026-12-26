using System;
using Office = Microsoft.Office.Core;
using OMNIX.Core.Context;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Storage;

namespace OMNIX.Excel
{
    /// <summary>
    /// Thin Excel host (spec Section 3, Layer 1): only wires the Application object into the
    /// shared OMNIX.Core services and registers the ribbon + per-window task panes.
    /// The static ctor writes the very first Startup log line (spec 4.3) BEFORE any other code.
    /// </summary>
    public partial class ThisAddIn
    {
        static ThisAddIn()
        {
            // A throwing static ctor faults the type for the whole
            // Office session (tab never appears, no recovery): the
            // first log line is evidence, never a single point of failure.
            try
            {
                Logger.Startup("=== OMNIX.Excel ThisAddIn: static ctor reached (pid " + System.Diagnostics.Process.GetCurrentProcess().Id + ") ===");
            }
            catch { /* static ctor log failed; startup logging continues */ }
        }

        internal ExcelHostAdapter Adapter { get; private set; }
        internal ExcelTaskPaneService Panes { get; private set; }
        internal OmnixRibbon Ribbon { get; private set; }
        // Set when the runtime compatibility gate keeps OMNIX passive in
        // an unsupported host (pre-2013 Office loaded side-by-side, or an
        // unparsable Application.Version). The ribbon shows the fa/en
        // explanation instead of silently doing nothing.
        internal bool UnsupportedOffice { get; private set; }
        internal string UnsupportedVersion { get; private set; }

        internal static ChatHistoryStore SharedHistory;
        private static readonly object SharedServicesGate = new object();
        // The dispatcher the handler was registered on: Shutdown may run
        // on a different thread, where CurrentDispatcher is a different
        // object and the real handler would leak.
        private static System.Windows.Threading.Dispatcher _dispatcher;

        private void ThisAddIn_Startup(object sender, System.EventArgs e)
        {
            var startupClock = System.Diagnostics.Stopwatch.StartNew();
            string version = SafeVersion();
            Logger.Startup("ThisAddIn_Startup begin — Excel version: " + version);
            Logger.HostName = "Excel";
            // -= first: an add-in reload in the same process must not
            // stack duplicate global handlers.
            AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
            RegisterDispatcherHandler();
            Logger.OfficeVersion = version;
            if (!OMNIX.Core.Diagnostics.CompatibilityGate.RuntimeOfficeSupported(version))
            {
                // Fail closed: the canonical HKCU registration is
                // version-agnostic, so a pre-2013 Office installed
                // side-by-side with a supported one loads OMNIX too.
                // Stay passive (no adapter, no panes, no COM writes);
                // the ribbon button explains in fa/en.
                UnsupportedOffice = true;
                UnsupportedVersion = version;
                Logger.Startup("COMPAT_GATE: Excel version '" + version +
                    "' is unsupported (Office 2013+ required); OMNIX stays passive in this host.");
                return;
            }
            // Formula version gate: floor from the major now (16.0 means
            // at least 2016), refined to 2019/2021/2024/365 by the
            // self-check below once ProductReleaseIds are read.
            OMNIX.Core.Security.OfficeWriteSafety.HostRelease =
                OMNIX.Core.Diagnostics.OfficeCompatibility.Classify(
                    OMNIX.Core.Diagnostics.CompatibilityGate.OfficeMajorFromVersion(version),
                    0, null);
            // Environment self-check off the startup path: detect Office/Windows/
            // runtimes/registration and log short fix hints instead of failing silently.
            var selfCheck = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var env = OMNIX.Core.Diagnostics.EnvironmentDetector.Detect("Excel");
                    OMNIX.Core.Security.OfficeWriteSafety.HostRelease = env.Release;
                    BugMonitor.SetEnvironment(env);
                    BugMonitor.RunSelfCheck(env);
                    foreach (string hint in env.SelfCheckHints(OMNIX.Core.Localization.Strings.CurrentLanguage == "fa"))
                        Logger.Startup("Self-check: " + hint);
                }
                catch (Exception ex) { Logger.Error("diagnostics", "Environment self-check failed", ex); }
            });
            var ignoredSelfCheck = OMNIX.Core.Ui.BackgroundTaskObserver.Observe(
                selfCheck, "environment self-check",
                (op, ex) => Logger.Error("diagnostics", "Background " + op + " failed", ex));


            if (Application == null)
            {
                Logger.Startup("FATAL: Excel Application object is null — add-in stays passive. See startup-debug.log.");
                return;
            }

            try
            {
                // Re-entry (add-in reload on the same instance): never
                // orphan the previous pane service's subscriptions/panes.
                if (Panes != null)
                {
                    try { Panes.DetachEvents(); } catch { }
                    try { Panes.DisposeAll(); } catch { }
                    Panes = null;
                }
                Adapter = new ExcelHostAdapter(Application,
                    () => SettingsManager.Instance.Settings.ContextMaxCells,
                    () => SettingsManager.Instance.Settings.ContextMaxChars);

                if (Ribbon != null)
                {
                    // Reload on the same instance: Shutdown detached
                    // the ribbon's language/settings subscriptions.
                    Ribbon.EnsureSubscriptions();
                    Ribbon.BindAdapterIfReady();
                }

                EnsureSharedServices();

                Panes = new ExcelTaskPaneService(this, Adapter);
                Panes.AttachEvents();
                Logger.Startup("ThisAddIn_Startup complete — ribbon + task pane service ready");
                BugMonitorAudit.RecordTiming("startup_excel", startupClock.ElapsedMilliseconds, "Excel");
            }
            catch (Exception ex)
            {
                BugMonitorAudit.RecordTiming("startup_excel", startupClock.ElapsedMilliseconds, "Excel");
                // Never throw into VSTO startup: Office hard-disables an
                // add-in that faults here. Stay passive and log instead.
                Logger.Error("startup-debug", "ThisAddIn_Startup failed; add-in stays passive", ex);
                if (Panes != null)
                {
                    try { Panes.DetachEvents(); } catch { }
                    try { Panes.DisposeAll(); } catch { }
                }
                Panes = null;
                Adapter = null;
            }
        }

        internal static void EnsureSharedServices()
        {
            // Callable from startup and from pane creation (ribbon can
            // precede startup): build once, publish only when constructed.
            // Only the history store is shared. Each pane builds its own
            // gateway/registry (per-document provider state) and probes
            // local providers itself, so a shared gateway here was pure
            // startup cost: ~20 provider adapters constructed and a local
            // discovery probe fired for a gateway nothing ever read.
            lock (SharedServicesGate)
            {
                if (SharedHistory != null) return;
                var history = new ChatHistoryStore();
                SharedHistory = history;
                // Prewarm the skill packs off the UI thread: the first
                // pane's skill picker otherwise parses every bundled +
                // user pack synchronously during pane creation. The pane
                // auto-opens ~1.5s after startup, so this normally lands
                // first; Skills.Packs is cached and thread-safe either way.
                var prewarm = System.Threading.Tasks.Task.Run(
                    () => { var packs = OMNIX.Core.Agent.Skills.Packs; });
                var ignored = OMNIX.Core.Ui.BackgroundTaskObserver.Observe(
                    prewarm, "skill pack prewarm",
                    (op, ex) => Logger.Error("skills",
                        "Skill pack prewarm failed", ex));
            }
        }

        private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            Logger.Error("startup-debug",
                "AppDomain.UnhandledException (terminating=" + e.IsTerminating + ")",
                e.ExceptionObject as Exception);
        }

        private static void OnUnobservedTaskException(object sender, System.Threading.Tasks.UnobservedTaskExceptionEventArgs e)
        {
            Logger.Error("startup-debug", "TaskScheduler.UnobservedTaskException", e.Exception);
            e.SetObserved();
        }

        // WPF task-pane exceptions surface on the Office UI dispatcher, not
        // AppDomain: capture them into the structured log. Handled is set
        // only where DispatcherExceptionPolicy deems it safe (ordinary UI
        // exceptions, not fatal/load failures or repeat loops), so a pane
        // bug cannot crash Office but a broken add-in is not hidden either.
        private static void RegisterDispatcherHandler()
        {
            try
            {
                var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                if (_dispatcher != null && !object.ReferenceEquals(_dispatcher, dispatcher))
                {
                    try { _dispatcher.UnhandledException -= OnDispatcherUnhandledException; } catch { }
                }
                dispatcher.UnhandledException -= OnDispatcherUnhandledException;
                dispatcher.UnhandledException += OnDispatcherUnhandledException;
                _dispatcher = dispatcher;
            }
            catch (Exception ex)
            {
                Logger.Error("ui-dispatcher", "Could not register DispatcherUnhandledException handler", ex);
            }
        }

        private static void UnregisterDispatcherHandler()
        {
            try
            {
                var dispatcher = _dispatcher ??
                    System.Windows.Threading.Dispatcher.CurrentDispatcher;
                dispatcher.UnhandledException -= OnDispatcherUnhandledException;
            }
            catch { }
            finally { _dispatcher = null; }
        }

        private static void OnDispatcherUnhandledException(object sender,
            System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
        {
            try
            {
                bool handled = DispatcherExceptionPolicy.ShouldMarkHandled(e.Exception);
                e.Handled = handled;
                Logger.Error("ui-dispatcher",
                    "Dispatcher.UnhandledException (handled=" + handled + ")", e.Exception);
            }
            catch
            {
                // The handler itself must never throw into Office.
            }
        }

        private string SafeVersion()
        {
            try { return Application.Version; } catch { return "?"; }
        }

        private void ThisAddIn_Shutdown(object sender, System.EventArgs e)
        {
            Logger.Startup("ThisAddIn_Shutdown begin");
            // Dispose panes/controllers FIRST: their teardown can queue
            // settings/bug evidence, so flushing before it would lose
            // exactly the last writes. Detach and DisposeAll get
            // separate tries so one failure cannot skip the other.
            if (Panes != null)
            {
                try { Panes.DetachEvents(); }
                catch (Exception ex) { Logger.Error("startup-debug", "Excel pane detach failed", ex); }
                try { Panes.DisposeAll(); }
                catch (Exception ex) { Logger.Error("startup-debug", "Excel pane shutdown cleanup failed", ex); }
                Panes = null;
            }
            Adapter = null;
            try { SettingsManager.Instance.FlushPendingSave(); } catch { }
            try { BugMonitor.FlushPending(); } catch { }

            try { if (Ribbon != null) Ribbon.DetachLanguageSubscription(); } catch { }
            UnregisterDispatcherHandler();
            AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
            Logger.Startup("ThisAddIn_Shutdown complete");
        }

        protected override Office.IRibbonExtensibility CreateRibbonExtensibilityObject()
        {
            Logger.Startup("CreateRibbonExtensibilityObject -> OmnixRibbon");
            // Reuse the existing ribbon object: a second OmnixRibbon
            // would stack duplicate LanguageChanged/SettingsChanged
            // subscriptions (instance handlers, so -= in the ctor
            // cannot remove the previous instance's) and leak it.
            if (Ribbon != null)
            {
                Ribbon.EnsureSubscriptions();
                return Ribbon;
            }
            try
            {
                Ribbon = new OmnixRibbon(this);
                return Ribbon;
            }
            catch (Exception ex)
            {
                Logger.Error("startup-debug", "Ribbon creation failed", ex);
                return null;
            }
        }

        #region VSTO generated code

        /// <summary>
        /// Required method for Designer support - do not modify
        /// the contents of this method with the code editor.
        /// </summary>
        private void InternalStartup()
        {
            this.Startup += new System.EventHandler(ThisAddIn_Startup);
            this.Shutdown += new System.EventHandler(ThisAddIn_Shutdown);
        }

        #endregion
    }
}
