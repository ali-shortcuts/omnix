using System;
using System.IO;

// Bughunt ui2207 (2026-12-23 22:07 Kabul): clears the 21:07 UI backlog
// (Tools cards were focusable Borders with no UIA Invoke pattern;
// different-account elevation undetected; broken install with a
// missing DLL dead-ended IsSafeAppDir) + revealed API key stayed in
// plain text after leaving Settings. Source contracts for
// WPF/installer paths that cannot run on Linux.
public static class BughuntUi2207IntTests
{
    private static string ReadSource(string relative)
    {
        var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
        {
            string path = Path.Combine(dir.FullName, relative);
            if (File.Exists(path)) return File.ReadAllText(path);
        }
        return string.Empty;
    }

    public static void Run(Action<bool, string> check)
    {
        if (check == null) return;
        string hero = ReadSource(
            "src/OMNIX.Core/Ui/Views/ChatView.HeroTools.cs");
        string chatXaml = ReadSource(
            "src/OMNIX.Core/Ui/Views/ChatView.xaml");
        string settings = ReadSource(
            "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
        string iss = ReadSource("installer/installer.iss");
        string update = ReadSource(
            "src/OMNIX.Core/Ui/Views/WorkspaceView.Update.cs");
        string chat = ReadSource(
            "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        check(hero.Length > 0 && chatXaml.Length > 0 &&
              settings.Length > 0 && iss.Length > 0,
            "ui2207 sources readable");

        // --- Tools cards: real Button = UIA Invoke + button role ---
        check(hero.Contains("var card = new Button") &&
              hero.Contains("FindResource(\"ToolCardStyle\")") &&
              hero.Contains("card.Click +=") &&
              hero.Contains("card.Content = stack"),
            "ui2207 tools: card is a real Button with Click");
        check(!hero.Contains("card.MouseLeftButtonUp") &&
              !hero.Contains("card.KeyDown") &&
              !hero.Contains("card.GotKeyboardFocus"),
            "ui2207 tools: no Border mouse/key/focus emulation left");
        check(chatXaml.Contains("x:Key=\"ToolCardStyle\"") &&
              chatXaml.Contains("TargetType=\"Button\"") &&
              chatXaml.Contains("IsKeyboardFocused") &&
              chatXaml.Contains("HorizontalContentAlignment\" Value=\"Stretch\""),
            "ui2207 tools: ToolCardStyle template + focus ring + stretch");
        check(hero.Contains("\"OMNIX.ToolCard.\" + entry.Id") &&
              hero.Contains("AutomationProperties.SetName(card,") &&
              hero.Contains("AutomationProperties.SetHelpText(card,"),
            "ui2207 tools: automation id/name/help preserved");

        // --- Broken install stays repairable, foreign folder refused ---
        check(iss.Contains("OmnixDllCount >= 2") &&
              iss.Contains("(OmnixDllCount = 1)") &&
              iss.Contains("office-registration-maintenance.ps1") &&
              iss.Contains("OMNIX.Excel.vsto"),
            "ui2207 installer: broken OMNIX dir (missing DLL) repairable");
        check(!iss.Contains("FileExists(App + '\\OMNIX.Excel.dll') and"),
            "ui2207 installer: all-four-DLL conjunction gone");
        check(iss.Contains("Move your own files out of that folder") &&
              !iss.Contains("Choose an empty folder or the existing OMNIX folder"),
            "ui2207 installer: blocked message gives real manual path (no dir page)");
        check(iss.Contains("Setup will not delete files it did not create"),
            "ui2207 installer: blocked message promises no foreign delete");

        // --- Different-account elevation probe ---
        check(iss.Contains("function RunningAsDifferentAccount(): Boolean;") &&
              iss.Contains("Get-Process explorer -IncludeUserName") &&
              iss.Contains("SESSION_USER_MISMATCH") &&
              iss.Contains("Result := (ResultCode = 3)"),
            "ui2207 installer: session-user mismatch probe");
        check(iss.Contains("if not IsAdmin then exit;") &&
              iss.Contains("$sid -eq 0") &&
              iss.Contains("catch { exit 0 }"),
            "ui2207 installer: probe gated/fail-open (CI, SYSTEM, errors)");
        int probeCalls = 0, at = 0;
        while ((at = iss.IndexOf("if RunningAsDifferentAccount() then",
                   at, StringComparison.Ordinal)) >= 0)
        { probeCalls++; at++; }
        check(probeCalls == 2 &&
              iss.Contains("blocked_different_account") &&
              iss.Contains("CustomMessage('DifferentAccountBlock')"),
            "ui2207 installer: probe blocks setup + uninstall, bilingual msg");
        check(iss.Contains("english.DifferentAccountBlock=") &&
              iss.Contains("Run as different user"),
            "ui2207 installer: DifferentAccountBlock en+fa present");

        // --- Revealed API key re-masks on leaving Settings ---
        check(settings.Contains("public void MaskApiKey()") &&
              settings.Contains("ApiKeyBox.Password = ApiKeyPlainBox.Text;") &&
              settings.Contains("ApiKeyPlainBox.Text = \"\";"),
            "ui2207 settings: MaskApiKey preserves edit, clears plain box");
        check(settings.Contains("IsVisibleChanged +=") &&
              settings.Contains("if (!IsVisible) MaskApiKey();"),
            "ui2207 settings: tab switch / pane hide re-masks key");
        int maskCalls = 0; at = 0;
        while ((at = settings.IndexOf("MaskApiKey();", at,
                   StringComparison.Ordinal)) >= 0)
        { maskCalls++; at++; }
        check(maskCalls >= 2,
            "ui2207 settings: mask wired on hide and unload");
        // --- Installer silent / fail-closed / cert / downgrade ---
        check(iss.Contains("DisableStartupPrompt=yes"),
            "ui2207 installer: silent runs show no startup prompt");
        check(iss.Contains("if not FindFirst(App + '\\*', FindRec) then exit;"),
            "ui2207 installer: unenumerable app dir fails closed");
        check(iss.Contains("no dev-cert marker (production certificate") &&
              !iss.Contains("missing or unreadable; certificate stores"),
            "ui2207 installer: absent cert marker is clean, not residue");
        check(iss.Contains("function InstalledVersionIsNewer") &&
              iss.Contains("DowngradeBlocked") &&
              iss.Contains("DOWNGRADE_BLOCK") &&
              iss.Contains("_is1"),
            "ui2207 installer: downgrade over newer install blocked");

        // --- Update cancel/mutex/throttle ---
        check(update.Contains("_updateSetupRunning") &&
              update.Contains("WatchSetupExit(process, installer, release)") &&
              update.Contains("setup.WaitForExit()"),
            "ui2207 update: mutex/retry held until Setup exits");
        check(update.Contains("if (generation != _updateGeneration)\n                            return; // cancelled before launch") ||
              update.Contains("cancelled before launch"),
            "ui2207 update: generation re-checked before Process.Start");
        check(update.Contains("result.Status == UpdateStatus.UpdateAvailable ||") &&
              update.Contains("result.Status == UpdateStatus.NoUpdate"),
            "ui2207 update: auto-check throttle stamped on result only");
        // --- UI hunter particles ---
        check(chat.Contains("\"B.Surface\"") &&
              chat.Contains("\"B.AccentForeground\""),
            "ui2207 ui: transcript markdown brushes include Surface");
        check(chat.Contains("InlineConfirmCancel.Focus()") &&
              !chat.Contains("InlineConfirmApply.Focus()"),
            "ui2207 ui: inline confirm focuses safe Cancel");
        check(chat.Contains("SetName(\n                    ModeMenuButton") ||
              chat.Contains("ModeMenuButton,\n                    Localization.Strings.T(\"S.A11y.Mode\""),
            "ui2207 ui: mode button announces current mode");
        check(chat.Contains("ModelMenuButton,") &&
              chat.Contains("S.Settings.Models"),
            "ui2207 ui: model button announces current model");
        check(settings.Contains("Focus stays on the eye toggle") &&
              chat.Contains("_toolsSearchTimer.Stop()"),
            "ui2207 ui: eye keeps focus; tools timer stopped on unload");
        check(chat.Contains("timerStatusHadFocus") &&
              chat.Contains("if (timerStatusHadFocus)") &&
              chat.Contains("MessagesScroll.Focus();"),
            "ui2207 ui: status auto-dismiss restores focus");
    }
}
