using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Office = Microsoft.Office.Core;

namespace OMNIX.Excel
{
    /// <summary>
    /// Ribbon XML extensibility class (spec Layer 2). Hosts register it through
    /// CreateRibbonExtensibilityObject(); all callbacks delegate to the task pane service.
    /// </summary>
    [ComVisible(true)]
    public class OmnixRibbon : Office.IRibbonExtensibility
    {
        private readonly ThisAddIn _addIn;
        private Office.IRibbonUI _ribbonUi;

        public OmnixRibbon(ThisAddIn addIn)
        {
            _addIn = addIn;
            EnsureSubscriptions();
        }

        // Idempotent (-= before +=). ThisAddIn reuses one ribbon
        // object across an add-in reload in the same process, but
        // Shutdown detaches these subscriptions — without a way to
        // re-attach, a reloaded ribbon never relabelled on a
        // language/settings change again.
        internal void EnsureSubscriptions()
        {
            // -= first: an add-in reload must not stack duplicate handlers.
            // Guarded like SettingsChanged below: the ribbon must load
            // (with its initial labels) even if this subscription fails.
            try
            {
                OMNIX.Core.Localization.Strings.LanguageChanged -= OnLanguageChanged;
                OMNIX.Core.Localization.Strings.LanguageChanged += OnLanguageChanged;
            }
            catch { /* labels still resolve; only live relabel is lost */ }
            // Language changed in another Office host: follow even when no
            // pane is open in this host yet (settings watcher reloads it).
            try
            {
                OMNIX.Core.Settings.SettingsManager.Instance.SettingsChanged -= OnSettingsChanged;
                OMNIX.Core.Settings.SettingsManager.Instance.SettingsChanged += OnSettingsChanged;
            }
            catch { /* ribbon must load even if settings cannot */ }
        }

        private void OnSettingsChanged(object sender,
            OMNIX.Core.Settings.SettingsChangedEventArgs e)
        {
            try
            {
                if (e != null && e.HasField("UiLanguage"))
                    OMNIX.Core.Localization.Strings.SetCurrentLanguage(
                        OMNIX.Core.Settings.SettingsManager.Instance.Settings.UiLanguage);
            }
            catch { /* stale ribbon after an add-in reload */ }
        }

        public string GetCustomUI(string ribbonID)
        {
            OMNIX.Core.Logging.Logger.Startup("GetCustomUI ribbonID=" + ribbonID);
            if (!string.Equals(ribbonID, "Microsoft.Excel.Workbook", StringComparison.Ordinal))
                return null;
            try
            {
                string xml = LoadRibbonXml();
                if (string.IsNullOrWhiteSpace(xml))
                {
                    OMNIX.Core.Logging.Logger.Startup("GetCustomUI: ribbon XML empty — returning null");
                    return null;
                }
                return xml;
            }
            catch (Exception ex)
            {
                // A ribbon callback must never throw into Office.
                OMNIX.Core.Logging.Logger.Error("ui", "GetCustomUI failed", ex);
                return null;
            }
        }

        private static string LoadRibbonXml()
        {
            Assembly asm = typeof(OmnixRibbon).Assembly;
            using (var stream = asm.GetManifestResourceStream("OMNIX.Excel.OmnixRibbon.xml"))
            {
                if (stream == null)
                {
                    OMNIX.Core.Logging.Logger.Startup("OmnixRibbon.xml embedded resource NOT FOUND — manifest resources: " + string.Join(", ", asm.GetManifestResourceNames()));
                    return null;
                }
                using (var reader = new StreamReader(stream))
                    return reader.ReadToEnd();
            }
        }

        // ------------------------------------------------------------ callbacks

        public void Ribbon_Load(Office.IRibbonUI ribbonUi)
        {
            var ribbonClock = System.Diagnostics.Stopwatch.StartNew();
            _ribbonUi = ribbonUi;
            // Tab auto-select is best-effort (Office may refuse during
            // load), but never silent: startup-debug.log / omnix-bugs.json
            // must show whether it was requested and whether it failed,
            // so a missing auto-selected tab is diagnosable from the bug
            // file alone. Real proof is the UI acceptance gate reading
            // IsSelected before any manual activation.
            try
            {
                _ribbonUi.ActivateTab("OmnixTab");
                OMNIX.Core.Logging.Logger.Startup("Ribbon_Load: OMNIX tab auto-select requested (OmnixTab)");
            }
            catch (Exception ex)
            {
                OMNIX.Core.Logging.Logger.Startup(
                    "Ribbon_Load: OMNIX tab auto-select FAILED: " + ex.GetType().Name + ": " + ex.Message);
                ScheduleTabAutoSelectRetry();
            }
            OMNIX.Core.Logging.BugMonitorAudit.RecordTiming("ribbon_load",
                ribbonClock.ElapsedMilliseconds, "Excel");
            try { BindAdapterIfReady(); }
            catch (Exception ex)
            {
                OMNIX.Core.Logging.Logger.Error("ui", "Ribbon_Load bind failed", ex);
            }
        }

