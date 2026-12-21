using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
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
            SettingsPage.Initialize(controller);
            _ready = true;
            TabChat.IsChecked = true;
        }

        public ChatView Chat { get { return ChatPage; } }
        public SettingsView Settings { get { return SettingsPage; } }
        public AboutView About { get { return AboutPage; } }

        private void OpenWorkspaceMenu(object sender, RoutedEventArgs e)
        {
            var menu=ChatPage.ActionsMenu;
            menu.PlacementTarget=WorkspaceMenuButton;
            menu.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen=true;
        }
        public void ShowAboutTab() { TabAbout.IsChecked=true; }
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
            if (!_ready) return;
            ChatPage.Visibility = SettingsPage.Visibility = AboutPage.Visibility = Visibility.Collapsed;
            LearnPage.Visibility = Visibility.Visible;
            UpdateReference();
        }
        private void ReferenceChanged(object sender, RoutedEventArgs e) { _referenceOffset = 0; UpdateReference(); }
        private void ReferencePrevious(object sender, RoutedEventArgs e) { _referenceOffset = Math.Max(0, _referenceOffset - 40); UpdateReference(); }
        private void ReferenceNext(object sender, RoutedEventArgs e) { _referenceOffset += 40; UpdateReference(); }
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
            ReferenceQuery.ToolTip = Localization.Strings.T("S.Reference.SearchTopic", language);
            ReferencePreviousButton.Content = Localization.Strings.T("S.Previous", language);
            ReferenceNextButton.Content = Localization.Strings.T("S.Next", language);
            // Tab label stays on the selected UI language (DynamicResource
            // S.Tab.Learn); only the reference content follows this picker.

            ReferenceText.Text = Reference.OfficeReference.Search(
                host != null && host.Content != null ? host.Content.ToString() : "Excel",
                ReferenceQuery.Text,
                _referenceOffset,
                language);
        }

        private void ShowChat(object sender, RoutedEventArgs e) { if (!_ready) return; LearnPage.Visibility = Visibility.Collapsed; ChatPage.Visibility = Visibility.Visible; SettingsPage.Visibility = Visibility.Collapsed; AboutPage.Visibility = Visibility.Collapsed; }
        private void ShowSettings(object sender, RoutedEventArgs e) { if (!_ready) return; LearnPage.Visibility = Visibility.Collapsed; ChatPage.Visibility = Visibility.Collapsed; SettingsPage.Visibility = Visibility.Visible; AboutPage.Visibility = Visibility.Collapsed; SettingsPage.OnShown(); }
        private void ShowAbout(object sender, RoutedEventArgs e) { if (!_ready) return; LearnPage.Visibility = Visibility.Collapsed; ChatPage.Visibility = Visibility.Collapsed; SettingsPage.Visibility = Visibility.Collapsed; AboutPage.Visibility = Visibility.Visible; }
    }
}
