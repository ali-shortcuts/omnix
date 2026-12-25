using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using OMNIX.Core.Logging;
using OMNIX.Core.Updates;

namespace OMNIX.Core.Ui
{
    /// <summary>Check-for-updates at the top of the pane: compact
    /// header button (accent badge naming the new version when one
    /// exists) + banner with one-click verified install. Checking
    /// runs once quietly on load and on demand; installing never
    /// happens without the user's click, and the installer runs
    /// only after its SHA-256 matches SHA256SUMS.txt. Closing the
    /// banner cancels an in-flight download; only one installer
    /// may launch across every pane/host (named mutex).</summary>
    public partial class WorkspaceView
    {
        private UpdateReleaseInfo _availableUpdate;
        private bool _updateBusy;
        private bool _autoUpdateChecked;
        private bool _updateDownloading;
        private bool _updateCancelRequested;
        private bool _updateSetupRunning;
        // Banner state as (key, args) so a fa/en switch re-renders it
        // in the new language instead of leaving code-set text stale
        // (Chat/About/Settings already refresh; the banner did not).
        private string _updateBannerKey;
        private object[] _updateBannerArgs;
        private bool _updateBannerShowNow;
        private int _updateGeneration;
        private System.Threading.CancellationTokenSource _updateCts;
        private System.Threading.Mutex _updateMutex;
        private System.Windows.Threading.DispatcherTimer _updateTimer;
        // Auto-check throttle shared by every pane/host and persisted
        // across restarts: per-panel in-memory state let Excel+Word+
        // PowerPoint (and every Office restart) each auto-check at once.
        private static readonly object UpdateCheckGate = new object();
        private static DateTime _sharedLastUpdateCheckUtc =
            DateTime.MinValue;
        private static bool _sharedLastCheckLoaded;

