using System;
using System.IO;
using OMNIX.Core.Localization;
using OMNIX.Core.Storage;
using OMNIX.Core.Theming;
using OMNIX.Core.Ui;
using OMNIX.Core.Util;

// Lane UI/installer bug hunt 2026-12-25 08:37 Kabul (base e1d1b6e).
// 08:07 backlog first (%VAR% AppData bases, theme registry
// non-numeric shapes, math-alphanumeric language tags; 8.3 short
// names need on-disk Windows resolution, left in backlog), then
// fresh flaws nearby:
//  1. AppDataPaths: a %VAR% base ("%USERPROFILE%\AppData\Local"
//     from an unexpanded REG_EXPAND_SZ profile, "%LOCALAPPDATA%")
//     was rejected and the tree fell to temp, split from the
//     profile uninstall sweeps.
//  2. AppDataPaths: reserved-device (CON, NUL.txt), ADS-colon
//     and wildcard segments were accepted verbatim: the tree
//     then targets a device/stream no sweep matches instead of
//     falling back to the profile base.
//  3. LanguageTag: math-alphanumeric / circled / squared "fa"
//     (𝐟𝐚, 𝖿𝖺, ⓕⓐ) from an imported settings file fell back
//     to English; math "false" must stay English.
//  4. Theme registry: REG_BINARY byte[], REG_MULTI_SZ string[],
//     hex "0x0", "true"/"false" and quoted numeric shapes from
//     policy tooling did not parse, so System mode stayed light
//     on a dark Windows (and blocked the secondary value).
//  5. SettingsInput: circled / superscript / subscript /
//     math-bold digits and an Excel trailing-minus negative
//     failed the parse and reset the limit to the fallback.
//  6. DocKeySanitizer: "%USERPROFILE%\Docs\Book.xlsx" hashed
//     apart from the expanded path, splitting All-chats history.
//  7. installer VersionPart: fullwidth / Arabic-Indic / Persian
//     digits in DisplayVersion counted as no digits at all, so
//     a newer installed version read as 0.0 and the downgrade
//     gate never fired. (Inno Pascal: source-assert + gate.)
internal static class BughuntUi0837Dec25Tests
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
        check(root != null, "ui0837dec25: repo root found");
        if (root == null) return;

        string oldLocal = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        string oldDrive = Environment.GetEnvironmentVariable("SystemDrive");
        string oldProfile = Environment.GetEnvironmentVariable("USERPROFILE");
        try
        {
            Environment.SetEnvironmentVariable(
                "LOCALAPPDATA", "C:\\Users\\Ali\\AppData\\Local");
            Environment.SetEnvironmentVariable("SystemDrive", "C:");
            Environment.SetEnvironmentVariable(
                "OMNIX_TEST_BASE", "%USERPROFILE%\\AppData");
            Environment.SetEnvironmentVariable(
                "OMNIX_TEST_PROFILE", "C:\\Users\\Ali");
            Environment.SetEnvironmentVariable(
                "USERPROFILE", "C:\\Users\\Ali");

            // 1. %VAR% AppData bases expand to the swept tree.
            check(AppDataPaths.ResolveBase(
                      "%USERPROFILE%\\AppData\\Local",
                      "C:\\Users\\Ali", false, "C:\\Temp") ==
                  "C:\\Users\\Ali\\AppData\\Local",
                "ui0837dec25: %USERPROFILE% known folder expands");
            check(AppDataPaths.ResolveBase(
                      "%LOCALAPPDATA%", "", false, "C:\\Temp") ==
                  "C:\\Users\\Ali\\AppData\\Local",
                "ui0837dec25: %LOCALAPPDATA% expands");
            check(AppDataPaths.ResolveBase(
                      "", "%SystemDrive%\\Users\\Ali", true,
                      "C:\\Temp") ==
                  Path.Combine("C:\\Users\\Ali", "AppData", "Roaming"),
                "ui0837dec25: %SystemDrive% profile expands");
            check(AppDataPaths.ResolveBase(
                      "\"%USERPROFILE%\\AppData\\Local\"",
                      "C:\\Users\\Ali", false, "C:\\Temp") ==
                  "C:\\Users\\Ali\\AppData\\Local",
                "ui0837dec25: quoted %USERPROFILE% expands");
            check(AppDataPaths.ResolveBase(
                      "%OMNIX_TEST_BASE%\\Local",
                      "C:\\Users\\Ali", false, "C:\\Temp") ==
                  "C:\\Users\\Ali\\AppData\\Local",
                "ui0837dec25: nested %VAR% expands");
            check(AppDataPaths.ResolveBase(
                      "%OMNIX_NOPE_0837%\\AppData\\Local",
                      "C:\\Users\\Ali", false, "C:\\Temp") ==
                  Path.Combine("C:\\Users\\Ali", "AppData", "Local"),
                "ui0837dec25: unknown %VAR% falls to profile");

            // 2. Device/ADS/wildcard segments are not a base.
            string profileLocal = Path.Combine(
                "C:\\Users\\Ali", "AppData", "Local");
            check(AppDataPaths.ResolveBase(
                      "C:\\Users\\CON\\AppData\\Local",
                      "C:\\Users\\Ali", false, "C:\\Temp") ==
                  profileLocal,
                "ui0837dec25: CON segment base rejected");
            check(AppDataPaths.ResolveBase(
                      "C:\\Users\\NUL.txt\\AppData\\Local",
                      "C:\\Users\\Ali", false, "C:\\Temp") ==
                  profileLocal,
                "ui0837dec25: NUL.txt segment base rejected");
            check(AppDataPaths.ResolveBase(
                      "C:\\Users\\Ali:stream\\AppData\\Local",
                      "C:\\Users\\Ali", false, "C:\\Temp") ==
                  profileLocal,
                "ui0837dec25: ADS colon segment base rejected");
            check(AppDataPaths.ResolveBase(
                      "C:\\Users\\Ali*\\AppData\\Local",
                      "C:\\Users\\Ali", false, "C:\\Temp") ==
                  profileLocal &&
                  AppDataPaths.ResolveBase(
                      "C:\\Users\\Ali?\\AppData\\Local",
                      "C:\\Users\\Ali", false, "C:\\Temp") ==
                  profileLocal,
                "ui0837dec25: wildcard segment base rejected");
            check(AppDataPaths.ResolveBase(
                      "C:\\Users\\Console\\AppData\\Local", "",
                      false, "C:\\Temp") ==
                  "C:\\Users\\Console\\AppData\\Local",
                "ui0837dec25: Console folder still a base");
            check(AppDataPaths.ResolveBase(
                      "\\\\server\\share\\profile", "", true,
                      "C:\\Temp") == "\\\\server\\share\\profile",
                "ui0837dec25: plain UNC base still accepted");

            // 3. Decorated fa tags stay Persian, false stays en.
            check(LanguageTag.Normalize(
                      "\uD835\uDC1F\uD835\uDC1A") == "fa",
                "ui0837dec25: math bold fa is Persian");
            check(LanguageTag.Normalize(
                      "\uD835\uDDBF\uD835\uDDBA-\uD835\uDC00\uD835\uDC05") == "fa",
                "ui0837dec25: math sans fa-AF is Persian");
            check(LanguageTag.Normalize(
                      "\uD835\uDCEF\uD835\uDCEA") == "fa",
                "ui0837dec25: math script fa is Persian");
            check(LanguageTag.Normalize("\u24D5\u24D0") == "fa" &&
                  LanguageTag.Normalize("\u24A1\u249C") == "fa",
                "ui0837dec25: circled/parenthesized fa is Persian");
            check(LanguageTag.Normalize(
                      "\uD83C\uDD35\uD83C\uDD30") == "fa",
                "ui0837dec25: squared fa is Persian");
            check(LanguageTag.Normalize(
                      "\uD835\uDDC9\uD835\uDDCB\uD835\uDDCC") == "fa",
                "ui0837dec25: math sans prs is Persian");
            check(LanguageTag.Normalize(
                      "\uD835\uDC1F\uD835\uDC1A\uD835\uDC25" +
                      "\uD835\uDC2C\uD835\uDC1E") == "en",
                "ui0837dec25: math false stays English");
            check(LanguageTag.Normalize(
                      "\uD835\uDC1E\uD835\uDC27") == "en",
                "ui0837dec25: math en stays English");

            // 4. Theme registry value shapes.
            bool dark;
            check(ThemeRegistryValue.TryReadLightTheme(
                      new byte[] { 0, 0, 0, 0 }, out dark) && dark,
                "ui0837dec25: REG_BINARY zero is dark");
            check(ThemeRegistryValue.TryReadLightTheme(
                      new byte[] { 1, 0, 0, 0 }, out dark) && !dark,
                "ui0837dec25: REG_BINARY one is light");
            check(ThemeRegistryValue.TryReadLightTheme(
                      new byte[] { 0, 1 }, out dark) && !dark &&
                  !ThemeRegistryValue.TryReadLightTheme(
                      new byte[0], out dark),
                "ui0837dec25: REG_BINARY LE, empty unparsed");
            check(ThemeRegistryValue.TryReadLightTheme(
                      new[] { "0" }, out dark) && dark &&
                  ThemeRegistryValue.TryReadLightTheme(
                      new[] { "", "1" }, out dark) && !dark &&
                  !ThemeRegistryValue.TryReadLightTheme(
                      new string[0], out dark),
                "ui0837dec25: REG_MULTI_SZ first value parses");
            check(ThemeRegistryValue.TryReadLightTheme(
                      "0x0", out dark) && dark &&
                  ThemeRegistryValue.TryReadLightTheme(
                      "0x1", out dark) && !dark,
                "ui0837dec25: hex theme string parses");
            check(ThemeRegistryValue.TryReadLightTheme(
                      "true", out dark) && !dark &&
                  ThemeRegistryValue.TryReadLightTheme(
                      "False", out dark) && dark,
                "ui0837dec25: true/false theme string parses");
            check(ThemeRegistryValue.TryReadLightTheme(
                      "\"0\"", out dark) && dark &&
                  ThemeRegistryValue.TryReadLightTheme(
                      (uint)0, out dark) && dark &&
                  ThemeRegistryValue.TryReadLightTheme(
                      (ushort)1, out dark) && !dark,
                "ui0837dec25: quoted/integral theme shapes parse");
            check(!ThemeRegistryValue.TryReadLightTheme(
                      "banana", out dark) &&
                  !ThemeRegistryValue.TryReadLightTheme(null, out dark),
                "ui0837dec25: garbage theme value unparsed");

            // 5. Settings digit shapes.
            int v;
            check(SettingsInput.TryParseLocalizedInt(
                      "\u2464\u24EA\u24EA", out v) && v == 500,
                "ui0837dec25: circled digits parse");
            check(SettingsInput.TryParseLocalizedInt(
                      "\u2075\u2070\u2070", out v) && v == 500 &&
                  SettingsInput.TryParseLocalizedInt(
                      "\u2085\u2080\u2080", out v) && v == 500,
                "ui0837dec25: super/subscript digits parse");
            check(SettingsInput.TryParseLocalizedInt(
                      "\uD835\uDFD3\uD835\uDFCE\uD835\uDFCE",
                      out v) && v == 500,
                "ui0837dec25: math bold digits parse");
            check(SettingsInput.TryParseLocalizedInt(
                      "500-", out v) && v == -500,
                "ui0837dec25: trailing-minus negative parses");
            check(SettingsInput.TryParseLocalizedInt(
                      "\u207B500", out v) && v == -500,
                "ui0837dec25: superscript minus parses");
            check(!SettingsInput.TryParseLocalizedInt("5x0", out v),
                "ui0837dec25: garbage settings number still fails");

            // 6. One document, one history key across %VAR%.
            string plain = DocKeySanitizer.StableKey(
                "excel", "C:\\Users\\Ali\\Docs\\Book.xlsx", "Book.xlsx");
            check(DocKeySanitizer.StableKey(
                      "excel", "%OMNIX_TEST_PROFILE%\\Docs\\Book.xlsx",
                      "Book.xlsx") == plain,
                "ui0837dec25: %VAR% document shares history key");
            check(DocKeySanitizer.StableKey(
                      "excel", "%USERPROFILE%\\Docs\\Book.xlsx",
                      "Book.xlsx") == plain,
                "ui0837dec25: %USERPROFILE% document shares key");
            check(DocKeySanitizer.StableKey(
                      "excel",
                      "\"%OMNIX_TEST_PROFILE%\\Docs\\Book.xlsx\"",
                      "Book.xlsx") == plain,
                "ui0837dec25: quoted %VAR% document shares key");
            check(DocKeySanitizer.StableKey(
                      "excel", "%OMNIX_NOPE_0837%\\Docs\\Book.xlsx",
                      "Book.xlsx") != plain,
                "ui0837dec25: unknown %VAR% document stays apart");

            // 7. Installer localized version digits.
            string iss = File.ReadAllText(Path.Combine(
                root, "installer", "installer.iss"));
            check(iss.Contains("$FF10") && iss.Contains("$FF19"),
                "ui0837dec25: installer fullwidth version digits");
            check(iss.Contains("$0660") && iss.Contains("$06F0"),
                "ui0837dec25: installer Arabic/Persian version digits");
            check(iss.Contains("999999999"),
                "ui0837dec25: installer version saturation kept");
        }
        finally
        {
            Environment.SetEnvironmentVariable("LOCALAPPDATA", oldLocal);
            Environment.SetEnvironmentVariable("SystemDrive", oldDrive);
            Environment.SetEnvironmentVariable("USERPROFILE", oldProfile);
            Environment.SetEnvironmentVariable("OMNIX_TEST_BASE", null);
            Environment.SetEnvironmentVariable("OMNIX_TEST_PROFILE", null);
        }
    }
}
