using System;
using System.IO;
using OMNIX.Core.Diagnostics;
using OMNIX.Core.Ui;

// Lane D UI/pane/theming + monitor-particle bug hunt (base ee27078):
// pure-logic checks for the extracted decisions plus source-contract
// checks for the WPF surfaces the Linux harness cannot compile.
internal static class BughuntUi0037Tests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
                return dir.FullName;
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
        int a = text.IndexOf(start, StringComparison.Ordinal);
        if (a < 0) return string.Empty;
        int b = text.IndexOf(end, a + start.Length,
            StringComparison.Ordinal);
        return b < 0 ? text.Substring(a) : text.Substring(a, b - a);
    }

    public static void Run(Action<bool, string> check)
    {
        // --- Settings slider snap: untouched slider preserves delay ---
        check(SettingsInput.ExecutionDelayForSave(true, false, 200, 250, true) == 250,
            "ui0037: untouched snapped slider keeps Normal 250ms");
        check(SettingsInput.ExecutionDelayForSave(true, false, 300, 175, true) == 175,
            "ui0037: untouched slider keeps model-tool delay 175ms");
        check(SettingsInput.ExecutionDelayForSave(true, false, 300, 250, false) == 300,
            "ui0037: moved slider wins over stored delay");
        check(SettingsInput.ExecutionDelayForSave(false, false, 300, 250, true) == 0,
            "ui0037: visible-steps off still means no delay");
        check(SettingsInput.ExecutionDelayForSave(true, true, 200, 250, true) == 800,
            "ui0037: teaching floor still applies over preserved delay");
        check(SettingsInput.ExecutionDelayForSave(true, false, 100, 1, false) == 1,
            "ui0037: sub-slider Instant still survives save");

        // --- Monitor-safe tokens for user-typed ids ---
        check(SettingsInput.SafeMonitorToken("gpt-4o-mini") == "gpt-4o-mini",
            "ui0037: plain model id recorded verbatim");
        check(SettingsInput.SafeMonitorToken("openai/gpt-4o") == "openai/gpt-4o",
            "ui0037: provider/model id recorded verbatim");
        check(SettingsInput.SafeMonitorToken("llama-3-8b") == "llama-3-8b",
            "ui0037: short dashed token is id-shaped");
        check(SettingsInput.SafeMonitorToken("sk-live-abcdef123456") == "<invalid>",
            "ui0037: short sk- key shape never recorded (ui0737)");
        check(SettingsInput.SafeMonitorToken("key;model=forged") == "<invalid>",
            "ui0037: detail-forging separators rejected");
        check(SettingsInput.SafeMonitorToken("has space") == "<invalid>",
            "ui0037: spaced free text rejected");
        check(SettingsInput.SafeMonitorToken(
                "abcdefghijklmnopqrstuvwxyz0123456789") == "<invalid>",
            "ui0037: long opaque key-shaped token rejected");
        check(SettingsInput.SafeMonitorToken("") == "<invalid>" &&
              SettingsInput.SafeMonitorToken(null) == "<invalid>",
            "ui0037: empty token rejected");

        // --- Pane-width clamp: host shrink is not a user choice ---
        check(TaskPaneWidth.ClampIsUserChoice(500, 500, 1000, 1000),
            "ui0037: drag into cap with steady host persists");
        check(!TaskPaneWidth.ClampIsUserChoice(500, 498, 1000, 997),
            "ui0037: gradual host shrink step is not a user choice");
        check(!TaskPaneWidth.ClampIsUserChoice(700, 500, 1400, 1000),
            "ui0037: host shrink around wide pane keeps saved width");
        check(TaskPaneWidth.ClampIsUserChoice(400, 500, 0, 0),
            "ui0037: unknown host falls back to pane-delta rule");
        check(!TaskPaneWidth.ClampIsUserChoice(700, 500, 1000, 1000),
            "ui0037: pane far above cap is not user growth");

        // --- EnvironmentInfo: clone independence + unknown hints ---
        var env = new EnvironmentInfo
        {
            CurrentHost = "Excel", OfficeVersionRaw = "16.0",
            WindowsBuild = 22631, DotNet48OrLater = true,
            VstoRuntimePresent = true
        };
        env.AddinLoadBehavior["Excel"] = 3;
        var clone = env.Clone();
        clone.CurrentHost = "Word";
        clone.AddinLoadBehavior["Excel"] = 2;
        check(env.CurrentHost == "Excel" &&
              env.AddinLoadBehavior["Excel"] == 3 && env.IsReady,
            "ui0037: environment clone is independent of cached original");
        var unknown = new EnvironmentInfo
        {
            DotNet48OrLater = true, VstoRuntimePresent = true
        };
        var hints = unknown.SelfCheckHints(false);
        check(!unknown.IsReady && hints.Count == 2 &&
              hints.Exists(h => h.Contains("Office version")) &&
              hints.Exists(h => h.Contains("Windows version")),
            "ui0037: unknown Office/Windows explains itself with hints");
        check(unknown.SelfCheckHints(true).Count == 2,
            "ui0037: unknown-environment hints exist in Persian too");

        string root = RepoRoot();
        check(root != null, "ui0037: repo root located");
        if (root == null) return;
        string chat = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml");
        string chatCode = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string bubble = Read(root, "src/OMNIX.Core/Ui/ChatBubble.cs");
        string settings = Read(root, "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
        string settingsXaml = Read(root, "src/OMNIX.Core/Ui/Views/SettingsView.xaml");
        string about = Read(root, "src/OMNIX.Core/Ui/Views/AboutView.xaml.cs");
        string dialogs = Read(root, "src/OMNIX.Core/Ui/Dialogs/OmnixDialogs.cs");
        string controller = Read(root, "src/OMNIX.Core/Ui/WorkspaceController.cs");
        string workspace = Read(root, "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml.cs");
        string markdown = Read(root, "src/OMNIX.Core/Ui/Markdown/MarkdownRenderer.cs");
        string detector = Read(root, "src/OMNIX.Core/Diagnostics/EnvironmentDetector.cs");

        // All chats submenu can open (dummy child) + access keys literal.
        string allChats = Between(chat, "AllChatsMenuItem", "NewChatButton");
        check(allChats.Contains("S.Chat.NoChats") &&
              allChats.Contains("SubmenuOpened=\"OnAllChatsOpened\""),
            "ui0037: All chats has dummy child so submenu opens");
        check(chat.Contains("RecognizesAccessKey=\"False\""),
            "ui0037: menu headers keep literal underscores");
        check(chat.Contains("FlowDirection\" Value=\"RightToLeft\""),
            "ui0037: submenu arrow flips in RTL");

        // Ctrl+C copies here; no early return strands copy and Stop.
        string ctrlC = Between(chatCode, "private void OnCtrlCStop",
            "private string SelectedCopyText");
        check(ctrlC.Contains("string selected = SelectedCopyText();") &&
              !ctrlC.Contains("if (_selectionRangeMode) return;") &&
              ctrlC.IndexOf("Clipboard.SetText(selected)",
                  StringComparison.Ordinal) <
              ctrlC.IndexOf("RequestStop();", StringComparison.Ordinal),
            "ui0037: Ctrl+C copies selection from any focus, else stops");

        // Stop header survives busy re-assert; focus rescue; timers.
        check(!chatCode.Contains(
                "_stopRequested = false;\n            // Only on a real edge"),
            "ui0037: busy re-assert does not clear requested Stop");
        check(chatCode.Contains("ComposerToolbarLeft.IsKeyboardFocusWithin"),
            "ui0037: busy focus rescue covers collapsing toolbar");
        check(chatCode.Contains("_statusTimer.Stop()") &&
              chatCode.Contains("_selectionScrollTimer.Stop()"),
            "ui0037: status/selection timers stop on unload");

        // Bubble width, selection indices, skill pin, blank activity.
        check(chatCode.Contains("double max = Math.Min(560, width * 0.94);"),
            "ui0037: bubble never wider than narrow pane");
        check(chatCode.Contains("_selectionStartBubble += inserted") &&
              chatCode.Contains("_selectionCurrentBubble += inserted"),
            "ui0037: show-earlier shifts range-selection indices");
        check(chatCode.Contains("bool pinValid = pinned == null || pinFound") &&
              chatCode.Contains("!pinValid && i == 0"),
            "ui0037: invalid skill pin checks Auto");
        check(chatCode.Contains("!string.IsNullOrWhiteSpace(content)"),
            "ui0037: terminal phase enqueues no blank activity line");
        check(!chatCode.Contains("ExecutionText") &&
              chatCode.Contains("ExecutionElapsed.Text"),
            "ui0037: no waiting header/status line, seconds only");
        check(chatCode.Contains("ct.IsCancellationRequested") &&
              chatCode.Contains("registration.Dispose()"),
            "ui0037: inline confirm honours pre-show cancellation");

        // Code-created menus themed; detached bubble guard.
        check(chatCode.Contains("menu.Resources[typeof(MenuItem)] = itemStyle"),
            "ui0037: Attach/Mode/Model menu items themed without hover");
        check(chatCode.Contains("if (_parts.Contains(part)) OnBubbleText"),
            "ui0037: detached bubble cannot paint current view");

        // Bubble: link click, tint, document resources.
        check(bubble.Contains("source is System.Windows.Documents.Hyperlink"),
            "ui0037: markdown link click does not copy whole message");
        check(bubble.Contains("ReadLocalValue(") &&
              bubble.Contains("DependencyProperty.UnsetValue"),
            "ui0037: per-line tint preserves link/marker foreground");
        check(bubble.Contains("\"B.Surface\", \"B.Danger\", \"B.Success\", \"B.AccentForeground\""),
            "ui0037: bubble document copies table/danger/success brushes");

        // Settings: slider, descriptor leak, count, provider, particles.
        check(settingsXaml.Contains("TickFrequency=\"50\""),
            "ui0037: stage-pause slider represents 250/350ms");
        check(settings.Contains("_loadedStepDelaySliderValue") &&
              settings.Contains("StepDelaySlider.Value == _loadedStepDelaySliderValue"),
            "ui0037: untouched slider detected at save");
        check(settings.Contains("RemoveValueChanged(TestResultText"),
            "ui0037: test-result descriptor handler removed on unload");
        check(settings.Contains("int discoveredCount = _discoveredModels"),
            "ui0037: model count excludes typed undiscovered model");
        check(settings.Contains("TryGetValue(_displayedProviderId ?? \"\", out model)"),
            "ui0037: settings loads displayed provider model");
        check(settings.Contains("FlushPendingSave()") &&
              settings.Contains("saved_key_rejected") &&
              settings.Contains("\"settings_pending_save\", \"key_rejected\""),
            "ui0037: tab-leave settings save records outcome particle");
        check(settings.Contains("\"settings_api_key_changed\""),
            "ui0037: api key rotation records value-free particle");
        check(settings.Contains("if (!_loading && !_syncingModel)") &&
              settings.Contains("SafeMonitorToken("),
            "ui0037: model particle guarded and token-sanitized");
        check(workspace.Contains("SavePendingSettings();\n            if (ChatPage != null)"),
            "ui0037: pane close saves pending settings edits");

        // Streaming chunk kept; journal accept honesty.
        string flush = Between(controller, "flushDeltas = () =>",
            "streamTimer = new");
        check(flush.IndexOf("sb.Append(chunk);", StringComparison.Ordinal) >= 0 &&
              flush.IndexOf("sb.Append(chunk);", StringComparison.Ordinal) <
              flush.IndexOf("IsRequestScopeVersionValid", StringComparison.Ordinal),
            "ui0037: streamed chunk kept in sb before scope check");
        check(controller.Contains("\"accept_refused\"") &&
              controller.Contains("\"accept_persist_failed\""),
            "ui0037: journal accept particle matches real outcome");

        // Dialog + About + import + link particles.
        check(dialogs.Contains("dialog_cloud_send_outcome") &&
              dialogs.Contains("dialog_handoff_outcome") &&
              dialogs.Contains("dialog_write_preview_outcome") &&
              dialogs.Contains("dialog_destructive_outcome"),
            "ui0037: every modal dialog records outcome particle");
        check(about.Contains("\"saved_partial\"") &&
              about.Contains("enrichmentFailed"),
            "ui0037: diagnostics export reports partial enrichment");
        check(about.Contains("\"knowledge_update\"") &&
              about.Contains("\"recipes_import\"") &&
              about.Contains("\"learning_pause\"") &&
              about.Contains("\"learning_delete\""),
            "ui0037: About learning actions record outcome particles");
        check(chatCode.Contains("\"import_text_outcome\"") &&
              chatCode.Contains("\"on_inline_confirm_escape\"") &&
              chatCode.Contains("\"template_section\""),
            "ui0037: import/Esc/template-section particles recorded");
        check(markdown.Contains("\"markdown_link_click\""),
            "ui0037: markdown link click records host-only particle");

        // Detector: TTL cache, clone, guarded App Paths, product cap.
        check(detector.Contains("CacheTtl") &&
              detector.Contains("return hit;") &&
              detector.Contains("NormalizeAppPath") &&
              detector.Contains("products.Length > 512"),
            "ui0037: detector cache TTL + copy + guarded app paths");
    }
}
