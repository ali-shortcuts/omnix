using System;
using System.IO;
using OMNIX.Core.Localization;
using OMNIX.Core.Storage;
using OMNIX.Core.Theming;
using OMNIX.Core.Ui;
using OMNIX.Core.Util;

// Lane UI/installer bug hunt 2026-12-25 09:07 Kabul (base 5fea8b7).
// 08:37 backlog: 8.3 short names still need on-disk Windows
// resolution (GetLongPathName), left in backlog. Fresh flaws:
//  1. %ProgramFiles(x86)% never expanded (parentheses rejected
//     as env-name chars), so a base/document path carrying the
//     classic 32-bit Program Files variable split from the
//     expanded tree/history.
//  2. AppDataPaths reserved-device check missed CONIN$/CONOUT$,
//     COM0/LPT0, superscript COM/LPT (COM + U+00B9) and a spaced
//     stem ("CON .txt"): the tree targeted a device no sweep
//     matches instead of falling back.
//  3. LanguageTag: tatweel/harakat native spellings, macron
//     transliteration (farsi with macrons), small-caps and
//     regional-indicator "fa" fell back to English.
//  4. Theme registry: JSON double/float/decimal, .reg
//     "dword:00000000", NUL-terminated, yes/no/on/off and
//     fullwidth/Persian digit strings did not parse; a
//     REG_MULTI_SZ whose first entry was garbage never reached
//     the valid second entry.
//  5. SettingsInput: non-fa/ar/fullwidth decimal digits
//     (Devanagari, Bengali, Thai) reset the limit.
//  6. SettingsInput: Excel accounting "(500)" and Swiss
//     apostrophe grouping "1'000" reset the limit.
//  7. DocKeySanitizer: single-quoted / angle-bracket paths,
//     percent-encoded drive in a file URI, device-UNC form and
//     the [::1] admin share hashed apart from the same file;
//     AppDataPaths device-UNC base canonicalized wrong too.
//  8. Monitor token: whsec_/SG./r8_/pypi-/xapp-/doo_v1_/
//     shppa_/pk_live_ credential shapes recorded verbatim.
//  9. installer VersionPart: Devanagari/Bengali/Thai version
//     digits read as 0.0, and a fullwidth-letter suffix
//     ("0.2" + fullwidth rc1) counted its digit as a part.
//     (Inno Pascal: source-assert + gate.)
internal static class BughuntUi0907Dec25Tests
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
        check(root != null, "ui0907dec25: repo root found");
        if (root == null) return;

        string oldPf = Environment.GetEnvironmentVariable(
            "ProgramFiles(x86)");
        string oldProfile = Environment.GetEnvironmentVariable(
            "USERPROFILE");
        try
        {
            Environment.SetEnvironmentVariable(
                "ProgramFiles(x86)", "C:\\Program Files (x86)");
            Environment.SetEnvironmentVariable(
                "USERPROFILE", "C:\\Users\\Ali");
            string profileLocal = Path.Combine(
                "C:\\Users\\Ali", "AppData", "Local");

            // 1. Parenthesized env names expand.
            check(AppDataPaths.ResolveBase(
                      "%ProgramFiles(x86)%\\OMNIXData",
                      "C:\\Users\\Ali", false, "C:\\Temp") ==
                  "C:\\Program Files (x86)\\OMNIXData",
                "ui0907dec25: %ProgramFiles(x86)% base expands");
            string pfDoc = DocKeySanitizer.StableKey(
                "excel",
                "C:\\Program Files (x86)\\Docs\\Book.xlsx",
                "Book.xlsx");
            check(DocKeySanitizer.StableKey(
                      "excel",
                      "%ProgramFiles(x86)%\\Docs\\Book.xlsx",
                      "Book.xlsx") == pfDoc,
                "ui0907dec25: %ProgramFiles(x86)% doc shares key");

            // 2. Extended reserved device segments rejected.
            check(AppDataPaths.ResolveBase(
                      "C:\\Users\\CONIN$\\AppData\\Local",
                      "C:\\Users\\Ali", false, "C:\\Temp") ==
                  profileLocal &&
                  AppDataPaths.ResolveBase(
                      "C:\\Users\\CONOUT$\\AppData\\Local",
                      "C:\\Users\\Ali", false, "C:\\Temp") ==
                  profileLocal,
                "ui0907dec25: CONIN$/CONOUT$ segment rejected");
            check(AppDataPaths.ResolveBase(
                      "C:\\Users\\COM0\\AppData\\Local",
                      "C:\\Users\\Ali", false, "C:\\Temp") ==
                  profileLocal &&
                  AppDataPaths.ResolveBase(
                      "C:\\Users\\LPT0\\AppData\\Local",
                      "C:\\Users\\Ali", false, "C:\\Temp") ==
                  profileLocal,
                "ui0907dec25: COM0/LPT0 segment rejected");
            check(AppDataPaths.ResolveBase(
                      "C:\\Users\\COM\u00B9\\AppData\\Local",
                      "C:\\Users\\Ali", false, "C:\\Temp") ==
                  profileLocal &&
                  AppDataPaths.ResolveBase(
                      "C:\\Users\\LPT\u00B2.txt\\AppData\\Local",
                      "C:\\Users\\Ali", false, "C:\\Temp") ==
                  profileLocal,
                "ui0907dec25: superscript COM/LPT rejected");
            check(AppDataPaths.ResolveBase(
                      "C:\\Users\\CON .txt\\AppData\\Local",
                      "C:\\Users\\Ali", false, "C:\\Temp") ==
                  profileLocal,
                "ui0907dec25: spaced CON stem rejected");
            check(AppDataPaths.ResolveBase(
                      "C:\\Users\\COM10\\AppData\\Local", "",
                      false, "C:\\Temp") ==
                  "C:\\Users\\COM10\\AppData\\Local",
                "ui0907dec25: COM10 folder still a base");

            // 3. Native/decorated fa spellings stay Persian.
            check(LanguageTag.Normalize(
                      "\u0641\u0627\u0631\u0640\u0633\u06CC") ==
                  "fa",
                "ui0907dec25: tatweel fa spelling is Persian");
            check(LanguageTag.Normalize(
                      "\u0641\u064E\u0627\u0631\u0652" +
                      "\u0633\u0650\u06CC") == "fa",
                "ui0907dec25: harakat fa spelling is Persian");
            check(LanguageTag.Normalize("f\u0101rs\u012B") ==
                      "fa" &&
                  LanguageTag.Normalize("dar\u012B") == "fa",
                "ui0907dec25: macron transliteration is Persian");
            check(LanguageTag.Normalize("\uA730\u1D00") == "fa" &&
                  LanguageTag.Normalize(
                      "\u1D18\u0280\uA731") == "fa",
                "ui0907dec25: small-caps fa/prs is Persian");
            check(LanguageTag.Normalize(
                      "\uD83C\uDDEB\uD83C\uDDE6") == "fa",
                "ui0907dec25: regional-indicator fa is Persian");
            check(LanguageTag.Normalize(
                      "\uA730\u1D00\u029F\uA731\u1D07") == "en" &&
                  LanguageTag.Normalize(
                      "\u062F\u0631\u06CC\u0686\u0647") == "en",
                "ui0907dec25: small-caps false / dariche stay en");

            // 4. Theme registry JSON/.reg shapes.
            bool dark;
            check(ThemeRegistryValue.TryReadLightTheme(
                      0.0, out dark) && dark &&
                  ThemeRegistryValue.TryReadLightTheme(
                      1f, out dark) && !dark &&
                  ThemeRegistryValue.TryReadLightTheme(
                      0m, out dark) && dark &&
                  !ThemeRegistryValue.TryReadLightTheme(
                      double.NaN, out dark),
                "ui0907dec25: JSON numeric theme shapes parse");
            check(ThemeRegistryValue.TryReadLightTheme(
                      "dword:00000000", out dark) && dark &&
                  ThemeRegistryValue.TryReadLightTheme(
                      "dword:00000001", out dark) && !dark,
                "ui0907dec25: .reg dword theme string parses");
            check(ThemeRegistryValue.TryReadLightTheme(
                      "0\0", out dark) && dark &&
                  ThemeRegistryValue.TryReadLightTheme(
                      "yes", out dark) && !dark &&
                  ThemeRegistryValue.TryReadLightTheme(
                      "off", out dark) && dark &&
                  ThemeRegistryValue.TryReadLightTheme(
                      "\uFF10", out dark) && dark &&
                  ThemeRegistryValue.TryReadLightTheme(
                      "\u06F0", out dark) && dark,
                "ui0907dec25: NUL/yes/off/localized theme parses");
            check(ThemeRegistryValue.TryReadLightTheme(
                      new[] { "banana", "0" }, out dark) && dark &&
                  !ThemeRegistryValue.TryReadLightTheme(
                      new[] { "banana", "maybe" }, out dark),
                "ui0907dec25: multi-sz skips garbage entry");

            // 5. Other-script decimal digits parse.
            int v;
            check(SettingsInput.TryParseLocalizedInt(
                      "\u096B\u0966\u0966", out v) && v == 500,
                "ui0907dec25: Devanagari digits parse");
            check(SettingsInput.TryParseLocalizedInt(
                      "\u09EB\u09E6\u09E6", out v) && v == 500 &&
                  SettingsInput.TryParseLocalizedInt(
                      "\u0E55\u0E50\u0E50", out v) && v == 500,
                "ui0907dec25: Bengali/Thai digits parse");
            check(SettingsInput.TryParseLocalizedInt(
                      "5\u0966\u0E50", out v) && v == 500,
                "ui0907dec25: mixed-script digits parse");

            // 6. Accounting negative / apostrophe grouping.
            check(SettingsInput.TryParseLocalizedInt(
                      "(500)", out v) && v == -500 &&
                  SettingsInput.TryParseLocalizedInt(
                      "\uFF08\uFF15\uFF10\uFF10\uFF09",
                      out v) && v == -500,
                "ui0907dec25: accounting negative parses");
            check(SettingsInput.TryParseLocalizedInt(
                      "1'000", out v) && v == 1000 &&
                  SettingsInput.TryParseLocalizedInt(
                      "1\u2019000", out v) && v == 1000,
                "ui0907dec25: apostrophe grouping parses");
            check(!SettingsInput.TryParseLocalizedInt("(500", out v) &&
                  !SettingsInput.TryParseLocalizedInt("500)", out v),
                "ui0907dec25: unbalanced parens still fail");

            // 7. One document, one history key, more forms.
            string plain = DocKeySanitizer.StableKey(
                "excel", "C:\\Users\\Ali\\Docs\\Book.xlsx",
                "Book.xlsx");
            check(DocKeySanitizer.StableKey(
                      "excel",
                      "'C:\\Users\\Ali\\Docs\\Book.xlsx'",
                      "Book.xlsx") == plain &&
                  DocKeySanitizer.StableKey(
                      "excel",
                      "<C:\\Users\\Ali\\Docs\\Book.xlsx>",
                      "Book.xlsx") == plain,
                "ui0907dec25: quoted/angle doc shares key");
            check(DocKeySanitizer.StableKey(
                      "excel",
                      "file:///C%3A/Users/Ali/Docs/Book.xlsx",
                      "Book.xlsx") == plain,
                "ui0907dec25: percent-drive file URI shares key");
            string unc = DocKeySanitizer.StableKey(
                "excel", "\\\\server\\share\\Docs\\Book.xlsx",
                "Book.xlsx");
            check(DocKeySanitizer.StableKey(
                      "excel",
                      "\\\\.\\UNC\\server\\share\\Docs\\Book.xlsx",
                      "Book.xlsx") == unc,
                "ui0907dec25: device-UNC doc shares key");
            check(AppDataPaths.ResolveBase(
                      "\\\\.\\UNC\\server\\share\\profile", "",
                      true, "C:\\Temp") ==
                  "\\\\server\\share\\profile",
                "ui0907dec25: device-UNC base canonicalizes");
            check(DocKeySanitizer.StableKey(
                      "excel",
                      "\\\\[::1]\\C$\\Users\\Ali\\Docs\\Book.xlsx",
                      "Book.xlsx") == plain,
                "ui0907dec25: [::1] admin share shares key");

            // 8. Monitor token credential shapes.
            check(SettingsInput.SafeMonitorToken(
                      "whsec" + "_abc123def456") == "<invalid>" &&
                  SettingsInput.SafeMonitorToken(
                      "SG.abcdefghij.klmnopqrst") == "<invalid>" &&
                  SettingsInput.SafeMonitorToken(
                      "r8_abc123def456") == "<invalid>" &&
                  SettingsInput.SafeMonitorToken(
                      "pypi-abc123def456") == "<invalid>",
                "ui0907dec25: whsec/SG/r8/pypi tokens hidden");
            check(SettingsInput.SafeMonitorToken(
                      "xapp" + "-1-abc123def456") == "<invalid>" &&
                  SettingsInput.SafeMonitorToken(
                      "doo_v1_abc123") == "<invalid>" &&
                  SettingsInput.SafeMonitorToken(
                      "dor_v1_abc123") == "<invalid>" &&
                  SettingsInput.SafeMonitorToken(
                      "shppa_abc123") == "<invalid>" &&
                  SettingsInput.SafeMonitorToken(
                      "shpca_abc123") == "<invalid>" &&
                  SettingsInput.SafeMonitorToken(
                      "shpss_abc123") == "<invalid>" &&
                  SettingsInput.SafeMonitorToken(
                      "pk" + "_live_abc123") == "<invalid>",
                "ui0907dec25: xapp/DO/Shopify/pk_live hidden");
            check(SettingsInput.SafeMonitorToken("gpt-5") ==
                      "gpt-5" &&
                  SettingsInput.SafeMonitorToken("r8-model") ==
                      "r8-model" &&
                  SettingsInput.SafeMonitorToken("sg-model") ==
                      "sg-model",
                "ui0907dec25: plain model ids still recorded");

            // 9. Installer localized digits / suffix letters.
            string iss = File.ReadAllText(Path.Combine(
                root, "installer", "installer.iss"));
            check(iss.Contains("$0966") && iss.Contains("$09E6") &&
                  iss.Contains("$0E50"),
                "ui0907dec25: installer Indic/Thai version digits");
            // ui1137dec25: only '.' separates parts now.
            check(iss.Contains("Only '.' separates version parts"),
                "ui0907dec25: installer fullwidth suffix letters");
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                "ProgramFiles(x86)", oldPf);
            Environment.SetEnvironmentVariable(
                "USERPROFILE", oldProfile);
        }
    }
}
