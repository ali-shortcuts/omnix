using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

// Integration regression checks for ui0337 (b8c5bad) + ui0437
// (e781e4d) cherry-picked onto v02-final e211505: the union
// resolutions must keep BOTH the v0.2 features (Preview badge,
// Check-for-updates, Tools in the menu, Shortcut Kernel hero,
// Ctrl+C stop with no Stop button, balanced fa/en keys) and the
// incoming bug-hunt fixes where HEAD had a competing stronger
// implementation (installer redaction/cert/sweep, About link,
// language self-heal, model-menu cap).
internal static class BughuntUiIntegrate03370437Tests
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

    private static HashSet<string> Keys(string xml)
    {
        var keys = new HashSet<string>();
        foreach (Match m in Regex.Matches(xml, "x:Key=\"([^\"]+)\""))
            keys.Add(m.Groups[1].Value);
        return keys;
    }

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui-integrate: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer/installer.iss");
        string chat = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string chatXaml = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml");
        string about = Read(root,
            "src/OMNIX.Core/Ui/Views/AboutView.xaml.cs");
        string controller = Read(root,
            "src/OMNIX.Core/Ui/WorkspaceController.cs");
        string en = Read(root, "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root, "src/OMNIX.Core/Localization/Strings-fa.xml");

        // --- v0.2 features preserved through both cherry-picks ---
        check(Has(chatXaml, "OMNIX.PreviewBadge") &&
              Has(en, "S.Preview.Badge") && Has(fa, "S.Preview.Badge"),
            "ui-integrate: Preview badge kept fa+en");
        check(Has(chatXaml, "S.Update.Menu") &&
              Has(chatXaml, "OnMenuCheckUpdates"),
            "ui-integrate: Check-for-updates kept in menu");
        check(Has(chatXaml, "S.Tools.Menu") &&
              Has(chatXaml, "OnMenuTools"),
            "ui-integrate: Tools kept in menu");
        check(Has(chatXaml, "neon code-bird") &&
              Has(chatXaml, "OMNIX.NeonBirdCanvas"),
            "ui-integrate: neon code-bird welcome kept");
        check(Has(chat, "Ctrl+C copy failed") &&
              !Has(chatXaml, "x:Name=\"StopButton\""),
            "ui-integrate: Ctrl+C stop, no Stop button");

        // --- fa/en parity incl. ui0337/ui0437 new keys ---
        var enKeys = Keys(en); var faKeys = Keys(fa);
        check(enKeys.Count == faKeys.Count && enKeys.SetEquals(faKeys),
            "ui-integrate: fa/en localization keys balanced");
        check(enKeys.Contains("S.Chat.RenderTruncated") &&
              enKeys.Contains("S.Chat.ChatsMoreMenu") &&
              enKeys.Contains("S.Chat.ImageUnavailable") &&
              enKeys.Contains("S.About.LinkFailed"),
            "ui-integrate: ui0337/ui0437 keys present");

        // --- Union resolutions: both sides survive ---
        check(Has(chat, "MaxModelMenuItems = 200") &&
              Has(chat, "if (!currentListed"),
            "ui-integrate: model-menu cap + current-model fallback");
        check(Has(controller, "View.RefreshUpdateLanguage()") &&
              Has(controller, "_appliedLanguage = null;"),
            "ui-integrate: update-language refresh inside self-heal try");
        check(Has(about, "LinkStatus.Text = Util.ProcessLauncher.TryOpen(url)") &&
              Has(about, "S.About.LinkFailed"),
            "ui-integrate: about link failure via TryOpen + LinkStatus");
        check(Has(iss, "function ReplaceCI") &&
              Has(iss, "SafeLine := RedactProfilePaths(Line)") &&
              Has(iss, "%APPDATA%") && Has(iss, "\\%USERNAME%\\") &&
              Has(iss, "Username as the final path component"),
            "ui-integrate: installer redaction CI + profile/username");
        check(Has(iss, "development certificate remains in CurrentUser\\") &&
              Has(iss, "still present in CurrentUser certificate store after") &&
              Has(iss, "DevCertThumbprintForVerify"),
            "ui-integrate: cert per-store + registry readback both kept");
        check(Has(iss, "SafeEnvSweepBase(TempDir)") &&
              Has(iss, "OMNIX-Update (unsafe TEMP base, not swept)") &&
              Has(iss, "unsafe USERPROFILE base, not swept"),
            "ui-integrate: env sweep gates + OMNIX-Update kept");
        check(Has(iss, "if not RenameFile(EventsFile, EventsFile + '.1') then") &&
              Has(iss, "InstallRotationCount := InstallRotationCount + 1;"),
            "ui-integrate: rotation bounded + counted");
        check(!Has(iss, "<<<<<<<") && !Has(iss, ">>>>>>>"),
            "ui-integrate: no conflict markers left in installer");
    }
}
