using System;
using System.IO;
using OMNIX.Core.Localization;
using OMNIX.Core.Storage;
using OMNIX.Core.Ui;
using OMNIX.Core.Util;

// Lane UI/installer bug hunt 2026-12-25 08:07 Kabul (base 6e67dd7).
// 07:37 backlog first, then fresh flaws nearby:
//  1. AppDataPaths: quoted ("C:\..."), extended-length
//     (\\?\C:\..., \\?\UNC\...), device (\\.\C:\...) and
//     dot-segment bases were rejected (quoted -> temp tree,
//     settings split from the profile) or returned verbatim
//     in a form the uninstall sweep's canonical path never
//     string-matches, so DPAPI settings/history survived.
//  2. LanguageTag: quoted tags ("fa", 'fa-AF', curly/guillemet
//     forms) and POSIX locale forms (fa.UTF-8, fa@modifier)
//     from an imported settings file fell back to English;
//     variation-selector / C0-wrapped tags too.
//  3. DocKeySanitizer: the same document reported as a
//     file: URI (file:///C:/..., file://localhost/...,
//     percent-encoded) or a quoted path hashed apart from
//     C:\..., splitting All-chats history per path form.
//  4. SettingsInput numbers: a quoted pasted value ("500"
//     from JSON), a trailing decimal point ("500.") and
//     tab/figure-space grouping (Excel paste "1\t000")
//     failed the parse and reset the limit to the fallback.
//  5. installer VersionPart cap inverted ordering for huge
//     digit runs (1000000000 parsed below 999999999), so a
//     tampered DisplayVersion could defeat the downgrade
//     gate. (Inno Pascal: source-assert + installer gate.)
internal static class BughuntUi0807Dec25Tests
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

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui0807dec25: repo root found");
        if (root == null) return;

        // 1. One canonical base whatever form the profile takes.
        check(AppDataPaths.ResolveBase(
                  "\"C:\\Users\\Ali\\AppData\\Local\"", "",
                  false, "C:\\Temp") ==
              "C:\\Users\\Ali\\AppData\\Local",
            "ui0807dec25: quoted known folder canonical");
        check(AppDataPaths.ResolveBase("",
                  "\"C:\\Users\\Ali\"", false, "C:\\Temp") ==
              Path.Combine("C:\\Users\\Ali", "AppData", "Local"),
            "ui0807dec25: quoted userprofile used");
        check(AppDataPaths.ResolveBase(
                  "\\\\?\\C:\\Users\\Ali\\AppData\\Local", "",
                  false, "C:\\Temp") ==
              "C:\\Users\\Ali\\AppData\\Local",
            "ui0807dec25: extended drive base canonical");
        check(AppDataPaths.ResolveBase(
                  "\\\\?\\UNC\\server\\share\\profile", "",
                  true, "C:\\Temp") ==
              "\\\\server\\share\\profile",
            "ui0807dec25: extended unc base canonical");
        check(AppDataPaths.ResolveBase(
                  "\\\\.\\C:\\Users\\Ali\\AppData\\Roaming", "",
                  true, "C:\\Temp") ==
              "C:\\Users\\Ali\\AppData\\Roaming",
            "ui0807dec25: device base canonical");
        check(AppDataPaths.ResolveBase(
                  "C:\\Users\\Ali\\..\\Ali\\AppData\\.\\Local",
                  "", false, "C:\\Temp") ==
              "C:\\Users\\Ali\\AppData\\Local",
            "ui0807dec25: dot-segment base canonical");
        check(AppDataPaths.ResolveBase(
                  "C:\\\\Users\\\\Ali. \\AppData\\Local\\",
                  "", false, "C:\\Temp") ==
              "C:\\Users\\Ali\\AppData\\Local",
            "ui0807dec25: repeated sep/trailing dot-space canonical");
        check(AppDataPaths.ResolveBase(
                  "C:\\Users\\Ali\\..\\..\\..\\Temp", "",
                  false, "D:\\Fallback") == "C:\\Temp" &&
              AppDataPaths.ResolveBase(
                  "\\\\server\\share\\..\\profile", "",
                  true, "C:\\Temp") ==
              "\\\\server\\share\\profile",
            "ui0807dec25 guard: dotdot never above root/share");
        check(AppDataPaths.ResolveBase(
                  "\"relative\\path\"", "\"also-relative\"",
                  false, "C:\\Temp") == "C:\\Temp" &&
              AppDataPaths.ResolveBase(
                  "\\\\?\\UNC\\server", "", false,
                  "C:\\Temp") == "C:\\Temp",
            "ui0807dec25 guard: quoted relative/shareless rejected");

        // 2. Quoted / POSIX / wrapped language tags stay Persian.
        check(LanguageTag.Normalize("\"fa\"") == "fa" &&
              LanguageTag.Normalize("'fa-AF'") == "fa",
            "ui0807dec25: quoted fa tags");
        check(LanguageTag.Normalize(
                  "\u201Cfa\u201D") == "fa" &&
              LanguageTag.Normalize(
                  "\u00ABprs\u00BB") == "fa" &&
              LanguageTag.Normalize("[fa]") == "fa",
            "ui0807dec25: curly/guillemet/bracket fa tags");
        check(LanguageTag.Normalize("fa.UTF-8") == "fa" &&
              LanguageTag.Normalize("prs_AF.UTF-8") == "fa" &&
              LanguageTag.Normalize("fa@calendar=persian") == "fa",
            "ui0807dec25: posix locale fa forms");
        check(LanguageTag.Normalize("fa\uFE0F") == "fa" &&
              LanguageTag.Normalize("f\u0000a") == "fa",
            "ui0807dec25: variation-selector/c0 wrapped fa");
        check(LanguageTag.Normalize("\"false\"") == "en" &&
              LanguageTag.Normalize("\"en\"") == "en" &&
              LanguageTag.Normalize("\"\"") == "en" &&
              LanguageTag.Normalize("en_US.UTF-8") == "en",
            "ui0807dec25 guard: quoted false/en stay english");

        // 3. One document, one history key, file-URI/quoted too.
        string local = DocKeySanitizer.StableKey("Excel",
            "C:\\My Docs\\Book.xlsx", "Book.xlsx");
        check(DocKeySanitizer.StableKey("Excel",
                  "file:///C:/My%20Docs/Book.xlsx",
                  "Book.xlsx") == local,
            "ui0807dec25: file uri same history key");
        check(DocKeySanitizer.StableKey("Excel",
                  "file://localhost/C:/My%20Docs/Book.xlsx",
                  "Book.xlsx") == local &&
              DocKeySanitizer.StableKey("Excel",
                  "FILE:///c|/my docs/book.xlsx",
                  "Book.xlsx") == local,
            "ui0807dec25: localhost/drive-pipe file uri same key");
        check(DocKeySanitizer.StableKey("Excel",
                  "\"C:\\My Docs\\Book.xlsx\"",
                  "Book.xlsx") == local,
            "ui0807dec25: quoted path same history key");
        check(DocKeySanitizer.StableKey("Excel",
                  "file://fileserver/share/Book.xlsx",
                  "Book.xlsx") ==
              DocKeySanitizer.StableKey("Excel",
                  "\\\\fileserver\\share\\Book.xlsx",
                  "Book.xlsx"),
            "ui0807dec25: file uri host is unc share");
        check(DocKeySanitizer.StableKey("Excel",
                  "https://contoso.sharepoint.com/Book.xlsx",
                  "Book.xlsx") != local &&
              DocKeySanitizer.StableKey("Excel",
                  "file:///D:/My%20Docs/Book.xlsx",
                  "Book.xlsx") != local,
            "ui0807dec25 guard: https/other-drive distinct");

        // 4. Quoted / trailing-dot / tab-grouped numbers parse.
        int value;
        check(SettingsInput.TryParseLocalizedInt(
                  "\"500\"", out value) && value == 500,
            "ui0807dec25: quoted number parses");
        check(SettingsInput.TryParseLocalizedInt(
                  "500.", out value) && value == 500,
            "ui0807dec25: trailing decimal point parses");
        check(SettingsInput.TryParseLocalizedInt(
                  "1\t000", out value) && value == 1000 &&
              SettingsInput.TryParseLocalizedInt(
                  "1\u2007000", out value) && value == 1000,
            "ui0807dec25: tab/figure-space grouping parses");
        check(!SettingsInput.TryParseLocalizedInt(
                  "\"abc\"", out value) &&
              !SettingsInput.TryParseLocalizedInt(
                  "500.x", out value),
            "ui0807dec25 guard: quoted garbage still fails");

        // 5. Installer version cap saturates, never inverts
        //    (source-assert, Inno-only).
        string iss = File.ReadAllText(Path.Combine(root,
            "installer", "installer.iss"));
        check(iss.IndexOf("Value := 999999999",
                  StringComparison.Ordinal) >= 0,
            "ui0807dec25: installer version part saturates");
    }
}
