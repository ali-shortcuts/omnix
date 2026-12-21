using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OMNIX.Core.Logging;
using OMNIX.Core.Storage;
using OMNIX.Core.Ui.Markdown;

namespace OMNIX.Core.Ui
{
    /// <summary>
    /// One chat message (spec Section 5): user and AI bubbles with different colors and
    /// alignment; AI answers are rendered as Markdown (real tables, highlighted code blocks,
    /// monospace Excel formulas). Streaming appends text into the existing bubble only —
    /// the rest of the message list is never rebuilt per token.
    ///
    /// Typography is deliberately compact (13px body, 17.5px line height) so many lines
    /// fit in the docked pane; headings/status stay larger and bold via the renderer.
    ///
    /// Deterministic UI Automation IDs are deliberately exposed on the bubble and message body.
    /// Real Office acceptance can therefore prove that a provider response actually reached the
    /// rendered OMNIX workspace instead of mistaking the Ribbon/task-pane shell for a chat PASS.
    /// </summary>
    public sealed class ChatBubble : Border
    {
        internal const double BodyFontSize = 13.0;
        internal const double BodyLineHeight = 17.5; // ~1.35 x body size

        private readonly RichTextBox _body;
        private readonly StackPanel _resultPanel;
        private readonly WrapPanel _citationsPanel;
        private readonly StackPanel _journalPanel;
        private readonly TextBlock _header;
        private readonly Button _copyButton;
        private readonly Image _image;
        private readonly FlowDocument _doc;
        private string _rawText = "";
        private bool _markdownDirty = true; // text changed while hidden/unloaded
        private readonly DateTime _timestampUtc;
        private DispatcherTimer _copyFeedbackTimer;

        public string RawText { get { return _rawText; } }

        // Last citation/journal renders, kept so a fa/en switch can
        // re-label those rows instead of leaving them in the old language.
        private IList<Agent.Database.CellCitation> _lastCitations;
        private Action<Agent.Database.CellCitation> _lastNavigate;
        private string _resultSummaryFa;
        private string _resultSummaryEn;
        private IList<Tools.JournalEntry> _lastJournal;
        private Action<Tools.JournalEntry> _lastAccept;
        private Func<Tools.JournalEntry, bool> _lastReject;
        public event Action<string,bool> TextUpdated;
        public bool IsUser { get; private set; }

        private static string UiLanguage
        {
            get
            {
                try { return OMNIX.Core.Settings.SettingsManager.Instance.Settings.UiLanguage; }
                catch { return "en"; }
            }
        }

        // Marshal to the UI thread without ever throwing into the caller
        // (streaming/tool threads) when the dispatcher is shutting down.
        private void PostToUi(Action action)
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            try { Dispatcher.BeginInvoke(action); }
            catch (InvalidOperationException) { /* shutdown race */ }
        }

        private string HeaderText(string lang)
        {
            return (IsUser ? Localization.Strings.T("S.Chat.You", lang)
                           : Localization.Strings.T("S.Chat.Assistant", lang))
                   + "  ·  " + Localization.BidiText.LocalizeDigits(
                       _timestampUtc.ToLocalTime().ToString("HH:mm"),
                       Localization.Strings.IsPersian(lang));
        }

