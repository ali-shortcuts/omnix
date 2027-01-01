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
        internal const double BodyFontSize = 15.5;
        internal const double BodyLineHeight = 27.0; // ~1.72 x body size: natural Persian leading, no clipped glyphs

        private readonly RichTextBox _body;
        private readonly StackPanel _resultPanel;
        private readonly WrapPanel _citationsPanel;
        private readonly StackPanel _journalPanel;
        private readonly TextBlock _header;
        private readonly TextBlock _timeLabel;
        private readonly Image _image;
        private readonly FlowDocument _doc;
        private string _rawText = "";
        private Run _streamingRun; // single isolate over _rawText while streaming
        private int _streamingPaintedLength; // _rawText length at last streaming paint
        private DateTime _streamingPaintedUtc; // last streaming paint time
        private bool _markdownDirty = true; // text changed while hidden/unloaded
        private readonly DateTime _timestampUtc;
        private DispatcherTimer _copyFeedbackTimer;
        private DispatcherTimer _streamingFlushTimer;

        public string RawText { get { return _rawText; } }
        internal RichTextBox BodyForSelection { get { return _body; } }
        private bool _rangeSelected;
        internal void SetRangeSelected(bool selected)
        {
            // Drag-selection calls this for every bubble on every
            // mouse-move; an unchanged state must not invalidate
            // style/layout 100x per move.
            if (_rangeSelected == selected) return;
            _rangeSelected = selected;
            if (selected) SetResourceReference(Border.BackgroundProperty, "B.Surface");
            else Background = Brushes.Transparent;
        }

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
        // Background priority (cycle13): streaming chunks, result
        // summaries, citations and journal rows post per token /
        // per stage, and Normal priority preempts Input — the
        // pane clicks Ali reported hanging during a build queued
        // behind bubble paints. Same-priority FIFO keeps chunk
        // order and the final ReplaceText after its appends.
        private void PostToUi(Action action)
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            try
            {
                Dispatcher.BeginInvoke(
                    DispatcherPriority.Background, action);
            }
            catch (InvalidOperationException) { /* shutdown race */ }
        }

        private string TimeText(string lang)
        {
            return Localization.BidiText.LocalizeDigits(
                _timestampUtc.ToLocalTime().ToString("HH:mm",
                    System.Globalization.CultureInfo.InvariantCulture),
                Localization.Strings.IsPersian(lang));
        }

        private string HeaderText(string lang)
        {
            // Assistant keeps its OMNIX AI label; the user message has
            // no "You" header at all (Ali photo feedback).
            return IsUser ? "" : Localization.Strings.T("S.Chat.Assistant", lang)
                   + "  ·  " + TimeText(lang);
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
            if (_timeLabel != null) _timeLabel.Text = TimeText(lang);
            if (_body != null) _body.ToolTip = Localization.Strings.T("S.Chat.Copy", lang);
            if (_image != null)
                System.Windows.Automation.AutomationProperties.SetName(
                    _image, Localization.Strings.T("S.Chat.AttachedImage", lang));
            bool persian = Localization.Strings.IsPersian(lang);
            // Bubble/time side was fixed at construction: after an
            // fa/en switch existing bubbles stayed on the old side.
            HorizontalAlignment = IsUser
                ? (persian ? HorizontalAlignment.Left
                           : HorizontalAlignment.Right)
                : (persian ? HorizontalAlignment.Right
                           : HorizontalAlignment.Left);
            if (_timeLabel != null)
                _timeLabel.HorizontalAlignment = HorizontalAlignment;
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

            // No full-width card/box (Ali, real-Excel photo): the
            // container is transparent and only the message text
            // lines themselves carry a subtle tint (Run background
            // paints per line fragment: 1 line = 1 tinted line).
            CornerRadius = new CornerRadius(0);
            Padding = new Thickness(4, 2, 4, 2);
            Margin = new Thickness(2, 2, 2, 2);
            MaxWidth = 560; // ChatView narrows this to a fraction of the pane width.
            Background = Brushes.Transparent;
            // End side for own messages, start side for AI: physical
            // Right/Left swap in Persian RTL.
            bool persianPane = Localization.Strings.IsPersian(lang);
            HorizontalAlignment = IsUser
                ? (persianPane ? HorizontalAlignment.Left : HorizontalAlignment.Right)
                : (persianPane ? HorizontalAlignment.Right : HorizontalAlignment.Left);

            var stack = new StackPanel();

            // Assistant header only (OMNIX AI · time). User messages
            // have no "You" label and no copy button: clicking the
            // message text itself copies it.
            _header = new TextBlock
            {
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(2, 0, 2, 2),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Visibility = IsUser ? Visibility.Collapsed : Visibility.Visible
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(
                _header, IsUser ? "OMNIX.UserMessageHeader" : "OMNIX.AssistantMessageHeader");
            _header.Text = HeaderText(lang);
            _header.SetResourceReference(TextBlock.ForegroundProperty, "B.ForegroundDim");
            stack.Children.Add(_header);

            _doc = new FlowDocument
            {
                PagePadding = new Thickness(0),
                ColumnWidth = double.PositiveInfinity,
                LineHeight = BodyLineHeight
            };
            _doc.SetCurrentValue(System.Windows.Documents.TextElement.FontFamilyProperty, new FontFamily("Arial, Tahoma"));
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
                Cursor = Cursors.Hand,
                SelectionOpacity = 0.85,
                ToolTip = Localization.Strings.T("S.Chat.Copy", lang)
            };
            // Theme accent pair (contrast-proven, High Contrast maps
            // to Highlight/HighlightText), never a hardcoded blue.
            // On the blue user tint the Light accent IS that blue,
            // so a selection there had no visible extent. Invert
            // the user pair for selection inside user bubbles.
            _body.SetResourceReference(
                System.Windows.Controls.Primitives.TextBoxBase.SelectionBrushProperty,
                IsUser ? "B.BubbleUserForeground" : "B.Accent");
            _body.SetResourceReference(
                System.Windows.Controls.Primitives.TextBoxBase.SelectionTextBrushProperty,
                IsUser ? "B.BubbleUser" : "B.AccentForeground");
            System.Windows.Automation.AutomationProperties.SetAutomationId(
                _body, IsUser ? "OMNIX.UserMessageBody" : "OMNIX.AssistantMessageBody");
            System.Windows.Automation.AutomationProperties.SetName(
                _body, Localization.Strings.T(IsUser ? "S.A11y.UserMessageBody" : "S.A11y.AssistantMessageBody", lang));

            // Width-adaptive wrapping inside the narrow pane (no horizontal scrolling).
            _body.Document.PageWidth = double.NaN;
            _body.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _body.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _body.IsDocumentEnabled = true;
            _body.IsTabStop = false;
            _body.PreviewMouseLeftButtonUp += OnBodyClicked;
            // Flush a theme re-render deferred over a live
            // selection as soon as the selection clears.
            _body.SelectionChanged += (s, a) =>
            {
                if (_markdownDirty && IsLoaded && IsVisible &&
                    _body.Selection.IsEmpty)
                    AppendMarkdown(_rawText);
            };
            stack.Children.Add(_body);

            // Tiny time only, at the bottom beside the text.
            _timeLabel = new TextBlock
            {
                Text = TimeText(lang),
                FontSize = 12,
                Margin = new Thickness(2, 1, 2, 0),
                HorizontalAlignment = IsUser
                    ? (persianPane ? HorizontalAlignment.Left : HorizontalAlignment.Right)
                    : (persianPane ? HorizontalAlignment.Right : HorizontalAlignment.Left),
                Visibility = IsUser ? Visibility.Visible : Visibility.Collapsed
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(
                _timeLabel, "OMNIX.UserMessageTime");
            _timeLabel.SetResourceReference(TextBlock.ForegroundProperty, "B.ForegroundDim");
            stack.Children.Add(_timeLabel);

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

            // Themed selection (forced-colors Highlight in HC).
            _body.SetResourceReference(RichTextBox.SelectionBrushProperty, "B.Selection");
            _body.SetResourceReference(RichTextBox.SelectionTextBrushProperty, "B.SelectionForeground");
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
                // Reparenting (float/dock, tab switch) re-fires Loaded
                // without Unloaded: re-rendering every bubble there
                // destroyed selection and cost a full markdown pass.
                if(IsVisible && _markdownDirty) AppendMarkdown(_rawText);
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
                if (_timeLabel != null) _timeLabel.Text = TimeText(UiLanguage);
                // Assistant copy feedback lives on _header: unloading
                // inside the 1.2s window stopped the restore timer
                // and left "Copied" as the header forever.
                if (_header != null) _header.Text = HeaderText(UiLanguage);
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
            // fa/en rebuild destroyed the focused chip and dropped
            // keyboard focus to nowhere: capture its index and
            // re-home onto the same (or last) chip after rebuild.
            int focusedChip = -1;
            if (_citationsPanel.IsKeyboardFocusWithin)
                for (int i = 0; i < _citationsPanel.Children.Count; i++)
                {
                    var old = _citationsPanel.Children[i] as Button;
                    if (old != null && old.IsKeyboardFocused)
                        focusedChip = i;
                }
            _citationsPanel.Children.Clear();
            if (citations == null || citations.Count == 0)
            {
                _citationsPanel.Visibility = Visibility.Collapsed;
                if (focusedChip >= 0 && _body != null &&
                    _body.IsVisible)
                    _body.Focus();
                return;
            }
            const int maxChips = 30;
            int shown = Math.Min(citations.Count, maxChips);
            for (int i = 0; i < shown; i++)
            {
                var citation = citations[i];
                if (citation == null) continue;
                // Approval-adjacent surface: bidi spoofing controls
                // (U+202E etc.) in document/model text must not
                // visually reverse the cited target, same strip as
                // the write-preview dialogs.
                string text = Localization.BidiText.StripSpoofingControls(
                    (string.IsNullOrEmpty(citation.Label) ? "" : citation.Label + " · ")
                    + citation.Format(persian));
                var chip = new Button
                {
                    // Sheet/range text is data: a single '_' would
                    // become an access key (hidden, Alt-activated),
                    // so the chip would not show the cited target.
                    Content = Localization.BidiText.ForUi(
                        text.Replace("_", "__"), persian),
                    FontSize = 11,
                    MinHeight = 24,
                    Padding = new Thickness(7, 2, 7, 3),
                    Margin = new Thickness(2, 0, 2, 4),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    ToolTip = Localization.BidiText.ForUi(
                        Localization.BidiText.StripSpoofingControls(
                            string.IsNullOrEmpty(citation.Explanation)
                                ? citation.Format(persian)
                                : citation.Explanation), persian)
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
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(2, 0, 2, 4)
                };
                more.SetResourceReference(TextBlock.ForegroundProperty, "B.ForegroundDim");
                _citationsPanel.Children.Add(more);
            }
            _citationsPanel.Visibility = _citationsPanel.Children.Count > 0
                ? Visibility.Visible : Visibility.Collapsed;
            if (focusedChip >= 0)
            {
                Button target = null;
                for (int i = Math.Min(focusedChip,
                         _citationsPanel.Children.Count - 1); i >= 0; i--)
                {
                    target = _citationsPanel.Children[i] as Button;
                    if (target != null) break;
                }
                if (target != null) target.Focus();
                else if (_body != null && _body.IsVisible) _body.Focus();
            }
        }


        /// <summary>
        /// Per-change accept/reject review (competitor pattern P3): one row
        /// per journalled write with its exact target, Accept (keep) and
        /// Reject (revert that change only). Reject is disabled with an
        /// honest reason when no before-snapshot exists. Callbacks run on
        /// the UI thread; onReject returns true when the revert succeeded.
        /// </summary>
        private static string TruncateForTooltip(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= 400) return text ?? "";
            return text.Substring(0,
                char.IsHighSurrogate(text[399]) ? 399 : 400) + "…";
        }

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
            // fa/en rebuild destroyed the focused Accept/Reject
            // and dropped keyboard focus: capture row + side and
            // re-home after rebuild (state text when decided).
            int focusedRow = -1;
            bool focusedReject = false;
            if (_journalPanel.IsKeyboardFocusWithin)
                for (int i = 1; i < _journalPanel.Children.Count; i++)
                {
                    var oldRow = _journalPanel.Children[i] as StackPanel;
                    if (oldRow == null || oldRow.Children.Count < 2)
                        continue;
                    var oldButtons =
                        oldRow.Children[1] as StackPanel;
                    if (oldButtons == null ||
                        oldButtons.Children.Count < 2) continue;
                    var oldAccept =
                        oldButtons.Children[0] as Button;
                    var oldReject =
                        oldButtons.Children[1] as Button;
                    if (oldAccept != null &&
                        oldAccept.IsKeyboardFocused)
                    { focusedRow = i - 1; focusedReject = false; }
                    else if (oldReject != null &&
                        oldReject.IsKeyboardFocused)
                    { focusedRow = i - 1; focusedReject = true; }
                }
            _journalPanel.Children.Clear();
            if (entries == null || entries.Count == 0)
            {
                _journalPanel.Visibility = Visibility.Collapsed;
                if (focusedRow >= 0 && _body != null &&
                    _body.IsVisible)
                    _body.Focus();
                return;
            }
            var rebuiltAccepts = new List<Button>();
            var rebuiltRejects = new List<Button>();
            var rebuiltStates = new List<TextBlock>();
            string lang = persian ? "fa" : "en";
            var title = new TextBlock
            {
                Text = Localization.Strings.T("S.Journal.ReviewTitle", lang),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 3)
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "B.Foreground");
            _journalPanel.Children.Add(title);

            int shownJournal = 0;
            foreach (var entry in entries)
            {
                if (entry == null) continue;
                // Bounded rows: a many-write build built hundreds of
                // 5-control rows (full Before/After retained in each
                // tooltip), rebuilt on every language switch.
                if (++shownJournal > 50) break;
                var row = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
                // Accept/Reject decision surface: strip bidi spoofing
                // controls from target and Before/After, exactly as
                // the modal write preview does — a U+202E here could
                // reverse the sheet/range/value being reverted.
                string target = Localization.BidiText.StripSpoofingControls(
                    !string.IsNullOrEmpty(entry.TargetLabel)
                        ? entry.TargetLabel
                        : (entry.Title ?? entry.ToolName ?? ""));
                var label = new TextBlock
                {
                    Text = Localization.BidiText.ForUi(target, persian),
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    ToolTip = Localization.BidiText.ForUi(
                        Localization.BidiText.StripSpoofingControls(
                            TruncateForTooltip(entry.Before)) + "\n→\n" +
                        Localization.BidiText.StripSpoofingControls(
                            TruncateForTooltip(entry.After)), persian)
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
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(3, 0, 3, 0),
                    TextWrapping = TextWrapping.Wrap
                };
                stateText.SetResourceReference(TextBlock.ForegroundProperty, "B.ForegroundDim");
                System.Windows.Automation.AutomationProperties.SetAutomationId(
                    stateText, "OMNIX.JournalEntryState");
                System.Windows.Automation.AutomationProperties.SetLiveSetting(
                    stateText, System.Windows.Automation.AutomationLiveSetting.Polite);
                // Programmatic focus landing pad only (no tab
                // stop): deciding disables both buttons, so the
                // focused one must hand focus here, not drop it.
                stateText.Focusable = true;
                System.Windows.Input.KeyboardNavigation.SetIsTabStop(
                    stateText, false);

                // SR name carries the target: rows of bare
                // Accept/Reject are indistinguishable by ear.
                var accept = MakeJournalButton(
                    Localization.Strings.T("S.Journal.Accept", lang),
                    "OMNIX.JournalAccept", target);
                var reject = MakeJournalButton(
                    Localization.Strings.T("S.Journal.Reject", lang),
                    "OMNIX.JournalReject", target);
                if (!entry.Reversible)
                {
                    reject.IsEnabled = false;
                    reject.ToolTip = Localization.Strings.T("S.Journal.NotReversible", lang);
                    // Disabled controls swallow tooltips by default:
                    // the reason it cannot be rejected never showed.
                    System.Windows.Controls.ToolTipService.SetShowOnDisabled(reject, true);
                }

                Action refresh = () =>
                {
                    bool decided = entry.State == Tools.JournalState.Accepted ||
                                   entry.State == Tools.JournalState.Rejected;
                    bool decisionHadFocus = decided &&
                        (accept.IsKeyboardFocused ||
                         reject.IsKeyboardFocused);
                    accept.IsEnabled = !decided;
                    reject.IsEnabled = !decided && entry.Reversible;
                    if (decisionHadFocus) stateText.Focus();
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
                rebuiltAccepts.Add(accept);
                rebuiltRejects.Add(reject);
                rebuiltStates.Add(stateText);
                _journalPanel.Children.Add(row);
            }
            if (entries.Count > 50)
            {
                var more = new TextBlock
                {
                    Text = string.Format(
                        Localization.Strings.T("S.Review.More", lang),
                        Localization.BidiText.LocalizeDigits(
                            (entries.Count - 50).ToString(), persian)),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap
                };
                more.SetResourceReference(TextBlock.ForegroundProperty,
                    "B.ForegroundDim");
                _journalPanel.Children.Add(more);
            }
            _journalPanel.Visibility = Visibility.Visible;
            if (focusedRow >= 0 && rebuiltAccepts.Count > 0)
            {
                int rowIndex = Math.Min(focusedRow,
                    rebuiltAccepts.Count - 1);
                Button target = focusedReject
                    ? rebuiltRejects[rowIndex]
                    : rebuiltAccepts[rowIndex];
                if (target.IsEnabled) target.Focus();
                else rebuiltStates[rowIndex].Focus();
            }
        }

        private Button MakeJournalButton(string text,
            string automationId, string target)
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
            System.Windows.Automation.AutomationProperties.SetName(button,
                string.IsNullOrEmpty(target)
                    ? text
                    : text + " " + Localization.BidiText
                        .StripSpoofingControls(target));
            return button;
        }

        private void OnBodyClicked(object sender, MouseButtonEventArgs e)
        {
            // Clicking the message text copies it; a real text
            // selection is left alone so partial copy still works.
            if (_body != null && !_body.Selection.IsEmpty) return;
            // A markdown link click navigates; it must not also
            // overwrite the clipboard with the whole message.
            var source = e.OriginalSource as DependencyObject;
            while (source != null)
            {
                if (source is System.Windows.Documents.Hyperlink) return;
                var fce = source as FrameworkContentElement;
                source = fce != null ? fce.Parent
                    : source is System.Windows.Media.Visual
                        ? System.Windows.Media.VisualTreeHelper.GetParent(source)
                        : null;
            }
            RuntimeDiagnosticJournal.Ui("copy_message",
                "chars=" + (_rawText != null ? _rawText.Length : 0));
            if (string.IsNullOrEmpty(_rawText)) return;
            string lang = UiLanguage;
            bool copied = true;
            try { Clipboard.SetText(_rawText); }
            catch (Exception ex)
            {
                // Visible failure: a silent return looked exactly
                // like a successful copy (clipboard unchanged).
                Logger.Error("ui", "Copy message failed", ex);
                copied = false;
            }
            string feedback = copied
                ? "✓ " + Localization.Strings.T("S.Chat.Copied", lang)
                : Localization.Strings.T("S.Chat.CopyFailed", lang);
            if (IsUser && _timeLabel != null)
                _timeLabel.Text = feedback;
            else
                _header.Text = feedback;
            if (_copyFeedbackTimer == null)
            {
                _copyFeedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
                _copyFeedbackTimer.Tick += (s2, args) =>
                {
                    if (_copyFeedbackTimer != null) _copyFeedbackTimer.Stop();
                    if (_timeLabel != null) _timeLabel.Text = TimeText(UiLanguage);
                    _header.Text = HeaderText(UiLanguage);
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
                // Rebuilding the document destroys a live text
                // selection (busy Ctrl+C then stops instead of
                // copying): defer until the selection clears.
                if (_body != null &&
                    !_body.Selection.IsEmpty)
                {
                    _markdownDirty = true;
                    return;
                }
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
                // Display cap is MaxHeight=160 in a narrow pane:
                // bound the decode on BOTH axes instead of
                // retaining a tall bitmap (800x20000 decoded
                // whole, ~64 MB, behind the width-only bound).
                int pixelWidth = 0, pixelHeight = 0;
                using (var probe = new System.IO.MemoryStream(png))
                {
                    var decoder = System.Windows.Media.Imaging
                        .BitmapDecoder.Create(probe,
                            System.Windows.Media.Imaging
                                .BitmapCreateOptions.None,
                            System.Windows.Media.Imaging
                                .BitmapCacheOption.None);
                    if (decoder.Frames.Count > 0)
                    {
                        pixelWidth = decoder.Frames[0].PixelWidth;
                        pixelHeight = decoder.Frames[0].PixelHeight;
                    }
                }
                var image = new System.Windows.Media.Imaging.BitmapImage();
                using (var ms = new System.IO.MemoryStream(png))
                {
                    image.BeginInit();
                    image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    if (pixelWidth > 800 || pixelHeight > 320)
                    {
                        double scale = Math.Min(
                            800.0 / Math.Max(1, pixelWidth),
                            320.0 / Math.Max(1, pixelHeight));
                        image.DecodePixelWidth = Math.Max(1,
                            (int)Math.Round(pixelWidth * scale));
                        image.DecodePixelHeight = Math.Max(1,
                            (int)Math.Round(pixelHeight * scale));
                    }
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
            // Empty chunk is the flush-timer tick: paint the
            // throttled tail even if no further chunk arrives.
            if (string.IsNullOrEmpty(chunk) &&
                (_streamingRun == null ||
                 _streamingPaintedLength >= _rawText.Length)) return;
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
            // Paint throttle for very long answers: assigning the
            // whole text to the run re-lays-out the full paragraph
            // every 150ms flush (O(n^2) layout over the stream).
            // Past 32k chars, repaint only every 4k new chars; the
            // final markdown render always paints everything.
            // Time flush too: a stream pausing (tool phase, slow
            // provider) after crossing the threshold left up to
            // 4k received chars invisible indefinitely.
            if (_streamingRun != null && _rawText.Length > 32768 &&
                _rawText.Length - _streamingPaintedLength < 4096 &&
                (DateTime.UtcNow - _streamingPaintedUtc).TotalSeconds < 1)
            {
                _markdownDirty = true; // tab-away/back repaints too
                // The 1s flush was only re-checked on the NEXT
                // chunk: a provider/tool pause left up to ~4k
                // received chars invisible indefinitely.
                ScheduleStreamingFlush();
                return;
            }
            var paragraph = _doc.Blocks.LastBlock as Paragraph;
            if (paragraph == null)
            {
                paragraph = new Paragraph { Margin = new Thickness(0), LineHeight = BodyLineHeight };
                _doc.Blocks.Add(paragraph);
            }
            // ONE isolate over the accumulated text, re-detected per
            // flush: isolating each ~150ms chunk separately laid the
            // isolates out right-to-left in an RTL bubble (scrambled
            // stream), and locking direction to chunk 1 pinned a
            // Persian body LTR behind an English/code intro.
            _doc.FlowDirection = MarkdownRenderer.DetectFlowDirection(_rawText);
            if (_streamingRun == null || !paragraph.Inlines.Contains(_streamingRun))
            {
                // A tab switch / theme flip mid-stream re-rendered
                // the partial answer as markdown (AppendMarkdown
                // nulls _streamingRun); appending a fresh whole-text
                // run after it showed the answer TWICE until the
                // final render. The streaming preview is plain text
                // over the whole _rawText, so it replaces the doc.
                _doc.Blocks.Clear();
                paragraph = new Paragraph { Margin = new Thickness(0), LineHeight = BodyLineHeight };
                _doc.Blocks.Add(paragraph);
                _streamingRun = new Run();
                _streamingRun.SetResourceReference(
                    TextElement.BackgroundProperty,
                    IsUser ? "B.BubbleUser" : "B.BubbleAi");
                _streamingRun.SetResourceReference(
                    TextElement.ForegroundProperty,
                    IsUser ? "B.BubbleUserForeground" : "B.BubbleAiForeground");
                paragraph.Inlines.Add(_streamingRun);
            }
            // Bounded: re-isolating the WHOLE answer with regex on
            // every flush is O(n^2) over a long stream. Past 32k
            // chars isolation is skipped (WPF bidi still applies,
            // doc direction already detected; the final markdown
            // render re-isolates per paragraph) — but the LINEAR
            // spoofing strip always runs: raw text let a model-
            // supplied U+202E visually reverse a long answer.
            _streamingRun.Text = _rawText.Length > 32768
                ? Localization.BidiText.StripSpoofingControls(_rawText)
                : Localization.BidiText.ForUi(_rawText,
                    _doc.FlowDirection == FlowDirection.RightToLeft);
            _streamingPaintedLength = _rawText.Length;
            _streamingPaintedUtc = DateTime.UtcNow;
            // No ScrollToEnd here: the bubble sizes to content inside the outer
            // ScrollViewer, which ChatView follows only while pinned to the bottom.
        }

        private void ScheduleStreamingFlush()
        {
            if (_streamingFlushTimer == null)
            {
                _streamingFlushTimer = new DispatcherTimer
                    { Interval = TimeSpan.FromSeconds(1) };
                _streamingFlushTimer.Tick += (s, args) =>
                {
                    _streamingFlushTimer.Stop();
                    if (IsLoaded && IsVisible)
                        AppendStreamingText(string.Empty);
                    else _markdownDirty = true;
                };
            }
            _streamingFlushTimer.Stop();
            _streamingFlushTimer.Start();
        }

        public void ReplaceText(string fullText)
        {
            if (!Dispatcher.CheckAccess())
            {
                PostToUi(() => ReplaceText(fullText));
                return;
            }
            // UI thread only: DispatcherTimer.Stop off-thread throws.
            if (_streamingFlushTimer != null)
                _streamingFlushTimer.Stop();
            _rawText = fullText ?? "";
            RaiseTextUpdated(false);
            if (!IsLoaded || !IsVisible) { _markdownDirty = true; return; }
            AppendMarkdown(_rawText);
        }

        private void AppendMarkdown(string text)
        {
            _markdownDirty = false;
            _streamingRun = null; // doc rebuilt below; run is detached
            if (string.Equals(text, _rawText, StringComparison.Ordinal))
                _streamingPaintedLength = _rawText.Length;
            try
            {
                ApplyResolvedThemeResources();
                _doc.FlowDirection = MarkdownRenderer.DetectFlowDirection(text);
                MarkdownRenderer.Render(_doc, text);
                ApplyLineTint(_doc.Blocks);
            }
            catch (Exception ex)
            {
                // A renderer failure must not escape Loaded/timer paths or
                // leave a half-rendered document: fall back to plain text.
                Logger.Error("ui", "Markdown render failed; plain-text fallback", ex);
                try
                {
                    _doc.Blocks.Clear();
                    // Fallback is one-shot, so full ForUi: raw text
                    // here reintroduced bidi spoofing (U+202E) on
                    // exactly the answers the renderer choked on.
                    _doc.Blocks.Add(new Paragraph(new Run(Localization.BidiText.ForUi(
                        text ?? "",
                        _doc.FlowDirection == FlowDirection.RightToLeft)))
                    {
                        Margin = new Thickness(0),
                        LineHeight = BodyLineHeight
                    });
                    ApplyLineTint(_doc.Blocks);
                }
                catch { }
            }
        }

        /// <summary>Per-line tint: Run background paints only the
        /// text extent of each wrapped line, so a 1-line message gets
        /// one tinted line and a 2-line message two — never a
        /// full-section card. Runs that already carry a background
        /// (code) keep theirs.</summary>
        private void ApplyLineTint(System.Collections.IEnumerable blocks)
        {
            foreach (object item in blocks)
            {
                var paragraph = item as Paragraph;
                if (paragraph != null) { TintInlines(paragraph.Inlines); continue; }
                var section = item as Section;
                if (section != null) { ApplyLineTint(section.Blocks); continue; }
                var list = item as List;
                if (list != null)
                    foreach (ListItem li in list.ListItems)
                        ApplyLineTint(li.Blocks);
                // Table body cells: without recursion their runs kept
                // the white user foreground on the transparent body --
                // white-on-white in Light theme (only the header cell
                // background was remapped).
                var table = item as Table;
                if (table != null)
                    foreach (TableRowGroup group in table.RowGroups)
                        foreach (TableRow row in group.Rows)
                            foreach (TableCell cell in row.Cells)
                                ApplyLineTint(cell.Blocks);
            }
        }

        private void TintInlines(InlineCollection inlines)
        {
            TintInlines(inlines, false);
        }

        private void TintInlines(InlineCollection inlines,
            bool preserveForeground)
        {
            foreach (Inline inline in inlines)
            {
                var span = inline as Span;
                if (span != null)
                {
                    // A Hyperlink carries B.Link on itself; its
                    // inner runs have no local foreground, so
                    // tinting them set the body colour as a local
                    // value and beat the inherited link colour —
                    // links rendered underlined but body-coloured
                    // (High Contrast HotTrack dead). Background
                    // tint still applies inside links.
                    TintInlines(span.Inlines, preserveForeground ||
                        inline is Hyperlink);
                    continue;
                }
                var run = inline as Run;
                if (run != null && run.Background == null)
                {
                    run.SetResourceReference(
                        TextElement.BackgroundProperty,
                        IsUser ? "B.BubbleUser" : "B.BubbleAi");
                    // Runs with their own foreground (list
                    // markers, code) keep it: tinting every run
                    // flattened them to plain text.
                    if (!preserveForeground &&
                        run.ReadLocalValue(
                            TextElement.ForegroundProperty) ==
                        DependencyProperty.UnsetValue)
                        run.SetResourceReference(
                            TextElement.ForegroundProperty,
                            IsUser ? "B.BubbleUserForeground" : "B.BubbleAiForeground");
                }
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
                "B.CodeNumber", "B.BubbleUserForeground", "B.BubbleAiForeground",
                "B.BubbleUser", "B.BubbleAi",
                // Table headers / danger / success / accent text
                // resolve inside the document too; missing keys
                // fell back to black (unreadable in Light theme).
                "B.Surface", "B.Danger", "B.Success", "B.AccentForeground"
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
                    // Table cell borders / horizontal rule use
                    // B.Border on the blue user tint: 1.56:1
                    // (Light) and 1.22:1 (Dark), effectively
                    // invisible. The user foreground is the
                    // only colour guaranteed on that tint.
                    _doc.Resources["B.Border"] = userFg;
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
