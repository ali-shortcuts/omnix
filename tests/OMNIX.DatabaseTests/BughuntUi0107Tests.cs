using System;
using System.IO;
using OMNIX.Core.Localization;
using OMNIX.Core.Ui;

// Lane UI/installer/localization bug hunt 2026-12-24 01:07 Kabul
// (base cc8222d): pure-logic checks plus source-contract checks for
// the WPF/installer surfaces the Linux harness cannot compile or run.
internal static class BughuntUi0107Tests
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

    private static bool Has(string text, string needle)
    {
        return text.IndexOf(needle, StringComparison.Ordinal) >= 0;
    }

    private static int Count(string text, string needle)
    {
        int n = 0, i = 0;
        while ((i = text.IndexOf(needle, i, StringComparison.Ordinal)) >= 0)
        {
            n++;
            i += needle.Length;
        }
        return n;
    }

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui0107: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer/installer.iss");
        string chatXaml = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml");
        string settingsXaml = Read(root, "src/OMNIX.Core/Ui/Views/SettingsView.xaml");
        string workspaceXaml = Read(root, "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml");
        string aboutXaml = Read(root, "src/OMNIX.Core/Ui/Views/AboutView.xaml");
        string controls = Read(root, "src/OMNIX.Core/Ui/Resources/Controls.xaml");
        string bubble = Read(root, "src/OMNIX.Core/Ui/ChatBubble.cs");
        string verifyPs = Read(root, "build/post-install-verify.ps1");
        string classifyPs = Read(root, "build/classify-dev-cert.ps1");
        string maintPs = Read(root, "build/office-registration-maintenance.ps1");
        string taskPs = Read(root, "build/install-maintenance-task.ps1");
        string contrastGate = Read(root, "build/check-ui-contrast.py");

        // --- Installer: consent switches must not accept false values ---
        check(Has(iss, "'=1'") && Has(iss, "'=TRUE'") && Has(iss, "'=YES'"),
            "ui0107: consent switch accepts only bare/=1/=true/=yes");
        check(!Has(iss, "Pos('/' + Name + '=', P) = 1) then\n    begin\n      Result := True;"),
            "ui0107: /ALLOW...=0 no longer grants consent");

        // --- Installer: Offline silent elevation needs its own consent ---
        check(Has(iss, "ALLOWVSTOINSTALL"),
            "ui0107: silent Offline prerequisite elevation is consent-gated");

        // --- Installer: no declarative recursive delete (reparse/TEMP) ---
        check(!Has(iss, "[UninstallDelete]"),
            "ui0107: declarative UninstallDelete removed (junction + unset-TEMP root-relative delete)");
        check(Has(iss, "1024") && Has(iss, "Attributes"),
            "ui0107: uninstall sweep checks reparse-point attribute before recursing");
        check(Has(iss, "{%USERPROFILE}"),
            "ui0107: GetTempPath USERPROFILE fallback folder is swept/verified");

        // --- Installer: concurrent Setup/Uninstall mutex ---
        check(Has(iss, "SetupMutex="),
            "ui0107: SetupMutex prevents concurrent Setup/Uninstall races");

        // --- Installer: different /DIR must not orphan the old install ---
        check(Has(iss, "InstallLocation") && Has(iss, "APP_DIR_BLOCK"),
            "ui0107: installing to a different folder than the existing install is blocked");

        // --- Installer: VSTO inclusion-list fallback + verification ---
        check(Has(iss, "VSTO\\Security\\Inclusion"),
            "ui0107: uninstall sweeps OMNIX VSTO inclusion-list entries as fallback");
        check(Count(iss, "Software\\WOW6432Node\\Microsoft\\Office") >= 2,
            "ui0107: final uninstall verification also checks WOW6432Node duplicates");

        // --- Installer: Ready memo discloses task + data folders ---
        check(Has(iss, "logon maintenance task"),
            "ui0107: Ready memo discloses the logon maintenance task");

        // --- Installer: Office opened mid-uninstall is re-checked ---
        check(Count(iss, "IsProcessRunning('excel.exe')") >= 3,
            "ui0107: uninstall re-checks Office processes after InitializeUninstall");

        // --- Helpers: pre-existing Office is never hidden/quit by verify ---
        check(Has(verifyPs, "GetActiveObject") && Has(verifyPs, "preExisting"),
            "ui0107: post-install verify never hides/quits a pre-existing Office instance");

        // --- Helpers: dev-cert classifier agrees with remover identity ---
        check(Has(classifyPs, "CN=OMNIX"),
            "ui0107: classify-dev-cert requires CN=OMNIX like remove-dev-cert");

        // --- Helpers: empty LOCALAPPDATA never becomes root-relative ---
        check(Has(maintPs, "USERPROFILE") && Has(taskPs, "USERPROFILE"),
            "ui0107: maintenance helpers fall back to USERPROFILE when LOCALAPPDATA is unset");

        // --- UI: every text surface uses themed selection brushes ---
        check(Has(chatXaml, "InlineConfirmDetails") &&
              Count(chatXaml, "SelectionBrush=\"{DynamicResource B.Accent}\"") >= 4,
            "ui0107: InlineConfirmDetails uses themed selection brush");
        check(Count(workspaceXaml, "SelectionBrush") >= 2,
            "ui0107: ReferenceText uses themed selection brush");
        check(Has(controls, "PART_EditableTextBox") &&
              Has(controls, "SelectionBrush=\"{DynamicResource B.Accent}\""),
            "ui0107: editable ComboBox text uses themed selection brush");
        int secretAt = settingsXaml.IndexOf("x:Key=\"Secret\"", StringComparison.Ordinal);
        check(secretAt >= 0 && settingsXaml.IndexOf("SelectionBrush", secretAt,
                  StringComparison.Ordinal) >= 0 &&
              settingsXaml.IndexOf("SelectionBrush", secretAt,
                  StringComparison.Ordinal) < secretAt + 900,
            "ui0107: PasswordBox (Secret style) uses themed selection brush");
        check(Has(contrastGate, "no themed SelectionBrush"),
            "ui0107: contrast gate fails on a text surface without themed selection");

        // --- UI: submenu opens on the correct side in RTL ---
        check(Has(chatXaml, "PART_Popup") && Has(chatXaml, "Value=\"Left\""),
            "ui0107: submenu popup placement flips to Left in RTL");

        // --- UI: RTL physical-margin particles ---
        check(!Has(aboutXaml, "Margin=\"0,0,10,0\""),
            "ui0107: About social icons keep their gap on the text side in RTL");
        check(!Has(settingsXaml, "Margin=\"24,2,0,6\""),
            "ui0107: monitor note indent follows FlowDirection");
        check(!Has(workspaceXaml, "Text=\"▾\" Margin=\"4,0,0,0\""),
            "ui0107: Templates chevron gap follows FlowDirection");

        // --- UI: menu separator themed for dark pane ---
        check(Has(controls, "TargetType=\"Separator\""),
            "ui0107: menu Separator uses theme border colour");

        // --- UI: tiny time label raised to readable size (Ali larger font) ---
        check(!Has(bubble, "FontSize = 9,"),
            "ui0107: message time label is not 9px");

        // --- Localization: native tag with region suffix ---
        check(LanguageTag.IsPersian("دری-AF") && LanguageTag.IsPersian("فارسی_IR"),
            "ui0107: native dari/farsi tag with region suffix is Persian");
        check(!LanguageTag.IsPersian("دریچه") && !LanguageTag.IsPersian("false"),
            "ui0107: lookalike tags stay English");

        // --- Hunter batch: table tint, delete ambiguity, RTL sides ---
        check(Has(bubble, "TableRowGroup") && Has(bubble, "TableCell"),
            "ui0107: user markdown table body cells get the line tint (not white-on-white)");
        string chatCs = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        check(Count(chatCs, "BidiText.ForUi(title, persianMenu)") >= 2,
            "ui0107: All-chats delete items are bidi-isolated like the open list");
        check(Has(chatCs, "ConfirmDestructive(\n                            \"S.Chat.DeleteChat\", \"S.Chat.DeleteChat\","),
            "ui0107: delete-chat confirmation names the exact chat");
        check(Has(bubble, "IsTabStop = false"),
            "ui0107: bubble bodies are not 100 keyboard tab stops");
        check(Has(bubble, "_rangeSelected"),
            "ui0107: SetRangeSelected is guarded against unchanged state");
        check(Has(chatCs, "ScrollBar"),
            "ui0107: transcript scrollbar drag does not start text selection");
        string controller = Read(root, "src/OMNIX.Core/Ui/WorkspaceController.cs");
        check(Has(controller, "sessionDeleted"),
            "ui0107: partial delete failure cannot resurrect the current chat");
        check(Has(controller, "sessionId == _currentSessionId"),
            "ui0107: opening the already-current chat is a no-op");
        check(Has(chatXaml, "MinHeight=\"24\"") && !Has(chatXaml, "MinHeight=\"22\""),
            "ui0107: menu items meet the 24px target");
        check(Has(controls, "VerticalScrollBarVisibility=\"Auto\""),
            "ui0107: combo dropdown scrollbar only when needed");
        check(Has(bubble, "ShowOnDisabled"),
            "ui0107: disabled journal Reject tooltip explains itself");
        string settingsCs = Read(root, "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
        check(Has(settingsCs, "UiDigits(settings.HistoryMaxMessages"),
            "ui0107: history limit boxes show UI digits");
        check(Has(settingsCs, "SelectedIndex"),
            "ui0107: provider dropdown opens at the selected provider");

        // --- Pure logic: duration, direction cap, cache key parity ---
        string faDur = ActivityLabels.FormatDuration(
            TimeSpan.FromSeconds(3.2), "fa");
        check(faDur.IndexOf('٫') >= 0 && faDur.IndexOf('.') < 0,
            "ui0107: fa duration uses the Persian decimal separator");
        string longDur = ActivityLabels.FormatDuration(
            TimeSpan.FromMinutes(61), "en");
        check(longDur.StartsWith("1:01:00", StringComparison.Ordinal),
            "ui0107: duration rolls over to hours at 60 minutes");
        check(SystemCardCache.KeyFor("دری", "Excel") ==
              SystemCardCache.KeyFor("fa-AF", "Excel"),
            "ui0107: system-card cache key uses LanguageTag parity");
        string bigRtl = new string('a', 9000) + " سلام دنیا این یک متن فارسی است";
        check(Has(contrastGate, "hover opacity"),
            "ui0107: contrast gate bounds hover/pressed opacity");
        check(!TextDirection.IsRtl(bigRtl, true),
            "ui0107: direction scan is capped, not whole-answer regex");
    }
}