        // Office sometimes refuses ActivateTab while the ribbon is still
        // loading, then accepts it moments later. One deferred retry on
        // the UI dispatcher (never a loop, never throws): a stale ribbon
        // after shutdown/reload just logs and stays passive.
        private void ScheduleTabAutoSelectRetry()
        {
            try
            {
                var timer = new System.Windows.Threading.DispatcherTimer(
                    System.Windows.Threading.DispatcherPriority.Background)
                { Interval = System.TimeSpan.FromMilliseconds(750) };
                timer.Tick += delegate
                {
                    timer.Stop();
                    try
                    {
                        if (_ribbonUi == null) return;
                        _ribbonUi.ActivateTab("OmnixTab");
                        OMNIX.Core.Logging.Logger.Startup(
                            "Ribbon_Load: OMNIX tab auto-select retry requested (OmnixTab)");
                    }
                    catch (Exception retryEx)
                    {
                        OMNIX.Core.Logging.Logger.Startup(
                            "Ribbon_Load: OMNIX tab auto-select retry FAILED: " +
                            retryEx.GetType().Name + ": " + retryEx.Message);
                    }
                };
                timer.Start();
            }
            catch { /* auto-select is best-effort; the tab itself still loads */ }
        }

        internal void BindAdapterIfReady()
        {
            if (_ribbonUi == null || _addIn == null || _addIn.Adapter == null) return;
            var visibleHost = _addIn.Adapter as OMNIX.Core.Context.IVisibleOfficeExecutionHost;
            if (visibleHost != null) visibleHost.BindRibbon(_ribbonUi);
        }

        public bool GetVisible(Office.IRibbonControl control)
        {
            return true;
        }


        // ---------------------------------------------------- localization
        // Labels/screentips/supertips resolve from the fa/en dictionaries
        // through the shared RibbonLabels mapping. Office caches callback
        // values, so a language switch must Invalidate() to relabel now.

        private void OnLanguageChanged(string language)
        {
            try { if (_ribbonUi != null) _ribbonUi.Invalidate(); }
            catch { /* stale ribbon after an add-in reload: labels re-query on load */ }
        }

        internal void DetachLanguageSubscription()
        {
            OMNIX.Core.Localization.Strings.LanguageChanged -= OnLanguageChanged;
            try { OMNIX.Core.Settings.SettingsManager.Instance.SettingsChanged -= OnSettingsChanged; }
            catch { }
            // Drop the stale COM reference so a queued tab-select
            // retry or late language change cannot call into a
            // torn-down ribbon UI after shutdown.
            _ribbonUi = null;
        }

        private static string UiLanguage()
        {
            // The ribbon can load before any pane exists, so read the
            // persisted choice, not Strings.CurrentLanguage (still the
            // English default at that point).
            try { return OMNIX.Core.Settings.SettingsManager.Instance.Settings.UiLanguage; }
            catch { return OMNIX.Core.Localization.Strings.CurrentLanguage; }
        }

        private static string Localized(string key)
        {
            if (key == null) return null;
            try { return OMNIX.Core.Localization.Strings.T(key, UiLanguage()); }
            catch (Exception ex)
            {
                // A ribbon callback must never throw into Office.
                OMNIX.Core.Logging.Logger.Error("ui", "Ribbon label lookup failed", ex);
                return null;
            }
        }

        public string GetLabel(Office.IRibbonControl control)
        {
            try
            {
                return Localized(OMNIX.Core.Ui.RibbonLabels.LabelKeyFor(
                    control != null ? control.Id : null));
            }
            catch (Exception ex)
            {
                // A ribbon callback must never throw into Office.
                OMNIX.Core.Logging.Logger.Error("ui", "Ribbon label lookup failed", ex);
                return null;
            }
        }

        public string GetScreentip(Office.IRibbonControl control)
        {
            try
            {
                return Localized(OMNIX.Core.Ui.RibbonLabels.ScreentipKeyFor(
                    control != null ? control.Id : null));
            }
            catch (Exception ex)
            {
                // A ribbon callback must never throw into Office.
                OMNIX.Core.Logging.Logger.Error("ui", "Ribbon label lookup failed", ex);
                return null;
            }
        }

