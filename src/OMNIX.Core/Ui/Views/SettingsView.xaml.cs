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
        private string _displayedProviderId;
        private CancellationTokenSource _providerOperation;
        private readonly List<string> _discoveredModels = new List<string>();
        private readonly Dictionary<string, ModelVerificationResult> _modelVerification =
            new Dictionary<string, ModelVerificationResult>(StringComparer.Ordinal);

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
            System.ComponentModel.DependencyPropertyDescriptor
                .FromProperty(TextBlock.TextProperty, typeof(TextBlock))
                .AddValueChanged(TestResultText, (sender, args) =>
                    TestResultText.Visibility =
                        string.IsNullOrWhiteSpace(TestResultText.Text)
                            ? Visibility.Collapsed : Visibility.Visible);
            TestResultText.Visibility = Visibility.Collapsed;
            Unloaded += (sender, args) => CancelProviderOperation();
            ApiKeyBox.PasswordChanged += (sender, args) =>
            {
                if (!_syncingApiKey) InvalidateVerification();
            };
            ApiKeyPlainBox.TextChanged += (sender, args) =>
            {
                if (!_syncingApiKey) InvalidateVerification();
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
            _discoveredModels.Clear();
            _modelVerification.Clear();
            VerifiedModelsPanel.Children.Clear();
            ModelVerificationScroll.Visibility = Visibility.Collapsed;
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
                UpdateApiKeyEyeLabel();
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
                    ApiKeyPlainBox.Focus();
                    ApiKeyPlainBox.CaretIndex = ApiKeyPlainBox.Text.Length;
                }
                else
                {
                    ApiKeyBox.Password = ApiKeyPlainBox.Text;
                    ApiKeyPlainBox.Text = "";
                    ApiKeyPlainBox.Visibility = Visibility.Collapsed;
                    ApiKeyBox.Visibility = Visibility.Visible;
                    _apiKeyVisible = false;
                    ApiKeyBox.Focus();
                }
                UpdateApiKeyEyeLabel();
            }
            finally { _syncingApiKey = false; }
        }

        private void PersistApiKey()
        {
            if (_loading || string.IsNullOrEmpty(_displayedProviderId)) return;
            string key = (CurrentApiKey ?? "").Trim();
            string stored = SettingsManager.Instance.GetApiKey(_displayedProviderId) ?? "";
            if (!string.Equals(key, stored, StringComparison.Ordinal))
                SettingsManager.Instance.SetApiKey(_displayedProviderId, key);
        }

        private void OnApiKeyLostFocus(object sender, RoutedEventArgs e)
        {
            PersistApiKey();
            var info = ProviderCombo.SelectedItem as ProviderInfo;
            if (info != null) UpdateProviderUi(info);
        }

        public void Initialize(WorkspaceController controller)
        {
            _controller = controller;
        }

        public void OnShown()
        {
            // Pick up another host's changes even if the watcher missed one.
            try { SettingsManager.Instance.ReloadIfChanged(); } catch { }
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
            LoadFromSettings();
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
                UpdateApiKeyEyeLabel();
            }
            finally { _syncingApiKey = false; }
        }

        /// <summary>Compatibility entry point used by WorkspaceView when
        /// another host/process changed settings.</summary>
        public void ApplyExternalSettings()
        {
            try { SettingsManager.Instance.ReloadIfChanged(); } catch { }
            RefreshFromExternalChange();
            RefreshLanguage();
            RuntimeDiagnosticJournal.Settings(
                "settings_external_applied", "success", null,
                "provider=" + (_displayedProviderId ?? ""));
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
            SaveDisplayedProviderFields();
            _displayedProviderId = provider.Info.Id;
            SettingsManager.Instance.Settings.SelectedProviderId = provider.Info.Id;
            ProviderCombo.SelectedItem = provider.Info;
            LoadStoredApiKey(provider.Info.Id);
            RefreshModelOptions(ModelCombo.Text);
            UpdateProviderUi(provider.Info);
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
                "provider=" + (_displayedProviderId ?? ""));
        }

        public void MarkConnectionTestSuccess(string detail = null)
        {
            TestResultText.SetResourceReference(
                TextBlock.ForegroundProperty, "B.Success");
            TestResultText.Text = string.IsNullOrWhiteSpace(detail)
                ? Localization.Strings.T("S.Settings.ModelState.Working") : detail;
            RuntimeDiagnosticJournal.Settings(
                "settings_connection_test", "success", null,
                "provider=" + (_displayedProviderId ?? ""));
        }

        public void MarkConnectionTestFailure(string detail = null)
        {
            TestResultText.SetResourceReference(
                TextBlock.ForegroundProperty, "B.Danger");
            TestResultText.Text = string.IsNullOrWhiteSpace(detail)
                ? Localization.Strings.T("S.Settings.ModelState.Failed") : detail;
            RuntimeDiagnosticJournal.Settings(
                "settings_connection_test", "failed", null,
                "provider=" + (_displayedProviderId ?? ""));
        }

        public void MarkConnectionTestStale(string detail = null)
        {
            TestResultText.SetResourceReference(
                TextBlock.ForegroundProperty, "B.ForegroundDim");
            TestResultText.Text = detail ?? "";
            RuntimeDiagnosticJournal.Settings(
                "settings_connection_test", "stale", null,
                "provider=" + (_displayedProviderId ?? ""));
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
            UpdateLocalStatusText();
            UpdateStepDelayValue();
            if (_modelVerification.Count > 0)
                RenderModelList();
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
            RuntimeDiagnosticJournal.Ui("on_step_delay_changed");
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
            string key;
            switch (state)
            {
                case ModelVerificationState.Working: key = "S.Settings.ModelState.Working"; break;
                case ModelVerificationState.TextOnly: key = "S.Settings.ModelState.TextOnly"; break;
                case ModelVerificationState.AccessDenied: key = "S.Settings.ModelState.AccessDenied"; break;
                case ModelVerificationState.PaymentRequired: key = "S.Settings.ModelState.PaymentRequired"; break;
                case ModelVerificationState.NotFoundOrUnavailable: key = "S.Settings.ModelState.NotFound"; break;
                case ModelVerificationState.RateLimited: key = "S.Settings.ModelState.RateLimited"; break;
                case ModelVerificationState.TimedOut: key = "S.Settings.ModelState.TimedOut"; break;
                case ModelVerificationState.NetworkFailed: key = "S.Settings.ModelState.NetworkFailed"; break;
                case ModelVerificationState.Incompatible: key = "S.Settings.ModelState.Incompatible"; break;
                case ModelVerificationState.PrivacyBlocked: key = "S.Settings.ModelState.PrivacyBlocked"; break;
                case ModelVerificationState.Testing: key = "S.Settings.ModelState.Testing"; break;
                case ModelVerificationState.Cancelled: key = "S.Settings.ModelState.Cancelled"; break;
                default: key = "S.Settings.ModelState.Failed"; break;
            }
            return Localization.Strings.T(key);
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
                _displayedProviderId = selected != null ? selected.Info.Id : null;
                _discoveredModels.Clear();
                _modelVerification.Clear();
                ModelVerificationScroll.Visibility = Visibility.Collapsed;
                VerifiedModelsPanel.Children.Clear();
                CloudflareAccountBox.Text = settings.CloudflareAccountId ?? "";
                VisibleStepsCheck.IsChecked = settings.ExecutionStepDelayMs > 0;
                TeachingModeCheck.IsChecked = settings.ExecutionTeachingMode;
                MonitorFullChatCheck.IsChecked = settings.MonitorFullChatTextEnabled;
                VisionCombo.SelectedIndex = Math.Max(0, Math.Min(2, (int)settings.VisionOverride));
                LanguageCombo.SelectedIndex = Localization.Strings.IsPersian(settings.UiLanguage) ? 1 : 0;
                StepDelaySlider.Value = settings.ExecutionStepDelayMs > 0 ? settings.ExecutionStepDelayMs : 350;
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
                    TestResultText.Text = "";
                }

                string model;
                ModelCombo.Text = settings.Models != null && settings.Models.TryGetValue(settings.SelectedProviderId ?? "", out model) ? model : "";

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
                MaxMessagesBox.Text = settings.HistoryMaxMessages.ToString();
                MaxDaysBox.Text = settings.HistoryMaxAgeDays.ToString();

                RefreshModelOptions(ModelCombo.Text);
                UpdateLocalStatusText();
            }
            finally
            {
                _loading = false;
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
            RuntimeDiagnosticJournal.Settings("settings_model_changed",
                "selected", null,
                "provider=" + (_displayedProviderId ?? "") +
                "; model=" + EffectiveModelId);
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
                string stored = null;
                if (settings.Models != null)
                    settings.Models.TryGetValue(_displayedProviderId, out stored);
                if (!string.Equals(stored, picked, StringComparison.Ordinal))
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
                    var item = ProviderCombo.ItemContainerGenerator.ContainerFromIndex(0) as FrameworkElement;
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
            ModelVerificationScroll.Visibility = Visibility.Collapsed;
            VerifiedModelsPanel.Children.Clear();
            SaveDisplayedProviderFields();
            var settings = SettingsManager.Instance.Settings;
            _displayedProviderId = info.Id;
            var endpoint = settings.EndpointConfig(info.Id);
            if (endpoint != null) {
                CustomNameBox.Text = endpoint.Name;
                CustomBaseUrlBox.Text = endpoint.BaseUrl;
                CustomApiTypeCombo.SelectedIndex = endpoint.ApiType == "Anthropic" ? 1 : endpoint.ApiType == "Gemini" ? 2 : 0;
            }
            settings.SelectedProviderId = info.Id;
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
            TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.ForegroundDim");
            TestResultText.Text = "";
        }

        private void SetProviderOperationBusy(bool busy)
        {
            LoadModelsButton.IsEnabled = !busy;
            TestModelsButton.IsEnabled = !busy;
            CancelTestButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            CloudflareAccountBox.IsEnabled = !busy;
            ModelCombo.IsEnabled = !busy;
            ManualModelBox.IsEnabled = !busy;
            ApiKeyBox.IsEnabled = !busy;
            ApiKeyPlainBox.IsEnabled = !busy;
            ApiKeyEyeButton.IsEnabled = !busy;
            CustomNameBox.IsEnabled = !busy;
            CustomBaseUrlBox.IsEnabled = !busy;
            CustomApiTypeCombo.IsEnabled = !busy;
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
                    Logger.Error("ui", "Blocked non-official provider URL: " + url, null);
                    TestResultText.Text = Localization.Strings.T("S.Settings.BlockedLink");
                    TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.Danger");
                    return;
                }

                using (Process.Start(new ProcessStartInfo
                {
                    FileName = uri.AbsoluteUri,
                    UseShellExecute = true
                })) { /* disposing the handle does not kill the browser */ }
                Logger.Gateway("Opened verified official " + purpose + " for provider=" + providerId + " host=" + uri.Host);
            }
            catch (Exception ex)
            {
                Logger.Error("ui", "Failed to open official provider link", ex);
                TestResultText.Text = string.Format(Localization.Strings.T("S.Settings.OpenPageFailed"),
                    Localization.BidiText.ForUi(ex.Message, PersianUi));
                TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.Danger");
            }
        }

        private async void OnLoadModels(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_load_models");
            try { await OfficeUi.RunAsync(Dispatcher, OnLoadModelsCore); }
            catch (Exception ex) { Logger.Error("ui", "Settings operation failed", ex); }
        }

        // Detect models (presets and Custom OpenAI/Anthropic/Gemini alike):
        // populate Models and list every model name below it. When the
        // endpoint lists nothing, say so honestly and keep the typed model
        // testable/selectable instead of pretending a catalog exists.
        private async Task OnLoadModelsCore()
        {
            var gateway = Gateway;
            if (gateway == null) return;
            var info = ProviderCombo.SelectedItem as ProviderInfo;
            if (info == null) return;

            TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.ForegroundDim");
            PersistApiKey();
            TestResultText.Text = "";
            SaveProviderFields();
            string current = EffectiveModelId;
            var operation = BeginProviderOperation(25);
            try
            {
                var connection = await ProviderDiagnostics.DetectModelsAsync(
                    info.Id, gateway.Router.BuildCredentials(info.Id), operation.Token);
                if (!ReferenceEquals(_providerOperation, operation)) return;

                if (connection.State == ConnectionTestState.Connected)
                {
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
                    RefreshModelOptions(current);
                    RenderModelList();
                    TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.Success");
                    TestResultText.Text = UiDigits(string.Format(
                        Localization.Strings.T("S.Settings.ModelsFound"), _modelVerification.Count));
                    return;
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
                RefreshModelOptions(current);
                TestResultText.SetResourceReference(TextBlock.ForegroundProperty,
                    connection.ListingUnsupported ? "B.ForegroundDim" : "B.Danger");
                TestResultText.Text = connection.ListingUnsupported
                    ? ""
                    : string.Format(
                        Localization.Strings.T("S.Settings.LoadingModelsFailed"),
                        connection.HttpStatus.HasValue
                            ? connection.HttpStatus.Value.ToString()
                            : connection.State.ToString());
            }
            catch (OperationCanceledException)
            {
                if (ReferenceEquals(_providerOperation, operation))
                    TestResultText.Text = Localization.Strings.T("S.Settings.DiscoveryTimeout");
            }
            catch (Exception ex)
            {
                Logger.Error("ui", "LoadModels failed", ex);
                if (ReferenceEquals(_providerOperation, operation))
                    TestResultText.Text = string.Format(Localization.Strings.T("S.Settings.LoadingModelsFailed"),
                    Localization.BidiText.ForUi(ex.Message, PersianUi));
            }
            finally
            {
                EndProviderOperation(operation);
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

            string selected = EffectiveModelId;
            if (_discoveredModels.Count == 0 && string.IsNullOrWhiteSpace(selected))
            {
                TestResultText.Text = Localization.Strings.T("S.Settings.SelectModelFirst");
                TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.Danger");
                return;
            }

            SaveProviderFields();
            // Bounded pipeline: at most 100 models, 3 at a time, 15 s each.
            var operation = BeginProviderOperation(600);
            TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.ForegroundDim");
            TestResultText.Text = "";

            try
            {
                PersistApiKey();
                var credentials = gateway.Router.BuildCredentials(info.Id);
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
                                _modelVerification.Clear();
                                foreach (string id in candidates)
                                    _modelVerification[id] = new ModelVerificationResult
                                    {
                                        ModelId = id,
                                        State = ModelVerificationState.Testing
                                    };
                                RefreshModelOptions(selected);
                                RenderModelList();
                                TestResultText.Text = "";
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
                                RenderModelList();
                            }));
                        }
                        catch (InvalidOperationException) { }
                    },
                    operation.Token);

                if (!ReferenceEquals(_providerOperation, operation)) return;
                foreach (var result in run.Results) _modelVerification[result.ModelId] = result;
                RenderModelList();

                int working = run.Results.Count(x => x.Working);
                int textOnly = run.Results.Count(x => x.State == ModelVerificationState.TextOnly);
                TestResultText.Text = UiDigits(working + "/" +
                    run.Results.Count + " " +
                    Localization.Strings.T("S.Settings.ModelState.Working") +
                    (textOnly > 0
                        ? " · " + textOnly + " " + Localization.Strings.T(
                            "S.Settings.ModelState.TextOnly")
                        : ""));
                TestResultText.SetResourceReference(TextBlock.ForegroundProperty,
                    working > 0 ? "B.Success" :
                    textOnly > 0 || run.Cancelled ? "B.ForegroundDim" : "B.Danger");
                // Selection preserved exactly; user picks a working model.
                RefreshModelOptions(selected);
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
                    TestResultText.Text = "";
                    TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.ForegroundDim");
                    RenderModelList();
                }
            }
            finally
            {
                EndProviderOperation(operation);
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

        private void RenderModelList()
        {
            var ordered = _modelVerification.Values
                .OrderByDescending(x => x.Working)
                .ThenBy(x => x.ModelId, StringComparer.OrdinalIgnoreCase)
                .ToList();
            VerifiedModelsPanel.Children.Clear();
            foreach (var result in ordered.Where(x => !string.IsNullOrEmpty(x.ModelId)).Take(500))
            {
                var captured = result;
                bool selectable = result.Working ||
                    result.State == ModelVerificationState.TextOnly ||
                    result.State == ModelVerificationState.Unknown;
                bool finalNotWorking = result.IsFinal && !result.Working &&
                    result.State != ModelVerificationState.TextOnly;
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                var nameColumn = new StackPanel { Orientation = Orientation.Vertical };
                var keep = new CheckBox { VerticalAlignment = VerticalAlignment.Center, IsEnabled = true,
                    MinHeight = 24, MinWidth = 24,
                    ToolTip = Localization.Strings.T("S.Settings.KeepModel"), Margin = new Thickness(0, 0, 6, 0) };
                System.Windows.Automation.AutomationProperties.SetName(keep,
                    Localization.Strings.T("S.Settings.KeepModel") + " " + result.ModelId);
                var settings = SettingsManager.Instance.Settings;
                List<string> saved;
                keep.IsChecked = settings.SavedModels != null &&
                    settings.SavedModels.TryGetValue(_displayedProviderId ?? "", out saved) && saved.Contains(result.ModelId);
                keep.IsEnabled = !finalNotWorking || keep.IsChecked == true;
                keep.Checked += (sender, args) =>
                {
                    RuntimeDiagnosticJournal.Settings("settings_model_keep",
                        "kept", null, "model=" + captured.ModelId);
                    RememberModel(captured.ModelId, true);
                };
                keep.Unchecked += (sender, args) =>
                {
                    RuntimeDiagnosticJournal.Settings("settings_model_keep",
                        "unkept", null, "model=" + captured.ModelId);
                    RememberModel(captured.ModelId, false);
                };
                var select = new Button { Content = result.ModelId, IsEnabled = selectable,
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
                        "provider=" + (_displayedProviderId ?? "") +
                        "; model=" + captured.ModelId);
                    // Selection first, then persistence: RememberModel
                    // snapshots settings immediately, so assigning the
                    // combo last persisted the OLD model.
                    ModelCombo.Text = captured.ModelId;
                    ManualModelBox.Visibility = Visibility.Collapsed;
                    keep.IsChecked = true;
                    RememberModel(captured.ModelId, true, true);
                };
                row.Children.Add(keep);
                nameColumn.Children.Add(select);
                string stateText = ModelRowStateText(result);
                var state = new TextBlock { Text = stateText,
                    Visibility = stateText.Length == 0 ? Visibility.Collapsed : Visibility.Visible,
                    Margin = new Thickness(7, 0, 0, 2), FontSize = 12 };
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
            ModelVerificationScroll.Visibility = ordered.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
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
            if (keep && !models.Contains(model)) models.Add(model);
            if (!keep) models.Remove(model);
            string current = EffectiveModelId;
            if (select) current = model;
            else if (keep && (string.IsNullOrWhiteSpace(current) || IsCustomModelItem(current)))
                current = model;
            if (!keep && string.Equals(current, model, StringComparison.Ordinal))
                current = models.Count > 0 ? models[0] : "";
            if (settings.Models == null)
                settings.Models = new Dictionary<string, string>();
            settings.Models[_displayedProviderId] = current;
            if (select)
            {
                settings.SelectedProviderId = _displayedProviderId;
                var customConfig = settings.EndpointConfig(_displayedProviderId);
                if (customConfig != null && (_displayedProviderId == "custom" ||
                        _displayedProviderId == "agentrouter"))
                    customConfig.Model = model;
            }
            SettingsManager.Instance.QueueSave();
            RefreshModelOptions(current);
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
            if (!ProbeButton.IsEnabled) return; // queued double-click
            ProbeButton.IsEnabled = false;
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
            finally { ProbeButton.IsEnabled = true; }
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

        private void OnCancelTest(object sender, RoutedEventArgs e) { RuntimeDiagnosticJournal.Ui("on_cancel_test"); CancelProviderOperation(); TestResultText.Text = ""; }

        private void OnSave(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_save");
            // If another host changed settings since this page loaded, the
            // controls are stale: refresh them (event handler) and let the
            // user review/re-apply instead of silently clobbering the
            // other host's provider/privacy/key changes.
            bool remoteChanged = false;
            try { remoteChanged = SettingsManager.Instance.ReloadIfChanged(); } catch { }
            if (remoteChanged)
            {
                RuntimeDiagnosticJournal.Settings("settings_save",
                    "remote_changed", null, null);
                RefreshFromExternalChange();
                TestResultText.Text = Localization.Strings.T("S.Settings.ChangedElsewhere");
                return;
            }
            SaveProviderFields();
            SaveGeneralFields();
            SettingsManager.Instance.SaveExplicit();
            if (!SettingsManager.Instance.LastSaveSucceeded)
            {
                RuntimeDiagnosticJournal.Settings("settings_save",
                    "failed", null,
                    "provider=" + (_displayedProviderId ?? ""));
                TestResultText.Text = Localization.Strings.T("S.Settings.SaveFailed");
                return;
            }
            RuntimeDiagnosticJournal.Settings("settings_save", "saved", null,
                "provider=" + (_displayedProviderId ?? "") +
                "; model=" + EffectiveModelId +
                "; privacy=" + SettingsManager.Instance.Settings.Privacy +
                "; language=" + SettingsManager.Instance.Settings.UiLanguage +
                "; theme=" + SettingsManager.Instance.Settings.Theme);
            if (_controller != null) _controller.SaveSettingsFromUi();
            var workspace = ParentWorkspace() as WorkspaceView;
            if (workspace != null) workspace.ShowChatTab();
            var info = ProviderCombo.SelectedItem as ProviderInfo;
            if (info != null) UpdateProviderUi(info);
        }

        private void SaveProviderFields()
        {
            var info = ProviderCombo.SelectedItem as ProviderInfo;
            var settings = SettingsManager.Instance.Settings;

            SaveDisplayedProviderFields();
            if (info != null) settings.SelectedProviderId = info.Id;
            SettingsManager.Instance.Save();
        }

        private void SaveDisplayedProviderFields()
        {
            if (string.IsNullOrEmpty(_displayedProviderId)) return;
            var settings = SettingsManager.Instance.Settings;

            var customConfig = settings.EndpointConfig(_displayedProviderId);
            if (customConfig != null && (_displayedProviderId == "custom" || _displayedProviderId == "agentrouter"))
            {
                string apiType = CustomApiTypeCombo.SelectedIndex == 1 ? "Anthropic" : CustomApiTypeCombo.SelectedIndex == 2 ? "Gemini" : "OpenAI";
                if (!string.Equals(customConfig.ApiType, apiType, StringComparison.Ordinal) ||
                    !string.Equals((CurrentApiKey ?? "").Trim(),
                        SettingsManager.Instance.GetApiKey(_displayedProviderId) ?? "",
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
            PersistApiKey();
        }

        private void SaveGeneralFields()
        {
            var settings = SettingsManager.Instance.Settings;
            var previousPrivacy = settings.Privacy;

            if (PrivacyLocalOnly.IsChecked == true) settings.Privacy = PrivacyMode.LocalOnly;
            else if (PrivacyCloudAllowed.IsChecked == true) settings.Privacy = PrivacyMode.CloudAllowed;
            else settings.Privacy = PrivacyMode.AskBeforeSending;

            settings.ExecutionTeachingMode = TeachingModeCheck.IsChecked == true;
            settings.MonitorFullChatText = MonitorFullChatCheck.IsChecked == true;
            settings.ExecutionStepDelayMs = SettingsInput.ExecutionDelayForSave(
                VisibleStepsCheck.IsChecked == true, settings.ExecutionTeachingMode,
                (int)StepDelaySlider.Value, settings.ExecutionStepDelayMs);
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
                MaxMessagesBox.Text, 500,
                SettingsInput.MinHistoryMessages, SettingsInput.MaxHistoryMessages);
            settings.HistoryMaxAgeDays = SettingsInput.ParseHistoryLimit(
                MaxDaysBox.Text, 30,
                SettingsInput.MinHistoryDays, SettingsInput.MaxHistoryDays);

            var gateway = Gateway;
            if (gateway != null && previousPrivacy != settings.Privacy) gateway.Privacy.ResetSession();
        }
    }
}
