using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using OMNIX.Core.Logging;
using OMNIX.Core.Updates;

namespace OMNIX.Core.Ui
{
    /// <summary>Check-for-updates at the top of the pane: compact
    /// header button (accent badge naming the new version when one
    /// exists) + banner with one-click verified install. Checking
    /// runs once quietly on load and on demand; installing never
    /// happens without the user's click, and the installer runs
    /// only after its SHA-256 matches SHA256SUMS.txt.</summary>
    public partial class WorkspaceView
    {
        private UpdateReleaseInfo _availableUpdate;
        private bool _updateBusy;
        private bool _autoUpdateChecked;
        private bool _updateDownloading;
        private DateTime _lastUpdateCheckUtc = DateTime.MinValue;
        private System.Windows.Threading.DispatcherTimer _updateTimer;

        private string UpdateLanguage
        {
            get
            {
                try
                {
                    return global::OMNIX.Core.Settings.SettingsManager.Instance
                        .Settings.UiLanguage;
                }
                catch { return "en"; }
            }
        }

        private static UpdateVersion CurrentVersion()
        {
            try
            {
                Version v = System.Reflection.Assembly
                    .GetExecutingAssembly().GetName().Version;
                return new UpdateVersion(v.Major, v.Minor);
            }
            catch { return new UpdateVersion(0, 2); }
        }

        /// <summary>Wire the ☰ menu item + one quiet auto-check.
        /// Called from the constructor after InitializeComponent.</summary>
        private void InitUpdateUi()
        {
            ChatPage.CheckUpdatesRequested += (sender, args) =>
                CheckForUpdates(manual: true);
            Loaded += (sender, args) =>
            {
                if (_autoUpdateChecked) return;
                _autoUpdateChecked = true;
                // Background auto-check on startup, then every six
                // hours while the pane lives: lightweight (one small
                // GitHub API call), offline-safe (silent on failure),
                // so the Update badge appears by itself at the top
                // even if Check for updates is never clicked.
                CheckForUpdates(manual: false);
                _updateTimer =
                    new System.Windows.Threading.DispatcherTimer
                    {
                        Interval = TimeSpan.FromHours(6)
                    };
                _updateTimer.Tick += (s2, a2) =>
                    CheckForUpdates(manual: false);
                _updateTimer.Start();
            };
            Unloaded += (sender, args) =>
            {
                if (_updateTimer != null)
                {
                    _updateTimer.Stop();
                    _updateTimer = null;
                }
                // Keep _autoUpdateChecked/_lastUpdateCheckUtc: pane
                // hide/show (Unload/Load) must not hammer the GitHub
                // API with a fresh auto-check every cycle; the 6h
                // timer + 1h throttle in CheckForUpdates govern it.
                _autoUpdateChecked = false;
            };
        }

        private void OnUpdateButton(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_update_button");
            if (_availableUpdate != null)
            {
                ShowUpdateBanner(
                    string.Format(
                        Localization.Strings.T(
                            "S.Update.Available", UpdateLanguage),
                        _availableUpdate.Version),
                    showUpdateNow: true);
            }
            else
            {
                CheckForUpdates(manual: true);
            }
        }

        private void OnUpdateBannerClose(object sender, RoutedEventArgs e)
        {
            UpdateBanner.Visibility = Visibility.Collapsed;
        }

        private void ShowUpdateBanner(string text, bool showUpdateNow)
        {
            UpdateBannerText.Text = text;
            UpdateNowButton.Visibility = showUpdateNow
                ? Visibility.Visible : Visibility.Collapsed;
            UpdateBanner.Visibility = Visibility.Visible;
        }

