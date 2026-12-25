using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using OMNIX.Core.AiGateway;
using OMNIX.Core.Errors;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Theming;
using OMNIX.Core.Ui.Dialogs;

namespace OMNIX.Core.Ui
{
    /// <summary>
    /// Settings page: provider dropdown, DPAPI-protected API key, Models
    /// selector with Detect models + one Test model(s) action (connection,
    /// selected and every detected model; same flow for presets and the
    /// Custom provider), Get API Key, local AI probing, Privacy Mode,
    /// appearance and history limits.
    /// </summary>
    public partial class SettingsView : UserControl
    {
        private WorkspaceController _controller;
        private bool _loading;
        private bool _syncingModel;
        private bool _apiKeyVisible;
        private bool _syncingApiKey;
        // True only when the user actually edited the key box since
        // it was loaded/persisted. Dirty cannot be derived after a
        // remote reload: the displayed (old stored) key then differs
        // from the NEW stored key, so a comparison resurrects a key
        // the other host rotated/deleted.
        private bool _apiKeyDirty;
        // net1107 name for the same edit-time fact; kept in lockstep
        // with _apiKeyDirty so external-refresh dirty checks read
        // the touched flag, never a post-reload comparison.
        private bool _apiKeyTouched;
        private bool _apiKeySawNonEmptyEdit;
        private string _displayedProviderId;
        // Key value last loaded into the box from storage. Dirty checks
        // compare against THIS, never against current storage: callers
        // reload settings before RefreshFromExternalChange, so comparing
        // against storage made an untouched box look dirty after another
        // host rotated/deleted the key and resurrected the old key.
        private string _loadedApiKey = "";
        private bool _loadedOnce;
        private double _loadedStepDelaySliderValue = -1;
        private System.ComponentModel.DependencyPropertyDescriptor
            _testResultDescriptor;
        private EventHandler _testResultVisibilityHandler;
        private bool _testResultWatching;
        private CancellationTokenSource _providerOperation;
        private System.Windows.Threading.DispatcherTimer
            _renderModelListTimer;
        private readonly List<string> _discoveredModels = new List<string>();
        private readonly Dictionary<string, ModelVerificationResult> _modelVerification =
            new Dictionary<string, ModelVerificationResult>(StringComparer.Ordinal);
        // Last test summary counts, so a fa/en switch re-renders the
        // "x/y Working" line instead of leaving it in the old language.
        private int? _lastTestWorking;
        private int _lastTestDetected;
        private int _lastTestTotal;
        private int _lastTestTextOnly;
        private int _lastTestNotTested;
        private int _lastTestNotProbed;
        private int _lastTestCached;
        // Rendered model rows cap; grows only on explicit
        // Show-more, resets when the displayed provider changes
        // so a grown cap never makes another provider's list
        // render thousands of rows unasked.
        private int _modelRenderCap = 500;
        private string _modelRenderCapProvider;

        // Only Get API Key pages open from Settings; every host below is
        // an official key/console page for a preset provider.
        private static readonly string[] AllowedOfficialHosts =
        {
            "cloud.siliconflow.com",
            "dash.cloudflare.com",
            "aistudio.google.com",
            "console.groq.com",
            "openrouter.ai",
            "console.mistral.ai",
            "huggingface.co",
            "cloud.cerebras.ai",
            "cloud.sambanova.ai",
            "build.nvidia.com",
            "kilo.ai",
            "z.ai",
            "dashboard.cohere.com",
            "modelstudio.console.alibabacloud.com"
        };

        public SettingsView()
        {
            InitializeComponent();
            // DependencyPropertyDescriptor.AddValueChanged roots the
            // handler (and this view) for the process lifetime if
            // never removed: watch on Loaded, unwatch on Unloaded.
            _testResultDescriptor = System.ComponentModel
                .DependencyPropertyDescriptor.FromProperty(
                    TextBlock.TextProperty, typeof(TextBlock));
            _testResultVisibilityHandler = (sender, args) =>
                TestResultText.Visibility =
                    string.IsNullOrWhiteSpace(TestResultText.Text)
                        ? Visibility.Collapsed : Visibility.Visible;
            WatchTestResult();
            TestResultText.Visibility = Visibility.Collapsed;
            Loaded += (sender, args) => WatchTestResult();
            Unloaded += (sender, args) =>
            {
                UnwatchTestResult();
                CancelProviderOperation();
                // Eye-revealed key must not sit in the plain box
                // while Settings is hidden (visual tree/automation
                // still expose it, and a later show flashed it
                // before reload). Sync back to the masked box —
                // the typed edit and dirty flag survive — then
                // clear and collapse the plain box.
                if (_apiKeyVisible)
                {
                    _syncingApiKey = true;
                    try
                    {
                        ApiKeyBox.Password = ApiKeyPlainBox.Text;
                        ApiKeyPlainBox.Text = "";
                        ApiKeyPlainBox.Visibility = Visibility.Collapsed;
                        ApiKeyBox.Visibility = Visibility.Visible;
                        ApiKeyEyeButton.IsChecked = false;
                        _apiKeyVisible = false;
                        UpdateApiKeyEyeLabel();
                    }
                    finally { _syncingApiKey = false; }
                }
                MaskApiKey();
            };
            // Leaving the Settings tab (or hiding the pane) must not
            // leave a revealed key in plain text for the next viewer
            // of the screen / a screenshot (ui2207): re-mask on hide.
            IsVisibleChanged += (sender, args) =>
            {
                if (!IsVisible) MaskApiKey();
            };
            ApiKeyBox.PasswordChanged += (sender, args) =>
            {
                if (!_syncingApiKey)
                {
                    if (!_loading)
                    {
                        _apiKeyDirty = true;
                        _apiKeyTouched = true;
                        if ((ApiKeyBox.Password ?? "").Trim().Length > 0)
                            _apiKeySawNonEmptyEdit = true;
                    }
                    InvalidateVerification();
                }
            };
            ApiKeyPlainBox.TextChanged += (sender, args) =>
            {
                if (!_syncingApiKey)
                {
                    if (!_loading)
                    {
                        _apiKeyDirty = true;
                        _apiKeyTouched = true;
                        if ((ApiKeyPlainBox.Text ?? "").Trim().Length > 0)
                            _apiKeySawNonEmptyEdit = true;
                    }
                    InvalidateVerification();
                }
            };
            CustomBaseUrlBox.TextChanged += (sender, args) => InvalidateVerification();
            CloudflareAccountBox.TextChanged += (sender, args) => InvalidateVerification();
            CustomApiTypeCombo.SelectionChanged += (sender, args) => InvalidateVerification();
        }

        private void InvalidateVerification()
        {
            if (_loading) return;
            // Catalog and results belong to this exact endpoint/protocol/credential set.
            // Detach an old operation before it can publish queued results into the new form.
            CancelProviderOperation();
            string current = EffectiveModelId;
            _catalogFingerprint = null;
            _discoveredModels.Clear();
            _modelVerification.Clear();
            ClearModelSearch();
            VerifiedModelsPanel.Children.Clear();
            ModelVerificationScroll.Visibility = Visibility.Collapsed;
            TestResultText.Text = ""; // stale "x/y Working" must not survive
            _lastTestWorking = null;
            _lastTestDetected = 0;
            _lastTestTotal = 0;
            _lastTestTextOnly = 0;
            _lastTestNotTested = 0;
            _lastTestNotProbed = 0;
            _lastTestCached = 0;
            RefreshModelOptions(current);
        }


        private string CurrentApiKey
        {
            get { return _apiKeyVisible ? ApiKeyPlainBox.Text : ApiKeyBox.Password; }
        }

        // Stored key returns as masked stars on every show/provider
        // switch; plain text exists only while the eye is on. The value
        // is never written to logs, monitor events or status text.
        private void LoadStoredApiKey(string providerId)
        {
            _syncingApiKey = true;
            try
            {
                _apiKeyVisible = false;
                ApiKeyEyeButton.IsChecked = false;
                ApiKeyPlainBox.Text = "";
                ApiKeyPlainBox.Visibility = Visibility.Collapsed;
                ApiKeyBox.Visibility = Visibility.Visible;
                ApiKeyBox.Password = SettingsManager.Instance.GetApiKey(providerId) ?? "";
                _apiKeyDirty = false;
                _apiKeyTouched = false;
                _apiKeySawNonEmptyEdit = false;
                _loadedApiKey = ApiKeyBox.Password;
                UpdateApiKeyEyeLabel();
                if (SettingsManager.Instance.HasPreservedKey(providerId))
                {
                    TestResultText.Text = Localization.Strings.T(
                        "S.Settings.KeyUndecryptable");
                    TestResultText.SetResourceReference(
                        TextBlock.ForegroundProperty, "B.Danger");
                }
            }
            finally { _syncingApiKey = false; }
        }

        private void UpdateApiKeyEyeLabel()
        {
            string key = _apiKeyVisible
                ? "S.Settings.HideApiKey" : "S.Settings.ShowApiKey";
            ApiKeyEyeButton.ToolTip = Localization.Strings.T(key);
            System.Windows.Automation.AutomationProperties.SetName(
                ApiKeyEyeButton, Localization.Strings.T(key));
        }

        /// <summary>Re-mask a revealed key without losing an unsaved
        /// edit and without stealing focus (tab switch / pane hide).</summary>
        private void MaskApiKey()
        {
            if (!_apiKeyVisible) return;
            _syncingApiKey = true;
            try
            {
                ApiKeyBox.Password = ApiKeyPlainBox.Text;
                ApiKeyPlainBox.Text = "";
                ApiKeyPlainBox.Visibility = Visibility.Collapsed;
                ApiKeyBox.Visibility = Visibility.Visible;
                ApiKeyEyeButton.IsChecked = false;
                _apiKeyVisible = false;
                UpdateApiKeyEyeLabel();
            }
            finally { _syncingApiKey = false; }
        }

        private void OnApiKeyEyeClick(object sender, RoutedEventArgs e)
        {
            // Click particle only (shown/hidden); never the key.
            RuntimeDiagnosticJournal.Ui("on_api_key_eye",
                ApiKeyEyeButton.IsChecked == true ? "shown" : "hidden");
            _syncingApiKey = true;
            try
            {
                if (ApiKeyEyeButton.IsChecked == true)
                {
                    ApiKeyPlainBox.Text = ApiKeyBox.Password;
                    ApiKeyBox.Visibility = Visibility.Collapsed;
                    ApiKeyPlainBox.Visibility = Visibility.Visible;
                    _apiKeyVisible = true;
                    // Focus stays on the eye toggle (ui2207): moving
                    // it into the field made a second Space insert a
                    // space into the key instead of re-hiding it.
                }
                else
                {
                    ApiKeyBox.Password = ApiKeyPlainBox.Text;
                    ApiKeyPlainBox.Text = "";
                    ApiKeyPlainBox.Visibility = Visibility.Collapsed;
                    ApiKeyBox.Visibility = Visibility.Visible;
                    _apiKeyVisible = false;
                }
                UpdateApiKeyEyeLabel();
            }
            finally { _syncingApiKey = false; }
        }

        /// <summary>Re-mask a revealed key when leaving Settings or
        /// closing the pane: the plain box otherwise stayed filled
        /// in the collapsed view, and reopening the pane on the
        /// Settings tab showed the key with no eye click.</summary>
        public void MaskApiKey()
        {
            if (!_apiKeyVisible) return;
            _syncingApiKey = true;
            try
            {
                ApiKeyBox.Password = ApiKeyPlainBox.Text;
                ApiKeyPlainBox.Text = "";
                ApiKeyPlainBox.Visibility = Visibility.Collapsed;
                ApiKeyBox.Visibility = Visibility.Visible;
                ApiKeyEyeButton.IsChecked = false;
                _apiKeyVisible = false;
                UpdateApiKeyEyeLabel();
            }
            finally { _syncingApiKey = false; }
        }

        private void WatchTestResult()
        {
            if (_testResultWatching || _testResultDescriptor == null) return;
            _testResultDescriptor.AddValueChanged(TestResultText,
                _testResultVisibilityHandler);
            _testResultWatching = true;
        }

        private void UnwatchTestResult()
        {
            if (!_testResultWatching || _testResultDescriptor == null) return;
            _testResultDescriptor.RemoveValueChanged(TestResultText,
                _testResultVisibilityHandler);
            _testResultWatching = false;
        }

