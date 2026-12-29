using System;
using System.IO;

// Lane UI/installer/localization bug hunt 2026-12-24 10:37 Kabul
// (base 8fc5c9d ui0937): 09:37 backlog + fresh particles. Source
// contracts for WPF/installer surfaces that cannot run on Linux.
internal static class BughuntUi1037Tests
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
        check(root != null, "ui1037: repo root found");
        if (root == null) return;
        string chat = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string settings = Read(root, "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
        string iss = Read(root, "installer/installer.iss");
        string en = Read(root, "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root, "src/OMNIX.Core/Localization/Strings-fa.xml");

        // Backlog: SafeEnvSweepBase checked only the base itself for
        // a reparse point; a junctioned ANCESTOR (TEMP=C:\link\Temp
        // where link -> Documents) passed, and the sweep deleted
        // Documents\OMNIX through it.
        check(Has(iss, "function AncestorIsReparsePoint") &&
              Has(iss, "AncestorIsReparsePoint(S)"),
            "ui1037: env sweep base rejects junctioned ancestors");

        // Backlog: >200 chats were counted in a disabled row but
        // unreachable for open AND delete. Overflow must be a real
        // submenu chunk, not a dead label.
        check(Has(chat, "AddChatMenuChunk") &&
              !Has(chat, "sessions.Count - shownSessions"),
            "ui1037: chats past 200 reachable via submenu chunks");

        // Backlog: model menu overflow was a disabled count row;
        // models past 200 could never be selected from the pane.
        check(Has(chat, "modelOverflowMenu") &&
              Has(chat, "AddModelOverflowChunk(modelOverflowMenu,"),
            "ui1037: models past menu cap reachable via submenu");

        // Backlog: Settings model list hid rows past 500 behind a
        // plain count text; kept/selectable models were unreachable.
        check(Has(settings, "_modelRenderCap") &&
              Has(settings, "S.Settings.ModelsShowMore"),
            "ui1037: settings models past cap reachable via show-more");
        check(Has(en, "S.Settings.ModelsShowMore") &&
              Has(fa, "S.Settings.ModelsShowMore"),
            "ui1037: models show-more key exists fa+en");

        // Activity history trim past 400 is internal monitor
        // evidence only (v0.3): chat shows elapsed seconds only,
        // so no trimmed-lines key/announcement in the pane.
        check(Has(chat, "_activityTrimmedTotal") &&
              !Has(en, "S.Activity.Trimmed") &&
              !Has(fa, "S.Activity.Trimmed"),
            "ui1037: activity trim past 400 internal only, no pane box");
    }
}
