using System;
using System.IO;
using OMNIX.Core.Localization;
using OMNIX.Core.Storage;
using OMNIX.Core.Ui;

// Lane UI/installer bug hunt 2026-12-25 07:37 Kabul (base 86b88b2).
// 07:07 backlog first, then fresh flaws nearby:
//  1. NormalizeBusinessLocale kept C1 controls, Hangul fillers,
//     braille blank and other non-Format invisibles: a locale of
//     only those persisted/prompt-injected as a blank field
//     instead of the Afghan default.
//  2. SafeMonitorToken recorded SHORT generic key shapes
//     (sk-/sk_/ghp_/github_pat_/AIza under 32 chars, other
//     GitHub token prefixes) verbatim in the bug file.
//  3. DocKeySanitizer split one document again: localhost /
//     127.0.0.1 admin-share and \\.\ device forms hashed apart
//     from C:\..., and root-/drive-relative forms were
//     case-sensitive while rooted forms are not.
//  4. LanguageTag rejected fullwidth tags ("ｆａ", "ＦＡ－ＡＦ")
//     an imported settings file can carry: Persian UI fell
//     back to English.
//  5. installer VersionPart counted suffix digits with no '-'
//     separator ("0.2rc1", "0.2 (64-bit)") as a version part,
//     so the downgrade gate could block a same-version repair.
//     (Inno Pascal: source-assert + installer-iss gate.)
internal static class BughuntUi0737Dec25Tests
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
        check(root != null, "ui0737dec25: repo root found");
        if (root == null) return;

        // 1. Invisible-only locale falls back; C1 collapses to a
        //    space; fillers/braille blank drop. ZWNJ stays.
        check(SettingsInput.NormalizeBusinessLocale(
                  "\u2800\u3164\uFFA0") ==
              SettingsInput.DefaultBusinessLocale,
            "ui0737dec25: braille/hangul-filler locale is default");
        check(SettingsInput.NormalizeBusinessLocale(
                  "\u115F\u1160\u17B4\u17B5\uFFFC\u2065\uFFF0\uFFF9") ==
              SettingsInput.DefaultBusinessLocale,
            "ui0737dec25: filler/khmer/object locale is default");
        check(SettingsInput.NormalizeBusinessLocale(
                  "Kabul\u0085Dari\u009F AFN") == "Kabul Dari AFN",
            "ui0737dec25: c1 controls collapse to space");
        check(SettingsInput.NormalizeBusinessLocale(
                  "Kabul\u3164\u2800 Dari") == "Kabul Dari",
            "ui0737dec25: hangul filler and braille blank dropped");
        check(SettingsInput.NormalizeBusinessLocale(
                  "می‌شود؛ کابل") == "می‌شود؛ کابل",
            "ui0737dec25 guard: zwnj persian locale kept");

        // 2. Short generic key shapes never recorded; real model
        //    ids still recorded.
        check(SettingsInput.SafeMonitorToken("sk-abc123XYZ9") ==
              "<invalid>",
            "ui0737dec25: short sk- key not recorded");
        check(SettingsInput.SafeMonitorToken("sk_abc123XYZ9") ==
              "<invalid>",
            "ui0737dec25: short sk_ key not recorded");
        check(SettingsInput.SafeMonitorToken("ghp" + "_abc123XYZ9") ==
              "<invalid>",
            "ui0737dec25: short ghp_ token not recorded");
        check(SettingsInput.SafeMonitorToken("gho" + "_abc123XYZ9") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken("ghs" + "_abc123XYZ9") ==
                  "<invalid>",
            "ui0737dec25: short github oauth/server tokens not recorded");
        check(SettingsInput.SafeMonitorToken("github_pat_abc123") ==
              "<invalid>",
            "ui0737dec25: short github_pat_ token not recorded");
        check(SettingsInput.SafeMonitorToken("AI" + "zaSyShort123") ==
              "<invalid>",
            "ui0737dec25: short aiza key not recorded");
        check(SettingsInput.SafeMonitorToken("gpt-4o-mini") ==
                  "gpt-4o-mini" &&
              SettingsInput.SafeMonitorToken("gemini-2.5-flash") ==
                  "gemini-2.5-flash" &&
              SettingsInput.SafeMonitorToken("sklearn-1.5") ==
                  "sklearn-1.5",
            "ui0737dec25 guard: real model ids still recorded");

        // 3. One document, one history key, in device/admin-share
        //    and relative forms too.
        string local = DocKeySanitizer.StableKey("Excel",
            "C:\\Docs\\Book.xlsx", "Book.xlsx");
        check(DocKeySanitizer.StableKey("Excel",
                  "\\\\localhost\\C$\\Docs\\Book.xlsx",
                  "Book.xlsx") == local,
            "ui0737dec25: localhost admin share same history key");
        check(DocKeySanitizer.StableKey("Excel",
                  "\\\\127.0.0.1\\c$\\Docs\\Book.xlsx",
                  "Book.xlsx") == local,
            "ui0737dec25: loopback admin share same history key");
        check(DocKeySanitizer.StableKey("Excel",
                  "\\\\.\\C:\\Docs\\Book.xlsx", "Book.xlsx") == local,
            "ui0737dec25: device path same history key");
        check(DocKeySanitizer.StableKey("Excel",
                  "\\Docs\\Book.xlsx", "Book.xlsx") ==
              DocKeySanitizer.StableKey("Excel",
                  "\\docs\\book.xlsx", "Book.xlsx"),
            "ui0737dec25: root-relative path case-insensitive");
        check(DocKeySanitizer.StableKey("Excel",
                  "C:Docs\\Book.xlsx", "Book.xlsx") ==
              DocKeySanitizer.StableKey("Excel",
                  "c:docs\\book.xlsx", "Book.xlsx"),
            "ui0737dec25: drive-relative path case-insensitive");
        check(DocKeySanitizer.StableKey("Excel",
                  "C:Docs\\Book.xlsx", "Book.xlsx") != local &&
              DocKeySanitizer.StableKey("Excel",
                  "\\\\fileserver\\C$\\Docs\\Book.xlsx",
                  "Book.xlsx") != local &&
              DocKeySanitizer.StableKey("Excel",
                  "\\\\localhost\\Docs\\Book.xlsx",
                  "Book.xlsx") != local,
            "ui0737dec25 guard: relative/remote/named share distinct");

        // 4. Fullwidth language tags still Persian.
        check(LanguageTag.Normalize("\uFF46\uFF41") == "fa",
            "ui0737dec25: fullwidth fa tag");
        check(LanguageTag.Normalize(
                  "\uFF26\uFF21\uFF0D\uFF21\uFF26") == "fa",
            "ui0737dec25: fullwidth fa-af tag");
        check(LanguageTag.Normalize(
                  "\uFF46\uFF41\uFF3F\uFF21\uFF26") == "fa",
            "ui0737dec25: fullwidth fa_af tag");
        check(LanguageTag.Normalize(
                  "\uFF46\uFF41\uFF4C\uFF53\uFF45") == "en" &&
              LanguageTag.Normalize("\uFF45\uFF4E") == "en",
            "ui0737dec25 guard: fullwidth false/en stay english");

        // 5. Installer suffix digits carry no version ordering
        //    (source-assert, Inno-only).
        string iss = File.ReadAllText(Path.Combine(root,
            "installer", "installer.iss"));
        // ui1137dec25: only '.' separates parts now, so a
        // suffix of any script terminates the core.
        check(iss.Contains("Only '.' separates version parts"),
            "ui0737dec25: installer suffix digits not a version part");
    }
}