        // True when the typed key was persisted (or already stored);
        // false when it was rejected, so Save can report failure
        // instead of navigating away as if the new key saved.
        private bool PersistApiKey()
        {
            if (_loading || string.IsNullOrEmpty(_displayedProviderId)) return true;
            string key = (CurrentApiKey ?? "").Trim();
            if (!SettingsManager.IsApiKeyAcceptable(key))
            {
                TestResultText.Text =
                    Localization.Strings.T("S.Settings.SaveFailed");
                return false;
            }
            string stored = SettingsManager.Instance.GetApiKey(_displayedProviderId) ?? "";
            // Dirty empty box also persists: it explicitly clears a
            // preserved undecryptable key that displays as empty.
            // Persist only an actual edit (dirty + changed from the
            // loaded value), or a dirty empty box clearing a preserved
            // undecryptable key. Comparing against storage alone
            // resurrects a stale displayed key over another host's
            // rotation/deletion.
            if (_apiKeyDirty &&
                (!string.Equals(key, (_loadedApiKey ?? "").Trim(),
                    StringComparison.Ordinal) ||
                 (key.Length == 0 && stored.Length > 0) ||
                 // Preserved undecryptable key: stored/loaded/box
                 // are all empty, so the comparisons above never
                 // fired and the UI had NO path to clear it. But an
                 // untouched (or merely focused) empty box must
                 // never wipe it forever (net0937 backlog): require
                 // a deliberate typed-then-cleared sequence.
                 (key.Length == 0 && _apiKeySawNonEmptyEdit &&
                  SettingsManager.Instance.HasPreservedProtectedKey(
                      _displayedProviderId))))
            {
                SettingsManager.Instance.SetApiKey(_displayedProviderId, key);
                // A rejected key / failed save must not be reported
                // as changed/saved: verify the stored value matches
                // and the save actually landed before claiming it.
                string storedNow = SettingsManager.Instance
                    .GetApiKey(_displayedProviderId) ?? "";
                if (!SettingsManager.Instance.LastSaveSucceeded ||
                    !string.Equals(storedNow, key, StringComparison.Ordinal))
                {
                    RuntimeDiagnosticJournal.Settings(
                        "settings_api_key_changed", "failed", null,
                        "provider=" + SettingsInput.SafeMonitorToken(
                            _displayedProviderId));
                    TestResultText.Text =
                        Localization.Strings.T("S.Settings.SaveFailed");
                    return false; // still dirty: user can retry
                }
                if (!SettingsManager.Instance.LastSaveSucceeded)
                {
                    // Disk failure was reported as success: loaded
                    // value advanced, dirty cleared, journal claimed
                    // rotation, and the key silently reverted on
                    // restart. Keep the edit dirty so a retry
                    // re-persists, and report failure honestly.
                    TestResultText.SetResourceReference(
                        TextBlock.ForegroundProperty, "B.Danger");
                    TestResultText.Text =
                        Localization.Strings.T("S.Settings.SaveFailed");
                    RuntimeDiagnosticJournal.Settings(
                        "settings_api_key_changed", "save_failed", null,
                        "provider=" + SettingsInput.SafeMonitorToken(
                            _displayedProviderId));
                    return false;
                }
                _loadedApiKey = key;
                // Value-free evidence that the credential rotated
                // (the key itself never enters the monitor).
                RuntimeDiagnosticJournal.Settings(
                    "settings_api_key_changed",
                    key.Length == 0 ? "cleared" : "changed", null,
                    "provider=" + SettingsInput.SafeMonitorToken(
                        _displayedProviderId));
                InvalidateVisionForKeyRotation(_displayedProviderId);
            }
            _apiKeyDirty = false;
            _apiKeyTouched = false;
            return true;
        }

        // Credential rotation invalidates vision evidence measured
        // under the old key — for the endpoint that key belongs to
        // only. EndpointConfig returns the Custom config for every
        // non-AgentRouter id, so rotating a preset key used to null
        // the Custom endpoint's evidence; and the mutation after
        // SetApiKey's save was never persisted, so a restart
        // resurrected evidence measured under the old key.
        private void InvalidateVisionForKeyRotation(string providerId)
        {
            // TryEndpointConfig: EndpointConfig(preset) returns the
            // Custom config, so a preset key rotation wiped the
            // Custom endpoint's vision evidence.
            var cfg = SettingsManager.Instance.Settings
                .TryEndpointConfig(providerId);
            if (cfg == null || cfg.SupportsVision == null) return;
            cfg.SupportsVision = null;
            SettingsManager.Instance.SaveExplicit();
        }

        private void OnApiKeyLostFocus(object sender, RoutedEventArgs e)
        {
            // No persist on LostFocus: clicking Test/Detect/eye
            // moves focus first, so a trial key meant only to probe
            // (or merely reveal) was saved even if testing failed.
            // Explicit Save / provider switch commits (PersistApiKey
            // callers there); Detect/Test use displayed values.
            var info = ProviderCombo.SelectedItem as ProviderInfo;
            if (info != null) UpdateProviderUi(info);
        }

        /// <summary>While a chat request runs, provider/model/key/
        /// Test/Detect are gated: the gateway resolves the selected
        /// provider per call, so a mid-request switch would change
        /// the model under the running request (Ali: selected model
        /// stays). Language/theme/general stay available.</summary>
        // ONE busy state from two flags: chat-busy and provider-
        // operation-busy previously wrote the same IsEnabled set
        // independently, so whichever ended first re-enabled
        // provider/model/key controls under the other. The gated
        // set is the union, plus Save/Cloudflare/vision/privacy/
        // prefer-local, which Save persists and the gateway
        // resolves per call (mid-request retargeting).
        private bool _chatBusy;
        private bool _providerBusy;
        // Local probe is a third writer: it disabled only its own
        // button, so Test/Load/Save ran concurrently with it and
        // its finally re-enabled controls under a provider op.
        private bool _probeBusy;

        public void SetChatBusy(bool busy)
        {
            _chatBusy = busy;
            ApplySettingsBusy();
        }

        private void ApplySettingsBusy()
        {
            bool enabled = !_chatBusy && !_providerBusy && !_probeBusy;
            ProviderCombo.IsEnabled = enabled;
            ApiKeyBox.IsEnabled = enabled;
            ApiKeyPlainBox.IsEnabled = enabled;
            // Eye stays enabled while busy: a revealed key must
            // always be re-maskable (test can run 600 s).
            ApiKeyEyeButton.IsEnabled = true;
            ModelCombo.IsEnabled = enabled;
            ManualModelBox.IsEnabled = enabled;
            LoadModelsButton.IsEnabled = enabled;
            TestModelsButton.IsEnabled = enabled;
            CustomProviderSection.IsEnabled = enabled;
            VerifiedModelsPanel.IsEnabled = enabled;
            SaveButton.IsEnabled = enabled;
            GetApiKeyButton.IsEnabled = enabled;
            ProbeButton.IsEnabled = enabled;
            CloudflareAccountBox.IsEnabled = enabled;
            CustomNameBox.IsEnabled = enabled;
            CustomBaseUrlBox.IsEnabled = enabled;
            CustomApiTypeCombo.IsEnabled = enabled;
            VisionCombo.IsEnabled = enabled;
            PreferLocalCheck.IsEnabled = enabled;
            PrivacyLocalOnly.IsEnabled = enabled;
            PrivacyCloudAllowed.IsEnabled = enabled;
            PrivacyAsk.IsEnabled = enabled;
            CancelTestButton.Visibility = _providerBusy
                ? Visibility.Visible : Visibility.Collapsed;
        }

        public void Initialize(WorkspaceController controller)
        {
            _controller = controller;
        }

        // Reload guard with honest outcome: a throwing reload (locked /
        // corrupt settings file) previously vanished into catch { }
        // and callers saved stale controls over the other host while
        // the bug file recorded success. Returns false on failure
        // (particle emitted); save paths must abort then.
        private bool TryReloadSettings(string operation,
            out bool remoteChanged)
        {
            remoteChanged = false;
            try
            {
                remoteChanged =
                    SettingsManager.Instance.ReloadIfChanged();
                return true;
            }
            catch (Exception ex)
            {
                Logger.Error("ui", "Settings reload failed (" +
                    operation + ")", ex);
                RuntimeDiagnosticJournal.Settings(
                    "settings_reload", "failed", null,
                    "operation=" + operation +
                    ";type=" + ex.GetType().Name);
                return false;
            }
        }

        public void OnShown()
        {
            // Pick up another host's changes even if the watcher missed one.
            bool remoteChanged;
            TryReloadSettings("on_shown", out remoteChanged);
            if (!_loading) LoadFromSettings();
        }

        /// <summary>Another Office host saved settings while this page is
        /// visible: refresh controls from the newest state so this page
        /// cannot clobber it on Save. A typed-but-unsaved API key is kept.</summary>
        public void RefreshFromExternalChange()
        {
            if (_loading) return;
            string typedKey = CurrentApiKey;
            bool wasVisible = _apiKeyVisible;
            string providerBefore = _displayedProviderId;
            // Only an unsaved edit is preserved: restoring a key that
            // merely equalled the old stored value resurrects a key
            // the other host rotated/deleted, and restoring it after
            // a remote provider switch cross-assigns it to the new
            // provider.
            // Dirty means the USER edited the box. Comparing the
            // typed key against the post-reload stored key read an
            // untouched box as dirty after another host rotated/
            // deleted the key, resurrecting the revoked key on the
            // next Save/LostFocus.
            bool keyDirty = _apiKeyTouched && _apiKeyDirty && providerBefore != null &&
                !string.Equals((typedKey ?? "").Trim(),
                    (_loadedApiKey ?? "").Trim(),
                    StringComparison.Ordinal);
            string loadedKeyBefore = _loadedApiKey ?? "";
            var endpointBefore = providerBefore != null
                ? SettingsManager.Instance.Settings.EndpointConfig(providerBefore)
                : null;
            string endpointBeforeText = endpointBefore != null
                ? (endpointBefore.BaseUrl ?? "") + "|" + (endpointBefore.ApiType ?? "")
                : "";
            LoadFromSettings();
            // Another host may have rotated key/provider/endpoint:
            // stale "Working" rows from before must not survive just
            // because the provider id stayed the same (keepCatalog).
            var endpointAfter = _displayedProviderId != null
                ? SettingsManager.Instance.Settings.EndpointConfig(_displayedProviderId)
                : null;
            string endpointAfterText = endpointAfter != null
                ? (endpointAfter.BaseUrl ?? "") + "|" + (endpointAfter.ApiType ?? "")
                : "";
            bool credentialRotated =
                string.Equals(providerBefore, _displayedProviderId,
                    StringComparison.Ordinal) &&
                (!string.Equals(loadedKeyBefore.Trim(),
                     (_loadedApiKey ?? "").Trim(), StringComparison.Ordinal) ||
                 !string.Equals(endpointBeforeText, endpointAfterText,
                     StringComparison.Ordinal));
            if (credentialRotated)
            {
                _discoveredModels.Clear();
                _modelVerification.Clear();
                _lastTestWorking = null;
                _lastTestTotal = 0;
                _lastTestTextOnly = 0;
                VerifiedModelsPanel.Children.Clear();
                ModelVerificationScroll.Visibility = Visibility.Collapsed;
            }
            TestResultText.Text = "";
            if (!keyDirty || !string.Equals(providerBefore,
                    _displayedProviderId, StringComparison.Ordinal))
            {
                UpdateApiKeyEyeLabel();
                return;
            }
            _syncingApiKey = true;
            try
            {
                if (wasVisible)
                {
                    ApiKeyPlainBox.Text = typedKey ?? "";
                    ApiKeyBox.Visibility = Visibility.Collapsed;
                    ApiKeyPlainBox.Visibility = Visibility.Visible;
                    ApiKeyEyeButton.IsChecked = true;
                    _apiKeyVisible = true;
                }
                else ApiKeyBox.Password = typedKey ?? "";
                _apiKeyDirty = true; // still an unsaved edit
                _apiKeyTouched = true;
                UpdateApiKeyEyeLabel();
            }
            finally { _syncingApiKey = false; }
            // Restored unsaved edit: LoadFromSettings reset the
            // touched flag; without re-marking, a later external
            // refresh would treat it as untouched and drop it.
            _apiKeyTouched = true;
        }

        /// <summary>Compatibility entry point used by WorkspaceView when
        /// another host/process changed settings.</summary>
        public void ApplyExternalSettings()
        {
            bool remoteChanged;
            bool reloaded = TryReloadSettings(
                "external_applied", out remoteChanged);
            RefreshFromExternalChange();
            RefreshLanguage();
            // Success only when the reload actually succeeded: the
            // unconditional success particle affirmed the opposite of
            // a failed reload in the sendable bug file.
            RuntimeDiagnosticJournal.Settings(
                "settings_external_applied",
                reloaded ? "success" : "failed", null,
                "provider=" + SettingsInput.SafeMonitorToken(
                    _displayedProviderId));
        }

