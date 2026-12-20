using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OMNIX.Core.Logging;

namespace OMNIX.Core.Ui.Dialogs
{
    /// <summary>
    /// Modal dialogs used by the AI Gateway (privacy confirmation, spec Layer 7.5) and the
    /// ToolExecutor (write preview before applying, spec Phase 15). Code-built WPF windows so
    /// no extra XAML resources are needed inside the Office process.
    /// </summary>
    public static class OmnixDialogs
    {
        private static string Lang
        {
            get
            {
                try { return Settings.SettingsManager.Instance.Settings.UiLanguage; }
                catch { return Localization.Strings.CurrentLanguage; }
            }
        }

        private static Window BuildShell(string title)
        {
            var w = new Window
            {
                Title = title,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight,
                ShowInTaskbar = false,
                Topmost = true,
                // Never larger than the work area (small screens / high
                // DPI scaling): buttons must stay reachable.
                MinWidth = Math.Min(380, SystemParameters.WorkArea.Width * 0.95),
                MaxWidth = Math.Min(460, SystemParameters.WorkArea.Width * 0.95),
                MaxHeight = Math.Max(320, SystemParameters.WorkArea.Height * 0.92),
                Background = Safe("B.Background"),
                UseLayoutRounding = true
            };
            return w;
        }

        private static Brush Safe(string key)
        {
            return Safe(key, Brushes.White);
        }

        private static Brush Safe(string key, Brush fallback)
        {
            try
            {
                object v = Application.Current != null ? Application.Current.TryFindResource(key) : null;
                return v as Brush ?? fallback;
            }
            catch { return fallback; }
        }

        private sealed class ThemeText : TextBlock
        {
            public ThemeText(string text, double size, bool bold = false, bool dim = false)
            {
                Text = text;
                FontSize = size;
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal;
                Foreground = Safe(dim ? "B.ForegroundDim" : "B.Foreground", Brushes.Black);
                TextWrapping = TextWrapping.Wrap;
                Margin = new Thickness(0, 2, 0, 2);
            }
        }

        private static Button MakeButton(string label, bool accent)
        {
            var b = new Button
            {
                Content = label,
                Padding = new Thickness(14, 5, 14, 5),
                Margin = new Thickness(4, 0, 4, 0),
                MinWidth = 84,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            if (accent)
            {
                b.Background = Safe("B.Accent", Brushes.MediumPurple);
                b.Foreground = Safe("B.AccentForeground", Brushes.White);
                b.BorderBrush = b.Background;
            }
            return b;
        }

        /// <summary>
        /// Privacy "Ask before sending" dialog. Returns Tuple(allowed, rememberForSession).
        /// </summary>
        public static Tuple<bool, bool> ConfirmCloudSend(string providerDisplayName, string detailLine)
        {
            bool allowed = false;
            bool remember = false;

            string lang = Lang;
            bool fa = Localization.Strings.IsPersian(lang);
            var window = BuildShell(Localization.Strings.T("S.Privacy.ConfirmTitle", lang));
            window.FlowDirection = fa ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            var panel = new StackPanel { Margin = new Thickness(16) };

            panel.Children.Add(new ThemeText(
                string.Format(Localization.Strings.T("S.Privacy.ConfirmText", lang),
                    Localization.BidiText.ForUi(providerDisplayName, fa)), 13, bold: true));
            if (!string.IsNullOrEmpty(detailLine))
                panel.Children.Add(new ThemeText(detailLine, 11, dim: true));

            var rememberBox = new CheckBox
            {
                Content = Localization.Strings.T("S.Privacy.SessionRemember", lang),
                FontSize = 12,
                Margin = new Thickness(0, 8, 0, 4)
            };
            panel.Children.Add(rememberBox);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };
            var no = MakeButton(Localization.Strings.T("S.Privacy.Cancel", lang), false);
            var yes = MakeButton(Localization.Strings.T("S.Privacy.AllowOnce", lang), true);
            // Esc and Enter both mean the SAFE choice; allowing a cloud
            // send must be a deliberate click/tab to Allow.
            no.IsCancel = true; no.IsDefault = true;
            System.Windows.Automation.AutomationProperties.SetAutomationId(no, "OMNIX.PrivacyCancel");
            System.Windows.Automation.AutomationProperties.SetAutomationId(yes, "OMNIX.PrivacyAllow");
            System.Windows.Automation.AutomationProperties.SetAutomationId(rememberBox, "OMNIX.PrivacyRemember");
            no.Click += delegate { window.DialogResult = false; window.Close(); };
            yes.Click += delegate { allowed = true; window.DialogResult = true; window.Close(); };
            rememberBox.Checked += delegate { remember = true; };
            rememberBox.Unchecked += delegate { remember = false; };
            buttons.Children.Add(no);
            buttons.Children.Add(yes);
            panel.Children.Add(buttons);

            window.Content = panel;
            try
            {
                ShowOwned(window);
            }
            catch (Exception ex)
            {
                // Privacy confirmation fails CLOSED: a dialog that could
                // not be shown is a "no", never an implicit allow.
                Logger.Error("ui", "Cloud-send confirmation dialog failed", ex);
                return Tuple.Create(false, false);
            }
            return Tuple.Create(allowed, remember);
        }

