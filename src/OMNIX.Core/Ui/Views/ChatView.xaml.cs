using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Documents;
using System.Windows.Threading;
using OMNIX.Core.Ui.Markdown;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OMNIX.Core.Storage;

namespace OMNIX.Core.Ui
{
    /// <summary>
    /// Chat page (spec Section 5): bubbles, real streaming, real Stop (CancellationToken),
    /// New Chat / Copy / Retry / Stop / Clear, attach-image buttons and the context bar.
    ///
    /// Round 2 layout/scrolling contract:
    ///  - The message list is the only star-sized row: it takes ALL remaining pane
    ///    height at any dock size; header/input/status/context are compact Auto rows.
    ///  - Auto-scroll follows new/streaming content ONLY while the user is pinned
    ///    near the bottom. Scrolled up to read = never yanked down; a small
    ///    jump-to-bottom pill appears instead (with an unseen-message count).
    ///  - Long chats render a capped window (last 100 messages, "earlier" loads 50
    ///    more, oldest trimmed past 140 while pinned) so Office never hangs.
    ///  - Streaming updates only the streaming bubble (and, when visible, its
    ///    transcript section); the hidden alternate view renders lazily on toggle.
    /// </summary>
    public partial class ChatView : UserControl
    {
        private const int RenderWindow = 100;   // messages rendered on load
        private const int EarlierPage = 50;     // messages added per "earlier" click
        private const int TrimThreshold = 140;  // trim oldest beyond this (while pinned)
        private const int TrimCount = 40;
        private const double PinThreshold = 48; // px from bottom that still counts as pinned

        private WorkspaceController _controller;
        private ImageAttachment _pendingImage;
        private bool _reloading;
        private bool _busy;
        private string _lastOperationPhase;
        private readonly Queue<string> _operationHistory = new Queue<string>();

        // Rendered-window model: _allTurns is the full history; _bubbles/_parts are
        // the rendered slice starting at _windowStart, kept index-parallel.
        private List<ChatTurn> _allTurns = new List<ChatTurn>();
        private int _windowStart;
        private readonly List<ChatBubble> _bubbles = new List<ChatBubble>();
        private readonly List<ConversationPart> _parts = new List<ConversationPart>();

        private sealed class ConversationPart
        {
            public Paragraph Header;
            public Section Content;
            public ChatRole Role;
            public DateTime TimestampUtc;
            public BlockUIContainer ImageBlock;
            public string Text = "";         // latest raw text
            public string RenderedText;      // what the section currently shows (null = never)
            public Paragraph StreamingParagraph;
            public bool Dirty = true;        // transcript section needs (re)render
        }

        private bool _pinned = true;         // user is at/near the bottom: follow content
        private int _unseenCount;            // messages arrived while scrolled up
        private bool _scrollQueued;          // a deferred scroll-to-bottom is pending
        private DispatcherTimer _jumpTimer;  // smooth jump-to-bottom animation
        private bool _executionDetailsUserToggled;

        public ChatView()
        {
            InitializeComponent();
            Loaded += (sender,args)=>{
                // Loaded can re-fire on reparenting; never stack duplicates.
                Theming.ThemeManager.Instance.ThemeChanged-=RefreshConversationTheme;
                Theming.ThemeManager.Instance.ThemeChanged+=RefreshConversationTheme;
            };
            Unloaded += (sender,args)=>{
                Theming.ThemeManager.Instance.ThemeChanged-=RefreshConversationTheme;
                if (_jumpTimer != null) { _jumpTimer.Stop(); _jumpTimer = null; }
            };
            // RichTextBox has no ScrollChanged of its own; its inner ScrollViewer's
            // routed event bubbles up to here.
            ConversationBox.AddHandler(ScrollViewer.ScrollChangedEvent,
                new ScrollChangedEventHandler(OnTranscriptScrollChanged));
            UpdateEarlierButton();
            UpdateJumpButton();
            ApplyExecutionDetails(true); // chevron + ItemStatus from the start
        }

        public void Initialize(WorkspaceController controller)
        {
            _controller = controller;
            InitSpeedBox();
            InitModeBox();
            RefreshSkillPicker();
            RefreshQuickActions();
        }

        // ------------------------------------------------------- quick actions

        private string _quickHost;
        private bool _quickHasSelection;
        private string _quickSignature;

        /// <summary>Host/selection changed (WorkspaceController.RefreshContextBar,
        /// which Office selection events already drive). Rebuilds only on change.</summary>
        public void RefreshQuickActions(string hostName, bool hasSelection)
        {
            bool hostChanged = !string.Equals(_quickHost, hostName,
                StringComparison.OrdinalIgnoreCase);
            _quickHost = hostName;
            _quickHasSelection = hasSelection;
            if (hostChanged) RefreshSkillPicker();
            RebuildQuickActions(false);
        }

        /// <summary>Force rebuild with the last known host/selection (language
        /// change, view load, after a response).</summary>
        public void RefreshQuickActions()
        {
            RebuildQuickActions(true);
        }

        private static string TranscriptHeaderText(
            ChatRole role, DateTime timestampUtc, string lang)
        {
            return (role == ChatRole.User
                    ? Localization.Strings.T("S.Chat.You", lang)
                    : Localization.Strings.T("S.Chat.Assistant", lang))
                + " · " + Localization.BidiText.LocalizeDigits(
                    timestampUtc.ToLocalTime().ToString("HH:mm"),
                    Localization.Strings.IsPersian(lang));
        }

        /// <summary>fa/en switch: re-label code-set text (bubble headers/copy
        /// tooltips, transcript headers, earlier/jump pills). XAML
        /// DynamicResource text and the pane FlowDirection are swapped by
        /// WorkspaceController.ApplyLanguage.</summary>
        public void RefreshLanguage()
        {
            RefreshSkillPicker();
            foreach (var bubble in _bubbles) bubble.RefreshLanguage();
            // Transcript headers are code-set text too: relabel them, or
            // the alternate view stays in the previous language.
            foreach (var part in _parts)
            {
                part.Header.Inlines.Clear();
                part.Header.Inlines.Add(new Run(TranscriptHeaderText(
                    part.Role, part.TimestampUtc, UiLanguage)));
            }
            ApplyExecutionDetails(ExecutionDetails.Visibility == Visibility.Visible);
            UpdateEarlierButton();
            UpdateJumpButton();
            if (ReviewBorder.Visibility == Visibility.Visible)
                RefreshReviewPanel(); // rows are code-set fa/en text
        }

