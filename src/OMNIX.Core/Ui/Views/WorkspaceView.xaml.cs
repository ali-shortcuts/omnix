using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Storage;

namespace OMNIX.Core.Ui
{
    /// <summary>
    /// Workspace root: three tabs (Chat default, Settings, About) inside a docked task pane.
    /// Never full-screen, never a separate window (Ironclad Rule 5).
    /// </summary>
    public partial class WorkspaceView : UserControl
    {
        private readonly WorkspaceController _controller;
        private bool _ready;
        // Settings/About are constructed on first show, not at pane
        // creation: their BAML trees (20 KB + 17 KB) and About's
        // system-card/learning-status loads used to run for every pane
        // even though Chat is the only page shown at startup. The
        // Settings/About properties stay null until then; callers
        // (WorkspaceController language/external-change refresh) already
        // null-check, and a not-yet-built page picks up current
        // language/theme/settings when it is first shown.
        private SettingsView _settings;
        private AboutView _about;

        public WorkspaceView(WorkspaceController controller)
        {
            // Null controller is supported: the compiled-WPF startup harness
            // (build/workspace-startup-acceptance.ps1) constructs the view
            // without a controller to prove BAML/navigation/theme behaviour,
            // and Chat/Settings Initialize(null) tolerate it. Real Office
            // hosts always pass their WorkspaceController.
            InitializeComponent();
            _controller = controller;
            ChatPage.Initialize(controller);
            _ready = true;
            SyncThemeToggle();
            TabChat.IsChecked = true;
        }

        public ChatView Chat { get { return ChatPage; } }
        /// <summary>Null until Settings is first shown (lazy page).</summary>
        public SettingsView Settings { get { return _settings; } }
        /// <summary>Null until About is first shown (lazy page).</summary>
        public AboutView About { get { return _about; } }

        private SettingsView EnsureSettings()
        {
            if (_settings == null)
            {
                _settings = new SettingsView();
                _settings.Initialize(_controller);
                SettingsPage.Content = _settings;
            }
            return _settings;
        }

        private AboutView EnsureAbout()
        {
            if (_about == null)
            {
                _about = new AboutView();
                AboutPage.Content = _about;
            }
            return _about;
        }

        // Menu fits inside the pane and scrolls instead of overflowing
        // past the bottom (Ali photo: menu + tooltip cut off).
        private void CapMenuHeight(ContextMenu menu)
        {
            double available = ActualHeight > 0 ? ActualHeight - 48 : 380;
            menu.MaxHeight = Math.Max(160, Math.Min(380, available));
        }
        // NOTE: SettingsManager/ThemeMode stay unqualified (via the
        // OMNIX.Core.Settings using). The namespace-qualified form
        // would bind to this class's Settings property (a
        // SettingsView), which shadows the namespace (CS1061).
        private void SyncThemeToggle()
        {
            bool dark = SettingsManager.Instance.Settings.Theme !=
                ThemeMode.Light;
            ThemeToggleButton.Content = dark ? "☀" : "☾";
            ThemeToggleButton.ToolTip = dark ? "Day" : "Night";
        }
        private void OnThemeToggle(object sender, RoutedEventArgs e)
        {
            var settings = SettingsManager.Instance.Settings;
            settings.Theme = settings.Theme == ThemeMode.Light
                ? ThemeMode.Dark : ThemeMode.Light;
            SettingsManager.Instance.SaveExplicit();
            Theming.ThemeManager.Instance.NotifySettingsChanged();
            SyncThemeToggle();
        }
        private void OnPaneDefault(object sender, RoutedEventArgs e)
        { ChatPage.RequestPaneDefault(); }
        private void OpenWorkspaceMenu(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("open_workspace_menu");
            var menu=ChatPage.ActionsMenu;
            // ContextMenu is a popup outside the visual tree: it does not
            // reliably inherit direction/language from the pane, so a
            // Persian pane could open an LTR menu. Pin both explicitly.
            menu.FlowDirection=FlowDirection;
            menu.Language=Language;
            CapMenuHeight(menu);
            menu.PlacementTarget=WorkspaceMenuButton;
            menu.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen=true;
        }
        private void OpenTemplatesMenu(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("open_templates_menu");
            // Ready actions send into the chat: land there first so the
            // result is visible, then open the menu under its tab. Same
            // popup direction/language pinning as the workspace menu.
            ShowChatTab();
            var menu=ChatPage.TemplatesMenu;
            menu.FlowDirection=FlowDirection;
            menu.Language=Language;
            CapMenuHeight(menu);
            menu.PlacementTarget=TemplatesButton;
            menu.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen=true;
        }
        public void ShowAboutTab() { TabAbout.IsChecked=true; }
        public void ShowAboutSection(string section) { ShowAboutTab(); EnsureAbout().ShowSection(section); }
        public void ShowLearnTab() { TabLearn.IsChecked=true; }

