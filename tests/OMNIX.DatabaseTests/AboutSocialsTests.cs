using System;
using System.IO;

// About socials contract tests (v0.2): pin every user-approved creator
// link exactly as confirmed, in all three places it must stay identical:
// the About view click handler, the README About section, and spec
// Section 8. A typo'd handle or a dropped card fails here first.
internal static class AboutSocialsTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")) &&
                File.Exists(Path.Combine(dir.FullName, "README.md")))
                return dir.FullName;
            dir = dir.Parent;
        }
        string cwd = Directory.GetCurrentDirectory();
        if (File.Exists(Path.Combine(cwd, "OMNIX.sln")))
            return cwd;
        return null;
    }

    private static string Read(string root, string relative)
    {
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    public static void Run(Action<bool, string> check)
    {
        if (check == null) return;
        string root = RepoRoot();
        check(root != null, "about-socials: repo root located for contract tests");
        if (root == null) return;

        string handlers = Read(root, "src/OMNIX.Core/Ui/Views/AboutView.xaml.cs");
        string view = Read(root, "src/OMNIX.Core/Ui/Views/AboutView.xaml");
        string icons = Read(root, "src/OMNIX.Core/Ui/Resources/Icons.xaml");
        string readme = Read(root, "README.md");
        string spec = Read(root, "OMNIX-MASTER-SPEC.md");
        string en = Read(root, "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root, "src/OMNIX.Core/Localization/Strings-fa.xml");

        // Tag, handler, icon key, exact approved URL.
        string[][] links =
        {
            new[] { "Email", "Open_Email", "Gmail", "mailto:Ali.hekmati2026@gmail.com" },
            new[] { "Telegram", "Open_Telegram", "Telegram", "https://t.me/Ali_silent0" },
            new[] { "TelegramChannel", "Open_TelegramChannel", "TelegramChannel", "https://t.me/Ali_shortcuts" },
            new[] { "Facebook", "Open_Facebook", "Facebook", "https://www.facebook.com/AliShortcuts" },
            new[] { "TikTok", "Open_TikTok", "TikTok", "https://www.tiktok.com/@ali_shortcuts" },
            new[] { "Instagram", "Open_Instagram", "Instagram", "https://www.instagram.com/ali_shortcuts" },
            new[] { "YouTube", "Open_YouTube", "YouTube", "https://www.youtube.com/@Ali_Shortcuts" },
            new[] { "GitHub", "Open_GitHub", "GitHub", "https://github.com/ali-shortcuts" },
        };

        foreach (string[] link in links)
        {
            string tag = link[0], handler = link[1], icon = link[2], url = link[3];
            check(handlers.Contains(handler + "(object sender, RoutedEventArgs e) { Open(\"" + url + "\"); }"),
                "about-socials: " + tag + " handler opens exact approved URL");
            check(readme.Contains("](" + url + ")"),
                "about-socials: README About links exact " + tag + " URL");
            check(spec.Contains(url),
                "about-socials: spec Section 8 lists exact " + tag + " URL");
            check(view.Contains("Tag=\"" + tag + "\"") &&
                  view.Contains("Click=\"" + handler + "\"") &&
                  view.Contains("IconGeometry." + icon + "}\"") &&
                  icons.Contains("x:Key=\"IconGeometry." + icon + "\""),
                "about-socials: " + tag + " card wired with brand icon");
        }

        // GitHub label is a paired fa/en localization key, referenced by
        // the card (visible name + screen-reader name), never hard-coded.
        check(en.Contains("<sys:String x:Key=\"S.About.GitHub\">GitHub</sys:String>"),
            "about-socials: en GitHub label key");
        check(fa.Contains("x:Key=\"S.About.GitHub\">") &&
              !fa.Contains("<sys:String x:Key=\"S.About.GitHub\">GitHub</sys:String>"),
            "about-socials: fa GitHub label key paired and translated");
        check(view.Contains("AutomationProperties.Name=\"{DynamicResource S.About.GitHub}\"") &&
              view.Contains("Text=\"{DynamicResource S.About.GitHub}\"") &&
              view.Contains("Text=\"ali-shortcuts\""),
            "about-socials: GitHub card uses localized label and exact handle");
    }
}
