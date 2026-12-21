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
    /// Settings page: provider dropdown, DPAPI-protected API key, dynamic models,
    /// categorized diagnostics, verified official provider setup links, explicit access/free-tier
    /// information, local AI probing, Privacy Mode, appearance and history limits.
    /// </summary>
    public partial class SettingsView : UserControl
    {
        private WorkspaceController _controller;
        private bool _loading;
        private string _displayedProviderId;
        private CancellationTokenSource _providerOperation;
        private readonly List<string> _discoveredModels = new List<string>();
        private readonly Dictionary<string, ModelVerificationResult> _modelVerification =
            new Dictionary<string, ModelVerificationResult>(StringComparer.Ordinal);

        private static readonly string[] AllowedOfficialHosts =
        {
            "docs.siliconflow.com", "cloud.siliconflow.com",
            "developers.cloudflare.com", "dash.cloudflare.com",
            "ai.google.dev",
            "aistudio.google.com",
            "groq.com",
            "console.groq.com",
            "openrouter.ai",
            "mistral.ai",
            "www.mistral.ai",
            "docs.mistral.ai",
            "console.mistral.ai",
            "huggingface.co",
            "www.huggingface.co",
            "cerebras.ai",
            "www.cerebras.ai",
            "inference-docs.cerebras.ai",
            "cloud.cerebras.ai",
            "ollama.com",
            "docs.ollama.com",
            "lmstudio.ai", "cloud.sambanova.ai", "docs.sambanova.ai", "build.nvidia.com", "docs.api.nvidia.com",
            "kilo.ai",
            "z.ai", "docs.z.ai",
            "dashboard.cohere.com", "docs.cohere.com",
            "modelstudio.console.alibabacloud.com", "www.alibabacloud.com"
        };

        public SettingsView()
        {
            InitializeComponent();
            Unloaded += (sender, args) => CancelProviderOperation();
            ApiKeyBox.PasswordChanged += (sender, args) => InvalidateVerification();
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
            ModelVerificationText.Text = "";
            ModelVerificationScroll.Visibility = Visibility.Collapsed;
            WorkingModelsOnlyCheck.IsChecked = false;
            WorkingModelsOnlyCheck.Visibility = Visibility.Collapsed;
            RefreshModelOptions(current);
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
            string typedKey = ApiKeyBox.Password;
            LoadFromSettings();
            if (!string.IsNullOrEmpty(typedKey)) ApiKeyBox.Password = typedKey;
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
                RenderVerificationSummary(_modelVerification.Count, _discoveredModels.Count);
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
            UpdateStepDelayValue();
        }

        private void UpdateStepDelayValue()
        {
            if (StepDelayValue == null || StepDelaySlider == null) return;
            StepDelayValue.Text = UiDigits(string.Format(
                Localization.Strings.T("S.Settings.Milliseconds"),
                (int)StepDelaySlider.Value));
        }

        // Verified-model state in the UI language (the enum name is
        // English and leaked into the Persian pane verbatim).
        private static string ModelStateLabel(ModelVerificationState state)
        {
            string key;
            switch (state)
            {
                case ModelVerificationState.Working: key = "S.Settings.ModelState.Working"; break;
                case ModelVerificationState.TextOnly: key = "S.Settings.ModelState.TextOnly"; break;
                case ModelVerificationState.AccessDenied: key = "S.Settings.ModelState.AccessDenied"; break;
                case ModelVerificationState.NotFoundOrUnavailable: key = "S.Settings.ModelState.NotFound"; break;
                case ModelVerificationState.RateLimited: key = "S.Settings.ModelState.RateLimited"; break;
                case ModelVerificationState.TimedOut: key = "S.Settings.ModelState.TimedOut"; break;
                case ModelVerificationState.NetworkFailed: key = "S.Settings.ModelState.NetworkFailed"; break;
                case ModelVerificationState.Incompatible: key = "S.Settings.ModelState.Incompatible"; break;
                case ModelVerificationState.PrivacyBlocked: key = "S.Settings.ModelState.PrivacyBlocked"; break;
                default: key = "S.Settings.ModelState.Failed"; break;
            }
            return Localization.Strings.T(key);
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
                WorkingModelsOnlyCheck.IsChecked = false;
                WorkingModelsOnlyCheck.Visibility = Visibility.Collapsed;
                ModelVerificationScroll.Visibility = Visibility.Collapsed;
                ModelVerificationText.Text = "";
                VerifiedModelsPanel.Children.Clear();
                CloudflareAccountBox.Text = settings.CloudflareAccountId ?? "";
                VisibleStepsCheck.IsChecked = settings.ExecutionStepDelayMs > 0;
                TeachingModeCheck.IsChecked = settings.ExecutionTeachingMode;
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

                ApiKeyBox.Clear();
                if (selected == null) KeyStateText.Visibility = Visibility.Collapsed;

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
            ApiKeyBox.Visibility = showKeyBox ? Visibility.Visible : Visibility.Collapsed;
            if (optionalKey)
            {
                ApiKeyLabel.SetResourceReference(TextBlock.TextProperty, "S.Settings.ApiKeyOptional");
            }
            else
            {
                ApiKeyLabel.SetResourceReference(TextBlock.TextProperty, "S.Settings.ApiKey");
            }

            if (needsKey)
            {
                KeyStateText.SetResourceReference(TextBlock.TextProperty, "S.Settings.ApiKeyStored");
                KeyStateText.Visibility = hasKey ? Visibility.Visible : Visibility.Collapsed;
            }
            else
            {
                KeyStateText.SetResourceReference(TextBlock.TextProperty,
                    hasKey ? "S.Settings.ApiKeyStored" : "S.Settings.NoApiKeyRequired");
                KeyStateText.Visibility = Visibility.Visible;
            }

            GetApiKeyButton.Visibility = showKeyBox && !string.IsNullOrWhiteSpace(info.ApiKeyUrl)
                ? Visibility.Visible : Visibility.Collapsed;
            ProviderDocsButton.Visibility = !string.IsNullOrWhiteSpace(info.DocumentationUrl)
                ? Visibility.Visible : Visibility.Collapsed;

            bool hasOfficialLink = GetApiKeyButton.Visibility == Visibility.Visible ||
                                   ProviderDocsButton.Visibility == Visibility.Visible;
            ProviderLinksPanel.Visibility = hasOfficialLink ? Visibility.Visible : Visibility.Collapsed;
            ProviderLinkNote.Visibility = Visibility.Collapsed;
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
            if (ManualModelBox == null) return;
            bool manual = IsCustomModelItem(ModelCombo.SelectedItem as string);
            ManualModelBox.Visibility = manual ? Visibility.Visible : Visibility.Collapsed;
            if (manual) ManualModelBox.Focus();
        }

        private void OnProvidersOpened(object sender, EventArgs e)
        {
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
            if (info == null) return;

            CancelProviderOperation();
            _discoveredModels.Clear();
            _modelVerification.Clear();
            WorkingModelsOnlyCheck.IsChecked = false;
            WorkingModelsOnlyCheck.Visibility = Visibility.Collapsed;
            ModelVerificationScroll.Visibility = Visibility.Collapsed;
            ModelVerificationText.Text = "";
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
            ModelCombo.Text = settings.Models != null && settings.Models.TryGetValue(info.Id, out model) ? model : info.DefaultModel;

            RefreshModelOptions(ModelCombo.Text);
            ApiKeyBox.Clear();
            UpdateProviderUi(info);
            TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.ForegroundDim");
            TestResultText.Text = "";
        }

        private void SetProviderOperationBusy(bool busy)
        {
            LoadModelsButton.IsEnabled = !busy;
            TestButton.IsEnabled = !busy;
            TestModelButton.IsEnabled = !busy;
            VerifyModelsButton.IsEnabled = !busy;
            WorkingModelsOnlyCheck.IsEnabled = !busy;
            CancelTestButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            CloudflareAccountBox.IsEnabled = !busy;
            ModelCombo.IsEnabled = !busy;
            ManualModelBox.IsEnabled = !busy;
            ApiKeyBox.IsEnabled = !busy;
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
            var info = ProviderCombo.SelectedItem as ProviderInfo;
            if (info == null || string.IsNullOrWhiteSpace(info.ApiKeyUrl)) return;
            OpenVerifiedOfficialUrl(info.ApiKeyUrl, info.Id, "API key page");
        }

        private void OnProviderDocs(object sender, RoutedEventArgs e)
        {
            var info = ProviderCombo.SelectedItem as ProviderInfo;
            if (info == null || string.IsNullOrWhiteSpace(info.DocumentationUrl)) return;
            OpenVerifiedOfficialUrl(info.DocumentationUrl, info.Id, "documentation");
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
            try { await OfficeUi.RunAsync(Dispatcher, OnLoadModelsCore); }
            catch (Exception ex) { Logger.Error("ui", "Settings operation failed", ex); }
        }

        private async Task OnLoadModelsCore()
        {
            var gateway = Gateway;
            if (gateway == null) return;
            var info = ProviderCombo.SelectedItem as ProviderInfo;
            if (info == null) return;

            TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.ForegroundDim");
            TestResultText.Text = Localization.Strings.T("S.Settings.LoadingModels");
            SaveProviderFields();
            var operation = BeginProviderOperation(25);
            try
            {
                // Diagnostics must not reconfigure the adapter used by an active Office chat.
                var adapter = new ProviderRegistry().Get(info.Id);
                if (adapter == null)
                {
                    TestResultText.Text = Localization.Strings.T("S.Settings.NoCatalog");
                    return;
                }
                adapter.Configure(gateway.Router.BuildCredentials(info.Id));
                var models = await adapter.ListModelsAsync(operation.Token);
                if (!ReferenceEquals(_providerOperation, operation)) return;
                if (models == null || models.Count == 0)
                {
                    TestResultText.Text = Localization.Strings.T("S.Settings.NoCatalog");
                    return;
                }
                string current = EffectiveModelId;
                _discoveredModels.Clear();
                _discoveredModels.AddRange(models.Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.Ordinal));
                _modelVerification.Clear();
                WorkingModelsOnlyCheck.IsChecked = false;
                WorkingModelsOnlyCheck.Visibility = Visibility.Collapsed;
                ModelVerificationScroll.Visibility = Visibility.Collapsed;
                ModelVerificationText.Text = "";
                VerifiedModelsPanel.Children.Clear();
                RefreshModelOptions(current);
                TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.Success");

                TestResultText.Text = UiDigits(string.Format(Localization.Strings.T("S.Settings.ModelsFound"), models.Count));
            }
            catch (OmnixException ex)
            {
                if (ReferenceEquals(_providerOperation, operation))
                    TestResultText.Text = Localization.BidiText.ForUi(ex.Message, PersianUi)
                        + " " + Localization.Strings.T("S.Settings.EnterModelManually");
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

        private async void OnTestConnection(object sender, RoutedEventArgs e)
        {
            try { await OfficeUi.RunAsync(Dispatcher, OnTestConnectionCore); }
            catch (Exception ex) { Logger.Error("ui", "Settings operation failed", ex); }
        }

        private async Task OnTestConnectionCore()
        {
            var gateway = Gateway;
            if (gateway == null) return;
            var info = ProviderCombo.SelectedItem as ProviderInfo;
            if (info == null) return;

            SaveProviderFields();
            var operation = BeginProviderOperation(30);
            TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.ForegroundDim");
            TestResultText.Text = Localization.Strings.T("S.Settings.TestingConnection");
            try
            {
                var adapter = new ProviderRegistry().Get(info.Id);
                if (adapter == null)
                {
                    TestResultText.Text = Localization.Strings.T("S.Settings.NoCatalog");
                    return;
                }
                var credentials = gateway.Router.BuildCredentials(info.Id);
                var result = await ProviderDiagnostics.TestConnectionOnlyAsync(adapter, credentials, operation.Token);
                if (!ReferenceEquals(_providerOperation, operation)) return;

                TestResultText.Text = Localization.BidiText.ForUi(result.Summary, PersianUi)
                    + " (" + UiDigits(string.Format(
                        Localization.Strings.T("S.Settings.Milliseconds"),
                        result.LatencyMs)) + ")";
                if (result.State == ConnectionDiagnosticState.Connected)
                    TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.Success");
                else if (result.EndpointReachable)
                    TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.ForegroundDim");
                else
                    TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.Danger");
            }
            catch (OperationCanceledException)
            {
                if (ReferenceEquals(_providerOperation, operation))
                {
                    TestResultText.Text = Localization.Strings.T("S.Settings.ConnectionCancelled");
                    TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.Danger");
                }
            }
            catch (Exception ex)
            {
                Logger.Error("ui", "Connection test failed", ex);
                if (ReferenceEquals(_providerOperation, operation))
                {
                    TestResultText.Text = ErrorPresenter.Format(ex);
                    TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.Danger");
                }
            }
            finally
            {
                EndProviderOperation(operation);
            }
        }

        private async void OnTestModel(object sender, RoutedEventArgs e)
        {
            try { await OfficeUi.RunAsync(Dispatcher, OnTestModelCore); }
            catch (Exception ex) { Logger.Error("ui", "Settings operation failed", ex); }
        }

        private async Task OnTestModelCore()
        {
            var gateway = Gateway;
            if (gateway == null) return;
            var info = ProviderCombo.SelectedItem as ProviderInfo;
            if (info == null) return;

            SaveProviderFields();
            string model = EffectiveModelId;
            if (string.IsNullOrWhiteSpace(model))
            {
                TestResultText.Text = Localization.Strings.T("S.Settings.SelectModelFirst");
                TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.Danger");
                return;
            }

            var operation = BeginProviderOperation(35);
            TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.ForegroundDim");
            TestResultText.Text = string.Format(Localization.Strings.T("S.Settings.TestingModel"), Localization.BidiText.ForUi(model, PersianUi));
            try
            {
                var credentials = gateway.Router.BuildCredentials(info.Id);
                credentials.Model = model;
                var result = await ProviderDiagnostics.TestSelectedModelAsync(info.Id, credentials, operation.Token);
                if (!ReferenceEquals(_providerOperation, operation)) return;

                _modelVerification[model] = result;
                RenderVerificationSummary(1, 1);
                WorkingModelsOnlyCheck.Visibility = Visibility.Visible;
                ModelVerificationScroll.Visibility = Visibility.Visible;
                TestResultText.Text = Localization.BidiText.ForUi(model, PersianUi) + ": " + Localization.BidiText.ForUi(result.Summary, PersianUi);
                TestResultText.SetResourceReference(TextBlock.ForegroundProperty,
                    result.Working ? "B.Success" :
                    result.State == ModelVerificationState.TextOnly ? "B.ForegroundDim" : "B.Danger");
            }
            catch (OperationCanceledException)
            {
                if (ReferenceEquals(_providerOperation, operation))
                {
                    TestResultText.Text = Localization.Strings.T("S.Settings.ModelTestCancelled");
                    TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.Danger");
                }
            }
            catch (Exception ex)
            {
                // Without this, a non-cancellation failure left the status
                // stuck on "Testing…" with only a log line to show for it.
                Logger.Error("ui", "Model test failed", ex);
                if (ReferenceEquals(_providerOperation, operation))
                {
                    TestResultText.Text = ErrorPresenter.Format(ex);
                    TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.Danger");
                }
            }
            finally
            {
                EndProviderOperation(operation);
            }
        }

        private async void OnVerifyModels(object sender, RoutedEventArgs e)
        {
            try { await OfficeUi.RunAsync(Dispatcher, OnVerifyModelsCore); }
            catch (Exception ex) { Logger.Error("ui", "Settings operation failed", ex); }
        }

        private async Task OnVerifyModelsCore()
        {
            var gateway = Gateway;
            if (gateway == null) return;
            var info = ProviderCombo.SelectedItem as ProviderInfo;
            if (info == null) return;

            if (_discoveredModels.Count == 0)
            {
                TestResultText.Text = Localization.Strings.T("S.Settings.DetectFirst");
                TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.Danger");
                return;
            }

            var candidates = _discoveredModels.Where(id => !_modelVerification.ContainsKey(id)).Take(100).ToList();
            if (candidates.Count == 0)
            {
                TestResultText.Text = Localization.Strings.T("S.Settings.AllModelsTested");
                return;
            }
            SaveProviderFields();
            var operation = BeginProviderOperation(300);
            WorkingModelsOnlyCheck.Visibility = Visibility.Collapsed;
            ModelVerificationScroll.Visibility = Visibility.Visible;
            ModelVerificationText.Text = "";
            VerifiedModelsPanel.Children.Clear();
            TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.ForegroundDim");
            TestResultText.Text = Localization.Strings.T("S.Settings.TestingModels");

            try
            {
                var credentials = gateway.Router.BuildCredentials(info.Id);
                var results = await ProviderDiagnostics.VerifyModelsAsync(
                    info.Id,
                    credentials,
                    candidates,
                    (result, completed, total) =>
                    {
                        if (result == null || string.IsNullOrEmpty(result.ModelId)) return;
                        if (Dispatcher.HasShutdownStarted) return;
                        // Progress runs on a diagnostics thread: a shutdown
                        // race must not fault model verification.
                        try
                        {
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                if (!ReferenceEquals(_providerOperation, operation)) return;
                                _modelVerification[result.ModelId] = result;
                                RenderVerificationSummary(completed, total);
                            }));
                        }
                        catch (InvalidOperationException) { }
                    },
                    operation.Token);

                if (!ReferenceEquals(_providerOperation, operation)) return;
                foreach (var result in results) _modelVerification[result.ModelId] = result;
                RenderVerificationSummary(_modelVerification.Count, _discoveredModels.Count);
                WorkingModelsOnlyCheck.Visibility = Visibility.Visible;

                int working = results.Count(x => x.Working);
                int textOnly = results.Count(x => x.State == ModelVerificationState.TextOnly);
                TestResultText.Text = UiDigits(string.Format(Localization.Strings.T("S.Settings.VerificationComplete"),
                                      working, textOnly, results.Count));
                TestResultText.SetResourceReference(TextBlock.ForegroundProperty,
                    working > 0 ? "B.Success" : textOnly > 0 ? "B.ForegroundDim" : "B.Danger");
                RefreshModelOptions(EffectiveModelId);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                Logger.Error("ui", "Model verification failed", ex);
                if (ReferenceEquals(_providerOperation, operation))
                {
                    TestResultText.Text = ErrorPresenter.Format(ex);
                    TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.Danger");
                    WorkingModelsOnlyCheck.Visibility = _modelVerification.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                }
            }
            catch (OperationCanceledException)
            {
                if (ReferenceEquals(_providerOperation, operation))
                {
                    TestResultText.Text = Localization.Strings.T("S.Settings.StoppedKept");
                    TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "B.ForegroundDim");
                    WorkingModelsOnlyCheck.Visibility = _modelVerification.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                    RenderVerificationSummary(_modelVerification.Count, Math.Min(100, _discoveredModels.Count));
                }
            }
            finally
            {
                EndProviderOperation(operation);
            }
        }

        private void OnWorkingModelsFilterChanged(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            RefreshModelOptions(EffectiveModelId);
            RenderVerificationSummary(_modelVerification.Count, _discoveredModels.Count);
        }

        private void RefreshModelOptions(string current)
        {
            var settings = SettingsManager.Instance.Settings;
            List<string> saved;
            IEnumerable<string> source = _discoveredModels;
            if (settings.SavedModels != null && settings.SavedModels.TryGetValue(_displayedProviderId ?? "", out saved))
                source = source.Concat(saved);
            if (WorkingModelsOnlyCheck.IsChecked == true)
                source = source.Where(id =>
                {
                    ModelVerificationResult result;
                    return _modelVerification.TryGetValue(id, out result) && result.Working;
                });

            string catalogCurrent = WorkingModelsOnlyCheck.IsChecked == true ? null : current;
            var options = new[] { CustomModelLabel }
                .Concat(ProviderDiagnostics.ModelOptions(source, catalogCurrent))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            ModelCombo.ItemsSource = options;
            // The editable text is preserved even if the working-only dropdown hides this ID.
            // This avoids silently changing the user's configured model.
            ModelCombo.Text = current ?? "";
        }

        private void OnVerifiedModelSearch(object sender, TextChangedEventArgs e)
        {
            if (VerifiedModelsPanel == null || _modelVerification == null) return;
            RenderVerificationSummary(_modelVerification.Count, _modelVerification.Count);
        }

        private void RenderVerificationSummary(int completed, int total)
        {
            var ordered = _modelVerification.Values
                .OrderByDescending(x => x.Working)
                .ThenBy(x => x.ModelId, StringComparer.OrdinalIgnoreCase)
                .ToList();

            int working = ordered.Count(x => x.Working);
            int textOnly = ordered.Count(x => x.State == ModelVerificationState.TextOnly);
            ModelVerificationText.Text = UiDigits(string.Format(Localization.Strings.T("S.Settings.VerificationSummary"), completed, total, working, textOnly));
            VerifiedModelsPanel.Children.Clear();
            foreach (var result in ordered.Where(x => WorkingModelsOnlyCheck.IsChecked != true || x.Working).Where(x => !string.IsNullOrEmpty(x.ModelId) && (string.IsNullOrWhiteSpace(VerifiedModelSearch.Text) || x.ModelId.IndexOf(VerifiedModelSearch.Text.Trim(), StringComparison.OrdinalIgnoreCase) >= 0)).Take(100))
            {
                var captured = result;
                bool selectable = result.Working || result.State == ModelVerificationState.TextOnly;
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                var keep = new CheckBox { VerticalAlignment = VerticalAlignment.Center, IsEnabled = selectable,
                    MinHeight = 24, MinWidth = 24,
                    ToolTip = Localization.Strings.T("S.Settings.KeepModel"), Margin = new Thickness(0, 0, 6, 0) };
                System.Windows.Automation.AutomationProperties.SetName(keep,
                    Localization.Strings.T("S.Settings.KeepModel") + " " + result.ModelId);
                var settings = SettingsManager.Instance.Settings;
                List<string> saved;
                keep.IsChecked = settings.SavedModels != null &&
                    settings.SavedModels.TryGetValue(_displayedProviderId ?? "", out saved) && saved.Contains(result.ModelId);
                keep.Checked += (sender, args) => RememberModel(captured.ModelId, true);
                keep.Unchecked += (sender, args) => RememberModel(captured.ModelId, false);
                var select = new Button { Content = result.ModelId, IsEnabled = selectable,
                    FlowDirection = FlowDirection.LeftToRight,
                    Padding = new Thickness(7, 2, 7, 3),
                    ToolTip = ModelStateLabel(result.State) + " · " + (result.ToolCallingVerified ? Localization.Strings.T("S.Settings.OfficeTools") : Localization.Strings.T("S.Settings.NoVerifiedTools")),
                    Margin = new Thickness(0, 2, 0, 2) };
                FlatButton.Apply(select);
                select.SetResourceReference(Control.ForegroundProperty, "B.Foreground");
                select.SetResourceReference(Control.BackgroundProperty, "B.Surface");
                select.SetResourceReference(Control.BorderBrushProperty, "B.Border");
                select.Click += (sender, args) =>
                {
                    RememberModel(captured.ModelId, true);
                    ModelCombo.Text = captured.ModelId;
                    ManualModelBox.Visibility = Visibility.Collapsed;
                    TestResultText.Text = string.Format(Localization.Strings.T("S.Settings.SelectedModel"), Localization.BidiText.ForUi(captured.ModelId, PersianUi))
                        + " · " + (captured.Working ? Localization.Strings.T("S.Settings.OfficeTools") : Localization.Strings.T("S.Settings.TextChatOnly"));
                };
                row.Children.Add(keep);
                row.Children.Add(select);
                var state = new TextBlock { Text = "  " + ModelStateLabel(result.State), VerticalAlignment = VerticalAlignment.Center };
                state.SetResourceReference(TextBlock.ForegroundProperty,
                    result.Working ? "B.Success"
                    : result.State == ModelVerificationState.TextOnly ? "B.ForegroundDim"
                    : "B.Danger");
                row.Children.Add(state);
                VerifiedModelsPanel.Children.Add(row);
            }
            ModelVerificationScroll.Visibility = ordered.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RememberModel(string model, bool keep)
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
            RefreshModelOptions(EffectiveModelId);
        }

        private async void OnProbeLocal(object sender, RoutedEventArgs e)
        {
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
            try
            {
                try { await gateway.ProbeLocalAsync(); }
                catch (Exception ex) { Logger.Error("ui", "Local provider probe failed", ex); }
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

        private void OnCancelTest(object sender, RoutedEventArgs e) { CancelProviderOperation(); TestResultText.Text = Localization.Strings.T("S.Settings.Cancelled"); }

        private void OnSave(object sender, RoutedEventArgs e)
        {
            // If another host changed settings since this page loaded, the
            // controls are stale: refresh them (event handler) and let the
            // user review/re-apply instead of silently clobbering the
            // other host's provider/privacy/key changes.
            bool remoteChanged = false;
            try { remoteChanged = SettingsManager.Instance.ReloadIfChanged(); } catch { }
            if (remoteChanged)
            {
                RefreshFromExternalChange();
                TestResultText.Text = Localization.Strings.T("S.Settings.ChangedElsewhere");
                return;
            }
            SaveProviderFields();
            SaveGeneralFields();
            SettingsManager.Instance.SaveExplicit();
            if (!SettingsManager.Instance.LastSaveSucceeded)
            {
                TestResultText.Text = Localization.Strings.T("S.Settings.SaveFailed");
                return;
            }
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
                    !string.IsNullOrWhiteSpace(ApiKeyBox.Password) || !string.Equals(customConfig.BaseUrl, CustomBaseUrlBox.Text.Trim(), StringComparison.Ordinal) ||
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
            string key = ApiKeyBox.Password;
            if (!string.IsNullOrWhiteSpace(key))
                SettingsManager.Instance.SetApiKey(_displayedProviderId, key.Trim());
        }

        private void SaveGeneralFields()
        {
            var settings = SettingsManager.Instance.Settings;
            var previousPrivacy = settings.Privacy;

            if (PrivacyLocalOnly.IsChecked == true) settings.Privacy = PrivacyMode.LocalOnly;
            else if (PrivacyCloudAllowed.IsChecked == true) settings.Privacy = PrivacyMode.CloudAllowed;
            else settings.Privacy = PrivacyMode.AskBeforeSending;

            settings.ExecutionTeachingMode = TeachingModeCheck.IsChecked == true;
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
