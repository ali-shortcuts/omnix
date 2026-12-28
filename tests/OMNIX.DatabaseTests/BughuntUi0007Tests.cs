using System;
using System.IO;
using OMNIX.Core.Localization;

// Lane UI/installer/localization bug hunt 2026-12-24 00:07 Kabul
// (base 49cf025): pure-logic checks for localization decisions plus
// source-contract checks for the WPF/installer surfaces the Linux
// harness cannot compile or run.
internal static class BughuntUi0007Tests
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
        string root = RepoRoot();
        check(root != null, "ui0007: repo root found");
        if (root == null) return;
        string chat = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string chatXaml = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml");
        string settingsXaml = Read(root, "src/OMNIX.Core/Ui/Views/SettingsView.xaml");
        string workspaceXaml = Read(root, "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml");
        string bubble = Read(root, "src/OMNIX.Core/Ui/ChatBubble.cs");
        string flat = Read(root, "src/OMNIX.Core/Ui/FlatButton.cs");
        string en = Read(root, "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root, "src/OMNIX.Core/Localization/Strings-fa.xml");
        string iss = Read(root, "installer/installer.iss");
        string maint = Read(root, "build/office-registration-maintenance.ps1");

        // --- LanguageTag: native spellings + suffixed word forms ---
        check(LanguageTag.IsPersian("دری") && LanguageTag.IsPersian("فارسی"),
            "ui0007: native dari/farsi spellings are Persian");
        check(LanguageTag.IsPersian("dari-AF") && LanguageTag.IsPersian("farsi_IR") &&
              LanguageTag.IsPersian("persian-IR"),
            "ui0007: suffixed dari/farsi/persian tags are Persian");
        check(!LanguageTag.IsPersian("دریچه") && !LanguageTag.IsPersian("darling") &&
              !LanguageTag.IsPersian("false"),
            "ui0007: lookalike tags stay English");

        // --- Dead key: no Stop button/hint surface exists (Ali spec) ---
        check(!en.Contains("\"S.Chat.Stop\"") && !fa.Contains("\"S.Chat.Stop\""),
            "ui0007: dead S.Chat.Stop key removed from both tables");
        check(en.Contains("\"S.Chat.Stopping\"") && fa.Contains("\"S.Chat.Stopping\""),
            "ui0007: live S.Chat.Stopping key kept in both tables");

        // --- BidiText: currency/sign/hash stay inside the isolate ---
        check(BidiText.IsolateLtr("قیمت $-50 است").Contains("\u2066$-50\u2069"),
            "ui0007: $-50 isolated whole");
        check(BidiText.IsolateLtr("قیمت -$50 است").Contains("\u2066-$50\u2069"),
            "ui0007: -$50 isolated whole");
        check(BidiText.IsolateLtr("قیمت €50 و £30 است").Contains("\u2066€50\u2069") &&
              BidiText.IsolateLtr("قیمت €50 و £30 است").Contains("\u2066£30\u2069"),
            "ui0007: euro/pound amounts isolated whole");
        check(BidiText.IsolateLtr("زبان C# و C++ است").Contains("\u2066C#\u2069") &&
              BidiText.IsolateLtr("زبان C# و C++ است").Contains("\u2066C++\u2069"),
            "ui0007: C#/C++ trailing symbols stay in isolate");
        check(BidiText.IsolateLtr("فرمول =SUM(A1:A5) است").Contains("\u2066=SUM(A1:A5)\u2069"),
            "ui0007: formula leading = stays in isolate");
        check(BidiText.IsolateLtr("شماره +93 700 است").Contains("\u2066+93 700\u2069"),
            "ui0007: phone leading + stays in isolate");

        // --- TextDirection: colon-glued URL, stray backtick, marks ---
        check(TextDirection.IsRtl(
                "نشانی:https://example.com/very/long/path است", false),
            "ui0007: colon-glued URL does not outvote Persian prose");
        check(TextDirection.IsRtl(
                "a ` stray سلام دنیا سلام دنیا سلام `code` end", false),
            "ui0007: stray backtick does not swallow Persian prose");
        check(TextDirection.FirstStrongIsRtl("०१२३") == null &&
              TextDirection.FirstStrongIsRtl("\u05B0") == null,
            "ui0007: digits/combining marks have no direction");
        check(BidiText.IsolateRtl("a \u05B0 b") == "a \u05B0 b",
            "ui0007: lone Hebrew accent is not wrapped as RTL run");
        check(TextDirection.FirstStrongIsRtl("سلام") == true &&
              TextDirection.FirstStrongIsRtl("hello") == false,
            "ui0007: strong letters still decide direction");

        // --- Pane: transcript theme refresh re-renders visible parts ---
        string refresh = Between(chat, "private void RefreshConversationTheme()",
            "public ContextMenu ActionsMenu");
        check(refresh.Contains("part.Dirty = true") &&
              refresh.IndexOf("part.Dirty = true", StringComparison.Ordinal) <
              refresh.IndexOf("RenderAllTranscriptParts()", StringComparison.Ordinal),
            "ui0007: visible transcript parts marked dirty before theme re-render");
        string renderPart = Between(chat, "foreach (string key in new[]",
            "MarkdownRenderer.Render(doc, text);");
        check(renderPart.Contains("\"B.Surface\"") &&
              renderPart.Contains("\"B.AccentForeground\""),
            "ui0007: transcript markdown brushes include surface/accent-foreground");

        // --- Pane: model menu includes the current unkept selection ---
        string modelMenu = Between(chat, "private void OnModelMenu",
            "private void SelectSavedModel");
        check(modelMenu.Contains("SavedModels") &&
              modelMenu.Contains("currentListed") &&
              modelMenu.Contains("IsChecked = true"),
            "ui0007: model menu lists current model even when not kept");

        // --- Pane: activity box stays closed over inline confirm ---
        check(chat.Contains("_inlineConfirmTcs == null") &&
              Between(chat, "Live activity stays open while busy",
                      "bool terminal =").Contains("_inlineConfirmTcs == null"),
            "ui0007: activity detail does not reopen over inline confirm");

        // --- Pane: theme toggle flips on effective theme (System) ---
        string toggle = Between(chat, "private void OnMenuToggleTheme",
            "private bool TranscriptVisible");
        check(toggle.Contains("IsDarkEffective"),
            "ui0007: theme toggle flips on effective, not stored, mode");

        // --- Pane: Templates is a short tab, spacer takes the slack ---
        string header = Between(workspaceXaml, "Grid.ColumnDefinitions",
            "TabSettings");
        check(header.Contains("<ColumnDefinition Width=\"Auto\" />\n                    <ColumnDefinition Width=\"Auto\" />") &&
              header.Contains("<ColumnDefinition Width=\"*\" />") &&
              !header.Contains("HorizontalAlignment=\"Stretch\""),
            "ui0007: Templates tab is Auto-width with a star spacer");

        // --- Pane: FlatButton honours content alignment ---
        check(flat.Contains("HorizontalContentAlignment") &&
              flat.Contains("VerticalContentAlignment") &&
              !flat.Contains("HorizontalAlignment.Center"),
            "ui0007: FlatButton presenter binds content alignment");

        // --- Selection colour follows the theme, never hardcoded ---
        check(!chatXaml.Contains("007AFF") && !settingsXaml.Contains("007AFF") &&
              !workspaceXaml.Contains("007AFF") && !bubble.Contains("0x7A"),
            "ui0007: no hardcoded #007AFF selection colour remains");
        check(chatXaml.Contains("SelectionBrush=\"{DynamicResource B.Accent}\""),
            "ui0007: selection brush is the theme accent");

        // --- Streaming preview: one isolate over accumulated text ---
        string streaming = Between(bubble, "public void AppendStreamingText",
            "public void ReplaceText");
        check(streaming.Contains("ForUi(_rawText") &&
              !streaming.Contains("ForUi(chunk"),
            "ui0007: streaming preview isolates accumulated text, not chunks");

        // --- Installer: IsSafeAppDir identity, no unins000-only trust ---
        string safeDir = Between(iss, "function IsSafeAppDir",
            "function PrepareToInstall");
        // ui1237dec25: identity predicate extracted so the
        // uninstall sweep shares it; IsSafeAppDir calls it.
        string identity = Between(iss,
            "function AppHasOmnixIdentity",
            "function IsSafeAppDir");
        check(!safeDir.Contains("unins000.exe") &&
              safeDir.Contains("AppHasOmnixIdentity(App)") &&
              identity.Contains("OMNIX.Core.dll") &&
              identity.Contains("OMNIX.Word.dll") &&
              identity.Contains("OMNIX.PowerPoint.dll"),
            "ui0007: IsSafeAppDir needs OMNIX identity, accepts partial hosts");

        // --- Installer: Ready memo states the real {app} ---
        string memo = Between(iss, "function UpdateReadyMemo",
            "procedure CurStepChanged");
        check(memo.Contains("ExpandConstant('{app}')") &&
              !memo.Contains("Programs\\OMNIX"),
            "ui0007: Ready memo uses the actual install folder");

        // --- Installer: silent Lite never downloads without consent ---
        check(iss.Contains("ALLOWVSTODOWNLOAD") &&
              Between(iss, "if WizardSilent", "DownloadTemporaryFile")
                  .Contains("ALLOWVSTODOWNLOAD"),
            "ui0007: silent VSTO download needs explicit consent parameter");

        // --- Installer: downgrade over a newer install is blocked ---
        check(iss.Contains("DOWNGRADE_BLOCK") &&
              iss.Contains("DisplayVersion") &&
              iss.Contains("CompareVersionText"),
            "ui0007: installer blocks silent downgrade");

        // --- Installer: clean uninstall removes stale residue report,
        //     final verification also reads back TEMP/TMP trees ---
        string verify = Between(iss, "procedure VerifyUninstallComplete",
            "procedure CurUninstallStepChanged");
        check(verify.Contains("DeleteFile(ReportPath)") &&
              verify.Contains("{%TEMP}") && verify.Contains("{%TMP}"),
            "ui0007: uninstall verify covers temp trees and stale report");

        // --- Maintenance: pair-only ownership only when manifest empty ---
        string owned = Between(maint, "function Test-OwnedRegistrationKey",
            "function Get-OwnedLegacyRegistrationPaths");
        check(owned.Contains("[string]::IsNullOrWhiteSpace($manifest)") &&
              owned.IndexOf("IsNullOrWhiteSpace($manifest)",
                  StringComparison.Ordinal) <
              owned.IndexOf("'OMNIX AI Office'", StringComparison.Ordinal),
            "ui0007: maintenance pair-only ownership requires empty manifest");
    }
}
