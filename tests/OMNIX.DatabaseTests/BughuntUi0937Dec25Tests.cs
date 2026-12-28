using System;
using System.IO;
using OMNIX.Core.Localization;
using OMNIX.Core.Storage;
using OMNIX.Core.Theming;
using OMNIX.Core.Ui;
using OMNIX.Core.Util;

// Lane UI/installer bug hunt 2026-12-25 09:37 Kabul (base 9e794e5).
// Backlog pinned, not fixed: 8.3 short names (C:\Users\ALI~1\...)
// can only be resolved to the long name on real Windows via
// GetLongPathName; lexically they stay a distinct identity here,
// so short-vs-long history/base unification is UNPROVEN in this
// Linux lane and remains in the backlog (check 9 pins that).
// Fresh flaws:
//  1. AppDataPaths: a loopback admin-share base
//     (\\localhost\C$\Users\...\AppData\Local) canonicalized as
//     UNC, split from the C:\ tree uninstall sweeps (DocKey
//     already rewrote this form; the base resolver did not).
//  2. AppDataPaths: angle/curly/backtick-quoted bases and
//     PowerShell $env:USERPROFILE / ${USERPROFILE} / ~\ bases
//     were rejected and fell back to temp, split from profile.
//  3. LanguageTag: Accept-Language forms ("fa-AF,fa;q=0.9",
//     "fa;q=0.9"), slash form "fa/AF" and superscript-modifier
//     "fa" fell back to English.
//  4. Theme registry: decimal strings ("0.0"), .reg binary
//     exports ("hex:00,00,00,00"), enabled/disabled words and a
//     char value did not parse, pinning System mode to light.
//  5. SettingsInput: keycap digits, scientific notation
//     ("5e2"), multi-dot grouping ("1.000.000") and hex
//     ("0x1F4") reset the limit.
//  6. DocKeySanitizer: curly/backtick-quoted paths,
//     file://C:/..., NT \??\C:\... form and expanded-loopback
//     admin shares hashed apart from the same file; Sanitize
//     let device keys (CONIN$, COM0, COM+superscript, spaced
//     CON stem) through as history filenames Windows refuses.
//  7. Monitor token: rk_test_/pk_test_/xoxe-/dapi/sntryu_/
//     sbp_/lin_api_/figd_/tvly- credential shapes verbatim.
//  8. installer: HasSetupParam consent override missed
//     =off/=n/=disabled (a later withholding switch was ignored
//     after a bare granting one); VersionPart missed Tamil/
//     Malayalam/Myanmar/Khmer/Tibetan version digits and a
//     superscript-letter suffix digit counted as a part.
//     (Inno Pascal: source-assert + gate.)
internal static class BughuntUi0937Dec25Tests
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
        check(root != null, "ui0937dec25: repo root found");
        if (root == null) return;

        string profileLocal = "C:\\Users\\Ali\\AppData\\Local";

        // 1. Loopback admin-share base is the swept drive tree.
        check(AppDataPaths.ResolveBase(
                  "\\\\localhost\\C$\\Users\\Ali\\AppData\\Local",
                  "", false, "C:\\Temp") == profileLocal &&
              AppDataPaths.ResolveBase(
                  "\\\\127.0.0.1\\C$\\Users\\Ali\\AppData\\Local",
                  "", false, "C:\\Temp") == profileLocal &&
              AppDataPaths.ResolveBase(
                  "\\\\[::1]\\C$\\Users\\Ali\\AppData\\Local",
                  "", false, "C:\\Temp") == profileLocal,
            "ui0937dec25: loopback admin-share base is drive tree");
        check(AppDataPaths.ResolveBase(
                  "\\\\server\\C$\\Users\\Ali\\AppData\\Local",
                  "", false, "C:\\Temp") ==
              "\\\\server\\C$\\Users\\Ali\\AppData\\Local" &&
              AppDataPaths.ResolveBase(
                  "\\\\localhost\\share\\profile",
                  "", false, "C:\\Temp") ==
              "\\\\localhost\\share\\profile",
            "ui0937dec25: remote/named share base stays UNC");

        // 2. Quoted / PowerShell / tilde bases resolve.
        check(AppDataPaths.ResolveBase(
                  "<" + profileLocal + ">",
                  "C:\\Users\\Ali", false, "C:\\Temp") ==
                  profileLocal &&
              AppDataPaths.ResolveBase(
                  "\u201C" + profileLocal + "\u201D",
                  "C:\\Users\\Ali", false, "C:\\Temp") ==
                  profileLocal &&
              AppDataPaths.ResolveBase(
                  "`" + profileLocal + "`",
                  "C:\\Users\\Ali", false, "C:\\Temp") ==
                  profileLocal,
            "ui0937dec25: angle/curly/backtick base resolves");
        check(AppDataPaths.ResolveBase(
                  "$env:USERPROFILE\\AppData\\Local",
                  "C:\\Users\\Ali", false, "C:\\Temp") ==
                  profileLocal &&
              AppDataPaths.ResolveBase(
                  "${USERPROFILE}\\AppData\\Local",
                  "C:\\Users\\Ali", false, "C:\\Temp") ==
                  profileLocal &&
              AppDataPaths.ResolveBase(
                  "~\\AppData\\Local",
                  "C:\\Users\\Ali", false, "C:\\Temp") ==
                  profileLocal,
            "ui0937dec25: $env:/${}/~/ base resolves to profile");

        // 3. Accept-Language / slash / superscript fa tags.
        check(LanguageTag.Normalize("fa-AF,fa;q=0.9,en;q=0.8") ==
                  "fa" &&
              LanguageTag.Normalize("fa;q=0.9") == "fa" &&
              LanguageTag.Normalize("prs-Arab-AF;q=0.9") == "fa",
            "ui0937dec25: Accept-Language fa stays Persian");
        check(LanguageTag.Normalize("fa/AF") == "fa" &&
              LanguageTag.Normalize("\u1DA0\u1D43") == "fa" &&
              LanguageTag.Normalize("en-US,en;q=0.9") == "en" &&
              LanguageTag.Normalize("false;q=0.9") == "en",
            "ui0937dec25: slash/superscript fa, en/false stay en");

        // 4. Theme decimal-string / hex: / enabled / char shapes.
        bool dark;
        check(ThemeRegistryValue.TryReadLightTheme(
                  "0.0", out dark) && dark &&
              ThemeRegistryValue.TryReadLightTheme(
                  "1.00", out dark) && !dark &&
              !ThemeRegistryValue.TryReadLightTheme(
                  "0.5", out dark),
            "ui0937dec25: decimal-string theme parses");
        check(ThemeRegistryValue.TryReadLightTheme(
                  "hex:00,00,00,00", out dark) && dark &&
              ThemeRegistryValue.TryReadLightTheme(
                  "hex:01,00,00,00", out dark) && !dark,
            "ui0937dec25: .reg hex: binary theme parses");
        check(ThemeRegistryValue.TryReadLightTheme(
                  "enabled", out dark) && !dark &&
              ThemeRegistryValue.TryReadLightTheme(
                  "disabled", out dark) && dark &&
              ThemeRegistryValue.TryReadLightTheme(
                  '0', out dark) && dark &&
              ThemeRegistryValue.TryReadLightTheme(
                  '1', out dark) && !dark,
            "ui0937dec25: enabled/disabled/char theme parses");

        // 5. Keycap / scientific / multi-dot / hex settings.
        int v;
        check(SettingsInput.TryParseLocalizedInt(
                  "5\uFE0F\u20E30\uFE0F\u20E30\uFE0F\u20E3",
                  out v) && v == 500,
            "ui0937dec25: keycap digits parse");
        check(SettingsInput.TryParseLocalizedInt("5e2", out v) &&
                  v == 500 &&
              SettingsInput.TryParseLocalizedInt("5E+2", out v) &&
                  v == 500 &&
              SettingsInput.TryParseLocalizedInt("1.5e3", out v) &&
                  v == 1500 &&
              !SettingsInput.TryParseLocalizedInt("5e", out v) &&
              !SettingsInput.TryParseLocalizedInt("5.55e1", out v),
            "ui0937dec25: scientific notation parses integral only");
        check(SettingsInput.TryParseLocalizedInt(
                  "1.000.000", out v) && v == 1000000 &&
              SettingsInput.TryParseLocalizedInt(
                  "0x1F4", out v) && v == 500 &&
              !SettingsInput.TryParseLocalizedInt("0x", out v),
            "ui0937dec25: multi-dot grouping and hex parse");

        // 6. One document, one history key, more forms.
        string plain = DocKeySanitizer.StableKey(
            "excel", "C:\\Users\\Ali\\Docs\\Book.xlsx", "Book.xlsx");
        check(DocKeySanitizer.StableKey(
                  "excel",
                  "\u201CC:\\Users\\Ali\\Docs\\Book.xlsx\u201D",
                  "Book.xlsx") == plain &&
              DocKeySanitizer.StableKey(
                  "excel",
                  "`C:\\Users\\Ali\\Docs\\Book.xlsx`",
                  "Book.xlsx") == plain,
            "ui0937dec25: curly/backtick doc shares key");
        check(DocKeySanitizer.StableKey(
                  "excel", "file://C:/Users/Ali/Docs/Book.xlsx",
                  "Book.xlsx") == plain &&
              DocKeySanitizer.StableKey(
                  "excel",
                  "\\??\\C:\\Users\\Ali\\Docs\\Book.xlsx",
                  "Book.xlsx") == plain,
            "ui0937dec25: file://C:/ and NT \\??\\ doc shares key");
        check(DocKeySanitizer.StableKey(
                  "excel",
                  "\\\\localhost.\\C$\\Users\\Ali\\Docs\\Book.xlsx",
                  "Book.xlsx") == plain &&
              DocKeySanitizer.StableKey(
                  "excel",
                  "\\\\[0:0:0:0:0:0:0:1]\\C$\\Users\\Ali\\Docs\\Book.xlsx",
                  "Book.xlsx") == plain,
            "ui0937dec25: expanded loopback admin share shares key");
        check(DocKeySanitizer.Sanitize("CONIN$") != "CONIN$" &&
              DocKeySanitizer.Sanitize("COM0") != "COM0" &&
              DocKeySanitizer.Sanitize("COM\u00B9") != "COM\u00B9" &&
              DocKeySanitizer.Sanitize("CON .txt") != "CON .txt" &&
              DocKeySanitizer.Sanitize("CONIN$") !=
                  DocKeySanitizer.Sanitize("COM0") &&
              DocKeySanitizer.LegacySanitize("x|sessions") ==
                  "x_sessions",
            "ui0937dec25: device history keys are made safe");

        // 7. Monitor token credential shapes.
        check(SettingsInput.SafeMonitorToken(
                  "rk" + "_test_abc123") == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "pk" + "_test_abc123") == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "xoxe-abc123") == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "dapiabc123def456") == "<invalid>",
            "ui0937dec25: rk/pk_test, xoxe, dapi tokens hidden");
        check(SettingsInput.SafeMonitorToken(
                  "sntryu_abc123") == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "sbp_abc123") == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "lin_api_abc123") == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "figd_abc123") == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "tvly-abc123") == "<invalid>",
            "ui0937dec25: sntryu/sbp/lin_api/figd/tvly hidden");
        check(SettingsInput.SafeMonitorToken("gpt-5") == "gpt-5" &&
              SettingsInput.SafeMonitorToken("pk-model") ==
                  "pk-model",
            "ui0937dec25: plain model ids still recorded");

        // 8. Installer consent override + version digits/suffix.
        string iss = File.ReadAllText(Path.Combine(
            root, "installer", "installer.iss"));
        check(iss.Contains("'=OFF'") && iss.Contains("'=N'") &&
              iss.Contains("'=DISABLED'"),
            "ui0937dec25: installer =off/=n/=disabled withholds");
        check(iss.Contains("$0BE6") && iss.Contains("$0D66") &&
              iss.Contains("$1040") && iss.Contains("$17E0") &&
              iss.Contains("$0F20"),
            "ui0937dec25: installer Tamil/Malayalam/Myanmar digits");
        // ui1137dec25: only '.' separates parts now.
        check(iss.Contains("Only '.' separates version parts"),
            "ui0937dec25: installer superscript suffix letters");

        // 10. Training-section hang: Build re-sorted the host
        // group for every corpus row (quadratic-with-sort);
        // groups are pre-sorted once and partner lists cached.
        string trainer = File.ReadAllText(Path.Combine(
            root, "src", "OMNIX.Core", "Agent",
            "TrainerExercises.cs"));
        check(trainer.Contains("partnersCache") &&
              !trainer.Contains(
                  "byHost[host].Where(x=>(string)x[\"kind\"]!=kind).OrderBy"),
            "ui0937dec25: trainer build pre-sorts, caches partners");

        // 9. Backlog pin: 8.3 short name stays distinct lexically;
        // only real-Windows GetLongPathName can unify it.
        check(DocKeySanitizer.StableKey(
                  "excel", "C:\\Users\\ALI~1\\Docs\\Book.xlsx",
                  "Book.xlsx") != plain,
            "ui0937dec25: 8.3 short name pinned distinct (backlog)");
    }
}