        /// <summary>Write tool preview (before/after) — returns true when user applies.</summary>
        public static bool ConfirmWritePreview(Tools.WritePreview preview)
        {
            if (preview == null) return false; // fail closed
            bool confirmed = false;
            string lang = Lang;
            var window = BuildShell(preview.Title ?? Localization.Strings.T("S.Tools.ConfirmTitle", lang));
            // Long diffs scroll inside their text area; BuildShell caps
            // the dialog itself to the work area.
            bool fa = Localization.Strings.IsPersian(lang);
            window.FlowDirection = fa ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            bool hasDiff = preview.Diff != null && preview.Diff.Entries != null
                           && preview.Diff.Entries.Count > 0;

            var panel = new StackPanel { Margin = new Thickness(16), MinWidth = Math.Min(380, SystemParameters.WorkArea.Width * 0.9) };
            panel.Children.Add(new ThemeText(preview.Title, 14, bold: true));

            // Deterministic target chip line (general preview-diff): exact
            // sheet/range, slide or paragraph this write will touch.
            string targetLabel = preview.TargetLabel;
            if (string.IsNullOrEmpty(targetLabel) &&
                preview.Citations != null && preview.Citations.Count > 0)
                targetLabel = preview.Citations[0].Format(fa);
            if (!string.IsNullOrEmpty(targetLabel))
                panel.Children.Add(new ThemeText(
                    string.Format(Localization.Strings.T("S.Journal.Target", lang),
                        Localization.BidiText.ForUi(targetLabel, fa)), 11.5, dim: true));

            panel.Children.Add(new ThemeText(fa ? "قبل:" : "Before:", 12, dim: true));
            var before = new TextBox
            {
                FlowDirection = Markdown.MarkdownRenderer.DetectFlowDirection(preview.Before),
                Text = preview.Before ?? "",
                IsReadOnly = true,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 80,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Background = Safe("B.Surface")
            };
            panel.Children.Add(before);

            panel.Children.Add(new ThemeText(
                hasDiff ? (fa ? "بعد — تغییرات دقیق:" : "After — exact changes:")
                        : (fa ? "بعد:" : "After:"), 12, dim: true));
            // preview.After already ends with the exact preview-diff text
            // (DatabaseCompiler.PreviewText); give it a tall, scrollable area
            // so every change can be read before confirming.
            var after = new TextBox
            {
                FlowDirection = Markdown.MarkdownRenderer.DetectFlowDirection(preview.After),
                Text = preview.After ?? "",
                IsReadOnly = true,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = hasDiff ? 300 : 140,
                MinHeight = hasDiff ? 120 : 0,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Background = Safe("B.Surface")
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(after, "OMNIX.WritePreviewAfter");
            panel.Children.Add(after);

            bool journalled = preview.JournalSnapshot != null &&
                              !preview.JournalSnapshot.Truncated &&
                              preview.JournalSnapshot.Kind != Tools.JournalRevertKind.None;
            panel.Children.Add(new ThemeText(Localization.Strings.T(
                journalled ? "S.Journal.WillJournal"
                : preview.ToolName == Tools.ToolNames.CreateDataTable
                    ? "S.Tools.UndoSheet" : "S.Tools.UndoDepends", lang), 10.5, dim: true));

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };
            var cancel = MakeButton(Localization.Strings.T("S.Tools.ConfirmCancel", lang), false);
            var apply = MakeButton(Localization.Strings.T("S.Tools.ConfirmApply", lang), true);
            // Esc and Enter both mean the SAFE choice (do not write).
            cancel.IsCancel = true; cancel.IsDefault = true;
            System.Windows.Automation.AutomationProperties.SetAutomationId(cancel, "OMNIX.WritePreviewCancel");
            System.Windows.Automation.AutomationProperties.SetAutomationId(apply, "OMNIX.WritePreviewApply");
            cancel.Click += delegate { window.DialogResult = false; window.Close(); };
            apply.Click += delegate { confirmed = true; window.DialogResult = true; window.Close(); };
            buttons.Children.Add(cancel);
            buttons.Children.Add(apply);
            panel.Children.Add(buttons);

            window.Content = panel;
            try
            {
                ShowOwned(window);
            }
            catch (Exception ex)
            {
                // Write confirmation fails CLOSED.
                Logger.Error("ui", "Write-preview dialog failed", ex);
                return false;
            }
            return confirmed;
        }

        private static void ShowOwned(Window window)
        {
            Window owner = GetActiveWindow();
            if (owner != null && !object.ReferenceEquals(owner, window))
            {
                window.Owner = owner;
                // Centre on the Office window's monitor, not always primary.
                window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            window.ShowDialog();
        }

        private static Window GetActiveWindow()
        {
            try
            {
                return Application.Current != null ? Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) : null;
            }
            catch
            {
                return null;
            }
        }
    }
}
