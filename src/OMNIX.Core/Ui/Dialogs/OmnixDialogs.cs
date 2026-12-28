using System;
using System.Collections.Generic;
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

        // Brush re-resolvers for the dialog being built/shown.
        // Safe() snapshots colours into local brushes, so swapping
        // the merged dictionary alone never recoloured the code-
        // built controls: toggling Windows High Contrast or dark
        // mode while a confirmation was open left the modal in the
        // old palette (the pane flipped, the dialog did not).
        // Every themed property registers here; BuildShell
        // subscribes to ThemeChanged and re-runs them.
        [ThreadStatic] private static List<Action> _themeRefreshers;

        private static void Themed(DependencyObject element,
            DependencyProperty property, string key, Brush fallback)
        {
            element.SetValue(property, Safe(key, fallback));
            if (_themeRefreshers != null)
                _themeRefreshers.Add(() =>
                    element.SetValue(property, Safe(key, fallback)));
        }

        private static void RegisterThemeRefresh(Action refresh)
        {
            if (_themeRefreshers != null) _themeRefreshers.Add(refresh);
        }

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
            _themeRefreshers = new List<Action>();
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
                MaxHeight = SystemParameters.WorkArea.Height * 0.92,
                // Arial-like like every pane view (dialogs used to
                // fall back to Segoe UI, smaller than the pane).
                FontFamily = new System.Windows.Media.FontFamily("Arial, Tahoma"),
                FontSize = 13.5,
                Background = Safe("B.Background"),
                Foreground = Safe("B.Foreground", Brushes.Black),
                UseLayoutRounding = true
            };
            w.Resources.MergedDictionaries.Add(_theme);
            Themed(w, Control.BackgroundProperty, "B.Background",
                Brushes.White);
            Themed(w, Control.ForegroundProperty, "B.Foreground",
                Brushes.Black);
            // Follow day/night + High Contrast flips while open:
            // reload the dictionary (DynamicResource template parts
            // follow it) and re-resolve every snapshot brush.
            // Capture THIS dialog's refresher list: the ThreadStatic
            // slot is another thread's (or another dialog's) when
            // ThemeManager raises off the UI thread, which every
            // other subscriber already marshals against.
            var refreshers = _themeRefreshers;
            Action onThemeChanged = null;
            onThemeChanged = delegate
            {
                if (!w.Dispatcher.CheckAccess())
                {
                    w.Dispatcher.BeginInvoke(onThemeChanged);
                    return;
                }
                try
                {
                    var fresh = LoadTheme();
                    w.Resources.MergedDictionaries.Remove(_theme);
                    _theme = fresh;
                    w.Resources.MergedDictionaries.Add(_theme);
                    foreach (var refresh in refreshers)
                    {
                        // One throwing refresher must not abort
                        // the rest of the palette.
                        try { refresh(); } catch { }
                    }
                    // Title bar follows the flip too, not only
                    // SourceInitialized.
                    var hwnd = new System.Windows.Interop
                        .WindowInteropHelper(w).Handle;
                    if (hwnd != IntPtr.Zero)
                    {
                        bool dark = Theming.ThemeManager.Instance
                                .IsDarkEffective &&
                            !Theming.ThemeManager.Instance
                                .IsHighContrastEffective;
                        int useDark = dark ? 1 : 0;
                        if (DwmSetWindowAttribute(hwnd, 20,
                                ref useDark, 4) != 0)
                            DwmSetWindowAttribute(hwnd, 19,
                                ref useDark, 4);
                    }
                }
                catch (Exception ex)
                {
                    Logger.Error("ui", "Dialog theme refresh failed", ex);
                }
            };
            Theming.ThemeManager.Instance.ThemeChanged += onThemeChanged;
            w.Closed += delegate
            {
                Theming.ThemeManager.Instance.ThemeChanged -= onThemeChanged;
                if (object.ReferenceEquals(_themeRefreshers, refreshers))
                    _themeRefreshers = null;
            };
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
            // Ctrl+C is the pane's stop key (no Stop button):
            // in a modal confirmation it did nothing, forcing
            // Esc/click first. With no text selection to copy,
            // Ctrl+C closes as the safe cancel (DialogResult
            // false, exactly like Esc/IsCancel).
            w.PreviewKeyDown += delegate(object sender,
                System.Windows.Input.KeyEventArgs e)
            {
                // Exactly Ctrl: Ctrl+Shift+C / Ctrl+Alt+C are not
                // copy and must not cancel either (pane rule).
                if (e.Key != System.Windows.Input.Key.C ||
                    System.Windows.Input.Keyboard.Modifiers !=
                    System.Windows.Input.ModifierKeys.Control)
                    return;
                // A selection anywhere in the dialog wins, not
                // only in the focused box: select preview text,
                // Tab to Apply, Ctrl+C used to cancel instead of
                // copying the still-lit selection.
                if (FindSelectedTextBox(w) != null) return;
                RuntimeDiagnosticJournal.Ui("dialog_ctrl_c_cancel");
                e.Handled = true;
                try { w.DialogResult = false; } catch { }
                w.Close();
            };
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

        private static System.Windows.Controls.Primitives.TextBoxBase
            FindSelectedTextBox(DependencyObject parent)
        {
            int count = System.Windows.Media.VisualTreeHelper
                .GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = System.Windows.Media.VisualTreeHelper
                    .GetChild(parent, i);
                var box = child as
                    System.Windows.Controls.Primitives.TextBoxBase;
                // SelectionLength is on TextBox, not TextBoxBase;
                // RichTextBox exposes its selection as a range.
                var textBox = box as TextBox;
                var richBox = box as RichTextBox;
                if (box != null && box.IsVisible &&
                    ((textBox != null &&
                      textBox.SelectionLength > 0) ||
                     (richBox != null &&
                      !richBox.Selection.IsEmpty)))
                    return box;
                var nested = FindSelectedTextBox(child);
                if (nested != null) return nested;
            }
            return null;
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
                Themed(this, TextBlock.ForegroundProperty,
                    dim ? "B.ForegroundDim" : "B.Foreground",
                    Brushes.Black);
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
                Themed(b, Control.BackgroundProperty, "B.Accent",
                    Brushes.MediumPurple);
                Themed(b, Control.ForegroundProperty,
                    "B.AccentForeground", Brushes.White);
                Themed(b, Control.BorderBrushProperty, "B.Accent",
                    Brushes.MediumPurple);
            }
            else
            {
                Themed(b, Control.BackgroundProperty, "B.Surface",
                    Brushes.White);
                Themed(b, Control.ForegroundProperty, "B.Foreground",
                    Brushes.Black);
                Themed(b, Control.BorderBrushProperty, "B.Border",
                    Brushes.Gray);
            }
            System.Windows.Automation.AutomationProperties.SetName(b, label);
            FlatButton.Apply(b); // themed hover/focus, 24px target
            return b;
        }

        private static void ApplyPreviewTheme(TextBox box)
        {
            Themed(box, Control.BackgroundProperty, "B.Surface",
                Brushes.White);
            Themed(box, Control.ForegroundProperty, "B.Foreground",
                Brushes.Black);
            Themed(box, TextBox.CaretBrushProperty, "B.Foreground",
                Brushes.Black);
            box.Style = PreviewBoxStyle();
            // Style setters snapshot brushes and seal on apply:
            // rebuild the style on a theme flip.
            RegisterThemeRefresh(() => box.Style = PreviewBoxStyle());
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
            // Themed selection like every pane text surface: the
            // default system-blue selection escaped Dark/HC themes.
            style.Setters.Add(new Setter(
                System.Windows.Controls.Primitives.TextBoxBase.SelectionBrushProperty,
                Safe("B.Accent", Brushes.MediumPurple)));
            style.Setters.Add(new Setter(
                System.Windows.Controls.Primitives.TextBoxBase.SelectionTextBrushProperty,
                Safe("B.AccentForeground", Brushes.White)));
            style.Setters.Add(new Setter(
                System.Windows.Controls.Primitives.TextBoxBase.SelectionOpacityProperty,
                1.0));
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
        /// Stop (pane button via ct, or Ctrl+C inside the modal —
        /// the pane is unreachable while a modal is open) closes it
        /// with the safe choice immediately.
        /// </summary>
        public static Tuple<bool, bool> ConfirmCloudSend(string providerDisplayName, string detailLine,
            string textKey = "S.Privacy.ConfirmText")
        {
            return ConfirmCloudSend(providerDisplayName, detailLine,
                System.Threading.CancellationToken.None, null, textKey);
        }

        public static Tuple<bool, bool> ConfirmCloudSend(
            string providerDisplayName, string detailLine,
            System.Threading.CancellationToken ct, Action onStop,
            string textKey = "S.Privacy.ConfirmText")
        {
            bool allowed = false;
            bool remember = false;

            string lang = Lang;
            bool fa = Localization.Strings.IsPersian(lang);
            var window = BuildShell(Localization.Strings.T("S.Privacy.ConfirmTitle", lang));
            window.FlowDirection = fa ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            var panel = new StackPanel { Margin = new Thickness(16) };

            // Provider name can be user-typed (Custom endpoint) and
            // the detail line names the document: strip bidi
            // override controls like every other approval surface,
            // so neither can visually reverse what is approved.
            panel.Children.Add(new ThemeText(
                string.Format(Localization.Strings.T(textKey, lang),
                    Localization.BidiText.ForUi(
                        Localization.BidiText.StripSpoofingControls(
                            providerDisplayName), fa)), 13, bold: true));
            if (!string.IsNullOrEmpty(detailLine))
                panel.Children.Add(new ThemeText(
                    Localization.BidiText.ForUi(
                        Localization.BidiText.StripSpoofingControls(
                            detailLine), fa), 11, dim: true));

            var rememberBox = new CheckBox
            {
                Content = Localization.Strings.T("S.Privacy.SessionRemember", lang),
                FontSize = 12,
                MinHeight = 24,
                VerticalContentAlignment = VerticalAlignment.Center,
                FocusVisualStyle = FlatButton.FocusVisualStyle,
                Margin = new Thickness(0, 8, 0, 4)
            };
            Themed(rememberBox, Control.ForegroundProperty,
                "B.Foreground", Brushes.Black);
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
            no.Click += delegate { RuntimeDiagnosticJournal.Ui("dialog_cloud_send_cancel"); window.DialogResult = false; window.Close(); };
            yes.Click += delegate { RuntimeDiagnosticJournal.Ui("dialog_cloud_send_allow"); allowed = true; window.DialogResult = true; window.Close(); };
            rememberBox.Checked += delegate { RuntimeDiagnosticJournal.Ui("dialog_cloud_send_remember_on"); remember = true; };
            rememberBox.Unchecked += delegate { RuntimeDiagnosticJournal.Ui("dialog_cloud_send_remember_off"); remember = false; };
            buttons.Children.Add(no);
            buttons.Children.Add(yes);
            panel.Children.Add(buttons);

            window.Content = panel;
            try
            {
                ShowOwned(window, no, ct, onStop);
            }
            catch (Exception ex)
            {
                // Privacy confirmation fails CLOSED: a dialog that could
                // not be shown is a "no", never an implicit allow.
                Logger.Error("ui", "Cloud-send confirmation dialog failed", ex);
                RuntimeDiagnosticJournal.Ui("dialog_cloud_send_outcome",
                    "allowed=False;remember=False;failed=True");
                return Tuple.Create(false, false);
            }
            // Outcome particle also covers the window X (no click).
            RuntimeDiagnosticJournal.Ui("dialog_cloud_send_outcome",
                "allowed=" + allowed + ";remember=" + remember);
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
            // Approval dialogs strip bidi spoofing like
            // ConfirmWritePreview: title/explanation/preview are
            // caller/model/document text a U+202E could reverse.
            string safeTitle = Localization.BidiText
                .StripSpoofingControls(title);
            var window = BuildShell(safeTitle);
            window.FlowDirection = fa ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            var panel = new StackPanel { Margin = new Thickness(16), MinWidth = Math.Max(0, Math.Min(380, SystemParameters.WorkArea.Width * 0.9) - 32) };
            panel.Children.Add(new ThemeText(
                Localization.BidiText.ForUi(safeTitle, fa), 14, bold: true));
            panel.Children.Add(new ThemeText(
                Localization.BidiText.ForUi(
                    Localization.BidiText.StripSpoofingControls(
                        explanation), fa), 11.5, dim: true));
            var previewBox = new TextBox
            {
                Text = Localization.BidiText.StripSpoofingControls(
                    preview ?? ""),
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = 260,
                FontSize = 11.5,
                Margin = new Thickness(0, 8, 0, 4),
                FlowDirection = Markdown.MarkdownRenderer.DetectFlowDirection(preview),
                // brushes/style applied (and theme-registered)
                // right after construction below
                Padding = new Thickness(8, 6, 8, 6)
            };
            ApplyPreviewTheme(previewBox);
            System.Windows.Automation.AutomationProperties.SetAutomationId(
                previewBox, "OMNIX.HandoffPreview");
            System.Windows.Automation.AutomationProperties.SetName(
                previewBox, safeTitle);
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
            cancel.Click += delegate { RuntimeDiagnosticJournal.Ui("dialog_handoff_cancel"); window.DialogResult = false; window.Close(); };
            buttons.Children.Add(cancel);
            if (offerDiscard)
            {
                var discard = MakeButton(Localization.Strings.T("S.Handoff.Discard", lang), false);
                System.Windows.Automation.AutomationProperties.SetAutomationId(discard, "OMNIX.HandoffDiscard");
                discard.Click += delegate { RuntimeDiagnosticJournal.Ui("dialog_handoff_discard"); choice = 2; window.DialogResult = true; window.Close(); };
                buttons.Children.Add(discard);
            }
            var confirm = MakeButton(confirmLabel, true);
            System.Windows.Automation.AutomationProperties.SetAutomationId(confirm, "OMNIX.HandoffConfirm");
            confirm.Click += delegate { RuntimeDiagnosticJournal.Ui("dialog_handoff_confirm"); choice = 1; window.DialogResult = true; window.Close(); };
            buttons.Children.Add(confirm);
            panel.Children.Add(buttons);
            window.Content = panel;
            try { ShowOwned(window, cancel); }
            catch (Exception ex)
            {
                Logger.Error("ui", "Handoff confirmation dialog failed", ex);
                RuntimeDiagnosticJournal.Ui("dialog_handoff_outcome",
                    "choice=0;failed=True");
                return 0;
            }
            RuntimeDiagnosticJournal.Ui("dialog_handoff_outcome",
                "choice=" + choice);
            return choice;
        }

        /// <summary>Write tool preview (before/after) — returns true when user applies.
        /// Stop (ct, or Ctrl+C inside the modal) closes it unapplied.</summary>
        public static bool ConfirmWritePreview(Tools.WritePreview preview)
        {
            return ConfirmWritePreview(preview,
                System.Threading.CancellationToken.None, null);
        }

        public static bool ConfirmWritePreview(Tools.WritePreview preview,
            System.Threading.CancellationToken ct, Action onStop)
        {
            if (preview == null) return false; // fail closed
            bool confirmed = false;
            string lang = Lang;
            // One language only: Persian title where the adapter
            // supplied one, never the English phrase in a fa dialog.
            string safeTitle = Localization.BidiText.StripSpoofingControls(
                Localization.Strings.IsPersian(lang) &&
                !string.IsNullOrEmpty(preview.TitleFa)
                    ? preview.TitleFa : preview.Title);
            var window = BuildShell(safeTitle.Length > 0 ? safeTitle : Localization.Strings.T("S.Tools.ConfirmTitle", lang));
            // Long diffs scroll inside their text area; BuildShell caps
            // the dialog itself to the work area.
            bool fa = Localization.Strings.IsPersian(lang);
            window.FlowDirection = fa ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            bool hasDiff = preview.Diff != null && preview.Diff.Entries != null
                           && preview.Diff.Entries.Count > 0;

            var panel = new StackPanel { Margin = new Thickness(16), MinWidth = Math.Max(0, Math.Min(380, SystemParameters.WorkArea.Width * 0.9) - 32) };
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
                Tools.ConfirmationPresentation.IsEvidenceOnly(preview)
                    ? "S.Journal.EvidenceOnlyWarning"
                    : preview.Safety == Tools.WriteSafety.SafeNewSheets
                    ? "S.Dialog.SafeNewSheets"
                    : journalled ? "S.Journal.WillJournal"
                    : preview.ToolName == Tools.ToolNames.CreateDataTable
                        ? "S.Tools.UndoSheet" : "S.Tools.UndoDepends", lang), 11, dim: true));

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
                // Direction follows the DETAILS text, not the UI
                // language (like the handoff preview): English sheet
                // data in a fa dialog rendered RTL and scrambled
                // punctuation/numbers, and vice versa.
                FlowDirection = Markdown.MarkdownRenderer.DetectFlowDirection(details, fa),
                Text = Localization.BidiText.StripSpoofingControls(details),
                IsReadOnly = true,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 160,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                // brushes/style applied (and theme-registered)
                // right after construction below
                Padding = new Thickness(8, 6, 8, 6)
            };
            ApplyPreviewTheme(after);
            System.Windows.Automation.AutomationProperties.SetAutomationId(after, "OMNIX.WritePreviewAfter");
            System.Windows.Automation.AutomationProperties.SetName(
                after, Localization.Strings.T("S.Dialog.Details", lang));
            var expander = new Expander
            {
                Header = Localization.Strings.T("S.Dialog.Details", lang),
                FontSize = 11.5,
                // foreground theme-registered below
                Margin = new Thickness(0, 6, 0, 0),
                IsExpanded = false,
                Content = after
            };
            Themed(expander, Control.ForegroundProperty,
                "B.ForegroundDim", Brushes.Gray);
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
            cancel.Click += delegate { RuntimeDiagnosticJournal.Ui("dialog_write_preview_cancel"); window.DialogResult = false; window.Close(); };
            apply.Click += delegate { RuntimeDiagnosticJournal.Ui("dialog_write_preview_apply"); confirmed = true; window.DialogResult = true; window.Close(); };
            expander.Expanded += delegate { RuntimeDiagnosticJournal.Ui("dialog_write_preview_details_expanded"); };
            expander.Collapsed += delegate { RuntimeDiagnosticJournal.Ui("dialog_write_preview_details_collapsed"); };
            buttons.Children.Add(cancel);
            buttons.Children.Add(apply);
            panel.Children.Add(buttons);

            window.Content = panel;
            try
            {
                ShowOwned(window, cancel, ct, onStop);
            }
            catch (Exception ex)
            {
                // Write confirmation fails CLOSED.
                Logger.Error("ui", "Write-preview dialog failed", ex);
                RuntimeDiagnosticJournal.Ui("dialog_write_preview_outcome",
                    "confirmed=False;failed=True");
                return false;
            }
            RuntimeDiagnosticJournal.Ui("dialog_write_preview_outcome",
                "confirmed=" + confirmed);
            return confirmed;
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
                // No height floor: a 280 floor itself exceeded
                // a small/high-DPI work area.
                MaxHeight = SystemParameters.WorkArea.Height * 0.88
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
                panel.Children.Add(new ThemeText(
                    Localization.BidiText.ForUi(
                        Localization.BidiText.StripSpoofingControls(
                            detailText), fa), 12));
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
            cancel.Click += delegate { RuntimeDiagnosticJournal.Ui("dialog_destructive_cancel"); window.DialogResult = false; window.Close(); };
            confirm.Click += delegate { RuntimeDiagnosticJournal.Ui("dialog_destructive_confirm"); confirmed = true; window.DialogResult = true; window.Close(); };
            buttons.Children.Add(cancel);
            buttons.Children.Add(confirm);
            panel.Children.Add(buttons);
            window.Content = panel;
            try { ShowOwned(window, cancel); }
            catch (Exception ex)
            {
                Logger.Error("ui", "Destructive confirmation dialog failed", ex);
                RuntimeDiagnosticJournal.Ui("dialog_destructive_outcome",
                    "confirmed=False;failed=True");
                return false;
            }
            RuntimeDiagnosticJournal.Ui("dialog_destructive_outcome",
                "confirmed=" + confirmed);
            return confirmed;
        }

        private static void ShowOwned(Window window, Button safeButton)
        {
            ShowOwned(window, safeButton,
                System.Threading.CancellationToken.None, null);
        }

        private static void ShowOwned(Window window, Button safeButton,
            System.Threading.CancellationToken ct, Action onStop)
        {
            MakeScrollable(window);
            // Stop must work while a modal is open: the pane's Stop
            // button is unreachable behind ShowDialog, so the dialog
            // itself honours the request token and Ctrl+C (copy wins
            // only when text is actually selected, same rule as the
            // pane). Closing always takes the SAFE choice.
            System.Threading.CancellationTokenRegistration registration =
                default(System.Threading.CancellationTokenRegistration);
            if (ct.CanBeCanceled)
            {
                registration = ct.Register(delegate
                {
                    try
                    {
                        window.Dispatcher.BeginInvoke(new Action(delegate
                        {
                            RuntimeDiagnosticJournal.Ui("dialog_stop_close");
                            try { window.DialogResult = false; } catch { }
                            window.Close();
                        }));
                    }
                    catch { }
                });
            }
            if (onStop != null)
            {
                window.PreviewKeyDown += delegate(object sender,
                    System.Windows.Input.KeyEventArgs e)
                {
                    if (e.Key != System.Windows.Input.Key.C ||
                        System.Windows.Input.Keyboard.Modifiers !=
                            System.Windows.Input.ModifierKeys.Control)
                        return;
                    var box = System.Windows.Input.Keyboard.FocusedElement
                        as TextBox;
                    if (box != null && box.SelectionLength > 0)
                        return; // copy intent
                    e.Handled = true;
                    RuntimeDiagnosticJournal.Ui("dialog_ctrl_c_stop");
                    try { onStop(); } catch { }
                    try { window.DialogResult = false; } catch { }
                    window.Close();
                };
            }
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
            try { window.ShowDialog(); }
            finally
            {
                registration.Dispose();
                // If showing threw before Closed, the ThemeChanged
                // subscription would root this window forever.
                try { if (!window.IsVisible) window.Close(); }
                catch { }
            }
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