        private static string UpdateCheckStampPath()
        {
            return Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData),
                "OMNIX", "update-last-check.txt");
        }

        private static DateTime LastUpdateCheckUtc()
        {
            lock (UpdateCheckGate)
            {
                if (!_sharedLastCheckLoaded)
                {
                    _sharedLastCheckLoaded = true;
                    try
                    {
                        long ticks;
                        if (long.TryParse(
                                File.ReadAllText(UpdateCheckStampPath())
                                    .Trim(), out ticks) &&
                            ticks > DateTime.MinValue.Ticks &&
                            ticks <= DateTime.UtcNow.Ticks)
                            _sharedLastUpdateCheckUtc =
                                new DateTime(ticks, DateTimeKind.Utc);
                    }
                    catch { /* no stamp yet: first auto-check may run */ }
                }
                return _sharedLastUpdateCheckUtc;
            }
        }

        private static void StampUpdateCheckUtc(DateTime utc)
        {
            lock (UpdateCheckGate)
            {
                _sharedLastCheckLoaded = true;
                _sharedLastUpdateCheckUtc = utc;
            }
            try
            {
                string path = UpdateCheckStampPath();
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path,
                    utc.Ticks.ToString(
                        System.Globalization.CultureInfo.InvariantCulture));
            }
            catch { /* throttle stamp is best-effort, never blocks */ }
        }

        private static void RecordUpdateUi(string operation,
            string status, string message)
        {
            try
            {
                BugMonitor.RecordStructured("warning", "update",
                    operation, status, message, null, 0, null,
                    null, null, null, true);
            }
            catch { }
        }
        private CancellationTokenSource _updateCts;
        // Banner state so a fa/en switch re-renders it (and the badge)
        // instead of leaving the previous language standing.
        private string _bannerKey;
        private string _bannerVersion;
        private bool _bannerShowNow;

        // Auto-check throttle shared by every pane in this process AND
        // persisted across Office hosts (Excel + Word are separate
        // processes): per-panel in-memory state meant each pane/host
        // hit the GitHub API on its own schedule.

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

        /// <summary>Running version, or null when it cannot be read.
        /// Never guess: a hardcoded fallback made an unknown build
        /// compare as v0.2 and offer (or hide) the wrong update.</summary>
        private static UpdateVersion? CurrentVersion()
        {
            try
            {
                Version v = System.Reflection.Assembly
                    .GetExecutingAssembly().GetName().Version;
                if (v == null || (v.Major == 0 && v.Minor == 0))
                    return null;
                return new UpdateVersion(v.Major, v.Minor);
            }
            catch { return null; }
        }

        private static string FormatVersion(object version, string lang)
        {
            // Version stays Latin two-number form (v0.2) in both
            // languages; in Persian text it is bidi-isolated so the
            // sentence cannot scramble around it.
            string text = version == null ? string.Empty : version.ToString();
            return Localization.BidiText.ForUi(text,
                Localization.Strings.IsPersian(lang));
        }

        private string BannerText(string key, string version, string lang)
        {
            string template = Localization.Strings.T(key, lang);
            // Always format: a null version must not leave a raw
            // {0} standing in the banner.
            return string.Format(template,
                FormatVersion(version ?? string.Empty, lang));
        }

        /// <summary>Wire the ☰ menu item + one quiet auto-check.
        /// Called from the constructor after InitializeComponent.</summary>
        private void InitUpdateUi()
        {
            ChatPage.CheckUpdatesRequested += (sender, args) =>
                CheckForUpdates(manual: true);
            Localization.Strings.LanguageChanged +=
                language => RefreshUpdateLanguage();
            Loaded += (sender, args) =>
            {
                CleanupStaleUpdateDownloads();
                if (_updateTimer == null)
                {
                    // Background auto-check on startup, then every six
                    // hours while the pane lives: lightweight (one
                    // small GitHub API call), offline-safe (silent on
                    // failure), so the Update badge appears by itself.
                    _updateTimer =
                        new System.Windows.Threading.DispatcherTimer
                        {
                            Interval = TimeSpan.FromHours(6)
                        };
                    _updateTimer.Tick += (s2, a2) =>
                        CheckForUpdates(manual: false);
                    _updateTimer.Start();
                }
                if (_autoUpdateChecked) return;
                _autoUpdateChecked = true;
                CheckForUpdates(manual: false);
            };
            Unloaded += (sender, args) =>
            {
                // Unload (host teardown / reparent) mid-download must
                // not leave a transfer that installs unasked later.
                CancelUpdateDownload("pane_unloaded");
                if (_updateTimer != null)
                {
                    _updateTimer.Stop();
                    _updateTimer = null;
                }
                // Keep _autoUpdateChecked: pane hide/show must not
                // re-run the startup auto-check every cycle; the 6h
                // timer + shared 1h throttle govern re-checks.
            };
        }

        private void RefreshUpdateLanguage()
        {
            try
            {
                if (!Dispatcher.CheckAccess())
                {
                    Dispatcher.BeginInvoke(
                        new Action(RefreshUpdateLanguage));
                    return;
                }
                string lang = UpdateLanguage;
                if (_availableUpdate != null)
                    ApplyUpdateBadge(_availableUpdate, lang);
                if (_bannerKey != null &&
                    UpdateBanner.Visibility == Visibility.Visible)
                    ShowUpdateBanner(_bannerKey, _bannerVersion,
                        _bannerShowNow);
            }
            catch { /* language switch must never break the pane */ }
        }

        private void ApplyUpdateBadge(UpdateReleaseInfo release,
            string lang)
        {
            // Short badge ("⬆ v0.3") so a narrow pane keeps
            // Chat|Templates|Settings readable; the full sentence is
            // the accessible name + tooltip for screen readers.
            UpdateButton.Content = "⬆ " + FormatVersion(
                release.Version, lang);
            string label = string.Format(
                Localization.Strings.T("S.Update.Badge", lang),
                FormatVersion(release.Version, lang));
            AutomationProperties.SetName(UpdateButton, label);
            UpdateButton.ToolTip = label;
            UpdateButton.SetResourceReference(
                System.Windows.Controls.Control.BackgroundProperty,
                "B.Accent");
            UpdateButton.SetResourceReference(
                System.Windows.Controls.Control.ForegroundProperty,
                "B.AccentForeground");
        }

        private void OnUpdateButton(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_update_button");
            if (_availableUpdate != null)
            {
                ShowUpdateBanner("S.Update.Available", true,
                    _availableUpdate.Version);
            }
            else
                CheckForUpdates(manual: true);
        }

        private void OnUpdateBannerClose(object sender, RoutedEventArgs e)
        {
            // Closing the banner during a download cancels the install:
            // the installer must not pop up later unasked. The verified
            // release stays offered on the header button for a retry.
            if (_updateDownloading)
            {
                _updateGeneration++;
                // Actually stop the transfer, not just the launch:
                // aborting releases bandwidth, _updateBusy and the
                // cross-pane mutex so a retry can start at once.
                try
                {
                    if (_updateCts != null) _updateCts.Cancel();
                }
                catch { }
                RecordUpdateUi("update_download", "Cancelled",
                    "User closed the update banner during download; " +
                    "installer launch cancelled.");
                RuntimeDiagnosticJournal.Ui(
                    "update_download_cancelled_by_banner_close");
            }
            // Closing the banner cancels the work it reports: a
            // download the user dismissed must not launch an
            // installer minutes later.
            if (_updateCts != null) _updateCts.Cancel();
            _bannerKey = null;
            UpdateBanner.Visibility = Visibility.Collapsed;
        }

        private void ShowUpdateBanner(string key, string version,
            bool showUpdateNow)
        {
            _bannerKey = key;
            _bannerVersion = version;
            _bannerShowNow = showUpdateNow;
            UpdateBannerText.Text = BannerText(key, version,
                UpdateLanguage);
            UpdateNowButton.Visibility = showUpdateNow
            CancelUpdateDownload("banner_close");
            UpdateBanner.Visibility = Visibility.Collapsed;
        }

        /// <summary>
        /// Cancels an in-flight update download (banner close, pane
        /// hide via OnPaneClosing, or Unload). Decision (ui2107):
        /// hiding/closing the pane mid-download cancels the transfer
        /// exactly like banner-close — it must never finish silently
        /// and launch Setup while the user is looking elsewhere.
        /// Nothing is retained: on return the banner says cancelled
        /// and Update now starts a fresh verified download. Idempotent
        /// (hide + Unload + dispose can all fire for one download).
        /// </summary>
        internal void CancelUpdateDownload(string reason)
        {
            if (!_updateDownloading || _updateCancelRequested) return;
            _updateCancelRequested = true;
            _updateGeneration++;
            // Actually stop the transfer, not just the launch:
            // aborting releases bandwidth, _updateBusy and the
            // cross-pane mutex so a retry can start at once.
            try
            {
                if (_updateCts != null) _updateCts.Cancel();
            }
            catch { }
            RecordUpdateUi("update_download", "Cancelled",
                "Update download cancelled (" + reason + "); " +
                "transfer aborted, installer not launched.");
            RuntimeDiagnosticJournal.Ui(
                "update_download_cancelled", "reason=" + reason);
            // Honest state on return: not a frozen "Downloading…".
            // Banner-close collapses this right after; pane-hide
            // leaves it ready to read when the pane reopens.
            ShowUpdateBanner("S.Update.Cancelled",
                _availableUpdate != null);
        }

        private void ShowUpdateBanner(string key, bool showUpdateNow,
            params object[] args)
        {
            _updateBannerKey = key;
            _updateBannerArgs = args;
            _updateBannerShowNow = showUpdateNow;
            RenderUpdateBanner();
        }

        private void RenderUpdateBanner()
        {
            if (_updateBannerKey == null) return;
            string text = Localization.Strings.T(
                _updateBannerKey, UpdateLanguage);
            UpdateBannerText.Text = _updateBannerArgs == null ||
                _updateBannerArgs.Length == 0
                ? text
                : string.Format(text, _updateBannerArgs);
            UpdateNowButton.Visibility = _updateBannerShowNow
                ? Visibility.Visible : Visibility.Collapsed;
            UpdateBanner.Visibility = Visibility.Visible;
        }

        private static bool TryClaimAutoCheckSlot()
        {
            lock (UpdateCheckGate)
            {
                DateTime now = DateTime.UtcNow;
                DateTime last = _sharedLastUpdateCheckUtc;
                try
                {
                    string path = ThrottleFilePath();
                    if (File.Exists(path))
                    {
                        long ticks;
                        if (long.TryParse(File.ReadAllText(path).Trim(),
                                out ticks) &&
                            ticks > DateTime.MinValue.Ticks &&
                            ticks <= now.Ticks)
                        {
                            DateTime persisted = new DateTime(ticks,
                                DateTimeKind.Utc);
                            if (persisted > last) last = persisted;
                        }
                    }
                }
                catch { /* throttle file is best-effort */ }
                if (now - last < TimeSpan.FromHours(1)) return false;
                _sharedLastUpdateCheckUtc = now;
                try
                {
                    string path = ThrottleFilePath();
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(path, now.Ticks.ToString(
                        System.Globalization.CultureInfo.InvariantCulture));
                }
                catch { /* in-memory slot still claimed */ }
                return true;
            }
        }

        private static string ThrottleFilePath()
        {
            return Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData),
                "OMNIX", "update-last-check.txt");
        /// <summary>fa/en switch: badge + visible banner follow.</summary>
        internal void RefreshUpdateLanguage()
        {
            if (_availableUpdate != null)
                UpdateButton.Content = string.Format(
                    Localization.Strings.T(
                        "S.Update.Badge", UpdateLanguage),
                    _availableUpdate.Version);
            if (UpdateBanner.Visibility == Visibility.Visible)
                RenderUpdateBanner();
        }

        private void CheckForUpdates(bool manual)
        {
            if (_updateBusy)
            {
                // Never a dead click: say what is already running.
                if (manual)
                    ShowUpdateBanner(
                        _updateDownloading
                            ? "S.Update.Downloading"
                            : "S.Update.Checking", false,
                        _availableUpdate == null
                            ? string.Empty
                            : _availableUpdate.Version.ToString());
                return;
            }
            UpdateVersion? current = CurrentVersion();
            if (current == null)
            {
                if (manual)
                    ShowUpdateBanner("S.Update.VersionUnknown", null,
                        false);
                RuntimeDiagnosticJournal.Ui("update_check",
                    "outcome=VersionUnknown");
                RecordUpdateUi("update_check", "UnknownVersion",
                    "Running assembly version unreadable; update " +
                    "check skipped instead of guessing v0.2.");
                return;
            }
            if (!manual && !TryClaimAutoCheckSlot())
                return; // shared auto-check throttle (manual always runs)
            if (manual)
                StampUpdateCheckUtc(DateTime.UtcNow);
            _updateBusy = true;
            if (manual)
                ShowUpdateBanner("S.Update.Checking", null, false);
            var cts = new CancellationTokenSource();
            _updateCts = cts;
            UpdateVersion currentValue = current.Value;
            Task.Run(() => UpdateService.CheckForUpdate(currentValue,
                    cts.Token))
                .ContinueWith(task =>
                {
                    _updateBusy = false;
                    if (object.ReferenceEquals(_updateCts, cts))
                        _updateCts = null;
                    if (cts.IsCancellationRequested) return;
                    UpdateCheckResult result = task.IsFaulted
                        ? null : task.Result;
                    if (result != null &&
                        (result.Status == UpdateStatus.UpdateAvailable ||
                         result.Status == UpdateStatus.NoUpdate))
                        StampUpdateCheckUtc(DateTime.UtcNow);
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
                        ShowUpdateBanner("S.Update.Available", true,
                            result.Release.Version);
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
                            ShowUpdateBanner("S.Update.UpToDate",
                                false, current);
                        RuntimeDiagnosticJournal.Ui(
                            "update_check", "outcome=NoUpdate");
                    }
                    else if (manual)
                    {
                        ShowUpdateBanner("S.Update.Failed", false);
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
            AutomationProperties.SetName(UpdateButton,
                Localization.Strings.T("S.Update.Menu", UpdateLanguage));
            UpdateButton.ToolTip = Localization.Strings.T(
                "S.Update.Menu", UpdateLanguage);
            UpdateButton.ClearValue(
                System.Windows.Controls.Control.BackgroundProperty);
            UpdateButton.ClearValue(
                System.Windows.Controls.Control.ForegroundProperty);
        }

        private void OnUpdateNow(object sender, RoutedEventArgs e)
        {
            if (_updateBusy || _updateSetupRunning ||
                _availableUpdate == null) return;
            // Feature-flag kill switch (default ON): when off, the
            // update is still offered/checked, but nothing downloads
            // or installs until the switch is turned back on.
            if (!global::OMNIX.Core.Settings.FeatureFlagGate.IsEnabled(
                    global::OMNIX.Core.Settings.SettingsManager
                        .Instance.Settings,
                    global::OMNIX.Core.Settings.FeatureFlag
                        .AutoUpdateInstall))
            {
                ShowUpdateBanner("S.Flags.Disabled", null,
                    true);
                RuntimeDiagnosticJournal.Ui(
                    "update_install", "outcome=feature_flag_off");
                return;
            }
            // One update download/launch across every pane and Office
            // host process: a second click elsewhere must not start a
            // second installer racing the first.
            try
            {
                _updateMutex = new System.Threading.Mutex(
                    false, "Local\\OMNIX-Update-Installer");
                bool acquired;
                try { acquired = _updateMutex.WaitOne(0); }
                catch (System.Threading.AbandonedMutexException)
                { acquired = true; }
                if (!acquired)
                {
                    _updateMutex.Dispose();
                    _updateMutex = null;
                    RecordUpdateUi("update_download", "AlreadyRunning",
                        "Another OMNIX pane/host is already downloading " +
                        "or starting the update installer.");
                    ShowUpdateBanner("S.Update.Downloading", false,
                        _availableUpdate.Version);
                    return;
                }
            }
            catch
            {
                // Mutex unavailable (exotic session): the per-pane busy
                // flag + installer SetupMutex still guard the launch.
                _updateMutex = null;
            }
            _updateBusy = true;
            _updateDownloading = true;
            _updateCancelRequested = false;
            UpdateReleaseInfo release = _availableUpdate;
            ShowUpdateBanner("S.Update.Downloading", false,
                release.Version);
            RuntimeDiagnosticJournal.Ui(
                "update_download", "version=" + release.Version);
            int generation = _updateGeneration;
            var cts = new System.Threading.CancellationTokenSource();
            _updateCts = cts;
            string lastShownProgress = null;
            Task.Run(() => UpdateService.DownloadAndVerify(release,
                cts.Token, (Action<UpdateDownloadProgress>)(progress =>
                {
                    // Progress on the banner (Ali: progress shown);
                    // marshalled, change-only, and only while this
                    // download is still the live one. No Content-Length
                    // = indeterminate: bytes-so-far (MB, invariant
                    // digits like the percent) instead of a frozen
                    // banner or an invented percent.
                    string text = progress.Percent.HasValue
                        ? string.Format(
                            Localization.Strings.T(
                                "S.Update.DownloadingProgress", UpdateLanguage),
                            release.Version, progress.Percent.Value)
                        : string.Format(
                            Localization.Strings.T(
                                "S.Update.DownloadingBytes", UpdateLanguage),
                            release.Version,
                            (progress.BytesReceived / 1048576.0)
                                .ToString("0.0",
                                    System.Globalization
                                        .CultureInfo.InvariantCulture));
                    if (text == lastShownProgress) return;
                    lastShownProgress = text;
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!_updateDownloading ||
                            generation != _updateGeneration) return;
                        UpdateBannerText.Text = text;
                    }));
                })))
                .ContinueWith(task =>
                {
                    // _updateDownloading stays true through write /
                    // re-hash / launch (ui2207): clearing it first
                    // made CancelUpdateDownload a no-op in exactly
                    // the window before Process.Start.
                    bool setupStarted = false;
                    try
                    {
                    if (generation != _updateGeneration)
                    {
                        // Cancelled mid-download (banner close, pane
                        // hide or Unload): never launch. Release
                        // stays offered for an explicit retry.
                        return;
                    }
                    if (object.ReferenceEquals(_updateCts, cts))
                        _updateCts = null;
                    UpdateDownloadResult result = task.IsFaulted
                        ? null : task.Result;
                    if (cts.IsCancellationRequested ||
                        (result != null &&
                         result.Status == UpdateStatus.Cancelled))
                    {
                        ShowUpdateBanner("S.Update.Cancelled", null,
                            _availableUpdate != null);
                        RuntimeDiagnosticJournal.Ui(
                            "update_download_outcome",
                            "outcome=Cancelled");
                        return;
                    }
                    if (result == null ||
                        result.Status != UpdateStatus.None ||
                        result.InstallerBytes == null)
                    {
                        bool mismatch = result != null &&
                            result.Status ==
                                UpdateStatus.ChecksumMismatch;
                        // Download failure is not a check failure:
                        // name the stage that actually failed.
                        ShowUpdateBanner(
                            mismatch
                                ? "S.Update.ChecksumFailed"
                                : "S.Update.DownloadFailed",
                            null, true);
                        RuntimeDiagnosticJournal.Ui(
                            "update_download_outcome",
                            "outcome=" + (result == null
                                ? "faulted" : result.Status.ToString()));
                        return;
                    }
                    setupStarted = LaunchVerifiedInstaller(release, result, lang, generation);
                    }
                    finally
                    {
                        _updateBusy = false;
                        _updateDownloading = false;
                        if (object.ReferenceEquals(_updateCts, cts))
                            _updateCts = null;
                        cts.Dispose();
                        // Mutex held until Setup exits (WatchSetupExit
                        // releases it on this UI thread, which acquired
                        // it); releasing at Process.Start let another
                        // pane race a second installer (ui2207).
                        if (!setupStarted)
                            ReleaseUpdateMutex();
                    }
                }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private bool LaunchVerifiedInstaller(UpdateReleaseInfo release,
            UpdateDownloadResult result, string lang, int generation)
        {
            // One installer across every pane and Office host: a
            // second click/pane/host must not start a second Setup
            // racing the first over the same install folder.
            // Named semaphore, not Mutex: release happens on the
            // watcher thread after Setup exits, and Mutex release is
            // thread-affine (would throw and wedge the gate).
            var mutex = new Semaphore(1, 1,
                "Local\\OMNIX-Update-Installer-Launch");
            bool acquired = false;
            try
            {
                acquired = mutex.WaitOne(0);
                if (!acquired)
                {
                    ShowUpdateBanner("S.Update.AlreadyInstalling",
                        null, false);
                    RuntimeDiagnosticJournal.Ui(
                        "update_installer_started",
                        "outcome=AlreadyInstalling");
                    mutex.Dispose();
                    return false;
                }
                // DownloadAndVerify already matched the SHA-256; name
                // that stage before launching.
                ShowUpdateBanner("S.Update.Verifying", null, false);
                string safeName =
                    UpdateService.SafeInstallerFileName(release);
                if (safeName == null)
                    throw new InvalidOperationException(
                        "Unsafe installer name.");
                // Unique per-run directory (never the predictable
                // shared path another process could pre-plant), then
                // re-hash the bytes ON DISK and launch only on match.
                string updateRoot = Path.Combine(
                    Path.GetTempPath(), "OMNIX-Update");
                // Drop per-run folders from earlier updates (launch
                // semaphore held; a still-running old installer
                // simply refuses deletion and is kept).
                try
                {
                    if (Directory.Exists(updateRoot))
                        foreach (string stale in
                            Directory.GetDirectories(updateRoot))
                        {
                            try { Directory.Delete(stale, true); }
                            catch { }
                        }
                }
                catch { }
                string dir = Path.Combine(updateRoot,
                    Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                string installer = Path.Combine(dir, safeName);
                File.WriteAllBytes(installer, result.InstallerBytes);
                if (!UpdateService.VerifySha256(
                        File.ReadAllBytes(installer),
                        result.ExpectedSha256))
                {
                    try { Directory.Delete(dir, true); } catch { }
                    ShowUpdateBanner("S.Update.ChecksumFailed", null,
                        true);
                    RuntimeDiagnosticJournal.Ui(
                        "update_download_outcome",
                        "outcome=DiskChecksumMismatch");
                    mutex.Release();
                    mutex.Dispose();
                    return false;
                }
                if (generation != _updateGeneration)
                {
                    // cancelled before launch
                    mutex.Release();
                    mutex.Dispose();
                    return false;
                }
                ShowUpdateBanner("S.Update.Starting", null, false);
                System.Diagnostics.Process process =
                    System.Diagnostics.Process.Start(
                        new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = installer,
                            UseShellExecute = true
                        });
                RuntimeDiagnosticJournal.Ui(
                    "update_installer_started",
                    "version=" + release.Version);
                // Name the downloaded path + close-Office step;
                // Update now stays as retry if Setup is cancelled.
                ShowUpdateBanner("S.Update.StartedWithPath",
                    installer, true);
                _updateSetupRunning = true;
                WatchSetupExit(process, installer, release);
                // Hold the mutex until Setup exits, then remove the
                // downloaded installer tree: %TEMP%\OMNIX-Update must
                // not accumulate a Setup copy per update forever.
                Task.Run(() =>
                {
                    try
                    {
                        if (process != null) process.WaitForExit();
                        else Thread.Sleep(60000);
                    }
                    catch { }
                    finally
                    {
                        // Null process = shell reused a process; the
                        // installer may still be running from dir, so
                        // leave it for the stale sweep.
                        if (process != null)
                        {
                            try { Directory.Delete(dir, true); }
                            catch { /* stale sweep retries next load */ }
                        }
                        try { mutex.Release(); } catch { }
                        mutex.Dispose();
                        if (process != null) process.Dispose();
                    }
                });
            }
            catch (Exception ex)
            {
                Logger.Error("update", "Installer start failed", ex);
                ShowUpdateBanner("S.Update.StartFailed", null, true);
                if (acquired)
                {
                    try { mutex.Release(); } catch { }
                }
                mutex.Dispose();
                return false;
            }
            return true;
        }

        /// <summary>Remove abandoned update downloads older than a
        /// day (installer killed, Office closed mid-update). Best
        /// effort, background, only our own OMNIX-Update tree.</summary>
        private static void CleanupStaleUpdateDownloads()
        {
            Task.Run(() =>
            {
                try
                {
                    string root = Path.Combine(Path.GetTempPath(),
                        "OMNIX-Update");
                    if (!Directory.Exists(root)) return;
                    DateTime cutoff = DateTime.UtcNow.AddDays(-1);
                    foreach (string dir in Directory.GetDirectories(root))
                    {
                        try
                        {
                            if (Directory.GetLastWriteTimeUtc(dir) < cutoff)
                                Directory.Delete(dir, true);
                        }
                        catch { /* in use: leave it */ }
                    }
                }
                catch { }
            });
        }
        private void ReleaseUpdateMutex()
        {
            if (_updateMutex == null) return;
            try { _updateMutex.ReleaseMutex(); }
            catch { }
            _updateMutex.Dispose();
            _updateMutex = null;
        }

        /// <summary>Wait for Setup on a background thread, then (back
        /// on the UI thread) release the cross-pane mutex and re-arm
        /// Update now as the retry if Setup was cancelled/failed. If
        /// Setup succeeded, the installer's downgrade guard refuses
        /// a stale re-run of the same/older payload.</summary>
        private void WatchSetupExit(
            System.Diagnostics.Process setup, string installer,
            UpdateReleaseInfo release)
        {
            Task.Run(() =>
            {
                int exitCode = -1;
                try
                {
                    if (setup != null)
                    {
                        setup.WaitForExit();
                        exitCode = setup.ExitCode;
                    }
                }
                catch { }
                try
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _updateSetupRunning = false;
                        ReleaseUpdateMutex();
                        RuntimeDiagnosticJournal.Ui(
                            "update_installer_exited",
                            "exit=" + exitCode);
                        if (UpdateBanner.Visibility ==
                                Visibility.Visible &&
                            _updateBannerKey ==
                                "S.Update.StartedWithPath")
                            ShowUpdateBanner(
                                "S.Update.StartedWithPath",
                                true, installer);
                    }));
                }
                catch { }
            });
        }

    }
}
