using System;
using System.IO;

// Lane UI/installer/localization bug hunt 2026-12-24 12:07 Kabul
// (base ad0af3b ui1107): fresh particles. Source contracts for
// WPF/installer surfaces that cannot run on Linux.
internal static class BughuntUi1207Tests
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
        check(root != null, "ui1207: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer/installer.iss");
        string settings = Read(root,
            "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
        string about = Read(root,
            "src/OMNIX.Core/Ui/Views/AboutView.xaml.cs");
        string aboutXaml = Read(root,
            "src/OMNIX.Core/Ui/Views/AboutView.xaml");

        // Local probe disabled only its own button: Test/Load/Save
        // ran concurrently with it, and its finally re-enabled
        // controls under a running provider operation.
        check(Has(settings, "private bool _probeBusy;") &&
              Has(settings, "!_chatBusy && !_providerBusy && !_probeBusy") &&
              Has(settings, "if (_probeBusy || _chatBusy || _providerBusy) return;") &&
              Has(settings, "finally { _probeBusy = false; ApplySettingsBusy(); }"),
            "ui1207: local probe joins the single settings busy state");

        // Copy-path/Open-folder wrote the same DiagnosticsStatus
        // an About export reports through, ungated by the shared
        // About busy gate added in ui1107.
        check(Has(aboutXaml, "x:Name=\"CopyBugPathButton\"") &&
              Has(aboutXaml, "x:Name=\"OpenBugFolderButton\"") &&
              Has(about, "CopyBugPathButton.IsEnabled = enabled;") &&
              Has(about, "OpenBugFolderButton.IsEnabled = enabled;"),
            "ui1207: about copy/open gated with diagnostics export");

        // A locked dropped payload file failed the upgrade orphan
        // sweep once and then vanished from every future manifest,
        // surviving all later upgrades; it is re-listed so the
        // next upgrade retries it. Since ui1437dec25 that retry
        // record is the resealed pending manifest, never a raw
        // append to the integrity-sealed installed manifest
        // (a raw append breaks the seal and the retry is lost).
        check(Has(iss, "AppendPendingPayloadName(OrphanName)") &&
              !Has(iss, "OrphanName + #13#10, True)"),
            "ui1207: failed orphan sweep retried on next upgrade");
    }
}
