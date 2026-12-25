using System;
using System.IO;
using OMNIX.Core.Localization;
using OMNIX.Core.Ui;

// Lane UI/installer/localization bug hunt 2026-12-24 03:37 Kabul
// (base 5b38e4c): pure-logic checks plus source-contract checks for
// the WPF/installer surfaces the Linux harness cannot compile or run.
internal static class BughuntUi0337Tests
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

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui0337: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer/installer.iss");
        string maint = Read(root, "build/install-maintenance-task.ps1");
        string chat = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string settings = Read(root,
            "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
        string controller = Read(root,
            "src/OMNIX.Core/Ui/WorkspaceController.cs");
        string bubble = Read(root, "src/OMNIX.Core/Ui/ChatBubble.cs");
        string theme = Read(root,
            "src/OMNIX.Core/Theming/ThemeManager.cs");
        string strings = Read(root,
            "src/OMNIX.Core/Localization/Strings.cs");
        string markdown = Read(root,
            "src/OMNIX.Core/Ui/Markdown/MarkdownRenderer.cs");
        string en = Read(root, "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root, "src/OMNIX.Core/Localization/Strings-fa.xml");

        // --- Settings reload honesty ---
        check(Has(settings, "TryReloadSettings") &&
              Has(settings, "\"settings_reload\", \"failed\"") &&
              Has(settings, "Logger.Error(\"ui\", \"Settings reload failed"),
            "ui0337: settings reload failure emits monitor particle");
        check(Has(settings, "\"settings_pending_save\", \"reload_failed\"") &&
              Has(settings, "\"settings_save\",\n                    \"reload_failed\""),
            "ui0337: stale-control saves abort on reload failure");
        check(Has(settings, "reloaded ? \"success\" : \"failed\"") &&
              !Has(settings, "\"settings_external_applied\", \"success\""),
            "ui0337: external-applied success only after real reload");
        check(!Has(settings, "\"provider=\" + (_displayedProviderId"),
            "ui0337: provider token in settings particles is sanitized");

        // --- Theme/language wedge self-heal ---
        check(Has(theme, "_themeApplyFailures <= 3") &&
              Has(theme, "_lastEffectiveTheme = null; // poll retries"),
            "ui0337: failed theme apply retries via poll, bounded");
        check(Has(controller, "_appliedLanguage = null;") &&
              Has(controller, "apply_language_outcome"),
            "ui0337: half-applied language switch clears applied marker");
        check(Has(strings, "LanguageChanged handler failed") &&
              Has(strings, "using OMNIX.Core.Logging;"),
            "ui0337: language handler failure emits particle");

        // --- Copy failures ---
        check(Has(chat, "Ctrl+C copy failed") &&
              Has(chat, "copy_selection_outcome") &&
              Has(chat, "Range copy failed") &&
              Has(chat, "copy_range_outcome"),
            "ui0337: both Ctrl+C copy paths report failure + particle");
        check(Has(controller, "Copy conversation failed") &&
              Has(controller, "copy_conversation_outcome"),
            "ui0337: copy-conversation failure emits particle");

        // --- Menu/sync bounds and particles ---
        check(Has(chat, "MaxModelMenuItems = 200") &&
              Has(chat, "S.Settings.ModelsMoreMenu") &&
              Has(chat, "omitted++"),
            "ui0337: model menu capped, overflow submenu (ui1037)");
        check(Has(chat, "SyncModelButton failed") &&
              Has(chat, "RefreshSkillPicker failed"),
            "ui0337: model/skill sync failures emit particles");

        // --- Bidi spoofing on decision surfaces (pure + contract) ---
        string spoofed = "Sheet\u202Egnp.exe";
        check(BidiText.StripSpoofingControls(spoofed).IndexOf('\u202E') < 0,
            "ui0337: strip removes U+202E override");
        check(BidiText.StripSpoofingControls(
                "\u0645\u06CC\u200C\u062E\u0648\u0627\u0647\u0645")
                .IndexOf('\u200C') >= 0,
            "ui0337: strip keeps Persian ZWNJ");
        check(Has(bubble, "StripSpoofingControls(\n                    !string.IsNullOrEmpty(entry.TargetLabel)") &&
              Has(bubble, "StripSpoofingControls(\n                            TruncateForTooltip(entry.Before))"),
            "ui0337: journal target/before-after stripped");
        check(Has(bubble, "StripSpoofingControls(\n                    (string.IsNullOrEmpty(citation.Label)"),
            "ui0337: citation chip text stripped");

        // --- Markdown plain fallback bounded ---
        check(Has(markdown, "MaxPlainRenderBlocks = 2000") &&
              Has(markdown, "MaxPlainRenderChars = 240000") &&
              Has(markdown, "S.Chat.RenderTruncated"),
            "ui0337: plain markdown fallback bounded + stated");
        check(Has(en, "S.Chat.RenderTruncated") &&
              Has(fa, "S.Chat.RenderTruncated"),
            "ui0337: truncation note localized fa+en");

        // --- SettingsInput surrogate-safe cap (pure) ---
        string pair = new string('a', 199) + "\U0001F600" +
            new string('b', 50);
        string capped = SettingsInput.NormalizeBusinessLocale(pair);
        check(capped.Length == 199 &&
              !char.IsHighSurrogate(capped[capped.Length - 1]),
            "ui0337: business locale cap never splits surrogate pair");
        check(SettingsInput.NormalizeBusinessLocale(
                new string('a', 250)).Length == 200,
            "ui0337: business locale cap still 200 for BMP text");

        // --- Installer: maintenance task false-pass ---
        check(!Has(maint, "Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue"),
            "ui0337: task removal queries never SilentlyContinue");
        check(Has(maint, "CmdletizationQuery_NotFound") &&
              Has(maint, "still running after Stop"),
            "ui0337: task absence distinguished, running instance waited");

        // --- Installer: env sweep safety ---
        check(Has(iss, "function SafeEnvSweepBase") &&
              Has(iss, "SafeEnvSweepBase(TempDir)") &&
              Has(iss, "SafeEnvSweepBase(TmpDir)") &&
              Has(iss, "SafeEnvSweepBase(ProfileDir)"),
            "ui0337: TEMP/TMP/USERPROFILE sweeps validated rooted");
        check(Has(iss, "Slashes >= 4") && Has(iss, "Length(S) > 3"),
            "ui0337: UNC share-root and drive-root bases rejected");

        // --- Installer: cert fallback verified + final verify ---
        check(Has(iss, "still present in CurrentUser certificate store after") &&
              Has(iss, "DevCertThumbprintForVerify"),
            "ui0337: certutil fallback read back + warned");
        check(Has(iss, "development certificate remains in"),
            "ui0337: final uninstall verification checks cert store");

        // --- Installer: sendable events redaction ---
        check(Has(iss, "'{%USERPROFILE}')") &&
              Has(iss, "\\%USERNAME%\\") &&
              Has(iss, "%APPDATA%"),
            "ui0337: installer events redact profile/username paths");
        check(Has(iss, "Pos('\\.\\', '\\' + S + '\\')") &&
              Has(iss, "Copy(S, 1, 4) = '\\\\?\\'"),
            "ui0337: dot-component and extended-path sweep bases rejected");
        check(Has(iss, "unsafe TEMP base, not swept") &&
              Has(iss, "unsafe TMP base, not swept") &&
              Has(iss, "unsafe USERPROFILE base, not swept"),
            "ui0337: unsafe env base with tree reported as residue");
        check(Has(iss, "Verification only reports, never deletes"),
            "ui0337: final verify never hides unsafe-base residue");
    }
}
