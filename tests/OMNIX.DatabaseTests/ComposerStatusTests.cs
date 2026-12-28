using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;
using OMNIX.Core.Ui;

// Composer-status / inline-confirm / live-build lane (Ali's real-Excel
// photos): waiting status was a giant top card, Speed showed Slow, the
// shop preview was a modal text wall, and Apply once disappeared with
// nothing built. Status/Speed/Steps/confirmation now live only inside
// the bottom composer frame; safe new-sheet builds confirm inline and
// then stage visibly; destructive writes stay explicit-modal.
internal static class ComposerStatusTests
{

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln"))) return dir.FullName;
            dir = dir.Parent;
        }
        string cwd = Directory.GetCurrentDirectory();
        return File.Exists(Path.Combine(cwd, "OMNIX.sln")) ? cwd : null;
    }

    private static string Read(string root, string relative)
    {
        string path = Path.Combine(root,
            relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    private static string Between(string text, string start, string end)
    {
        int from = text.IndexOf(start, StringComparison.Ordinal);
        if (from < 0) return string.Empty;
        int to = text.IndexOf(end, from, StringComparison.Ordinal);
        return to < 0 ? text.Substring(from) : text.Substring(from, to - from);
    }

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "composer-status: repo root located");
        if (root == null) return;
        string xaml = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml");
        string code = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string controller = Read(root, "src/OMNIX.Core/Ui/WorkspaceController.cs");
        string executor = Read(root, "src/OMNIX.Core/Tools/ToolExecutor.cs");
        string gateway = Read(root, "src/OMNIX.Core/AiGateway/AiGateway.cs");
        string dialogs = Read(root, "src/OMNIX.Core/Ui/Dialogs/OmnixDialogs.cs");
        string bubble = Read(root, "src/OMNIX.Core/Ui/ChatBubble.cs");
        string en = Read(root, "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root, "src/OMNIX.Core/Localization/Strings-fa.xml");

        string composer = Between(xaml, "x:Name=\"ComposerFrame\"",
            "<!-- Context strip:");
        string beforeMessages = Between(xaml, "<Grid>",
            "x:Name=\"MessagesScroll\"");

        // --- no top/floating card; everything inside composer frame ---
        check(!xaml.Contains("ExecutionBorder") && !code.Contains("ExecutionBorder"),
            "composer-status: top execution card gone");
        check(!beforeMessages.Contains("ExecutionText") &&
              !beforeMessages.Contains("SpeedButton") &&
              !beforeMessages.Contains("StatusBorder"),
            "composer-status: no status above messages");
        check(composer.Contains("ComposerStatusRow") &&
              composer.Contains("ExecutionElapsed") &&
              composer.Contains("ExecutionText") &&
              !composer.Contains("SpeedButton") &&
              !code.Contains("OnSpeedCycle") &&
              composer.Contains("ExecutionToggle") &&
              composer.Contains("ExecutionHistory") &&
              composer.Contains("StatusBorder") &&
              composer.Contains("InlineConfirmBorder") &&
              composer.Contains("ModeMenuButton") &&
              composer.Contains("SendButton") &&
              !composer.Contains("StopButton"),
            "composer-status: status/steps/confirm/stop inside composer, no speed selector");
        check(!xaml.Contains("SpeedBox") && !xaml.Contains("StepsExpander") &&
              !code.Contains("ActualHeight >= 520"),
            "composer-status: speed popup, double collapse, auto-expand gone");
        check(composer.Contains("Visibility=\"Collapsed\"") &&
              code.Contains("ApplyExecutionDetails(false)"),
            "composer-status: steps collapsed by default");
        check(code.Contains("ExecutionToggle.Content = expanded ?") &&
              code.Contains("S.Chat.Steps"),
            "composer-status: activity toggle arrow only, no Steps text");
        string[] teachingPhases = {
            "inspect","preview","confirmation_wait","apply","stage_execution",
            "repair","verify","stage_verify","visual","incomplete","verified",
            "complete","waiting","provider_request_sent","first_token",
            "streaming","retry","failover","preparing","processing",
            "context_read","skill_load","provider_resolved",
            "tool_call_received","plan_compile","timeout","failed","cancelled" };
        foreach (string phase in teachingPhases)
            check(code.Contains("\"" + phase + "\"") &&
                  (en.Contains("S.Execution.Lesson.") && fa.Contains("S.Execution.Lesson.")),
                "composer-status: teaching phase wired " + phase);
        check(composer.IndexOf("ExecutionLesson", StringComparison.Ordinal) <
              composer.IndexOf("ExecutionDetails", StringComparison.Ordinal) &&
              !code.Contains("teaching && ExecutionDetails.Visibility"),
            "composer-status: teaching lesson visible outside collapsed steps");
        // Ali: speed selector out of composer (Settings/model tool
        // chooses pace); while working bottom shows compact
        // thinking/to-do/activity + Stop + the mode selector (mode
        // tightening must stay reachable mid-run), composer never rises.
        check(code.Contains("InputBox.Visibility = busy") &&
              code.Contains("ModeMenuButton.Visibility = Visibility.Visible") &&
              code.Contains("AttachMenuButton.Visibility = busy") &&
              xaml.Contains("MaxHeight=\"72\"") &&
              code.Contains("Math.Min(248, ActualHeight * 0.36)") &&
              code.Contains("ApplyExecutionDetails(false);\n                InlineConfirmBorder.Visibility"),
            "composer-status: busy bottom only activity summary + Stop, compact");
        check(composer.Contains("B.Danger") &&
              composer.Contains("FontWeight=\"Bold\""),
            "composer-status: Stop prominent while busy");

        // --- elapsed / provider / still-waiting ---
        check(code.Contains("DispatcherTimer") &&
              code.Contains("Stopwatch.StartNew()") &&
              code.Contains("StopElapsedTimer()") &&
              code.Contains("SetExecutionProvider"),
            "composer-status: elapsed timer + provider row wired");
        check(executor.Contains("ProviderProgress") &&
              gateway.Contains("ReportProvider(") &&
              controller.Contains("SetExecutionProvider(providerName, model)"),
            "composer-status: resolved provider/model plumbing");
        check(ExecutionSpeed.FormatElapsed(TimeSpan.Zero) == "0:00" &&
              ExecutionSpeed.FormatElapsed(TimeSpan.FromSeconds(65)) == "1:05" &&
              ExecutionSpeed.FormatElapsed(TimeSpan.FromSeconds(3723)) == "1:02:03",
            "composer-status: elapsed format");
        // Elapsed is monotonic from request start: terminal->repair
        // phase changes pause the heartbeat but never zero the watch;
        // only a new request (SetBusy true) resets it.
        check(code.Contains("StopElapsedTimer(clearWatch: false)") &&
              code.Contains("if (_elapsedWatch == null)") &&
              code.Contains("_elapsedWatch = null;") &&
              !code.Contains("restarts it above"),
            "composer-status: elapsed never restarts mid-request");
        // Status ("Settings saved") overlays the composer frame: no
        // layout row, so composer/chat never jump up; auto-dismisses.
        check(xaml.Contains("x:Name=\"StatusBorder\" Grid.Row=\"0\" Grid.RowSpan=\"7\"") &&
              xaml.Contains("Panel.ZIndex=\"5\"") &&
              code.Contains("_statusTimer") &&
              xaml.Contains("MaxHeight=\"72\"") &&
              xaml.Contains("MaxHeight=\"34\""),
            "composer-status: status overlay + capped composer growth");
        // Compact Send/mode toolbar (~0.5cm shorter) and Persian
        // line-height that does not clip glyphs/descenders.
        // Exact compact values: attach/model/send 20, mode 18
        // (smaller than peers per Ali), Persian line height kept.
        check(xaml.Contains("MinHeight=\"20\"") &&
              xaml.Contains("MinHeight=\"18\"") &&
              !xaml.Contains("MinHeight=\"22\"") &&
              bubble.Contains("BodyLineHeight = 27.0") &&
              xaml.Contains("LineHeight=\"27\""),
            "composer-status: compact controls + Persian line height");
        string workspace = Read(root,
            "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml");
        // Compact high header (20, padding 4,0/5,0) with readable
        // 12.5 fa/en letters: smaller bar, bigger letters (Ali).
        check(workspace.Contains("Padding=\"4,0\"") &&
              workspace.Contains("Value=\"12.5\"") &&
              workspace.Contains("FontSize=\"12.5\"") &&
              workspace.Contains("MinHeight=\"20\"") &&
              workspace.Contains("Padding=\"5,0\""),
            "composer-status: header high, bigger readable fa/en font");
        check(bubble.Contains("Background = Brushes.Transparent") &&
              bubble.Contains("ApplyLineTint") &&
              bubble.Contains("TextElement.BackgroundProperty") &&
              !bubble.Contains("SetResourceReference(BackgroundProperty, \"B.BubbleUser\")"),
            "composer-status: messages per-line tint, no full card");
        // Ali photo: no You header/copy icon on user message; tiny
        // time at bottom, click text copies, assistant label stays.
        check(!bubble.Contains("S.Chat.You") &&
              !bubble.Contains("CopyMessageButton") &&
              bubble.Contains("OMNIX.UserMessageTime") &&
              bubble.Contains("FontSize = 11") &&
              bubble.Contains("OnBodyClicked") &&
              bubble.Contains("Clipboard.SetText(_rawText)") &&
              bubble.Contains("S.Chat.Assistant") &&
              bubble.Contains("Arial, Tahoma"),
            "composer-status: user message no You/copy icon, click copies");
        string darkTheme = Read(root, "src/OMNIX.Core/Theming/Themes/Dark.xaml");
        string lightTheme = Read(root, "src/OMNIX.Core/Theming/Themes/Light.xaml");
        check(darkTheme.Contains("#0066CC") && lightTheme.Contains("#0066CC") &&
              darkTheme.Contains("C.BubbleAi\">#000000<") &&
              lightTheme.Contains("C.BubbleAi\">#FFFFFF<") &&
              !darkTheme.Contains("C.BubbleUser\">#6542D6"),
            "composer-status: softer harmonious message colours");
        check(xaml.Contains("x:Name=\"JumpToBottomButton\"") &&
              xaml.Contains("HorizontalAlignment=\"Right\"") &&
              xaml.Contains("Property=\"Width\" Value=\"28\"") &&
              code.Contains("JumpToBottomButton.Content = \"↓\";"),
            "composer-status: jump button tiny at right, arrow only");
        check(xaml.Contains("CompactContextMenuStyle") &&
              xaml.Contains("VerticalScrollBarVisibility=\"Auto\"") &&
              xaml.Contains("CompactMenuItemStyle") &&
              xaml.Contains("Property=\"MaxHeight\" Value=\"380\""),
            "composer-status: hamburger menu real scrollbar, no white gutter");
        // Ali photo: Skill/Pane submenu items invisible white-on-white
        // until hover, hover blackened. Root cause: MenuItem template
        // had no PART_Popup, so WPF used the default white submenu
        // with inherited white text. Themed popup + state colours:
        // normal Foreground/Surface, hover+open AccentForeground/
        // Accent, checked BubbleUserForeground/BubbleUser, disabled
        // ForegroundDim/Surface — all contrast-gated pairs.
        check(xaml.Contains("x:Name=\"PART_Popup\"") &&
              xaml.Contains("x:Name=\"SubmenuBorder\"") &&
              xaml.Contains("IsSubmenuOpen, RelativeSource=") &&
              xaml.Contains("TextElement.Foreground=\"{DynamicResource B.Foreground}\"") &&
              xaml.Contains("Property=\"IsSubmenuOpen\" Value=\"True\"") &&
              xaml.Contains("B.BubbleUserForeground") &&
              xaml.Contains("B.ForegroundDim"),
            "composer-status: submenu themed, visible normal/hover/checked/disabled");
        string workspaceCode = Read(root,
            "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml.cs");
        check(xaml.Contains("ToolTipService.Placement\" Value=\"Right\"") &&
              workspaceCode.Contains("CapMenuHeight(menu)") &&
              workspaceCode.Contains("Math.Max(80, Math.Min(380, available))"),
            "composer-status: menu fits/scrolls in pane, tooltip not cut at bottom");
        // Ali: chat background completely black; fa/en chat letters
        // bigger, precise, organized (were too small).
        check(darkTheme.Contains("C.Background\">#000000") &&
              bubble.Contains("BodyFontSize = 15.5") &&
              xaml.Contains("FontSize=\"15.5\" LineHeight=\"27\""),
            "composer-status: black chat background, bigger chat letters");
        // Ali photo 2026-12-21: "Still waiting for the provider..."
        // guidance must not exist at all; activity box shows only
        // exact section/tool/stage lines, deduped, scrolling cleanly.
        check(!en.Contains("StillWaiting") && !fa.Contains("StillWaiting") &&
              !code.Contains("StillWaiting") && !xaml.Contains("StillWaiting"),
            "composer-status: still-waiting text completely removed");
        check(composer.Contains("MaxHeight=\"120\"") &&
              composer.Contains("Block.LineHeight=\"16\"") &&
              code.Contains("historyKey != _lastHistoryContent") &&
              code.Contains("DispatcherPriority.Background") &&
              code.Contains("ExecutionHistory.ScrollToEnd()"),
            "composer-status: activity scrolls clean, deduped, newest visible");

        check(code.Contains("S.Execution.Phase.Waiting") &&
              xaml.Contains("x:Name=\"ExecutionElapsed\" Grid.Column=\"0\" FontSize=\"12\"") &&
              code.Contains("ExecutionToggle.Content = expanded ? \"▾\"") &&
              code.Contains("string.Join(Environment.NewLine, _operationHistory)") &&
              code.Contains("ExecutionHistory.ScrollToEnd()"),
            "activity: only Waiting label, old top latest bottom downward");
        // Root audit: the check above only proved the Waiting key
        // exists, so the header silently appended
        // " · <operation> · Ctrl+C" while every test stayed green
        // (the exact-text assertion lived only in the Windows
        // harness). Pin the RenderExecutionStatus assignment
        // itself: header is exactly the localized Waiting label,
        // with no operation/provider/model/Ctrl+C suffix possible.
        string renderStatus = Between(code,
            "private void RenderExecutionStatus()",
            "public void ShowOperation");
        check(renderStatus.Contains(
                  "\"S.Execution.Phase.Waiting\", UiLanguage);") &&
              !renderStatus.Contains("\" · Ctrl+C\"") &&
              !renderStatus.Contains("_executionOperation") &&
              !renderStatus.Contains("_executionProviderLabel") &&
              !renderStatus.Contains("\" · \"") &&
              !renderStatus.Contains("ActivityLabels.Localize") &&
              !code.Contains("ExecutionText.Text +=") &&
              code.Split(new[] { "ExecutionText.Text =" },
                  StringSplitOptions.None).Length == 4,
            "activity: header exactly Waiting for model, no suffix");
        check(en.Contains(
                  "S.Execution.Phase.Waiting\">Waiting for model<") &&
              fa.Contains(
                  "S.Execution.Phase.Waiting\">انتظار مدل<"),
            "activity: Waiting header exact fa/en wording");
        // Operation detail is not lost: it stays in the
        // chronological history lines below the header.
        check(code.Contains("string rawOperation = _executionOperation;") &&
              code.Contains("Localization.ActivityLabels.Localize(") &&
              code.Contains("_operationHistory.Enqueue("),
            "activity: operation detail in history lines, not header");
        check(code.Contains("SelectionAutoScrollTick") &&
              code.Contains("MessagesScroll.ScrollToVerticalOffset") &&
              code.Contains("ConversationBox.ScrollToVerticalOffset") &&
              code.Contains("_selectionRangeMode") &&
              code.Contains("Clipboard.SetText(string.Join") &&
              bubble.Contains("SetRangeSelected"),
            "chat: drag selection auto-scrolls beyond viewport across messages, Ctrl+C copies range");
        check(code.Contains("MessagesScroll.PreviewKeyDown += OnSelectionKeyDown") &&
              !code.Contains("\n            PreviewKeyDown += OnSelectionKeyDown") &&
              code.Contains("Keyboard.Modifiers != ModifierKeys.Control") &&
              code.Contains("InputBox.IsKeyboardFocusWithin") &&
              code.Contains("InputBox.GotKeyboardFocus") &&
              code.Contains("ClearRangeSelection();\n            _allTurns"),
            "chat: Ctrl+C in composer copies draft, never stale bubble range");

        // --- UI/I18N bug hunt 18:07: top row, persistence, focus ---
        string wsXaml2 = Read(root, "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml");
        string wsCode2 = Read(root, "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml.cs");
        string settingsXaml2 = Read(root, "src/OMNIX.Core/Ui/Views/SettingsView.xaml");
        string settingsCode2 = Read(root, "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
        check(!wsXaml2.Contains("ThemeToggleButton") &&
              !wsXaml2.Contains("PaneDefaultButton") &&
              xaml.Contains("OnMenuToggleTheme") &&
              xaml.Contains("OnMenuPaneDefault") &&
              wsXaml2.Contains("Grid.Column=\"3\""),
            "ui-hunt: top row only Chat/Templates/Settings/menu, theme+default in menu, menu never pushed off");
        check(code.Contains("InputBox.SelectionLength > 0") &&
              code.Contains("ConversationBox.Selection.IsEmpty") &&
              code.Contains("ExecutionHistory.SelectionLength > 0"),
            "ui-hunt: Ctrl+C copies selected draft/transcript/history, never stops instead");
        check(code.Contains("_selectionDragging = false;\n                if (_selectionScrollTimer"),
            "ui-hunt: drag released outside pane clears stale selection drag");
        check(code.Contains("historyPinned") && code.Contains("historySelecting"),
            "ui-hunt: activity history follows newest only when pinned, selection kept");
        check(code.Contains("InputBox.IsKeyboardFocused") &&
              code.Contains("ExecutionToggle.Focus()"),
            "ui-hunt: busy focus lands on activity toggle, not lost with collapsed input");
        check(settingsXaml2.Contains("SetToggle") &&
              settingsXaml2.Contains("Style=\"{StaticResource SetToggle}\""),
            "ui-hunt: API key eye themed, checked state visible on black pane");
        check(settingsCode2.Contains("SavePendingEdits") &&
              wsCode2.Contains("SavePendingSettings()") &&
              settingsCode2.Contains("keepCatalog"),
            "ui-hunt: settings edits + detected models survive tab switch");
        check(settingsCode2.Contains("TextTrimming.CharacterEllipsis") &&
              settingsXaml2.Contains("HorizontalScrollBarVisibility=\"Disabled\""),
            "ui-hunt: long model names ellipsize in pane, no horizontal scroll");
        check(composer.Contains("x:Name=\"StatusText\"") && composer.Contains("MaxHeight=\"160\""),
            "ui-hunt: status/error text wraps instead of one-line ellipsis");

        check(code.Contains("ExecutionDetails.Visibility = expanded ?") &&
              !code.Contains("Visibility = _busy || expanded"),
            "ui-hunt: activity box collapses while busy, toggle arrow honest");
        check(code.Contains("CompactContextMenuStyle") &&
              code.Contains("menu.FlowDirection = FlowDirection") &&
              xaml.Contains("MaxWidth=\"300\""),
            "ui-hunt: attach/mode/model menus themed, RTL-pinned, width-capped");
        check(code.Contains("ConfirmDestructive(\n                            \"S.Chat.DeleteChat\"") &&
              code.Contains("\"AllChatsMenuItem\""),
            "ui-hunt: delete chat confirms, All chats disabled while busy");
        check(settingsCode2.Contains("keyDirty") &&
              settingsCode2.Contains("PendingProviderId = null") &&
              settingsCode2.Contains("ModelVerificationState.Cancelled") &&
              settingsCode2.Contains("registry.Get(\"kilo\")"),
            "ui-hunt: external key preserve-only-if-dirty, pending cleared, stop cancels rows, unknown provider falls back");
        check(!settingsCode2.Contains("current = models.Count > 0 ? models[0]"),
            "ui-hunt: unkeeping selected model never auto-switches");
        // --- Ctrl+C copy-wins (busy): selection in transcript,
        // bubble/range, activity, composer or inline-confirm copies;
        // Stop only with no selection, exactly-Ctrl only. ---
        string ctrlCStop = Between(code, "private void OnCtrlCStop",
            "private string SelectedCopyText");
        string selectedCopy = Between(code,
            "private string SelectedCopyText",
            "private void OnSelectionKeyDown");
        check(ctrlCStop.Contains(
                  "Keyboard.Modifiers != ModifierKeys.Control") &&
              ctrlCStop.Contains("string selected = SelectedCopyText();") &&
              ctrlCStop.Contains("Clipboard.SetText(selected)") &&
              ctrlCStop.IndexOf("Clipboard.SetText(selected)",
                  StringComparison.Ordinal) <
              ctrlCStop.IndexOf("RequestStop();",
                  StringComparison.Ordinal),
            "chat: Ctrl+C copies selection before any Stop");
        check(selectedCopy.Contains("ConversationBox.Selection") &&
              selectedCopy.Contains("ExecutionHistory.SelectionLength") &&
              selectedCopy.Contains("InlineConfirmDetails.SelectionLength") &&
              selectedCopy.Contains("InputBox.SelectionLength") &&
              selectedCopy.Contains("BodyForSelection") &&
              selectedCopy.Contains("_selectionRangeMode") &&
              selectedCopy.Contains("FindAncestor<TextBox>(focused)") &&
              selectedCopy.Contains("FindAncestor<RichTextBox>(focused)"),
            "chat: Ctrl+C selection covers transcript/activity/composer/confirm");
        check(code.Contains("int activitySelectionStart") &&
              code.Contains("ExecutionHistory.SelectionLength == 0"),
            "activity: selection survives new chronological lines");
        // Activity timestamp is HH:mm:ss (Ali), never hour-only HH.
        check(code.Contains("DateTime.Now.ToString(\"HH:mm:ss\",") &&
              !code.Contains("DateTime.Now.ToString(\"HH\")"),
            "activity: timestamp HH:mm:ss not hour-only");

        // --- Detect/Test no-auto-switch: displayed fields probed
        // transiently; only explicit Save/select commits. ---
        string settingsView = Read(root,
            "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
        string detect = Between(settingsView,
            "private async Task OnLoadModelsCore",
            "private async void OnTestModels");
        string testModels = Between(settingsView,
            "private async Task OnTestModelsCore",
            "private void RefreshModelOptions");
        string transient = Between(settingsView,
            "private ProviderCredentials BuildTransientCredentials",
            "// Detect models");
        check(detect.Contains("BuildTransientCredentials(info)") &&
              testModels.Contains("BuildTransientCredentials(info)") &&
              !detect.Contains("SaveProviderFields") &&
              !testModels.Contains("SaveProviderFields") &&
              !detect.Contains("PersistApiKey") &&
              !testModels.Contains("PersistApiKey") &&
              !detect.Contains("BuildCredentials") &&
              !testModels.Contains("BuildCredentials") &&
              !detect.Contains("SelectedProviderId") &&
              !testModels.Contains("SelectedProviderId"),
            "settings: Detect/Test commit nothing before result");
        check(transient.Contains("Model = EffectiveModelId") &&
              transient.Contains("CurrentApiKey") &&
              transient.Contains("CustomBaseUrlBox.Text.Trim()") &&
              transient.Contains("CloudflareAccountBox.Text.Trim()") &&
              !transient.Contains("Logger") &&
              !transient.Contains("RuntimeDiagnosticJournal") &&
              !transient.Contains("SettingsManager"),
            "settings: transient credentials from displayed fields, key unlogged");
        string onSave = Between(settingsView, "private void OnSave",
            "private bool SaveProviderFields");
        check(onSave.Contains("SaveProviderFields(false, cancelPending: true);") &&
              onSave.Contains("SaveFailed"),
            "settings: explicit Save still commits provider/model");
        string remember = Between(settingsView,
            "private void RememberModel",
            "private async void OnProbeLocal");
        check(remember.Contains("if (select)") &&
              remember.Contains("settings.SelectedProviderId") &&
              !remember.Contains("models[0]") &&
              !remember.Contains("else if (keep"),
            "settings: keep/unkeep never preselects a model");

        // --- About reset: plain reopen is plain About; Templates
        // Monitor/Learning still reachable; dead System card gone. ---
        string aboutView = Read(root,
            "src/OMNIX.Core/Ui/Views/AboutView.xaml.cs");
        string aboutXaml = Read(root,
            "src/OMNIX.Core/Ui/Views/AboutView.xaml");
        string aboutOnShown = Between(aboutView,
            "public void OnShown()",
            "public void RefreshLanguage()");
        string aboutSection = Between(aboutView,
            "public void ShowSection(string section)",
            "public void OnShown()");
        check(aboutOnShown.Contains("ShowSection(null);") &&
              aboutSection.Contains("section == \"monitor\"") &&
              aboutSection.Contains("section == \"learning\"") &&
              workspaceCode.Contains("_about.ShowSection(null)") &&
              workspaceCode.Contains(
                  "ShowAboutTab(); EnsureAbout().ShowSection(section);") &&
              code.Contains("new[] { \"monitor\", \"learning\" }"),
            "about: plain reopen resets, Templates Monitor/Learning kept");
        check(!aboutXaml.Contains("SystemSection") &&
              !aboutXaml.Contains("SystemCardText") &&
              !aboutView.Contains("SystemSection") &&
              !aboutView.Contains("LoadSystemCard"),
            "about: dead System card removed");

        // --- speed: Normal default, cycle, Slow only explicit ---
        check(ExecutionSpeed.PresetFor(250) == ExecutionSpeed.Preset.Normal &&
              ExecutionSpeed.PresetFor(100) == ExecutionSpeed.Preset.Fast &&
              ExecutionSpeed.PresetFor(700) == ExecutionSpeed.Preset.Slow &&
              ExecutionSpeed.PresetFor(0) == ExecutionSpeed.Preset.Instant,
            "composer-status: speed presets");
        check(ExecutionSpeed.NextDelay(250) == 100 &&
              ExecutionSpeed.NextDelay(100) == 0 &&
              ExecutionSpeed.NextDelay(0) == 700 &&
              ExecutionSpeed.NextDelay(700) == 250,
            "composer-status: speed cycle Normal-Fast-Instant-Slow");
        string settings = Read(root, "src/OMNIX.Core/Settings/OmnixSettings.cs");
        check(settings.Contains("ExecutionStepDelayMs = 250"),
            "composer-status: fresh default is Normal, not Slow");

        // --- confirmation presentation policy ---
        var safe = new WritePreview
        {
            ToolName = ToolNames.BuildDatabase,
            Safety = WriteSafety.SafeNewSheets,
            ArgumentsJson = "{\"template\":\"shop\"}"
        };
        check(ConfirmationPresentation.UseInlineComposer(safe),
            "composer-status: safe new-sheet build confirms inline");
        var destructive = new WritePreview
        {
            ToolName = ToolNames.ExecuteOfficeCapability,
            Safety = WriteSafety.DestructiveExisting,
            ArgumentsJson = "{\"capability\":\"worksheet.delete\"}"
        };
        check(!ConfirmationPresentation.UseInlineComposer(destructive),
            "composer-status: destructive write stays explicit modal");
        var unclassifiedHighRisk = new WritePreview
        {
            ToolName = ToolNames.ExecuteOfficeCapability,
            Safety = WriteSafety.Routine,
            ArgumentsJson = "{\"capability\":\"range.clear_contents\"}"
        };
        check(!ConfirmationPresentation.UseInlineComposer(unclassifiedHighRisk),
            "composer-status: unclassified high-risk fails to modal");
        check(controller.Contains("ConfirmWriteInline(preview, token)") &&
              controller.Contains("inline_approved") &&
              code.Contains("ConfirmWriteInline") &&
              code.Contains("Key.Escape") &&
              code.Contains("InlineConfirmCancel.Focus()"),
            "composer-status: inline apply/cancel/esc/focus wired");
        check(dialogs.Contains("S.Dialog.Summary") &&
              dialogs.Contains("S.Dialog.Details") &&
              dialogs.Contains("IsExpanded = false") &&
              !dialogs.Contains("MaxHeight = hasDiff ? 300"),
            "composer-status: modal summary first, details collapsed");
        check(en.Contains("S.Dialog.SafeNewSheets") &&
              fa.Contains("S.Dialog.SafeNewSheets") &&
              en.Contains("S.Dialog.ResultTitle") &&
              fa.Contains("S.Dialog.ResultTitle"),
            "composer-status: preview/result labels fa/en");

        // --- Apply never silent: scope loss visible + stage events ---
        check(controller.Contains("scope_stopped_visible") &&
              controller.Contains("S.Chat.ScopeStopped") &&
              en.Contains("S.Chat.ScopeStopped") &&
              fa.Contains("S.Chat.ScopeStopped"),
            "composer-status: scope stop visible, never silent");
        check(executor.Contains("confirmed_starting_stages") &&
              executor.Contains("database_stage") &&
              executor.Contains("completed_verified") &&
              executor.Contains("incomplete_visible"),
            "composer-status: apply/stage/result bug-monitor events");
        check(executor.Contains("RevealCall(stage, currentStageCall)") &&
              executor.Contains("stage.RevealSheet"),
            "composer-status: each stage reveals sheet/range");
        check(bubble.Contains("OMNIX.BuildResultCard") &&
              bubble.Contains("SetResultSummary") &&
              controller.Contains("SetResultSummary(resultFa, resultEn, persian)"),
            "composer-status: final result card with undo rows");

        check(DeterministicFallback.Eligible(AgentMode.Plan, "Excel", true, false, "shop") &&
              DeterministicFallback.Eligible(AgentMode.Edit, "Excel", true, false, "shop") &&
              !DeterministicFallback.Eligible(AgentMode.Ask, "Excel", true, false, "shop") &&
              !DeterministicFallback.Eligible(AgentMode.Plan, "Word", true, false, "shop") &&
              !DeterministicFallback.Eligible(AgentMode.Plan, "Excel", true, true, "shop") &&
              !DeterministicFallback.Eligible(AgentMode.Plan, "Excel", false, false, "shop") &&
              !DeterministicFallback.Eligible(AgentMode.Plan, "Excel", true, false, null),
            "composer-status: deterministic fallback eligibility");
        check(gateway.Contains("TryDeterministicTemplateBuildAsync") &&
              gateway.Contains("deterministic_fallback"),
            "composer-status: provider/text failure rescue wired");

        string stageRunner = Read(root, "src/OMNIX.Core/Agent/Database/StageRunner.cs");
        string excelHost = Read(root, "src/OMNIX.Core/Context/ExcelHostAdapter.cs");
        check(executor.Contains("PREVIEW ERROR") &&
              executor.Contains("PLAN ERROR") &&
              executor.Contains("CONFIRMATION UNAVAILABLE") &&
              executor.Contains("BUILD NOT STARTED"),
            "composer-status: preview/plan/confirm failures not-started, precise");
        check(!executor.Contains("Dispatcher.CurrentDispatcher"),
            "composer-status: no orphan-dispatcher pace hang");
        check(executor.IndexOf("SubmitCompiled", StringComparison.Ordinal) >
              executor.IndexOf("confirmed_starting_stages", StringComparison.Ordinal),
            "composer-status: compiled plan registered only after approval");
        check(controller.Contains("transient_empty_context_ignored") &&
              controller.Contains("S.Chat.EmptyResponse"),
            "composer-status: transient empty context ignored, empty response labelled");
        check(stageRunner.Contains("PaceVerify") &&
              executor.Contains("PaceVerify") &&
              OMNIX.Core.Context.OfficeRibbonMap
                  .TabIdMsoForCapability(OMNIX.Core.Context.HostType.Excel,
                      "window.freeze_panes") == "TabView" &&
              excelHost.Contains("TabIdMsoForCapability"),
            "composer-status: pace once per stage, freeze ribbon View tab");

        // --- plan-step identity: every template first stage + class ---
        foreach (string templateName in DatabaseTemplates.Names)
        {
            List<string> templateErrors;
            var templateSpec = DatabaseTemplates.Load(templateName,
                new JObject { ["language"] = "fa" }, out templateErrors);
            check(templateSpec != null,
                "plan-identity: template loads " + templateName);
            if (templateSpec == null) continue;
            var templatePlan = DatabaseCompiler.Compile(templateSpec);
            var first = templatePlan.Stages[0];
            var storedFirst = (JObject)JArray.Parse(templatePlan
                .ToPlanSteps().ToString(Newtonsoft.Json.Formatting.None))[0];
            var callFirst = JObject.Parse(first.Args
                .ToString(Newtonsoft.Json.Formatting.None));
            check(PlanStepIdentity.Matches((string)storedFirst["tool"],
                    storedFirst["args"], first.Tool, callFirst),
                "plan-identity: first stage matches " + templateName +
                " (" + first.Id + ")");
            // Every stage of every template, not only the first.
            var storedAll = JArray.Parse(templatePlan.ToPlanSteps()
                .ToString(Newtonsoft.Json.Formatting.None));
            bool allMatch = true;
            for (int i = 0; i < templatePlan.Stages.Count; i++)
            {
                var st = templatePlan.Stages[i];
                if (!PlanStepIdentity.Matches(
                        (string)((JObject)storedAll[i])["tool"],
                        ((JObject)storedAll[i])["args"], st.Tool,
                        JObject.Parse(st.Args.ToString(
                            Newtonsoft.Json.Formatting.None))))
                    allMatch = false;
            }
            check(allMatch,
                "plan-identity: all stages match " + templateName);
        }
        check(PlanStepIdentity.Matches("create_data_table",
                JObject.Parse("{\"sheet\":\"فهرست‌ها\",\"range\":\"$A$1:$B$4\",\"width\":18.0,\"note\":null}"),
                "create_data_table",
                JObject.Parse("{\"width\":18,\"range\":\"a1:b4\",\"sheet\":\"'فهرست‌ها'\"}")),
            "plan-identity: numeric/null/order/sheet/range canonical");
        check(PlanStepIdentity.Matches("format_range",
                JObject.Parse("{\"sheet\":\"مشتريان\"}"),
                "format_range",
                JObject.Parse("{\"sheet\":\"مشتریان\"}")),
            "plan-identity: Arabic/Persian letter variants canonical");
        check(!PlanStepIdentity.Matches("create_data_table",
                JObject.Parse("{\"sheet\":\"اجناس\",\"rows\":[[1]]}"),
                "create_data_table",
                JObject.Parse("{\"sheet\":\"اجناس\",\"rows\":[[2]]}")),
            "plan-identity: genuinely different write still differs");
        check(!PlanStepIdentity.Matches("create_data_table",
                JObject.Parse("{\"sheet\":\"اجناس\"}"),
                "format_range",
                JObject.Parse("{\"sheet\":\"اجناس\"}")),
            "plan-identity: different tool still differs");
        string diffDetail = PlanStepIdentity.DifferenceDetail(
            "create_data_table",
            JObject.Parse("{\"sheet\":\"اجناس\",\"rows\":[[1]]}"),
            "create_data_table",
            JObject.Parse("{\"sheet\":\"اجناس\",\"rows\":[[2]]}"));
        check(diffDetail.Contains("path=args.rows[0][0]") &&
              diffDetail.Contains("expectedHash=") &&
              !diffDetail.Contains("اجناس"),
            "plan-identity: rejection detail redacted canonical hashes");
        check(executor.Contains("\"rejected\"") &&
              executor.Contains("LastPlanRejectionDetail"),
            "plan-identity: stage rejection recorded in bug monitor");
        check(executor.Contains("UserTextFa") &&
              executor.Contains("do not quote stage ids") &&
              !gateway.Contains("Acceptance details:"),
            "plan-identity: short user error, no stage dump");

        // --- mocked-host e2e: shop preview -> inline -> stages -> result ---
        List<string> errors;
        var spec = DatabaseTemplates.Load("shop",
            new JObject { ["language"] = "fa" }, out errors);
        check(spec != null, "composer-status e2e: shop spec loads");
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        var diff = BuildPreviewDiff.Build(spec, plan);
        string summaryFa = diff.SummaryText(true);
        string summaryEn = diff.SummaryText(false);
        check(summaryFa.Contains("شیت") && summaryFa.Contains("فرمول") &&
              summaryEn.Contains("new sheets") && summaryEn.Contains("formulas") &&
              summaryFa.Length < diff.ToText(true).Length,
            "composer-status e2e: compact summary before exact details");
        check(diff.FormulaCount > 0 && plan.Sheets.Count > 0 &&
              plan.Stages.Count > 0,
            "composer-status e2e: sheets/formulas/stages counted");

        var writes = new List<string>();
        var progress = new List<string>();
        var reveals = new List<string>();
        // Real pending-plan identity (Ali 0/109 db-lists rejection):
        // pending steps are the JSON round-trip ExecutionPlan stores;
        // each stage call is serialized + parsed back exactly as
        // ToolExecutor does, then matched canonically in order.
        var pending = JArray.Parse(plan.ToPlanSteps()
            .ToString(Newtonsoft.Json.Formatting.None));
        int pendingIndex = 0;
        var runner = new StageRunner
        {
            EnsureScope = () => { },
            BeforeWrite = stage =>
            {
                var step = (JObject)pending[pendingIndex];
                var callArgs = JObject.Parse(stage.Args
                    .ToString(Newtonsoft.Json.Formatting.None));
                return (string)step["id"] == stage.Id &&
                    PlanStepIdentity.Matches((string)step["tool"],
                        step["args"], stage.Tool, callArgs)
                    ? null
                    : "Write differs from the next pending plan step (" +
                      stage.Id + ").";
            },
            MarkApplying = () => { },
            Apply = stage => writes.Add(stage.Id + ":" + stage.Tool),
            Verify = stage =>
            {
                pendingIndex++;
                return System.Threading.Tasks.Task.FromResult(
                    "POSTCONDITIONS PASSED");
            },
            Pace = () => System.Threading.Tasks.Task.FromResult(0),
            OnPhase = (stage, phase) =>
            {
                progress.Add(phase + ":" + stage.Id);
                if (!string.IsNullOrEmpty(stage.RevealSheet))
                    reveals.Add(stage.RevealSheet + "!" + stage.RevealAddress);
            }
        };
        var run = runner.RunAsync(plan.Stages).GetAwaiter().GetResult();
        check(run.Success && run.Completed == plan.Stages.Count &&
              writes.Count == plan.Stages.Count,
            "composer-status e2e: Apply stages all write");
        check(progress.Count >= plan.Stages.Count &&
              reveals.Count > 0,
            "composer-status e2e: progress + reveal per stage");
        string resultEn = diff.ResultText(false, run.Completed, plan.Stages.Count);
        string resultFa = diff.ResultText(true, run.Completed, plan.Stages.Count);
        check(resultEn.Contains("Built and verified") &&
              resultFa.Contains("ساخته و بررسی شد"),
            "composer-status e2e: final result summary fa/en");

        // Cancellation at a stage boundary: exact partial, not silent.
        int applied = 0;
        var stopRunner = new StageRunner
        {
            EnsureScope = () =>
            {
                if (applied >= 2)
                    throw new OperationCanceledException("stop");
            },
            BeforeWrite = stage => null,
            MarkApplying = () => { },
            Apply = stage => applied++,
            Verify = stage =>
                System.Threading.Tasks.Task.FromResult("POSTCONDITIONS PASSED"),
            Pace = () => System.Threading.Tasks.Task.FromResult(0),
            OnPhase = (stage, phase) => { }
        };
        var stopped = stopRunner.RunAsync(plan.Stages).GetAwaiter().GetResult();
        check(stopped.Outcome == StageRunOutcome.Stopped &&
              stopped.Completed == 2 && stopped.Failure != null,
            "composer-status e2e: Stop exact partial state");

        // Apply failure: precise stage failure, completed count kept.
        int attempts = 0;
        var failRunner = new StageRunner
        {
            EnsureScope = () => { },
            BeforeWrite = stage => null,
            MarkApplying = () => { },
            Apply = stage =>
            {
                attempts++;
                if (attempts == 3) throw new InvalidOperationException("COM busy");
            },
            Verify = stage =>
                System.Threading.Tasks.Task.FromResult("POSTCONDITIONS PASSED"),
            Pace = () => System.Threading.Tasks.Task.FromResult(0),
            OnPhase = (stage, phase) => { }
        };
        var failed = failRunner.RunAsync(plan.Stages).GetAwaiter().GetResult();
        check(failed.Success && failed.Completed == plan.Stages.Count,
            "composer-status e2e: apply error precise, not silent");

        // Verify seam throws: exact partial state preserved.
        int seamApplied = 0;
        var seamRunner = new StageRunner
        {
            EnsureScope = () => { },
            BeforeWrite = stage => null,
            MarkApplying = () => { },
            Apply = stage => seamApplied++,
            Verify = stage =>
            {
                if (seamApplied >= 3) throw new InvalidOperationException("verify COM");
                return System.Threading.Tasks.Task.FromResult("POSTCONDITIONS PASSED");
            },
            Pace = () => System.Threading.Tasks.Task.FromResult(0),
            OnPhase = (stage, phase) => { }
        };
        var seamFailed = seamRunner.RunAsync(plan.Stages).GetAwaiter().GetResult();
        check(seamFailed.Completed == 2 &&
              seamFailed.Failure.Contains("verify COM"),
            "composer-status e2e: verify seam failure keeps partial state");

        // --- Windows markup-compile root cause (PR #217 CI): menu
        // items inside the resource ContextMenu have NO generated
        // code-behind field; AllChatsMenuItem must resolve by name
        // via FindActionsItem, never as a field (CS0103 on Windows,
        // invisible to the Linux subset build). ---
        check(code.Contains("FindActionsItem(\"AllChatsMenuItem\")") &&
              !code.Contains("AllChatsMenuItem.Items"),
            "windows-compile: AllChatsMenuItem resolved by name, not field");
        // Every x:Name inside UserControl.Resources is field-less:
        // none may be referenced as a bare identifier in code-behind.
        string resources = Between(xaml, "<UserControl.Resources>",
            "</UserControl.Resources>");
        foreach (System.Text.RegularExpressions.Match m in
            System.Text.RegularExpressions.Regex.Matches(resources,
                "x:Name=\"(\\w+)\""))
        {
            string name = m.Groups[1].Value;
            if (name == "bd" || name == "focusRing" || name == "check" ||
                name == "arrow" || name == "PART_Popup" ||
                name == "SubmenuBorder") continue;
            check(!System.Text.RegularExpressions.Regex.IsMatch(code,
                    "(?<![\\w\".])" + name + "\\s*\\."),
                "windows-compile: resource name " + name +
                " not used as code-behind field");
        }

        // --- Live activity (Ali: not shown at all): one EmitActivity
        // path feeds composer box + bug-monitor event; heartbeat and
        // phase-only reports keep the last tool/stage label; gateway
        // phases carry explicit safe labels. ---
        check(executor.Contains("public void EmitActivity") &&
              executor.Contains("RuntimeDiagnosticJournal.Event(\"activity\"") &&
              executor.Contains("EmitActivity(label, \"stage_execution\")") &&
              executor.Contains("EmitActivity(label, \"stage_verify\")"),
            "live-activity: single EmitActivity path with monitor event");
        check(!executor.Contains("OperationProgress?.Invoke(\"\""),
            "live-activity: no empty-label progress wipe");
        check(code.Contains("if (!string.IsNullOrEmpty(operation))") &&
              code.Contains("_activityUserCollapsed"),
            "live-activity: heartbeat keeps label, box stays open");
        check(gateway.Contains("\"thinking · round \"") &&
              gateway.Contains("\"tool · \"") &&
              gateway.Contains("\"load_skill · \"") &&
              executor.Contains("\"load_skill · \" + pinned.Id") &&
              executor.Contains("plan.Stages.Count + \" stages"),
            "live-activity: skill/thinking/tool/stage labels present");
        string harness = Read(root,
            "build/workspace-startup-acceptance.ps1");
        check(harness.Contains("Live activity details not open") &&
              !harness.Contains("live-activity panel must not exist") &&
              // The live block switches to Chat inside the Dark/Light
              // Settings loop; it must restore Settings (and each cycle
              // must assert the page is visible) or the Light cycle
              // opens dropdowns on a collapsed page and fails on
              // Windows as "Drop-down item missing" (PR #217 CI).
              harness.Contains("Settings page not visible at start of") &&
              harness.Contains("view.ShowSettingsTab();\n" +
                  "            view.UpdateLayout(); " +
                  "Snapshot(view,\"settings-\"+mode);"),
            "live-activity: Windows harness asserts visible activity");
    }
}