        private void RebuildQuickActions(bool force)
        {
            bool persian = Localization.Strings.IsPersian(UiLanguage);
            string signature = (_quickHost ?? "") + "|" + _quickHasSelection + "|" + persian;
            if (!force && signature == _quickSignature) return;
            _quickSignature = signature;
            QuickChipsPanel.Children.Clear();
            var chips = Agent.QuickActions.For(
                Agent.QuickActions.ParseHost(_quickHost), _quickHasSelection, persian);
            foreach (var chip in chips)
            {
                var captured = chip;
                var button = new Button
                {
                    Style = TryFindResource("ChipButtonStyle") as Style,
                    Content = captured.Label,
                    ToolTip = captured.Prompt,
                    IsEnabled = !_busy
                };
                System.Windows.Automation.AutomationProperties.SetAutomationId(
                    button, "OMNIX.QuickChip." + captured.Id);
                System.Windows.Automation.AutomationProperties.SetName(button, captured.Label);
                System.Windows.Automation.AutomationProperties.SetHelpText(button, captured.Prompt);
                button.Click += (sender, args) =>
                {
                    // Same send path as typing the prompt; the current draft and
                    // any pending image are left untouched for a manual send.
                    if (_controller == null || _busy) return;
                    _controller.SendMessage(captured.Prompt, null);
                };
                QuickChipsPanel.Children.Add(button);
            }
            QuickChipsBorder.Visibility = chips.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private static string UiLanguage
        {
            get
            {
                try { return OMNIX.Core.Settings.SettingsManager.Instance.Settings.UiLanguage; }
                catch { return "en"; }
            }
        }

        // In-pane execution speed: writes the same setting the Settings page edits,
        // so staged builds can be slowed down or sped up while they run.
        /// <summary>Mode/speed changed in another pane or Office host:
        /// re-read the persisted values into the combo boxes (guarded, so
        /// this cannot trigger a save).</summary>
        public void RefreshModeSpeedBoxes()
        {
            InitSpeedBox();
            InitModeBox();
        }

        private bool _speedInit;
        private void InitSpeedBox()
        {
            try
            {
                // Labels come from the fa/en string dictionaries (DynamicResource).
                int delay = OMNIX.Core.Settings.SettingsManager.Instance.Settings.ExecutionStepDelayMs;
                int index = delay >= 1200 ? 0 : delay >= 550 ? 1 : delay >= 100 ? 2 : 3;
                _speedInit = true;
                SpeedBox.SelectedIndex = index;
                _speedInit = false;
            }
            catch { _speedInit = false; }
        }

        // Ask/Plan/Edit mode: persisted in settings; gateway + executor +
        // confirmation handler read it per request, so switching takes
        // effect on the next send (and blocks writes immediately in Ask).
        private bool _modeInit;
        private void InitModeBox()
        {
            try
            {
                var mode = OMNIX.Core.Settings.SettingsManager.Instance.Settings.AgentMode;
                _modeInit = true;
                ModeBox.SelectedIndex = mode == OMNIX.Core.Tools.AgentMode.Ask ? 0
                    : mode == OMNIX.Core.Tools.AgentMode.Edit ? 2 : 1;
                _modeInit = false;
            }
            catch { _modeInit = false; }
        }

        private void OnModeChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_modeInit) return;
            try
            {
                var item = ModeBox.SelectedItem as ComboBoxItem;
                if (item == null) return;
                var settings = OMNIX.Core.Settings.SettingsManager.Instance.Settings;
                settings.AgentMode = OMNIX.Core.Tools.AgentModePolicy.Parse(
                    Convert.ToString(item.Tag));
                OMNIX.Core.Settings.SettingsManager.Instance.QueueSave(); // routine toggle: debounced background persistence
            }
            catch { }
        }