        /// <summary>Select a provider preset by id (or the currently
        /// displayed provider when omitted) and refresh its UI.</summary>
        public void ApplyProviderPreset(string providerId = null)
        {
            string id = string.IsNullOrWhiteSpace(providerId)
                ? _displayedProviderId : providerId.Trim();
            if (string.IsNullOrEmpty(id)) return;
            var registry = _controller != null ? _controller.GatewayRegistry : null;
            var provider = registry != null ? registry.Get(id) : null;
            if (provider == null) return;
            // A preset switch is a provider switch: an in-flight
            // Detect/Test for the OLD provider must stop now, or its
            // late results publish into the new provider's list and
            // can be kept/saved under the wrong provider id (the
            // completion guard only checks the operation identity,
            // which a preset switch previously left untouched).
            CancelProviderOperation();
            bool keyOk = SaveDisplayedProviderFields();
            _discoveredModels.Clear();
            _modelVerification.Clear();
            ClearModelSearch();
            ModelVerificationScroll.Visibility = Visibility.Collapsed;
            VerifiedModelsPanel.Children.Clear();
            _lastTestWorking = null;
            _lastTestTotal = 0;
            _lastTestTextOnly = 0;
            _lastTestNotTested = 0;
            _lastTestNotProbed = 0;
            _lastTestCached = 0;
            var settings = SettingsManager.Instance.Settings;
            settings.SelectedProviderId = provider.Info.Id;
            settings.PendingProviderId = null;
            settings.PendingModel = null;
            // Guard the selection change: OnProviderChanged would
            // otherwise save the OLD controls under the NEW provider
            // id (old key/model/custom fields cross-assigned).
            _loading = true;
            try
            {
                _displayedProviderId = provider.Info.Id;
                ProviderCombo.SelectedItem = provider.Info;
            }
            finally { _loading = false; }
            string storedModel;
            ModelCombo.Text = settings.Models != null &&
                settings.Models.TryGetValue(provider.Info.Id, out storedModel)
                ? storedModel : "";
            var presetEndpoint = settings.EndpointConfig(provider.Info.Id);
            CustomNameBox.Text = presetEndpoint != null ? presetEndpoint.Name : "";
            CustomBaseUrlBox.Text = presetEndpoint != null ? presetEndpoint.BaseUrl : "";
            CustomApiTypeCombo.SelectedIndex = presetEndpoint != null &&
                presetEndpoint.ApiType == "Anthropic" ? 1
                : presetEndpoint != null && presetEndpoint.ApiType == "Gemini" ? 2 : 0;
            CloudflareAccountBox.Text = settings.CloudflareAccountId ?? "";
            LoadStoredApiKey(provider.Info.Id);
            RefreshModelOptions(ModelCombo.Text);
            SettingsManager.Instance.QueueSave();
            UpdateProviderUi(provider.Info);
            // A rejected (unacceptable) key for the previous provider
            // must be reported, not silently dropped by the switch:
            // PersistApiKey's message was overwritten by the switch.
            TestResultText.SetResourceReference(
                TextBlock.ForegroundProperty,
                keyOk ? "B.ForegroundDim" : "B.Danger");
            TestResultText.Text = keyOk ? ""
                : Localization.Strings.T("S.Settings.SaveFailed");
            RuntimeDiagnosticJournal.Settings(
                "settings_provider_preset_applied", "success", null,
                "provider=" + provider.Info.Id);
        }

        /// <summary>Bring the API-key field into view and focus it. The
        /// key value itself is never logged or exposed.</summary>
        public void FocusProviderApiKey(string providerId = null)
        {
            if (!string.IsNullOrWhiteSpace(providerId) &&
                !string.Equals(providerId.Trim(), _displayedProviderId,
                    StringComparison.OrdinalIgnoreCase))
                ApplyProviderPreset(providerId);
            if (ApiKeyRow.Visibility != Visibility.Visible) return;
            if (_apiKeyVisible)
            {
                ApiKeyPlainBox.Focus();
                ApiKeyPlainBox.CaretIndex = ApiKeyPlainBox.Text.Length;
            }
            else ApiKeyBox.Focus();
            RuntimeDiagnosticJournal.Settings(
                "settings_api_key_focused", "success", null,
                "provider=" + SettingsInput.SafeMonitorToken(_displayedProviderId));
        }

        public void MarkConnectionTestSuccess(string detail = null)
        {
            TestResultText.SetResourceReference(
                TextBlock.ForegroundProperty, "B.Success");
            TestResultText.Text = string.IsNullOrWhiteSpace(detail)
                ? Localization.Strings.T("S.Settings.ModelState.Working") : detail;
            RuntimeDiagnosticJournal.Settings(
                "settings_connection_test", "success", null,
                "provider=" + SettingsInput.SafeMonitorToken(_displayedProviderId));
        }

        public void MarkConnectionTestFailure(string detail = null)
        {
            TestResultText.SetResourceReference(
                TextBlock.ForegroundProperty, "B.Danger");
            TestResultText.Text = string.IsNullOrWhiteSpace(detail)
                ? Localization.Strings.T("S.Settings.ModelState.Failed") : detail;
            RuntimeDiagnosticJournal.Settings(
                "settings_connection_test", "failed", null,
                "provider=" + SettingsInput.SafeMonitorToken(_displayedProviderId));
        }

        public void MarkConnectionTestStale(string detail = null)
        {
            TestResultText.SetResourceReference(
                TextBlock.ForegroundProperty, "B.ForegroundDim");
            TestResultText.Text = detail ?? "";
            RuntimeDiagnosticJournal.Settings(
                "settings_connection_test", "stale", null,
                "provider=" + SettingsInput.SafeMonitorToken(_displayedProviderId));
        }

        /// <summary>fa/en switch while Settings is visible: code-set status
        /// text (local availability, verification summary) follows the new
        /// language; XAML DynamicResource text swaps via the dictionary.</summary>
        public void RefreshLanguage()
        {
            // Re-label the custom-model entry in place; discovered model
            // IDs and the current selection/text are preserved.
            var items = ModelCombo.Items.Cast<object>()
                .Select(i => i as string).ToList();
            if (items.Any(IsCustomModelItem))
            {
                string text = ModelCombo.Text;
                ModelCombo.ItemsSource = items
                    .Select(i => IsCustomModelItem(i) ? CustomModelLabel : i).ToList();
                ModelCombo.Text = IsCustomModelItem(text) ? CustomModelLabel : text;
            }
            // Indent follows the reading start side; physical
            // margins do not flip with FlowDirection.
            MonitorFullChatNote.Margin =
                Localization.Strings.IsPersian(
                    Localization.Strings.CurrentLanguage)
                    ? new Thickness(0, 2, 24, 6)
                    : new Thickness(24, 2, 0, 6);
            UpdateLocalStatusText();
            UpdateStepDelayValue();
            UpdateApiKeyEyeLabel(); // code-set tooltip/name follows fa/en
            // A switch made in another pane/host must move this
            // pane's language selector too (it kept showing the old
            // language while the rest of the pane had switched).
            bool wasLoading = _loading;
            _loading = true;
            try
            {
                LanguageCombo.SelectedIndex =
                    Localization.Strings.IsPersian(
                        Localization.Strings.CurrentLanguage) ? 1 : 0;
            }
            finally { _loading = wasLoading; }
            if (_modelVerification.Count > 0)
                RenderModelList();
            if (_lastTestWorking.HasValue &&
                !string.IsNullOrEmpty(TestResultText.Text))
                RenderTestSummary();
            else if (!string.IsNullOrEmpty(TestResultText.Text))
                // Transient code-set status (models found, errors)
                // has no key/args to re-render; leaving it showed
                // the previous language inside the switched pane.
                _lastTestWorking = null; TestResultText.Text = "";
        }

        private void RenderTestSummary()
        {
            int working = _lastTestWorking.Value;
            TestResultText.Text = UiDigits(working + "/" +
                _lastTestTotal + " " +
                Localization.Strings.T("S.Settings.ModelState.Working") +
                (_lastTestTextOnly > 0
                    ? " · " + _lastTestTextOnly + " " + Localization.Strings.T(
                        "S.Settings.ModelState.TextOnly")
                    : "") +
                // The bounded pipeline tests at most 100 models; the
                // summary must not read as if every detected model
                // was tested when the cap cut the rest.
                (_lastTestNotTested > 0
                    ? " · " + string.Format(Localization.Strings.T(
                        "S.Settings.ModelsNotTested"), _lastTestNotTested)
                    : "") +
                // Blocked/cancelled-before-probe and cached rows
                // are not fresh individual verdicts; say so.
                (_lastTestNotProbed > 0
                    ? " · " + string.Format(Localization.Strings.T(
                        "S.Settings.ModelsNotProbed"), _lastTestNotProbed)
                    : "") +
                (_lastTestCached > 0
                    ? " · " + string.Format(Localization.Strings.T(
                        "S.Settings.ModelsCached"), _lastTestCached)
                    : "") +
                // Test cap: untested models must not vanish
                // silently behind an "x/100 Working" summary.
                (_lastTestDetected > _lastTestTotal
                    ? " · " + string.Format(Localization.Strings.T(
                        "S.Settings.TestedFirstOf"),
                        _lastTestTotal, _lastTestDetected)
                    : ""));
        }

        // Hash-only identity of the credential set a catalog was
        // measured with; the key itself never leaves this comparison.
        // One canonical identity for both fingerprint paths:
        // transient preset credentials carry null BaseUrl/ApiType
        // while the stored path read the Custom endpoint's, so
        // keep-catalog almost never matched for presets. Only
        // custom/agentrouter endpoints (and the Cloudflare account
        // / local ports) contribute URL/type/account; path case is
        // significant (tenant segments) and is preserved.
        private static string CanonicalCatalogBaseUrl(string providerId,
            string baseUrl, string account)
        {
            string id = (providerId ?? "").Trim().ToLowerInvariant();
            string raw;
            switch (id)
            {
                case "custom":
                case "agentrouter":
                    raw = (baseUrl ?? "").Trim();
                    break;
                case "cloudflare":
                    raw = "https://api.cloudflare.com/client/v4/accounts/" +
                        (account ?? "").Trim() + "/ai/v1";
                    break;
                case "ollama": raw = "http://localhost:11434"; break;
                case "lmstudio": raw = "http://localhost:1234/v1"; break;
                default: return "";
            }
            Uri uri;
            if (Uri.TryCreate(raw, UriKind.Absolute, out uri) &&
                !string.IsNullOrEmpty(uri.Host))
                return uri.Scheme.ToLowerInvariant() + "://" +
                    uri.Host.ToLowerInvariant() +
                    (uri.IsDefaultPort ? "" : ":" + uri.Port) +
                    uri.AbsolutePath.TrimEnd('/');
            return raw.TrimEnd('/');
        }

        private static string CatalogFingerprint(string providerId,
            string baseUrl, string apiType, string account, string key)
        {
            string id = (providerId ?? "").Trim().ToLowerInvariant();
            bool endpointProvider = id == "custom" || id == "agentrouter";
            string canonicalType = !endpointProvider ? ""
                : string.IsNullOrWhiteSpace(apiType) ? "openai"
                : apiType.Trim().ToLowerInvariant();
            string payload = string.Join("|", new[]
            {
                id,
                CanonicalCatalogBaseUrl(id, baseUrl, account),
                canonicalType,
                id == "cloudflare"
                    ? (account ?? "").Trim().ToLowerInvariant() : "",
                key ?? ""
            });
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(
                    System.Text.Encoding.UTF8.GetBytes(payload)));
        }

        private string StoredCatalogFingerprint(string providerId)
        {
            var settings = SettingsManager.Instance.Settings;
            var endpoint = settings.EndpointConfig(providerId);
            string baseUrl = endpoint != null ? endpoint.BaseUrl : "";
            string apiType = endpoint != null ? endpoint.ApiType : "";
            if (providerId == "cloudflare")
                baseUrl = "https://api.cloudflare.com/client/v4/accounts/" +
                    (settings.CloudflareAccountId ?? "").Trim() + "/ai/v1";
            if (providerId == "ollama") baseUrl = "http://localhost:11434";
            if (providerId == "lmstudio") baseUrl = "http://localhost:1234/v1";
            return CatalogFingerprint(providerId, baseUrl, apiType,
                settings.CloudflareAccountId,
                SettingsManager.Instance.GetApiKey(providerId) ?? "");
        }

        private string TransientCatalogFingerprint(ProviderInfo info,
            ProviderCredentials credentials)
        {
            return CatalogFingerprint(info.Id, credentials.BaseUrl,
                credentials.ApiType,
                CloudflareAccountBox.Text.Trim(),
                credentials.ApiKey ?? "");
        }

        private static bool PersianUi
        {
            get { return Localization.Strings.IsPersian(
                Localization.Strings.CurrentLanguage); }
        }

        // Counts/times in status lines follow the UI digits (fa ۰-۹).
        private static string UiDigits(string text)
        {
            return Localization.BidiText.LocalizeDigits(text, PersianUi);
        }

        private void OnStepDelayChanged(object sender,
            RoutedPropertyChangedEventArgs<double> e)
        {
            // Programmatic load set is not a user click; a drag
            // records the value it lands on (journal dedupes
            // repeats, counted, never silently lost).
            if (!_loading)
                RuntimeDiagnosticJournal.Ui("on_step_delay_changed",
                    "valueMs=" + (int)e.NewValue);
            UpdateStepDelayValue();
        }

        private void UpdateStepDelayValue()
        {
            if (StepDelayValue == null || StepDelaySlider == null) return;
            StepDelayValue.Text = UiDigits(string.Format(
                Localization.Strings.T("S.Settings.Milliseconds"),
                (int)StepDelaySlider.Value));
        }