        public stdole.IPictureDisp GetImage(Office.IRibbonControl control)
        {
            try
            {
                return OMNIX.Core.Ui.RibbonImage.ForControl(
                    control != null ? control.Id : null);
            }
            catch (Exception ex)
            {
                // A ribbon callback must never throw into Office.
                OMNIX.Core.Logging.Logger.Error("ui", "Ribbon image lookup failed", ex);
                return null;
            }
        }

        public string GetKeytip(Office.IRibbonControl control)
        {
            try
            {
                return Localized(OMNIX.Core.Ui.RibbonLabels.KeytipKeyFor(
                    control != null ? control.Id : null));
            }
            catch (Exception ex)
            {
                // A ribbon callback must never throw into Office.
                OMNIX.Core.Logging.Logger.Error("ui", "Ribbon label lookup failed", ex);
                return null;
            }
        }

        public string GetSupertip(Office.IRibbonControl control)
        {
            try
            {
                return Localized(OMNIX.Core.Ui.RibbonLabels.SupertipKeyFor(
                    control != null ? control.Id : null));
            }
            catch (Exception ex)
            {
                // A ribbon callback must never throw into Office.
                OMNIX.Core.Logging.Logger.Error("ui", "Ribbon label lookup failed", ex);
                return null;
            }
        }

        private void ShowUnsupportedOfficeIfNeeded()
        {
            if (_addIn == null || !_addIn.UnsupportedOffice) return;
            try
            {
                bool fa = OMNIX.Core.Localization.Strings.Normalize(UiLanguage()) == "fa";
                System.Windows.Forms.MessageBox.Show(
                    OMNIX.Core.Diagnostics.CompatibilityGate.UnsupportedOfficeMessage(
                        fa, "Excel", _addIn.UnsupportedVersion),
                    "OMNIX", System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Information,
                    System.Windows.Forms.MessageBoxDefaultButton.Button1,
                    fa ? System.Windows.Forms.MessageBoxOptions.RightAlign |
                         System.Windows.Forms.MessageBoxOptions.RtlReading
                       : (System.Windows.Forms.MessageBoxOptions)0);
            }
            catch (Exception ex)
            {
                OMNIX.Core.Logging.Logger.Error("ui", "Unsupported-office message failed", ex);
            }
        }

        public void OnOpenWorkspace(Office.IRibbonControl control)
        {
            try
            {
                OMNIX.Core.Logging.Logger.Startup("Ribbon: OnOpenWorkspace");
                OMNIX.Core.Logging.RuntimeDiagnosticJournal.Event(
                    "ribbon_click", null, "workspace", null, null,
                    "host=Excel/OmnixRibbon");
                if (_addIn.Panes == null)
                {
                    OMNIX.Core.Logging.Logger.Startup("Ribbon: pane service unavailable (startup incomplete)");
                    OMNIX.Core.Logging.RuntimeDiagnosticJournal.Event(
                        "ribbon_click", null, "pane_unavailable", null, null,
                        "host=Excel");
                    ShowUnsupportedOfficeIfNeeded();
                    return;
                }
                var ribbonWatch = System.Diagnostics.Stopwatch.StartNew();
                _addIn.Panes.ToggleActive();
                OMNIX.Core.Logging.RuntimeDiagnosticJournal.Event(
                    "ribbon_open_workspace", null, "toggled",
                    ribbonWatch.ElapsedMilliseconds, null,
                    "host=Excel");
            }
            catch (Exception ex)
            {
                OMNIX.Core.Logging.Logger.Error("ui", "OnOpenWorkspace failed", ex);
            }
        }

        public void OnOpenSettings(Office.IRibbonControl control)
        {
            try
            {
                OMNIX.Core.Logging.Logger.Startup("Ribbon: OnOpenSettings");
                if (_addIn.Panes == null)
                {
                    OMNIX.Core.Logging.Logger.Startup("Ribbon: pane service unavailable (startup incomplete)");
                    OMNIX.Core.Logging.RuntimeDiagnosticJournal.Event(
                        "ribbon_click", null, "pane_unavailable", null, null,
                        "host=Excel");
                    ShowUnsupportedOfficeIfNeeded();
                    return;
                }
                var ribbonWatch = System.Diagnostics.Stopwatch.StartNew();
                _addIn.Panes.ShowSettings();
                OMNIX.Core.Logging.RuntimeDiagnosticJournal.Event(
                    "ribbon_open_settings", null, "shown",
                    ribbonWatch.ElapsedMilliseconds, null,
                    "host=Excel");
            }
            catch (Exception ex)
            {
                OMNIX.Core.Logging.Logger.Error("ui", "OnOpenSettings failed", ex);
            }
        }
    }
}
