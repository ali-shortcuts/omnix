using System;
using System.IO;
using OMNIX.Core.Ui;
using OMNIX.Core.Util;

// Lane UI/installer bug hunt 2026-12-25 06:07 Kabul (base 6db2317).
// Backlog noted, not rebuilt here: check-for-updates UI absent in
// this lane tree (integration divergence); ClickOnce relative form
// and maintenance retry need real-Windows confirmation.
// Fresh particle hunt:
//  1. Settings numeric overflow: a typed 9999999999 (or fa digits)
//     overflowed int.TryParse, so the limit silently fell back to
//     the default instead of clamping to the maximum; a huge
//     negative likewise fell back instead of clamping to minimum.
//     SafeMonitorToken recorded short key-shaped values verbatim
//     (AWS AKIA/ASIA 20-char ids, Slack xoxb-, GitLab glpat-,
//     Stripe sk_live_, JWT eyJ...) because the known-prefix gate
//     required length >= 32. Business locale kept bidi override /
//     isolate marks that are persisted and injected into prompts
//     (display-spoofing / prompt-section forgery surface).
//  2. AppDataPaths.ResolveBase trimmed only for the rooted check
//     but returned the untrimmed candidate: a USERPROFILE / known
//     folder with surrounding spaces (setx artefact) built the
//     OMNIX tree under a spaced path the uninstaller never sweeps
//     (DPAPI keys survive). A share-less UNC base ("\\server")
//     was accepted as rooted and combined into an invalid tree.
//  3. ThemeManager.WindowsPrefersDark read only an int
//     AppsUseLightTheme: when only SystemUsesLightTheme exists
//     (or the value is REG_QWORD/string), System mode stayed
//     light on a dark Windows. Source-contract checks (WPF).
internal static class BughuntUi0607Dec25Tests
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
        check(root != null, "ui0607dec25: repo root found");
        if (root == null) return;

        // 1a. Overflow saturates, then ParseHistoryLimit clamps.
        int parsed;
        check(SettingsInput.TryParseLocalizedInt("9999999999", out parsed)
              && parsed == int.MaxValue,
            "ui0607dec25: huge number saturates high");
        check(SettingsInput.ParseHistoryLimit("۹۹۹۹۹۹۹۹۹۹", 500,
                  SettingsInput.MinHistoryMessages,
                  SettingsInput.MaxHistoryMessages)
              == SettingsInput.MaxHistoryMessages,
            "ui0607dec25: huge fa number clamps to max not fallback");
        check(SettingsInput.ParseHistoryLimit("-9999999999", 500,
                  SettingsInput.MinHistoryMessages,
                  SettingsInput.MaxHistoryMessages)
              == SettingsInput.MinHistoryMessages,
            "ui0607dec25: huge negative clamps to min not fallback");
        check(!SettingsInput.TryParseLocalizedInt("9999999999x", out parsed),
            "ui0607dec25 guard: huge garbage still rejected");
        check(SettingsInput.TryParseLocalizedInt("۵۰۰", out parsed)
              && parsed == 500,
            "ui0607dec25 guard: normal fa number unchanged");

        // 1b. Short / separator-carrying key shapes never recorded.
        check(SettingsInput.SafeMonitorToken(
                  "AK" + "IAIOSFODNN7EXAMPLE") == "<invalid>",
            "ui0607dec25: aws access key id not recorded");
        check(SettingsInput.SafeMonitorToken(
                  "xox" + "b-1234567890-abcdefghij") == "<invalid>",
            "ui0607dec25: slack token not recorded");
        check(SettingsInput.SafeMonitorToken(
                  "glpat" + "-abcdefghijklmnopqrst") == "<invalid>",
            "ui0607dec25: gitlab token not recorded");
        check(SettingsInput.SafeMonitorToken(
                  "sk" + "_live_abcdefghijklmnopqrst") == "<invalid>",
            "ui0607dec25: stripe live key not recorded");
        check(SettingsInput.SafeMonitorToken(
                  "eyJ" + "hbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.signaturepart")
              == "<invalid>",
            "ui0607dec25: jwt not recorded");
        check(SettingsInput.SafeMonitorToken("gemini-2.5-flash")
              == "gemini-2.5-flash",
            "ui0607dec25 guard: real model id still recorded");

        // 1c. Bidi override/isolate marks stripped from locale.
        string locale = SettingsInput.NormalizeBusinessLocale(
            "Afghanistan\u202E; Dari\u2066; AFN\u202C");
        check(locale.IndexOf('\u202E') < 0 &&
              locale.IndexOf('\u2066') < 0 &&
              locale.IndexOf('\u202C') < 0 &&
              locale.IndexOf("Dari") >= 0,
            "ui0607dec25: business locale bidi marks stripped");

        // 2. AppDataPaths: trimmed return, share-less UNC rejected.
        check(AppDataPaths.ResolveBase("", "  C:\\Users\\Ali  ",
                  false, "") ==
              Path.Combine("C:\\Users\\Ali", "AppData", "Local"),
            "ui0607dec25: spaced userprofile trimmed");
        check(AppDataPaths.ResolveBase(" C:\\Users\\Ali\\AppData\\Local ",
                  "", false, "") == "C:\\Users\\Ali\\AppData\\Local",
            "ui0607dec25: spaced known folder trimmed");
        check(AppDataPaths.ResolveBase("\\\\server", "", false,
                  "C:\\Temp") == "C:\\Temp",
            "ui0607dec25: share-less unc base rejected");
        check(AppDataPaths.ResolveBase("\\\\server\\share\\profile",
                  "", true, "") == "\\\\server\\share\\profile",
            "ui0607dec25 guard: real unc profile kept");
        check(AppDataPaths.ResolveBase("\\Users\\Ali", "", false, "")
              == string.Empty,
            "ui0607dec25 guard: drive-relative still rejected");

        // 3. Theme: SystemUsesLightTheme fallback, non-int values.
        string theme = Read(root,
            "src/OMNIX.Core/Theming/ThemeManager.cs") +
            Read(root,
            "src/OMNIX.Core/Theming/ThemeRegistryValue.cs");
        check(Has(theme, "SystemUsesLightTheme"),
            "ui0607dec25: theme system-light fallback read");
        check(Has(theme, "v is long") || Has(theme, "Convert.ToInt64"),
            "ui0607dec25: theme qword value accepted");
        check(Has(theme, "AppsUseLightTheme"),
            "ui0607dec25 guard: apps light theme still primary");

        // Guards: Ali pane rules still hold in this tree.
        string en = Read(root,
            "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root,
            "src/OMNIX.Core/Localization/Strings-fa.xml");
        check(!Has(en, "Still waiting") && !Has(fa, "Still waiting"),
            "ui0607dec25 guard: no still-waiting text");
        string ws = Read(root,
            "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml");
        int chat = ws.IndexOf("TabChat", StringComparison.Ordinal);
        int templates = ws.IndexOf("TemplatesButton",
            StringComparison.Ordinal);
        int settings = ws.IndexOf("TabSettings",
            StringComparison.Ordinal);
        int menu = ws.IndexOf("WorkspaceMenuButton",
            StringComparison.Ordinal);
        check(chat >= 0 && chat < templates && templates < settings &&
              settings < menu,
            "ui0607dec25 guard: top row chat templates settings menu");
        check(!Has(ws, "CheckForUpdates") &&
              !Has(ws, "check-for-updates"),
            "ui0607dec25 backlog: check-for-updates absent in lane");
    }
}
