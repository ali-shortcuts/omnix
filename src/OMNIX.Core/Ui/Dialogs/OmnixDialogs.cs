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

        // The pane theme is merged per-view (ThemeManager.ApplyTo), NOT
        // into Application.Current, so resolving B.* from Application
        // resources silently fell back to white/black: every dialog was
        // light-themed even in Dark mode. Load the effective theme
        // dictionary directly, merge it into the dialog window, and
        // resolve brushes from it. Fresh per dialog (DispatcherObject
        // thread affinity), like Strings.DictionaryFor.
        [ThreadStatic] private static ResourceDictionary _theme;

        private static ResourceDictionary LoadTheme()
        {
            try
            {
                // EffectiveThemeUri encodes High Contrast > Dark/Light,
                // so dialogs follow forced colours like the pane does.
                return new ResourceDictionary
                {
                    Source = new Uri(Theming.ThemeManager.Instance.EffectiveThemeUri)
                };
            }
            catch (Exception ex)
            {
                Logger.Error("ui", "Dialog theme load failed", ex);
                return new ResourceDictionary();
            }
        }

        private static Window BuildShell(string title)
        {
            _theme = LoadTheme();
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
                Foreground = Safe("B.Foreground", Brushes.Black),
                UseLayoutRounding = true
            };
            w.Resources.MergedDictionaries.Add(_theme);
            try
            {
                w.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri(
                        "pack://application:,,,/OMNIX.Core;component/Ui/Resources/Controls.xaml")
                });
            }
            catch { /* themed scrollbar/tooltip only; never block a dialog */ }
            // Screen readers / font fallback follow the UI language, and
            // the title bar follows Dark mode (WPF chrome otherwise stays
            // light above a dark dialog body).
            bool fa = Localization.Strings.IsPersian(Lang);
            w.Language = System.Windows.Markup.XmlLanguage.GetLanguage(
                fa ? "fa-AF" : "en-US");
            w.SourceInitialized += delegate
            {
                try
                {
                    bool dark = Theming.ThemeManager.Instance.IsDarkEffective &&
                                !Theming.ThemeManager.Instance.IsHighContrastEffective;
                    var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
                    int useDark = dark ? 1 : 0;
                    // DWMWA_USE_IMMERSIVE_DARK_MODE: 20 on current
                    // Windows, 19 on older builds; failure is cosmetic.
                    if (DwmSetWindowAttribute(hwnd, 20, ref useDark, 4) != 0)
                        DwmSetWindowAttribute(hwnd, 19, ref useDark, 4);
                }
                catch { /* title-bar tint only; never block the dialog */ }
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
                // Build the brush from the C.* colour directly: the B.*
                // brushes carry a DynamicResource colour that only
                // resolves once inside a themed tree, which a code-built
                // dialog assigning local values cannot rely on.
                if (_theme != null && key.StartsWith("B.", StringComparison.Ordinal))
                {
                    string colorKey = "C." + key.Substring(2);
                    if (_theme.Contains(colorKey) && _theme[colorKey] is Color)
                        return new SolidColorBrush((Color)_theme[colorKey]);
                }
                object v = _theme != null && _theme.Contains(key) ? _theme[key] : null;
                if (!(v is Brush) && Application.Current != null)
                    v = Application.Current.TryFindResource(key);
                return v as Brush ?? fallback;
            }
            catch { return fallback; }
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(
            IntPtr hwnd, int attribute, ref int value, int size);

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
            else
            {
                b.Background = Safe("B.Surface");
                b.Foreground = Safe("B.Foreground", Brushes.Black);
                b.BorderBrush = Safe("B.Border", Brushes.Gray);
            }
            System.Windows.Automation.AutomationProperties.SetName(b, label);
            FlatButton.Apply(b); // themed hover/focus, 24px target
            return b;
        }

        /// <summary>Preview text boxes: border lives in a style (not a
        /// local value) so the keyboard-focus trigger can thicken it to
        /// the accent — the default TextBox focus cue is invisible on
        /// the dark dialog surface.</summary>
        private static Style PreviewBoxStyle()
        {
            var style = new Style(typeof(TextBox));
            style.Setters.Add(new Setter(Control.BorderBrushProperty,
                Safe("B.Border", Brushes.Gray)));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty,
                new Thickness(1)));
            var focused = new Trigger
            { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
            focused.Setters.Add(new Setter(Control.BorderBrushProperty,
                Safe("B.Accent", Brushes.MediumPurple)));
            focused.Setters.Add(new Setter(Control.BorderThicknessProperty,
                new Thickness(2)));
            style.Triggers.Add(focused);
            return style;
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
                panel.Children.Add(new ThemeText(
                    Localization.BidiText.ForUi(detailLine, fa), 11, dim: true));

            var rememberBox = new CheckBox
            {
                Content = Localization.Strings.T("S.Privacy.SessionRemember", lang),
                Foreground = Safe("B.Foreground", Brushes.Black),
                FontSize = 12,
                MinHeight = 24,
                VerticalContentAlignment = VerticalAlignment.Center,
                FocusVisualStyle = FlatButton.FocusVisualStyle,
                Margin = new Thickness(0, 8, 0, 4)
            };
            panel.Children.Add(rememberBox);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                // Physical alignment: end side is Right in LTR, Left in RTL.
                HorizontalAlignment = fa ? HorizontalAlignment.Left
                                         : HorizontalAlignment.Right,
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
                ShowOwned(window, no);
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
                FlowDirection = Markdown.MarkdownRenderer.DetectFlowDirection(preview),
                Background = Safe("B.Surface"),
                Foreground = Safe("B.Foreground", Brushes.Black),
                CaretBrush = Safe("B.Foreground", Brushes.Black),
                Style = PreviewBoxStyle(),
                Padding = new Thickness(8, 6, 8, 6)
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(
                previewBox, "OMNIX.HandoffPreview");
            System.Windows.Automation.AutomationProperties.SetName(
                previewBox, title);
            panel.Children.Add(previewBox);
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                // Physical alignment: end side is Right in LTR, Left in RTL.
                HorizontalAlignment = fa ? HorizontalAlignment.Left
                                         : HorizontalAlignment.Right,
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
            try { ShowOwned(window, cancel); }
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
            string safeTitle = Localization.BidiText.StripSpoofingControls(preview.Title);
            var window = BuildShell(safeTitle.Length > 0 ? safeTitle : Localization.Strings.T("S.Tools.ConfirmTitle", lang));
            // Long diffs scroll inside their text area; BuildShell caps
            // the dialog itself to the work area.
            bool fa = Localization.Strings.IsPersian(lang);
            window.FlowDirection = fa ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            bool hasDiff = preview.Diff != null && preview.Diff.Entries != null
                           && preview.Diff.Entries.Count > 0;

            var panel = new StackPanel { Margin = new Thickness(16), MinWidth = Math.Min(380, SystemParameters.WorkArea.Width * 0.9) };
            panel.Children.Add(new ThemeText(
                Localization.BidiText.ForUi(safeTitle, fa), 14, bold: true));

            // Deterministic target chip line (general preview-diff): exact
            // sheet/range, slide or paragraph this write will touch.
            string targetLabel = Localization.BidiText.StripSpoofingControls(preview.TargetLabel);
            if (string.IsNullOrEmpty(targetLabel) &&
                preview.Citations != null && preview.Citations.Count > 0)
                targetLabel = preview.Citations[0].Format(fa);
            if (!string.IsNullOrEmpty(targetLabel))
                panel.Children.Add(new ThemeText(
                    string.Format(Localization.Strings.T("S.Journal.Target", lang),
                        Localization.BidiText.ForUi(targetLabel, fa)), 11.5, dim: true));

            // Compact summary first; exact Before/After details live in a
            // collapsed, scrollable expander — never a modal text wall.
            // Summary/details render in the selected UI language even when
            // sheet names were authored in the other language.
            panel.Children.Add(new ThemeText(
                Localization.Strings.T("S.Dialog.Summary", lang), 12, bold: true));
            string summary = fa ? preview.SummaryFa : preview.SummaryEn;
            if (string.IsNullOrEmpty(summary) && hasDiff)
                summary = preview.Diff.SummaryText(fa);
            if (string.IsNullOrEmpty(summary))
                summary = !string.IsNullOrEmpty(targetLabel)
                    ? targetLabel : (preview.After ?? "");
            var summaryText = new ThemeText(
                Localization.BidiText.ForUi(
                    Localization.BidiText.StripSpoofingControls(summary), fa), 12);
            System.Windows.Automation.AutomationProperties.SetAutomationId(
                summaryText, "OMNIX.WritePreviewSummary");
            panel.Children.Add(summaryText);

            bool journalled = preview.JournalSnapshot != null &&
                              !preview.JournalSnapshot.Truncated &&
                              preview.JournalSnapshot.Kind != Tools.JournalRevertKind.None;
            panel.Children.Add(new ThemeText(Localization.Strings.T(
                preview.Safety == Tools.WriteSafety.SafeNewSheets
                    ? "S.Dialog.SafeNewSheets"
                    : journalled ? "S.Journal.WillJournal"
                    : preview.ToolName == Tools.ToolNames.CreateDataTable
                        ? "S.Tools.UndoSheet" : "S.Tools.UndoDepends", lang), 10.5, dim: true));

            string details = fa ? preview.DetailsFa : preview.DetailsEn;
            if (string.IsNullOrEmpty(details) && hasDiff)
                details = preview.Diff.ToText(fa);
            if (string.IsNullOrEmpty(details))
                details = Localization.Strings.T("S.Dialog.Before", lang) + " " +
                          (preview.Before ?? "") + "\n" +
                          Localization.Strings.T("S.Dialog.AfterExact", lang) + "\n" +
                          (preview.After ?? "");
            var after = new TextBox
            {
                FlowDirection = fa ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                Text = Localization.BidiText.StripSpoofingControls(details),
                IsReadOnly = true,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 160,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Background = Safe("B.Surface"),
                Foreground = Safe("B.Foreground", Brushes.Black),
                CaretBrush = Safe("B.Foreground", Brushes.Black),
                Style = PreviewBoxStyle(),
                Padding = new Thickness(8, 6, 8, 6)
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(after, "OMNIX.WritePreviewAfter");
            System.Windows.Automation.AutomationProperties.SetName(
                after, Localization.Strings.T("S.Dialog.Details", lang));
            var expander = new Expander
            {
                Header = Localization.Strings.T("S.Dialog.Details", lang),
                FontSize = 11.5,
                Foreground = Safe("B.ForegroundDim", Brushes.Gray),
                Margin = new Thickness(0, 6, 0, 0),
                IsExpanded = false,
                Content = after
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(
                expander, "OMNIX.WritePreviewDetails");
            panel.Children.Add(expander);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                // Physical alignment: end side is Right in LTR, Left in RTL.
                HorizontalAlignment = fa ? HorizontalAlignment.Left
                                         : HorizontalAlignment.Right,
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
                ShowOwned(window, cancel);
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
                // Physical alignment: end side is Right in LTR, Left in RTL.
                HorizontalAlignment = fa ? HorizontalAlignment.Left
                                         : HorizontalAlignment.Right,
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
                ShowOwned(window, keep);
            }
            catch (Exception ex)
            {
                // A dialog that could not be shown is a "keep current".
                Logger.Error("ui", "Failover confirmation dialog failed", ex);
                return false;
            }
            return accepted;
        }

        // Wrap the dialog body in a scroller capped to the work area:
        // BuildShell's MaxHeight alone clipped tall content (write
        // preview before+after+buttons on a small or high-DPI screen)
        // and the confirm/cancel buttons became unreachable.
        private static void MakeScrollable(Window window)
        {
            var content = window.Content as UIElement;
            if (content == null || content is ScrollViewer) return;
            window.Content = new ScrollViewer
            {
                Content = content,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MaxHeight = Math.Max(280,
                    SystemParameters.WorkArea.Height * 0.88)
            };
        }

        /// <summary>Destructive-action confirmation (clear chat, delete
        /// saved recipes): these previously ran on a single menu/button
        /// click with no way back. Title/confirm are existing
        /// localization keys passed by the caller; Esc/Enter mean the
        /// safe choice and a dialog failure is also a "no".</summary>
        public static bool ConfirmDestructive(string titleKey, string confirmKey)
        {
            return ConfirmDestructive(titleKey, confirmKey, null);
        }

        /// <summary>Same, with a caller-formatted detail line naming the
        /// exact thing about to be consumed (e.g. one tracked change:
        /// type, author, text) so the confirmation is never blind.</summary>
        public static bool ConfirmDestructive(string titleKey, string confirmKey,
            string detailText)
        {
            bool confirmed = false;
            string lang = Lang;
            bool fa = Localization.Strings.IsPersian(lang);
            var window = BuildShell(Localization.Strings.T(titleKey, lang));
            window.FlowDirection = fa ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new ThemeText(
                Localization.Strings.T(titleKey, lang), 13, bold: true));
            if (!string.IsNullOrWhiteSpace(detailText))
                panel.Children.Add(new ThemeText(detailText, 12));
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = fa ? HorizontalAlignment.Left
                                         : HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };
            var cancel = MakeButton(Localization.Strings.T("S.Privacy.Cancel", lang), false);
            var confirm = MakeButton(Localization.Strings.T(confirmKey, lang), true);
            cancel.IsCancel = true; cancel.IsDefault = true;
            System.Windows.Automation.AutomationProperties.SetAutomationId(cancel, "OMNIX.DestructiveCancel");
            System.Windows.Automation.AutomationProperties.SetAutomationId(confirm, "OMNIX.DestructiveConfirm");
            cancel.Click += delegate { window.DialogResult = false; window.Close(); };
            confirm.Click += delegate { confirmed = true; window.DialogResult = true; window.Close(); };
            buttons.Children.Add(cancel);
            buttons.Children.Add(confirm);
            panel.Children.Add(buttons);
            window.Content = panel;
            try { ShowOwned(window, cancel); }
            catch (Exception ex)
            {
                Logger.Error("ui", "Destructive confirmation dialog failed", ex);
                return false;
            }
            return confirmed;
        }

        private static void ShowOwned(Window window, Button safeButton)
        {
            MakeScrollable(window);
            // Predictable keyboard/screen-reader start: focus lands on
            // the SAFE choice (also the default), not on whichever
            // checkbox/preview box happens to be first in tab order.
            if (safeButton != null)
            {
                System.Windows.Input.FocusManager.SetFocusedElement(window, safeButton);
                window.Loaded += delegate { safeButton.Focus(); };
            }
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
