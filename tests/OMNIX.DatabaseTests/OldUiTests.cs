using System;
using System.IO;
using OMNIX.Core.Localization;
using OMNIX.Core.Ui;

// Old-code audit lane C (shared UI): pure-logic tests for the fixes
// plus source contracts for the WPF-only parts that cannot run on
// Linux (dialog alignment/scroll, destructive confirmations, HC
// theme syntax, dead resources). Real WPF rendering stays unproven
// until the Windows/Office acceptance run.
public static class OldUiTests
{
    private static string Read(params string[] parts)
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int up = 0; up < 6; up++)
        {
            string path = cwd;
            foreach (string part in parts) path = Path.Combine(path, part);
            if (File.Exists(path)) return File.ReadAllText(path);
            cwd = Path.GetDirectoryName(cwd);
            if (cwd == null) break;
        }
        return string.Empty;
    }

    public static void Run(Action<bool, string> check)
    {
        if (check == null) return;

        // --- SettingsInput: fa digits, clamps, Instant preservation ---
        check(SettingsInput.ParseHistoryLimit("۵۰۰", 30, 10, 5000) == 500,
            "old-ui: history limit accepts Persian digits");
        check(SettingsInput.ParseHistoryLimit("٥٠٠", 30, 10, 5000) == 500,
            "old-ui: history limit accepts Arabic-Indic digits");
        check(SettingsInput.ParseHistoryLimit("100000000", 500, 10, 5000) == 5000,
            "old-ui: history limit clamped to max");
        check(SettingsInput.ParseHistoryLimit("-5", 500, 10, 5000) == 10,
            "old-ui: history limit clamped to min");
        check(SettingsInput.ParseHistoryLimit("abc", 500, 10, 5000) == 500
            && SettingsInput.ParseHistoryLimit("", 30, 1, 3650) == 30
            && SettingsInput.ParseHistoryLimit(null, 30, 1, 3650) == 30,
            "old-ui: history limit garbage/blank keeps fallback");
        check(SettingsInput.ExecutionDelayForSave(true, false, 100, 1) == 1,
            "old-ui: Settings save preserves chat Instant (1 ms)");
        check(SettingsInput.ExecutionDelayForSave(true, false, 800, 1) == 800,
            "old-ui: moved slider wins over Instant");
        check(SettingsInput.ExecutionDelayForSave(false, false, 800, 800) == 0,
            "old-ui: visible steps off means no delay");
        check(SettingsInput.ExecutionDelayForSave(false, true, 100, 0) == 800
            && SettingsInput.ExecutionDelayForSave(true, true, 1500, 1500) == 1500,
            "old-ui: teaching floor 800 ms");
        check(SettingsInput.NormalizeBusinessLocale("  ") ==
                SettingsInput.DefaultBusinessLocale
            && SettingsInput.NormalizeBusinessLocale(" Kabul ") == "Kabul",
            "old-ui: blank business locale falls back to Afghan default");

        // --- TextDirection: non-Latin LTR scripts, Hebrew RTL ---
        check(TextDirection.FirstStrongIsRtl("Привет") == false
            && TextDirection.FirstStrongIsRtl("你好") == false
            && TextDirection.FirstStrongIsRtl("Γειά") == false,
            "old-ui: Cyrillic/CJK/Greek are strong LTR");
        check(TextDirection.FirstStrongIsRtl("שלום") == true,
            "old-ui: Hebrew is strong RTL");
        check(!TextDirection.IsRtl("Привет мир, это ответ", true),
            "old-ui: Russian answer in fa UI stays LTR");
        check(BidiText.IsolateRtl("say שלום now")
                .Contains("\u2067שלום\u2069"),
            "old-ui: Hebrew run isolated in English text");

        // --- Source contracts: WPF-only fixes ---
        string hc = Read("src", "OMNIX.Core", "Theming", "Themes",
            "HighContrast.xaml");
        check(hc.Contains("<x:Static x:Key=\"C.Background\" Member=\"SystemColors.WindowColor\"")
            && hc.Contains("SystemColors.WindowColorKey"),
            "old-ui: HC theme uses documented x:Static + live ColorKey brushes");
        string dialogs = Read("src", "OMNIX.Core", "Ui", "Dialogs",
            "OmnixDialogs.cs");
        check(dialogs.Contains("ConfirmDestructive")
            && dialogs.Contains("MakeScrollable")
            && dialogs.Contains("fa ? HorizontalAlignment.Left"),
            "old-ui: dialogs confirm destructive, scroll, RTL-align buttons");
        string chat = Read("src", "OMNIX.Core", "Ui", "Views",
            "ChatView.xaml.cs");
        check(chat.Contains("ConfirmDestructive(")
            && chat.Contains("e.ImeProcessedKey == Key.None"),
            "old-ui: Clear confirms; IME Enter does not send");
        string about = Read("src", "OMNIX.Core", "Ui", "Views",
            "AboutView.xaml.cs");
        check(about.Contains("ConfirmDestructive(")
            && about.Contains("public void OnShown()"),
            "old-ui: Delete recipes confirms; About refreshes on show");
        string workspace = Read("src", "OMNIX.Core", "Ui", "Views",
            "WorkspaceView.xaml");
        check(workspace.Length > 0 && !workspace.Contains("AccentButton"),
            "old-ui: dead AccentButton style removed");
        string settings = Read("src", "OMNIX.Core", "Ui", "Views",
            "SettingsView.xaml.cs");
        check(settings.Length > 0 && !settings.Contains("BuildProviderSummary")
            && settings.Contains("SettingsInput.ParseHistoryLimit"),
            "old-ui: dead provider summary removed; limits via SettingsInput");
        string markdown = Read("src", "OMNIX.Core", "Ui", "Markdown",
            "MarkdownRenderer.cs");
        check(markdown.Contains("\"B.CodeString\"")
            && markdown.Contains("\"B.CodeNumber\"")
            && markdown.Contains("langNorm == \"python\""),
            "old-ui: code string/number brushes used; python comments");
        string en = Read("src", "OMNIX.Core", "Localization", "Strings-en.xml");
        check(en.Contains("Follow the channels below"),
            "old-ui: About channels are below the text, not above");

        // --- Compile contract: WorkspaceView.Settings property shadows
        // the OMNIX.Core.Settings namespace, so the theme toggle must
        // use unqualified SettingsManager/ThemeMode via the using.
        // The qualified form is CS1061 on Windows (CI, v0.2) and the
        // Linux harness never compiles this WPF file, hence the pin.
        string workspaceCode = Read("src", "OMNIX.Core", "Ui", "Views",
            "WorkspaceView.xaml.cs");
        // Theme toggle moved into the menu (ChatView): the top row is
        // exactly Chat/Templates/Settings/menu. ChatView has no
        // Settings property shadowing the namespace, so the qualified
        // form is safe there; WorkspaceView must still never use it.
        string chatCode = Read("src", "OMNIX.Core", "Ui", "Views",
            "ChatView.xaml.cs");
        check(chatCode.Contains("OnMenuToggleTheme")
            && chatCode.Contains("OMNIX.Core.Settings.ThemeMode.Light")
            && !workspaceCode.Contains("ThemeToggleButton"),
            "old-ui: theme toggle in menu, top row exact, no shadowed types");
        check(!workspaceCode.Contains("Settings.SettingsManager")
            && !workspaceCode.Contains("Settings.ThemeMode"),
            "old-ui: WorkspaceView never qualifies via shadowed Settings property");
        check(settings.Contains("public void ApplyExternalSettings(")
            && settings.Contains("public void FocusProviderApiKey(")
            && settings.Contains("public void ApplyProviderPreset(")
            && settings.Contains("public void MarkConnectionTestSuccess(")
            && settings.Contains("public void MarkConnectionTestFailure(")
            && settings.Contains("public void MarkConnectionTestStale("),
            "old-ui: SettingsView exposes external-settings/preset/test-state API");
    }
}