        // Model state in the UI language (the enum name is English and
        // leaked into the Persian pane verbatim). Final non-working
        // states read "Not working · <reason>" so every row below the
        // selector is unambiguous; Unknown/Testing are pre-result.
        private static string ModelStateLabel(ModelVerificationState state)
        {
            if (state == ModelVerificationState.Unknown) return "";
            string stateKey;
            switch (state)
            {
                case ModelVerificationState.Working: stateKey = "S.Settings.ModelState.Working"; break;
                case ModelVerificationState.TextOnly: stateKey = "S.Settings.ModelState.TextOnly"; break;
                case ModelVerificationState.AccessDenied: stateKey = "S.Settings.ModelState.AccessDenied"; break;
                case ModelVerificationState.PaymentRequired: stateKey = "S.Settings.ModelState.PaymentRequired"; break;
                case ModelVerificationState.NotFoundOrUnavailable: stateKey = "S.Settings.ModelState.NotFound"; break;
                case ModelVerificationState.RateLimited: stateKey = "S.Settings.ModelState.RateLimited"; break;
                case ModelVerificationState.TimedOut: stateKey = "S.Settings.ModelState.TimedOut"; break;
                case ModelVerificationState.NetworkFailed: stateKey = "S.Settings.ModelState.NetworkFailed"; break;
                case ModelVerificationState.Incompatible: stateKey = "S.Settings.ModelState.Incompatible"; break;
                case ModelVerificationState.PrivacyBlocked: stateKey = "S.Settings.ModelState.PrivacyBlocked"; break;
                case ModelVerificationState.Testing: stateKey = "S.Settings.ModelState.Testing"; break;
                case ModelVerificationState.Cancelled: stateKey = "S.Settings.ModelState.Cancelled"; break;
                default: stateKey = "S.Settings.ModelState.Failed"; break;
            }
            string label = Localization.Strings.T(stateKey);
            // Final non-working rows read "Not working · <reason>"
            // (Ali: working/not-working after Test must be plain);
            // Working/TextOnly/Testing/Cancelled keep their own label.
            if (state != ModelVerificationState.Working &&
                state != ModelVerificationState.TextOnly &&
                state != ModelVerificationState.Testing &&
                state != ModelVerificationState.Cancelled)
                label = Localization.Strings.T(
                    "S.Settings.ModelState.NotWorking") + " · " + label;
            return label;
        }

        // Connection state in the UI language: the raw enum name
        // (AuthenticationFailed, ...) leaked English into the fa pane.
        private static string ConnectionStateLabel(ConnectionTestState state)
        {
            string connKey;
            switch (state)
            {
                case ConnectionTestState.PaymentRequired: connKey = "S.Settings.ModelState.PaymentRequired"; break;
                case ConnectionTestState.RateLimited: connKey = "S.Settings.ModelState.RateLimited"; break;
                case ConnectionTestState.TimedOut: connKey = "S.Settings.ModelState.TimedOut"; break;
                case ConnectionTestState.NetworkFailed: connKey = "S.Settings.ModelState.NetworkFailed"; break;
                case ConnectionTestState.PrivacyBlocked: connKey = "S.Settings.ModelState.PrivacyBlocked"; break;
                case ConnectionTestState.AuthenticationFailed: connKey = "S.Settings.ModelState.AccessDenied"; break;
                case ConnectionTestState.CatalogUnavailable: connKey = "S.Settings.ModelState.NotFound"; break;
                default: connKey = "S.Settings.ModelState.Failed"; break;
            }
            return Localization.Strings.T(connKey);
        }

        private static string ModelRowStateText(ModelVerificationResult result)
        {
            string label = ModelStateLabel(result.State);
            if (label.Length == 0) return "";
            if (result.HttpStatus.HasValue)
                label += " (" + result.HttpStatus.Value + ")";
            return label;
        }