        public void ShowChatTab() { TabChat.IsChecked = true; }

        public void ShowSettingsTab()
        {
            TabSettings.IsChecked = true;
        }

        public void OnPaneClosing()
        {
            if (ChatPage != null) ChatPage.CancelPending();
        }

        private int _referenceOffset;
        private void ShowLearn(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("show_learn");
            if (!_ready) return;
            ChatPage.Visibility = SettingsPage.Visibility = AboutPage.Visibility = Visibility.Collapsed;
            LearnPage.Visibility = Visibility.Visible;
            UpdateReference();
        }
        private void ReferenceChanged(object sender, RoutedEventArgs e) { RuntimeDiagnosticJournal.Ui("reference_changed"); _referenceOffset = 0; UpdateReference(); }
        private void ReferencePrevious(object sender, RoutedEventArgs e) { RuntimeDiagnosticJournal.Ui("reference_previous"); _referenceOffset = Math.Max(0, _referenceOffset - 40); UpdateReference(); }
        private bool _referenceHasNext = true;
        private void ReferenceNext(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("reference_next");
            // Next past the last page used to walk into empty pages
            // forever (offset only ever grew).
            if (!_referenceHasNext) return;
            _referenceOffset += 40;
            UpdateReference();
        }
        private void UpdateReference()
        {
            if (!_ready || ReferenceText == null) return;
            var host = ReferenceHost.SelectedItem as ComboBoxItem;
            var languageItem = ReferenceLanguage.SelectedItem as ComboBoxItem;
            string language = languageItem != null && languageItem.Tag != null
                ? languageItem.Tag.ToString()
                : "en";
            bool persian = string.Equals(language, "fa", StringComparison.OrdinalIgnoreCase);

            ReferenceText.FlowDirection = persian ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            ReferenceQuery.FlowDirection = persian ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            // Chrome (tab, Previous/Next, tooltips) stays on the selected
            // UI language via DynamicResource; only the reference content
            // and the query box direction follow this picker. Relabelling
            // the buttons in the reference language made a half-RTL page.

            ReferenceText.Text = Reference.OfficeReference.Search(
                host != null && host.Content != null ? host.Content.ToString() : "Excel",
                ReferenceQuery.Text,
                _referenceOffset,
                language);
            // Both paged sections must be exhausted before Next stops:
            // the capability catalog ("nextOffset=none", always English)
            // and, for Excel, the function list ("nextOffset: none" /
            // fa end marker). Previous is dead at the first page.
            bool catalogDone = ReferenceText.Text.Contains("nextOffset=none");
            bool functionsDone = host == null
                || !string.Equals(host.Content as string, "Excel",
                        StringComparison.OrdinalIgnoreCase)
                || ReferenceText.Text.Contains("nextOffset: none")
                || ReferenceText.Text.Contains("\u067E\u0627\u06CC\u0627\u0646");
            _referenceHasNext = !(catalogDone && functionsDone);
            ReferenceNextButton.IsEnabled = _referenceHasNext;
            ReferencePreviousButton.IsEnabled = _referenceOffset > 0;
        }

        private void ShowChat(object sender, RoutedEventArgs e) { if (!_ready) return; if (ChatPage.Visibility != Visibility.Visible) RuntimeDiagnosticJournal.Ui("show_chat"); LearnPage.Visibility = Visibility.Collapsed; ChatPage.Visibility = Visibility.Visible; SettingsPage.Visibility = Visibility.Collapsed; AboutPage.Visibility = Visibility.Collapsed; }
        private void ShowSettings(object sender, RoutedEventArgs e) { if (!_ready) return; if (SettingsPage.Visibility != Visibility.Visible) RuntimeDiagnosticJournal.Ui("show_settings"); LearnPage.Visibility = Visibility.Collapsed; ChatPage.Visibility = Visibility.Collapsed; SettingsPage.Visibility = Visibility.Visible; AboutPage.Visibility = Visibility.Collapsed; EnsureSettings().OnShown(); }
        private void ShowAbout(object sender, RoutedEventArgs e) { if (!_ready) return; if (AboutPage.Visibility != Visibility.Visible) RuntimeDiagnosticJournal.Ui("show_about"); LearnPage.Visibility = Visibility.Collapsed; ChatPage.Visibility = Visibility.Collapsed; SettingsPage.Visibility = Visibility.Collapsed; AboutPage.Visibility = Visibility.Visible; EnsureAbout().OnShown(); }
    }
}
