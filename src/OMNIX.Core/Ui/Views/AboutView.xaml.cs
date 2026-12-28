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
        // No hardcoded fallback: an unreadable assembly version must
        // show the bare label, never a stale v0.2 on a later release.
        private string _versionDisplay;
        private bool _shown;
        // One shared gate for every About operation: per-button
        // disabling let Export run concurrently with Import/
        // Delete/Update, so the exported snapshot was
        // nondeterministically pre/post-mutation.
        private bool _aboutBusy;

        private bool TryBeginAboutOperation()
        {
            if (_aboutBusy) return false;
            _aboutBusy = true;
            // A slow learning-status load started earlier must
            // never overwrite this operation's result status.
            _learningStatusGeneration++;
            SetAboutButtonsEnabled(false);
            return true;
        }

        private void EndAboutOperation()
        {
            _aboutBusy = false;
            SetAboutButtonsEnabled(true);
        }

        private void SetAboutButtonsEnabled(bool enabled)
        {
            CheckForUpdatesButton.IsEnabled = enabled;
            DiagnosticsButton.IsEnabled = enabled;
            // Copy/Open write the same DiagnosticsStatus an export
            // is reporting through; ungated, "Copied" replaced the
            // in-progress/result status mid-operation.
            CopyBugPathButton.IsEnabled = enabled;
            OpenBugFolderButton.IsEnabled = enabled;
            LearningUpdateButton.IsEnabled = enabled;
            LearningShareButton.IsEnabled = enabled;
            LearningExportButton.IsEnabled = enabled;
            LearningImportButton.IsEnabled = enabled;
            LearningPauseButton.IsEnabled = enabled;
            LearningDeleteButton.IsEnabled = enabled;
        }

        private void RefreshVersionText()
        {
            VersionText.Text = Localization.Strings.T("S.Misc.Version") +
                (string.IsNullOrEmpty(_versionDisplay)
                    ? "" : " " + _versionDisplay);
        }

        public AboutView()
        {
            InitializeComponent();
            try
            {
                Version v = Assembly.GetExecutingAssembly().GetName().Version;
                if (v != null)
                    _versionDisplay = "v" + v.ToString(2); // two-number display; assembly stays four-part internally
                RefreshVersionText();
            }
            catch (Exception ex)
            {
                // Fallback label stays, but never silently: a wrong
                // version claim needs a particle in the bug file.
                Logger.Error("ui", "About version read failed", ex);
                RuntimeDiagnosticJournal.Ui("about_version_outcome",
                    "outcome=failed;type=" + ex.GetType().Name);
            }
            BugFilePathText.Text = BugMonitor.BugFilePath;
            // Learning status loads on first show (OnShown), not in
            // the constructor: About is a lazy page and reading the
            // recipe store / knowledge pack does not belong on the
            // pane-creation path.
        }

        /// <summary>Templates route only: show exactly one extra
        /// section ("monitor" or "learning") above plain About.
        /// Any other value (including null) is plain About.</summary>
        public void ShowSection(string section)
        {
            MonitorSection.Visibility = section == "monitor" ? Visibility.Visible : Visibility.Collapsed;
            LearningSection.Visibility = section == "learning" ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>Plain About reopen (About tab / menu): always
        /// reset to plain About first, so a Monitor/Learning section
        /// opened via Templates never leaks into the next plain
        /// visit. The Templates route calls ShowSection after this
        /// (WorkspaceView.ShowAboutSection), so it still lands on
        /// its section. First display loads learning status once;
        /// later displays refresh language-bound text.</summary>
        public void OnShown()
        {
            ShowSection(null);
            if (!_shown)
            {
                _shown = true;
                LoadLearningStatus();
                return;
            }
            RefreshLanguage();
        }


        /// <summary>fa/en switch: code-set text (learning status)
        /// follows the new language. XAML
        /// DynamicResource text is swapped by WorkspaceController.</summary>
        public void RefreshLanguage()
        {
            RefreshVersionText();
            BugFilePathText.Text = BugMonitor.BugFilePath;
            // Not shown yet: OnShown loads in the then-current language.
            if (!_shown) return;
            // Transient code-set statuses cannot re-render; clear
            // them instead of leaving the previous language behind.
            DiagnosticsStatus.Text = "";
            LinkStatus.Text = "";
            UpdateStatus.Text = "";
            LoadLearningStatus();
        }

        private async void ExportDiagnostics(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("export_diagnostics");
            try { await OfficeUi.RunAsync(Dispatcher, ExportDiagnosticsCore); }
            catch (Exception ex) { Logger.Error("ui", "Diagnostics export failed", ex); }
        }

        private async Task ExportDiagnosticsCore()
        {
            if (!TryBeginAboutOperation()) return; // queued/concurrent click
            // Disabled before the modal dialog: its nested message pump
            // could otherwise run a queued second click into a 2nd dialog.
            long exportTimer = RuntimeDiagnosticJournal.StartTimer();
            bool fa = Localization.Strings.IsPersian(SettingsManager.Instance.Settings.UiLanguage);
            var dialog = new Microsoft.Win32.SaveFileDialog {
                Filter = Localization.Strings.T("S.BugMonitor.Export", fa ? "fa" : "en") + " (*.json)|*.json", DefaultExt = ".json", AddExtension = true,
                FileName = "OMNIX-bug-report-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + ".json"
            };
            bool? picked;
            try { picked = dialog.ShowDialog(); }
            catch { EndAboutOperation(); throw; }
            if (picked != true)
            {
                RuntimeDiagnosticJournal.Export("diagnostics", "cancelled",
                    RuntimeDiagnosticJournal.ElapsedMs(exportTimer));
                EndAboutOperation(); return;
            }
            if (PathPolicy.ValidateUserPickedExportPath(dialog.FileName, ".json") != null)
            {
                RuntimeDiagnosticJournal.Export("diagnostics", "invalid_path",
                    RuntimeDiagnosticJournal.ElapsedMs(exportTimer));
                DiagnosticsStatus.Text = Localization.Strings.T("S.Security.ExportPathInvalid"); EndAboutOperation(); return;
            }
            DiagnosticsStatus.Text = Localization.Strings.T("S.About.PreparingReport", fa ? "fa" : "en");
            bool enrichmentFailed = false;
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
                        // Refresh the WHOLE report after self-check/
                        // audit so top-level completeness/counters
                        // agree with the monitor document (replacing
                        // only ["monitor"] left stale pending/
                        // incomplete fields over a stamped doc),
                        // then re-attach the enrichment sections.
                        // The whole refresh also syncs every session
                        // counter the monitor lane enumerated
                        // (droppedEvents, droppedByReason,
                        // droppedByReasonSession, dedupedEvents,
                        // pendingPersistBatches,
                        // pendingAuditSnapshots,
                        // droppedPendingBatches,
                        // droppedPendingEvents, droppedDeferredInfo,
                        // droppedBreadcrumbs, dedupedEventsSession,
                        // suppressedUiRepeats,
                        // supersededAuditSnapshots,
                        // droppedAuditSnapshots,
                        // dropCounterSidecar) from the same fresh
                        // snapshot, never a stale first snapshot.
                        var enriched = new System.Collections.Generic
                            .Dictionary<string, Newtonsoft.Json.Linq.JToken>();
                        foreach (string key in new[]
                            { "environment", "selfCheck",
                              "proactiveAudit", "runtimeDiagnostics" })
                            if (report[key] != null)
                                enriched[key] = report[key];
                        report = BugMonitor.BuildSendableReport();
                        foreach (var pair in enriched)
                            report[pair.Key] = pair.Value;
                    }
                    catch (Exception ex)
                    {
                        enrichmentFailed = true;
                        Logger.Error("diagnostics", "Bug report enrichment failed", ex);
                    }
                    string temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try {
                        File.WriteAllText(temp,
                            LogRedactor.ProtectExportTextForStorage(
                                report.ToString(Formatting.Indented)),
                            new System.Text.UTF8Encoding(false));
                        if (File.Exists(destination)) File.Replace(temp, destination, null);
                        else File.Move(temp, destination);
                    } finally { if (File.Exists(temp)) File.Delete(temp); }
                    var runtime = report["runtimeDiagnostics"] as Newtonsoft.Json.Linq.JObject;
                    var traces = runtime == null ? null : runtime["requests"] as Newtonsoft.Json.Linq.JArray;
                    return traces == null ? 0 : traces.Count;
                });
                // A report missing its environment/self-check/audit
                // sections is "saved_partial", never plain "saved".
                RuntimeDiagnosticJournal.Export("diagnostics",
                    enrichmentFailed ? "saved_partial" : "saved",
                    RuntimeDiagnosticJournal.ElapsedMs(exportTimer),
                    "requests=" + requests +
                    ";enrichmentFailed=" + enrichmentFailed);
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
            finally { EndAboutOperation(); }
        }

        private void CopyBugFilePath(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("copy_bug_file_path");
            try
            {
                Clipboard.SetText(BugMonitor.BugFilePath);
                DiagnosticsStatus.Text = Localization.Strings.T("S.BugMonitor.Copied");
                RuntimeDiagnosticJournal.Ui("copy_bug_file_path_outcome",
                    "outcome=copied");
            }
            catch (Exception ex)
            {
                DiagnosticsStatus.Text = Localization.Strings.T(
                    "S.About.ActionFailed", Lang);
                Logger.Error("ui", "Copy bug file path failed", ex);
                DiagnosticsStatus.Text =
                    Localization.Strings.T("S.Chat.CopyFailed");
                RuntimeDiagnosticJournal.Ui("copy_bug_file_path_outcome",
                    "outcome=failed;type=" + ex.GetType().Name);
            }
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
                RuntimeDiagnosticJournal.Ui("open_bug_file_folder_outcome",
                    "outcome=opened");
            }
            catch (Exception ex)
            {
                DiagnosticsStatus.Text = Localization.Strings.T(
                    "S.About.ActionFailed", Lang);
                Logger.Error("ui", "Open bug file folder failed", ex);
                DiagnosticsStatus.Text =
                    Localization.Strings.T("S.About.LinkFailed", Lang);
                RuntimeDiagnosticJournal.Ui("open_bug_file_folder_outcome",
                    "outcome=failed;type=" + ex.GetType().Name);
            }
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

        private int _learningStatusGeneration;
        private async Task LoadLearningStatusCore()
        {
            // A load started DURING an operation (language switch,
            // leave/return) got a newer generation and overwrote
            // the operation's status/result with the recipe line.
            if (_aboutBusy) return;
            // Generation guard: a slow fa load finishing after the
            // en load reverted status/pause label to Persian.
            int generation = ++_learningStatusGeneration;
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
                if (generation != _learningStatusGeneration) return;
                LearningStatus.Text = state.Text;
                LearningPauseButton.Content = OMNIX.Core.Localization.Strings.T(
                    state.Paused ? "S.Learning.Resume" : "S.Learning.Pause", lang);
            }
            catch (Exception ex)
            {
                Logger.Error("ui", "Learning status load failed", ex);
                if (generation == _learningStatusGeneration)
                    LearningStatus.Text = OMNIX.Core.Localization.Strings.T("S.Learning.Failed", Lang);
            }
        }

        // Check for a newer OMNIX release: one fixed GitHub
        // API URL, no credentials, nothing downloaded or
        // installed -- an available update only opens the
        // releases page for the user to decide.
        private async void CheckForUpdates(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("check_for_updates");
            try { await OfficeUi.RunAsync(Dispatcher, () => CheckForUpdatesCore(sender, e)); }
            catch (Exception ex) { Logger.Error("ui", "About CheckForUpdates failed", ex); }
        }

        private async Task CheckForUpdatesCore(object sender, RoutedEventArgs e)
        {
            if (!TryBeginAboutOperation()) return;
            long timer = RuntimeDiagnosticJournal.StartTimer();
            string lang = Lang;
            UpdateStatus.Text = OMNIX.Core.Localization.Strings.T(
                "S.Update.Checking", lang);
            try
            {
                string current = _versionDisplay.TrimStart('v', 'V');
                var result = await Task.Run(() =>
                {
                    string json = OMNIX.Core.Agent.Database
                        .LearningService.FetchHttps(
                            UpdateCheck.LatestReleaseApiUrl);
                    return UpdateCheck.ParseRelease(json, current);
                });
                bool fa = OMNIX.Core.Localization.Strings
                    .IsPersian(lang);
                if (result.Status ==
                    UpdateCheckStatus.UpdateAvailable)
                {
                    UpdateStatus.Text = string.Format(
                        OMNIX.Core.Localization.Strings.T(
                            "S.Update.Available", lang),
                        OMNIX.Core.Localization.BidiText.ForUi(
                            "v" + result.LatestVersion, fa));
                    Open(result.ReleaseUrl);
                }
                else if (result.Status ==
                    UpdateCheckStatus.UpToDate)
                    UpdateStatus.Text = string.Format(
                        OMNIX.Core.Localization.Strings.T(
                            "S.Update.UpToDate", lang),
                        OMNIX.Core.Localization.BidiText.ForUi(
                            _versionDisplay, fa));
                else
                    UpdateStatus.Text = OMNIX.Core.Localization
                        .Strings.T("S.Update.Failed", lang);
                RuntimeDiagnosticJournal.Event("update_check",
                    null, result.Status.ToString(),
                    RuntimeDiagnosticJournal.ElapsedMs(timer),
                    null, null);
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticJournal.Event("update_check",
                    null, "failed",
                    RuntimeDiagnosticJournal.ElapsedMs(timer),
                    null, "type=" + ex.GetType().Name);
                Logger.Error("ui", "Update check failed", ex);
                UpdateStatus.Text = OMNIX.Core.Localization
                    .Strings.T("S.Update.Failed", lang);
            }
            finally { EndAboutOperation(); }
        }

        private async void UpdateKnowledge(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("update_knowledge");
            try { await OfficeUi.RunAsync(Dispatcher, () => UpdateKnowledgeCore(sender, e)); }
            catch (Exception ex) { Logger.Error("ui", "About UpdateKnowledge failed", ex); }
        }

        private async Task UpdateKnowledgeCore(object sender, RoutedEventArgs e)
        {
            if (!TryBeginAboutOperation()) return; // queued/concurrent click
            long timer = RuntimeDiagnosticJournal.StartTimer();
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
                RuntimeDiagnosticJournal.Event("knowledge_update", null,
                    result.Status.ToString(),
                    RuntimeDiagnosticJournal.ElapsedMs(timer), null, null);
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticJournal.Event("knowledge_update", null,
                    "failed", RuntimeDiagnosticJournal.ElapsedMs(timer),
                    null, "type=" + ex.GetType().Name);
                Logger.Error("ui", "Knowledge update failed", ex);
                LearningStatus.Text = OMNIX.Core.Localization.Strings.T("S.Learning.Failed", Lang);
            }
            finally { EndAboutOperation(); }
        }

        private async void ShareRecipe(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("share_recipe");
            try { await OfficeUi.RunAsync(Dispatcher, () => ShareRecipeCore(sender, e)); }
            catch (Exception ex) { Logger.Error("ui", "About ShareRecipe failed", ex); }
        }

        private async Task ShareRecipeCore(object sender, RoutedEventArgs e)
        {
            if (!TryBeginAboutOperation()) return; // queued/concurrent click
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
            finally { EndAboutOperation(); }
        }

        private async void ExportRecipes(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("export_recipes");
            try { await OfficeUi.RunAsync(Dispatcher, () => ExportRecipesCore(sender, e)); }
            catch (Exception ex) { Logger.Error("ui", "About ExportRecipes failed", ex); }
        }

        private async Task ExportRecipesCore(object sender, RoutedEventArgs e)
        {
            if (!TryBeginAboutOperation()) return; // queued/concurrent click
            long exportTimer = RuntimeDiagnosticJournal.StartTimer();
            try
            {
                var dialog = new Microsoft.Win32.SaveFileDialog {
                    Filter = Localization.Strings.T("S.Learning.Recipes") + " (*.json)|*.json", DefaultExt = ".json", AddExtension = true,
                    FileName = "omnix-recipes-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + ".json"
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
            finally { EndAboutOperation(); }
        }

        private async void ImportRecipes(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("import_recipes");
            try { await OfficeUi.RunAsync(Dispatcher, () => ImportRecipesCore(sender, e)); }
            catch (Exception ex) { Logger.Error("ui", "About ImportRecipes failed", ex); }
        }

        private async Task ImportRecipesCore(object sender, RoutedEventArgs e)
        {
            if (!TryBeginAboutOperation()) return;
            long timer = RuntimeDiagnosticJournal.StartTimer();
            try
            {
                var dialog = new Microsoft.Win32.OpenFileDialog {
                    Filter = Localization.Strings.T("S.Learning.Recipes") + " (*.json)|*.json",
                    DefaultExt = ".json", CheckFileExists = true
                };
                if (dialog.ShowDialog() != true)
                {
                    RuntimeDiagnosticJournal.Event("recipes_import", null,
                        "cancelled",
                        RuntimeDiagnosticJournal.ElapsedMs(timer), null, null);
                    return;
                }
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
                RuntimeDiagnosticJournal.Event("recipes_import", null,
                    changed < 0 ? "failed" : "imported",
                    RuntimeDiagnosticJournal.ElapsedMs(timer), null,
                    "changed=" + changed);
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
                RuntimeDiagnosticJournal.Event("recipes_import", null,
                    "failed", RuntimeDiagnosticJournal.ElapsedMs(timer),
                    null, "type=" + ex.GetType().Name);
                Logger.Error("ui", "Learning import failed", ex);
                LearningStatus.Text = OMNIX.Core.Localization.Strings.T("S.Learning.Failed", Lang);
            }
            finally { EndAboutOperation(); }
        }

        private async void ToggleLearningPause(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("toggle_learning_pause");
            try { await OfficeUi.RunAsync(Dispatcher, () => ToggleLearningPauseCore(sender, e)); }
            catch (Exception ex) { Logger.Error("ui", "About ToggleLearningPause failed", ex); }
        }

        private async Task ToggleLearningPauseCore(object sender, RoutedEventArgs e)
        {
            if (!TryBeginAboutOperation()) return;
            long timer = RuntimeDiagnosticJournal.StartTimer();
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
                RuntimeDiagnosticJournal.Event("learning_pause", null,
                    !result.Ok ? "failed"
                        : result.Paused ? "paused" : "resumed",
                    RuntimeDiagnosticJournal.ElapsedMs(timer), null, null);
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticJournal.Event("learning_pause", null,
                    "failed", RuntimeDiagnosticJournal.ElapsedMs(timer),
                    null, "type=" + ex.GetType().Name);
                Logger.Error("ui", "Learning pause toggle failed", ex);
                LearningStatus.Text = OMNIX.Core.Localization.Strings.T("S.Learning.Failed", Lang);
            }
            finally { EndAboutOperation(); }
        }

        private async void DeleteLearningMemory(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("delete_learning_memory");
            try { await OfficeUi.RunAsync(Dispatcher, () => DeleteLearningMemoryCore(sender, e)); }
            catch (Exception ex) { Logger.Error("ui", "About DeleteLearningMemory failed", ex); }
        }

        private async Task DeleteLearningMemoryCore(object sender, RoutedEventArgs e)
        {
            if (_aboutBusy) return;
            // Deleting every saved recipe is irreversible; one click
            // among the other learning buttons must not do it silently.
            if (!Dialogs.OmnixDialogs.ConfirmDestructive(
                    "S.Learning.DeleteMemory", "S.Learning.DeleteMemory")) return;
            if (!TryBeginAboutOperation()) return;
            long timer = RuntimeDiagnosticJournal.StartTimer();
            try
            {
                bool deleted = await Task.Run(() =>
                    OMNIX.Core.Agent.Database.LearningService.OpenDefault()
                        .DeleteAllRecipes());
                LearningStatus.Text = OMNIX.Core.Localization.Strings.T(
                    deleted ? "S.Learning.Deleted" : "S.Learning.Failed", Lang);
                RuntimeDiagnosticJournal.Event("learning_delete", null,
                    deleted ? "deleted" : "failed",
                    RuntimeDiagnosticJournal.ElapsedMs(timer), null, null);
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticJournal.Event("learning_delete", null,
                    "failed", RuntimeDiagnosticJournal.ElapsedMs(timer),
                    null, "type=" + ex.GetType().Name);
                Logger.Error("ui", "Learning delete failed", ex);
                LearningStatus.Text = OMNIX.Core.Localization.Strings.T("S.Learning.Failed", Lang);
            }
            finally { EndAboutOperation(); }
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
                    return OMNIX.Core.Util.TextFileDecoder.Decode(ms.ToArray());
                }
            }
            catch { return null; }
        }

        private void Open(string url)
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
            // Visible failure: no mail client/browser handler used
            // to look exactly like a successful click. (ui0437
            // LinkStatus/LinkFailed union with HEAD TryOpen bool.)
            LinkStatus.Text = Util.ProcessLauncher.TryOpen(url)
                ? ""
                : Localization.Strings.T("S.About.LinkFailed", Lang);
            // LinkStatus sits below all link cards: a failure
            // written off-screen looked like nothing happened.
            if (LinkStatus.Text.Length > 0) LinkStatus.BringIntoView();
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