        private void CheckForUpdates(bool manual)
        {
            if (_updateBusy)
            {
                // Never a dead click: say what is already running.
                if (manual)
                    ShowUpdateBanner(
                        Localization.Strings.T(
                            _updateDownloading
                                ? "S.Update.Downloading"
                                : "S.Update.Checking", UpdateLanguage)
                            .Replace("{0}",
                                _availableUpdate == null
                                    ? string.Empty
                                    : _availableUpdate.Version.ToString()),
                        showUpdateNow: false);
                return;
            }
            if (!manual &&
                DateTime.UtcNow - _lastUpdateCheckUtc <
                    TimeSpan.FromHours(1))
                return; // auto-check throttle (manual always runs)
            _lastUpdateCheckUtc = DateTime.UtcNow;
            _updateBusy = true;
            if (manual)
                ShowUpdateBanner(
                    Localization.Strings.T(
                        "S.Update.Checking", UpdateLanguage),
                    showUpdateNow: false);
            UpdateVersion current = CurrentVersion();
            Task.Run(() => UpdateService.CheckForUpdate(current))
                .ContinueWith(task =>
                {
                    _updateBusy = false;
                    UpdateCheckResult result = task.IsFaulted
                        ? null : task.Result;
                    if (result != null &&
                        result.Status == UpdateStatus.UpdateAvailable &&
                        result.Release != null)
                    {
                        _availableUpdate = result.Release;
                        UpdateButton.Content = string.Format(
                            Localization.Strings.T(
                                "S.Update.Badge", UpdateLanguage),
                            result.Release.Version);
                        UpdateButton.SetResourceReference(
                            System.Windows.Controls.Control
                                .BackgroundProperty, "B.Accent");
                        UpdateButton.SetResourceReference(
                            System.Windows.Controls.Control
                                .ForegroundProperty, "B.AccentForeground");
                        ShowUpdateBanner(
                            string.Format(
                                Localization.Strings.T(
                                    "S.Update.Available", UpdateLanguage),
                                result.Release.Version),
                            showUpdateNow: true);
                        RuntimeDiagnosticJournal.Ui(
                            "update_available",
                            "version=" + result.Release.Version);
                    }
                    else if (result != null &&
                             result.Status == UpdateStatus.NoUpdate)
                    {
                        // Release withdrawn / already updated: a stale
                        // badge must not keep offering the old update.
                        ClearUpdateBadge();
                        if (manual)
                            ShowUpdateBanner(
                                string.Format(
                                    Localization.Strings.T(
                                        "S.Update.UpToDate",
                                        UpdateLanguage), current),
                                showUpdateNow: false);
                        RuntimeDiagnosticJournal.Ui(
                            "update_check", "outcome=NoUpdate");
                    }
                    else if (manual)
                    {
                        bool upToDate = false;
                        ShowUpdateBanner(
                            upToDate
                                ? string.Format(
                                    Localization.Strings.T(
                                        "S.Update.UpToDate", UpdateLanguage),
                                    current)
                                : Localization.Strings.T(
                                    "S.Update.Failed", UpdateLanguage),
                            showUpdateNow: false);
                        RuntimeDiagnosticJournal.Ui(
                            "update_check",
                            "outcome=" + (result == null
                                ? "faulted" : result.Status.ToString()));
                    }
                    // Auto-check failure/no-update stays silent: the
                    // header button remains for a manual check.
                }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private void ClearUpdateBadge()
        {
            _availableUpdate = null;
            UpdateButton.Content = "⬆";
            UpdateButton.ClearValue(
                System.Windows.Controls.Control.BackgroundProperty);
            UpdateButton.ClearValue(
                System.Windows.Controls.Control.ForegroundProperty);
        }

        private void OnUpdateNow(object sender, RoutedEventArgs e)
        {
            if (_updateBusy || _availableUpdate == null) return;
            _updateBusy = true;
            _updateDownloading = true;
            UpdateReleaseInfo release = _availableUpdate;
            string lang = UpdateLanguage;
            ShowUpdateBanner(
                string.Format(
                    Localization.Strings.T(
                        "S.Update.Downloading", lang),
                    release.Version),
                showUpdateNow: false);
            RuntimeDiagnosticJournal.Ui(
                "update_download", "version=" + release.Version);
            Task.Run(() => UpdateService.DownloadAndVerify(release))
                .ContinueWith(task =>
                {
                    _updateBusy = false;
                    _updateDownloading = false;
                    UpdateDownloadResult result = task.IsFaulted
                        ? null : task.Result;
                    if (result == null ||
                        result.Status != UpdateStatus.None ||
                        result.InstallerBytes == null)
                    {
                        bool mismatch = result != null &&
                            result.Status ==
                                UpdateStatus.ChecksumMismatch;
                        ShowUpdateBanner(
                            Localization.Strings.T(
                                mismatch
                                    ? "S.Update.ChecksumFailed"
                                    : "S.Update.Failed", lang),
                            showUpdateNow: true);
                        RuntimeDiagnosticJournal.Ui(
                            "update_download_outcome",
                            "outcome=" + (result == null
                                ? "faulted" : result.Status.ToString()));
                        return;
                    }
                    try
                    {
                        // DownloadAndVerify already matched the
                        // SHA-256; name that stage before launching.
                        ShowUpdateBanner(
                            Localization.Strings.T(
                                "S.Update.Verifying", lang),
                            showUpdateNow: false);
                        string safeName =
                            UpdateService.SafeInstallerFileName(release);
                        if (safeName == null)
                            throw new InvalidOperationException(
                                "Unsafe installer name.");
                        // Unique per-run directory (never the
                        // predictable shared path another process
                        // could pre-plant/replace), then re-hash the
                        // bytes ON DISK and launch only on a match.
                        string dir = Path.Combine(
                            Path.GetTempPath(), "OMNIX-Update",
                            Guid.NewGuid().ToString("N"));
                        Directory.CreateDirectory(dir);
                        string installer = Path.Combine(dir, safeName);
                        File.WriteAllBytes(
                            installer, result.InstallerBytes);
                        if (!UpdateService.VerifySha256(
                                File.ReadAllBytes(installer),
                                result.ExpectedSha256))
                        {
                            try { File.Delete(installer); } catch { }
                            ShowUpdateBanner(
                                Localization.Strings.T(
                                    "S.Update.ChecksumFailed", lang),
                                showUpdateNow: true);
                            RuntimeDiagnosticJournal.Ui(
                                "update_download_outcome",
                                "outcome=DiskChecksumMismatch");
                            return;
                        }
                        ShowUpdateBanner(
                            Localization.Strings.T(
                                "S.Update.Starting", lang),
                            showUpdateNow: false);
                        System.Diagnostics.Process.Start(
                            new System.Diagnostics.ProcessStartInfo
                            {
                                FileName = installer,
                                UseShellExecute = true
                            });
                        RuntimeDiagnosticJournal.Ui(
                            "update_installer_started",
                            "version=" + release.Version);
                    }
                    catch (Exception ex)
                    {
                        Logger.Error(
                            "update", "Installer start failed", ex);
                        ShowUpdateBanner(
                            Localization.Strings.T(
                                "S.Update.Failed", lang),
                            showUpdateNow: true);
                    }
                }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }
}
