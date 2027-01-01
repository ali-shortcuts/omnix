using System;
using System.IO;
using OMNIX.Core.Localization;
using OMNIX.Core.Storage;

// Lane UI/installer bug hunt 2026-12-25 07:07 Kabul (base 19244dd).
// Fresh particle hunt:
//  1. DocKeySanitizer.StableKey split one document into several
//     chat histories: forward-slash UNC, extended \\?\ and
//     \\?\UNC\ forms, repeated separators and "." / ".." segments
//     hashed differently from the canonical Windows path, so All
//     chats for the same file appeared/disappeared by path form
//     and deleting one form left the other on disk.
//  2. LanguageTag.Normalize rejected tags wrapped in invisible
//     marks an imported settings file carries (BOM, RLM/LRM, ALM):
//     a Persian UI silently fell back to English.
//  3. ThemeManager.WindowsPrefersDark: an unparsable
//     AppsUseLightTheme value blocked the SystemUsesLightTheme
//     fallback (only a missing value fell through), so System
//     mode stayed light on a dark Windows. (WPF/registry:
//     source-assert, honest label.)
//  4. ChatView.MenuChatTitle: a title of only invisible marks /
//     ZWNJ passed the whitespace check, then stripped to a blank
//     All-chats row (and a delete confirmation naming nothing).
//     (WPF: source-assert.)
//  5. installer VersionPart counted build-metadata digits after
//     '+' as a version part ("0.2+hotfix1" > "0.2"), so the
//     downgrade gate could block a same-version repair.
//     (Inno Pascal: source-assert + installer-iss gate.)
// Disproven-healthy: fa/en key + placeholder parity (412/412,
// no placeholder mismatch, only OMNIX identical by design);
// AppDataPaths.Combine part-escape (every caller passes a
// constant part); ActivityLabels prefix tokens are boundary-
// checked ("toolkit" cannot match "tool").
internal static class BughuntUi0707Dec25Tests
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
        check(root != null, "ui0707dec25: repo root found");
        if (root == null) return;

        // 1. One document, one history key, whatever path form
        //    Office/Windows reports.
        string unc = DocKeySanitizer.StableKey("Excel",
            "\\\\server\\share\\Docs\\Book.xlsx", "Book.xlsx");
        check(DocKeySanitizer.StableKey("Excel",
                  "//server/share/Docs/Book.xlsx", "Book.xlsx") == unc,
            "ui0707dec25: forward-slash unc same history key");
        check(DocKeySanitizer.StableKey("Excel",
                  "\\\\?\\UNC\\server\\share\\Docs\\Book.xlsx",
                  "Book.xlsx") == unc,
            "ui0707dec25: extended unc same history key");
        string local = DocKeySanitizer.StableKey("Excel",
            "C:\\Docs\\Book.xlsx", "Book.xlsx");
        check(DocKeySanitizer.StableKey("Excel",
                  "\\\\?\\C:\\Docs\\Book.xlsx", "Book.xlsx") == local,
            "ui0707dec25: extended drive path same history key");
        check(DocKeySanitizer.StableKey("Excel",
                  "C:\\Docs\\sub\\..\\Book.xlsx", "Book.xlsx") == local,
            "ui0707dec25: dotdot segment same history key");
        check(DocKeySanitizer.StableKey("Excel",
                  "C:\\Docs\\.\\Book.xlsx", "Book.xlsx") == local,
            "ui0707dec25: dot segment same history key");
        check(DocKeySanitizer.StableKey("Excel",
                  "C:\\\\Docs\\\\Book.xlsx", "Book.xlsx") == local,
            "ui0707dec25: repeated separators same history key");
        check(DocKeySanitizer.StableKey("Excel",
                  "C:\\Docs\\..\\Other\\Book.xlsx", "Book.xlsx") ==
              DocKeySanitizer.StableKey("Excel",
                  "C:\\Other\\Book.xlsx", "Book.xlsx"),
            "ui0707dec25: dotdot resolves to parent folder");
        check(DocKeySanitizer.StableKey("Excel",
                  "C:\\Docs\\Other.xlsx", "Other.xlsx") != local,
            "ui0707dec25 guard: different file different key");
        check(DocKeySanitizer.StableKey("Excel",
                  "https://example.com/Docs/Book.xlsx", "Book.xlsx") !=
              DocKeySanitizer.StableKey("Excel",
                  "https://example.com/docs/book.xlsx", "Book.xlsx"),
            "ui0707dec25 guard: url case still significant");
        check(DocKeySanitizer.StableKey("Excel",
                  "C:\\..\\Book.xlsx", "Book.xlsx") ==
              DocKeySanitizer.StableKey("Excel",
                  "C:\\Book.xlsx", "Book.xlsx"),
            "ui0707dec25: dotdot above root stays at root");

        // 2. Invisible-mark-wrapped language tags still Persian.
        check(LanguageTag.Normalize("\uFEFFfa") == "fa",
            "ui0707dec25: bom-wrapped fa tag");
        check(LanguageTag.Normalize("\u200Ffa-AF") == "fa",
            "ui0707dec25: rlm-wrapped fa-af tag");
        check(LanguageTag.Normalize("fa\u200E") == "fa",
            "ui0707dec25: trailing lrm fa tag");
        check(LanguageTag.Normalize("\u061Cprs") == "fa",
            "ui0707dec25: alm-wrapped prs tag");
        check(LanguageTag.Normalize("دری\u200F") == "fa",
            "ui0707dec25: native dari with rlm");
        check(LanguageTag.Normalize("false") == "en" &&
              LanguageTag.Normalize("performance") == "en" &&
              LanguageTag.Normalize("\u200F") == "en" &&
              LanguageTag.Normalize("en\u200F") == "en",
            "ui0707dec25 guard: non-persian tags stay english");

        // 3. Theme: unparsable primary value falls through to the
        //    secondary registry value (source-assert, WPF-only).
        string theme = Read(root,
            "src/OMNIX.Core/Theming/ThemeManager.cs");
        check(Has(theme, "TryReadLightTheme") &&
              Has(theme, "\"AppsUseLightTheme\"") &&
              Has(theme, "\"SystemUsesLightTheme\""),
            "ui0707dec25: theme primary unparsable falls through");

        // 4. Invisible-only chat title becomes Untitled, never a
        //    blank All-chats row (source-assert, WPF-only).
        string chatView = Read(root,
            "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        int menuTitle = chatView.IndexOf("MenuChatTitle",
            StringComparison.Ordinal);
        string menuTitleBody = menuTitle >= 0
            ? chatView.Substring(menuTitle,
                Math.Min(900, chatView.Length - menuTitle))
            : string.Empty;
        check(Has(menuTitleBody,
                  "IsNullOrWhiteSpace(t.Trim(' ', '\\u200C', '\\u200D'))") &&
              Has(menuTitleBody, "untitled"),
            "ui0707dec25: invisible-only chat title untitled");

        // 5. Installer version compare ignores build metadata.
        string iss = Read(root, "installer/installer.iss");
        check(Has(iss, "S[I] = '+'"),
            "ui0707dec25: installer build metadata not a version part");

        // Guards: Ali pane rules.
        string en = Read(root,
            "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root,
            "src/OMNIX.Core/Localization/Strings-fa.xml");
        check(!Has(en, "Still waiting") && !Has(fa, "Still waiting"),
            "ui0707dec25 guard: no still-waiting text");
        check(Has(en, "Waiting for model"),
            "ui0707dec25 guard: activity header waiting for model");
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
            "ui0707dec25 guard: top row chat templates settings menu");
    }
}