        private void LoadFromSettings()
        {
            CancelProviderOperation();
            _loading = true;
            try
            {
                var settings = SettingsManager.Instance.Settings;
                var registry = _controller != null ? _controller.GatewayRegistry : null;

                ProviderCombo.ItemsSource = registry != null ? registry.All.Select(p => p.Info).OrderBy(p => p.Id == "custom" ? 0 : (p.Id == "ollama" || p.Id == "lmstudio" ? 2 : 1)).ToList() : null;
                var selected = registry != null ? registry.Get(settings.SelectedProviderId) : null;
                // Unknown stored provider (removed/renamed/hand-edited)
                // must not dead-end Settings with a null displayed id:
                // fall back to a known keyless provider.
                if (selected == null && registry != null)
                    selected = registry.Get("kilo");
                string previousProviderId = _displayedProviderId;
                _displayedProviderId = selected != null ? selected.Info.Id : null;
                // Detected models + working/not-working results survive
                // a tab switch for the same provider (OnShown used to
                // wipe them, forcing a re-detect/re-test every visit);
                // a provider change still clears them. So does an
                // EXTERNAL credential/endpoint rotation for the same
                // provider (another host rotated the key or Base URL
                // while this page was hidden/visible): the Working
                // rows were measured under the old tuple and must
                // not survive as if current.
                var ownedCfg = settings.TryEndpointConfig(_displayedProviderId);
                bool credentialRotated =
                    previousProviderId != null &&
                    string.Equals(previousProviderId, _displayedProviderId,
                        StringComparison.Ordinal) &&
                    _loadedOnce &&
                    (!string.Equals(_loadedApiKey ?? "",
                        SettingsManager.Instance.GetApiKey(
                            _displayedProviderId) ?? "",
                        StringComparison.Ordinal) ||
                     (ownedCfg != null &&
                      (!string.Equals(CustomBaseUrlBox.Text ?? "",
                           ownedCfg.BaseUrl ?? "",
                           StringComparison.Ordinal) ||
                       CustomApiTypeCombo.SelectedIndex !=
                           (ownedCfg.ApiType == "Anthropic" ? 1 :
                            ownedCfg.ApiType == "Gemini" ? 2 : 0))) ||
                     (_displayedProviderId == "cloudflare" &&
                      !string.Equals(CloudflareAccountBox.Text ?? "",
                          settings.CloudflareAccountId ?? "",
                          StringComparison.Ordinal)));
                bool keepCatalog = previousProviderId != null &&
                    string.Equals(previousProviderId, _displayedProviderId,
                        StringComparison.Ordinal) &&
                    !credentialRotated &&
                    _modelVerification.Count > 0;
                if (!keepCatalog)
                {
                    _catalogFingerprint = null;
                    _discoveredModels.Clear();
                    _modelVerification.Clear();
                    ClearModelSearch();
                    ModelVerificationScroll.Visibility = Visibility.Collapsed;
                    VerifiedModelsPanel.Children.Clear();
                    _lastTestWorking = null;
                    _lastTestTotal = 0;
                    _lastTestTextOnly = 0;
                    _lastTestNotTested = 0;
                    _lastTestNotProbed = 0;
                    _lastTestCached = 0;
            _lastTestNotProbed = 0;
            _lastTestCached = 0;
                }
                CloudflareAccountBox.Text = settings.CloudflareAccountId ?? "";
                VisibleStepsCheck.IsChecked = settings.ExecutionStepDelayMs > 0;
                TeachingModeCheck.IsChecked = settings.ExecutionTeachingMode;
                MonitorFullChatCheck.IsChecked = settings.MonitorFullChatTextEnabled;
                // Feature-flag kill switches: missing override = ON.
                // Show the LOCAL switch only: reflecting a remote
                // disable here would persist it as a local OFF on
                // the next save, outliving the remote emergency.
                FlagDeterministicBuildCheck.IsChecked =
                    LocalFlagEnabled(settings,
                        FeatureFlag.DeterministicBuild);
                FlagDualMonitorExportCheck.IsChecked =
                    LocalFlagEnabled(settings,
                        FeatureFlag.DualMonitorExport);
                FlagAutoUpdateInstallCheck.IsChecked =
                    LocalFlagEnabled(settings,
                        FeatureFlag.AutoUpdateInstall);
                FlagRemoteDisabledNote.Visibility =
                    FeatureFlagGate.IsRemotelyDisabled(
                        FeatureFlag.DeterministicBuild) ||
                    FeatureFlagGate.IsRemotelyDisabled(
                        FeatureFlag.DualMonitorExport) ||
                    FeatureFlagGate.IsRemotelyDisabled(
                        FeatureFlag.AutoUpdateInstall)
                        ? Visibility.Visible : Visibility.Collapsed;
                UpdateChannelCombo.SelectedIndex =
                    string.Equals(settings.UpdateChannelName, "canary",
                        StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                VisionCombo.SelectedIndex = Math.Max(0, Math.Min(2, (int)settings.VisionOverride));
                LanguageCombo.SelectedIndex = Localization.Strings.IsPersian(settings.UiLanguage) ? 1 : 0;
                StepDelaySlider.Value = settings.ExecutionStepDelayMs > 0 ? settings.ExecutionStepDelayMs : 350;
                _loadedStepDelaySliderValue = StepDelaySlider.Value;
                BusinessLocaleBox.Text = SettingsInput.NormalizeBusinessLocale(settings.BusinessLocale);
                StandingExcelBox.Text = Agent.StandingInstructions.For(
                    settings.StandingInstructions, "Excel");
                StandingWordBox.Text = Agent.StandingInstructions.For(
                    settings.StandingInstructions, "Word");
                StandingPowerPointBox.Text = Agent.StandingInstructions.For(
                    settings.StandingInstructions, "PowerPoint");
                ModelCombo.ItemsSource = new[] { CustomModelLabel };
                ManualModelBox.Visibility = Visibility.Collapsed;
                if (selected != null)
                {
                    ProviderCombo.SelectedItem = selected.Info;
                    UpdateProviderUi(selected.Info);
                    TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.ForegroundDim");
                    _lastTestWorking = null; TestResultText.Text = "";
                }

                string model;
                // The DISPLAYED provider's model (an unknown stored
                // provider falls back for display; reading the
                // stored id showed/saved the wrong provider's model).
                ModelCombo.Text = settings.Models != null && settings.Models.TryGetValue(_displayedProviderId ?? "", out model) ? model : "";

                LoadStoredApiKey(_displayedProviderId);

                var cp = settings.EndpointConfig(_displayedProviderId);
                CustomNameBox.Text = cp != null ? cp.Name : "";
                CustomBaseUrlBox.Text = cp != null ? cp.BaseUrl : "";
                CustomApiTypeCombo.SelectedIndex = cp != null && cp.ApiType == "Anthropic" ? 1 : cp != null && cp.ApiType == "Gemini" ? 2 : 0;

                PrivacyLocalOnly.IsChecked = settings.Privacy == PrivacyMode.LocalOnly;
                PrivacyCloudAllowed.IsChecked = settings.Privacy == PrivacyMode.CloudAllowed;
                PrivacyAsk.IsChecked = settings.Privacy == PrivacyMode.AskBeforeSending;

                ThemeCombo.SelectedIndex = Math.Max(0, Math.Min(2, (int)settings.Theme));
                PreferLocalCheck.IsChecked = settings.PreferLocalWhenAvailable;
                MaxMessagesBox.Text = UiDigits(settings.HistoryMaxMessages.ToString());
                MaxDaysBox.Text = UiDigits(settings.HistoryMaxAgeDays.ToString());

                RefreshModelOptions(ModelCombo.Text);
                UpdateLocalStatusText();
                if (keepCatalog) RenderModelList();
            }
            finally
            {
                _loading = false;
                _loadedOnce = true;
            }
        }

        /// <summary>Silently persist typed edits when the user leaves
        /// the Settings tab: OnShown reloads every control, so without
        /// this a tab switch discarded standing instructions, privacy,
        /// history limits and the typed model. No status/navigation —
        /// the explicit Save button keeps that behaviour.</summary>
        public void SavePendingEdits()
        {
            if (_loading || !_loadedOnce) return;
            // Same remote-change guard as explicit Save: controls
            // loaded before another host saved are stale, and a
            // silent tab-leave save would clobber that host's
            // provider/privacy/key changes. OnShown refreshes.
            bool remoteChanged;
            if (!TryReloadSettings("pending_save", out remoteChanged))
            {
                // Stale controls + unknown remote state: saving now
                // could clobber the other host. Abort; OnShown
                // retries the reload and refreshes.
                RuntimeDiagnosticJournal.Settings(
                    "settings_pending_save", "reload_failed",
                    null, null);
                return;
            }
            if (remoteChanged)
            {
                RuntimeDiagnosticJournal.Settings(
                    "settings_pending_save", "remote_changed",
                    null, null);
                return;
            }
            long timer = RuntimeDiagnosticJournal.StartTimer();
            try
            {
                bool keyOk = SaveProviderFields();
                if (!keyOk)
                    // Tab-leave save is silent in the UI, but a
                    // rejected key must still reach the bug monitor
                    // (value-free) instead of vanishing.
                    RuntimeDiagnosticJournal.Settings(
                        "settings_pending_save", "key_rejected", null,
                        "provider=" + SettingsInput.SafeMonitorToken(
                            _displayedProviderId));
                SaveGeneralFields();
                SettingsManager.Instance.QueueSave();
                // Journal the outcome only after the write lands:
                // QueueSave is debounced/async, so recording
                // "saved" here claimed success for a save that
                // could still fail (mutex, corrupt/future file).
                SettingsManager.Instance.FlushPendingSave();
                bool saveOk = SettingsManager.Instance.LastSaveSucceeded;
                // Re-mask: a revealed key must not stay in plain text
                // in the collapsed Settings tree after leaving the tab.
                if (_apiKeyVisible) LoadStoredApiKey(_displayedProviderId);
                // Tab-leave persistence was silent: a privacy /
                // monitor-full-chat flip could not be reconstructed
                // from the bug file. Field names/values of enums
                // only, never typed text or keys.
                var s = SettingsManager.Instance.Settings;
                RuntimeDiagnosticJournal.Settings(
                    "settings_pending_save",
                    !saveOk ? "failed"
                        : keyOk ? "saved" : "saved_key_rejected",
                    RuntimeDiagnosticJournal.ElapsedMs(timer),
                    "provider=" + SettingsInput.SafeMonitorToken(
                        _displayedProviderId) +
                    ";privacy=" + s.Privacy +
                    ";monitorFullChat=" + s.MonitorFullChatTextEnabled +
                    ";teaching=" + s.ExecutionTeachingMode +
                    ";stepDelayMs=" + s.ExecutionStepDelayMs +
                    ";theme=" + s.Theme +
                    ";language=" + SettingsInput.SafeMonitorToken(
                        s.UiLanguage));
            }
            catch (Exception ex)
            {
                // Leaving the tab must never crash the pane, but a
                // failed save must not look like a saved one.
                Logger.Error("ui", "Pending settings save failed", ex);
                RuntimeDiagnosticJournal.Settings(
                    "settings_pending_save", "failed",
                    RuntimeDiagnosticJournal.ElapsedMs(timer),
                    "type=" + ex.GetType().Name);
            }
        }

        private AiGateway.AiGateway Gateway
        {
            get { return _controller != null ? _controller.Gateway : null; }
        }

        private void UpdateLocalStatusText()
        {
            var registry = _controller != null ? _controller.GatewayRegistry : null;
            if (registry == null) return;
            string ollama = registry.IsLocalAvailable("ollama") ? Localization.Strings.T("S.Settings.Available") : Localization.Strings.T("S.Settings.NotAvailable");
            string lm = registry.IsLocalAvailable("lmstudio") ? Localization.Strings.T("S.Settings.Available") : Localization.Strings.T("S.Settings.NotAvailable");
            LocalStatusText.Text = Localization.BidiText.ForUi(
                "Ollama (11434): " + ollama + "\nLM Studio (1234): " + lm,
                Localization.Strings.IsPersian(Localization.Strings.CurrentLanguage));
        }

        private void UpdateProviderUi(ProviderInfo info)
        {
            if (info == null) return;

            CloudflareSection.Visibility = info.Id == "cloudflare" ? Visibility.Visible : Visibility.Collapsed;
            CustomProviderSection.Visibility = (info.Id == "custom" || info.Id == "agentrouter") ? Visibility.Visible : Visibility.Collapsed;
            LocalProviderSection.Visibility = info.Id == "ollama" || info.Id == "lmstudio" ? Visibility.Visible : Visibility.Collapsed;
            bool needsKey = info.RequiresApiKey;
            bool isLocal = info.Id == "ollama" || info.Id == "lmstudio";
            // Keyless cloud presets (Kilo): the key box stays visible but optional —
            // free models work with no key, a saved key only unlocks paid models.
            // Nothing in save/test/load/verify blocks on an empty key for them
            // (SaveDisplayedProviderFields stores a key only when one was typed).
            bool optionalKey = !needsKey && !isLocal;
            bool showKeyBox = needsKey || optionalKey;
            bool hasKey = showKeyBox && SettingsManager.Instance.HasApiKey(info.Id);

            ApiKeyLabel.Visibility = showKeyBox ? Visibility.Visible : Visibility.Collapsed;
            ApiKeyRow.Visibility = showKeyBox ? Visibility.Visible : Visibility.Collapsed;
            if (optionalKey)
            {
                ApiKeyLabel.SetResourceReference(TextBlock.TextProperty, "S.Settings.ApiKeyOptional");
            }
            else
            {
                ApiKeyLabel.SetResourceReference(TextBlock.TextProperty, "S.Settings.ApiKey");
            }

            GetApiKeyButton.Visibility = showKeyBox && !string.IsNullOrWhiteSpace(info.ApiKeyUrl)
                ? Visibility.Visible : Visibility.Collapsed;
            ProviderLinksPanel.Visibility = Visibility.Visible; // Test model(s) always available, incl. custom/local
        }

        // The custom-model entry is a localized label, not a model ID;
        // accept the legacy English sentinel too (saved selections,
        // acceptance harness) so it can never be sent as a model name.
        private static string CustomModelLabel
        {
            get { return Localization.Strings.T("S.Settings.CustomModel"); }
        }

        private static bool IsCustomModelItem(string value)
        {
            return value == "Custom Model"
                || value == Localization.Strings.T("S.Settings.CustomModel", "en")
                || value == Localization.Strings.T("S.Settings.CustomModel", "fa");
        }

        private string EffectiveModelId
        {
            get { return (IsCustomModelItem(ModelCombo.Text) ? ManualModelBox.Text : ModelCombo.Text).Trim(); }
        }

        private void OnModelChanged(object sender, SelectionChangedEventArgs e)
        {
            // Guard first (like provider/language/theme): programmatic
            // combo changes during load/provider-switch are not user
            // selections and must not emit fake particles.
            if (!_loading && !_syncingModel)
                RuntimeDiagnosticJournal.Settings("settings_model_changed",
                    "selected", null,
                    "provider=" + SettingsInput.SafeMonitorToken(
                        _displayedProviderId) +
                    "; model=" + SettingsInput.SafeMonitorToken(
                        EffectiveModelId));
            if (ManualModelBox == null) return;
            string picked = ModelCombo.SelectedItem as string;
            bool manual = IsCustomModelItem(picked);
            ManualModelBox.Visibility = manual ? Visibility.Visible : Visibility.Collapsed;
            if (manual) { ManualModelBox.Focus(); return; }
            // A user pick from the dropdown persists immediately,
            // exactly like clicking a model name in the list.
            if (!_loading && !_syncingModel &&
                !string.IsNullOrWhiteSpace(picked) &&
                !string.IsNullOrEmpty(_displayedProviderId))
            {
                var settings = SettingsManager.Instance.Settings;
                string storedModel = null;
                if (settings.Models != null)
                    settings.Models.TryGetValue(_displayedProviderId, out storedModel);
                if (!string.Equals(storedModel, picked, StringComparison.Ordinal))
                    RememberModel(picked, true, true);
            }
        }

        private void OnProvidersOpened(object sender, EventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_providers_opened");
            if (Dispatcher.HasShutdownStarted) return;
            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (ProviderCombo.Items.Count == 0) return;
                    // Open at the SELECTED provider, not item 0: with
                    // many providers the current one was off-screen.
                    int index = ProviderCombo.SelectedIndex;
                    if (index < 0) index = 0;
                    var item = ProviderCombo.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
                    if (item != null) item.BringIntoView();
                }));
            }
            catch (InvalidOperationException) { /* shutdown race */ }
        }

        private void OnProviderChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            var info = ProviderCombo.SelectedItem as ProviderInfo;
            RuntimeDiagnosticJournal.Settings("settings_provider_changed",
                info != null ? "selected" : "none", null,
                "provider=" + (info != null ? info.Id : ""));
            if (info == null) return;

            CancelProviderOperation();
            _discoveredModels.Clear();
            _modelVerification.Clear();
            ClearModelSearch();
            ModelVerificationScroll.Visibility = Visibility.Collapsed;
            VerifiedModelsPanel.Children.Clear();
            _lastTestWorking = null;
            _lastTestTotal = 0;
            _lastTestTextOnly = 0;
            _lastTestNotTested = 0;
            _lastTestNotProbed = 0;
            _lastTestCached = 0;
            bool keyOk = SaveDisplayedProviderFields();
            var settings = SettingsManager.Instance.Settings;
            _displayedProviderId = info.Id;
            var endpoint = settings.EndpointConfig(info.Id);
            if (endpoint != null) {
                CustomNameBox.Text = endpoint.Name;
                CustomBaseUrlBox.Text = endpoint.BaseUrl;
                CustomApiTypeCombo.SelectedIndex = endpoint.ApiType == "Anthropic" ? 1 : endpoint.ApiType == "Gemini" ? 2 : 0;
            }
            settings.SelectedProviderId = info.Id;
            // An explicit Settings choice wins over a pending
            // model-requested switch, and the switch itself persists
            // immediately like model/language/theme picks.
            settings.PendingProviderId = null;
            settings.PendingModel = null;
            SettingsManager.Instance.QueueSave();
            string model;
            ModelCombo.ItemsSource = new[] { CustomModelLabel };
                ManualModelBox.Visibility = Visibility.Collapsed;
            // No preselected/default model for any provider (never
            // info.DefaultModel): only the user's own stored selection,
            // otherwise "Custom model" via RefreshModelOptions.
            ModelCombo.Text = settings.Models != null && settings.Models.TryGetValue(info.Id, out model) ? model : "";

            RefreshModelOptions(ModelCombo.Text);
            LoadStoredApiKey(info.Id);
            UpdateProviderUi(info);
            // Report a rejected key for the previous provider instead
            // of erasing PersistApiKey's failure message here; either
            // way the stale working summary must not re-render.
            _lastTestWorking = null;
            TestResultText.SetResourceReference(TextBlock.ForegroundProperty,
                keyOk ? "B.ForegroundDim" : "B.Danger");
            TestResultText.Text = keyOk ? ""
                : Localization.Strings.T("S.Settings.SaveFailed");
        }

        private void SetProviderOperationBusy(bool busy)
        {
            _providerBusy = busy;
            ApplySettingsBusy();
        }

        private void CancelProviderOperation()
        {
            var operation = _providerOperation;
            _providerOperation = null;
            if (operation != null)
            {
                try { operation.Cancel(); }
                catch (ObjectDisposedException) { /* already ended */ }
            }
            SetProviderOperationBusy(false);
        }

        private CancellationTokenSource BeginProviderOperation(int timeoutSeconds)
        {
            CancelProviderOperation();
            _providerOperation = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            SetProviderOperationBusy(true);
            return _providerOperation;
        }

        private void EndProviderOperation(CancellationTokenSource operation)
        {
            if (operation == null) return;
            if (ReferenceEquals(_providerOperation, operation))
            {
                _providerOperation = null;
                SetProviderOperationBusy(false);
            }
            operation.Dispose();
        }

        private void OnGetApiKey(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_get_api_key");
            var info = ProviderCombo.SelectedItem as ProviderInfo;
            if (info == null || string.IsNullOrWhiteSpace(info.ApiKeyUrl)) return;
            OpenVerifiedOfficialUrl(info.ApiKeyUrl, info.Id, "API key page");
        }

        private void OpenVerifiedOfficialUrl(string url, string providerId, string purpose)
        {
            try
            {
                Uri uri;
                if (!Uri.TryCreate(url, UriKind.Absolute, out uri) ||
                    !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                    !AllowedOfficialHosts.Any(h => string.Equals(uri.Host, h, StringComparison.OrdinalIgnoreCase)))
                {
                    // Host only: full URLs (path/query) never log.
                    Logger.Error("ui", "Blocked non-official provider URL host: " +
                        (uri != null ? uri.Host : "<unparseable>"), null);
                    TestResultText.Text = Localization.Strings.T("S.Settings.BlockedLink");
                    TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.Danger");
                    RuntimeDiagnosticJournal.Ui("open_official_page_outcome",
                        "outcome=blocked");
                    return;
                }

                using (Process.Start(new ProcessStartInfo
                {
                    FileName = uri.AbsoluteUri,
                    UseShellExecute = true
                })) { /* disposing the handle does not kill the browser */ }
                Logger.Gateway("Opened verified official " + purpose + " for provider=" + providerId + " host=" + uri.Host);
                RuntimeDiagnosticJournal.Ui("open_official_page_outcome",
                    "outcome=opened;host=" + uri.Host);
            }
            catch (Exception ex)
            {
                Logger.Error("ui", "Failed to open official provider link", ex);
                // Type only: ex.Message is OS English (and can
                // embed the full URL) in a Persian pane.
                TestResultText.Text = string.Format(Localization.Strings.T("S.Settings.OpenPageFailed"),
                    ex.GetType().Name);
                RuntimeDiagnosticJournal.Ui("open_official_page_outcome",
                    "outcome=failed;type=" + ex.GetType().Name);
                TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.Danger");
            }
        }

        private async void OnLoadModels(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_load_models");
            try { await OfficeUi.RunAsync(Dispatcher, OnLoadModelsCore); }
            catch (Exception ex) { Logger.Error("ui", "Settings operation failed", ex); }
        }

        // Detect/Test credentials come from the DISPLAYED fields only,
        // transiently: probing a provider/model the user has not
        // committed must never change SelectedProviderId, the stored
        // model, the custom endpoint, the Cloudflare account or the
        // saved API key in settings (no auto-switch, no preselect).
        // Only explicit Save / provider select / model select commits.
        // The typed key goes straight into this in-memory object; it
        // is never logged or written to the monitor.
        private ProviderCredentials BuildTransientCredentials(ProviderInfo info)
        {
            var credentials = new ProviderCredentials
            {
                Model = EffectiveModelId
            };
            switch (info.Id)
            {
                case "ollama":
                    credentials.BaseUrl = "http://localhost:11434";
                    break;
                case "lmstudio":
                    credentials.BaseUrl = "http://localhost:1234/v1";
                    break;
                case "cloudflare":
                    string account = CloudflareAccountBox.Text.Trim();
                    if (!System.Text.RegularExpressions.Regex.IsMatch(
                            account, "^[a-fA-F0-9]{32}$"))
                        // Details are shown in the pane: localized,
                        // never a hardcoded English sentence in fa.
                        throw OmnixException.Model(
                            Localization.Strings.T(
                                "S.Settings.CloudflareAccountId"));
                    credentials.BaseUrl =
                        "https://api.cloudflare.com/client/v4/accounts/" +
                        account + "/ai/v1";
                    credentials.ApiKey = (CurrentApiKey ?? "").Trim();
                    break;
                case "custom":
                case "agentrouter":
                    credentials.BaseUrl = CustomBaseUrlBox.Text.Trim();
                    credentials.ApiType =
                        CustomApiTypeCombo.SelectedIndex == 1 ? "Anthropic"
                        : CustomApiTypeCombo.SelectedIndex == 2 ? "Gemini"
                        : "OpenAI";
                    credentials.ApiKey = (CurrentApiKey ?? "").Trim();
                    break;
                default:
                    credentials.ApiKey = (CurrentApiKey ?? "").Trim();
                    break;
            }
            // A typed-but-unsaved key is still a secret: register it
            // so an echoed copy in any log/monitor surface redacts.
            Logging.LogRedactor.RegisterKnownSecret(credentials.ApiKey);
            return credentials;
        }

        // Detect models (presets and Custom OpenAI/Anthropic/Gemini alike):
        // populate Models and list every model name below it. When the
        // endpoint lists nothing, say so honestly and keep the typed model
        // testable/selectable instead of pretending a catalog exists.
        // AskBeforeSending covers Detect/Test too: they send the API
        // key (and a synthetic probe) to the cloud provider. The
        // click alone is not the privacy confirmation the mode
        // promises. Local/loopback providers never prompt.
        private bool ConfirmProviderContact(ProviderInfo info)
        {
            if (info == null) return false;
            if (SettingsManager.Instance.Settings.Privacy !=
                    PrivacyMode.AskBeforeSending)
                return true;
            if (info.Kind == ProviderKind.Local) return true;
            if ((info.Id == "custom" || info.Id == "agentrouter") &&
                AiGateway.Adapters.CustomOpenAiCompatibleAdapter
                    .IsLoopbackEndpoint(CustomBaseUrlBox.Text))
                return true;
            var result = OmnixDialogs.ConfirmCloudSend(
                info.DisplayName ?? info.Id, null,
                "S.Privacy.ProbeConfirmText");
            bool allowed = result != null && result.Item1;
            RuntimeDiagnosticJournal.Settings(
                "settings_provider_contact",
                allowed ? "approved" : "declined", null,
                "provider=" + SettingsInput.SafeMonitorToken(info.Id));
            if (!allowed)
            {
                TestResultText.Text =
                    Localization.Strings.T("S.Privacy.ProbeDeclined");
                TestResultText.SetResourceReference(
                    TextBlock.ForegroundProperty, "B.Danger");
            }
            return allowed;
        }

        private async Task OnLoadModelsCore()
        {
            var gateway = Gateway;
            if (gateway == null) return;
            var info = ProviderCombo.SelectedItem as ProviderInfo;
            if (info == null) return;
            if (!ConfirmProviderContact(info)) return;

            TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.ForegroundDim");
            _lastTestWorking = null; TestResultText.Text = "";
            // Transient probe of the displayed fields: nothing is
            // committed to settings before (or by) the result.
            string current = EffectiveModelId;
            var operation = BeginProviderOperation(25);
            try
            {
                var detectCredentials = BuildTransientCredentials(info);
                var connection = await ProviderDiagnostics.DetectModelsAsync(
                    info.Id, detectCredentials, operation.Token);
                if (!ReferenceEquals(_providerOperation, operation)) return;

                if (connection.State == ConnectionTestState.Connected)
                {
                    _catalogFingerprint = TransientCatalogFingerprint(
                        info, detectCredentials);
                    _discoveredModels.Clear();
                    _discoveredModels.AddRange(connection.DiscoveredModels);
                    _modelVerification.Clear();
                    foreach (var row in ModelTestPipeline.UnknownResults(_discoveredModels))
                        _modelVerification[row.ModelId] = row;
                    if (!string.IsNullOrWhiteSpace(current) &&
                        !_modelVerification.ContainsKey(current))
                        _modelVerification[current] = new ModelVerificationResult
                        {
                            ModelId = current,
                            State = ModelVerificationState.Unknown
                        };
                    RefreshModelOptions(EffectiveModelId);
                    RenderModelList();
                    TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.Success");
                    // "33 models" style (Ali), but never "1 models".
                    // Count DISCOVERED models only: the typed-but-
                    // undiscovered current model injected above is
                    // not a discovered model.
                    int discoveredCount = _discoveredModels
                        .Where(m => !string.IsNullOrWhiteSpace(m))
                        .Distinct(StringComparer.Ordinal).Count();
                    TestResultText.Text = discoveredCount == 1
                        ? Localization.Strings.T("S.Settings.ModelFound")
                        : string.Format(
                            Localization.Strings.T("S.Settings.ModelsFound"),
                            Localization.BidiText.FormatCount(
                                discoveredCount, PersianUi));
                    return;
                }

                if (!connection.ListingUnsupported)
                {
                    // Auth/payment/rate/network failure: prior
                    // discovered/Working rows were measured under
                    // credentials that just failed; keeping them
                    // selectable presented a stale catalog as live.
                    _catalogFingerprint = null;
                    _discoveredModels.Clear();
                    _modelVerification.Clear();
                    _lastTestWorking = null;
                }
                // Listing unsupported / empty / rejected: keep typed model.
                if (!string.IsNullOrWhiteSpace(current) &&
                    !_modelVerification.ContainsKey(current))
                {
                    _modelVerification[current] = new ModelVerificationResult
                    {
                        ModelId = current,
                        State = ModelVerificationState.Unknown
                    };
                    RenderModelList();
                }
                RefreshModelOptions(EffectiveModelId);
                TestResultText.SetResourceReference(TextBlock.ForegroundProperty,
                    connection.ListingUnsupported ? "B.ForegroundDim" : "B.Danger");
                // Empty/unsupported catalog is said honestly, never
                // blank: a silent Detect read as "nothing happened"
                // and the typed model stays testable/selectable.
                TestResultText.Text = connection.ListingUnsupported
                    ? Localization.Strings.T("S.Settings.NoModelsListed")
                    : string.Format(
                        Localization.Strings.T("S.Settings.LoadingModelsFailed"),
                        connection.HttpStatus.HasValue
                            ? connection.HttpStatus.Value.ToString()
                            : ConnectionStateLabel(connection.State));
            }
            catch (OperationCanceledException)
            {
                if (ReferenceEquals(_providerOperation, operation))
                    TestResultText.Text = Localization.Strings.T("S.Settings.DiscoveryTimeout");
            }
            catch (OmnixException ex)
            {
                // Localized validation detail (e.g. Cloudflare account
                // id shape), like Test: the generic catch below showed
                // only the exception type name.
                Logger.Error("ui", "LoadModels failed", ex);
                if (ReferenceEquals(_providerOperation, operation))
                {
                    TestResultText.Text = ErrorPresenter.Format(ex);
                    TestResultText.SetResourceReference(
                        TextBlock.ForegroundProperty, "B.Danger");
                }
            }
            catch (Exception ex)
            {
                Logger.Error("ui", "LoadModels failed", ex);
                if (ReferenceEquals(_providerOperation, operation))
                    TestResultText.Text = string.Format(Localization.Strings.T("S.Settings.LoadingModelsFailed"),
                    ex.GetType().Name);
            }
            finally
            {
                EndProviderOperation(operation);
                // Rows render disabled while an operation runs;
                // re-render so they are selectable again afterwards.
                RenderModelList();
            }
        }

        private async void OnTestModels(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_test_models");
            try { await OfficeUi.RunAsync(Dispatcher, OnTestModelsCore); }
            catch (Exception ex) { Logger.Error("ui", "Settings operation failed", ex); }
        }

        // The one test action: connection/catalog, then exactly one small
        // probe for the selected model and every detected model (the
        // selected model is inside that set once, never retested, and
        // never auto-switched). Every model is listed below as Working /
        // Text only / Not working with a reason; the user then selects a
        // working one. Stop keeps finished results.
        private async Task OnTestModelsCore()
        {
            var gateway = Gateway;
            if (gateway == null) return;
            var info = ProviderCombo.SelectedItem as ProviderInfo;
            if (info == null) return;

            if (!ConfirmProviderContact(info)) return;
            string selected = EffectiveModelId;
            if (_discoveredModels.Count == 0 && string.IsNullOrWhiteSpace(selected))
            {
                TestResultText.Text = Localization.Strings.T("S.Settings.SelectModelFirst");
                TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.Danger");
                return;
            }

            // Transient probe of the displayed fields: nothing is
            // committed to settings before (or by) the result; the
            // user then explicitly selects a working model.
            // Bounded pipeline: at most 100 models, 3 at a time, 15 s each.
            var operation = BeginProviderOperation(600);
            TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.ForegroundDim");
            _lastTestWorking = null; TestResultText.Text = "";

            try
            {
                var credentials = BuildTransientCredentials(info);
                var run = await ProviderDiagnostics.TestModelsAsync(
                    info.Id,
                    credentials,
                    _discoveredModels.ToList(),
                    selected,
                    (candidates, connection) =>
                    {
                        if (Dispatcher.HasShutdownStarted) return;
                        try
                        {
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                if (!ReferenceEquals(_providerOperation, operation)) return;
                                // Models the connection step just listed join
                                // the selector; selection itself is preserved.
                                foreach (string id in connection.DiscoveredModels)
                                    if (!_discoveredModels.Contains(id))
                                        _discoveredModels.Add(id);
                                // Keep the whole catalog browsable:
                                // only candidates flip to Testing,
                                // models past the test cap stay as
                                // Unknown rows instead of vanishing.
                                var mergedRows =
                                    ModelTestPipeline.MergeTestRows(
                                        _modelVerification,
                                        _discoveredModels, candidates);
                                _modelVerification.Clear();
                                foreach (var row in mergedRows)
                                    _modelVerification[row.Key] = row.Value;
                                RefreshModelOptions(EffectiveModelId);
                                RenderModelList();
                                _lastTestWorking = null; TestResultText.Text = "";
                            }));
                        }
                        catch (InvalidOperationException) { }
                    },
                    (result, completed, total) =>
                    {
                        if (result == null || string.IsNullOrEmpty(result.ModelId)) return;
                        if (Dispatcher.HasShutdownStarted) return;
                        try
                        {
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                if (!ReferenceEquals(_providerOperation, operation)) return;
                                _modelVerification[result.ModelId] = result;
                                // Coalesce: rebuilding up to 500 rows
                                // per result made a 100-model test
                                // O(n^2) row constructions on the UI
                                // thread. Final render stays immediate.
                                ScheduleRenderModelList();
                            }));
                        }
                        catch (InvalidOperationException) { }
                    },
                    operation.Token);

                if (!ReferenceEquals(_providerOperation, operation)) return;
                _catalogFingerprint = TransientCatalogFingerprint(
                    info, credentials);
                foreach (var result in run.Results) _modelVerification[result.ModelId] = result;
                RenderModelList();

                int working = run.Results.Count(x => x.Working);
                int textOnly = run.Results.Count(x => x.State == ModelVerificationState.TextOnly);
                _lastTestWorking = working;
                _lastTestTotal = run.Results.Count;
                _lastTestDetected = run.Truncated
                    ? run.DetectedCount : 0;
                _lastTestTextOnly = textOnly;
                _lastTestNotTested = run.UntestedCount;
                _lastTestNotProbed = run.NotProbedCount;
                _lastTestCached = run.CachedCount;
                RenderTestSummary();
                TestResultText.SetResourceReference(TextBlock.ForegroundProperty,
                    working > 0 ? "B.Success" :
                    textOnly > 0 || run.Cancelled ? "B.ForegroundDim" : "B.Danger");
                // Selection preserved exactly; user picks a working model.
                // A row selected DURING the run wins over the pre-test
                // capture: refreshing with the stale capture reverted
                // the display (and a later Save wrote the old model).
                RefreshModelOptions(EffectiveModelId);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                Logger.Error("ui", "Model testing failed", ex);
                if (ReferenceEquals(_providerOperation, operation))
                {
                    TestResultText.Text = ErrorPresenter.Format(ex);
                    TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.Danger");
                }
            }
            catch (OperationCanceledException)
            {
                if (ReferenceEquals(_providerOperation, operation))
                {
                    _lastTestWorking = null; TestResultText.Text = "";
                    TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.ForegroundDim");
                    RenderModelList();
                }
            }
            finally
            {
                EndProviderOperation(operation);
                RenderModelList();
            }
        }

        private void RefreshModelOptions(string current)
        {
            var settings = SettingsManager.Instance.Settings;
            List<string> saved;
            IEnumerable<string> source = Enumerable.Empty<string>();
            if (settings.SavedModels != null && settings.SavedModels.TryGetValue(_displayedProviderId ?? "", out saved))
                source = saved;

            // No selection yet (fresh provider, cleared default, last
            // kept model removed): the selector shows only "Custom
            // model" with the manual box, never a provider default.
            // A real user selection/typed model is preserved exactly.
            string selected = (current ?? "").Trim();
            bool custom = selected.Length == 0 || IsCustomModelItem(selected);
            var options = new[] { CustomModelLabel }
                .Concat(ModelTestPipeline.ModelOptions(
                    source, custom ? "" : selected))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            _syncingModel = true;
            try
            {
                ModelCombo.ItemsSource = options;
                ModelCombo.Text = custom ? CustomModelLabel : selected;
                // Clear any stale manual entry so EffectiveModelId can
                // never resurrect a model the user did not just type.
                ManualModelBox.Text = "";
                ManualModelBox.Visibility = custom
                    ? Visibility.Visible : Visibility.Collapsed;
            }
            finally { _syncingModel = false; }
        }

        private void ClearModelSearch()
        {
            // A query typed for one provider/catalog must not
            // silently filter the next provider's list to empty.
            if (ModelSearchBox != null && ModelSearchBox.Text.Length > 0)
                ModelSearchBox.Text = "";
            if (ModelSearchBox != null)
                ModelSearchBox.Visibility = Visibility.Collapsed;
        }

        private void OnModelSearchChanged(object sender,
            TextChangedEventArgs e)
        {
            // Filter-then-cap lives in VisibleModelRows; typing
            // re-renders the bounded page from the full catalog.
            RenderModelList();
        }

        // Per-result renders during a model test rebuilt the whole
        // list for every result; coalesce bursts into one render.
        private void ScheduleRenderModelList()
        {
            if (_renderModelListTimer == null)
            {
                _renderModelListTimer =
                    new System.Windows.Threading.DispatcherTimer
                    {
                        Interval = TimeSpan.FromMilliseconds(250)
                    };
                _renderModelListTimer.Tick += (sender, args) =>
                {
                    _renderModelListTimer.Stop();
                    RenderModelList();
                };
            }
            _renderModelListTimer.Stop();
            _renderModelListTimer.Start();
        }

        private void RenderModelList()
        {
            if (_modelRenderCapProvider != _displayedProviderId)
            {
                _modelRenderCapProvider = _displayedProviderId;
                _modelRenderCap = 500;
            }
            var settingsForRows = SettingsManager.Instance.Settings;
            List<string> keptForRows;
            if (settingsForRows.SavedModels == null ||
                !settingsForRows.SavedModels.TryGetValue(
                    _displayedProviderId ?? "", out keptForRows))
                keptForRows = new List<string>();
            int hiddenCount;
            var ordered = ModelTestPipeline.VisibleModelRows(
                _modelVerification.Values,
                ModelSearchBox == null ? "" : ModelSearchBox.Text,
                EffectiveModelId, keptForRows, _modelRenderCap, out hiddenCount);
            VerifiedModelsPanel.Children.Clear();
            foreach (var result in ordered)
            {
                var captured = result;
                bool selectable = result.Working ||
                    result.State == ModelVerificationState.TextOnly ||
                    result.State == ModelVerificationState.Unknown;
                bool finalNotWorking = result.IsFinal && !result.Working &&
                    result.State != ModelVerificationState.TextOnly;
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var nameColumn = new StackPanel { Orientation = Orientation.Vertical };
                // Rows are not selectable/keepable while Detect/Test
                // runs: a mid-test selection was committed to settings
                // then visually reverted when the run finished.
                bool operationRunning = _providerOperation != null;
                var keep = new CheckBox { VerticalAlignment = VerticalAlignment.Center, IsEnabled = !operationRunning,
                    MinHeight = 24, MinWidth = 24,
                    ToolTip = Localization.Strings.T("S.Settings.KeepModel"), Margin = new Thickness(3, 0, 3, 0) };
                System.Windows.Automation.AutomationProperties.SetName(keep,
                    Localization.Strings.T("S.Settings.KeepModel") + " " + result.ModelId);
                var settings = SettingsManager.Instance.Settings;
                List<string> saved;
                keep.IsChecked = settings.SavedModels != null &&
                    settings.SavedModels.TryGetValue(_displayedProviderId ?? "", out saved) && saved.Contains(result.ModelId);
                keep.IsEnabled = !operationRunning &&
                    (!finalNotWorking || keep.IsChecked == true);
                keep.Checked += (sender, args) =>
                {
                    RuntimeDiagnosticJournal.Settings("settings_model_keep",
                        "kept", null, "model=" +
                        SettingsInput.SafeMonitorToken(captured.ModelId));
                    RememberModel(captured.ModelId, true);
                };
                keep.Unchecked += (sender, args) =>
                {
                    RuntimeDiagnosticJournal.Settings("settings_model_keep",
                        "unkept", null, "model=" +
                        SettingsInput.SafeMonitorToken(captured.ModelId));
                    RememberModel(captured.ModelId, false);
                };
                var select = new Button { IsEnabled = selectable && !operationRunning,
                    ToolTip = result.ModelId,
                    Content = new TextBlock { Text = result.ModelId,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        FlowDirection = FlowDirection.LeftToRight },
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    FlowDirection = FlowDirection.LeftToRight,
                    Padding = new Thickness(7, 2, 7, 3),
                    Margin = new Thickness(0, 2, 0, 2) };
                System.Windows.Automation.AutomationProperties.SetName(select,
                    string.IsNullOrEmpty(ModelRowStateText(result))
                        ? result.ModelId
                        : result.ModelId + " — " + ModelRowStateText(result));
                FlatButton.Apply(select);
                select.SetResourceReference(Control.ForegroundProperty, "B.Foreground");
                select.SetResourceReference(Control.BackgroundProperty, "B.Surface");
                select.SetResourceReference(Control.BorderBrushProperty, "B.Border");
                select.Click += (sender, args) =>
                {
                    RuntimeDiagnosticJournal.Settings("settings_model_selected",
                        captured.Working ? "working" : "selected", null,
                        "provider=" + SettingsInput.SafeMonitorToken(
                            _displayedProviderId) +
                        "; model=" + SettingsInput.SafeMonitorToken(
                            captured.ModelId));
                    // Selection first, then persistence: RememberModel
                    // snapshots settings immediately, so assigning the
                    // combo last persisted the OLD model.
                    ModelCombo.Text = captured.ModelId;
                    ManualModelBox.Visibility = Visibility.Collapsed;
                    keep.IsChecked = true;
                    RememberModel(captured.ModelId, true, true);
                };
                Grid.SetColumn(keep, 0);
                row.Children.Add(keep);
                Grid.SetColumn(nameColumn, 1);
                nameColumn.Children.Add(select);
                string stateText = ModelRowStateText(result);
                var state = new TextBlock { Text = stateText,
                    Visibility = stateText.Length == 0 ? Visibility.Collapsed : Visibility.Visible,
                    Margin = new Thickness(7, 0, 7, 2), FontSize = 12.5 };
                state.SetResourceReference(TextBlock.ForegroundProperty,
                    result.Working ? "B.Success"
                    : result.State == ModelVerificationState.TextOnly ||
                      result.State == ModelVerificationState.Unknown ||
                      result.State == ModelVerificationState.Testing ||
                      result.State == ModelVerificationState.Cancelled
                        ? "B.ForegroundDim" : "B.Danger");
                nameColumn.Children.Add(state);
                row.Children.Add(nameColumn);
                VerifiedModelsPanel.Children.Add(row);
            }
            // Honest display cap: filtered rows past the page exist
            // but are not rendered; say how many are hidden instead
            // of silently truncating, and offer Show-more so rows
            // past the cap stay reachable for keep/select. Search
            // reaches every row.
            if (hiddenCount > 0)
            {
                var more = new TextBlock
                {
                    Text = string.Format(
                        Localization.Strings.T(
                            "S.Settings.MoreModelsNotShown"),
                        Localization.BidiText.FormatCount(
                            hiddenCount, PersianUi)),
                    Margin = new Thickness(7, 4, 7, 4),
                    FontSize = 12.5
                };
                more.SetResourceReference(TextBlock.ForegroundProperty,
                    "B.ForegroundDim");
                VerifiedModelsPanel.Children.Add(more);
                int showNext = Math.Min(500, hiddenCount);
                string showLabel = string.Format(
                    Localization.Strings.T(
                        "S.Settings.ModelsShowMore"),
                    Localization.BidiText.FormatCount(
                        showNext, PersianUi));
                var showMore = new Button
                {
                    Content = showLabel,
                    Margin = new Thickness(7, 2, 7, 6),
                    Padding = new Thickness(10, 4, 10, 4),
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                System.Windows.Automation.AutomationProperties
                    .SetName(showMore, showLabel);
                showMore.Click += (sender, args) =>
                {
                    RuntimeDiagnosticJournal.Settings(
                        "settings_models_show_more", "shown", null,
                        "cap=" + (_modelRenderCap + 500));
                    _modelRenderCap += 500;
                    RenderModelList();
                };
                VerifiedModelsPanel.Children.Add(showMore);
            }
            bool hasCatalog = _modelVerification.Count > 0;
            if (hasCatalog && ordered.Count == 0)
            {
                var none = new TextBlock
                {
                    Text = Localization.Strings.T(
                        "S.Settings.NoModelsMatchSearch"),
                    Margin = new Thickness(7, 4, 7, 4),
                    FontSize = 12.5
                };
                none.SetResourceReference(TextBlock.ForegroundProperty,
                    "B.ForegroundDim");
                VerifiedModelsPanel.Children.Add(none);
            }
            ModelVerificationScroll.Visibility = hasCatalog
                ? Visibility.Visible : Visibility.Collapsed;
            if (ModelSearchBox != null)
                ModelSearchBox.Visibility = hasCatalog
                    ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RememberModel(string model, bool keep, bool select = false)
        {
            if (string.IsNullOrEmpty(_displayedProviderId) ||
                string.IsNullOrEmpty(model)) return;
            var settings = SettingsManager.Instance.Settings;
            if (settings.SavedModels == null) settings.SavedModels = new Dictionary<string, List<string>>();
            List<string> models;
            if (!settings.SavedModels.TryGetValue(_displayedProviderId, out models))
                settings.SavedModels[_displayedProviderId] = models = new List<string>();
            // Kept-list cap is enforced on save (ClampLimits); the
            // 501st keep used to append here, show checked, then be
            // silently dropped by that save. Refuse it honestly
            // with the same constant. Case-insensitive membership
            // matches NormalizeSavedModels, which would otherwise
            // drop a case-variant duplicate just as silently.
            bool alreadyKept = models.Any(m => string.Equals(m, model,
                StringComparison.OrdinalIgnoreCase));
            bool refusedKeep = false;
            if (keep && !alreadyKept &&
                models.Count >= OmnixSettings.MaxSavedModelsPerProvider)
            {
                TestResultText.Text = UiDigits(string.Format(
                    Localization.Strings.T("S.Settings.KeptModelsFull"),
                    OmnixSettings.MaxSavedModelsPerProvider));
                TestResultText.SetResourceReference(
                    TextBlock.ForegroundProperty, "B.Danger");
                if (!select)
                {
                    RenderModelList(); // uncheck the refused row
                    return;
                }
                // Explicit select still commits below (never
                // auto-switch, never block the user's pick); only
                // keeping is refused, and the message says so.
                refusedKeep = true;
            }
            if (keep && !alreadyKept && !refusedKeep &&
                models.Count < OmnixSettings.MaxSavedModelsPerProvider)
                models.Add(model);
            if (!keep) models.RemoveAll(m => string.Equals(m, model,
                StringComparison.OrdinalIgnoreCase));
            string current = EffectiveModelId;
            if (select) current = model;
            // No automatic model switching (Ali): keeping a model
            // does not select it, and unkeeping the selected model
            // clears the selection instead of substituting the first
            // kept model (which may not even work).
            if (!keep && string.Equals(current, model, StringComparison.Ordinal))
                current = "";
            if (settings.Models == null)
                settings.Models = new Dictionary<string, string>();
            string storedSelected;
            settings.Models.TryGetValue(_displayedProviderId,
                out storedSelected);
            // Keep/unkeep only edits the kept list: it never selects
            // a model (no preselect when none was chosen, no fallback
            // to the first kept model) and never commits the merely
            // displayed model. Only an explicit select commits the
            // active provider/model; unkeeping the stored selection
            // clears it instead of silently substituting another.
            if (select)
            {
                // Commit the displayed key/endpoint/account the model
                // was tested with BEFORE selecting it: previously only
                // provider/model committed, so chat silently used the
                // old saved host/key with the new model. A failed key
                // persist aborts the selection.
                if (!SaveDisplayedProviderFields())
                {
                    TestResultText.Text = Localization.Strings.T(
                        "S.Settings.SaveFailed");
                    TestResultText.SetResourceReference(
                        TextBlock.ForegroundProperty, "B.Danger");
                    return;
                }
                current = model;
                settings.Models[_displayedProviderId] = model;
                settings.PendingProviderId = null;
                settings.PendingModel = null;
                settings.SelectedProviderId = _displayedProviderId;
                var customConfig = settings.EndpointConfig(_displayedProviderId);
                if (customConfig != null && (_displayedProviderId == "custom" ||
                        _displayedProviderId == "agentrouter"))
                {
                    if (!string.Equals(customConfig.Model, model,
                            StringComparison.Ordinal))
                        customConfig.SupportsVision = null;
                    customConfig.Model = model;
                }
                // The committed credentials are now the catalog's
                // measured set; keep its fingerprint in sync.
                if (_catalogFingerprint != null)
                    _catalogFingerprint =
                        StoredCatalogFingerprint(_displayedProviderId);
            }
            else if (!keep && string.Equals(storedSelected, model,
                         StringComparison.Ordinal))
            {
                settings.Models[_displayedProviderId] = "";
                current = "";
            }
            SettingsManager.Instance.QueueSave();
            RefreshModelOptions(current);
            // Checkbox must not claim kept when keeping was refused.
            if (refusedKeep) RenderModelList();
        }

        private async void OnProbeLocal(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_probe_local");
            try { await OfficeUi.RunAsync(Dispatcher, OnProbeLocalCore); }
            catch (Exception ex) { Logger.Error("ui", "Settings operation failed", ex); }
        }

        private async Task OnProbeLocalCore()
        {
            var gateway = Gateway;
            if (gateway == null) return;
            if (_probeBusy || _chatBusy || _providerBusy) return;
            _probeBusy = true;
            ApplySettingsBusy();
            LocalStatusText.Text = Localization.Strings.T("S.Settings.ProbingLocal");
            var probeWatch = Stopwatch.StartNew();
            RuntimeDiagnosticJournal.Settings("probe_local", "start", null, null);
            try
            {
                try
                {
                    await gateway.ProbeLocalAsync();
                    RuntimeDiagnosticJournal.Settings("probe_local", "complete",
                        probeWatch.ElapsedMilliseconds, null);
                }
                catch (Exception ex)
                {
                    RuntimeDiagnosticJournal.Settings("probe_local", "failed",
                        probeWatch.ElapsedMilliseconds,
                        "errorType=" + ex.GetType().Name);
                    Logger.Error("ui", "Local provider probe failed", ex);
                }
                UpdateLocalStatusText();
            }
            finally { _probeBusy = false; ApplySettingsBusy(); }
        }

        private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            var item = LanguageCombo.SelectedItem as ComboBoxItem;
            if (item == null) return;
            string lang = item.Tag as string ?? "en";
            RuntimeDiagnosticJournal.Settings("settings_language_changed",
                "selected", null, "language=" + lang);
            var settings = SettingsManager.Instance.Settings;
            settings.UiLanguage = lang;
            SettingsManager.Instance.QueueSave(); // routine toggle
            var info = ProviderCombo.SelectedItem as ProviderInfo;
            if (info != null) UpdateProviderUi(info); // optional-key label follows language
            if (_controller != null) _controller.ApplyLanguage(lang);
            else Localization.Strings.SetCurrentLanguage(lang); // harness/no-controller: ribbon + dialogs still follow
        }

        private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            var item = ThemeCombo.SelectedItem as ComboBoxItem;
            if (item == null) return;
            if (ThemeCombo.SelectedIndex < 0) return;
            var settings = SettingsManager.Instance.Settings;
            settings.Theme = (ThemeMode)ThemeCombo.SelectedIndex;
            RuntimeDiagnosticJournal.Settings("settings_theme_changed",
                "selected", null, "theme=" + settings.Theme);
            SettingsManager.Instance.QueueSave(); // routine toggle
            Theming.ThemeManager.Instance.ApplyTo(ParentWorkspace());
            Theming.ThemeManager.Instance.NotifySettingsChanged();
        }

        private System.Windows.FrameworkElement ParentWorkspace()
        {
            DependencyObject d = this;
            while (d != null && !(d is WorkspaceView)) d = System.Windows.Media.VisualTreeHelper.GetParent(d);
            return d as WorkspaceView;
        }

        private void OnCancelTest(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_cancel_test");
            CancelProviderOperation();
            // Stop keeps finished results: rows still marked Testing
            // become Cancelled instead of staying Testing forever
            // (the cancelled pipeline's callbacks bail on the nulled
            // operation, so nothing else would ever update them).
            foreach (string id in _modelVerification.Keys.ToList())
            {
                var row = _modelVerification[id];
                if (row.State == ModelVerificationState.Testing)
                    _modelVerification[id] = new ModelVerificationResult
                    {
                        ModelId = row.ModelId,
                        State = ModelVerificationState.Cancelled,
                        HttpStatus = row.HttpStatus
                    };
            }
            RenderModelList();
            _lastTestWorking = null; TestResultText.Text = "";
        }

        private void OnSave(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_save");
            // If another host changed settings since this page loaded, the
            // controls are stale: refresh them (event handler) and let the
            // user review/re-apply instead of silently clobbering the
            // other host's provider/privacy/key changes.
            bool remoteChanged;
            if (!TryReloadSettings("save", out remoteChanged))
            {
                RuntimeDiagnosticJournal.Settings("settings_save",
                    "reload_failed", null, null);
                TestResultText.Text = Localization.Strings.T(
                    "S.Settings.SaveFailed");
                return;
            }
            if (remoteChanged)
            {
                RuntimeDiagnosticJournal.Settings("settings_save",
                    "remote_changed", null, null);
                RefreshFromExternalChange();
                TestResultText.Text = Localization.Strings.T("S.Settings.ChangedElsewhere");
                return;
            }
            if (!SaveProviderFields())
            {
                TestResultText.Text =
                    Localization.Strings.T("S.Settings.SaveFailed");
                return;
            }
            SaveGeneralFields();
            SettingsManager.Instance.SaveExplicit();
            if (!SettingsManager.Instance.LastSaveSucceeded)
            {
                RuntimeDiagnosticJournal.Settings("settings_save",
                    "failed", null,
                    "provider=" + SettingsInput.SafeMonitorToken(_displayedProviderId));
                TestResultText.Text = Localization.Strings.T("S.Settings.SaveFailed");
                return;
            }
            RuntimeDiagnosticJournal.Settings("settings_save", "saved", null,
                "provider=" + SettingsInput.SafeMonitorToken(
                    _displayedProviderId) +
                "; model=" + SettingsInput.SafeMonitorToken(
                    EffectiveModelId) +
                "; privacy=" + SettingsManager.Instance.Settings.Privacy +
                "; language=" + SettingsManager.Instance.Settings.UiLanguage +
                "; theme=" + SettingsManager.Instance.Settings.Theme);
            if (_controller != null) _controller.SaveSettingsFromUi();
            var workspace = ParentWorkspace() as WorkspaceView;
            if (workspace != null) workspace.ShowChatTab();
            var info = ProviderCombo.SelectedItem as ProviderInfo;
            if (info != null) UpdateProviderUi(info);
        }

        private bool SaveProviderFields()
        {
            var info = ProviderCombo.SelectedItem as ProviderInfo;
            var settings = SettingsManager.Instance.Settings;

            bool keyOk = SaveDisplayedProviderFields();
            if (!keyOk)
            {
                // Rejected key: nothing from this save commits.
                // Previously provider/model were written to disk
                // under the "Save failed" message.
                return false;
            }
            if (info != null) settings.SelectedProviderId = info.Id;
            // An explicit Settings save of the displayed provider/
            // model wins over a stale pending model-requested switch:
            // without this, the next chat request silently overrode
            // the choice the user had just saved here.
            settings.PendingProviderId = null;
            settings.PendingModel = null;
            SettingsManager.Instance.Save();
            return keyOk;
        }

        private bool SaveDisplayedProviderFields()
        {
            if (string.IsNullOrEmpty(_displayedProviderId)) return true;
            // Validate the typed key BEFORE mutating any setting:
            // a rejected key must not leave the new endpoint/model
            // committed under a failure message.
            if (!_loading &&
                !SettingsManager.IsApiKeyAcceptable(
                    (CurrentApiKey ?? "").Trim()))
            {
                TestResultText.Text =
                    Localization.Strings.T("S.Settings.SaveFailed");
                return false;
            }
            var settings = SettingsManager.Instance.Settings;

            var customConfig = settings.EndpointConfig(_displayedProviderId);
            if (customConfig != null && (_displayedProviderId == "custom" || _displayedProviderId == "agentrouter"))
            {
                string apiType = CustomApiTypeCombo.SelectedIndex == 1 ? "Anthropic" : CustomApiTypeCombo.SelectedIndex == 2 ? "Gemini" : "OpenAI";
                if (!string.Equals(customConfig.ApiType, apiType, StringComparison.Ordinal) ||
                    !string.Equals((CurrentApiKey ?? "").Trim(),
                        (_loadedApiKey ?? "").Trim(),
                        StringComparison.Ordinal) ||
                    !string.Equals(customConfig.BaseUrl, CustomBaseUrlBox.Text.Trim(), StringComparison.Ordinal) ||
                    (!string.Equals(customConfig.Model, EffectiveModelId, StringComparison.Ordinal)))
                    customConfig.SupportsVision = null;
                customConfig.ApiType = apiType;
                customConfig.Name = CustomNameBox.Text.Trim();
                customConfig.BaseUrl = CustomBaseUrlBox.Text.Trim();
                customConfig.Model = EffectiveModelId;
            }

            if (_displayedProviderId == "cloudflare") settings.CloudflareAccountId = CloudflareAccountBox.Text.Trim();
            if (settings.Models == null) settings.Models = new Dictionary<string, string>();
            settings.Models[_displayedProviderId] = EffectiveModelId;
            return PersistApiKey();
        }

        private static bool LocalFlagEnabled(OmnixSettings settings,
            FeatureFlag flag)
        {
            bool value;
            return settings == null ||
                settings.FeatureFlagOverrides == null ||
                !settings.FeatureFlagOverrides.TryGetValue(
                    FeatureFlagRegistry.Key(flag), out value) || value;
        }

        private static void SetFlagOverride(OmnixSettings settings,
            FeatureFlag flag, bool enabled)
        {
            string key = FeatureFlagRegistry.Key(flag);
            if (enabled) settings.FeatureFlagOverrides.Remove(key);
            else settings.FeatureFlagOverrides[key] = false;
        }

        private void SaveGeneralFields()
        {
            var settings = SettingsManager.Instance.Settings;
            var previousPrivacy = settings.Privacy;

            if (PrivacyLocalOnly.IsChecked == true) settings.Privacy = PrivacyMode.LocalOnly;
            else if (PrivacyCloudAllowed.IsChecked == true) settings.Privacy = PrivacyMode.CloudAllowed;
            else settings.Privacy = PrivacyMode.AskBeforeSending;
            // Manual privacy choice supersedes a deferred
            // model-proposed loosening (round-trip resurrection).
            settings.PendingPrivacy = null;
            settings.PendingPrivacyFrom = null;

            settings.ExecutionTeachingMode = TeachingModeCheck.IsChecked == true;
            settings.MonitorFullChatText = MonitorFullChatCheck.IsChecked == true;
            // Kill switches: store only explicit OFF (and explicit ON
            // only where it overrides a remote disable is left to the
            // registry precedence; a checked box = no local override,
            // so defaults/remote rules apply unchanged).
            if (settings.FeatureFlagOverrides == null)
                settings.FeatureFlagOverrides =
                    new Dictionary<string, bool>(
                        StringComparer.OrdinalIgnoreCase);
            SetFlagOverride(settings, FeatureFlag.DeterministicBuild,
                FlagDeterministicBuildCheck.IsChecked == true);
            SetFlagOverride(settings, FeatureFlag.DualMonitorExport,
                FlagDualMonitorExportCheck.IsChecked == true);
            SetFlagOverride(settings, FeatureFlag.AutoUpdateInstall,
                FlagAutoUpdateInstallCheck.IsChecked == true);
            settings.UpdateChannelName =
                UpdateChannelCombo.SelectedIndex == 1
                    ? "canary" : "stable";
            settings.ExecutionStepDelayMs = SettingsInput.ExecutionDelayForSave(
                VisibleStepsCheck.IsChecked == true, settings.ExecutionTeachingMode,
                (int)StepDelaySlider.Value, settings.ExecutionStepDelayMs,
                _loadedStepDelaySliderValue >= 0 &&
                    StepDelaySlider.Value == _loadedStepDelaySliderValue);
            settings.VisionOverride = VisionCombo.SelectedIndex == 1
                ? Tools.VisionOverride.Yes
                : VisionCombo.SelectedIndex == 2
                    ? Tools.VisionOverride.No
                    : Tools.VisionOverride.Auto;
            settings.BusinessLocale = SettingsInput.NormalizeBusinessLocale(BusinessLocaleBox.Text);
            if (settings.StandingInstructions == null)
                settings.StandingInstructions =
                    new System.Collections.Generic.Dictionary<string, string>();
            Agent.StandingInstructions.Set(settings.StandingInstructions,
                "Excel", StandingExcelBox.Text);
            Agent.StandingInstructions.Set(settings.StandingInstructions,
                "Word", StandingWordBox.Text);
            Agent.StandingInstructions.Set(settings.StandingInstructions,
                "PowerPoint", StandingPowerPointBox.Text);
            settings.PreferLocalWhenAvailable = PreferLocalCheck.IsChecked == true;

            settings.HistoryMaxMessages = SettingsInput.ParseHistoryLimit(
                MaxMessagesBox.Text, settings.HistoryMaxMessages,
                SettingsInput.MinHistoryMessages, SettingsInput.MaxHistoryMessages);
            settings.HistoryMaxAgeDays = SettingsInput.ParseHistoryLimit(
                MaxDaysBox.Text, settings.HistoryMaxAgeDays,
                SettingsInput.MinHistoryDays, SettingsInput.MaxHistoryDays);

            var gateway = Gateway;
            if (gateway != null && previousPrivacy != settings.Privacy) gateway.Privacy.ResetSession();
        }
    }
}