        /// <summary>Re-label code-set text after an fa/en switch; the message
        /// body keeps its own content direction.</summary>
        public void RefreshLanguage()
        {
            if (!Dispatcher.CheckAccess())
            {
                PostToUi(RefreshLanguage);
                return;
            }
            string lang = UiLanguage;
            _header.Text = HeaderText(lang);
            System.Windows.Automation.AutomationProperties.SetName(
                this, Localization.Strings.T(IsUser ? "S.A11y.UserMessage" : "S.A11y.AssistantMessage", lang));
            if (_body != null)
                System.Windows.Automation.AutomationProperties.SetName(
                    _body, Localization.Strings.T(IsUser ? "S.A11y.UserMessageBody" : "S.A11y.AssistantMessageBody", lang));
            if (_copyButton != null)
            {
                _copyButton.ToolTip = Localization.Strings.T("S.Chat.Copy", lang);
                System.Windows.Automation.AutomationProperties.SetName(
                    _copyButton, Localization.Strings.T("S.Chat.Copy", lang));
            }
            if (_image != null)
                System.Windows.Automation.AutomationProperties.SetName(
                    _image, Localization.Strings.T("S.Chat.AttachedImage", lang));
            bool persian = Localization.Strings.IsPersian(lang);
            if (!string.IsNullOrEmpty(_resultSummaryFa) ||
                !string.IsNullOrEmpty(_resultSummaryEn))
                SetResultSummary(_resultSummaryFa, _resultSummaryEn, persian);
            if (_lastCitations != null && _lastCitations.Count > 0)
                SetCitations(_lastCitations, persian, _lastNavigate);
            if (_lastJournal != null && _lastJournal.Count > 0)
                SetJournalEntries(_lastJournal, persian,
                    _lastAccept, _lastReject, _lastNavigate);
        }

