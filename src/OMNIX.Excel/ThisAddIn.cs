using System;
using XL = Microsoft.Office.Interop.Excel;
using Office = Microsoft.Office.Core;
using OMNIX.Core.AiGateway;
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
            Logger.Startup("=== OMNIX.Excel ThisAddIn: static ctor reached (pid " + System.Diagnostics.Process.GetCurrentProcess().Id + ") ===");
        }

        internal ExcelHostAdapter Adapter { get; private set; }
        internal ExcelTaskPaneService Panes { get; private set; }
        internal OmnixRibbon Ribbon { get; private set; }

        internal static AiGateway SharedGateway;
        internal static ChatHistoryStore SharedHistory;
        private static readonly object SharedServicesGate = new object();
        // The dispatcher the handler was registered on: Shutdown may run
        // on a different thread, where CurrentDispatcher is a different
        // object and the real handler would leak.
        private static System.Windows.Threading.Dispatcher _dispatcher;

        private void ThisAddIn_Startup(object sender, System.EventArgs e)
        {
            Logger.Startup("ThisAddIn_Startup begin — Excel version: " + SafeVersion());
            Logger.HostName = "Excel";
            // -= first: an add-in reload in the same process must not
            // stack duplicate global handlers.
            AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
            RegisterDispatcherHandler();
            Logger.OfficeVersion = SafeVersion();
            // Environment self-check off the startup path: detect Office/Windows/
            // runtimes/registration and log short fix hints instead of failing silently.
            var selfCheck = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var env = OMNIX.Core.Diagnostics.EnvironmentDetector.Detect("Excel");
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
                Adapter = new ExcelHostAdapter(Application,
                    () => SettingsManager.Instance.Settings.ContextMaxCells,
                    () => SettingsManager.Instance.Settings.ContextMaxChars);

                if (Ribbon != null) Ribbon.BindAdapterIfReady();

                EnsureSharedServices();

                Panes = new ExcelTaskPaneService(this, Adapter);
                Panes.AttachEvents();
                Logger.Startup("ThisAddIn_Startup complete — ribbon + task pane service ready");
            }
            catch (Exception ex)
            {
                // Never throw into VSTO startup: Office hard-disables an
                // add-in that faults here. Stay passive and log instead.
                Logger.Error("startup-debug", "ThisAddIn_Startup failed; add-in stays passive", ex);
                try { if (Panes != null) { Panes.DetachEvents(); Panes.DisposeAll(); } } catch { }
                Panes = null;
                Adapter = null;
            }
        }

        internal static void EnsureSharedServices()
        {
            // Callable from startup and from pane creation (ribbon can
            // precede startup): build once, publish both services only
            // when fully constructed.
            lock (SharedServicesGate)
            {
                if (SharedGateway != null) return;
                var history = new ChatHistoryStore();
                var gateway = new AiGateway(new ProviderRegistry());
                SharedHistory = history;
                SharedGateway = gateway;
                var probe = System.Threading.Tasks.Task.Run(
                    () => gateway.ProbeLocalAsync());
                var ignored = OMNIX.Core.Ui.BackgroundTaskObserver.Observe(
                    probe, "initial local discovery",
                    (op, ex) => Logger.Error("gateway",
                        "Initial local discovery failed", ex));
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
            try
            {
                if (Panes != null)
                {
                    Panes.DetachEvents();
                    Panes.DisposeAll();
                    Panes = null;
                }
            }
            catch (Exception ex)
            {
                Logger.Error("startup-debug", "Excel pane shutdown cleanup failed", ex);
            }

            try { if (Ribbon != null) Ribbon.DetachLanguageSubscription(); } catch { }
            UnregisterDispatcherHandler();
            AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
            Logger.Startup("ThisAddIn_Shutdown complete");
        }

        protected override Office.IRibbonExtensibility CreateRibbonExtensibilityObject()
        {
            Logger.Startup("CreateRibbonExtensibilityObject -> OmnixRibbon");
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