        private void OnSpeedChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_speedInit) return;
            try
            {
                var item = SpeedBox.SelectedItem as ComboBoxItem;
                int delay;
                if (item == null || !int.TryParse(Convert.ToString(item.Tag), out delay)) return;
                var settings = OMNIX.Core.Settings.SettingsManager.Instance.Settings;
                settings.ExecutionStepDelayMs = delay;
                OMNIX.Core.Settings.SettingsManager.Instance.QueueSave(); // routine toggle: debounced background persistence
            }
            catch { }
        }

        // ------------------------------------------------------- skill picker + handoff

        private bool _skillInit;

        /// <summary>Rebuild picker options for the current host/language,
        /// preserving the controller's pin when it is still valid here
        /// (an other-host pin falls back to Auto in the UI and controller).</summary>
        public void RefreshSkillPicker()
        {
            try
            {
                bool persian = Localization.Strings.IsPersian(UiLanguage);
                var host = Agent.SkillPackParser.ParseHost(_quickHost);
                var options = Agent.SkillPicker.Options(
                    Agent.Skills.Packs, host, persian,
                    Localization.Strings.T("S.Skill.Auto", UiLanguage));
                string pinned = _controller != null ? _controller.PinnedSkillId : null;
                _skillInit = true;
                SkillBox.Items.Clear();
                int selected = 0;
                for (int i = 0; i < options.Count; i++)
                {
                    SkillBox.Items.Add(new ComboBoxItem
                    {
                        Content = options[i].Label,
                        Tag = options[i].Id
                    });
                    if (pinned != null && string.Equals(options[i].Id, pinned,
                            StringComparison.OrdinalIgnoreCase))
                        selected = i;
                }
                SkillBox.SelectedIndex = selected;
                _skillInit = false;
                if (_controller != null && selected == 0 && pinned != null)
                    _controller.PinnedSkillId = null; // pin not valid in this host
                SkillBox.IsEnabled = !_busy;
                ShareContextButton.IsEnabled = !_busy;
                ReceiveContextButton.IsEnabled = !_busy;
                // Tracked-changes review exists in Word only.
                ReviewButton.Visibility = _controller != null
                    && _controller.HasWordReview
                    ? Visibility.Visible : Visibility.Collapsed;
                ReviewButton.IsEnabled = !_busy;
                if (ReviewButton.Visibility != Visibility.Visible)
                    ReviewBorder.Visibility = Visibility.Collapsed;
            }
            catch { _skillInit = false; }
        }

        private void OnSkillChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_skillInit || _controller == null) return;
            try
            {
                var item = SkillBox.SelectedItem as ComboBoxItem;
                _controller.PinnedSkillId = item != null
                    ? Convert.ToString(item.Tag) : null;
                if (string.IsNullOrWhiteSpace(_controller.PinnedSkillId))
                    _controller.PinnedSkillId = null;
            }
            catch { }
        }

        private void OnShareContext(object sender, RoutedEventArgs e)
        {
            if (_controller == null || _busy) return;
            _controller.ShareCrossAppContext();
        }

        private void OnReceiveContext(object sender, RoutedEventArgs e)
        {
            if (_controller == null || _busy) return;
            _controller.ReceiveCrossAppContext();
        }

        // ------------------------------------------- tracked-changes review list

        private void OnReviewToggle(object sender, RoutedEventArgs e)
        {
            if (ReviewBorder.Visibility == Visibility.Visible)
            {
                ReviewBorder.Visibility = Visibility.Collapsed;
                return;
            }
            RefreshReviewPanel();
            ReviewBorder.Visibility = Visibility.Visible;
        }

        private void OnReviewRefresh(object sender, RoutedEventArgs e)
        {
            RefreshReviewPanel();
        }

        private void OnReviewClose(object sender, RoutedEventArgs e)
        {
            ReviewBorder.Visibility = Visibility.Collapsed;
        }

        /// <summary>Rebuild the review rows from a fresh snapshot. Called
        /// on open, on Refresh, after every decision (indexes shift) and
        /// on language switch while open. Accept/Reject are destructive:
        /// each click confirms with the exact revision named, then the
        /// adapter's identity-key guard re-proves the target.</summary>
        public void RefreshReviewPanel()
        {
            bool persian = Localization.Strings.IsPersian(UiLanguage);
            ReviewPanel.Children.Clear();
            var snapshot = _controller != null
                ? _controller.ReadTrackedChanges() : null;
            if (snapshot == null)
            {
                ReviewTitle.Text = Localization.Strings.T(
                    "S.Review.Unavailable", UiLanguage);
                return;
            }
            ReviewTitle.Text = string.Format(
                Localization.Strings.T("S.Review.Title", UiLanguage),
                Localization.BidiText.LocalizeDigits(
                    snapshot.TotalCount.ToString(), persian))
                + " — " + Localization.Strings.T(
                    snapshot.TrackChangesOn
                        ? "S.Review.TrackOn" : "S.Review.TrackOff", UiLanguage);
            if (snapshot.TotalCount == 0)
            {
                ReviewPanel.Children.Add(ReviewNote(
                    Localization.Strings.T("S.Review.Empty", UiLanguage)));
                return;
            }
            foreach (var revision in snapshot.Revisions)
            {
                var captured = revision;
                string rowText = Localization.BidiText.ForUi(
                    Tools.WordReview.RowText(captured, persian), persian);
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition
                    { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition
                    { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition
                    { Width = GridLength.Auto });
                var label = new TextBlock
                {
                    Text = rowText,
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center
                };
                label.SetResourceReference(
                    TextBlock.ForegroundProperty, "B.Foreground");
                Grid.SetColumn(label, 0);
                row.Children.Add(label);
                var accept = ReviewDecisionButton(
                    "S.Journal.Accept", captured, true, rowText);
                Grid.SetColumn(accept, 1);
                row.Children.Add(accept);
                var reject = ReviewDecisionButton(
                    "S.Journal.Reject", captured, false, rowText);
                Grid.SetColumn(reject, 2);
                row.Children.Add(reject);
                ReviewPanel.Children.Add(row);
            }
            int notListed = snapshot.TotalCount - snapshot.Revisions.Count;
            if (notListed > 0)
                ReviewPanel.Children.Add(ReviewNote(string.Format(
                    Localization.Strings.T("S.Review.More", UiLanguage),
                    Localization.BidiText.LocalizeDigits(
                        notListed.ToString(), persian))));
        }

        private TextBlock ReviewNote(string text)
        {
            var note = new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 2)
            };
            note.SetResourceReference(
                TextBlock.ForegroundProperty, "B.ForegroundDim");
            return note;
        }

        private Button ReviewDecisionButton(string labelKey,
            Tools.WordRevisionInfo revision, bool accept, string rowText)
        {
            var button = new Button
            {
                Content = Localization.Strings.T(labelKey, UiLanguage),
                Style = FindResource("MiniButton") as Style,
                Margin = new Thickness(4, 0, 0, 0),
                Padding = new Thickness(7, 2, 7, 2),
                IsEnabled = !_busy
            };
            System.Windows.Automation.AutomationProperties.SetName(
                button, button.Content + " " + rowText);
            button.Click += (sender, args) =>
                DecideReviewRevision(revision, accept, rowText);
            return button;
        }

        private void DecideReviewRevision(Tools.WordRevisionInfo revision,
            bool accept, string rowText)
        {
            if (_controller == null || revision == null) return;
            if (_busy)
            {
                ShowError(Localization.Strings.T("S.Review.Busy", UiLanguage));
                return;
            }
            // Destructive: confirm first, naming the exact revision.
            if (!Dialogs.OmnixDialogs.ConfirmDestructive(
                    accept ? "S.Review.AcceptOneTitle" : "S.Review.RejectOneTitle",
                    accept ? "S.Journal.Accept" : "S.Journal.Reject",
                    rowText))
                return;
            string error;
            bool decided = _controller.DecideRevision(
                revision.Index, Tools.WordReview.RevisionKey(revision),
                accept, out error);
            if (!decided)
            {
                ShowError(error == "busy"
                    ? Localization.Strings.T("S.Review.Busy", UiLanguage)
                    : error == "changed"
                        ? Localization.Strings.T("S.Review.Changed", UiLanguage)
                        : Localization.Strings.T(
                            "S.Review.Unavailable", UiLanguage));
            }
            // Indexes shift after a decision (and the list may be stale
            // after a failure): always re-read before the next click.
            RefreshReviewPanel();
        }

        private void RefreshConversationTheme()
        {
            if (Dispatcher.HasShutdownStarted) return;
            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!IsLoaded) return;
                    if (TranscriptVisible) RenderAllTranscriptParts();
                    else foreach (var part in _parts) part.Dirty = true;
                }));
            }
            catch (InvalidOperationException) { /* shutdown race */ }
        }

        public ContextMenu ActionsMenu
        {
            get
            {
                // SetBusy touches this on every request; a missing resource
                // must degrade to an empty menu, not fault the chat flow.
                return TryFindResource("WorkspaceActions") as ContextMenu
                    ?? new ContextMenu();
            }
        }
        private WorkspaceView Workspace() {
            DependencyObject node=this;
            while(node!=null && !(node is WorkspaceView)) node=VisualTreeHelper.GetParent(node);
            return node as WorkspaceView;
        }
        private void OnMenuSettings(object sender,RoutedEventArgs e) { var view=Workspace();if(view!=null) view.ShowSettingsTab(); }
        private void OnMenuAbout(object sender,RoutedEventArgs e) { var view=Workspace();if(view!=null) view.ShowAboutTab(); }
        private void OnMenuLearn(object sender,RoutedEventArgs e) { var view=Workspace();if(view!=null) view.ShowLearnTab(); }

        private bool TranscriptVisible { get { return ConversationBox.Visibility == Visibility.Visible; } }

        // ------------------------------------------------------------- message list

        public ChatBubble AppendTurn(ChatTurn turn)
        {
            if (turn == null) return null;
            _allTurns.Add(turn);
            var bubble = CreateRendered(turn, -1);
            if (!_reloading)
            {
                // Sending your own message always jumps to the bottom; an assistant
                // turn only follows when the user is already pinned there.
                if (turn.Role == ChatRole.User || _pinned)
                {
                    _pinned = true;
                    _unseenCount = 0;
                    QueueScrollToBottom();
                }
                else
                {
                    _unseenCount++;
                    UpdateJumpButton();
                }
                TrimOldestIfNeeded();
            }
            return bubble;
        }

        public void ReloadMessages(IEnumerable<ChatTurn> turns)
        {
            _allTurns = turns != null
                ? turns.Where(t => t != null).ToList()
                : new List<ChatTurn>();
            // Absolute safety cap on reload (controller already mirrors
            // the persisted HistoryMaxMessages bound).
            if (_allTurns.Count > 10000)
                _allTurns.RemoveRange(0, _allTurns.Count - 10000);
            MessagesPanel.Children.Clear();
            _bubbles.Clear();
            _parts.Clear();
            ConversationBox.Document.Blocks.Clear();
            _windowStart = Math.Max(0, _allTurns.Count - RenderWindow);
            _reloading = true;
            try
            {
                for (int i = _windowStart; i < _allTurns.Count; i++)
                    CreateRendered(_allTurns[i], -1);
            }
            finally { _reloading = false; }
            _pinned = true;
            _unseenCount = 0;
            UpdateEarlierButton();
            UpdateJumpButton();
            QueueScrollToBottom();
        }

        /// <summary>Creates bubble + transcript section for one turn and inserts them
        /// at the given rendered index (-1 = append).</summary>
        private ChatBubble CreateRendered(ChatTurn turn, int insertIndex)
        {
            var bubble = new ChatBubble(turn);
            ApplyBubbleWidth(bubble);

            string lang = UiLanguage;
            var header = new Paragraph(new Run(
                TranscriptHeaderText(turn.Role, turn.TimestampUtc, lang)))
            {
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 8, 0, 2)
            };
            header.SetResourceReference(TextElement.ForegroundProperty, "B.ForegroundDim");
            var content = new Section
            {
                Margin = new Thickness(0, 0, 0, 8),
                LineHeight = ChatBubble.BodyLineHeight
            };
            var part = new ConversationPart
            {
                Header = header,
                Content = content,
                Text = turn.Text ?? "",
                Role = turn.Role,
                TimestampUtc = turn.TimestampUtc
            };
            var firstImage = turn.HasImages
                ? turn.Images.FirstOrDefault(i => i != null && i.PngBytes != null && i.PngBytes.Length > 0)
                : null;
            if (firstImage != null)
            {
                try
                {
                    var bitmap = new BitmapImage();
                    using (var source = new System.IO.MemoryStream(firstImage.PngBytes))
                    {
                        bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
                        bitmap.StreamSource = source; bitmap.EndInit(); bitmap.Freeze();
                    }
                    part.ImageBlock = new BlockUIContainer(
                        new Image { Source = bitmap, MaxHeight = 120, Stretch = Stretch.Uniform });
                }
                catch { }
            }

            bubble.TextUpdated += (text, streaming) => OnBubbleText(part, text, streaming);

            if (insertIndex < 0 || insertIndex >= _bubbles.Count)
            {
                _bubbles.Add(bubble);
                _parts.Add(part);
                MessagesPanel.Children.Add(bubble);
                ConversationBox.Document.Blocks.Add(header);
                ConversationBox.Document.Blocks.Add(content);
                if (part.ImageBlock != null) ConversationBox.Document.Blocks.Add(part.ImageBlock);
            }
            else
            {
                _bubbles.Insert(insertIndex, bubble);
                _parts.Insert(insertIndex, part);
                MessagesPanel.Children.Insert(insertIndex, bubble);
                InsertTranscriptBlocks(insertIndex, part);
            }

            // The visible surface renders now; the hidden one renders lazily on toggle.
            if (TranscriptVisible) RenderConversationPart(part, part.Text, false);
            return bubble;
        }

        private void InsertTranscriptBlocks(int partIndex, ConversationPart part)
        {
            int blockIndex = 0;
            for (int i = 0; i < partIndex; i++)
                blockIndex += 2 + (_parts[i].ImageBlock != null ? 1 : 0);
            // Walk to the anchor instead of ToList()-ing every block:
            // "show earlier" inserts 50 parts, and copying the whole
            // block collection per insert made it O(page x window).
            Block anchor = ConversationBox.Document.Blocks.FirstBlock;
            for (int i = 0; i < blockIndex && anchor != null; i++)
                anchor = anchor.NextBlock;
            var mine = new List<Block> { part.Header, part.Content };
            if (part.ImageBlock != null) mine.Add(part.ImageBlock);
            if (anchor == null)
            {
                foreach (var block in mine) ConversationBox.Document.Blocks.Add(block);
            }
            else
            {
                foreach (var block in mine)
                    ConversationBox.Document.Blocks.InsertBefore(anchor, block);
            }
        }

        private void TrimOldestIfNeeded()
        {
            // Only while pinned at the bottom: trimming shifts content, and a user
            // reading history must never lose their place (or the messages).
            if (!_pinned || _bubbles.Count <= TrimThreshold) return;
            int remove = Math.Min(TrimCount, _bubbles.Count - RenderWindow);
            if (remove <= 0) return;
            for (int i = 0; i < remove; i++)
            {
                MessagesPanel.Children.Remove(_bubbles[i]);
                ConversationBox.Document.Blocks.Remove(_parts[i].Header);
                ConversationBox.Document.Blocks.Remove(_parts[i].Content);
                if (_parts[i].ImageBlock != null)
                    ConversationBox.Document.Blocks.Remove(_parts[i].ImageBlock);
            }
            _bubbles.RemoveRange(0, remove);
            _parts.RemoveRange(0, remove);
            _windowStart += remove;
            // Bound the full-history list too: turns before the rendered
            // window exist only for Earlier paging. Past the cap, drop the
            // oldest unrendered turns (rendered slice and indices stay
            // consistent because _windowStart shifts by the same amount).
            const int MaxAllTurns = 2000;
            if (_allTurns.Count > MaxAllTurns && _windowStart > 0)
            {
                int drop = Math.Min(_windowStart, _allTurns.Count - MaxAllTurns);
                if (drop > 0)
                {
                    _allTurns.RemoveRange(0, drop);
                    _windowStart -= drop;
                }
            }
            UpdateEarlierButton();
            QueueScrollToBottom();
        }

        private void OnShowEarlier(object sender, RoutedEventArgs e)
        {
            if (_windowStart > _allTurns.Count) _windowStart = _allTurns.Count;
            if (_windowStart <= 0) return;
            int from = Math.Max(0, _windowStart - EarlierPage);
            // Preserve the reading position: remember offset/extent, prepend, then
            // shift the offset by exactly the height that was added above.
            double offsetBefore = TranscriptVisible ? ConversationBox.VerticalOffset : MessagesScroll.VerticalOffset;
            double extentBefore = TranscriptVisible ? ConversationBox.ExtentHeight : MessagesScroll.ExtentHeight;
            for (int i = from; i < _windowStart; i++)
                CreateRendered(_allTurns[i], i - from);
            _windowStart = from;
            UpdateEarlierButton();
            UpdateLayout();
            double extentAfter = TranscriptVisible ? ConversationBox.ExtentHeight : MessagesScroll.ExtentHeight;
            double target = offsetBefore + Math.Max(0, extentAfter - extentBefore);
            if (TranscriptVisible) ConversationBox.ScrollToVerticalOffset(target);
            else MessagesScroll.ScrollToVerticalOffset(target);
        }

        private void UpdateEarlierButton()
        {
            ShowEarlierBorder.Visibility = _windowStart > 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowEarlierButton.Content =
                "↑ " + Localization.Strings.T("S.Chat.ShowEarlier", UiLanguage)
                + " (" + Localization.BidiText.LocalizeDigits(
                    _windowStart.ToString(),
                    Localization.Strings.IsPersian(UiLanguage)) + ")";
        }

        // ------------------------------------------------------------- rendering

        private void OnBubbleText(ConversationPart part, string text, bool streaming)
        {
            part.Text = text ?? "";
            if (TranscriptVisible) RenderConversationPart(part, part.Text, streaming);
            else part.Dirty = true;
            // Follow streaming only while pinned; otherwise just offer the pill.
            if (_pinned) QueueScrollToBottom();
            else UpdateJumpButton();
        }

        private void RenderAllTranscriptParts()
        {
            foreach (var part in _parts)
                if (part.Dirty || part.RenderedText != part.Text)
                    RenderConversationPart(part, part.Text, false);
        }

        // Adopts the single already-rendered paragraph as the streaming
        // paragraph when its plain text is exactly what was rendered, so a
        // streaming delta can append in place instead of rebuilding the
        // block (which would discard selection and scroll anchoring).
        private bool TryAdoptRenderedParagraph(ConversationPart part)
        {
            if (part.Content.Blocks.Count != 1) return false;
            var paragraph = part.Content.Blocks.FirstBlock as Paragraph;
            if (paragraph == null) return false;
            string rendered = new TextRange(paragraph.ContentStart, paragraph.ContentEnd).Text;
            if (!string.Equals(rendered.TrimEnd('\r', '\n'), part.RenderedText,
                    StringComparison.Ordinal))
                return false;
            part.StreamingParagraph = paragraph;
            return true;
        }

        private void RenderConversationPart(ConversationPart part, string text, bool streaming)
        {
            var content = part.Content;
            text = text ?? "";
            ConversationBox.Document.Foreground = (TryFindResource("B.Foreground") as Brush ?? Brushes.Black);
            content.FlowDirection = MarkdownRenderer.DetectFlowDirection(text);
            if (streaming && part.RenderedText != null
                && text.StartsWith(part.RenderedText, StringComparison.Ordinal)
                && (part.StreamingParagraph != null || TryAdoptRenderedParagraph(part)))
            {
                // Keep the existing text/selection and append only this transport batch.
                // Adoption covers opening the transcript mid-stream: the part was
                // markdown-rendered on toggle (StreamingParagraph == null), and
                // rebuilding it on the first delta would drop the user's selection.
                string added = text.Substring(part.RenderedText.Length);
                if (added.Length > 0) part.StreamingParagraph.Inlines.Add(new Run(added));
            }
            else if (streaming)
            {
                content.Blocks.Clear();
                part.StreamingParagraph = new Paragraph(new Run(text))
                {
                    Margin = new Thickness(0),
                    LineHeight = ChatBubble.BodyLineHeight
                };
                content.Blocks.Add(part.StreamingParagraph);
            }
            else
            {
                content.Blocks.Clear();
                part.StreamingParagraph = null;
                var doc = new FlowDocument();
                doc.SetResourceReference(TextElement.ForegroundProperty, "B.Foreground");
                // Resolve the pane brush explicitly for Markdown tables/code in VSTO.
                doc.Foreground = (TryFindResource("B.Foreground") as Brush ?? Brushes.Black);
                doc.LineHeight = ChatBubble.BodyLineHeight;
                foreach (string key in new[]{"B.Foreground","B.ForegroundDim","B.Border","B.Accent","B.Link","B.CodeBackground","B.CodeKeyword","B.CodeString","B.CodeComment","B.CodeNumber"})
                {
                    var brush = TryFindResource(key) as Brush;
                    if (brush != null) doc.Resources[key] = brush;
                }
                MarkdownRenderer.Render(doc, text);
                while (doc.Blocks.FirstBlock != null)
                {
                    var block = doc.Blocks.FirstBlock;
                    doc.Blocks.Remove(block);
                    content.Blocks.Add(block);
                }
            }
            part.RenderedText = text;
            part.Dirty = false;
        }

        // ------------------------------------------------------------- scrolling

        private void OnMessagesScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (TranscriptVisible) return;
            UpdatePinned(e.VerticalOffset, e.ViewportHeight, e.ExtentHeight);
        }

        private void OnTranscriptScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (!TranscriptVisible) return;
            UpdatePinned(e.VerticalOffset, e.ViewportHeight, e.ExtentHeight);
        }

        private void UpdatePinned(double offset, double viewport, double extent)
        {
            bool nearBottom = extent <= viewport + 1 || offset + viewport >= extent - PinThreshold;
            if (nearBottom)
            {
                _pinned = true;
                _unseenCount = 0;
            }
            else if (!_scrollQueued && _jumpTimer == null)
            {
                // Content growing under a pending programmatic scroll must not
                // unpin us; only a real scroll away from the bottom does.
                _pinned = false;
            }
            UpdateJumpButton();
        }

        private bool ActiveScrollable()
        {
            if (TranscriptVisible)
                return ConversationBox.ExtentHeight > ConversationBox.ViewportHeight + 4;
            return MessagesScroll.ExtentHeight > MessagesScroll.ViewportHeight + 4;
        }

        private void UpdateJumpButton()
        {
            bool show = !_pinned && ActiveScrollable();
            JumpToBottomButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show)
            {
                JumpToBottomButton.Content = "↓ " + Localization.Strings.T("S.Chat.JumpToBottom", UiLanguage)
                    + (_unseenCount > 0
                        ? " · " + Localization.BidiText.LocalizeDigits(
                            _unseenCount.ToString(),
                            Localization.Strings.IsPersian(UiLanguage))
                        : "");
            }
        }

        private void QueueScrollToBottom()
        {
            if (_scrollQueued) return;
            if (Dispatcher.HasShutdownStarted) return;
            _scrollQueued = true;
            // Background priority runs after layout, so the new content height is
            // known; coalescing keeps streaming tokens from queueing a scroll each.
            try
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    _scrollQueued = false;
                    if (_pinned) ScrollActiveToBottom();
                }));
            }
            catch (InvalidOperationException)
            {
                _scrollQueued = false; // shutdown race: never wedge the flag
            }
        }

        private void ScrollActiveToBottom()
        {
            if (TranscriptVisible)
            {
                if (ConversationBox.Selection.IsEmpty) ConversationBox.ScrollToEnd();
            }
            else MessagesScroll.ScrollToEnd();
            _pinned = true;
            _unseenCount = 0;
            UpdateJumpButton();
        }

        private void OnJumpToBottom(object sender, RoutedEventArgs e)
        {
            // Short eased glide instead of a jarring teleport; retargets each tick
            // so streaming growth during the glide is still landed on.
            if (_jumpTimer != null) { _jumpTimer.Stop(); _jumpTimer = null; }
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _jumpTimer = timer;
            timer.Tick += (s, args) =>
            {
                if (!object.ReferenceEquals(_jumpTimer, timer)) return;
                double offset = TranscriptVisible ? ConversationBox.VerticalOffset : MessagesScroll.VerticalOffset;
                double viewport = TranscriptVisible ? ConversationBox.ViewportHeight : MessagesScroll.ViewportHeight;
                double extent = TranscriptVisible ? ConversationBox.ExtentHeight : MessagesScroll.ExtentHeight;
                double target = Math.Max(0, extent - viewport);
                double next = offset + (target - offset) * 0.4;
                if (target - offset < 2 || next <= offset)
                {
                    timer.Stop();
                    if (object.ReferenceEquals(_jumpTimer, timer)) _jumpTimer = null;
                    ScrollActiveToBottom();
                    return;
                }
                if (TranscriptVisible) ConversationBox.ScrollToVerticalOffset(next);
                else MessagesScroll.ScrollToVerticalOffset(next);
            };
            timer.Start();
        }

        // ------------------------------------------------------------- layout

        private void OnChatViewSizeChanged(object sender, SizeChangedEventArgs e)
        {
            ApplyBubbleWidths();
            // On a short pane the execution details collapse by themselves so the
            // chat keeps its height — unless the user toggled them manually.
            if (!_executionDetailsUserToggled)
                ApplyExecutionDetails(ActualHeight >= 520);
        }

        private void ApplyBubbleWidth(ChatBubble bubble)
        {
            double width = MessagesScroll.ViewportWidth;
            if (width < 50) width = ActualWidth;
            if (width < 50) return;
            double max = Math.Max(220, Math.Min(560, width * 0.94));
            if (Math.Abs(bubble.MaxWidth - max) > 2) bubble.MaxWidth = max;
        }

        private void ApplyBubbleWidths()
        {
            foreach (var bubble in _bubbles) ApplyBubbleWidth(bubble);
        }

        private void ApplyExecutionDetails(bool expanded)
        {
            ExecutionDetails.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            // Collapsed chevron points toward the reading direction:
            // right in English, left in Persian RTL.
            ExecutionToggle.Content = expanded ? "▾"
                : Localization.Strings.IsPersian(UiLanguage) ? "◂" : "▸";
            // A plain Button exposes no expanded/collapsed state to UIA;
            // ItemStatus is what screen readers announce for it.
            System.Windows.Automation.AutomationProperties.SetItemStatus(
                ExecutionToggle,
                Localization.Strings.T(
                    expanded ? "S.Chat.Expanded" : "S.Chat.Collapsed", UiLanguage));
        }

        private void OnExecutionToggle(object sender, RoutedEventArgs e)
        {
            _executionDetailsUserToggled = true;
            ApplyExecutionDetails(ExecutionDetails.Visibility != Visibility.Visible);
            if (_pinned) QueueScrollToBottom();
        }

        // ------------------------------------------------------------- state

        public void SetBusy(bool busy)
        {
            _busy = busy;
            ExecutionLesson.Text = ""; ExecutionLesson.Visibility = Visibility.Collapsed;
            if (busy)
            {
                _lastOperationPhase = "preparing";
                _operationHistory.Clear();
                ExecutionHistory.Clear();
                ExecutionText.Text = Localization.Strings.T("S.Execution.Preparing", UiLanguage);
                ExecutionText.ToolTip = ExecutionText.Text;
                ExecutionText.SetResourceReference(TextBlock.ForegroundProperty, "B.Foreground");
                ExecutionBorder.Visibility = Visibility.Visible;
                if (!_executionDetailsUserToggled)
                    ApplyExecutionDetails(ActualHeight >= 520);
            }
            else if (_operationHistory.Count == 0 || _lastOperationPhase == "preparing" || _lastOperationPhase == "waiting" || _lastOperationPhase == "processing")
            {
                ExecutionText.Text = Localization.Strings.T("S.Execution.RequestEnded", UiLanguage);
                ExecutionText.ToolTip = ExecutionText.Text;
            }
            if (!busy) ExecutionBorder.Visibility = Visibility.Collapsed;
            SkillBox.IsEnabled = !busy;
            ShareContextButton.IsEnabled = !busy;
            ReceiveContextButton.IsEnabled = !busy;
            ReviewButton.IsEnabled = !busy;
            if (!busy && ReviewBorder.Visibility == Visibility.Visible)
                RefreshReviewPanel(); // AI writes may have changed revisions
            // Collapsing the focused button would drop keyboard focus to
            // nowhere; hand it to the button replacing it.
            bool sendFocused = SendButton.IsKeyboardFocused;
            bool stopFocused = StopButton.IsKeyboardFocused;
            SendButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
            StopButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            if (busy && sendFocused) StopButton.Focus();
            else if (!busy && stopFocused) SendButton.Focus();
            if (busy)
            {
                foreach (var chip in QuickChipsPanel.Children.OfType<Button>())
                    chip.IsEnabled = false;
            }
            else RefreshQuickActions(); // after each response: fresh, re-enabled chips
            foreach (var item in ActionsMenu.Items.OfType<MenuItem>())
                if (new[]{"NewChatButton","ClearButton","RetryButton"}.Contains(item.Name)) item.IsEnabled = !busy;
            if (_pinned) QueueScrollToBottom();
        }

        public void ShowOperation(string operation, string phase)
        {
            if (!Dispatcher.CheckAccess())
            {
                if (!Dispatcher.HasShutdownStarted)
                {
                    // A shutdown race here must not fault the tool thread
                    // that reported progress.
                    try { Dispatcher.BeginInvoke(new Action(() => ShowOperation(operation, phase))); }
                    catch (InvalidOperationException) { }
                }
                return;
            }
            if (!_busy) return;
            _lastOperationPhase = phase;
            string labelKey;
            switch (phase)
            {
                case "preparing": labelKey = "S.Execution.Phase.Preparing"; break;
                case "waiting": labelKey = "S.Execution.Phase.Waiting"; break;
                case "processing": labelKey = "S.Execution.Phase.Processing"; break;
                case "inspect": labelKey = "S.Execution.Phase.Inspecting"; break;
                case "preview": labelKey = "S.Execution.Phase.Preview"; break;
                case "apply": labelKey = "S.Execution.Phase.Applying"; break;
                case "verify": labelKey = "S.Execution.Phase.Verifying"; break;
                case "visual": labelKey = "S.Visual.Checking"; break;
                case "verified": labelKey = "S.Execution.Phase.Verified"; break;
                case "incomplete": labelKey = "S.Execution.Phase.Incomplete"; break;
                case "complete": labelKey = "S.Execution.Phase.Complete"; break;
                case "cancelled": labelKey = "S.Execution.Phase.Cancelled"; break;
                default: labelKey = "S.Execution.Phase.Failed"; break;
            }
            string label = Localization.Strings.T(labelKey, UiLanguage);
            // Operation text is often an English tool/target name inside
            // a Persian status line (or the reverse): isolate it.
            string line = label + " · " + Localization.BidiText.ForUi(
                operation, Localization.Strings.IsPersian(UiLanguage));
            ExecutionText.Text = line;
            ExecutionText.ToolTip = line; // full text when the one-line status ellipsizes
            string lesson = TeachingLesson(phase, UiLanguage);
            bool teaching = OMNIX.Core.Settings.SettingsManager.Instance.Settings.ExecutionTeachingMode && !string.IsNullOrEmpty(lesson);
            ExecutionLesson.Text = teaching ? lesson : "";
            ExecutionLesson.Visibility = teaching ? Visibility.Visible : Visibility.Collapsed;
            ExecutionText.SetResourceReference(TextBlock.ForegroundProperty,
                phase == "failed" || phase == "incomplete" ? "B.Danger" : phase == "verified" ? "B.Success" : "B.Foreground");
            _operationHistory.Enqueue(Localization.BidiText.LocalizeDigits(
                DateTime.Now.ToString("HH:mm:ss"),
                Localization.Strings.IsPersian(UiLanguage)) + "  " + line);
            while (_operationHistory.Count > 80) _operationHistory.Dequeue();
            ExecutionHistory.Text = string.Join(Environment.NewLine, _operationHistory);
            ExecutionHistory.ScrollToEnd();
            ExecutionBorder.Visibility = Visibility.Visible;
        }

        internal static string TeachingLesson(string phase, string language)
        {
            string key;
            switch (phase)
            {
                case "inspect": key = "S.Execution.Lesson.Inspect"; break;
                case "preview": key = "S.Execution.Lesson.Preview"; break;
                case "apply": key = "S.Execution.Lesson.Apply"; break;
                case "verify": key = "S.Execution.Lesson.Verify"; break;
                case "incomplete": key = "S.Execution.Lesson.Incomplete"; break;
                case "verified": key = "S.Execution.Lesson.Verified"; break;
                case "complete": key = "S.Execution.Lesson.Complete"; break;
                default: return "";
            }
            return Localization.Strings.T(key, language);
        }

        public void SetContextText(string text)
        {
            string value = string.IsNullOrEmpty(text) ? "—" : text;
            ContextText.Text = Localization.BidiText.ForUi(
                value, Localization.Strings.IsPersian(UiLanguage));
            ContextText.ToolTip = ContextText.Text;
        }

        public void SetStatus(string message)
        {
            System.Windows.Automation.AutomationProperties.SetLiveSetting(
                StatusText, System.Windows.Automation.AutomationLiveSetting.Polite);
            StatusText.Text = message ?? "";
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "B.ForegroundDim");
            StatusBorder.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
            if (_pinned) QueueScrollToBottom();
        }

        public void ShowError(string message)
        {
            if (string.IsNullOrEmpty(message)) { SetStatus(""); return; }
            System.Windows.Automation.AutomationProperties.SetLiveSetting(
                StatusText, System.Windows.Automation.AutomationLiveSetting.Assertive);
            StatusText.Text = message;
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "B.Danger");
            StatusBorder.Visibility = Visibility.Visible;
            if (_pinned) QueueScrollToBottom();
        }

        private void OnStatusClose(object sender, RoutedEventArgs e)
        {
            SetStatus("");
        }

        // ------------------------------------------------------------- pending image

        public void SetPendingImage(ImageAttachment image)
        {
            // An attachment with no bytes is no attachment: keeping it
            // would send an invisible empty image the user cannot see
            // or remove.
            if (image != null && (image.PngBytes == null || image.PngBytes.Length == 0))
                image = null;
            _pendingImage = image;
            if (image != null)
            {
                try
                {
                    var bmp = new BitmapImage();
                    using (var ms = new System.IO.MemoryStream(image.PngBytes))
                    {
                        bmp.BeginInit();
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.StreamSource = ms;
                        bmp.EndInit();
                    }
                    bmp.Freeze();
                    PendingImage.Source = bmp;
                    PendingImage.Visibility = Visibility.Visible;
                    PendingImageBorder.Visibility = Visibility.Visible;
                }
                catch
                {
                    // Undecodable preview: keep the attachment AND its
                    // strip (label + remove button) so it is never sent
                    // invisibly; only the thumbnail is hidden.
                    PendingImage.Source = null;
                    PendingImage.Visibility = Visibility.Collapsed;
                    PendingImageBorder.Visibility = Visibility.Visible;
                }
            }
            else
            {
                PendingImageBorder.Visibility = Visibility.Collapsed;
            }
            if (_pinned) QueueScrollToBottom();
        }

        private void OnRemovePendingImage(object sender, RoutedEventArgs e)
        {
            SetPendingImage(null);
        }

        public void CancelPending()
        {
            if (_controller != null) _controller.StopStreaming();
        }

        // ------------------------------------------------------------- events

        private void OnSend(object sender, RoutedEventArgs e)
        {
            Send();
        }

        private void OnStop(object sender, RoutedEventArgs e)
        {
            if (_controller != null) _controller.StopStreaming();
        }

        private void OnNewChat(object sender, RoutedEventArgs e)
        {
            if (_controller != null) _controller.NewChat();
        }

        private void OnTranscript(object sender, RoutedEventArgs e)
        {
            bool toTranscript = !TranscriptVisible;
            ConversationBox.Visibility = toTranscript ? Visibility.Visible : Visibility.Collapsed;
            MessagesScroll.Visibility = toTranscript ? Visibility.Collapsed : Visibility.Visible;
            if (toTranscript)
            {
                RenderAllTranscriptParts(); // lazy catch-up for the hidden period
                ConversationBox.Focus();
            }
            else if (ConversationBox.IsKeyboardFocusWithin)
            {
                // Collapsing the focused transcript must not drop focus.
                MessagesScroll.Focus();
            }
            if (_pinned) QueueScrollToBottom();
            UpdateJumpButton();
        }

        private void OnImportText(object sender, RoutedEventArgs e)
        {
            var picker = new Microsoft.Win32.OpenFileDialog { Title = Localization.Strings.T("S.Chat.ImportTxt", UiLanguage), Filter = Localization.Strings.T("S.Chat.TextFiles", UiLanguage) + " (*.txt)|*.txt", Multiselect = false };
            if (picker.ShowDialog() != true) return;
            try
            {
                if (new System.IO.FileInfo(picker.FileName).Length > 262144)
                { ShowError(Localization.Strings.T("S.Chat.ImportTooLarge")); return; }
                string content = System.IO.File.ReadAllText(picker.FileName, new System.Text.UTF8Encoding(false, true));
                if (InputBox.Text.Length + content.Length > 65536)
                { ShowError(Localization.Strings.T("S.Chat.ImportTooLong")); return; }
                // Separator so imported text cannot fuse with the draft's
                // last word; caret lands after the import.
                if (InputBox.Text.Length > 0
                    && !InputBox.Text.EndsWith("\n", StringComparison.Ordinal))
                    InputBox.AppendText(Environment.NewLine);
                InputBox.AppendText(content);
                InputBox.CaretIndex = InputBox.Text.Length;
                InputBox.Focus();
            }
            catch { ShowError(Localization.Strings.T("S.Chat.ImportUnreadable")); }
        }

        private void OnCopy(object sender, RoutedEventArgs e)
        {
            if (_controller != null) _controller.CopyConversation();
        }

        private void OnRetry(object sender, RoutedEventArgs e)
        {
            if (_controller != null) _controller.RetryLast();
        }

        private void OnClear(object sender, RoutedEventArgs e)
        {
            if (_controller == null || _busy) return;
            // Clear deletes the stored history for this document; a
            // single menu click next to Retry must not do that silently.
            if (!Dialogs.OmnixDialogs.ConfirmDestructive(
                    "S.Chat.Clear", "S.Chat.Clear")) return;
            _controller.ClearChat();
        }

        private void OnAttachFromDocument(object sender, RoutedEventArgs e)
        {
            if (_controller != null) _controller.AttachImageFromDocument();
        }

        private void OnUploadImage(object sender, RoutedEventArgs e)
        {
            if (_controller != null) _controller.AttachImageFromDisk();
        }

        private void OnInputKeyDown(object sender, KeyEventArgs e)
        {
            // IME composition Enter (confirming a candidate) and
            // Alt+Enter are not "send"; only plain/Ctrl Enter is.
            if (e.Key == Key.Enter
                && (Keyboard.Modifiers & ModifierKeys.Shift) == 0
                && (Keyboard.Modifiers & ModifierKeys.Alt) == 0
                && e.ImeProcessedKey == Key.None)
            {
                e.Handled = true;
                Send();
            }
        }

        private void OnInputTextChanged(object sender, TextChangedEventArgs e)
        {
            // Draft direction follows its first strong character, so typing English
            // in a Persian UI (or Persian in an English UI) aligns naturally.
            // Strong letters only: Persian digits/punctuation alone must
            // not flip the draft; no strong letter = inherit UI language.
            bool? rtl = Localization.TextDirection.FirstStrongIsRtl(InputBox.Text);
            if (rtl.HasValue)
                InputBox.FlowDirection = rtl.Value
                    ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            else
                InputBox.ClearValue(FlowDirectionProperty);
        }

        private void Send()
        {
            if (_controller == null || _busy) return;
            string text = InputBox.Text;
            if (string.IsNullOrWhiteSpace(text) && _pendingImage == null) return;
            if (text.Length > 64 * 1024)
            {
                ShowError(Localization.Strings.T("S.Chat.MessageTooLong"));
                return;
            }
            var image = _pendingImage;
            // Only clear the draft once the send is actually accepted; a
            // queued/running request must not silently eat the message.
            if (!_controller.SendMessage(text, image)) return;
            InputBox.Clear();
            SetPendingImage(null);
        }
    }
}