        public ChatBubble(ChatTurn turn)
        {
            if (turn == null) throw new ArgumentNullException("turn");
            IsUser = turn.Role == ChatRole.User;
            _timestampUtc = turn.TimestampUtc;
            string lang = UiLanguage;

            System.Windows.Automation.AutomationProperties.SetAutomationId(
                this, IsUser ? "OMNIX.UserBubble" : "OMNIX.AssistantBubble");
            System.Windows.Automation.AutomationProperties.SetName(
                this, Localization.Strings.T(IsUser ? "S.A11y.UserMessage" : "S.A11y.AssistantMessage", lang));

            CornerRadius = new CornerRadius(10);
            Padding = new Thickness(9, 6, 9, 6);
            // Alignment/margins mirror automatically under RTL FlowDirection, so the
            // user bubble always sits on the "end" side and the assistant on "start".
            Margin = new Thickness(IsUser ? 36 : 2, 3, IsUser ? 2 : 36, 3);
            MaxWidth = 560; // ChatView narrows this to a fraction of the pane width.
            if (IsUser)
            {
                SetResourceReference(BackgroundProperty, "B.BubbleUser");
                HorizontalAlignment = HorizontalAlignment.Right;
            }
            else
            {
                SetResourceReference(BackgroundProperty, "B.BubbleAi");
                HorizontalAlignment = HorizontalAlignment.Left;
            }

            var stack = new StackPanel();

            // Header row: name + small timestamp, copy button on every message.
            var headerRow = new Grid { Margin = new Thickness(0, 0, 0, 2) };
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _header = new TextBlock
            {
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(
                _header, IsUser ? "OMNIX.UserMessageHeader" : "OMNIX.AssistantMessageHeader");
            _header.Text = HeaderText(lang);
            // On the purple user bubble the dim grey was ~1.3:1 (unreadable);
            // the bubble foreground is white there (6.4:1).
            _header.SetResourceReference(TextBlock.ForegroundProperty,
                IsUser ? "B.BubbleUserForeground" : "B.ForegroundDim");
            Grid.SetColumn(_header, 0);
            headerRow.Children.Add(_header);

            _copyButton = new Button
            {
                Content = "⧉",
                FontSize = 11,
                MinWidth = 24,
                MinHeight = 24,
                Padding = new Thickness(5, 0, 5, 1),
                Margin = new Thickness(6, 0, 0, 0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                ToolTip = Localization.Strings.T("S.Chat.Copy", lang),
                VerticalAlignment = VerticalAlignment.Center
            };
            _copyButton.SetResourceReference(Control.ForegroundProperty,
                IsUser ? "B.BubbleUserForeground" : "B.ForegroundDim");
            _copyButton.SetResourceReference(Control.BorderBrushProperty,
                IsUser ? "B.BubbleUserForeground" : "B.Border");
            FlatButton.Apply(_copyButton);
            System.Windows.Automation.AutomationProperties.SetAutomationId(_copyButton, "OMNIX.CopyMessageButton");
            System.Windows.Automation.AutomationProperties.SetName(_copyButton, Localization.Strings.T("S.Chat.Copy", lang));
            _copyButton.Click += OnCopyClicked;
            Grid.SetColumn(_copyButton, 1);
            headerRow.Children.Add(_copyButton);
            stack.Children.Add(headerRow);

            _doc = new FlowDocument
            {
                PagePadding = new Thickness(0),
                ColumnWidth = double.PositiveInfinity,
                LineHeight = BodyLineHeight
            };
            _doc.SetCurrentValue(System.Windows.Documents.TextElement.FontFamilyProperty, new FontFamily("Segoe UI"));
            _doc.SetCurrentValue(System.Windows.Documents.TextElement.FontSizeProperty, BodyFontSize);
            _doc.SetResourceReference(TextElement.ForegroundProperty,
                IsUser ? "B.BubbleUserForeground" : "B.BubbleAiForeground");

            _body = new RichTextBox
            {
                Document = _doc,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                IsReadOnly = true,
                IsReadOnlyCaretVisible = false,
                Padding = new Thickness(0),
                VerticalContentAlignment = VerticalAlignment.Top,
                Cursor = Cursors.IBeam
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(
                _body, IsUser ? "OMNIX.UserMessageBody" : "OMNIX.AssistantMessageBody");
            System.Windows.Automation.AutomationProperties.SetName(
                _body, Localization.Strings.T(IsUser ? "S.A11y.UserMessageBody" : "S.A11y.AssistantMessageBody", lang));

            // Width-adaptive wrapping inside the narrow pane (no horizontal scrolling).
            _body.Document.PageWidth = double.NaN;
            _body.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _body.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _body.IsDocumentEnabled = true;
            stack.Children.Add(_body);

            // Final result card (sheets/formulas/checks) after a live build;
            // filled by SetResultSummary. Undo rows follow below it.
            _resultPanel = new StackPanel
            {
                Margin = new Thickness(0, 6, 0, 0),
                Visibility = Visibility.Collapsed
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(
                _resultPanel, "OMNIX.BuildResultCard");
            stack.Children.Add(_resultPanel);

            // Citation chips (build report locations); filled by SetCitations.
            _citationsPanel = new WrapPanel
            {
                Margin = new Thickness(0, 5, 0, 0),
                Visibility = Visibility.Collapsed
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(
                _citationsPanel, "OMNIX.CitationChipsPanel");
            stack.Children.Add(_citationsPanel);

            // Undo-journal review rows (accept/reject per change); filled by
            // SetJournalEntries after a request that applied writes.
            _journalPanel = new StackPanel
            {
                Margin = new Thickness(0, 5, 0, 0),
                Visibility = Visibility.Collapsed
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(
                _journalPanel, "OMNIX.JournalReviewPanel");
            stack.Children.Add(_journalPanel);

            _image = new Image
            {
                MaxHeight = 160,
                Margin = new Thickness(0, 4, 0, 0),
                Stretch = Stretch.Uniform,
                Visibility = Visibility.Collapsed
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(
                _image, IsUser ? "OMNIX.UserMessageImage" : "OMNIX.AssistantMessageImage");
            System.Windows.Automation.AutomationProperties.SetName(
                _image, Localization.Strings.T("S.Chat.AttachedImage", lang));
            stack.Children.Add(_image);

            _body.SetResourceReference(Control.ForegroundProperty,
                IsUser ? "B.BubbleUserForeground" : "B.BubbleAiForeground");
            Child = stack;

            if (turn.HasImages)
            {
                foreach (var image in turn.Images)
                {
                    if (image != null && image.PngBytes != null &&
                        image.PngBytes.Length > 0)
                    {
                        SetImage(image.PngBytes);
                        break;
                    }
                }
            }

            _rawText = turn.Text ?? "";
            Loaded += (sender, args) =>
            {
                ApplyResolvedThemeResources();
                if(IsVisible) AppendMarkdown(_rawText);
                // Loaded can re-fire on reparenting without an intervening
                // Unloaded; never stack duplicate singleton subscriptions.
                Theming.ThemeManager.Instance.ThemeChanged -= RefreshTheme;
                Theming.ThemeManager.Instance.ThemeChanged += RefreshTheme;
            };
            // Only re-render on becoming visible when text changed while
            // hidden: unconditional re-render on every tab switch rebuilt
            // up to 100 bubbles and destroyed text selection.
            IsVisibleChanged += (sender,args)=> {if(IsVisible && IsLoaded && _markdownDirty) AppendMarkdown(_rawText);};
            Unloaded += (sender, args) =>
            {
                Theming.ThemeManager.Instance.ThemeChanged -= RefreshTheme;
                if (_copyFeedbackTimer != null) { _copyFeedbackTimer.Stop(); _copyFeedbackTimer = null; }
                // Unload inside the feedback window must not leave the
                // button stuck on the checkmark/"Copied" tooltip.
                _copyButton.Content = "⧉";
                _copyButton.ToolTip = Localization.Strings.T("S.Chat.Copy", UiLanguage);
            };
        }

        /// <summary>Final verification/result card: deterministic
        /// sheets/formulas/checks summary in the selected UI language.
        /// Shown after the live build completes, never before it.</summary>
        public void SetResultSummary(string summaryFa, string summaryEn, bool persian)
        {
            if (!Dispatcher.CheckAccess())
            {
                PostToUi(() => SetResultSummary(summaryFa, summaryEn, persian));
                return;
            }
            _resultSummaryFa = summaryFa;
            _resultSummaryEn = summaryEn;
            _resultPanel.Children.Clear();
            string summary = persian ? summaryFa : summaryEn;
            if (string.IsNullOrEmpty(summary))
            {
                _resultPanel.Visibility = Visibility.Collapsed;
                return;
            }
            var card = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 6, 8, 6),
                BorderThickness = new Thickness(1)
            };
            card.SetResourceReference(Border.BackgroundProperty, "B.Surface");
            card.SetResourceReference(Border.BorderBrushProperty, "B.Success");
            var stack = new StackPanel();
            var title = new TextBlock
            {
                Text = Localization.Strings.T("S.Dialog.ResultTitle",
                    persian ? "fa" : "en"),
                FontSize = 11.5,
                FontWeight = FontWeights.Bold
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "B.Foreground");
            stack.Children.Add(title);
            var body = new TextBlock
            {
                Text = Localization.BidiText.ForUi(summary, persian),
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            };
            body.SetResourceReference(TextBlock.ForegroundProperty, "B.Foreground");
            System.Windows.Automation.AutomationProperties.SetAutomationId(
                body, "OMNIX.BuildResultSummary");
            System.Windows.Automation.AutomationProperties.SetLiveSetting(
                body, System.Windows.Automation.AutomationLiveSetting.Polite);
            stack.Children.Add(body);
            card.Child = stack;
            _resultPanel.Children.Add(card);
            _resultPanel.Visibility = Visibility.Visible;
        }

        /// <summary>
        /// Small clickable location chips under the bubble (label + exact
        /// sheet/range). Clicking one asks the controller to navigate there.
        /// Capped so a huge build never floods the pane; the full list stays
        /// in the report text itself.
        /// </summary>
        public void SetCitations(IList<Agent.Database.CellCitation> citations,
            bool persian, Action<Agent.Database.CellCitation> onNavigate)
        {
            if (!Dispatcher.CheckAccess())
            {
                PostToUi(() => SetCitations(citations, persian, onNavigate));
                return;
            }
            _lastCitations = citations;
            _lastNavigate = onNavigate;
            _citationsPanel.Children.Clear();
            if (citations == null || citations.Count == 0)
            {
                _citationsPanel.Visibility = Visibility.Collapsed;
                return;
            }
            const int maxChips = 30;
            int shown = Math.Min(citations.Count, maxChips);
            for (int i = 0; i < shown; i++)
            {
                var citation = citations[i];
                if (citation == null) continue;
                string text = (string.IsNullOrEmpty(citation.Label) ? "" : citation.Label + " · ")
                              + citation.Format(persian);
                var chip = new Button
                {
                    Content = Localization.BidiText.ForUi(text, persian),
                    FontSize = 10.5,
                    MinHeight = 24,
                    Padding = new Thickness(7, 2, 7, 3),
                    Margin = new Thickness(2, 0, 2, 4),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    ToolTip = string.IsNullOrEmpty(citation.Explanation)
                        ? Localization.BidiText.ForUi(citation.Format(persian), persian)
                        : Localization.BidiText.ForUi(citation.Explanation, persian)
                };
                FlatButton.Apply(chip);
                chip.SetResourceReference(Control.BackgroundProperty, "B.Surface");
                chip.SetResourceReference(Control.ForegroundProperty, "B.Foreground");
                chip.SetResourceReference(Control.BorderBrushProperty, "B.Border");
                System.Windows.Automation.AutomationProperties.SetAutomationId(chip, "OMNIX.CitationChip");
                System.Windows.Automation.AutomationProperties.SetName(chip, text);
                chip.Click += (sender, args) =>
                {
                    RuntimeDiagnosticJournal.Ui("citation_click");
                    try { if (onNavigate != null) onNavigate(citation); }
                    catch (Exception ex)
                    {
                        RuntimeDiagnosticJournal.ExceptionEvent(
                            "citation_navigate", null, "failed", null, ex);
                    }
                };
                _citationsPanel.Children.Add(chip);
            }
            if (citations.Count > shown)
            {
                var more = new TextBlock
                {
                    Text = "+" + Localization.BidiText.LocalizeDigits(
                        (citations.Count - shown).ToString(), persian),
                    FontSize = 10.5,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(2, 0, 2, 4)
                };
                more.SetResourceReference(TextBlock.ForegroundProperty, "B.ForegroundDim");
                _citationsPanel.Children.Add(more);
            }
            _citationsPanel.Visibility = _citationsPanel.Children.Count > 0
                ? Visibility.Visible : Visibility.Collapsed;
        }


        /// <summary>
        /// Per-change accept/reject review (competitor pattern P3): one row
        /// per journalled write with its exact target, Accept (keep) and
        /// Reject (revert that change only). Reject is disabled with an
        /// honest reason when no before-snapshot exists. Callbacks run on
        /// the UI thread; onReject returns true when the revert succeeded.
        /// </summary>
        public void SetJournalEntries(IList<Tools.JournalEntry> entries, bool persian,
            Action<Tools.JournalEntry> onAccept,
            Func<Tools.JournalEntry, bool> onReject,
            Action<Agent.Database.CellCitation> onNavigate)
        {
            if (!Dispatcher.CheckAccess())
            {
                PostToUi(() => SetJournalEntries(entries, persian, onAccept, onReject, onNavigate));
                return;
            }
            _lastJournal = entries;
            _lastAccept = onAccept;
            _lastReject = onReject;
            _lastNavigate = onNavigate;
            _journalPanel.Children.Clear();
            if (entries == null || entries.Count == 0)
            {
                _journalPanel.Visibility = Visibility.Collapsed;
                return;
            }
            string lang = persian ? "fa" : "en";
            var title = new TextBlock
            {
                Text = Localization.Strings.T("S.Journal.ReviewTitle", lang),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 3)
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "B.Foreground");
            _journalPanel.Children.Add(title);

            foreach (var entry in entries)
            {
                if (entry == null) continue;
                var row = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
                string target = !string.IsNullOrEmpty(entry.TargetLabel)
                    ? entry.TargetLabel : (entry.Title ?? entry.ToolName ?? "");
                var label = new TextBlock
                {
                    Text = Localization.BidiText.ForUi(target, persian),
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    ToolTip = Localization.BidiText.ForUi(
                        (entry.Before ?? "") + "\n→\n" + (entry.After ?? ""), persian)
                };
                label.SetResourceReference(TextBlock.ForegroundProperty, "B.Foreground");
                System.Windows.Automation.AutomationProperties.SetAutomationId(
                    label, "OMNIX.JournalEntryTarget");
                row.Children.Add(label);

                var buttons = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Margin = new Thickness(0, 2, 0, 0)
                };
                var stateText = new TextBlock
                {
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(6, 0, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                };
                stateText.SetResourceReference(TextBlock.ForegroundProperty, "B.ForegroundDim");
                System.Windows.Automation.AutomationProperties.SetAutomationId(
                    stateText, "OMNIX.JournalEntryState");
                System.Windows.Automation.AutomationProperties.SetLiveSetting(
                    stateText, System.Windows.Automation.AutomationLiveSetting.Polite);

                var accept = MakeJournalButton(
                    Localization.Strings.T("S.Journal.Accept", lang), "OMNIX.JournalAccept");
                var reject = MakeJournalButton(
                    Localization.Strings.T("S.Journal.Reject", lang), "OMNIX.JournalReject");
                if (!entry.Reversible)
                {
                    reject.IsEnabled = false;
                    reject.ToolTip = Localization.Strings.T("S.Journal.NotReversible", lang);
                }

                Action refresh = () =>
                {
                    bool decided = entry.State == Tools.JournalState.Accepted ||
                                   entry.State == Tools.JournalState.Rejected;
                    accept.IsEnabled = !decided;
                    reject.IsEnabled = !decided && entry.Reversible;
                    stateText.Text =
                        entry.State == Tools.JournalState.Accepted
                            ? Localization.Strings.T("S.Journal.Accepted", lang)
                        : entry.State == Tools.JournalState.Rejected
                            ? Localization.Strings.T("S.Journal.Rejected", lang)
                        : entry.State == Tools.JournalState.RevertFailed
                            ? string.Format(Localization.Strings.T("S.Journal.RevertFailed", lang),
                                Localization.BidiText.ForUi(entry.RevertError ?? "",
                                    Localization.Strings.IsPersian(lang)))
                        : entry.IsPartial
                            ? Localization.Strings.T("S.Journal.Partial", lang)
                        : "";
                };
                accept.Click += (sender, args) =>
                {
                    RuntimeDiagnosticJournal.Ui("journal_accept",
                        "tool=" + entry.ToolName);
                    try { if (onAccept != null) onAccept(entry); }
                    catch (Exception ex) { Logger.Error("ui", "Journal accept callback failed", ex); }
                    refresh();
                };
                reject.Click += (sender, args) =>
                {
                    RuntimeDiagnosticJournal.Ui("journal_reject",
                        "tool=" + entry.ToolName);
                    try { if (onReject != null) onReject(entry); }
                    catch (Exception ex) { Logger.Error("ui", "Journal reject callback failed", ex); }
                    refresh();
                };
                buttons.Children.Add(accept);
                buttons.Children.Add(reject);
                buttons.Children.Add(stateText);
                row.Children.Add(buttons);
                refresh();
                _journalPanel.Children.Add(row);
            }
            _journalPanel.Visibility = Visibility.Visible;
        }

        private Button MakeJournalButton(string text, string automationId)
        {
            var button = new Button
            {
                Content = text,
                FontSize = 11,
                MinHeight = 24,
                Padding = new Thickness(9, 2, 9, 3),
                Margin = new Thickness(0, 0, 6, 0),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
            };
            FlatButton.Apply(button);
            button.SetResourceReference(Control.BackgroundProperty, "B.Surface");
            button.SetResourceReference(Control.ForegroundProperty, "B.Foreground");
            button.SetResourceReference(Control.BorderBrushProperty, "B.Border");
            System.Windows.Automation.AutomationProperties.SetAutomationId(button, automationId);
            System.Windows.Automation.AutomationProperties.SetName(button, text);
            return button;
        }

        private void OnCopyClicked(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("copy_message",
                "chars=" + (_rawText != null ? _rawText.Length : 0));
            // Nothing to copy: do not flash the Copied checkmark for a
            // clipboard write that never happened.
            if (string.IsNullOrEmpty(_rawText)) return;
            try
            {
                Clipboard.SetText(_rawText);
            }
            catch { return; } // clipboard busy (another app) — leave the icon unchanged
            _copyButton.Content = "✓";
            _copyButton.ToolTip = Localization.Strings.T("S.Chat.Copied", UiLanguage);
            System.Windows.Automation.AutomationProperties.SetName(
                _copyButton, Localization.Strings.T("S.Chat.Copied", UiLanguage));
            if (_copyFeedbackTimer == null)
            {
                _copyFeedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
                _copyFeedbackTimer.Tick += (s, args) =>
                {
                    if (_copyFeedbackTimer != null) _copyFeedbackTimer.Stop();
                    _copyButton.Content = "⧉";
                    _copyButton.ToolTip = Localization.Strings.T("S.Chat.Copy", UiLanguage);
                    System.Windows.Automation.AutomationProperties.SetName(
                        _copyButton, Localization.Strings.T("S.Chat.Copy", UiLanguage));
                };
            }
            _copyFeedbackTimer.Stop();
            _copyFeedbackTimer.Start();
        }

        private void RefreshTheme()
        {
            PostToUi(() =>
            {
                if (!IsLoaded) return;
                if (!IsVisible) { _markdownDirty = true; return; }
                ApplyResolvedThemeResources();
                AppendMarkdown(_rawText);
            });
        }

        public void SetImage(byte[] png)
        {
            if (png == null) return;
            if (!Dispatcher.CheckAccess())
            {
                PostToUi(() => SetImage(png));
                return;
            }
            try
            {
                var image = new System.Windows.Media.Imaging.BitmapImage();
                using (var ms = new System.IO.MemoryStream(png))
                {
                    image.BeginInit();
                    image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    image.StreamSource = ms;
                    image.EndInit();
                }
                image.Freeze();
                _image.Source = image;
                _image.Visibility = Visibility.Visible;
            }
            catch (Exception ex) { Logger.Error("ui", "Bubble image decode failed", ex); }
        }

        /// <summary>Streaming: appends chunk text and re-renders the markdown view.</summary>
        private void RaiseTextUpdated(bool streaming)
        {
            var handler = TextUpdated;
            if (handler == null) return;
            try { handler(_rawText, streaming); }
            catch (Exception ex) { Logger.Error("ui", "Bubble TextUpdated handler failed", ex); }
        }

        public void AppendText(string chunk)
        {
            if (!Dispatcher.CheckAccess())
            {
                PostToUi(() => AppendText(chunk));
                return;
            }
            _rawText += chunk ?? "";
            RaiseTextUpdated(false);
            if (!IsLoaded || !IsVisible) { _markdownDirty = true; return; }
            AppendMarkdown(_rawText);
        }

        /// <summary>Incremental plain-text preview; Markdown is rendered once on completion.
        /// Only this bubble's last paragraph grows — no list rebuild per token.</summary>
        public void AppendStreamingText(string chunk)
        {
            if (string.IsNullOrEmpty(chunk)) return;
            if (!Dispatcher.CheckAccess())
            {
                // BeginInvoke preserves order, so queued chunks stay sequenced.
                PostToUi(() => AppendStreamingText(chunk));
                return;
            }
            bool firstChunk = _rawText.Length == 0;
            _rawText += chunk;
            RaiseTextUpdated(true);
            if (!IsLoaded || !IsVisible) { _markdownDirty = true; return; }
            _markdownDirty = false;
            var paragraph = _doc.Blocks.LastBlock as Paragraph;
            if (paragraph == null)
            {
                paragraph = new Paragraph { Margin = new Thickness(0), LineHeight = BodyLineHeight };
                _doc.Blocks.Add(paragraph);
            }
            paragraph.Inlines.Add(new Run(chunk));
            if (firstChunk)
                _doc.FlowDirection = MarkdownRenderer.DetectFlowDirection(chunk);
            // No ScrollToEnd here: the bubble sizes to content inside the outer
            // ScrollViewer, which ChatView follows only while pinned to the bottom.
        }

        public void ReplaceText(string fullText)
        {
            if (!Dispatcher.CheckAccess())
            {
                PostToUi(() => ReplaceText(fullText));
                return;
            }
            _rawText = fullText ?? "";
            RaiseTextUpdated(false);
            if (!IsLoaded || !IsVisible) { _markdownDirty = true; return; }
            AppendMarkdown(_rawText);
        }

        private void AppendMarkdown(string text)
        {
            _markdownDirty = false;
            try
            {
                ApplyResolvedThemeResources();
                _doc.FlowDirection = MarkdownRenderer.DetectFlowDirection(text);
                MarkdownRenderer.Render(_doc, text);
            }
            catch (Exception ex)
            {
                // A renderer failure must not escape Loaded/timer paths or
                // leave a half-rendered document: fall back to plain text.
                Logger.Error("ui", "Markdown render failed; plain-text fallback", ex);
                try
                {
                    _doc.Blocks.Clear();
                    _doc.Blocks.Add(new Paragraph(new Run(text ?? ""))
                    {
                        Margin = new Thickness(0),
                        LineHeight = BodyLineHeight
                    });
                }
                catch { }
            }
        }

        /// <summary>
        /// FlowDocument resource lookup can be unreliable in VSTO because Office does not always
        /// create a normal WPF Application resource tree. Copy the brushes resolved from the actual
        /// task-pane element into the document itself before every render. This prevents the
        /// RichTextBox/Markdown defaults from silently falling back to black text in dark mode.
        /// </summary>
        private void ApplyResolvedThemeResources()
        {
            string[] keys =
            {
                "B.Foreground", "B.ForegroundDim", "B.Border", "B.Accent", "B.Link",
                "B.CodeBackground", "B.CodeKeyword", "B.CodeString", "B.CodeComment",
                "B.CodeNumber", "B.BubbleUserForeground", "B.BubbleAiForeground"
            };
            foreach (string key in keys)
            {
                object resolved = null;
                try { resolved = TryFindResource(key); } catch { }
                if (resolved is Brush) _doc.Resources[key] = resolved;
            }

            if (IsUser)
            {
                Brush userFg = null;
                try { userFg = TryFindResource("B.BubbleUserForeground") as Brush; } catch { }
                if (userFg != null)
                {
                    _doc.Resources["B.Link"] = userFg;
                    _doc.Resources["B.Accent"] = userFg;
                    _doc.Resources["B.ForegroundDim"] = userFg;
                }
                Brush userBg = null;
                try { userBg = TryFindResource("B.BubbleUser") as Brush; } catch { }
                if (userBg != null) _doc.Resources["B.Surface"] = userBg;
            }

            Brush fallback = IsUser ? Brushes.White : Brushes.Gainsboro;
            string foregroundKey = IsUser ? "B.BubbleUserForeground" : "B.BubbleAiForeground";
            Brush foreground = null;
            try { foreground = TryFindResource(foregroundKey) as Brush; } catch { }
            if (foreground == null && _doc.Resources.Contains(foregroundKey))
                foreground = _doc.Resources[foregroundKey] as Brush;
            if (foreground == null) foreground = fallback;

            _doc.Foreground = foreground;
            _body.Foreground = foreground;
        }
    }
}
