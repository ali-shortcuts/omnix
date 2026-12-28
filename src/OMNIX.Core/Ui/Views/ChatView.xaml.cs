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
using OMNIX.Core.Logging;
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
        public bool IsBusy { get { return _busy; } }
        /// <summary>Workspace gates Settings provider/model/Test
        /// while busy and surfaces the Chat tab for confirmations
        /// (a confirmation on a hidden page hung the request).</summary>
        public event Action<bool> BusyChanged;
        public event Action ConfirmationRequested;
        private string _lastOperationPhase;
        private bool _activityUserCollapsed;
        private string _lastActivityDisplayKey = "";
        private bool _stopRequested;
        private System.Diagnostics.Stopwatch _stopWatch;
        private int _headerViolationGen = -1;
        private int _chronologyViolationGen = -1;
        private readonly List<long> _activityElapsedMs = new List<long>();
        private readonly Queue<string> _operationHistory = new Queue<string>();
        private int _activityTrimmedTotal;
        private string _lastHistoryContent = "";
        // Elapsed-watch reading when the latest activity line started:
        // next line's step duration + live current-step clock.
        private TimeSpan _lastStepStartElapsed = TimeSpan.Zero;
        private bool _hasStepStart;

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
            public Block ImageBlock;
            public string Text = "";         // latest raw text
            public string RenderedText;      // what the section currently shows (null = never)
            public Paragraph StreamingParagraph;
            public bool Dirty = true;        // transcript section needs (re)render
        }

        private bool _pinned = true;         // user is at/near the bottom: follow content
        private int _unseenCount;            // messages arrived while scrolled up
        private bool _scrollQueued;          // a deferred scroll-to-bottom is pending
        private DispatcherTimer _jumpTimer;  // smooth jump-to-bottom animation
        // Composer status row state: elapsed clock + resolved provider/model
        // (metadata only, never credentials/prompts/document content).
        private DispatcherTimer _elapsedTimer;
        private DispatcherTimer _statusTimer;
        private System.Diagnostics.Stopwatch _elapsedWatch;
        private string _executionOperation = "";
        private string _executionProviderLabel = "";
        // Bumped on every busy transition: progress/provider updates
        // queued on the dispatcher by a finished request must never
        // resurrect its waiting row inside the next request.
        private int _executionGeneration;
        private int _speedDelayMs = ExecutionSpeed.NormalMs;
        private System.Threading.Tasks.TaskCompletionSource<bool> _inlineConfirmTcs;
        // Drag-selection auto-scroll: dragging above/below the visible
        // chat keeps scrolling and extending selection, across bubbles.
        private DispatcherTimer _selectionScrollTimer;
        private bool _selectionDragging;
        private bool _selectionInTranscript;
        private RichTextBox _selectionAnchorBox;
        private TextPointer _selectionAnchor;
        private Point _selectionPoint;
        private int _selectionStartBubble = -1;
        private int _selectionCurrentBubble = -1;
        private bool _selectionRangeMode;
        // Last painted range: auto-scroll ticks only repaint bubbles
        // whose selected state actually changed.
        private int _paintedRangeFrom = -1;
        private int _paintedRangeTo = -1;
        private Tools.WritePreview _inlineConfirmPreview;

        public ChatView()
        {
            InitializeComponent();
            OfficeUi.AttachScrollChaining(ExecutionHistory);
            OfficeUi.AttachScrollChaining(InlineConfirmDetails);
            Loaded += (sender,args)=>{
                // Loaded can re-fire on reparenting; never stack duplicates.
                Theming.ThemeManager.Instance.ThemeChanged-=RefreshConversationTheme;
                Theming.ThemeManager.Instance.ThemeChanged+=RefreshConversationTheme;
                // Unloaded killed the transient-status timer: a
                // float/dock within 4s of "Settings saved" left the
                // overlay stuck over the input. Restart dismissal
                // for a visible transient (non-error) status.
                if (StatusBorder.Visibility == Visibility.Visible &&
                    _statusTimer == null && !_statusIsError)
                    SetStatus(StatusText.Text);
                // Float/dock mid-request: Unloaded stopped the
                // elapsed timer; restart it on the SAME watch so
                // the total clock never jumps back to zero.
                if (_busy) StartElapsedTimer();
            };
            Unloaded += (sender,args)=>{
                Theming.ThemeManager.Instance.ThemeChanged-=RefreshConversationTheme;
                if (_jumpTimer != null) { _jumpTimer.Stop(); _jumpTimer = null; }
                if (_statusTimer != null) { _statusTimer.Stop(); _statusTimer = null; }
                if (_selectionScrollTimer != null) _selectionScrollTimer.Stop();
                StopKernelAnimation();
                if (_toolsSearchTimer != null)
                { _toolsSearchTimer.Stop(); _toolsSearchTimer = null; }
                _selectionDragging = false;
                // Keep the watch: clearing it on float/dock
                // reset the activity clock to ~0:00 mid-request
                // and sent activity totalMs backwards.
                StopElapsedTimer(clearWatch: false);
                CompleteInlineConfirm(false);
            };
            // RichTextBox has no ScrollChanged of its own; its inner ScrollViewer's
            // routed event bubbles up to here.
            ConversationBox.AddHandler(ScrollViewer.ScrollChangedEvent,
                new ScrollChangedEventHandler(OnTranscriptScrollChanged));
            MessagesPanel.PreviewMouseLeftButtonDown += OnSelectionMouseDown;
            MessagesPanel.PreviewMouseMove += OnSelectionMouseMove;
            MessagesPanel.PreviewMouseLeftButtonUp += OnSelectionMouseUp;
            // Header/time/image drags capture the mouse on
            // MessagesScroll; with capture there, Move/Up route
            // to the ScrollViewer only and never reach
            // MessagesPanel (a descendant), so the selection
            // never extended or released. Listen on the capture
            // owner too (Move dedupes the double tunnel fire).
            MessagesScroll.PreviewMouseMove += OnSelectionMouseMove;
            MessagesScroll.PreviewMouseLeftButtonUp += OnSelectionMouseUp;
            ConversationBox.SelectionChanged += (s, a) =>
            {
                if (_transcriptThemeRenderDeferred &&
                    ConversationBox.Selection.IsEmpty &&
                    TranscriptVisible)
                {
                    _transcriptThemeRenderDeferred = false;
                    RenderAllTranscriptParts();
                }
            };
            ConversationBox.PreviewMouseLeftButtonDown += OnSelectionMouseDown;
            ConversationBox.PreviewMouseMove += OnSelectionMouseMove;
            ConversationBox.PreviewMouseLeftButtonUp += OnSelectionMouseUp;
            MessagesScroll.LostMouseCapture += (s, a) =>
            {
                // Capture stolen mid-drag (dialog, Alt+Tab):
                // end the drag instead of leaving the auto-scroll
                // timer running on a stale point.
                if (!_selectionDragging) return;
                _selectionDragging = false;
                if (_selectionScrollTimer != null)
                    _selectionScrollTimer.Stop();
            };
            // Range-copy key handling lives on the message area only:
            // a view-level PreviewKeyDown hijacked Ctrl+C in the
            // composer with a stale bubble-range selection.
            MessagesScroll.PreviewKeyDown += OnSelectionKeyDown;
            PreviewKeyDown += OnCtrlCStop;
            // Composer cap (CEO decision ui0507): MaxLength=65536 in
            // XAML, exactly the send/import/provider current-turn
            // cap -- characters past it are unusable (Send rejects
            // them), so an unbounded box only bought a multi-MB
            // paste that crawls wrap/undo/selection before the
            // user learns it cannot send. WPF truncates an
            // over-cap paste silently, so warn visibly instead of
            // letting an incomplete prompt look whole.
            System.Windows.DataObject.AddPastingHandler(InputBox,
                OnInputPasting);
            InputBox.GotKeyboardFocus += (sender, args) => ClearRangeSelection();
            UpdateEmptyHero(); // Preview badge only on a truly empty chat
            ApplyA11yLabels(); // names/tooltips/help + earlier/jump pills
            ApplyExecutionDetails(false); // Steps collapsed by default, inside composer
        }

        public void Initialize(WorkspaceController controller)
        {
            _controller = controller;
            SyncModeSelector();
            RefreshSkillPicker();
            RefreshQuickActions();
        }


        private static T FindAncestor<T>(DependencyObject source) where T : DependencyObject
        {
            DependencyObject current = source;
            while (current != null)
            {
                T hit = current as T;
                if (hit != null) return hit;
                // OriginalSource inside a RichTextBox is often a
                // Paragraph/Run (FrameworkContentElement, not a Visual):
                // VisualTreeHelper.GetParent throws InvalidOperation-
                // Exception there (Ali bug file ui-dispatcher x3).
                // Walk content elements logically, visuals visually.
                var content = current as FrameworkContentElement;
                if (content != null)
                {
                    current = content.Parent;
                    continue;
                }
                if (!(current is System.Windows.Media.Visual) &&
                    !(current is System.Windows.Media.Media3D.Visual3D))
                    return null;
                current = VisualTreeHelper.GetParent(current);
            }
            return null;
        }

        private void ClearRangeSelection()
        {
            foreach (var bubble in _bubbles) bubble.SetRangeSelected(false);
            _paintedRangeFrom = -1;
            _paintedRangeTo = -1;
            _selectionRangeMode = false;
            _selectionStartBubble = -1;
            _selectionCurrentBubble = -1;
        }

        private void OnSelectionMouseDown(object sender, MouseButtonEventArgs e)
        {
            // Scrollbar thumb/track presses are scrolling, not text
            // selection: they cleared the range selection and then
            // extended a selection while the thumb dragged.
            if (FindAncestor<System.Windows.Controls.Primitives.ScrollBar>(
                    e.OriginalSource as DependencyObject) != null)
                return;
            ClearRangeSelection();
            _selectionInTranscript = ConversationBox.Visibility == Visibility.Visible;
            _selectionAnchorBox = _selectionInTranscript
                ? ConversationBox
                : FindAncestor<RichTextBox>(e.OriginalSource as DependencyObject);
            if (_selectionAnchorBox == null)
            {
                // Drag starting on bubble header/time/image area:
                // anchor on the bubble itself for range selection
                // instead of returning with no start recorded.
                var headerBubble = FindAncestor<ChatBubble>(
                    e.OriginalSource as DependencyObject);
                if (headerBubble == null || _selectionInTranscript) return;
                _selectionStartBubble = _bubbles.IndexOf(headerBubble);
                _selectionCurrentBubble = _selectionStartBubble;
                _selectionDragging = true;
                _selectionPoint = e.GetPosition(MessagesScroll);
                MessagesScroll.CaptureMouse();
                if (_selectionScrollTimer == null)
                {
                    _selectionScrollTimer = new DispatcherTimer
                    { Interval = TimeSpan.FromMilliseconds(30) };
                    _selectionScrollTimer.Tick += (s, a) => SelectionAutoScrollTick();
                }
                _selectionScrollTimer.Start();
                return;
            }
            _selectionDragging = true;
            // Capture so a fast drag out of the pane still records
            // edge points (auto-scroll) and the release.
            MessagesScroll.CaptureMouse();
            _selectionPoint = e.GetPosition(_selectionInTranscript
                ? (IInputElement)ConversationBox : MessagesScroll);
            try
            {
                _selectionAnchor = _selectionAnchorBox.GetPositionFromPoint(
                    e.GetPosition(_selectionAnchorBox), true);
            }
            catch { _selectionAnchor = null; }
            if (!_selectionInTranscript)
            {
                var bubble = FindAncestor<ChatBubble>(
                    e.OriginalSource as DependencyObject);
                _selectionStartBubble = bubble == null ? -1 : _bubbles.IndexOf(bubble);
                _selectionCurrentBubble = _selectionStartBubble;
            }
            if (_selectionScrollTimer == null)
            {
                _selectionScrollTimer = new DispatcherTimer
                { Interval = TimeSpan.FromMilliseconds(30) };
                _selectionScrollTimer.Tick += (s, a) => SelectionAutoScrollTick();
            }
            _selectionScrollTimer.Start();
        }

        private void OnSelectionMouseMove(object sender, MouseEventArgs e)
        {
            // Uncaptured, the tunnel reaches MessagesScroll before
            // the panel/transcript handler: let that one handle it
            // (no double update). Captured, only MessagesScroll
            // receives the input at all.
            if (sender == MessagesScroll &&
                !MessagesScroll.IsMouseCaptured)
                return;
            if (!_selectionDragging || e.LeftButton != MouseButtonState.Pressed)
                return;
            var point = e.GetPosition(_selectionInTranscript
                ? (IInputElement)ConversationBox : MessagesScroll);
            // The tunnel fires on MessagesScroll then
            // MessagesPanel for one physical move.
            if (point == _selectionPoint) return;
            _selectionPoint = point;
            UpdateSelectionAtPoint();
        }

        private void OnSelectionMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (sender == MessagesScroll &&
                !MessagesScroll.IsMouseCaptured)
                return;
            if (!_selectionDragging) return;
            _selectionDragging = false;
            if (MessagesScroll.IsMouseCaptured)
                MessagesScroll.ReleaseMouseCapture();
            if (_selectionScrollTimer != null) _selectionScrollTimer.Stop();
            if (_selectionRangeMode)
            {
                e.Handled = true; // keep range; Ctrl+C copies it, no single-message copy
                MessagesScroll.Focus();
            }
        }

        // Ctrl+C while busy: copy wins whenever a selection exists
        // in the transcript, a message bubble / drag range, the
        // activity box, the composer or the inline-confirm details;
        // it stops the request only when nothing is selected.
        // Exactly Ctrl (Ctrl+Shift+C / Ctrl+Alt+C are not copy and
        // must not stop either). The copy is performed here, not
        // left to the focused control: focus may sit on Stop/a tab
        // while the selection lives in another surface, where the
        // default copy command would copy nothing.
        // WorkspaceView forwards PreviewKeyDown from the whole
        // pane through this entry: the top row and Settings/About
        // pages are siblings of ChatView, so focus there never
        // reached OnCtrlCStop and Ctrl+C stop was dead with no
        // Stop button as fallback. The tunneling event reaches
        // WorkspaceView first; Handled is set whenever this acts,
        // so ChatView's own registration never double-fires.
        internal void HandlePaneCtrlC(object sender, KeyEventArgs e)
        {
            OnCtrlCStop(sender, e);
        }

        private void OnCtrlCStop(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.C ||
                Keyboard.Modifiers != ModifierKeys.Control) return;
            if (!_busy)
            {
                TryIdleRangeCopy(e);
                return;
            }
            // Masked API-key field (Settings sibling page): busy
            // Ctrl+C there stopped the request, because the
            // PasswordBox selection is invisible to SelectedCopyText
            // and empty fell through to RequestStop. Never stop,
            // never copy the secret (idle path already guarded it).
            var focusedElement =
                Keyboard.FocusedElement as DependencyObject;
            if (FindAncestor<PasswordBox>(focusedElement) != null)
            {
                e.Handled = true;
                return;
            }
            // Copy wins when text is actually selected anywhere:
            // bubble range, composer draft, transcript, activity
            // lines or inline-confirm details (Ali rule). The copy
            // is performed HERE: focus may sit on the activity
            // toggle/a tab while the selection lives elsewhere, so
            // returning early left Ctrl+C doing neither copy nor
            // Stop. Only an empty selection falls through to Stop.
            string selected = SelectedCopyText();
            if (!string.IsNullOrEmpty(selected))
            {
                try { Clipboard.SetText(selected); }
                catch (Exception ex)
                {
                    // Copy intent: never fall through to Stop — but
                    // never silent either: stale clipboard + no
                    // particle left the user believing it copied.
                    Logger.Error("ui", "Ctrl+C copy failed", ex);
                    RuntimeDiagnosticJournal.Ui("copy_selection_outcome",
                        "outcome=failed;type=" + ex.GetType().Name);
                    ShowError(Localization.Strings.T(
                        "S.Chat.CopyFailed", UiLanguage));
                }
                e.Handled = true;
                return;
            }
            e.Handled = true;
            RequestStop();
        }

        private string SelectedCopyText()
        {
            // The focused surface first: it is the user's current
            // context when several surfaces hold a stale selection.
            var focused = Keyboard.FocusedElement as DependencyObject;
            // Focus can remain on a programmatically collapsed
            // surface: its invisible selection must not win copy
            // over Stop (same rule as the surfaces below).
            var focusedText = FindAncestor<TextBox>(focused);
            if (focusedText != null && focusedText.IsVisible &&
                focusedText.SelectionLength > 0)
                return focusedText.SelectedText;
            var focusedRich = FindAncestor<RichTextBox>(focused);
            if (focusedRich != null && focusedRich.IsVisible &&
                !focusedRich.Selection.IsEmpty)
                return focusedRich.Selection.Text;
            // Only VISIBLE surfaces may win copy over Stop: WPF
            // selections persist invisibly when a surface collapses
            // (activity box, inline confirm, transcript toggle), so
            // a stale hidden selection made Ctrl+C copy invisible
            // text forever and never stop the request.
            if (_selectionRangeMode && MessagesScroll.IsVisible)
            {
                int from = Math.Min(_selectionStartBubble,
                    _selectionCurrentBubble);
                int to = Math.Max(_selectionStartBubble,
                    _selectionCurrentBubble);
                if (from >= 0 && to >= from && to < _bubbles.Count)
                    return string.Join(
                        Environment.NewLine + Environment.NewLine,
                        _bubbles.Skip(from).Take(to - from + 1)
                            .Select(b => b.RawText));
            }
            if (ConversationBox.IsVisible &&
                !ConversationBox.Selection.IsEmpty)
                return ConversationBox.Selection.Text;
            if (ExecutionHistory.IsVisible &&
                ExecutionHistory.SelectionLength > 0)
                return ExecutionHistory.SelectedText;
            if (InlineConfirmDetails.IsVisible &&
                InlineConfirmDetails.SelectionLength > 0)
                return InlineConfirmDetails.SelectedText;
            if (InputBox.IsVisible && InputBox.SelectionLength > 0)
                return InputBox.SelectedText;
            foreach (var bubble in _bubbles)
                if (bubble.IsVisible && bubble.BodyForSelection != null &&
                    !bubble.BodyForSelection.Selection.IsEmpty)
                    return bubble.BodyForSelection.Selection.Text;
            return null;
        }

        // Idle Ctrl+C range copy, pane-wide: range copy used to
        // live only on MessagesScroll, so after clicking the top
        // row / model selector (focus leaves the message area,
        // range stays lit) idle Ctrl+C copied nothing. Never
        // hijack a focused text field or menu: their own copy
        // wins, exactly as the composer rule always required.
        private void TryIdleRangeCopy(KeyEventArgs e)
        {
            if (!_selectionRangeMode || !MessagesScroll.IsVisible)
                return;
            var focused = Keyboard.FocusedElement as DependencyObject;
            if (FindAncestor<TextBox>(focused) != null ||
                FindAncestor<RichTextBox>(focused) != null ||
                FindAncestor<PasswordBox>(focused) != null ||
                FindAncestor<MenuItem>(focused) != null)
                return;
            CopySelectionRange(e);
        }

        private void OnSelectionKeyDown(object sender, KeyEventArgs e)
        {
            if (!_selectionRangeMode || e.Key != Key.C ||
                Keyboard.Modifiers != ModifierKeys.Control ||
                InputBox.IsKeyboardFocusWithin) return;
            CopySelectionRange(e);
        }

        private void CopySelectionRange(KeyEventArgs e)
        {
            int from = Math.Min(_selectionStartBubble, _selectionCurrentBubble);
            int to = Math.Max(_selectionStartBubble, _selectionCurrentBubble);
            if (from < 0 || to < from || to >= _bubbles.Count) return;
            try
            {
                Clipboard.SetText(string.Join(Environment.NewLine + Environment.NewLine,
                    _bubbles.Skip(from).Take(to - from + 1).Select(b => b.RawText)));
                e.Handled = true;
            }
            catch (Exception ex)
            {
                Logger.Error("ui", "Range copy failed", ex);
                RuntimeDiagnosticJournal.Ui("copy_range_outcome",
                    "outcome=failed;type=" + ex.GetType().Name);
                ShowError(Localization.Strings.T(
                    "S.Chat.CopyFailed", UiLanguage));
                e.Handled = true;
            }
        }

        private void SelectionAutoScrollTick()
        {
            if (!_selectionDragging || Mouse.LeftButton != MouseButtonState.Pressed)
            {
                // Released outside the pane: no MouseUp ever arrives,
                // so clear the drag here or the next unrelated drag
                // re-entering the pane extends a stale selection.
                _selectionDragging = false;
                if (_selectionScrollTimer != null) _selectionScrollTimer.Stop();
                if (MessagesScroll.IsMouseCaptured)
                    MessagesScroll.ReleaseMouseCapture();
                return;
            }
            const double edge = 30;
            double height = _selectionInTranscript
                ? ConversationBox.ActualHeight : MessagesScroll.ActualHeight;
            double delta = 0;
            if (_selectionPoint.Y < edge)
                delta = -Math.Min(28, 4 + (edge - _selectionPoint.Y) * 0.45);
            else if (_selectionPoint.Y > height - edge)
                delta = Math.Min(28, 4 + (_selectionPoint.Y - (height - edge)) * 0.45);
            if (delta == 0) return;
            if (_selectionInTranscript)
                ConversationBox.ScrollToVerticalOffset(
                    Math.Max(0, ConversationBox.VerticalOffset + delta));
            else
                MessagesScroll.ScrollToVerticalOffset(Math.Max(0,
                    Math.Min(MessagesScroll.ScrollableHeight,
                        MessagesScroll.VerticalOffset + delta)));
            UpdateSelectionAtPoint();
        }

        private void UpdateSelectionAtPoint()
        {
            // Extend the anchor text selection to the pointer, even
            // while auto-scrolling with the pointer held at an edge.
            if (_selectionAnchorBox != null && _selectionAnchor != null)
            {
                try
                {
                    Point inBox = _selectionInTranscript
                        ? _selectionPoint
                        : MessagesScroll.TranslatePoint(_selectionPoint, _selectionAnchorBox);
                    TextPointer current = _selectionAnchorBox.GetPositionFromPoint(inBox, true);
                    if (current != null)
                        _selectionAnchorBox.Selection.Select(_selectionAnchor, current);
                }
                catch { }
            }
            if (_selectionInTranscript || _selectionStartBubble < 0) return;
            Point inPanel;
            try { inPanel = MessagesScroll.TranslatePoint(_selectionPoint, MessagesPanel); }
            catch { return; } // panel detached mid-drag: no selection update
            int nearest = _selectionStartBubble;
            double bestDistance = double.MaxValue;
            for (int i = 0; i < _bubbles.Count; i++)
            {
                try
                {
                    Point top = _bubbles[i].TranslatePoint(new Point(0, 0), MessagesPanel);
                    double bottom = top.Y + _bubbles[i].ActualHeight;
                    if (inPanel.Y >= top.Y && inPanel.Y <= bottom) { nearest = i; break; }
                    double distance = inPanel.Y < top.Y ? top.Y - inPanel.Y : inPanel.Y - bottom;
                    if (distance < bestDistance) { bestDistance = distance; nearest = i; }
                    // Bubbles stack top-to-bottom: once one starts
                    // below the pointer, every later bubble is
                    // farther. Scanning all bubbles (TranslatePoint
                    // each) on every auto-scroll tick froze long
                    // chats during drag-selection.
                    if (top.Y > inPanel.Y) break;
                }
                catch { }
            }
            _selectionCurrentBubble = nearest;
            _selectionRangeMode = nearest != _selectionStartBubble;
            int from = _selectionRangeMode
                ? Math.Min(_selectionStartBubble, nearest) : -1;
            int to = _selectionRangeMode
                ? Math.Max(_selectionStartBubble, nearest) : -1;
            if (from != _paintedRangeFrom || to != _paintedRangeTo)
            {
                int lo = Math.Min(
                    _paintedRangeFrom < 0 ? from : _paintedRangeFrom,
                    from < 0 ? _paintedRangeFrom : from);
                int hi = Math.Max(_paintedRangeTo, to);
                for (int i = Math.Max(0, lo);
                     i <= hi && i < _bubbles.Count; i++)
                    _bubbles[i].SetRangeSelected(
                        from >= 0 && i >= from && i <= to);
                _paintedRangeFrom = from;
                _paintedRangeTo = to;
            }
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
                    ? ""
                    : Localization.Strings.T("S.Chat.Assistant", lang) + " · ")
                + Localization.BidiText.LocalizeDigits(
                    timestampUtc.ToLocalTime().ToString("HH:mm",
                        System.Globalization.CultureInfo.InvariantCulture),
                    Localization.Strings.IsPersian(lang));
        }

        /// <summary>fa/en switch: re-label code-set text (bubble headers/copy
        /// tooltips, transcript headers, earlier/jump pills). XAML
        /// DynamicResource text and the pane FlowDirection are swapped by
        /// WorkspaceController.ApplyLanguage.</summary>
        public void RefreshLanguage()
        {
            // Mode segment labels are DynamicResource (swap with the
            // dictionary); re-assert the checked segment from settings
            // so a language switch can never reset Ask/Plan/Edit.
            SyncModeSelector();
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
            // Transient status line is code-set text with no key to
            // re-render: clear it rather than leave the old language.
            SetStatus("");
            ApplyExecutionDetails(ExecutionDetails.Visibility == Visibility.Visible);
            if (_busy) RenderExecutionStatus();
            if (_inlineConfirmPreview != null) RenderInlineConfirm(_inlineConfirmPreview, preserveExpanded: true);
            ApplyA11yLabels(); // code-set names/tooltips/help + pill labels
            if (ReviewBorder.Visibility == Visibility.Visible)
                RefreshReviewPanel(); // rows are code-set fa/en text
            if (ToolsBorder.Visibility == Visibility.Visible)
            {
                // Cards/count are code-set too: without this the open
                // panel stayed in the previous language (mixed fa/en).
                bool focusInside = ToolsBorder.IsKeyboardFocusWithin &&
                    !ToolsSearch.IsKeyboardFocused;
                RenderTools();
                if (focusInside) ToolsSearch.Focus();
            }
        }

        /// <summary>Screen-reader names, tooltips and help text that XAML
        /// leaves missing, glyph-only (✕ close buttons, ↓/↑ pills) or
        /// mislabelled (review close announced as "Tracked changes",
        /// skill picker as "Skill:"). Code-set values do not follow the
        /// DynamicResource dictionary swap, so this runs in the
        /// constructor and again on every fa/en switch (RefreshLanguage).
        /// Integration note (UI lane): when the chips move under a top
        /// Templates tab/menu, that popup sits outside the visual tree
        /// like the actions ContextMenu — pin its FlowDirection and
        /// Language explicitly (see WorkspaceView.OpenWorkspaceMenu) and
        /// reuse QuickActions.For labels/prompts with the
        /// OMNIX.QuickChip.* AutomationIds, moving
        /// S.Tab.Templates/S.Templates.Tip onto the tab button.</summary>
        private void ApplyA11yLabels()
        {
            string lang = UiLanguage;
            string sendHint = Localization.Strings.T("S.Chat.SendHint", lang);
            System.Windows.Automation.AutomationProperties.SetName(
                SendButton, Localization.Strings.T("S.Chat.Send", lang));
            SendButton.ToolTip = sendHint;
            System.Windows.Automation.AutomationProperties.SetHelpText(
                SendButton, sendHint);
            ExecutionToggle.ToolTip = Localization.Strings.T(
                "S.Chat.Steps", lang);
            string closeReview = Localization.Strings.T(
                "S.A11y.CloseReview", lang);
            System.Windows.Automation.AutomationProperties.SetName(
                ReviewCloseButton, closeReview);
            ReviewCloseButton.ToolTip = closeReview;
            StatusClose.ToolTip = Localization.Strings.T(
                "S.A11y.DismissStatus", lang);
            RemovePendingImage.ToolTip = Localization.Strings.T(
                "S.A11y.RemoveImage", lang);
            // Pill names are glyph-free and carry their counts; the
            // Update* methods own that text, so refresh through them.
            UpdateEarlierButton();
            UpdateJumpButton();
        }

        private void RebuildQuickActions(bool force)
        {
            bool persian = Localization.Strings.IsPersian(UiLanguage);
            string signature = (_quickHost ?? "") + "|" + _quickHasSelection + "|" + persian;
            if (!force && signature == _quickSignature) return;
            _quickSignature = signature;
            // Ready actions live under the top Templates tab now, not as
            // chips above the composer. Same provider, same prompts, same
            // send path; only the surface changed (menu items, not pills).
            var menu = TemplatesMenu;
            menu.Items.Clear();
            var actions = Agent.QuickActions.For(
                Agent.QuickActions.ParseHost(_quickHost), _quickHasSelection, persian);
            foreach (var action in actions)
            {
                var captured = action;
                var item = new MenuItem
                {
                    Header = captured.Label,
                    ToolTip = captured.Prompt,
                    IsEnabled = !_busy
                };
                System.Windows.Automation.AutomationProperties.SetAutomationId(
                    item, "OMNIX.QuickChip." + captured.Id);
                System.Windows.Automation.AutomationProperties.SetName(item, captured.Label);
                System.Windows.Automation.AutomationProperties.SetHelpText(item, captured.Prompt);
                item.Click += (sender, args) =>
                {
                    RuntimeDiagnosticJournal.Ui("template_selected",
                        "templateId=" + captured.Id);
                    // Same send path as typing the prompt; the current draft and
                    // any pending image are left untouched for a manual send.
                    if (_controller == null || _busy) return;
                    _controller.SendMessage(captured.Prompt, null);
                };
                menu.Items.Add(item);
            }
            menu.Items.Add(new Separator());
            foreach (var section in new[] { "monitor", "learning" })
            {
                string capturedSection = section;
                var item = new MenuItem { Header = Localization.Strings.T(
                    section == "monitor" ? "S.BugMonitor.Title" : "S.Learning.Title", UiLanguage),
                    // Rebuilt while busy (selection/language change)
                    // these resurrected enabled although SetBusy
                    // disables every Templates item.
                    IsEnabled = !_busy
                };
                System.Windows.Automation.AutomationProperties.SetAutomationId(
                    item, "OMNIX.Template." + section);
                item.Click += (sender, args) =>
                {
                    RuntimeDiagnosticJournal.Ui("template_section",
                        "section=" + capturedSection);
                    if (_controller != null) _controller.ShowAboutSection(capturedSection);
                };
                menu.Items.Add(item);
            }
        }

        private static string UiLanguage
        {
            get
            {
                try { return OMNIX.Core.Settings.SettingsManager.Instance.Settings.UiLanguage; }
                catch { return "en"; }
            }
        }

        // Build pace (Slow/Normal/Fast/Instant) lives in Settings and
        // the model settings tool only — no speed selector in the
        // composer (Ali: it raised the chat box and took space; the
        // model chooses pace in the background).
        /// <summary>Mode changed in another pane or Office host:
        /// re-read the persisted value into the mode selector.</summary>
        public void RefreshModeSpeedBoxes()
        {
            SyncModeSelector();
        }

        private void SyncModeSelector()
        {
            try
            {
                var mode = OMNIX.Core.Settings.SettingsManager.Instance.Settings.AgentMode;
                string key = mode == OMNIX.Core.Tools.AgentMode.Ask ? "S.Mode.Ask" :
                    mode == OMNIX.Core.Tools.AgentMode.Edit ? "S.Mode.Edit" : "S.Mode.Plan";
                ModeMenuButton.Content = Localization.Strings.T(key, UiLanguage) + " ▾";
                // SR must hear the current mode, not only the
                // control purpose (ui2207).
                System.Windows.Automation.AutomationProperties.SetName(
                    ModeMenuButton,
                    Localization.Strings.T("S.A11y.Mode", UiLanguage) +
                    ": " + Localization.Strings.T(key, UiLanguage));
                SyncModelButton();
            }
            catch (Exception ex)
            { Logger.Error("ui", "Mode selector sync failed", ex); }
        }

        private void SyncModelButton()
        {
            try
            {
                var settings = OMNIX.Core.Settings.SettingsManager.Instance.Settings;
                string current = null;
                if (settings.Models != null && settings.SelectedProviderId != null)
                    settings.Models.TryGetValue(settings.SelectedProviderId, out current);
                // The selected model stays visible (Ali), ellipsized
                // to the button width; full name in the tooltip.
                string displayCurrent =
                    Localization.BidiText.SafeDisplayName(current);
                ModelMenuButton.Content = new TextBlock
                {
                    Text = (string.IsNullOrWhiteSpace(current)
                        ? Localization.Strings.T("S.Settings.Models", UiLanguage)
                        : displayCurrent) + " ▾",
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    FlowDirection = FlowDirection.LeftToRight
                };
                ModelMenuButton.ToolTip = string.IsNullOrWhiteSpace(current)
                    ? Localization.Strings.T("S.Settings.Models", UiLanguage) : displayCurrent;
                System.Windows.Automation.AutomationProperties.SetName(ModelMenuButton,
                    Localization.Strings.T("S.Settings.Models", UiLanguage) +
                    (string.IsNullOrWhiteSpace(current)
                        ? "" : ": " + displayCurrent));
            }
            catch (Exception ex)
            {
                // Stale model name with no particle hid a real sync
                // failure (selected model must stay visible, Ali).
                Logger.Error("ui", "SyncModelButton failed", ex);
                RuntimeDiagnosticJournal.Ui("sync_model_button_outcome",
                    "outcome=failed;type=" + ex.GetType().Name);
            }
        }

        private void OpenMenu(Button button, ContextMenu menu)
        {
            // Attach/Mode/Model menus were bare ContextMenus: default
            // white chrome, LTR in a fa pane, uncapped height, non-
            // Arial. Reuse the compact themed style and pin
            // direction/language like the workspace/templates menus
            // (popups live outside the visual tree).
            if (menu.Style == null)
                menu.Style = TryFindResource("CompactContextMenuStyle") as Style;
            // Code-created menus (Attach/Mode/Model) live outside the
            // visual tree: without an implicit MenuItem style their
            // items fell back to the default template/foreground on
            // the dark menu surface (invisible until hover, Ali).
            if (!menu.Resources.Contains(typeof(MenuItem)))
            {
                var itemStyle = TryFindResource("CompactMenuItemStyle") as Style;
                if (itemStyle != null)
                    menu.Resources[typeof(MenuItem)] = itemStyle;
            }
            menu.FlowDirection = FlowDirection;
            menu.Language = Language;
            menu.FontFamily = new System.Windows.Media.FontFamily("Arial, Tahoma");
            menu.MaxWidth = 300;
            if (ActualHeight > 0)
                // Floor 80, not 160 (same fix as WorkspaceView
                // CapMenuHeight): on a short floating pane the 160
                // floor itself overflowed past the pane top.
                menu.MaxHeight = Math.Max(80, Math.Min(380, ActualHeight - 48));
            menu.PlacementTarget = button;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
            // Keyboard users must land back on the invoking button
            // after Enter/Space/Esc in the menu; mouse dismissal
            // (clicking the document) must NOT steal focus back.
            bool keyboardClose = false;
            menu.PreviewKeyDown += (s2, e2) =>
            {
                if (e2.Key == Key.Escape || e2.Key == Key.Enter ||
                    e2.Key == Key.Space)
                    keyboardClose = true;
            };
            menu.Closed += (s2, e2) =>
            {
                if (keyboardClose) button.Focus();
            };
            // Submenu cap in code: the submenu Border lives in a
            // Popup visual tree, so an AncestorType=ContextMenu
            // binding never resolves and the fixed 380 overflowed
            // short panes. Cap the opened submenu border directly.
            // ContextMenu popup tree: Ctrl+C stop never reached the
            // pane handler while a menu was open (no Stop button).
            menu.PreviewKeyDown -= OnMenuPreviewKeyDown;
            menu.PreviewKeyDown += OnMenuPreviewKeyDown;
            menu.RemoveHandler(MenuItem.SubmenuOpenedEvent,
                new RoutedEventHandler(OnSubmenuOpenedCap));
            menu.AddHandler(MenuItem.SubmenuOpenedEvent,
                new RoutedEventHandler(OnSubmenuOpenedCap));
            menu.IsOpen = true;
        }

        private void OnMenuPreviewKeyDown(object sender, KeyEventArgs e)
        {
            HandlePaneCtrlC(sender, e);
            if (!e.Handled) HandlePaneEscape(sender, e);
        }

        private void OnSubmenuOpenedCap(object sender, RoutedEventArgs e)
        {
            var item = e.OriginalSource as MenuItem;
            if (item == null) return;
            double cap = ActualHeight > 0
                ? Math.Max(80, Math.Min(380, ActualHeight - 48)) : 380;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                var border = FindDescendantByName(item, "SubmenuBorder")
                    as FrameworkElement;
                if (border != null) border.MaxHeight = cap;
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private static DependencyObject FindDescendantByName(
            DependencyObject root, string name)
        {
            if (root == null) return null;
            var fe = root as FrameworkElement;
            if (fe != null && fe.Name == name) return root;
            int count = System.Windows.Media.VisualTreeHelper
                .GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var found = FindDescendantByName(
                    System.Windows.Media.VisualTreeHelper.GetChild(root, i),
                    name);
                if (found != null) return found;
            }
            return null;
        }

        private void OnAttachMenu(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_attach_menu");
            var menu = new ContextMenu();
            var fromDoc = new MenuItem { Header = Localization.Strings.T("S.Chat.AttachImage", UiLanguage) };
            fromDoc.Click += OnAttachFromDocument;
            var upload = new MenuItem { Header = Localization.Strings.T("S.Chat.UploadImage", UiLanguage) };
            upload.Click += OnUploadImage;
            menu.Items.Add(fromDoc); menu.Items.Add(upload);
            OpenMenu(AttachMenuButton, menu);
        }

        private void OnModeMenu(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_mode_menu");
            var current = OMNIX.Core.Settings.SettingsManager.Instance.Settings.AgentMode;
            var menu = new ContextMenu();
            foreach (var mode in new[] { OMNIX.Core.Tools.AgentMode.Ask,
                    OMNIX.Core.Tools.AgentMode.Plan, OMNIX.Core.Tools.AgentMode.Edit })
            {
                var captured = mode;
                string key = mode == OMNIX.Core.Tools.AgentMode.Ask ? "S.Mode.Ask" :
                    mode == OMNIX.Core.Tools.AgentMode.Edit ? "S.Mode.Edit" : "S.Mode.Plan";
                // All modes stay enabled while busy (Ali: selector
                // never locked). Tightening applies to the running
                // request at once; loosening (Ask -> Plan) is saved
                // for the NEXT request only -- the running request
                // stays pinned by ToolExecutor.EffectiveMode /
                // gateway MoreRestrictive against its snapshot, so
                // it can never widen mid-run (net0937 backlog).
                var item = new MenuItem { Header = Localization.Strings.T(key, UiLanguage),
                    IsEnabled = true,
                    IsCheckable = true, IsChecked = mode == current,
                    FontSize = 11, FontWeight = FontWeights.Normal };
                System.Windows.Media.TextOptions.SetTextFormattingMode(item,
                    System.Windows.Media.TextFormattingMode.Ideal);
                System.Windows.Automation.AutomationProperties
                    .SetAutomationId(item, "OMNIX.Mode." + captured);
                System.Windows.Automation.AutomationProperties
                    .SetName(item, Localization.Strings.T(key, UiLanguage));
                item.Click += (s2, e2) => OnModeSelected(captured);
                menu.Items.Add(item);
            }
            OpenMenu(ModeMenuButton, menu);
        }

        private void OnModeSelected(OMNIX.Core.Tools.AgentMode mode)
        {
            RuntimeDiagnosticJournal.Ui("on_mode_selected",
                "mode=" + mode);
            try
            {
                // No busy guard: the selector stays enabled during a
                // request so tightening to Ask/Plan stops further
                // writes at once. Loosening cannot unlock the
                // in-flight request (request mode is pinned and
                // EffectiveMode takes the more restrictive of both).
                var settings = OMNIX.Core.Settings.SettingsManager.Instance.Settings;
                // No busy return: a manual loosening while busy is
                // persisted for the next request (running request
                // remains pinned to its snapshot mode); dropping it
                // silently left Ask -> Plan half-done (net0937).
                // A manual mode selection supersedes any deferred
                // model-proposed loosening: Plan->Ask->Plan must not
                // resurrect a pending Full access at next request.
                bool hadPending = settings.PendingAgentMode != null ||
                    settings.PendingAgentModeFrom != null;
                settings.PendingAgentMode = null;
                settings.PendingAgentModeFrom = null;
                if (settings.AgentMode == mode)
                {
                    // Re-selecting the current mode is the latest
                    // explicit choice: persist the pending-loosening
                    // cancellation above (net1107).
                    if (hadPending)
                        // Debounced Save, not SaveExplicit: a mode
                        // click must not freeze Office on the
                        // cross-process mutex (ModeSelectorTests).
                        OMNIX.Core.Settings.SettingsManager.Instance
                            .Save();
                }
                else
                {
                    var previous = settings.AgentMode;
                    settings.AgentMode = mode;
                    OMNIX.Core.Settings.SettingsManager.Instance.Save();
                    if (!OMNIX.Core.Settings.SettingsManager.Instance.LastSaveSucceeded)
                    {
                        // Save refused/failed (lock, corrupt file, disk):
                        // revert in-memory mode so the selector never
                        // shows a mode that silently flips back on the
                        // next cross-host reload ("locked in Ask").
                        // More restrictive of previous and the disk
                        // base: a remote Ask merged during the failed
                        // save must not loosen back to Plan.
                        settings.AgentMode =
                            OMNIX.Core.Tools.AgentModePolicy.MoreRestrictive(
                                previous,
                                OMNIX.Core.Settings.SettingsManager.Instance
                                    .BaseAgentMode);
                        RuntimeDiagnosticJournal.Event("agent_mode", null,
                            "mode_save_failed_reverted", null, null,
                            "mode=" + mode);
                    }
                }
                SyncModeSelector();
            }
            catch (Exception ex)
            { Logger.Error("ui", "Mode select failed", ex); SyncModeSelector(); }
        }

        private void OnModelMenu(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_model_menu");
            var settings = OMNIX.Core.Settings.SettingsManager.Instance.Settings;
            var menu = new ContextMenu();
            string current = null;
            if (settings.Models != null && settings.SelectedProviderId != null)
                settings.Models.TryGetValue(settings.SelectedProviderId, out current);
            int count = 0;
            int omitted = 0;
            var overflowModels =
                new List<KeyValuePair<string, string>>();
            bool currentListed = false;
            // SavedModels may hold 100 providers x 500 kept models;
            // building 50k MenuItems froze the pane. Cap the menu
            // and name the omission instead of silently dropping.
            const int MaxModelMenuItems = 200;
            if (settings.SavedModels != null)
            {
                // The selected model first: past the cap it used to
                // vanish entirely (no checked row, not re-pickable
                // from chat) when its provider sorted late or the
                // kept list was long. It always earns a row; the
                // cap then bounds only the remaining models.
                bool selectedModelFirst = false;
                if (current != null && settings.SelectedProviderId != null)
                {
                    foreach (var pair in settings.SavedModels)
                    {
                        if (!string.Equals(pair.Key,
                                settings.SelectedProviderId,
                                StringComparison.OrdinalIgnoreCase) ||
                            pair.Value == null ||
                            !pair.Value.Contains(current))
                            continue;
                        AddModelMenuItem(menu, pair.Key, current, true);
                        count++;
                        currentListed = true;
                        selectedModelFirst = true;
                        break;
                    }
                }
                foreach (var pair in settings.SavedModels.OrderBy(p => p.Key))
                {
                    if (pair.Value == null) continue;
                    foreach (var model in pair.Value.Where(m => !string.IsNullOrWhiteSpace(m)).Distinct())
                    {
                        if (selectedModelFirst && model == current &&
                            string.Equals(pair.Key,
                                settings.SelectedProviderId,
                                StringComparison.OrdinalIgnoreCase))
                            continue; // already the first row
                        // Stored provider keys may differ in case
                        // from SelectedProviderId (normalization
                        // merges case-insensitively, keeps first
                        // key's case): the selected row must
                        // still show checked.
                        bool isCurrent = string.Equals(pair.Key,
                                settings.SelectedProviderId,
                                StringComparison.OrdinalIgnoreCase) &&
                            model == current;
                        if (count >= MaxModelMenuItems && !isCurrent)
                        {
                            omitted++;
                            overflowModels.Add(
                                new KeyValuePair<string, string>(
                                    pair.Key, model));
                            continue;
                        }
                        AddModelMenuItem(menu, pair.Key, model,
                            isCurrent);
                        if (isCurrent) currentListed = true;
                        count++;
                    }
                }
                if (omitted > 0)
                {
                    // Reachable overflow: models past the cap used
                    // to be a disabled count row and could never be
                    // selected from the pane. The submenu builds
                    // its rows only when first opened, so the
                    // initial menu stays bounded.
                    var modelOverflowMenu = new MenuItem
                    {
                        Header = string.Format(
                            Localization.Strings.T(
                                "S.Settings.ModelsMoreMenu", UiLanguage),
                            Localization.BidiText.FormatCount(
                                omitted,
                                Localization.Strings.IsPersian(
                                    UiLanguage)))
                    };
                    // Placeholder so the submenu arrow exists;
                    // replaced on first open.
                    modelOverflowMenu.Items.Add(new MenuItem
                        { IsEnabled = false });
                    bool overflowBuilt = false;
                    modelOverflowMenu.SubmenuOpened += (s2, e2) =>
                    {
                        if (overflowBuilt) return;
                        overflowBuilt = true;
                        modelOverflowMenu.Items.Clear();
                        // Chunked like All-chats: building EVERY
                        // omitted model (500 x 100 providers) on
                        // open was the freeze the cap prevents.
                        AddModelOverflowChunk(modelOverflowMenu,
                            overflowModels, 0, MaxModelMenuItems);
                        AddModelOverflowChunks(modelOverflowMenu,
                            overflowModels, MaxModelMenuItems);
                    };
                    menu.Items.Add(modelOverflowMenu);
                }
            }
            // A typed-and-saved model that was never "kept" is still
            // the working selection: list it checked instead of
            // showing a menu where the current model is absent.
            // (Restored in ui0337 integration: HEAD had lost this
            // pre-0237 block while the cap above came back.)
            if (!currentListed && !string.IsNullOrWhiteSpace(current) &&
                !string.IsNullOrWhiteSpace(settings.SelectedProviderId))
            {
                string provider = settings.SelectedProviderId, captured = current;
                var item = new MenuItem { Header = Localization.BidiText.SafeDisplayName(provider) + " · " + Localization.BidiText.SafeDisplayName(current),
                    IsCheckable = true, IsChecked = true };
                item.Click += (s2, e2) => SelectSavedModel(provider, captured);
                menu.Items.Add(item); count++;
            }
            if (omitted > 0)
                menu.Items.Add(new MenuItem {
                    Header = "+" + omitted, IsEnabled = false });
            if (count == 0)
                menu.Items.Add(new MenuItem { Header = Localization.Strings.T("S.Settings.Models", UiLanguage), IsEnabled = false });
            OpenMenu(ModelMenuButton, menu);
        }

        private void AddModelMenuItem(ContextMenu menu,
            string provider, string model, bool isChecked)
        {
            string capturedProvider = provider, capturedModel = model;
            var item = new MenuItem
            {
                Header = Localization.BidiText.SafeDisplayName(provider) + " · " + Localization.BidiText.SafeDisplayName(model),
                IsCheckable = true,
                IsChecked = isChecked
            };
            item.Click += (s2, e2) =>
                SelectSavedModel(capturedProvider, capturedModel);
            menu.Items.Add(item);
        }

        private void AddModelOverflowChunk(MenuItem parent,
            List<KeyValuePair<string, string>> models, int start,
            int chunkSize)
        {
            int end = Math.Min(models.Count, start + chunkSize);
            for (int i = start; i < end; i++)
            {
                string provider = models[i].Key,
                    captured = models[i].Value;
                var item = new MenuItem
                {
                    Header = Localization.BidiText.SafeDisplayName(provider) + " · " + Localization.BidiText.SafeDisplayName(captured),
                    IsCheckable = true,
                    IsChecked = false
                };
                item.Click += (s, e) =>
                    SelectSavedModel(provider, captured);
                parent.Items.Add(item);
            }
        }

        private void AddModelOverflowChunks(MenuItem parent,
            List<KeyValuePair<string, string>> models, int chunkSize)
        {
            for (int start = chunkSize; start < models.Count;
                 start += chunkSize)
            {
                int chunkStart = start;
                int chunkEnd = Math.Min(models.Count,
                    start + chunkSize);
                var chunkMenu = new MenuItem
                {
                    Header = string.Format(
                        Localization.Strings.T(
                            "S.Settings.ModelsMoreMenu", UiLanguage),
                        Localization.BidiText.FormatCount(
                            chunkEnd - chunkStart,
                            Localization.Strings.IsPersian(UiLanguage)))
                };
                chunkMenu.Items.Add(new MenuItem
                    { IsEnabled = false });
                bool built = false;
                chunkMenu.SubmenuOpened += (s, e) =>
                {
                    if (built) return;
                    built = true;
                    chunkMenu.Items.Clear();
                    AddModelOverflowChunk(chunkMenu, models,
                        chunkStart, chunkSize);
                };
                parent.Items.Add(chunkMenu);
            }
        }

        private void SelectSavedModel(string provider, string model)
        {
            RuntimeDiagnosticJournal.Ui("on_model_selected",
                "provider=" + SettingsInput.SafeMonitorToken(provider) +
                ";model=" + SettingsInput.SafeMonitorToken(model));
            try
            {
                if (_busy) return;
                var settings = OMNIX.Core.Settings.SettingsManager.Instance.Settings;
                settings.SelectedProviderId = provider;
                // Explicit pick is the latest decision: cancel any
                // pending requested change so it cannot
                // override this selection at next request start
                // (next request must not silently revert it).
                settings.PendingProviderId = null;
                settings.PendingModel = null;
                if (settings.Models == null) settings.Models = new Dictionary<string, string>();
                settings.Models[provider] = model;
                var cfg = settings.EndpointConfig(provider);
                if (cfg != null && (provider == "custom" || provider == "agentrouter"))
                {
                    cfg.Model = model;
                    settings.SetEndpointConfig(provider, cfg);
                }
                OMNIX.Core.Settings.SettingsManager.Instance.QueueSave();
                SyncModelButton();
            }
            catch (Exception ex)
            { Logger.Error("ui", "Model select failed", ex); }
        }

        // ------------------------------------------------------- skill menu + handoff

        /// <summary>Rebuild the Skill submenu (top ☰ menu) for the current
        /// host/language, preserving the controller's pin when it is still
        /// valid here (an other-host pin falls back to Auto in the UI and
        /// controller). The checked item is the pinned skill; Auto = the
        /// deterministic routing. Also gates Share/Receive/Review, which
        /// share that menu.</summary>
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
                var skillMenu = FindActionsItem("SkillMenuItem");
                int selected = 0;
                bool pinFound = false;
                for (int i = 0; i < options.Count; i++)
                    if (pinned != null && string.Equals(options[i].Id, pinned,
                            StringComparison.OrdinalIgnoreCase))
                    { pinFound = true; selected = i; }
                // An other-host pin is invalid here: Auto (index 0)
                // must show checked, not nothing at all.
                bool pinValid = pinned == null || pinFound;
                if (skillMenu != null)
                {
                    skillMenu.Items.Clear();
                    for (int i = 0; i < options.Count; i++)
                    {
                        var captured = options[i];
                        bool isPinned = pinFound && string.Equals(
                            captured.Id, pinned, StringComparison.OrdinalIgnoreCase);
                        var item = new MenuItem
                        {
                            Header = captured.Label,
                            Tag = captured.Id,
                            IsCheckable = true,
                            IsChecked = isPinned || (!pinValid && i == 0) ||
                                (pinned == null && i == 0),
                            IsEnabled = !_busy
                        };
                        System.Windows.Automation.AutomationProperties.SetAutomationId(
                            item, "OMNIX.SkillOption."
                                + (string.IsNullOrWhiteSpace(captured.Id)
                                    ? "auto" : captured.Id));
                        System.Windows.Automation.AutomationProperties.SetName(
                            item, captured.Label);
                        item.Click += OnSkillMenuItem;
                        skillMenu.Items.Add(item);
                    }
                    skillMenu.IsEnabled = !_busy;
                }
                else
                {
                    for (int i = 0; i < options.Count; i++)
                        if (pinned != null && string.Equals(options[i].Id, pinned,
                                StringComparison.OrdinalIgnoreCase))
                            selected = i;
                }
                if (_controller != null && pinned != null && !pinFound)
                    _controller.PinnedSkillId = null; // pin not valid in this host
                var share = FindActionsItem("ShareContextButton");
                if (share != null) share.IsEnabled = !_busy;
                var receive = FindActionsItem("ReceiveContextButton");
                if (receive != null) receive.IsEnabled = !_busy;
                // Tracked-changes review exists in Word only.
                var review = FindActionsItem("ReviewButton");
                if (review != null)
                {
                    review.Visibility = _controller != null
                        && _controller.HasWordReview
                        ? Visibility.Visible : Visibility.Collapsed;
                    review.IsEnabled = !_busy;
                    if (review.Visibility != Visibility.Visible)
                        ReviewBorder.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                // Empty/partial skill menu + stale gating must leave
                // a particle, not vanish into catch { }.
                Logger.Error("ui", "RefreshSkillPicker failed", ex);
                RuntimeDiagnosticJournal.Ui("refresh_skill_picker_outcome",
                    "outcome=failed;type=" + ex.GetType().Name);
            }
        }

        private void OnSkillMenuItem(object sender, RoutedEventArgs e)
        {
            var pickedItem = sender as MenuItem;
            RuntimeDiagnosticJournal.Ui("on_skill_menu_item",
                "skill=" + SettingsInput.SafeMonitorToken(
                    pickedItem == null ? null
                        : Convert.ToString(pickedItem.Tag)));
            if (_controller == null) return;
            try
            {
                var item = sender as MenuItem;
                if (item == null) return;
                string id = Convert.ToString(item.Tag);
                _controller.PinnedSkillId =
                    string.IsNullOrWhiteSpace(id) ? null : id;
                // Re-check exactly the picked item (Auto when unpinned).
                RefreshSkillPicker();
            }
            catch (Exception ex)
            { Logger.Error("ui", "Skill pin failed", ex); }
        }

        private void OnShareContext(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_share_context");
            if (_controller == null || _busy) return;
            _controller.ShareCrossAppContext();
        }

        private void OnReceiveContext(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_receive_context");
            if (_controller == null || _busy) return;
            _controller.ReceiveCrossAppContext();
        }

        // ------------------------------------------- tracked-changes review list

        private void OnReviewToggle(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_review_toggle");
            if (ReviewBorder.Visibility == Visibility.Visible)
            {
                // Collapsing the border that holds the focused
                // Refresh/Close/Accept dropped keyboard focus.
                bool reviewHadFocus = ReviewBorder.IsKeyboardFocusWithin;
                ReviewBorder.Visibility = Visibility.Collapsed;
                if (reviewHadFocus)
                {
                    if (InputBox.Visibility == Visibility.Visible)
                        InputBox.Focus();
                    else MessagesScroll.Focus();
                }
                return;
            }
            RefreshReviewPanel();
            ReviewBorder.Visibility = Visibility.Visible;
        }

        private void OnReviewRefresh(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_review_refresh");
            if (_busy) { SetStatus(Localization.Strings.T("S.Review.Busy")); return; }
            RefreshReviewPanel();
        }

        private void OnReviewClose(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_review_close");
            bool reviewHadFocus = ReviewBorder.IsKeyboardFocusWithin;
            ReviewBorder.Visibility = Visibility.Collapsed;
            if (reviewHadFocus)
            {
                if (InputBox.Visibility == Visibility.Visible)
                    InputBox.Focus();
                else MessagesScroll.Focus();
            }
        }

        /// <summary>Rebuild the review rows from a fresh snapshot. Called
        /// on open, on Refresh, after every decision (indexes shift) and
        /// on language switch while open. Accept/Reject are destructive:
        /// each click confirms with the exact revision named, then the
        /// adapter's identity-key guard re-proves the target.</summary>
        public void RefreshReviewPanel()
        {
            bool persian = Localization.Strings.IsPersian(UiLanguage);
            // Rebuilding destroys the focused Accept/Reject row
            // (every decision, fa/en switch, busy-end): park focus
            // on Refresh (header, never cleared) before the clear,
            // or on the message list while Refresh is busy-disabled.
            if (ReviewPanel.IsKeyboardFocusWithin)
            {
                if (ReviewRefreshButton.IsEnabled &&
                    ReviewBorder.Visibility == Visibility.Visible)
                    ReviewRefreshButton.Focus();
                else MessagesScroll.Focus();
            }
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
                FontSize = 12,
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
                Margin = new Thickness(2, 0, 2, 0),
                Padding = new Thickness(7, 2, 7, 2),
                IsEnabled = !_busy
            };
            System.Windows.Automation.AutomationProperties.SetName(
                button, button.Content + " " + rowText);
            button.Click += (sender, args) =>
            {
                // Distinct action per decision: detail alone does
                // not distinguish particles in the monitor.
                RuntimeDiagnosticJournal.Ui(
                    accept ? "review_decision_accept"
                           : "review_decision_reject");
                DecideReviewRevision(revision, accept, rowText);
            };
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

        private bool _transcriptThemeRenderDeferred;

        // After an activity rewrite (append or >400-line trim),
        // re-select the surviving part of the user's selection:
        // dropping it on trim made the next busy Ctrl+C stop the
        // request instead of copying (copy-wins rule).
        private void RestoreActivitySelection(string activityText,
            string selectedText, int selectionStart, bool trimmed)
        {
            if (string.IsNullOrEmpty(selectedText)) return;
            string surviving = selectedText;
            while (surviving.Length > 0)
            {
                int from = Math.Max(0, Math.Min(selectionStart,
                    Math.Max(0, activityText.Length -
                        surviving.Length)));
                int index = activityText.IndexOf(surviving, from,
                    StringComparison.Ordinal);
                if (index < 0)
                    index = activityText.IndexOf(surviving,
                        StringComparison.Ordinal);
                if (index >= 0)
                {
                    ExecutionHistory.Select(index,
                        surviving.Length);
                    return;
                }
                if (!trimmed) return;
                // Head of the selection was trimmed away: drop
                // its first line and keep the remainder.
                int newline = surviving.IndexOf('\n');
                if (newline < 0) return;
                surviving = surviving.Substring(newline + 1);
            }
        }

        private void RefreshConversationTheme()
        {
            if (Dispatcher.HasShutdownStarted) return;
            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!IsLoaded) return;
                    // Markdown brushes are copied as static values into
                    // the detached doc, so a day/night toggle must mark
                    // every part dirty or the visible transcript keeps
                    // the previous theme's code/link/table colours.
                    foreach (var part in _parts) part.Dirty = true;
                    // Rebuilding the document destroys a live
                    // transcript selection (next Ctrl+C then stops
                    // instead of copying): defer until it clears.
                    if (TranscriptVisible &&
                        !ConversationBox.Selection.IsEmpty)
                        _transcriptThemeRenderDeferred = true;
                    else if (TranscriptVisible)
                        RenderAllTranscriptParts();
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

        /// <summary>Ready-made actions behind the top Templates tab.
        /// Items are (re)built by RebuildQuickActions.</summary>
        public ContextMenu TemplatesMenu
        {
            get
            {
                return TryFindResource("TemplatesMenu") as ContextMenu
                    ?? new ContextMenu();
            }
        }

        /// <summary>Menu items live in a resource ContextMenu (outside the
        /// visual tree), so they have no generated code-behind fields;
        /// find them by x:Name, the same way SetBusy already did.</summary>
        private MenuItem FindActionsItem(string name)
        {
            foreach (var item in ActionsMenu.Items.OfType<MenuItem>())
                if (item.Name == name) return item;
            return null;
        }
        private WorkspaceView Workspace() {
            DependencyObject node=this;
            while(node!=null && !(node is WorkspaceView)) node=VisualTreeHelper.GetParent(node);
            return node as WorkspaceView;
        }
        private void OnMenuAbout(object sender,RoutedEventArgs e) { RuntimeDiagnosticJournal.Ui("on_menu_about"); var view=Workspace();if(view!=null) view.ShowAboutTab(); }
        private void OnMenuLearn(object sender,RoutedEventArgs e) { RuntimeDiagnosticJournal.Ui("on_menu_learn"); var view=Workspace();if(view!=null) view.ShowLearnTab(); }
        // Pane actions (Close / dock) from OMNIX's own menu: the Office
        // title-bar dropdown and X cannot be hidden or merged through
        // any supported API, so the same actions live here too. The
        // host service applies them via the supported CustomTaskPane
        // Visible / DockPosition properties; with no host attached
        // (startup harness) the request is a harmless no-op. These
        // stay enabled while a request runs: Close cancels it, exactly
        // like the Office X.
        private void RequestPaneChrome(PaneChromeAction action)
        {
            if (_controller != null) _controller.RequestPaneChromeAction(action);
        }
        private void OnMenuClosePane(object sender,RoutedEventArgs e) { RuntimeDiagnosticJournal.Ui("on_menu_close_pane"); RequestPaneChrome(PaneChromeAction.Close); }
        private void OnMenuDockRight(object sender,RoutedEventArgs e) { RuntimeDiagnosticJournal.Ui("on_menu_dock_right"); RequestPaneChrome(PaneChromeAction.DockRight); }
        private void OnMenuDockLeft(object sender,RoutedEventArgs e) { RuntimeDiagnosticJournal.Ui("on_menu_dock_left"); RequestPaneChrome(PaneChromeAction.DockLeft); }
        private void OnMenuFloatPane(object sender,RoutedEventArgs e) { RuntimeDiagnosticJournal.Ui("on_menu_float_pane"); RequestPaneChrome(PaneChromeAction.Float); }
        private void OnMenuPaneDefault(object sender,RoutedEventArgs e) { RuntimeDiagnosticJournal.Ui("on_menu_pane_default"); RequestPaneChrome(PaneChromeAction.ResetDefault); }
        // Theme toggle lives in the menu: the top row is exactly
        // Chat | Templates | Settings | menu (Ali). System migrates
        // to Dark on load, so the toggle is a plain Light/Dark flip.
        private void OnMenuToggleTheme(object sender,RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_menu_toggle_theme");
            // Windows High Contrast owns the palette right now:
            // flipping stored Light/Dark would be invisible today
            // and surprise the user when HC turns off. No-op.
            if (Theming.ThemeManager.Instance.IsHighContrastEffective)
                return;
            var settings = OMNIX.Core.Settings.SettingsManager.Instance.Settings;
            var previousTheme = settings.Theme;
            // Flip on the EFFECTIVE theme: stored System with a
            // dark Windows must go Light, not Dark (no visible
            // change read as a dead toggle).
            settings.Theme = Theming.ThemeManager.Instance.IsDarkEffective
                ? OMNIX.Core.Settings.ThemeMode.Light
                : OMNIX.Core.Settings.ThemeMode.Dark;
            OMNIX.Core.Settings.SettingsManager.Instance.Save();
            Theming.ThemeManager.Instance.NotifySettingsChanged();
        }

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
            ClearRangeSelection();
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
            UpdateEmptyHero();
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
                FontSize = 12,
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
                        bitmap.DecodePixelWidth = 640; // MaxHeight=120 thumb
                        bitmap.StreamSource = source; bitmap.EndInit(); bitmap.Freeze();
                    }
                    part.ImageBlock = new BlockUIContainer(
                        new Image { Source = bitmap, MaxHeight = 120, Stretch = Stretch.Uniform });
                }
                catch (Exception ex)
                {
                    // Corrupt stored image vanished silently: the
                    // bubble looked text-only and the bug file had
                    // no particle. State it in place.
                    Logger.Error("ui", "History image decode failed", ex);
                    RuntimeDiagnosticJournal.Ui(
                        "history_image_outcome",
                        "outcome=failed;type=" + ex.GetType().Name);
                    part.ImageBlock = new Paragraph(new Run(
                        Localization.Strings.T(
                            "S.Chat.ImageUnavailable", UiLanguage)))
                    {
                        Margin = new Thickness(0, 2, 0, 2)
                    };
                }
            }

            bubble.TextUpdated += (text, streaming) =>
            {
                // A trimmed/reloaded bubble retained by the
                // controller must not paint into the current view.
                if (_parts.Contains(part)) OnBubbleText(part, text, streaming);
            };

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
            if (!_reloading) UpdateEmptyHero();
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
            ClearRangeSelection();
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
            RuntimeDiagnosticJournal.Ui("on_show_earlier");
            if (_windowStart > _allTurns.Count) _windowStart = _allTurns.Count;
            if (_windowStart <= 0) return;
            int from = Math.Max(0, _windowStart - EarlierPage);
            // Preserve the reading position: remember offset/extent, prepend, then
            // shift the offset by exactly the height that was added above.
            double offsetBefore = TranscriptVisible ? ConversationBox.VerticalOffset : MessagesScroll.VerticalOffset;
            double extentBefore = TranscriptVisible ? ConversationBox.ExtentHeight : MessagesScroll.ExtentHeight;
            int inserted = _windowStart - from;
            for (int i = from; i < _windowStart; i++)
                CreateRendered(_allTurns[i], i - from);
            // Prepending shifts every rendered index: keep a live
            // range selection pointing at the same bubbles.
            if (_selectionStartBubble >= 0) _selectionStartBubble += inserted;
            if (_selectionCurrentBubble >= 0) _selectionCurrentBubble += inserted;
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
            // Loading the last earlier page collapses the very
            // button being keyboard-activated: re-home to the list.
            bool earlierHadFocus = _windowStart <= 0 &&
                ShowEarlierButton.IsKeyboardFocused;
            ShowEarlierBorder.Visibility = _windowStart > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (earlierHadFocus)
            {
                if (TranscriptVisible) ConversationBox.Focus();
                else MessagesScroll.Focus();
            }
            string label =
                Localization.Strings.T("S.Chat.ShowEarlier", UiLanguage)
                + " (" + Localization.BidiText.LocalizeDigits(
                    _windowStart.ToString(),
                    Localization.Strings.IsPersian(UiLanguage)) + ")";
            ShowEarlierButton.Content = "↑ " +
                Localization.BidiText.ForUi(label,
                    Localization.Strings.IsPersian(UiLanguage));
            // Glyph-free name: screen readers would announce the ↑.
            System.Windows.Automation.AutomationProperties.SetName(
                ShowEarlierButton, label);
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
                // Strip spoofing controls per chunk (linear):
                // raw chunks let U+202E reverse streamed text.
                if (added.Length > 0) part.StreamingParagraph.Inlines.Add(new Run(
                        Localization.BidiText.StripSpoofingControls(added)));
            }
            else if (streaming)
            {
                content.Blocks.Clear();
                part.StreamingParagraph = new Paragraph(new Run(Localization.BidiText.StripSpoofingControls(text)))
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
                // Resolve the pane brushes explicitly for Markdown tables/code in VSTO.
                // B.Surface missing here rendered table headers dark-on-black
                // in Light transcript view (ui2207; ChatBubble already copied it).
                doc.Foreground = (TryFindResource("B.Foreground") as Brush ?? Brushes.Black);
                doc.LineHeight = ChatBubble.BodyLineHeight;
                foreach (string key in new[]{"B.Foreground","B.ForegroundDim","B.Border","B.Accent","B.AccentForeground","B.Surface","B.Danger","B.Success","B.Link","B.CodeBackground","B.CodeKeyword","B.CodeString","B.CodeComment","B.CodeNumber"})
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
            // Glide-end/scroll collapses this button under the
            // keyboard user who just activated it: re-home first.
            bool jumpHadFocus = !show && JumpToBottomButton.IsKeyboardFocused;
            JumpToBottomButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (jumpHadFocus)
            {
                if (TranscriptVisible) ConversationBox.Focus();
                else MessagesScroll.Focus();
            }
            string label = Localization.Strings.T("S.Chat.JumpToBottom", UiLanguage)
                + (_unseenCount > 0
                    ? " · " + Localization.BidiText.LocalizeDigits(
                        _unseenCount.ToString(),
                        Localization.Strings.IsPersian(UiLanguage))
                    : "");
            if (show) JumpToBottomButton.Content = "↓";
            JumpToBottomButton.HorizontalAlignment =
                Localization.Strings.IsPersian(UiLanguage)
                    ? HorizontalAlignment.Left
                    : HorizontalAlignment.Right;
            JumpToBottomButton.ToolTip = label;
            // Glyph-free name (set even while hidden, so a language
            // switch relabels it before it next appears): screen
            // readers would announce the ↓.
            System.Windows.Automation.AutomationProperties.SetName(
                JumpToBottomButton, label);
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
            RuntimeDiagnosticJournal.Ui("on_jump_to_bottom");
            if (_jumpTimer != null) { _jumpTimer.Stop(); _jumpTimer = null; }
            if (!MotionAllowed())
            {
                ScrollActiveToBottom(); // reduced motion: instant
                return;
            }
            // Short eased glide instead of a jarring teleport; retargets each tick
            // so streaming growth during the glide is still landed on.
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
            // Composer toolbar at minimum pane width: Attach +
            // Mode + Model(110) + Send overflowed the frame and
            // Send clipped off-pane. The model button (ellipsized,
            // full name in tooltip) absorbs the squeeze.
            if (ActualWidth > 0)
                ModelMenuButton.MaxWidth = Math.Max(48,
                    Math.Min(110, ActualWidth - 190));
            // Composer stays a compact fixed bottom frame: never more
            // than ~38% of the pane, however tall the pane/float is.
            ApplyComposerMaxHeight();
            // Steps stay collapsed until the user opens them: the composer
            // status row must never grow into a giant card on tall panes.
        }

        // Busy composer must never clip Stop/activity: status row +
        // activity history (114) + toolbar + margins need ~190-240;
        // the old 190 cap cut Stop off in Ali's photo. Recomputed on
        // every busy transition too, not only on pane resize.
        private void ApplyComposerMaxHeight()
        {
            if (ActualHeight <= 100) return;
            // Floors capped by the pane itself: on a 160px floating
            // pane the 210 busy floor alone exceeded the pane and
            // inline-confirm Apply/Cancel clipped unreachable.
            double cap = Math.Max(80, ActualHeight - 40);
            ComposerFrame.MaxHeight = Math.Min(cap, _busy
                ? Math.Max(210, Math.Min(248, ActualHeight * 0.36))
                : Math.Max(150, ActualHeight * 0.38));
        }

        private void ApplyBubbleWidth(ChatBubble bubble)
        {
            double width = MessagesScroll.ViewportWidth;
            if (width < 50) width = ActualWidth;
            if (width < 50) return;
            // Never wider than the pane itself: the old 220 floor
            // clipped bubbles in panes narrower than ~234px.
            double max = Math.Min(560, width * 0.94);
            if (Math.Abs(bubble.MaxWidth - max) > 2) bubble.MaxWidth = max;
        }

        private void ApplyBubbleWidths()
        {
            foreach (var bubble in _bubbles) ApplyBubbleWidth(bubble);
        }

        private void ApplyExecutionDetails(bool expanded)
        {
            // Expanded alone decides: "_busy || expanded" made the
            // toggle a lie while busy (arrow flipped, box stayed
            // open) and inline-confirm could not reclaim the space.
            ExecutionDetails.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            string steps = Localization.Strings.T("S.Chat.Steps", UiLanguage);
            // Visible activity header is only "Waiting for model":
            // the toggle is an arrow, no Steps/provider/elapsed text.
            ExecutionToggle.Content = expanded ? "▾"
                : Localization.Strings.IsPersian(UiLanguage) ? "◂" : "▸";
            System.Windows.Automation.AutomationProperties.SetName(ExecutionToggle, steps);
            System.Windows.Automation.AutomationProperties.SetItemStatus(
                ExecutionToggle,
                Localization.Strings.T(
                    expanded ? "S.Chat.Expanded" : "S.Chat.Collapsed", UiLanguage));
        }

        private void OnExecutionToggle(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_execution_toggle");
            bool expand = ExecutionDetails.Visibility != Visibility.Visible;
            _activityUserCollapsed = !expand;
            ApplyExecutionDetails(expand);
            if (_pinned) QueueScrollToBottom();
        }

        // ------------------------------------------------------------- state

        public void SetBusy(bool busy)
        {
            // Capture focus BEFORE anything below disables or
            // collapses a control: Model/Attach disable and
            // ClearExecutionStatus collapses the status row +
            // activity box first, so the old late capture read
            // IsKeyboardFocused on already-dead elements and the
            // re-home never fired (focus in the activity history
            // or on Review Refresh / inline-confirm was never
            // captured at all).
            bool sendFocused = SendButton.IsKeyboardFocused ||
                InputBox.IsKeyboardFocused ||
                ComposerToolbarLeft.IsKeyboardFocusWithin ||
                ReviewRefreshButton.IsKeyboardFocused;
            bool statusFocused = ExecutionToggle.IsKeyboardFocused ||
                ExecutionHistory.IsKeyboardFocusWithin ||
                InlineConfirmBorder.IsKeyboardFocusWithin;
            bool wasBusy = _busy;
            _busy = busy;
            if (!busy && wasBusy && _stopWatch != null)
            {
                // Stop must be immediate (Ali): prove request-to-idle
                // latency in the monitor; previously a slow Stop left
                // no particle at all.
                long stopMs = _stopWatch.ElapsedMilliseconds;
                string verdict = ActivityMonitorGuard.StopLatencyVerdict(stopMs);
                BugMonitor.RecordStructured(
                    verdict == "ok" ? "info" : verdict, "ui",
                    "stop_latency", verdict,
                    "ui/stop_latency " + verdict + " durationMs=" + stopMs,
                    "warnMs=" + ActivityMonitorGuard.StopWarnMs +
                        ";failMs=" + ActivityMonitorGuard.StopFailMs,
                    stopMs, null, null, Logger.OfficeVersion,
                    BugMonitor.CurrentTraceId, true);
                _stopWatch = null;
            }
            // Only on a real edge: a repair/failover re-assert of
            // busy must not resurrect "Waiting" after Ctrl+C Stop.
            if (busy != wasBusy) _stopRequested = false;
            ApplyComposerMaxHeight();
            ModeMenuButton.IsEnabled = true; // Ask/Plan/Full never appears locked (Ali)
            ModelMenuButton.IsEnabled = !busy;
            AttachMenuButton.IsEnabled = !busy;
            if (!busy) SyncModeSelector();
            ExecutionLesson.Text = ""; ExecutionLesson.Visibility = Visibility.Collapsed;
            if (busy && !wasBusy)
            {
                // A stale error/status from the previous request
                // must not overlay this request's composer.
                SetStatus("");
                // A Stop pressed while idle (or left over from a
                // request that never reached SetBusy(false)) must not
                // inflate this request's stop_latency particle.
                _stopWatch = null;
                // New request: the elapsed clock starts here and only
                // here. Phase/heartbeat/repair updates inside the
                // request must never restart it (Ali: seconds jumped
                // back to the beginning while waiting).
                _elapsedWatch = null;
                _executionGeneration++;
                _lastOperationPhase = "preparing";
                _executionOperation = "";
                _executionProviderLabel = "";
                _operationHistory.Clear();
                _activityElapsedMs.Clear();
                _activityTrimmedTotal = 0;
                _lastHistoryContent = "";
                _lastStepStartElapsed = TimeSpan.Zero;
                _hasStepStart = false;
                ExecutionHistory.Clear();
                _activityUserCollapsed = false;
                // Live activity box open by default while busy
                // (DeepSeek-style): thinking/current step/tool/target.
                ApplyExecutionDetails(true);
                ComposerStatusRow.Visibility = Visibility.Visible;
                StartElapsedTimer();
                RenderExecutionStatus();
            }
            else if (!busy)
            {
                // Request end (complete/failed/cancelled/timeout/
                // incomplete/setup failure): no waiting text, provider
                // label, elapsed clock or still-waiting guidance may
                // survive, even hidden inside the collapsed row.
                _executionGeneration++;
                ClearExecutionStatus();
                CompleteInlineConfirm(false);
                InlineConfirmBorder.Visibility = Visibility.Collapsed;
            }
            foreach (var name in new[]
                     { "SkillMenuItem", "ShareContextButton",
                       "ReceiveContextButton", "ReviewButton" })
            {
                var menuItem = FindActionsItem(name);
                if (menuItem != null) menuItem.IsEnabled = !busy;
            }
            if (!busy && ReviewBorder.Visibility == Visibility.Visible)
                RefreshReviewPanel();
            SendButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
            // Focus must not die with the collapsed Send/Input:
            // land on the activity toggle while busy (Ctrl+C Stop
            // stays reachable), back on Send when the request ends.
            if (busy && sendFocused) ExecutionToggle.Focus();
            if (!busy && statusFocused) SendButton.Focus();
            // While working the bottom frame shows the compact
            // thinking/to-do/activity summary + Stop, and the MODE
            // selector stays visible: collapsing the whole toolbar
            // hid Ask/Plan/Full exactly when tightening mid-run
            // (Full -> Plan/Ask) must be reachable from this pane.
            // Attach/model collapse (draft preserved); mode is the
            // one small control that remains.
            InputBox.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
            ComposerToolbarLeft.Visibility = Visibility.Visible;
            AttachMenuButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
            ModelMenuButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
            ModeMenuButton.Visibility = Visibility.Visible;
            if (busy)
            {
                foreach (var item in TemplatesMenu.Items.OfType<MenuItem>())
                    item.IsEnabled = false;
            }
            else RefreshQuickActions();
            foreach (var item in ActionsMenu.Items.OfType<MenuItem>())
                if (new[]{"NewChatButton","ClearButton","RetryButton","AllChatsMenuItem","ImportTextMenuItem"}.Contains(item.Name)) item.IsEnabled = !busy;
            // Review Refresh re-reads Word tracked changes on the
            // UI thread; never while the agent is writing.
            ReviewRefreshButton.IsEnabled = !busy;
            if (busy && _pinned) QueueScrollToBottom();
            else if (!busy && wasBusy) ScrollToAssistantAnswerStart();
            if (busy != wasBusy && BusyChanged != null) BusyChanged(busy);
        }

        private void ScrollToAssistantAnswerStart()
        {
            try
            {
                // Only follow when the user was pinned to the bottom:
                // yanking a reader who scrolled up (or is in the
                // transcript view) to the answer start loses their
                // place.
                if (!_pinned || TranscriptVisible) return;
                if (_bubbles.Count == 0) return;
                var bubble = _bubbles[_bubbles.Count - 1];
                if (bubble.IsUser) return;
                _pinned = false;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        double y = bubble.TranslatePoint(new Point(0, 0), MessagesPanel).Y;
                        MessagesScroll.ScrollToVerticalOffset(Math.Max(0, y - 4));
                        UpdateJumpButton();
                    }
                    catch { }
                }), DispatcherPriority.Background);
            }
            catch { }
        }

        internal static bool IsTerminalExecutionPhase(string phase)
        {
            return phase == "complete" || phase == "failed" ||
                   phase == "cancelled" || phase == "timeout" ||
                   phase == "incomplete";
        }

        /// <summary>Terminal clear: waiting/provider/elapsed/heartbeat
        /// state is erased, not merely collapsed. Operation history is
        /// kept for the finished request and cleared by the next
        /// SetBusy(true).</summary>
        private void ClearExecutionStatus()
        {
            StopElapsedTimer();
            _lastOperationPhase = "";
            _executionOperation = "";
            _executionProviderLabel = "";
            ExecutionText.Text = "";
            ExecutionText.ToolTip = null;
            ExecutionElapsed.Text = "";
            ExecutionLesson.Text = "";
            ExecutionLesson.Visibility = Visibility.Collapsed;
            ComposerStatusRow.Visibility = Visibility.Collapsed;
            ExecutionDetails.Visibility = Visibility.Collapsed;
        }

        private void StartElapsedTimer()
        {
            StopElapsedTimer(clearWatch: false);
            // Monotonic from request start: reuse the running watch
            // across terminal->repair/failover phase changes.
            if (_elapsedWatch == null)
                _elapsedWatch = System.Diagnostics.Stopwatch.StartNew();
            _elapsedTimer = new DispatcherTimer
            { Interval = TimeSpan.FromMilliseconds(500) };
            _elapsedTimer.Tick += (sender, args) => RenderElapsed();
            _elapsedTimer.Start();
            RenderElapsed();
        }

        private void StopElapsedTimer(bool clearWatch = true)
        {
            if (_elapsedTimer != null) { _elapsedTimer.Stop(); _elapsedTimer = null; }
            if (clearWatch && _elapsedWatch != null)
            { _elapsedWatch.Stop(); _elapsedWatch = null; }
        }

        private void RenderElapsed()
        {
            if (!_busy)
            {
                // A timer tick queued before request end must not
                // resurrect the elapsed clock after the clear.
                ExecutionElapsed.Text = "";
                return;
            }
            TimeSpan elapsed = _elapsedWatch != null
                ? _elapsedWatch.Elapsed : TimeSpan.Zero;
            // Total clock + live duration of the current step, so a
            // long model wait shows its own speed ticking, not only
            // the request total.
            string clock = ExecutionSpeed.FormatElapsed(elapsed);
            if (_hasStepStart)
                clock += " · " +
                    Localization.Strings.T("S.Activity.Step", UiLanguage) +
                    " " +
                    Localization.ActivityLabels.FormatDuration(
                        elapsed - _lastStepStartElapsed, UiLanguage);
            ExecutionElapsed.Text = Localization.BidiText.LocalizeDigits(
                clock, Localization.Strings.IsPersian(UiLanguage));
        }

        /// <summary>Resolved provider/model for the waiting row (metadata
        /// only). Called by the gateway after failover resolution, so the
        /// row names the provider actually being waited on.</summary>
        public void SetExecutionProvider(string providerName, string model)
        {
            SetExecutionProvider(providerName, model, _executionGeneration);
        }

        private void SetExecutionProvider(string providerName, string model,
            int generation)
        {
            if (!Dispatcher.CheckAccess())
            {
                if (!Dispatcher.HasShutdownStarted)
                {
                    try { Dispatcher.BeginInvoke(new Action(
                        () => SetExecutionProvider(providerName, model, generation))); }
                    catch (InvalidOperationException) { }
                }
                return;
            }
            if (!_busy || generation != _executionGeneration) return;
            string label = (providerName ?? "").Trim();
            string m = (model ?? "").Trim();
            if (m.Length > 48)
                m = m.Substring(0, char.IsHighSurrogate(m[47]) ? 47 : 48) + "…";
            if (label.Length > 32)
                label = label.Substring(0,
                    char.IsHighSurrogate(label[31]) ? 31 : 32) + "…";
            _executionProviderLabel = label.Length == 0 ? m
                : m.Length == 0 ? label : label + " · " + m;
            RenderExecutionStatus();
        }

        private void RenderExecutionStatus()
        {
            if (!_busy)
            {
                ExecutionText.Text = "";
                ExecutionText.ToolTip = null;
                return;
            }
            // Ali: the header is ONLY "Waiting for model"
            // (localized). Provider/model/phase/operation/Ctrl+C
            // must never be appended to it; operation detail lives
            // in the chronological activity lines below (old at
            // top, latest at bottom), and Ctrl+C stopping is
            // explained in the guide, not in the header.
            // While busy the header is ALWAYS Waiting (or Stopping):
            // complete/failed/cancelled are per-TOOL phases too, and
            // blanking on them left no header/clock mid-request until
            // the next round. The header clears only when the whole
            // request ends (not busy / ClearExecutionStatus).
            ExecutionText.Text = _stopRequested
                ? Localization.Strings.T("S.Chat.Stopping", UiLanguage)
                : Localization.Strings.T(
                    "S.Execution.Phase.Waiting", UiLanguage);
            // Busy: the header must be visible. An empty header here
            // is the "activity showed nothing" failure and records an
            // activity_header particle instead of passing as legal.
            bool headerExpectedVisible = true;
            string headerViolation = ActivityMonitorGuard.HeaderViolation(
                ExecutionText.Text,
                Localization.Strings.T("S.Execution.Phase.Waiting", UiLanguage),
                Localization.Strings.T("S.Chat.Stopping", UiLanguage),
                headerExpectedVisible);
            if (headerViolation.Length > 0 &&
                _headerViolationGen != _executionGeneration)
            {
                _headerViolationGen = _executionGeneration;
                BugMonitor.RecordStructured("error", "ui",
                    "activity_header", headerViolation,
                    "ui/activity_header " + headerViolation,
                    "generation=" + _executionGeneration, 0, null,
                    null, Logger.OfficeVersion,
                    BugMonitor.CurrentTraceId, true);
            }
            // No Stop tooltip on a non-clickable header: hovering
            // "Waiting for model" promised an action a click
            // never performed.
            ExecutionText.ToolTip = null;
            ExecutionText.SetResourceReference(TextBlock.ForegroundProperty,
                "B.Foreground");
            RenderElapsed();
        }

        public void ShowOperation(string operation, string phase)
        {
            ShowOperation(operation, phase, _executionGeneration, 0);
        }

        public void ShowOperation(string operation, string phase,
            long activityId)
        {
            ShowOperation(operation, phase, _executionGeneration,
                activityId);
        }

        private void ShowOperation(string operation, string phase,
            int generation, long activityId)
        {
            if (!Dispatcher.CheckAccess())
            {
                if (!Dispatcher.HasShutdownStarted)
                {
                    try { Dispatcher.BeginInvoke(new Action(
                        () => ShowOperation(operation, phase, generation, activityId))); }
                    catch (InvalidOperationException) { }
                }
                return;
            }
            if (!_busy || generation != _executionGeneration)
            {
                // Emitted-but-never-rendered proof, once per
                // generation+reason (heartbeats must not flood).
                string dropKey = "not_shown|" + generation + "|" +
                    (!_busy ? "not_busy" : "stale_generation") + "|" + phase;
                if (dropKey != _lastActivityDisplayKey)
                {
                    _lastActivityDisplayKey = dropKey;
                    RuntimeDiagnosticJournal.ActivityDisplay(activityId,
                        "not_shown",
                        "reason=" + (!_busy ? "not_busy" : "stale_generation") +
                        ";phase=" + phase + ";generation=" + generation);
                }
                return;
            }
            _lastOperationPhase = phase;
            // Heartbeat/phase-only reports carry no operation text:
            // keep the last tool/stage/skill label instead of wiping
            // the activity box back to a generic line (Ali: live
            // activity not shown at all).
            if (!string.IsNullOrEmpty(operation))
                _executionOperation = operation;
            // Live activity stays open while busy unless the user
            // collapsed it themselves this request.
            if (!_activityUserCollapsed &&
                _inlineConfirmTcs == null &&
                ExecutionDetails.Visibility != Visibility.Visible)
                ApplyExecutionDetails(true);
            // Per-tool terminal phases do not end the request: the
            // elapsed clock keeps running while busy (a following
            // repair/failover round resumes the same count).
            if (_elapsedTimer == null) StartElapsedTimer();
            ComposerStatusRow.Visibility = Visibility.Visible;
            RenderExecutionStatus();
            string lesson = TeachingLesson(phase, UiLanguage);
            bool teaching = false;
            try { teaching = OMNIX.Core.Settings.SettingsManager.Instance.Settings.ExecutionTeachingMode && !string.IsNullOrEmpty(lesson); }
            catch { }
            // No lesson/other text in the activity box (Ali): only
            // Waiting for model above chronological activity lines.
            ExecutionLesson.Text = "";
            ExecutionLesson.Visibility = Visibility.Collapsed;
            // One line per real change: heartbeat repeats of the same
            // section/tool/stage must not flood or overlap the box.
            // Tool lifecycle phases ride in the line: inspect ->
            // preview -> complete of the SAME tool label are three
            // real steps, and content-only dedupe collapsed them
            // into one line (precise live display, Ali).
            string rawOperation = _executionOperation;
            if (IsTerminalExecutionPhase(phase) &&
                string.IsNullOrEmpty(operation))
                // Terminal report with no operation of its own:
                // reusing the last tool/stage label appended a stale
                // line that read as still-running (net0937 backlog).
                // The terminal phase itself is the line.
                rawOperation = phase;
            else if (!string.IsNullOrEmpty(rawOperation) &&
                (phase == "inspect" || phase == "preview" ||
                 phase == "complete" || phase == "failed" ||
                 phase == "cancelled" || phase == "visual" ||
                 phase == "verify" || phase == "apply" ||
                 phase == "repair"))
                rawOperation += " · " + phase;
            string content = !string.IsNullOrEmpty(rawOperation) &&
                    rawOperation != "request"
                ? Localization.ActivityLabels.Localize(
                    rawOperation, UiLanguage,
                    key => Localization.Strings.T(key, UiLanguage))
                : ExecutionText.Text;
            // One line per real change: operation text carrying a
            // newline forged extra chronological lines, and bidi
            // overrides could reverse a tool/sheet target. Flatten
            // and strip before dedupe/render.
            content = Localization.BidiText.StripSpoofingControls(
                (content ?? "").Replace("\r", " ").Replace("\n", " "));
            // Dedupe on the RAW operation, not the localized line:
            // a fa/en switch mid-request changed the localized
            // content, so the next heartbeat of the same step
            // appended a duplicate chronological line and reset
            // the step timer.
            string historyKey = (phase ?? "") + "|" +
                (!string.IsNullOrEmpty(rawOperation) &&
                 rawOperation != "request"
                    ? rawOperation.Replace("\r", " ").Replace("\n", " ")
                    : "waiting-header");
            long stepMs = 0, totalMs = 0;
            // Terminal phase with no operation: content is the
            // (empty) header — never enqueue a blank timestamp line.
            if (!string.IsNullOrWhiteSpace(content) &&
                historyKey != _lastHistoryContent)
            {
                _lastHistoryContent = historyKey;
                // Chronological, old top / latest bottom. Minute
                // timestamp + speed: previous step's duration and
                // request total at this step's start.
                TimeSpan elapsedNow = _elapsedWatch != null
                    ? _elapsedWatch.Elapsed : TimeSpan.Zero;
                TimeSpan stepSpan = _hasStepStart
                    ? elapsedNow - _lastStepStartElapsed : elapsedNow;
                if (stepSpan < TimeSpan.Zero) stepSpan = TimeSpan.Zero;
                stepMs = (long)stepSpan.TotalMilliseconds;
                totalMs = (long)elapsedNow.TotalMilliseconds;
                _lastStepStartElapsed = elapsedNow;
                _hasStepStart = true;
                string timing = Localization.ActivityLabels.FormatStepTiming(
                    stepSpan, elapsedNow, UiLanguage);
                _activityElapsedMs.Add(totalMs);
                int outOfOrder = ActivityMonitorGuard.FirstOutOfOrder(
                    _activityElapsedMs);
                // Once per generation: after the first inversion
                // every later line also reads out-of-order, and
                // recording each copy floods the monitor.
                if (outOfOrder >= 0 &&
                    _chronologyViolationGen != _executionGeneration)
                {
                    _chronologyViolationGen = _executionGeneration;
                    BugMonitor.RecordStructured("error", "ui",
                        "activity_chronology", "out_of_order",
                        "ui/activity_chronology out_of_order",
                        "index=" + outOfOrder + ";lines=" +
                            _activityElapsedMs.Count,
                        totalMs, null, null, Logger.OfficeVersion,
                        BugMonitor.CurrentTraceId, true);
                }
                _operationHistory.Enqueue(Localization.BidiText.LocalizeDigits(
                    DateTime.Now.ToString("HH:mm:ss",
                        System.Globalization.CultureInfo.InvariantCulture) + " " + timing,
                    Localization.Strings.IsPersian(UiLanguage)) +
                    // Isolate foreign-direction runs (exact tool ids,
                    // sheet targets) so segments never reorder in RTL.
                    " " + Localization.BidiText.ForUi(content,
                        Localization.Strings.IsPersian(UiLanguage)));
                bool activityTrimmed = _operationHistory.Count > 400;
                while (_operationHistory.Count > 400)
                {
                    _operationHistory.Dequeue();
                    _activityTrimmedTotal++;
                    if (_activityElapsedMs.Count > 0)
                        _activityElapsedMs.RemoveAt(0);
                }
                // Preserve an activity selection across the rewrite
                // (appended lines keep indices valid; a trim shifts
                // them, so then the selection is dropped honestly):
                // Ctrl+C copy-wins is useless if the next line wipes
                // what the user just selected.
                int activitySelectionStart = ExecutionHistory.SelectionStart;
                int activitySelectionLength = ExecutionHistory.SelectionLength;
                bool historySelecting = activitySelectionLength > 0;
                bool historyPinned = !historySelecting &&
                    (ExecutionHistory.ExtentHeight <= 0 ||
                     ExecutionHistory.VerticalOffset +
                         ExecutionHistory.ViewportHeight >=
                         ExecutionHistory.ExtentHeight - PinThreshold);
                // Trimmed lines were counted only in the journal;
                // the visible history looked complete. Announce
                // the trim at the top (oldest position, keeping
                // chronological order).
                string activityText =
                    string.Join(Environment.NewLine, _operationHistory);
                if (_activityTrimmedTotal > 0)
                    activityText = string.Format(
                        Localization.Strings.T(
                            "S.Activity.Trimmed", UiLanguage),
                        Localization.BidiText.FormatCount(
                            _activityTrimmedTotal,
                            Localization.Strings.IsPersian(
                                UiLanguage))) +
                        Environment.NewLine + activityText;
                string activitySelectedText =
                    activitySelectionLength > 0 &&
                    activitySelectionStart >= 0 &&
                    activitySelectionStart + activitySelectionLength <=
                        ExecutionHistory.Text.Length
                        ? ExecutionHistory.Text.Substring(
                            activitySelectionStart,
                            activitySelectionLength)
                        : "";
                ExecutionHistory.Text = activityText;
                RestoreActivitySelection(activityText,
                    activitySelectedText, activitySelectionStart,
                    activityTrimmed);
                // Scroll after layout so wrapped lines are measured:
                // clean top-to-bottom flow, newest fully visible,
                // never half-clipped or overlapping.
                int scrollGeneration = generation;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!historyPinned || !_busy ||
                        scrollGeneration != _executionGeneration) return;
                    if (ExecutionHistory.SelectionLength == 0)
                        ExecutionHistory.CaretIndex = ExecutionHistory.Text.Length;
                    else return; // never yank a live selection
                    ExecutionHistory.ScrollToEnd();
                    // One-line (NoWrap) entries: never let the end
                    // scroll hide the start of every line.
                    ExecutionHistory.ScrollToHorizontalOffset(0);
                }), DispatcherPriority.Background);
            }
            // Rendered proof on every new activity line (and first
            // line of a request): flags/counts only, never the line
            // text (sheet names stay in the pane). Ali's bug file
            // proved emission, never that anything was visible.
            string shownKey = "shown|" + generation + "|" +
                _operationHistory.Count + "|" + phase;
            if (shownKey != _lastActivityDisplayKey)
            {
                _lastActivityDisplayKey = shownKey;
                RuntimeDiagnosticJournal.ActivityDisplay(activityId,
                    "shown",
                    "phase=" + phase +
                    ";lines=" + _operationHistory.Count +
                    ";trimmed=" + _activityTrimmedTotal +
                    ";detailsVisible=" +
                        (ExecutionDetails.Visibility == Visibility.Visible) +
                    ";statusRowVisible=" +
                        (ComposerStatusRow.Visibility == Visibility.Visible) +
                    ";headerShown=" + (ExecutionText.Text.Length > 0) +
                    ";userCollapsed=" + _activityUserCollapsed +
                    ";stepMs=" + stepMs + ";totalMs=" + totalMs +
                    ";generation=" + generation);
            }
            // No terminal clear here: while busy, header + elapsed
            // stay visible through per-tool complete/failed phases.
            // ClearExecutionStatus (request end) erases them.
        }

        // ------------------------------------------------ inline confirmation
        // Safe/routine writes confirm inside the composer: summary first,
        // exact details expandable, primary Apply focused, Esc = Cancel.
        // The awaiting executor resumes on Apply/Cancel/Stop — never a
        // silent disappearance (see WorkspaceController.WriteConfirmation).

        public System.Threading.Tasks.Task<bool> ConfirmWriteInline(
            Tools.WritePreview preview, System.Threading.CancellationToken ct)
        {
            var tcs = new System.Threading.Tasks.TaskCompletionSource<bool>();
            int generation = _executionGeneration;
            Action show = () =>
            {
                if (!_busy || generation != _executionGeneration ||
                    preview == null || ct.IsCancellationRequested)
                { tcs.TrySetResult(false); return; }
                CompleteInlineConfirm(false);
                _inlineConfirmPreview = preview;
                _inlineConfirmTcs = tcs;
                RenderInlineConfirm(preview);
                // Confirmation replaces the activity detail so the
                // composer stays compact and never rises over chat.
                ApplyExecutionDetails(false);
                InlineConfirmBorder.Visibility = Visibility.Visible;
                if (ConfirmationRequested != null) ConfirmationRequested();
                _lastOperationPhase = "confirmation_wait";
                _executionOperation = preview.ToolName ?? "";
                ComposerStatusRow.Visibility = Visibility.Visible;
                RenderExecutionStatus();
                // Safe choice focused, like every modal dialog
                // (ui2207): a reflexive Enter/Space must cancel,
                // never approve an unread write.
                InlineConfirmCancel.Focus();
                if (_pinned) QueueScrollToBottom();
            };
            if (Dispatcher.CheckAccess()) show();
            else if (!Dispatcher.HasShutdownStarted)
            {
                try { Dispatcher.BeginInvoke(show); }
                catch (InvalidOperationException) { tcs.TrySetResult(false); }
            }
            else tcs.TrySetResult(false);
            if (ct.CanBeCanceled)
            {
                var registration = ct.Register(() =>
                {
                    // Complete THIS tcs even if show() has not run
                    // yet (CompleteInlineConfirm only acts on the
                    // already-shown one); show() then sees the
                    // cancelled token and never displays.
                    tcs.TrySetResult(false);
                    try { Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (object.ReferenceEquals(_inlineConfirmTcs, tcs))
                            CompleteInlineConfirm(false);
                    })); }
                    catch { }
                });
                tcs.Task.ContinueWith(delegate { registration.Dispose(); });
            }
            return tcs.Task;
        }

        private void RenderInlineConfirm(Tools.WritePreview preview,
            bool preserveExpanded = false)
        {
            // A language switch re-renders the SAME confirm;
            // collapsing details the user expanded to decide
            // forced them to re-open exact details mid-decision.
            bool wasExpanded = preserveExpanded &&
                InlineConfirmDetailsExpander.IsExpanded;
            bool persian = Localization.Strings.IsPersian(UiLanguage);
            string lang = UiLanguage;
            string title = persian && !string.IsNullOrEmpty(preview.TitleFa)
                ? preview.TitleFa
                : !string.IsNullOrEmpty(preview.Title)
                    ? preview.Title
                    : Localization.Strings.T("S.Tools.ConfirmTitle", lang);
            // Strip bidi spoofing before isolating, exactly like the
            // modal dialog: a U+202E in the preview must not render
            // reversed in the confirmation the user approves from.
            InlineConfirmTitle.Text = Localization.BidiText.ForUi(
                Localization.BidiText.StripSpoofingControls(title), persian);
            string summary = persian ? preview.SummaryFa : preview.SummaryEn;
            if (string.IsNullOrEmpty(summary) && preview.Diff != null)
                summary = preview.Diff.SummaryText(persian);
            if (string.IsNullOrEmpty(summary))
                summary = !string.IsNullOrEmpty(preview.TargetLabel)
                    ? preview.TargetLabel : (preview.After ?? "");
            InlineConfirmSummary.Text = Localization.BidiText.ForUi(
                Localization.BidiText.StripSpoofingControls(summary), persian);
            InlineConfirmUndo.Text = Localization.Strings.T(
                Tools.ConfirmationPresentation.IsEvidenceOnly(preview)
                    ? "S.Journal.EvidenceOnlyWarning"
                    : preview.Safety == Tools.WriteSafety.SafeNewSheets
                    ? "S.Dialog.SafeNewSheets" : "S.Tools.UndoDepends", lang);
            // Title/summary/undo ellipsize at narrow pane width:
            // the exact terms the user approves must stay
            // reachable (modal dialog wraps uncapped).
            InlineConfirmTitle.ToolTip = InlineConfirmTitle.Text;
            InlineConfirmSummary.ToolTip = InlineConfirmSummary.Text;
            InlineConfirmUndo.ToolTip = InlineConfirmUndo.Text;
            string details = persian ? preview.DetailsFa : preview.DetailsEn;
            if (string.IsNullOrEmpty(details) && preview.Diff != null)
                details = preview.Diff.ToText(persian);
            if (string.IsNullOrEmpty(details))
                details = Localization.Strings.T("S.Dialog.Before", lang) + " " +
                          (preview.Before ?? "") + "\n" +
                          Localization.Strings.T("S.Dialog.AfterExact", lang) + "\n" +
                          (preview.After ?? "");
            InlineConfirmDetails.Text = Localization.BidiText.ForUi(
                Localization.BidiText.StripSpoofingControls(details), persian);
            // Details direction follows the details text itself, not
            // the UI language (English sheet data in a fa pane).
            InlineConfirmDetails.FlowDirection =
                MarkdownRenderer.DetectFlowDirection(details, persian);
            InlineConfirmDetailsExpander.Header =
                Localization.Strings.T("S.Dialog.Details", lang);
            InlineConfirmDetailsExpander.IsExpanded = wasExpanded;
            InlineConfirmApply.Content =
                Localization.Strings.T("S.Tools.ConfirmApply", lang);
            InlineConfirmCancel.Content =
                Localization.Strings.T("S.Tools.ConfirmCancel", lang);
            // End side is Right in LTR, Left in RTL (physical
            // alignment in XAML kept the buttons on the start side
            // of a Persian pane, away from the reading end).
            InlineConfirmButtons.HorizontalAlignment = persian
                ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        }

        private void CompleteInlineConfirm(bool confirmed)
        {
            var tcs = _inlineConfirmTcs;
            _inlineConfirmTcs = null;
            _inlineConfirmPreview = null;
            // Collapsing the border that holds the focused
            // Apply/Cancel dropped keyboard focus entirely;
            // re-home it like SetBusy/OnTranscript do.
            bool confirmHadFocus =
                InlineConfirmBorder.IsKeyboardFocusWithin;
            bool focusWithin = confirmHadFocus;
            InlineConfirmBorder.Visibility = Visibility.Collapsed;
            if (confirmHadFocus)
            {
                if (InputBox.Visibility == Visibility.Visible)
                    InputBox.Focus();
                else
                    MessagesScroll.Focus();
            }
            if (_busy && !_activityUserCollapsed) ApplyExecutionDetails(true);
            if (focusWithin && !Dispatcher.HasShutdownStarted)
            {
                try
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_busy) ExecutionToggle.Focus();
                        else if (InputBox.Visibility ==
                                 Visibility.Visible)
                            InputBox.Focus();
                    }));
                }
                catch { }
            }
            if (tcs != null) tcs.TrySetResult(confirmed);
        }

        private void OnInlineConfirmApply(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_inline_confirm_apply");
            CompleteInlineConfirm(true);
        }

        private void OnInlineConfirmCancel(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_inline_confirm_cancel");
            CompleteInlineConfirm(false);
        }

        // WorkspaceView forwards pane-wide PreviewKeyDown here:
        // inline confirm can appear while focus sits on Settings/
        // About/top row, where ChatView never saw Escape and the
        // executor waited for timeout (Ctrl+C stop is pane-wide
        // for the same reason).
        internal void HandlePaneEscape(object sender, KeyEventArgs e)
        {
            OnPreviewKeyDown(e);
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            // Escape meant to close an open menu/combo popup
            // must not cancel a pending write confirmation:
            // Preview (tunnel) reaches here before the popup's
            // own Escape handling.
            if (e.Key == Key.Escape && _inlineConfirmTcs != null &&
                EscapeFromOpenPopup(e)) return;
            if (e.Key == Key.Escape && _inlineConfirmTcs != null)
            {
                RuntimeDiagnosticJournal.Ui("on_inline_confirm_escape");
                CompleteInlineConfirm(false);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape &&
                ToolsBorder.Visibility == Visibility.Visible &&
                IsKeyboardFocusWithin)
            {
                RuntimeDiagnosticJournal.Ui("on_tools_escape");
                CloseTools(true);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape &&
                ReviewBorder.Visibility == Visibility.Visible &&
                IsKeyboardFocusWithin)
            {
                RuntimeDiagnosticJournal.Ui("on_review_escape");
                ReviewBorder.Visibility = Visibility.Collapsed;
                InputBox.Focus();
                e.Handled = true;
                return;
            }
            base.OnPreviewKeyDown(e);
        }

        private static bool EscapeFromOpenPopup(KeyEventArgs e)
        {
            var node = e.OriginalSource as DependencyObject;
            while (node != null)
            {
                if (node is ContextMenu) return true;
                var combo = node as ComboBox;
                if (combo != null && combo.IsDropDownOpen)
                    return true;
                node = System.Windows.Media.VisualTreeHelper
                    .GetParent(node);
            }
            return false;
        }

        internal static string TeachingLesson(string phase, string language)
        {
            string key;
            switch (phase)
            {
                case "inspect": key = "S.Execution.Lesson.Inspect"; break;
                case "preview": case "confirmation_wait":
                    key = "S.Execution.Lesson.Preview"; break;
                case "apply": case "stage_execution": case "repair":
                case "deterministic_rescue":
                    key = "S.Execution.Lesson.Apply"; break;
                case "verify": case "stage_verify": case "visual":
                    key = "S.Execution.Lesson.Verify"; break;
                case "incomplete": key = "S.Execution.Lesson.Incomplete"; break;
                case "verified": key = "S.Execution.Lesson.Verified"; break;
                case "complete": key = "S.Execution.Lesson.Complete"; break;
                case "waiting": case "provider_request_sent":
                case "first_token": case "streaming": case "retry":
                case "failover": key = "S.Execution.Lesson.Waiting"; break;
                case "preparing": case "processing": case "context_read":
                case "skill_load": case "provider_resolved":
                case "tool_call_received": case "plan_compile":
                case "skill_loaded_waiting_build":
                    key = "S.Execution.Lesson.Processing"; break;
                case "timeout": case "failed":
                    key = "S.Execution.Lesson.Failed"; break;
                case "cancelled": key = "S.Execution.Lesson.Cancelled"; break;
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

        private bool _statusIsError;

        // Status text is often provider/error data: strip bidi
        // spoofing controls and isolate mixed fa/en runs, exactly
        // like activity lines; raw text rendered reversed/spoofed.
        private string StatusDisplayText(string message)
        {
            return Localization.BidiText.ForUi(
                Localization.BidiText.StripSpoofingControls(message ?? ""),
                Localization.Strings.IsPersian(UiLanguage));
        }

        public void SetStatus(string message)
        {
            _statusIsError = false;
            System.Windows.Automation.AutomationProperties.SetLiveSetting(
                StatusText, System.Windows.Automation.AutomationLiveSetting.Polite);
            StatusText.Text = StatusDisplayText(message);
            StatusText.ToolTip = string.IsNullOrEmpty(message) ? null : StatusText.Text;
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "B.ForegroundDim");
            // Overlay inside the composer frame (no layout row): the
            // composer/chat must not jump up for "Settings saved".
            // Dismissing (or clearing) the status collapses the
            // border holding the focused close button.
            bool statusHadFocus = string.IsNullOrEmpty(message) &&
                StatusBorder.IsKeyboardFocusWithin;
            StatusBorder.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
            if (statusHadFocus)
            {
                if (InputBox.Visibility == Visibility.Visible)
                    InputBox.Focus();
                else MessagesScroll.Focus();
            }
            if (_statusTimer != null) { _statusTimer.Stop(); _statusTimer = null; }
            if (!string.IsNullOrEmpty(message))
            {
                _statusTimer = new DispatcherTimer
                { Interval = TimeSpan.FromSeconds(4) };
                _statusTimer.Tick += (s, e) =>
                {
                    if (_statusTimer != null) { _statusTimer.Stop(); _statusTimer = null; }
                    // The 4s timer collapses the border even while
                    // the user has merely tabbed onto its close
                    // button: never strand that focus.
                    bool timerStatusHadFocus =
                        StatusBorder.IsKeyboardFocusWithin;
                    StatusBorder.Visibility = Visibility.Collapsed;
                    StatusText.Text = "";
                    if (timerStatusHadFocus)
                    {
                        if (InputBox.Visibility == Visibility.Visible)
                            InputBox.Focus();
                        else MessagesScroll.Focus();
                    }
                };
                _statusTimer.Start();
            }
        }

        public void ShowError(string message)
        {
            if (string.IsNullOrEmpty(message)) { SetStatus(""); return; }
            System.Windows.Automation.AutomationProperties.SetLiveSetting(
                StatusText, System.Windows.Automation.AutomationLiveSetting.Assertive);
            _statusIsError = true;
            if (_statusTimer != null) { _statusTimer.Stop(); _statusTimer = null; }
            StatusText.Text = StatusDisplayText(message);
            StatusText.ToolTip = StatusText.Text;
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "B.Danger");
            StatusBorder.Visibility = Visibility.Visible;
            if (_pinned) QueueScrollToBottom();
        }

        private void OnStatusClose(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_status_close");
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
                        // 56x40 preview: never decode a 24 MP image
                        // full-size (~96 MB) for a thumbnail.
                        bmp.DecodePixelWidth = 112;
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
                // Release the decoded bitmap, not just the border:
                // the retained thumbnail outlived remove/send.
                PendingImage.Source = null;
                // Removing the image collapses the strip holding
                // the focused remove button.
                bool pendingHadFocus =
                    PendingImageBorder.IsKeyboardFocusWithin;
                PendingImageBorder.Visibility = Visibility.Collapsed;
                if (pendingHadFocus)
                {
                    if (InputBox.Visibility == Visibility.Visible)
                        InputBox.Focus();
                    else MessagesScroll.Focus();
                }
            }
            if (_pinned) QueueScrollToBottom();
        }

        private void OnRemovePendingImage(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_remove_pending_image");
            SetPendingImage(null);
        }

        public void CancelPending()
        {
            if (_controller != null) _controller.StopStreaming();
        }

        // ------------------------------------------------------------- events

        private void OnSend(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_send");
            Send();
        }

        private void RequestStop()
        {
            RuntimeDiagnosticJournal.Ui("ctrl_c_stop");
            // Instant visual stop: the pane must react in the same
            // click, not only when the provider/tool unwinds (Ali:
            // Stop did nothing). Header switches to Stopping, the
            // button disables against double-clicks, then the real
            // cancellation runs; SetBusy(false) restores Stop.
            _stopRequested = true;
            if (_busy && _stopWatch == null)
                _stopWatch = System.Diagnostics.Stopwatch.StartNew();
            RenderExecutionStatus();
            if (_controller != null) _controller.StopStreaming();
        }


        // Menu-safe chat title: strip bidi spoofing (the delete
        // confirmation names this text), cap length surrogate-safe
        // so one huge first message cannot widen/freeze the menu.
        private static string MenuChatTitle(string title, string untitled)
        {
            string t = Localization.BidiText.StripSpoofingControls(
                string.IsNullOrWhiteSpace(title) ? untitled : title.Trim());
            // A title of only invisible marks / ZWNJ / ZWJ is not
            // whitespace, so it passed the check above and then
            // stripped to a blank row (and a delete confirmation
            // naming nothing): fall back to Untitled after strip.
            if (string.IsNullOrWhiteSpace(t.Trim(' ', '\u200C', '\u200D')))
                t = untitled;
            if (t.Length > 120)
                t = t.Substring(0,
                    char.IsHighSurrogate(t[119]) ? 119 : 120) + "…";
            return t;
        }

        // One chunk of chat menu rows (open or delete) appended to
        // parent; sessions[start..start+count) in stored order.
        private void AddChatMenuChunk(MenuItem parent,
            List<Storage.ChatSession> sessions, int start, int count,
            bool deleteMode)
        {
            bool persianMenu = Localization.Strings.IsPersian(UiLanguage);
            string untitled = Localization.Strings.T(
                "S.Chat.Untitled", UiLanguage);
            foreach (var session in sessions.Skip(start).Take(count))
            {
                string title = MenuChatTitle(session.Title, untitled);
                // Invariant Gregorian stamp (a fa-IR Windows locale
                // would otherwise render a Jalali year), digits in
                // the UI language, title bidi-isolated from the date.
                // Same disambiguation in the delete list: duplicate
                // titles (derived from first messages) were
                // indistinguishable and the confirmation named
                // nothing.
                string when = Localization.BidiText.LocalizeDigits(
                    session.UpdatedUtc.ToLocalTime().ToString(
                        "yyyy-MM-dd HH:mm",
                        System.Globalization.CultureInfo.InvariantCulture),
                    persianMenu);
                string header = Localization.BidiText.ForUi(title, persianMenu) +
                                "  \u00b7  " + when;
                var item = new MenuItem
                {
                    Header = header,
                    Tag = session.Id,
                    IsChecked = _controller != null &&
                                session.Id == _controller.CurrentSessionId,
                    ToolTip = Localization.BidiText.ForUi(title, persianMenu)
                };
                if (deleteMode)
                {
                    item.Click += (s2, e2) =>
                    {
                        RuntimeDiagnosticJournal.Ui("on_delete_chat");
                        if (_controller == null || _busy) return;
                        // Destructive: confirm like Clear/ClearAll
                        // (a single stray click used to delete a
                        // chat), naming the exact chat.
                        if (!Dialogs.OmnixDialogs.ConfirmDestructive(
                            "S.Chat.DeleteChat", "S.Chat.DeleteChat",
                            header)) return;
                        _controller.DeleteChat(
                            (string)((MenuItem)s2).Tag);
                    };
                }
                else
                {
                    item.Click += (s2, e2) =>
                    {
                        RuntimeDiagnosticJournal.Ui("on_open_chat");
                        if (_controller != null)
                            _controller.OpenChat(
                                (string)((MenuItem)s2).Tag);
                    };
                }
                parent.Items.Add(item);
            }
        }

        // Chats past the first chunk: one submenu per chunk,
        // labelled with its 1-based range, rows built only when
        // first opened so the initial menu stays bounded.
        private void AddChatOverflowChunks(MenuItem parent,
            List<Storage.ChatSession> sessions, int chunkSize,
            bool deleteMode)
        {
            bool persianMenu = Localization.Strings.IsPersian(UiLanguage);
            for (int start = chunkSize; start < sessions.Count;
                 start += chunkSize)
            {
                int chunkStart = start;
                int chunkEnd = Math.Min(sessions.Count,
                    start + chunkSize);
                var chunkMenu = new MenuItem
                {
                    Header = string.Format(
                        Localization.Strings.T(
                            "S.Chat.ChatsMoreMenu", UiLanguage),
                        Localization.BidiText.FormatCount(
                            chunkStart + 1, persianMenu),
                        Localization.BidiText.FormatCount(
                            chunkEnd, persianMenu))
                };
                // Placeholder so the submenu arrow exists;
                // replaced on first open.
                chunkMenu.Items.Add(new MenuItem { IsEnabled = false });
                bool built = false;
                chunkMenu.SubmenuOpened += (s2, e2) =>
                {
                    if (built) return;
                    built = true;
                    chunkMenu.Items.Clear();
                    AddChatMenuChunk(chunkMenu, sessions, chunkStart,
                        chunkSize, deleteMode);
                };
                parent.Items.Add(chunkMenu);
            }
        }

        private void OnAllChatsOpened(object sender, RoutedEventArgs e)
        {
            // SubmenuOpened is a routed (bubbling) event: opening
            // the Delete or overflow child submenu re-entered
            // this handler, which cleared and rebuilt the whole
            // menu and destroyed the submenu being opened.
            // Only All chats' own opening rebuilds.
            var source = e.OriginalSource as MenuItem;
            if (source != null &&
                source.Name != "AllChatsMenuItem") return;
            // AllChatsMenuItem lives in the resource ContextMenu, so
            // markup compilation generates NO code-behind field for
            // it (same rule FindActionsItem documents); referencing
            // it as a field is a Windows-only CS0103 that broke the
            // whole Build+package/installer CI. Resolve by name.
            var allChats = FindActionsItem("AllChatsMenuItem");
            if (allChats == null) return;
            allChats.Items.Clear();
            var sessions = _controller != null
                ? _controller.ChatSessions()
                : new System.Collections.Generic.List<Storage.ChatSession>();
            if (sessions == null)
            {
                // Load failure is not an empty history (see
                // WorkspaceController.ChatSessions).
                allChats.Items.Add(new MenuItem
                {
                    Header = Localization.Strings.T(
                        "S.Chat.LoadFailed", UiLanguage),
                    IsEnabled = false
                });
                return;
            }
            if (sessions.Count == 0)
            {
                allChats.Items.Add(new MenuItem
                {
                    Header = Localization.Strings.T("S.Chat.NoChats", UiLanguage),
                    IsEnabled = false
                });
                return;
            }
            // Bounded menus (open + delete): thousands of stored
            // chats built thousands of MenuItems twice and froze
            // the pane. First chunk renders now; later chunks are
            // lazily built submenus, so chats past the cap stay
            // reachable for open AND delete instead of a dead
            // count row.
            const int MaxChatMenuItems = 200;
            AddChatMenuChunk(allChats, sessions, 0,
                MaxChatMenuItems, false);
            AddChatOverflowChunks(allChats, sessions,
                MaxChatMenuItems, false);
            allChats.Items.Add(new Separator());
            var deleteMenu = new MenuItem
            {
                Header = Localization.Strings.T("S.Chat.DeleteChat", UiLanguage)
            };
            AddChatMenuChunk(deleteMenu, sessions, 0,
                MaxChatMenuItems, true);
            AddChatOverflowChunks(deleteMenu, sessions,
                MaxChatMenuItems, true);
            allChats.Items.Add(deleteMenu);
            var clearAll = new MenuItem
            {
                Header = Localization.Strings.T("S.Chat.ClearAllChats", UiLanguage)
            };
            clearAll.Click += (s2, e2) =>
            {
                RuntimeDiagnosticJournal.Ui("on_clear_all_chats");
                if (_controller == null || _busy) return;
                if (!Dialogs.OmnixDialogs.ConfirmDestructive(
                        "S.Chat.ClearAllChats", "S.Chat.ClearAllChats")) return;
                _controller.ClearAllChats();
            };
            allChats.Items.Add(clearAll);
        }

        private void OnNewChat(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_new_chat");
            if (_controller != null) _controller.NewChat();
        }

        private void OnTranscript(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_transcript");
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
            UpdateEmptyHero();
            UpdateJumpButton();
        }

        private void OnImportText(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_import_text");
            // Busy: InputBox is collapsed; importing appended
            // invisible text and Focus() on a collapsed element
            // lost keyboard focus for the running request.
            if (_busy) { SetStatus(Localization.Strings.T("S.Review.Busy")); return; }
            var picker = new Microsoft.Win32.OpenFileDialog { Title = Localization.Strings.T("S.Chat.ImportTxt", UiLanguage), Filter = Localization.Strings.T("S.Chat.TextFiles", UiLanguage) + " (*.txt)|*.txt", Multiselect = false };
            if (picker.ShowDialog() != true)
            {
                RuntimeDiagnosticJournal.Ui("import_text_outcome",
                    "outcome=cancelled");
                return;
            }
            try
            {
                if (new System.IO.FileInfo(picker.FileName).Length > 262144)
                {
                    RuntimeDiagnosticJournal.Ui("import_text_outcome",
                        "outcome=too_large");
                    ShowError(Localization.Strings.T("S.Chat.ImportTooLarge")); return;
                }
                // Bounded byte read + shared decoder: UTF-8/UTF-16/UTF-32
                // BOMs and legacy ANSI (windows-1256 Persian) all import;
                // strict UTF-8 rejected the ANSI file outright. The cap
                // is re-checked on the bytes actually read, so a file
                // growing after the length check cannot slip past it.
                byte[] raw;
                using (var stream = new System.IO.FileStream(picker.FileName,
                           System.IO.FileMode.Open, System.IO.FileAccess.Read,
                           System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete))
                using (var ms = new System.IO.MemoryStream())
                {
                    var buffer = new byte[8192];
                    int read;
                    while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (ms.Length + read > 262144)
                    {
                        RuntimeDiagnosticJournal.Ui("import_text_outcome",
                            "outcome=too_large");
                        ShowError(Localization.Strings.T("S.Chat.ImportTooLarge")); return;
                    }
                        ms.Write(buffer, 0, read);
                    }
                    raw = ms.ToArray();
                }
                string content = OMNIX.Core.Util.TextFileDecoder.Decode(raw);
                if (content == null)
                {
                    RuntimeDiagnosticJournal.Ui("import_text_outcome",
                        "outcome=unreadable");
                    ShowError(Localization.Strings.T("S.Chat.ImportUnreadable")); return;
                }
                // Separator so imported text cannot fuse with the draft's
                // last word; caret lands after the import. The
                // separator counts toward the cap: exact-boundary
                // imports reported success, then Send rejected the
                // over-cap draft.
                bool needsSeparator = InputBox.Text.Length > 0
                    && !InputBox.Text.EndsWith("\n", StringComparison.Ordinal);
                if (InputBox.Text.Length + content.Length +
                        (needsSeparator
                            ? Environment.NewLine.Length : 0) > 65536)
                {
                    RuntimeDiagnosticJournal.Ui("import_text_outcome",
                        "outcome=too_long");
                    ShowError(Localization.Strings.T("S.Chat.ImportTooLong")); return;
                }
                if (needsSeparator)
                    InputBox.AppendText(Environment.NewLine);
                InputBox.AppendText(content);
                InputBox.CaretIndex = InputBox.Text.Length;
                InputBox.Focus();
                RuntimeDiagnosticJournal.Ui("import_text_outcome",
                    "outcome=imported;chars=" + content.Length);
            }
            catch (Exception ex)
            {
                Logger.Error("ui", "Import text failed", ex);
                RuntimeDiagnosticJournal.Ui("import_text_outcome",
                    "outcome=unreadable;type=" + ex.GetType().Name);
                ShowError(Localization.Strings.T("S.Chat.ImportUnreadable"));
            }
        }

        private void OnCopy(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_copy");
            if (_controller != null) _controller.CopyConversation();
        }

        private void OnRetry(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_retry");
            if (_controller != null) _controller.RetryLast();
        }

        private void OnClear(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_clear");
            if (_controller == null || _busy) return;
            // Clear deletes the stored history for this document; a
            // single menu click next to Retry must not do that silently.
            if (!Dialogs.OmnixDialogs.ConfirmDestructive(
                    "S.Chat.Clear", "S.Chat.Clear")) return;
            _controller.ClearChat();
        }

        private void OnAttachFromDocument(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_attach_from_document");
            if (_controller != null) _controller.AttachImageFromDocument();
        }

        private void OnUploadImage(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_upload_image");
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
                // Enter-send had no click particle: Ali's file shows
                // requests starting with no on_send before them.
                RuntimeDiagnosticJournal.Ui("on_send_enter");
                Send();
            }
        }

        private void OnInputPasting(object sender,
            System.Windows.DataObjectPastingEventArgs e)
        {
            try
            {
                string pasted = e.DataObject.GetData(
                    System.Windows.DataFormats.UnicodeText) as string;
                if (pasted == null)
                    pasted = e.DataObject.GetData(
                        System.Windows.DataFormats.Text) as string;
                if (pasted == null) return;
                // The selection being replaced frees its length:
                // ignoring it warned "too long" for pastes that
                // fit exactly. WPF then truncates silently at
                // MaxLength, so say how many chars were cut.
                int kept = InputBox.Text.Length -
                    InputBox.SelectionLength;
                int dropped = kept + pasted.Length - 65536;
                if (dropped > 0)
                    ShowError(string.Format(
                        Localization.Strings.T(
                            "S.Chat.PasteTruncated", UiLanguage),
                        Localization.BidiText.FormatCount(dropped,
                            Localization.Strings.IsPersian(UiLanguage))));
            }
            catch { /* clipboard shape probe must never break paste */ }
        }

        private void OnInputTextChanged(object sender, TextChangedEventArgs e)
        {
            // Draft direction follows its first strong character, so typing English
            // in a Persian UI (or Persian in an English UI) aligns naturally.
            // Strong letters only: Persian digits/punctuation alone must
            // not flip the draft; no strong letter = inherit UI language.
            bool? rtl = Localization.TextDirection.FirstStrongIsRtlProse(InputBox.Text);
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
