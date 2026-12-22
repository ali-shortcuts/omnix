using System;
using System.IO;
using System.Linq;
using OMNIX.Core.Agent;

// Templates/composer lane (Ali's real-Excel photo of v0.1): the chat
// bottom was cluttered with ready-action chips, Share/Receive context
// and a Skill selector, and Send was cramped beside the input. Ready
// actions now live under ONE short top tab (Templates / قالب‌ها),
// Skill + Share/Receive + Word review in the top ☰ menu, and the
// composer is one full-width frame with Send inside its bottom-end.
// Source-contract checks for the WPF wiring that cannot run here;
// the visual result still needs a Windows + Office machine.
internal static class TemplatesComposerTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")) &&
                File.Exists(Path.Combine(dir.FullName, "README.md")))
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
        int from = text.IndexOf(start, StringComparison.Ordinal);
        if (from < 0) return string.Empty;
        int to = text.IndexOf(end, from, StringComparison.Ordinal);
        return to < 0 ? text.Substring(from) : text.Substring(from, to - from);
    }

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "templates: repo root located");
        if (root == null) return;

        string chatXaml = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml");
        string chatCode = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string wsXaml = Read(root, "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml");
        string wsCode = Read(root, "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml.cs");
        string en = Read(root, "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root, "src/OMNIX.Core/Localization/Strings-fa.xml");

        // --- chat bottom decluttered: no chips, no skill/handoff row ---
        check(!chatXaml.Contains("QuickChipsPanel") &&
              !chatXaml.Contains("QuickChipsBorder") &&
              !chatXaml.Contains("ChipButtonStyle") &&
              !chatCode.Contains("QuickChipsPanel"),
            "templates: quick-action chips gone from chat bottom");
        check(!chatXaml.Contains("SkillBox") &&
              !chatXaml.Contains("SkillHandoffBorder") &&
              !chatCode.Contains("SkillBox"),
            "templates: skill selector gone from chat bottom");
        check(!chatXaml.Contains("<Button x:Name=\"ShareContextButton\"") &&
              !chatXaml.Contains("<Button x:Name=\"ReceiveContextButton\"") &&
              !chatXaml.Contains("<Button x:Name=\"ReviewButton\""),
            "templates: share/receive/review no longer bottom buttons");

        // --- ONE short top tab: Templates beside OMNIX/Chat, before ☰ ---
        int tabChat = wsXaml.IndexOf("x:Name=\"TabChat\"", StringComparison.Ordinal);
        int templates = wsXaml.IndexOf("x:Name=\"TemplatesButton\"", StringComparison.Ordinal);
        int menuButton = wsXaml.IndexOf("x:Name=\"WorkspaceMenuButton\"", StringComparison.Ordinal);
        check(tabChat >= 0 && templates > tabChat &&
              menuButton > templates &&
              wsXaml.Contains("S.Tab.Templates") &&
              wsXaml.Contains("OMNIX.TemplatesButton") &&
              wsXaml.Contains("Click=\"OpenTemplatesMenu\""),
            "templates: Templates tab in header between Chat and menu");
        check(wsCode.Contains("OpenTemplatesMenu") &&
              wsCode.Contains("ChatPage.TemplatesMenu") &&
              wsCode.Contains("menu.FlowDirection=FlowDirection"),
            "templates: tab opens menu with pane direction pinned (fa RTL)");

        // --- every ready action reachable from the Templates menu ---
        check(chatXaml.Contains("x:Key=\"TemplatesMenu\"") &&
              chatXaml.Contains("OMNIX.TemplatesMenu"),
            "templates: TemplatesMenu resource with automation id");
        check(chatCode.Contains("TemplatesMenu") &&
              chatCode.Contains("Agent.QuickActions.For(") &&
              chatCode.Contains("_controller.SendMessage(captured.Prompt, null)") &&
              chatCode.Contains("\"OMNIX.QuickChip.\" + captured.Id"),
            "templates: menu items keep provider, send path, automation ids");
        var excelEn = QuickActions.For(QuickActionHost.Excel, false, false);
        check(excelEn.Any(a => a.Id == "build-school-db") &&
              excelEn.Any(a => a.Id == "build-shop-db") &&
              excelEn.Any(a => a.Id == "new-table") &&
              excelEn.Any(a => a.Id == "check-sheet"),
            "templates: school/shop/new-table/check-sheet still offered (en)");
        var excelFa = QuickActions.For(QuickActionHost.Excel, false, true);
        check(excelFa.Count == excelEn.Count &&
              excelFa.All(a => !string.IsNullOrWhiteSpace(a.Label) &&
                               !string.IsNullOrWhiteSpace(a.Prompt)),
            "templates: same ready actions labelled in Persian (fa)");

        // --- skill / share / receive / review in the top ☰ menu ---
        string actions = Between(chatXaml, "x:Key=\"WorkspaceActions\"",
            "x:Key=\"TemplatesMenu\"");
        check(actions.Contains("<MenuItem x:Name=\"SkillMenuItem\"") &&
              actions.Contains("S.Skill.Menu") &&
              actions.Contains("OMNIX.SkillPicker"),
            "templates: Skill submenu in top menu");
        check(actions.Contains("<MenuItem x:Name=\"ShareContextButton\"") &&
              actions.Contains("Click=\"OnShareContext\"") &&
              actions.Contains("<MenuItem x:Name=\"ReceiveContextButton\"") &&
              actions.Contains("Click=\"OnReceiveContext\"") &&
              actions.Contains("<MenuItem x:Name=\"ReviewButton\"") &&
              actions.Contains("Click=\"OnReviewToggle\""),
            "templates: share/receive/review menu items keep handlers");
        check(chatCode.Contains("FindActionsItem(\"SkillMenuItem\")") &&
              chatCode.Contains("IsCheckable = true") &&
              chatCode.Contains("OnSkillMenuItem") &&
              chatCode.Contains("_controller.PinnedSkillId") &&
              chatCode.Contains("\"OMNIX.SkillOption.\""),
            "templates: skill submenu checks the pinned skill");
        check(chatCode.Contains("ShareCrossAppContext()") &&
              chatCode.Contains("ReceiveCrossAppContext()"),
            "templates: handoff handlers still reach the controller");

        // --- composer: full-width frame, Send inside bottom-end ---
        string composer = Between(chatXaml, "x:Name=\"ComposerFrame\"",
            "<!-- Context strip:");
        check(composer.Contains("x:Name=\"InputBox\"") &&
              composer.Contains("x:Name=\"SendButton\"") &&
              composer.Contains("x:Name=\"StopButton\"") &&
              composer.IndexOf("x:Name=\"InputBox\"", StringComparison.Ordinal) <
              composer.IndexOf("x:Name=\"SendButton\"", StringComparison.Ordinal),
            "composer: Send/Stop inside the input frame");
        string inputTag = Between(composer, "<TextBox x:Name=\"InputBox\"",
            "PreviewKeyDown=");
        check(inputTag.Contains("Grid.Row=\"0\"") &&
              !inputTag.Contains("Grid.Column") &&
              inputTag.Contains("Background=\"Transparent\"") &&
              inputTag.Contains("BorderThickness=\"0\""),
            "composer: input spans full frame width, no side column");
        check(composer.Contains("x:Name=\"SendButton\" Grid.Column=\"2\"") &&
              composer.Contains("x:Name=\"StopButton\" Grid.Column=\"2\"") &&
              !chatXaml.Contains("Orientation=\"Vertical\" VerticalAlignment=\"Bottom\""),
            "composer: Send at frame bottom-end (right LTR, left RTL)");
        check(composer.Contains("x:Name=\"AttachMenuButton\"") &&
              composer.Contains("Click=\"OnAttachMenu\"") &&
              !composer.Contains("x:Name=\"UploadButton\"") &&
              composer.Contains("x:Name=\"ModeMenuButton\"") &&
              composer.Contains("Click=\"OnModeMenu\"") &&
              composer.Contains("x:Name=\"ModelMenuButton\"") &&
              composer.Contains("S.Settings.Models"),
            "composer: one attach + stacked mode + Models inside frame");
        check(composer.Contains("IsKeyboardFocusWithin") &&
              composer.Contains("B.Accent"),
            "composer: visible focus ring around whole frame");
        check(inputTag.Contains("AcceptsReturn=\"True\"") &&
              chatCode.Contains("e.Key == Key.Enter") &&
              chatCode.Contains("ModifierKeys.Shift"),
            "composer: Enter sends, Shift+Enter newline");
        check(composer.Contains(
                  "AutomationProperties.Name=\"{DynamicResource S.Chat.Send}\"") &&
              composer.Contains(
                  "AutomationProperties.Name=\"{DynamicResource S.Chat.Stop}\"") &&
              composer.Contains("OMNIX.AttachMenuButton") &&
              composer.Contains("OMNIX.AgentMode"),
            "composer: localized a11y labels, automation ids kept");

        // --- busy gating follows the moved actions ---
        string setBusy = Between(chatCode, "public void SetBusy(bool busy)",
            "public void ShowOperation");
        check(setBusy.Contains("TemplatesMenu.Items") &&
              setBusy.Contains("\"SkillMenuItem\"") &&
              setBusy.Contains("\"ShareContextButton\"") &&
              setBusy.Contains("\"ReceiveContextButton\""),
            "templates: busy state disables menu actions");

        // --- localization: Templates/Skill fa+en, parity kept ---
        check(en.Contains("x:Key=\"S.Tab.Templates\">Templates<") &&
              fa.Contains("x:Key=\"S.Tab.Templates\">قالب‌ها<") &&
              en.Contains("x:Key=\"S.Skill.Menu\">Skill<") &&
              fa.Contains("x:Key=\"S.Skill.Menu\">مهارت<"),
            "templates: Templates/Skill labels in English and Persian");
        // --- one compact header, NO OMNIX label inside the pane ---
        check(!wsXaml.Contains("BrandTitle") &&
              !wsXaml.Contains("S.AppName"),
            "header: no OMNIX label inside pane");
        int tabSettings = wsXaml.IndexOf(
            "x:Name=\"TabSettings\"", StringComparison.Ordinal);
        check(tabChat >= 0 && tabChat < templates &&
              templates < tabSettings && tabSettings < menuButton &&
              !wsXaml.Contains(
                "x:Name=\"TabSettings\" Visibility=\"Collapsed\""),
            "header: Chat, Templates, Settings, menu in one row order");
        check(chatXaml.Contains("MaxWidth=\"240\"") &&
              chatXaml.Contains("Padding\" Value=\"6,3\"") &&
              !chatXaml.Contains("Click=\"OnMenuSettings\""),
            "header: templates menu compact, settings not duplicated in menu");
        string excelPane = Read(root, "src/OMNIX.Excel/ExcelTaskPaneService.cs");
        string wordPane = Read(root, "src/OMNIX.Word/WordTaskPaneService.cs");
        string pptPane = Read(root,
            "src/OMNIX.PowerPoint/PowerPointTaskPaneService.cs");
        check(excelPane.Contains("Add(hostControl, PaneCaption(), window)") &&
              wordPane.Contains("Add(hostControl, PaneCaption(), window)") &&
              pptPane.Contains("Add(hostControl, PaneCaption(), window)") &&
              excelPane.Contains("\\u00B7") && wordPane.Contains("\\u00B7") && pptPane.Contains("\\u00B7"),
            "header: Office pane caption minimal mark, never blank/OMNIX/Chat");

        int enKeys = en.Split(new[] { "x:Key=" }, StringSplitOptions.None).Length;
        int faKeys = fa.Split(new[] { "x:Key=" }, StringSplitOptions.None).Length;
        check(enKeys == faKeys && enKeys > 300,
            "templates: fa/en key parity kept");
    }
}
