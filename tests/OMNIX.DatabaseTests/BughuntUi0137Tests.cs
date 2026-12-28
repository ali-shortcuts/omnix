using System;
using System.IO;
using OMNIX.Core.Localization;
using OMNIX.Core.Ui;

// Lane UI/installer/localization bug hunt 2026-12-24 01:37 Kabul
// (base 44730a8): pure-logic checks plus source-contract checks for
// the WPF/installer surfaces the Linux harness cannot compile or run.
internal static class BughuntUi0137Tests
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
        check(root != null, "ui0137: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer/installer.iss");
        string chatXaml = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml");
        string chatCs = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string settingsCs = Read(root, "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
        string workspaceCs = Read(root, "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml.cs");
        string aboutCs = Read(root, "src/OMNIX.Core/Ui/Views/AboutView.xaml.cs");
        string aboutXaml = Read(root, "src/OMNIX.Core/Ui/Views/AboutView.xaml");
        string bubble = Read(root, "src/OMNIX.Core/Ui/ChatBubble.cs");
        string dialogs = Read(root, "src/OMNIX.Core/Ui/Dialogs/OmnixDialogs.cs");
        string controller = Read(root, "src/OMNIX.Core/Ui/WorkspaceController.cs");
        string errors = Read(root, "src/OMNIX.Core/Errors/OmnixErrors.cs");
        string en = Read(root, "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root, "src/OMNIX.Core/Localization/Strings-fa.xml");
        string taskPs = Read(root, "build/install-maintenance-task.ps1");
        string verifyPs = Read(root, "build/post-install-verify.ps1");

        // --- Localization pure logic ---
        check(LanguageTag.IsPersian("fas") && LanguageTag.IsPersian("pes-IR") &&
              !LanguageTag.IsPersian("past") && !LanguageTag.IsPersian("fao"),
            "ui0137: ISO fas/pes tags are Persian, lookalikes are not");
        check(TextDirection.FirstStrongIsRtl(new string('1', 25000) + "سلام") == null,
            "ui0137: first-strong scan is bounded (no O(n^2) streaming)");
        string hourFa = ActivityLabels.FormatDuration(
            TimeSpan.FromMinutes(61), "fa");
        check(hourFa.IndexOf("ساعت", StringComparison.Ordinal) >= 0 &&
              ActivityLabels.FormatDuration(TimeSpan.FromMinutes(61), "en")
                  .EndsWith("h", StringComparison.Ordinal),
            "ui0137: h:mm:ss duration is labelled hours, not minutes");
        check(SettingsInput.ParseHistoryLimit("۱٬۰۰۰", 500, 10, 5000) == 1000 &&
              SettingsInput.ParseHistoryLimit("1,000", 500, 10, 5000) == 1000,
            "ui0137: thousands separators in history limits parse");
        check(SettingsInput.NormalizeBusinessLocale(new string('x', 500)).Length == 200,
            "ui0137: business locale is length-bounded");
        check(SettingsInput.ExecutionDelayForSave(true, false, 99999, 99999) == 5000,
            "ui0137: execution delay inputs are clamped");
        check(ExecutionSpeed.FormatElapsed(TimeSpan.FromDays(365)) == "99:59:59",
            "ui0137: elapsed clock clamps instead of overflowing");
        check(Count(en, "x:Key=") == Count(fa, "x:Key=") &&
              Has(en, "S.Privacy.Declined") && Has(fa, "S.Privacy.Declined") &&
              Has(en, "S.Settings.CloudflareAccountId") &&
              Has(fa, "S.Settings.CloudflareAccountId"),
            "ui0137: fa/en key counts stay equal with new keys");

        // --- PrivacyGate / Cloudflare localization (UI side) ---
        check(Has(errors, "S.Privacy.Declined") && Has(errors, "S.Privacy.NoHandler"),
            "ui0137: PrivacyGate English sentences map to localized text");
        check(!Has(settingsCs, "Enter your Cloudflare account ID") &&
              Has(settingsCs, "S.Settings.CloudflareAccountId"),
            "ui0137: Cloudflare account error is localized");

        // --- Spoofing strip on every approval surface ---
        check(Count(chatCs, "StripSpoofingControls") >= 3,
            "ui0137: inline confirm strips bidi spoofing controls");
        check(Count(dialogs, "StripSpoofingControls") >= 8,
            "ui0137: privacy/handoff/destructive dialogs strip spoofing controls");

        // --- Inline confirm overflow + RTL end side ---
        check(Has(chatXaml, "InlineConfirmSummary\" FontSize=\"11.5\" TextWrapping=\"Wrap\" MaxHeight=\"72\"") &&
              Has(chatXaml, "InlineConfirmButtons"),
            "ui0137: inline-confirm summary is height-capped");
        check(Has(chatCs, "InlineConfirmButtons.HorizontalAlignment"),
            "ui0137: inline-confirm buttons sit on the reading end in RTL");
        check(!Has(chatXaml, "FontSize=\"10\"") && !Has(chatXaml, "FontSize=\"10.5\""),
            "ui0137: no sub-11px text left in ChatView (Ali larger font)");

        // --- Settings: remote guard + model-list coalesce ---
        check(Has(settingsCs, "settings_pending_save\", \"remote_changed\""),
            "ui0137: tab-leave save cannot clobber a remote settings change");
        check(Has(settingsCs, "ScheduleRenderModelList") &&
              Has(settingsCs, "FromMilliseconds(250)"),
            "ui0137: per-result model-list renders are coalesced");

        // --- History persist debounce + clear-all mirror ---
        check(Has(controller, "_persistTimer.Change(600") &&
              Has(controller, "CancelPendingPersist") &&
              Has(controller, "FlushPendingPersist"),
            "ui0137: encrypted history rewrite is debounced off the UI thread");
        check(Count(controller, "_historyStore.Delete(_docKey);") >= 3,
            "ui0137: ClearAllChats deletes the legacy mirror too");

        // --- Bubble alignment / streaming bound ---
        check(Has(bubble, "_timeLabel.HorizontalAlignment = HorizontalAlignment") &&
              Has(bubble, "_rawText.Length > 32768"),
            "ui0137: bubble side follows fa/en switch; streaming isolate bounded");
        check(!Has(bubble, "FontSize = 10.5"),
            "ui0137: bubble header/time raised to 11px");

        // --- Learn / About direction ---
        check(Has(workspaceCs, "ReferenceText.TextAlignment") &&
              Has(workspaceCs, "Math.Max(80,"),
            "ui0137: Learn text aligns with its direction; menu cap fits short panes");
        check(Has(aboutCs, "BidiText.ForUi(") &&
              Has(aboutXaml, "TextTrimming\" Value=\"CharacterEllipsis\""),
            "ui0137: About version isolated; link handles ellipsize");

        // --- Installer ---
        check(Has(iss, "Value := 999999999"),
            "ui0137: downgrade version parse cannot overflow");
        check(Has(iss, "if not FindFirst(App + '\\*', FindRec) then exit;"),
            "ui0137: unenumerable existing folder is not adopted as empty");
        check(Has(iss, "classify-dev-cert.ps1') then") &&
              Has(iss, "orphan dev-cert marker"),
            "ui0137: stale payload script + orphan cert marker swept on upgrade");
        check(Count(iss, "PathEntryExists(ExpandConstant('{userappdata}')") >= 1 &&
              Has(iss, "if SaveStringToFile(ReportPath,"),
            "ui0137: uninstall residue checks links/files; report failure is honest");

        // --- Helpers ---
        check(Has(taskPs, "currentSid") && Has(taskPs, "'^S-1-'"),
            "ui0137: maintenance task user compared by SID/qualified name");
        check(Has(verifyPs, "Math]::Min([int]$collection.Count, 512)") &&
              !Has(verifyPs, "WaitForPendingFinalizers()"),
            "ui0137: post-install COM enumeration capped, no finalizer hang");
    }
}
