using System;
using System.IO;

// Lane 6 UI-exactness audit (Ali's exact pane rules): source-contract
// checks for the WPF surfaces the Linux harness cannot compile —
// top row, blue-only user tint, Ctrl+C stop vs copy, mode never
// locked, Waiting-for-model-only activity header, About without
// System text, blue selection, localized day/night tooltip.
internal static class UiExactnessLaneTests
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

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui-exact: repo root located");
        if (root == null) return;
        string ws = Read(root, "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml");
        string wsCode = Read(root, "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml.cs");
        string chat = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml");
        string chatCode = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string about = Read(root, "src/OMNIX.Core/Ui/Views/AboutView.xaml");
        string aboutCode = Read(root, "src/OMNIX.Core/Ui/Views/AboutView.xaml.cs");
        string settings = Read(root, "src/OMNIX.Core/Ui/Views/SettingsView.xaml");
        string dark = Read(root, "src/OMNIX.Core/Theming/Themes/Dark.xaml");
        string light = Read(root, "src/OMNIX.Core/Theming/Themes/Light.xaml");

        // Top row exactly: Chat | Templates | Settings | hamburger.
        // Pane Default and day/night live in the hamburger menu.
        int iChat = ws.IndexOf("x:Name=\"TabChat\"", StringComparison.Ordinal);
        int iTpl = ws.IndexOf("x:Name=\"TemplatesButton\"", StringComparison.Ordinal);
        int iSet = ws.IndexOf("x:Name=\"TabSettings\"", StringComparison.Ordinal);
        int iMenu = ws.IndexOf("x:Name=\"WorkspaceMenuButton\"", StringComparison.Ordinal);
        check(0 <= iChat && iChat < iTpl && iTpl < iSet && iSet < iMenu &&
              !ws.Contains("PaneDefaultButton") && !ws.Contains("ThemeToggleButton"),
            "ui-exact: top row exactly Chat|Templates|Settings|hamburger");
        check(chat.Contains("OMNIX.ThemeToggle") && chat.Contains("OMNIX.PaneDefault") &&
              chatCode.Contains("OnMenuToggleTheme") && chatCode.Contains("OnMenuPaneDefault"),
            "ui-exact: day/night + pane Default in hamburger menu");
        check(!ws.Contains("Text=\"OMNIX\"") && !ws.Contains("Content=\"OMNIX\""),
            "ui-exact: no OMNIX label in top row");

        // User blue only; assistant no highlight on black dark mode.
        check(dark.Contains("C.Background\">#000000") &&
              dark.Contains("C.BubbleAi\">#000000") &&
              dark.Contains("C.BubbleUser\">#0066CC") &&
              light.Contains("C.BubbleUser\">#0066CC") &&
              light.Contains("C.BubbleAi\">#FFFFFF"),
            "ui-exact: user blue, assistant unhighlighted (black dark)");

        // Blue selection highlight on every text surface.
        check(chat.Contains("SelectionBrush=\"#007AFF\"") &&
              settings.Contains("SelectionBrush") &&
              ws.Contains("SelectionBrush"),
            "ui-exact: blue selection highlight composer/transcript/settings");

        // No Stop button; Ctrl+C stops unless text is selected.
        check(!chat.Contains("StopButton") &&
              chatCode.Contains("Keyboard.Modifiers != ModifierKeys.Control") &&
              chatCode.Contains("InputBox.SelectionLength > 0") &&
              chatCode.Contains("ConversationBox.Selection") &&
              chatCode.Contains("ExecutionHistory.SelectionLength > 0") &&
              chatCode.Contains("RequestStop()"),
            "ui-exact: no Stop button, Ctrl+C stops, copy wins on selection");

        // Ask never appears locked when Plan/Full selected.
        check(chatCode.Contains("ModeMenuButton.IsEnabled = true") &&
              !chatCode.Contains("ModeMenuButton.IsEnabled = !busy") &&
              chatCode.Contains("IsEnabled = true,\n                    IsCheckable = true"),
            "ui-exact: mode selector/items never disabled/locked");

        // Activity: header Waiting for model only, no still-waiting,
        // no truncation, chronological lines, HH:mm stamps, larger font.
        int hdr = chatCode.IndexOf("private void RenderExecutionStatus()",
            StringComparison.Ordinal);
        string header = hdr < 0 ? "" : chatCode.Substring(hdr,
            Math.Min(1400, chatCode.Length - hdr));
        check(header.Contains("S.Execution.Phase.Waiting") &&
              !header.Contains("Ctrl+C\"") &&
              !header.Contains("_executionOperation, UiLanguage"),
            "ui-exact: activity header is Waiting for model only");
        check(!chat.Contains("still waiting") &&
              !chatCode.Contains("Still waiting") &&
              chat.Contains("x:Name=\"ExecutionText\"") &&
              chatCode.Contains("DateTime.Now.ToString(\"HH:mm:ss\",") &&
              chatCode.Contains("_operationHistory.Enqueue") &&
              chat.Contains("FontSize=\"11.5\" Padding=\"4,1\" Block.LineHeight=\"16\""),
            "ui-exact: activity chronological, HH:mm:ss, readable, no still-waiting");
        check(chatCode.Contains("ExecutionToggle.ToolTip = Localization.Strings.T(\n                \"S.Chat.Steps\""),
            "ui-exact: steps toggle tooltip is Steps, not Stop");

        // About: no System section/text; Monitor/Learning via Templates.
        check(!about.Contains("SystemSection") && !about.Contains("S.System") &&
              !aboutCode.Contains("LoadSystemCard") &&
              about.Contains("x:Name=\"MonitorSection\"") &&
              about.Contains("x:Name=\"LearningSection\"") &&
              chatCode.Contains("\"monitor\", \"learning\""),
            "ui-exact: About has no System text, Monitor/Learning in Templates");

        // Settings clean essentials: masked key + eye, multi-model.
        check(settings.Contains("x:Name=\"ApiKeyBox\"") &&
              settings.Contains("PasswordChar=\"*\"") &&
              settings.Contains("x:Name=\"ApiKeyEyeButton\"") &&
              settings.Contains("x:Name=\"VerifiedModelsPanel\""),
            "ui-exact: settings masked API key + eye, model list");
    }
}
