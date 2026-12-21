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

        /// <summary>
        /// Cross-app handoff confirmation with the EXACT preview that would
        /// be stored (share) or attached (receive). Returns 1 = confirm,
        /// 2 = discard (only when offered), 0 = cancel. Esc/Enter mean the
        /// safe choice (cancel); a dialog failure is also cancel — sharing
        /// or attaching must be a deliberate click.
        /// </summary>
        public static int ConfirmHandoff(string title, string explanation,
            string preview, string confirmLabel, bool offerDiscard)
        {
            int choice = 0;
            string lang = Lang;
            bool fa = Localization.Strings.IsPersian(lang);
            var window = BuildShell(title);
            window.FlowDirection = fa ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            var panel = new StackPanel { Margin = new Thickness(16), MinWidth = Math.Min(380, SystemParameters.WorkArea.Width * 0.9) };
            panel.Children.Add(new ThemeText(title, 14, bold: true));
            panel.Children.Add(new ThemeText(explanation, 11.5, dim: true));
            var previewBox = new TextBox
            {
                Text = preview ?? "",
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = 260,
                FontSize = 11.5,
                Margin = new Thickness(0, 8, 0, 4),
                Background = Safe("B.Surface"),
                Foreground = Safe("B.Foreground", Brushes.Black),
                BorderBrush = Safe("B.Border"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 6, 8, 6)
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(
                previewBox, "OMNIX.HandoffPreview");
            panel.Children.Add(previewBox);
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };
            var cancel = MakeButton(Localization.Strings.T("S.Privacy.Cancel", lang), false);
            cancel.IsCancel = true; cancel.IsDefault = true;
            System.Windows.Automation.AutomationProperties.SetAutomationId(cancel, "OMNIX.HandoffCancel");
            cancel.Click += delegate { window.DialogResult = false; window.Close(); };
            buttons.Children.Add(cancel);
            if (offerDiscard)
            {
                var discard = MakeButton(Localization.Strings.T("S.Handoff.Discard", lang), false);
                System.Windows.Automation.AutomationProperties.SetAutomationId(discard, "OMNIX.HandoffDiscard");
                discard.Click += delegate { choice = 2; window.DialogResult = true; window.Close(); };
                buttons.Children.Add(discard);
            }
            var confirm = MakeButton(confirmLabel, true);
            System.Windows.Automation.AutomationProperties.SetAutomationId(confirm, "OMNIX.HandoffConfirm");
            confirm.Click += delegate { choice = 1; window.DialogResult = true; window.Close(); };
            buttons.Children.Add(confirm);
            panel.Children.Add(buttons);
            window.Content = panel;
            try { ShowOwned(window); }
            catch (Exception ex)
            {
                Logger.Error("ui", "Handoff confirmation dialog failed", ex);
                return 0;
            }
            return choice;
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

            panel.Children.Add(new ThemeText(Localization.Strings.T("S.Dialog.Before", lang), 12, dim: true));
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
            System.Windows.Automation.AutomationProperties.SetAutomationId(before, "OMNIX.WritePreviewBefore");
            System.Windows.Automation.AutomationProperties.SetName(
                before, Localization.Strings.T("S.Dialog.Before", lang));
            panel.Children.Add(before);

            panel.Children.Add(new ThemeText(Localization.Strings.T(
                hasDiff ? "S.Dialog.AfterExact" : "S.Dialog.After", lang), 12, dim: true));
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
            System.Windows.Automation.AutomationProperties.SetName(
                after, Localization.Strings.T("S.Dialog.After", lang));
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

        /// <summary>
        /// Provider failover suggestion (AiGateway.SuggestFailover). OMNIX
        /// never silently moves Office data to another provider: switching
        /// is this explicit click, and Esc/Enter keep the current provider.
        /// retry=true offers switch+resend (nothing written yet);
        /// retry=false offers switch-only for the next message.
        /// </summary>
        public static bool ConfirmFailover(string candidateDisplayName, bool retry)
        {
            bool accepted = false;
            string lang = Lang;
            bool fa = Localization.Strings.IsPersian(lang);
            var window = BuildShell(Localization.Strings.T("S.Failover.Title", lang));
            window.FlowDirection = fa ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new ThemeText(
                string.Format(
                    Localization.Strings.T(
                        retry ? "S.Failover.TextRetry" : "S.Failover.TextSwitchOnly", lang),
                    Localization.BidiText.ForUi(candidateDisplayName, fa)),
                13, bold: true));

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };
            var keep = MakeButton(Localization.Strings.T("S.Failover.KeepCurrent", lang), false);
            var switchButton = MakeButton(
                Localization.Strings.T(
                    retry ? "S.Failover.SwitchRetry" : "S.Failover.SwitchOnly", lang), true);
            keep.IsCancel = true; keep.IsDefault = true;
            System.Windows.Automation.AutomationProperties.SetAutomationId(keep, "OMNIX.FailoverKeep");
            System.Windows.Automation.AutomationProperties.SetAutomationId(switchButton, "OMNIX.FailoverSwitch");
            keep.Click += delegate { window.DialogResult = false; window.Close(); };
            switchButton.Click += delegate { accepted = true; window.DialogResult = true; window.Close(); };
            buttons.Children.Add(keep);
            buttons.Children.Add(switchButton);
            panel.Children.Add(buttons);
            window.Content = panel;
            try
            {
                ShowOwned(window);
            }
            catch (Exception ex)
            {
                // A dialog that could not be shown is a "keep current".
                Logger.Error("ui", "Failover confirmation dialog failed", ex);
                return false;
            }
            return accepted;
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
