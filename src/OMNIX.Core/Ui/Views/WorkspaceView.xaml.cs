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
            // Ctrl+C stop must work wherever focus sits in the pane:
            // the top row and Settings/About pages are siblings of
            // ChatView, whose own PreviewKeyDown never saw keys
            // pressed there (and there is no Stop button fallback).
            PreviewKeyDown += (sender, e) =>
            {
                ChatPage.HandlePaneCtrlC(sender, e);
                if (!e.Handled) ChatPage.HandlePaneEscape(sender, e);
            };
            InitUpdateUi();
            ChatPage.ConfirmationRequested += ShowChatTab;
            ChatPage.BusyChanged += busy =>
            {
                if (_settings != null) _settings.SetChatBusy(busy);
            };
            _ready = true;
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
                _settings.SetChatBusy(ChatPage.IsBusy);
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
            // Floor 80, not 160: on a short pane the 160 floor
            // itself overflowed past the pane bottom.
            menu.MaxHeight = Math.Max(80, Math.Min(380, available));
        }
        private void OnMenuPreviewKeyDown(object sender,
            System.Windows.Input.KeyEventArgs e)
        {
            // Popup tree bypasses the pane PreviewKeyDown: Ctrl+C
            // stop was dead while ☰/Templates menu was open.
            ChatPage.HandlePaneCtrlC(sender, e);
            if (!e.Handled) ChatPage.HandlePaneEscape(sender, e);
        }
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
            menu.PreviewKeyDown -= OnMenuPreviewKeyDown;
            menu.PreviewKeyDown += OnMenuPreviewKeyDown;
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
            menu.PreviewKeyDown -= OnMenuPreviewKeyDown;
            menu.PreviewKeyDown += OnMenuPreviewKeyDown;
            menu.PlacementTarget=TemplatesButton;
            menu.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen=true;
        }
        // Plain About: reset any Templates-opened Monitor/Learning
        // section even when About is already the checked tab (then
        // no Checked event fires to run OnShown's reset).
        public void ShowAboutTab()
        {
            bool wasChecked = TabAbout.IsChecked == true;
            TabAbout.IsChecked=true;
            // Already checked: no Checked event fires, so OnShown
            // (learning-count refresh) must run explicitly or
            // Templates->Learning shows the stale recipe count.
            if (wasChecked) EnsureAbout().OnShown();
            else if (_about != null) _about.ShowSection(null);
        }
        // Templates route: plain reset first, then the requested
        // section on top — Monitor/Learning stay reachable.
        public void ShowAboutSection(string section) { ShowAboutTab(); EnsureAbout().ShowSection(section); }
        public void ShowLearnTab() { TabLearn.IsChecked=true; }

        public void ShowChatTab() { TabChat.IsChecked = true; }

        public void ShowSettingsTab()
        {
            TabSettings.IsChecked = true;
        }

        public void OnPaneClosing()
        {
            // Closing/hiding the pane from Settings must not discard
            // typed edits (tab switches already save; the Office X
            // did not, and OnShown reloads stored values over them).
            SavePendingSettings();
            if (ChatPage != null) ChatPage.CancelPending();
            // A download the user can no longer see must not finish
            // silently and launch Setup: cancel like banner-close;
            // explicit Update now on return restarts it (ui2107).
            CancelUpdateDownload("pane_hidden");
        }

        private int _referenceOffset;
        // The reference picker defaults to the UI language (a Persian
        // pane opened English reference text) and follows every fa/en
        // switch until the user picks a reference language by hand;
        // a manual pick then stays until they change it again.
        private bool _referenceLanguageManual;
        private bool _syncingReferenceLanguage;

        /// <summary>fa/en switch (WorkspaceController.ApplyLanguage):
        /// Learn/Reference content follows unless manually pinned.</summary>
        public void RefreshReferenceLanguage(string language)
        {
            if (!_ready || _referenceLanguageManual ||
                ReferenceLanguage == null) return;
            int index = Localization.Strings.IsPersian(language) ? 1 : 0;
            if (ReferenceLanguage.SelectedIndex != index)
            {
                _syncingReferenceLanguage = true;
                try { ReferenceLanguage.SelectedIndex = index; }
                finally { _syncingReferenceLanguage = false; }
                _referenceOffset = 0;
            }
            if (LearnPage.Visibility == Visibility.Visible)
                UpdateReference();
        }

        private void ShowLearn(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("show_learn");
            if (!_ready) return; SavePendingSettings();
            ChatPage.Visibility = SettingsPage.Visibility = AboutPage.Visibility = Visibility.Collapsed;
            RefreshReferenceLanguage(Localization.Strings.CurrentLanguage);
            LearnPage.Visibility = Visibility.Visible;
            UpdateReference();
        }
        // Learn search scans the whole knowledge corpus; running it
        // synchronously per keystroke froze the pane while typing.
        // Query typing debounces 250 ms; host/language/paging stay
        // immediate. Query length is capped in XAML (MaxLength=200).
        private System.Windows.Threading.DispatcherTimer
            _referenceDebounce;
        private void ReferenceChanged(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("reference_changed");
            if (object.ReferenceEquals(sender, ReferenceLanguage) &&
                !_syncingReferenceLanguage)
                _referenceLanguageManual = true;
            _referenceOffset = 0;
            if (object.ReferenceEquals(sender, ReferenceQuery))
            {
                if (_referenceDebounce == null)
                {
                    _referenceDebounce = new
                        System.Windows.Threading.DispatcherTimer
                    {
                        Interval = TimeSpan.FromMilliseconds(250)
                    };
                    _referenceDebounce.Tick += (s, args) =>
                    {
                        _referenceDebounce.Stop();
                        UpdateReference();
                    };
                }
                _referenceDebounce.Stop();
                _referenceDebounce.Start();
                return;
            }
            UpdateReference();
        }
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
            // Alignment follows the content direction too: Persian
            // reference text stayed left-aligned in the box.
            ReferenceText.TextAlignment = persian
                ? TextAlignment.Right : TextAlignment.Left;
            ReferenceQuery.TextAlignment = persian
                ? TextAlignment.Right : TextAlignment.Left;
            // Chrome (tab, Previous/Next, tooltips) stays on the selected
            // UI language via DynamicResource; only the reference content
            // and the query box direction follow this picker. Relabelling
            // the buttons in the reference language made a half-RTL page.

            string referenceText = Reference.OfficeReference.Search(
                host != null && host.Content != null ? host.Content.ToString() : "Excel",
                ReferenceQuery.Text,
                _referenceOffset,
                language);
            // Both paged sections must be exhausted before Next stops:
            // the capability catalog ("nextOffset=none" canonical
            // token) and, for Excel, the function list ("next page:
            // none" / fa end marker). Previous is dead at page one.
            // Exact end markers only: a bare substring (the fa word
            // for "end" inside a function description) used to stop
            // paging early with pages still unread.
            bool catalogDone = System.Text.RegularExpressions.Regex
                .IsMatch(referenceText, @"(?m)^nextOffset=none\s*$");
            bool functionsDone = host == null
                || !string.Equals(host.Content as string, "Excel",
                        StringComparison.OrdinalIgnoreCase)
                || referenceText.Contains("next page: none")
                || referenceText.Contains(
                    "\u0635\u0641\u062D\u0647\u0654 \u0628\u0639\u062F: \u067E\u0627\u06CC\u0627\u0646");
            _referenceHasNext = !(catalogDone && functionsDone);
            // The paging token is machine state for the model/tool
            // path, not user text: strip its line from the display
            // (it showed as raw English "nextOffset=50" in both UIs).
            ReferenceText.Text = System.Text.RegularExpressions.Regex.Replace(
                referenceText, @"(?m)^nextOffset=[^\r\n]*(\r?\n|$)", "");
            ReferenceNextButton.IsEnabled = _referenceHasNext;
            ReferencePreviousButton.IsEnabled = _referenceOffset > 0;
        }

        // Leaving Settings must never silently discard typed edits:
        // OnShown reloads every control from stored settings, so any
        // unsaved standing-instruction/privacy/history edit was lost
        // on a plain tab switch. Persist silently first (explicit
        // Save still reports + returns to Chat).
        private void SavePendingSettings()
        {
            if (_settings != null &&
                SettingsPage.Visibility == Visibility.Visible)
            {
                _settings.SavePendingEdits();
                _settings.MaskApiKey();
            }
        }
        private void ShowChat(object sender, RoutedEventArgs e) { if (!_ready) return; SavePendingSettings(); ChatPage.RefreshModeSpeedBoxes(); if (ChatPage.Visibility != Visibility.Visible) RuntimeDiagnosticJournal.Ui("show_chat"); LearnPage.Visibility = Visibility.Collapsed; ChatPage.Visibility = Visibility.Visible; SettingsPage.Visibility = Visibility.Collapsed; AboutPage.Visibility = Visibility.Collapsed; }
        private void ShowSettings(object sender, RoutedEventArgs e) { if (!_ready) return; if (SettingsPage.Visibility != Visibility.Visible) RuntimeDiagnosticJournal.Ui("show_settings"); LearnPage.Visibility = Visibility.Collapsed; ChatPage.Visibility = Visibility.Collapsed; SettingsPage.Visibility = Visibility.Visible; AboutPage.Visibility = Visibility.Collapsed; EnsureSettings().OnShown(); }
        private void ShowAbout(object sender, RoutedEventArgs e) { if (!_ready) return; SavePendingSettings(); if (AboutPage.Visibility != Visibility.Visible) RuntimeDiagnosticJournal.Ui("show_about"); LearnPage.Visibility = Visibility.Collapsed; ChatPage.Visibility = Visibility.Collapsed; SettingsPage.Visibility = Visibility.Collapsed; AboutPage.Visibility = Visibility.Visible; EnsureAbout().OnShown(); }
    }
}
