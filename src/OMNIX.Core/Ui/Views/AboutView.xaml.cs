using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Reflection;
using System.IO;
using System.Threading.Tasks;
using OMNIX.Core.Logging;
using OMNIX.Core.Security;
using OMNIX.Core.Settings;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace OMNIX.Core.Ui
{
    /// <summary>
    /// About page — fixed content mandated by spec Section 8. Exact links, exact text.
    /// Every row is one clickable element: Process.Start with UseShellExecute=true.
    /// Icons are official brand vectors (Simple Icons, CC0) embedded in the assembly —
    /// no internet needed to display them.
    /// </summary>
    public partial class AboutView : UserControl
    {
        private string _versionDisplay = "v0.2";
        private bool _shown;

        private void RefreshVersionText()
        {
            VersionText.Text = Localization.Strings.T("S.Misc.Version") + " " + _versionDisplay;
        }

        public AboutView()
        {
            InitializeComponent();
            try
            {
                Version v = Assembly.GetExecutingAssembly().GetName().Version;
                _versionDisplay = "v" + v.ToString(2); // display v0.2; assembly stays 0.2.0.0 internally
                RefreshVersionText();
            }
            catch { }
            BugFilePathText.Text = BugMonitor.BugFilePath;
            // System card + learning status load on first show (OnShown),
            // not in the constructor: About is a lazy page and neither
            // environment detection nor reading the recipe store / knowledge
            // pack belongs on the pane-creation path.
        }

        /// <summary>First display: load the system card and learning
        /// status once. Later displays refresh language-bound text,
        /// recent errors and learning status so they never stay at
        /// their construction-time values for the life of the pane.</summary>
        public void ShowSection(string section)
        {
            MonitorSection.Visibility = section == "monitor" ? Visibility.Visible : Visibility.Collapsed;
            LearningSection.Visibility = section == "learning" ? Visibility.Visible : Visibility.Collapsed;
            SystemSection.Visibility = Visibility.Collapsed;
        }
        public void OnShown()
        {
            if (!_shown)
            {
                _shown = true;
                LoadSystemCard();
                LoadLearningStatus();
                return;
            }
            RefreshLanguage();
        }

        // Cached across AboutView instances (pane/window recreation): the
        // card is painted synchronously from cache, so it never flickers
        // back to the placeholder or re-runs detection on every load.
        // The cache key carries language + host, so a fa/en switch or a
        // different Office host invalidates by construction.
        private static readonly SystemCardCache CardCache = new SystemCardCache();

        /// <summary>fa/en switch: code-set text (system card, recent
        /// errors, learning status) follows the new language. XAML
        /// DynamicResource text is swapped by WorkspaceController.</summary>
        public void RefreshLanguage()
        {
            RefreshVersionText();
            BugFilePathText.Text = BugMonitor.BugFilePath;
            // Not shown yet: OnShown loads in the then-current language.
            if (!_shown) return;
            LoadSystemCard();
            LoadLearningStatus();
        }

        private void ApplySystemCard(string[] result)
        {
            // Malformed detection output degrades to the failure text
            // instead of faulting the async-void load wrapper.
            if (result == null || result.Length < 2)
            {
                SystemCardText.Text = Localization.Strings.T("S.About.SystemFailed");
                SystemHintsText.Visibility = Visibility.Collapsed;
                return;
            }
            SystemCardText.Text = result[0] ?? "";
            SystemHintsText.Text = result[1] ?? "";
            SystemHintsText.Visibility = string.IsNullOrEmpty(result[1]) ? Visibility.Collapsed : Visibility.Visible;
        }

        // System card: cached detection off the UI thread, short fa/en
        // text. Recent errors are NOT cached (they change as errors are
        // logged) and refresh independently without touching the card.
        // VSTO/harness may have no SynchronizationContext: every async
        // About operation runs through OfficeUi so continuations resume
        // on the dispatcher (cross-thread TextBlock crash in CI).
        private async void LoadSystemCard()
        {
            try { await OfficeUi.RunAsync(Dispatcher, LoadSystemCardCore); }
            catch (Exception ex) { Logger.Error("ui", "About system card failed", ex); }
        }

        private async Task LoadSystemCardCore()
        {
            bool fa = Localization.Strings.IsPersian(SettingsManager.Instance.Settings.UiLanguage);
            string key = SystemCardCache.KeyFor(fa ? "fa" : "en", Logger.HostName);
            string[] cached;
            if (CardCache.TryGet(key, out cached)) ApplySystemCard(cached);
            LoadRecentErrors(fa);
            if (cached != null) return;
            try
            {
                var result = await CardCache.GetOrLoadAsync(key, () => Task.Run(() =>
                {
                    var env = OMNIX.Core.Diagnostics.EnvironmentDetector.Detect(Logger.HostName);
                    string hints = string.Join("\n", env.SelfCheckHints(fa));
                    return new[] { env.SystemCard(fa), hints };
                }));
                // Language/host may have changed while detecting; only
                // paint if this load still matches the current settings.
                bool nowFa = Localization.Strings.IsPersian(SettingsManager.Instance.Settings.UiLanguage);
                if (SystemCardCache.KeyFor(nowFa ? "fa" : "en", Logger.HostName) == key)
                    ApplySystemCard(result);
            }
            catch (Exception ex)
            {
                Logger.Error("ui", "System card detection failed", ex);
                SystemCardText.Text = Localization.Strings.T("S.About.SystemFailed", fa ? "fa" : "en");
            }
        }

        private async void LoadRecentErrors(bool fa)
        {
            try { await OfficeUi.RunAsync(Dispatcher, () => LoadRecentErrorsCore(fa)); }
            catch (Exception ex) { Logger.Error("ui", "About recent errors failed", ex); }
        }

        private async Task LoadRecentErrorsCore(bool fa)
        {
            try
            {
                string errorText = await Task.Run(() =>
                {
                    var errors = Logger.RecentErrors(3);
                    string lang = fa ? "fa" : "en";
                    return errors.Count == 0
                        ? Localization.Strings.T("S.About.NoRecentErrors", lang)
                        : string.Format(Localization.Strings.T("S.About.RecentErrors", lang),
                            Localization.BidiText.LocalizeDigits(
                                errors.Count.ToString(),
                                Localization.Strings.IsPersian(lang)));
                });
                bool nowFa = Localization.Strings.IsPersian(SettingsManager.Instance.Settings.UiLanguage);
                if (nowFa == fa) RecentErrorsText.Text = errorText;
            }
            catch (Exception ex) { Logger.Error("ui", "Recent errors load failed", ex); }
        }

        private async void ExportDiagnostics(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("export_diagnostics");
            try { await OfficeUi.RunAsync(Dispatcher, ExportDiagnosticsCore); }
            catch (Exception ex) { Logger.Error("ui", "Diagnostics export failed", ex); }
        }

        private async Task ExportDiagnosticsCore()
        {
            if (!DiagnosticsButton.IsEnabled) return; // queued double-click
            // Disable before the modal dialog: its nested message pump
            // could otherwise run a queued second click into a 2nd dialog.
            DiagnosticsButton.IsEnabled = false;
            long exportTimer = RuntimeDiagnosticJournal.StartTimer();
            bool fa = Localization.Strings.IsPersian(SettingsManager.Instance.Settings.UiLanguage);
            var dialog = new Microsoft.Win32.SaveFileDialog {
                Filter = Localization.Strings.T("S.BugMonitor.Export", fa ? "fa" : "en") + " (*.json)|*.json", DefaultExt = ".json", AddExtension = true,
                FileName = "OMNIX-bug-report-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json"
            };
            bool? picked;
            try { picked = dialog.ShowDialog(); }
            catch { DiagnosticsButton.IsEnabled = true; throw; }
            if (picked != true)
            {
                RuntimeDiagnosticJournal.Export("diagnostics", "cancelled",
                    RuntimeDiagnosticJournal.ElapsedMs(exportTimer));
                DiagnosticsButton.IsEnabled = true; return;
            }
            if (PathPolicy.ValidateUserPickedExportPath(dialog.FileName, ".json") != null)
            {
                RuntimeDiagnosticJournal.Export("diagnostics", "invalid_path",
                    RuntimeDiagnosticJournal.ElapsedMs(exportTimer));
                DiagnosticsStatus.Text = Localization.Strings.T("S.Security.ExportPathInvalid"); DiagnosticsButton.IsEnabled = true; return;
            }
            DiagnosticsStatus.Text = Localization.Strings.T("S.About.PreparingReport", fa ? "fa" : "en");
            try
            {
                string destination = dialog.FileName;
                int requests = await Task.Run(() => {
                    // One sendable JSON: bug monitor + installer events +
                    // runtime traces + environment + self-check.
                    var report = BugMonitor.BuildSendableReport();
                    try
                    {
                        var env = OMNIX.Core.Diagnostics.EnvironmentDetector.Detect(Logger.HostName);
                        BugMonitor.SetEnvironment(env);
                        report["environment"] = BugMonitor.EnvironmentSnapshot(env);
                        report["selfCheck"] = BugMonitor.SelfCheck(env);
                        // Proactive audit with live data: design colours,
                        // fa/en strings, all capabilities, settings,
                        // skills/routing, disk, version, memory, provider
                        // latency — smallest wrong details included.
                        var capabilityRows = new List<string[]>();
                        foreach (Context.HostType hostType in new[]
                            { Context.HostType.Excel, Context.HostType.Word,
                              Context.HostType.PowerPoint })
                            foreach (var cap in Context.OfficeCapabilityRegistry.ForHost(hostType))
                                capabilityRows.Add(new[]
                                    { hostType.ToString(), cap.Id, cap.Category,
                                      cap.Description, cap.Arguments });
                        report["proactiveAudit"] = BugMonitorAudit.Audit(env,
                            Localization.Strings.AllValues("fa"),
                            Localization.Strings.AllValues("en"),
                            capabilityRows,
                            SettingsManager.Instance.Settings, null);
                        report["runtimeDiagnostics"] = DiagnosticReport.Collect();
                        // Refresh monitor after self-check so its result is included.
                        report["monitor"] = BugMonitor.BuildSendableReport()["monitor"];
                    }
                    catch (Exception ex) { Logger.Error("diagnostics", "Bug report enrichment failed", ex); }
                    string temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try {
                        File.WriteAllText(temp, report.ToString(Formatting.Indented), new System.Text.UTF8Encoding(false));
                        if (File.Exists(destination)) File.Replace(temp, destination, null);
                        else File.Move(temp, destination);
                    } finally { if (File.Exists(temp)) File.Delete(temp); }
                    var runtime = report["runtimeDiagnostics"] as Newtonsoft.Json.Linq.JObject;
                    var traces = runtime == null ? null : runtime["requests"] as Newtonsoft.Json.Linq.JArray;
                    return traces == null ? 0 : traces.Count;
                });
                RuntimeDiagnosticJournal.Export("diagnostics", "saved",
                    RuntimeDiagnosticJournal.ElapsedMs(exportTimer),
                    "requests=" + requests);
                DiagnosticsStatus.Text = string.Format(
                    Localization.Strings.T("S.About.ReportSaved", fa ? "fa" : "en"),
                    Localization.BidiText.LocalizeDigits(requests.ToString(), fa));
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticJournal.Export("diagnostics", "failed",
                    RuntimeDiagnosticJournal.ElapsedMs(exportTimer),
                    "type=" + ex.GetType().Name);
                // Do not show or log exception messages containing personal destination paths.
                DiagnosticsStatus.Text = Localization.Strings.T("S.DiagnosticsFailed", fa ? "fa" : "en") + " " + ex.GetType().Name;
            }
            finally { DiagnosticsButton.IsEnabled = true; }
        }

        private void CopyBugFilePath(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("copy_bug_file_path");
            try
            {
                Clipboard.SetText(BugMonitor.BugFilePath);
                DiagnosticsStatus.Text = Localization.Strings.T("S.BugMonitor.Copied");
            }
            catch (Exception ex) { Logger.Error("ui", "Copy bug file path failed", ex); }
        }

        private void OpenBugFileFolder(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("open_bug_file_folder");
            try
            {
                Directory.CreateDirectory(BugMonitor.LogsDir);
                Process.Start(new ProcessStartInfo
                {
                    FileName = BugMonitor.LogsDir,
                    UseShellExecute = true
                });
            }
            catch (Exception ex) { Logger.Error("ui", "Open bug file folder failed", ex); }
        }

        // --- Learning & memory (docs/LEARNING.md): explicit clicks only.
        // Fetch is read-only HTTPS; share/export are user-reviewed. Nothing
        // is ever uploaded silently.
        private string Lang { get { return SettingsManager.Instance.Settings.UiLanguage; } }

        private async void LoadLearningStatus()
        {
            try { await OfficeUi.RunAsync(Dispatcher, LoadLearningStatusCore); }
            catch (Exception ex) { Logger.Error("ui", "About LoadLearningStatus failed", ex); }
        }

        private async Task LoadLearningStatusCore()
        {
            try
            {
                string lang = Lang; // capture on UI thread, not in Task.Run
                var state = await Task.Run(() =>
                {
                    var service = OMNIX.Core.Agent.Database.LearningService.OpenDefault();
                    return new
                    {
                        Text = string.Format(
                            OMNIX.Core.Localization.Strings.T("S.Learning.Status", lang),
                            OMNIX.Core.Localization.BidiText.LocalizeDigits(
                                service.RecipeCount.ToString(),
                                OMNIX.Core.Localization.Strings.IsPersian(lang)),
                            OMNIX.Core.Localization.BidiText.ForUi(
                                service.LoadCurrentPack().DisplayVersion,
                                OMNIX.Core.Localization.Strings.IsPersian(lang))),
                        Paused = service.IsPaused
                    };
                });
                LearningStatus.Text = state.Text;
                LearningPauseButton.Content = OMNIX.Core.Localization.Strings.T(
                    state.Paused ? "S.Learning.Resume" : "S.Learning.Pause", lang);
            }
            catch (Exception ex)
            {
                Logger.Error("ui", "Learning status load failed", ex);
                LearningStatus.Text = OMNIX.Core.Localization.Strings.T("S.Learning.Failed", Lang);
            }
        }

        private async void UpdateKnowledge(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("update_knowledge");
            try { await OfficeUi.RunAsync(Dispatcher, () => UpdateKnowledgeCore(sender, e)); }
            catch (Exception ex) { Logger.Error("ui", "About UpdateKnowledge failed", ex); }
        }

        private async Task UpdateKnowledgeCore(object sender, RoutedEventArgs e)
        {
            if (!LearningUpdateButton.IsEnabled) return; // queued double-click
            LearningUpdateButton.IsEnabled = false;
            LearningStatus.Text = OMNIX.Core.Localization.Strings.T("S.Learning.Updating", Lang);
            try
            {
                var result = await Task.Run(() =>
                {
                    string version;
                    var status = OMNIX.Core.Agent.Database.LearningService.OpenDefault()
                        .UpdatePack(null, out version);
                    return new { Status = status, Version = version };
                });
                string key = result.Status == OMNIX.Core.Agent.Database.KnowledgeUpdateStatus.Updated
                        ? "S.Learning.Updated"
                    : result.Status == OMNIX.Core.Agent.Database.KnowledgeUpdateStatus.UpToDate
                        ? "S.Learning.UpToDate"
                    : result.Status == OMNIX.Core.Agent.Database.KnowledgeUpdateStatus.Offline
                        ? "S.Learning.Offline" : "S.Learning.Rejected";
                LearningStatus.Text = string.Format(
                    OMNIX.Core.Localization.Strings.T(key, Lang),
                    OMNIX.Core.Localization.BidiText.ForUi(result.Version,
                        OMNIX.Core.Localization.Strings.IsPersian(Lang)));
            }
            catch (Exception ex)
            {
                Logger.Error("ui", "Knowledge update failed", ex);
                LearningStatus.Text = OMNIX.Core.Localization.Strings.T("S.Learning.Failed", Lang);
            }
            finally { LearningUpdateButton.IsEnabled = true; }
        }

        private async void ShareRecipe(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("share_recipe");
            try { await OfficeUi.RunAsync(Dispatcher, () => ShareRecipeCore(sender, e)); }
            catch (Exception ex) { Logger.Error("ui", "About ShareRecipe failed", ex); }
        }

        private async Task ShareRecipeCore(object sender, RoutedEventArgs e)
        {
            if (!LearningShareButton.IsEnabled) return; // queued double-click
            LearningShareButton.IsEnabled = false;
            try
            {
                string url = await Task.Run(() =>
                    OMNIX.Core.Agent.Database.LearningService.OpenDefault().ShareLatestRecipeUrl());
                if (url == null)
                {
                    LearningStatus.Text = OMNIX.Core.Localization.Strings.T("S.Learning.NoRecipe", Lang);
                    return;
                }
                // Opens a prefilled, editable GitHub issue; submitting is the user's click.
                Open(url);
                LearningStatus.Text = OMNIX.Core.Localization.Strings.T("S.Learning.ShareOpened", Lang);
            }
            catch (Exception ex)
            {
                Logger.Error("ui", "Share recipe failed", ex);
                LearningStatus.Text = OMNIX.Core.Localization.Strings.T("S.Learning.Failed", Lang);
            }
            finally { LearningShareButton.IsEnabled = true; }
        }

        private async void ExportRecipes(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("export_recipes");
            try { await OfficeUi.RunAsync(Dispatcher, () => ExportRecipesCore(sender, e)); }
            catch (Exception ex) { Logger.Error("ui", "About ExportRecipes failed", ex); }
        }

        private async Task ExportRecipesCore(object sender, RoutedEventArgs e)
        {
            if (!LearningExportButton.IsEnabled) return; // queued double-click
            LearningExportButton.IsEnabled = false;
            long exportTimer = RuntimeDiagnosticJournal.StartTimer();
            try
            {
                var dialog = new Microsoft.Win32.SaveFileDialog {
                    Filter = Localization.Strings.T("S.Learning.Recipes") + " (*.json)|*.json", DefaultExt = ".json", AddExtension = true,
                    FileName = "omnix-recipes-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json"
                };
                if (dialog.ShowDialog() != true)
                {
                    RuntimeDiagnosticJournal.Export("recipes", "cancelled",
                        RuntimeDiagnosticJournal.ElapsedMs(exportTimer));
                    return;
                }
                if (PathPolicy.ValidateUserPickedExportPath(dialog.FileName, ".json") != null)
                {
                    RuntimeDiagnosticJournal.Export("recipes", "invalid_path",
                        RuntimeDiagnosticJournal.ElapsedMs(exportTimer));
                    LearningStatus.Text = Localization.Strings.T("S.Security.ExportPathInvalid"); return;
                }
                string destination = dialog.FileName;
                int count = await Task.Run(() =>
                {
                    var service = OMNIX.Core.Agent.Database.LearningService.OpenDefault();
                    // Temp + replace, like diagnostics export: a failed
                    // write never leaves a truncated recipes file behind.
                    string temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        int exported;
                        string json = service.ExportRecipesJson(out exported);
                        File.WriteAllText(temp, json,
                            new System.Text.UTF8Encoding(false));
                        if (File.Exists(destination)) File.Replace(temp, destination, null);
                        else File.Move(temp, destination);
                        return exported;
                    }
                    finally { if (File.Exists(temp)) File.Delete(temp); }
                });
                RuntimeDiagnosticJournal.Export("recipes", "saved",
                    RuntimeDiagnosticJournal.ElapsedMs(exportTimer),
                    "count=" + count);
                LearningStatus.Text = count == 0
                    ? OMNIX.Core.Localization.Strings.T("S.Learning.NoRecipe", Lang)
                    : OMNIX.Core.Localization.Strings.T("S.Learning.Exported", Lang);
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticJournal.Export("recipes", "failed",
                    RuntimeDiagnosticJournal.ElapsedMs(exportTimer),
                    "type=" + ex.GetType().Name);
                Logger.Error("ui", "Export recipes failed", ex);
                LearningStatus.Text = OMNIX.Core.Localization.Strings.T("S.Learning.Failed", Lang);
            }
            finally { LearningExportButton.IsEnabled = true; }
        }

        private async void ImportRecipes(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("import_recipes");
            try { await OfficeUi.RunAsync(Dispatcher, () => ImportRecipesCore(sender, e)); }
            catch (Exception ex) { Logger.Error("ui", "About ImportRecipes failed", ex); }
        }

        private async Task ImportRecipesCore(object sender, RoutedEventArgs e)
        {
            if (!LearningImportButton.IsEnabled) return;
            LearningImportButton.IsEnabled = false;
            try
            {
                var dialog = new Microsoft.Win32.OpenFileDialog {
                    Filter = Localization.Strings.T("S.Learning.Recipes") + " (*.json)|*.json",
                    DefaultExt = ".json", CheckFileExists = true
                };
                if (dialog.ShowDialog() != true) return;
                string source = dialog.FileName;
                int changed = await Task.Run(() =>
                {
                    // Bounded stream read: a file that grows between a
                    // length check and ReadAllText must not be read whole.
                    string json = ReadBoundedText(source, 4L * 1024L * 1024L);
                    if (json == null) return -1;
                    return OMNIX.Core.Agent.Database.LearningService.OpenDefault()
                        .ImportRecipesJson(json);
                });
                LearningStatus.Text = changed < 0
                    ? OMNIX.Core.Localization.Strings.T("S.Learning.Failed", Lang)
                    : string.Format(
                        OMNIX.Core.Localization.Strings.T("S.Learning.Imported", Lang),
                        OMNIX.Core.Localization.BidiText.LocalizeDigits(
                            changed.ToString(),
                            OMNIX.Core.Localization.Strings.IsPersian(Lang)));
            }
            catch (Exception ex)
            {
                Logger.Error("ui", "Learning import failed", ex);
                LearningStatus.Text = OMNIX.Core.Localization.Strings.T("S.Learning.Failed", Lang);
            }
            finally { LearningImportButton.IsEnabled = true; }
        }

        private async void ToggleLearningPause(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("toggle_learning_pause");
            try { await OfficeUi.RunAsync(Dispatcher, () => ToggleLearningPauseCore(sender, e)); }
            catch (Exception ex) { Logger.Error("ui", "About ToggleLearningPause failed", ex); }
        }

        private async Task ToggleLearningPauseCore(object sender, RoutedEventArgs e)
        {
            if (!LearningPauseButton.IsEnabled) return;
            LearningPauseButton.IsEnabled = false;
            try
            {
                var result = await Task.Run(() =>
                {
                    var service = OMNIX.Core.Agent.Database.LearningService.OpenDefault();
                    bool next = !service.IsPaused;
                    bool ok = service.SetPaused(next);
                    // Report the state that actually persisted, not the
                    // state that was requested: a failed pause must never
                    // read as "resumed" (or the reverse).
                    return new { Ok = ok, Paused = service.IsPaused };
                });
                LearningPauseButton.Content = OMNIX.Core.Localization.Strings.T(
                    result.Paused ? "S.Learning.Resume" : "S.Learning.Pause", Lang);
                LearningStatus.Text = OMNIX.Core.Localization.Strings.T(
                    !result.Ok ? "S.Learning.Failed"
                    : result.Paused ? "S.Learning.Paused" : "S.Learning.Resumed", Lang);
            }
            catch (Exception ex)
            {
                Logger.Error("ui", "Learning pause toggle failed", ex);
                LearningStatus.Text = OMNIX.Core.Localization.Strings.T("S.Learning.Failed", Lang);
            }
            finally { LearningPauseButton.IsEnabled = true; }
        }

        private async void DeleteLearningMemory(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("delete_learning_memory");
            try { await OfficeUi.RunAsync(Dispatcher, () => DeleteLearningMemoryCore(sender, e)); }
            catch (Exception ex) { Logger.Error("ui", "About DeleteLearningMemory failed", ex); }
        }

        private async Task DeleteLearningMemoryCore(object sender, RoutedEventArgs e)
        {
            if (!LearningDeleteButton.IsEnabled) return;
            // Deleting every saved recipe is irreversible; one click
            // among the other learning buttons must not do it silently.
            if (!Dialogs.OmnixDialogs.ConfirmDestructive(
                    "S.Learning.DeleteMemory", "S.Learning.DeleteMemory")) return;
            LearningDeleteButton.IsEnabled = false;
            try
            {
                bool deleted = await Task.Run(() =>
                    OMNIX.Core.Agent.Database.LearningService.OpenDefault()
                        .DeleteAllRecipes());
                LearningStatus.Text = OMNIX.Core.Localization.Strings.T(
                    deleted ? "S.Learning.Deleted" : "S.Learning.Failed", Lang);
            }
            catch (Exception ex)
            {
                Logger.Error("ui", "Learning delete failed", ex);
                LearningStatus.Text = OMNIX.Core.Localization.Strings.T("S.Learning.Failed", Lang);
            }
            finally { LearningDeleteButton.IsEnabled = true; }
        }

        private static string ReadBoundedText(string path, long maxBytes)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open,
                           FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var ms = new MemoryStream())
                {
                    var buffer = new byte[8192];
                    int read;
                    while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (ms.Length + read > maxBytes) return null;
                        ms.Write(buffer, 0, read);
                    }
                    return System.Text.Encoding.UTF8.GetString(ms.ToArray());
                }
            }
            catch { return null; }
        }

        private static void Open(string url)
        {
            // Host/scheme only: the exact link target is not monitor data.
            string detail = "scheme=unknown";
            try
            {
                var uri = new Uri(url);
                detail = "scheme=" + uri.Scheme +
                    (string.IsNullOrEmpty(uri.Host) ? "" : "; host=" + uri.Host);
            }
            catch { }
            RuntimeDiagnosticJournal.Ui("open_link", detail);
            Util.ProcessLauncher.Open(url);
        }

        // Link cards are real Buttons: Click covers mouse, Space/Enter
        // and UIA Invoke with the same target.
        private void Open_Email(object sender, RoutedEventArgs e) { Open("mailto:Ali.hekmati2026@gmail.com"); }
        private void Open_Telegram(object sender, RoutedEventArgs e) { Open("https://t.me/Ali_silent0"); }
        private void Open_TelegramChannel(object sender, RoutedEventArgs e) { Open("https://t.me/Ali_shortcuts"); }
        private void Open_Facebook(object sender, RoutedEventArgs e) { Open("https://www.facebook.com/AliShortcuts"); }
        private void Open_TikTok(object sender, RoutedEventArgs e) { Open("https://www.tiktok.com/@ali_shortcuts"); }
        private void Open_Instagram(object sender, RoutedEventArgs e) { Open("https://www.instagram.com/ali_shortcuts"); }
        private void Open_YouTube(object sender, RoutedEventArgs e) { Open("https://www.youtube.com/@Ali_Shortcuts"); }
        private void Open_GitHub(object sender, RoutedEventArgs e) { Open("https://github.com/ali-shortcuts"); }
    }
}
